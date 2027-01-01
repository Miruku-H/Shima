using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Rendering;

namespace Shima;

/// <summary>
/// 首次启动三幕欢迎动画（<see cref="ShimaWelcomeView"/>）与仅开机自启时触发的时段轻问候。
/// </summary>
public partial class IslandWindow
{
    private const double BootGreetingDurationSeconds = 3.6;

    private readonly SpringValue _welcomeOpacity = new(0, 260, 32.25);
    private readonly SpringValue _bootGreetingOpacity = new(0, 260, 32.25);

    private bool _welcomeActive;
    private Action? _welcomeOnDone;

    private bool _bootGreetingActive;
    private string? _newYearFollowUpVersion;

    internal void QueueNewYearGreeting(string version) => _newYearFollowUpVersion = version;
    private double _bootGreetingWidth = 200.0;
    private DispatcherTimer? _bootGreetingTimer;

    private DispatcherTimer? _firstRunSetupTimer;
    private Action? _pendingFirstRunSetupAction;

    internal bool IsWelcomeActiveForTest => _welcomeActive;
    internal bool IsBootGreetingActiveForTest => _bootGreetingActive;
    internal string BootGreetingTextForTest => BootInk.Greeting;
    internal bool IsFirstRunSetupScheduledForTest => _pendingFirstRunSetupAction is not null;

    /// <summary>
    /// 按本地小时段构建开机自启专属轻问候文案。
    /// 05..11 早晨，12..17 下午，18..21 傍晚，22..04 深夜。
    /// </summary>
    internal static string BuildBootGreeting(DateTime localNow)
    {
        return localNow.Hour switch
        {
            >= 5 and <= 11 => Loc.Island.BootGreetingMorning,
            >= 12 and <= 17 => Loc.Island.BootGreetingAfternoon,
            >= 18 and <= 21 => Loc.Island.BootGreetingEvening,
            _ => Loc.Island.BootGreetingNight,
        };
    }

    /// <summary>
    /// 播放首次启动欢迎动画：岛体从顶部细条平滑舒展为 284 × 64 胶囊，
    /// 依次呈现手写草书「hello」→「你好」→「Shima」与版权信息，
    /// 结束后平滑回弹至常规时钟胶囊并彻底摘除渲染循环（0% 空闲 CPU）。
    /// </summary>
    public void PlayFirstLaunchWelcome(Action? onDone = null)
    {
        if (_isClosed) return;

        DismissBootGreeting(applyState: false);
        ClearCompetingOverlaysFor(OverlayTarget.StandardActivity);
        if (_toolbarOpen) SetToolbarOpen(false);
        if (_snapshotActive) EndContentTransition();

        _expanded = false;
        _collapseTimer.Stop();
        _dotLeaveTimer.Stop();

        _welcomeActive = true;
        _welcomeOnDone = onDone;

        WelcomeView.IsLightSurface = _lightSurface.Current > 0.5;
        WelcomeView.Visibility = Visibility.Visible;
        WelcomeView.Opacity = 1.0;

        if (MotionPreferences.IsReducedMotion)
        {
            // 减少动画模式：跳过顶部细条到胶囊的弹性舒展，直接以终态尺寸与全不透明呈现
            _width.SnapTo(ShimaWelcomeView.TargetPillWidth);
            _height.SnapTo(ShimaWelcomeView.TargetPillHeight);
            _radius.SnapTo(ShimaWelcomeView.TargetPillHeight / 2.0);
            _compactOpacity.SnapTo(0);
            _expandedOpacity.SnapTo(0);
            _bootGreetingOpacity.SnapTo(0);
            _welcomeOpacity.SnapTo(1);

            ApplyState(animate: false);
            ApplyVisuals();
        }
        else
        {
            // 起点收束为顶部细条（Compact Dot），随后在 Bloom 期（0.00–0.65s）流畅展开至 284 × 64
            _width.SnapTo(DotWidth);
            _height.SnapTo(DotHeight);
            _radius.SnapTo(DotRadius);
            _compactOpacity.SnapTo(0);
            _expandedOpacity.SnapTo(0);
            _bootGreetingOpacity.SnapTo(0);
            _welcomeOpacity.SnapTo(1);

            ApplyVisuals();
            ApplyState(animate: true);
        }

        WelcomeView.Start(OnFirstLaunchWelcomeCompleted);
    }

