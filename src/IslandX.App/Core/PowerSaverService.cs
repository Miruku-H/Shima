using System.Runtime.InteropServices;
using IslandX.Interop;
using Microsoft.Win32;
using Windows.System.Power;

namespace IslandX.Core;

/// <summary>
/// Windows 节能模式 / 节电模式（Energy Saver / Battery Saver）当前状态快照。
/// </summary>
public sealed record PowerSaverState(
    bool IsActive,
    bool CanToggle,
    bool IsOnAcPower,
    bool HasBattery,
    bool SupportsAcToggle,
    int? BatteryPercent,
    uint? DcThresholdPercent,
    string StatusHint);

/// <summary>
/// 低层系统读写抽象，供 <see cref="PowerSaverService"/> 在真实 Win32/WNF 与单元测试替身间切换。
/// </summary>
internal interface IPowerSaverBackend : IDisposable
{
    PowerSaverHardwareSnapshot ReadSnapshot();
    bool TrySetWnfEnergySaver(bool enable, out int errorCode);
    bool TryReadDcThreshold(out uint threshold);
    bool TryWriteDcThreshold(uint threshold, out uint errorCode);
    void Subscribe(Action onChanged);
    void Unsubscribe();
}

internal readonly record struct PowerSaverHardwareSnapshot(
    bool HasSystemPower,
    bool HasBattery,
    bool IsOnAcPower,
    int? BatteryPercent,
    bool LegacyBatterySaverFlag,
    bool WinRtEnergySaverOn,
    bool SupportsWnfEnergySaver,
    bool WnfEnergySaverOn,
    uint? DcThresholdPercent,
    bool CanWriteDcThreshold);

/// <summary>
/// Windows 11 节能模式 / 节电模式服务：
/// <list type="bullet">
///   <item>在 Windows 11 24H2+ 上优先使用零 UAC、AC/DC 双通的 WNF 状态通道（<c>WNF_PO_ENERGY_SAVER_OVERRIDE</c> / <c>WNF_PO_ENERGY_SAVER_STATE</c>），并经读回核实生效后再汇报成功。</item>
///   <item>在旧版 Windows 10 / 23H2 上自动回退到 <c>powrprof.dll</c> <c>SUB_ENERGYSAVER / ESBATTTHRESHOLD</c>（DC 切换并保留用户原有阈值，AC 限制时诚实暴露 <c>CanToggle = false</c> 与说明，绝不伪造成功）。</item>
///   <item>事件驱动监听（WNF 订阅 + <c>PowerSettingRegisterNotification</c> + <c>PowerModeChanged</c> + WinRT <c>EnergySaverStatusChanged</c>），闲时 0 轮询、0% CPU。</item>
/// </list>
/// </summary>
public sealed class PowerSaverService : IDisposable
{
    internal const uint DefaultRestoreThreshold = 20;
    private const int VerifyTimeoutMs = 350;
    private const int VerifyPollStepMs = 10;

    private readonly IPowerSaverBackend _backend;
    private readonly Lock _gate = new();
    private readonly Lock _lifecycleGate = new();
    private readonly Lock _toggleGate = new();
    private readonly Func<int, bool>? _delayWait;

    private volatile bool _started;
    private volatile bool _disposed;
    private uint? _savedDcThreshold;
    private PowerSaverState _currentState;

    public PowerSaverService()
        : this(new Win32PowerSaverBackend(), delayWait: null)
    {
    }

    internal PowerSaverService(IPowerSaverBackend backend, Func<int, bool>? delayWait = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _delayWait = delayWait;
        _currentState = BuildState(_backend.ReadSnapshot());
    }

    public PowerSaverState CurrentState
    {
        get
        {
            lock (_gate) return _currentState;
        }
    }

    public bool IsActive => CurrentState.IsActive;

    public bool CanToggle => CurrentState.CanToggle;

    public bool IsOnAcPower => CurrentState.IsOnAcPower;

    public string StatusHint => CurrentState.StatusHint;

    public event Action<PowerSaverState>? StateChanged;

    /// <summary>
    /// 阈值回退路径开启节电前记下了用户原有阈值时触发（在调用 <see cref="TrySetEnergySaver"/> 的线程上）。
    /// 宿主据此把原值写进配置，重启后关闭节电仍能恢复成用户自己的阈值，而不是默认的 20%。
    /// </summary>
    public event Action<uint>? SavedDcThresholdChanged;

