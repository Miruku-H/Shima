using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Interop;

namespace Shima.Core;

/// <summary>
/// DWM 崩溃 / WPF 渲染线程（MIL）假死自愈守卫。
///
/// 坚持 0% 空闲 CPU 红线：绝不自建轮询定时器，仅在真实恢复信号到来时
/// （DWM PID 变更、WM_DWMCOMPOSITIONCHANGED、RenderCapability.TierChanged、
/// 托盘 WPF 弹层异常、降级嫌疑下的单实例唤醒）挂载一次性 <see cref="CompositionTarget.Rendering"/>
/// 探针与 2500ms 线程池超时；首帧抵达即刻摘除，超时或抛出 MIL/D3D HRESULT 则执行带防死循环预算的干净重启。
/// </summary>
internal sealed class RenderHealthGuard : IDisposable
{
    internal const string RecoveredArg = "--recovered";

    internal const int UCEERR_RENDERTHREADFAILURE = unchecked((int)0x88980406);
    internal const int UCEERR_WIN32ERROR = unchecked((int)0x88980403);
    internal const int MILERR_WIN32ERROR = unchecked((int)0x88980003);
    internal const int D3DERR_DEVICELOST = unchecked((int)0x88760868);
    internal const int D3DERR_DEVICEREMOVED = unchecked((int)0x88760870);

    internal const int DefaultProbeTimeoutMs = 2500;
    internal const int MaxAutoRelaunchesInWindow = 2;
    internal static readonly TimeSpan RecoveryWindow = TimeSpan.FromSeconds(120);
    internal const long GuardTickMinCheckIntervalMs = 2500;

    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private sealed class RecoveryStateDocument
    {
        public List<long> AttemptsUtcMs { get; set; } = [];
    }

    private sealed class ActiveProbe
    {
        internal int Completed;
        internal Timer? TimeoutTimer;
        internal IDisposable? Subscription;
    }

    private readonly Action<string, Exception?>? _requestRelaunch;
    private readonly Dispatcher? _dispatcher;
    private readonly Func<bool>? _isDesktopPaused;
    private readonly Action? _invalidateVisual;
    private readonly Func<int?> _dwmPidProvider;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<long> _tickMsProvider;
    private readonly string? _recoveryStatePathOverride;
    private readonly string? _crashLogPathOverride;
    private readonly int _probeTimeoutMs;
    private readonly Func<Action, IDisposable>? _renderProbeStarterOverride;
    private readonly bool _subscribedTierChanged;
    private readonly bool _usesCustomDwmPidProvider;

    private readonly Lock _probeGate = new();
    private readonly Lock _recoveryGate = new();
    private ActiveProbe? _activeProbe;
    private int _lastKnownDwmPid;
    private long _lastGuardTickCheckMs = long.MinValue;
    private int _probeInFlight;
    private int _isRenderDegraded;
    private int _isSuspectedDegraded;
    private int _pendingProbeOnDesktopResume;
    private int _recoveryTriggered;
    private int _budgetExhaustedLogged;
    private int _disposed;

