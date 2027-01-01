using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Tray;
using Shima.Plugins;
using Shima.Settings;

namespace Shima;

public partial class App : Application
{
    static App()
    {
        ShortcutIdentity.SetForProcess();
        Settings.SettingsWindow.EnsureHighFrameRateTimelines();
    }

    private const string MediaProviderId = "media";
    private const string AgySyncToolRepoUrl = "https://github.com/Miruku-H/shima-quota-sync";
    private const string ClearExitFilesOnStartArg = "--clear-exit-files";
    internal const string PreviewWhatsNewEnvVar = "SHIMA_PREVIEW_WHATS_NEW";
    private const int AutoUpdateCheckDelayMs = 8_000;
    private const int PreviewUpdateCheckDelayMs = 1_500;

    private SingleInstanceGuard? _singleInstance;
    private RenderHealthGuard? _renderHealth;
    private int _relaunchInitiated;
    private IslandWindow? _island;
    private PluginHost? _plugins;
    private string _lastToolbarPluginSignature = string.Empty;
    private TrayIconHost? _tray;
    private ActivityScheduler? _scheduler;
    private ClockProvider? _clock;
    private MediaSessionProvider? _media;
    private Action? _mediaFresh;
    private Action<IslandActivity?>? _mediaActivity;
    private Action<LyricSourceKind>? _mediaLyricSource;
    private Action? _mediaTrackChanged;
    private bool _mediaStarted;
    private WeatherProvider? _weather;
    private PowerProvider? _power;
    private ClipboardProvider? _clipboard;
    private SideAlertsProvider? _sideAlerts;
    private AgyQuotaProvider? _agyQuota;
    private Action? _agyAccountsChanged;
    private UsbDeviceProvider? _usb;
    private NetworkStatusProvider? _network;
    private AirPodsService? _airPods;
    private AirPodsEarDetectionProvider? _earDetection;
    private AudioDeviceService? _audioDevice;
    private PrivacyIndicatorService? _privacy;
    private AudioPulse? _audio;
    private ShelfStore? _shelf;
    private AppConfig? _config;
    private UpdateService? _updateService;
    private SettingsBridge? _bridge;
    private bool _isAutoStartLaunch;
    private bool _justUpdatedLaunch;
    private bool _clearExitFilesOnStart;
    private readonly CancellationTokenSource _shutdownCts = new();
    private CancellationTokenSource? _bootQuietWakeCts;

    /// <summary>歌词偏移滑块的提交防抖（落盘 + 通知设置页），见 <see cref="ScheduleLyricOffsetCommit"/>。</summary>
    private DispatcherTimer? _lyricOffsetCommitTimer;
    private const int LyricOffsetCommitDebounceMs = 300;
    private DispatcherTimer? _audioIdleSuspendTimer;
    private const int AudioIdleSuspendDelaySeconds = 5;
    private bool _wantAudioPulseRunning;
    private readonly Lock _audioPulseSyncGate = new();
    private volatile bool _isExiting;
    private int _updateStartupConfirmed;
    private bool _relaunchClearedExitFiles;
    private bool _relaunchStoppedMedia;
    private bool _relaunchFlushedShelf;
    private bool _relaunchSuspendedPlugins;
    private bool _sessionClearedExitFiles;
    private long? _firstFrameMs;
    private long? _fullInitMs;
    private bool _benchWritten;

    /// <summary>可运行时开关的 Provider，按 Id 索引。常驻的时钟与媒体不在其中。</summary>
    private readonly Dictionary<string, IIslandProvider> _toggleable = [];

    /// <summary>Provider 在托盘菜单里的显示名。</summary>
    private readonly Dictionary<string, string> _providerLabels = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        var startupSw = Stopwatch.StartNew();
        base.OnStartup(e);

        // 诊断日志（SHIMA_DIAG=1 才开，见 tools/diag.ps1）。
        // 尽可能早 —— 卡死也可能发生在启动阶段
        Diag.Start();

        // 零脚本自动更新自替换（--apply-update）与暂存清理（--cleanup-update）：
        // 必须在单实例锁与任意 WPF 窗口之前处理，避免旧实例锁冲突或阻塞替换。
        if (UpdateService.TryHandleUpdateCliArgs(e.Args, out var updateExitCode))
        {
            Shutdown(updateExitCode);
            return;
        }

        // 卡住时 UI 线程自己写不了日志，只有别的线程能。看门狗补的就是这个缺口
        Diag.StartWatchdog(Dispatcher);

        DispatcherUnhandledException += (_, args) =>
        {
            Diag.Log($"!!! UI 未处理异常: {args.Exception}");
            Diag.WriteCrash("UI", args.Exception);

            // MIL/D3D 渲染线程故障不能静默吞掉：尝试触发带防循环预算的自愈重启，
            // 预算耗尽或无法恢复时放行崩溃，绝不留下无响应僵死壳子
            if (RenderHealthGuard.IsRenderThreadFailure(args.Exception))
            {
                if (_renderHealth?.HandleRenderException(args.Exception, "DispatcherUnhandledException") == true)
                {
                    args.Handled = true;
                    return;
                }

                Diag.Log("!!! 渲染线程异常且无法自愈（预算耗尽或未就绪），放行崩溃");
                return;
            }

            // 非致命异常吞掉继续运行：一条坏数据不该让整个岛体退出。
            // 致命异常（内存耗尽、栈溢出、访问冲突、SEH）以及短时间内反复出错（崩溃循环）
            // 仍然放行让进程崩溃 —— 那种状态下硬撑只会变成"莫名其妙的卡住"，更难查
            if (!IsFatalException(args.Exception) && !IsUiCrashLoop())
            {
                args.Handled = true;
            }
            else
            {
                Diag.Log("!!! UI 异常为致命或进入崩溃循环，放行崩溃");
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Diag.Log($"!!! 后台未处理异常: {args.ExceptionObject}");
            Diag.WriteCrash("AppDomain", args.ExceptionObject);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
            Diag.Log($"!!! 未观察的 Task 异常: {args.Exception}");

        if (!DesktopSession.ShouldAllowProcessStartup())
        {
            Diag.Log($"[startup] 检测到非交互主桌面 ({DesktopSession.GetCurrentDesktopName() ?? "?"})，退出以免后台幽灵锁死单实例。");
            Shutdown(0);
            return;
        }

        try
        {
            _singleInstance = SingleInstanceGuard.AcquireOrSignal();
            if (!_singleInstance.IsPrimaryInstance)
            {
                // 已唤醒后台运行中的主实例，本进程直接退出
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown();
                return;
            }

            AttachSingleInstanceAcceptance(_singleInstance);

            _isAutoStartLaunch = AutoStart.IsAutoStartLaunch(e.Args);
            var justUpdated = UpdateService.TryGetJustUpdatedFromVersion(e.Args, out _);
            var isRecoveredLaunch = RenderHealthGuard.IsRecoveredLaunch(e.Args);
            _clearExitFilesOnStart = Array.Exists(e.Args,
                a => string.Equals(a, ClearExitFilesOnStartArg, StringComparison.OrdinalIgnoreCase));

            var profile = StartupTimingBudget.ResolveProfile(_isAutoStartLaunch, isRecoveredLaunch);
            var budget = StartupTimingBudget.For(profile);
            var bootQuietMs = StartupTimingBudget.ResolveEffectiveBootQuietDelayMs(
                profile,
                HasStartupAutomationOrPreviewOverride());

            if (bootQuietMs > 0)
            {
                Diag.Log($"[startup] 开机自启静默避峰 {bootQuietMs}ms（零 CPU 等待系统桌面与驱动稳定）");
                StartPrimaryInstanceAfterBootQuietAsync(
                    startupSw,
                    bootQuietMs,
                    budget,
                    _isAutoStartLaunch,
                    justUpdated,
                    isRecoveredLaunch);
            }
            else
            {
                LegacyIdentity.ImportProfile();
                InitializePrimaryInstance(startupSw, budget, _isAutoStartLaunch, justUpdated, isRecoveredLaunch);
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"!!! 启动失败: {ex}");
            var crashPath = Diag.WriteCrash("Startup", ex);
            _singleInstance?.Dispose();
            _singleInstance = null;

            try
            {
                MessageBox.Show(
                    Loc.App.StartupFailedMessage(ex.Message, crashPath),
                    Loc.App.StartupFailedTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception swallowedEx) { Diag.RecordSwallowed("App", swallowedEx); }

            Shutdown(1);
        }
    }

    private const int UiCrashLoopMaxHandled = 5;
    private static readonly TimeSpan UiCrashLoopWindow = TimeSpan.FromSeconds(10);
    private readonly Queue<long> _handledUiExceptionTicks = new();

    internal static bool IsNonRenderFatalException(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is OutOfMemoryException
                or InsufficientExecutionStackException
                or StackOverflowException
                or AccessViolationException
                or System.Runtime.InteropServices.SEHException
                or BadImageFormatException
                or InvalidProgramException)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsFatalException(Exception? ex) =>
        IsNonRenderFatalException(ex) || RenderHealthGuard.IsRenderThreadFailure(ex);

    /// <summary>10 秒内吞掉超过 5 次即视为崩溃循环（只在 UI 线程调用）。</summary>
    private bool IsUiCrashLoop()
    {
        var now = Environment.TickCount64;
        var windowMs = (long)UiCrashLoopWindow.TotalMilliseconds;
        while (_handledUiExceptionTicks.Count > 0 && now - _handledUiExceptionTicks.Peek() > windowMs)
            _handledUiExceptionTicks.Dequeue();

        _handledUiExceptionTicks.Enqueue(now);
        return _handledUiExceptionTicks.Count > UiCrashLoopMaxHandled;
    }

    private static bool IsTruthyEnvFlag(string? value)
    {
        var trimmed = value?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 纯判据：本次启动是否应在版本欢迎完成且启动交互解锁后展示 60 秒「查看更新 / What's New」胶囊。
    /// 严格仅对旧版本升级用户触发，绝不在全新下载、只读配置或渲染恢复启动时触发。
    /// </summary>
    internal static bool ShouldShowPostUpgradeWhatsNew(
        bool isReadOnly,
        bool isRecoveredLaunch,
        bool hasSeenWelcome,
        string? lastLaunchedVersion,
        string currentAppVersion,
        bool justUpdatedLaunch)
    {
        if (isRecoveredLaunch || isReadOnly)
            return false;

        if (!hasSeenWelcome && !justUpdatedLaunch)
            return false;

        if (justUpdatedLaunch)
            return true;

        if (!string.IsNullOrWhiteSpace(lastLaunchedVersion))
            return UpdateService.IsNewerVersion(currentAppVersion, lastLaunchedVersion);

        // 旧版配置尚未写入 LastLaunchedVersion 但已完成首次欢迎：视为历史版本升级
        return true;
    }

    /// <summary>
    /// 纯判据：本次启动是否应在首次欢迎与三阶段启动落定、交互解锁后展示 3 项首次功能与隐私设置卡。
    /// 严格仅对全新安装（<c>!firstRunSetupShown</c>）触发；老用户升级（旧 config.json 自动迁移为 true）、
    /// 只读会话、渲染恢复启动、更新后首启及自动化/预览环境均不弹出。
    /// </summary>
    internal static bool ShouldShowFirstRunSetup(
        bool isReadOnly,
        bool isRecoveredLaunch,
        bool firstRunSetupShown,
        bool justUpdatedLaunch,
        bool hasAutomationOrPreviewOverride)
    {
        if (isReadOnly || isRecoveredLaunch || firstRunSetupShown || justUpdatedLaunch || hasAutomationOrPreviewOverride)
            return false;

        return true;
    }

    internal static bool ShouldShowNewYearGreeting(bool upgrade, string version, bool alreadySeen, bool preview)
        => upgrade && version == "2.1.0" && !alreadySeen && !preview;

    private static bool HasStartupAutomationOrPreviewOverride() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UpdateService.PreviewWelcomeVersionEnvVar))
        || IsTruthyEnvFlag(Environment.GetEnvironmentVariable(PreviewWhatsNewEnvVar))
        || UpdateService.TryCreatePreviewUpdateFromEnvironment() is not null
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHIMA_SHELF"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHIMA_AIRPODS_DEMO"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHIMA_AGY_QUOTA_DEMO"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHIMA_PRIVACY_DEMO"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHIMA_STARTUP_BENCH_FILE"))
        || string.Equals(Environment.GetEnvironmentVariable("SHIMA_SETTINGS"), "1", StringComparison.Ordinal);

    private void CancelBootQuietWait()
    {
        var wake = Volatile.Read(ref _bootQuietWakeCts);
        if (wake is null) return;
        try { wake.Cancel(); } catch (Exception ex) { Diag.RecordSwallowed("App", ex); }
    }

    private async void StartPrimaryInstanceAfterBootQuietAsync(
        Stopwatch startupSw,
        int bootQuietMs,
        StartupTimingBudget budget,
        bool isAutoStartLaunch,
        bool justUpdatedLaunch,
        bool isRecoveredLaunch)
    {
        var wakeCts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _bootQuietWakeCts, wakeCts);
        prev?.Dispose();
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, wakeCts.Token);
            try
            {
                await Task.Delay(bootQuietMs, linked.Token);
            }
            catch (OperationCanceledException)
            {
                if (_isExiting || _shutdownCts.IsCancellationRequested) return;
                Diag.Log("[startup] 用户手动唤起，提前结束开机静默避峰");
            }