    /// <summary>
    /// 用配置里持久化的原阈值做初值。只在尚未从系统读到"关闭态阈值"时生效 ——
    /// 系统当前真实的关闭态阈值永远优先。
    /// </summary>
    public void SeedSavedDcThreshold(uint threshold)
    {
        if (threshold >= 100) return;
        lock (_gate)
        {
            _savedDcThreshold ??= threshold;
        }
    }

    public void Start()
    {
        lock (_lifecycleGate)
        {
            lock (_gate)
            {
                if (_disposed || _started) return;
                _started = true;
            }

            try
            {
                _backend.Subscribe(OnBackendChanged);
                Loc.Changed += OnLanguageChanged;

                var snap = _backend.ReadSnapshot();
                lock (_gate)
                {
                    RememberThresholdIfOff(snap);
                    _currentState = BuildState(snap);
                }
            }
            catch
            {
                lock (_gate) _started = false;
                try { Loc.Changed -= OnLanguageChanged; } catch { }
                try { _backend.Unsubscribe(); } catch { }
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycleGate)
        {
            lock (_gate)
            {
                if (!_started) return;
                _started = false;
            }

            // 必须在释放 _gate 后再同步反注册 WNF / PowerSetting，
            // 防止在途回调进入 OnBackendChanged -> Refresh 争抢 _gate 导致 AB-BA 死锁。
            Loc.Changed -= OnLanguageChanged;
            _backend.Unsubscribe();
        }
    }

    public void Dispose()
    {
        bool shouldDisposeBackend = false;
        lock (_lifecycleGate)
        {
            bool wasStarted;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                wasStarted = _started;
                _started = false;
            }

            if (wasStarted)
            {
                Loc.Changed -= OnLanguageChanged;
                _backend.Unsubscribe();
            }

            shouldDisposeBackend = true;
        }

        if (shouldDisposeBackend)
        {
            _backend.Dispose();
        }
    }