    internal static string DefaultRecoveryStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Shima",
        "recovery-state.json");

    internal bool IsRenderDegraded => Volatile.Read(ref _isRenderDegraded) != 0;
    internal bool IsSuspectedDegraded => Volatile.Read(ref _isSuspectedDegraded) != 0;
    internal bool IsProbeInFlight => Volatile.Read(ref _probeInFlight) != 0;
    internal int? LastKnownDwmPid => Volatile.Read(ref _lastKnownDwmPid) is > 0 and var pid ? pid : null;

    internal event Action<bool>? RenderDegradedChanged;

    internal RenderHealthGuard(
        Action<string, Exception?>? requestRelaunch = null,
        Dispatcher? dispatcher = null,
        Func<bool>? isDesktopPaused = null,
        Action? invalidateVisual = null,
        Func<int?>? dwmPidProvider = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<long>? tickMsProvider = null,
        string? recoveryStatePathOverride = null,
        string? crashLogPathOverride = null,
        int probeTimeoutMs = DefaultProbeTimeoutMs,
        bool subscribeTierChanged = true,
        Func<Action, IDisposable>? renderProbeStarterOverride = null,
        bool deferInitialDwmPidLookup = false)
    {
        _requestRelaunch = requestRelaunch;
        _dispatcher = dispatcher;
        _isDesktopPaused = isDesktopPaused;
        _invalidateVisual = invalidateVisual;
        _usesCustomDwmPidProvider = dwmPidProvider is not null;
        _dwmPidProvider = dwmPidProvider ?? TryGetCurrentSessionDwmPid;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _tickMsProvider = tickMsProvider ?? (() => Environment.TickCount64);
        _recoveryStatePathOverride = recoveryStatePathOverride;
        _crashLogPathOverride = crashLogPathOverride;
        _probeTimeoutMs = Math.Max(10, probeTimeoutMs);
        _renderProbeStarterOverride = renderProbeStarterOverride;

        if (!deferInitialDwmPidLookup)
        {
            var initialPid = SafeGetDwmPid();
            if (initialPid is > 0)
                _lastKnownDwmPid = initialPid.Value;
        }

        if (subscribeTierChanged)
        {
            try
            {
                RenderCapability.TierChanged += OnRenderTierChanged;
                _subscribedTierChanged = true;
            }
            catch (Exception ex)
            {
                Diag.Log($"[render-health] 订阅 RenderCapability.TierChanged 失败: {ex.GetType().Name}");
            }
        }
    }

    /// <summary>在后台线程补齐初始 DWM 进程 ID，避免冷启首帧前在 UI 线程扫描系统进程快照。</summary>
    internal void SeedInitialDwmPidIfNeeded()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _lastKnownDwmPid) > 0)
            return;

        var pid = SafeGetDwmPid();
        if (pid is > 0)
            Interlocked.CompareExchange(ref _lastKnownDwmPid, pid.Value, 0);
    }

    // ===== CLI 与 HRESULT 分类 =====

    /// <summary>判断启动参数是否包含 --recovered（渲染自愈或用户手动重启，静默跳过欢迎与问候动画）。</summary>
    internal static bool IsRecoveredLaunch(string[]? args)
    {
        if (args is null || args.Length == 0) return false;
        foreach (var arg in args)
        {
            if (string.Equals(arg, RecoveredArg, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool IsRenderFailureHResult(int hresult) => hresult is
        UCEERR_RENDERTHREADFAILURE or
        UCEERR_WIN32ERROR or
        MILERR_WIN32ERROR or
        D3DERR_DEVICELOST or
        D3DERR_DEVICEREMOVED;

    internal static bool IsRenderThreadFailure(Exception? ex) => TryGetRenderFailureHResult(ex, out _);

    internal static bool TryGetRenderFailureHResult(Exception? ex, out int hresult)
    {
        hresult = 0;
        if (ex is null) return false;

        var stack = new Stack<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        stack.Push(ex);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current)) continue;

            if (IsRenderFailureHResult(current.HResult))
            {
                hresult = current.HResult;
                return true;
            }

            if (current is AggregateException agg)
            {
                foreach (var inner in agg.InnerExceptions)
                {
                    if (inner is not null) stack.Push(inner);
                }
            }
            else if (current.InnerException is { } inner)
            {
                stack.Push(inner);
            }
        }

        return false;
    }

    // ===== 防死循环预算（120 秒内最多自动重启 2 次）=====

    private static readonly Lock InMemoryBudgetGate = new();
    private static readonly Dictionary<string, List<long>> InMemoryFailedWriteAttempts = new(StringComparer.OrdinalIgnoreCase);

    internal static bool TryConsumeRecoveryBudget(
        DateTimeOffset nowUtc,
        out int attemptsInWindow,
        string? stateFilePathOverride = null)
    {
        var path = ResolveStatePath(stateFilePathOverride);
        ThrowIfDefaultPathBlocked(path);

        var normalizedKey = NormalizeBudgetPathKey(path);
        var nowMs = nowUtc.ToUnixTimeMilliseconds();
        var windowMs = (long)RecoveryWindow.TotalMilliseconds;

        lock (InMemoryBudgetGate)
        {
            if (!TryReadRecentAttempts(path, nowMs, windowMs, out var recent))
            {
                // 状态文件存在但不可读（权限拒绝 / IO 异常）：安全闭环拒绝，防止落入无界重启循环
                attemptsInWindow = Math.Max(MaxAutoRelaunchesInWindow, RecordInMemoryFallbackAttemptLocked(normalizedKey, nowMs, windowMs));
                return false;
            }

            var fallbackCount = CountInMemoryFallbackAttemptsLocked(normalizedKey, nowMs, windowMs);
            if (recent.Count >= MaxAutoRelaunchesInWindow || fallbackCount >= MaxAutoRelaunchesInWindow)
            {
                attemptsInWindow = Math.Max(recent.Count, fallbackCount);
                return false;
            }

            recent.Add(nowMs);
            attemptsInWindow = recent.Count;

            try
            {
                var doc = new RecoveryStateDocument { AttemptsUtcMs = recent };
                AtomicFile.WriteJson(path, doc, StateJsonOptions);
            }
            catch (Exception ex)
            {
                // 持久化失败绝不 fail-open（子进程无法看到内存计数，放行会触发跨进程无限重启风暴）；
                // 记入内存兜底窗口预算并按安全闭环返回 false，交由降级态 + WinForms 兜底托盘接管。
                var memCount = RecordInMemoryFallbackAttemptLocked(normalizedKey, nowMs, windowMs);
                attemptsInWindow = Math.Max(recent.Count, memCount);
                Diag.Log($"[render-health] 写入 recovery-state.json 失败，按安全闭环拒绝自动重启: {ex.GetType().Name}");
                return false;
            }

            return true;
        }
    }

    private static string NormalizeBudgetPathKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception swallowedEx) { Diag.RecordSwallowed("RenderHealthGuard", swallowedEx); return path; }
    }

    private static int CountInMemoryFallbackAttemptsLocked(string normalizedKey, long nowMs, long windowMs)
    {
        if (!InMemoryFailedWriteAttempts.TryGetValue(normalizedKey, out var list))
            return 0;

        PruneTimestamps(list, nowMs, windowMs);
        if (list.Count == 0)
            InMemoryFailedWriteAttempts.Remove(normalizedKey);
        return list.Count;
    }

    private static int RecordInMemoryFallbackAttemptLocked(string normalizedKey, long nowMs, long windowMs)
    {
        if (!InMemoryFailedWriteAttempts.TryGetValue(normalizedKey, out var list))
        {
            list = new List<long>(MaxAutoRelaunchesInWindow + 1);
            InMemoryFailedWriteAttempts[normalizedKey] = list;
        }

        PruneTimestamps(list, nowMs, windowMs);
        if (list.Count < MaxAutoRelaunchesInWindow)
            list.Add(nowMs);
        return list.Count;
    }

    private static void PruneTimestamps(List<long> list, long nowMs, long windowMs)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var age = nowMs - list[i];
            if (age < 0 || age >= windowMs)
                list.RemoveAt(i);
        }
    }

    private static bool TryReadRecentAttempts(string path, long nowMs, long windowMs, out List<long> recent)
    {
        recent = new List<long>(MaxAutoRelaunchesInWindow + 1);
        if (!File.Exists(path)) return true;

        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return true;

            using var doc = JsonDocument.Parse(json);
            JsonElement array;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                array = doc.RootElement;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("attemptsUtcMs", out var prop)
                && prop.ValueKind == JsonValueKind.Array)
            {
                array = prop;
            }
            else
            {
                return true;
            }

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt64(out var ts))
                    continue;
                var age = nowMs - ts;
                if (age >= 0 && age < windowMs)
                    recent.Add(ts);
            }

            return true;
        }
        catch (JsonException ex)
        {
            Diag.RecordSwallowed("RenderHealthGuard", ex);
            // 损坏 JSON 视为空，避免阻止真正需要的恢复（随后 WriteJson 会覆盖重写）
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log($"[render-health] 读取 recovery-state.json 失败，按安全闭环拒绝自动重启: {ex.GetType().Name}");
            return false;
        }
    }

    private static string ResolveStatePath(string? overridePath) =>
        string.IsNullOrWhiteSpace(overridePath) ? DefaultRecoveryStatePath : overridePath;

    private static bool IsBlockedDefaultPath(string path)
    {
        if (!AppConfig.BlockDefaultPathWritesForTests) return false;

        string normalizedTarget;
        string normalizedDefault;
        try
        {
            normalizedTarget = Path.GetFullPath(path);
            normalizedDefault = Path.GetFullPath(DefaultRecoveryStatePath);
        }
        catch (Exception swallowedEx)
        {
            Diag.RecordSwallowed("RenderHealthGuard", swallowedEx);
            normalizedTarget = path;
            normalizedDefault = DefaultRecoveryStatePath;
        }

        return string.Equals(normalizedTarget, normalizedDefault, StringComparison.OrdinalIgnoreCase);
    }

    private static void ThrowIfDefaultPathBlocked(string path)
    {
        if (IsBlockedDefaultPath(path))
        {
            throw new InvalidOperationException(
                $"Blocked write to real recovery state '{DefaultRecoveryStatePath}' in test mode. " +
                "Pass an isolated recoveryStatePathOverride in tests.");
        }
    }

    // ===== 恢复信号入口（事件驱动，零空闲轮询）=====

    /// <summary>
    /// 供测试或受控外部路径做节流 DWM PID 复核；生产默认路径不在 3s UI 定时器里执行
    /// 全系统 CreateToolhelp32Snapshot，保持 DWM 检测仅由真实 DWM/显示/会话/激活事件驱动（IB-02）。
    /// </summary>
    internal void OnGuardTick()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_usesCustomDwmPidProvider) return;

        var now = _tickMsProvider();
        var prev = Volatile.Read(ref _lastGuardTickCheckMs);
        if (prev != long.MinValue && now - prev >= 0 && now - prev < GuardTickMinCheckIntervalMs)
            return;

        Volatile.Write(ref _lastGuardTickCheckMs, now);
        _ = CheckDwmRestart("GuardTick");
    }

    /// <summary>检查当前会话 dwm.exe PID 是否变化；变化即 DWM 重启，立刻发起一次性渲染存活探针。</summary>
    internal bool CheckDwmRestart(string trigger)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _recoveryTriggered) != 0)
            return false;

        var currentPid = SafeGetDwmPid();
        if (currentPid is null or <= 0) return false;

        var previousPid = Volatile.Read(ref _lastKnownDwmPid);
        if (previousPid <= 0)
        {
            Interlocked.CompareExchange(ref _lastKnownDwmPid, currentPid.Value, 0);
            return false;
        }

        if (currentPid.Value == previousPid)
            return false;

        if (Interlocked.CompareExchange(ref _lastKnownDwmPid, currentPid.Value, previousPid) != previousPid)
            return false;

        Diag.Log($"[render-health] 检测到 dwm.exe 重启: PID {previousPid} -> {currentPid.Value} ({trigger})");
        Volatile.Write(ref _isSuspectedDegraded, 1);
        TriggerLivenessProbe($"DwmRestart:{trigger}({previousPid}->{currentPid.Value})");
        return true;
    }

    internal void OnDwmCompositionChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!CheckDwmRestart("WM_DWMCOMPOSITIONCHANGED"))
            TriggerLivenessProbe("WM_DWMCOMPOSITIONCHANGED");
    }

    internal void OnVisualPaused()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        ActiveProbe? active;
        lock (_probeGate)
        {
            active = _activeProbe;
            if (active is null) return;
            _activeProbe = null;
        }

        if (Interlocked.Exchange(ref active.Completed, 1) == 0)
        {
            CleanupProbe(active);
            Volatile.Write(ref _pendingProbeOnDesktopResume, 1);
            Diag.Log("[render-health] 视觉挂起，已取消在途渲染探针并延后至恢复后补测");
        }
    }

    /// <summary>当宿主干净重启流程失败并回滚时复位一次性自愈门闩，避免后续真实 MIL 假死被永久锁死（IB-12）。</summary>
    public void ResetRecoveryTriggered()
    {
        lock (_recoveryGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Volatile.Write(ref _recoveryTriggered, 0);
        }
    }

    internal void OnDesktopResumed()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var hadPending = Interlocked.Exchange(ref _pendingProbeOnDesktopResume, 0) != 0;
        if (!CheckDwmRestart("DesktopResumed") && (hadPending || IsSuspectedDegraded))
            TriggerLivenessProbe("DesktopResumed");
    }

    internal void OnSingleInstanceActivation()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var dwmChanged = CheckDwmRestart("SingleInstanceActivation");
        if (!dwmChanged && (IsRenderDegraded || IsSuspectedDegraded))
            TriggerLivenessProbe("SingleInstanceActivation");
    }

    /// <summary>托盘 WPF 弹层因 COMException / 渲染故障失败时通知守卫。</summary>
    internal void NotifyTrayPopupFailure(Exception ex)
    {
        if (Volatile.Read(ref _disposed) != 0 || ex is null) return;

        if (IsRenderThreadFailure(ex))
        {
            _ = HandleRenderException(ex, "TrayPopup");
            return;
        }

        Volatile.Write(ref _isSuspectedDegraded, 1);
        TriggerLivenessProbe($"TrayPopupFailure:{ex.GetType().Name}");
    }

    /// <summary>处理已捕获的 MIL/D3D 渲染线程异常；返回是否已启动自愈重启。</summary>
    internal bool HandleRenderException(Exception ex, string stage)
    {
        if (Volatile.Read(ref _disposed) != 0 || !TryGetRenderFailureHResult(ex, out var hr))
            return false;

        MarkRenderDegraded(true);
        return TryTriggerSelfHeal($"RenderException:{stage}(0x{unchecked((uint)hr):X8})", ex);
    }

    private void OnRenderTierChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!CheckDwmRestart("RenderCapability.TierChanged"))
            TriggerLivenessProbe("RenderCapability.TierChanged");
    }

    // ===== 一次性渲染管线存活探针 =====

    internal void TriggerLivenessProbe(string trigger)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _recoveryTriggered) != 0)
            return;

        if (SafeIsDesktopPaused())
        {
            Volatile.Write(ref _pendingProbeOnDesktopResume, 1);
            return;
        }

        if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0)
            return;

        var probe = new ActiveProbe();
        lock (_probeGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                Volatile.Write(ref _probeInFlight, 0);
                return;
            }
            _activeProbe = probe;
        }

        void OnRendered()
        {
            if (Interlocked.Exchange(ref probe.Completed, 1) != 0) return;
            CleanupProbe(probe);
            Volatile.Write(ref _isSuspectedDegraded, 0);
            if (Volatile.Read(ref _recoveryTriggered) == 0 && IsRenderDegraded)
                MarkRenderDegraded(false);
            Diag.Log($"[render-health] 渲染存活探针通过 ({trigger})，已摘除回调恢复 0% 空闲");
        }

        void OnTimeout()
        {
            if (Interlocked.Exchange(ref probe.Completed, 1) != 0) return;
            CleanupProbe(probe);
            if (Volatile.Read(ref _disposed) != 0) return;
            if (SafeIsDesktopPaused())
            {
                Volatile.Write(ref _pendingProbeOnDesktopResume, 1);
                Diag.Log($"[render-health] 探针超时时桌面/视觉已暂停 ({trigger})，延后至恢复后重测");
                return;
            }
            MarkRenderDegraded(true);
            Diag.Log($"[render-health] 渲染存活探针超时 ({_probeTimeoutMs}ms, {trigger})，判定 MIL 假死");
            _ = TryTriggerSelfHeal($"RenderProbeTimeout:{trigger}({_probeTimeoutMs}ms)", null);
        }

        void OnProbeStartFailure(Exception ex)
        {
            if (Interlocked.Exchange(ref probe.Completed, 1) != 0) return;
            CleanupProbe(probe);
            if (Volatile.Read(ref _disposed) != 0) return;

            if (IsRenderThreadFailure(ex))
            {
                MarkRenderDegraded(true);
                _ = TryTriggerSelfHeal($"RenderProbeException:{trigger}", ex);
            }
            else
            {
                Diag.Log($"[render-health] 探针挂载异常（非渲染错误）: {ex.GetType().Name}");
            }
        }

        try
        {
            // 先挂线程池超时器（独立于 WPF DispatcherTimer，防止 MIL 阻塞渲染周期）；
            // 在 _probeGate 内校验 probe.Completed == 0 && _disposed == 0 后挂载并启动（IB-11），避免漏定时器。
            var timer = new Timer(_ => OnTimeout(), null, Timeout.Infinite, Timeout.Infinite);
            if (!AttachAndArmProbeTimeoutTimer(probe, timer, _probeTimeoutMs))
                return;

            if (_renderProbeStarterOverride is not null)
            {
                var sub = _renderProbeStarterOverride(OnRendered);
                AttachProbeSubscription(probe, sub);
                return;
            }

            StartWpfRenderProbe(probe, OnRendered, OnProbeStartFailure);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("RenderHealthGuard", ex);
            OnProbeStartFailure(ex);
        }
    }

    private void StartWpfRenderProbe(ActiveProbe probe, Action onRendered, Action<Exception> onFailure)
    {
        void AttachOnUiThread()
        {
            if (Volatile.Read(ref probe.Completed) != 0 || Volatile.Read(ref _disposed) != 0)
                return;

            try
            {
                EventHandler? handler = null;
                var detached = 0;

                void Detach()
                {
                    if (Interlocked.Exchange(ref detached, 1) != 0 || handler is null) return;
                    var h = handler;
                    if (_dispatcher is null || _dispatcher.CheckAccess())
                    {
                        try { CompositionTarget.Rendering -= h; } catch (Exception swallowedEx) { Diag.RecordSwallowed("RenderHealthGuard", swallowedEx); }
                    }
                    else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                    {
                        _ = _dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                        {
                            try { CompositionTarget.Rendering -= h; } catch (Exception swallowedEx) { Diag.RecordSwallowed("RenderHealthGuard", swallowedEx); }
                        });
                    }
                }

                handler = (_, _) =>
                {
                    Detach();
                    onRendered();
                };

                CompositionTarget.Rendering += handler;
                AttachProbeSubscription(probe, new DelegateDisposable(Detach));
                _invalidateVisual?.Invoke();
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("RenderHealthGuard", ex);
                onFailure(ex);
            }
        }

        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            AttachOnUiThread();
            return;
        }

        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            if (Interlocked.Exchange(ref probe.Completed, 1) == 0)
                CleanupProbe(probe);
            return;
        }

        _ = _dispatcher.BeginInvoke(DispatcherPriority.Send, AttachOnUiThread);
    }

    private bool AttachAndArmProbeTimeoutTimer(ActiveProbe probe, Timer timer, int timeoutMs)
    {
        lock (_probeGate)
        {
            if (Volatile.Read(ref probe.Completed) != 0 || Volatile.Read(ref _disposed) != 0)
            {
                try { timer.Dispose(); } catch (Exception swallowedEx) { Diag.RecordSwallowed("RenderHealthGuard", swallowedEx); }
                return false;
            }
            probe.TimeoutTimer = timer;
            timer.Change(timeoutMs, Timeout.Infinite);
            return true;
        }
    }

    private void AttachProbeSubscription(ActiveProbe probe, IDisposable? subscription)
    {
        if (subscription is null) return;
        lock (_probeGate)
        {
            if (Volatile.Read(ref probe.Completed) != 0 || Volatile.Read(ref _disposed) != 0)
            {
                try { subscription.Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); }
                return;
            }
            probe.Subscription = subscription;
        }
    }

    private void CleanupProbe(ActiveProbe probe)
    {
        Timer? timer;
        IDisposable? sub;
        lock (_probeGate)
        {
            timer = probe.TimeoutTimer;
            probe.TimeoutTimer = null;
            sub = probe.Subscription;
            probe.Subscription = null;
            if (ReferenceEquals(_activeProbe, probe))
                _activeProbe = null;
        }

        try { timer?.Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); }
        try { sub?.Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); }
        Volatile.Write(ref _probeInFlight, 0);
    }

    private bool TryTriggerSelfHeal(string reason, Exception? cause)
    {
        lock (_recoveryGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _recoveryTriggered) != 0)
                return false;

            var allowed = TryConsumeRecoveryBudget(_utcNowProvider(), out var attempts, _recoveryStatePathOverride);
            if (!allowed)
            {
                if (Interlocked.Exchange(ref _budgetExhaustedLogged, 1) == 0)
                {
                    var exhaustedMsg =
                        $"BudgetExhausted ({attempts}/{MaxAutoRelaunchesInWindow} in {RecoveryWindow.TotalSeconds:F0}s); " +
                        $"reason={reason}; dwmPid={LastKnownDwmPid?.ToString() ?? "?"}; " +
                        $"cause={cause?.ToString() ?? "(none)"}";
                    Diag.Log($"[render-health] {exhaustedMsg}");
                    Diag.WriteCrash("RenderRecovery", exhaustedMsg, _crashLogPathOverride);
                }
                MarkRenderDegraded(true);
                return false;
            }

            Volatile.Write(ref _recoveryTriggered, 1);

            var detail =
                $"SelfHealRelaunch attempt={attempts}/{MaxAutoRelaunchesInWindow}; " +
                $"reason={reason}; dwmPid={LastKnownDwmPid?.ToString() ?? "?"}; " +
                $"cause={cause?.ToString() ?? "(none)"}";
            Diag.Log($"[render-health] {detail}");
            Diag.WriteCrash("RenderRecovery", detail, _crashLogPathOverride);
        }

        _requestRelaunch?.Invoke(reason, cause);
        return true;
    }

    private void MarkRenderDegraded(bool degraded)
    {
        var prev = Interlocked.Exchange(ref _isRenderDegraded, degraded ? 1 : 0) != 0;
        if (prev != degraded)
            RenderDegradedChanged?.Invoke(degraded);
    }

    private bool SafeIsDesktopPaused()
    {
        try { return _isDesktopPaused?.Invoke() == true; }
        catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); return false; }
    }

    private int? SafeGetDwmPid()
    {
        try { return _dwmPidProvider(); }
        catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); return null; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_subscribedTierChanged)
        {
            try { RenderCapability.TierChanged -= OnRenderTierChanged; } catch (Exception ex) { Diag.RecordSwallowed("RenderHealthGuard", ex); }
        }

        ActiveProbe? active;
        lock (_probeGate)
        {
            active = _activeProbe;
            _activeProbe = null;
        }

        if (active is not null)
        {
            Interlocked.Exchange(ref active.Completed, 1);
            CleanupProbe(active);
        }

        RenderDegradedChanged = null;
    }

    private sealed class DelegateDisposable(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                onDispose();
        }
    }

    // ===== 零异常、低开销当前会话 dwm.exe PID 查询（Toolhelp32）=====

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct PROCESSENTRY32W
    {
        internal uint dwSize;
        internal uint cntUsage;
        internal uint th32ProcessID;
        internal IntPtr th32DefaultHeapID;
        internal uint th32ModuleID;
        internal uint cntThreads;
        internal uint th32ParentProcessID;
        internal int pcPriClassBase;
        internal uint dwFlags;
        internal fixed char szExeFile[260];
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    internal static unsafe int? TryGetCurrentSessionDwmPid()
    {
        try
        {
            var hasCurrentSession = ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSessionId);
            var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
                return null;

            try
            {
                var entry = new PROCESSENTRY32W
                {
                    dwSize = (uint)sizeof(PROCESSENTRY32W),
                };

                if (!Process32FirstW(snapshot, ref entry))
                    return null;

                int? fallbackPid = null;
                do
                {
                    var exeSpan = MemoryMarshal.CreateReadOnlySpan(ref entry.szExeFile[0], 260);
                    var nul = exeSpan.IndexOf('\0');
                    if (nul >= 0) exeSpan = exeSpan[..nul];

                    if (exeSpan.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var pid = (int)entry.th32ProcessID;
                        if (hasCurrentSession)
                        {
                            if (ProcessIdToSessionId(entry.th32ProcessID, out var dwmSession)
                                && dwmSession == currentSessionId)
                            {
                                return pid;
                            }
                        }
                        else
                        {
                            fallbackPid ??= pid;
                        }
                    }
                }
                while (Process32NextW(snapshot, ref entry));

                return fallbackPid;
            }
            finally
            {
                _ = NativeMethods.CloseHandle(snapshot);
            }
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("RenderHealthGuard", ex);
            return null;
        }
    }
}
