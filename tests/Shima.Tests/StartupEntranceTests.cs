using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;

namespace Shima.Tests;

/// <summary>
/// 三阶段丝滑启动编排回归测试：
/// 1. StartupTimingBudget 启动画像分档与开机静默避峰自动化覆写规则；
/// 2. SmoothCadenceGate 连续流畅帧门禁（忽略 0ms 首回调、卡顿帧清零重置、达标放行、超时兜底）；
/// 3. RenderHealthGuard 首帧前延迟 DWM PID 进程快照采集（零同步扫描、幂等补齐）；
/// 4. IslandWindow 启动保护期（不可见预热、零背景采样/零提前渲染、全通道交互锁定含点击/悬停/右键/热键/单实例唤醒）；
/// 5. IslandWindow 完整 Phase 0 → Phase 1 → Phase 2 联调（Auto 暗底揭幕前一次性对齐、流畅展开落定、0% 空闲 CPU、解锁后可正常展开）；
/// 6. 开机问候（BootGreeting）预热展开、减少动画模式与锁屏兜底不卡死；
/// 7. PluginHost.StartStaggeredAsync 逐项让帧与形变礼让钩子、退出取消安全。
/// </summary>
public sealed class StartupEntranceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(StartupEntranceTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== 三阶段丝滑启动与入场保护（StartupEntrance）回归测试 ===");

        var passed = 0;
        var failed = 0;

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                passed++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                failed++;
                Console.WriteLine($"  ✗ {name} — {detail}");
            }
        }

        void RunStaCase(string name, Func<(bool Ok, string Detail)> body)
        {
            try
            {
                var (ok, detail) = RunSta(body);
                Check(name, ok, detail);
            }
            catch (Exception ex)
            {
                Check(name, false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // 1. StartupTimingBudget 画像分档与避峰时长规则
        {
            var pManual = StartupTimingBudget.ResolveProfile(isAutoStart: false, isRecovered: false);
            var pBoot = StartupTimingBudget.ResolveProfile(isAutoStart: true, isRecovered: false);
            var pRec1 = StartupTimingBudget.ResolveProfile(isAutoStart: false, isRecovered: true);
            var pRec2 = StartupTimingBudget.ResolveProfile(isAutoStart: true, isRecovered: true);

            var manual = StartupTimingBudget.For(pManual);
            var boot = StartupTimingBudget.For(pBoot);
            var recovered = StartupTimingBudget.For(pRec1);

            var bootQuietNormal = StartupTimingBudget.ResolveEffectiveBootQuietDelayMs(pBoot, hasAutomationOrPreviewOverride: false);
            var bootQuietAuto = StartupTimingBudget.ResolveEffectiveBootQuietDelayMs(pBoot, hasAutomationOrPreviewOverride: true);
            var manualQuiet = StartupTimingBudget.ResolveEffectiveBootQuietDelayMs(pManual, hasAutomationOrPreviewOverride: false);

            var ok = pManual == StartupLaunchProfile.Manual
                && pBoot == StartupLaunchProfile.BootAutoStart
                && pRec1 == StartupLaunchProfile.Recovered
                && pRec2 == StartupLaunchProfile.Recovered
                && manual.BootQuietDelayMs == 0
                && recovered.BootQuietDelayMs == 0
                && boot.BootQuietDelayMs >= 2000
                && boot.WarmupMaxMs > manual.WarmupMaxMs
                && boot.RequiredSmoothFrames >= manual.RequiredSmoothFrames
                && boot.CodexCompanionDelayMs > manual.CodexCompanionDelayMs
                && bootQuietNormal == boot.BootQuietDelayMs
                && bootQuietAuto == 0
                && manualQuiet == 0;

            Check(
                "StartupTimingBudget 精准区分手动/开机自启/恢复画像，开机避峰仅在非自动化路径生效",
                ok,
                $"profiles=({pManual},{pBoot},{pRec1},{pRec2}), quiet=({bootQuietNormal},{bootQuietAuto},{manualQuiet}), warmup=({manual.WarmupMaxMs},{boot.WarmupMaxMs},{recovered.WarmupMaxMs})");
        }

        // 2. SmoothCadenceGate 连续流畅帧门禁 + 卡顿重置 + 超时兜底
        {
            var gate = new SmoothCadenceGate(requiredSmoothFrames: 4, smoothThresholdSeconds: 0.022, maxWaitMs: 500);
            var ignoredZero = !gate.RecordFrame(0.0003, 0.3) && gate.ConsecutiveSmoothFrames == 0 && gate.TotalValidFrames == 0;
            var s1 = !gate.RecordFrame(0.0083, 8.6);
            var s2 = !gate.RecordFrame(0.0083, 16.9);
            var hitchReset = !gate.RecordFrame(0.048, 65.0) && gate.ConsecutiveSmoothFrames == 0 && gate.HitchCount == 1;
            var c1 = !gate.RecordFrame(0.016, 81.0);
            var c2 = !gate.RecordFrame(0.016, 97.0);
            var c3 = !gate.RecordFrame(0.016, 113.0);
            var c4Opened = gate.RecordFrame(0.016, 129.0) && gate.IsOpen && !gate.TimedOut && gate.ConsecutiveSmoothFrames == 4;

            var timeoutGate = new SmoothCadenceGate(requiredSmoothFrames: 3, smoothThresholdSeconds: 0.022, maxWaitMs: 200);
            var t1 = !timeoutGate.RecordFrame(0.060, 60.0);
            var t2 = !timeoutGate.RecordFrame(0.060, 120.0);
            var t3 = !timeoutGate.RecordFrame(0.060, 180.0);
            var t4TimedOut = timeoutGate.RecordFrame(0.060, 240.0) && timeoutGate.IsOpen && timeoutGate.TimedOut && timeoutGate.HitchCount == 4;

            var instantGate = new SmoothCadenceGate(requiredSmoothFrames: 3, smoothThresholdSeconds: 0.022, maxWaitMs: 0);

            var ok = ignoredZero && s1 && s2 && hitchReset && c1 && c2 && c3 && c4Opened
                && t1 && t2 && t3 && t4TimedOut && instantGate.IsOpen;
            Check(
                "SmoothCadenceGate 忽略首帧 0ms、遇卡顿清零连胜、连续达标即开闸且超时安全兜底",
                ok,
                $"ignoredZero={ignoredZero}, hitchReset={hitchReset}, c4={c4Opened}, timeout={t4TimedOut}, instant={instantGate.IsOpen}");
        }

        // 3. RenderHealthGuard 首帧前延迟扫描 DWM PID
        {
            var probeCalls = 0;
            using var guard = new RenderHealthGuard(
                dwmPidProvider: () => { probeCalls++; return 4242; },
                subscribeTierChanged: false,
                deferInitialDwmPidLookup: true);
            var skippedInCtor = probeCalls == 0 && guard.LastKnownDwmPid is null;
            guard.SeedInitialDwmPidIfNeeded();
            var seededOnce = probeCalls == 1 && guard.LastKnownDwmPid == 4242;
            guard.SeedInitialDwmPidIfNeeded();
            var idempotent = probeCalls == 1 && guard.LastKnownDwmPid == 4242;
            Check(
                "RenderHealthGuard 支持延迟后台补齐初始 DWM PID（构造期 0 进程快照、补齐幂等）",
                skippedInCtor && seededOnce && idempotent,
                $"skipped={skippedInCtor}, seeded={seededOnce}, idempotent={idempotent}, calls={probeCalls}");
        }

        // 4. IslandWindow 启动保护期：隐藏首帧 + 零提前采样 + 全通道交互锁定
        RunStaCase("IslandWindow 启动保护期隐藏预热、禁止提前采样与动画，并锁定点击/悬停/右键/热键/激活", () =>
        {
            var win = new IslandWindow();
            try
            {
                win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
                win.BackdropSamplerForTest.ReadForTest = () => 0.10;
                win.BeginStartupEntranceProtection(StartupTimingBudget.Manual, waitForBannerCompletion: false);
                win.SetActivityForTest(MakeClockActivity("09:00", "Sun, Dec 27"), agyRunningOverride: false);
                win.Show();
                PumpDispatcher(40);

                var lockedStateOk = win.IsStartupEntranceActive
                    && win.IsStartupInteractionLocked
                    && win.IsStartupRevealPendingForTest
                    && win.IslandScaleRoot.Opacity < 0.001
                    && !win.IslandBody.IsHitTestVisible
                    && !win.HoverZone.IsHitTestVisible
                    && !win.IsBackdropSamplerRunningForTest
                    && !win.IsRenderHooked
                    && Math.Abs(win.CurrentWidth - 68.0) < 0.5
                    && Math.Abs(win.CurrentHeight - 8.0) < 0.5;

                // 锁定期间尝试各种用户交互均必须被安全拦截
                win.ToggleExpanded();
                win.SimulatePointerEnterForTest(fromZone: false);
                win.SimulateHoverZoneLeftClickForTest();
                win.SimulateHoverZoneRightClickForTest();
                var revealBlocked = !win.RevealFromActivation(yieldingToFullscreen: false);
                var hotkeyBlocked = !win.DispatchHotkey(0xA101, IntPtr.Zero);
                PumpDispatcher(30);

                var interactionsBlocked = win.CurrentVisualState != IslandVisualState.Expanded
                    && !win.IsToolbarOpenForTest
                    && revealBlocked
                    && hotkeyBlocked;

                // 解锁后恢复可交互
                win.CompleteStartupEntranceProtection();
                win.SetStartupInteractionLocked(false);
                win.ToggleExpanded();
                var unlockedWorks = !win.IsStartupEntranceActive
                    && !win.IsStartupInteractionLocked
                    && win.IslandBody.IsHitTestVisible
                    && win.CurrentVisualState == IslandVisualState.Expanded;

                var ok = lockedStateOk && interactionsBlocked && unlockedWorks;
                return (ok, $"locked={lockedStateOk}(op={win.IslandScaleRoot.Opacity:F2},bg={win.IsBackdropSamplerRunningForTest},hook={win.IsRenderHooked},w={win.CurrentWidth:F1}), blocked={interactionsBlocked}, unlocked={unlockedWorks}");
            }
            finally
            {
                win.Close();
            }
        });

        // 5. IslandWindow 完整 Phase 0 → Phase 1 → Phase 2：预热对齐 Auto 浅色面 → 丝滑展开 → 0% 空闲 CPU → 解锁交互
        RunStaCase("IslandWindow Phase 0 不可见预热对齐 Auto 主题、丝滑展开落定、摘除全部帧钩子（0% 空闲 CPU）并解锁", () =>
        {
            var win = new IslandWindow();
            try
            {
                var fastBudget = new StartupTimingBudget(
                    BootQuietDelayMs: 0,
                    WarmupMaxMs: 260,
                    RequiredSmoothFrames: 2,
                    SmoothFrameThresholdSeconds: 0.050,
                    EntranceSettleTimeoutMs: 1_200,
                    DeferredWaveGapMs: 40,
                    CodexCompanionDelayMs: 100);

                win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
                win.BackdropSamplerForTest.ReadForTest = () => 0.08; // 极暗桌面 → 揭幕前应一次性对齐浅色白岛
                win.BeginStartupEntranceProtection(fastBudget, waitForBannerCompletion: false);
                win.SetActivityForTest(MakeClockActivity("10:24", "Sun, Dec 27"), agyRunningOverride: false);
                win.Show();
                win.NotifyStartupContentRendered();

                var revealedLightSurface = false;
                var task = win.RunStartupWarmupAndEntranceAsync(
                    revealEntrance: () => { revealedLightSurface = win.IsLightSurfaceForTest && win.CurrentLightSurfaceAmountForTest > 0.99; },
                    prewarmWelcomeCalligraphy: false,
                    prewarmUpdateCalligraphy: false,
                    prewarmBootGreeting: false,
                    bannerSafetyTimeoutMs: 1_000,
                    CancellationToken.None);

                PumpUntil(() => task.IsCompleted, timeoutMs: 2_500);
                // 若受限于测试环境未跑满全部 60/120fps 帧，手动步进确认弹簧收敛后彻底摘钩
                StepUntilSettled(win, 240);
                PumpDispatcher(30);

                var revealedOk = task.IsCompletedSuccessfully
                    && revealedLightSurface
                    && !win.IsStartupRevealPendingForTest
                    && win.IslandScaleRoot.Opacity > 0.99
                    && !win.IsStartupWarmupHookedForTest
                    && !win.IsRenderHooked
                    && win.CurrentWidth > 160.0
                    && Math.Abs(win.CurrentHeight - 40.0) < 1.5
                    && win.IsStartupInteractionLocked; // Phase 2 完成前仍保持锁定
                var rHookBeforeUnlock = win.IsRenderHooked;
                var wHookBeforeUnlock = win.IsStartupWarmupHookedForTest;
                var errMsg = task.Exception?.GetBaseException().Message ?? "";

                win.CompleteStartupEntranceProtection();
                var samplerRestored = !win.IsStartupEntranceActive && win.IsBackdropSamplerRunningForTest;

                win.SetStartupInteractionLocked(false);
                win.ToggleExpanded();
                var interactiveAfterUnlock = !win.IsStartupInteractionLocked
                    && win.CurrentVisualState == IslandVisualState.Expanded;

                var ok = revealedOk && samplerRestored && interactiveAfterUnlock;
                return (ok, $"rev={revealedOk}(task={task.Status},err='{errMsg}',lightAtReveal={revealedLightSurface},w={win.CurrentWidth:F1},h={win.CurrentHeight:F1},wHook={wHookBeforeUnlock},rHook={rHookBeforeUnlock}), sampler={samplerRestored}, unlock={interactiveAfterUnlock}");
            }
            finally
            {
                win.Close();
            }
        });

        // 6. BootAutoStart 问候预热 + 减少动画直达 + 锁屏兜底不卡死
        RunStaCase("开机问候预热展开、减少动画模式跳过等待与锁屏兜底均零残留帧钩子", () =>
        {
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
                // 6a. BootGreeting 预热展开
                MotionPreferences.ReducedMotionOverrideForTest = false;
                bool bootOk;
                {
                    var win = new IslandWindow();
                    try
                    {
                        var budget = new StartupTimingBudget(0, 200, 2, 0.050, 1_200, 40, 100);
                        win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                        win.BeginStartupEntranceProtection(budget, waitForBannerCompletion: false);
                        win.SetActivityForTest(MakeClockActivity("08:15", "Sun, Dec 27"), agyRunningOverride: false);
                        win.Show();
                        win.NotifyStartupContentRendered();

                        var dt = new DateTime(2026, 12, 27, 8, 15, 0);
                        var task = win.RunStartupWarmupAndEntranceAsync(
                            revealEntrance: () => win.PlayBootGreeting(dt),
                            prewarmWelcomeCalligraphy: false,
                            prewarmUpdateCalligraphy: false,
                            prewarmBootGreeting: true,
                            bannerSafetyTimeoutMs: 1_000,
                            CancellationToken.None);

                        PumpUntil(() => task.IsCompleted, timeoutMs: 2_500);
                        StepUntilSettled(win, 240);
                        var duringBoot = task.IsCompletedSuccessfully
                            && win.IsBootGreetingActiveForTest
                            && win.BootGreetingContent.Visibility == Visibility.Visible
                            && !win.IsStartupWarmupHookedForTest
                            && !win.IsRenderHooked;

                        win.DismissBootGreetingForTest();
                        StepUntilSettled(win, 240);
                        bootOk = duringBoot && !win.IsBootGreetingActiveForTest && !win.IsRenderHooked;
                    }
                    finally { win.Close(); }
                }

                // 6b. 减少动画模式：跳过流畅帧门禁，瞬时可见且 0 帧钩子
                MotionPreferences.ReducedMotionOverrideForTest = true;
                bool reducedOk;
                {
                    var win = new IslandWindow();
                    try
                    {
                        win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                        win.BeginStartupEntranceProtection(StartupTimingBudget.BootAutoStart, waitForBannerCompletion: false);
                        win.SetActivityForTest(MakeClockActivity("12:00", "Sun, Dec 27"), agyRunningOverride: false);
                        win.Show();
                        win.NotifyStartupContentRendered();

                        var task = win.RunStartupWarmupAndEntranceAsync(
                            revealEntrance: static () => { },
                            prewarmWelcomeCalligraphy: false,
                            prewarmUpdateCalligraphy: false,
                            prewarmBootGreeting: false,
                            bannerSafetyTimeoutMs: 1_000,
                            CancellationToken.None);

                        PumpUntil(() => task.IsCompleted, timeoutMs: 800);
                        reducedOk = task.IsCompletedSuccessfully
                            && win.IslandScaleRoot.Opacity > 0.99
                            && !win.IsStartupWarmupHookedForTest
                            && !win.IsRenderHooked;
                    }
                    finally { win.Close(); }
                }

                // 6c. 锁屏态兜底不挂起
                MotionPreferences.ReducedMotionOverrideForTest = false;
                bool lockedDesktopOk;
                {
                    var win = new IslandWindow();
                    try
                    {
                        win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                        win.BeginStartupEntranceProtection(StartupTimingBudget.BootAutoStart, waitForBannerCompletion: false);
                        win.SetActivityForTest(MakeClockActivity("23:00", "Sun, Dec 27"), agyRunningOverride: false);
                        win.Show();
                        win.NotifyStartupContentRendered();
                        win.SetVisualPauseForTest(VisualPauseReason.Locked, true);

                        var task = win.RunStartupWarmupAndEntranceAsync(
                            revealEntrance: static () => { },
                            prewarmWelcomeCalligraphy: false,
                            prewarmUpdateCalligraphy: false,
                            prewarmBootGreeting: false,
                            bannerSafetyTimeoutMs: 1_000,
                            CancellationToken.None);

                        PumpUntil(() => task.IsCompleted, timeoutMs: 800);
                        lockedDesktopOk = task.IsCompletedSuccessfully && !win.IsStartupWarmupHookedForTest;
                    }
                    finally { win.Close(); }
                }

                return (bootOk && reducedOk && lockedDesktopOk, $"boot={bootOk}, reduced={reducedOk}, lockedDesktop={lockedDesktopOk}");
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            }
        });

        // 7. PluginHost.StartStaggeredAsync 逐项让帧、形变礼让回调与取消安全
        RunStaCase("PluginHost.StartStaggeredAsync 逐项错峰启动、触发形变礼让钩子且干净响应取消", () =>
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), $"shima-startup-plugins-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);
            try
            {
                var yieldCalls = 0;
                using (var host = new PluginHost(Dispatcher.CurrentDispatcher, tempRoot))
                {
                    var task = host.StartStaggeredAsync(
                        CancellationToken.None,
                        stepDelayMs: 5,
                        codexCompanionDelayMs: 200,
                        yieldWhileMorphing: _ =>
                        {
                            yieldCalls++;
                            return Task.CompletedTask;
                        });
                    PumpUntil(() => task.IsCompleted, timeoutMs: 2_000);
                    if (!task.IsCompletedSuccessfully || yieldCalls != 6 || host.HasAnyStorageError)
                        return (false, $"status={task.Status}, yieldCalls={yieldCalls}, storageErr={host.HasAnyStorageError}");
                }

                // 取消测试：启动前已取消时不调用任何步骤且立刻返回
                var cancelYieldCalls = 0;
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                using (var canceledHost = new PluginHost(Dispatcher.CurrentDispatcher, tempRoot))
                {
                    var canceledTask = canceledHost.StartStaggeredAsync(
                        cts.Token,
                        stepDelayMs: 20,
                        codexCompanionDelayMs: 200,
                        yieldWhileMorphing: _ => { cancelYieldCalls++; return Task.CompletedTask; });
                    PumpUntil(() => canceledTask.IsCompleted, timeoutMs: 500);
                    var cancelOk = canceledTask.IsCompletedSuccessfully && cancelYieldCalls == 0;
                    return (cancelOk, $"yieldCalls={yieldCalls}, cancelOk={cancelOk}(cancelYieldCalls={cancelYieldCalls})");
                }
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });

        Console.WriteLine($"三阶段丝滑启动回归汇总：{passed}/{passed + failed} 通过");
        return failed == 0;
    }

    private static IslandActivity MakeClockActivity(string title, string subtitle) => new()
    {
        Id = "clock:now",
        ProviderId = "clock",
        Priority = ActivityPriority.Low,
        Glyph = "",
        Title = title,
        Subtitle = subtitle,
        Progress = 0.4,
    };

    private static void StepUntilSettled(IslandWindow win, int maxFrames)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
            win.StepRenderFrameForTest(1.0 / 120.0);
    }

    private static void PumpDispatcher(int durationMs)
    {
        var end = Environment.TickCount64 + durationMs;
        while (Environment.TickCount64 < end)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(8);
        }
    }

    private static void PumpUntil(Func<bool> predicate, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate() && Environment.TickCount64 < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(8);
        }
    }

    private static (bool Ok, string Detail) RunSta(Func<(bool Ok, string Detail)> body)
    {
        (bool Ok, string Detail) result = (false, "未执行");
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                result = body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(25));

        if (failure is not null)
            throw new InvalidOperationException("STA 启动测试异常", failure);

        return result;
    }
}
