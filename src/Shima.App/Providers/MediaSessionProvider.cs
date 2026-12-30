using System.Windows.Media;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Providers;

/// <summary>后台切歌通知载体，供非歌曲页时在右侧 Split 气泡短暂弹出新歌歌名与封面。</summary>
public sealed record MediaTrackBannerInfo(
    string Title,
    string Artist,
    ImageSource? Artwork,
    Color? AccentColor);

/// <summary>当前媒体时间轴快照，供岛体进度条渲染实时时间戳（如 01:24 / 03:48）与点击/拖拽定位。</summary>
public readonly record struct MediaTimelineSnapshot(
    TimeSpan Position,
    TimeSpan Duration,
    bool CanSeek,
    bool IsPlaying);

/// <summary>
/// 通过 WinRT 全局媒体传输控件（GSMTC）读取系统当前播放的任何媒体 ——
/// Spotify、网易云、QQ 音乐、浏览器视频都会上报到这里，不需要针对播放器做适配。
/// </summary>
public sealed partial class MediaSessionProvider : IIslandProvider
{
    private const string ProviderId = "media";

    /// <summary>
    /// 持有 <see cref="_refreshGate"/> 期间每个 WinRT 调用的超时上限。
    /// 卡死的播放器/浏览器会话会让 IAsyncOperation 永不完成，闸门随之永不释放，
    /// 之后所有刷新只会置 pending 标志 —— 超时后放弃本轮刷新，保证闸门总能释放。
    /// </summary>
    private static readonly TimeSpan WinRtCallTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WinRtRetryCallTimeout = TimeSpan.FromSeconds(3);
    internal static readonly int[] MetadataRetryDelaysMs = LyricsTimingCalibrator.MetadataRetryDelaysMs;
    internal static readonly int[] StrongReconcileDelaysMs = LyricsTimingCalibrator.StrongReconcileDelaysMs;
    internal static readonly int[] LightReconcileDelaysMs = LyricsTimingCalibrator.LightReconcileDelaysMs;
    internal const long SuspectedSwitchQuarantineMs = LyricsTimingCalibrator.SuspectedSwitchQuarantineMs;
    internal const long SuspectedSwitchQuarantineExtendedMs = LyricsTimingCalibrator.SuspectedSwitchQuarantineExtendedMs;
    internal const long MetadataReconcileCooldownMs = LyricsTimingCalibrator.MetadataReconcileCooldownMs;
    internal const long PastEndWatchdogThresholdMs = LyricsTimingCalibrator.PastEndWatchdogThresholdMs;
    internal static readonly long[] PastEndWatchdogBackoffMs = LyricsTimingCalibrator.PastEndWatchdogBackoffMs;
    internal const long NoTimelineReconcileIntervalMs = LyricsTimingCalibrator.NoTimelineReconcileIntervalMs;

    internal enum TimelineDivergenceKind
    {
        None = 0,
        TriggerReconcile = 1,
        QuarantineAndReconcile = 2,
    }

    internal enum SyntheticRefreshOutcome
    {
        TransientFailure = 0,
        Unchanged = 1,
        TrackChanged = 2,
    }

    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    /// <summary>
    /// 会话复选的互斥闸。CurrentSessionChanged 与 SessionsChanged 常常紧挨着响，
    /// 两次并发的接管会互相踩掉对方的事件订阅（一个 Detach 撤掉另一个刚订上的）。
    /// 用 WaitAsync(0) + pending 标志合并并发请求，既不排队阻塞也不丢更新。
    /// </summary>
    private readonly SemaphoreSlim _pickGate = new(1, 1);
    private readonly System.Threading.Timer _tickTimer;
    private readonly object _stateLock = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;

    private int _repickPending;
    // 0 = 无挂起刷新；1 = 轻量对账刷新（曲目未变且有封面时跳过缩略图 I/O）；2 = 完整刷新
    private int _refreshPendingMode;
    private int _attachFailureRepickCount;
    private int _delayedRepickScheduled;
    private const int MaxAttachFailureAutoRepicks = 2;
    private const int AttachFailureRepickDelayMs = 200;

    // 三个解耦子模块：封面抓取/缓存、歌词延迟与时间轴锚点/对账、网易云与曲目解析
    private readonly MediaArtworkCache _artworkCache = new();
    private readonly MediaCoverArtFetcher _coverArtFetcher = new();
    private readonly MediaArtworkCoordinatorAdapter _artworkHost;
    private readonly LyricsTimingCalibrator _timingCalibrator = new();
    private readonly MediaTimelineAnchorEngine _timelineEngine = new();
    private readonly MetadataReconcileScheduler _reconcileScheduler = new();

    internal Func<DateTime>? UtcClockForTest { get; set; }
    internal Action<TimelineDivergenceKind>? MetadataReconcileTriggeredForTest { get; set; }
    internal Func<bool, TimeSpan, CancellationToken, Task<SyntheticRefreshOutcome>>? MetadataRefreshProbeForTest { get; set; }
    internal int[]? MetadataRetryDelaysOverrideForTest { get; set; }
    internal int[]? StrongReconcileDelaysOverrideForTest { get; set; }
    internal int[]? LightReconcileDelaysOverrideForTest { get; set; }

    private DateTime UtcNow() => UtcClockForTest?.Invoke() ?? DateTime.UtcNow;

    /// <summary>
    /// 快照发布重入门闩（0 = 空闲，1 = 发布中）与合并挂起标志。
    /// 110ms 周期定时器若因 WinRT 调用或事件分发耗时超过周期而重入，并发 tick 直接返回以防回调在线程池叠加；
    /// 封面落地、会话切换、手动 seek 等直调入口繁忙时则置挂起标志并立即返回，
    /// 由当前持闸者退出前合并补跑，避免阻塞 UI 线程或丢失重要更新、产生乱序覆盖。
    /// </summary>
    private int _publishGate;
    private int _publishPending;
    private int _deferredMtaPublish;

    private string _cachedTitle = "";
    private string _cachedArtist = "";
    private string _cachedSearchArtist = "";
    private string _cachedAlbum = "";
    private string _cachedPlayerKey = "";
    private string _cachedSourceAppId = "";
    private TimeSpan? _cachedDuration;
    // 时间线可能先于媒体元数据切换，版本比对保留上一份已提交快照的时长。
    private TimeSpan? _committedDuration;
    private bool _cachedHasRealTitle;
    private bool _cachedSessionActive;
    private bool _cachedSessionPlaying;
    private double _cachedPlaybackRate = 1.0;
    private bool _cachedCanSeekControl = true;
    private bool _trackNotifyBaselineEstablished;
    private bool _currentTrackRecorded;
    private bool _suppressCurrentTrackRecordUntilChange;
    private string _lastRecordedKey = "";

    private enum PublishedMediaState { None, Playing, PausedDwell }
    private readonly NetEasePlaybackEvidence _netEaseEvidence = new();
    private readonly Func<NetEasePlaybackEvidence.Signal>? _netEaseSignalProbe;
    private readonly Func<long> _clockMs;
    private readonly Func<long> _unbiasedClockMs;
    private bool _netEaseAudioConfirmed;
    private long _audioDeviceGeneration;
    private PublishedMediaState _lastPublishedMediaState;
    private bool _syntheticSessionAttached;
    internal int LastScheduledTickDelayMsForTest { get; private set; } = -1;
    internal bool IsNetEaseAudioFallbackConfirmed { get { lock (_stateLock) return _netEaseAudioConfirmed; } }

    // 最近播放持久化存储与串行异步写入链（零空闲线程，严格保序，绝不阻塞 PublishFromCache）
    private readonly RecentMediaStore _recentStore;
    private readonly MusicPlayerIconResolver _iconResolver;
    internal Action<string, ImageSource?>? SourceAppIconArrivedForTest { get; set; }
    private static readonly Lazy<RecentMediaStore> SharedRecentStore = new(() =>
    {
        var store = new RecentMediaStore();
        store.Load();
        return store;
    });

    internal static RecentMediaStore DefaultRecentStore => SharedRecentStore.Value;
    private long _seekGeneration;
    private long _earPlaybackGeneration;
    internal long SeekGeneration { get { lock (_stateLock) return _seekGeneration; } }
    private long _recentWriteGeneration;
    private bool _recentWriteClosed;

    private bool _languageSubscribed;
    private bool _hasActiveOrPausedMedia;
    private bool _ignoreBrowserMedia;
    private bool _disposed;

    // ===== 歌词 =====

    /// <summary>歌词服务。为 null 表示功能关闭（默认如此，它要联网）。</summary>
    private LyricsService? _lyrics;

    /// <summary>当前曲目的歌词行；null = 没有或还没拉到。</summary>
    private LyricLine[]? _lyricLines;

    private bool _lyricsUseAmllTtml = true;
    private bool _lyricsUseLrclib = true;
    private int _currentLyricSource;
    private long _lyricConfigGeneration;
    private int _lyricFetchSuspendDepth;

    /// <summary>当前生效的歌词源（线程安全读取）。</summary>
    public LyricSourceKind CurrentLyricSource => (LyricSourceKind)Volatile.Read(ref _currentLyricSource);

    /// <summary>当前生效歌词源发生变化时在锁外触发（含切歌、关闭歌词或无会话时复位为 <see cref="LyricSourceKind.None"/>）。</summary>
    public event Action<LyricSourceKind>? LyricSourceChanged;

    /// <summary>是否优先查询社区 CC0 AMLL TTML 精校词库（仅在歌词开启时生效）。</summary>
    public bool LyricsUseAmllTtml
    {
        get { lock (_stateLock) return _lyricsUseAmllTtml; }
        set => SetLyricSourcesCore(useAmllTtml: value, useLrclib: null);
    }

    /// <summary>是否启用 LRCLIB 开源词库（仅在歌词开启时生效）。</summary>
    public bool LyricsUseLrclib
    {
        get { lock (_stateLock) return _lyricsUseLrclib; }
        set => SetLyricSourcesCore(useAmllTtml: null, useLrclib: value);
    }

    /// <summary>原子更新多源歌词策略开关，变化时清空缓存并立即重发快照。</summary>
    public void SetLyricSources(bool useAmllTtml, bool useLrclib)
        => SetLyricSourcesCore(useAmllTtml, useLrclib);

    private void SetLyricSourcesCore(bool? useAmllTtml, bool? useLrclib)
    {
        LyricsService? lyricsToClear = null;
        bool sourceReset = false;

        lock (_stateLock)
        {
            var nextAmll = useAmllTtml ?? _lyricsUseAmllTtml;
            var nextLrclib = useLrclib ?? _lyricsUseLrclib;
            if (_lyricsUseAmllTtml == nextAmll && _lyricsUseLrclib == nextLrclib)
                return;

            _lyricsUseAmllTtml = nextAmll;
            _lyricsUseLrclib = nextLrclib;
            _lyricLines = null;
            _lyricConfigGeneration++;

            if (_lyrics is not null)
            {
                _lyrics.EnableAmllTtml = nextAmll;
                _lyrics.EnableLrclib = nextLrclib;
                lyricsToClear = _lyrics;
            }

            sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
        }

        lyricsToClear?.ClearLyricCache();
        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
        SchedulePublishFromCache();
    }

    private bool TrySetCurrentLyricSourceLocked(LyricSourceKind source)
    {
        var prev = (LyricSourceKind)Interlocked.Exchange(ref _currentLyricSource, (int)source);
        return prev != source;
    }

    private void NotifyLyricSourceChanged(LyricSourceKind source)
    {
        if (IsDisposed) return;
        try
        {
            LyricSourceChanged?.Invoke(source);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] LyricSourceChanged 回调异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 外语歌词的翻译显示方式，由 App 从配置注入，也可在托盘里随时改。
    ///
    /// 改完立刻重发一次：不然要等到下一句才看得出切换生效，
    /// 慢歌一句能唱十几秒，那时用户早就以为菜单没起作用了。
    /// </summary>
    public LyricTranslationMode TranslationMode
    {
        get;
        set
        {
            if (field == value) return;
            var wasOriginalOnly = field == LyricTranslationMode.OriginalOnly;
            field = value;
            if (wasOriginalOnly && value != LyricTranslationMode.OriginalOnly)
            {
                // 从 OriginalOnly 切回需译文模式时清掉行缓存，以便 LRCLIB 轨道补拉网易云交叉校核译文
                lock (_stateLock)
                {
                    _lyricLines = null;
                    _lyricConfigGeneration++;
                }
            }
            SchedulePublishFromCache();
        }
    } = LyricTranslationMode.Both;

    private readonly RoseInterludeStabilizer _roseStabilizer = new();
    internal Func<string?, string?, bool?>? PlayerAudioActiveProbeForTest { get; set; }
    internal Func<(bool Available, long ReadyTickMs, long LastSignalTickMs, string? DeviceId)>? AudioPulseStateProbeForTest { get; set; }
    internal Func<long>? AudioStutterTickProbeForTest { get; set; }

    /// <summary>单曲歌词偏移解析器（从 AppConfig 只读快照无锁读取；传入曲目键返回附加毫秒偏移）。</summary>
    public Func<string, int>? TrackLyricOffsetResolver { get; set; }

    public Func<string, int>? PlayerLyricOffsetResolver { get; set; }
    private string _lastNotifiedPlayerKey = "";

    public string GetCurrentLyricPlayerKey()
    {
        lock (_stateLock)
            return _disposed || !_cachedSessionActive ? "" : _cachedPlayerKey;
    }

    private TrackLyricOffsetTarget? _lastNotifiedTrackTarget;

    /// <summary>当前播放器或曲目变化、清空时触发，供设置页刷新两个偏移目标。</summary>
    public event Action? CurrentTrackChanged;

    /// <summary>返回当前活跃曲目的单曲偏移目标信息；无活跃曲目或无真实歌名时返回 null。</summary>
    public TrackLyricOffsetTarget? GetCurrentTrackOffsetTarget()
    {
        lock (_stateLock)
        {
            if (_disposed || !_cachedSessionActive || !_cachedHasRealTitle || string.IsNullOrWhiteSpace(_cachedTitle))
                return null;

            var key = AppConfig.BuildTrackLyricOffsetKey(
                _cachedTitle,
                _cachedArtist,
                ExtractSourceTrackId(_cachedSourceAppId, _cachedGenre));
            if (string.IsNullOrEmpty(key)) return null;
            return new TrackLyricOffsetTarget(key, _cachedTitle, _cachedArtist);
        }
    }

    /// <summary>播放器或单曲偏移变更后立刻重发当前状态，使歌词和对应动效同步。</summary>
    public void RefreshTrackLyricOffset() => SchedulePublishFromCache();

    private void NotifyCurrentTrackChangedIfNeeded(TrackLyricOffsetTarget? nextTarget)
    {
        bool changed;
        lock (_stateLock)
        {
            var playerKey = _cachedSessionActive ? _cachedPlayerKey : "";
            if (_disposed || (_lastNotifiedTrackTarget == nextTarget && _lastNotifiedPlayerKey == playerKey))
                return;
            _lastNotifiedPlayerKey = playerKey;
            _lastNotifiedTrackTarget = nextTarget;
            changed = true;
        }
        if (!changed || IsDisposed) return;
        try { CurrentTrackChanged?.Invoke(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] CurrentTrackChanged 回调异常: {ex.Message}");
        }
    }

    /// <summary>当前活跃播放器经 WASAPI 首帧出声实测自校准的管道延迟修正量（ms，0 表示尚未完成采样或与基准一致）。</summary>
    public int CurrentPipelineCalibrationDeltaMs => _timingCalibrator.CurrentPipelineCalibrationDeltaMs;

    /// <summary>播放器管道延迟自校准值更新时触发（供设置页状态行刷新）。</summary>
    public event Action<int>? PipelineCalibrationChanged;

    private void UpdatePipelineCalibrationDelta(int nextDelta, bool republish)
    {
        var (prev, _) = _timingCalibrator.ExchangeCalibrationDelta(nextDelta);
        if (prev != nextDelta && !IsDisposed)
        {
            try { PipelineCalibrationChanged?.Invoke(nextDelta); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[media] PipelineCalibrationChanged 回调异常: {ex.Message}");
            }
        }
        if (republish && !IsDisposed)
            SchedulePublishFromCache();
    }

    private void SyncAudioPulseCalibrationArmed()
        => _timingCalibrator.SyncAudioPulseCalibrationArmed(_stateLock);

    /// <summary>设置当前音频输出设备 ID，按设备隔离自校准样本桶并作废跨设备残留待采样臂。</summary>
    public void SetAudioOutputDeviceId(string? outputDeviceId)
    {
        var normalized = string.IsNullOrWhiteSpace(outputDeviceId) ? null : outputDeviceId.Trim();
        string appId, genre;
        bool active;
        lock (_stateLock)
        {
            if (_disposed) return;
            _timingCalibrator.SetAuthoritativeOutputDeviceLocked(normalized);
            active = _cachedSessionActive && (_session is not null || _syntheticSessionAttached);
            appId = _cachedSourceAppId;
            genre = _cachedGenre;
        }

        var nextDelta = _timingCalibrator.ApplyOutputDeviceChange(
            normalized, isAudioOutputChangedEvent: false, active, appId, genre, _stateLock, out _);
        UpdatePipelineCalibrationDelta(nextDelta, republish: false);
    }

    internal void HandleAudioOnset(long onsetTickMs)
    {
        var updated = _timingCalibrator.HandleAudioOnset(
            _stateLock,
            () => IsDisposed,
            () =>
            {
                if (_disposed || !_cachedSessionActive || !_cachedSessionPlaying
                    || (_session is null && !_syntheticSessionAttached))
                {
                    return (false, "", "", false);
                }
                return (true, _cachedSourceAppId, _cachedGenre, _session is not null);
            },
            onsetTickMs,
            AudioPulseStateProbeForTest,
            PlayerAudioActiveProbeForTest,
            AudioStutterTickProbeForTest,
            out var newDelta,
            out var hasRealSession);

        if (updated)
            UpdatePipelineCalibrationDelta(newDelta, republish: hasRealSession);
    }

    /// <summary>绑定 WASAPI 音频脉冲采集器以启用中途续播首帧出声管道延迟自校准。</summary>
    public void BindAudioPulse(AudioPulse? audioPulse)
        => _timingCalibrator.BindAudioPulse(_stateLock, () => _disposed, audioPulse, HandleAudioOnset);

    /// <summary>
    /// 用户歌词微调偏移（毫秒）。正数延后、负数提前。由 App 按当前输出设备（扬声器 / 耳机）
    /// 从配置里挑对应的那个值注入，设置页可实时改。
    /// </summary>
    public int LyricOffsetMs
    {
        get => _timingCalibrator.LyricOffsetMs;
        set
        {
            if (_timingCalibrator.TrySetLyricOffset(_stateLock, value))
                SchedulePublishFromCache();
        }
    }

    /// <summary>
    /// 当前输出设备的自动校准音频延迟（毫秒，如 AirPods 蓝牙 A2DP 延迟；有线 / 内置为 0）。
    /// 由 App 从 <see cref="AudioDeviceService.CurrentOutput"/> 实时注入。
    /// </summary>
    public int OutputLatencyMs
    {
        get => _timingCalibrator.OutputLatencyMs;
        set
        {
            if (_timingCalibrator.TrySetOutputLatency(_stateLock, value))
                SchedulePublishFromCache();
        }
    }

    /// <summary>
    /// 原子更新用户偏移与当前输出设备自动延迟，仅在任一值变化时在后台线程池重发一次快照，绝不阻塞 UI 线程。
    /// </summary>
    public void SetLyricTiming(int userOffsetMs, int outputLatencyMs)
    {
        if (_timingCalibrator.TrySetLyricTiming(_stateLock, userOffsetMs, outputLatencyMs))
            SchedulePublishFromCache();
    }

    /// <summary>将快照发布异步派发到线程池，避免设置页滑块/切换音频设备等 UI 线程回调同步调用 WinRT 导致卡死。</summary>
    private void SchedulePublishFromCache()
    {
        if (IsDisposed) return;
        bool hasSession;
        lock (_stateLock) hasSession = _session is not null;
        if (!hasSession)
        {
            // 无活跃 WinRT 会话时无跨进程调用，直接同步发布保持即时一致性
            PublishFromCache();
            return;
        }
        ThreadPool.QueueUserWorkItem(static state => ((MediaSessionProvider)state!).PublishFromCache(), this);
    }

    /// <summary>SMTC 的 Genre 字段。InfLink 会把网易云歌曲 ID 塞在这里。</summary>
    private string _cachedGenre = "";

    private const int TitleHoldMs = LyricsTimingCalibrator.TitleHoldMs;
    internal const int LyricAnimationLeadMs = LyricsTimingCalibrator.LyricAnimationLeadMs;
    internal const int MinLyricWakeDelayMs = LyricsTimingCalibrator.MinLyricWakeDelayMs;
    internal const int NeteasePipelineLeadMs = LyricsTimingCalibrator.NeteasePipelineLeadMs;
    internal const int TickWithLyricsMs = LyricsTimingCalibrator.TickWithLyricsMs;
    internal const int TickPlainMs = LyricsTimingCalibrator.TickPlainMs;

    // 诊断日志节流时间戳（毫秒单调时钟），避免高频刷新刷屏
    private readonly Dictionary<string, long> _diagLastLogTicks = new(StringComparer.Ordinal);

    private void LogDiagRateLimited(string category, string message, int minIntervalMs = 5000)
    {
        if (!Diag.Enabled) return;

        var now = Environment.TickCount64;
        lock (_diagLastLogTicks)
        {
            if (_diagLastLogTicks.TryGetValue(category, out var last)
                && now >= last
                && now - last < minIntervalMs)
            {
                return;
            }
            _diagLastLogTicks[category] = now;
        }

        Diag.Log($"[media:{category}] {message}");
    }

    /// <summary>
    /// 开启或关闭歌词。开启时才会联网 —— 这个开关同时是隐私开关，
    /// 关掉之后不会再有任何请求发往第三方。
    /// </summary>
    public void SetLyricsEnabled(bool enabled)
    {
        LyricsService? toDispose = null;
        bool sourceReset = false;

        lock (_stateLock)
        {
            if (_disposed) return;

            if (enabled)
            {
                if (_lyrics is null)
                {
                    _lyrics = new LyricsService
                    {
                        EnableAmllTtml = _lyricsUseAmllTtml,
                        EnableLrclib = _lyricsUseLrclib,
                    };
                }
                else
                {
                    _lyrics.EnableAmllTtml = _lyricsUseAmllTtml;
                    _lyrics.EnableLrclib = _lyricsUseLrclib;
                }
            }
            else
            {
                toDispose = _lyrics;
                _lyrics = null;
                _lyricLines = null;
                sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
            }
        }

        toDispose?.Dispose();
        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);

        // 异步派发到线程池刷新并按最新歌词开关重算发布周期，避免在 UI 线程同步调用 WinRT
        SchedulePublishFromCache();
    }

    // The periodic timer serves on-screen progress and lyrics. SMTC event callbacks
    // keep recording track, pause and resume changes even with no visual consumer.
    private volatile bool _visualsSuspended;