            if (_isExiting || _shutdownCts.IsCancellationRequested) return;
            LegacyIdentity.ImportProfile();
            InitializePrimaryInstance(startupSw, budget, isAutoStartLaunch, justUpdatedLaunch, isRecoveredLaunch);
        }
        catch (Exception ex)
        {
            Diag.Log($"!!! 开机延迟启动失败: {ex}");
            var crashPath = Diag.WriteCrash("Startup", ex);
            _singleInstance?.Dispose();
            _singleInstance = null;

            try
            {
                MessageBox.Show(
                    Loc.App.StartupFailedMessage(ex.Message, crashPath),
                    Loc.App.StartupFailedTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception swallowedEx) { Diag.RecordSwallowed("App", swallowedEx); }

            Shutdown(1);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _bootQuietWakeCts, null, wakeCts) == wakeCts)
                wakeCts.Dispose();
        }
    }

    /// <summary>
    /// Phase 0/1（不可见预热 + 独占丝滑入场）：仅加载轻量配置、创建岛体窗口与兜底时钟，
    /// 先在不可见态完成首帧 JIT/MIL 预热、单次桌面亮暗对齐与连续流畅帧门禁，
    /// 再以 100% 独占 UI 线程完成丝滑展翅入场；期间锁住点击/悬停并推迟所有后台服务，
    /// 入场落定后再在 Phase 2 错峰挂载托盘、各 Provider 与插件并解锁交互。
    /// </summary>
    private void InitializePrimaryInstance(
        Stopwatch startupSw,
        StartupTimingBudget budget,
        bool isAutoStartLaunch,
        bool justUpdatedLaunch = false,
        bool isRecoveredLaunch = false)
    {
        _justUpdatedLaunch = justUpdatedLaunch;

        var config = AppConfig.Load();
        _config = config;
        MotionPreferences.UserReducedMotion = config.ReducedMotion;

        // AGY 账号键改用带本机盐的 HMAC：必须在 AgyQuotaProvider 开始解析之前设置
        AgyQuotaParser.SetAccountKeySalt(config.GetAgyAccountKeySaltBytes());

        var island = new IslandWindow();
        island.PrepareHotkeys(config);
        _island = island;
        var renderHealth = new RenderHealthGuard(
            requestRelaunch: (reason, cause) => PerformCleanRelaunch(reason, cause, isAutomaticRecovery: true),
            dispatcher: Dispatcher,
            isDesktopPaused: () => _island?.IsDesktopPausedForHealth ?? false,
            invalidateVisual: () => _island?.RequestRenderHealthInvalidation(),
            deferInitialDwmPidLookup: true);
        _renderHealth = renderHealth;
        island.BindRenderHealthGuard(renderHealth);
        island.TaskbarCreated += OnTaskbarCreated;
        island.VisualSuspensionChanged += OnVisualSuspensionChanged;
        island.AudioDemandChanged += OnAudioDemandChanged;
        island.DesktopSuspensionChanged += Settings.SettingsWindowHost.SetDesktopSuspended;
        island.DesktopSuspensionChanged += Settings.WhatsNewWindowHost.SetDesktopSuspended;

        island.OnPrevious = () => _media?.SkipPreviousAsync() ?? Task.CompletedTask;
        island.OnTogglePlay = () => _media?.TogglePlayPauseAsync() ?? Task.CompletedTask;
        island.OnNext = () => _media?.SkipNextAsync() ?? Task.CompletedTask;
        island.DotModeChanged += enabled =>
        {
            if (_config is not null)
            {
                _config.DotMode = enabled;
                _config.Save();
            }
            _bridge?.NotifyChanged();
        };
        island.ManuallyHiddenChanged += _ => _bridge?.NotifyChanged();

        var scheduler = new ActivityScheduler();
        var clock = new ClockProvider();
        clock.SetChimeSchedule(config.GetClockChimeScheduleSnapshot());
        _scheduler = scheduler;
        _clock = clock;
        scheduler.Register(clock);
        island.BindScheduler(scheduler);
        island.BindClock(clock);
        island.SetSurfaceThemeMode(config.SurfaceTheme);
        island.SetMonitorTarget(config.MonitorTarget, config.TargetMonitorDeviceName);
        island.SetIslandScalePreset(config.IslandScale);
        island.SetFullscreenBehavior(config.FullscreenBehavior);
        island.SetBackgroundMusicOrbEnabled(config.BackgroundMusicOrbEnabled);
        island.OnOpenWeatherSettings = () =>
        {
            if (_bridge is { } b)
                SettingsWindowHost.Show(b, SettingsNavigationTarget.FeaturesWeather);
        };
        island.OnOpenAboutSettings = () =>
        {
            if (_bridge is { } b)
                SettingsWindowHost.Show(b, SettingsNavigationTarget.About);
        };
        island.OnOpenWhatsNew = () =>
        {
            if (_bridge is { } b)
                WhatsNewWindowHost.Show(b);
        };

        // 同步预热兜底时钟，让首帧即具备时间活动数据
        _ = clock.StartAsync();

        if (config.DotMode) island.SetDotMode(true);
        island.SetEdgeHide(config.EdgeHideEnabled, config.EdgeHideDelaySeconds, config.EdgeHideBrowser);
        island.SetDotClickOnly(config.DotClickOnly);
        island.SetHoverAutoExpand(config.HoverAutoExpand);

        var currentAppVersion = UpdateService.GetCurrentAppVersion();
        var previewWelcomeVer = Environment.GetEnvironmentVariable(UpdateService.PreviewWelcomeVersionEnvVar)?.Trim();
        var previewWhatsNew = IsTruthyEnvFlag(Environment.GetEnvironmentVariable(PreviewWhatsNewEnvVar));
        var shouldShowPostUpgradeWhatsNew = ShouldShowPostUpgradeWhatsNew(
            config.IsReadOnly,
            isRecoveredLaunch,
            config.HasSeenWelcome,
            config.LastLaunchedVersion,
            currentAppVersion,
            justUpdatedLaunch);
        var showWhatsNewPromptAfterUnlock = shouldShowPostUpgradeWhatsNew || previewWhatsNew;
        var showFirstRunSetupAfterUnlock = !showWhatsNewPromptAfterUnlock
            && ShouldShowFirstRunSetup(
                config.IsReadOnly,
                isRecoveredLaunch,
                config.FirstRunSetupShown,
                justUpdatedLaunch,
                HasStartupAutomationOrPreviewOverride());
        var whatsNewPromptVersion = !string.IsNullOrWhiteSpace(previewWelcomeVer)
            ? previewWelcomeVer
            : currentAppVersion;

        Action revealEntrance = static () => { };
        var waitForBannerCompletion = false;
        var prewarmWelcomeCalligraphy = false;
        var prewarmUpdateCalligraphy = false;
        var prewarmBootGreeting = false;
        var bannerSafetyTimeoutMs = StartupTimingBudget.ShortBannerSafetyTimeoutMs;

        // 渲染自愈/手动重启（--recovered）：静默恢复，跳过首次欢迎、版本欢迎与开机问候
        if (isRecoveredLaunch)
        {
            Diag.Log("[startup] 恢复启动（--recovered），静默跳过欢迎与问候动画");
            if (!config.IsReadOnly && !string.Equals(config.LastLaunchedVersion, currentAppVersion, StringComparison.Ordinal))
            {
                config.LastLaunchedVersion = currentAppVersion;
                config.Save();
            }
        }
        else if (ShouldShowNewYearGreeting(shouldShowPostUpgradeWhatsNew, currentAppVersion,
                     config.HasSeenNewYear2027, HasStartupAutomationOrPreviewOverride()))
        {
            // Tie the greeting to this upgrade, even when the first launch is after January 1.
            config.HasSeenNewYear2027 = true;
            config.HasSeenWelcome = true;
            config.LastLaunchedVersion = currentAppVersion;
            config.Save();
            waitForBannerCompletion = true;
            prewarmBootGreeting = true;
            prewarmUpdateCalligraphy = true;
            bannerSafetyTimeoutMs = StartupTimingBudget.ShortBannerSafetyTimeoutMs * 2;
            island.QueueNewYearGreeting(currentAppVersion);
            revealEntrance = () => island.PlayBootGreeting(DateTime.Now);
        }
        else if (string.IsNullOrWhiteSpace(previewWelcomeVer)
                 && IslandWindow.ShouldGreetOnChristmas(DateTime.Now, config, isRecoveredLaunch))
        {
            // On a fresh install preserve onboarding. On an upgrade retain the version welcome.
            config.HasSeenChristmas2026 = true;
            config.LastLaunchedVersion = currentAppVersion;
            var firstRun = !config.HasSeenWelcome && !justUpdatedLaunch;
            config.HasSeenWelcome = true;
            config.Save();
            waitForBannerCompletion = true;
            if (firstRun)
            {
                prewarmWelcomeCalligraphy = true;
                bannerSafetyTimeoutMs = StartupTimingBudget.WelcomeBannerSafetyTimeoutMs + StartupTimingBudget.ShortBannerSafetyTimeoutMs;
                revealEntrance = () => island.PlayFirstLaunchWelcome(island.PlayChristmasGreeting);
            }
            else if (shouldShowPostUpgradeWhatsNew)
            {
                prewarmUpdateCalligraphy = true;
                bannerSafetyTimeoutMs = StartupTimingBudget.ShortBannerSafetyTimeoutMs * 2;
                revealEntrance = () => island.PlayVersionWelcomeAnimation(currentAppVersion, island.PlayChristmasGreeting);
            }
            else
            {
                revealEntrance = island.PlayChristmasGreeting;
            }
        }
        // 只读会话（config.json 被占用读不到）拿到的是默认值，HasSeenWelcome 恒为 false —— 不能据此重放欢迎引导
        else if (!config.HasSeenWelcome && !config.IsReadOnly && !justUpdatedLaunch)
        {
            config.HasSeenWelcome = true;
            config.LastLaunchedVersion = currentAppVersion;
            config.Save();
            waitForBannerCompletion = true;
            prewarmWelcomeCalligraphy = true;
            bannerSafetyTimeoutMs = StartupTimingBudget.WelcomeBannerSafetyTimeoutMs;
            revealEntrance = () => island.PlayFirstLaunchWelcome();
        }
        else if (!string.IsNullOrWhiteSpace(previewWelcomeVer))
        {
            waitForBannerCompletion = true;
            prewarmUpdateCalligraphy = true;
            revealEntrance = () => island.PlayVersionWelcomeAnimation(previewWelcomeVer);
        }
        else if (shouldShowPostUpgradeWhatsNew)
        {
            if (!config.IsReadOnly)
            {
                config.HasSeenWelcome = true;
                config.LastLaunchedVersion = currentAppVersion;
                config.Save();
            }
            waitForBannerCompletion = true;
            prewarmUpdateCalligraphy = true;
            revealEntrance = () => island.PlayVersionWelcomeAnimation(currentAppVersion);
        }
        else
        {
            if (!config.IsReadOnly && !string.Equals(config.LastLaunchedVersion, currentAppVersion, StringComparison.Ordinal))
            {
                config.LastLaunchedVersion = currentAppVersion;
                config.Save();
            }
            if (isAutoStartLaunch)
            {
                // 在真正揭幕展开那一帧才开始开机问候与 3.6s 计时，避免预热期吞掉问候时长
                prewarmBootGreeting = true;
                revealEntrance = () => island.PlayBootGreeting(DateTime.Now);
            }
        }

        island.BeginStartupEntranceProtection(budget, waitForBannerCompletion);

        island.ContentRendered += (_, _) =>
        {
            var ms = startupSw.ElapsedMilliseconds;
            _firstFrameMs ??= ms;
            Diag.Log($"[startup] 首帧渲染完成: {ms}ms");
            TryWriteStartupBenchFile();
            island.NotifyStartupContentRendered();
        };

        island.SetChristmasHatPreference(config.ChristmasHatEnabled);
        island.Show();
        island.StartChristmasSeason();

        RunThreePhaseStartupAsync(
            startupSw,
            budget,
            revealEntrance,
            prewarmWelcomeCalligraphy,
            prewarmUpdateCalligraphy,
            prewarmBootGreeting,
            bannerSafetyTimeoutMs,
            showWhatsNewPromptAfterUnlock,
            whatsNewPromptVersion,
            showFirstRunSetupAfterUnlock);
    }

    /// <summary>
    /// 三阶段启动主控：
    /// Phase 0（不可见 JIT/MIL 预热 + 单次桌面亮暗对齐 + 连续流畅帧门禁）→
    /// Phase 1（100% 独占 UI 线程的丝滑展开入场，零后台争抢）→
    /// Phase 2（入场落定后错峰轻载挂载托盘、服务与插件，finally 无条件解锁交互）。
    /// </summary>
    private async void RunThreePhaseStartupAsync(
        Stopwatch startupSw,
        StartupTimingBudget budget,
        Action revealEntrance,
        bool prewarmWelcomeCalligraphy,
        bool prewarmUpdateCalligraphy,
        bool prewarmBootGreeting,
        int bannerSafetyTimeoutMs,
        bool showWhatsNewPromptAfterUnlock,
        string whatsNewPromptVersion,
        bool showFirstRunSetupAfterUnlock)
    {
        var island = _island;
        var deferredServicesReady = false;
        try
        {
            if (_isExiting || island is null) return;

            await island.RunStartupWarmupAndEntranceAsync(
                revealEntrance,
                prewarmWelcomeCalligraphy,
                prewarmUpdateCalligraphy,
                prewarmBootGreeting,
                bannerSafetyTimeoutMs,
                _shutdownCts.Token);
            if (_isExiting) return;

            Diag.Log($"[startup] 入场展开落定: {startupSw.ElapsedMilliseconds}ms");
            island.CompleteStartupEntranceProtection();

            // 给入场末帧留出 1 个呼吸间隔后再开始后台服务错峰挂载
            await DelayUnlessCanceledAsync(Math.Min(budget.DeferredWaveGapMs, 120), _shutdownCts.Token);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (_isExiting) return;

            await InitializeDeferredServicesCoreAsync(startupSw, budget);
            deferredServicesReady = true;
        }
        catch (Exception ex)
        {
            // 异步启动链路跑在 Dispatcher 回调里，OnStartup 的 try/catch 罩不住它。
            // 这里不兜底的话，异常只会被 DispatcherUnhandledException 吞掉：岛体在、托盘没有，
            // 用户连退出的入口都找不到。
            Diag.Log($"!!! 后台服务挂载失败: {ex}");
            var crashPath = Diag.WriteCrash("StartupDeferred", ex);
            EnsureExitPathAfterDeferredFailure(ex, crashPath);
        }
        finally
        {
            if (!_isExiting && island is not null)
            {
                island.CompleteStartupEntranceProtection();
                island.SetStartupInteractionLocked(false);
                Diag.Log($"[startup] 启动交互已解锁: {startupSw.ElapsedMilliseconds}ms");
                if (deferredServicesReady && showWhatsNewPromptAfterUnlock)
                {
                    island.ShowWhatsNewPromptPill(whatsNewPromptVersion);
                }
                else if (deferredServicesReady && showFirstRunSetupAfterUnlock && _config is { } firstRunConfig)
                {
                    island.NotifyStartupUnlockedForFirstRunSetup(() => FirstRunSetupWindow.ShowOnce(firstRunConfig, _bridge));
                }
            }
        }
    }

    private static async Task DelayUnlessCanceledAsync(int delayMs, CancellationToken ct)
    {
        if (delayMs <= 0 || ct.IsCancellationRequested) return;
        try { await Task.Delay(delayMs, ct); }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 第二阶段失败后保证用户至少还有一条退出路径：
    /// 托盘已建好就照常运行（部分模块缺失）；桥已建好但托盘没起来就补建托盘；
    /// 都不行就弹错误框并退出，绝不留一个关不掉的岛体。
    /// </summary>
    private void EnsureExitPathAfterDeferredFailure(Exception error, string crashPath)
    {
        if (_isExiting || _tray is not null) return;

        if (_bridge is { } bridge)
        {
            try
            {
                _tray = new TrayIconHost(bridge, _renderHealth);
                return;
            }
            catch (Exception trayEx)
            {
                Diag.Log($"!!! 兜底创建托盘失败: {trayEx}");
            }
        }

        try
        {
            MessageBox.Show(
                Loc.App.StartupFailedMessage(error.Message, crashPath),
                Loc.App.StartupFailedTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (Exception ex) { Diag.RecordSwallowed("App", ex); }

        Shutdown(1);
    }

    private async Task InitializeDeferredServicesCoreAsync(Stopwatch startupSw, StartupTimingBudget budget)
    {
        if (_isExiting || _island is not { } island || _scheduler is not { } scheduler || _config is not { } config)
            return;

        var ct = _shutdownCts.Token;

        // 后台补齐初始 DWM PID（绝不在首帧 Show() 前于 UI 线程扫进程快照）
        _ = Task.Run(() => _renderHealth?.SeedInitialDwmPidIfNeeded());

        // Wave 1（纯轻量对象构造与事件接线，暂不启动任何重型后台线程、WinRT、COM 或子进程）
        var airPods = new AirPodsService();
        _airPods = airPods;
        island.BindAirPodsService(airPods);
        airPods.LidOpenedOrConnected += status =>
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting && _config?.AirPodsEnabled == true)
                    _island?.HandleAirPodsStatusUpdate(status, isInitialConnection: !_island.IsVisualSuspended);
            });
        airPods.StatusChanged += status =>
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting && _config?.AirPodsEnabled == true)
                    _island?.HandleAirPodsStatusUpdate(status, isInitialConnection: false);
            });
        airPods.Disconnected += () =>
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting) _island?.HandleAirPodsDisconnected();
            });

        // 音频输出一键切换（扬声器 ↔ AirPods）与实时麦克风占用检测（零 NuGet CoreAudio）
        var audioDevice = new AudioDeviceService(airPods);
        _audioDevice = audioDevice;
        if (island.IsVisualSuspended) audioDevice.SetSuspended(true);
        // 扬声器 ↔ 耳机切换时歌词偏移与自动设备延迟跟着换，并重查网易云 Opened 音频证据，通知已打开的设置页刷新状态行
        audioDevice.OutputChanged += state =>
        {
            _media?.NotifyAudioOutputChanged(state.CurrentId);
            Dispatcher.InvokeAsync(() =>
            {
                if (_isExiting) return;
                ApplyActiveLyricOffset();
                _bridge?.NotifyChanged();
            });
        };
        island.BindAudioDevice(audioDevice);

        // 独立右侧 Split 隐私指示气泡（摄像头 / 麦克风 / 位置，后台线程首轮注册表扫描，零 UI 卡顿）
        var privacy = new PrivacyIndicatorService(audioDevice);
        _privacy = privacy;
        if (island.IsVisualSuspended) privacy.SetSuspended(true);
        island.BindPrivacyIndicator(privacy);

        var privacyDemo = PrivacyIndicatorService.ParseDemoOverride(
            Environment.GetEnvironmentVariable("SHIMA_PRIVACY_DEMO"));
        if (privacyDemo is { } demoStatus)
        {
            if (demoStatus.AnyActive) island.SetDotMode(false);
            island.SetPrivacyDemoOverride(demoStatus);
        }

        // AirPods 入耳检测：摘下自动暂停、60 秒内重戴自动恢复
        var earDetection = new AirPodsEarDetectionProvider(airPods, mediaProvider: () => _media, audioDevice: audioDevice)
        {
            Enabled = config.MediaEnabled && config.AirPodsEnabled && config.AirPodsEarDetection,
        };
        _earDetection = earDetection;
        scheduler.Register(earDetection);

        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_isExiting) return;

        // 电源 / 音量 / USB / 网络 / 剪贴板中转站（仅对象构造与接线）
        var power = new PowerProvider(airPods);
        _power = power;
        RegisterToggleable(power, Loc.ProviderLabel(power.Id, "Power"));
        if (power.PowerSaver is { } powerSaver)
        {
            // 开启节电前的原阈值与"由 Shima 开启"标记落盘：崩溃或被杀重启后可据此对账并安全恢复
            powerSaver.SeedPersistenceState(
                config.PowerSaverRestoreThreshold,
                config.PowerSaverEnabledByShima,
                config.PowerSaverAppliedThreshold, config.PowerSaverSchemeId);
            powerSaver.PersistState = ps => InvokePersistPowerSaverState(
                Dispatcher,
                ct,
                () => _isExiting,
                () => PersistPowerSaverState(ps));
        }
        island.BindPower(power);
        island.BindPowerSaver(power);
        var volume = new VolumeProvider();
        RegisterToggleable(volume, Loc.ProviderLabel(volume.Id, "Volume"));

        var usb = new UsbDeviceProvider();
        _usb = usb;
        RegisterToggleable(usb, Loc.ProviderLabel(usb.Id, "USB Drives"));
        island.BindUsbDevice(usb);

        var network = new NetworkStatusProvider();
        _network = network;
        RegisterToggleable(network, Loc.ProviderLabel(network.Id, "Network"));

        // 剪贴板历史与文件中转站：只在本机，不联网
        var shelf = new ShelfStore();
        _shelf = shelf;
        shelf.SetRetention(
            config.EffectiveClipboardRetentionTtl,
            config.EffectiveFilesRetentionTtl);
        island.BindShelf(shelf);
        island.SetShelfDropEnabled(_config?.ShelfEnabled ?? true);
        var clipboard = new ClipboardProvider(shelf);
        _clipboard = clipboard;
        RegisterToggleable(clipboard, Loc.ProviderLabel(clipboard.Id, "Clipboard & Screenshots"));

        var sideAlerts = new SideAlertsProvider(power);
        _sideAlerts = sideAlerts;
        RegisterToggleable(sideAlerts, Loc.ProviderLabel(sideAlerts.Id, "Quick Status Popups"));
        island.BindSideAlerts(sideAlerts);

        // AGY 本地配额监控（纯只读本地缓存，0 网络 / 0 CDP / 0 凭据）
        var agyQuota = new AgyQuotaProvider();
        _agyQuota = agyQuota;
        if (island.IsVisualSuspended) agyQuota.SetSuspended(true);
        // 解析器在 AgyQuotaProvider 的后台线程上调用：只读 AppConfig 的不可变别名快照，
        // 绝不碰 UI 线程会改动的那个字典
        agyQuota.SetAliasResolver(ResolveAgyAlias);
        agyQuota.SetHiddenAccountFilter(IsAgyAccountHidden);
        _agyAccountsChanged = () =>
        {
            if (_isExiting || Dispatcher.HasShutdownStarted) return;
            if (Dispatcher.CheckAccess())
                _bridge?.NotifyChanged();
            else
                _ = Dispatcher.BeginInvoke(() => { if (!_isExiting) _bridge?.NotifyChanged(); });
        };
        agyQuota.AccountsChanged += _agyAccountsChanged;
        RegisterToggleable(agyQuota, Loc.ProviderLabel(agyQuota.Id, "AGY Quota"));
        island.BindAgyQuota(agyQuota);

        // 天气不进 _toggleable：它要定位 + 联网，属于该由用户显式开启的那一类，
        // 和其余"显示哪些事件"的开关不是一回事（那些默认全开）。
        // 它的开关是 WeatherEnabled，默认 false，和歌词一样兼作隐私开关。
        var weather = new WeatherProvider
        {
            ManualLatitude = config.Latitude,
            ManualLongitude = config.Longitude,
            ManualRegion = config.WeatherRegion,
        };
        _weather = weather;
        scheduler.Register(weather);

        var updateService = new UpdateService(
            config,
            requestShutdown: () => Dispatcher.BeginInvoke(() => Shutdown(0)),
            isAutoStartLaunch: _isAutoStartLaunch);
        updateService.SnapshotChanged += OnUpdateSnapshotChanged;
        _updateService = updateService;

        // 托盘与设置窗口共用这一个对象。两处各接一遍的话，加一个开关就得改两处，
        // 而漏改的那处不会有编译错误 —— 只会表现为"从一处改了、另一处没跟着变"
        _plugins = new PluginHost(Dispatcher);
        var bridge = new SettingsBridge
        {
            Plugins = _plugins,
            Config = config,

            ToggleExpanded = () =>
            {
                if (_island is null) return;
                if (_island.IsManuallyHidden)
                {
                    _island.SetManuallyHidden(false);
                    return;
                }
                _island.ToggleExpanded();
            },
            Restart = () => PerformCleanRelaunch("ManualRestart", cause: null, isAutomaticRecovery: false),
            Exit = Shutdown,
            ResetPosition = () => _island?.RevealFromActivation(),
            GetIslandHidden = () => _island?.IsManuallyHidden ?? false,
            SetIslandHidden = hidden =>
            {
                if (_island is { } isl) isl.SetManuallyHidden(hidden);
                else _bridge?.NotifyChanged();
            },
            OpenClipboardShelf = () => { if (IsEffectiveProviderEnabled("clipboard")) _island?.OpenShelf(ShelfMode.Clipboard); },
            OpenFilesShelf = () => { if (_config?.ShelfEnabled == true) _island?.OpenShelf(ShelfMode.Files); },

            SetMedia = SetMedia,
            SetAirPodsEnabled = SetAirPodsEnabled,
            SetShelfEnabled = SetShelfEnabled,
            SetClipboardRetention = mode => ChangeRetention(config, c => c.ClipboardRetention = mode),
            SetFilesRetention = mode => ChangeRetention(config, c => c.FilesRetention = mode),
            SetClipboardCustomRetentionMinutes = minutes => ChangeRetention(config, c =>
            {
                c.ClipboardCustomRetentionMinutes = AppConfig.ClampCustomRetentionMinutes(minutes);
                c.ClipboardRetention = ClipboardRetentionMode.Custom;
            }),
            SetFilesCustomRetentionMinutes = minutes => ChangeRetention(config, c =>
            {
                c.FilesCustomRetentionMinutes = AppConfig.ClampCustomRetentionMinutes(minutes);
                c.FilesRetention = FilesRetentionMode.Custom;
            }),
            SetLanguage = SetLanguage,
            IsProviderEnabled = IsEffectiveProviderEnabled,
            SetProviderEnabled = SetProviderEnabled,

            SetClockChimeInterval = mode => UpdateClockChimeConfig(c => c.ClockChimeInterval = mode),
            SetClockChimeActiveWindow = (enabled, startMin, endMin) => UpdateClockChimeConfig(c =>
            {
                c.ClockChimeActiveWindowEnabled = enabled;
                c.ClockChimeStartMinutes = ClockChimeHelper.ClampMinutesOfDay(startMin);
                c.ClockChimeEndMinutes = ClockChimeHelper.ClampMinutesOfDay(endMin);
            }),
            SetClockChimeCustomTimes = entries => UpdateClockChimeConfig(c => c.SetClockChimeCustomTimes(entries)),
            PreviewClockChime = () =>
            {
                if (_config is not { } cfg || _island is not { } isl) return;
                var preview = ClockChimeHelper.BuildPreviewAlert(cfg.GetClockChimeScheduleSnapshot(), DateTime.Now);
                isl.PreviewClockChime(preview);
            },

            SetDotMode = enabled =>
            {
                _island?.SetDotMode(enabled);
                if (_config is not null)
                {
                    _config.DotMode = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            RefreshEdgeHide = () =>
            {
                if (config.EdgeHideEnabled && !config.DotMode && island.IsClassicDotEnabled)
                    island.SetDotMode(false);
                island.SetEdgeHide(config.EdgeHideEnabled, config.EdgeHideDelaySeconds, config.EdgeHideBrowser);
                _bridge?.NotifyChanged();
            },
            RefreshDeviceAlerts = () =>
            {
                island.SetAgentAlertsEnabled(config.AgentAlertsEnabled);
                island.SetBluetoothEnabled(config.BluetoothEnabled);
                _bridge?.NotifyChanged();
            },
            SetDotClickOnly = enabled =>
            {
                _island?.SetDotClickOnly(enabled);
                if (_config is not null)
                {
                    _config.DotClickOnly = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            SetHoverAutoExpand = enabled =>
            {
                _island?.SetHoverAutoExpand(enabled);
                if (_config is not null)
                {
                    _config.HoverAutoExpand = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            SetReducedMotion = enabled =>
            {
                MotionPreferences.UserReducedMotion = enabled;
                _island?.OnReducedMotionChanged();
                if (_config is not null)
                {
                    _config.ReducedMotion = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            SetChristmasHatEnabled = enabled =>
            {
                _island?.SetChristmasHatPreference(enabled);
                if (_config is not null)
                {
                    _config.ChristmasHatEnabled = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            SetPulse = enabled =>
            {
                if (_config is not null)
                {
                    _config.PulseEnabled = enabled;
                    _config.Save();
                }
                SyncAudioPulse();
                _bridge?.NotifyChanged();
            },

            SetAirPodsEarDetection = enabled =>
            {
                if (_config is not null)
                {
                    _config.AirPodsEarDetection = enabled;
                    _config.Save();
                }
                SyncEarDetection();
                _bridge?.NotifyChanged();
            },

            SetLyrics = enabled =>
            {
                if (_config is not null)
                {
                    _config.LyricsEnabled = enabled;
                    _config.Save();
                }
                if (_config?.MediaEnabled == true)
                {
                    if (_media is { } liveMedia)
                    {
                        liveMedia.SetLyricSources(_config.LyricsUseAmllTtml, _config.LyricsUseLrclib);
                        liveMedia.SetLyricsEnabled(enabled);
                        OnAudioDemandChanged();
                    }
                }
                _bridge?.NotifyChanged();
            },

            SetLyricsUseAmllTtml = enabled =>
            {
                if (_config is not null)
                {
                    _config.LyricsUseAmllTtml = enabled;
                    _config.Save();
                }
                if (_media is not null)
                    _media.LyricsUseAmllTtml = enabled;
                _bridge?.NotifyChanged();
            },

            SetLyricsUseLrclib = enabled =>
            {
                if (_config is not null)
                {
                    _config.LyricsUseLrclib = enabled;
                    _config.Save();
                }
                if (_media is not null)
                    _media.LyricsUseLrclib = enabled;
                _bridge?.NotifyChanged();
            },

            GetCurrentLyricSource = () =>
                _config is { MediaEnabled: true, LyricsEnabled: true }
                    ? (_media?.CurrentLyricSource ?? LyricSourceKind.None)
                    : LyricSourceKind.None,

            SetLyricTranslation = mode =>
            {
                if (_media is not null) _media.TranslationMode = mode;   // setter 会立刻重发，不用等下一句
                if (_config is not null)
                {
                    _config.LyricTranslation = mode;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },

            SetLyricOffset = ms =>
            {
                // 滑块拖动时每个刻度都会进来。内存里的值（配置 + 媒体）立刻改，歌词实时跟着动；
                // 写盘与"通知设置页/托盘全量刷新"防抖到拖动停下 —— 逐刻度 NotifyChanged
                // 会让设置窗口每一格都整页重同步一遍。
                if (_config is not null) _config.LyricOffsetMs = ms;
                ApplyActiveLyricOffset();   // 立刻生效，不用等下一首
                ScheduleLyricOffsetCommit();
            },

            SetLyricOffsetHeadphone = ms =>
            {
                if (_config is not null) _config.LyricOffsetHeadphoneMs = ms;
                ApplyActiveLyricOffset();
                ScheduleLyricOffsetCommit();
            },
            FlushLyricOffset = () => FlushPendingLyricOffsetCommit(notifyBridge: false),
            SetLyricAutoLatencyEnabled = enabled =>
            {
                if (_config is not null)
                {
                    _config.LyricAutoLatencyEnabled = enabled;
                    _config.Save();
                }
                ApplyActiveLyricOffset();
                _bridge?.NotifyChanged();
            },
            GetCurrentAudioOutput = () => _audioDevice?.CurrentOutput,
            GetPipelineCalibrationDeltaMs = () => _media?.CurrentPipelineCalibrationDeltaMs ?? 0,
            GetCurrentLyricPlayerKey = () => _media?.GetCurrentLyricPlayerKey() ?? "",
            SetPlayerLyricOffset = (key, ms) =>
            {
                if (_config?.SetPlayerLyricOffsetMs(key, ms) == true)
                {
                    _media?.RefreshTrackLyricOffset();
                    ScheduleLyricOffsetCommit();
                }
            },
            GetCurrentTrackOffsetTarget = () => _media?.GetCurrentTrackOffsetTarget(),
            FindLyricVersions = (key, ct) => _media?.FindLyricVersionsAsync(key, ct)
                ?? Task.FromResult(Array.Empty<Providers.LyricVersion>()),
            SetTrackLyricOffset = (trackKey, ms) =>
            {
                if (_config is not null && _config.SetTrackLyricOffsetMs(trackKey, ms))
                {
                    _media?.RefreshTrackLyricOffset();
                    ScheduleLyricOffsetCommit();
                }
            },
            ClearTrackLyricOffsets = () =>
            {
                if (_config is not null && _config.ClearTrackLyricOffsets() > 0)
                {
                    _config.Save();
                    _media?.RefreshTrackLyricOffset();
                    _bridge?.NotifyChanged();
                }
            },

            SetWeather = enabled =>
            {
                if (_config is not null)
                {
                    _config.WeatherEnabled = enabled;
                    _config.Save();
                }

                if (_weather is { } wx)
                {
                    if (enabled)
                    {
                        wx.StartAsync().SafeFireAndForget("Weather.Start");
                    }
                    else
                    {
                        wx.Stop();
                        // Stop 只是不再发新活动，正在显示的那条要单独撤掉
                        _scheduler?.Clear(wx.Id);
                    }
                }

                RebuildToolbarViews();
                _island?.RefreshPinnedWeatherPeek();
                _bridge?.NotifyChanged();
            },

            GetSurfaceTheme = () => _config?.SurfaceTheme ?? SurfaceThemeMode.Auto,
            SetSurfaceTheme = SetSurfaceTheme,
            GetAdaptiveLightSurface = () => _config?.AdaptiveLightSurface ?? true,
            SetAdaptiveLightSurface = enabled => SetSurfaceTheme(enabled ? SurfaceThemeMode.Auto : SurfaceThemeMode.Dark),

            GetAvailableMonitors = WindowCentering.EnumerateMonitors,
            GetMonitorTarget = () => _config?.MonitorTarget ?? MonitorTargetMode.Primary,
            SetMonitorTarget = mode =>
            {
                if (_config is not null)
                {
                    _config.MonitorTarget = mode;
                    _config.Save();
                }
                _island?.SetMonitorTarget(mode, _config?.TargetMonitorDeviceName);
                _bridge?.NotifyChanged();
            },
            GetTargetMonitorDeviceName = () => _config?.TargetMonitorDeviceName,
            SetTargetMonitorDeviceName = deviceName =>
            {
                var normalized = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
                if (_config is not null)
                {
                    _config.TargetMonitorDeviceName = normalized;
                    _config.Save();
                }
                _island?.SetMonitorTarget(_config?.MonitorTarget ?? MonitorTargetMode.Primary, normalized);
                _bridge?.NotifyChanged();
            },
            GetIslandScale = () => _config?.IslandScale ?? IslandScalePreset.Standard,
            SetIslandScale = preset =>
            {
                if (_config is not null)
                {
                    _config.IslandScale = preset;
                    _config.Save();
                }
                _island?.SetIslandScalePreset(preset);
                _bridge?.NotifyChanged();
            },
            GetFullscreenBehavior = () => _config?.FullscreenBehavior ?? FullscreenBehavior.AutoHide,
            SetFullscreenBehavior = behavior =>
            {
                if (_config is not null)
                {
                    _config.FullscreenBehavior = behavior;
                    _config.Save();
                }
                _island?.SetFullscreenBehavior(behavior);
                _bridge?.NotifyChanged();
            },
            GetIgnoreBrowserMedia = () => _config?.IgnoreBrowserMedia ?? false,
            SetIgnoreBrowserMedia = ignore =>
            {
                if (_config is not null)
                {
                    _config.IgnoreBrowserMedia = ignore;
                    _config.Save();
                }
                _media?.SetIgnoreBrowserMedia(ignore);
                _bridge?.NotifyChanged();
            },
            GetBackgroundMusicOrbEnabled = () => _config?.BackgroundMusicOrbEnabled ?? true,
            SetBackgroundMusicOrbEnabled = enabled =>
            {
                if (_config is not null)
                {
                    _config.BackgroundMusicOrbEnabled = enabled;
                    _config.Save();
                }
                _island?.SetBackgroundMusicOrbEnabled(enabled);
                _bridge?.NotifyChanged();
            },
            GetToolbarItems = BuildToolbarItemOptions,
            SetToolbarOrder = orderedIds =>
            {
                if (_config is not null)
                {
                    _config.SetToolbarOrder(orderedIds);
                    _config.Save();
                }
                RebuildToolbarViews();
                _bridge?.NotifyChanged();
            },
            SetToolbarItemVisible = (providerId, visible) =>
            {
                if (_config is not null && _config.SetToolbarItemVisible(providerId, visible))
                {
                    _config.Save();
                    RebuildToolbarViews();
                    _bridge?.NotifyChanged();
                }
            },
            ResetToolbarLayout = () =>
            {
                if (_config is not null)
                {
                    _config.ResetToolbarPreferences();
                    _config.Save();
                }
                RebuildToolbarViews();
                _island?.OnPluginToolbarGroupingChanged(null, dedicated: true);
                _bridge?.NotifyChanged();
            },
            GetPluginDedicatedInToolbar = pluginId => _config?.IsPluginDedicatedInToolbar(pluginId) ?? true,
            SetPluginDedicatedInToolbar = (pluginId, dedicated) =>
            {
                if (_config is null || string.IsNullOrWhiteSpace(pluginId)) return;
                var changed = _config.SetPluginGroupedInToolbar(pluginId, !dedicated);
                if (!dedicated)
                    changed |= _config.SetToolbarItemHidden("plugins", false);
                if (!changed) return;

                _config.Save();
                RebuildToolbarViews();
                _island?.OnPluginToolbarGroupingChanged(pluginId, dedicated);
                _bridge?.NotifyChanged();
            },
            GetLocalDataUsage = ComputeLocalDataUsage,
            ClearClipboardHistory = () => _ = ClearClipboardHistoryLive(),
            ClearFileShelf = () => _ = ClearFileShelfLive(),
            ClearRecentMediaHistory = () => _ = ClearRecentMediaHistoryLive(),
            TryClearClipboardHistory = ClearClipboardHistoryLive,
            TryClearFileShelf = ClearFileShelfLive,
            TryClearRecentMediaHistory = ClearRecentMediaHistoryLive,
            ExportConfig = ExportConfigToFile,
            ImportConfig = ImportConfigFromFile,

            TryResetSection = ResetSettingsSection,
            TryResetAll = ResetAllSettings,

            GetAgyQuotaConnected = () => _agyQuota?.CurrentSnapshot?.HasQuotaData == true,
            OpenAgySyncToolUrl = OpenAgySyncToolUrl,

            GetAgyAccountAliases = () => _agyQuota?.GetAccountAliasList() ?? [],
            GetAgyAccountItems = () => _agyQuota?.GetSettingsAccountItems() ?? [],
            SetAgyAccountAlias = (accountKey, rawAlias) =>
            {
                if (_config is not null && !string.IsNullOrWhiteSpace(accountKey))
                {
                    // 同时清掉旧版无盐哈希键下的同账号别名，避免它在查找回落时"复活"
                    AgyQuotaParser.TryGetLegacyAccountKey(accountKey, out var legacyKey);
                    _config.SetAgyAccountAlias(accountKey, rawAlias, legacyKey);
                    _config.Save();
                }

                _agyQuota?.NotifyAliasesChanged();
                _bridge?.NotifyChanged();
            },

            GetHiddenAgyAccountCount = () => _config?.HiddenAgyAccountCount ?? 0,
            HideAgyAccount = accountKey =>
            {
                if (_config is not null && !string.IsNullOrWhiteSpace(accountKey))
                {
                    AgyQuotaParser.TryGetLegacyAccountKey(accountKey, out var legacyKey);
                    _config.HideAgyAccount(accountKey, legacyKey);
                    _config.Save();
                }

                _agyQuota?.NotifyHiddenAccountsChanged();
                _bridge?.NotifyChanged();
            },
            UnhideAgyAccount = accountKey =>
            {
                if (_config is not null && !string.IsNullOrWhiteSpace(accountKey))
                {
                    AgyQuotaParser.TryGetLegacyAccountKey(accountKey, out var legacyKey);
                    _config.UnhideAgyAccount(accountKey, legacyKey);
                    _config.Save();
                }

                _agyQuota?.NotifyHiddenAccountsChanged();
                _bridge?.NotifyChanged();
            },
            RestoreHiddenAgyAccounts = () =>
            {
                if (_config is not null && _config.RestoreAllHiddenAgyAccounts() > 0)
                {
                    _config.Save();
                }

                _agyQuota?.NotifyHiddenAccountsChanged();
                _bridge?.NotifyChanged();
            },

            GetAutoCheckUpdates = () => _config?.AutoCheckUpdates ?? true,
            SetAutoCheckUpdates = enabled =>
            {
                if (_config is not null)
                {
                    _config.AutoCheckUpdates = enabled;
                    _config.Save();
                }
                _bridge?.NotifyChanged();
            },
            GetUpdateSnapshot = () => _updateService?.CurrentSnapshot
                ?? UpdateSnapshot.CreateIdle(UpdateService.GetCurrentAppVersion()),
            CheckForUpdatesAsync = ct => _updateService?.CheckForUpdatesAsync(force: true, ct)
                ?? Task.FromResult(UpdateSnapshot.CreateIdle(UpdateService.GetCurrentAppVersion())),
            DownloadAndApplyUpdateAsync = ct => _updateService?.DownloadAndApplyUpdateAsync(ct)
                ?? Task.FromResult(UpdateSnapshot.CreateIdle(UpdateService.GetCurrentAppVersion())),
            CancelUpdateDownload = () => _updateService?.CancelDownload(),
            SkipCurrentUpdate = () =>
            {
                _updateService?.SkipCurrentUpdate();
                _tray?.RefreshMenuState();
                _bridge?.NotifyChanged();
            },
            PreviewUpdateAnimation = () =>
            {
                var info = _updateService?.CurrentSnapshot.AvailableUpdate
                    ?? UpdateService.CreatePreviewUpdateInfo();
                _island?.PlayUpdateAvailableAnimation(info);
            },
            OpenReleasePage = () => _updateService?.OpenReleasePage(),
            OpenAboutSettings = () =>
            {
                if (_bridge is { } b)
                    SettingsWindowHost.Show(b, SettingsNavigationTarget.About);
            },
            OpenWhatsNew = () =>
            {
                if (_bridge is { } b)
                    WhatsNewWindowHost.Show(b);
            },

            SetLocation = (lat, lon, region) =>
            {
                if (_config is not null)
                {
                    _config.Latitude = lat;
                    _config.Longitude = lon;
                    _config.WeatherRegion = region;
                    _config.Save();
                }

                // 位置换了要立刻重新定位，否则得等最长 6 小时的重定位周期
                if (_weather is { } wx)
                {
                    wx.ManualLatitude = lat;
                    wx.ManualLongitude = lon;
                    wx.ManualRegion = region;
                    wx.InvalidateLocation();
                }
                _island?.RefreshPinnedWeatherPeek();
                _bridge?.NotifyChanged();
            },

            HotkeyLabel = kind => _island?.HotkeyLabel(kind),
            SetHotkey = (kind, text) =>
            {
                var applied = _island?.TrySetHotkey(kind, text);
                _bridge?.NotifyChanged();
                return applied;
            },
            SubscribeHotkeyFired = handler => { if (_island is not null) _island.HotkeyFired += handler; },
            UnsubscribeHotkeyFired = handler => { if (_island is not null) _island.HotkeyFired -= handler; },

            SetAutoStart = AutoStart.Set,
            AutoStartEnabled = () => AutoStart.IsEnabled,

            SetStartMenu = StartMenu.Set,
            StartMenuRegistered = () => StartMenu.IsRegistered,

            OpenConfigFolder = OpenConfigFolder,
            Providers = BuildProviderToggles(),
        };
        _bridge = bridge;
        island.OpenSettingsFromHotkey = () => SettingsWindowHost.Show(bridge);
        island.CanOpenShelfFromHotkey = mode => mode == ShelfMode.Clipboard
            ? IsEffectiveProviderEnabled("clipboard") : _config?.ShelfEnabled == true;
        _plugins.Store.SettingsRequested += () => SettingsWindowHost.Show(bridge, SettingsNavigationTarget.Plugins);
        _plugins.Store.Changed += _ =>
        {
            if (_isExiting || _config is null) return;
            var nextSig = ComputeToolbarPluginSignature();
            if (string.Equals(nextSig, _lastToolbarPluginSignature, StringComparison.Ordinal)) return;
            RebuildToolbarViews();
            _bridge?.NotifyChanged();
        };
        island.BindPluginGroupingPredicate(id => _config?.IsPluginGroupedInToolbar(id) == true);
        island.SetAgentAlertsEnabled(config.AgentAlertsEnabled);
        island.AttachPlugins(_plugins);
        island.BindCodexLiveStatus(_plugins);

        await island.WaitForCurrentMorphSettledAsync(StartupTimingBudget.MorphYieldMaxWaitMs, ct);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_isExiting) return;

        // Wave 1 收尾：单独隔离 WinForms/GDI+/Shell_NotifyIcon 托盘创建，绝不与入场动画重叠
        _tray = new TrayIconHost(bridge, _renderHealth);

        // 岛体右键工具栏能切换的视图（按已启用模块动态组装，关闭模块立即隐藏入口）。
        var clockId = _clock?.Id ?? "clock";
        RebuildToolbarViews();

        await DelayUnlessCanceledAsync(budget.DeferredWaveGapMs, ct);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_isExiting) return;

        // Wave 2：启动轻量系统 Provider（电源/音量/USB/网络/剪贴板/右侧轻提示）与后台中转站/节电对账
        _ = scheduler.StartAllAsync(id =>
            id != clockId
            && id != weather.Id
            && id != MediaProviderId
            && id != earDetection.Id
            && id != agyQuota.Id
            && (!_toggleable.ContainsKey(id) || IsEffectiveProviderEnabled(id)));

        island.SetBluetoothEnabled(config.BluetoothEnabled);
        if (power.PowerSaver is { } startupPowerSaver)
        {
            _ = Task.Run(() =>
            {
                if (_isExiting) return;
                try
                {
                    _ = startupPowerSaver.ReconcileStartupState();
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isExiting) HandleStartupPowerSaverManualRestoreNotice(power, island);
                    });
                }
                catch (Exception ex) { Diag.Log($"[startup] 节电对账异常: {ex.Message}"); }
            });
        }

        _ = shelf.LoadAsync(Dispatcher, ct).ContinueWith(
            t =>
            {
                if (t.IsFaulted && t.Exception is { } ex)
                {
                    Diag.Log($"[startup] ShelfStore 加载异常: {ex.GetBaseException().Message}");
                    return;
                }

                if (_clearExitFilesOnStart
                    && t.IsCompletedSuccessfully
                    && !_isExiting
                    && _config?.FilesRetention == FilesRetentionMode.ClearOnExit
                    && ReferenceEquals(_shelf, shelf))
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isExiting
                            && _config?.FilesRetention == FilesRetentionMode.ClearOnExit
                            && ReferenceEquals(_shelf, shelf))
                        {
                            shelf.ClearFiles();
                        }
                    });
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);

        await DelayUnlessCanceledAsync(budget.DeferredWaveGapMs, ct);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_isExiting) return;

        // Wave 3：媒体（先后台完成 RecentMediaStore DPAPI 读取）、音频频谱与错峰硬件外设探测（CoreAudio / 隐私 / BLE）
        if (config.MediaEnabled)
        {
            await Task.Run(() =>
            {
                try { _ = MediaSessionProvider.DefaultRecentStore; } catch (Exception ex) { Diag.RecordSwallowed("App", ex); }
            }, ct);
            if (_isExiting) return;
            CreateAndBindMedia(config);
            _mediaStarted = true;
        }

        var audio = new AudioPulse();
        _audio = audio;
        island.BindAudio(audio);
        _media?.BindAudioPulse(audio);
        if (config.MediaEnabled && config.PulseEnabled)
        {
            SetAudioPulsePowerState(true);
            ScheduleAudioPulseIdleSuspend();
        }

        _ = scheduler.StartAllAsync(id =>
            (id == MediaProviderId && config.MediaEnabled)
            || (id == earDetection.Id && config.MediaEnabled && config.AirPodsEnabled && config.AirPodsEarDetection)
            || (id == weather.Id && config.WeatherEnabled));

        _ = Task.Run(() =>
        {
            if (_isExiting) return;
            try
            {
                audioDevice.Start();
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_isExiting) return;
                    ApplyActiveLyricOffset();
                    _bridge?.NotifyChanged();
                });
            }
            catch (Exception ex) { Diag.Log($"[startup] AudioDevice 启动异常: {ex.Message}"); }
        });

        _ = Task.Run(async () =>
        {
            await DelayUnlessCanceledAsync(100, ct).ConfigureAwait(false);
            if (_isExiting || ct.IsCancellationRequested) return;
            try { privacy.Start(); }
            catch (Exception ex) { Diag.Log($"[startup] Privacy 启动异常: {ex.Message}"); }
        });

        if (config.AirPodsEnabled)
        {
            _ = Task.Run(async () =>
            {
                await DelayUnlessCanceledAsync(220, ct).ConfigureAwait(false);
                if (_isExiting || ct.IsCancellationRequested) return;
                try { airPods.Start(); }
                catch (Exception ex) { Diag.Log($"[startup] AirPods 启动异常: {ex.Message}"); }
            });
        }

        await DelayUnlessCanceledAsync(budget.DeferredWaveGapMs, ct);
        await island.WaitForCurrentMorphSettledAsync(StartupTimingBudget.MorphYieldMaxWaitMs, ct);
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_isExiting) return;

        // Wave 4：AGY 配额监控（SQLite/文件监听）与逐项错峰插件启动（推迟 Codex 伴生子进程冷启）
        if (IsEffectiveProviderEnabled(agyQuota.Id))
            _ = scheduler.StartAllAsync(id => id == agyQuota.Id);

        await _plugins.StartStaggeredAsync(
            ct,
            stepDelayMs: 45,
            codexCompanionDelayMs: budget.CodexCompanionDelayMs,
            yieldWhileMorphing: token => island.WaitForCurrentMorphSettledAsync(StartupTimingBudget.MorphYieldMaxWaitMs, token));
        if (_isExiting) return;

        if (_scheduler?.Peek() is { ProviderId: MediaProviderId } initialMedia)
            _plugins.OnMediaActivity(initialMedia);

        // 调试入口：SHIMA_SHELF=clipboard|files 时直接把面板拉起来，
        // 省得为了看一眼布局每次都要右键点工具栏（自动化点击打不进 NOACTIVATE 窗口）。
        var shelfDemo = Environment.GetEnvironmentVariable("SHIMA_SHELF");
        if (!string.IsNullOrEmpty(shelfDemo))
        {
            try
            {
                _island?.OpenShelf(
                    shelfDemo.Equals("files", StringComparison.OrdinalIgnoreCase)
                        ? ShelfMode.Files
                        : ShelfMode.Clipboard);
            }
            catch (Exception ex)
            {
                Diag.Log($"!!! 打开中转面板失败: {ex}");
            }
        }

        // 调试入口：SHIMA_AIRPODS_DEMO=1 时启动 1 秒后注入一次模拟 AirPods 开盖广播
        var airPodsDemo = Environment.GetEnvironmentVariable("SHIMA_AIRPODS_DEMO");
        if (!string.IsNullOrEmpty(airPodsDemo))
        {
            _ = Task.Delay(1000, ct).ContinueWith(t =>
            {
                if (t.IsCanceled || ct.IsCancellationRequested || _isExiting) return;

                Dispatcher.InvokeAsync(() =>
                {
                    if (_isExiting || ct.IsCancellationRequested || _airPods is null) return;
                    var demoBytes = Convert.FromHexString("071901142055887805000000000000000000000000000000000000");
                    _airPods.InjectAdvertisement(AppleBleParser.AppleCompanyId, demoBytes, -55);
                });
            }, TaskScheduler.Default);
        }

