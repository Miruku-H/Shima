using System.IO;
using System.Runtime.InteropServices;
using Shima.Contracts;
using Shima.Core;
using Shima.Interop;
using Windows.Media.Control;

namespace Shima.Providers.Media;

/// <summary>SMTC 时间轴与缓存曲目元数据分歧判定结果。</summary>
internal enum TimelineDivergenceDecision
{
    None = 0,
    TriggerReconcile = 1,
    QuarantineAndReconcile = 2,
}

/// <summary>延后元数据对账强度级别。</summary>
internal enum ReconcileStrength
{
    None = 0,
    Light = 1,
    Strong = 2,
}

/// <summary>
/// WASAPI 播放器音频会话有声探测器（MTA 线程安全 + 有界 PID 进程名缓存）。
/// 用于在首帧出声管道延迟自校准时核验当前发声的确实是目标音乐播放器而非系统提示音或其他应用。
/// </summary>
internal static class WasapiPlayerAudibilityProbe
{
    private static readonly object PidNameCacheLock = new();
    private static readonly Dictionary<uint, (string? Name, long ExpiresAtMs)> PidNameCache = new();
    private const long PidNameCacheValidTtlMs = 5_000;
    private const long PidNameCacheMissTtlMs = 1_500;
    private const int MaxPidNameCacheEntries = 64;
    private const int ErrorInsufficientBuffer = 122;

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICalAudioSessionControl2
    {
        void GetState(); void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam(); void Register(); void Unregister();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint processId);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICalAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float level);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICalSimpleAudioVolume
    {
        void SetMasterVolume();
        [PreserveSig] int GetMasterVolume(out float volume);
        void SetMute();
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    internal static string? TryExtractPlayerProcessName(string? sourceAppId, string? genreTag)
    {
        if (LyricsService.IsNetEaseSource(sourceAppId, genreTag))
            return "cloudmusic";
        if (string.IsNullOrWhiteSpace(sourceAppId)) return null;
        var raw = sourceAppId.Trim().Trim('"');
        if (raw.Contains('!')) return null;
        var file = Path.GetFileName(raw);
        if (string.IsNullOrWhiteSpace(file)) return null;
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return file[..^4];
        return null;
    }

    private static string? TryGetProcessNameFast(uint pid)
    {
        if (pid == 0) return null;

        var now = Environment.TickCount64;
        lock (PidNameCacheLock)
        {
            if (PidNameCache.TryGetValue(pid, out var cached) && now < cached.ExpiresAtMs)
                return cached.Name;
        }

        string? resolved = null;
        var hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var buf = new char[512];
                var len = (uint)buf.Length;
                var ok = NativeMethods.QueryFullProcessImageName(hProc, 0, buf, ref len);
                if (!ok && Marshal.GetLastWin32Error() == ErrorInsufficientBuffer)
                {
                    buf = new char[2048];
                    len = (uint)buf.Length;
                    ok = NativeMethods.QueryFullProcessImageName(hProc, 0, buf, ref len);
                }
                if (ok && len > 0)
                {
                    var stem = Path.GetFileNameWithoutExtension(buf.AsSpan(0, (int)len));
                    if (!stem.IsWhiteSpace())
                        resolved = stem.ToString();
                }
            }
            catch { }
            finally
            {
                _ = NativeMethods.CloseHandle(hProc);
            }
        }

        var ttl = resolved is not null ? PidNameCacheValidTtlMs : PidNameCacheMissTtlMs;
        var expiresAt = now + ttl;
        lock (PidNameCacheLock)
        {
            if (PidNameCache.Count >= MaxPidNameCacheEntries && !PidNameCache.ContainsKey(pid))
            {
                List<uint>? expired = null;
                foreach (var kv in PidNameCache)
                {
                    if (now >= kv.Value.ExpiresAtMs)
                    {
                        expired ??= new List<uint>();
                        expired.Add(kv.Key);
                    }
                }
                if (expired is not null)
                {
                    foreach (var k in expired) PidNameCache.Remove(k);
                }
                if (PidNameCache.Count >= MaxPidNameCacheEntries)
                    PidNameCache.Clear();
            }
            PidNameCache[pid] = (resolved, expiresAt);
        }

        return resolved;
    }

    internal static bool? IsPlayerAudioSessionAudible(string? sourceAppId, string? genreTag)
    {
        var procName = TryExtractPlayerProcessName(sourceAppId, genreTag);
        if (string.IsNullOrEmpty(procName)) return null;
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA) return null;

        AudioInterop.IMMDeviceEnumerator? devices = null;
        AudioInterop.IMMDeviceCollection? outputs = null;
        try
        {
            devices = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
            if (devices.EnumAudioEndpoints(AudioInterop.ERender, AudioInterop.DEVICE_STATE_ACTIVE, out var ptr) != 0
                || ptr == IntPtr.Zero) return null;
            try { outputs = (AudioInterop.IMMDeviceCollection)Marshal.GetObjectForIUnknown(ptr); }
            finally { Marshal.Release(ptr); }
            if (outputs.GetCount(out uint total) != 0) return null;

            for (uint i = 0; i < total; i++)
            {
                AudioInterop.IMMDevice? device = null;
                AudioInterop.IAudioSessionEnumerator? sessions = null;
                object? manager = null;
                try
                {
                    var iid = AudioInterop.IID_IAudioSessionManager2;
                    if (outputs.Item(i, out device) != 0 || device is null
                        || device.Activate(ref iid, AudioInterop.CLSCTX_ALL, IntPtr.Zero, out manager) != 0
                        || manager is not AudioInterop.IAudioSessionManager2 mgr
                        || mgr.GetSessionEnumerator(out sessions) != 0 || sessions is null
                        || sessions.GetCount(out int count) != 0) continue;

                    for (int j = 0; j < count; j++)
                    {
                        AudioInterop.IAudioSessionControl? session = null;
                        try
                        {
                            if (sessions.GetSession(j, out session) != 0 || session is null) continue;
                            if (session.GetState(out int state) != 0 || state != AudioInterop.AudioSessionStateActive) continue;
                            if (session is not ICalAudioSessionControl2 info || info.GetProcessId(out uint pid) != 0
                                || pid is 0 or > int.MaxValue) continue;

                            var sessionProcName = TryGetProcessNameFast(pid);
                            if (!string.Equals(sessionProcName, procName, StringComparison.OrdinalIgnoreCase))
                                continue;

                            if (session is ICalSimpleAudioVolume vol
                                && vol.GetMute(out bool muted) == 0
                                && vol.GetMasterVolume(out float gain) == 0
                                && session is ICalAudioMeterInformation meter
                                && meter.GetPeakValue(out float peak) == 0
                                && !muted && float.IsFinite(gain) && gain > 0f && float.IsFinite(peak) && peak > 0f)
                            {
                                return true;
                            }
                        }
                        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                        finally
                        {
                            if (session is not null && Marshal.IsComObject(session)) Marshal.ReleaseComObject(session);
                        }
                    }
                }
                catch (COMException) { }
                finally
                {
                    if (sessions is not null && Marshal.IsComObject(sessions)) Marshal.ReleaseComObject(sessions);
                    if (manager is not null && Marshal.IsComObject(manager)) Marshal.ReleaseComObject(manager);
                    if (device is not null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (outputs is not null && Marshal.IsComObject(outputs)) Marshal.ReleaseComObject(outputs);
            if (devices is not null && Marshal.IsComObject(devices)) Marshal.ReleaseComObject(devices);
        }
    }
}

/// <summary>
/// 媒体时间轴锚点、内置兜底计时器、乐观跳转、抖动阻尼平滑、疑似切歌分歧隔离与看门狗状态机。
/// 所有可变成员均由调用方在其状态锁内访问，保持零额外锁开销与 120fps 热路径零分配。
/// </summary>
internal sealed class MediaTimelineAnchorEngine
{
    private const long ReconcileTriggerMatchWindowMs = 60_000;

    // 原始缓存样本与事件序号
    public TimeSpan? CachedTimelineRaw { get; set; }
    public DateTime CachedTimelineUpdatedUtc { get; set; } = DateTime.MinValue;
    public long TimelineEventSeq { get; private set; }
    private long _lastConsumedTimelineEventSeq;

    // 无 timeline 时的内置计时器
    public long TimerLastTickMs { get; set; }
    public TimeSpan TimerElapsed { get; set; }
    public bool TimerWasPlaying { get; set; }

    // 平滑位置外推基线与防棘轮状态
    private TimeSpan _lastReportedPosition = TimeSpan.MinValue;
    private DateTime _lastReportedAtUtc = DateTime.MinValue;
    private DateTime _lastTimelineUpdatedUtc = DateTime.MinValue;
    private bool _posWasPlaying;
    private long _lastReportedTickMs;
    private long _lastTickMs;
    private long _lastUnbiasedTickMs;
    private double _lastPosPlaybackRate = 1.0;
    private double _timelineBlockedNegativeMs;
    private long _lastTimelineSampleTickMs;
    public TimeSpan? LastValidPosition { get; private set; }
    private long _lastValidPositionTickMs;

    // 主动拖动/点击进度条后的乐观锚点
    public long OptimisticSeekToken { get; private set; }
    private TimeSpan? _optimisticSeekPosition;
    private long _optimisticSeekTickMs;
    private TimeSpan? _optimisticSeekBaseRaw;
    private DateTime _optimisticSeekBaseUpdatedUtc = DateTime.MinValue;
    private bool _awaitingPostSeekTimeline;
    private long _postSeekBypassUntilTickMs;

    // 换歌驻留与上一首时间轴陈旧样本过滤状态
    public DateTimeOffset TrackChangedAt { get; set; } = DateTimeOffset.MinValue;
    private long _trackChangedTickMs;
    private DateTime _trackChangedUtc = DateTime.MinValue;
    private bool _trackSwitchFromPrevious;
    private DateTime _prevTrackTimelineUpdatedUtc = DateTime.MinValue;
    private TimeSpan? _prevTrackDuration;
    private DateTime _acceptedSwitchTimelineMinUtc = DateTime.MinValue;

    // 疑似切歌时间轴隔离、对账触发基线与曲尾/无时间轴看门狗状态
    private long _lastPastEndReconcileTickMs;
    private int _pastEndWatchdogStep;
    private long _lastNoTimelineReconcileTickMs;
    public bool QuarantineActive { get; private set; }
    private long _quarantineStartedTickMs;
    private TimeSpan? _quarantinedRaw;
    private TimeSpan? _quarantinedDuration;
    private DateTime _quarantinedUpdatedUtc = DateTime.MinValue;
    public TimeSpan? PreQuarantineDuration { get; private set; }
    private DateTime _preQuarantineTimelineUpdatedUtc = DateTime.MinValue;
    private bool _quarantineExpiredForCurrentEpisode;
    private TimeSpan? _confirmedSameTrackDuration;
    private DateTime _confirmedSameTrackUpdatedUtc = DateTime.MinValue;
    public DateTime ReconcileTriggerTimelineUpdatedUtc { get; private set; } = DateTime.MinValue;
    private TimeSpan? _reconcileTriggerDuration;
    private long _reconcileTriggerTickMs;
    public DateTime PrevSwitchBaselineTimelineUpdatedUtc { get; private set; } = DateTime.MinValue;
    public TimeSpan? PrevSwitchBaselineDuration { get; private set; }

    public void IncrementTimelineEventSeq() => TimelineEventSeq++;

    public bool IsExplicitSeekActive(long nowTick)
        => _optimisticSeekPosition is not null
            || (_awaitingPostSeekTimeline && nowTick <= _postSeekBypassUntilTickMs);

    public DateTime GetRawPrevTimelineUpdatedUtc()
        => _lastTimelineUpdatedUtc != DateTime.MinValue ? _lastTimelineUpdatedUtc : CachedTimelineUpdatedUtc;

    public DateTime GetEffectivePrevTimelineUpdatedUtc()
        => PrevSwitchBaselineTimelineUpdatedUtc != DateTime.MinValue
            ? PrevSwitchBaselineTimelineUpdatedUtc
            : GetRawPrevTimelineUpdatedUtc();

    public bool IsStalePreSwitchSample(
        DateTime tlUpdatedUtc,
        long nowTick,
        TimeSpan? sampleRaw,
        TimeSpan? sampleDuration)
    {
        var matchedPreDelivered = _acceptedSwitchTimelineMinUtc.Year >= 2020
            && tlUpdatedUtc.Year >= 2020
            && tlUpdatedUtc >= _acceptedSwitchTimelineMinUtc;
        return LyricsTimingCalibrator.IsStalePreSwitchTimeline(
            _trackSwitchFromPrevious,
            _trackChangedUtc,
            _trackChangedTickMs,
            _prevTrackTimelineUpdatedUtc,
            tlUpdatedUtc,
            nowTick,
            sampleRaw: sampleRaw,
            prevTrackDuration: _prevTrackDuration,
            sampleDuration: sampleDuration,
            timelineMatchedPreDeliveredSwitch: matchedPreDelivered);
    }

    public long AllocateOptimisticSeekToken() => ++OptimisticSeekToken;

    public void SetOptimisticSeek(
        TimeSpan clampedPosition,
        long nowTick,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc)
    {
        _optimisticSeekPosition = clampedPosition;
        _optimisticSeekTickMs = nowTick;
        _optimisticSeekBaseRaw = baseRaw;
        _optimisticSeekBaseUpdatedUtc = baseUpdatedUtc;
    }

    public void ClearOptimisticSeek()
    {
        _optimisticSeekPosition = null;
        _optimisticSeekTickMs = 0;
        _optimisticSeekBaseRaw = null;
        _optimisticSeekBaseUpdatedUtc = DateTime.MinValue;
    }

    public void CommitSeekBaseline(
        TimeSpan clamped,
        long nowTick,
        DateTime nowUtc,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc)
    {
        ClearDivergenceAndQuarantine();
        _lastReportedPosition = clamped;
        _lastReportedAtUtc = nowUtc;
        _lastReportedTickMs = nowTick;
        LastValidPosition = clamped;
        _lastValidPositionTickMs = nowTick;
        TimerElapsed = clamped;
        TimerLastTickMs = TimerWasPlaying ? nowTick : 0;
        _timelineBlockedNegativeMs = 0;
        _awaitingPostSeekTimeline = true;
        _postSeekBypassUntilTickMs = nowTick + LyricsTimingCalibrator.OptimisticSeekHoldMs + 1500;
        SetOptimisticSeek(clamped, nowTick, baseRaw, baseUpdatedUtc);
    }

    public void ClearForFallbackSilenceOrActive(long sampleTick, TimeSpan? cachedDuration)
    {
        CachedTimelineRaw = null;
        CachedTimelineUpdatedUtc = DateTime.MinValue;
        AdvanceFallbackTimer(isPlaying: false, sampleTick, osSleepMs: 0, playbackRate: 1.0, cachedDuration);
        LastValidPosition = null;
        _lastValidPositionTickMs = 0;
        _posWasPlaying = false;
        ClearOptimisticSeek();
    }

    public void ClearDivergenceAndQuarantine()
    {
        _lastPastEndReconcileTickMs = 0;
        _pastEndWatchdogStep = 0;
        _lastNoTimelineReconcileTickMs = 0;
        QuarantineActive = false;
        _quarantineStartedTickMs = 0;
        _quarantinedRaw = null;
        _quarantinedDuration = null;
        _quarantinedUpdatedUtc = DateTime.MinValue;
        PreQuarantineDuration = null;
        _preQuarantineTimelineUpdatedUtc = DateTime.MinValue;
        _quarantineExpiredForCurrentEpisode = false;
        _confirmedSameTrackDuration = null;
        _confirmedSameTrackUpdatedUtc = DateTime.MinValue;
        ReconcileTriggerTimelineUpdatedUtc = DateTime.MinValue;
        _reconcileTriggerDuration = null;
        _reconcileTriggerTickMs = 0;
        PrevSwitchBaselineTimelineUpdatedUtc = DateTime.MinValue;
        PrevSwitchBaselineDuration = null;
    }

    public void ResetForSessionChange(bool clearTrackTiming)
    {
        if (clearTrackTiming)
        {
            TimerElapsed = TimeSpan.Zero;
            TimerLastTickMs = 0;
            TimerWasPlaying = false;
            TrackChangedAt = DateTimeOffset.MinValue;
            _trackChangedTickMs = 0;
            _trackChangedUtc = DateTime.MinValue;
            _trackSwitchFromPrevious = false;
            _prevTrackTimelineUpdatedUtc = DateTime.MinValue;
            _prevTrackDuration = null;
            _acceptedSwitchTimelineMinUtc = DateTime.MinValue;
        }

        CachedTimelineRaw = null;
        CachedTimelineUpdatedUtc = DateTime.MinValue;
        _lastReportedPosition = TimeSpan.MinValue;
        _lastReportedAtUtc = DateTime.MinValue;
        _lastTimelineUpdatedUtc = DateTime.MinValue;
        _posWasPlaying = false;
        _lastReportedTickMs = 0;
        _lastTickMs = 0;
        _lastUnbiasedTickMs = 0;
        _lastPosPlaybackRate = 1.0;
        _timelineBlockedNegativeMs = 0;
        _lastTimelineSampleTickMs = 0;
        _lastConsumedTimelineEventSeq = TimelineEventSeq;
        LastValidPosition = null;
        _lastValidPositionTickMs = 0;
        _awaitingPostSeekTimeline = false;
        _postSeekBypassUntilTickMs = 0;
        ClearDivergenceAndQuarantine();
        ClearOptimisticSeek();
    }

    public void ClearAcceptedSwitchTimelineMinUtc()
        => _acceptedSwitchTimelineMinUtc = DateTime.MinValue;

    public void RecordTrackSwitch(
        bool hadPreviousTrack,
        DateTime nowUtc,
        long nowTick,
        DateTime prevTimelineUpdatedUtc,
        TimeSpan? prevDuration,
        bool matchedPreDeliveredSwitch,
        DateTime acceptedSwitchMinUtc,
        bool isPlayingNow)
    {
        TimerElapsed = TimeSpan.Zero;
        TimerLastTickMs = 0;
        TimerWasPlaying = false;
        TrackChangedAt = DateTimeOffset.Now;   // 歌名驻留从此刻起算
        _trackChangedTickMs = nowTick;
        _trackChangedUtc = nowUtc;
        _trackSwitchFromPrevious = hadPreviousTrack;
        _prevTrackTimelineUpdatedUtc = prevTimelineUpdatedUtc;
        _prevTrackDuration = prevDuration;

        ResetForSessionChange(clearTrackTiming: false);
        _acceptedSwitchTimelineMinUtc = matchedPreDeliveredSwitch ? acceptedSwitchMinUtc : DateTime.MinValue;

        if (isPlayingNow)
        {
            TimerWasPlaying = true;
            TimerLastTickMs = nowTick;
        }
    }

    public void ResetPauseWatchdogs()
    {
        _pastEndWatchdogStep = 0;
        _lastPastEndReconcileTickMs = 0;
        _lastNoTimelineReconcileTickMs = 0;
    }

    public void ResetNoTimelineWatchdog() => _lastNoTimelineReconcileTickMs = 0;

    public bool CheckNoTimelineReconcileDue(long nowTick)
    {
        if (_lastNoTimelineReconcileTickMs == 0)
        {
            _lastNoTimelineReconcileTickMs = nowTick;
            return false;
        }
        if (nowTick < _lastNoTimelineReconcileTickMs
            || nowTick - _lastNoTimelineReconcileTickMs >= LyricsTimingCalibrator.NoTimelineReconcileIntervalMs)
        {
            _lastNoTimelineReconcileTickMs = nowTick;
            return true;
        }
        return false;
    }

    public long SampleOsSleepGap(long nowTick, long nowUnbiased)
    {
        var prevTick = _lastTickMs;
        var prevUnbiased = _lastUnbiasedTickMs;
        _lastTickMs = nowTick;
        _lastUnbiasedTickMs = nowUnbiased;

        if (prevTick <= 0 || prevUnbiased <= 0) return 0;
        var tickGap = nowTick - prevTick;
        var unbiasedGap = nowUnbiased - prevUnbiased;
        return LyricsTimingCalibrator.ComputeOsSleepGapMs(tickGap, unbiasedGap);
    }

    /// <summary>
    /// 维护内置计时器。每次发布都要调 —— 它靠"上一次是不是在播"来识别暂停与恢复，
    /// 仅扣除真实 OS 休眠时长（由无偏中断时钟识别），不会在全屏/视觉挂起 &gt;30s 时丢掉后台播放时长。
    /// </summary>
    public void AdvanceFallbackTimer(
        bool isPlaying,
        long nowTick,
        long osSleepMs,
        double playbackRate,
        TimeSpan? cachedDuration)
    {
        if (isPlaying)
        {
            if (!TimerWasPlaying || TimerLastTickMs == 0)
            {
                TimerLastTickMs = nowTick;
            }
            else
            {
                var rawDeltaMs = nowTick - TimerLastTickMs;
                var awakeDeltaMs = Math.Max(0L, rawDeltaMs - Math.Max(0L, osSleepMs));
                if (awakeDeltaMs > 0)
                {
                    var scaledMs = awakeDeltaMs * LyricsTimingCalibrator.NormalizePlaybackRate(playbackRate);
                    TimerElapsed += TimeSpan.FromMilliseconds(scaledMs);
                    if (cachedDuration is { } dur && dur > TimeSpan.Zero && TimerElapsed > dur)
                        TimerElapsed = dur;
                }
                TimerLastTickMs = nowTick;
            }
        }
        else
        {
            TimerLastTickMs = 0;
        }

        TimerWasPlaying = isPlaying;
    }

    public TimeSpan InterpolateSnapshotPosition(
        TimeSpan? raw,
        DateTime tlUpdatedUtc,
        bool isPlaying,
        TimeSpan effectiveDuration,
        DateTime nowUtc,
        long nowTick,
        double playbackRate)
    {
        return LyricsTimingCalibrator.InterpolateTimelinePosition(
            raw,
            effectiveDuration,
            tlUpdatedUtc,
            isPlaying,
            _lastReportedPosition,
            _lastReportedAtUtc,
            _lastTimelineUpdatedUtc,
            _lastReportedTickMs,
            _posWasPlaying,
            LastValidPosition,
            _lastValidPositionTickMs,
            _optimisticSeekPosition,
            _optimisticSeekTickMs,
            _optimisticSeekBaseRaw,
            _optimisticSeekBaseUpdatedUtc,
            nowUtc,
            nowTick,
            playbackRate);
    }

    public TimelineDivergenceDecision EvaluateTimelineUpdateDivergence(
        TimeSpan? newRaw,
        TimeSpan? newDuration,
        DateTime tlUpdatedUtc,
        long nowTick,
        bool cachedSessionPlaying,
        bool cachedHasRealTitle,
        bool metadataRefreshFailedPending,
        bool metadataRefreshInFlight,
        TimeSpan? baselineDuration)
    {
        if (QuarantineActive)
        {
            if (!cachedSessionPlaying)
                return TimelineDivergenceDecision.None;
            var maxQuarantineMs = (metadataRefreshFailedPending || metadataRefreshInFlight)
                ? LyricsTimingCalibrator.SuspectedSwitchQuarantineExtendedMs
                : LyricsTimingCalibrator.SuspectedSwitchQuarantineMs;
            if (nowTick >= _quarantineStartedTickMs && nowTick - _quarantineStartedTickMs < maxQuarantineMs)
                return TimelineDivergenceDecision.QuarantineAndReconcile;
            return TimelineDivergenceDecision.None;
        }

        if (_quarantineExpiredForCurrentEpisode)
        {
            if (newDuration is { } nd && _quarantinedDuration is { } qd
                && RecentMediaStore.DurationChanged(qd.TotalSeconds, nd.TotalSeconds))
            {
                _quarantineExpiredForCurrentEpisode = false;
            }
            else
            {
                return TimelineDivergenceDecision.None;
            }
        }

        var hasSeekBypass = IsExplicitSeekActive(nowTick);
        var validUpdated = tlUpdatedUtc.Year >= 2020;
        var isConfirmedSame = IsConfirmedSameTrackSample(newDuration, tlUpdatedUtc, validUpdated);
        var sampleChanged = newRaw is null
            || _lastReportedPosition == TimeSpan.MinValue
            || newRaw.Value != _lastReportedPosition
            || (validUpdated && tlUpdatedUtc != _lastTimelineUpdatedUtc);

        return LyricsTimingCalibrator.DetectTimelineMetadataDivergence(
            cachedHasRealTitle,
            cachedSessionPlaying,
            hasSeekBypass,
            metadataRefreshFailedPending,
            baselineDuration,
            LastValidPosition,
            newRaw,
            newDuration,
            sampleChanged,
            forceFreshSample: true,
            isConfirmedSame);
    }

    public bool IsConfirmedSameTrackSample(TimeSpan? sampleDuration, DateTime sampleUpdatedUtc, bool validUpdated)
    {
        if (_confirmedSameTrackDuration is not { } confirmedDur)
            return false;
        if (sampleDuration is { } sd && sd > TimeSpan.Zero
            && RecentMediaStore.DurationChanged(confirmedDur.TotalSeconds, sd.TotalSeconds))
        {
            return false;
        }
        return _confirmedSameTrackUpdatedUtc == DateTime.MinValue
            || (validUpdated && sampleUpdatedUtc == _confirmedSameTrackUpdatedUtc);
    }

    public void EnterOrUpdateQuarantine(
        TimeSpan? sampleRaw,
        TimeSpan? sampleDuration,
        DateTime sampleUpdatedUtc,
        long nowTick,
        TimeSpan? baselineDuration)
    {
        if (!QuarantineActive)
        {
            PreQuarantineDuration = baselineDuration;
            _preQuarantineTimelineUpdatedUtc = GetRawPrevTimelineUpdatedUtc();
            if (PrevSwitchBaselineDuration is null)
                PrevSwitchBaselineDuration = PreQuarantineDuration;
            if (PrevSwitchBaselineTimelineUpdatedUtc == DateTime.MinValue)
                PrevSwitchBaselineTimelineUpdatedUtc = _preQuarantineTimelineUpdatedUtc;
            QuarantineActive = true;
            _quarantineStartedTickMs = nowTick;
        }

        _quarantinedRaw = sampleRaw;
        if (sampleDuration is { } sd && sd > TimeSpan.Zero)
        {
            _quarantinedDuration = sd;
            _reconcileTriggerDuration = sd;
        }
        if (sampleUpdatedUtc.Year >= 2020)
        {
            _quarantinedUpdatedUtc = sampleUpdatedUtc;
            ReconcileTriggerTimelineUpdatedUtc = sampleUpdatedUtc;
        }
        _reconcileTriggerTickMs = nowTick;
    }

    public void RecordReconcileTrigger(
        TimeSpan? sampleDuration,
        DateTime sampleUpdatedUtc,
        long nowTick,
        TimeSpan? baselineDuration)
    {
        if (PrevSwitchBaselineTimelineUpdatedUtc == DateTime.MinValue)
            PrevSwitchBaselineTimelineUpdatedUtc = GetRawPrevTimelineUpdatedUtc();
        if (PrevSwitchBaselineDuration is null)
            PrevSwitchBaselineDuration = baselineDuration;
        if (sampleUpdatedUtc.Year >= 2020)
            ReconcileTriggerTimelineUpdatedUtc = sampleUpdatedUtc;
        if (sampleDuration is { } sd && sd > TimeSpan.Zero)
            _reconcileTriggerDuration = sd;
        _reconcileTriggerTickMs = nowTick;
    }

    public bool MatchesPreDeliveredSwitchTimeline(
        DateTime sampleUpdatedUtc,
        TimeSpan? sampleDuration,
        long nowTick,
        out DateTime acceptedMinUtc)
    {
        acceptedMinUtc = DateTime.MinValue;
        var hasValidSample = sampleUpdatedUtc.Year >= 2020;

        if (QuarantineActive)
        {
            if (hasValidSample && _quarantinedUpdatedUtc.Year >= 2020 && sampleUpdatedUtc >= _quarantinedUpdatedUtc)
            {
                acceptedMinUtc = _quarantinedUpdatedUtc;
                return true;
            }
            if (sampleDuration is { } sd && sd > TimeSpan.Zero
                && _quarantinedDuration is { } qd && qd > TimeSpan.Zero
                && !RecentMediaStore.DurationChanged(qd.TotalSeconds, sd.TotalSeconds))
            {
                acceptedMinUtc = hasValidSample ? sampleUpdatedUtc : _quarantinedUpdatedUtc;
                return true;
            }
        }

        if (ReconcileTriggerTimelineUpdatedUtc.Year >= 2020
            && hasValidSample
            && sampleUpdatedUtc >= ReconcileTriggerTimelineUpdatedUtc
            && _reconcileTriggerTickMs > 0
            && nowTick >= _reconcileTriggerTickMs
            && nowTick - _reconcileTriggerTickMs <= ReconcileTriggerMatchWindowMs)
        {
            acceptedMinUtc = ReconcileTriggerTimelineUpdatedUtc;
            return true;
        }

        return false;
    }

    /// <summary>全部延后对账探针确认曲目未变：解除隔离并记下已确认样本，防止反复隔离同一变化。</summary>
    public bool CompleteConfirmedSameTrackReconcile(TimeSpan? cachedDuration)
    {
        var wasQuarantined = QuarantineActive;
        _confirmedSameTrackDuration = _quarantinedDuration ?? _reconcileTriggerDuration ?? cachedDuration;
        _confirmedSameTrackUpdatedUtc = _quarantinedUpdatedUtc != DateTime.MinValue
            ? _quarantinedUpdatedUtc
            : ReconcileTriggerTimelineUpdatedUtc;
        QuarantineActive = false;
        _quarantineExpiredForCurrentEpisode = false;
        _quarantinedRaw = null;
        _quarantinedDuration = null;
        _quarantinedUpdatedUtc = DateTime.MinValue;
        PreQuarantineDuration = null;
        _preQuarantineTimelineUpdatedUtc = DateTime.MinValue;
        return wasQuarantined;
    }

    /// <summary>
    /// 实时播放位置与总时长推算（含 OS 休眠扣除、乐观 seek 锚点、切歌陈旧时间轴拦截、疑似切歌隔离、防棘轮阻尼及曲尾看门狗）。
    /// </summary>
    public (TimeSpan? Position, TimeSpan? Duration) ComputePosition(
        TimeSpan? rawOpt,
        TimeSpan? tlDurOpt,
        DateTime tlUpdatedOpt,
        bool isPlaying,
        double playbackRate,
        DateTime nowUtc,
        long nowTick,
        long osSleepMs,
        bool cachedHasRealTitle,
        TimeSpan? cachedDuration,
        TimeSpan? committedDuration,
        bool metadataRefreshFailedPending,
        bool metadataRefreshInFlight,
        out TimelineDivergenceDecision divergenceToReconcile,
        out bool pastEndWatchdogDue,
        out bool quarantined,
        bool appleMusic = false)
    {
        divergenceToReconcile = TimelineDivergenceDecision.None;
        pastEndWatchdogDue = false;
        quarantined = false;

        var rate = LyricsTimingCalibrator.NormalizePlaybackRate(playbackRate);
        var freshTimelineEvent = TimelineEventSeq != _lastConsumedTimelineEventSeq;
        _lastConsumedTimelineEventSeq = TimelineEventSeq;

        // 仅扣除真实 OS 休眠时长（由 QueryUnbiasedInterruptTime 区分），绝不误扣全屏隐藏/息屏等视觉挂起期间的真实播放
        if (_posWasPlaying && osSleepMs > 0 && _lastReportedTickMs > 0)
        {
            _lastReportedTickMs += osSleepMs;
            if (_lastReportedAtUtc != DateTime.MinValue)
                _lastReportedAtUtc = _lastReportedAtUtc.AddMilliseconds(osSleepMs);
        }

        if (_optimisticSeekPosition is not null)
        {
            var dur = tlDurOpt ?? cachedDuration;
            if (LyricsTimingCalibrator.TryComputeOptimisticSeekPosition(
                rawOpt,
                dur,
                tlUpdatedOpt,
                isPlaying,
                _optimisticSeekPosition,
                _optimisticSeekTickMs,
                _optimisticSeekBaseRaw,
                _optimisticSeekBaseUpdatedUtc,
                nowTick,
                rate) is { } optPos)
            {
                LastValidPosition = optPos;
                _lastValidPositionTickMs = nowTick;
                TimerElapsed = optPos;
                _posWasPlaying = isPlaying;
                _lastPosPlaybackRate = rate;
                return (optPos, dur);
            }

            ClearOptimisticSeek();
        }

        if (rawOpt is { } raw && tlDurOpt is { } duration && duration > TimeSpan.Zero)
        {
            var inTitleHold = _trackChangedTickMs > 0 && nowTick >= _trackChangedTickMs
                && nowTick - _trackChangedTickMs < LyricsTimingCalibrator.TitleHoldMs;
            var postSeekBypass = _awaitingPostSeekTimeline && nowTick <= _postSeekBypassUntilTickMs;
            if (_awaitingPostSeekTimeline && nowTick > _postSeekBypassUntilTickMs)
                _awaitingPostSeekTimeline = false;

            var validUpdated = tlUpdatedOpt.Year >= 2020;
            var hasPrev = _lastReportedPosition != TimeSpan.MinValue && _lastReportedTickMs != 0;
            if (!hasPrev && _trackSwitchFromPrevious)
            {
                if (IsStalePreSwitchSample(tlUpdatedOpt, nowTick, raw, duration))
                {
                    _posWasPlaying = isPlaying;
                    _lastPosPlaybackRate = rate;
                    return (null, null);
                }
                _trackSwitchFromPrevious = false;
                _acceptedSwitchTimelineMinUtc = DateTime.MinValue;
            }

            var sampleChanged = !hasPrev || raw != _lastReportedPosition
                || (validUpdated && tlUpdatedOpt != _lastTimelineUpdatedUtc);
            var baselineDur = committedDuration ?? cachedDuration;

            // 检查是否处于疑似未刷新切歌的时间轴隔离窗口（防止旧歌退回 00:00 重唱前段歌词）
            if (QuarantineActive)
            {
                if (!isPlaying)
                {
                    QuarantineActive = false;
                    _quarantineExpiredForCurrentEpisode = false;
                }
                else
                {
                    var maxQuarantineMs = (metadataRefreshFailedPending || metadataRefreshInFlight)
                        ? LyricsTimingCalibrator.SuspectedSwitchQuarantineExtendedMs
                        : LyricsTimingCalibrator.SuspectedSwitchQuarantineMs;
                    if (nowTick >= _quarantineStartedTickMs && nowTick - _quarantineStartedTickMs < maxQuarantineMs)
                    {
                        EnterOrUpdateQuarantine(raw, duration, tlUpdatedOpt, nowTick, baselineDur);
                        quarantined = true;
                        divergenceToReconcile = TimelineDivergenceDecision.QuarantineAndReconcile;
                        _posWasPlaying = isPlaying;
                        _lastPosPlaybackRate = rate;
                        var holdDur = PreQuarantineDuration ?? committedDuration ?? cachedDuration ?? duration;
                        var holdPos = LyricsTimingCalibrator.ClampPosition(LastValidPosition ?? TimerElapsed, holdDur);
                        return (holdPos, holdDur);
                    }

                    // 隔离期届满：解除视觉冻结防死锁，但保留对账触发时间戳与旧曲基线，供后续切歌落地时直接采信新曲时间轴
                    QuarantineActive = false;
                    _quarantineExpiredForCurrentEpisode = true;
                    if (validUpdated && (ReconcileTriggerTimelineUpdatedUtc == DateTime.MinValue
                        || tlUpdatedOpt > ReconcileTriggerTimelineUpdatedUtc))
                    {
                        ReconcileTriggerTimelineUpdatedUtc = tlUpdatedOpt;
                    }
                    _reconcileTriggerDuration = duration;
                    _reconcileTriggerTickMs = nowTick;
                }
            }
            else
            {
                if (_quarantineExpiredForCurrentEpisode
                    && _quarantinedDuration is { } qd
                    && RecentMediaStore.DurationChanged(qd.TotalSeconds, duration.TotalSeconds))
                {
                    _quarantineExpiredForCurrentEpisode = false;
                }

                if (!_quarantineExpiredForCurrentEpisode)
                {
                    var isConfirmedSame = IsConfirmedSameTrackSample(duration, tlUpdatedOpt, validUpdated);
                    var div = LyricsTimingCalibrator.DetectTimelineMetadataDivergence(
                        cachedHasRealTitle,
                        isPlaying,
                        postSeekBypass,
                        metadataRefreshFailedPending,
                        baselineDur,
                        LastValidPosition,
                        raw,
                        duration,
                        sampleChanged,
                        freshTimelineEvent,
                        isConfirmedSame);

                    if (div == TimelineDivergenceDecision.QuarantineAndReconcile)
                    {
                        EnterOrUpdateQuarantine(raw, duration, tlUpdatedOpt, nowTick, baselineDur);
                        quarantined = true;
                        divergenceToReconcile = div;
                        _posWasPlaying = isPlaying;
                        _lastPosPlaybackRate = rate;
                        var holdDur = PreQuarantineDuration ?? committedDuration ?? cachedDuration ?? duration;
                        var holdPos = LyricsTimingCalibrator.ClampPosition(LastValidPosition ?? TimerElapsed, holdDur);
                        return (holdPos, holdDur);
                    }

                    if (div == TimelineDivergenceDecision.TriggerReconcile)
                    {
                        RecordReconcileTrigger(duration, tlUpdatedOpt, nowTick, baselineDur);
                        divergenceToReconcile = div;
                    }
                }
            }

            var (pos, dur) = LyricsTimingCalibrator.AdvanceTimelinePosition(
                raw,
                duration,
                isPlaying,
                tlUpdatedOpt,
                nowUtc,
                nowTick,
                ref _lastReportedPosition,
                ref _lastReportedAtUtc,
                ref _lastTimelineUpdatedUtc,
                ref _lastReportedTickMs,
                ref _posWasPlaying,
                ref _timelineBlockedNegativeMs,
                ref _lastTimelineSampleTickMs,
                LastValidPosition,
                playbackRate: rate,
                prevPlaybackRate: _lastPosPlaybackRate,
                bypassJitterDamping: inTitleHold || postSeekBypass,
                forceFreshSample: freshTimelineEvent,
                appleMusic: appleMusic && osSleepMs == 0);

            _lastPosPlaybackRate = rate;
            if (postSeekBypass && sampleChanged)
                _awaitingPostSeekTimeline = false;

            if (pos is { } validPos)
            {
                LastValidPosition = validPos;
                _lastValidPositionTickMs = nowTick;
                TimerElapsed = validPos;   // 实时同步计时器基线，杜绝回落时产生时钟跳跃
            }

            if (isPlaying && dur is { } activeDur && activeDur > TimeSpan.Zero)
            {
                var unclampedMs = _lastReportedPosition.TotalMilliseconds
                    + Math.Max(0.0, (nowTick - _lastReportedTickMs) * rate);
                if (LyricsTimingCalibrator.ShouldTriggerPastEndWatchdog(
                    isPlaying, activeDur, unclampedMs, nowTick, _lastPastEndReconcileTickMs, _pastEndWatchdogStep))
                {
                    _lastPastEndReconcileTickMs = nowTick;
                    _pastEndWatchdogStep++;
                    pastEndWatchdogDue = true;
                }
                else if (unclampedMs < activeDur.TotalMilliseconds + LyricsTimingCalibrator.PastEndWatchdogThresholdMs)
                {
                    _lastPastEndReconcileTickMs = 0;
                    _pastEndWatchdogStep = 0;
                }
            }

            return (pos, dur);
        }

        _posWasPlaying = isPlaying;
        _lastPosPlaybackRate = rate;

        // 容错与平滑过渡：若刚刚还在有效播放（3 秒内），继续沿着上一次有效位置按当前倍速外推
        if (isPlaying && LastValidPosition is { } lastPos && _lastValidPositionTickMs > 0)
        {
            var graceMs = nowTick - _lastValidPositionTickMs;
            if (graceMs >= 0 && graceMs < 3000)
            {
                var smooth = lastPos + TimeSpan.FromMilliseconds(graceMs * rate);
                if (cachedDuration is { } dSmooth && dSmooth > TimeSpan.Zero && smooth > dSmooth)
                    smooth = dSmooth;
                TimerElapsed = smooth;
                return (smooth, null);
            }
        }

        // 宽限期过期（或暂停）：清空 LastValidPosition，使歌词查询回落到 TimerElapsed
        LastValidPosition = null;
        _lastValidPositionTickMs = 0;
        return (null, null);
    }
}

/// <summary>
/// 元数据超时重试与时间轴分歧延后对账调度器（负责有界退避、代际防重入与 CTS 锁外安全释放）。
/// </summary>
internal sealed class MetadataReconcileScheduler
{
    public bool MetadataRefreshFailedPending { get; set; }
    public bool MetadataRefreshInFlight { get; set; }
    public int MetadataRetryAttempt { get; set; }
    public long ReconcileGeneration { get; private set; }
    public ReconcileStrength ActiveReconcileStrength { get; private set; }

    private long _reconcileRunId;
    private long _lastMetadataReconcileKickTickMs;
    private CancellationTokenSource? _metadataRetryCts;
    private CancellationTokenSource? _reconcileFollowupCts;

    public void BumpGenerationLocked() => ReconcileGeneration++;

    public void ClearFailureStateLocked()
    {
        MetadataRefreshFailedPending = false;
        MetadataRetryAttempt = 0;
    }

    public void ClearStrengthAndCooldownLocked()
    {
        ActiveReconcileStrength = ReconcileStrength.None;
        _lastMetadataReconcileKickTickMs = 0;
    }

    public bool TryCancelFollowupOnPauseLocked()
    {
        if (ActiveReconcileStrength == ReconcileStrength.None)
            return false;
        ReconcileGeneration++;
        ActiveReconcileStrength = ReconcileStrength.None;
        return true;
    }

    public void CancelMetadataRetry()
    {
        var cts = Interlocked.Exchange(ref _metadataRetryCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    public void CancelReconcileFollowup(object stateLock)
    {
        var cts = Interlocked.Exchange(ref _reconcileFollowupCts, null);
        lock (stateLock)
        {
            ActiveReconcileStrength = ReconcileStrength.None;
        }
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    public void TriggerReconcile(
        object stateLock,
        Func<bool> isDisposed,
        Func<bool> sessionMatchesLocked,
        Func<bool> isPlayingLocked,
        bool isSynthetic,
        bool hasTestRefreshProbe,
        ReconcileStrength strength,
        TimelineDivergenceDecision kind,
        long nowTick,
        int[]? strongDelaysOverride,
        int[]? lightDelaysOverride,
        Action<TimelineDivergenceDecision>? onTriggeredForTest,
        Func<bool, Task> refreshAsync,
        Func<bool> onFollowupCompletedAllStepsLocked,
        Action scheduleRepublish)
    {
        if (isDisposed()) return;

        bool shouldKickImmediate = false;
        bool shouldStartFollowup = false;
        long expectedGen = 0;
        long runId = 0;

        lock (stateLock)
        {
            if (isDisposed() || !sessionMatchesLocked())
                return;

            var alreadyRunningAtLeast = ActiveReconcileStrength >= strength
                && Volatile.Read(ref _reconcileFollowupCts) is not null;
            if (alreadyRunningAtLeast)
                return;

            var upgrading = strength > ActiveReconcileStrength;
            var cooldownPassed = _lastMetadataReconcileKickTickMs == 0
                || nowTick < _lastMetadataReconcileKickTickMs
                || nowTick - _lastMetadataReconcileKickTickMs >= LyricsTimingCalibrator.MetadataReconcileCooldownMs;

            if (!upgrading && !cooldownPassed)
                return;

            _lastMetadataReconcileKickTickMs = nowTick;
            ActiveReconcileStrength = strength;
            expectedGen = ReconcileGeneration;
            runId = ++_reconcileRunId;
            shouldKickImmediate = true;
            shouldStartFollowup = !isSynthetic || hasTestRefreshProbe;
        }

        if (!shouldKickImmediate) return;

        onTriggeredForTest?.Invoke(kind);

        if (isSynthetic && !hasTestRefreshProbe)
            return;

        _ = refreshAsync(true);

        if (!shouldStartFollowup || isDisposed())
            return;

        var delays = strength == ReconcileStrength.Strong
            ? (strongDelaysOverride ?? LyricsTimingCalibrator.StrongReconcileDelaysMs)
            : (lightDelaysOverride ?? LyricsTimingCalibrator.LightReconcileDelaysMs);
        if (delays.Length == 0)
            return;

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _reconcileFollowupCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        bool stillValidAfterInstall;
        lock (stateLock)
        {
            stillValidAfterInstall = !isDisposed()
                && expectedGen == ReconcileGeneration
                && runId == _reconcileRunId
                && sessionMatchesLocked();
        }
        if (!stillValidAfterInstall)
        {
            CancelReconcileFollowup(stateLock);
            return;
        }

        RunReconcileFollowupAsync(
            stateLock,
            isDisposed,
            sessionMatchesLocked,
            isPlayingLocked,
            isSynthetic,
            expectedGen,
            runId,
            delays,
            refreshAsync,
            onFollowupCompletedAllStepsLocked,
            scheduleRepublish,
            cts.Token).SafeFireAndForget("Media.ReconcileFollowup");
    }

    private async Task RunReconcileFollowupAsync(
        object stateLock,
        Func<bool> isDisposed,
        Func<bool> sessionMatchesLocked,
        Func<bool> isPlayingLocked,
        bool isSynthetic,
        long expectedGen,
        long runId,
        int[] delays,
        Func<bool, Task> refreshAsync,
        Func<bool> onFollowupCompletedAllStepsLocked,
        Action scheduleRepublish,
        CancellationToken ct)
    {
        var completedAllSteps = false;
        try
        {
            foreach (var delayMs in delays)
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);

                if (isDisposed() || ct.IsCancellationRequested)
                    return;

                bool stillRelevant;
                lock (stateLock)
                {
                    stillRelevant = !isDisposed()
                        && expectedGen == ReconcileGeneration
                        && runId == _reconcileRunId
                        && sessionMatchesLocked()
                        && isPlayingLocked();
                }
                if (!stillRelevant)
                    return;

                await refreshAsync(true).ConfigureAwait(false);

                lock (stateLock)
                {
                    if (isDisposed() || expectedGen != ReconcileGeneration || runId != _reconcileRunId)
                        return;
                }
            }

            completedAllSteps = true;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            var shouldRepublish = false;
            lock (stateLock)
            {
                if (runId == _reconcileRunId)
                {
                    ActiveReconcileStrength = ReconcileStrength.None;
                    if (completedAllSteps && !isDisposed() && expectedGen == ReconcileGeneration)
                    {
                        shouldRepublish = onFollowupCompletedAllStepsLocked();
                    }
                }
            }

            if (shouldRepublish && !isDisposed() && !isSynthetic)
                scheduleRepublish();
        }
    }

    public void HandleMetadataRefreshFailure(
        object stateLock,
        Func<bool> isDisposed,
        Func<bool> sessionMatchesLocked,
        int[]? retryDelaysOverride,
        Func<bool, Task> refreshAsync)
    {
        int delayMs;
        long expectedGen;
        lock (stateLock)
        {
            if (isDisposed() || !sessionMatchesLocked())
                return;

            var delays = retryDelaysOverride ?? LyricsTimingCalibrator.MetadataRetryDelaysMs;
            if (MetadataRetryAttempt >= delays.Length)
            {
                MetadataRetryAttempt = 0;
                MetadataRefreshFailedPending = false;
                return;
            }

            MetadataRefreshFailedPending = true;
            delayMs = delays[MetadataRetryAttempt++];
            expectedGen = ReconcileGeneration;
        }

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _metadataRetryCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        bool stillValidAfterInstall;
        lock (stateLock)
        {
            stillValidAfterInstall = !isDisposed()
                && expectedGen == ReconcileGeneration
                && sessionMatchesLocked();
        }
        if (!stillValidAfterInstall)
        {
            CancelMetadataRetry();
            return;
        }

        ScheduleMetadataRetryAsync(
            stateLock,
            isDisposed,
            sessionMatchesLocked,
            expectedGen,
            delayMs,
            refreshAsync,
            cts.Token).SafeFireAndForget("Media.MetadataRetry");
    }

    private async Task ScheduleMetadataRetryAsync(
        object stateLock,
        Func<bool> isDisposed,
        Func<bool> sessionMatchesLocked,
        long expectedGen,
        int delayMs,
        Func<bool, Task> refreshAsync,
        CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (isDisposed() || ct.IsCancellationRequested)
            return;

        lock (stateLock)
        {
            if (isDisposed() || expectedGen != ReconcileGeneration || !sessionMatchesLocked())
                return;
        }

        await refreshAsync(false).ConfigureAwait(false);
    }
}

/// <summary>
/// 歌词时间轴校准器：统一封装音频输出延迟与用户微调偏移、WASAPI 首帧出声管道延迟自校准协调、
/// 无偏中断时钟休眠检测、听感/歌词查询时间轴计算、下一次精准行边界唤醒与 SMTC 时间轴插值算法。
/// </summary>
internal sealed partial class LyricsTimingCalibrator
{
    /// <summary>换歌后歌名的驻留时长（毫秒），避免新歌一上来就被歌词顶掉。</summary>
    internal const int TitleHoldMs = 1500;

    /// <summary>
    /// 歌词换句动画的独立视觉前瞻（毫秒）。
    /// 对应岛体 <c>_lyricSwap</c> 弹簧到达清晰可读态所需的 ~85–104ms 加上约 10ms 唤醒与渲染耗时。
    /// </summary>
    internal const int LyricAnimationLeadMs = 110;

    /// <summary>精准行边界唤醒的最小等待时长（毫秒），避免极短余量触发高频空转。</summary>
    internal const int MinLyricWakeDelayMs = 15;

    /// <summary>网易云上报位置领先实际混音器出声的实测基准毫秒数。</summary>
    internal const int NeteasePipelineLeadMs = 275;

    /// <summary>发布基准间隔（开启歌词 110ms，纯进度 500ms）。</summary>
    internal const int TickWithLyricsMs = 110;
    internal const int TickPlainMs = 500;

    /// <summary>主动拖动/点击进度条后乐观锚点保持窗口（毫秒）。</summary>
    internal const int OptimisticSeekHoldMs = 1500;

    /// <summary>切歌后过滤上一首遗留旧时间轴的宽限窗口（毫秒）。</summary>
    internal const int StalePreSwitchTimelineGraceMs = 2000;

    /// <summary>切歌时间戳与 SMTC LastUpdatedTime 之间的时钟偏移容差（毫秒）。</summary>
    internal const int PreSwitchClockSkewToleranceMs = 500;

    /// <summary>连续播放时区分小幅 SMTC 抖动与真实进度跳转的阈值（毫秒）。</summary>
    internal const double TimelineJitterSeekThresholdMs = 350.0;

    /// <summary>连续播放遇到小幅 SMTC 漂移（≤ 350ms）时的阻尼收敛系数。</summary>
    internal const double TimelineJitterBlendFactor = 0.35;

    /// <summary>两次 SMTC 样本间隔超过该值（ms）视为非周期单次事件，不套用周期抖动阻尼。</summary>
    internal const long TimelineOneShotUpdateGapMs = 2500;

    /// <summary>原始上报位置显式回退达到该阈值（ms）时视为真实短距回拖而非抖动。</summary>
    internal const double ExplicitBackwardRawSeekMs = 150.0;

    internal const double MinPlaybackRate = 0.25;
    internal const double MaxPlaybackRate = 4.0;

    internal static readonly int[] MetadataRetryDelaysMs = [500, 1000, 2000, 4000];
    internal static readonly int[] StrongReconcileDelaysMs = [600, 1200, 2000, 3000, 4000];
    internal static readonly int[] LightReconcileDelaysMs = [1000, 2500, 5000];
    internal const long SuspectedSwitchQuarantineMs = 4_000;
    internal const long SuspectedSwitchQuarantineExtendedMs = 6_000;
    internal const long MetadataReconcileCooldownMs = 1_000;
    internal const long PastEndWatchdogThresholdMs = 1_500;
    internal static readonly long[] PastEndWatchdogBackoffMs = [1_500, 3_000, 6_000, 12_000];
    internal const long NoTimelineReconcileIntervalMs = 5_000;

    private readonly PipelineLatencyCalibrator _pipelineCalibrator = new();
    private int _lyricOffsetMs;
    private int _outputLatencyMs;
    private int _currentPipelineCalibrationDeltaMs;
    private AudioPulse? _audioPulse;
    private Action<long>? _audioOnsetHandler;
    private string? _authoritativeOutputDeviceId;

    public int LyricOffsetMs => Volatile.Read(ref _lyricOffsetMs);
    public int OutputLatencyMs => Volatile.Read(ref _outputLatencyMs);
    public int CurrentPipelineCalibrationDeltaMs => Volatile.Read(ref _currentPipelineCalibrationDeltaMs);
    public bool HasPendingResume => _pipelineCalibrator.HasPendingResume;

    public bool TrySetLyricOffset(object stateLock, int value)
    {
        lock (stateLock)
        {
            if (_lyricOffsetMs == value) return false;
            _lyricOffsetMs = value;
            return true;
        }
    }

    public bool TrySetOutputLatency(object stateLock, int value)
    {
        lock (stateLock)
        {
            if (_outputLatencyMs == value) return false;
            _outputLatencyMs = value;
            return true;
        }
    }

    public bool TrySetLyricTiming(object stateLock, int userOffsetMs, int outputLatencyMs)
    {
        lock (stateLock)
        {
            if (_lyricOffsetMs == userOffsetMs && _outputLatencyMs == outputLatencyMs)
                return false;
            _lyricOffsetMs = userOffsetMs;
            _outputLatencyMs = outputLatencyMs;
            return true;
        }
    }

    public (int LyricOffsetMs, int OutputLatencyMs) ReadTimingLocked()
        => (_lyricOffsetMs, _outputLatencyMs);

    public (int PrevDelta, int NextDelta) ExchangeCalibrationDelta(int nextDelta)
    {
        var prev = Interlocked.Exchange(ref _currentPipelineCalibrationDeltaMs, nextDelta);
        return (prev, nextDelta);
    }

    public void SetAuthoritativeOutputDeviceLocked(string? normalizedDeviceId)
        => _authoritativeOutputDeviceId = normalizedDeviceId;

    public void SyncAudioPulseCalibrationArmed(object stateLock)
    {
        AudioPulse? pulse;
        lock (stateLock) pulse = _audioPulse;
        pulse?.SetCalibrationArmed(_pipelineCalibrator.HasPendingResume);
    }

    public void InvalidatePendingLocked(bool resetPauseBaseline)
    {
        _pipelineCalibrator.InvalidatePending(resetPauseBaseline);
        _audioPulse?.SetCalibrationArmed(false);
    }

    public void InvalidatePending(object stateLock, bool resetPauseBaseline)
    {
        _pipelineCalibrator.InvalidatePending(resetPauseBaseline);
        SyncAudioPulseCalibrationArmed(stateLock);
    }

    public void UnbindOnStopLocked()
    {
        if (_audioPulse is not null && _audioOnsetHandler is not null)
        {
            _audioPulse.AudioOnsetDetected -= _audioOnsetHandler;
            _audioPulse.SetCalibrationArmed(false);
            _audioOnsetHandler = null;
            _audioPulse = null;
        }
        _pipelineCalibrator.InvalidatePending(resetPauseBaseline: true);
        Interlocked.Exchange(ref _currentPipelineCalibrationDeltaMs, 0);
    }

    public int ApplyOutputDeviceChange(
        string? normalizedDeviceId,
        bool isAudioOutputChangedEvent,
        bool sessionActive,
        string appId,
        string genre,
        object stateLock,
        out int prevDelta)
    {
        if (isAudioOutputChangedEvent)
            _pipelineCalibrator.OnAudioOutputChanged(normalizedDeviceId);
        else
            _pipelineCalibrator.SetOutputDevice(normalizedDeviceId);

        SyncAudioPulseCalibrationArmed(stateLock);
        prevDelta = Volatile.Read(ref _currentPipelineCalibrationDeltaMs);
        return sessionActive
            ? _pipelineCalibrator.GetCalibrationDeltaMs(appId, SourcePipelineLeadMs(appId, genre), genre)
            : 0;
    }

    /// <summary>绑定 WASAPI 音频脉冲采集器以启用中途续播首帧出声管道延迟自校准。</summary>
    public void BindAudioPulse(
        object stateLock,
        Func<bool> isDisposed,
        AudioPulse? audioPulse,
        Action<long> onsetHandler)
    {
        AudioPulse? prevPulse = null;
        Action<long>? prevHandler = null;
        Action<long>? nextHandler = null;

        lock (stateLock)
        {
            if (isDisposed()) return;
            if (ReferenceEquals(_audioPulse, audioPulse)) return;

            prevPulse = _audioPulse;
            prevHandler = _audioOnsetHandler;
            _audioPulse = audioPulse;

            if (audioPulse is null)
            {
                _audioOnsetHandler = null;
            }
            else
            {
                nextHandler = onsetHandler;
                _audioOnsetHandler = nextHandler;
            }
        }

        if (prevPulse is not null && prevHandler is not null)
        {
            prevPulse.AudioOnsetDetected -= prevHandler;
            prevPulse.SetCalibrationArmed(false);
        }

        if (audioPulse is not null && nextHandler is not null)
        {
            audioPulse.AudioOnsetDetected += nextHandler;
            bool rollback;
            lock (stateLock)
                rollback = isDisposed() || !ReferenceEquals(_audioPulse, audioPulse);
            if (rollback)
                audioPulse.AudioOnsetDetected -= nextHandler;
        }
    }

    /// <summary>处理 WASAPI 首帧出声事件：按设备桶隔离、核验目标播放器确实发声并提交管道延迟采样。</summary>
    public bool HandleAudioOnset(
        object stateLock,
        Func<bool> isDisposed,
        Func<(bool Valid, string AppId, string Genre, bool HasRealSession)> captureActiveStateLocked,
        long onsetTickMs,
        Func<(bool Available, long ReadyTickMs, long LastSignalTickMs, string? DeviceId)>? pulseStateProbeForTest,
        Func<string?, string?, bool?>? playerAudioActiveProbeForTest,
        Func<long>? audioStutterTickProbeForTest,
        out int newDelta,
        out bool hasRealSession)
    {
        newDelta = 0;
        hasRealSession = false;
        if (isDisposed() || !_pipelineCalibrator.HasPendingResume) return false;

        string activeAppId;
        string activeGenre;
        string? authoritativeDeviceId;
        AudioPulse? pulse;
        lock (stateLock)
        {
            var active = captureActiveStateLocked();
            if (!active.Valid)
            {
                _pipelineCalibrator.InvalidatePending(resetPauseBaseline: false);
                _audioPulse?.SetCalibrationArmed(false);
                return false;
            }
            activeAppId = active.AppId;
            activeGenre = active.Genre;
            hasRealSession = active.HasRealSession;
            authoritativeDeviceId = _authoritativeOutputDeviceId;
            pulse = _audioPulse;
        }

        var liveDeviceId = pulseStateProbeForTest?.Invoke().DeviceId ?? pulse?.CurrentDeviceId;
        if (!string.IsNullOrWhiteSpace(authoritativeDeviceId))
        {
            if (!string.IsNullOrWhiteSpace(liveDeviceId)
                && !string.Equals(liveDeviceId.Trim(), authoritativeDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                // AudioPulse 尚未切到新输出设备（仍停留在旧设备会话），忽略滞后的首帧出声，绝不把设备桶回退到旧设备
                _pipelineCalibrator.InvalidatePending(resetPauseBaseline: false);
                pulse?.SetCalibrationArmed(false);
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(liveDeviceId))
        {
            _pipelineCalibrator.SetOutputDevice(liveDeviceId);
        }

        // 防系统提示音/其他应用误触发：实机会话下核验当前播放器自身音频会话确实有电平输出
        bool? playerAudible = playerAudioActiveProbeForTest is not null
            ? playerAudioActiveProbeForTest(activeAppId, activeGenre)
            : (hasRealSession ? WasapiPlayerAudibilityProbe.IsPlayerAudioSessionAudible(activeAppId, activeGenre) : true);
        if (playerAudible == false)
        {
            _pipelineCalibrator.InvalidatePending(resetPauseBaseline: false);
            pulse?.SetCalibrationArmed(false);
            return false;
        }

        var lastStutterTickMs = audioStutterTickProbeForTest?.Invoke() ?? pulse?.LastStutterTickMs ?? 0;
        var updated = _pipelineCalibrator.ObserveAudioOnset(
            onsetTickMs, activeAppId, out _, out newDelta, activeGenre, lastStutterTickMs);
        pulse?.SetCalibrationArmed(_pipelineCalibrator.HasPendingResume);
        return updated;
    }

    /// <summary>在每次正常播放快照发布时向管道自校准器汇报播放态与采集健康，返回当前生效的管道延迟修正量（ms）。</summary>
    public int ObservePlaybackAndCalibrate(
        object stateLock,
        string sourceAppId,
        bool isPlaying,
        TimeSpan calEffective,
        TimeSpan? cachedDuration,
        long nowTickMs,
        string genre,
        long osSleepMs,
        Func<(bool Available, long ReadyTickMs, long LastSignalTickMs, string? DeviceId)>? pulseStateProbeForTest,
        Func<long>? audioStutterTickProbeForTest)
    {
        var baseLeadMs = SourcePipelineLeadMs(sourceAppId, genre);
        AudioPulse? pulse;
        string? authoritativeDeviceId;
        lock (stateLock)
        {
            pulse = _audioPulse;
            authoritativeDeviceId = _authoritativeOutputDeviceId;
        }

        bool audioCaptureReady;
        long captureReadyTickMs;
        long lastAudioSignalTickMs;
        string? liveDeviceId;
        if (pulseStateProbeForTest is { } probe)
        {
            (audioCaptureReady, captureReadyTickMs, lastAudioSignalTickMs, liveDeviceId) = probe();
        }
        else if (pulse is not null)
        {
            audioCaptureReady = pulse.IsAvailable;
            captureReadyTickMs = pulse.CaptureReadyTickMs;
            lastAudioSignalTickMs = pulse.LastSignalTickMs;
            liveDeviceId = pulse.CurrentDeviceId;
        }
        else
        {
            audioCaptureReady = false;
            captureReadyTickMs = 0;
            lastAudioSignalTickMs = 0;
            liveDeviceId = null;
        }

        if (!string.IsNullOrWhiteSpace(authoritativeDeviceId))
        {
            // 已有权威输出设备 ID 时，若 AudioPulse 仍挂在旧设备会话上，视作采集未就绪，绝不把设备桶回退到旧设备
            if (!string.IsNullOrWhiteSpace(liveDeviceId)
                && !string.Equals(liveDeviceId.Trim(), authoritativeDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                audioCaptureReady = false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(liveDeviceId))
        {
            _pipelineCalibrator.SetOutputDevice(liveDeviceId);
        }

        var lastStutterTickMs = audioStutterTickProbeForTest?.Invoke() ?? pulse?.LastStutterTickMs ?? 0;
        _pipelineCalibrator.ObservePlayback(
            sourceAppId,
            isPlaying,
            calEffective,
            cachedDuration,
            baseLeadMs,
            nowTickMs,
            lastAudioSignalTickMs,
            audioCaptureReady,
            captureReadyTickMs,
            genre,
            lastStutterTickMs,
            osSleepMs);
        pulse?.SetCalibrationArmed(_pipelineCalibrator.HasPendingResume);
        return _pipelineCalibrator.GetCalibrationDeltaMs(sourceAppId, baseLeadMs, genre);
    }

    // ================= 无偏中断时钟与 OS 休眠检测 =================

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    internal static long QueryUnbiasedClockMs()
    {
        try
        {
            if (QueryUnbiasedInterruptTime(out var unbiased100Ns))
                return (long)(unbiased100Ns / 10_000UL);
        }
        catch { }
        return Environment.TickCount64;
    }

    /// <summary>
    /// 基于总单调时钟与不含系统休眠时间的无偏中断时钟之差，提取真实 OS 休眠/挂起时长（ms）。
    /// 仅在总跨度 &gt; 30s 且真实休眠差值 &gt; 5s 时扣除，避免把全屏隐藏/息屏等视觉挂起误判为系统休眠。
    /// </summary>
    internal static long ComputeOsSleepGapMs(long tickGapMs, long unbiasedGapMs)
    {
        if (tickGapMs <= 30_000 || unbiasedGapMs < 0) return 0;
        var sleepMs = tickGapMs - unbiasedGapMs;
        return sleepMs > 5_000 ? Math.Min(sleepMs, tickGapMs) : 0;
    }

    // ================= 歌词与听感时间轴、唤醒与进度纯函数 =================

    /// <summary>该播放器上报位置领先实际出声的固定毫秒数；没有实测数据的播放器返回 0。</summary>
    internal static int SourcePipelineLeadMs(string? sourceAppId, string? genreTag = null) =>
        LyricsService.IsNetEaseSource(sourceAppId, genreTag)
            ? NeteasePipelineLeadMs
            : 0;

    /// <summary>
    /// 纯函数：与歌词共享同一听感时间轴口径的单曲实时位置（含动画前瞻、播放器管道领先+自校准夹紧、蓝牙输出延迟及用户分设备手动微调），
    /// 钳位在 ≥0 供单曲演出五幕与重音卡点使用。
    /// </summary>
    internal static TimeSpan ComputeAudibleTrackPosition(
        TimeSpan effective,
        string? sourceAppId,
        int offsetMs,
        int outputLatencyMs = 0,
        int pipelineCalibrationDeltaMs = 0,
        string? genreTag = null,
        int visualLeadMs = LyricAnimationLeadMs)
    {
        var ms = effective.TotalMilliseconds
            + visualLeadMs
            - Math.Clamp(SourcePipelineLeadMs(sourceAppId, genreTag) + pipelineCalibrationDeltaMs, 0, 500)
            - outputLatencyMs
            - offsetMs;
        return TimeSpan.FromMilliseconds(Math.Max(0.0, ms));
    }

    /// <summary>
    /// 纯函数：拿去查歌词的位置 = 播放位置 + 动画视觉前瞻 − 播放器固定领先量 − 输出设备自动延迟 − 用户偏移（正数延后）。
    /// 结果可以为负（开头一小段），<see cref="Lyrics.LineAt"/> 会当作前奏处理。
    /// </summary>
    internal static TimeSpan ComputeLyricQueryPosition(
        TimeSpan effective,
        string? sourceAppId,
        int offsetMs,
        int outputLatencyMs = 0,
        int pipelineCalibrationDeltaMs = 0,
        string? genreTag = null) =>
        effective + TimeSpan.FromMilliseconds(
            LyricAnimationLeadMs
            - Math.Clamp(SourcePipelineLeadMs(sourceAppId, genreTag) + pipelineCalibrationDeltaMs, 0, 500)
            - outputLatencyMs
            - offsetMs);

    /// <summary>
    /// 纯函数：计算下一次发布定时器的唤醒延迟（毫秒）。
    /// 暂停返回 -1；关闭歌词返回 <see cref="TickPlainMs"/>；开启歌词时以 <see cref="TickWithLyricsMs"/> 为上限，
    /// 当歌名驻留结束、彩窗 280ms 预展开边界或下一句歌词边界落在 &lt;110ms 窗口内时，缩短唤醒至边界后 +2ms（不低于 <see cref="MinLyricWakeDelayMs"/>）。
    /// </summary>
    internal static int ComputeNextTickDelayMs(
        bool isPlaying,
        bool hasLyrics,
        LyricLine[]? lines,
        TimeSpan? queryPosition,
        double? titleHoldRemainingMs,
        LyricCue? activeCue = null,
        double playbackRate = 1.0)
    {
        if (!isPlaying) return -1;
        if (!hasLyrics) return TickPlainMs;

        if (titleHoldRemainingMs is > 0)
        {
            if (titleHoldRemainingMs.Value < TickWithLyricsMs)
                return Math.Clamp((int)Math.Ceiling(titleHoldRemainingMs.Value) + 2, MinLyricWakeDelayMs, TickWithLyricsMs);
            return TickWithLyricsMs;
        }

        var rate = NormalizePlaybackRate(playbackRate);
        var bestDueMs = (double)TickWithLyricsMs;

        if (queryPosition is { } pos)
        {
            if (activeCue is { End: { } interludeEnd })
            {
                var preOpenAt = interludeEnd - TimeSpan.FromMilliseconds(IslandActivity.RosePreOpenLeadMs);
                var remPreOpen = (preOpenAt - pos).TotalMilliseconds / rate;
                if (remPreOpen > 0 && remPreOpen < bestDueMs)
                    bestDueMs = remPreOpen;
            }

            if (lines is { Length: > 0 } && Lyrics.NextLineTime(lines, pos) is { } nextTime)
            {
                var rem = (nextTime - pos).TotalMilliseconds / rate;
                if (rem > 0 && rem < bestDueMs)
                    bestDueMs = rem;
            }
        }

        if (bestDueMs < TickWithLyricsMs)
            return Math.Clamp((int)Math.Ceiling(bestDueMs) + 2, MinLyricWakeDelayMs, TickWithLyricsMs);

        return TickWithLyricsMs;
    }

    internal static double NormalizePlaybackRate(double? rate)
    {
        if (rate is not { } r || !double.IsFinite(r) || r <= 0.0) return 1.0;
        return Math.Clamp(r, MinPlaybackRate, MaxPlaybackRate);
    }

    internal static TimeSpan ComputeSeekPosition(double fraction, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || double.IsNaN(fraction))
            return TimeSpan.Zero;

        var clampedFraction = Math.Clamp(fraction, 0.0, 1.0);
        var ticks = (long)Math.Round(duration.Ticks * clampedFraction);
        if (ticks <= 0) return TimeSpan.Zero;
        if (ticks >= duration.Ticks) return duration;
        return TimeSpan.FromTicks(ticks);
    }

    internal static string FormatTrackTime(TimeSpan value)
    {
        if (value <= TimeSpan.Zero) return "00:00";

        var totalSeconds = (long)value.TotalSeconds;
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        return hours > 0
            ? $"{hours}:{minutes:D2}:{seconds:D2}"
            : $"{minutes:D2}:{seconds:D2}";
    }

    internal static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
    {
        if (position <= TimeSpan.Zero || duration <= TimeSpan.Zero) return TimeSpan.Zero;
        return position >= duration ? duration : position;
    }

    internal static double? ComputeProgress(TimeSpan? position, TimeSpan? duration)
    {
        if (position is null || duration is not { } d || d <= TimeSpan.Zero) return null;
        return Math.Clamp(position.Value.TotalSeconds / d.TotalSeconds, 0, 1);
    }

    internal static (TimeSpan? Raw, TimeSpan? Duration, DateTime UpdatedUtc) ExtractTimelineMetrics(
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline)
    {
        if (timeline is null || timeline.EndTime - timeline.StartTime <= TimeSpan.Zero)
            return (null, null, DateTime.MinValue);

        var duration = timeline.EndTime - timeline.StartTime;
        var raw = timeline.Position - timeline.StartTime;
        if (raw < TimeSpan.Zero) raw = TimeSpan.Zero;
        return (raw, duration, timeline.LastUpdatedTime.UtcDateTime);
    }

    /// <summary>卸载至线程池读取 SMTC 播放状态与时间轴快照，准备跳转定位所需的基准区间（绝不阻塞 UI 线程）。</summary>
    internal static Task<(bool Valid, TimeSpan StartTime, TimeSpan Duration, TimeSpan? CurrentRaw, DateTime UpdatedUtc)>
        PrepareSeekAsync(GlobalSystemMediaTransportControlsSession session, TimeSpan? cachedDuration)
        => Task.Run(() =>
        {
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = null;
            try { playback = session.GetPlaybackInfo(); } catch { }

            var status = playback?.PlaybackStatus;
            if (status is null
                or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
                or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped)
            {
                return (Valid: false, StartTime: TimeSpan.Zero, Duration: TimeSpan.Zero, CurrentRaw: (TimeSpan?)null, UpdatedUtc: DateTime.MinValue);
            }

            GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = null;
            try { timeline = session.GetTimelineProperties(); } catch { }

            var hasValidTimeline = timeline is not null && timeline.EndTime - timeline.StartTime > TimeSpan.Zero;
            var startTime = hasValidTimeline ? timeline!.StartTime : TimeSpan.Zero;
            var duration = hasValidTimeline
                ? timeline!.EndTime - timeline!.StartTime
                : (cachedDuration ?? TimeSpan.Zero);

            if (duration <= TimeSpan.Zero)
                return (Valid: false, StartTime: TimeSpan.Zero, Duration: TimeSpan.Zero, CurrentRaw: (TimeSpan?)null, UpdatedUtc: DateTime.MinValue);

            TimeSpan? currentRaw = hasValidTimeline
                ? ClampPosition(timeline!.Position - timeline.StartTime, duration)
                : null;
            var currentTimelineUpdatedUtc = timeline?.LastUpdatedTime.UtcDateTime ?? DateTime.MinValue;
            return (Valid: true, StartTime: startTime, Duration: duration, CurrentRaw: currentRaw, UpdatedUtc: currentTimelineUpdatedUtc);
        });

    /// <summary>带超时取消保护调用 WinRT <c>TryChangePlaybackPositionAsync</c>，避免卡死播放器永久挂起。</summary>
    internal static async Task<(bool Succeeded, bool TimedOut)> TryChangePlaybackPositionWithTimeoutAsync(
        GlobalSystemMediaTransportControlsSession session,
        long seekTargetTicks,
        TimeSpan timeout)
    {
        var seekOp = session.TryChangePlaybackPositionAsync(seekTargetTicks);
        var seekTask = seekOp.AsTask();
        try
        {
            var ok = await seekTask.WaitAsync(timeout).ConfigureAwait(false);
            return (ok, TimedOut: false);
        }
        catch (TimeoutException)
        {
            try { seekOp.Cancel(); } catch { }
            _ = seekTask.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return (Succeeded: false, TimedOut: true);
        }
    }

    // ================= 切歌陈旧时间轴、分歧判定与曲尾看门狗纯判据 =================

    /// <summary>
    /// 纯判据：切歌到新曲后，SMTC 在短时间内仍返回的上一首时间轴（LastUpdatedTime 早于切歌时刻或与上一首完全一致）应视为陈旧样本。
    /// 若播放器先发新曲时间轴（已被隔离/对账追踪，或时间戳严格晚于上一首且已归零 ≤1.5s / 总时长实质变化，或在切歌前 ≤500ms 内）
    /// 再延迟发 MediaPropertiesChanged，则视为新曲有效时间轴放行。
    /// 冷启动中途接入（<paramref name="switchedFromPreviousTrack"/> 为 false）绝不触发拦截。
    /// </summary>
    internal static bool IsStalePreSwitchTimeline(
        bool switchedFromPreviousTrack,
        DateTime trackChangedUtc,
        long trackChangedTickMs,
        DateTime prevTrackTimelineUpdatedUtc,
        DateTime sampleUpdatedUtc,
        long nowTick,
        TimeSpan? sampleRaw = null,
        TimeSpan? prevTrackDuration = null,
        TimeSpan? sampleDuration = null,
        bool timelineMatchedPreDeliveredSwitch = false)
    {
        if (!switchedFromPreviousTrack || sampleUpdatedUtc.Year < 2020) return false;
        if (timelineMatchedPreDeliveredSwitch) return false;
        if (trackChangedTickMs > 0 && nowTick >= trackChangedTickMs
            && nowTick - trackChangedTickMs > StalePreSwitchTimelineGraceMs)
        {
            return false;
        }

        var resetToTrackStart = sampleRaw is { } raw && raw <= TimeSpan.FromSeconds(1.5);
        var durationChanged = prevTrackDuration is { } pd && pd > TimeSpan.Zero
            && sampleDuration is { } sd && sd > TimeSpan.Zero
            && RecentMediaStore.DurationChanged(pd.TotalSeconds, sd.TotalSeconds);

        var withinSkew = trackChangedUtc.Year >= 2020
            && Math.Abs((trackChangedUtc - sampleUpdatedUtc).TotalMilliseconds) <= PreSwitchClockSkewToleranceMs;
        if (prevTrackTimelineUpdatedUtc.Year >= 2020 && sampleUpdatedUtc == prevTrackTimelineUpdatedUtc)
        {
            if (withinSkew && (resetToTrackStart || durationChanged))
                return false;
            return true;
        }

        // 高负载下 MediaProperties 可能晚于新曲 TimelineProperties 数秒才送达：
        // 若样本时间戳严格晚于上一首基线且具备新曲特征（归零起播或总时长实质变化）且处于合理曲长滞后窗口内，直接放行。
        if (prevTrackTimelineUpdatedUtc.Year >= 2020
            && sampleUpdatedUtc > prevTrackTimelineUpdatedUtc
            && (resetToTrackStart || durationChanged))
        {
            var lagMs = trackChangedUtc.Year >= 2020
                ? (trackChangedUtc - sampleUpdatedUtc).TotalMilliseconds
                : 0.0;
            var maxLagMs = sampleDuration is { } sdLag && sdLag > TimeSpan.Zero
                ? Math.Clamp(sdLag.TotalMilliseconds + 5000.0, 5000.0, 3_600_000.0)
                : 300_000.0;
            if (lagMs >= -PreSwitchClockSkewToleranceMs && lagMs <= maxLagMs)
                return false;
        }

        return trackChangedUtc.Year >= 2020
            && (trackChangedUtc - sampleUpdatedUtc).TotalMilliseconds > PreSwitchClockSkewToleranceMs;
    }

    /// <summary>
    /// 纯判据：检测 SMTC 时间轴与当前缓存曲目元数据之间的分歧：
    /// - <see cref="TimelineDivergenceDecision.QuarantineAndReconcile"/>：总时长发生实质变化且进度明显回跳（或此前元数据刷新刚超时失败且回到曲首），
    ///   高置信度为已切歌但 MediaProperties 尚未送达，立即隔离以防旧歌回到 00:00 重唱并触发强对账；
    /// - <see cref="TimelineDivergenceDecision.TriggerReconcile"/>：同曲长回跳到曲首（如单曲循环或同曲长切歌）或播放中总时长变化，
    ///   不阻塞立即归零（保留 TL-08 单曲循环零延迟），同时在后台触发轻量元数据对账。
    /// </summary>
    internal static TimelineDivergenceDecision DetectTimelineMetadataDivergence(
        bool hasRealTitle,
        bool isPlaying,
        bool hasOptimisticOrPostSeekBypass,
        bool metadataRefreshFailedPending,
        TimeSpan? committedDuration,
        TimeSpan? prevValidPosition,
        TimeSpan? sampleRaw,
        TimeSpan? sampleDuration,
        bool sampleChanged,
        bool forceFreshSample,
        bool isConfirmedSameTrackSample)
    {
        if (!hasRealTitle || !isPlaying || hasOptimisticOrPostSeekBypass || isConfirmedSameTrackSample)
            return TimelineDivergenceDecision.None;

        var hasDurShift = committedDuration is { } prevDur && prevDur > TimeSpan.Zero
            && sampleDuration is { } nextDur && nextDur > TimeSpan.Zero
            && RecentMediaStore.DurationChanged(prevDur.TotalSeconds, nextDur.TotalSeconds);

        var nearStart = sampleRaw is { } raw && raw <= TimeSpan.FromSeconds(10);
        var strictNearStart = sampleRaw is { } rawStrict && rawStrict <= TimeSpan.FromSeconds(5);
        var wrappedBack = sampleRaw is { } rWrap && prevValidPosition is { } pWrap
            && pWrap > rWrap + TimeSpan.FromSeconds(5);
        var largeBackJump = sampleRaw is { } rBig && prevValidPosition is { } pBig
            && (pBig - rBig) >= TimeSpan.FromSeconds(15);
        var wasPastIntro = prevValidPosition is { } prevPos && prevPos >= TimeSpan.FromSeconds(10);
        var wasFarAlong = prevValidPosition is { } prevPosFar && prevPosFar >= TimeSpan.FromSeconds(15);
        var wasNearEnd = committedDuration is { } pdEnd && pdEnd > TimeSpan.Zero
            && prevValidPosition is { } ppEnd
            && ppEnd >= TimeSpan.FromSeconds(5)
            && (pdEnd - ppEnd) <= TimeSpan.FromSeconds(15)
            && wrappedBack;

        if (hasDurShift && (wasPastIntro || wasNearEnd) && ((nearStart && wrappedBack) || largeBackJump))
            return TimelineDivergenceDecision.QuarantineAndReconcile;

        if (metadataRefreshFailedPending && nearStart && wasPastIntro && wrappedBack)
            return TimelineDivergenceDecision.QuarantineAndReconcile;

        if ((sampleChanged || forceFreshSample) && wasFarAlong
            && ((strictNearStart && wrappedBack)
                || (sampleRaw is { } rLag && rLag <= TimeSpan.FromSeconds(30)
                    && prevValidPosition is { } pLag && (pLag - rLag) >= TimeSpan.FromSeconds(20))))
        {
            return TimelineDivergenceDecision.TriggerReconcile;
        }

        if (hasDurShift && prevValidPosition is { } ppMid && ppMid >= TimeSpan.FromSeconds(5))
            return TimelineDivergenceDecision.TriggerReconcile;

        return TimelineDivergenceDecision.None;
    }

    /// <summary>
    /// 纯判据：连续播放中外推位置超过曲长 + 1.5s 仍被钳位在曲尾时，按退避间隔触发轻量元数据对账，
    /// 兜底 MediaPropertiesChanged 与 TimelinePropertiesChanged 同时丢失/延迟的场景。
    /// </summary>
    internal static bool ShouldTriggerPastEndWatchdog(
        bool isPlaying,
        TimeSpan? duration,
        double unclampedPositionMs,
        long nowTick,
        long lastPastEndReconcileTickMs,
        int pastEndStep)
    {
        if (!isPlaying || duration is not { } dur || dur <= TimeSpan.Zero)
            return false;

        if (unclampedPositionMs - dur.TotalMilliseconds < PastEndWatchdogThresholdMs)
            return false;

        if (lastPastEndReconcileTickMs <= 0)
            return true;

        var idx = Math.Clamp(pastEndStep - 1, 0, PastEndWatchdogBackoffMs.Length - 1);
        var requiredGapMs = PastEndWatchdogBackoffMs[idx];
        return nowTick < lastPastEndReconcileTickMs || nowTick - lastPastEndReconcileTickMs >= requiredGapMs;
    }

    // ================= SMTC 时间轴外推、抖动阻尼与乐观跳转算法 =================

    /// <summary>
    /// 纯函数：根据 SMTC 原始位置、时长、播放状态与上次上报基线推算当前位置。
    /// 无 10 秒截断上限，依靠 <paramref name="duration"/> 钳位；只在上报值变化或非播放时刷新基线。
    /// </summary>
    internal static (TimeSpan? Position, TimeSpan? Duration) ComputeTimelinePosition(
        TimeSpan raw,
        TimeSpan? duration,
        bool isPlaying,
        DateTime lastUpdatedUtc,
        DateTime nowUtc,
        TimeSpan? prevReported,
        DateTime prevReportedAtUtc)
    {
        if (raw < TimeSpan.Zero) raw = TimeSpan.Zero;

        var validDuration = duration is { } d && d > TimeSpan.Zero ? d : (TimeSpan?)null;
        TimeSpan position;

        if (!isPlaying)
        {
            position = raw;
        }
        else
        {
            var baselineAt = prevReported is { } prev && prev == raw && prevReportedAtUtc != DateTime.MinValue
                ? prevReportedAtUtc
                : nowUtc;
            var elapsed = nowUtc - baselineAt;
            position = elapsed > TimeSpan.Zero ? raw + elapsed : raw;
        }

        if (validDuration is { } dur && position > dur)
        {
            position = dur;
        }

        return (position, validDuration);
    }

    /// <summary>推进带状态的 SMTC 时间轴追踪器（兼容旧 12 参单测签名，转发至含速率与防棘轮状态的完整版本）。</summary>
    internal static (TimeSpan? Position, TimeSpan? Duration) AdvanceTimelinePosition(
        TimeSpan raw,
        TimeSpan duration,
        bool isPlaying,
        DateTime timelineUpdatedUtc,
        DateTime nowUtc,
        long nowTick,
        ref TimeSpan lastReportedPosition,
        ref DateTime lastReportedAtUtc,
        ref DateTime lastTimelineUpdatedUtc,
        ref long lastReportedTickMs,
        ref bool wasPlaying,
        TimeSpan? lastValidPosition = null)
    {
        double blockedNeg = 0;
        long lastSampleTick = 0;
        return AdvanceTimelinePosition(
            raw,
            duration,
            isPlaying,
            timelineUpdatedUtc,
            nowUtc,
            nowTick,
            ref lastReportedPosition,
            ref lastReportedAtUtc,
            ref lastTimelineUpdatedUtc,
            ref lastReportedTickMs,
            ref wasPlaying,
            ref blockedNeg,
            ref lastSampleTick,
            lastValidPosition);
    }

    /// <summary>
    /// 推进带状态的 SMTC 时间轴追踪器（纯函数，可直接单测）：
    /// - 暂停时若播放器未刷新位置和时间戳，冻结已推算的进度；恢复时按当前倍速补回已播放的部分；
    /// - 首次接入或新鲜时间轴刷新时按倍速补偿 SMTC 上报滞后；
    /// - 曲首缓冲归零（raw==0 重置）、歌名驻留期、主动 seek 后首个落地帧、显式短距回拖、非周期单次更新与 &gt;350ms 跳转均立即对齐；
    /// - 周期小幅抖动（±350ms）按 0.35 阻尼平滑收敛且不倒走，同时累计被 floorPos 拦截的负向修正抵消后续正向尖峰，杜绝不对称正向棘轮漂移；
    /// - 无有效 LastUpdatedTime 时通过显式事件序号（forceFreshSample）支持单曲循环 / 归零重播。
    /// </summary>
    internal static (TimeSpan? Position, TimeSpan? Duration) AdvanceTimelinePosition(
        TimeSpan raw,
        TimeSpan duration,
        bool isPlaying,
        DateTime timelineUpdatedUtc,
        DateTime nowUtc,
        long nowTick,
        ref TimeSpan lastReportedPosition,
        ref DateTime lastReportedAtUtc,
        ref DateTime lastTimelineUpdatedUtc,
        ref long lastReportedTickMs,
        ref bool wasPlaying,
        ref double blockedNegativeMs,
        ref long lastSampleReceivedTickMs,
        TimeSpan? lastValidPosition = null,
        double playbackRate = 1.0,
        double prevPlaybackRate = 1.0,
        bool bypassJitterDamping = false,
        bool forceFreshSample = false,
        bool appleMusic = false)
    {
        var rate = NormalizePlaybackRate(playbackRate);
        var prevRate = NormalizePlaybackRate(prevPlaybackRate);
        if (raw < TimeSpan.Zero) raw = TimeSpan.Zero;
        var validUpdated = timelineUpdatedUtc.Year >= 2020;
        var hasPrev = lastReportedPosition != TimeSpan.MinValue && lastReportedTickMs != 0;
        var rawChanged = !hasPrev || raw != lastReportedPosition;
        var updatedChanged = validUpdated && timelineUpdatedUtc != lastTimelineUpdatedUtc;
        var sameSample = !rawChanged && !updatedChanged;
        var validDuration = duration > TimeSpan.Zero ? duration : (TimeSpan?)null;

        if (sameSample && forceFreshSample && !validUpdated && raw == TimeSpan.Zero && hasPrev && lastReportedPosition == TimeSpan.Zero)
        {
            var currentEst = wasPlaying
                ? raw + TimeSpan.FromMilliseconds(Math.Max(-TimelineJitterSeekThresholdMs, (nowTick - lastReportedTickMs) * prevRate))
                : (lastValidPosition ?? TimeSpan.Zero);
            if (currentEst > TimeSpan.FromSeconds(1))
            {
                sameSample = false;
                bypassJitterDamping = true;
            }
        }

        if (!isPlaying)
        {
            blockedNegativeMs = 0;
            // 有些播放器只在曲首或跳转时更新 raw。首次暂停算到这一刻，后续重复通知保持冻结。
            var frozen = raw;
            if (sameSample)
            {
                if (wasPlaying)
                {
                    var elapsedMediaMs = Math.Max(-TimelineJitterSeekThresholdMs, (nowTick - lastReportedTickMs) * prevRate);
                    frozen = raw + TimeSpan.FromMilliseconds(elapsedMediaMs);
                    if (frozen < TimeSpan.Zero) frozen = TimeSpan.Zero;
                    if (lastValidPosition is { } prevValid && frozen < prevValid) frozen = prevValid;
                }
                else
                {
                    frozen = lastValidPosition ?? raw;
                }
            }
            if (validDuration is { } dur && frozen > dur) frozen = dur;
            lastReportedPosition = raw;
            lastReportedTickMs = nowTick;
            lastReportedAtUtc = nowUtc;
            if (validUpdated) lastTimelineUpdatedUtc = timelineUpdatedUtc;
            if (!sameSample) lastSampleReceivedTickMs = nowTick;
            wasPlaying = false;
            return ComputeTimelinePosition(
                frozen, duration, isPlaying: false, timelineUpdatedUtc, nowUtc, frozen, nowUtc);
        }

        if (sameSample && wasPlaying && Math.Abs(rate - prevRate) > 1e-4)
        {
            // 播放中切换倍速且播放器未发新时间轴样本：先按旧倍速结算到此刻，再按新倍速重锚基线，避免倍速切换瞬间跳秒
            var currentElapsedMediaMs = Math.Max(-TimelineJitterSeekThresholdMs, (nowTick - lastReportedTickMs) * prevRate);
            var currentPos = raw + TimeSpan.FromMilliseconds(currentElapsedMediaMs);
            if (currentPos < TimeSpan.Zero) currentPos = TimeSpan.Zero;
            if (validDuration is { } dRate && currentPos > dRate) currentPos = dRate;
            var reanchoredWallMs = (long)Math.Round((currentPos - raw).TotalMilliseconds / rate);
            lastReportedTickMs = nowTick - reanchoredWallMs;
            lastReportedAtUtc = nowUtc.AddMilliseconds(-reanchoredWallMs);
            blockedNegativeMs = 0;
        }
        else if (!sameSample || !wasPlaying)
        {
            long anchorWallMs = 0;
            if (sameSample && lastValidPosition is { } paused)
            {
                // 保留原始上报值用于识别下一次跳转，只把暂停前已播放的时间按新倍速折算进新基线。
                anchorWallMs = (long)Math.Round((paused - raw).TotalMilliseconds / rate);
                blockedNegativeMs = 0;
            }
            else if (updatedChanged)
            {
                var lagMs = (nowUtc - timelineUpdatedUtc).TotalMilliseconds;
                // 首次中途接入或连续播放中收到严格更新的 LastUpdatedTime 时，
                // 若系统高负载导致读样滞后 >5s，只要推算位置仍在当前曲目时长窗口内（且 ≤ 1 小时防陈旧时间戳），按真实滞后外推；
                // 暂停→恢复（!wasPlaying）或乱序旧时间戳仍维持 5s 紧上限，防止暂停时长误外推成跳秒。
                var isNewerStamp = lastTimelineUpdatedUtc == DateTime.MinValue || timelineUpdatedUtc > lastTimelineUpdatedUtc;
                var allowFullWindowLag = duration > TimeSpan.Zero && (!hasPrev || (wasPlaying && isNewerStamp));
                var maxAllowedLagMs = allowFullWindowLag
                    ? Math.Clamp((duration - raw).TotalMilliseconds / rate + 5000.0, 5000.0, 3_600_000.0)
                    : 5000.0;
                if (lagMs >= -500 && lagMs < maxAllowedLagMs)
                {
                    anchorWallMs = Math.Max(0, (long)Math.Round(lagMs));
                }
            }

            if (wasPlaying && hasPrev && !sameSample)
            {
                var isTrackStartReset = raw == TimeSpan.Zero && updatedChanged && lastReportedPosition == TimeSpan.Zero;
                var isExplicitBackwardRaw = raw < lastReportedPosition - TimeSpan.FromMilliseconds(ExplicitBackwardRawSeekMs);
                var isOneShotUpdate = lastSampleReceivedTickMs > 0
                    && nowTick - lastSampleReceivedTickMs > TimelineOneShotUpdateGapMs;

                if (bypassJitterDamping || isTrackStartReset || isExplicitBackwardRaw || isOneShotUpdate)
                {
                    blockedNegativeMs = 0;
                }
                else
                {
                    var prevElapsedMediaMs = Math.Max(-TimelineJitterSeekThresholdMs, (nowTick - lastReportedTickMs) * prevRate);
                    var predicted = lastReportedPosition + TimeSpan.FromMilliseconds(prevElapsedMediaMs);
                    if (predicted < TimeSpan.Zero) predicted = TimeSpan.Zero;
                    if (validDuration is { } dPred && predicted > dPred) predicted = dPred;

                    var samplePos = raw + TimeSpan.FromMilliseconds(anchorWallMs * rate);
                    if (validDuration is { } dSamp && samplePos > dSamp) samplePos = dSamp;

                    var driftMs = (samplePos - predicted).TotalMilliseconds;
                    // validPos 来自上一 tick，正常 500ms 步进时 samplePos - validPos 本就会超过 350ms；
                    // 前向大跳已由 Math.Abs(driftMs) 捕获，此处仅拦截相对已展示位置大幅倒退的真实回跳。
                    var validDriftOk = lastValidPosition is not { } validPos
                        || (validPos - samplePos).TotalMilliseconds <= TimelineJitterSeekThresholdMs;
                    // Apple Music Windows 常每约 1.03 秒报一次整秒。把整秒当成精确采样
                    // 会反复丢掉小数，直至下一次跨两秒时突然跳快。只在连续的 1x 整秒流中
                    // 保留单调时钟已走过的小数部分，跨秒后从新读数继续，不硬加固定延时。
                    if (appleMusic && rate == 1 && prevRate == 1 && updatedChanged
                        && raw.Ticks % TimeSpan.TicksPerSecond == 0
                        && lastReportedPosition.Ticks % TimeSpan.TicksPerSecond == 0
                        && (raw - lastReportedPosition).TotalSeconds is 1 or 2
                        && (timelineUpdatedUtc - lastTimelineUpdatedUtc).TotalMilliseconds is >= 800 and <= 1250
                        && (nowUtc - timelineUpdatedUtc).TotalMilliseconds is >= 0 and <= 1250
                        && driftMs is >= -1050 and <= 1050)
                    {
                        anchorWallMs += (long)Math.Round(Math.Clamp(-driftMs, 0, 999));
                        blockedNegativeMs = 0;
                    }
                    else if (Math.Abs(driftMs) <= TimelineJitterSeekThresholdMs && validDriftOk)
                    {
                        var stepMs = driftMs * TimelineJitterBlendFactor;
                        if (stepMs > 0 && blockedNegativeMs > 0)
                        {
                            var absorbed = Math.Min(stepMs, blockedNegativeMs);
                            stepMs -= absorbed;
                            blockedNegativeMs -= absorbed;
                        }

                        var blended = predicted + TimeSpan.FromMilliseconds(stepMs);
                        var floorPos = lastValidPosition ?? predicted;
                        if (blended < floorPos)
                        {
                            blockedNegativeMs = Math.Min(
                                TimelineJitterSeekThresholdMs,
                                blockedNegativeMs + (floorPos - blended).TotalMilliseconds);
                            blended = floorPos;
                        }
                        else if (stepMs < 0)
                        {
                            blockedNegativeMs = Math.Max(0, blockedNegativeMs + stepMs);
                        }

                        if (blended < TimeSpan.Zero) blended = TimeSpan.Zero;
                        if (validDuration is { } dBlend && blended > dBlend) blended = dBlend;
                        anchorWallMs = (long)Math.Round((blended - raw).TotalMilliseconds / rate);
                    }
                    else
                    {
                        blockedNegativeMs = 0;
                    }
                }
            }
            else if (!wasPlaying)
            {
                blockedNegativeMs = 0;
            }

            lastReportedPosition = raw;
            lastReportedTickMs = nowTick - anchorWallMs;
            lastReportedAtUtc = nowUtc.AddMilliseconds(-anchorWallMs);
            if (validUpdated) lastTimelineUpdatedUtc = timelineUpdatedUtc;
            if (!sameSample) lastSampleReceivedTickMs = nowTick;
        }

        wasPlaying = true;

        var effectiveMediaMs = Math.Max(-TimelineJitterSeekThresholdMs, (nowTick - lastReportedTickMs) * rate);
        var effectivePos = raw + TimeSpan.FromMilliseconds(effectiveMediaMs);
        if (effectivePos < TimeSpan.Zero) effectivePos = TimeSpan.Zero;
        if (validDuration is { } clampedDur && effectivePos > clampedDur) effectivePos = clampedDur;
        return (effectivePos, validDuration);
    }

    internal static bool IsOptimisticSeekSuperseded(
        TimeSpan? raw,
        DateTime timelineUpdatedUtc,
        TimeSpan optimisticTarget,
        long optimisticTickMs,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc,
        long nowTick)
    {
        if (nowTick < optimisticTickMs || nowTick - optimisticTickMs >= OptimisticSeekHoldMs)
            return true;

        if (raw is not { } r)
            return false;

        var hasValidUpdated = timelineUpdatedUtc.Year >= 2020;
        var updatedAdvanced = hasValidUpdated
            && (baseUpdatedUtc == DateTime.MinValue || timelineUpdatedUtc > baseUpdatedUtc);
        var movedFromBase = baseRaw is null
            || Math.Abs((r - baseRaw.Value).TotalMilliseconds) >= 400;
        var nearTarget = Math.Abs((r - optimisticTarget).TotalMilliseconds) < 1200;

        return (updatedAdvanced && movedFromBase) || (nearTarget && movedFromBase);
    }

    internal static TimeSpan? TryComputeOptimisticSeekPosition(
        TimeSpan? raw,
        TimeSpan? duration,
        DateTime timelineUpdatedUtc,
        bool isPlaying,
        TimeSpan? optimisticSeekPosition,
        long optimisticSeekTickMs,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc,
        long nowTick,
        double playbackRate = 1.0)
    {
        if (optimisticSeekPosition is not { } optPos)
            return null;

        if (IsOptimisticSeekSuperseded(
            raw,
            timelineUpdatedUtc,
            optPos,
            optimisticSeekTickMs,
            baseRaw,
            baseUpdatedUtc,
            nowTick))
        {
            return null;
        }

        var rate = NormalizePlaybackRate(playbackRate);
        var elapsed = isPlaying
            ? TimeSpan.FromMilliseconds(Math.Max(0, nowTick - optimisticSeekTickMs) * rate)
            : TimeSpan.Zero;
        var extrapolated = optPos + elapsed;
        return duration is { } d && d > TimeSpan.Zero
            ? ClampPosition(extrapolated, d)
            : extrapolated;
    }

    internal static TimeSpan InterpolateTimelinePosition(
        TimeSpan? timelineRaw,
        TimeSpan duration,
        DateTime timelineUpdatedUtc,
        bool isPlaying,
        TimeSpan lastReportedPosition,
        DateTime lastReportedAtUtc,
        DateTime lastTimelineUpdatedUtc,
        long lastReportedTickMs,
        bool wasPlaying,
        TimeSpan? lastValidPosition,
        long lastValidPositionTickMs,
        TimeSpan? optimisticSeekPosition,
        long optimisticSeekTickMs,
        TimeSpan? optimisticSeekBaseRaw,
        DateTime optimisticSeekBaseUpdatedUtc,
        DateTime nowUtc,
        long nowTick,
        double playbackRate = 1.0)
    {
        if (duration <= TimeSpan.Zero) return TimeSpan.Zero;
        var rate = NormalizePlaybackRate(playbackRate);

        if (TryComputeOptimisticSeekPosition(
            timelineRaw,
            duration,
            timelineUpdatedUtc,
            isPlaying,
            optimisticSeekPosition,
            optimisticSeekTickMs,
            optimisticSeekBaseRaw,
            optimisticSeekBaseUpdatedUtc,
            nowTick,
            rate) is { } optPos)
        {
            return optPos;
        }

        if (timelineRaw is { } raw)
        {
            var repPos = lastReportedPosition;
            var repUtc = lastReportedAtUtc;
            var tlUtc = lastTimelineUpdatedUtc;
            var repTick = lastReportedTickMs;
            var wasPlay = wasPlaying;
            double blockedNeg = 0;
            long lastSampleTick = 0;

            var (pos, _) = AdvanceTimelinePosition(
                raw,
                duration,
                isPlaying,
                timelineUpdatedUtc,
                nowUtc,
                nowTick,
                ref repPos,
                ref repUtc,
                ref tlUtc,
                ref repTick,
                ref wasPlay,
                ref blockedNeg,
                ref lastSampleTick,
                lastValidPosition,
                playbackRate: rate,
                prevPlaybackRate: rate);

            return ClampPosition(pos ?? TimeSpan.Zero, duration);
        }

        if (isPlaying && lastValidPosition is { } lastPos && lastValidPositionTickMs > 0)
        {
            var graceMs = nowTick - lastValidPositionTickMs;
            if (graceMs >= 0 && graceMs < 3000)
                return ClampPosition(lastPos + TimeSpan.FromMilliseconds(graceMs * rate), duration);
        }

        if (!isPlaying && lastValidPosition is { } pausedPos)
            return ClampPosition(pausedPos, duration);

        return TimeSpan.Zero;
    }
}
