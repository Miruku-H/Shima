using System;
using System.Threading;
using System.Threading.Tasks;
using IslandX.Contracts;
using IslandX.Core;

namespace IslandX.Providers;

internal enum EarDetectionAction
{
    None = 0,
    Pause = 1,
    Resume = 2,
}

/// <summary>
/// AirPods / Beats 入耳检测自动暂停与自动恢复 Provider。
///
/// 基于 Apple Continuity 0x07 BLE 广播的字节 5 入耳位（经 AirPodsService 2 帧防抖后），
/// 仅在本机 Windows 经典蓝牙确实连接着该耳机时生效，防止耳机连在手机上摘下误停电脑音频：
/// 1. 佩戴数下降（双耳 2→1 / 2→0 或单耳 1→0）且媒体正在播放 → 显式暂停并挂单自动恢复；
/// 2. 60 秒内重新戴回任意一只（0→1 / 1→2 / 0→2，贴近 iOS 原生手感），且期间未被用户手动恢复 → 显式恢复播放；
/// 3. 动作生效后在灵动岛右侧 Split 小圆给出 2~2.5 秒轻量反馈，不抢占主位歌词/封面。
/// </summary>
public sealed class AirPodsEarDetectionProvider : IIslandProvider, IDisposable
{
    public static readonly TimeSpan AutoResumeWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ManualResumeGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PauseToastDwell = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan ResumeToastDwell = TimeSpan.FromSeconds(2.0);

    private readonly AirPodsService _airPods;
    private readonly Func<bool> _isPlaying;
    private readonly Func<Task<bool>> _pauseAsync;
    private readonly Func<Task<bool>> _playAsync;
    private readonly Func<DateTime> _clock;
    private readonly Lock _gate = new();

    private bool _enabled = true;
    private bool _started;
    private bool _disposed;

    private int? _lastWornCount;
    private bool _pausedByAirPods;
    private DateTime _pausedAtUtc = DateTime.MinValue;
    private long _actionGeneration;
    private int _pendingPauseCount;

    private Task _actionChain = Task.CompletedTask;

    public string Id => "airpods-ear";

    public event Action<IslandActivity?>? ActivityChanged;

    public AirPodsEarDetectionProvider(AirPodsService airPods, MediaSessionProvider media)
        : this(
            airPods,
            () => media.IsCurrentlyPlaying,
            media.PauseAsync,
            media.PlayAsync,
            clock: null)
    {
    }

    internal AirPodsEarDetectionProvider(
        AirPodsService airPods,
        Func<bool> isPlaying,
        Func<Task<bool>> pauseAsync,
        Func<Task<bool>> playAsync,
        Func<DateTime>? clock = null)
    {
        _airPods = airPods;
        _isPlaying = isPlaying;
        _pauseAsync = pauseAsync;
        _playAsync = playAsync;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set
        {
            bool clearActivity = false;
            lock (_gate)
            {
                if (_enabled == value) return;
                _enabled = value;
                ResetStateLocked();
                if (value)
                {
                    SeedFromCurrentStatusLocked();
                }
                else
                {
                    clearActivity = _started;
                }
            }

            if (clearActivity)
            {
                ActivityChanged?.Invoke(null);
            }
        }
    }

