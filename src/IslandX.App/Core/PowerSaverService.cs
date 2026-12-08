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
    string StatusHint,
    bool ManualRestorePending = false);

/// <summary>
/// 需持久化到 <see cref="AppConfig"/> 的节电模式归属与阈值状态快照。
/// </summary>
public readonly record struct PowerSaverPersistenceState(
    uint? RestoreThreshold,
    bool EnabledByShima,
    uint? AppliedThreshold);

/// <summary>
/// 启动对账结果：决定自动恢复原阈值、尊重外部修改并清标，或保持系统现状等待用户确认。
/// </summary>
public enum PowerSaverReconciliationOutcome
{
    NotNeeded,
    AutoRestored,
    ClearedExternallyChanged,
    ManualRestoreRequired,
}

public readonly record struct PowerSaverReconciliationResult(
    PowerSaverReconciliationOutcome Outcome,
    uint? ObservedDcThreshold,
    uint? RestoredThreshold,
    string? FailureReason);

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
    internal const uint EnabledDcThreshold = 100;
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
    private bool _enabledByShima;
    private uint? _appliedDcThreshold;
    private bool _manualRestorePending;
    private PowerSaverState _currentState;

    public PowerSaverService()
        : this(new Win32PowerSaverBackend(), delayWait: null)
    {
    }

    internal PowerSaverService(IPowerSaverBackend backend, Func<int, bool>? delayWait = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _delayWait = delayWait;
        _currentState = BuildState(_backend.ReadSnapshot(), manualRestorePending: false, DefaultRestoreThreshold);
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

    public bool EnabledByShima
    {
        get
        {
            lock (_gate) return _enabledByShima;
        }
    }

    public uint? SavedDcThreshold
    {
        get
        {
            lock (_gate) return _savedDcThreshold;
        }
    }

    public uint? AppliedDcThreshold
    {
        get
        {
            lock (_gate) return _appliedDcThreshold;
        }
    }

    public bool ManualRestorePending
    {
        get
        {
            lock (_gate) return _manualRestorePending;
        }
    }

    public uint PendingRestoreThresholdPercent
    {
        get
        {
            lock (_gate) return PendingRestoreThresholdLocked();
        }
    }

    public event Action<PowerSaverState>? StateChanged;

    /// <summary>
    /// 阈值回退路径开启节电前记下了用户原有阈值时触发（在调用 <see cref="TrySetEnergySaver"/> 的线程上）。
    /// 宿主据此把原值写进配置，重启后关闭节电仍能恢复成用户自己的阈值，而不是默认的 20%。
    /// </summary>
    public event Action<uint>? SavedDcThresholdChanged;

    /// <summary>
    /// 节电模式持久化字段（原阈值 / 是否由 Shima 开启 / 写入阈值）变化时触发，
    /// 供宿主原子落盘，用于异常退出/被杀后的启动对账。
    /// </summary>
    public event Action<PowerSaverPersistenceState>? PersistenceStateChanged;

    /// <summary>
    /// 启动对账发现状态不确定且未擅自改动系统设置，需要界面提示用户一键恢复或已清除时触发。
    /// </summary>
    public event Action<bool>? ManualRestorePendingChanged;

    /// <summary>
    /// 用配置里持久化的原阈值做初值。只在尚未从系统读到"关闭态阈值"时生效 ——
    /// 系统当前真实的关闭态阈值永远优先。
    /// </summary>
    public void SeedSavedDcThreshold(uint threshold)
    {
        if (threshold >= EnabledDcThreshold) return;
        lock (_gate)
        {
            _savedDcThreshold ??= threshold;
        }
    }

    /// <summary>
    /// 用配置里持久化的原阈值与"是否由 Shima 开启"标记做初值，供启动对账使用。
    /// </summary>
    public void SeedPersistenceState(uint? savedDcThreshold, bool enabledByShima, uint? appliedThreshold = null)
    {
        lock (_gate)
        {
            if (savedDcThreshold is { } saved && saved < EnabledDcThreshold)
            {
                _savedDcThreshold ??= saved;
            }

            _enabledByShima = enabledByShima;
            _appliedDcThreshold = enabledByShima
                ? (appliedThreshold is { } a && a == EnabledDcThreshold ? a : EnabledDcThreshold)
                : null;
        }
    }

    public void Start()
    {
        PowerSaverPersistenceState? persistenceToNotify = null;
        bool? manualPendingToNotify = null;
        PowerSaverState? stateToNotify = null;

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
                    ApplySnapshotLocked(snap, out persistenceToNotify, out manualPendingToNotify);
                    var updated = BuildStateLocked(snap);
                    if (updated != _currentState)
                        stateToNotify = updated;
                    _currentState = updated;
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

        if (persistenceToNotify is { } pn) SafeInvokePersistenceStateChanged(pn);
        if (manualPendingToNotify is { } mn) SafeInvokeManualRestorePendingChanged(mn);
        if (stateToNotify is { } sn) SafeInvokeStateChanged(sn);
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
        PowerSaverPersistenceState? persistenceToNotify;
        bool? manualPendingToNotify;

        lock (_gate)
        {
            disposed = _disposed;
            var snap = _backend.ReadSnapshot();
            ApplySnapshotLocked(snap, out persistenceToNotify, out manualPendingToNotify);
            updated = BuildStateLocked(snap);
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (!disposed)
        {
            if (persistenceToNotify is { } pn) SafeInvokePersistenceStateChanged(pn);
            if (manualPendingToNotify is { } mn) SafeInvokeManualRestorePendingChanged(mn);
            if (changed) SafeInvokeStateChanged(updated);
        }
        return updated;
    }

    /// <summary>
    /// 启动对账：核查上次会话是否由 Shima 通过 DC 阈值（100%）开启了节电模式且异常残留。
    /// <list type="bullet">
    ///   <item>若未由 Shima 开启：无操作。</item>
    ///   <item>若系统 DC 阈值仍为 100% 且记录有有效的原阈值（&lt;100）：自动恢复原阈值并清除标记。</item>
    ///   <item>若系统 DC 阈值已不再是 100%（用户在设置等别处手动改动过）：绝不改写系统设置，仅清除残留标记。</item>
    ///   <item>若状态不确定（无法读取硬件阈值 / 缺少有效原阈值 / 自动恢复写回失败）：绝不擅自改动系统设置，置起 <see cref="ManualRestorePending"/> 交由界面提示与一键恢复。</item>
    /// </list>
    /// </summary>
    public PowerSaverReconciliationResult ReconcileStartupState()
    {
        lock (_toggleGate)
        {
            bool disposed;
            bool enabledByShima;
            uint? savedThreshold;
            uint? appliedThreshold;
            bool wasManualPending;

            lock (_gate)
            {
                disposed = _disposed;
                enabledByShima = _enabledByShima;
                savedThreshold = _savedDcThreshold;
                appliedThreshold = _appliedDcThreshold;
                wasManualPending = _manualRestorePending;
            }

            if (disposed)
            {
                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.NotNeeded, null, null, null);
            }

            if (!enabledByShima)
            {
                if (wasManualPending)
                {
                    lock (_gate) _manualRestorePending = false;
                    SafeInvokeManualRestorePendingChanged(false);
                    _ = Refresh();
                }

                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.NotNeeded, null, null, null);
            }

            var expectedApplied = appliedThreshold is { } app && app == EnabledDcThreshold
                ? app
                : EnabledDcThreshold;

            var canRead = _backend.TryReadDcThreshold(out var observed);
            if (!canRead || observed > EnabledDcThreshold)
            {
                var reason = Loc.Pick(
                    "Unable to verify the previous Battery Saver threshold; please confirm manual restore.",
                    "无法读取当前系统节电阈值，请手动确认一键恢复。");
                Diag.Log(canRead
                    ? $"[PowerSaver] 启动对账: 读取到异常 DC 阈值 {observed}%（预期 {expectedApplied}%），不擅自改动系统设置，等待用户确认恢复。"
                    : "[PowerSaver] 启动对账: 无法读取当前系统 DC 阈值，不擅自改动系统设置，等待用户确认恢复。");

                SetManualRestorePendingState(pending: true);
                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.ManualRestoreRequired,
                    ObservedDcThreshold: canRead ? observed : null,
                    RestoredThreshold: null,
                    FailureReason: reason);
            }

            if (observed != expectedApplied)
            {
                PowerSaverPersistenceState persistence;
                bool manualChanged;
                PowerSaverState updated;
                bool stateChanged;

                lock (_gate)
                {
                    _enabledByShima = false;
                    _appliedDcThreshold = null;
                    _savedDcThreshold = observed;
                    manualChanged = _manualRestorePending;
                    _manualRestorePending = false;
                    persistence = CapturePersistenceStateLocked();

                    var snap = _backend.ReadSnapshot();
                    RememberThresholdIfOff(snap);
                    updated = BuildStateLocked(snap);
                    stateChanged = updated != _currentState;
                    _currentState = updated;
                }

                Diag.Log($"[PowerSaver] 启动对账: 系统 DC 阈值已变为 {observed}%（非 Shima 写入的 {expectedApplied}%），保留系统设置并清除残留标记。");
                SafeInvokePersistenceStateChanged(persistence);
                if (manualChanged) SafeInvokeManualRestorePendingChanged(false);
                if (stateChanged) SafeInvokeStateChanged(updated);

                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.ClearedExternallyChanged,
                    ObservedDcThreshold: observed,
                    RestoredThreshold: null,
                    FailureReason: null);
            }

            if (savedThreshold is not { } restoreTarget || restoreTarget >= EnabledDcThreshold)
            {
                var reason = Loc.Pick(
                    "Original Battery Saver threshold is unavailable; click to restore the default 20%.",
                    "缺少有效的原节电阈值记录；请点击一键恢复为默认 20%。");
                Diag.Log("[PowerSaver] 启动对账: 残留开启标记存在且 DC 阈值仍为 100%，但缺少有效原阈值记录；不擅自改写系统设置，交由界面提示恢复。");

                SetManualRestorePendingState(pending: true);
                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.ManualRestoreRequired,
                    ObservedDcThreshold: observed,
                    RestoredThreshold: null,
                    FailureReason: reason);
            }

            if (!_backend.TryWriteDcThreshold(restoreTarget, out var writeErr))
            {
                var reason = Loc.Island.PowerSaverRestoreFailed(writeErr);
                Diag.Log($"[PowerSaver] 启动对账: 自动恢复原阈值 {restoreTarget}% 失败 (rc=0x{writeErr:X8})，转由界面提示手动恢复。");

                SetManualRestorePendingState(pending: true);
                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.ManualRestoreRequired,
                    ObservedDcThreshold: observed,
                    RestoredThreshold: null,
                    FailureReason: reason);
            }

            {
                PowerSaverPersistenceState persistence;
                bool manualChanged;
                PowerSaverState updated;
                bool stateChanged;

                lock (_gate)
                {
                    _enabledByShima = false;
                    _appliedDcThreshold = null;
                    _savedDcThreshold = restoreTarget;
                    manualChanged = _manualRestorePending;
                    _manualRestorePending = false;
                    persistence = CapturePersistenceStateLocked();

                    var snap = _backend.ReadSnapshot();
                    RememberThresholdIfOff(snap);
                    updated = BuildStateLocked(snap);
                    stateChanged = updated != _currentState;
                    _currentState = updated;
                }

                Diag.Log($"[PowerSaver] 启动对账: 检测到上次异常退出残留 DC={observed}%，已自动恢复原阈值 {restoreTarget}% 并清除标记。");
                SafeInvokePersistenceStateChanged(persistence);
                if (manualChanged) SafeInvokeManualRestorePendingChanged(false);
                if (stateChanged) SafeInvokeStateChanged(updated);

                return new PowerSaverReconciliationResult(
                    PowerSaverReconciliationOutcome.AutoRestored,
                    ObservedDcThreshold: observed,
                    RestoredThreshold: restoreTarget,
                    FailureReason: null);
            }
        }
    }

    public Task<bool> RestoreManualPowerSaverAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<bool>(ct);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return TryRestoreManualPowerSaver(out _);
        }, ct);
    }

    /// <summary>
    /// 供用户通过界面提示一键恢复节电阈值（优先使用已记录的原阈值 &lt;100%，否则回落默认 20%），
    /// 并清除 <see cref="EnabledByShima"/> 与 <see cref="ManualRestorePending"/>。
    /// 即使当前已接通 AC 电源也可安全写回 DC 阈值。
    /// </summary>
    public bool TryRestoreManualPowerSaver(out string? failureReason)
    {
        lock (_toggleGate)
        {
            uint targetThreshold;
            lock (_gate)
            {
                if (_disposed)
                {
                    failureReason = Loc.Pick("Power saver service is disposed.", "节电服务已释放。");
                    return false;
                }

                targetThreshold = PendingRestoreThresholdLocked();
            }

            if (!_backend.TryWriteDcThreshold(targetThreshold, out var powrErr))
            {
                failureReason = Loc.Island.PowerSaverRestoreFailed(powrErr);
                Diag.Log($"[PowerSaver] 一键恢复节电阈值 {targetThreshold}% 失败 (rc=0x{powrErr:X8})。");
                _ = Refresh();
                return false;
            }

            PowerSaverPersistenceState persistence;
            bool manualChanged;
            PowerSaverState updated;
            bool stateChanged;

            lock (_gate)
            {
                _enabledByShima = false;
                _appliedDcThreshold = null;
                _savedDcThreshold = targetThreshold;
                manualChanged = _manualRestorePending;
                _manualRestorePending = false;
                persistence = CapturePersistenceStateLocked();

                var snap = _backend.ReadSnapshot();
                RememberThresholdIfOff(snap);
                updated = BuildStateLocked(snap);
                stateChanged = updated != _currentState;
                _currentState = updated;
            }

            Diag.Log($"[PowerSaver] 用户触发一键恢复: 已将系统 DC 节电阈值恢复为 {targetThreshold}% 并清除残留标记。");
            SafeInvokePersistenceStateChanged(persistence);
            if (manualChanged) SafeInvokeManualRestorePendingChanged(false);
            if (stateChanged) SafeInvokeStateChanged(updated);

            failureReason = null;
            return true;
        }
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
                    if (WaitForActiveState(enable, out _))
                    {
                        CommitAndNotifyFromBackend();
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
                    if (currentThreshold < EnabledDcThreshold)
                        _savedDcThreshold = currentThreshold;
                }
                if (currentThreshold < EnabledDcThreshold)
                {
                    try { SavedDcThresholdChanged?.Invoke(currentThreshold); }
                    catch (Exception ex) { Diag.Log($"[PowerSaver] 持久化原阈值失败: {ex.Message}"); }
                }
                targetThreshold = EnabledDcThreshold;
            }
            else
            {
                uint? saved;
                lock (_gate) saved = _savedDcThreshold;
                // 若此前在 OFF 态记录过 <100 的阈值则原样恢复，否则用 20% 绝不抹成 0%
                targetThreshold = saved is { } s && s < EnabledDcThreshold ? s : DefaultRestoreThreshold;
            }

            if (!_backend.TryWriteDcThreshold(targetThreshold, out var powrErr))
            {
                failureReason = Loc.Pick(
                    $"Failed to update Battery Saver threshold (0x{powrErr:X8}).",
                    $"更新节电阈值失败（错误码 0x{powrErr:X8}）。");
                Refresh();
                return false;
            }

            if (!enable && targetThreshold < EnabledDcThreshold)
            {
                // 系统阈值已成功改离 100%，立刻清除"由 Shima 开启"与手动恢复挂起标记
                ClearShimaOwnershipAndNotify(restoredThreshold: targetThreshold);
            }

            if (WaitForActiveState(enable, out _))
            {
                if (enable && targetThreshold == EnabledDcThreshold)
                {
                    MarkShimaOwnershipAndNotify(targetThreshold);
                }
                CommitAndNotifyFromBackend();
                failureReason = null;
                return true;
            }

            // 若读回未能证实目标状态，回滚刚才写入的阈值以免破坏用户配置
            if (enable && currentThreshold != targetThreshold)
            {
                if (!_backend.TryWriteDcThreshold(currentThreshold, out _) && currentThreshold < EnabledDcThreshold)
                {
                    // 启用未确认且回滚原阈值也失败时，记录 100% 仍为 Shima 写入以便下次启动对账恢复
                    MarkShimaOwnershipAndNotify(targetThreshold);
                }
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
        PowerSaverPersistenceState? persistenceToNotify;
        bool? manualPendingToNotify;
        lock (_gate)
        {
            if (!_started || _disposed) return;
            var snap = _backend.ReadSnapshot();
            ApplySnapshotLocked(snap, out persistenceToNotify, out manualPendingToNotify);
            updated = BuildStateLocked(snap);
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (_started && !_disposed)
        {
            if (persistenceToNotify is { } pn) SafeInvokePersistenceStateChanged(pn);
            if (manualPendingToNotify is { } mn) SafeInvokeManualRestorePendingChanged(mn);
            if (changed) SafeInvokeStateChanged(updated);
        }
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        Refresh();
    }

    private void RememberThresholdIfOff(PowerSaverHardwareSnapshot snap)
    {
        if (!IsHardwareActive(snap) && snap.DcThresholdPercent is { } dc && dc < EnabledDcThreshold)
        {
            _savedDcThreshold = dc;
        }
    }

    private void ApplySnapshotLocked(
        PowerSaverHardwareSnapshot snap,
        out PowerSaverPersistenceState? persistenceToNotify,
        out bool? manualPendingToNotify)
    {
        RememberThresholdIfOff(snap);
        persistenceToNotify = null;
        manualPendingToNotify = null;

        if (_enabledByShima && snap.DcThresholdPercent is { } dc && dc < EnabledDcThreshold)
        {
            _enabledByShima = false;
            _appliedDcThreshold = null;
            _savedDcThreshold = dc;
            if (_manualRestorePending)
            {
                _manualRestorePending = false;
                manualPendingToNotify = false;
            }
            persistenceToNotify = CapturePersistenceStateLocked();
            Diag.Log($"[PowerSaver] 检测到系统 DC 阈值已变为 {dc}%，自动清除 Shima 开启标记。");
        }
    }

    private uint PendingRestoreThresholdLocked()
        => _savedDcThreshold is { } s && s < EnabledDcThreshold ? s : DefaultRestoreThreshold;

    private PowerSaverPersistenceState CapturePersistenceStateLocked()
        => new(_savedDcThreshold, _enabledByShima, _appliedDcThreshold);

    private PowerSaverState BuildStateLocked(PowerSaverHardwareSnapshot snap)
        => BuildState(snap, _manualRestorePending, PendingRestoreThresholdLocked());

    private void SetManualRestorePendingState(bool pending)
    {
        bool manualChanged;
        PowerSaverState updated;
        bool stateChanged;
        bool disposed;

        lock (_gate)
        {
            disposed = _disposed;
            manualChanged = _manualRestorePending != pending;
            _manualRestorePending = pending;
            var snap = _backend.ReadSnapshot();
            updated = BuildStateLocked(snap);
            stateChanged = updated != _currentState;
            _currentState = updated;
        }

        if (!disposed)
        {
            if (manualChanged) SafeInvokeManualRestorePendingChanged(pending);
            if (stateChanged) SafeInvokeStateChanged(updated);
        }
    }

    private void MarkShimaOwnershipAndNotify(uint appliedThreshold)
    {
        PowerSaverPersistenceState persistence;
        bool manualChanged;
        bool disposed;

        lock (_gate)
        {
            disposed = _disposed;
            _enabledByShima = true;
            _appliedDcThreshold = appliedThreshold;
            manualChanged = _manualRestorePending;
            _manualRestorePending = false;
            persistence = CapturePersistenceStateLocked();
        }

        if (!disposed)
        {
            SafeInvokePersistenceStateChanged(persistence);
            if (manualChanged) SafeInvokeManualRestorePendingChanged(false);
        }
    }

    private void ClearShimaOwnershipAndNotify(uint? restoredThreshold)
    {
        PowerSaverPersistenceState? persistence = null;
        bool? manualChanged = null;
        bool disposed;

        lock (_gate)
        {
            disposed = _disposed;
            if (restoredThreshold is { } r && r < EnabledDcThreshold)
                _savedDcThreshold = r;

            if (_enabledByShima || _appliedDcThreshold is not null)
            {
                _enabledByShima = false;
                _appliedDcThreshold = null;
                persistence = CapturePersistenceStateLocked();
            }

            if (_manualRestorePending)
            {
                _manualRestorePending = false;
                manualChanged = false;
            }
        }

        if (!disposed)
        {
            if (persistence is { } p) SafeInvokePersistenceStateChanged(p);
            if (manualChanged is { } m) SafeInvokeManualRestorePendingChanged(m);
        }
    }

    private bool WaitForActiveState(bool expectedActive, out PowerSaverState settledState)
    {
        var deadline = Environment.TickCount64 + VerifyTimeoutMs;
        bool manualPending;
        uint pendingRestore;
        lock (_gate)
        {
            manualPending = _manualRestorePending;
            pendingRestore = PendingRestoreThresholdLocked();
        }

        while (true)
        {
            var snap = _backend.ReadSnapshot();
            var state = BuildState(snap, manualPending, pendingRestore);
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

    private void CommitAndNotifyFromBackend()
    {
        PowerSaverState updated;
        bool changed;
        bool disposed;
        PowerSaverPersistenceState? persistenceToNotify;
        bool? manualPendingToNotify;

        lock (_gate)
        {
            disposed = _disposed;
            var snap = _backend.ReadSnapshot();
            ApplySnapshotLocked(snap, out persistenceToNotify, out manualPendingToNotify);
            updated = BuildStateLocked(snap);
            changed = updated != _currentState;
            _currentState = updated;
        }

        if (!disposed)
        {
            if (persistenceToNotify is { } pn) SafeInvokePersistenceStateChanged(pn);
            if (manualPendingToNotify is { } mn) SafeInvokeManualRestorePendingChanged(mn);
            if (changed) SafeInvokeStateChanged(updated);
        }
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

    private void SafeInvokePersistenceStateChanged(PowerSaverPersistenceState state)
    {
        var handler = PersistenceStateChanged;
        if (handler is null) return;

        foreach (Action<PowerSaverPersistenceState> sub in handler.GetInvocationList())
        {
            try
            {
                sub(state);
            }
            catch (Exception ex)
            {
                Diag.Log($"[PowerSaver] PersistenceStateChanged 订阅者异常: {ex.GetType().Name}");
            }
        }
    }

    private void SafeInvokeManualRestorePendingChanged(bool pending)
    {
        var handler = ManualRestorePendingChanged;
        if (handler is null) return;

        foreach (Action<bool> sub in handler.GetInvocationList())
        {
            try
            {
                sub(pending);
            }
            catch (Exception ex)
            {
                Diag.Log($"[PowerSaver] ManualRestorePendingChanged 订阅者异常: {ex.GetType().Name}");
            }
        }
    }

    private static bool IsHardwareActive(PowerSaverHardwareSnapshot snap)
        => snap.SupportsWnfEnergySaver
            ? (snap.WnfEnergySaverOn || snap.LegacyBatterySaverFlag || snap.WinRtEnergySaverOn)
            : (snap.LegacyBatterySaverFlag || snap.WinRtEnergySaverOn);

    private static PowerSaverState BuildState(
        PowerSaverHardwareSnapshot snap,
        bool manualRestorePending = false,
        uint pendingRestoreThreshold = DefaultRestoreThreshold)
    {
        var isActive = IsHardwareActive(snap);
        var supportsAcToggle = snap.SupportsWnfEnergySaver;
        var canToggle = snap.SupportsWnfEnergySaver
            || (snap.HasBattery && !snap.IsOnAcPower && snap.CanWriteDcThreshold);

        string hint;
        if (manualRestorePending)
        {
            hint = Loc.Island.PowerSaverManualRestoreHint(pendingRestoreThreshold);
        }
        else if (isActive)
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
            StatusHint: hint,
            ManualRestorePending: manualRestorePending);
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