    private void OnFirstLaunchWelcomeCompleted()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!_isClosed)
                _ = Dispatcher.BeginInvoke(OnFirstLaunchWelcomeCompleted);
            return;
        }

        var callback = _welcomeOnDone;
        _welcomeOnDone = null;

        if (!_welcomeActive)
        {
            callback?.Invoke();
            return;
        }

        _welcomeActive = false;
        WelcomeView.Stop();
        WelcomeView.Visibility = Visibility.Collapsed;

        if (!_isClosed)
            ApplyMotionAwareState();

        callback?.Invoke();
        NotifyStartupBannerSettled();
        TryDispatchPendingFirstRunSetup();
    }

    private void ApplyMotionAwareState()
    {
        if (MotionPreferences.IsReducedMotion)
        {
            ApplyState(animate: false);
            ApplyVisuals();
        }
        else
        {
            ApplyState(animate: true);
        }
    }

    private void StopFirstLaunchWelcome()
    {
        _welcomeActive = false;
        _welcomeOnDone = null;
        WelcomeView.Stop();
        WelcomeView.Visibility = Visibility.Collapsed;
        _welcomeOpacity.SnapTo(0);
    }

    /// <summary>
    /// 仅在开机自启（--autostart）且已完成首次欢迎时展示 ~3.6 秒时段问候胶囊，随后平滑淡回常规时钟。
    /// </summary>
    public void PlayBootGreeting(DateTime localNow)
    {
        if (_isClosed || _welcomeActive) return;

        ClearCompetingOverlaysFor(OverlayTarget.StandardActivity);
        if (_snapshotActive) EndContentTransition();

        _expanded = false;
        _collapseTimer.Stop();
        _dotLeaveTimer.Stop();

        _bootGreetingActive = true;
        PrepareBootGreeting(localNow);
        BootInk.Play();
        BootGreetingContent.Visibility = Visibility.Visible;

        _bootGreetingTimer ??= CreateBootGreetingTimer();
        _bootGreetingTimer.Stop();
        _bootGreetingTimer.Start();

        ApplyMotionAwareState();
    }

    private DispatcherTimer CreateBootGreetingTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(BootGreetingDurationSeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_isClosed)
                DismissBootGreeting(applyState: true);
        };
        return timer;
    }

    private void DismissBootGreeting(bool applyState)
    {
        _bootGreetingTimer?.Stop();
        if (!_bootGreetingActive) return;

        BootInk.Stop();
        _bootGreetingActive = false;
        var version = _newYearFollowUpVersion;
        _newYearFollowUpVersion = null;
        if (applyState && !_isClosed && version is not null)
        {
            // Keep startup protected until the regular version welcome completes.
            PlayVersionWelcomeAnimation(version);
            return;
        }
        if (applyState && !_isClosed)
            ApplyMotionAwareState();
    }

    private void MaybeCollapseBootGreetingContent()
    {
        if (_bootGreetingActive) return;
        if (!_bootGreetingOpacity.IsAtRest || _bootGreetingOpacity.Current > 0.004) return;

        if (BootGreetingContent.Visibility == Visibility.Visible)
            BootGreetingContent.Visibility = Visibility.Collapsed;
    }

    private void PrepareBootGreeting(DateTime localNow)
    {
        BootInk.Prepare(_newYearFollowUpVersion is null ? BuildBootGreeting(localNow)
            : Loc.IsZh ? "你好2027" : "Hello 2027");
        _bootGreetingWidth = BootInk.Width;
        ApplyBootGreetingTheme();
    }

    private void ApplyBootGreetingTheme() => BootInk.SetInk(ThemeCompactPrimaryBrush);

    private void DisposeWelcomeAndBootGreetingTimers()
    {
        _bootGreetingTimer?.Stop();
        CancelPendingFirstRunSetup();
        BootInk.Stop();
        _bootGreetingActive = false;
        _newYearFollowUpVersion = null;
        StopFirstLaunchWelcome();
    }

    /// <summary>
    /// 在首次启动欢迎动画与三阶段启动保护彻底落定、交互解锁后平滑调度首次设置卡（绝不阻塞 Phase 0–1，
    /// 未显式调用时不触发，确保单元测试与无头探针零弹窗）。
    /// </summary>
    internal void ScheduleFirstRunSetupAfterWelcome(Action openFirstRunSetup, int settleDelayMs = 450)
    {
        ArgumentNullException.ThrowIfNull(openFirstRunSetup);
        if (_isClosed) return;

        CancelPendingFirstRunSetup();
        _pendingFirstRunSetupAction = openFirstRunSetup;

        // 若欢迎动画或启动入场仍在运行，静候其落定后再由回调接力触发
        if (_startupEntranceActive || _startupInteractionLocked || _welcomeActive)
            return;

        ArmFirstRunSetupTimer(settleDelayMs);
    }

    private void TryDispatchPendingFirstRunSetup()
    {
        if (_pendingFirstRunSetupAction is null || _isClosed) return;
        if (_startupEntranceActive || _startupInteractionLocked || _welcomeActive) return;
        ArmFirstRunSetupTimer(settleDelayMs: 450);
    }

    private void ArmFirstRunSetupTimer(int settleDelayMs)
    {
        var delayMs = MotionPreferences.IsReducedMotion ? 0 : Math.Max(0, settleDelayMs);
        if (delayMs == 0)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, FirePendingFirstRunSetup);
            return;
        }

        _firstRunSetupTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _firstRunSetupTimer.Stop();
        _firstRunSetupTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _firstRunSetupTimer.Tick -= OnFirstRunSetupTimerTick;
        _firstRunSetupTimer.Tick += OnFirstRunSetupTimerTick;
        _firstRunSetupTimer.Start();
    }

    private void OnFirstRunSetupTimerTick(object? sender, EventArgs e)
    {
        _firstRunSetupTimer?.Stop();
        FirePendingFirstRunSetup();
    }

    private void FirePendingFirstRunSetup()
    {
        var action = _pendingFirstRunSetupAction;
        _pendingFirstRunSetupAction = null;
        if (action is null || _isClosed || _startupEntranceActive || _startupInteractionLocked || _welcomeActive)
            return;
        if (_powerState.DesktopPaused)
            return;

        action();
    }

    private void CancelPendingFirstRunSetup()
    {
        _pendingFirstRunSetupAction = null;
        if (_firstRunSetupTimer is not null)
        {
            _firstRunSetupTimer.Stop();
            _firstRunSetupTimer.Tick -= OnFirstRunSetupTimerTick;
        }
    }

    internal void DismissBootGreetingForTest() => DismissBootGreeting(applyState: true);

    /// <summary>STA 截图与自检辅助：瞬切到欢迎动画的指定时刻与深/浅岛面。</summary>
    internal void SnapWelcomeForTest(double elapsedSeconds, bool lightSurface)
    {
        if (_isClosed) return;

        DismissBootGreeting(applyState: false);
        ClearCompetingOverlaysFor(OverlayTarget.StandardActivity);
        if (_toolbarOpen) SetToolbarOpenInstantForTest(false);
        if (_snapshotActive) EndContentTransition();

        SetLightSurfaceForTest(lightSurface, immediate: true);

        _expanded = false;
        _welcomeActive = true;
        WelcomeView.Stop();
        WelcomeView.IsLightSurface = lightSurface;
        WelcomeView.Visibility = Visibility.Visible;
        WelcomeView.Opacity = 1.0;

        ApplyState(animate: false);
        WelcomeView.StepToTimeForTest(elapsedSeconds);
        ApplyVisuals();
    }

    /// <summary>STA 截图与自检辅助：瞬切到开机时段问候胶囊（停用自动退场计时器以防截图竞态）。</summary>
    internal void SnapBootGreetingForTest(DateTime localNow, bool lightSurface)
    {
        if (_isClosed) return;

        StopFirstLaunchWelcome();
        SetLightSurfaceForTest(lightSurface, immediate: true);
        PlayBootGreeting(localNow);
        BootInk.Stop();
        _bootGreetingTimer?.Stop();
        ApplyState(animate: false);
        ApplyVisuals();
    }
}