    /// <summary>立即从系统重读一次状态；若快照变化则触发 <see cref="StateChanged"/>。</summary>
    public PowerSaverState Refresh()
    {
        PowerSaverState updated;
        bool changed;
        bool disposed;

        lock (_gate)
        {
            disposed = _disposed;
            var snap = _backend.ReadSnapshot();
            RememberThresholdIfOff(snap);
            updated = BuildState(snap);
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (changed && !disposed) SafeInvokeStateChanged(updated);
        return updated;
    }

    public bool ToggleEnergySaver(out string? failureReason)
    {
        var target = !CurrentState.IsActive;
        return TrySetEnergySaver(target, out failureReason);
    }

    public Task<bool> ToggleEnergySaverAsync(CancellationToken ct = default)
        => SetEnergySaverAsync(!CurrentState.IsActive, ct);

    public Task<bool> SetEnergySaverAsync(bool enable, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<bool>(ct);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return TrySetEnergySaver(enable, out _);
        }, ct);
    }

    public bool TrySetEnergySaver(bool enable, out string? failureReason)
    {
        lock (_toggleGate)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    failureReason = Loc.Pick("Power saver service is disposed.", "节电服务已释放。");
                    return false;
                }
            }

            var before = Refresh();

            // 幂等：已经在目标状态时直接确认返回，不覆盖用户原有阈值
            if (before.IsActive == enable)
            {
                failureReason = null;
                return true;
            }

            if (!before.CanToggle)
            {
                failureReason = before.StatusHint;
                return false;
            }

            var snap = _backend.ReadSnapshot();

            // 路径 A：Windows 11 24H2+ WNF Energy Saver（零 UAC，AC/DC 均有效）
            if (snap.SupportsWnfEnergySaver)
            {
                if (_backend.TrySetWnfEnergySaver(enable, out var wnfErr))
                {
                    if (WaitForActiveState(enable, out var afterWnf))
                    {
                        CommitAndNotify(afterWnf);
                        failureReason = null;
                        return true;
                    }

                    failureReason = Loc.Pick(
                        "Windows did not confirm the Energy Saver state change.",
                        "系统未确认节能模式状态变化。");
                    return false;
                }

                Diag.Log($"[PowerSaver] WNF 切换失败 (rc=0x{wnfErr:X8})，尝试回退 powrprof 阈值路径。");
            }

            // 路径 B：powrprof ESBATTTHRESHOLD 回退（仅 DC 且需有电池）
            if (snap.IsOnAcPower)
            {
                failureReason = Loc.Pick(
                    "Plugged in — Battery Saver applies only on battery on this Windows build.",
                    "已接通电源 — 当前系统版本仅在使用电池时支持节电模式。");
                Refresh();
                return false;
            }

            if (!snap.HasBattery)
            {
                failureReason = Loc.Pick(
                    "No battery detected on this device.",
                    "当前设备未检测到电池。");
                Refresh();
                return false;
            }

            if (!_backend.TryReadDcThreshold(out var currentThreshold))
            {
                failureReason = Loc.Pick(
                    "Unable to read Battery Saver threshold.",
                    "无法读取节电阈值。");
                return false;
            }

            uint targetThreshold;
            if (enable)
            {
                lock (_gate)
                {
                    if (currentThreshold < 100)
                        _savedDcThreshold = currentThreshold;
                }
                if (currentThreshold < 100)
                {
                    try { SavedDcThresholdChanged?.Invoke(currentThreshold); }
                    catch (Exception ex) { Diag.Log($"[PowerSaver] 持久化原阈值失败: {ex.Message}"); }
                }
                targetThreshold = 100;
            }
            else
            {
                uint? saved;
                lock (_gate) saved = _savedDcThreshold;
                // 若此前在 OFF 态记录过 <100 的阈值则原样恢复，否则用 20% 绝不抹成 0%
                targetThreshold = saved is { } s && s < 100 ? s : DefaultRestoreThreshold;
            }

            if (!_backend.TryWriteDcThreshold(targetThreshold, out var powrErr))
            {
                failureReason = Loc.Pick(
                    $"Failed to update Battery Saver threshold (0x{powrErr:X8}).",
                    $"更新节电阈值失败（错误码 0x{powrErr:X8}）。");
                Refresh();
                return false;
            }

            if (WaitForActiveState(enable, out var afterDc))
            {
                CommitAndNotify(afterDc);
                failureReason = null;
                return true;
            }

            // 若读回未能证实目标状态，回滚刚才写入的阈值以免破坏用户配置
            if (enable && currentThreshold != targetThreshold)
            {
                _ = _backend.TryWriteDcThreshold(currentThreshold, out _);
            }

            var latest = Refresh();
            failureReason = !enable && latest.BatteryPercent is { } pct && pct <= (int)targetThreshold
                ? Loc.Pick(
                    $"Battery ({pct}%) is at or below threshold ({targetThreshold}%).",
                    $"当前电量（{pct}%）未高于自动开启阈值（{targetThreshold}%）。")
                : Loc.Pick(
                    "Windows did not apply the Battery Saver change.",
                    "系统未能应用节电模式更改。");
            return false;
        }
    }

    private void OnBackendChanged()
    {
        if (!_started || _disposed) return;

        PowerSaverState updated;
        bool changed;
        lock (_gate)
        {
            if (!_started || _disposed) return;
            var snap = _backend.ReadSnapshot();
            RememberThresholdIfOff(snap);
            updated = BuildState(snap);
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (changed && _started && !_disposed)
            SafeInvokeStateChanged(updated);
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        Refresh();
    }

    private void RememberThresholdIfOff(PowerSaverHardwareSnapshot snap)
    {
        if (!IsHardwareActive(snap) && snap.DcThresholdPercent is { } dc && dc < 100)
        {
            _savedDcThreshold = dc;
        }
    }

    private bool WaitForActiveState(bool expectedActive, out PowerSaverState settledState)
    {
        var deadline = Environment.TickCount64 + VerifyTimeoutMs;
        while (true)
        {
            var snap = _backend.ReadSnapshot();
            var state = BuildState(snap);
            if (state.IsActive == expectedActive)
            {
                settledState = state;
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                settledState = state;
                return false;
            }

            if (_delayWait is not null)
            {
                if (!_delayWait(VerifyPollStepMs))
                {
                    settledState = state;
                    return false;
                }
            }
            else
            {
                Thread.Sleep(VerifyPollStepMs);
            }
        }
    }

    private void CommitAndNotify(PowerSaverState updated)
    {
        bool changed;
        lock (_gate)
        {
            RememberThresholdIfOff(_backend.ReadSnapshot());
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (changed) SafeInvokeStateChanged(updated);
    }

    private void SafeInvokeStateChanged(PowerSaverState state)
    {
        var handler = StateChanged;
        if (handler is null) return;

        foreach (Action<PowerSaverState> sub in handler.GetInvocationList())
        {
            try
            {
                sub(state);
            }
            catch (Exception ex)
            {
                Diag.Log($"[PowerSaver] StateChanged 订阅者异常: {ex.GetType().Name}");
            }
        }
    }

    private static bool IsHardwareActive(PowerSaverHardwareSnapshot snap)
        => snap.SupportsWnfEnergySaver
            ? (snap.WnfEnergySaverOn || snap.LegacyBatterySaverFlag || snap.WinRtEnergySaverOn)
            : (snap.LegacyBatterySaverFlag || snap.WinRtEnergySaverOn);

    private static PowerSaverState BuildState(PowerSaverHardwareSnapshot snap)
    {
        var isActive = IsHardwareActive(snap);
        var supportsAcToggle = snap.SupportsWnfEnergySaver;
        var canToggle = snap.SupportsWnfEnergySaver
            || (snap.HasBattery && !snap.IsOnAcPower && snap.CanWriteDcThreshold);

        string hint;
        if (isActive)
        {
            hint = snap.IsOnAcPower
                ? Loc.Pick("Energy Saver is on (plugged in)", "节能模式已开启（已接电源）")
                : Loc.Pick("Energy Saver is on", "节能模式已开启");
        }
        else if (canToggle)
        {
            hint = snap.SupportsWnfEnergySaver
                ? Loc.Pick("Energy Saver is off · Click to turn on", "节能模式已关闭 · 点击开启")
                : Loc.Pick("Battery Saver is off · Click to turn on", "节电模式已关闭 · 点击开启");
        }
        else if (!snap.HasBattery)
        {
            hint = Loc.Pick("Energy Saver unavailable without battery on this build", "当前系统无电池时不支持节电模式");
        }
        else if (snap.IsOnAcPower)
        {
            hint = Loc.Pick("Plugged in — Battery Saver applies on battery", "已接通电源 — 节电模式仅在使用电池时生效");
        }
        else
        {
            hint = Loc.Pick("Energy Saver control restricted by system policy", "节电模式控制受系统策略限制");
        }

        return new PowerSaverState(
            IsActive: isActive,
            CanToggle: canToggle,
            IsOnAcPower: snap.IsOnAcPower,
            HasBattery: snap.HasBattery,
            SupportsAcToggle: supportsAcToggle,
            BatteryPercent: snap.BatteryPercent,
            DcThresholdPercent: snap.DcThresholdPercent,
            StatusHint: hint);
    }

    // ================= 真实 Windows 11 / Win32 / WNF 后端 =================

    private sealed class Win32PowerSaverBackend : IPowerSaverBackend
    {
        // WNF_PO_ENERGY_SAVER_STATE (内核维护的 12 字节实际状态，首 DWORD: 1=开启, 2=关闭)
        private const ulong WnfPoEnergySaverState = 0x41C6013DA3BC2875;

        // WNF_PO_ENERGY_SAVER_OVERRIDE (用户/系统设置写入的 4 字节切换请求: 1=开启, 2=关闭)
        private const ulong WnfPoEnergySaverOverride = 0x41C6013DA3BC3075;

        private const int WnfOn = 1;
        private const int WnfOff = 2;

        private const uint DeviceNotifyCallback = 2;
        private const uint AccessDcPowerSettingIndex = 1;

        private static readonly Guid SubEnergySaver = new("de830923-a562-41af-a086-e3a2c6bad2da");
        private static readonly Guid EsBattThreshold = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
        private static readonly Guid GuidPowerSavingStatus = new("e00958c0-c213-4ace-ac77-fecced2eeea5");

        private const string PowerRegPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power";
        private const string EnergySaverRegValue = "EnergySaverState";

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int WnfUserCallback(
            ulong stateName,
            uint changeStamp,
            IntPtr typeId,
            IntPtr callbackContext,
            IntPtr buffer,
            uint bufferSize);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint DeviceNotifyCallbackRoutine(
            IntPtr context,
            uint type,
            IntPtr setting);

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceNotifySubscribeParameters
        {
            public IntPtr Callback;
            public IntPtr Context;
        }

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint NtQueryWnfStateData(
            ref ulong stateName,
            IntPtr typeId,
            IntPtr explicitScope,
            out uint changeStamp,
            byte[] buffer,
            ref uint bufferSize);

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint RtlPublishWnfStateData(
            ulong stateName,
            IntPtr typeId,
            byte[] buffer,
            int length,
            IntPtr explicitScope);

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint RtlSubscribeWnfStateChangeNotification(
            out IntPtr subscription,
            ulong stateName,
            uint changeStamp,
            WnfUserCallback callback,
            IntPtr callbackContext,
            IntPtr typeId,
            uint serializationGroup,
            uint unknown);

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint RtlUnsubscribeWnfStateChangeNotification(IntPtr subscription);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerReadDCValueIndex(
            IntPtr rootPowerKey,
            ref Guid schemeGuid,
            ref Guid subGroupOfPowerSettingsGuid,
            ref Guid powerSettingGuid,
            out uint dcValueIndex);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerWriteDCValueIndex(
            IntPtr rootPowerKey,
            ref Guid schemeGuid,
            ref Guid subGroupOfPowerSettingsGuid,
            ref Guid powerSettingGuid,
            uint dcValueIndex);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerSettingAccessCheck(uint accessFlags, ref Guid powerGuid);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerSettingRegisterNotification(
            ref Guid settingGuid,
            uint flags,
            ref DeviceNotifySubscribeParameters recipient,
            out IntPtr registrationHandle);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern uint PowerSettingUnregisterNotification(IntPtr registrationHandle);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        private readonly Lock _subGate = new();
        private Action? _onChanged;
        private WnfUserCallback? _wnfCallback;
        private IntPtr _wnfStateSub;
        private IntPtr _wnfOverrideSub;
        private DeviceNotifyCallbackRoutine? _powerSettingCallback;
        private IntPtr _powerSettingSub;
        private bool _powerModeSubscribed;
        private bool _winRtSubscribed;
        private int _initialCallbacksSuppressed;
        private int _asyncNotifyQueued;

        public PowerSaverHardwareSnapshot ReadSnapshot()
        {
            var hasStatus = false;
            var hasBattery = false;
            var isOnAc = false;
            int? pct = null;
            var legacyFlag = false;

            try
            {
                if (NativeMethods.GetSystemPowerStatus(out var sps))
                {
                    hasStatus = true;
                    hasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryFlag != 255;
                    isOnAc = sps.ACLineStatus == 1;
                    if (sps.BatteryLifePercent <= 100) pct = sps.BatteryLifePercent;
                    legacyFlag = (sps.SystemStatusFlag & 1) != 0;
                }
            }
            catch
            {
            }

            var winRtOn = false;
            try
            {
                winRtOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
            }
            catch
            {
            }

            var supportsWnf = TryReadWnfEnergySaver(out var wnfOn);
            if (!supportsWnf && TryReadRegistryEnergySaver(out var regOn))
            {
                // 若 WNF 查询偶发失败但 24H2 注册表键存在，也按其读取状态
                wnfOn = regOn;
            }

            uint? dcThresh = TryReadDcThreshold(out var t) ? t : null;
            var canWriteDc = CheckDcWriteAccess();

            return new PowerSaverHardwareSnapshot(
                HasSystemPower: hasStatus,
                HasBattery: hasBattery,
                IsOnAcPower: isOnAc,
                BatteryPercent: pct,
                LegacyBatterySaverFlag: legacyFlag,
                WinRtEnergySaverOn: winRtOn,
                SupportsWnfEnergySaver: supportsWnf,
                WnfEnergySaverOn: wnfOn,
                DcThresholdPercent: dcThresh,
                CanWriteDcThreshold: canWriteDc);
        }

        public bool TrySetWnfEnergySaver(bool enable, out int errorCode)
        {
            try
            {
                var payload = BitConverter.GetBytes(enable ? WnfOn : WnfOff);
                var rc = RtlPublishWnfStateData(
                    WnfPoEnergySaverOverride,
                    IntPtr.Zero,
                    payload,
                    payload.Length,
                    IntPtr.Zero);
                errorCode = unchecked((int)rc);
                return rc == 0;
            }
            catch (Exception ex)
            {
                errorCode = ex.HResult;
                return false;
            }
        }

        public bool TryReadDcThreshold(out uint threshold)
        {
            threshold = 0;
            if (!TryGetActiveScheme(out var scheme)) return false;

            try
            {
                var sub = SubEnergySaver;
                var set = EsBattThreshold;
                return PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out threshold) == 0;
            }
            catch
            {
                return false;
            }
        }

        public bool TryWriteDcThreshold(uint threshold, out uint errorCode)
        {
            errorCode = 1;
            if (!TryGetActiveScheme(out var scheme)) return false;

            try
            {
                var sub = SubEnergySaver;
                var set = EsBattThreshold;
                errorCode = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, threshold);
                if (errorCode != 0) return false;

                errorCode = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                return errorCode == 0;
            }
            catch (Exception ex)
            {
                errorCode = unchecked((uint)ex.HResult);
                return false;
            }
        }

        public void Subscribe(Action onChanged)
        {
            lock (_subGate)
            {
                if (Volatile.Read(ref _onChanged) is not null) return;
                Volatile.Write(ref _onChanged, onChanged);
                Interlocked.Exchange(ref _initialCallbacksSuppressed, 0);
                Interlocked.Exchange(ref _asyncNotifyQueued, 0);

                try
                {
                    _wnfCallback = OnWnfChanged;
                    if (RtlSubscribeWnfStateChangeNotification(
                        out var subState,
                        WnfPoEnergySaverState,
                        0,
                        _wnfCallback,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        0,
                        0) == 0)
                    {
                        _wnfStateSub = subState;
                    }

                    if (RtlSubscribeWnfStateChangeNotification(
                        out var subOverride,
                        WnfPoEnergySaverOverride,
                        0,
                        _wnfCallback,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        0,
                        0) == 0)
                    {
                        _wnfOverrideSub = subOverride;
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log($"[PowerSaver] WNF 订阅跳过: {ex.Message}");
                }

                try
                {
                    _powerSettingCallback = OnPowerSettingNotify;
                    var recipient = new DeviceNotifySubscribeParameters
                    {
                        Callback = Marshal.GetFunctionPointerForDelegate(_powerSettingCallback),
                        Context = IntPtr.Zero,
                    };
                    var guid = GuidPowerSavingStatus;
                    if (PowerSettingRegisterNotification(
                        ref guid,
                        DeviceNotifyCallback,
                        ref recipient,
                        out var handle) == 0)
                    {
                        _powerSettingSub = handle;
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log($"[PowerSaver] PowerSetting 订阅失败: {ex.Message}");
                }

                try
                {
                    SystemEvents.PowerModeChanged += OnPowerModeChanged;
                    _powerModeSubscribed = true;
                }
                catch
                {
                }

                try
                {
                    PowerManager.EnergySaverStatusChanged += OnWinRtEnergySaverChanged;
                    _winRtSubscribed = true;
                }
                catch
                {
                }

                // 延迟标记初始同步回调阶段已过（WNF/PowerSetting 订阅瞬间会各发一次当前态）
                Interlocked.Exchange(ref _initialCallbacksSuppressed, 1);
            }
        }

        public void Unsubscribe()
        {
            lock (_subGate)
            {
                Volatile.Write(ref _onChanged, null);

                if (_wnfStateSub != IntPtr.Zero)
                {
                    try { _ = RtlUnsubscribeWnfStateChangeNotification(_wnfStateSub); }
                    catch { }
                    _wnfStateSub = IntPtr.Zero;
                }

                if (_wnfOverrideSub != IntPtr.Zero)
                {
                    try { _ = RtlUnsubscribeWnfStateChangeNotification(_wnfOverrideSub); }
                    catch { }
                    _wnfOverrideSub = IntPtr.Zero;
                }

                GC.KeepAlive(_wnfCallback);
                _wnfCallback = null;

                if (_powerSettingSub != IntPtr.Zero)
                {
                    try { _ = PowerSettingUnregisterNotification(_powerSettingSub); }
                    catch { }
                    _powerSettingSub = IntPtr.Zero;
                }

                GC.KeepAlive(_powerSettingCallback);
                _powerSettingCallback = null;

                if (_powerModeSubscribed)
                {
                    try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; }
                    catch { }
                    _powerModeSubscribed = false;
                }

                if (_winRtSubscribed)
                {
                    try { PowerManager.EnergySaverStatusChanged -= OnWinRtEnergySaverChanged; }
                    catch { }
                    _winRtSubscribed = false;
                }
            }
        }

        public void Dispose() => Unsubscribe();

        private void ScheduleAsyncChangedNotification()
        {
            if (Volatile.Read(ref _onChanged) is null) return;
            if (Interlocked.Exchange(ref _asyncNotifyQueued, 1) != 0) return;

            ThreadPool.QueueUserWorkItem(static state =>
            {
                var self = (Win32PowerSaverBackend)state!;
                try
                {
                    Interlocked.Exchange(ref self._asyncNotifyQueued, 0);
                    Volatile.Read(ref self._onChanged)?.Invoke();
                }
                catch (Exception ex)
                {
                    Diag.Log($"[PowerSaver] 异步状态刷新回调异常: {ex.GetType().Name}");
                }
            }, this);
        }

        private int OnWnfChanged(
            ulong stateName,
            uint changeStamp,
            IntPtr typeId,
            IntPtr callbackContext,
            IntPtr buffer,
            uint bufferSize)
        {
            try
            {
                if (Volatile.Read(ref _initialCallbacksSuppressed) == 0) return 0;
                ScheduleAsyncChangedNotification();
            }
            catch
            {
            }
            return 0;
        }

        private uint OnPowerSettingNotify(IntPtr context, uint type, IntPtr setting)
        {
            try
            {
                if (Volatile.Read(ref _initialCallbacksSuppressed) == 0) return 0;
                ScheduleAsyncChangedNotification();
            }
            catch
            {
            }
            return 0;
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            try
            {
                if (e.Mode is PowerModes.StatusChange or PowerModes.Resume)
                {
                    Volatile.Read(ref _onChanged)?.Invoke();
                }
            }
            catch (Exception ex)
            {
                Diag.Log($"[PowerSaver] PowerModeChanged 回调异常: {ex.GetType().Name}");
            }
        }

        private void OnWinRtEnergySaverChanged(object? sender, object e)
        {
            try
            {
                Volatile.Read(ref _onChanged)?.Invoke();
            }
            catch (Exception ex)
            {
                Diag.Log($"[PowerSaver] WinRT EnergySaverStatusChanged 回调异常: {ex.GetType().Name}");
            }
        }

        private static bool TryReadWnfEnergySaver(out bool isOn)
        {
            isOn = false;
            try
            {
                if (TryQueryWnfInt32(WnfPoEnergySaverState, out var stateVal)
                    && stateVal is WnfOn or WnfOff)
                {
                    isOn = stateVal == WnfOn;
                    return true;
                }

                if (TryQueryWnfInt32(WnfPoEnergySaverOverride, out var overrideVal)
                    && overrideVal is WnfOn or WnfOff)
                {
                    isOn = overrideVal == WnfOn;
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        private static bool TryQueryWnfInt32(ulong stateName, out int value)
        {
            value = 0;
            var name = stateName;
            var buf = new byte[32];
            var len = (uint)buf.Length;
            var rc = NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, buf, ref len);
            if (rc != 0 || len < 4) return false;

            value = BitConverter.ToInt32(buf, 0);
            return true;
        }

        private static bool TryReadRegistryEnergySaver(out bool isOn)
        {
            isOn = false;
            try
            {
                var raw = Registry.GetValue(PowerRegPath, EnergySaverRegValue, null);
                if (raw is int i)
                {
                    isOn = i == WnfOn;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool TryGetActiveScheme(out Guid schemeGuid)
        {
            schemeGuid = Guid.Empty;
            var ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero)
                    return false;

                schemeGuid = Marshal.PtrToStructure<Guid>(ptr);
                return schemeGuid != Guid.Empty;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (ptr != IntPtr.Zero) LocalFree(ptr);
            }
        }

        private static bool CheckDcWriteAccess()
        {
            try
            {
                var set = EsBattThreshold;
                return PowerSettingAccessCheck(AccessDcPowerSettingIndex, ref set) == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
