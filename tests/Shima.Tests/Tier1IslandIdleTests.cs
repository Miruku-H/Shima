using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Interop;
using Shima.Providers;

namespace Shima.Tests;

/// <summary>
/// Tier-1 稳定性与 0% 空闲 CPU 回归自检套件：
/// 覆盖 V-02（混合 DPI 跨屏重排上限）、V-03（全屏/锁屏/隐藏 0% 空闲停表）、
/// V-04（反作弊提权全屏零 GetProcessById 风暴与前台缓存）、
/// V-16（AGY 任务浮层 Measure 缓存与 ScaleTransform 零布局/Clip 抖动）、
/// Seam-2（隐藏态暂停渲染探针 + recovery-state 不可写安全闭环）、
/// Seam-1（AudioDeviceService / PrivacyIndicatorService 挂起恢复钩子与 VisualSuspensionChanged）。
/// </summary>
public sealed class Tier1IslandIdleTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(Tier1IslandIdleTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== Tier-1 岛体稳定性与 0% 空闲 CPU 回归自检（V-02/V-03/V-04/V-16/Seam-1/Seam-2）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                fail++;
                Console.WriteLine($"  ✗ {name}{(string.IsNullOrEmpty(detail) ? "" : $" —— {detail}")}");
            }
        }

        // ---- 1. V-02：混合 DPI 物理矩形计算、SWP_NOSIZE 省略与跨屏重试上限 ----
        {
            // 200% 主屏迁往 100% 窄副屏 (1366x768)
            var narrow100 = new WindowCentering.MonitorWorkArea(-1366, 0, 0, 728);
            var (left100, top100, w100, h100) = WindowCentering.CalculatePhysicalTopCenteredRect(narrow100, 880.0, 168.0, 1.0, 1.0);
            // 150% 4K 副屏 + 顶部任务栏
            var monitor4k = new WindowCentering.MonitorWorkArea(2880, 60, 6720, 2160);
            var (left4k, top4k, w4k, h4k) = WindowCentering.CalculatePhysicalTopCenteredRect(monitor4k, 880.0, 168.0, 1.5, 1.5);

            var rectOk = left100 == -1366 + (1366 - 880) / 2 && top100 == 0 && w100 == 880 && h100 == 168
                && left4k == 2880 + (3840 - 1320) / 2 && top4k == 60 && w4k == 1320 && h4k == 252;

            var (cxSized, cySized, flagsSized) = WindowCentering.ComputePhysicalMoveWindowPosArgs(w100, h100);
            var (cxNoSize, cyNoSize, flagsNoSize) = WindowCentering.ComputePhysicalMoveWindowPosArgs(0, 0);
            var flagsOk = cxSized == 880 && cySized == 168
                && (flagsSized & NativeMethods.SWP_NOSIZE) == 0
                && (flagsSized & NativeMethods.SWP_NOZORDER) != 0
                && (flagsSized & NativeMethods.SWP_NOACTIVATE) != 0
                && cxNoSize == 0 && cyNoSize == 0
                && (flagsNoSize & NativeMethods.SWP_NOSIZE) != 0;

            var guard = new WindowCentering.CrossMonitorRepositionGuard();
            var m1 = new IntPtr(101);
            var m2 = new IntPtr(202);
            var m3 = new IntPtr(303);

            // 首次 M1 -> M2 允许，若 MonitorFromWindow 未变化则禁止递归 ScheduleReposition
            var attempt1 = guard.CanAttemptCrossMonitorMove(m1, m2);
            var noFollowWhenUnchanged = !guard.ShouldScheduleFollowUp(moveSucceeded: true, monitorBefore: m1, monitorAfter: m1);
            var noFollowWhenFailed = !guard.ShouldScheduleFollowUp(moveSucceeded: false, monitorBefore: m1, monitorAfter: m2);
            var followWhenChanged = guard.ShouldScheduleFollowUp(moveSucceeded: true, monitorBefore: m1, monitorAfter: m2);

            // 同一目标 M2 第二次尝试被重试上限 (1) 拦截，根治无限递归
            var attempt2Blocked = !guard.CanAttemptCrossMonitorMove(m1, m2);
            var attempt3Blocked = !guard.CanAttemptCrossMonitorMove(m3, m2);

            // 切换到不同目标 M3 时允许一次新尝试；真正落屏 (m3 == m3) 后重置计数，可再次迁回 M2
            var switchTargetAllowed = guard.CanAttemptCrossMonitorMove(m1, m3);
            var landedReset = !guard.CanAttemptCrossMonitorMove(m3, m3);
            var freshM2AfterLand = guard.CanAttemptCrossMonitorMove(m3, m2);

            Check("V-02：混合 DPI 跨屏物理尺寸省略 SWP_NOSIZE，且跨屏 ScheduleReposition 上限 1 次并在 Monitor 未变时立即停止",
                rectOk && flagsOk
                && attempt1 && noFollowWhenUnchanged && noFollowWhenFailed && followWhenChanged
                && attempt2Blocked && attempt3Blocked && switchTargetAllowed && landedReset && freshM2AfterLand,
                $"rect={rectOk}, flags={flagsOk}, guard=({attempt1},{noFollowWhenUnchanged},{noFollowWhenFailed},{followWhenChanged},{attempt2Blocked},{attempt3Blocked},{switchTargetAllowed},{landedReset},{freshM2AfterLand})");

            // V-02b：STA 验证 IslandWindow 跨屏 WM_DPICHANGED 被腰斩为 440×84 后，SyncOuterWindowDimensionsForCurrentDpi 立即恢复完整逻辑尺寸
            var dpiRecoverOk = false;
            var dpiRecoverDetail = "";
            RunOnSta(() =>
            {
                var island = new IslandWindow();
                try
                {
                    island.Width = 440;
                    island.Height = 84;
                    island.SyncOuterWindowDimensionsForCurrentDpi();
                    var standardRecovered = Math.Abs(island.Width - 880.0) < 0.5 && island.Height >= 167.5;

                    island.SetIslandScalePreset(IslandScalePreset.Large);
                    var expectedLargeW = Math.Ceiling(880.0 * AppConfig.LargeScaleFactor);
                    island.Width = expectedLargeW * 0.5;
                    island.Height = 90;
                    island.SyncOuterWindowDimensionsForCurrentDpi();
                    var largeRecovered = Math.Abs(island.Width - expectedLargeW) < 0.5
                        && island.Height >= Math.Ceiling(168.0 * AppConfig.LargeScaleFactor) - 0.5;

                    dpiRecoverOk = standardRecovered && largeRecovered;
                    dpiRecoverDetail = $"std={standardRecovered}, large={largeRecovered}(w={island.Width:F1},h={island.Height:F1})";
                }
                finally
                {
                    island.Close();
                }
            });
            Check("V-02b：IslandWindow 混合 DPI 跨屏遭遇半宽腰斩后可按缩放档位精确恢复完整逻辑宽高",
                dpiRecoverOk,
                dpiRecoverDetail);
        }

        // ---- 2. V-04：反作弊/提权 accessDenied 短路不回退 GetProcessById + 前台窗口缓存 ----
        {
            var fallbackCalls = 0;
            var deniedResult = WindowInterop.ResolveScreenshotOverlayWithFallback(
                tryGetSucceeded: false,
                processName: null,
                accessDenied: true,
                () =>
                {
                    fallbackCalls++;
                    return "ScreenClippingHost";
                });

            var directOverlay = WindowInterop.ResolveScreenshotOverlayWithFallback(
                tryGetSucceeded: true,
                processName: "ScreenClippingHost",
                accessDenied: false,
                () =>
                {
                    fallbackCalls++;
                    return "ShouldNotCall";
                });

            var fallbackUsedWhenNotDenied = WindowInterop.ResolveScreenshotOverlayWithFallback(
                tryGetSucceeded: false,
                processName: null,
                accessDenied: false,
                () =>
                {
                    fallbackCalls++;
                    return "Snipaste";
                });

            var noFallbackOnDeniedOk = !deniedResult && directOverlay && fallbackUsedWhenNotDenied && fallbackCalls == 1;

            // 前台缓存：静态全屏反作弊游戏连续 10 拍只查 1 次且 fallback == 0；切窗 / 改 PID / Invalidate 立刻失效重查
            var cache = new WindowInterop.ForegroundGuardCache();
            var queryCalls = 0;
            var cacheFallbackCalls = 0;
            var hwndGame = new IntPtr(0x1001);
            var hwndSnip = new IntPtr(0x2002);

            bool allGameTicksFalse = true;
            bool cachedDeniedPreserved = true;
            for (var tick = 0; tick < 10; tick++)
            {
                var isOverlay = cache.IsScreenshotOverlay(
                    hwndGame,
                    fgPid: 4242,
                    (_, _) =>
                    {
                        queryCalls++;
                        return (false, null, true); // ERROR_ACCESS_DENIED
                    },
                    _ =>
                    {
                        cacheFallbackCalls++;
                        return "ShouldNeverFallback";
                    },
                    out _,
                    out var accessDenied);
                if (isOverlay) allGameTicksFalse = false;
                if (!accessDenied) cachedDeniedPreserved = false;
            }
            var staticGameCachedOk = allGameTicksFalse && cachedDeniedPreserved && queryCalls == 1 && cacheFallbackCalls == 0;

            // 前台切到截屏覆层 -> 立即失效重查并缓存 true
            var snip1 = cache.IsScreenshotOverlay(
                hwndSnip,
                fgPid: 9001,
                (_, _) =>
                {
                    queryCalls++;
                    return (true, "ScreenClippingHost", false);
                },
                _ => { cacheFallbackCalls++; return null; },
                out var snipName1,
                out _);
            var snip2 = cache.IsScreenshotOverlay(
                hwndSnip,
                fgPid: 9001,
                (_, _) =>
                {
                    queryCalls++;
                    return (true, "ShouldNotQueryAgain", false);
                },
                _ => { cacheFallbackCalls++; return null; },
                out var snipName2,
                out _);

            // 同 HWND 但 PID 复用变更 -> 立即失效重查
            var pidChanged = !cache.IsScreenshotOverlay(
                hwndSnip,
                fgPid: 9002,
                (_, _) =>
                {
                    queryCalls++;
                    return (true, "notepad", false);
                },
                _ => { cacheFallbackCalls++; return null; },
                out _,
                out _);

            // 显式 Invalidate -> 下次重查
            cache.Invalidate();
            _ = cache.IsScreenshotOverlay(
                hwndSnip,
                fgPid: 9002,
                (_, _) =>
                {
                    queryCalls++;
                    return (true, "notepad", false);
                },
                _ => { cacheFallbackCalls++; return null; },
                out _,
                out _);

            var cacheLifecycleOk = staticGameCachedOk
                && snip1 && snip2 && snipName1 == "ScreenClippingHost" && snipName2 == "ScreenClippingHost"
                && pidChanged
                && queryCalls == 4
                && cacheFallbackCalls == 0;

            Check("V-04：accessDenied 立即返回 false 不调 GetProcessById，且前台缓存跨 5Hz 守卫周期零重复查询并在切窗/换 PID 时即时失效",
                noFallbackOnDeniedOk && cacheLifecycleOk,
                $"noFb={noFallbackOnDeniedOk}(fb={fallbackCalls}), cache={cacheLifecycleOk}(q={queryCalls}, cfb={cacheFallbackCalls})");
        }

        // ---- 3. Seam-2 (Core)：recovery-state.json 写入失败时安全闭环（绝不 fail-open）----
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"shima-tier1-budget-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 把一个已存在的真实目录当作 stateFilePathOverride（AtomicFile.WriteJson 写入该路径必抛 IOException/UnauthorizedAccessException）
                var unwritableAsDir = Path.Combine(tempDir, "blocked-dir");
                Directory.CreateDirectory(unwritableAsDir);

                var t0 = new DateTimeOffset(2026, 12, 24, 2, 0, 0, TimeSpan.Zero);
                var try1 = RenderHealthGuard.TryConsumeRecoveryBudget(t0, out var a1, unwritableAsDir);
                var try2 = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(10), out var a2, unwritableAsDir);
                var try3 = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(20), out var a3, unwritableAsDir);

                // 也验证父路径为普通文件时的写入失败（路径非法/无法建目录）
                var blockerFile = Path.Combine(tempDir, "not-a-dir");
                File.WriteAllText(blockerFile, "lock");
                var unwritableUnderFile = Path.Combine(blockerFile, "recovery-state.json");
                var tryFile1 = RenderHealthGuard.TryConsumeRecoveryBudget(t0, out var af1, unwritableUnderFile);
                var tryFile2 = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(5), out var af2, unwritableUnderFile);

                // 端到端 RenderHealthGuard 探针超时遇到不可写路径 -> 绝不调用 requestRelaunch，并进入降级态
                var relaunchCount = 0;
                var probeDone = new ManualResetEventSlim(false);
                var crashPath = Path.Combine(tempDir, "crash.log");
                using var guard = new RenderHealthGuard(
                    requestRelaunch: (_, _) => Interlocked.Increment(ref relaunchCount),
                    dwmPidProvider: () => 1234,
                    utcNowProvider: () => t0.AddSeconds(30),
                    recoveryStatePathOverride: unwritableAsDir,
                    crashLogPathOverride: crashPath,
                    probeTimeoutMs: 40,
                    subscribeTierChanged: false,
                    renderProbeStarterOverride: _ => new ActionDisposable(() => probeDone.Set()));
                guard.TriggerLivenessProbe("UnwritableBudgetTimeout");
                var timedOut = probeDone.Wait(1500);
                Thread.Sleep(40);

                Check("Seam-2 (Core)：recovery-state.json 不可写时强制安全闭环返回 false（绝不 fail-open 无限重启），并置降级态",
                    !try1 && !try2 && !try3 && !tryFile1 && !tryFile2
                    && timedOut && Volatile.Read(ref relaunchCount) == 0 && guard.IsRenderDegraded,
                    $"dirTries=({try1}/{a1},{try2}/{a2},{try3}/{a3}), fileTries=({tryFile1}/{af1},{tryFile2}/{af2}), timedOut={timedOut}, relaunch={relaunchCount}, degraded={guard.IsRenderDegraded}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        // ---- 4. Seam-1：AudioDeviceService.SetSuspended & PrivacyIndicatorService.SetSuspended ----
        {
            // 4a. AudioDeviceService 挂起/恢复（含启动前预挂起、运行期挂起停表、恢复重武装并轻量刷新、Dispose 后安全无副作用）
            using var audioSvc = new AudioDeviceService();
            audioSvc.Start();
            var startSw = Stopwatch.StartNew();
            while (!audioSvc.IsPollTimerActiveForTest && startSw.ElapsedMilliseconds < 3000)
                Thread.Sleep(15);
            var activeBeforeSuspend = !audioSvc.IsSuspendedForTest && audioSvc.IsPollTimerActiveForTest;

            audioSvc.SetSuspended(true);
            var suspendedOk = audioSvc.IsSuspendedForTest && !audioSvc.IsPollTimerActiveForTest;

            audioSvc.SetSuspended(false);
            var resumedOk = !audioSvc.IsSuspendedForTest
                && audioSvc.IsPollTimerActiveForTest
                && audioSvc.ResumeRefreshCountForTest == 1;

            audioSvc.Stop();
            audioSvc.Dispose();
            audioSvc.SetSuspended(true);
            audioSvc.SetSuspended(false);

            // 启动前先挂起 -> Start() 后周期定时器必须保持暂停，恢复后才武装
            using var preSuspendedAudio = new AudioDeviceService();
            preSuspendedAudio.SetSuspended(true);
            preSuspendedAudio.Start();
            Thread.Sleep(150);
            var stayedPausedAfterStart = preSuspendedAudio.IsSuspendedForTest && !preSuspendedAudio.IsPollTimerActiveForTest;
            preSuspendedAudio.SetSuspended(false);
            var swPre = Stopwatch.StartNew();
            while (!preSuspendedAudio.IsPollTimerActiveForTest && swPre.ElapsedMilliseconds < 3000)
                Thread.Sleep(15);
            var armedOnPreResume = !preSuspendedAudio.IsSuspendedForTest
                && preSuspendedAudio.IsPollTimerActiveForTest
                && preSuspendedAudio.ResumeRefreshCountForTest == 1;
            preSuspendedAudio.Stop();

            Check("Seam-1 (AudioDeviceService)：SetSuspended(true) 暂停周期轮询，SetSuspended(false) 恢复并触发刷新（含预挂起与 Dispose 安全）",
                activeBeforeSuspend && suspendedOk && resumedOk && stayedPausedAfterStart && armedOnPreResume,
                $"active={activeBeforeSuspend}, susp={suspendedOk}, resume={resumedOk}(cnt={audioSvc.ResumeRefreshCountForTest}), prePause={stayedPausedAfterStart}, preResume={armedOnPreResume}");

            // 4b. PrivacyIndicatorService 挂起后 0 次扫描（Timeout.Infinite），恢复后立刻刷新最新传感器状态且挂起态 Stop 秒退
            var nowFt = new DateTime(2026, 12, 24, 2, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
            var uptimeMs = 3_600_000L;
            var camActive = 0;
            var readCount = 0;
            var camDetectedOnResume = new ManualResetEventSlim(false);

            using var privacySvc = new PrivacyIndicatorService(
                capabilityReader: kind =>
                {
                    if (kind == PrivacyIndicatorService.CapabilityKind.Webcam)
                    {
                        Interlocked.Increment(ref readCount);
                        return Volatile.Read(ref camActive) != 0
                            ? [new PrivacyUsageEntry(nowFt - TimeSpan.TicksPerSecond, 0)]
                            : [];
                    }
                    return [];
                },
                audioMicReader: () => false,
                nowFileTimeUtcProvider: () => nowFt,
                tickCount64Provider: () => uptimeMs,
                fallbackPollIntervalMs: 50,
                enableRegistryWatch: false);

            privacySvc.StatusChanged += s =>
            {
                if (s.CameraActive) camDetectedOnResume.Set();
            };

            privacySvc.Start();
            var activeSw = Stopwatch.StartNew();
            while (Volatile.Read(ref readCount) < 3 && activeSw.ElapsedMilliseconds < 1500)
                Thread.Sleep(15);
            var activePollingOk = Volatile.Read(ref readCount) >= 3 && !privacySvc.IsSuspendedForTest;

            privacySvc.SetSuspended(true);
            Thread.Sleep(80); // 等待在途单次评估完成进入 Timeout.Infinite 休眠
            var readsAtSuspend = Volatile.Read(ref readCount);
            Thread.Sleep(260); // 超过 5 个 50ms 轮询周期：挂起期间扫描增量必须严格为 0
            var readsAfterWait = Volatile.Read(ref readCount);
            var zeroReadsWhileSuspended = privacySvc.IsSuspendedForTest && readsAfterWait == readsAtSuspend;

            // 挂起期间传感器打开 -> 恢复后立刻唤醒并识别到 CameraActive == true
            Volatile.Write(ref camActive, 1);
            privacySvc.SetSuspended(false);
            var resumedDetected = camDetectedOnResume.Wait(1500)
                && !privacySvc.IsSuspendedForTest
                && privacySvc.CurrentStatus.CameraActive
                && Volatile.Read(ref readCount) > readsAfterWait;

            // 再次挂起后直接 Stop()：必须秒退无死锁
            privacySvc.SetSuspended(true);
            Thread.Sleep(40);
            var stopSw = Stopwatch.StartNew();
            privacySvc.Stop();
            stopSw.Stop();
            var stopWhileSuspendedFast = stopSw.ElapsedMilliseconds < 1000;

            Check("Seam-1 (PrivacyIndicatorService)：SetSuspended(true) 期间 0 次扫描，恢复即刻刷新传感器态，挂起态 Stop 秒退",
                activePollingOk && zeroReadsWhileSuspended && resumedDetected && stopWhileSuspendedFast,
                $"active={activePollingOk}, zeroReads={zeroReadsWhileSuspended}({readsAtSuspend}->{readsAfterWait}), resume={resumedDetected}, stopMs={stopSw.ElapsedMilliseconds}");
        }

        // ---- 5. STA IslandWindow：V-03 停表与指针判空 + V-16 浮层 Measure 缓存与 ScaleX 零抖动 + Seam-2 隐藏态探针阻断 + Seam-1 事件 ----
        {
            string? staErr = null;
            bool v03PointerOk = false;
            bool v03TimersOk = false;
            bool v03ShelfGuardAndPowerOk = false;
            bool v16CacheAndSheenOk = false;
            bool seam2HealthPausedOk = false;
            bool seam1EventOk = false;
            string staDiag = "";

            var sta = new Thread(() =>
            {
                var tempShelfDir = Path.Combine(Path.GetTempPath(), $"shima-tier1-shelf-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempShelfDir);
                var prevLang = Loc.Current;
                var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
                try
                {
                    if (Application.Current is null)
                    {
                        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                        app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                    }
                    else
                    {
                        Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                        Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
                    }

                    MotionPreferences.ReducedMotionOverrideForTest = false;
                    Loc.SetLanguage(UiLanguage.Zh, notify: false);

                    var suspensionEvents = new List<bool>();
                    var scheduler = new ActivityScheduler();
                    var powerProvider = new PowerProvider();
                    scheduler.Register(powerProvider);

                    using var shelfStore = new ShelfStore(tempShelfDir);
                    for (var i = 1; i <= 8; i++)
                        shelfStore.AddText($"Shelf item #{i}");

                    var win = new IslandWindow
                    {
                        ShowActivated = false,
                        Opacity = 0.0,
                    };
                    try
                    {
                        win.SetFullscreenBehavior(FullscreenBehavior.AlwaysShow);
                        win.SetLightSurfaceForTest(false);
                        win.BindScheduler(scheduler);
                        win.BindPower(powerProvider);
                        win.BindShelf(shelfStore);

                        var powerView = new IslandView("\uE83E", "Battery", powerProvider.Id, () => powerProvider.BuildPeek());
                        var clipView = new IslandView("\uE8C8", "Clipboard", "shelf:clipboard", () => null, () => win.OpenShelf(ShelfMode.Clipboard));
                        win.BindViews([powerView, clipView]);

                        win.VisualSuspensionChanged += s => suspensionEvents.Add(s);

                        var cursor = new Point(440, 26);
                        win.CursorPositionOverrideForTest = () => cursor;
                        win.Show();
                        FlushUi();

                        win.SetActivityForTest(new IslandActivity
                        {
                            Id = "media:tier1",
                            ProviderId = "media",
                            Priority = ActivityPriority.Normal,
                            Glyph = "\uE8D6",
                            Title = "Tier1 Track",
                            Subtitle = "Artist",
                            WantsMainSlot = true,
                        });
                        StepUntilRest(win);

                        // 5a. V-03 指针命中在可见态返回 true，在挂起/隐藏态立刻返回 false
                        var visibleInside = win.PointerStillInsideForTest() && win.IsCursorInsideCurrentDotHoverBoundsForTest();

                        win.SetVisualPauseForTest(VisualPauseReason.Locked, true);
                        var suspendedPointerFalse = !win.PointerStillInsideForTest() && !win.IsCursorInsideCurrentDotHoverBoundsForTest();
                        win.SetVisualPauseForTest(VisualPauseReason.Locked, false);

                        win.Hide();
                        FlushUi();
                        var hiddenPointerFalse = !win.IsVisible
                            && !win.PointerStillInsideForTest()
                            && !win.IsCursorInsideCurrentDotHoverBoundsForTest();
                        win.Show();
                        FlushUi();

                        v03PointerOk = visibleInside && suspendedPointerFalse && hiddenPointerFalse;

                        // 5b. V-03 SetRenderingSuspended(true) 停掉全部 7 个定时器并调用 StopScroll()
                        // Show() 从隐藏恢复后会同步一次空 scheduler，先重新注入活动再武装全部定时器与滚动：
                        win.SetActivityForTest(new IslandActivity
                        {
                            Id = "media:tier1-timers",
                            ProviderId = "media",
                            Priority = ActivityPriority.Normal,
                            Glyph = "\uE8D6",
                            Title = "Tier1 Track",
                            Subtitle = "Artist",
                            WantsMainSlot = true,
                        });
                        StepUntilRest(win);

                        win.SetDotMode(true);
                        cursor = new Point(440, 8);
                        win.SimulatePointerEnterForTest(fromZone: true);
                        cursor = new Point(440, 320);
                        win.SimulatePointerLeaveForTest(fromZone: true); // 武装 _dotLeaveTimer
                        var dotTimerArmed = win.IsDotLeaveTimerRunning;

                        win.ToggleExpanded(); // 远程展开武装 _collapseTimer
                        var collapseTimerArmed = win.IsCollapseTimerRunningForTest;

                        win.SetToolbarOpen(true); // 武装 _toolbarCloseTimer
                        var toolbarTimerArmed = win.IsToolbarCloseTimerEnabledForTest;

                        win.SetPeekForTest(powerView); // 武装 _powerPeekTimer
                        var powerTimerArmed = win.IsPowerPeekTimerRunningForTest;

                        win.OpenShelf(ShelfMode.Clipboard); // 武装 _shelfIdleTimer
                        win.ClickShelfClearButtonForTest(); // 武装 _shelfClearArmTimer
                        win.FlashShelfHintForTest("Copied"); // 武装 _shelfHintTimer
                        win.StartShelfScrollForTest(360.0); // 挂接惯性滚动
                        var shelfTimersArmed = win.IsShelfIdleTimerRunningForTest
                            && win.IsShelfClearArmTimerRunningForTest
                            && win.IsShelfHintTimerRunningForTest
                            && win.IsShelfScrollingForTest;

                        // 进入挂起态：所有定时器和惯性滚动必须立即归零停止
                        win.SetVisualPauseForTest(VisualPauseReason.Fullscreen, true);
                        var allStoppedOnSuspend = !win.IsCollapseTimerRunningForTest
                            && !win.IsDotLeaveTimerRunning
                            && !win.IsToolbarCloseTimerEnabledForTest
                            && !win.IsPowerPeekTimerRunningForTest
                            && !win.IsShelfIdleTimerRunningForTest
                            && !win.IsShelfClearArmTimerRunningForTest
                            && !win.IsShelfHintTimerRunningForTest
                            && !win.IsShelfScrollingForTest
                            && !win.IsRenderHooked;

                        v03TimersOk = dotTimerArmed && collapseTimerArmed && toolbarTimerArmed
                            && powerTimerArmed && shelfTimersArmed && allStoppedOnSuspend;

                        // 5c. V-03 恢复挂起后 SyncPowerPeekTimer 自动重新武装 + OnShelfIdleTimeout 在无 Shelf 时永不自重启
                        win.SetVisualPauseForTest(VisualPauseReason.Fullscreen, false);
                        var powerResumedOk = win.IsPowerPeekTimerRunningForTest;

                        win.CloseShelf();
                        win.SetToolbarOpen(false);
                        win.SetPeekForTest(null);
                        win.SetDotMode(false);
                        cursor = new Point(440, 26); // 指针留在岛内，测试无 Shelf 时是否误自重启
                        win.SetDraggingOutForTest(true);
                        win.TriggerShelfIdleTimeoutForTest();
                        var noRearmWhenShelfNull = !win.IsShelfIdleTimerRunningForTest;
                        win.SetDraggingOutForTest(false);

                        v03ShelfGuardAndPowerOk = powerResumedOk && noRearmWhenShelfNull;

                        // 5d. Seam-1 VisualSuspensionChanged 事件序列校验
                        seam1EventOk = suspensionEvents.Count >= 4
                            && suspensionEvents.Contains(true)
                            && suspensionEvents.Contains(false)
                            && !suspensionEvents[^1];

                        // 5e. Seam-2 IsDesktopPausedForHealth 覆盖 Fullscreen / ManualHide / !IsVisible / Locked 且支持跨线程读取
                        var probeStarts = 0;
                        Action? lastFrameCb = null;
                        using var healthGuard = new RenderHealthGuard(
                            dwmPidProvider: () => 5000,
                            isDesktopPaused: () => win.IsDesktopPausedForHealth,
                            recoveryStatePathOverride: Path.Combine(tempShelfDir, "recovery-state.json"),
                            crashLogPathOverride: Path.Combine(tempShelfDir, "crash.log"),
                            probeTimeoutMs: 5000,
                            subscribeTierChanged: false,
                            renderProbeStarterOverride: onFrame =>
                            {
                                Interlocked.Increment(ref probeStarts);
                                lastFrameCb = onFrame;
                                return new ActionDisposable(() => { });
                            });
                        win.BindRenderHealthGuard(healthGuard);

                        var activeNotPaused = !win.IsDesktopPausedForHealth;

                        // 跨线程读取 IsDesktopPausedForHealth 零异常
                        bool? bgReadVisible = null;
                        Exception? bgEx = null;
                        var bg1 = new Thread(() =>
                        {
                            try { bgReadVisible = win.IsDesktopPausedForHealth; }
                            catch (Exception ex) { bgEx = ex; }
                        });
                        bg1.Start();
                        bg1.Join(2000);

                        // 独占全屏让位隐藏期间：IsDesktopPausedForHealth == true，DWM 信号仅延后绝不启动 2.5s 探针
                        win.ApplyFullscreenYieldForTest(true);
                        var fsPaused = win.IsDesktopPausedForHealth;
                        bool? bgReadFs = null;
                        var bg2 = new Thread(() =>
                        {
                            try { bgReadFs = win.IsDesktopPausedForHealth; }
                            catch (Exception ex) { bgEx = ex; }
                        });
                        bg2.Start();
                        bg2.Join(2000);

                        healthGuard.TriggerLivenessProbe("FullscreenHdrFlip");
                        var noProbeDuringFs = Volatile.Read(ref probeStarts) == 0 && !healthGuard.IsProbeInFlight;

                        // 退出全屏恢复可见：延后探针顺势补测一次
                        win.ApplyFullscreenYieldForTest(false);
                        FlushUi();
                        var resumedNotPaused = !win.IsDesktopPausedForHealth;
                        var deferredProbeRanOnResume = Volatile.Read(ref probeStarts) == 1;
                        lastFrameCb?.Invoke();

                        // ManualHide 期间同样视为暂停，绝不误触发探针
                        win.SetManuallyHidden(true);
                        FlushUi();
                        var manualPaused = win.IsDesktopPausedForHealth;
                        healthGuard.TriggerLivenessProbe("ManualHideDwmEvent");
                        var noProbeDuringManualHide = Volatile.Read(ref probeStarts) == 1 && !healthGuard.IsProbeInFlight;
                        win.SetManuallyHidden(false);
                        FlushUi();
                        lastFrameCb?.Invoke();
                        win.BindRenderHealthGuard(null);

                        seam2HealthPausedOk = activeNotPaused
                            && bgEx is null && bgReadVisible == false && bgReadFs == true
                            && fsPaused && noProbeDuringFs
                            && resumedNotPaused && deferredProbeRanOnResume
                            && manualPaused && noProbeDuringManualHide;

                        // 5f. V-16 AGY 任务浮层 Measure 缓存 + ScaleTransform.ScaleX 零 Width/Clip 抖动
                        var baseNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        var taskStep1 = new AgyRunningTaskInfo(
                            "#V16_1",
                            "Generating",
                            TimeSpan.FromSeconds(12),
                            "Gemini 4 Neon (XHigh)",
                            Context: new AgyContextWindowSnapshot(200_000, 1_000_000, [], baseNow),
                            Checklist: new AgyTaskChecklistProgress(1, 1, 3, 0, 0, 5, 1));
                        var taskStep4 = taskStep1 with
                        {
                            Elapsed = TimeSpan.FromSeconds(13),
                            Checklist = new AgyTaskChecklistProgress(4, 1, 0, 0, 0, 5, 2),
                        };

                        win.SetActivityForTest(new IslandActivity
                        {
                            Id = "agy-quota:v16",
                            ProviderId = AgyQuotaProvider.ProviderKey,
                            Priority = ActivityPriority.High,
                            Glyph = "\uE9D9",
                            Title = "Gemini 4 Neon",
                            Subtitle = "95%",
                            WantsMainSlot = true,
                        }, agyRunningOverride: true, agyRunningCountOverride: 1);
                        StepUntilRest(win);

                        win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: [taskStep1]);
                        win.UpdateLayout();
                        // 先推进两帧让弹簧彻底归稳（气泡中心、岛高恒定）
                        for (var f = 0; f < 4; f++) win.StepRenderFrameForTest(0.016);

                        // 触发目标进度变化 1/5 -> 4/5，让 StepAgyTaskSheen 在接下来的 120 帧内持续做进度平滑与扫光动画
                        win.RefreshAgyTasksPopoverForTest([taskStep4]);
                        win.StepRenderFrameForTest(0.016); // 先消化版本变更后的 1 次 Measure

                        var measureBefore = win.AgyTasksPopoverMeasureCountForTest;
                        var posComputeBefore = win.AgyTasksPopoverPositionComputeCountForTest;
                        var clipRebuildsBefore = win.AgyTaskFillClipRebuildCountForTest;
                        var scaleBefore = win.GetAgyTaskRowProgressScaleXForTest(0);
                        var widthBefore = win.GetAgyTaskRowProgressWidthForTest(0);

                        for (var frame = 0; frame < 120; frame++)
                            win.StepRenderFrameForTest(0.016);

                        var measureAfter = win.AgyTasksPopoverMeasureCountForTest;
                        var posComputeAfter = win.AgyTasksPopoverPositionComputeCountForTest;
                        var clipRebuildsAfter = win.AgyTaskFillClipRebuildCountForTest;
                        var scaleAfter = win.GetAgyTaskRowProgressScaleXForTest(0);
                        var widthAfter = win.GetAgyTaskRowProgressWidthForTest(0);

                        // 内容确实改变（新增第 2 行）后，版本号递增并正确触发新一次 Measure
                        var task2 = taskStep4 with { TaskKey = "#V16_2", ModelName = "Claude Opus 5.5" };
                        win.RefreshAgyTasksPopoverForTest([taskStep4, task2]);
                        win.StepRenderFrameForTest(0.016);
                        var measureAfterContentChange = win.AgyTasksPopoverMeasureCountForTest;
                        win.UpdateLayout();

                        // 验证行上依然保有冻结圆角 Clip (r=6.0)
                        var hasFrozenRoundedClip = win.AgyTasksPopoverRows.Children.Count > 0
                            && HasFrozenRoundedClip(win.AgyTasksPopoverRows.Children[0], expectedRadius: 6.0);

                        v16CacheAndSheenOk = measureBefore >= 1
                            && measureAfter == measureBefore
                            && posComputeAfter == posComputeBefore
                            && clipRebuildsAfter == clipRebuildsBefore
                            && double.IsNaN(widthBefore) && double.IsNaN(widthAfter)
                            && scaleAfter > scaleBefore + 0.3
                            && measureAfterContentChange == measureAfter + 1
                            && hasFrozenRoundedClip;

                        win.CloseAgyTasksPopoverForTest(animate: false);

                        staDiag = $"v03Ptr={v03PointerOk}(vis={visibleInside},susp={suspendedPointerFalse},hid={hiddenPointerFalse}), "
                            + $"v03Timers={v03TimersOk}(dot={dotTimerArmed},col={collapseTimerArmed},tb={toolbarTimerArmed},pwr={powerTimerArmed},sh={shelfTimersArmed},stop={allStoppedOnSuspend}), "
                            + $"v03ShPwr={v03ShelfGuardAndPowerOk}(pwrRes={powerResumedOk},noRearm={noRearmWhenShelfNull}), "
                            + $"seam1Ev={seam1EventOk}(cnt={suspensionEvents.Count}), "
                            + $"seam2={seam2HealthPausedOk}(act={activeNotPaused},bg={bgEx is null}/{bgReadVisible}/{bgReadFs},fs={fsPaused}/{noProbeDuringFs},res={resumedNotPaused}/{deferredProbeRanOnResume},man={manualPaused}/{noProbeDuringManualHide}), "
                            + $"v16={v16CacheAndSheenOk}(meas={measureBefore}->{measureAfter}->{measureAfterContentChange}, pos={posComputeBefore}->{posComputeAfter}, clip={clipRebuildsBefore}->{clipRebuildsAfter}, w={widthBefore}/{widthAfter}, sc={scaleBefore:F2}->{scaleAfter:F2}, r6={hasFrozenRoundedClip})";
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                catch (Exception ex)
                {
                    staErr = ex.ToString();
                }
                finally
                {
                    MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                    Loc.SetLanguage(prevLang, notify: false);
                    try { Directory.Delete(tempShelfDir, recursive: true); } catch { }
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            if (!sta.Join(20_000))
                staErr = "STA 测试线程超时";

            Check("V-03 (指针)：窗口隐藏或渲染挂起时 PointerStillInside 与 IsCursorInsideCurrentDotHoverBounds 立即返回 false",
                staErr is null && v03PointerOk,
                staErr ?? staDiag);
            Check("V-03 (停表)：SetRenderingSuspended(true) 一次性停掉 7 个交互定时器与惯性滚动（0% 空闲 CPU）",
                staErr is null && v03TimersOk,
                staErr ?? staDiag);
            Check("V-03 (恢复与防重装)：恢复挂起后重同步 _powerPeekTimer，且无 Shelf 时 OnShelfIdleTimeout 绝不自重启",
                staErr is null && v03ShelfGuardAndPowerOk,
                staErr ?? staDiag);
            Check("Seam-1 (事件)：IslandWindow.VisualSuspensionChanged 在挂起/恢复时准确触发供 App 接线",
                staErr is null && seam1EventOk,
                staErr ?? staDiag);
            Check("Seam-2 (IslandWindow)：IsDesktopPausedForHealth 覆盖全屏隐藏/ManualHide/!IsVisible 且线程安全，隐藏期阻断误报探针",
                staErr is null && seam2HealthPausedOk,
                staErr ?? staDiag);
            Check("V-16：120 帧 AGY 任务浮层渲染 0 次重复 Measure/重排、0 次 Clip 重建、ScaleX 平滑驱动进度且保留冻结圆角 Clip",
                staErr is null && v16CacheAndSheenOk,
                staErr ?? staDiag);
        }

        Console.WriteLine($"结果：{pass} 通过，{fail} 失败");
        return fail == 0;
    }

    private static bool HasFrozenRoundedClip(DependencyObject root, double expectedRadius)
    {
        if (root is UIElement ue
            && ue.Clip is RectangleGeometry rg
            && rg.IsFrozen
            && Math.Abs(rg.RadiusX - expectedRadius) < 0.01
            && Math.Abs(rg.RadiusY - expectedRadius) < 0.01
            && rg.Rect.Width > 0.0
            && rg.Rect.Height > 0.0)
        {
            return true;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (HasFrozenRoundedClip(VisualTreeHelper.GetChild(root, i), expectedRadius))
                return true;
        }
        return false;
    }

    private static void StepUntilRest(IslandWindow win, int maxFrames = 180)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
            win.StepRenderFrameForTest(0.016);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                action();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(15_000))
            throw new TimeoutException("STA test thread timed out.");
        if (failure is not null)
            throw new InvalidOperationException("STA test thread failed.", failure);
    }

    private static void FlushUi()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                onDispose();
        }
    }
}
