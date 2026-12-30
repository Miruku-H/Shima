using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Rendering;

namespace Shima.Tests;

/// <summary>
/// Running tasks 浮层内部 120fps 流体动画与右侧 (N) 旋转球圆心数字滚动回归自检：
/// 覆盖上下换位 FLIP（0 重建/0 粒子重随/ZIndex 分层）、新增与移除行（含容器平滑伸缩与防裁切）、
/// 退场中途同 Key 复活 C0 连续性、阶段/Hover↔Pinned 微弹、上下文液柱平滑、宽度自适应、
/// 超 6 项平滑展开折叠、浮层展开时不因新模型横幅被强关、AgySplitSpinner 数字垂直滚动及 ReducedMotion 0% CPU。
/// </summary>
public sealed class AgyTaskPopoverMotionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(AgyTaskPopoverMotionTests), () => Run(), output);

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== Running tasks 浮层内部 120fps 列表动效与 (N) 数字滚动自检 ===");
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
                Console.WriteLine($"  ✗ {name} —— {detail}");
            }
        }

        if (!string.IsNullOrWhiteSpace(shotDir))
            Directory.CreateDirectory(shotDir);

        var staOk = RunSta(() =>
        {
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            var prevClock = ModelTierFxClock.OverrideElapsedSecondsForTest;
            var win = new IslandWindow();
            try
            {
                MotionPreferences.ReducedMotionOverrideForTest = false;
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92;
                Loc.SetLanguage(UiLanguage.En, notify: false);

                win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                win.ShowActivated = false;
                win.Show();

                var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                AgyContextWindowSnapshot Ctx(double frac)
                {
                    const long max = 512_000L;
                    var used = (long)Math.Round(max * frac);
                    return new AgyContextWindowSnapshot(
                        used,
                        max,
                        [new AgyContextCategorySlice(AgyContextCategoryKind.ChatMessages, false, used)],
                        nowMs)
                    { IsProviderReported = true };
                }

                var taskNeon = new AgyRunningTaskInfo("#m-neon", "Tool", TimeSpan.FromSeconds(64), "Gemini 4 Neon (XHigh)", Ctx(0.84));
                var taskHigh = new AgyRunningTaskInfo("codex:#m-high", "Running", TimeSpan.FromSeconds(128), "GPT-6.3 Astra (High)", Ctx(0.21));
                var taskUltra = new AgyRunningTaskInfo("codex:#m-ultra", "Running", TimeSpan.FromSeconds(134), "GPT-6.3 Astra (Ultra)", Ctx(0.17));
                var taskPersist = new AgyRunningTaskInfo("codex:#m-persist", "Thinking", TimeSpan.FromSeconds(15), "GPT-6.3 Astra (Persistent)", Ctx(0.36));

                // 准备基线：主胶囊 + 右侧 (3) 旋转球 + 展开 3 行任务浮层
                win.SetActivityForTest(new IslandActivity
                {
                    Id = "agy-quota:motion",
                    ProviderId = AgyQuotaProvider.ProviderKey,
                    Priority = ActivityPriority.High,
                    Glyph = "\uE9D9",
                    Title = "GNeon · XHigh",
                    Subtitle = "G 5h 98% · 4h 55m",
                    AccentColor = Color.FromRgb(0x34, 0xC7, 0x59),
                    WantsMainSlot = true,
                }, agyRunningOverride: true, agyRunningCountOverride: 3);
                win.OpenAgyTasksPopoverForTest(pinnedByClick: false, animate: false, overrideTasks: [taskNeon, taskHigh, taskUltra]);
                StepFrames(win, 20);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);

                var framesForSheet = new List<(string Label, BitmapSource Image)>();
                var rootGrid = (FrameworkElement)win.Content;
                if (!string.IsNullOrWhiteSpace(shotDir))
                    framesForSheet.Add(("1. Initial 3 tasks (XHigh / High / Ultra)", CapturePopoverArea(rootGrid, win)));

                // --- 1. 上下换位（FLIP）：[Neon, High, Ultra] -> [Ultra, Neon, High] ---
                var rebuildsBefore = win.AgyTaskRowRebuildCount;
                var neonFxBefore = win.GetAgyTaskRowFxLayerByKeyForTest(taskNeon.TaskKey);
                var ultraFxBefore = win.GetAgyTaskRowFxLayerByKeyForTest(taskUltra.TaskKey);
                var neonSeedsBefore = neonFxBefore?.SeedCountForTest ?? -1;
                var ultraSeedsBefore = ultraFxBefore?.SeedCountForTest ?? -1;
                var ultraYBefore = win.GetAgyTaskRowRenderYForTest(taskUltra.TaskKey);
                var neonYBefore = win.GetAgyTaskRowRenderYForTest(taskNeon.TaskKey);

                win.RefreshAgyTasksPopoverForTest([taskUltra, taskNeon, taskHigh]);
                var reorderAnimatingStart = win.IsAgyTaskPopoverListAnimating;
                var ultraZ = win.GetAgyTaskRowZIndexForTest(taskUltra.TaskKey);
                var neonZ = win.GetAgyTaskRowZIndexForTest(taskNeon.TaskKey);
                StepFrames(win, 5); // ~80ms 中段帧
                var ultraYMid = win.GetAgyTaskRowRenderYForTest(taskUltra.TaskKey);
                var neonYMid = win.GetAgyTaskRowRenderYForTest(taskNeon.TaskKey);
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    win.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);
                    framesForSheet.Add(("2. Mid-Reorder FLIP (~80ms: Ultra gliding up over Neon)", CapturePopoverArea(rootGrid, win)));
                }

                StepFrames(win, 55);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                var ultraYEnd = win.GetAgyTaskRowRenderYForTest(taskUltra.TaskKey);
                var neonYEnd = win.GetAgyTaskRowRenderYForTest(taskNeon.TaskKey);
                var neonFxAfter = win.GetAgyTaskRowFxLayerByKeyForTest(taskNeon.TaskKey);
                var ultraFxAfter = win.GetAgyTaskRowFxLayerByKeyForTest(taskUltra.TaskKey);

                var reorderOk = win.AgyTaskRowRebuildCount == rebuildsBefore
                    && ReferenceEquals(neonFxBefore, neonFxAfter)
                    && ReferenceEquals(ultraFxBefore, ultraFxAfter)
                    && neonFxAfter?.SeedCountForTest == neonSeedsBefore
                    && ultraFxAfter?.SeedCountForTest == ultraSeedsBefore
                    && reorderAnimatingStart
                    && ultraZ > neonZ
                    && ultraYMid < ultraYBefore - 4.0 && ultraYMid > ultraYEnd + 2.0
                    && neonYMid > neonYBefore + 2.0 && neonYMid < neonYEnd - 1.0
                    && Math.Abs(ultraYEnd - AgyTaskRowsPanel.FirstRowTopMargin) < 0.6
                    && neonYEnd > ultraYEnd + 20.0
                    && !win.IsAgyTaskPopoverListAnimating;

                Check(
                    "上下换位（FLIP）：零重建、粒子池零重随、上升行 ZIndex 置顶、中帧平滑穿行并精准落位",
                    reorderOk,
                    $"rebuilds={win.AgyTaskRowRebuildCount}/{rebuildsBefore}, ref={ReferenceEquals(ultraFxBefore, ultraFxAfter)}, seeds={ultraFxAfter?.SeedCountForTest}/{ultraSeedsBefore}, z={ultraZ}/{neonZ}, ultraY={ultraYBefore:F1}->{ultraYMid:F1}->{ultraYEnd:F1}, neonY={neonYBefore:F1}->{neonYMid:F1}->{neonYEnd:F1}, animEnd={win.IsAgyTaskPopoverListAnimating}");

                // --- 2. 新增任务（顶部插入 Persist）：3 行 -> 4 行，容器高度平滑伸展、新行渐显微缩滑入、窗口预撑高防裁切 ---
                var hBeforeAdd = win.CurrentAgyTaskListHeightForTest;
                win.RefreshAgyTasksPopoverForTest([taskPersist, taskUltra, taskNeon, taskHigh]);
                var addOpStart = win.GetAgyTaskRowOpacityForTest(taskPersist.TaskKey);
                var addScaleStart = win.GetAgyTaskRowScaleForTest(taskPersist.TaskKey);
                var addAnimatingStart = win.IsAgyTaskPopoverListAnimating;
                StepFrames(win, 5);
                var hMidAdd = win.CurrentAgyTaskListHeightForTest;
                var addOpMid = win.GetAgyTaskRowOpacityForTest(taskPersist.TaskKey);
                var addScaleMid = win.GetAgyTaskRowScaleForTest(taskPersist.TaskKey);
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    win.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);
                    framesForSheet.Add(("3. Mid-Add (~80ms: Persist inserting at top, border expanding 3->4)", CapturePopoverArea(rootGrid, win)));
                }

                StepFrames(win, 55);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                var hEndAdd = win.CurrentAgyTaskListHeightForTest;
                var addOpEnd = win.GetAgyTaskRowOpacityForTest(taskPersist.TaskKey);
                var addScaleEnd = win.GetAgyTaskRowScaleForTest(taskPersist.TaskKey);

                var addOk = win.AgyTaskRowRebuildCount == rebuildsBefore
                    && addAnimatingStart
                    && addOpStart <= 0.05 && addScaleStart < 0.96
                    && hMidAdd > hBeforeAdd + 2.0 && hMidAdd < hEndAdd - 1.5
                    && addOpMid > 0.20 && addScaleMid > addScaleStart && addScaleMid < 1.0
                    && hEndAdd > hBeforeAdd + 20.0
                    && Math.Abs(addOpEnd - 1.0) < 0.01
                    && Math.Abs(addScaleEnd - 1.0) < 0.01
                    && !win.IsAgyTaskPopoverListAnimating;

                Check(
                    "新增任务（3→4 行）：容器高度平滑撑展、新行微缩渐显滑入、原行下移且零重建",
                    addOk,
                    $"rebuilds={win.AgyTaskRowRebuildCount}/{rebuildsBefore}, h={hBeforeAdd:F1}->{hMidAdd:F1}->{hEndAdd:F1}, op={addOpStart:F2}->{addOpMid:F2}->{addOpEnd:F2}, sc={addScaleStart:F3}->{addScaleMid:F3}->{addScaleEnd:F3}");

                // --- 3. 减少任务（移除底部 High & 顶部 Persist）：退场淡出缩回、剩余行补位、容器收缩并在退场后清零视觉树 ---
                var hBeforeRemove = win.CurrentAgyTaskListHeightForTest;
                win.RefreshAgyTasksPopoverForTest([taskUltra, taskNeon]);
                var exitingAtStart = win.AgyTaskExitingRowCountForTest;
                var exitingZ = win.GetAgyTaskRowZIndexForTest(taskHigh.TaskKey);
                StepFrames(win, 4);
                var hMidRemove = win.CurrentAgyTaskListHeightForTest;
                var highOpMid = win.GetAgyTaskRowOpacityForTest(taskHigh.TaskKey);
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    win.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);
                    framesForSheet.Add(("4. Mid-Remove (~64ms: Persist & High fading out, border contracting 4->2)", CapturePopoverArea(rootGrid, win)));
                }

                StepFrames(win, 60);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                var hEndRemove = win.CurrentAgyTaskListHeightForTest;
                var exitingAtEnd = win.AgyTaskExitingRowCountForTest;
                var childCountAfterRemove = win.AgyTasksPopoverRows.Children.Count;

                var removeOk = win.AgyTaskRowRebuildCount == rebuildsBefore
                    && exitingAtStart == 2
                    && exitingZ == 0
                    && hMidRemove < hBeforeRemove - 4.0 && hMidRemove > hEndRemove + 2.0
                    && highOpMid > 0.02 && highOpMid < 0.92
                    && exitingAtEnd == 0
                    && childCountAfterRemove == 2
                    && hEndRemove < hBeforeRemove - 45.0
                    && !win.IsAgyTaskPopoverListAnimating;

                Check(
                    "减少任务（4→2 行）：退场行降层平滑淡出后摘除、剩余行上滑补位、外框高度平滑回缩",
                    removeOk,
                    $"exit={exitingAtStart}->{exitingAtEnd}, z={exitingZ}, h={hBeforeRemove:F1}->{hMidRemove:F1}->{hEndRemove:F1}, opMid={highOpMid:F2}, children={childCountAfterRemove}");

                // --- 4. 退场中途同 Key 复活：C0 连续无跳变、原 FxLayer 保留、平滑回升至 1.0 ---
                var ultraFxPreExit = win.GetAgyTaskRowFxLayerByKeyForTest(taskUltra.TaskKey);
                win.RefreshAgyTasksPopoverForTest([taskNeon]); // Ultra 开始退场
                StepFrames(win, 3);
                var ultraOpExiting = win.GetAgyTaskRowOpacityForTest(taskUltra.TaskKey);
                var ultraYExiting = win.GetAgyTaskRowRenderYForTest(taskUltra.TaskKey);
                win.RefreshAgyTasksPopoverForTest([taskNeon, taskUltra]); // 退场中途同 Key 回归并落在第 2 行
                var ultraYAtResurrect = win.GetAgyTaskRowRenderYForTest(taskUltra.TaskKey);
                var ultraFxResurrected = win.GetAgyTaskRowFxLayerByKeyForTest(taskUltra.TaskKey);
                StepFrames(win, 55);
                var ultraOpResurrected = win.GetAgyTaskRowOpacityForTest(taskUltra.TaskKey);
                var resurrectOk = ReferenceEquals(ultraFxPreExit, ultraFxResurrected)
                    && ultraOpExiting > 0.05 && ultraOpExiting < 0.95
                    && Math.Abs(ultraYAtResurrect - ultraYExiting) < 0.6
                    && Math.Abs(ultraOpResurrected - 1.0) < 0.01
                    && win.AgyTaskExitingRowCountForTest == 0;

                Check(
                    "退场中途复活：保留原行实例、纵坐标 C0 连续无跳变、透明度平滑回升至 1.0",
                    resurrectOk,
                    $"ref={ReferenceEquals(ultraFxPreExit, ultraFxResurrected)}, opExit={ultraOpExiting:F2}->{ultraOpResurrected:F2}, y={ultraYExiting:F2}->{ultraYAtResurrect:F2}");

                // --- 5. 微动效：阶段徽章切换微弹、Hover↔Pinned 微弹、上下文液柱平滑涨落、宽度自适应、超 6 项平滑展开/折叠 ---
                var tubeBefore = win.GetAgyTaskRowContextTubeHeightForTest(taskUltra.TaskKey);
                var ultraUpdated = taskUltra with { Phase = "Tool", Context = Ctx(0.82) };
                win.RefreshAgyTasksPopoverForTest([taskNeon, ultraUpdated]);
                var phaseScaleStart = win.GetAgyTaskRowPhaseScaleForTest(taskUltra.TaskKey);
                StepFrames(win, 4);
                var tubeMid = win.GetAgyTaskRowContextTubeHeightForTest(taskUltra.TaskKey);
                var phaseScaleMid = win.GetAgyTaskRowPhaseScaleForTest(taskUltra.TaskKey);
                StepFrames(win, 55);
                var tubeEnd = win.GetAgyTaskRowContextTubeHeightForTest(taskUltra.TaskKey);
                var phaseScaleEnd = win.GetAgyTaskRowPhaseScaleForTest(taskUltra.TaskKey);

                // Hover -> Pinned 切换微弹
                win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: true);
                var pinScaleStart = win.CurrentAgyTasksPopoverPinBadgeScaleForTest;
                StepFrames(win, 45);
                var pinScaleEnd = win.CurrentAgyTasksPopoverPinBadgeScaleForTest;

                // 6 -> 7 -> 6 超项提示平滑显现/收起
                var sevenTasks = new AgyRunningTaskInfo[7];
                for (var idx = 0; idx < 7; idx++)
                    sevenTasks[idx] = new AgyRunningTaskInfo($"#m-bulk-{idx}", "Running", TimeSpan.FromSeconds(10 + idx), $"Gemini 4 Neon (High)", Ctx(0.25));
                win.RefreshAgyTasksPopoverForTest(sevenTasks);
                StepFrames(win, 4);
                var moreOpMidShow = win.CurrentAgyTasksPopoverMoreOpacityForTest;
                StepFrames(win, 50);
                var moreOpEndShow = win.CurrentAgyTasksPopoverMoreOpacityForTest;
                win.RefreshAgyTasksPopoverForTest(sevenTasks[..6]);
                StepFrames(win, 4);
                var moreOpMidHide = win.CurrentAgyTasksPopoverMoreOpacityForTest;
                StepFrames(win, 50);
                var moreCollapsedEnd = win.AgyTasksPopoverMoreText.Visibility == Visibility.Collapsed;

                var microOk = phaseScaleStart < 0.92 && phaseScaleMid > phaseScaleStart && Math.Abs(phaseScaleEnd - 1.0) < 0.01
                    && tubeMid > tubeBefore + 0.8 && tubeMid < tubeEnd - 0.5 && tubeEnd > tubeBefore + 5.0
                    && pinScaleStart < 0.92 && Math.Abs(pinScaleEnd - 1.0) < 0.01
                    && moreOpMidShow > 0.05 && moreOpMidShow < 0.98 && Math.Abs(moreOpEndShow - 1.0) < 0.01
                    && moreOpMidHide < 0.95 && moreCollapsedEnd;

                Check(
                    "细节微动效：阶段徽章微弹、Hover↔Pinned 徽章微弹、上下文液柱平滑、超 6 项折叠展开",
                    microOk,
                    $"phaseSc={phaseScaleStart:F2}->{phaseScaleMid:F2}->{phaseScaleEnd:F2}, tube={tubeBefore:F1}->{tubeMid:F1}->{tubeEnd:F1}, pinSc={pinScaleStart:F2}->{pinScaleEnd:F2}, more={moreOpMidShow:F2}->{moreOpEndShow:F2}/{moreOpMidHide:F2}/col={moreCollapsedEnd}");

                // --- 6. 浮层展开期新模型加入不弹横幅强关浮层（留住用户正在看的列表并丝滑插行） ---
                var agySnapInitial = AgyQuotaProvider.CreateDemoSnapshot(nowMs) with
                {
                    Running = [new AgyRunningConversation("c-1", "Gemini 4 Neon (XHigh)", "G4 Neon · XHigh", "gemini", "tool")],
                    RunningTasks = [taskNeon],
                };
                win.ApplyAgySnapshotForBannerTest(agySnapInitial, isRunning: true);
                win.ExpireAgyBannerForTest();
                StepFrames(win, 60);
                win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: [taskNeon]);
                StepFrames(win, 10);

                var taskClaude = new AgyRunningTaskInfo("#m-claude", "Generating", TimeSpan.FromSeconds(5), "Claude Opus 5.5", Ctx(0.30));
                var agySnapWithNewModel = agySnapInitial with
                {
                    Running =
                    [
                        new AgyRunningConversation("c-1", "Gemini 4 Neon (XHigh)", "G4 Neon · XHigh", "gemini", "tool"),
                        new AgyRunningConversation("c-2", "Claude Opus 5.5", "Opus 5.5", "3p", "generating"),
                    ],
                    RunningTasks = [taskNeon, taskClaude],
                };
                win.SetAgyRunningTasksOverrideForTest([taskNeon, taskClaude]);
                win.ApplyAgySnapshotForBannerTest(agySnapWithNewModel, isRunning: true);
                var stayedOpenWithNewModel = win.IsAgyTasksPopoverOpen
                    && !win.IsAgyBannerActive
                    && win.AgyTasksPopoverRows.Children.Count == 2;

                Check(
                    "展开保护：查看任务浮层期间新模型加入不弹横幅强关浮层，直接在列表内插入",
                    stayedOpenWithNewModel,
                    $"open={win.IsAgyTasksPopoverOpen}, banner={win.IsAgyBannerActive}, rows={win.AgyTasksPopoverRows.Children.Count}");

                // --- 7. 右侧 (N) 旋转球圆心数字垂直滚动（2→3→2→1→2）与 2× 离屏渲染验证 ---
                var spinner = new AgySplitSpinner();
                spinner.SetSpinning(true);
                spinner.SetRunningCount(2);
                for (var f = 0; f < 40 && spinner.IsCountTransitionAnimating; f++) spinner.Step(0.016);

                spinner.SetRunningCount(3);
                var rollStart = spinner.IsCountTransitionAnimating && spinner.CountTransitionProgressForTest <= 0.05;
                for (var f = 0; f < 5; f++) spinner.Step(0.016);
                var rollMid = spinner.IsCountTransitionAnimating
                    && spinner.CountTransitionProgressForTest > 0.15
                    && spinner.CountTransitionProgressForTest < 0.95;

                // 2× 离屏实绘中段帧验证非空渲染且零异常
                spinner.Measure(new Size(AgySplitSpinner.CanvasSize, AgySplitSpinner.CanvasSize));
                spinner.Arrange(new Rect(0, 0, AgySplitSpinner.CanvasSize, AgySplitSpinner.CanvasSize));
                var spinnerRtb = new RenderTargetBitmap(48, 48, 192, 192, PixelFormats.Pbgra32);
                spinnerRtb.Render(spinner);
                var spinPixels = new byte[48 * 48 * 4];
                spinnerRtb.CopyPixels(spinPixels, 48 * 4, 0);
                var nonEmptySpinPx = 0;
                for (var pIdx = 3; pIdx < spinPixels.Length; pIdx += 4)
                    if (spinPixels[pIdx] > 40) nonEmptySpinPx++;

                for (var f = 0; f < 60 && spinner.IsCountTransitionAnimating; f++) spinner.Step(0.016);
                var rollSettled = !spinner.IsCountTransitionAnimating && spinner.CountDisplayText == "3";

                spinner.SetRunningCount(1); // 3 -> 1（数字向下滚出隐藏）
                var rollOutStart = spinner.IsCountTransitionAnimating;
                for (var f = 0; f < 60 && spinner.IsCountTransitionAnimating; f++) spinner.Step(0.016);
                var rollOutSettled = !spinner.IsCountTransitionAnimating && spinner.CountDisplayText == string.Empty;

                Check(
                    "AgySplitSpinner 圆心计数垂直滚动：2→3 上滚、3→1 滚出、2× 实绘非空且停稳归零",
                    rollStart && rollMid && nonEmptySpinPx > 80 && rollSettled && rollOutStart && rollOutSettled,
                    $"start={rollStart}, mid={rollMid}, px={nonEmptySpinPx}, end={rollSettled}, out={rollOutStart}/{rollOutSettled}");

                // --- 8. 减弱动态模式（ReducedMotion）直达终态与关闭后 0% 空闲 CPU ---
                MotionPreferences.ReducedMotionOverrideForTest = true;
                win.OnReducedMotionChanged();
                win.RefreshAgyTasksPopoverForTest([taskUltra, taskHigh, taskNeon]);
                var reducedSnapped = !win.IsAgyTaskPopoverListAnimating
                    && win.AgyTaskExitingRowCountForTest == 0
                    && Math.Abs(win.GetAgyTaskRowOpacityForTest(taskUltra.TaskKey) - 1.0) < 0.001;

                spinner.SetRunningCount(4);
                var spinnerReducedSnapped = !spinner.IsCountTransitionAnimating && spinner.CountDisplayText == "4";

                win.CloseAgyTasksPopoverForTest(animate: true);
                win.SetAgyRunningForTest(false);
                StepFrames(win, 40);
                var idleZeroCpu = !win.IsAgyTaskPopoverListAnimating && !win.IsRenderHooked;

                Check(
                    "减弱动态与空闲 0% CPU：列表换位/增删与数字滚动直达终态，停机后彻底摘除渲染循环",
                    reducedSnapped && spinnerReducedSnapped && idleZeroCpu,
                    $"reduced={reducedSnapped}, spinReduced={spinnerReducedSnapped}, idle0Cpu={idleZeroCpu}(hook={win.IsRenderHooked})");

                // 补采一张浅色自适应主题中帧与终态帧拼入 2× 视觉验收总表
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    MotionPreferences.ReducedMotionOverrideForTest = false;
                    win.OnReducedMotionChanged();
                    win.SetLightSurfaceForTest(true, immediate: true);
                    win.SetActivityForTest(new IslandActivity
                    {
                        Id = "agy-quota:motion-light",
                        ProviderId = AgyQuotaProvider.ProviderKey,
                        Priority = ActivityPriority.High,
                        Glyph = "\uE9D9",
                        Title = "GPT-6.3 Astra · Ultra",
                        Subtitle = "5h 86% · 4h 20m",
                        AccentColor = Color.FromRgb(0x34, 0xC7, 0x59),
                        WantsMainSlot = true,
                    }, agyRunningOverride: true, agyRunningCountOverride: 3);
                    win.OpenAgyTasksPopoverForTest(pinnedByClick: false, animate: false, overrideTasks: [taskNeon, taskHigh, taskUltra]);
                    StepFrames(win, 20);
                    win.RefreshAgyTasksPopoverForTest([taskUltra, taskPersist, taskNeon, taskHigh]);
                    StepFrames(win, 5);
                    win.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);
                    framesForSheet.Add(("5. Adaptive Light Mid-Transition (Reorder + Add 3->4)", CapturePopoverArea(rootGrid, win)));

                    StepFrames(win, 55);
                    win.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);
                    framesForSheet.Add(("6. Adaptive Light Settled (4 rows, zero clip)", CapturePopoverArea(rootGrid, win)));

                    var sheetPath = Path.Combine(shotDir, "wpf-task-popover-motion-keyframes.png");
                    SaveKeyframeSheet(sheetPath, framesForSheet);
                    Check("2× 真实 WPF 动效关键帧图导出", File.Exists(sheetPath) && new FileInfo(sheetPath).Length > 20_000, sheetPath);
                }

                return fail == 0;
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                ModelTierFxClock.OverrideElapsedSecondsForTest = prevClock;
                win.Close();
            }
        });

        Console.WriteLine($"  汇总：{pass}/{pass + fail} 通过");
        return staOk && fail == 0;
    }

    private static BitmapSource CapturePopoverArea(FrameworkElement rootGrid, IslandWindow win)
    {
        const double scale = 2.0;
        var fullH = Math.Max(260.0, Math.Ceiling(win.Height));
        var rtb = new RenderTargetBitmap(
            (int)Math.Ceiling(880.0 * scale),
            (int)Math.Ceiling(fullH * scale),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        rtb.Render(rootGrid);

        var crop = new Rect(320, 0, 480, Math.Min(fullH, 235));
        var x = Math.Clamp((int)Math.Floor(crop.X * scale), 0, rtb.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Floor(crop.Y * scale), 0, rtb.PixelHeight - 1);
        var w = Math.Clamp((int)Math.Ceiling(crop.Width * scale), 1, rtb.PixelWidth - x);
        var h = Math.Clamp((int)Math.Ceiling(crop.Height * scale), 1, rtb.PixelHeight - y);
        var cropped = new CroppedBitmap(rtb, new Int32Rect(x, y, w, h));
        cropped.Freeze();
        return cropped;
    }

    private static void SaveKeyframeSheet(string outPath, IReadOnlyList<(string Label, BitmapSource Image)> panels)
    {
        const double scale = 2.0;
        const double pad = 22.0;
        const double headerH = 44.0;
        const double colW = 480.0;
        const double gap = 18.0;
        const double cellH = 266.0;
        const int cols = 2;
        var rows = (int)Math.Ceiling(panels.Count / (double)cols);

        var sheetW = (pad * 2) + (cols * colW) + ((cols - 1) * gap);
        var sheetH = (pad * 2) + headerH + (rows * cellH) + ((rows - 1) * gap);

        var titleFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var bodyFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(
                new LinearGradientBrush(Color.FromRgb(0x16, 0x1A, 0x24), Color.FromRgb(0x0D, 0x10, 0x17), 90.0),
                null,
                new Rect(0, 0, sheetW, sheetH));

            var tFt = new FormattedText(
                "Shima Running tasks Popover — 120fps FLIP Reorder / Add / Remove Motion Keyframes (2x Real WPF)",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                titleFace,
                14.5,
                Brushes.White,
                scale);
            dc.DrawText(tFt, new Point(pad, pad));

            for (var i = 0; i < panels.Count; i++)
            {
                var r = i / cols;
                var c = i % cols;
                var x = pad + (c * (colW + gap));
                var y = pad + headerH + (r * (cellH + gap));
                var isLightPanel = i >= 4;
                var cardBg = isLightPanel
                    ? new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xF0))
                    : new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                var labelFg = isLightPanel
                    ? new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B))
                    : new SolidColorBrush(Color.FromArgb(0xCC, 0xE2, 0xE8, 0xF0));

                dc.DrawRoundedRectangle(cardBg, null, new Rect(x, y, colW, cellH), 12, 12);
                var lFt = new FormattedText(panels[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 10.5, labelFg, scale);
                dc.DrawText(lFt, new Point(x + 12, y + 8));

                var img = panels[i].Image;
                var imgW = img.PixelWidth / scale;
                var imgH = img.PixelHeight / scale;
                dc.DrawImage(img, new Rect(x, y + 28, Math.Min(colW, imgW), Math.Min(cellH - 30, imgH)));
            }
        }

        var rtb = new RenderTargetBitmap(
            (int)Math.Ceiling(sheetW * scale),
            (int)Math.Ceiling(sheetH * scale),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }

    private static void StepFrames(IslandWindow win, int frames)
    {
        for (var i = 0; i < frames; i++)
            win.StepRenderFrameForTest(0.016);
    }

    private static void FlushUi(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static bool RunSta(Func<bool> body)
    {
        var result = false;
        Exception? error = null;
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
                result = body();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(45));
        if (error is not null)
        {
            Console.WriteLine($"  ✗ STA 异常：{error}");
            return false;
        }
        return result;
    }
}