#if DEBUG
        // 开发用：SHIMA_SETTINGS=1 时启动就把设置窗口打开。
        // Win11 的托盘是 XAML 岛，脚本点不到那个菜单项（试过，读不到按钮矩形），
        // 而设置页的每一次改动都得看图确认 —— 没这个钩子就只能手点。
        if (Environment.GetEnvironmentVariable("SHIMA_SETTINGS") == "1")
        {
            Settings.SettingsWindowHost.Show(bridge);

            // 顺手置顶。外部脚本用 SetWindowPos(HWND_TOPMOST) 抢不过别的置顶窗口
            // （QQ、壁纸引擎之类），而每改一处外观都要截图确认 ——
            // 让它自己置顶比在外面反复争 z-order 可靠得多。仅开发钩子路径生效。
            foreach (Window w in Windows)
            {
                if (w is Settings.SettingsWindow) w.Topmost = true;
            }
        }
#endif

        // 调试/验收入口：SHIMA_AGY_QUOTA_DEMO=1（演示快照）或 live（实时本机缓存）直接钉住并展开 AGY 额度卡
        var agyQuotaDemo = Environment.GetEnvironmentVariable("SHIMA_AGY_QUOTA_DEMO");
        if (!string.IsNullOrEmpty(agyQuotaDemo) && !agyQuotaDemo.Equals("0", StringComparison.OrdinalIgnoreCase))
        {
            var useLive = agyQuotaDemo.Equals("live", StringComparison.OrdinalIgnoreCase);
            _island?.ShowAgyQuotaDemo(useLive);
        }

        // 启动延迟更新检查：仅匿名读取静态版本清单（零遥测），开启自动检查或设置 SHIMA_PREVIEW_UPDATE 时触发
        var hasPreviewEnv = UpdateService.TryCreatePreviewUpdateFromEnvironment() is not null;
        if (config.AutoCheckUpdates || hasPreviewEnv)
        {
            ScheduleDeferredUpdateCheck(hasPreviewEnv ? PreviewUpdateCheckDelayMs : AutoUpdateCheckDelayMs, hasPreviewEnv);
        }

        // 启动早期后台清扫过期（>7 天）且不属于当前进程的更新暂存文件，不阻塞首帧
        _ = Task.Run(() => UpdateService.SweepStaleStagingFiles());

        // 仅在主实例首帧渲染后消费并提示上次更新故障（--just-updated 成功启动时静默清掉残留标记）
        HandleStartupUpdateFailureNotice(updateService, scheduler, island);

        // 自启命令行升级 + 开始菜单快捷方式迁移与状态缓存放到低优后台 STA 线程延迟执行，零 UI / 动画干扰
        _ = Task.Delay(800, ct).ContinueWith(t =>
        {
            if (t.IsCanceled || _isExiting) return;
            var bgSta = new Thread(() =>
            {
                try
                {
                    if (_isExiting) return;
                    AutoStart.UpgradeCommandLineIfNeeded();
                    StartMenu.MigrateLegacyLink();
                }
                catch (Exception ex) { Diag.RecordSwallowed("App", ex); }
            })
            {
                IsBackground = true,
                Name = "Shima.ShellShortcuts",
            };
            bgSta.SetApartmentState(ApartmentState.STA);
            bgSta.Start();
        }, TaskScheduler.Default);

        var fullMs = startupSw.ElapsedMilliseconds;
        _fullInitMs = fullMs;
        Diag.Log($"[startup] 后台服务挂载完成: {fullMs}ms");
        TryConfirmUpdateStartup();
        TryWriteStartupBenchFile();
    }

    internal static bool TryConfirmUpdateStartupCore(
        string[] args,
        long? fullInitMs,
        bool isExiting,
        ref int confirmedFlag,
        Func<string[], bool>? confirmOverride = null)
    {
        if (isExiting || fullInitMs is null)
            return false;

        if (Interlocked.Exchange(ref confirmedFlag, 1) != 0)
            return true;

        var confirm = confirmOverride ?? UpdateService.ConfirmUpdateStartup;
        return confirm(args);
    }

    private void TryConfirmUpdateStartup()
    {
        // 锁屏或息屏自启时 ContentRendered 可能不会触发；只要后台服务全部挂载完成即确认健康启动，
        // 避免更新助手 90s 超时误杀并回滚已正常启动的新版。
        _ = TryConfirmUpdateStartupCore(
            Environment.GetCommandLineArgs(),
            _fullInitMs,
            _isExiting,
            ref _updateStartupConfirmed);
    }

    private void TryWriteStartupBenchFile()
    {
        if (_benchWritten || _firstFrameMs is not { } firstMs || _fullInitMs is not { } fullMs)
            return;

        _benchWritten = true;
        var benchPath = Environment.GetEnvironmentVariable("SHIMA_STARTUP_BENCH_FILE");
        if (string.IsNullOrWhiteSpace(benchPath)) return;

        try
        {
            var dir = Path.GetDirectoryName(benchPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmp = benchPath + ".tmp";
            File.WriteAllText(tmp, $"firstFrameMs={firstMs}\nfullInitMs={fullMs}\n");
            File.Move(tmp, benchPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Diag.Log($"[startup] 写入启动基准文件失败: {ex.Message}");
        }
    }

    private void SyncMediaVisualSuspension(bool suspended)
    {
        _media?.SetVisualsSuspended(suspended);
        _audioIdleSuspendTimer?.Stop();
        SetAudioPulsePowerState(!suspended && _media?.CachedPlaybackActive == true);
    }

    private void OnAudioDemandChanged()
    {
        if (_isExiting || _audio is null) return;
        if (_media?.CachedPlaybackActive == true) SetAudioPulsePowerState(true);
    }

    internal static bool NeedsAudioCapture(bool enabled, bool suspended, bool main, bool background, bool calibrating)
        => enabled && !suspended && (main || background || calibrating);

    private void OnVisualSuspensionChanged(bool suspended)
    {
        if (_isExiting) return;
        SyncMediaVisualSuspension(suspended);
        _audioDevice?.SetSuspended(suspended);
        _privacy?.SetSuspended(suspended);
        // AudioDeviceService / PrivacyIndicatorService / AgyQuotaProvider 的 SetSuspended(false)
        // 已各自在后台恢复监听/定时器并触发一次状态对齐（无需重复并发刷新）。
        _agyQuota?.SetSuspended(suspended);
    }

    private MediaSessionProvider CreateAndBindMedia(AppConfig config)
    {
        var media = new MediaSessionProvider
        {
            TranslationMode = config.LyricTranslation,
            LyricOffsetMs = ResolveActiveLyricOffset(config),
            OutputLatencyMs = ResolveActiveOutputLatency(config),
            PlayerLyricOffsetResolver = key => _config?.GetPlayerLyricOffsetMs(key) ?? 0,
            TrackLyricOffsetResolver = key => _config?.GetTrackLyricOffsetMs(key) ?? 0,
        };
        media.SetIgnoreBrowserMedia(config.IgnoreBrowserMedia);
        media.SetLyricSources(config.LyricsUseAmllTtml, config.LyricsUseLrclib);
        if (config.LyricsEnabled) media.SetLyricsEnabled(true);
        if (_audio is { } existingAudio) media.BindAudioPulse(existingAudio);
        if (_audioDevice?.CurrentOutput.CurrentId is { Length: > 0 } initOutId)
            media.SetAudioOutputDeviceId(initOutId);
        media.PipelineCalibrationChanged += _ => Dispatcher.BeginInvoke(() =>
        {
            if (!_isExiting) _bridge?.NotifyChanged();
        });
        _mediaFresh = () => OnMediaFreshPlaybackStarted(media);
        _mediaActivity = activity => OnMediaActivityChangedForAudioPulse(media, activity);
        _mediaLyricSource = _ => OnMediaLyricSourceChanged(media);
        _mediaTrackChanged = () => OnMediaTrackChanged(media);
        media.FreshPlaybackStarted += _mediaFresh;
        media.ActivityChanged += _mediaActivity;
        media.LyricSourceChanged += _mediaLyricSource;
        media.CurrentTrackChanged += _mediaTrackChanged;
        _media = media;
        if (_island?.IsVisualSuspended == true) SyncMediaVisualSuspension(true);
        _scheduler?.Register(media);
        _island?.BindMedia(media);
        _island?.BindRecentMedia(media);
        return media;
    }

    private void OnMediaLyricSourceChanged(MediaSessionProvider sender)
    {
        if (_isExiting) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_isExiting || !ReferenceEquals(_media, sender)) return;
            _bridge?.NotifyChanged();
        });
    }

    private void OnMediaTrackChanged(MediaSessionProvider sender)
    {
        if (_isExiting) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_isExiting || !ReferenceEquals(_media, sender)) return;
            _bridge?.NotifyChanged();
        });
    }

    private void OnMediaFreshPlaybackStarted(MediaSessionProvider sender)
    {
        if (_isExiting) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_isExiting || !ReferenceEquals(_media, sender)) return;
            UpdateAudioPulseForPlayback(isPlaying: true);
            _island?.SwitchToMusicOnFreshPlayback();
        });
    }

    private void OnMediaActivityChangedForAudioPulse(MediaSessionProvider sender, IslandActivity? activity)
    {
        if (_isExiting) return;
        var isPlaying = activity is { HasTransportControls: true, IsPlaying: true };
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_isExiting && ReferenceEquals(sender, _media))
            {
                UpdateAudioPulseForPlayback(isPlaying);
                _plugins?.OnMediaActivity(activity);
            }
        });
    }

    private void UpdateAudioPulseForPlayback(bool isPlaying)
    {
        if (_config is not { MediaEnabled: true, PulseEnabled: true } || _island?.IsVisualSuspended == true)
        {
            _audioIdleSuspendTimer?.Stop();
            SetAudioPulsePowerState(false);
            return;
        }

        if (isPlaying)
        {
            _audioIdleSuspendTimer?.Stop();
            SetAudioPulsePowerState(true);
        }
        else
        {
            ScheduleAudioPulseIdleSuspend();
        }
    }

    private void ScheduleAudioPulseIdleSuspend()
    {
        if (_isExiting) return;
        if (_audioIdleSuspendTimer is null)
        {
            _audioIdleSuspendTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(AudioIdleSuspendDelaySeconds),
            };
            _audioIdleSuspendTimer.Tick += (_, _) =>
            {
                _audioIdleSuspendTimer?.Stop();
                if (_isExiting) return;
                if (_config is { MediaEnabled: true, PulseEnabled: true } && _media?.CachedPlaybackActive == true)
                    return;
                SetAudioPulsePowerState(false);
            };
        }

        if (!_audioIdleSuspendTimer.IsEnabled)
            _audioIdleSuspendTimer.Start();
    }

    private void SetAudioPulsePowerState(bool shouldRun)
    {
        if (_audio is null) return;
        // Keep onset detection alive for lyrics independently of the endpoint
        // level, including the silence immediately preceding a mid-track resume.
        var island = _island;
        shouldRun &= NeedsAudioCapture(
            _config is { MediaEnabled: true, PulseEnabled: true },
            island?.IsVisualSuspended != false,
            island?.NeedsMainSpectrum == true, island?.NeedsBackgroundSpectrum == true,
            _config?.LyricsEnabled == true);
        if (Volatile.Read(ref _wantAudioPulseRunning) == shouldRun) return;
        Volatile.Write(ref _wantAudioPulseRunning, shouldRun);

        // AudioPulse.Stop() 最多会 Join 1.5s，绝不在 UI 线程同步阻塞
        Task.Run(() =>
        {
            lock (_audioPulseSyncGate)
            {
                if (_isExiting || _audio is not { } audio) return;
                var want = Volatile.Read(ref _wantAudioPulseRunning)
                    && _config is { MediaEnabled: true, PulseEnabled: true };
                if (want) audio.Start();
                else audio.Stop();
            }
        }).SafeFireAndForget("AudioPulse.PowerState");
    }

    private bool IsEffectiveProviderEnabled(string id)
        => _config is { } config && ResolveEffectiveProviderEnabled(config, id, AgyQuotaProvider.HasLocalInstall());

    internal static bool ResolveEffectiveProviderEnabled(AppConfig config, string id, bool hasLocalAgyInstall)
    {
        if (string.Equals(id, AgyQuotaProvider.ProviderKey, StringComparison.Ordinal))
            return config.IsProviderEnabled(id, defaultEnabled: hasLocalAgyInstall);

        if (string.Equals(id, "clipboard", StringComparison.Ordinal))
            return config.ShelfEnabled && config.IsProviderEnabled(id);

        return config.IsProviderEnabled(id);
    }

    private void SyncAudioPulse()
    {
        if (_config is not { } config) return;
        var active = config.MediaEnabled && config.PulseEnabled;
        _island?.SetMediaPulseEnabled(active);
        if (_audio is null) return;
        if (!active)
        {
            _audioIdleSuspendTimer?.Stop();
            SetAudioPulsePowerState(false);
            return;
        }

        if (_media?.CachedPlaybackActive == true)
        {
            _audioIdleSuspendTimer?.Stop();
            SetAudioPulsePowerState(true);
        }
        else
        {
            SetAudioPulsePowerState(true);
            ScheduleAudioPulseIdleSuspend();
        }
    }

    private void SyncEarDetection()
    {
        if (_config is not { } config || _earDetection is not { } ear) return;
        var effective = config.MediaEnabled && config.AirPodsEnabled && config.AirPodsEarDetection;
        ear.Enabled = effective;
        if (effective)
        {
            _ = ear.StartAsync();
        }
        else
        {
            ear.Stop();
            _scheduler?.Clear(ear.Id);
        }
    }

    private void SetLanguage(UiLanguage language)
    {
        if (_config is not null)
        {
            _config.Language = language;
            _config.Save();
        }

        Loc.SetLanguage(language);
        RebuildToolbarViews();
        _bridge?.NotifyChanged();
    }

    private void SetMedia(bool enabled)
    {
        if (_config is not { } config) return;
        config.MediaEnabled = enabled;
        config.Save();

        if (enabled)
        {
            if (!_mediaStarted)
            {
                var media = CreateAndBindMedia(config);
                _mediaStarted = true;
                _ = media.StartAsync();
            }
        }
        else
        {
            _mediaStarted = false;
            var oldMedia = _media;
            _media = null;
            _island?.BindMedia(null);
            _island?.BindRecentMedia(null);
            if (oldMedia is not null)
            {
                oldMedia.FreshPlaybackStarted -= _mediaFresh;
                oldMedia.ActivityChanged -= _mediaActivity;
                oldMedia.LyricSourceChanged -= _mediaLyricSource;
                oldMedia.CurrentTrackChanged -= _mediaTrackChanged;
                _scheduler?.Unregister(oldMedia);
                oldMedia.Stop();
            }
            _scheduler?.Clear(MediaProviderId);
            _plugins?.OnMediaActivity(null);
        }

        SyncAudioPulse();
        SyncEarDetection();
        RebuildToolbarViews();
        _bridge?.NotifyChanged();
    }

    private void SetAirPodsEnabled(bool enabled)
    {
        if (_config is not null)
        {
            _config.AirPodsEnabled = enabled;
            _config.Save();
        }

        if (enabled)
        {
            _airPods?.Start();
        }
        else
        {
            _airPods?.Stop();
            _island?.HandleAirPodsDisconnected();
            _island?.CloseAirPodsCard();
        }

        SyncEarDetection();
        _bridge?.NotifyChanged();
    }

    internal static void ApplyRetention(AppConfig config, ShelfStore? shelf)
        => shelf?.SetRetention(config.EffectiveClipboardRetentionTtl, config.EffectiveFilesRetentionTtl);

    private void ChangeRetention(AppConfig config, Action<AppConfig> change)
    {
        // A null duration is intentional for unlimited / until-exit retention.
        change(config);
        if (config.TrySave(out _)) ApplyRetention(config, _shelf);
        _bridge?.NotifyChanged();
    }

    private void SetShelfEnabled(bool enabled)
    {
        if (_config is not null)
        {
            _config.ShelfEnabled = enabled;
            _config.Save();
        }

        _island?.SetShelfDropEnabled(enabled);
        if (enabled)
        {
            if (_config?.IsProviderEnabled("clipboard") == true)
                _ = _clipboard?.StartAsync();
        }
        else
        {
            _island?.CloseShelf();
            _clipboard?.Stop();
            _scheduler?.Clear("clipboard");
        }

        RebuildToolbarViews();
        _bridge?.NotifyChanged();
    }

    private bool HasActiveStandalonePlugins() => _plugins?.Store.Enabled.Count > 0;

    private IReadOnlyList<ToolbarCatalog.DedicatedPluginDescriptor> BuildDedicatedPluginDescriptors() =>
        _config is { } config
            ? ToolbarCatalog.BuildDedicatedDescriptors(config, _plugins?.Store)
            : [];

    private bool HasGroupedStandalonePlugins()
    {
        if (_config is not { } config || _plugins is not { } plugins) return false;
        var enabled = plugins.Store.Enabled;
        for (var i = 0; i < enabled.Count; i++)
        {
            if (config.IsPluginGroupedInToolbar(enabled[i].Id))
                return true;
        }
        return false;
    }

    private string ComputeToolbarPluginSignature()
    {
        var dedicated = BuildDedicatedPluginDescriptors();
        var hasGrouped = HasGroupedStandalonePlugins();
        return ComputeToolbarPluginSignature(dedicated, hasGrouped);
    }

    private static string ComputeToolbarPluginSignature(
        IReadOnlyList<ToolbarCatalog.DedicatedPluginDescriptor> dedicated,
        bool hasGrouped)
    {
        if (dedicated.Count == 0)
            return hasGrouped ? "G1" : "G0";

        var sb = new System.Text.StringBuilder(dedicated.Count * 40 + 4);
        sb.Append(hasGrouped ? "G1" : "G0");
        for (var i = 0; i < dedicated.Count; i++)
        {
            var d = dedicated[i];
            sb.Append('|').Append(d.PluginId)
              .Append(':').Append(d.Label)
              .Append(':').Append(d.Glyph)
              .Append(':').Append(d.IconPath ?? string.Empty)
              .Append(':').Append(d.PackageDirectory ?? string.Empty);
        }
        return sb.ToString();
    }

    /// <summary>
    /// 计算底部工具栏应显示的视图 ID 列表（顺序即左到右排列）。
    /// 规则：凡在设置中关闭的模块/功能，以及无归入合集的插件时的「插件」格子，一律不出现在底栏中；
    /// 已启用的独立插件按默认专属格子（<c>plugin:&lt;pluginId&gt;</c>）呈现，时钟作为兜底始终保留。
    /// </summary>
    internal static IReadOnlyList<string> ResolveToolbarViewIds(
        AppConfig config,
        bool hasLocalAgyInstall,
        bool hasActiveStandalonePlugins = true,
        IReadOnlyList<ToolbarCatalog.DedicatedPluginDescriptor>? dedicatedPlugins = null) =>
        ToolbarCatalog.Visible(
            config,
            id => string.Equals(id, "plugins", StringComparison.Ordinal)
                ? hasActiveStandalonePlugins
                : ResolveEffectiveProviderEnabled(config, id, hasLocalAgyInstall),
            dedicatedPlugins);

    private IReadOnlyList<ToolbarItemOption> BuildToolbarItemOptions()
    {
        if (_config is not { } config) return [];
        var installed = AgyQuotaProvider.HasLocalInstall();
        var dedicated = BuildDedicatedPluginDescriptors();
        var hasGrouped = HasGroupedStandalonePlugins();
        return ToolbarCatalog.Options(
            config,
            id => string.Equals(id, "plugins", StringComparison.Ordinal)
                ? hasGrouped
                : ResolveEffectiveProviderEnabled(config, id, installed),
            dedicated);
    }

    private void RebuildToolbarViews()
    {
        if (_island is not { } island || _config is not { } config) return;
        var dedicated = BuildDedicatedPluginDescriptors();
        var hasGrouped = HasGroupedStandalonePlugins();
        _lastToolbarPluginSignature = ComputeToolbarPluginSignature(dedicated, hasGrouped);
        var ids = ResolveToolbarViewIds(config, AgyQuotaProvider.HasLocalInstall(), hasGrouped, dedicated);
        island.BindViews(ToolbarCatalog.Views(this, island, ids, dedicated));
    }

    private void RegisterToggleable(IIslandProvider provider, string label)
    {
        _toggleable[provider.Id] = provider;
        _providerLabels[provider.Id] = label;
        _scheduler?.Register(provider);
    }

    private List<ProviderToggle> BuildProviderToggles()
    {
        var list = new List<ProviderToggle>();

        foreach (var (id, provider) in _toggleable)
        {
            // 不再带"当前值"——当前值一律实时从 AppConfig 读（见 SettingsBridge 的注释）
            list.Add(new ProviderToggle(
                id,
                _providerLabels.GetValueOrDefault(id, id),
                enabled => SetProviderEnabled(provider, enabled)));
        }

        // 整点与自定义时刻报时挂在常驻 ClockProvider 上，不随开关关闭时钟本体，单独作为系统弹窗开关暴露
        list.Add(new ProviderToggle(
            ClockProvider.ChimeToggleId,
            Loc.ProviderLabel(ClockProvider.ChimeToggleId, "Hourly Chime"),
            SetClockChimeEnabled));

        return list;
    }

    private void SyncClockChimeSchedule()
    {
        if (_config is { } config)
            _clock?.SetChimeSchedule(config.GetClockChimeScheduleSnapshot());
    }

    private void SetClockChimeEnabled(bool enabled)
    {
        if (_config is null) return;
        _config.SetProviderEnabled(ClockProvider.ChimeToggleId, enabled);
        SyncClockChimeSchedule();
        _bridge?.NotifyChanged();
    }

    private void UpdateClockChimeConfig(Action<AppConfig> edit)
    {
        if (_config is not { } config) return;
        edit(config);
        config.Save();
        SyncClockChimeSchedule();
        _bridge?.NotifyChanged();
    }

    private void SetProviderEnabled(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        if (string.Equals(id, ClockProvider.ChimeToggleId, StringComparison.Ordinal))
        {
            SetClockChimeEnabled(enabled);
            return;
        }

        if (_weather is { } wx && string.Equals(id, wx.Id, StringComparison.Ordinal))
        {
            _bridge?.SetWeather(enabled);
            return;
        }

        if (_toggleable.TryGetValue(id, out var provider))
        {
            SetProviderEnabled(provider, enabled);
            return;
        }

        _config?.SetProviderEnabled(id, enabled);
        RebuildToolbarViews();
        _bridge?.NotifyChanged();
    }

    private void SetProviderEnabled(IIslandProvider provider, bool enabled)
    {
        _config?.SetProviderEnabled(provider.Id, enabled);

        var effectiveEnabled = IsEffectiveProviderEnabled(provider.Id);
        try
        {
            if (effectiveEnabled)
            {
                provider.StartAsync().SafeFireAndForget($"Provider.Start:{provider.Id}");
            }
            else
            {
                provider.Stop();
                // Stop 只是不再发新活动，正在显示的那条要单独撤掉
                _scheduler?.Clear(provider.Id);
                if (string.Equals(provider.Id, "clipboard", StringComparison.Ordinal))
                    _island?.CloseShelf();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[app] 切换 {provider.Id} 失败: {ex.Message}");
        }

        RebuildToolbarViews();
        _bridge?.NotifyChanged();
    }

    private void SetSurfaceTheme(SurfaceThemeMode mode)
    {
        if (_config is not null)
        {
            _config.SurfaceTheme = mode;
            _config.Save();
        }

        _island?.SetSurfaceThemeMode(mode);
        _bridge?.NotifyChanged();
    }

    private void ApplyMediaEnabledLive(bool enabled)
    {
        if (_config is not { } config) return;

        if (enabled)
        {
            if (!_mediaStarted)
            {
                var media = CreateAndBindMedia(config);
                _mediaStarted = true;
                _ = media.StartAsync();
            }
            else if (_media is { } liveMedia)
            {
                liveMedia.SetIgnoreBrowserMedia(config.IgnoreBrowserMedia);
                liveMedia.SetLyricSources(config.LyricsUseAmllTtml, config.LyricsUseLrclib);
                liveMedia.SetLyricsEnabled(config.LyricsEnabled);
                liveMedia.TranslationMode = config.LyricTranslation;
                liveMedia.SetLyricTiming(
                    ResolveActiveLyricOffset(config),
                    ResolveActiveOutputLatency(config));
            }
        }
        else
        {
            _mediaStarted = false;
            var oldMedia = _media;
            _media = null;
            _island?.BindMedia(null);
            _island?.BindRecentMedia(null);
            if (oldMedia is not null)
            {
                oldMedia.FreshPlaybackStarted -= _mediaFresh;
                oldMedia.ActivityChanged -= _mediaActivity;
                oldMedia.LyricSourceChanged -= _mediaLyricSource;
                oldMedia.CurrentTrackChanged -= _mediaTrackChanged;
                _scheduler?.Unregister(oldMedia);
                oldMedia.Stop();
            }
            _scheduler?.Clear(MediaProviderId);
            _plugins?.OnMediaActivity(null);
        }

        SyncAudioPulse();
        SyncEarDetection();
    }

    private void ApplyAirPodsEnabledLive(bool enabled)
    {
        if (enabled)
        {
            _airPods?.Start();
        }
        else
        {
            _airPods?.Stop();
            _island?.HandleAirPodsDisconnected();
            _island?.CloseAirPodsCard();
        }

        SyncEarDetection();
    }

    private void ApplyShelfEnabledLive(bool enabled)
    {
        _island?.SetShelfDropEnabled(enabled);
        if (enabled)
        {
            if (_config?.IsProviderEnabled("clipboard") == true)
                _ = _clipboard?.StartAsync();
        }
        else
        {
            _island?.CloseShelf();
            _clipboard?.Stop();
            _scheduler?.Clear("clipboard");
        }
    }

    private void ApplyWeatherEnabledLive(bool enabled)
    {
        if (_weather is { } wx)
        {
            if (enabled)
            {
                wx.StartAsync().SafeFireAndForget("Weather.Start");
            }
            else
            {
                wx.Stop();
                _scheduler?.Clear(wx.Id);
            }
        }
    }

    private void ApplyToggleableProvidersLive()
    {
        foreach (var (id, provider) in _toggleable)
        {
            var effectiveEnabled = IsEffectiveProviderEnabled(id);
            try
            {
                if (effectiveEnabled)
                {
                    provider.StartAsync().SafeFireAndForget($"Provider.Start:{id}");
                }
                else
                {
                    provider.Stop();
                    _scheduler?.Clear(id);
                    if (string.Equals(id, "clipboard", StringComparison.Ordinal))
                        _island?.CloseShelf();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[app] 重置同步 {id} 失败: {ex.Message}");
            }
        }
    }

    internal static void ApplyGeneralSectionLive(AppConfig config, IslandWindow? island)
    {
        // 只把配置同步到语言与岛体视觉/窗口策略，绝不顺手抹掉用户或导入配置里的 SkippedVersion
        Loc.SetLanguage(config.Language);
        island?.SetSurfaceThemeMode(config.SurfaceTheme);
        island?.SetDotMode(config.DotMode);
        island?.SetEdgeHide(config.EdgeHideEnabled, config.EdgeHideDelaySeconds, config.EdgeHideBrowser);
        island?.SetDotClickOnly(config.DotClickOnly);
        island?.SetHoverAutoExpand(config.HoverAutoExpand);
        MotionPreferences.UserReducedMotion = config.ReducedMotion;
        island?.OnReducedMotionChanged();
        island?.SetChristmasHatPreference(config.ChristmasHatEnabled);
        island?.SetMonitorTarget(config.MonitorTarget, config.TargetMonitorDeviceName);
        island?.SetIslandScalePreset(config.IslandScale);
        island?.SetFullscreenBehavior(config.FullscreenBehavior);
    }

    private void ApplySectionLive(SettingsSection section)
    {
        if (_config is not { } config) return;

        switch (section)
        {
            case SettingsSection.General:
                ApplyGeneralSectionLive(config, _island);
                break;

            case SettingsSection.Modules:
                ApplyMediaEnabledLive(config.MediaEnabled);
                _island?.SetAgentAlertsEnabled(config.AgentAlertsEnabled);
                _island?.SetBluetoothEnabled(config.BluetoothEnabled);
                ApplyAirPodsEnabledLive(config.AirPodsEnabled);
                ApplyShelfEnabledLive(config.ShelfEnabled);
                ApplyWeatherEnabledLive(config.WeatherEnabled);
                ApplyToggleableProvidersLive();
                SyncClockChimeSchedule();
                _shelf?.SetRetention(
                    config.EffectiveClipboardRetentionTtl,
                    config.EffectiveFilesRetentionTtl);
                _agyQuota?.NotifyAliasesChanged();
                _agyQuota?.NotifyHiddenAccountsChanged();
                _island?.RefreshPinnedWeatherPeek();
                break;

            case SettingsSection.Music:
                SyncAudioPulse();
                SyncEarDetection();
                _island?.SetBackgroundMusicOrbEnabled(config.BackgroundMusicOrbEnabled);
                if (_media is { } media)
                {
                    media.SetIgnoreBrowserMedia(config.IgnoreBrowserMedia);
                    media.SetLyricSources(config.LyricsUseAmllTtml, config.LyricsUseLrclib);
                    if (config.MediaEnabled)
                        media.SetLyricsEnabled(config.LyricsEnabled);
                    media.TranslationMode = config.LyricTranslation;
                    media.SetLyricTiming(
                        ResolveActiveLyricOffset(config),
                        ResolveActiveOutputLatency(config));
                }
                break;

            case SettingsSection.Weather:
                ApplyWeatherEnabledLive(config.WeatherEnabled);
                if (_weather is { } wx)
                {
                    wx.ManualLatitude = config.Latitude;
                    wx.ManualLongitude = config.Longitude;
                    wx.ManualRegion = config.WeatherRegion;
                    wx.InvalidateLocation();
                }
                _island?.RefreshPinnedWeatherPeek();
                break;

            case SettingsSection.Hotkeys:
                _island?.ResetHotkeysToDefault();
                break;
        }
    }

    private LocalDataUsageSnapshot ComputeLocalDataUsage()
    {
        var configPath = string.IsNullOrWhiteSpace(_config?.PersistencePathOverride)
            ? AppConfig.DefaultFilePath
            : _config.PersistencePathOverride;

        if (_media is { } liveMedia)
        {
            var cfgBytes = SafeLocalFileLength(configPath);
            var shelfBytes = _shelf?.GetStorageSizeBytes() ?? 0;
            var recentBytes = liveMedia.GetRecentMediaStorageSizeBytes();
            var totalBytes = cfgBytes + shelfBytes + recentBytes;
            return new LocalDataUsageSnapshot(
                totalBytes,
                cfgBytes,
                shelfBytes,
                recentBytes,
                _shelf?.ClipboardCount ?? 0,
                _shelf?.FilesCount ?? 0,
                liveMedia.RecentMediaCount);
        }

        var fallbackStore = MediaSessionProvider.DefaultRecentStore;
        return ComputeLocalDataUsageForPaths(configPath, _shelf, fallbackStore);
    }

    internal static LocalDataUsageSnapshot ComputeLocalDataUsageForPaths(
        string? configPath,
        ShelfStore? shelf,
        RecentMediaStore? recentStore)
    {
        var cfgBytes = SafeLocalFileLength(configPath);
        var shelfBytes = shelf?.GetStorageSizeBytes() ?? 0;
        var recentBytes = recentStore?.GetStorageSizeBytes() ?? 0;
        var totalBytes = cfgBytes + shelfBytes + recentBytes;
        return new LocalDataUsageSnapshot(
            totalBytes,
            cfgBytes,
            shelfBytes,
            recentBytes,
            shelf?.ClipboardCount ?? 0,
            shelf?.FilesCount ?? 0,
            recentStore?.Count ?? 0);
    }

    private static long SafeLocalFileLength(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;
            return Math.Max(0L, info.Length);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("App", ex);
            return 0;
        }
    }

    private bool ClearClipboardHistoryLive()
        => ClearClipboardHistoryCore(_shelf, Dispatcher, _bridge);

    internal static bool ClearClipboardHistoryCore(
        ShelfStore? shelf,
        Dispatcher? dispatcher,
        SettingsBridge? bridge)
    {
        var cleared = false;
        if (shelf is not null)
        {
            cleared = dispatcher is null || dispatcher.CheckAccess()
                ? shelf.TryClearClipboard()
                : dispatcher.Invoke(shelf.TryClearClipboard);
        }
        bridge?.NotifyChanged();
        return cleared;
    }

    private bool ClearFileShelfLive()
        => ClearFileShelfCore(_shelf, Dispatcher, _bridge);

    internal static bool ClearFileShelfCore(
        ShelfStore? shelf,
        Dispatcher? dispatcher,
        SettingsBridge? bridge)
    {
        var cleared = false;
        if (shelf is not null)
        {
            cleared = dispatcher is null || dispatcher.CheckAccess()
                ? shelf.TryClearFiles()
                : dispatcher.Invoke(shelf.TryClearFiles);
        }
        bridge?.NotifyChanged();
        return cleared;
    }

    private bool ClearRecentMediaHistoryLive()
        => ClearRecentMediaHistoryCore(_media, fallbackStore: null, _bridge);

    internal static bool ClearRecentMediaHistoryCore(
        MediaSessionProvider? media,
        RecentMediaStore? fallbackStore,
        SettingsBridge? bridge)
    {
        bool cleared;
        if (media is not null)
        {
            cleared = media.TryClearRecentMedia();
        }
        else
        {
            var store = fallbackStore ?? MediaSessionProvider.DefaultRecentStore;
            cleared = store.TryClear();
        }
        bridge?.NotifyChanged();
        return cleared;
    }

    private ConfigTransferResult ExportConfigToFile(string destinationPath)
    {
        if (_config is not { } config)
            return ConfigTransferResult.Fail(Loc.Pick("Configuration is not ready.", "配置尚未就绪。"));

        return config.TryExportToFile(destinationPath, out var error)
            ? ConfigTransferResult.Ok
            : ConfigTransferResult.Fail(error);
    }

    private ConfigTransferResult ImportConfigFromFile(string sourcePath)
    {
        if (_config is not { } config)
            return ConfigTransferResult.Fail(Loc.Pick("Configuration is not ready.", "配置尚未就绪。"));

        return ImportConfigFromFileCore(
            config,
            sourcePath,
            _island,
            ApplySectionLive,
            () =>
            {
                RebuildToolbarViews();
                _agyQuota?.NotifyAliasesChanged();
                _agyQuota?.NotifyHiddenAccountsChanged();
                _tray?.RefreshMenuState();
                _bridge?.NotifyChanged();
            });
    }

    internal static ConfigTransferResult ImportConfigFromFileCore(
        AppConfig config,
        string sourcePath,
        IslandWindow? island,
        Action<SettingsSection> applySectionLive,
        Action? onApplied = null)
    {
        // 导入前先拍快照：一旦后续写盘失败，立刻回滚内存，避免出现"运行中看似已改、磁盘未变"的假象
        var snapshot = config.CaptureUserSettingsSnapshot();
        if (!config.TryImportFromFile(sourcePath, out var error))
            return ConfigTransferResult.Fail(error);

        if (!config.TrySave(out var saveError))
        {
            config.RestoreUserSettingsSnapshot(snapshot);
            Diag.Log($"[config] 导入配置后写盘失败，已回滚内存更改: {saveError}");
            return ConfigTransferResult.Fail(Loc.Settings.ConfigSaveFailed(saveError));
        }

        AgyQuotaParser.SetAccountKeySalt(config.GetAgyAccountKeySaltBytes());

        applySectionLive(SettingsSection.General);
        applySectionLive(SettingsSection.Modules);
        applySectionLive(SettingsSection.Music);
        applySectionLive(SettingsSection.Weather);

        var hotkeyWarning = ApplyImportedHotkeys(config, snapshot, island);

        onApplied?.Invoke();
        return string.IsNullOrWhiteSpace(hotkeyWarning)
            ? ConfigTransferResult.Ok
            : ConfigTransferResult.OkWithWarning(hotkeyWarning);
    }

    internal static string? ApplyImportedHotkeys(
        AppConfig config,
        AppConfig preImportSnapshot,
        IslandWindow? island)
    {
        if (island is null) return null;
        var hasWindow = new System.Windows.Interop.WindowInteropHelper(island).Handle != IntPtr.Zero;
        var claims = new HashSet<(uint Modifiers, uint Key)>();
        bool Apply(HotkeyKind kind, string text)
        {
            if (!Core.Hotkey.TryParse(text, out var mods, out var key, out _)) return false;
            if (claims.Contains((mods, key)) || hasWindow && island.TrySetHotkey(kind, text) is null) return false;
            return claims.Add((mods, key));
        }

        // Release before applying swaps. Prioritize unchanged bindings in partial imports.
        island.ResetHotkeysToDefault();
        var failures = new List<(HotkeyKind Kind, string Requested)>();
        foreach (var kind in Enum.GetValues<HotkeyKind>()
                     .OrderBy(k => config.GetHotkey(k) != preImportSnapshot.GetHotkey(k)))
        {
            if (config.GetHotkey(kind) is { Length: > 0 } text && !Apply(kind, text))
                failures.Add((kind, text));
        }

        var warnings = new List<string>();
        foreach (var (kind, requested) in failures)
        {
            var previous = preImportSnapshot.GetHotkey(kind);
            // A swap may already have assigned this key to a different action.
            config.SetHotkey(kind, previous != null && Apply(kind, previous) ? previous : null);
            warnings.Add(Loc.Settings.ImportConfigHotkeyConflictItem(
                Core.Hotkey.DisplayName(kind), requested.Trim(), island.HotkeyLabel(kind) ?? Loc.Settings.HotkeyNone));
        }

        if (!hasWindow) island.PrepareHotkeys(config);
        if (warnings.Count == 0) return null;
        if (!config.TrySave(out var error)) warnings.Add(Loc.Settings.ConfigSaveFailed(error));
        return Loc.Settings.ImportConfigWithHotkeyWarnings(string.Join("; ", warnings));
    }

    internal static bool TryResetSettingsCore(AppConfig config, SettingsSection? section)
        => config.TryCommitEdit(() =>
        {
            if (section is { } page) config.ResetSection(page);
            else config.ResetAll();
        });

    private bool ResetSettingsSection(SettingsSection section)
    {
        if (_config is not { } config || !TryResetSettingsCore(config, section)) return false;

        ApplySectionLive(section);
        RebuildToolbarViews();
        _bridge?.NotifyChanged();
        return true;
    }

    private bool ResetAllSettings()
    {
        if (_config is not { } config || !TryResetSettingsCore(config, null)) return false;

        ApplySectionLive(SettingsSection.General);
        _updateService?.ClearSkippedVersion();
        ApplySectionLive(SettingsSection.Modules);
        ApplySectionLive(SettingsSection.Music);
        ApplySectionLive(SettingsSection.Weather);
        ApplySectionLive(SettingsSection.Hotkeys);

        RebuildToolbarViews();
        _agyQuota?.NotifyAliasesChanged();
        _agyQuota?.NotifyHiddenAccountsChanged();
        _bridge?.NotifyChanged();
        return true;
    }

    /// <summary>
    /// AGY 别名解析（AgyQuotaProvider 后台线程调用）。只读不可变快照；
    /// 查不到时回落到旧版无盐哈希键，并把迁移动作投递回 UI 线程完成。
    /// </summary>
    private string? ResolveAgyAlias(string key)
    {
        if (_config is not { } config || string.IsNullOrEmpty(key)) return null;
        if (config.TryGetAgyAccountAlias(key, out var alias)) return alias;

        if (AgyQuotaParser.TryGetLegacyAccountKey(key, out var legacyKey)
            && config.TryGetAgyAccountAlias(legacyKey, out alias))
        {
            if (!_isExiting)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_isExiting || _config is not { } c) return;
                    if (c.MigrateAgyAccountAlias(legacyKey, key)) c.RequestSave();
                });
            }
            return alias;
        }

        return null;
    }

    private bool IsAgyAccountHidden(string key)
    {
        if (_config is not { } config || string.IsNullOrEmpty(key)) return false;
        if (config.IsAgyAccountHidden(key)) return true;

        if (AgyQuotaParser.TryGetLegacyAccountKey(key, out var legacyKey)
            && config.IsAgyAccountHidden(legacyKey))
        {
            if (!_isExiting)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_isExiting || _config is not { } c) return;
                    if (c.MigrateHiddenAgyAccountKey(legacyKey, key)) c.RequestSave();
                });
            }
            return true;
        }

        return false;
    }

    private void OnUpdateSnapshotChanged(UpdateSnapshot snapshot)
    {
        if (_isExiting) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_isExiting) return;
            _bridge?.NotifyUpdateSnapshotChanged(snapshot);
            _tray?.RefreshMenuState();
        });
    }

    private void ScheduleDeferredUpdateCheck(int delayMs, bool preview = false)
    {
        var token = _shutdownCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (_isExiting || token.IsCancellationRequested || _updateService is not { } svc)
                    return;

                if (!preview && _config?.AutoCheckUpdates != true) return;
                var snap = await svc.CheckForUpdatesAsync(force: false, token).ConfigureAwait(false);
                if (_isExiting || token.IsCancellationRequested)
                    return;

                if ((preview || _config?.AutoCheckUpdates == true) && snap.HasUpdate && snap.AvailableUpdate is { } info)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_isExiting) return;
                        _island?.PlayUpdateAvailableAnimation(info);
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // 正常退出取消
            }
            catch (Exception ex)
            {
                Diag.Log($"[update] 启动后台检查异常: {ex.GetType().Name}");
            }
        }, token);
    }

    private void HandleStartupUpdateFailureNotice(
        UpdateService updateService,
        ActivityScheduler scheduler,
        IslandWindow island)
    {
        if (_justUpdatedLaunch) return;

        if (UpdateService.ConsumeUpdateFailureNotice() is not { } failureNotice)
            return;

        Diag.Log($"[update] 启动检测到上次更新失败记录 ({failureNotice.ErrorCode}): {failureNotice.Detail}");
        updateService.ApplyStartupFailureNotice(failureNotice);

        var noticeProvider = new UpdateFailureNoticeProvider(failureNotice);
        scheduler.Register(noticeProvider);

        // 避免与首次欢迎 / 版本欢迎 / 开机问候动画在同一时刻争抢岛体展示位
        var hasStartupBanner = island.IsWelcomeActiveForTest
            || island.IsUpdateBannerActiveForTest
            || island.IsBootGreetingActiveForTest;

        if (!hasStartupBanner)
        {
            noticeProvider.Publish();
            return;
        }

        var token = _shutdownCts.Token;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(4_200, token).ConfigureAwait(false);
                if (_isExiting || token.IsCancellationRequested) return;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_isExiting && !token.IsCancellationRequested)
                        noticeProvider.Publish();
                });
            }
            catch (OperationCanceledException)
            {
                // 正常退出取消
            }
        }, token).SafeFireAndForget("Startup.UpdateFailureNoticeDelay");
    }

    internal static bool InvokePersistPowerSaverState(
        Dispatcher dispatcher,
        CancellationToken shutdownToken,
        Func<bool> isExiting,
        Func<bool> persist)
    {
        if (isExiting() || shutdownToken.IsCancellationRequested || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return false;

        if (dispatcher.CheckAccess())
            return !isExiting() && !shutdownToken.IsCancellationRequested && persist();

        try
        {
            return dispatcher.Invoke(
                () => !isExiting() && !shutdownToken.IsCancellationRequested && persist(),
                DispatcherPriority.Normal,
                shutdownToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private bool PersistPowerSaverState(PowerSaverPersistenceState ps)
    {
        if (_isExiting || _config is not { } cfg) return false;
        var previous = (cfg.PowerSaverRestoreThreshold, cfg.PowerSaverEnabledByShima,
            cfg.PowerSaverAppliedThreshold, cfg.PowerSaverSchemeId);
        cfg.PowerSaverRestoreThreshold = ps.RestoreThreshold;
        cfg.PowerSaverEnabledByShima = ps.EnabledByShima;
        cfg.PowerSaverAppliedThreshold = ps.AppliedThreshold;
        cfg.PowerSaverSchemeId = ps.SchemeId;
        if (cfg.TrySave(out _)) return true;
        (cfg.PowerSaverRestoreThreshold, cfg.PowerSaverEnabledByShima,
            cfg.PowerSaverAppliedThreshold, cfg.PowerSaverSchemeId) = previous;
        return false;
    }

    private void HandleStartupPowerSaverManualRestoreNotice(PowerProvider power, IslandWindow island)
    {
        if (!power.ManualRestorePending) return;

        var hasStartupBanner = island.IsWelcomeActiveForTest
            || island.IsUpdateBannerActiveForTest
            || island.IsBootGreetingActiveForTest;

        if (!hasStartupBanner)
        {
            power.PublishManualRestoreNotice();
            return;
        }

        var token = _shutdownCts.Token;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(4_200, token).ConfigureAwait(false);
                if (_isExiting || token.IsCancellationRequested) return;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_isExiting && !token.IsCancellationRequested && power.ManualRestorePending)
                        power.PublishManualRestoreNotice();
                });
            }
            catch (OperationCanceledException)
            {
                // 正常退出取消
            }
        }, token).SafeFireAndForget("Startup.PowerSaverNoticeDelay");
    }

    private static void OpenAgySyncToolUrl()
    {
        try
        {
            Process.Start(new ProcessStartInfo(AgySyncToolRepoUrl) { UseShellExecute = true });
        }
        catch (Exception ex) { Diag.RecordSwallowed("App", ex); /* 浏览器无法唤起时静默忽略 */ }
    }

    private static void OpenConfigFolder()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shima");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { Diag.RecordSwallowed("App", ex); /* 打不开就算了，不值得为此弹错误框 */ }
    }

    /// <summary>当前输出设备下生效的歌词偏移：耳机 / AirPods 与扬声器各用各的值。</summary>
    private int ResolveActiveLyricOffset(AppConfig config) =>
        config.ResolveLyricOffsetMs(_audioDevice?.CurrentOutput.IsAirPodsActive ?? false);

    /// <summary>当前生效的输出设备自动延迟（关闭自适应时返回 0 ms）。</summary>
    private int ResolveActiveOutputLatency(AppConfig config) =>
        config.ResolveOutputLatencyMs(_audioDevice?.CurrentOutput.OutputLatencyMs ?? 0);

    private void ApplyActiveLyricOffset()
    {
        if (_config is { } config && _media is { } media)
        {
            media.SetLyricTiming(
                ResolveActiveLyricOffset(config),
                ResolveActiveOutputLatency(config));
        }
    }

    /// <summary>
    /// 歌词偏移的"提交"：停手 <see cref="LyricOffsetCommitDebounceMs"/> 毫秒后才保存配置并广播变更。
    /// 运行在 UI 线程（SetLyricOffset 由设置页的滑块/输入框在 UI 线程调用）。
    /// </summary>
    private void ScheduleLyricOffsetCommit()
    {
        if (_isExiting)
        {
            _config?.RequestSave();
            return;
        }

        if (_lyricOffsetCommitTimer is null)
        {
            _lyricOffsetCommitTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(LyricOffsetCommitDebounceMs),
            };
            _lyricOffsetCommitTimer.Tick += (_, _) =>
            {
                _lyricOffsetCommitTimer?.Stop();
                if (_isExiting) return;
                _config?.RequestSave();
                _bridge?.NotifyChanged();
            };
        }

        // 重新计时：拖动过程中一直往后推
        _lyricOffsetCommitTimer.Stop();
        _lyricOffsetCommitTimer.Start();
    }

    private void FlushPendingLyricOffsetCommit(bool notifyBridge)
    {
        if (_lyricOffsetCommitTimer is { IsEnabled: true } pendingOffset)
        {
            pendingOffset.Stop();
            _config?.RequestSave();
            if (notifyBridge && !_isExiting)
            {
                _bridge?.NotifyChanged();
            }
        }
    }

    private void OnTaskbarCreated() => _tray?.RestoreTrayIconAfterTaskbarCreated();

    private void AttachSingleInstanceAcceptance(SingleInstanceGuard guard)
    {
        guard.StartListeningForAcceptance(() =>
        {
            if (_isExiting || Dispatcher.HasShutdownStarted) return false;
            CancelBootQuietWait();
            if (_island is null) return true;
            _renderHealth?.OnSingleInstanceActivation();
            // 立即向 UI 线程高优派发唤醒并立刻 ACK，避免次实例阻塞等待完整布局/渲染
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
            {
                if (!_isExiting && !Dispatcher.HasShutdownStarted)
                    _island?.RevealFromActivation();
            });
            return true;
        });
    }

    private void TryReacquireSingleInstanceAfterFailedRelaunch()
    {
        if (Volatile.Read(ref _singleInstance) is not null) return;
        try
        {
            var reacquired = SingleInstanceGuard.AcquireOrSignal();
            if (reacquired.IsPrimaryInstance)
            {
                if (Interlocked.CompareExchange(ref _singleInstance, reacquired, null) is null)
                {
                    AttachSingleInstanceAcceptance(reacquired);
                }
                else
                {
                    reacquired.Dispose();
                }
            }
            else
            {
                reacquired.Dispose();
                Diag.Log("[relaunch] 重启失败回滚期间已有其他实例接管单实例锁");
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[relaunch] 回滚重获单实例锁失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static bool ExecuteRelaunchPlan(
        ref int relaunchInitiated,
        Func<bool> validateTarget,
        Action<bool> setExiting,
        Action flushState,
        Func<bool> releaseSingleInstance,
        Func<bool> startChildProcess,
        Action reacquireSingleInstance,
        Action? onRollback = null,
        Action? onSuccess = null,
        Action<Exception>? onError = null,
        bool alreadyAcquired = false)
    {
        if (!alreadyAcquired && Interlocked.Exchange(ref relaunchInitiated, 1) != 0)
            return false;

        var singleInstanceReleased = false;
        var started = false;
        try
        {
            if (!validateTarget())
            {
                Interlocked.Exchange(ref relaunchInitiated, 0);
                return false;
            }

            setExiting(true);
            flushState();
            singleInstanceReleased = releaseSingleInstance();

            if (!startChildProcess())
                throw new InvalidOperationException("Process.Start returned null.");

            started = true;
            onSuccess?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("App", ex);
            onError?.Invoke(ex);
            if (!started)
            {
                setExiting(false);
                try { onRollback?.Invoke(); } catch (Exception swallowedEx) { Diag.RecordSwallowed("App", swallowedEx); }
                if (singleInstanceReleased)
                {
                    try { reacquireSingleInstance(); } catch (Exception swallowedEx) { Diag.RecordSwallowed("App", swallowedEx); }
                }
                Interlocked.Exchange(ref relaunchInitiated, 0);
            }
            return false;
        }
    }

    private void RestoreMediaAfterRelaunchRollback(AppConfig config)
    {
        void Restore()
        {
            if (_isExiting || _media is not null || !config.MediaEnabled) return;
            var restored = CreateAndBindMedia(config);
            _mediaStarted = true;
            _ = restored.StartAsync();
            SyncAudioPulse();
        }

        if (Dispatcher.CheckAccess())
            Restore();
        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            _ = Dispatcher.BeginInvoke(Restore);
    }

    private void PerformCleanRelaunch(string reason, Exception? cause, bool isAutomaticRecovery)
    {
        if (Interlocked.Exchange(ref _relaunchInitiated, 1) != 0)
            return;

        void ExecuteRelaunch()
        {
            var exePath = Environment.ProcessPath;
            var mediaStopped = false;
            var clipboardStopped = false;
            var pluginsSuspended = false;

            _ = ExecuteRelaunchPlan(
                ref _relaunchInitiated,
                validateTarget: () =>
                {
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    {
                        Diag.Log($"[relaunch] 无法定位可执行文件 ({reason})，放弃重启");
                        if (isAutomaticRecovery)
                            _island?.ResetRenderHealthRecoveryTriggered();
                        return false;
                    }
                    Diag.Log($"[relaunch] 开始干净重启 ({reason}, auto={isAutomaticRecovery})");
                    return true;
                },
                setExiting: value => _isExiting = value,
                flushState: () =>
                {
                    if (Dispatcher.CheckAccess())
                        FlushPendingLyricOffsetCommit(notifyBridge: false);
                    _config?.FlushPending();

                    // 无论手动重启还是自动恢复，都在释放单实例锁之前完成媒体停机刷盘、中转站落盘与插件暂停，
                    // 并打标避免后续 OnExit 在子进程启动后再写盘或重复释放导致竞态。
                    var mediaToStop = Interlocked.Exchange(ref _media, null);
                    if (mediaToStop is not null)
                    {
                        mediaStopped = true;
                        if (Dispatcher.CheckAccess())
                            _mediaStarted = false;
                        mediaToStop.FreshPlaybackStarted -= _mediaFresh;
                        mediaToStop.ActivityChanged -= _mediaActivity;
                        mediaToStop.LyricSourceChanged -= _mediaLyricSource;
                        mediaToStop.CurrentTrackChanged -= _mediaTrackChanged;
                        _scheduler?.Unregister(mediaToStop);
                        mediaToStop.StopForShutdown();
                    }
                    else
                    {
                        MediaSessionProvider.FlushDefaultRecentWritesForShutdown();
                    }
                    _relaunchStoppedMedia = true;

                    if (Dispatcher.CheckAccess() && _clipboard is not null)
                    {
                        _clipboard.Stop();
                        clipboardStopped = true;
                    }

                    // ClearOnExit 规则：
                    // 1) 自动自愈重启（isAutomaticRecovery）绝不清空 shelf.json，且标记 _relaunchClearedExitFiles=true
                    //    防止 OnExit 在 --recovered 子进程拉起后误删文件架；
                    // 2) 手动重启（!isAutomaticRecovery）在 Process.Start 成功前绝不删文件，保证失败回滚 100% 无损；
                    //    启动成功时由新子进程携带 --clear-exit-files 在独占单实例锁后清理，零跨进程竞态。
                    _shelf?.Flush();
                    _relaunchFlushedShelf = true;
                    _relaunchClearedExitFiles = true;

                    if (Dispatcher.CheckAccess() && _plugins is not null)
                    {
                        _plugins.SetDesktopSuspended(true);
                        pluginsSuspended = true;
                        _relaunchSuspendedPlugins = true;
                    }
                },
                releaseSingleInstance: () =>
                {
                    // 先释放单实例互斥锁，确保新实例立即接管而不必等待旧实例退出超时
                    var singleInstance = Interlocked.Exchange(ref _singleInstance, null);
                    singleInstance?.Dispose();
                    return singleInstance is not null;
                },
                startChildProcess: () =>
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath!,
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(exePath!) ?? AppContext.BaseDirectory,
                    };
                    psi.ArgumentList.Add(RenderHealthGuard.RecoveredArg);
                    if (!isAutomaticRecovery && _config?.FilesRetention == FilesRetentionMode.ClearOnExit)
                        psi.ArgumentList.Add(ClearExitFilesOnStartArg);
                    using var child = Process.Start(psi);
                    return child is not null;
                },
                reacquireSingleInstance: TryReacquireSingleInstanceAfterFailedRelaunch,
                onRollback: () =>
                {
                    _relaunchClearedExitFiles = false;
                    _relaunchStoppedMedia = false;
                    _relaunchFlushedShelf = false;
                    _relaunchSuspendedPlugins = false;
                    if (pluginsSuspended && Dispatcher.CheckAccess())
                        _plugins?.SetDesktopSuspended(false);
                    if (clipboardStopped && _clipboard is not null && Dispatcher.CheckAccess()
                        && _config?.IsProviderEnabled(_clipboard.Id) == true)
                        _ = _clipboard.StartAsync();
                    if (mediaStopped && _config is { MediaEnabled: true } cfg)
                        RestoreMediaAfterRelaunchRollback(cfg);
                    if (isAutomaticRecovery)
                        _island?.ResetRenderHealthRecoveryTriggered();
                },
                onSuccess: () =>
                {
                    _config?.FlushForShutdown();

                    // 兜底后台线程：若已死 MIL 卡死 WPF Shutdown()，1500ms 后强制退出避免僵死
                    var exitFailsafe = new Thread(() =>
                    {
                        Thread.Sleep(1500);
                        Environment.Exit(0);
                    })
                    {
                        IsBackground = true,
                        Name = "Shima.RecoveryExitFailsafe",
                    };
                    exitFailsafe.Start();

                    if (Dispatcher.CheckAccess())
                    {
                        if (!Dispatcher.HasShutdownStarted)
                            Shutdown(0);
                    }
                    else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                        {
                            if (!Dispatcher.HasShutdownStarted)
                                Shutdown(0);
                        });
                    }
                },
                onError: ex =>
                {
                    Diag.Log($"[relaunch] 重启失败 ({reason}): {ex}");
                    if (isAutomaticRecovery)
                        Diag.WriteCrash("RenderRecovery", $"RelaunchFailed ({reason}): {ex}");
                },
                alreadyAcquired: true);
        }

        if (Dispatcher.CheckAccess())
        {
            ExecuteRelaunch();
            return;
        }

        var executed = 0;
        void RunOnce()
        {
            if (Interlocked.Exchange(ref executed, 1) == 0)
                ExecuteRelaunch();
        }

        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, RunOnce);
            var uiStuckFallback = new Thread(() =>
            {
                Thread.Sleep(1500);
                RunOnce();
            })
            {
                IsBackground = true,
                Name = "Shima.RecoveryUiFallback",
            };
            uiStuckFallback.Start();
        }
        else
        {
            RunOnce();
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        try
        {
            Diag.Log($"[lifecycle] OnSessionEnding ({e.ReasonSessionEnding})");
            FlushPendingLyricOffsetCommit(notifyBridge: false);
            // Windows 注销/关机宽限期极短：先落盘配置并提前处理 ClearOnExit 文件架，
            // 保留防抖器以防关机被其他应用取消（真正退出时 OnExit 仍会执行 FlushForShutdown）。
            _config?.FlushPending();
            if (!_relaunchClearedExitFiles && _config?.FilesRetention == FilesRetentionMode.ClearOnExit)
            {
                _shelf?.ClearFiles();
                _sessionClearedExitFiles = true;
            }
            else
            {
                _shelf?.Flush();
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[lifecycle] OnSessionEnding 处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 在置 _isExiting = true / 取消 _shutdownCts / 释放之前归还 Shima 接管的旧版电源方案 DC 阈值，
        // 让 PersistPowerSaverState 在 _config.FlushForShutdown() 前正常落盘清除标记。
        _power?.PowerSaver?.RestoreForCleanExit();

        _isExiting = true;
        // 尽早取消 _shutdownCts，确保后台线程阻塞在 Dispatcher.Invoke(..., shutdownToken) 时立即解除，
        // 避免后续 _power.Dispose() / _scheduler.StopAll() 同步退订系统事件时与 UI 线程产生 AB-BA 死锁。
        _shutdownCts.Cancel();

        if (_island is { } island)
        {
            island.TaskbarCreated -= OnTaskbarCreated;
            island.VisualSuspensionChanged -= OnVisualSuspensionChanged;
            island.AudioDemandChanged -= OnAudioDemandChanged;
            island.DesktopSuspensionChanged -= Settings.SettingsWindowHost.SetDesktopSuspended;
            island.DesktopSuspensionChanged -= Settings.WhatsNewWindowHost.SetDesktopSuspended;
        }
        _renderHealth?.Dispose();
        _renderHealth = null;
        _audioIdleSuspendTimer?.Stop();

        // 还没到点的偏移提交：直接落盘（配置里已是最新值），不再广播
        FlushPendingLyricOffsetCommit(notifyBridge: false);

        // 尽早撤除托盘图标并刷盘配置：确保即使 RecoveryExitFailsafe（1500ms）或系统关机提前终止进程，
        // 也不会丢失设置或留下托盘幽灵图标。
        _tray?.Dispose();
        _tray = null;

        _config?.FlushForShutdown();

        // 先停剪贴板监听，再收尾中转站，避免清理期间新剪贴板事件写入 shelf.json
        (_clipboard as IDisposable)?.Dispose();
        _clipboard = null;

        var shelf = Interlocked.Exchange(ref _shelf, null);
        if (shelf is not null && !_relaunchFlushedShelf)
        {
            if (!_relaunchClearedExitFiles
                && (!_sessionClearedExitFiles || shelf.FilesCount > 0)
                && _config?.FilesRetention == FilesRetentionMode.ClearOnExit)
            {
                shelf.ClearFiles();
                _sessionClearedExitFiles = true;
            }
            shelf.Dispose();
        }

        // 媒体与插件若尚未在重启放锁前收尾，在此统一停机刷盘；重启路径已停机时绝不重复写盘
        var media = Interlocked.Exchange(ref _media, null);
        if (media is not null)
        {
            media.FreshPlaybackStarted -= _mediaFresh;
            media.ActivityChanged -= _mediaActivity;
            media.LyricSourceChanged -= _mediaLyricSource;
            media.CurrentTrackChanged -= _mediaTrackChanged;
            media.StopForShutdown();
        }
        else if (!_relaunchStoppedMedia)
        {
            MediaSessionProvider.FlushDefaultRecentWritesForShutdown();
        }

        var plugins = Interlocked.Exchange(ref _plugins, null);
        if (plugins is not null)
        {
            if (!_relaunchSuspendedPlugins)
                plugins.SetDesktopSuspended(true);
            plugins.Dispose();
        }

        // 单实例互斥锁在正常退出路径保留到各 Provider 清理收尾后释放（重启路径已在放锁前刷盘并置 null）。
        if (_updateService is not null)
        {
            _updateService.SnapshotChanged -= OnUpdateSnapshotChanged;
            _updateService.Dispose();
            _updateService = null;
        }

        _earDetection?.Dispose();
        _earDetection = null;

        _privacy?.Dispose();
        _privacy = null;

        _audioDevice?.Dispose();
        _audioDevice = null;

        _airPods?.Dispose();
        _airPods = null;

        _scheduler?.StopAll();
        (_scheduler as IDisposable)?.Dispose();
        _scheduler = null;

        (_weather as IDisposable)?.Dispose();
        _weather = null;

        _sideAlerts?.Dispose();
        _sideAlerts = null;

        if (_agyQuota is not null)
        {
            if (_agyAccountsChanged is not null)
                _agyQuota.AccountsChanged -= _agyAccountsChanged;
            _agyAccountsChanged = null;
            _agyQuota.Dispose();
            _agyQuota = null;
        }

        _usb?.Dispose();
        _usb = null;

        _network?.Dispose();
        _network = null;

        (_clock as IDisposable)?.Dispose();
        _clock = null;

        foreach (var provider in _toggleable.Values)
            (provider as IDisposable)?.Dispose();
        _toggleable.Clear();
        _power = null;

        // 所有会写盘的对象都已收尾：此刻释放单实例锁，剩下的频谱 / 窗口清理不再挡住新实例
        Interlocked.Exchange(ref _singleInstance, null)?.Dispose();

        if (_audio is { } closingAudio)
        {
            _audio = null;
            Task.Run(() =>
            {
                lock (_audioPulseSyncGate) closingAudio.Dispose();
            }).SafeFireAndForget("AudioPulse.Shutdown");
        }

        _island?.Close();
        _island = null;
        _bridge = null;

        CancelBootQuietWait();
        Interlocked.Exchange(ref _bootQuietWakeCts, null)?.Dispose();
        _shutdownCts.Dispose();

        base.OnExit(e);
    }
}
