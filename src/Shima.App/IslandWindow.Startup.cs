using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Rendering;

namespace Shima;

/// <summary>
/// 启动入场保护与丝滑展翅编排（Phase 0 静默预热与帧节奏门禁 → Phase 1 零争抢入场展开 → Phase 2 后置挂载与交互解锁）。
/// 默认关闭，仅由 <see cref="App"/> 启动路径显式开启，避免影响单元测试与离屏自检的同步直达语义。
/// </summary>
public partial class IslandWindow
{
    private bool _startupEntranceActive;
    private bool _startupRevealPending;
    private bool _startupInteractionLocked;
    private bool _startupContentRenderedSeen;
    private bool _startupDeferredHooksRestored;
    private bool _startupWaitingForBannerDone;
    private StartupTimingBudget _startupBudget = StartupTimingBudget.Manual;

    private TaskCompletionSource<bool>? _startupContentRenderedTcs;
    private TaskCompletionSource<bool>? _startupWarmupTcs;
    private TaskCompletionSource<bool>? _startupEntranceSettleTcs;
    private TaskCompletionSource<bool>? _morphSettleTcs;

    private SmoothCadenceGate? _startupWarmupGate;
    private Stopwatch? _startupWarmupSw;
    private double _startupWarmupLastSec;
    private bool _startupWarmupHooked;
    private bool _startupWarmupCommitInvalidated;
    private DispatcherTimer? _startupWarmupTimeoutTimer;
    private DispatcherTimer? _startupEntranceSettleTimer;
    private DispatcherTimer? _morphSettleTimer;

    internal bool IsStartupEntranceActive => _startupEntranceActive;
    internal bool IsStartupRevealPendingForTest => _startupRevealPending;
    internal bool IsStartupInteractionLocked => _startupInteractionLocked;
    internal bool IsStartupWarmupHookedForTest => _startupWarmupHooked;

    /// <summary>
    /// 在 <see cref="Window.Show"/> 之前开启启动入场保护：
    /// 1) 隐藏视觉层（<c>IslandScaleRoot.Opacity = 0</c>）直至完成首帧管线 JIT、单次背景亮暗对齐与连续流畅帧门禁；
    /// 2) 暂缓背景定时采样、前台窗口钩子、置顶看门狗与自定义图标热监听，彻底隔离入场动画与后台杂务；
    /// 3) 锁定前几秒交互（点击/悬停/右键/热键），宁愿启动前几秒不可点，也要确保展翅动画全程丝滑无卡顿。
    /// </summary>
    internal void BeginStartupEntranceProtection(StartupTimingBudget budget, bool waitForBannerCompletion)
    {
        if (_isClosed) return;

        _startupBudget = budget;
        _startupWaitingForBannerDone = waitForBannerCompletion;
        _startupEntranceActive = true;
        _startupRevealPending = true;
        _startupDeferredHooksRestored = false;
        _startupContentRenderedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_startupContentRenderedSeen)
            _startupContentRenderedTcs.TrySetResult(true);