    internal void SetVisualsSuspended(bool suspended)
    {
        lock (_stateLock)
        {
            if (_disposed || _visualsSuspended == suspended) return;
            _visualsSuspended = suspended;
            if (suspended) _tickTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        if (!suspended) SchedulePublishFromCache();
    }

    internal bool CachedPlaybackActive
    {
        get { lock (_stateLock) return !_disposed && _cachedSessionActive && _cachedSessionPlaying; }
    }

    private void SetTickTimer(TimeSpan period)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            try { _tickTimer.Change(period, period); } catch (ObjectDisposedException) { }
        }
    }

    private void ScheduleNextTick(GlobalSystemMediaTransportControlsSession session, int dueMs, int periodMs)
    {
        lock (_stateLock)
        {
            if (_disposed || !ReferenceEquals(_session, session)) return;
            if (_visualsSuspended) return;
            var due = dueMs < 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(dueMs);
            var period = dueMs < 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(periodMs);
            try { _tickTimer.Change(due, period); } catch (ObjectDisposedException) { }
        }
    }

    internal LyricsService? LyricsDiagnostics
    {
        get { lock (_stateLock) return _lyrics; }
    }

    public MediaSessionProvider() : this(recentStore: null) { }

    public MediaSessionProvider(RecentMediaStore? recentStore)
        : this(recentStore, netEaseSignalProbe: null, clockMs: null)
    {
    }

    internal MediaSessionProvider(
        RecentMediaStore? recentStore,
        Func<NetEasePlaybackEvidence.Signal>? netEaseSignalProbe,
        Func<long>? clockMs = null,
        Func<long>? unbiasedClockMs = null,
        MusicPlayerIconResolver? iconResolver = null)
    {
        _artworkHost = new MediaArtworkCoordinatorAdapter(this);
        _netEaseSignalProbe = netEaseSignalProbe;
        _clockMs = clockMs ?? (static () => Environment.TickCount64);
        _unbiasedClockMs = unbiasedClockMs ?? (clockMs is not null ? _clockMs : LyricsTimingCalibrator.QueryUnbiasedClockMs);
        _tickTimer = new System.Threading.Timer(_ => OnPublishTimerTick(), null, Timeout.Infinite, Timeout.Infinite);
        _recentStore = recentStore ?? DefaultRecentStore;
        _iconResolver = iconResolver ?? MusicPlayerIconResolver.Shared;
        _recentStore.Changed += OnRecentStoreChanged;
    }

    /// <summary>
    /// 基于总单调时钟与不含系统休眠时间的无偏中断时钟之差，提取真实 OS 休眠/挂起时长（ms）。
    /// </summary>
    internal static long ComputeOsSleepGapMs(long tickGapMs, long unbiasedGapMs)
        => LyricsTimingCalibrator.ComputeOsSleepGapMs(tickGapMs, unbiasedGapMs);

    /// <summary>
    /// 音频输出设备变化时调用：立即清空网易云 Opened 音频证据缓存、作废管道自校准待采样臂并切换设备桶，
    /// 防止旧设备的静音宽限窗口或旧设备管道自校准延迟延续到新设备。
    /// </summary>
    public void NotifyAudioOutputChanged(string? outputDeviceId = null)
    {
        var normalized = string.IsNullOrWhiteSpace(outputDeviceId) ? null : outputDeviceId.Trim();
        bool hasRealSession;
        bool shouldRepublish;
        string appId;
        string genre;
        bool active;
        lock (_stateLock)
        {
            if (_disposed) return;
            _audioDeviceGeneration++;
            _timingCalibrator.SetAuthoritativeOutputDeviceLocked(normalized);
            var wasFallback = _netEaseAudioConfirmed;
            _netEaseEvidence.Reset();
            hasRealSession = _session is not null;
            active = _cachedSessionActive && (hasRealSession || _syntheticSessionAttached);
            appId = _cachedSourceAppId;
            genre = _cachedGenre;
            shouldRepublish = hasRealSession
                && (wasFallback || NetEasePlaybackEvidence.Applicable(
                    _cachedSourceAppId,
                    _cachedHasRealTitle,
                    PlaybackStatus.Opened));
        }

        var nextDelta = _timingCalibrator.ApplyOutputDeviceChange(
            normalized, isAudioOutputChangedEvent: true, active, appId, genre, _stateLock, out var prevDelta);
        UpdatePipelineCalibrationDelta(nextDelta, republish: hasRealSession && (shouldRepublish || prevDelta != nextDelta));
    }

    public string Id => ProviderId;

    public event Action<IslandActivity?>? ActivityChanged;

    /// <summary>后台切到一首新的真实曲目时触发（冷启动首帧基线不误弹，同曲仅补全艺人/封面不重复弹）。</summary>
    public event Action<MediaTrackBannerInfo>? TrackChanged;

    /// <summary>当前曲目延迟封面或追查封面落地后触发，用于平滑补齐仍在展示中的右侧歌名气泡封面。</summary>
    public event Action<MediaTrackBannerInfo>? TrackArtworkUpdated;

    /// <summary>从无媒体会话/已停止状态首次开始播放曲目时触发（暂停后恢复不触发）。</summary>
    public event Action? FreshPlaybackStarted;

    /// <summary>最近播放记录列表（按最近播放时间倒序的只读快照，持久化于本机）。</summary>
    public IReadOnlyList<RecentMediaItem> RecentTracks => _recentStore.GetItems();

    /// <summary>最近播放列表或条目封面变更时触发（可能在后台线程触发，UI 需自行 marshal）。</summary>
    public event Action? RecentTracksChanged;

    /// <summary>当前是否存在活跃的播放/暂停媒体会话。</summary>
    public bool HasActiveMedia
    {
        get
        {
            GlobalSystemMediaTransportControlsSession? session;
            bool fallbackConfirmed;
            lock (_stateLock)
            {
                if (_disposed) return false;
                session = _session;
                fallbackConfirmed = _netEaseAudioConfirmed;
            }
            if (session is null) return false;
            try
            {
                var status = session.GetPlaybackInfo()?.PlaybackStatus;
                return status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                    or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
                    || (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened && fallbackConfirmed);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>是否忽略浏览器（Chrome / Edge / Firefox / Brave 等）的 SMTC 媒体会话与最近播放采集。</summary>
    public bool IgnoreBrowserMedia
    {
        get
        {
            lock (_stateLock) return _ignoreBrowserMedia;
        }
        set => SetIgnoreBrowserMedia(value);
    }

    /// <summary>
    /// 实时切换是否忽略浏览器媒体会话。开启时若当前附着的正是浏览器会话，会立刻重选并退场；
    /// 关闭时会立刻重选以便恢复接管活跃的浏览器媒体。
    /// </summary>
    public void SetIgnoreBrowserMedia(bool ignore)
    {
        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        var changed = false;

        lock (_stateLock)
        {
            if (_ignoreBrowserMedia != ignore)
            {
                _ignoreBrowserMedia = ignore;
                changed = true;
            }
            if (!_disposed)
                manager = _manager;
        }

        if (changed && manager is not null)
        {
            _ = AttachBestAsync(manager);
        }
    }

    /// <summary>判断 SMTC 来源 AppId 是否属于常见浏览器。</summary>
    public static bool IsBrowserSource(string? sourceAppId)
        => RecentMediaStore.IsBrowserSource(sourceAppId);

    /// <summary>纯逻辑辅助：判断在当前过滤开关下是否应忽略给定来源 AppId 的媒体会话。</summary>
    internal static bool ShouldIgnoreSessionSource(string? sourceAppId, bool ignoreBrowserMedia)
        => ignoreBrowserMedia && IsBrowserSource(sourceAppId);

    /// <summary>最近播放条目数量。</summary>
    public int RecentMediaCount => _recentStore.Count;

    /// <summary>统计最近播放记录与本地封面缓存占用的总字节数。</summary>
    public long GetRecentMediaStorageSizeBytes() => _recentStore.GetStorageSizeBytes();

    /// <summary>从最近播放历史中移除单条曲目并同步清理孤立封面缓存。</summary>
    public bool RemoveRecentTrack(RecentMediaItem item) => _recentStore.Remove(item);

    /// <summary>清空全部最近播放历史与本地封面缓存（与 <see cref="TryClearRecentTracks"/> 等价），返回磁盘与封面清理是否全部成功。</summary>
    public bool TryClearRecentMedia() => TryClearRecentTracks();

    /// <summary>清空全部最近播放历史与本地封面缓存，返回磁盘与封面清理是否全部成功。</summary>
    public bool TryClearRecentTracks()
    {
        Task pendingTail;
        var clearBarrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 先在队列锁内递增代际并推进 Store 写入纪元，随后挂入清空屏障：
        // 1) 未执行的旧任务会在出队时被 _recentWriteGeneration 直接跳过；
        // 2) 已在慢 I/O 中阻塞的旧任务苏醒后也会被 Store 写入纪元拦截，绝不在清空后写回；
        // 3) 清空完成前新入队的下一代任务排在 clearBarrier 之后，防止新写入被随后执行的 TryClear 误删。
        lock (_recentStore.WriteQueueLock)
        {
            Interlocked.Increment(ref _recentWriteGeneration);
            _recentStore.AdvanceWriteEpoch();
            pendingTail = _recentStore.WriteTail;
            _recentStore.WriteTail = _recentStore.WriteTail.ContinueWith(
                static (_, state) => ((TaskCompletionSource)state!).Task,
                clearBarrier,
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }

        // 短超时有界等待已入队任务收尾，避免旧写入卡死时无限阻塞 UI 线程
        if (!pendingTail.IsCompleted)
        {
            try { pendingTail.Wait(TimeSpan.FromMilliseconds(200)); } catch { }
        }

        try
        {
            var cleared = _recentStore.TryClearAfterQueueBarrier();
            if (cleared)
            {
                lock (_stateLock)
                {
                    _artworkCache.DropBytes();
                    _currentTrackRecorded = false;
                    _suppressCurrentTrackRecordUntilChange = _cachedHasRealTitle;
                    _lastRecordedKey = "";
                }
            }
            return cleared;
        }
        finally
        {
            clearBarrier.TrySetResult();
        }
    }

    /// <summary>清空全部最近播放历史与本地封面缓存（与 <see cref="ClearRecentTracks"/> 等价）。</summary>
    public void ClearRecentMedia() => _ = TryClearRecentMedia();

    /// <summary>清空全部最近播放历史与本地封面缓存。</summary>
    public void ClearRecentTracks() => _ = TryClearRecentTracks();

    private void OnLanguageChanged(UiLanguage _)
    {
        bool shouldRepublish;
        lock (_stateLock)
        {
            shouldRepublish = !_disposed && _session is not null
                && (!_cachedHasRealTitle || MusicPlayerIconResolver.TryMatchMusicPlatform(_cachedSourceAppId, out string _));
        }

        if (shouldRepublish) SchedulePublishFromCache();
    }

    private void OnRecentStoreChanged()
    {
        if (_disposed) return;
        try
        {
            RecentTracksChanged?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] RecentTracksChanged 回调异常: {ex.Message}");
        }
    }

    private void EnqueueRecentStoreWrite(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (_recentStore.WriteQueueLock)
        {
            if (_recentWriteClosed) return;
            var gen = Interlocked.Read(ref _recentWriteGeneration);
            var epoch = _recentStore.CurrentWriteEpoch;
            EnqueueRecentStoreWriteLocked(work, gen, epoch);
        }
    }

    private void EnqueueRecentStoreWriteWithGeneration(Action work, long expectedGeneration, long expectedEpoch)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (_recentStore.WriteQueueLock)
        {
            if (_recentWriteClosed) return;
            if (expectedGeneration != Interlocked.Read(ref _recentWriteGeneration))
                return;
            EnqueueRecentStoreWriteLocked(work, expectedGeneration, expectedEpoch);
        }
    }

    private void EnqueueRecentStoreWriteLocked(Action work, long expectedGeneration, long expectedEpoch)
    {
        _recentStore.WriteTail = _recentStore.WriteTail.ContinueWith(
            static async (_, state) =>
            {
                var (provider, action, gen, epoch) =
                    ((MediaSessionProvider Provider, Action Action, long Gen, long Epoch))state!;

                if (gen != Interlocked.Read(ref provider._recentWriteGeneration))
                {
                    Diag.Log($"[media] 跳过过期队列写回 (capturedGen={gen}, currentGen={Interlocked.Read(ref provider._recentWriteGeneration)})");
                    return;
                }

                using (provider._recentStore.EnterWriteEpochScope(epoch))
                {
                    if (gen != Interlocked.Read(ref provider._recentWriteGeneration))
                        return;

                    try
                    {
                        action();
                        // 独占锁可能在本次事件后才释放。仅在仍欠写时于同一个串行队列重试。
                        if (provider._recentStore.HasPendingSave)
                        {
                            await Task.Delay(300).ConfigureAwait(false);
                            provider._recentStore.RetryPendingSave();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[media] 最近播放落盘失败: {ex.Message}");
                        Diag.Log($"[media] 最近播放落盘异常 ({ex.GetType().Name}): {ex.Message}");
                    }
                }
            },
            (this, work, expectedGeneration, expectedEpoch),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();
    }

    internal Task FlushRecentWritesForTestAsync()
    {
        lock (_recentStore.WriteQueueLock) return _recentStore.WriteTail;
    }

    internal static bool ShouldNotifyTrackChange(
        bool baselineEstablished,
        bool hasRealTitle,
        string prevTitle,
        string prevArtist,
        bool prevHasRealTitle,
        string nextTitle,
        string nextArtist)
        => NetEaseTrackResolver.ShouldNotifyTrackChange(
            baselineEstablished, hasRealTitle, prevTitle, prevArtist, prevHasRealTitle, nextTitle, nextArtist);

    /// <summary>
    /// 检测是否从"未在听歌（无会话或已停止）"首次进入播放态。
    /// 暂停态仍保持 <paramref name="nextHadSessionOrPaused"/> 为 true，避免暂停恢复误触发。
    /// </summary>
    internal static bool DetectFreshPlaybackStart(
        bool prevHadSessionOrPaused,
        bool nowPlaying,
        bool nowPaused,
        out bool nextHadSessionOrPaused)
        => NetEaseTrackResolver.DetectFreshPlaybackStart(
            prevHadSessionOrPaused, nowPlaying, nowPaused, out nextHadSessionOrPaused);

    /// <summary>判断本次媒体状态是否应当写入最近播放历史（纯函数）。</summary>
    internal static bool ShouldRecordRecentTrack(
        bool hasRealTitle,
        bool isPlaying,
        bool currentTrackRecorded,
        string lastRecordedKey,
        string prevTitle,
        string prevArtist,
        bool prevHasRealTitle,
        string nextTitle,
        string nextArtist)
        => NetEaseTrackResolver.ShouldRecordRecentTrack(
            hasRealTitle, isPlaying, currentTrackRecorded, lastRecordedKey,
            prevTitle, prevArtist, prevHasRealTitle, nextTitle, nextArtist);

#if DEBUG
    /// <summary>诊断计数：属性变更事件 / 被闸门丢弃 / 实际解码封面 / 追查命中。</summary>
    internal static int DebugEventCount;
    internal static int DebugDroppedCount;
    internal static int DebugArtLoadCount;
    internal static int DebugChaseHitCount;

    /// <summary>当前生效的缩略图哈希，与 tools/MediaProbe 的输出同格式，可直接对比。</summary>
    internal static string DebugThumbHash = "";
#endif

    /// <summary>
    /// 歌词链路状态：off / 行数 / 有无 timeline / 命中缓存与网络次数。
    /// 不加 #if DEBUG —— 歌词"没显示"有五种原因（功能关、没拉到、匹配失败、
    /// 播放器没给进度、间奏），肉眼完全分不清，线上也需要能问出来。
    /// </summary>
    internal static string DebugLyricState = "init";

    internal bool IsDisposed
    {
        get { lock (_stateLock) return _disposed; }
    }

    private GlobalSystemMediaTransportControlsSession? GetSession()
    {
        lock (_stateLock) return _session;
    }

    private void UnsubscribeManager(GlobalSystemMediaTransportControlsSessionManager? manager)
    {
        if (manager is null) return;
        try
        {
            manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            manager.SessionsChanged -= OnSessionsChanged;
        }
        catch { }
    }

    private void DetachAndUnsubscribeSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null) return;
        try { session.MediaPropertiesChanged -= OnMediaPropertiesChanged; } catch { }
        try { session.PlaybackInfoChanged -= OnPlaybackInfoChanged; } catch { }
        try { session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged; } catch { }
    }

    private void RollbackDisposedStartup(GlobalSystemMediaTransportControlsSessionManager? manager)
    {
        lock (_stateLock)
        {
            _manager = null;
            _hasActiveOrPausedMedia = false;
            if (_languageSubscribed)
            {
                Loc.Changed -= OnLanguageChanged;
                _languageSubscribed = false;
            }
        }

        CancelChase();
        CancelMetadataRetry();
        CancelReconcileFollowup();
        UnsubscribeManager(manager);
        DetachSession();
    }

    public async Task StartAsync()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
        }

        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                .AsTask()
                .ConfigureAwait(false);

            lock (_stateLock)
            {
                if (_disposed) return;
                _manager = manager;
                if (!_languageSubscribed)
                {
                    Loc.Changed += OnLanguageChanged;
                    _languageSubscribed = true;
                }
            }

            manager.CurrentSessionChanged += OnCurrentSessionChanged;

            // SessionsChanged 也要订：更丰富的那个会话可能**后到**（InfLink 比网易云
            // 原生 SMTC 晚注册），而它到达时"当前会话"没变，CurrentSessionChanged 不会响。
            // 只订前者就会一直挂在先到的那个残缺会话上。
            manager.SessionsChanged += OnSessionsChanged;

            bool disposedAfterSubscribe;
            lock (_stateLock)
            {
                disposedAfterSubscribe = _disposed;
            }
            if (disposedAfterSubscribe)
            {
                RollbackDisposedStartup(manager);
                return;
            }

            // 启动选会话与事件触发的 AttachBestAsync 共用 _pickGate：上面已订阅事件，
            // 若不加闸两条路径可能并发选中同一会话并各挂一次 handler（事件重复触发）。
            // 这里阻塞等待而不是 WaitAsync(0)，保证启动选择一定执行。
            await _pickGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // 启动这次会完整复选，事件路径此前留下的 pending 已被覆盖
                Interlocked.Exchange(ref _repickPending, 0);

                var picked = await PickSessionAsync(manager).ConfigureAwait(false);

                bool disposedAfterPick;
                lock (_stateLock)
                {
                    disposedAfterPick = _disposed;
                }
                if (disposedAfterPick)
                {
                    RollbackDisposedStartup(manager);
                    return;
                }

                AttachSession(picked);
            }
            finally
            {
                _pickGate.Release();
                // 持闸期间到达的会话事件只置了 pending，由这里接手补选
                if (!IsDisposed && Volatile.Read(ref _repickPending) == 1)
                {
                    _ = AttachBestAsync(manager);
                }
            }

            bool disposedAfterAttach;
            lock (_stateLock)
            {
                disposedAfterAttach = _disposed;
            }
            if (disposedAfterAttach)
            {
                RollbackDisposedStartup(manager);
            }
        }
        catch (Exception ex)
        {
            if (IsDisposed)
            {
                RollbackDisposedStartup(manager);
                return;
            }

            // 媒体服务不可用时静默降级，不能因为一个 Provider 挂掉整个岛
            System.Diagnostics.Debug.WriteLine($"[media] 初始化失败: {ex.Message}");
            LogDiagRateLimited("start", $"初始化失败 ({ex.GetType().Name}): {ex.Message}");
            ActivityChanged?.Invoke(null);
        }
    }

    public void Stop()
    {
        LyricsService? lyricsToDispose;
        GlobalSystemMediaTransportControlsSessionManager? manager;

        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _hasActiveOrPausedMedia = false;

            _timingCalibrator.UnbindOnStopLocked();

            lyricsToDispose = _lyrics;
            _lyrics = null;
            _lyricLines = null;
            _ = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);

            manager = _manager;
            _manager = null;
            if (_languageSubscribed)
            {
                Loc.Changed -= OnLanguageChanged;
                _languageSubscribed = false;
            }

            try { _tickTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            try { _tickTimer.Dispose(); } catch { }
        }

        CancelChase();
        CancelMetadataRetry();
        CancelReconcileFollowup();
        UnsubscribeManager(manager);
        DetachSession();
        _recentStore.Changed -= OnRecentStoreChanged;
        lyricsToDispose?.Dispose();

        // 仅关闭该 Provider 的入口。已接收的进度更新继续排空，下一实例接在同一存储的队尾。
        lock (_recentStore.WriteQueueLock) _recentWriteClosed = true;
    }

    internal void StopForShutdown()
    {
        Stop();
        FlushRecentWritesOnShutdown(_recentStore);
    }

    internal static void FlushDefaultRecentWritesForShutdown()
    {
        if (SharedRecentStore.IsValueCreated)
            FlushRecentWritesOnShutdown(SharedRecentStore.Value);
    }

    private static void FlushRecentWritesOnShutdown(RecentMediaStore store)
    {
        Task tail;
        lock (store.WriteQueueLock)
        {
            tail = store.WriteTail = store.WriteTail.ContinueWith(
                _ => store.RetryPendingSave(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
        if (tail.IsCompleted) return;

        try
        {
            if (!tail.Wait(TimeSpan.FromSeconds(2)))
                System.Diagnostics.Debug.WriteLine("[media] 退出时最近播放落盘超时，放弃等待");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 退出时等待最近播放落盘失败: {ex.Message}");
        }
    }

    public async Task SkipPreviousAsync()
    {
        var session = GetSession();
        try { if (session is not null) await session.TrySkipPreviousAsync(); } catch { /* 播放器可能已退出 */ }
    }

    public async Task TogglePlayPauseAsync()
    {
        var session = GetSession();
        try { if (session is not null) await session.TryTogglePlayPauseAsync(); } catch { }
    }

    /// <summary>当前附着的媒体会话是否正处于播放状态。</summary>
    public bool IsCurrentlyPlaying
    {
        get
        {
            GlobalSystemMediaTransportControlsSession? session;
            bool fallbackConfirmed;
            lock (_stateLock)
            {
                if (_disposed) return false;
                session = _session;
                fallbackConfirmed = _netEaseAudioConfirmed;
            }
            if (session is null) return false;
            try
            {
                var status = session.GetPlaybackInfo()?.PlaybackStatus;
                return status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                    || (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened && fallbackConfirmed);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>仅在确实处于播放态时发送明确暂停指令（支持仅响应 Toggle 的播放器兜底），避免误将已暂停媒体反向播起。</summary>
    public async Task<bool> PauseAsync()
    {
        var session = GetSession();
        if (session is null) return false;
        try
        {
            if (session.GetPlaybackInfo()?.PlaybackStatus !=
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                return false;
            }

            if (await session.TryPauseAsync().AsTask().ConfigureAwait(false))
                return true;

            // 部分 Chromium / Electron / 音乐播放器仅响应 TogglePlayPause；再次确认为 Playing 才兜底，绝不反向播起
            if (session.GetPlaybackInfo()?.PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                && await session.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false))
            {
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>仅在确实处于暂停态时发送明确播放指令（支持仅响应 Toggle 的播放器兜底），避免误把正在播放的媒体反向暂停。</summary>
    public async Task<bool> PlayAsync()
    {
        var session = GetSession();
        if (session is null) return false;
        try
        {
            if (session.GetPlaybackInfo()?.PlaybackStatus !=
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
            {
                return false;
            }

            if (await session.TryPlayAsync().AsTask().ConfigureAwait(false))
                return true;

            // 部分 Chromium / Electron / 音乐播放器仅响应 TogglePlayPause；再次确认为 Paused 才兜底，绝不反向暂停
            if (session.GetPlaybackInfo()?.PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
                && await session.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false))
            {
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task SkipNextAsync()
    {
        var session = GetSession();
        try { if (session is not null) await session.TrySkipNextAsync(); } catch { }
    }

    // The provider replaces lyric arrays atomically and never mutates published lines.
    // Carry the same per-track, output and player offsets as the compact lyric renderer.
    internal readonly record struct ExpandedLyricsSnapshot(
        LyricLine[] Lines, TimeSpan Shift, LyricTranslationMode Mode, long Generation);
    private TimeSpan _expandedLyricsShift;

    internal ExpandedLyricsSnapshot? GetExpandedLyricsSnapshot(string title, string? artist)
    {
        lock (_stateLock)
        {
            if (_disposed || _lyrics is null || _lyricLines is not { Length: > 0 } lines
                || !_cachedSessionActive || _netEaseAudioConfirmed || title != _cachedTitle
                || (artist ?? "") != _cachedArtist) return null;
            return new(lines, _expandedLyricsShift, TranslationMode, _seekGeneration);
        }
    }

    /// <summary>
    /// 读取当前媒体时间轴快照（含实时平滑外推位置、总时长、是否支持拖动定位及播放状态）。
    /// 纯内存锁读 + 单调时钟外推，绝不在 UI 线程同步调用 WinRT；无活跃会话或已停止时返回空快照。
    /// </summary>
    public MediaTimelineSnapshot GetTimelineSnapshot()
    {
        var nowUtc = UtcNow();
        var nowTick = _clockMs();

        lock (_stateLock)
        {
            if (_disposed || (_session is null && !_syntheticSessionAttached) || !_cachedSessionActive)
                return new MediaTimelineSnapshot(TimeSpan.Zero, TimeSpan.Zero, CanSeek: false, IsPlaying: false);

            var isPlaying = _cachedSessionPlaying;
            if (_netEaseAudioConfirmed)
                return new MediaTimelineSnapshot(TimeSpan.Zero, TimeSpan.Zero, CanSeek: false, IsPlaying: isPlaying);

            var duration = (_timelineEngine.QuarantineActive ? _timelineEngine.PreQuarantineDuration : null)
                ?? _cachedDuration ?? TimeSpan.Zero;
            if (duration <= TimeSpan.Zero)
                return new MediaTimelineSnapshot(TimeSpan.Zero, TimeSpan.Zero, CanSeek: false, IsPlaying: isPlaying);

            if (_timelineEngine.QuarantineActive)
            {
                var frozen = ClampPosition(_timelineEngine.LastValidPosition ?? _timelineEngine.TimerElapsed, duration);
                return new MediaTimelineSnapshot(
                    frozen,
                    duration,
                    CanSeek: _cachedCanSeekControl && duration > TimeSpan.Zero,
                    IsPlaying: isPlaying);
            }

            var position = _timelineEngine.InterpolateSnapshotPosition(
                _timelineEngine.CachedTimelineRaw,
                _timelineEngine.CachedTimelineUpdatedUtc,
                isPlaying,
                duration,
                nowUtc,
                nowTick,
                _cachedPlaybackRate);

            return new MediaTimelineSnapshot(
                position,
                duration,
                CanSeek: _cachedCanSeekControl && duration > TimeSpan.Zero,
                IsPlaying: isPlaying);
        }
    }

    /// <summary>
    /// 将当前媒体跳转到指定播放位置（自动钳位到 <c>[0, Duration]</c>）。
    /// 先于 WinRT 异步调用设置乐观锚点防进度条弹回，且全部 WinRT 调用在后台线程池执行不卡 UI；
    /// 若跳转失败或异常则仅回滚本次令牌对应的乐观锚点并重发真实快照。
    /// </summary>
    public Task<bool> TrySeekAsync(TimeSpan targetPosition)
        => TrySeekAsync(targetPosition, SeekGeneration);

    internal async Task<bool> TrySeekAsync(TimeSpan targetPosition, long expectedGeneration)
    {
        GlobalSystemMediaTransportControlsSession? session;
        TimeSpan? cachedDuration;
        long optimisticToken = 0;

        lock (_stateLock)
        {
            if (_disposed || _session is null || expectedGeneration != _seekGeneration) return false;
            session = _session;
            cachedDuration = _cachedDuration;

            // 先于 await 分配独占令牌并写入乐观锚点，杜绝并发旧 seek 覆盖较新 seek 或 500ms 定时器弹回旧位置
            optimisticToken = _timelineEngine.AllocateOptimisticSeekToken();
            if (cachedDuration is { } preDur && preDur > TimeSpan.Zero)
            {
                var preClamped = ClampPosition(targetPosition, preDur);
                _timelineEngine.SetOptimisticSeek(
                    preClamped,
                    _clockMs(),
                    _timelineEngine.CachedTimelineRaw,
                    _timelineEngine.CachedTimelineUpdatedUtc);
            }
        }

        void RollbackOptimisticIfOwned()
        {
            if (optimisticToken == 0) return;
            var rolledBack = false;
            lock (_stateLock)
            {
                if (_timelineEngine.OptimisticSeekToken == optimisticToken)
                {
                    _timelineEngine.ClearOptimisticSeek();
                    rolledBack = true;
                }
            }
            if (rolledBack) SchedulePublishFromCache();
        }

        try
        {
            // 把同步 WinRT GetPlaybackInfo/GetTimelineProperties 与异步 Seek 全部卸载到线程池，确保 UI 线程零同步 WinRT 阻塞
            var seekPrep = await LyricsTimingCalibrator.PrepareSeekAsync(session, cachedDuration).ConfigureAwait(false);
            if (!seekPrep.Valid)
            {
                RollbackOptimisticIfOwned();
                return false;
            }

            var duration = seekPrep.Duration;
            var clamped = ClampPosition(targetPosition, duration);
            var seekTargetTicks = (seekPrep.StartTime + clamped).Ticks;

            lock (_stateLock)
            {
                if (_disposed || expectedGeneration != _seekGeneration || !ReferenceEquals(_session, session)
                    || _timelineEngine.OptimisticSeekToken != optimisticToken)
                {
                    if (_timelineEngine.OptimisticSeekToken == optimisticToken)
                        _timelineEngine.ClearOptimisticSeek();
                    return false;
                }

                _cachedDuration = duration;
                _timelineEngine.SetOptimisticSeek(clamped, _clockMs(), seekPrep.CurrentRaw, seekPrep.UpdatedUtc);
            }

            // WinRT RPC 必须在锁外发起并受超时保护，避免卡死播放器阻断 _stateLock 或永久挂起
            var (ok, timedOut) = await LyricsTimingCalibrator.TryChangePlaybackPositionWithTimeoutAsync(
                session, seekTargetTicks, WinRtCallTimeout).ConfigureAwait(false);
            if (!ok)
            {
                RollbackOptimisticIfOwned();
                LogDiagRateLimited(
                    "seek",
                    timedOut
                        ? $"TryChangePlaybackPositionAsync 超时 (target={FormatTrackTime(clamped)}/{FormatTrackTime(duration)})"
                        : $"TryChangePlaybackPositionAsync 返回 false (target={FormatTrackTime(clamped)}/{FormatTrackTime(duration)})",
                    minIntervalMs: 1000);
                return false;
            }

            bool committed;
            lock (_stateLock)
            {
                committed = !_disposed
                    && ReferenceEquals(_session, session)
                    && TryCommitSeekBaselineLocked(
                        expectedGeneration,
                        optimisticToken,
                        clamped,
                        duration,
                        seekPrep.CurrentRaw,
                        seekPrep.UpdatedUtc,
                        _clockMs(),
                        UtcNow());
            }

            if (!committed) return false;

            CancelReconcileFollowup();
            PublishFromCache();
            return true;
        }
        catch (Exception ex)
        {
            RollbackOptimisticIfOwned();
            LogDiagRateLimited("seek", $"TrySeekAsync 异常 ({ex.GetType().Name}): {ex.Message}", minIntervalMs: 1000);
            return false;
        }
    }

    private bool TryCommitSeekBaselineLocked(
        long expectedGeneration,
        long optimisticToken,
        TimeSpan clamped,
        TimeSpan duration,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc,
        long nowTick,
        DateTime nowUtc)
    {
        if (expectedGeneration != _seekGeneration || _timelineEngine.OptimisticSeekToken != optimisticToken)
            return false;

        _reconcileScheduler.BumpGenerationLocked();
        _reconcileScheduler.ClearStrengthAndCooldownLocked();
        _cachedDuration = duration;
        _timelineEngine.CommitSeekBaseline(clamped, nowTick, nowUtc, baseRaw, baseUpdatedUtc);
        _timingCalibrator.InvalidatePendingLocked(resetPauseBaseline: true);
        _roseStabilizer.Reset();
        return true;
    }

    internal (long Generation, long Token) BeginSeekTokenForTest(TimeSpan targetPosition, TimeSpan duration)
    {
        lock (_stateLock)
        {
            var token = _timelineEngine.AllocateOptimisticSeekToken();
            var clamped = ClampPosition(targetPosition, duration);
            _cachedDuration = duration;
            _timelineEngine.SetOptimisticSeek(
                clamped,
                _clockMs(),
                _timelineEngine.CachedTimelineRaw,
                _timelineEngine.CachedTimelineUpdatedUtc);
            _roseStabilizer.Reset();
            return (_seekGeneration, token);
        }
    }

    internal bool TryCommitSeekBaselineForTest(
        long expectedGeneration,
        long optimisticToken,
        TimeSpan targetPosition,
        TimeSpan duration,
        TimeSpan? baseRaw = null,
        DateTime? baseUpdatedUtc = null)
    {
        lock (_stateLock)
        {
            if (_disposed) return false;
            return TryCommitSeekBaselineLocked(
                expectedGeneration,
                optimisticToken,
                ClampPosition(targetPosition, duration),
                duration,
                baseRaw ?? _timelineEngine.CachedTimelineRaw,
                baseUpdatedUtc ?? _timelineEngine.CachedTimelineUpdatedUtc,
                _clockMs(),
                DateTime.UtcNow);
        }
    }

    internal void SetLyricsServiceForTest(LyricsService? lyrics)
    {
        LyricsService? old;
        lock (_stateLock)
        {
            if (_disposed) return;
            old = _lyrics;
            _lyrics = lyrics;
            _lyricLines = null;
            _lyricConfigGeneration++;
            TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
        }
        if (!ReferenceEquals(old, lyrics)) old?.Dispose();
    }

    internal (long Generation, bool Playing) GetEarStateForTest()
    {
        lock (_stateLock) return (_earPlaybackGeneration, _cachedSessionPlaying || _timelineEngine.TimerWasPlaying);
    }

    internal (TimeSpan? CachedDuration, TimeSpan? CommittedDuration, LyricLine[]? CachedLines, long LyricConfigGeneration) GetTrackLyricStateForTest()
    {
        lock (_stateLock) return (_cachedDuration, _committedDuration, _lyricLines, _lyricConfigGeneration);
    }

    internal static TimeSpan ComputeSeekPosition(double fraction, TimeSpan duration)
        => LyricsTimingCalibrator.ComputeSeekPosition(fraction, duration);

    internal static string FormatTrackTime(TimeSpan value)
        => LyricsTimingCalibrator.FormatTrackTime(value);

    private static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
        => LyricsTimingCalibrator.ClampPosition(position, duration);

    private static (TimeSpan? Raw, TimeSpan? Duration, DateTime UpdatedUtc) ExtractTimelineMetrics(
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline)
        => LyricsTimingCalibrator.ExtractTimelineMetrics(timeline);

    /// <summary>
    /// 恢复播放或启动最近播放条目对应的来源应用并自动续播对应曲目：
    /// 1) 若存在与 <paramref name="item"/> 同源的活跃 SMTC 会话：曲目已匹配时直接续播，
    ///    若网易云停在别的曲目且已知歌曲 ID 则走 <c>orpheus://song/{id}/?autoplay=1</c> 精准切歌播放；
    /// 2) 若播放器已关闭/无匹配会话：网易云已知歌曲 ID 时优先经 <c>orpheus://</c> 拉起，
    ///    否则按 <c>SourceAppId</c> 解析路径安全启动，并在后台等待 SMTC 会话就绪后自动补发播放指令（必要时二次精准定位曲目）。
    /// </summary>
    public async Task<bool> TryResumeOrLaunchAsync(RecentMediaItem? item = null)
    {
        if (_disposed) return false;

        try
        {
            var targetItem = item;
            if (targetItem is null)
            {
                var recent = _recentStore.GetItems();
                var prefIdx = RecentMediaStore.PickPreferredIdleTrackIndex(recent);
                if (prefIdx >= 0 && prefIdx < recent.Count)
                    targetItem = recent[prefIdx];
            }

            var targetAppId = targetItem?.SourceAppId?.Trim() ?? "";
            var ncmSongId = targetItem is not null ? ResolveNetEaseSongId(targetItem) : null;

            GlobalSystemMediaTransportControlsSessionManager? manager;
            GlobalSystemMediaTransportControlsSession? attached;
            lock (_stateLock)
            {
                if (_disposed) return false;
                manager = _manager;
                attached = _session;
            }

            // 1. 优先尝试在当前活跃 SMTC 会话中恢复播放
            if (manager is not null || attached is not null)
            {
                var candidates = MediaPlayerLaunchResolver.CollectResumeCandidates(manager, attached, targetAppId);
                foreach (var session in candidates)
                {
                    if (!string.IsNullOrEmpty(ncmSongId) && targetItem is not null)
                    {
                        var loadedTitle = await MediaPlayerLaunchResolver.TryReadSessionTitleAsync(session, WinRtCallTimeout).ConfigureAwait(false);
                        if (!IsSameTrackTitle(loadedTitle, targetItem.Title) && NetEaseTrackResolver.TryLaunchNetEaseSongUri(ncmSongId))
                        {
                            await MediaPlayerLaunchResolver.WaitAndEnsureSessionPlayingAsync(
                                manager, targetAppId, targetItem.Title, ncmSongId: null, maxWaitMs: 3_000,
                                WinRtCallTimeout, () => _disposed, TryResumeSessionAsync).ConfigureAwait(false);
                            return true;
                        }
                    }

                    if (await TryResumeSessionAsync(session).ConfigureAwait(false))
                        return true;
                }
            }

            if (string.IsNullOrWhiteSpace(targetAppId) && string.IsNullOrEmpty(ncmSongId))
                return false;

            // 2. 播放器已关闭：优先网易云精准协议拉起，否则按 SourceAppId 安全启动
            var launched = false;
            var launchedViaOrpheus = false;
            if (!string.IsNullOrEmpty(ncmSongId) && NetEaseTrackResolver.IsOrpheusProtocolRegistered())
            {
                launched = await Task.Run(() => NetEaseTrackResolver.TryLaunchNetEaseSongUri(ncmSongId)).ConfigureAwait(false);
                launchedViaOrpheus = launched;
            }

            if (!launched && !string.IsNullOrWhiteSpace(targetAppId))
            {
                launched = await Task.Run(() => MediaPlayerLaunchResolver.TryLaunchSourceApp(targetAppId)).ConfigureAwait(false);
            }

            if (!launched)
                return false;

            // 3. 冷启动完成后自动等待 SMTC 会话注册并补发精准切歌/播放指令，确保“关掉网易云后再点播放也能真正响起来且曲目对应”
            var effectiveAppId = !string.IsNullOrWhiteSpace(targetAppId)
                ? targetAppId
                : (!string.IsNullOrEmpty(ncmSongId) ? "cloudmusic.exe" : "");
            if (manager is not null && !string.IsNullOrWhiteSpace(effectiveAppId))
            {
                MediaPlayerLaunchResolver.WaitAndEnsureSessionPlayingAsync(
                    manager,
                    effectiveAppId,
                    targetItem?.Title,
                    ncmSongId: launchedViaOrpheus || !string.IsNullOrEmpty(ncmSongId) ? ncmSongId : null,
                    maxWaitMs: 10_000,
                    WinRtCallTimeout,
                    () => _disposed,
                    TryResumeSessionAsync)
                    .SafeFireAndForget("Media.WaitAndEnsurePlaying");
            }

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 恢复或拉起播放器失败: {ex.Message}");
            return false;
        }
    }

    private static Task<GlobalSystemMediaTransportControlsSessionMediaProperties?> TryGetMediaPropertiesWithTimeoutAsync(
        GlobalSystemMediaTransportControlsSession session,
        TimeSpan timeout)
        => MediaPlayerLaunchResolver.TryGetMediaPropertiesWithTimeoutAsync(session, timeout);

    internal static bool IsSameTrackTitle(string? a, string? b)
        => NetEaseTrackResolver.IsSameTrackTitle(a, b);

    internal static bool IsNetEaseSource(string? sourceAppId, string? sourceAppDisplayName = null)
        => NetEaseTrackResolver.IsNetEaseSource(sourceAppId, sourceAppDisplayName);

    internal static string? ExtractSourceTrackId(string? sourceAppId, string? genre)
        => NetEaseTrackResolver.ExtractSourceTrackId(sourceAppId, genre);

    internal static string? BuildNetEasePlayUri(string? songId)
        => NetEaseTrackResolver.BuildNetEasePlayUri(songId);

    internal static string? ResolveNetEaseSongId(RecentMediaItem item, string? playingListPathOverride = null)
        => NetEaseTrackResolver.ResolveNetEaseSongId(item, playingListPathOverride);

    private Task<bool> TryResumeSessionAsync(GlobalSystemMediaTransportControlsSession session)
    {
        var generation = SeekGeneration;
        return TryResumePlaybackAsync(
            () => session.GetPlaybackInfo()?.PlaybackStatus,
            () => session.TryPlayAsync().AsTask(),
            () => session.TryTogglePlayPauseAsync().AsTask(),
            () => !IsDisposed && generation == SeekGeneration);
    }

    internal static Task<bool> TryResumePlaybackAsync(
        Func<PlaybackStatus?> readStatus, Func<Task<bool>> play, Func<Task<bool>> toggle, Func<bool> stillCurrent)
        => MediaPlayerLaunchResolver.TryResumePlaybackAsync(readStatus, play, toggle, stillCurrent);

    /// <summary>判断实时 SMTC 会话的 AppId 是否与目标历史条目的来源应用匹配。</summary>
    internal static bool MatchesSessionForResume(string? sessionAppId, string? targetAppId)
        => MediaPlayerLaunchResolver.MatchesSessionForResume(sessionAppId, targetAppId);

    internal readonly record struct LaunchPlan(
        string FileName,
        string? Argument,
        string? WorkingDirectory,
        bool UseShellExecute);

    /// <summary>将 SMTC <c>SourceAppId</c> 解析为安全的启动方案（纯逻辑可注入依赖，便于离线单测）。</summary>
    internal static LaunchPlan? ResolveLaunchPlan(
        string? sourceAppId,
        Func<string, bool>? fileExists = null,
        Func<Guid, string?>? resolveKnownFolder = null,
        Func<string, string?>? lookupAppPath = null,
        Func<string, string?>? lookupStartMenuShortcut = null)
    {
        var plan = MediaPlayerLaunchResolver.ResolveLaunchPlan(
            sourceAppId, fileExists, resolveKnownFolder, lookupAppPath, lookupStartMenuShortcut);
        return plan is { } p
            ? new LaunchPlan(p.FileName, p.Argument, p.WorkingDirectory, p.UseShellExecute)
            : null;
    }

    internal static bool IsSafeLocalExePath(string? path)
        => MediaPlayerLaunchResolver.IsSafeLocalExePath(path);

    internal static bool IsSafeAppsFolderAumid(string raw)
        => MediaPlayerLaunchResolver.IsSafeAppsFolderAumid(raw);

    // 两个事件都走同一条复选路径：会话集合变了、或系统认为的"当前"变了，
    // 都要重新挑一次。故意不 await —— 事件回调里 await 会把 WinRT 的事件线程占住。
    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (IsDisposed) return;
        Interlocked.Exchange(ref _attachFailureRepickCount, 0);
        _ = AttachBestAsync(sender);
    }

    private void OnSessionsChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (IsDisposed) return;
        Interlocked.Exchange(ref _attachFailureRepickCount, 0);
        _ = AttachBestAsync(sender);
    }

    private void ScheduleAttachFailureRepick(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        if (IsDisposed) return;
        if (Interlocked.Increment(ref _attachFailureRepickCount) > MaxAttachFailureAutoRepicks) return;
        if (Interlocked.CompareExchange(ref _delayedRepickScheduled, 1, 0) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AttachFailureRepickDelayMs).ConfigureAwait(false);
                if (!IsDisposed)
                    await AttachBestAsync(manager).ConfigureAwait(false);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _delayedRepickScheduled, 0);
            }
        });
    }

    /// <summary>复选一次并接管。<see cref="_pickGate"/> + pending 标志保证既不并发踩踏也不丢失事件。</summary>
    private async Task AttachBestAsync(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        if (IsDisposed) return;

        Interlocked.Exchange(ref _repickPending, 1);
        if (!await _pickGate.WaitAsync(0).ConfigureAwait(false)) return;

        try
        {
            while (Interlocked.Exchange(ref _repickPending, 0) == 1)
            {
                if (IsDisposed) return;

                var picked = await PickSessionAsync(manager).ConfigureAwait(false);
                if (IsDisposed) return;

                var current = GetSession();
                if (!ReferenceEquals(picked, current))
                {
                    AttachSession(picked);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 复选失败: {ex.Message}");
            LogDiagRateLimited("pick", $"复选失败 ({ex.GetType().Name}): {ex.Message}");
        }
        finally
        {
            _pickGate.Release();
            if (!IsDisposed && Volatile.Read(ref _repickPending) == 1)
            {
                _ = AttachBestAsync(manager);
            }
        }
    }

    internal static int MatchCurrentIndex(
        IReadOnlyList<(string AppId, int PlaybackStatus, string? Title, bool IsRef)> candidates,
        string? currentAppId,
        int currentStatus,
        string? currentTitle)
        => MediaPlayerLaunchResolver.MatchCurrentIndex(candidates, currentAppId, currentStatus, currentTitle);

    /// <summary>挑一个会话接管，委托至 <see cref="MediaPlayerLaunchResolver.PickSessionAsync"/> 并同步诊断字段。</summary>
    private async Task<GlobalSystemMediaTransportControlsSession?> PickSessionAsync(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var (picked, debugPick) = await MediaPlayerLaunchResolver.PickSessionAsync(
            manager, IgnoreBrowserMedia, WinRtCallTimeout).ConfigureAwait(false);
        DebugSessionPick = debugPick;
        return picked;
    }

    internal static bool HasPositiveTimelineDuration(TimeSpan startTime, TimeSpan endTime)
        => MediaPlayerLaunchResolver.HasPositiveTimelineDuration(startTime, endTime);

    /// <summary>
    /// 会话选取的调试状态：几个会话、系统认为哪个是当前、我们挑了哪个、各自的评分。
    /// 不加 #if DEBUG —— "进度条/歌词忽有忽无"在界面上就是个玄学现象，
    /// 而它最可能的原因恰恰是挑错了会话，线上也需要能问出来。
    /// </summary>
    internal static string DebugSessionPick = "-";

    private void ClearOptimisticSeekLocked() => _timelineEngine.ClearOptimisticSeek();

    private bool ShouldRetainArtworkBytesLocked(string sourceAppId, bool hasRealTitle)
        => !_currentTrackRecorded
           && !_suppressCurrentTrackRecordUntilChange
           && hasRealTitle
           && !ShouldIgnoreSessionSource(sourceAppId, _ignoreBrowserMedia);

    private void ClearCachedArtworkLocked() => _artworkCache.Clear();

    private void ApplyArtworkOutcomeLocked(MediaArtworkOutcome outcome, bool retainBytes)
        => _artworkCache.Apply(outcome, retainBytes);

    private void ApplyLateArtworkLocked(
        MediaArtworkOutcome outcome,
        bool hasRealTitle,
        out bool shouldUpdateRecentArt,
        out long writeGen,
        out long writeEpoch)
    {
        var retainBytes = ShouldRetainArtworkBytesLocked(_cachedSourceAppId, hasRealTitle);
        ApplyArtworkOutcomeLocked(outcome, retainBytes);
        shouldUpdateRecentArt = outcome.Updated
            && _currentTrackRecorded
            && !_suppressCurrentTrackRecordUntilChange
            && hasRealTitle
            && !ShouldIgnoreSessionSource(_cachedSourceAppId, _ignoreBrowserMedia)
            && outcome.Bytes is { Length: > 0 };
        writeGen = Interlocked.Read(ref _recentWriteGeneration);
        writeEpoch = _recentStore.CurrentWriteEpoch;
    }

    internal bool HasCachedArtworkBytesForTest
    {
        get { lock (_stateLock) return _artworkCache.HasBytes; }
    }

    internal bool HasCachedArtworkImageForTest
    {
        get { lock (_stateLock) return _artworkCache.HasImage; }
    }

    internal void CommitTrackForTest(
        string title,
        string artist,
        string sourceAppId,
        bool isPlaying,
        byte[]? artworkBytes = null,
        ImageSource? artworkImage = null,
        Color? accent = null)
    {
        var hasRealTitle = !string.IsNullOrWhiteSpace(title);
        bool shouldRecord;
        bool shouldUpdateArt;
        byte[]? artBytesToRecord;
        Color? accentToRecord;
        long seekGen;
        long writeGen;
        long writeEpoch;

        lock (_stateLock)
        {
            var prevTitle = _cachedTitle;
            var prevArtist = _cachedArtist;
            var prevHasRealTitle = _cachedHasRealTitle;
            var trackChanged = !string.Equals(prevTitle, title, StringComparison.Ordinal)
                || (hasRealTitle && !prevHasRealTitle)
                || (!string.IsNullOrWhiteSpace(prevArtist) && !string.IsNullOrWhiteSpace(artist)
                    && !string.Equals(prevArtist, artist, StringComparison.Ordinal));

            _cachedTitle = title;
            _cachedArtist = artist;
            _cachedSearchArtist = artist;
            _cachedAlbum = "";
            _cachedSourceAppId = sourceAppId;
            _cachedPlayerKey = LyricPlayer.Key(_cachedSourceAppId);
            _cachedGenre = "";
            _cachedHasRealTitle = hasRealTitle;
            _cachedSessionPlaying = isPlaying;

            if (trackChanged)
            {
                _seekGeneration++;
                _currentTrackRecorded = false;
                _suppressCurrentTrackRecordUntilChange = false;
                if (artworkBytes is null && artworkImage is null) ClearCachedArtworkLocked();
            }

            if (artworkBytes is { Length: > 0 } || artworkImage is not null)
            {
                _artworkCache.ApplyDirectForTest(artworkImage, accent);
            }

            CommitRecentTrackDecisionLocked(
                sourceAppId,
                hasRealTitle,
                isPlaying,
                prevTitle,
                prevArtist,
                prevHasRealTitle,
                title,
                artist,
                durationChanged: false,
                trackDuration: null,
                freshArtBytes: artworkBytes,
                freshArtAccent: accent,
                out shouldRecord,
                out shouldUpdateArt,
                out _,
                out artBytesToRecord,
                out accentToRecord);

            seekGen = _seekGeneration;
            writeGen = Interlocked.Read(ref _recentWriteGeneration);
            writeEpoch = _recentStore.CurrentWriteEpoch;
        }

        if (shouldRecord)
        {
            EnqueueRecentTrackRecord(
                title, artist, "", sourceAppId, artBytesToRecord, RecentMediaStore.FormatAccentHex(accentToRecord),
                expectedGeneration: writeGen, expectedEpoch: writeEpoch);
        }
        else if (shouldUpdateArt)
        {
            EnqueueRecentArtworkUpdate(
                seekGen, title, artist, artBytesToRecord, accentToRecord, DateTimeOffset.UtcNow, writeGen, writeEpoch);
        }
    }

    internal void SimulateResumeTickForTest()
    {
        bool shouldRecord;
        string title;
        string artist;
        string album;
        string sourceAppId;
        string genre;
        byte[]? artBytes;
        string? accentHex;
        long writeGen;
        long writeEpoch;

        lock (_stateLock)
        {
            _cachedSessionPlaying = true;
            title = _cachedTitle;
            artist = _cachedArtist;
            album = _cachedAlbum;
            sourceAppId = _cachedSourceAppId;
            genre = _cachedGenre;
            writeGen = Interlocked.Read(ref _recentWriteGeneration);
            writeEpoch = _recentStore.CurrentWriteEpoch;
            shouldRecord = TryTakeResumeRecordLocked(
                isPlaying: true,
                title,
                artist,
                sourceAppId,
                _artworkCache.Accent,
                out artBytes,
                out accentHex);
        }

        if (shouldRecord)
        {
            EnqueueRecentTrackRecord(
                title, artist, album, sourceAppId, artBytes, accentHex,
                sourceTrackId: ExtractSourceTrackId(sourceAppId, genre),
                expectedGeneration: writeGen, expectedEpoch: writeEpoch);
        }
    }

    internal void SimulateLateArtworkForTest(byte[] bytes, ImageSource? image, Color? accent)
    {
        bool shouldUpdateRecentArt;
        long seekGen;
        long writeGen;
        long writeEpoch;
        string title;
        string artist;

        lock (_stateLock)
        {
            title = _cachedTitle;
            artist = _cachedArtist;
            seekGen = _seekGeneration;
            var outcome = new MediaArtworkOutcome(Updated: true, Cleared: false, Hash: "test-late", Image: image, Bytes: bytes, Accent: accent);
            ApplyLateArtworkLocked(outcome, _cachedHasRealTitle, out shouldUpdateRecentArt, out writeGen, out writeEpoch);
        }

        if (shouldUpdateRecentArt)
        {
            EnqueueRecentArtworkUpdate(seekGen, title, artist, bytes, accent, DateTimeOffset.UtcNow, writeGen, writeEpoch);
        }
    }

    private void CommitRecentTrackDecisionLocked(
        string sourceAppId,
        bool hasRealTitle,
        bool isPlayingNow,
        string prevTitle,
        string prevArtist,
        bool prevHasRealTitle,
        string nextTitle,
        string nextArtist,
        bool durationChanged,
        TimeSpan? trackDuration,
        byte[]? freshArtBytes,
        Color? freshArtAccent,
        out bool shouldRecordRecent,
        out bool shouldUpdateRecentArt,
        out bool shouldUpdateRecentDuration,
        out byte[]? artBytesToRecord,
        out Color? accentToRecord)
    {
        shouldRecordRecent = false;
        shouldUpdateRecentArt = false;
        shouldUpdateRecentDuration = false;
        artBytesToRecord = null;
        accentToRecord = null;

        var suppressRecentForBrowser = ShouldIgnoreSessionSource(sourceAppId, _ignoreBrowserMedia);

        if (!suppressRecentForBrowser
            && !_suppressCurrentTrackRecordUntilChange
            && ShouldRecordRecentTrack(
                hasRealTitle: hasRealTitle,
                isPlaying: isPlayingNow,
                currentTrackRecorded: _currentTrackRecorded,
                lastRecordedKey: _lastRecordedKey,
                prevTitle: prevTitle,
                prevArtist: prevArtist,
                prevHasRealTitle: prevHasRealTitle,
                nextTitle: nextTitle,
                nextArtist: nextArtist))
        {
            shouldRecordRecent = true;
            _currentTrackRecorded = true;
            _lastRecordedKey = RecentMediaStore.BuildTrackKey(nextTitle, nextArtist);
            artBytesToRecord = _artworkCache.TakeBytesForRecord(freshArtBytes);
            accentToRecord = _artworkCache.Accent;
        }
        else if (!suppressRecentForBrowser
            && !_suppressCurrentTrackRecordUntilChange
            && freshArtBytes is { Length: > 0 }
            && _currentTrackRecorded && hasRealTitle)
        {
            shouldUpdateRecentArt = true;
            artBytesToRecord = freshArtBytes;
            _artworkCache.DropBytes();
            accentToRecord = freshArtAccent;
        }
        else if (!suppressRecentForBrowser
            && !_suppressCurrentTrackRecordUntilChange
            && durationChanged && _currentTrackRecorded && hasRealTitle
            && trackDuration is { } updatedDur && updatedDur > TimeSpan.Zero)
        {
            shouldUpdateRecentDuration = true;
            _artworkCache.DropBytes();
        }
        else if (ShouldRetainArtworkBytesLocked(sourceAppId, hasRealTitle))
        {
            _artworkCache.RetainBytesIfPresent(freshArtBytes);
        }
        else
        {
            _artworkCache.DropBytes();
        }
    }

    private bool TryTakeResumeRecordLocked(
        bool isPlaying,
        string title,
        string artist,
        string sourceAppId,
        Color? accent,
        out byte[]? artBytesToRecord,
        out string? accentHexToRecord)
    {
        artBytesToRecord = null;
        accentHexToRecord = null;

        if (!isPlaying || _currentTrackRecorded || _suppressCurrentTrackRecordUntilChange
            || !_cachedHasRealTitle || string.IsNullOrWhiteSpace(title)
            || ShouldIgnoreSessionSource(sourceAppId, _ignoreBrowserMedia))
        {
            return false;
        }

        _currentTrackRecorded = true;
        _lastRecordedKey = RecentMediaStore.BuildTrackKey(title, artist);
        artBytesToRecord = _artworkCache.TakeBytesForRecord(freshBytes: null);
        accentHexToRecord = RecentMediaStore.FormatAccentHex(accent);
        return true;
    }

    private void EnqueueRecentArtworkUpdate(
        long expectedSeekGeneration,
        string title,
        string artist,
        byte[]? bytes,
        Color? accent,
        DateTimeOffset? updatedAt = null,
        long? expectedGeneration = null,
        long? expectedEpoch = null)
    {
        if (bytes is not { Length: > 0 }) return;
        string appId, album;
        string? trackId;
        double? duration;
        lock (_stateLock)
        {
            if (_disposed || _seekGeneration != expectedSeekGeneration) return;
            appId = _cachedSourceAppId;
            album = _cachedAlbum;
            trackId = ExtractSourceTrackId(appId, _cachedGenre);
            duration = _committedDuration?.TotalSeconds;
        }
        var updAccent = RecentMediaStore.FormatAccentHex(accent);
        Action work = () => _recentStore.UpdateArtwork(
            title, artist, bytes, updAccent, updatedAt, appId, album, trackId, duration);

        if (expectedGeneration is { } gen && expectedEpoch is { } epoch)
            EnqueueRecentStoreWriteWithGeneration(work, gen, epoch);
        else
            EnqueueRecentStoreWrite(work);
    }

    private void EnqueueRecentTrackRecord(
        string title,
        string artist,
        string album,
        string sourceAppId,
        byte[]? artBytes,
        string? accentHex,
        string? sourceTrackId = null,
        double? lastPositionSeconds = null,
        double? durationSeconds = null,
        long? expectedGeneration = null,
        long? expectedEpoch = null)
    {
        var recNow = DateTimeOffset.UtcNow;
        Action work = () => _recentStore.RecordTrack(
            title,
            artist,
            album,
            sourceAppId,
            recNow,
            artBytes,
            accentHex,
            sourceTrackId: sourceTrackId,
            lastPositionSeconds: lastPositionSeconds,
            durationSeconds: durationSeconds);

        if (expectedGeneration is { } gen && expectedEpoch is { } epoch)
            EnqueueRecentStoreWriteWithGeneration(work, gen, epoch);
        else
            EnqueueRecentStoreWrite(work);
    }

    private void EnqueueRecentProgressUpdate(
        string title,
        string artist,
        string sourceAppId,
        string album,
        double? positionSeconds,
        double? durationSeconds,
        string? sourceTrackId = null,
        long? expectedGeneration = null,
        long? expectedEpoch = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        Action work = () => _recentStore.UpdatePlaybackProgress(
            title, artist, positionSeconds, durationSeconds, sourceTrackId, sourceAppId, album);

        if (expectedGeneration is { } gen && expectedEpoch is { } epoch)
            EnqueueRecentStoreWriteWithGeneration(work, gen, epoch);
        else
            EnqueueRecentStoreWrite(work);
    }

    private void EnqueueRecentDurationUpdate(
        string title,
        string artist,
        string sourceAppId,
        string album,
        double? durationSeconds,
        string? sourceTrackId = null,
        long? expectedGeneration = null,
        long? expectedEpoch = null)
    {
        if (string.IsNullOrWhiteSpace(title) || durationSeconds is not > 0) return;
        Action work = () => _recentStore.UpdateDuration(
            title, artist, durationSeconds, sourceTrackId, sourceAppId, album);

        if (expectedGeneration is { } gen && expectedEpoch is { } epoch)
            EnqueueRecentStoreWriteWithGeneration(work, gen, epoch);
        else
            EnqueueRecentStoreWrite(work);
    }

    private void ClearDivergenceAndQuarantineLocked()
    {
        _reconcileScheduler.ClearStrengthAndCooldownLocked();
        _timelineEngine.ClearDivergenceAndQuarantine();
    }

    private void ResetCachedStateLocked(bool clearTrackAndArtwork)
    {
        if (clearTrackAndArtwork)
        {
            _cachedTitle = "";
            _cachedArtist = "";
            _cachedSearchArtist = "";
            _cachedAlbum = "";
            _cachedSourceAppId = "";
            _cachedPlayerKey = LyricPlayer.Key(_cachedSourceAppId);
            _cachedDuration = null;
            _committedDuration = null;
            _cachedGenre = "";
            _cachedHasRealTitle = false;
            _artworkCache.ClearAll();
            _currentTrackRecorded = false;
            _suppressCurrentTrackRecordUntilChange = false;
            _lyricLines = null;
            _reconcileScheduler.ClearFailureStateLocked();
        }

        _cachedSessionActive = false;
        _cachedSessionPlaying = false;
        _cachedPlaybackRate = 1.0;
        _cachedCanSeekControl = true;
        _reconcileScheduler.ClearStrengthAndCooldownLocked();
        _timelineEngine.ResetForSessionChange(clearTrackTiming: clearTrackAndArtwork);
        _timingCalibrator.InvalidatePendingLocked(resetPauseBaseline: true);
        _roseStabilizer.Reset();
        _netEaseEvidence.Reset();
        if (clearTrackAndArtwork)
            _netEaseAudioConfirmed = false;
    }

    internal static bool ShouldClearCachedTrackOnAttach(string previousAppId, string? nextAppId)
        => NetEaseTrackResolver.ShouldClearCachedTrackOnAttach(previousAppId, nextAppId);

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        CancelChase();
        CancelMetadataRetry();
        CancelReconcileFollowup();
        DetachSession();

        string? nextAppId = null;
        if (session is not null)
        {
            try { nextAppId = session.SourceAppUserModelId; } catch { }
        }

        bool lyricsEnabled;
        bool sourceReset = false;
        LyricsService? preCancelLyrics = null;
        lock (_stateLock)
        {
            if (_disposed) return;

            var willClear = session is null || ShouldClearCachedTrackOnAttach(_cachedSourceAppId, nextAppId);
            if (willClear && _lyrics is not null)
            {
                preCancelLyrics = _lyrics;
                _lyricFetchSuspendDepth++;
            }
        }

        var suspendHeld = preCancelLyrics is not null;
        try
        {
            // 先取消旧曲在途歌词拉取，再挂接新会话并暴露新状态，避免并发发布误把新曲请求挂到将被取消的 CTS 上
            preCancelLyrics?.CancelPendingLyricFetches();

            lock (_stateLock)
            {
                if (suspendHeld)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                    suspendHeld = false;
                }
                if (_disposed) return;

                _session = session;
                lyricsEnabled = _lyrics is not null;

                if (session is null)
                {
                    _hasActiveOrPausedMedia = false;
                    _lastPublishedMediaState = PublishedMediaState.None;
                    _trackNotifyBaselineEstablished = true;
                    ResetCachedStateLocked(clearTrackAndArtwork: true);
                    sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                    try { _tickTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
                else if (ShouldClearCachedTrackOnAttach(_cachedSourceAppId, nextAppId))
                {
                    // 跨应用切换会话时立即清理旧应用的歌名/封面/歌词，避免新会话首次读属性超时或出错时残留上一应用的曲目
                    ResetCachedStateLocked(clearTrackAndArtwork: true);
                    sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                }
                else
                {
                    _reconcileScheduler.BumpGenerationLocked();
                    _reconcileScheduler.ClearFailureStateLocked();
                    _timelineEngine.ClearAcceptedSwitchTimelineMinUtc();
                    ResetCachedStateLocked(clearTrackAndArtwork: false);
                }
            }
        }
        finally
        {
            if (suspendHeld)
            {
                lock (_stateLock)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                }
            }
        }

        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);

        if (session is null)
        {
            Interlocked.Exchange(ref _attachFailureRepickCount, 0);
            UpdatePipelineCalibrationDelta(0, republish: false);
            if (IsDisposed) return;
            DebugLyricState = lyricsEnabled ? "nosession" : "off";
            ActivityChanged?.Invoke(null);
            return;
        }

        // 幂等挂接：先摘再挂，即使同一会话被重复 AttachSession 也只保留一份 handler；
        // 若播放器恰在此刻退出导致 WinRT 事件订阅抛异常，立刻摘除已挂事件、清空 _session 与发布态并允许复选。
        DetachAndUnsubscribeSession(session);
        try
        {
            session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
        catch (Exception ex)
        {
            DetachAndUnsubscribeSession(session);

            bool clearedFailedSession = false;
            bool failedSourceReset = false;
            bool disposedDuringFailure;
            GlobalSystemMediaTransportControlsSessionManager? managerToRepick = null;
            lock (_stateLock)
            {
                disposedDuringFailure = _disposed;
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _seekGeneration++;
                    _earPlaybackGeneration++;
                    _hasActiveOrPausedMedia = false;
                    _lastPublishedMediaState = PublishedMediaState.None;
                    _trackNotifyBaselineEstablished = true;
                    ResetCachedStateLocked(clearTrackAndArtwork: true);
                    failedSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                    try { _tickTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                    clearedFailedSession = true;
                    if (!disposedDuringFailure)
                        managerToRepick = _manager;
                }
            }

            if (failedSourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
            if (clearedFailedSession)
            {
                UpdatePipelineCalibrationDelta(0, republish: false);
                System.Diagnostics.Debug.WriteLine($"[media] 订阅会话事件失败，已回滚并清理死会话: {ex.Message}");
                LogDiagRateLimited("attach", $"订阅会话事件失败 ({ex.GetType().Name}): {ex.Message}", minIntervalMs: 1000);
                if (!disposedDuringFailure)
                {
                    DebugLyricState = lyricsEnabled ? "nosession" : "off";
                    ActivityChanged?.Invoke(null);
                    if (managerToRepick is not null)
                        ScheduleAttachFailureRepick(managerToRepick);
                }
            }
            return;
        }

        bool shouldRollback;
        bool isDisposed;
        lock (_stateLock)
        {
            isDisposed = _disposed;
            shouldRollback = isDisposed || !ReferenceEquals(_session, session);
        }

        if (shouldRollback)
        {
            DetachAndUnsubscribeSession(session);
            if (isDisposed)
            {
                DetachSession();
                CancelChase();
            }
            return;
        }

        Interlocked.Exchange(ref _attachFailureRepickCount, 0);
        _ = RefreshAsync();
    }

    private void DetachSession()
    {
        GlobalSystemMediaTransportControlsSession? old;
        string? saveTitle = null;
        string saveAppId = "", saveAlbum = "";
        string saveArtist = "";
        double? savePos = null;
        double? saveDur = null;
        string? saveTrackId = null;
        long saveGen = 0;
        long saveEpoch = 0;

        lock (_stateLock)
        {
            old = _session;
            _session = null;
            _seekGeneration++;
            _earPlaybackGeneration++;
            _reconcileScheduler.BumpGenerationLocked();
            _reconcileScheduler.ClearFailureStateLocked();
            ClearDivergenceAndQuarantineLocked();
            _timingCalibrator.InvalidatePendingLocked(resetPauseBaseline: true);

            if (_cachedHasRealTitle
                && !string.IsNullOrWhiteSpace(_cachedTitle)
                && !ShouldIgnoreSessionSource(_cachedSourceAppId, _ignoreBrowserMedia))
            {
                saveTitle = _cachedTitle;
                saveAppId = _cachedSourceAppId;
                saveAlbum = _cachedAlbum;
                saveArtist = _cachedArtist;
                savePos = _timelineEngine.LastValidPosition?.TotalSeconds
                    ?? (_timelineEngine.TimerElapsed > TimeSpan.Zero ? _timelineEngine.TimerElapsed.TotalSeconds : null);
                saveDur = _cachedDuration?.TotalSeconds;
                saveTrackId = ExtractSourceTrackId(_cachedSourceAppId, _cachedGenre);
                saveGen = Interlocked.Read(ref _recentWriteGeneration);
                saveEpoch = _recentStore.CurrentWriteEpoch;
            }
        }

        if (!string.IsNullOrWhiteSpace(saveTitle))
            EnqueueRecentProgressUpdate(saveTitle, saveArtist, saveAppId, saveAlbum, savePos, saveDur, saveTrackId, saveGen, saveEpoch);

        CancelMetadataRetry();
        CancelReconcileFollowup();
        DetachAndUnsubscribeSession(old);
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, GetSession())) return;
#if DEBUG
        Interlocked.Increment(ref DebugEventCount);
#endif
        _ = RefreshAsync(reconcileOnly: false);
    }

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, GetSession())) return;
        SchedulePublishFromCache();
    }

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, GetSession())) return;

        // 卸载至线程池：绝不在 WinRT 事件回调线程同步调用 GetTimelineProperties() 或 PublishFromCache()。
        ThreadPool.QueueUserWorkItem(static state =>
        {
            var (provider, s) = ((MediaSessionProvider Provider, GlobalSystemMediaTransportControlsSession Session))state!;
            if (provider.IsDisposed || !ReferenceEquals(s, provider.GetSession())) return;

            TimeSpan? newRaw = null;
            TimeSpan? newDuration = null;
            var tlUpdatedUtc = DateTime.MinValue;
            try
            {
                var (raw, dur, updatedUtc) = ExtractTimelineMetrics(s.GetTimelineProperties());
                newRaw = raw;
                newDuration = dur;
                tlUpdatedUtc = updatedUtc;
            }
            catch { }

            provider.ApplyTimelineUpdateCore(s, isSynthetic: false, newRaw, newDuration, tlUpdatedUtc);
            provider.PublishFromCache();
        }, (this, sender));
    }

    internal void ApplyTimelineUpdateForTest(
        TimeSpan? newDuration,
        DateTime? timelineUpdatedUtc = null,
        TimeSpan? newRaw = null)
        => ApplyTimelineUpdateCore(session: null, isSynthetic: true, newRaw, newDuration, timelineUpdatedUtc ?? DateTime.MinValue);

    private void ApplyTimelineUpdateCore(
        GlobalSystemMediaTransportControlsSession? session,
        bool isSynthetic,
        TimeSpan? newRaw,
        TimeSpan? newDuration,
        DateTime tlUpdatedUtc)
    {
        bool SessionMatchesLocked() => isSynthetic ? _syntheticSessionAttached : ReferenceEquals(_session, session);

        var nowTick = _clockMs();
        LyricsService? preCancelLyrics = null;
        TimelineDivergenceKind reconcileToKick = TimelineDivergenceKind.None;

        lock (_stateLock)
        {
            if (_disposed || !SessionMatchesLocked()) return;
            var stalePreSwitch = _timelineEngine.IsStalePreSwitchSample(tlUpdatedUtc, nowTick, newRaw, newDuration);
            var suspectedSwitch = (TimelineDivergenceKind)_timelineEngine.EvaluateTimelineUpdateDivergence(
                newRaw, newDuration, tlUpdatedUtc, nowTick,
                _cachedSessionPlaying, _cachedHasRealTitle,
                _reconcileScheduler.MetadataRefreshFailedPending, _reconcileScheduler.MetadataRefreshInFlight,
                _committedDuration ?? _cachedDuration);
            if (suspectedSwitch != TimelineDivergenceKind.QuarantineAndReconcile
                && !stalePreSwitch
                && newDuration is { } dur
                && ShouldInvalidateLyricsOnDurationChange(_committedDuration, dur, _cachedGenre)
                && _lyrics is not null)
            {
                preCancelLyrics = _lyrics;
                _lyricFetchSuspendDepth++;
            }
        }

        var suspendHeld = preCancelLyrics is not null;
        bool sourceReset = false;
        try
        {
            preCancelLyrics?.CancelPendingLyricFetches();

            lock (_stateLock)
            {
                if (suspendHeld)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                    suspendHeld = false;
                }
                if (_disposed || !SessionMatchesLocked()) return;

                _timelineEngine.IncrementTimelineEventSeq();
                var baselineDur = _committedDuration ?? _cachedDuration;
                var divergence = (TimelineDivergenceKind)_timelineEngine.EvaluateTimelineUpdateDivergence(
                    newRaw, newDuration, tlUpdatedUtc, nowTick,
                    _cachedSessionPlaying, _cachedHasRealTitle,
                    _reconcileScheduler.MetadataRefreshFailedPending, _reconcileScheduler.MetadataRefreshInFlight,
                    baselineDur);
                if (divergence == TimelineDivergenceKind.QuarantineAndReconcile)
                {
                    _timelineEngine.EnterOrUpdateQuarantine(newRaw, newDuration, tlUpdatedUtc, nowTick, baselineDur);
                    reconcileToKick = divergence;
                }
                else
                {
                    if (divergence == TimelineDivergenceKind.TriggerReconcile)
                    {
                        _timelineEngine.RecordReconcileTrigger(newDuration, tlUpdatedUtc, nowTick, baselineDur);
                        reconcileToKick = divergence;
                    }

                    if (newDuration is { } dur)
                    {
                        var stalePreSwitch = _timelineEngine.IsStalePreSwitchSample(tlUpdatedUtc, nowTick, newRaw, dur);
                        if (!stalePreSwitch)
                        {
                            var invalidateLyrics = ShouldInvalidateLyricsOnDurationChange(_committedDuration, dur, _cachedGenre);
                            _cachedDuration = dur;
                            if (invalidateLyrics)
                            {
                                _committedDuration = dur;
                                _lyricLines = null;
                                _lyricConfigGeneration++;
                                sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                            }
                            else if (_committedDuration is null)
                            {
                                _committedDuration = dur;
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            if (suspendHeld)
            {
                lock (_stateLock)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                }
            }
        }

        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
        if (reconcileToKick != TimelineDivergenceKind.None)
        {
            TriggerMetadataReconcile(
                session,
                isSynthetic,
                reconcileToKick == TimelineDivergenceKind.QuarantineAndReconcile ? ReconcileStrength.Strong : ReconcileStrength.Light,
                reconcileToKick,
                nowTick);
        }
    }

    internal static TimelineDivergenceKind DetectTimelineMetadataDivergence(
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
        => (TimelineDivergenceKind)LyricsTimingCalibrator.DetectTimelineMetadataDivergence(
            hasRealTitle, isPlaying, hasOptimisticOrPostSeekBypass, metadataRefreshFailedPending,
            committedDuration, prevValidPosition, sampleRaw, sampleDuration,
            sampleChanged, forceFreshSample, isConfirmedSameTrackSample);

    internal static bool ShouldTriggerPastEndWatchdog(
        bool isPlaying,
        TimeSpan? duration,
        double unclampedPositionMs,
        long nowTick,
        long lastPastEndReconcileTickMs,
        int pastEndStep)
        => LyricsTimingCalibrator.ShouldTriggerPastEndWatchdog(
            isPlaying, duration, unclampedPositionMs, nowTick, lastPastEndReconcileTickMs, pastEndStep);

    private void RequestRefreshMode(bool reconcileOnly)
    {
        var wanted = reconcileOnly ? 1 : 2;
        while (true)
        {
            var cur = Volatile.Read(ref _refreshPendingMode);
            if (cur >= wanted) return;
            if (Interlocked.CompareExchange(ref _refreshPendingMode, wanted, cur) == cur)
                return;
        }
    }

    private void CancelMetadataRetry() => _reconcileScheduler.CancelMetadataRetry();

    private void CancelReconcileFollowup() => _reconcileScheduler.CancelReconcileFollowup(_stateLock);

    private void TriggerMetadataReconcile(
        GlobalSystemMediaTransportControlsSession? session,
        bool isSynthetic,
        ReconcileStrength strength,
        TimelineDivergenceKind kind,
        long nowTick)
    {
        _reconcileScheduler.TriggerReconcile(
            _stateLock,
            () => IsDisposed,
            () => isSynthetic ? _syntheticSessionAttached : ReferenceEquals(_session, session),
            () => _cachedSessionPlaying,
            isSynthetic,
            hasTestRefreshProbe: MetadataRefreshProbeForTest is not null,
            strength,
            (TimelineDivergenceDecision)kind,
            nowTick,
            StrongReconcileDelaysOverrideForTest,
            LightReconcileDelaysOverrideForTest,
            MetadataReconcileTriggeredForTest is { } cb ? d => cb((TimelineDivergenceKind)d) : null,
            reconcileOnly => RefreshAsync(reconcileOnly),
            () => _timelineEngine.CompleteConfirmedSameTrackReconcile(_cachedDuration),
            SchedulePublishFromCache);
    }

    private void HandleMetadataRefreshFailure(
        GlobalSystemMediaTransportControlsSession? session,
        bool isSynthetic)
    {
        _reconcileScheduler.HandleMetadataRefreshFailure(
            _stateLock,
            () => IsDisposed,
            () => isSynthetic ? _syntheticSessionAttached : ReferenceEquals(_session, session),
            MetadataRetryDelaysOverrideForTest,
            reconcileOnly => RefreshAsync(reconcileOnly));
    }

    internal Task TriggerSyntheticRefreshForTestAsync(bool reconcileOnly = false)
        => RefreshAsync(reconcileOnly);

    internal (bool QuarantineActive, bool MetadataRefreshFailedPending, bool HasActiveReconcileFollowup, DateTime ReconcileTriggerUtc)
        GetDivergenceStateForTest()
    {
        lock (_stateLock)
        {
            return (
                _timelineEngine.QuarantineActive,
                _reconcileScheduler.MetadataRefreshFailedPending,
                _reconcileScheduler.ActiveReconcileStrength != ReconcileStrength.None,
                _timelineEngine.ReconcileTriggerTimelineUpdatedUtc);
        }
    }

    private readonly record struct MediaSnapshot(
        bool HasRealTitle,
        string Title,
        string RawArtist,
        string Album,
        string Artist,
        string SourceAppId,
        bool IsPlayingNow,
        TimeSpan? TrackPosition,
        TimeSpan? TrackDuration,
        DateTime TimelineUpdatedUtc,
        string Genre,
        IRandomAccessStreamReference? Thumbnail);

    private readonly record struct MediaCommitResult(
        bool TrackChanged,
        bool ShouldChase,
        bool ShouldFallbackArtwork,
        bool ShouldRecordRecent,
        bool ShouldUpdateRecentArt,
        bool ShouldUpdateRecentDuration,
        long SeekGeneration,
        byte[]? ArtBytesToRecord,
        Color? AccentToRecord,
        long ArtVersion,
        long RecentWriteGeneration,
        long RecentWriteEpoch,
        MediaTrackBannerInfo? TrackBannerToNotify,
        TimeSpan? EffectiveDuration);

    /// <summary>重新拉取标题/艺人/封面。多个事件同时到达时合并串行化，不丢更新也不重复解码。</summary>
    private async Task RefreshAsync(bool reconcileOnly = false)
    {
        if (IsDisposed) return;

        RequestRefreshMode(reconcileOnly);
        if (!await _refreshGate.WaitAsync(0).ConfigureAwait(false))
        {
#if DEBUG
            Interlocked.Increment(ref DebugDroppedCount);
#endif
            return;
        }

        try
        {
            while (true)
            {
                var mode = Interlocked.Exchange(ref _refreshPendingMode, 0);
                if (mode == 0) break;
                if (IsDisposed) return;
                await RefreshOnceCoreAsync(reconcileOnly: mode == 1).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 刷新失败: {ex.Message}");
            LogDiagRateLimited("refresh", $"RefreshAsync 异常 ({ex.GetType().Name}): {ex.Message}");
        }
        finally
        {
            _refreshGate.Release();
            var remaining = Volatile.Read(ref _refreshPendingMode);
            if (!IsDisposed && remaining != 0)
            {
                _ = RefreshAsync(reconcileOnly: remaining == 1);
            }
        }
    }

    /// <summary>补跑挂起的刷新（fire-and-forget），异常只记日志。</summary>
    private void RunPendingRefresh()
    {
        var remaining = Volatile.Read(ref _refreshPendingMode);
        if (remaining == 0) return;
        _ = RefreshAsync(reconcileOnly: remaining == 1).ContinueWith(
            static t =>
            {
                var ex = t.Exception?.GetBaseException();
                System.Diagnostics.Debug.WriteLine($"[media] 补跑刷新失败: {ex?.Message}");
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RefreshOnceCoreAsync(bool reconcileOnly)
    {
        if (MetadataRefreshProbeForTest is { } testProbe)
        {
            TimeSpan testTimeout;
            lock (_stateLock)
            {
                if (_disposed || !_syntheticSessionAttached) return;
                testTimeout = _reconcileScheduler.MetadataRefreshFailedPending ? WinRtRetryCallTimeout : WinRtCallTimeout;
                _reconcileScheduler.MetadataRefreshInFlight = true;
            }

            try
            {
                var outcome = await testProbe(reconcileOnly, testTimeout, CancellationToken.None).ConfigureAwait(false);
                if (outcome == SyntheticRefreshOutcome.TransientFailure)
                {
                    HandleMetadataRefreshFailure(session: null, isSynthetic: true);
                    return;
                }

                lock (_stateLock)
                {
                    _reconcileScheduler.ClearFailureStateLocked();
                }
                CancelMetadataRetry();
            }
            finally
            {
                lock (_stateLock) _reconcileScheduler.MetadataRefreshInFlight = false;
            }
            return;
        }

        GlobalSystemMediaTransportControlsSession? session;
        TimeSpan callTimeout;
        lock (_stateLock)
        {
            session = _session;
            if (session is null || _disposed) return;
            callTimeout = _reconcileScheduler.MetadataRefreshFailedPending ? WinRtRetryCallTimeout : WinRtCallTimeout;
            _reconcileScheduler.MetadataRefreshInFlight = true;
        }

        try
        {
            var (snapshot, transientFailure) = await TryReadMediaSnapshotAsync(session, callTimeout).ConfigureAwait(false);
            if (transientFailure)
            {
                HandleMetadataRefreshFailure(session, isSynthetic: false);
                return;
            }
            if (snapshot is not { } snap) return;

            lock (_stateLock)
            {
                _reconcileScheduler.ClearFailureStateLocked();
            }
            CancelMetadataRetry();

            var artwork = await ResolveInitialArtworkAsync(session, snap, reconcileOnly).ConfigureAwait(false);
            if (artwork is not { } art) return;

            var commit = CommitMediaSnapshot(session, snap, art);
            if (commit is not { } committed) return;

            PublishAndScheduleFollowups(session, snap, art, committed);
        }
        finally
        {
            lock (_stateLock) _reconcileScheduler.MetadataRefreshInFlight = false;
        }
    }

    /// <summary>判断 SMTC 来源 AppId 是否属于 Apple Music / iTunes。</summary>
    internal static bool IsAppleMusicSource(string? sourceAppId)
        => NetEaseTrackResolver.IsAppleMusicSource(sourceAppId);

    /// <summary>规范化 SMTC 艺人/专辑元数据（拆分 Apple Music / iTunes 合并艺人字段）。</summary>
    internal static (string Artist, string Album) NormalizeTrackMetadata(
        string? sourceAppId,
        string? rawArtist,
        string? rawAlbum)
        => NetEaseTrackResolver.NormalizeTrackMetadata(sourceAppId, rawArtist, rawAlbum);

    private async Task<(MediaSnapshot? Snapshot, bool TransientFailure)> TryReadMediaSnapshotAsync(
        GlobalSystemMediaTransportControlsSession session,
        TimeSpan timeout)
    {
        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
        try
        {
            props = await TryGetMediaPropertiesWithTimeoutAsync(session, timeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 超时（TimeoutException）取消底层 WinRT 异步操作并放弃本轮刷新，闸门由 RefreshAsync 的 finally 释放；
            // 若当前会话仍附着则交由上层安排有界退避重试，避免高负载下丢掉切歌事件。
            LogDiagRateLimited("props", $"TryGetMediaPropertiesAsync 失败 ({ex.GetType().Name}, timeout={timeout.TotalMilliseconds:F0}ms): {ex.Message}");
            var stillAttached = !IsDisposed && ReferenceEquals(session, GetSession());
            return (null, stillAttached);
        }

        if (props is null || IsDisposed || !ReferenceEquals(session, GetSession()))
            return (null, false);

        var sourceAppId = "";
        try { sourceAppId = (session.SourceAppUserModelId ?? "").Trim(); } catch { }

        var hasRealTitle = !string.IsNullOrWhiteSpace(props.Title);
        var title = hasRealTitle ? props.Title!.Trim() : Loc.Island.UnknownTrack;
        var (rawArtist, album) = NormalizeTrackMetadata(sourceAppId, props.Artist, props.AlbumTitle);
        var artist = !string.IsNullOrWhiteSpace(rawArtist) ? rawArtist : album;

        var isPlayingNow = false;
        try
        {
            isPlayingNow = session.GetPlaybackInfo()?.PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch { }

        TimeSpan? trackPosition = null;
        TimeSpan? trackDuration = null;
        var trackTimelineUpdatedUtc = DateTime.MinValue;
        try
        {
            var (rawPos, dur, updatedUtc) = ExtractTimelineMetrics(session.GetTimelineProperties());
            trackPosition = rawPos;
            trackDuration = dur;
            trackTimelineUpdatedUtc = updatedUtc;
        }
        catch { }

        // InfLink 把网易云歌曲 ID 塞在 Genre 里（NCM-{id}），有它就能精确匹配歌词，
        // 免去按标题搜索时配到同名翻唱的风险
        var genre = props.Genres is { Count: > 0 } ? string.Join(" ", props.Genres) : "";

        return (new MediaSnapshot(
            hasRealTitle,
            title,
            rawArtist,
            album,
            artist,
            sourceAppId,
            isPlayingNow,
            trackPosition,
            trackDuration,
            trackTimelineUpdatedUtc,
            genre,
            props.Thumbnail), false);
    }

    /// <summary>切歌后过滤上一首遗留旧时间轴的宽限窗口（毫秒）。</summary>
    internal const int StalePreSwitchTimelineGraceMs = LyricsTimingCalibrator.StalePreSwitchTimelineGraceMs;

    /// <summary>切歌时间戳与 SMTC LastUpdatedTime 之间的时钟偏移容差（毫秒）。</summary>
    internal const int PreSwitchClockSkewToleranceMs = LyricsTimingCalibrator.PreSwitchClockSkewToleranceMs;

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
        => LyricsTimingCalibrator.IsStalePreSwitchTimeline(
            switchedFromPreviousTrack, trackChangedUtc, trackChangedTickMs, prevTrackTimelineUpdatedUtc,
            sampleUpdatedUtc, nowTick, sampleRaw, prevTrackDuration, sampleDuration, timelineMatchedPreDeliveredSwitch);

    internal static bool ShouldInvalidateLyricsOnDurationChange(
        TimeSpan? previousDuration,
        TimeSpan? nextDuration,
        string? genre)
        => NetEaseTrackResolver.ShouldInvalidateLyricsOnDurationChange(previousDuration, nextDuration, genre);

    internal static bool IsTrackIdentityChanged(
        string prevTitle,
        string prevArtist,
        string prevSearchArtist,
        string prevAlbum,
        string prevSourceAppId,
        string prevGenre,
        string nextTitle,
        string nextArtist,
        string nextSearchArtist,
        string nextAlbum,
        string nextSourceAppId,
        string nextGenre)
        => NetEaseTrackResolver.IsTrackIdentityChanged(
            prevTitle, prevArtist, prevSearchArtist, prevAlbum, prevSourceAppId, prevGenre,
            nextTitle, nextArtist, nextSearchArtist, nextAlbum, nextSourceAppId, nextGenre);

    internal static bool IsNcmIdEnriched(string prevGenre, string nextGenre)
        => NetEaseTrackResolver.IsNcmIdEnriched(prevGenre, nextGenre);

    internal static string ResolveArtworkBaselineHash(string cachedThumbHash, string staleTrackThumbHash)
        => MediaCoverArtFetcher.ResolveBaselineHash(cachedThumbHash, staleTrackThumbHash);

    private bool TrackChangedLocked(MediaSnapshot snap)
        => IsTrackIdentityChanged(
            _cachedTitle, _cachedArtist, _cachedSearchArtist, _cachedAlbum, _cachedSourceAppId, _cachedGenre,
            snap.Title, snap.Artist, snap.RawArtist, snap.Album, snap.SourceAppId, snap.Genre);

    private static void RecordDebugArtworkDecoded(string hash)
    {
#if DEBUG
        Interlocked.Increment(ref DebugArtLoadCount);
        DebugThumbHash = hash;
#else
        _ = hash;
#endif
    }

    private async Task<InitialArtworkResolution?> ResolveInitialArtworkAsync(
        GlobalSystemMediaTransportControlsSession session,
        MediaSnapshot snap,
        bool reconcileOnly)
    {
        bool trackChanged, ncmEnriched, skipArtworkIo;
        string baselineThumbHash;
        lock (_stateLock)
        {
            if (_disposed || !ReferenceEquals(session, _session)) return null;

            trackChanged = TrackChangedLocked(snap);
            ncmEnriched = !trackChanged && IsNcmIdEnriched(_cachedGenre, snap.Genre);
            // 轻量对账刷新在曲目未变且已有封面时跳过缩略图读取与哈希，避免高负载下的多余磁盘/WIC 争用
            skipArtworkIo = reconcileOnly && !trackChanged && !ncmEnriched && _artworkCache.HasImage;
            baselineThumbHash = _artworkCache.ResolveBaselineHash();
        }

        return await MediaCoverArtFetcher.ResolveInitialAsync(
            snap.Thumbnail,
            baselineThumbHash,
            skipArtworkIo,
            trackChanged,
            WinRtCallTimeout,
            RecordDebugArtworkDecoded).ConfigureAwait(false);
    }

    private MediaCommitResult? CommitMediaSnapshot(
        GlobalSystemMediaTransportControlsSession session,
        MediaSnapshot snap,
        InitialArtworkResolution art)
    {
        var shouldChase = false;
        var shouldFallbackArtwork = false;
        var shouldRecordRecent = false;
        var shouldUpdateRecentArt = false;
        var shouldUpdateRecentDuration = false;
        byte[]? artBytesToRecord = null;
        Color? accentToRecord = null;
        long artVersion;
        long seekGeneration;
        long recentWriteGen;
        long recentWriteEpoch;
        MediaTrackBannerInfo? trackBannerToNotify = null;
        TimeSpan? effectiveDuration = null;
        bool trackChanged;
        bool lyricSourceReset = false;

        LyricsService? preCancelLyrics = null;
        lock (_stateLock)
        {
            if (_disposed || !ReferenceEquals(session, _session)) return null;

            var preTrackChanged = TrackChangedLocked(snap);
            var preNcmEnriched = !preTrackChanged && IsNcmIdEnriched(_cachedGenre, snap.Genre);
            var preDurInvalidate = !preTrackChanged
                && !_timelineEngine.QuarantineActive
                && ShouldInvalidateLyricsOnDurationChange(_committedDuration, snap.TrackDuration, snap.Genre);
            if ((preTrackChanged || preNcmEnriched || preDurInvalidate) && _lyrics is not null)
            {
                preCancelLyrics = _lyrics;
                _lyricFetchSuspendDepth++;
            }
        }

        var suspendHeld = preCancelLyrics is not null;
        try
        {
            // 先于提交新曲状态取消旧曲在途拉取，且取消期间挂起新拉取，彻底消除 SEAM-01 误杀新曲请求的竞态
            preCancelLyrics?.CancelPendingLyricFetches();

            lock (_stateLock)
            {
                if (suspendHeld)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                    suspendHeld = false;
                }
                if (_disposed || !ReferenceEquals(session, _session)) return null;

                var prevTitle = _cachedTitle;
                var prevArtist = _cachedArtist;
                var prevHasRealTitle = _cachedHasRealTitle;
                var prevThumbHash = _artworkCache.ResolveBaselineHash();
                var hadPreviousTrack = prevHasRealTitle || !string.IsNullOrEmpty(prevTitle);
                var prevTimelineUpdatedUtc = _timelineEngine.GetEffectivePrevTimelineUpdatedUtc();

                // 若等待期间状态又变了，重新以当前缓存计算变化标记
                trackChanged = TrackChangedLocked(snap);
                var ncmEnriched = !trackChanged && IsNcmIdEnriched(_cachedGenre, snap.Genre);
                var quarantinedUnchanged = !trackChanged && _timelineEngine.QuarantineActive;
                var durationChanged = !trackChanged
                    && !quarantinedUnchanged
                    && RecentMediaStore.DurationChanged(_committedDuration?.TotalSeconds, snap.TrackDuration?.TotalSeconds);
                var lyricDurationInvalidate = !trackChanged
                    && !quarantinedUnchanged
                    && ShouldInvalidateLyricsOnDurationChange(_committedDuration, snap.TrackDuration, snap.Genre);
                if (trackChanged) _earPlaybackGeneration++;

                var prevDuration = _timelineEngine.PrevSwitchBaselineDuration ?? (_committedDuration ?? _cachedDuration);
                var nowUtc = UtcNow();
                var nowTick = _clockMs();
                effectiveDuration = quarantinedUnchanged ? null : snap.TrackDuration;
                DateTime acceptedSwitchMinUtc = DateTime.MinValue;
                var matchedPreDeliveredSwitch = trackChanged
                    && _timelineEngine.MatchesPreDeliveredSwitchTimeline(snap.TimelineUpdatedUtc, snap.TrackDuration, nowTick, out acceptedSwitchMinUtc);
                if (trackChanged && IsStalePreSwitchTimeline(
                    hadPreviousTrack, nowUtc, nowTick, prevTimelineUpdatedUtc, snap.TimelineUpdatedUtc, nowTick,
                    sampleRaw: snap.TrackPosition, prevTrackDuration: prevDuration, sampleDuration: snap.TrackDuration,
                    timelineMatchedPreDeliveredSwitch: matchedPreDeliveredSwitch))
                {
                    // 切歌瞬间 SMTC 常残留上一首的时间轴，丢弃该陈旧时长，等待新曲时间轴落地后再匹配歌词
                    effectiveDuration = null;
                }

                _cachedTitle = snap.Title;
                _cachedArtist = snap.Artist;
                _cachedSearchArtist = snap.RawArtist;
                _cachedAlbum = snap.Album;
                _cachedSourceAppId = snap.SourceAppId;
                _cachedPlayerKey = LyricPlayer.Key(_cachedSourceAppId);
                if (effectiveDuration is not null || trackChanged)
                {
                    _cachedDuration = effectiveDuration;
                    _committedDuration = effectiveDuration;
                }
                _cachedGenre = snap.Genre;
                _cachedHasRealTitle = snap.HasRealTitle;

                // 换歌就把上一首的歌词丢掉，否则新歌会顶着旧词唱；计时器也从零重开
                if (trackChanged)
                {
                    _seekGeneration++;
                    _reconcileScheduler.BumpGenerationLocked();
                    _lyricLines = null;
                    lyricSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                    _currentTrackRecorded = false;
                    _suppressCurrentTrackRecordUntilChange = false;

                    _cachedSessionActive = false;
                    _cachedSessionPlaying = false;
                    _cachedPlaybackRate = 1.0;
                    _cachedCanSeekControl = true;
                    _reconcileScheduler.ClearStrengthAndCooldownLocked();
                    _timelineEngine.RecordTrackSwitch(
                        hadPreviousTrack, nowUtc, nowTick, prevTimelineUpdatedUtc, prevDuration,
                        matchedPreDeliveredSwitch, acceptedSwitchMinUtc, snap.IsPlayingNow);
                    _timingCalibrator.InvalidatePendingLocked(resetPauseBaseline: true);
                    _roseStabilizer.Reset();
                    _netEaseEvidence.Reset();

                    // 连续播歌切曲时同步保留在播态，防止 CaptureEarTarget 误读 playing=false 或后续 Publish 二次递增耳检代次
                    if (snap.IsPlayingNow)
                    {
                        _cachedSessionActive = true;
                        _cachedSessionPlaying = true;
                    }

                    if (!art.ArtReady || !art.Outcome.Updated)
                    {
                        _artworkCache.ClearForTrackSwitch(prevThumbHash);
                    }
                }
                else if (ncmEnriched || lyricDurationInvalidate)
                {
                    // 同歌补全 NCM-ID 或非 NCM-ID 曲目总时长更正时，仅刷新歌词缓存与代次，不重置歌名驻留/封面/耳检代次
                    _lyricLines = null;
                    _lyricConfigGeneration++;
                    lyricSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                }

                if (art.ArtReady)
                {
                    // 原始封面字节所有权由下方 CommitRecentTrackDecisionLocked 统一决定（移交写队列 / 立即释放 / 暂停暂存）
                    ApplyArtworkOutcomeLocked(art.Outcome, retainBytes: false);

                    var hasThumbRef = snap.Thumbnail is not null;
                    var artworkChanged = art.Outcome.Updated || art.Outcome.Cleared;
                    shouldChase = !artworkChanged && (trackChanged || (hasThumbRef && !_artworkCache.HasImage));
                    shouldFallbackArtwork = ShouldRequestOnlineFallbackArtwork(
                        _lyrics is not null, snap.HasRealTitle, _artworkCache.HasImage, hasThumbRef);
                }

                if (!_trackNotifyBaselineEstablished)
                {
                    _trackNotifyBaselineEstablished = true;
                }
                else if (ShouldNotifyTrackChange(
                    baselineEstablished: true,
                    hasRealTitle: snap.HasRealTitle,
                    prevTitle: prevTitle,
                    prevArtist: prevArtist,
                    prevHasRealTitle: prevHasRealTitle,
                    nextTitle: snap.Title,
                    nextArtist: snap.Artist))
                {
                    trackBannerToNotify = new MediaTrackBannerInfo(snap.Title, snap.Artist, _artworkCache.Artwork, _artworkCache.Accent);
                }

                CommitRecentTrackDecisionLocked(
                    snap.SourceAppId,
                    snap.HasRealTitle,
                    snap.IsPlayingNow,
                    prevTitle,
                    prevArtist,
                    prevHasRealTitle,
                    snap.Title,
                    snap.Artist,
                    durationChanged,
                    effectiveDuration,
                    freshArtBytes: art.ArtReady && art.Outcome.Updated ? art.Outcome.Bytes : null,
                    freshArtAccent: art.ArtReady && art.Outcome.Updated ? art.Outcome.Accent : null,
                    out shouldRecordRecent,
                    out shouldUpdateRecentArt,
                    out shouldUpdateRecentDuration,
                    out artBytesToRecord,
                    out accentToRecord);

                artVersion = _artworkCache.NextVersion();
                seekGeneration = _seekGeneration;
                recentWriteGen = Interlocked.Read(ref _recentWriteGeneration);
                recentWriteEpoch = _recentStore.CurrentWriteEpoch;
            }
        }
        finally
        {
            if (suspendHeld)
            {
                lock (_stateLock)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                }
            }
        }

        if (lyricSourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
        if (trackChanged)
        {
            CancelMetadataRetry();
            CancelReconcileFollowup();
        }

        return new MediaCommitResult(
            trackChanged,
            shouldChase,
            shouldFallbackArtwork,
            shouldRecordRecent,
            shouldUpdateRecentArt,
            shouldUpdateRecentDuration,
            seekGeneration,
            artBytesToRecord,
            accentToRecord,
            artVersion,
            recentWriteGen,
            recentWriteEpoch,
            trackBannerToNotify,
            effectiveDuration);
    }

    private void PublishAndScheduleFollowups(
        GlobalSystemMediaTransportControlsSession session,
        MediaSnapshot snap,
        InitialArtworkResolution art,
        MediaCommitResult commit)
    {
        // PublishFromCache 内部已根据下一句歌词边界与歌名驻留精准排程，不再多调一次 RestartTick 覆盖为 110ms
        PublishFromCache();

        if (commit.ShouldRecordRecent)
        {
            EnqueueRecentTrackRecord(
                snap.Title,
                snap.Artist,
                snap.Album,
                snap.SourceAppId,
                commit.ArtBytesToRecord,
                RecentMediaStore.FormatAccentHex(commit.AccentToRecord),
                sourceTrackId: ExtractSourceTrackId(snap.SourceAppId, snap.Genre),
                durationSeconds: commit.EffectiveDuration?.TotalSeconds,
                expectedGeneration: commit.RecentWriteGeneration,
                expectedEpoch: commit.RecentWriteEpoch);
        }
        else if (commit.ShouldUpdateRecentArt)
        {
            EnqueueRecentArtworkUpdate(
                commit.SeekGeneration,
                snap.Title,
                snap.Artist,
                commit.ArtBytesToRecord,
                commit.AccentToRecord,
                expectedGeneration: commit.RecentWriteGeneration,
                expectedEpoch: commit.RecentWriteEpoch);
        }
        else if (commit.ShouldUpdateRecentDuration)
        {
            EnqueueRecentDurationUpdate(
                snap.Title,
                snap.Artist,
                snap.SourceAppId,
                snap.Album,
                commit.EffectiveDuration?.TotalSeconds,
                ExtractSourceTrackId(snap.SourceAppId, snap.Genre),
                expectedGeneration: commit.RecentWriteGeneration,
                expectedEpoch: commit.RecentWriteEpoch);
        }

        if (commit.TrackBannerToNotify is not null && !IsDisposed && !_visualsSuspended)
        {
            TrackChanged?.Invoke(commit.TrackBannerToNotify);
        }

        if (!art.ArtReady)
        {
            if (commit.TrackChanged) CancelChase();
            _ = _coverArtFetcher.CompleteDeferredAsync(
                _artworkHost,
                new DeferredArtworkRequest(
                    session,
                    snap.Title,
                    snap.Artist,
                    snap.RawArtist,
                    snap.Album,
                    commit.EffectiveDuration,
                    snap.Genre,
                    snap.HasRealTitle,
                    snap.Thumbnail,
                    art.BaselineThumbHash,
                    commit.TrackChanged,
                    commit.ArtVersion,
                    art.Task),
                WinRtCallTimeout);
            return;
        }

        if (art.Outcome.Updated || art.Outcome.Cleared) CancelChase();
        else if (commit.ShouldChase) StartArtworkChase();

        if (commit.ShouldFallbackArtwork)
        {
            _ = MediaCoverArtFetcher.FetchOnlineFallbackAsync(
                _artworkHost,
                snap.Title, snap.Artist, snap.RawArtist, snap.Genre, snap.Album, commit.EffectiveDuration);
        }
    }

    internal static bool ShouldRequestOnlineFallbackArtwork(
        bool lyricsEnabled, bool hasRealTitle, bool hasCachedArtwork, bool hasThumbRef)
        => MediaCoverArtFetcher.ShouldRequestOnlineFallback(lyricsEnabled, hasRealTitle, hasCachedArtwork, hasThumbRef);

    private void StartArtworkChase() => _coverArtFetcher.StartChase(_artworkHost, WinRtCallTimeout);

    private void CancelChase() => _coverArtFetcher.CancelChase();

    /// <summary>
    /// 非阻塞快照发布闸门（纯逻辑，支持独立并发单测与零分配热路径）：
    /// - <paramref name="coalesceIfBusy"/> 为 <c>false</c>（定时器 tick）：抢闸失败直接跳过并返回 <c>false</c>，
    ///   不置挂起标志，防止耗时超过 110ms 周期时回调在线程池持续堆积；
    /// - <paramref name="coalesceIfBusy"/> 为 <c>true</c>（封面/切歌/seek 等直调）：先置 <paramref name="pending"/> 再抢闸，
    ///   繁忙时立即返回，由当前持闸者在释放前循环合并补跑，确保重要状态不丢失且发布顺序不倒挂。
    /// </summary>
    internal static bool RunWithPublishGate<TState>(
        ref int gate,
        ref int pending,
        bool coalesceIfBusy,
        TState state,
        Func<TState, bool> shouldAbort,
        Action<TState> body)
    {
        if (shouldAbort(state)) return false;

        if (coalesceIfBusy)
        {
            Interlocked.Exchange(ref pending, 1);
        }

        var entered = false;
        while (true)
        {
            if (Interlocked.CompareExchange(ref gate, 1, 0) != 0)
            {
                return entered;
            }

            entered = true;
            try
            {
                do
                {
                    Interlocked.Exchange(ref pending, 0);
                    if (shouldAbort(state)) return true;
                    body(state);
                }
                while (!shouldAbort(state) && Volatile.Read(ref pending) == 1);
            }
            finally
            {
                Interlocked.Exchange(ref gate, 0);
            }

            // 边界窗口兜底：在检查 pending == 0 之后、释放 gate 之前，
            // 若直调线程刚好置入 pending = 1 并因抢闸失败返回，由此处接手再进闸补跑一次。
            if (shouldAbort(state) || Volatile.Read(ref pending) != 1)
            {
                return true;
            }
        }
    }

    /// <summary>周期发布定时器回调：上一轮仍在发布时直接跳过，防止耗时超 110ms 时回调叠加。</summary>
    internal void OnPublishTimerTick()
    {
        // Suppress the timer only at entry. A direct SMTC event may be waiting
        // for this owner to drain it if suspension happens while holding the gate.
        if (_visualsSuspended) return;
        var isMta = Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA;
        var ran = RunWithPublishGate(
            ref _publishGate,
            ref _publishPending,
            coalesceIfBusy: false,
            this,
            isMta
                ? static p => p.IsDisposed
                : static p => p.IsDisposed || Volatile.Read(ref p._deferredMtaPublish) != 0,
            static p => p.PublishFromCacheCore());
        if (ran) FlushDeferredMtaPublish();
    }

    /// <summary>用缓存的标题/封面加上实时进度，合成一个活动快照发出去；并发直调时合并补跑。</summary>
    internal void PublishFromCache()
    {
        var isMta = Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA;
        var ran = RunWithPublishGate(
            ref _publishGate,
            ref _publishPending,
            coalesceIfBusy: true,
            this,
            isMta
                ? static p => p.IsDisposed
                : static p => p.IsDisposed || Volatile.Read(ref p._deferredMtaPublish) != 0,
            static p => p.PublishFromCacheCore());
        if (ran) FlushDeferredMtaPublish();
    }

    private void FlushDeferredMtaPublish()
    {
        if (Interlocked.Exchange(ref _deferredMtaPublish, 0) == 1 && !IsDisposed)
        {
            ThreadPool.QueueUserWorkItem(static state => ((MediaSessionProvider)state!).PublishFromCache(), this);
        }
    }

    private void PublishFromCacheCore()
    {
        GlobalSystemMediaTransportControlsSession? session;
        bool lyricsEnabled;
        bool noSessionSourceReset = false;
        lock (_stateLock)
        {
            if (_disposed) return;
            session = _session;
            lyricsEnabled = _lyrics is not null;
            if (session is null)
            {
                _hasActiveOrPausedMedia = false;
                _netEaseEvidence.Reset();
                _netEaseAudioConfirmed = false;
                _lastPublishedMediaState = PublishedMediaState.None;
                noSessionSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
            }
        }

        if (noSessionSourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);

        if (session is null)
        {
            NotifyCurrentTrackChangedIfNeeded(null);
            _timingCalibrator.InvalidatePending(_stateLock, resetPauseBaseline: true);
            UpdatePipelineCalibrationDelta(0, republish: false);
            // 压根没有媒体会话，和"歌词功能被关掉"是两件事。
            // 不区分的话探针停在初始值 off，而 off 在文档里的含义是"功能未开启" ——
            // 于是"没在放歌"读起来就像"你把歌词关了"，这正是这套探针要消除的歧义。
            DebugLyricState = lyricsEnabled ? "nosession" : "off";
            if (!IsDisposed) ActivityChanged?.Invoke(null);
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            var status = playback?.PlaybackStatus;
            var playbackRate = 1.0;
            try { playbackRate = NormalizePlaybackRate(playback?.PlaybackRate); } catch { }
            var canSeekControl = true;
            try
            {
                if (playback?.Controls is { } controls)
                    canSeekControl = controls.IsPlaybackPositionEnabled;
            }
            catch
            {
                canSeekControl = true;
            }

            // 每个 tick 只读一次 timeline，同时供给歌词与进度条
            GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = null;
            try { timeline = session.GetTimelineProperties(); } catch { }
            var (snapRaw, snapDur, snapUpdatedUtc) = ExtractTimelineMetrics(timeline);

            PublishStateCore(
                session,
                isSynthetic: false,
                status,
                canSeekControl,
                snapRaw,
                snapDur,
                snapUpdatedUtc,
                playbackRate);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 发布失败: {ex.Message}");
            LogDiagRateLimited("publish", $"PublishFromCache 异常 ({ex.GetType().Name}): {ex.Message}");
        }
    }

    internal void SetSyntheticTrackForTest(
        string sourceAppId,
        string title,
        string artist = "",
        string album = "",
        string genre = "",
        bool hasRealTitle = true,
        TimeSpan? trackDuration = null,
        bool isPlayingNow = false,
        DateTime? timelineUpdatedUtc = null,
        DateTime? trackChangedUtc = null,
        Action? onBeforeCancelLyrics = null,
        TimeSpan? trackPosition = null)
    {
        var cleanAppId = (sourceAppId ?? "").Trim();
        var cleanTitle = hasRealTitle && !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : Loc.Island.UnknownTrack;
        var (cleanRawArtist, cleanAlbum) = NormalizeTrackMetadata(cleanAppId, artist, album);
        var cleanArtist = !string.IsNullOrWhiteSpace(cleanRawArtist) ? cleanRawArtist : cleanAlbum;
        var cleanGenre = genre ?? "";

        LyricsService? preCancelLyrics = null;
        lock (_stateLock)
        {
            if (_disposed) return;
            var preTrackChanged = IsTrackIdentityChanged(
                _cachedTitle, _cachedArtist, _cachedSearchArtist, _cachedAlbum, _cachedSourceAppId, _cachedGenre,
                cleanTitle, cleanArtist, cleanRawArtist, cleanAlbum, cleanAppId, cleanGenre);
            var preNcmEnriched = !preTrackChanged && IsNcmIdEnriched(_cachedGenre, cleanGenre);
            var preDurInvalidate = !preTrackChanged
                && !_timelineEngine.QuarantineActive
                && ShouldInvalidateLyricsOnDurationChange(_committedDuration, trackDuration, cleanGenre);
            if ((preTrackChanged || preNcmEnriched || preDurInvalidate) && _lyrics is not null)
            {
                preCancelLyrics = _lyrics;
                _lyricFetchSuspendDepth++;
            }
        }

        var suspendHeld = preCancelLyrics is not null;
        bool sourceReset = false;
        bool committedTrackChanged = false;
        try
        {
            if (preCancelLyrics is not null)
            {
                onBeforeCancelLyrics?.Invoke();
                preCancelLyrics.CancelPendingLyricFetches();
            }

            lock (_stateLock)
            {
                if (suspendHeld)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                    suspendHeld = false;
                }
                if (_disposed) return;
                _syntheticSessionAttached = true;

                var hadPreviousTrack = _cachedHasRealTitle || !string.IsNullOrEmpty(_cachedTitle);
                var prevTimelineUpdatedUtc = _timelineEngine.GetEffectivePrevTimelineUpdatedUtc();

                var trackChanged = IsTrackIdentityChanged(
                    _cachedTitle, _cachedArtist, _cachedSearchArtist, _cachedAlbum, _cachedSourceAppId, _cachedGenre,
                    cleanTitle, cleanArtist, cleanRawArtist, cleanAlbum, cleanAppId, cleanGenre);
                committedTrackChanged = trackChanged;
                var ncmEnriched = !trackChanged && IsNcmIdEnriched(_cachedGenre, cleanGenre);
                var quarantinedUnchanged = !trackChanged && _timelineEngine.QuarantineActive;
                var lyricDurationInvalidate = !trackChanged
                    && !quarantinedUnchanged
                    && ShouldInvalidateLyricsOnDurationChange(_committedDuration, trackDuration, cleanGenre);
                if (trackChanged) _earPlaybackGeneration++;

                var prevDuration = _timelineEngine.PrevSwitchBaselineDuration ?? (_committedDuration ?? _cachedDuration);
                var nowUtc = trackChangedUtc ?? UtcNow();
                var nowTick = _clockMs();
                var effectiveDuration = quarantinedUnchanged ? null : trackDuration;
                var sampleUpdatedUtc = timelineUpdatedUtc ?? DateTime.MinValue;
                DateTime acceptedSwitchMinUtc = DateTime.MinValue;
                var matchedPreDeliveredSwitch = trackChanged
                    && _timelineEngine.MatchesPreDeliveredSwitchTimeline(sampleUpdatedUtc, trackDuration, nowTick, out acceptedSwitchMinUtc);
                if (trackChanged && IsStalePreSwitchTimeline(
                    hadPreviousTrack, nowUtc, nowTick, prevTimelineUpdatedUtc, sampleUpdatedUtc, nowTick,
                    sampleRaw: trackPosition, prevTrackDuration: prevDuration, sampleDuration: trackDuration,
                    timelineMatchedPreDeliveredSwitch: matchedPreDeliveredSwitch))
                {
                    effectiveDuration = null;
                }

                _cachedTitle = cleanTitle;
                _cachedArtist = cleanArtist;
                _cachedSearchArtist = cleanRawArtist;
                _cachedAlbum = cleanAlbum;
                _cachedSourceAppId = cleanAppId;
                _cachedPlayerKey = LyricPlayer.Key(_cachedSourceAppId);
                _cachedGenre = cleanGenre;
                _cachedHasRealTitle = hasRealTitle && !string.IsNullOrWhiteSpace(title);

                if (effectiveDuration is not null || trackChanged)
                {
                    _cachedDuration = effectiveDuration;
                    _committedDuration = effectiveDuration;
                }

                if (trackChanged)
                {
                    _seekGeneration++;
                    _reconcileScheduler.BumpGenerationLocked();
                    _reconcileScheduler.ClearFailureStateLocked();
                    _lyricLines = null;
                    sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                    _currentTrackRecorded = false;

                    _cachedSessionActive = false;
                    _cachedSessionPlaying = false;
                    _cachedPlaybackRate = 1.0;
                    _cachedCanSeekControl = true;
                    _reconcileScheduler.ClearStrengthAndCooldownLocked();
                    _timelineEngine.RecordTrackSwitch(
                        hadPreviousTrack, nowUtc, nowTick, prevTimelineUpdatedUtc, prevDuration,
                        matchedPreDeliveredSwitch, acceptedSwitchMinUtc, isPlayingNow);
                    _timingCalibrator.InvalidatePendingLocked(resetPauseBaseline: true);
                    _roseStabilizer.Reset();
                    _netEaseEvidence.Reset();

                    if (isPlayingNow)
                    {
                        _cachedSessionActive = true;
                        _cachedSessionPlaying = true;
                    }
                }
                else if (ncmEnriched || lyricDurationInvalidate)
                {
                    _lyricLines = null;
                    _lyricConfigGeneration++;
                    sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                }
            }
        }
        finally
        {
            if (suspendHeld)
            {
                lock (_stateLock)
                {
                    if (_lyricFetchSuspendDepth > 0) _lyricFetchSuspendDepth--;
                }
            }
        }

        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
        if (committedTrackChanged)
        {
            CancelMetadataRetry();
            CancelReconcileFollowup();
        }
    }

    internal void SetSyntheticLyricsForTest(LyricLine[]? lines, bool bypassTitleHold = true)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _lyrics ??= new LyricsService();
            _lyricLines = lines;
            _lyricConfigGeneration++;
            _roseStabilizer.Reset();
            if (bypassTitleHold)
                _timelineEngine.TrackChangedAt = DateTimeOffset.Now.AddMilliseconds(-(TitleHoldMs + 500));
            TrySetCurrentLyricSourceLocked(lines is { Length: > 0 } ? LyricSourceKind.NetEaseLrc : LyricSourceKind.None);
        }
    }

    internal void PublishSyntheticStateForTest(
        PlaybackStatus? status,
        TimeSpan? timelineRaw = null,
        TimeSpan? timelineDuration = null,
        DateTime? timelineUpdatedUtc = null,
        bool canSeekControl = true,
        double playbackRate = 1.0,
        bool freshTimelineEvent = false)
    {
        if (freshTimelineEvent)
        {
            lock (_stateLock)
            {
                if (!_disposed && _syntheticSessionAttached)
                    _timelineEngine.IncrementTimelineEventSeq();
            }
        }
        PublishStateCore(
            session: null,
            isSynthetic: true,
            status,
            canSeekControl,
            timelineRaw,
            timelineDuration,
            timelineUpdatedUtc ?? DateTime.MinValue,
            NormalizePlaybackRate(playbackRate));
    }

    internal void ClearSyntheticSessionForTest()
    {
        bool sourceReset;
        lock (_stateLock)
        {
            if (_disposed) return;
            _syntheticSessionAttached = false;
            _hasActiveOrPausedMedia = false;
            _lastPublishedMediaState = PublishedMediaState.None;
            _reconcileScheduler.BumpGenerationLocked();
            ResetCachedStateLocked(clearTrackAndArtwork: true);
            sourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
            LastScheduledTickDelayMsForTest = -1;
        }
        CancelMetadataRetry();
        CancelReconcileFollowup();
        if (sourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
        if (!IsDisposed) ActivityChanged?.Invoke(null);
    }

    private void PublishStateCore(
        GlobalSystemMediaTransportControlsSession? session,
        bool isSynthetic,
        PlaybackStatus? status,
        bool canSeekControl,
        TimeSpan? snapRaw,
        TimeSpan? snapDur,
        DateTime snapUpdatedUtc,
        double playbackRate = 1.0)
    {
        bool SessionMatchesLocked() => isSynthetic ? _syntheticSessionAttached : ReferenceEquals(_session, session);

        void StopTick()
        {
            LastScheduledTickDelayMsForTest = -1;
            if (!isSynthetic) SetTickTimer(Timeout.InfiniteTimeSpan);
        }

        void ScheduleTick(int dueMs, int periodMs)
        {
            LastScheduledTickDelayMsForTest = dueMs;
            if (!isSynthetic && session is not null) ScheduleNextTick(session, dueMs, periodMs);
        }

        // 已停止/关闭的会话不占用岛体
        if (status is null
            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed
            or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped)
        {
            bool stoppedSourceReset = false;
            lock (_stateLock)
            {
                if (!_disposed && SessionMatchesLocked())
                {
                    _hasActiveOrPausedMedia = false;
                    _cachedSessionActive = false;
                    _cachedSessionPlaying = false;
                    _reconcileScheduler.BumpGenerationLocked();
                    _reconcileScheduler.ClearFailureStateLocked();
                    ClearDivergenceAndQuarantineLocked();
                    _netEaseEvidence.Reset();
                    _netEaseAudioConfirmed = false;
                    _lastPublishedMediaState = PublishedMediaState.None;
                    stoppedSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                }
            }
            CancelMetadataRetry();
            CancelReconcileFollowup();
            if (stoppedSourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);
            _timingCalibrator.InvalidatePending(_stateLock, resetPauseBaseline: true);
            UpdatePipelineCalibrationDelta(0, republish: false);
            StopTick();
            if (!IsDisposed) ActivityChanged?.Invoke(null);
            return;
        }

        var nowTick = _clockMs();
        string preSourceAppId;
        bool preHasRealTitle;
        bool applicable;
        bool needMeasure = false;
        long preSeekGen;
        long preDeviceGen;

        lock (_stateLock)
        {
            if (_disposed || !SessionMatchesLocked()) return;

            preSourceAppId = _cachedSourceAppId;
            preHasRealTitle = _cachedHasRealTitle;
            preSeekGen = _seekGeneration;
            preDeviceGen = _audioDeviceGeneration;
            applicable = NetEasePlaybackEvidence.Applicable(preSourceAppId, preHasRealTitle, status);
            if (!applicable)
            {
                _netEaseEvidence.Reset();
                _netEaseAudioConfirmed = false;
            }
            else
            {
                needMeasure = _netEaseEvidence.Due(nowTick);
            }
        }

        NetEasePlaybackEvidence.Signal? measuredSignal = null;
        if (applicable && needMeasure)
        {
            if (_netEaseSignalProbe is not null)
            {
                measuredSignal = _netEaseSignalProbe();
            }
            else if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
            {
                measuredSignal = NetEasePlaybackEvidence.Measure();
            }
            else
            {
                // 切勿在 WPF STA 线程上枚举 CoreAudio 会话或把 Unknown 误判为静音：
                // 释放 _publishGate 后由外层派发到 MTA 线程池重跑，避免持闸期间同线程被 _publishPending 反复拉回空转
                if (!isSynthetic) Volatile.Write(ref _deferredMtaPublish, 1);
                return;
            }
        }

        var isPlaying = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var isPaused = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        var usingNetEaseFallback = false;
        var netEasePollDelayMs = -1;

        TimeSpan? position, duration, cachedDuration;
        string title, artist, searchArtist, album, genre, sourceAppId, playerKey;
        bool hasRealTitle;
        ImageSource? artwork;
        Color? accent;
        LyricsService? lyrics;
        LyricLine[]? lines;
        LyricSourceKind cachedLyricSource;
        DateTimeOffset trackChangedAt;
        TimeSpan? lastValidPosition;
        TimeSpan timerElapsed;
        bool shouldRecordOnResume = false;
        bool freshPlaybackStarted = false;
        byte[]? artBytesToRecord = null;
        string? accentHexToRecord = null;
        long publishGeneration;
        long lyricConfigGeneration;
        long publishWriteGen = 0;
        long publishWriteEpoch = 0;
        int lyricOffsetMs;
        int outputLatencyMs;
        long osSleepMs = 0;
        long publishPosTickMs = nowTick;
        bool explicitSeekForLyric = false;
        bool suppressEmit = false;
        bool emitNullInstead = false;
        bool emitExitedFallbackPaused = false;
        bool fallbackSourceReset = false;
        bool lyricFetchSuspended = false;
        LyricsService? staleDurationLyricsToCancel = null;
        TimelineDivergenceKind divergenceToReconcile = TimelineDivergenceKind.None;
        bool pastEndWatchdogDue = false;
        bool noTimelineReconcileDue = false;
        bool cancelFollowupOnPause = false;

        lock (_stateLock)
        {
            if (_disposed || !SessionMatchesLocked()) return;

            if (applicable)
            {
                // 锁外采样期间若已切歌或切换音频设备，丢弃陈旧样本并触发补采，绝不串用旧歌/旧设备的声音证据
                if (measuredSignal is not null
                    && (_seekGeneration != preSeekGen
                        || _audioDeviceGeneration != preDeviceGen
                        || _cachedHasRealTitle != preHasRealTitle
                        || !string.Equals(_cachedSourceAppId, preSourceAppId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!isSynthetic) Interlocked.Exchange(ref _publishPending, 1);
                    return;
                }

                var sampleTick = _clockMs();
                var confirmed = measuredSignal is { } sig
                    ? _netEaseEvidence.Observe(sig, sampleTick)
                    : _netEaseEvidence.Confirmed;
                netEasePollDelayMs = _netEaseEvidence.Delay(sampleTick);

                var wasConfirmed = _netEaseAudioConfirmed;
                _netEaseAudioConfirmed = confirmed;

                var fb = NetEaseTrackResolver.EvaluateOpenedFallbackTransition(
                    confirmed, wasConfirmed, measuredSignal, (int)_lastPublishedMediaState);
                usingNetEaseFallback = fb.UsingFallback;
                isPlaying = fb.IsPlaying;
                isPaused = fb.IsPaused;
                if (!confirmed)
                {
                    _cachedSessionActive = false;
                    _cachedSessionPlaying = false;
                    _cachedCanSeekControl = false;
                    _timelineEngine.ClearForFallbackSilenceOrActive(sampleTick, _cachedDuration);
                    fallbackSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                    if (fb.ResetActiveOrPausedMedia) _hasActiveOrPausedMedia = false;
                    _lastPublishedMediaState = (PublishedMediaState)fb.NextPublishedState;
                    suppressEmit = fb.SuppressEmit;
                    emitNullInstead = fb.EmitNullInstead;
                    emitExitedFallbackPaused = fb.EmitExitedFallbackPaused;
                }
            }

            hasRealTitle = _cachedHasRealTitle;
            title = hasRealTitle ? _cachedTitle : Loc.Island.UnknownTrack;
            artist = _cachedArtist;
            searchArtist = _cachedSearchArtist;
            album = _cachedAlbum;
            playerKey = _cachedPlayerKey;
            sourceAppId = _cachedSourceAppId;
            genre = _cachedGenre;
            artwork = _artworkCache.Artwork;
            accent = _artworkCache.Accent;
            lyrics = _lyrics;
            lines = _lyricLines;
            lyricFetchSuspended = _lyricFetchSuspendDepth > 0;
            cachedLyricSource = CurrentLyricSource;
            trackChangedAt = _timelineEngine.TrackChangedAt;
            publishGeneration = _seekGeneration;
            lyricConfigGeneration = _lyricConfigGeneration;
            publishWriteGen = Interlocked.Read(ref _recentWriteGeneration);
            publishWriteEpoch = _recentStore.CurrentWriteEpoch;
            (lyricOffsetMs, outputLatencyMs) = _timingCalibrator.ReadTimingLocked();

            if (suppressEmit || emitNullInstead || emitExitedFallbackPaused)
            {
                position = null;
                duration = null;
                cachedDuration = null;
                lastValidPosition = null;
                timerElapsed = TimeSpan.Zero;
            }
            else if (usingNetEaseFallback)
            {
                freshPlaybackStarted = DetectFreshPlaybackStart(
                    _hasActiveOrPausedMedia, nowPlaying: true, nowPaused: false, out _hasActiveOrPausedMedia);

                _cachedSessionActive = true;
                _cachedSessionPlaying = true;
                _cachedCanSeekControl = false;
                _lastPublishedMediaState = PublishedMediaState.Playing;

                // 网易云 Opened 音频证据兜底：不推进内置假计时器、不外推静止时间轴、不伪造进度与歌词
                _timelineEngine.ClearForFallbackSilenceOrActive(_clockMs(), _cachedDuration);
                fallbackSourceReset = TrySetCurrentLyricSourceLocked(LyricSourceKind.None);

                position = null;
                duration = null;
                cachedDuration = null;
                lastValidPosition = null;
                timerElapsed = TimeSpan.Zero;

                shouldRecordOnResume = TryTakeResumeRecordLocked(
                    isPlaying: true,
                    title,
                    artist,
                    sourceAppId,
                    accent,
                    out artBytesToRecord,
                    out accentHexToRecord);

                noTimelineReconcileDue = _timelineEngine.CheckNoTimelineReconcileDue(_clockMs());
            }
            else
            {
                freshPlaybackStarted = DetectFreshPlaybackStart(
                    _hasActiveOrPausedMedia, isPlaying, isPaused, out _hasActiveOrPausedMedia);

                _cachedSessionActive = true;
                _cachedSessionPlaying = isPlaying;
                _cachedPlaybackRate = playbackRate;
                _cachedCanSeekControl = canSeekControl;
                _lastPublishedMediaState = isPlaying ? PublishedMediaState.Playing : PublishedMediaState.PausedDwell;

                var posNowTick = _clockMs();
                publishPosTickMs = posNowTick;
                var posNowUnbiased = _unbiasedClockMs();
                osSleepMs = _timelineEngine.SampleOsSleepGap(posNowTick, posNowUnbiased);

                explicitSeekForLyric = _timelineEngine.IsExplicitSeekActive(posNowTick);

                if (isPlaying && !_timelineEngine.TimerWasPlaying) _earPlaybackGeneration++;
                _timelineEngine.AdvanceFallbackTimer(isPlaying, posNowTick, osSleepMs, playbackRate, _cachedDuration);
                (position, duration) = _timelineEngine.ComputePosition(
                    snapRaw, snapDur, snapUpdatedUtc, isPlaying, playbackRate, UtcNow(), posNowTick, osSleepMs,
                    _cachedHasRealTitle, _cachedDuration, _committedDuration,
                    _reconcileScheduler.MetadataRefreshFailedPending, _reconcileScheduler.MetadataRefreshInFlight,
                    out var divergenceDecision, out pastEndWatchdogDue, out var quarantined,
                    appleMusic: playerKey == LyricPlayer.Apple);
                divergenceToReconcile = (TimelineDivergenceKind)divergenceDecision;

                if (!quarantined)
                {
                    _timelineEngine.CachedTimelineRaw = snapRaw;
                    _timelineEngine.CachedTimelineUpdatedUtc = snapUpdatedUtc;
                }

                if (!isPlaying && !quarantined)
                {
                    // 暂停时停止背景对账与超时看门狗，保证暂停态零后台轮询（0% 空闲 CPU）
                    _timelineEngine.ResetPauseWatchdogs();
                    cancelFollowupOnPause = _reconcileScheduler.TryCancelFollowupOnPauseLocked();
                }
                else if (isPlaying && !quarantined && (snapRaw is null || snapDur is not { } validSnapDur || validSnapDur <= TimeSpan.Zero))
                {
                    noTimelineReconcileDue = _timelineEngine.CheckNoTimelineReconcileDue(posNowTick);
                }
                else if (isPlaying && snapRaw is not null && snapDur is { } activeSnapDur && activeSnapDur > TimeSpan.Zero)
                {
                    _timelineEngine.ResetNoTimelineWatchdog();
                }

                if (!quarantined && duration is { } d && d > TimeSpan.Zero)
                {
                    if (ShouldInvalidateLyricsOnDurationChange(_committedDuration, d, _cachedGenre))
                    {
                        var hadPriorDurOrLines = _committedDuration is not null || _lyricLines is not null;
                        _cachedDuration = d;
                        _committedDuration = d;
                        if (hadPriorDurOrLines)
                        {
                            _lyricLines = null;
                            lines = null;
                            _lyricConfigGeneration++;
                            lyricConfigGeneration = _lyricConfigGeneration;
                            fallbackSourceReset |= TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
                            staleDurationLyricsToCancel = _lyrics;
                        }
                    }
                    else
                    {
                        _cachedDuration = d;
                        if (_committedDuration is null) _committedDuration = d;
                    }
                }

                cachedDuration = duration ?? _cachedDuration;
                lastValidPosition = _timelineEngine.LastValidPosition;
                timerElapsed = _timelineEngine.TimerElapsed;

                // 若歌曲先以 Paused 接入、随后用户按播放恢复，补记进最近播放历史（同时释放原始封面字节）
                shouldRecordOnResume = TryTakeResumeRecordLocked(
                    isPlaying,
                    title,
                    artist,
                    sourceAppId,
                    accent,
                    out artBytesToRecord,
                    out accentHexToRecord);
            }
        }

        if (cancelFollowupOnPause) CancelReconcileFollowup();
        if (divergenceToReconcile != TimelineDivergenceKind.None)
        {
            TriggerMetadataReconcile(
                session,
                isSynthetic,
                divergenceToReconcile == TimelineDivergenceKind.QuarantineAndReconcile ? ReconcileStrength.Strong : ReconcileStrength.Light,
                divergenceToReconcile,
                publishPosTickMs);
        }
        else if (pastEndWatchdogDue || noTimelineReconcileDue)
        {
            MetadataReconcileTriggeredForTest?.Invoke(TimelineDivergenceKind.TriggerReconcile);
            if (!isSynthetic || MetadataRefreshProbeForTest is not null)
                _ = RefreshAsync(reconcileOnly: true);
        }

        if (fallbackSourceReset) NotifyLyricSourceChanged(LyricSourceKind.None);

        var sourceTrackId = ExtractSourceTrackId(sourceAppId, genre);
        var currentTrackKey = hasRealTitle
            ? AppConfig.BuildTrackLyricOffsetKey(title, artist, sourceTrackId)
            : string.Empty;

        if (suppressEmit || emitNullInstead || emitExitedFallbackPaused)
        {
            if (emitNullInstead)
                NotifyCurrentTrackChangedIfNeeded(null);
            else if (emitExitedFallbackPaused)
                NotifyCurrentTrackChangedIfNeeded(
                    string.IsNullOrEmpty(currentTrackKey)
                        ? null
                        : new TrackLyricOffsetTarget(currentTrackKey, title, artist));

            DebugLyricState = lyrics is null ? "off" : "notimeline/opened-idle";
            if (netEasePollDelayMs > 0)
                ScheduleTick(netEasePollDelayMs, netEasePollDelayMs);
            else
                StopTick();

            if (_visualsSuspended) return;
            if (emitNullInstead && !IsDisposed)
            {
                ActivityChanged?.Invoke(null);
            }
            else if (emitExitedFallbackPaused && !IsDisposed)
            {
                var (resolvedAppId, resolvedAppName, resolvedAppIcon) = ResolveSourceAppPresentation(sourceAppId);
                ActivityChanged?.Invoke(BuildIslandActivity(
                    title, artist, isPlaying: false, progress: null,
                    lyric: null, lyricSub: null, artwork, accent,
                    cue: null, lyricPosition: TimeSpan.Zero, isInstrumental: false,
                    sourceAppId: resolvedAppId,
                    sourceAppName: resolvedAppName,
                    sourceAppIcon: resolvedAppIcon));
            }
            return;
        }

        if (shouldRecordOnResume)
        {
            EnqueueRecentTrackRecord(
                title,
                artist,
                album,
                sourceAppId,
                artBytesToRecord,
                accentHexToRecord,
                sourceTrackId: ExtractSourceTrackId(sourceAppId, genre),
                lastPositionSeconds: usingNetEaseFallback ? null : lastValidPosition?.TotalSeconds,
                durationSeconds: usingNetEaseFallback ? null : cachedDuration?.TotalSeconds,
                expectedGeneration: publishWriteGen,
                expectedEpoch: publishWriteEpoch);
        }

        NotifyCurrentTrackChangedIfNeeded(
            string.IsNullOrEmpty(currentTrackKey)
                ? null
                : new TrackLyricOffsetTarget(currentTrackKey, title, artist));

        var trackExtraOffsetMs = (!string.IsNullOrEmpty(currentTrackKey) && TrackLyricOffsetResolver is { } trackResolver)
            ? AppConfig.ClampLyricOffset(trackResolver(currentTrackKey))
            : 0;
        var playerOffsetMs = AppConfig.ClampLyricOffset(PlayerLyricOffsetResolver?.Invoke(playerKey) ?? 0);
        // 各层分别限幅，保留叠加值，避免一层吃掉另一层的微调空间。
        var effectiveLyricOffsetMs = AppConfig.ClampLyricOffset(lyricOffsetMs) + playerOffsetMs + trackExtraOffsetMs;

        string? lyric = null;
        string? lyricSub = null;
        string? lyricPhonetic = null;
        string? lyricOriginal = null;
        TimeSpan? lyricQueryPosition = null;
        double? titleHoldRemainingMs = null;
        LyricCue? cue = null;
        bool isInstrumental = false;
        TimeSpan? introVocalEnd = null;

        if (usingNetEaseFallback)
        {
            DebugLyricState = lyrics is null ? "off" : "notimeline/opened-audio";
            ScheduleTick(netEasePollDelayMs, netEasePollDelayMs);
        }
        else
        {
            var calEffective = position ?? (lastValidPosition ?? timerElapsed);
            var pipelineCalDeltaMs = _timingCalibrator.ObservePlaybackAndCalibrate(
                _stateLock,
                sourceAppId,
                isPlaying,
                calEffective,
                cachedDuration,
                _clockMs(),
                genre,
                osSleepMs,
                AudioPulseStateProbeForTest,
                AudioStutterTickProbeForTest);
            UpdatePipelineCalibrationDelta(pipelineCalDeltaMs, republish: false);

            if (!isPlaying)
            {
                // 暂停时停止发布循环，避免重复 push 冲刷 AutoDismissAfter 计时器，并顺手持久化当前暂停进度
                StopTick();
                if (hasRealTitle && !string.IsNullOrWhiteSpace(title) && !ShouldIgnoreSessionSource(sourceAppId, IgnoreBrowserMedia))
                {
                    EnqueueRecentProgressUpdate(
                        title,
                        artist,
                        sourceAppId,
                        album,
                        lastValidPosition?.TotalSeconds ?? (timerElapsed > TimeSpan.Zero ? timerElapsed.TotalSeconds : null),
                        cachedDuration?.TotalSeconds,
                        sourceTrackId,
                        publishWriteGen,
                        publishWriteEpoch);
                }
            }

            if (_visualsSuspended) return;

            staleDurationLyricsToCancel?.CancelPendingLyricFetches();

            var resolved = NetEaseTrackResolver.ResolveCurrentLyric(
                lyrics,
                _roseStabilizer,
                lines,
                cachedLyricSource,
                TranslationMode,
                hasRealTitle,
                title,
                searchArtist,
                album,
                cachedDuration,
                genre,
                trackChangedAt,
                position,
                lastValidPosition,
                timerElapsed,
                sourceAppId,
                effectiveLyricOffsetMs,
                outputLatencyMs,
                pipelineCalDeltaMs,
                isPlaying,
                playbackRate,
                publishPosTickMs,
                explicitSeekForLyric,
                PublishFromCache,
                suppressNewFetch: lyricFetchSuspended);

            lines = resolved.Lines;
            lyric = resolved.Main;
            lyricSub = resolved.Sub;
            lyricPhonetic = resolved.Phonetic;
            lyricOriginal = resolved.Original;
            lyricQueryPosition = resolved.QueryPosition;
            titleHoldRemainingMs = resolved.TitleHoldRemainingMs;
            cue = resolved.Cue;
            isInstrumental = resolved.IsInstrumental;
            introVocalEnd = resolved.IntroVocalEnd;
            if (resolved.DebugState is not null) DebugLyricState = resolved.DebugState;
            if (resolved.MissDiagnosticMessage is not null)
                LogDiagRateLimited($"lyric:{title}", resolved.MissDiagnosticMessage, minIntervalMs: 30_000);

            if (lines is { Length: > 0 })
            {
                lock (_stateLock)
                {
                    if (publishGeneration == _seekGeneration && lyricConfigGeneration == _lyricConfigGeneration)
                        _expandedLyricsShift = ComputeLyricQueryPosition(TimeSpan.Zero, sourceAppId,
                            effectiveLyricOffsetMs, outputLatencyMs, pipelineCalDeltaMs, genre);
                }
            }
            LyricSourceKind? lyricSourceToNotify = null;
            if (resolved.ResolvedLyricSource is { } nextSrc)
            {
                lock (_stateLock)
                {
                    if (!_disposed && ReferenceEquals(lyrics, _lyrics))
                    {
                        if (lyrics is null)
                        {
                            if (TrySetCurrentLyricSourceLocked(nextSrc))
                                lyricSourceToNotify = nextSrc;
                        }
                        else if (publishGeneration == _seekGeneration
                            && lyricConfigGeneration == _lyricConfigGeneration
                            && _cachedTitle == title && _cachedArtist == artist && _cachedGenre == genre)
                        {
                            if (lines is not null && _lyricLines is null)
                            {
                                _lyricLines = lines;
                            }
                            if (TrySetCurrentLyricSourceLocked(nextSrc))
                            {
                                lyricSourceToNotify = nextSrc;
                            }
                        }
                    }
                }
            }

            if (lyricSourceToNotify is { } notifiedSource)
            {
                NotifyLyricSourceChanged(notifiedSource);
            }

            // 切歌首帧尚未拿到实时时长时，从最近播放内存缓存查同版本已知时长供单曲彩蛋即时识别（绝不伪造实时进度条）
            var showTrackDuration = duration ?? (hasRealTitle
                ? _recentStore.TryLookupKnownDuration(
                    title,
                    artist,
                    sourceAppId,
                    album,
                    ExtractSourceTrackId(sourceAppId, genre))
                : null);

            if (isPlaying)
            {
                var hasLyrics = lyrics is not null;
                var fastSongShow = Rendering.RrharilTrackMatcher.IsPhigrosRrharil(title, artist, album, showTrackDuration);
                var dueMs = ComputeNextTickDelayMs(
                    isPlaying: true,
                    hasLyrics: hasLyrics,
                    lines: lines,
                    queryPosition: lyricQueryPosition,
                    titleHoldRemainingMs: titleHoldRemainingMs,
                    activeCue: cue,
                    playbackRate: playbackRate);
                if (fastSongShow && (dueMs < 0 || dueMs > TickWithLyricsMs))
                    dueMs = TickWithLyricsMs;
                ScheduleTick(dueMs, (hasLyrics || fastSongShow) ? TickWithLyricsMs : TickPlainMs);
            }
        }

        if (_visualsSuspended) return;

        if (!IsDisposed)
        {
            var activityTrackDuration = usingNetEaseFallback
                ? null
                : (duration ?? (hasRealTitle
                    ? _recentStore.TryLookupKnownDuration(
                        title,
                        artist,
                        sourceAppId,
                        album,
                        ExtractSourceTrackId(sourceAppId, genre))
                    : null));
            TimeSpan? trackPosForActivity = usingNetEaseFallback
                ? null
                : ComputeAudibleTrackPosition(
                    position ?? (lastValidPosition ?? timerElapsed),
                    sourceAppId,
                    effectiveLyricOffsetMs,
                    outputLatencyMs,
                    _timingCalibrator.CurrentPipelineCalibrationDeltaMs,
                    genre);
            var (resolvedAppId, resolvedAppName, resolvedAppIcon) = ResolveSourceAppPresentation(sourceAppId);
            ActivityChanged?.Invoke(BuildIslandActivity(
                title, artist, isPlaying, usingNetEaseFallback ? null : ComputeProgress(position, duration),
                lyric, lyricSub, artwork, accent, cue, lyricQueryPosition.GetValueOrDefault(), isInstrumental,
                usingNetEaseFallback ? 1.0 : playbackRate,
                album, activityTrackDuration, trackPosForActivity,
                lyricPhonetic, lyricOriginal,
                resolvedAppId, resolvedAppName, resolvedAppIcon,
                usingNetEaseFallback ? null : introVocalEnd));
        }

        if (freshPlaybackStarted && !IsDisposed)
        {
            try
            {
                FreshPlaybackStarted?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[media] FreshPlaybackStarted 回调异常: {ex.Message}");
            }
        }
    }

    private (string? SourceAppId, string? SourceAppName, ImageSource? SourceAppIcon) ResolveSourceAppPresentation(string? sourceAppId)
    {
        var normalizedId = string.IsNullOrWhiteSpace(sourceAppId) ? null : sourceAppId.Trim();
        if (normalizedId is null)
            return (null, null, null);

        if (!MusicPlayerIconResolver.TryMatchMusicPlatform(normalizedId, out var displayName))
            return (normalizedId, null, null);

        var icon = _iconResolver.GetOrRequestIcon(normalizedId, OnSourceAppIconResolved);
        return (normalizedId, displayName, icon);
    }

    private void OnSourceAppIconResolved(string resolvedSourceAppId, ImageSource? icon)
    {
        if (icon is null || IsDisposed) return;

        bool matchesRealSession;
        bool matchesSynthetic;
        lock (_stateLock)
        {
            if (_disposed) return;
            var sameApp = string.Equals(_cachedSourceAppId, resolvedSourceAppId, StringComparison.OrdinalIgnoreCase);
            matchesRealSession = sameApp && _session is not null;
            matchesSynthetic = sameApp && _session is null && _syntheticSessionAttached;
        }

        if (matchesRealSession)
        {
            SchedulePublishFromCache();
        }
        else if (matchesSynthetic)
        {
            SourceAppIconArrivedForTest?.Invoke(resolvedSourceAppId, icon);
        }
    }

    private static IslandActivity BuildIslandActivity(
        string title,
        string artist,
        bool isPlaying,
        double? progress,
        string? lyric,
        string? lyricSub,
        ImageSource? artwork,
        Color? accent,
        LyricCue? cue,
        TimeSpan lyricPosition,
        bool isInstrumental,
        double playbackRate = 1.0,
        string? albumTitle = null,
        TimeSpan? trackDuration = null,
        TimeSpan? trackPosition = null,
        string? lyricPhonetic = null,
        string? lyricOriginal = null,
        string? sourceAppId = null,
        string? sourceAppName = null,
        ImageSource? sourceAppIcon = null,
        TimeSpan? introVocalEnd = null) => new()
    {
        Id = "media:current",
        ProviderId = ProviderId,
        Priority = ActivityPriority.Normal,
        // Segoe Fluent Icons: E8D6 音乐, E769 暂停
        Glyph = isPlaying ? "\uE8D6" : "\uE769",
        Title = title,
        Subtitle = string.IsNullOrEmpty(artist) ? null : artist,
        Progress = progress,
        Lyric = lyric,
        LyricSub = lyricSub,
        LyricPhonetic = lyricPhonetic,
        LyricOriginal = lyricOriginal,
        Cue = cue,
        LyricPosition = lyricPosition,
        IntroVocalEnd = introVocalEnd,
        TrackPosition = trackPosition,
        TrackDuration = trackDuration,
        AlbumTitle = string.IsNullOrWhiteSpace(albumTitle) ? null : albumTitle,
        IsInstrumental = isInstrumental,
        PlaybackRate = playbackRate,
        Artwork = artwork,
        SourceAppId = sourceAppId,
        SourceAppName = sourceAppName,
        SourceAppIcon = sourceAppIcon,
        AccentColor = accent,
        HasTransportControls = true,
        IsPlaying = isPlaying,
        AutoDismissAfter = isPlaying ? null : TimeSpan.FromSeconds(5),
        WantsMainSlot = true,
        MainSlotWeight = isPlaying ? IslandSlotWeights.MediaPlaying : IslandSlotWeights.MediaPaused,
    };

    // 供同类型 partial 文件 MediaSessionProvider.Ear.cs 读取内置计时器播放态（保持零改动兼容）
    private bool _timerWasPlaying => _timelineEngine.TimerWasPlaying;

    internal static string FormatTranslationCode(LyricTranslationMode mode)
        => NetEaseTrackResolver.FormatTranslationCode(mode);

    internal static string FormatLyricSourceCode(LyricSourceKind source)
        => NetEaseTrackResolver.FormatLyricSourceCode(source);

    internal static int SourcePipelineLeadMs(string? sourceAppId, string? genreTag = null)
        => LyricsTimingCalibrator.SourcePipelineLeadMs(sourceAppId, genreTag);

    internal static TimeSpan ComputeAudibleTrackPosition(
        TimeSpan effective,
        string? sourceAppId,
        int offsetMs,
        int outputLatencyMs = 0,
        int pipelineCalibrationDeltaMs = 0,
        string? genreTag = null,
        int visualLeadMs = LyricAnimationLeadMs)
        => LyricsTimingCalibrator.ComputeAudibleTrackPosition(
            effective, sourceAppId, offsetMs, outputLatencyMs, pipelineCalibrationDeltaMs, genreTag, visualLeadMs);

    internal static TimeSpan ComputeLyricQueryPosition(
        TimeSpan effective,
        string? sourceAppId,
        int offsetMs,
        int outputLatencyMs = 0,
        int pipelineCalibrationDeltaMs = 0,
        string? genreTag = null)
        => LyricsTimingCalibrator.ComputeLyricQueryPosition(
            effective, sourceAppId, offsetMs, outputLatencyMs, pipelineCalibrationDeltaMs, genreTag);

    internal static int ComputeNextTickDelayMs(
        bool isPlaying,
        bool hasLyrics,
        LyricLine[]? lines,
        TimeSpan? queryPosition,
        double? titleHoldRemainingMs,
        LyricCue? activeCue = null,
        double playbackRate = 1.0)
        => LyricsTimingCalibrator.ComputeNextTickDelayMs(
            isPlaying, hasLyrics, lines, queryPosition, titleHoldRemainingMs, activeCue, playbackRate);

    internal static (TimeSpan? Position, TimeSpan? Duration) ComputeTimelinePosition(
        TimeSpan raw,
        TimeSpan? duration,
        bool isPlaying,
        DateTime lastUpdatedUtc,
        DateTime nowUtc,
        TimeSpan? prevReported,
        DateTime prevReportedAtUtc)
        => LyricsTimingCalibrator.ComputeTimelinePosition(
            raw, duration, isPlaying, lastUpdatedUtc, nowUtc, prevReported, prevReportedAtUtc);

    internal const double TimelineJitterSeekThresholdMs = LyricsTimingCalibrator.TimelineJitterSeekThresholdMs;
    internal const double TimelineJitterBlendFactor = LyricsTimingCalibrator.TimelineJitterBlendFactor;
    internal const long TimelineOneShotUpdateGapMs = LyricsTimingCalibrator.TimelineOneShotUpdateGapMs;
    internal const double ExplicitBackwardRawSeekMs = LyricsTimingCalibrator.ExplicitBackwardRawSeekMs;
    internal const double MinPlaybackRate = LyricsTimingCalibrator.MinPlaybackRate;
    internal const double MaxPlaybackRate = LyricsTimingCalibrator.MaxPlaybackRate;

    internal static double NormalizePlaybackRate(double? rate)
        => LyricsTimingCalibrator.NormalizePlaybackRate(rate);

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
        => LyricsTimingCalibrator.AdvanceTimelinePosition(
            raw, duration, isPlaying, timelineUpdatedUtc, nowUtc, nowTick,
            ref lastReportedPosition, ref lastReportedAtUtc, ref lastTimelineUpdatedUtc,
            ref lastReportedTickMs, ref wasPlaying, lastValidPosition);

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
        bool forceFreshSample = false)
        => LyricsTimingCalibrator.AdvanceTimelinePosition(
            raw, duration, isPlaying, timelineUpdatedUtc, nowUtc, nowTick,
            ref lastReportedPosition, ref lastReportedAtUtc, ref lastTimelineUpdatedUtc,
            ref lastReportedTickMs, ref wasPlaying, ref blockedNegativeMs, ref lastSampleReceivedTickMs,
            lastValidPosition, playbackRate, prevPlaybackRate, bypassJitterDamping, forceFreshSample);

    internal static bool IsOptimisticSeekSuperseded(
        TimeSpan? raw,
        DateTime timelineUpdatedUtc,
        TimeSpan optimisticTarget,
        long optimisticTickMs,
        TimeSpan? baseRaw,
        DateTime baseUpdatedUtc,
        long nowTick)
        => LyricsTimingCalibrator.IsOptimisticSeekSuperseded(
            raw, timelineUpdatedUtc, optimisticTarget, optimisticTickMs, baseRaw, baseUpdatedUtc, nowTick);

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
        => LyricsTimingCalibrator.InterpolateTimelinePosition(
            timelineRaw, duration, timelineUpdatedUtc, isPlaying,
            lastReportedPosition, lastReportedAtUtc, lastTimelineUpdatedUtc, lastReportedTickMs, wasPlaying,
            lastValidPosition, lastValidPositionTickMs, optimisticSeekPosition, optimisticSeekTickMs,
            optimisticSeekBaseRaw, optimisticSeekBaseUpdatedUtc, nowUtc, nowTick, playbackRate);

    internal static double? ComputeProgress(TimeSpan? position, TimeSpan? duration)
        => LyricsTimingCalibrator.ComputeProgress(position, duration);

    /// <summary>向解耦后的 <see cref="MediaCoverArtFetcher"/> 暴露最小化的协调器宿主桥接。</summary>
    private sealed class MediaArtworkCoordinatorAdapter(MediaSessionProvider owner) : IMediaArtworkCoordinator
    {
        public bool IsDisposed => owner.IsDisposed;

        public Task<bool> TryEnterRefreshGateAsync(int timeoutMs)
            => owner._refreshGate.WaitAsync(timeoutMs, CancellationToken.None);

        public void ExitRefreshGateAndDrainPending()
        {
            owner._refreshGate.Release();
            if (!owner.IsDisposed && Volatile.Read(ref owner._refreshPendingMode) != 0)
                owner.RunPendingRefresh();
        }

        public GlobalSystemMediaTransportControlsSession? GetCurrentSession() => owner.GetSession();

        public ChaseInspectionResult InspectChaseState(
            GlobalSystemMediaTransportControlsSession session,
            ChaseTrackIdentity observed)
        {
            lock (owner._stateLock)
            {
                if (owner._disposed || !ReferenceEquals(session, owner._session))
                    return default;

                var changed = IsTrackIdentityChanged(
                    owner._cachedTitle, owner._cachedArtist, owner._cachedSearchArtist,
                    owner._cachedAlbum, owner._cachedSourceAppId, owner._cachedGenre,
                    observed.Title, observed.Artist, observed.SearchArtist,
                    observed.Album, observed.SourceAppId, observed.Genre);
                return new ChaseInspectionResult(
                    Valid: true,
                    TrackChanged: changed,
                    Generation: owner._seekGeneration,
                    BaselineHash: owner._artworkCache.ResolveBaselineHash(),
                    Title: owner._cachedTitle,
                    Artist: owner._cachedArtist,
                    Genre: owner._cachedGenre);
            }
        }

        public void RequestFullRefresh() => owner.RequestRefreshMode(reconcileOnly: false);

        public void OnArtworkDecoded(string hash) => RecordDebugArtworkDecoded(hash);

        public bool TryCommitChaseArtwork(
            GlobalSystemMediaTransportControlsSession session,
            long generation,
            string title,
            string artist,
            string genre,
            MediaArtworkOutcome outcome,
            bool isSameAlbumFallback)
        {
            var committed = false;
            var shouldUpdateRecentArt = false;
            long chaseWriteGen = 0;
            long chaseWriteEpoch = 0;
            lock (owner._stateLock)
            {
                if (!owner._disposed
                    && ReferenceEquals(session, owner._session)
                    && (!isSameAlbumFallback || !owner._artworkCache.HasImage)
                    && generation == owner._seekGeneration
                    && owner._cachedTitle == title
                    && owner._cachedArtist == artist
                    && owner._cachedGenre == genre)
                {
                    owner.ApplyLateArtworkLocked(
                        outcome, owner._cachedHasRealTitle,
                        out shouldUpdateRecentArt, out chaseWriteGen, out chaseWriteEpoch);
                    committed = true;
                }
            }

            if (!committed) return false;

#if DEBUG
            if (!isSameAlbumFallback && outcome.Updated)
                Interlocked.Increment(ref DebugChaseHitCount);
#endif
            owner.PublishFromCache();
            if (outcome.Updated)
            {
                if (shouldUpdateRecentArt)
                {
                    owner.EnqueueRecentArtworkUpdate(
                        generation, title, artist, outcome.Bytes, outcome.Accent, DateTimeOffset.UtcNow,
                        chaseWriteGen, chaseWriteEpoch);
                }
                if (!string.IsNullOrWhiteSpace(title) && !owner.IsDisposed)
                    owner.TrackArtworkUpdated?.Invoke(new MediaTrackBannerInfo(title, artist, outcome.Image, outcome.Accent));
            }
            return true;
        }

        public SameAlbumFallbackState TryGetSameAlbumFallbackState(GlobalSystemMediaTransportControlsSession session)
        {
            lock (owner._stateLock)
            {
                if (!owner._disposed
                    && ReferenceEquals(session, owner._session)
                    && !owner._artworkCache.HasImage
                    && !string.IsNullOrEmpty(owner._artworkCache.StaleTrackThumbHash))
                {
                    return new SameAlbumFallbackState(
                        NeedsAccept: true,
                        Generation: owner._seekGeneration,
                        Title: owner._cachedTitle,
                        Artist: owner._cachedArtist,
                        Genre: owner._cachedGenre);
                }
                return default;
            }
        }

        public bool IsTrackChangedDuringSameAlbumFallback(
            GlobalSystemMediaTransportControlsSession session,
            ChaseTrackIdentity observed)
        {
            lock (owner._stateLock)
            {
                return !owner._disposed
                    && ReferenceEquals(session, owner._session)
                    && IsTrackIdentityChanged(
                        owner._cachedTitle, owner._cachedArtist, owner._cachedSearchArtist,
                        owner._cachedAlbum, owner._cachedSourceAppId, owner._cachedGenre,
                        observed.Title, observed.Artist, observed.SearchArtist,
                        observed.Album, observed.SourceAppId, observed.Genre);
            }
        }

        public OnlineArtworkFallbackRequest TryGetOnlineFallbackRequest()
        {
            lock (owner._stateLock)
            {
                if (!owner._disposed && !owner._artworkCache.HasImage
                    && owner._cachedHasRealTitle && owner._lyrics is not null)
                {
                    return new OnlineArtworkFallbackRequest(
                        ShouldFetch: true,
                        Title: owner._cachedTitle,
                        Artist: owner._cachedArtist,
                        SearchArtist: owner._cachedSearchArtist,
                        Genre: owner._cachedGenre,
                        Album: owner._cachedAlbum,
                        Duration: owner._cachedDuration);
                }
                return default;
            }
        }

        public OnlineArtworkBeginResult TryBeginOnlineFallback(
            string title,
            string artist,
            string searchArtist,
            string genre,
            string? album,
            TimeSpan? duration)
        {
            lock (owner._stateLock)
            {
                var generation = owner._seekGeneration;
                if (owner._disposed || owner._lyrics is null || !owner._cachedHasRealTitle
                    || owner._cachedAlbum != album || owner._cachedSearchArtist != searchArtist
                    || RecentMediaStore.DurationChanged(owner._committedDuration?.TotalSeconds, duration?.TotalSeconds)
                    || owner._cachedTitle != title || owner._cachedArtist != artist || owner._cachedGenre != genre
                    || owner._artworkCache.HasImage)
                {
                    return default;
                }
                return new OnlineArtworkBeginResult(Valid: true, Generation: generation, Lyrics: owner._lyrics);
            }
        }

        public void TryCommitOnlineFallback(
            LyricsService lyrics,
            long generation,
            string title,
            string artist,
            string genre,
            ImageSource image,
            Color? accent,
            byte[] bytes)
        {
            var committed = false;
            var shouldUpdateRecentArt = false;
            long fbWriteGen = 0;
            long fbWriteEpoch = 0;
            lock (owner._stateLock)
            {
                if (!owner._disposed && ReferenceEquals(owner._lyrics, lyrics) && owner._cachedHasRealTitle
                    && generation == owner._seekGeneration
                    && owner._cachedTitle == title && owner._cachedArtist == artist && owner._cachedGenre == genre
                    && !owner._artworkCache.HasImage)
                {
                    owner._artworkCache.ApplyOnlineFallback(
                        image, accent, bytes,
                        owner.ShouldRetainArtworkBytesLocked(owner._cachedSourceAppId, owner._cachedHasRealTitle));
                    shouldUpdateRecentArt = owner._currentTrackRecorded
                        && !owner._suppressCurrentTrackRecordUntilChange
                        && !ShouldIgnoreSessionSource(owner._cachedSourceAppId, owner._ignoreBrowserMedia);
                    fbWriteGen = Interlocked.Read(ref owner._recentWriteGeneration);
                    fbWriteEpoch = owner._recentStore.CurrentWriteEpoch;
                    committed = true;
                }
            }

            if (committed)
            {
                owner.PublishFromCache();
                if (shouldUpdateRecentArt)
                {
                    owner.EnqueueRecentArtworkUpdate(
                        generation, title, artist, bytes, accent, DateTimeOffset.UtcNow, fbWriteGen, fbWriteEpoch);
                }
                if (!owner.IsDisposed)
                    owner.TrackArtworkUpdated?.Invoke(new MediaTrackBannerInfo(title, artist, image, accent));
            }
        }

        public DeferredArtworkCommitResult TryCommitDeferredArtwork(
            DeferredArtworkRequest request,
            MediaArtworkOutcome outcome,
            Action cancelChaseBeforePublish)
        {
            bool shouldChase;
            bool shouldFallbackArtwork;
            bool shouldUpdateRecentArt = false;
            long artGeneration = 0;
            long artWriteGen = 0;
            long artWriteEpoch = 0;
            var hasThumbRef = request.Thumbnail is not null;

            lock (owner._stateLock)
            {
                if (owner._disposed || !ReferenceEquals(request.Session, owner._session)
                    || owner._artworkCache.ArtVersion != request.ExpectedArtVersion
                    || owner._cachedTitle != request.Title || owner._cachedArtist != request.Artist
                    || owner._cachedSearchArtist != request.SearchArtist || owner._cachedGenre != request.Genre)
                {
                    return default;
                }

                owner.ApplyLateArtworkLocked(
                    outcome, request.HasRealTitle,
                    out shouldUpdateRecentArt, out artWriteGen, out artWriteEpoch);
                if (outcome.Updated)
                    artGeneration = owner._seekGeneration;

                var artworkChanged = outcome.Updated || outcome.Cleared;
                shouldChase = !artworkChanged && (request.HadTrackChange || (hasThumbRef && !owner._artworkCache.HasImage));
                shouldFallbackArtwork = ShouldRequestOnlineFallbackArtwork(
                    owner._lyrics is not null, request.HasRealTitle, owner._artworkCache.HasImage, hasThumbRef);
            }

            if (outcome.Updated || outcome.Cleared)
            {
                cancelChaseBeforePublish();
                owner.PublishFromCache();
                if (shouldUpdateRecentArt)
                {
                    owner.EnqueueRecentArtworkUpdate(
                        artGeneration, request.Title, request.Artist, outcome.Bytes, outcome.Accent,
                        DateTimeOffset.UtcNow, artWriteGen, artWriteEpoch);
                }
                if (outcome.Updated && request.HasRealTitle && !owner.IsDisposed)
                {
                    owner.TrackArtworkUpdated?.Invoke(
                        new MediaTrackBannerInfo(request.Title, request.Artist, outcome.Image, outcome.Accent));
                }
            }

            return new DeferredArtworkCommitResult(Matched: true, ShouldChase: shouldChase, ShouldFallbackArtwork: shouldFallbackArtwork);
        }

        public void LogDiag(string category, string message)
            => owner.LogDiagRateLimited(category, message);
    }
}