    public Task StartAsync()
    {
        lock (_gate)
        {
            if (_disposed || _started) return Task.CompletedTask;
            _started = true;
            ResetStateLocked();
            SeedFromCurrentStatusLocked();
            _airPods.StatusChanged += OnAirPodsStatusChanged;
            _airPods.Disconnected += OnAirPodsDisconnected;
        }

        return Task.CompletedTask;
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            _airPods.StatusChanged -= OnAirPodsStatusChanged;
            _airPods.Disconnected -= OnAirPodsDisconnected;
            ResetStateLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_started)
            {
                _started = false;
                _airPods.StatusChanged -= OnAirPodsStatusChanged;
                _airPods.Disconnected -= OnAirPodsDisconnected;
            }
            ResetStateLocked();
        }
    }

    internal Task WaitPendingActionsAsync()
    {
        lock (_gate) return _actionChain;
    }

    /// <summary>
    /// 纯状态机推进入口（供实时回调与单元测试共用）。
    /// </summary>
    internal EarDetectionAction ProcessStatus(AirPodsStatus status, bool mediaIsPlaying, DateTime nowUtc)
    {
        lock (_gate)
        {
            return ProcessStatusLocked(status, mediaIsPlaying, nowUtc, out _);
        }
    }

    private void OnAirPodsStatusChanged(AirPodsStatus status)
    {
        bool mediaIsPlaying;
        try
        {
            mediaIsPlaying = _isPlaying();
        }
        catch
        {
            mediaIsPlaying = false;
        }

        var now = _clock();
        lock (_gate)
        {
            if (_disposed || !_started) return;
            var action = ProcessStatusLocked(status, mediaIsPlaying, now, out var actionAtUtc);
            if (action != EarDetectionAction.None)
            {
                var actionGeneration = ++_actionGeneration;
                if (action == EarDetectionAction.Pause)
                    _pendingPauseCount++;
                EnqueueMediaActionLocked(action, actionGeneration, actionAtUtc, status.DeviceName);
            }
        }
    }

    private void OnAirPodsDisconnected()
    {
        lock (_gate)
        {
            ResetStateLocked();
        }
    }

    private EarDetectionAction ProcessStatusLocked(
        AirPodsStatus status,
        bool mediaIsPlaying,
        DateTime nowUtc,
        out DateTime actionAtUtc)
    {
        actionAtUtc = nowUtc;

        if (!_enabled || !status.IsConnected)
        {
            return EarDetectionAction.None;
        }

        // 未连本机经典蓝牙时（例如耳机正连着 iPhone）重置佩戴基线，绝不操控电脑媒体
        if (!status.IsOsBluetoothConnected)
        {
            ResetStateLocked();
            return EarDetectionAction.None;
        }

        // 近场检测到多副同型号 AirPods 广播冲突（Windows 无 Apple IRK 无法区分物理归属）时，
        // 立刻静默撤防并清空基线，杜绝教室/宿舍等多人场景被旁人耳机误停或误恢复音乐
        if (status.HasNearbyBleConflict)
        {
            ResetStateLocked();
            return EarDetectionAction.None;
        }

        // 仅含系统蓝牙占位快照、尚未收到真实 BLE 入耳位时直接跳过
        if (!status.HasEarDetection)
        {
            return EarDetectionAction.None;
        }

        int wornCount = status.InEarCount;

        // 首次收到有效入耳读数时只建立基线，不触发暂停或恢复
        if (_lastWornCount is null)
        {
            _lastWornCount = wornCount;
            return EarDetectionAction.None;
        }

        // 若暂停后超过 2 秒保护窗媒体已重新在播（且无在途暂停），说明用户手动点了播放，撤销自动恢复挂单
        if (_pausedByAirPods && mediaIsPlaying && _pendingPauseCount == 0 && (nowUtc - _pausedAtUtc) > ManualResumeGrace)
        {
            _pausedByAirPods = false;
        }

        int prev = _lastWornCount.Value;
        _lastWornCount = wornCount;

        // 摘下任意一只耳机：双耳 2→1 / 2→0 或单耳 1→0
        if (wornCount < prev)
        {
            if (mediaIsPlaying)
            {
                _pausedByAirPods = true;
                _pausedAtUtc = nowUtc;
                actionAtUtc = nowUtc;
                return EarDetectionAction.Pause;
            }

            return EarDetectionAction.None;
        }

        // 重新戴回任意一只耳机（iOS 原生体验：0→1 / 1→2 / 0→2）：
        // 仅当此前由本功能自动暂停且在 60 秒窗口内；若前序暂停仍在队列/执行中（_pendingPauseCount > 0），
        // 同步放行恢复动作以抵消快摘快戴竞态，绝不出现戴回后反而被旧暂停停住的情况。
        if (wornCount > prev && _pausedByAirPods)
        {
            bool withinWindow = (nowUtc - _pausedAtUtc) <= AutoResumeWindow;
            _pausedByAirPods = false;

            if (withinWindow && (!mediaIsPlaying || _pendingPauseCount > 0))
            {
                actionAtUtc = nowUtc;
                return EarDetectionAction.Resume;
            }
        }

        return EarDetectionAction.None;
    }

    private void EnqueueMediaActionLocked(EarDetectionAction action, long actionGeneration, DateTime actionAtUtc, string deviceName)
    {
        _actionChain = _actionChain.ContinueWith(
            _ => ExecuteMediaActionAsync(action, actionGeneration, actionAtUtc, deviceName),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();
    }

    private async Task ExecuteMediaActionAsync(EarDetectionAction action, long actionGeneration, DateTime actionAtUtc, string deviceName)
    {
        bool pauseCountAccounted = false;
        try
        {
            bool isStale;
            lock (_gate)
            {
                isStale = _disposed || !_started || !_enabled || actionGeneration != _actionGeneration;
                if (isStale && action == EarDetectionAction.Pause)
                {
                    if (_pendingPauseCount > 0) _pendingPauseCount--;
                    pauseCountAccounted = true;
                }
            }
            if (isStale) return;

            if (action == EarDetectionAction.Pause)
            {
                bool paused;
                try
                {
                    paused = await _pauseAsync().ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                    {
                        if (_pendingPauseCount > 0) _pendingPauseCount--;
                        pauseCountAccounted = true;
                    }
                }

                if (!paused)
                {
                    lock (_gate)
                    {
                        if (_pausedByAirPods && _pausedAtUtc == actionAtUtc)
                        {
                            _pausedByAirPods = false;
                        }
                    }
                    return;
                }

                bool supersededAfterPause;
                lock (_gate)
                {
                    supersededAfterPause = actionGeneration != _actionGeneration;
                }
                if (supersededAfterPause) return;

                Diag.Log($"[AirPodsEar] 检测到摘下耳机 ({deviceName})，已自动暂停媒体。");
                EmitFeedback(paused: true);
            }
            else if (action == EarDetectionAction.Resume)
            {
                bool resumed = await _playAsync().ConfigureAwait(false);
                if (!resumed) return;

                Diag.Log($"[AirPodsEar] 检测到重新佩戴耳机 ({deviceName})，已自动恢复播放。");
                EmitFeedback(paused: false);
            }
        }
        catch (Exception ex)
        {
            if (action == EarDetectionAction.Pause && !pauseCountAccounted)
            {
                lock (_gate)
                {
                    if (_pendingPauseCount > 0) _pendingPauseCount--;
                }
            }
            Diag.Log($"[AirPodsEar] 执行媒体控制失败 ({action}): {ex.Message}");
        }
    }

    private void EmitFeedback(bool paused)
    {
        lock (_gate)
        {
            if (_disposed || !_started || !_enabled) return;
        }

        var activity = paused
            ? new IslandActivity
            {
                Id = "airpods-ear:paused",
                ProviderId = Id,
                Priority = ActivityPriority.High,
                Glyph = "\uE7F6",
                Title = Loc.Island.AirPodsRemovedTitle,
                Subtitle = Loc.Island.AirPodsPausedSub,
                AutoDismissAfter = PauseToastDwell,
                WantsMainSlot = false,
            }
            : new IslandActivity
            {
                Id = "airpods-ear:resumed",
                ProviderId = Id,
                Priority = ActivityPriority.High,
                Glyph = "\uE768",
                Title = Loc.Island.AirPodsWornTitle,
                Subtitle = Loc.Island.AirPodsResumedSub,
                AutoDismissAfter = ResumeToastDwell,
                WantsMainSlot = false,
            };

        ActivityChanged?.Invoke(activity);
    }

    private void SeedFromCurrentStatusLocked()
    {
        var current = _airPods.CurrentStatus;
        if (current is { IsConnected: true, HasEarDetection: true, IsOsBluetoothConnected: true, HasNearbyBleConflict: false })
        {
            _lastWornCount = current.InEarCount;
        }
    }

    private void ResetStateLocked()
    {
        _lastWornCount = null;
        _pausedByAirPods = false;
        _pausedAtUtc = DateTime.MinValue;
        _actionGeneration++;
    }
}