        IslandScaleRoot.Opacity = 0.0;
        SetStartupInteractionLocked(true);
    }

    internal void NotifyStartupContentRendered()
    {
        _startupContentRenderedSeen = true;
        _startupContentRenderedTcs?.TrySetResult(true);
    }

    /// <summary>锁定或解锁启动前几秒的岛体交互（点击、悬停、右键与全局热键）。</summary>
    internal void SetStartupInteractionLocked(bool locked)
    {
        if (_isClosed) return;
        if (_startupInteractionLocked == locked && (locked ? !IslandBody.IsHitTestVisible : IslandBody.IsHitTestVisible))
            return;

        _startupInteractionLocked = locked;
        SyncEdgeHide();
        if (locked)
        {
            _zoneHover = false;
            _bodyHover = false;
            _islandBodyPressed = false;
            ClearPressedTransportButton();
            CancelPendingIslandRightClick();
            IslandBody.IsHitTestVisible = false;
            IslandBody.Cursor = Cursors.Arrow;
            SetSenseHitTargetActive(HoverZone, false);
            return;
        }

        IslandBody.IsHitTestVisible = true;
        IslandBody.Cursor = Cursors.Hand;
        var state = ComputeState();
        var dotHoverEnabled = _dotMode && !_dotClickOnly;
        SetSenseHitTargetActive(HoverZone,
            (dotHoverEnabled && state == IslandVisualState.Dot)
            || (dotHoverEnabled && state == IslandVisualState.Pill && (_hovering || _dotHoverEngaged)));
    }

    /// <summary>
    /// 执行 Phase 0（不可见首帧预热 + 单次背景色对齐 + 流畅帧节奏门禁）与 Phase 1（可见丝滑入场展开直至落定）。
    /// 保证在任何异常、取消、锁屏或减少动画模式下均可安全退出并恢复可见性。
    /// </summary>
    internal async Task RunStartupWarmupAndEntranceAsync(
        Action revealEntrance,
        bool prewarmWelcomeCalligraphy,
        bool prewarmUpdateCalligraphy,
        bool prewarmBootGreeting,
        int bannerSafetyTimeoutMs,
        CancellationToken ct)
    {
        if (_isClosed || ct.IsCancellationRequested)
        {
            RestoreVisibleAfterStartupAborted();
            return;
        }

        // 1) 等待 WPF 完成首帧 ContentRendered（锁屏/无头环境兜底 220ms 自动放行，绝不阻塞）
        await WaitForContentRenderedOrTimeoutAsync(StartupTimingBudget.ContentRenderedFallbackMs, ct);
        if (_isClosed || ct.IsCancellationRequested)
        {
            RestoreVisibleAfterStartupAborted();
            return;
        }

        // 2) 不可见态完成动画热路径全链路 JIT 预热、目标内容 DirectWrite 字体缓存与单次桌面亮暗对齐
        //    （同时保留真实胶囊轮廓与文本于不可见态供随后 MIL/D3D 提交预热，彻底消灭首帧着色器/字形卡顿）
        await TrySampleInitialStartupBackdropAndSnapAsync(ct);
        if (_isClosed || ct.IsCancellationRequested)
        {
            RestoreVisibleAfterStartupAborted();
            return;
        }
        WarmupStartupRenderPipeline(prewarmWelcomeCalligraphy, prewarmUpdateCalligraphy, prewarmBootGreeting);

        // 3) 不可见态等待连续流畅帧（吸收冷启 JIT/GC/D3D 首提交与开机风暴抖动，并预填充 _dtWindow vsync 估计）
        var shouldRunCadenceGate = !MotionPreferences.IsReducedMotion
            && !_powerState.DesktopPaused
            && !_renderingSuspended
            && IsVisible
            && _startupBudget.WarmupMaxMs > 0;
        if (shouldRunCadenceGate)
        {
            await WaitForSmoothCadenceGateAsync(ct);
            if (_isClosed || ct.IsCancellationRequested)
            {
                RestoreVisibleAfterStartupAborted();
                return;
            }
        }

        // 4) 揭幕并启动真正的可见入场动画（此时 JIT / MIL / DirectWrite / 主题色全部就绪，且后台零服务争抢）
        var settleTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _startupEntranceSettleTcs = settleTcs;

        if (prewarmBootGreeting && !_bootGreetingActive && BootGreetingContent.Visibility == Visibility.Visible)
            BootGreetingContent.Visibility = Visibility.Collapsed;

        if (!MotionPreferences.IsReducedMotion)
        {
            _width.SnapTo(DotWidth);
            _height.SnapTo(DotHeight);
            _radius.SnapTo(DotRadius);
            _compactOpacity.SnapTo(0);
            _expandedOpacity.SnapTo(0);
            _bootGreetingOpacity.SnapTo(0);
            ApplyVisuals();
        }

        _startupRevealPending = false;
        IslandScaleRoot.Opacity = 1.0;
        _firstRenderFrameAfterHook = true;
        revealEntrance();

        // 若 revealEntrance 是常规时钟冷启（未启用欢迎/版本/开机问候），且未开启减少动画和灵动点模式，则在此启动流体展开
        if (!_welcomeActive && !_updateBannerActive && !_bootGreetingActive)
        {
            if (MotionPreferences.IsReducedMotion || _dotMode)
            {
                ApplyState(animate: false);
                ApplyVisuals();
                settleTcs.TrySetResult(true);
            }
            else
            {
                ApplyState(animate: true);
            }
        }
        else if (MotionPreferences.IsReducedMotion && !_startupWaitingForBannerDone)
        {
            settleTcs.TrySetResult(true);
        }

        if (_powerState.DesktopPaused || !IsVisible)
            settleTcs.TrySetResult(true);

        // 5) 等待入场展开弹簧彻底落定（或欢迎手写动画完播），超时保底确保 Phase 2 必启动
        var timeoutMs = _startupWaitingForBannerDone
            ? Math.Max(1_000, bannerSafetyTimeoutMs)
            : Math.Max(200, _startupBudget.EntranceSettleTimeoutMs);
        await WaitForEntranceSettleAsync(settleTcs, timeoutMs, ct);
    }

    /// <summary>Phase 1 落定后恢复背景亮度采样、前台窗口全屏避让钩子、置顶看门狗与自定义图标热监听。</summary>
    internal void CompleteStartupEntranceProtection()
    {
        _startupEntranceActive = false;
        _startupRevealPending = false;
        _startupWaitingForBannerDone = false;
        StopStartupWarmupHook();
        StopStartupEntranceSettleTimer();
        _startupEntranceSettleTcs?.TrySetResult(true);
        _startupEntranceSettleTcs = null;

        if (_isClosed) return;
        if (IslandScaleRoot.Opacity < 0.999)
            IslandScaleRoot.Opacity = 1.0;

        if (_startupDeferredHooksRestored) return;
        _startupDeferredHooksRestored = true;

        if (!_powerState.DesktopPaused && !_manuallyHidden)
            _guardTimer.Start();
        InstallForegroundWinEventHook();
        SyncBackdropSamplingTimer();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_isClosed) InitAirPodsIconHotReload();
        });
    }

    /// <summary>
    /// Phase 2 收尾解锁交互后由启动主控显式调用：仅在全部启动保护彻底解除且非测试/暂停环境时
    /// 接力调度首次设置卡，确保绝不干扰 Phase 0–1 丝滑展翅入场。
    /// </summary>
    internal void NotifyStartupUnlockedForFirstRunSetup(Action openFirstRunSetup, int settleDelayMs = 450)
    {
        if (_isClosed || _startupEntranceActive || _startupInteractionLocked)
            return;
        ScheduleFirstRunSetupAfterWelcome(openFirstRunSetup, settleDelayMs);
    }

    /// <summary>
    /// Phase 2 错峰挂载保护：若岛体此刻正处于形变动画中（例如媒体刚接入从时钟展宽至歌曲胶囊），
    /// 短暂让位至弹簧落定（上限 <paramref name="maxWaitMs"/>），避免重型同步初始化打断过渡动画。
    /// </summary>
    internal async Task WaitForCurrentMorphSettledAsync(int maxWaitMs, CancellationToken ct)
    {
        if (_isClosed || ct.IsCancellationRequested || maxWaitMs <= 0
            || MotionPreferences.IsReducedMotion || _powerState.DesktopPaused || !HasMovingSprings())
        {
            return;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _morphSettleTcs = tcs;

        _morphSettleTimer?.Stop();
        _morphSettleTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _morphSettleTimer.Interval = TimeSpan.FromMilliseconds(maxWaitMs);
        void OnTimeout(object? s, EventArgs e)
        {
            _morphSettleTimer?.Stop();
            tcs.TrySetResult(true);
        }

        _morphSettleTimer.Tick += OnTimeout;
        _morphSettleTimer.Start();

        using var reg = ct.Register(() => tcs.TrySetResult(false));
        try
        {
            if (!HasMovingSprings()) tcs.TrySetResult(true);
            await tcs.Task;
        }
        finally
        {
            if (_morphSettleTimer is not null)
            {
                _morphSettleTimer.Stop();
                _morphSettleTimer.Tick -= OnTimeout;
            }
            if (ReferenceEquals(_morphSettleTcs, tcs))
                _morphSettleTcs = null;
        }
    }

    private async Task WaitForContentRenderedOrTimeoutAsync(int fallbackMs, CancellationToken ct)
    {
        if (_startupContentRenderedSeen) return;
        var tcs = _startupContentRenderedTcs ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetResult(false));
        var delayTask = Task.Delay(Math.Max(50, fallbackMs), ct);
        try
        {
            await Task.WhenAny(tcs.Task, delayTask);
        }
        catch (OperationCanceledException)
        {
            // 退出取消
        }
    }

    private void WarmupStartupRenderPipeline(
        bool prewarmWelcomeCalligraphy,
        bool prewarmUpdateCalligraphy,
        bool prewarmBootGreeting)
    {
        if (_isClosed) return;

        // 1) 仅在真正要播欢迎/更新手写动画时，在后台线程预编译冻结贝塞尔路径（常规启动零分配、不触碰惰性静参）
        if (prewarmWelcomeCalligraphy)
            ShimaWelcomeView.PrewarmAssetsAsync();
        if (prewarmUpdateCalligraphy)
            ShimaUpdateView.PrewarmAssetsAsync(Loc.Current);

        // 2) Auto 主题的初始背景采样已在进入 WarmupStartupRenderPipeline 前离 UI 线程完成（带 120ms 超时兜底）

        // 3) 开机自启路径提前准备手写路径，揭幕时才开始计时
        var previewWidth = Math.Clamp(_pillWidth, PillMinWidth, 260.0);
        if (prewarmBootGreeting)
        {
            PrepareBootGreeting(DateTime.Now);
            previewWidth = _bootGreetingWidth;
            BootGreetingContent.Visibility = Visibility.Visible;
        }

        // 4) 不可见态（IslandScaleRoot.Opacity == 0）执行真实 StepFrame + 形变热路径预热：
        //    同时 JIT 编译 StepFrame / 全部子动画 Step* / SpringValue.Update / Squircle.Build / ApplyVisuals /
        //    UpdateIslandGeometryIfChanged / ResolveTargetFps / ComputeRenderDivisor，并让 BodyShape 与时钟/问候
        //    文字在不可见态提交一次真实 MIL/D3D 渲染管线（随后在揭幕前瞬切回顶部细条）。
        _ = ResolveTargetFps(true, false, false, false, false, false, false, false);
        _ = ComputeRenderDivisor(1.0 / 120.0, MorphTargetFps);

        _width.SnapTo(DotWidth);
        _height.SnapTo(DotHeight);
        _radius.SnapTo(DotRadius);
        _width.Configure(300, 19);
        _height.Configure(250, 19);
        _radius.Configure(270, 20);
        _width.SetTarget(previewWidth);
        _height.SetTarget(PillHeight);
        _radius.SetTarget(PillRadius);
        if (prewarmBootGreeting)
        {
            _compactOpacity.SnapTo(0);
            _bootGreetingOpacity.SnapTo(0.85);
            _bootGreetingOpacity.SetTarget(1.0);
        }
        else
        {
            _bootGreetingOpacity.SnapTo(0);
            _compactOpacity.SnapTo(0.85);
            _compactOpacity.SetTarget(1.0);
        }

        for (var i = 0; i < 3; i++)
            StepFrame(1.0 / 120.0, morphing: true, slowTail: false);

        // 将不可见几何停在目标胶囊尺寸上，确保随后 SmoothCadenceGate 的首帧提交完成真实 Squircle 与文字字形上传
        _width.SnapTo(previewWidth);
        _height.SnapTo(PillHeight);
        _radius.SnapTo(PillRadius);
        _compactOpacity.SnapTo(prewarmBootGreeting ? 0.0 : 1.0);
        _bootGreetingOpacity.SnapTo(prewarmBootGreeting ? 1.0 : 0.0);
        ApplyVisuals(1.0 / 120.0);

        try { IslandScaleRoot.UpdateLayout(); } catch { }
    }

    private async Task TrySampleInitialStartupBackdropAndSnapAsync(CancellationToken ct)
    {
        if (_isClosed || ct.IsCancellationRequested || _powerState.DesktopPaused || _renderingSuspended || !IsVisible)
            return;
        if (_surfaceThemeMode != SurfaceThemeMode.Auto || !_adaptiveLightSurfaceEnabled || _lightSurfaceTestOverride)
            return;
        if (_hwnd == IntPtr.Zero && _backdropSampler.ReadForTest is null && AsyncBackdropSampleOverrideForTest is null)
            return;

        var generation = _backdropGeneration;
        var asyncOverride = AsyncBackdropSampleOverrideForTest;
        var syncTestPath = _backdropSampler.ReadForTest is not null && asyncOverride is null;

        int leftPx;
        int topPx;
        int widthPx;
        int heightPx;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var sampleRect = ComputeBackdropSampleRectWindowDip();
            var topLeftPx = (syncTestPath || asyncOverride is not null) ? sampleRect.TopLeft : PointToScreen(sampleRect.TopLeft);
            leftPx = (int)Math.Round(topLeftPx.X);
            topPx = (int)Math.Round(topLeftPx.Y);
            widthPx = Math.Max(1, (int)Math.Round(sampleRect.Width * dpi.DpiScaleX));
            heightPx = Math.Max(1, (int)Math.Round(sampleRect.Height * dpi.DpiScaleY));
        }
        catch
        {
            return;
        }

        bool ok;
        double luma;
        if (syncTestPath)
        {
            try
            {
                ok = _backdropSampler.TrySampleDarkBackdrop(leftPx, topPx, widthPx, heightPx, out luma);
            }
            catch
            {
                return;
            }
        }
        else
        {
            // 真实启动路径在后台线程采样桌面像素并设 120ms 上限，绝不因 DWM/驱动抖动卡死启动 UI 线程
            var sampleTask = Task.Run(() =>
            {
                try
                {
                    if (asyncOverride is not null)
                        return asyncOverride(leftPx, topPx, widthPx, heightPx);
                    return _backdropSampler.TrySampleDarkBackdrop(leftPx, topPx, widthPx, heightPx, out var sampleLuma)
                        ? (true, sampleLuma)
                        : (false, 0.0);
                }
                catch
                {
                    return (false, 0.0);
                }
            });

            var delayTask = Task.Delay(120, ct);
            try
            {
                var finished = await Task.WhenAny(sampleTask, delayTask);
                if (!ReferenceEquals(finished, sampleTask))
                    return;
                (ok, luma) = await sampleTask;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (!ok || _isClosed || ct.IsCancellationRequested || generation != _backdropGeneration
            || _surfaceThemeMode != SurfaceThemeMode.Auto || !_adaptiveLightSurfaceEnabled || _lightSurfaceTestOverride)
        {
            return;
        }

        var isLight = _backdropSampler.Hysteresis.Update(luma);
        _lastBackdropLuminance = luma;
        _backdropStableTicks = 1;
        _backdropFailureStreak = 0;
        var target = isLight ? 1.0 : 0.0;
        _lightSurface.SnapTo(target);
        ApplySurfaceTheme(target, force: true);
    }

    private async Task WaitForSmoothCadenceGateAsync(CancellationToken ct)
    {
        StopStartupWarmupHook();

        var gate = new SmoothCadenceGate(
            _startupBudget.RequiredSmoothFrames,
            _startupBudget.SmoothFrameThresholdSeconds,
            _startupBudget.WarmupMaxMs);
        if (gate.IsOpen) return;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _startupWarmupGate = gate;
        _startupWarmupTcs = tcs;
        _startupWarmupSw = Stopwatch.StartNew();
        _startupWarmupLastSec = 0.0;
        _startupWarmupCommitInvalidated = false;

        _startupWarmupTimeoutTimer ??= new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _startupWarmupTimeoutTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(50, _startupBudget.WarmupMaxMs));
        void OnTimeout(object? s, EventArgs e)
        {
            _startupWarmupTimeoutTimer?.Stop();
            _startupWarmupGate?.ForceOpen(timedOut: true);
            tcs.TrySetResult(true);
        }

        _startupWarmupTimeoutTimer.Tick += OnTimeout;
        _startupWarmupTimeoutTimer.Start();

        _startupWarmupHooked = true;
        CompositionTarget.Rendering += OnStartupWarmupRendering;
        BodyShape.InvalidateVisual();

        using var reg = ct.Register(() => tcs.TrySetResult(false));
        try
        {
            await tcs.Task;
        }
        finally
        {
            StopStartupWarmupHook();
            if (_startupWarmupTimeoutTimer is not null)
            {
                _startupWarmupTimeoutTimer.Stop();
                _startupWarmupTimeoutTimer.Tick -= OnTimeout;
            }
            if (ReferenceEquals(_startupWarmupTcs, tcs))
                _startupWarmupTcs = null;

            Diag.Log($"[startup] 预热帧门禁放行: smooth={gate.ConsecutiveSmoothFrames}/{gate.RequiredSmoothFrames}, valid={gate.TotalValidFrames}, hitches={gate.HitchCount}, timeout={gate.TimedOut}, elapsed={_startupWarmupSw?.ElapsedMilliseconds ?? 0}ms");
            _startupWarmupGate = null;
            _startupWarmupSw = null;
        }
    }

    private void OnStartupWarmupRendering(object? sender, EventArgs e)
    {
        if (!_startupWarmupHooked || _isClosed)
        {
            StopStartupWarmupHook();
            _startupWarmupTcs?.TrySetResult(false);
            return;
        }

        if (_powerState.DesktopPaused || _renderingSuspended || !IsVisible)
        {
            _startupWarmupGate?.ForceOpen(timedOut: false);
            StopStartupWarmupHook();
            _startupWarmupTcs?.TrySetResult(true);
            return;
        }

        var sw = _startupWarmupSw;
        var gate = _startupWarmupGate;
        if (sw is null || gate is null)
        {
            StopStartupWarmupHook();
            _startupWarmupTcs?.TrySetResult(true);
            return;
        }

        var nowSec = sw.Elapsed.TotalSeconds;
        var dt = _startupWarmupLastSec <= 0.0 ? 0.0 : nowSec - _startupWarmupLastSec;
        _startupWarmupLastSec = nowSec;

        // 首帧驱动 MIL 渲染线程与 DWM 分层表面真正提交一次
        if (!_startupWarmupCommitInvalidated)
        {
            _startupWarmupCommitInvalidated = true;
            BodyShape.InvalidateVisual();
        }

        // 顺手把干净帧间隔喂入 _dtWindow，使正式展开第 1 帧就拥有准确的显示器 vsync 周期估计
        if (dt > 0.001 && dt < 0.05)
        {
            _dtWindow[_dtIndex] = dt;
            _dtIndex = (_dtIndex + 1) % _dtWindow.Length;
            if (_dtFill < _dtWindow.Length) _dtFill++;
        }

        if (gate.RecordFrame(dt, nowSec * 1000.0))
        {
            StopStartupWarmupHook();
            _startupWarmupTcs?.TrySetResult(true);
        }
    }

    private void StopStartupWarmupHook()
    {
        if (!_startupWarmupHooked) return;
        _startupWarmupHooked = false;
        CompositionTarget.Rendering -= OnStartupWarmupRendering;
    }

    private async Task WaitForEntranceSettleAsync(TaskCompletionSource<bool> settleTcs, int timeoutMs, CancellationToken ct)
    {
        if (settleTcs.Task.IsCompleted) return;

        StopStartupEntranceSettleTimer();
        _startupEntranceSettleTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _startupEntranceSettleTimer.Interval = TimeSpan.FromMilliseconds(timeoutMs);
        void OnTimeout(object? s, EventArgs e)
        {
            _startupEntranceSettleTimer?.Stop();
            settleTcs.TrySetResult(true);
        }

        _startupEntranceSettleTimer.Tick += OnTimeout;
        _startupEntranceSettleTimer.Start();

        using var reg = ct.Register(() => settleTcs.TrySetResult(false));
        try
        {
            CheckStartupEntranceAndMorphSettled();
            await settleTcs.Task;
        }
        finally
        {
            if (_startupEntranceSettleTimer is not null)
            {
                _startupEntranceSettleTimer.Stop();
                _startupEntranceSettleTimer.Tick -= OnTimeout;
            }
            if (ReferenceEquals(_startupEntranceSettleTcs, settleTcs))
                _startupEntranceSettleTcs = null;
        }
    }

    private void StopStartupEntranceSettleTimer() => _startupEntranceSettleTimer?.Stop();

    private void CheckStartupEntranceAndMorphSettled()
    {
        if (_startupEntranceSettleTcs is { Task.IsCompleted: false } entranceTcs && !_startupWaitingForBannerDone)
        {
            var settled = _width.IsAtRest
                && _height.IsAtRest
                && _radius.IsAtRest
                && _compactOpacity.IsAtRest
                && _bootGreetingOpacity.IsAtRest;
            if (settled)
                entranceTcs.TrySetResult(true);
        }

        if (_morphSettleTcs is { Task.IsCompleted: false } morphTcs && !HasMovingSprings())
        {
            morphTcs.TrySetResult(true);
        }
    }

    private void NotifyStartupBannerSettled()
    {
        if (_startupWaitingForBannerDone)
            _startupEntranceSettleTcs?.TrySetResult(true);
    }

    private void NotifyStartupDesktopPaused()
    {
        if (!_startupEntranceActive) return;
        _startupWarmupGate?.ForceOpen(timedOut: false);
        StopStartupWarmupHook();
        _startupWarmupTcs?.TrySetResult(true);
        _startupEntranceSettleTcs?.TrySetResult(true);
        _morphSettleTcs?.TrySetResult(true);
    }

    private void RestoreVisibleAfterStartupAborted()
    {
        StopStartupWarmupHook();
        StopStartupEntranceSettleTimer();
        _startupEntranceActive = false;
        _startupRevealPending = false;
        _startupWaitingForBannerDone = false;
        if (!_isClosed)
        {
            IslandScaleRoot.Opacity = 1.0;
            SetStartupInteractionLocked(false);
        }
    }

    private void DisposeStartupEntranceState()
    {
        StopStartupWarmupHook();
        CancelPendingFirstRunSetup();
        _startupWarmupTimeoutTimer?.Stop();
        _startupEntranceSettleTimer?.Stop();
        _morphSettleTimer?.Stop();
        _startupContentRenderedTcs?.TrySetResult(false);
        _startupWarmupTcs?.TrySetResult(false);
        _startupEntranceSettleTcs?.TrySetResult(false);
        _morphSettleTcs?.TrySetResult(false);
        _startupEntranceActive = false;
        _startupRevealPending = false;
        _startupInteractionLocked = false;
        _startupWaitingForBannerDone = false;
    }
}
