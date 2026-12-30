using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Rendering;

namespace Shima.Tests;

public sealed class RrharilShowTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(RrharilShowTests), () => Run(), output);

    internal static bool Run(string? shotDir = null)
    {
        var passed = 0;
        var failed = 0;

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                passed++;
                Console.WriteLine($"  [PASS] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" ({detail})"));
            }
            else
            {
                failed++;
                Console.WriteLine($"  [FAIL] {name}" + (string.IsNullOrEmpty(detail) ? "" : $" ({detail})"));
            }
        }

        Console.WriteLine("=== RrharilShowTests (原创程序化五幕星棱演出 + 零第三方内嵌资源 + 展开徽章) ===");

        // 0. 严格核验零第三方 Rrharil 内嵌资源残留（Assets/Rrharil/{flick.png,phi.png,frames.bin} 已彻底移除）
        var resourceNames = typeof(RrharilAssets).Assembly.GetManifestResourceNames();
        var leakedResources = resourceNames
            .Where(n => n.Contains("Rrharil", StringComparison.OrdinalIgnoreCase)
                || n.Contains("flick.png", StringComparison.OrdinalIgnoreCase)
                || n.Contains("phi.png", StringComparison.OrdinalIgnoreCase)
                || n.Contains("frames.bin", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Check("程序集零 Assets/Rrharil 与 Shima.Rrharil.* 第三方内嵌位图/帧包资源残留",
            leakedResources.Length == 0,
            $"totalManifest={resourceNames.Length}, leaked=[{string.Join(",", leakedResources)}]");

        // 1. 全平台版本严格匹配与非游戏版排除
        var matchPositive =
            RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il", "Team Grimoire", "Rrhar'il", TimeSpan.FromSeconds(132.63))
            && RrharilTrackMatcher.IsPhigrosRrharil("Rrhar’il", "Team Grimoire", null, TimeSpan.FromSeconds(132.0))
            && RrharilTrackMatcher.IsPhigrosRrharil("[Official] Team Grimoire - Rrhar'il (game ver.)[from Phigros]", "YouTube Channel", null, TimeSpan.FromSeconds(133.0))
            && RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il (game ver.)", "Team Grimoire", "Phigros", null)
            && RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il [Phigros]", "Team Grimoire", null, null);

        var matchNegative =
            !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il", "Team Grimoire", "Rrhar'il", TimeSpan.FromSeconds(252.0))
            && !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il (Extended ver.)", "Team Grimoire", null, TimeSpan.FromSeconds(132.6))
            && !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il (Original)", "Team Grimoire", null, TimeSpan.FromSeconds(132.6))
            && !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il (Piano Cover)", "Team Grimoire", null, TimeSpan.FromSeconds(132.6))
            && !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il", "Team Grimoire", "Rrhar'il", null)
            && !RrharilTrackMatcher.IsPhigrosRrharil("Rrhar'il", "Random Artist", null, TimeSpan.FromSeconds(132.6))
            && !RrharilTrackMatcher.IsPhigrosRrharil("Igallta", "Se-U-Ra", "Phigros", TimeSpan.FromSeconds(132.6));

        Check("全平台版本匹配与原曲/加长版/翻唱严格排除", matchPositive && matchNegative,
            $"pos={matchPositive}, neg={matchNegative}");

        // 2. 五幕时间轴、右滑严格平行、原创时空光轮求值与 02:10.105 终章星棱精确卡点
        var fClock = RrharilTrackMatcher.EvaluateFrame(2.4);
        var fTitle = RrharilTrackMatcher.EvaluateFrame(7.2);
        var fAtMid = RrharilTrackMatcher.EvaluateFrame(9.1);
        var fPhrase = RrharilTrackMatcher.EvaluateFrame(15.5);
        var fNormal = RrharilTrackMatcher.EvaluateFrame(60.0);
        var fBeforeBell = RrharilTrackMatcher.EvaluateFrame(130.05);
        var fAtBell = RrharilTrackMatcher.EvaluateFrame(130.11);

        var slideParallel = true;
        for (var i = 0; i <= 50; i++)
        {
            var ts = RrharilChoreography.ExtendAtSeconds + (RrharilChoreography.ExtendDurationSeconds * (i / 50.0));
            var fs = RrharilTrackMatcher.EvaluateFrame(ts);
            if (Math.Abs(fs.PillHeight - 54.0) > 1e-4) slideParallel = false;
        }

        var beatPulseOk = RrharilTrackMatcher.EvaluateBeatScale(1.263 + 0.044) > RrharilTrackMatcher.EvaluateBeatScale(1.263) + 0.015;
        Span<RrharilChoreography.HorizonRayState> rays96 = stackalloc RrharilChoreography.HorizonRayState[RrharilChoreography.MaxOpeningHorizonRays];
        var rayCount96 = RrharilChoreography.EvaluateOpeningHorizons(96.0, rays96);
        var dial240 = RrharilChoreography.EvaluateChronoDial(240.0);
        var dial272 = RrharilChoreography.EvaluateChronoDial(272.0);
        var proceduralMathOk = rayCount96 == 3
            && dial240.Visible && dial272.Visible
            && dial272.SweepHandDeg > dial240.SweepHandDeg + 10.0;

        var phasesOk = fClock.Phase == RrharilPhase.Clock
            && fTitle.Phase == RrharilPhase.Title
            && fAtMid.Phase == RrharilPhase.At
            && fPhrase.Phase == RrharilPhase.Phrase && Math.Abs(fPhrase.PillWidth - 346.0) < 0.1 && Math.Abs(fPhrase.PillHeight - 74.0) < 0.1
            && fNormal.Phase == RrharilPhase.Normal && !fNormal.IsOverrideActive
            && fBeforeBell.Phase == RrharilPhase.Normal
            && fAtBell.Phase == RrharilPhase.Phi && Math.Abs(fAtBell.PillHeight - 59.0) < 0.1;

        Check("五幕时间轴、右滑恒高平行（54px 零波动）、原创光轮节拍步进与 02:10.105 终章星棱卡点",
            phasesOk && slideParallel && beatPulseOk && proceduralMathOk,
            $"phases={phasesOk}, parallel={slideParallel}, beat={beatPulseOk}, proc={proceduralMathOk}(rays96={rayCount96}, sweep={dial240.SweepHandDeg:F1}->{dial272.SweepHandDeg:F1})");

        // 2b. 听感时间轴口径统一（含耳机手动偏移、动画前瞻与管道自校准夹紧）+ 先发新曲时间轴不误杀 2 秒 + 已知时长首帧兜底
        {
            var rawPos = TimeSpan.FromSeconds(14.0);
            var audiblePos = Shima.Providers.MediaSessionProvider.ComputeAudibleTrackPosition(
                rawPos,
                sourceAppId: "cloudmusic.exe",
                offsetMs: -323,
                outputLatencyMs: 188,
                pipelineCalibrationDeltaMs: 40,
                genreTag: "NCM-1890892652");
            var lyricPos = Shima.Providers.MediaSessionProvider.ComputeLyricQueryPosition(
                rawPos,
                sourceAppId: "cloudmusic.exe",
                offsetMs: -323,
                outputLatencyMs: 188,
                pipelineCalibrationDeltaMs: 40,
                genreTag: "NCM-1890892652");
            var syncExactOk = Math.Abs((audiblePos - lyricPos).TotalMilliseconds) < 0.01
                && audiblePos > TimeSpan.FromSeconds(13.89);

            var tSwitch = new DateTime(2026, 12, 19, 8, 0, 10, DateTimeKind.Utc);
            var earlyNewTimelineUtc = tSwitch.AddMilliseconds(-60);
            var staleOldTimelineUtc = tSwitch.AddSeconds(-5);
            // 播放器先推新曲时间轴（pos=0.1s, dur=132.6s）再推新曲名：不得误判为上一首旧时间轴而封杀 2 秒
            var earlyNewAllowed = !Shima.Providers.MediaSessionProvider.IsStalePreSwitchTimeline(
                switchedFromPreviousTrack: true,
                trackChangedUtc: tSwitch,
                trackChangedTickMs: 100_000,
                prevTrackTimelineUpdatedUtc: earlyNewTimelineUtc,
                sampleUpdatedUtc: earlyNewTimelineUtc,
                nowTick: 100_060,
                sampleRaw: TimeSpan.FromMilliseconds(100),
                prevTrackDuration: TimeSpan.FromSeconds(240),
                sampleDuration: TimeSpan.FromSeconds(132.6));
            // 真正的上一首陈旧时间轴（pos=165s, dur=240s, 5s 前更新）仍必须拦截
            var genuineStaleBlocked = Shima.Providers.MediaSessionProvider.IsStalePreSwitchTimeline(
                switchedFromPreviousTrack: true,
                trackChangedUtc: tSwitch,
                trackChangedTickMs: 100_000,
                prevTrackTimelineUpdatedUtc: staleOldTimelineUtc,
                sampleUpdatedUtc: staleOldTimelineUtc,
                nowTick: 100_060,
                sampleRaw: TimeSpan.FromSeconds(165),
                prevTrackDuration: TimeSpan.FromSeconds(240),
                sampleDuration: TimeSpan.FromSeconds(240));

            // RecentMediaStore 同版本已知时长零 I/O 兜底（不同 NCM-ID 不串时长）
            var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-rr-dur-{Guid.NewGuid():N}");
            var storeLookupOk = false;
            try
            {
                var store = new RecentMediaStore(tmpDir);
                store.RecordTrack("Rrhar'il", "Team Grimoire", "Rrhar'il", "cloudmusic.exe",
                    sourceTrackId: "ncm:1890892652", durationSeconds: 132.6);
                var hit = store.TryLookupKnownDuration("Rrhar'il", "Team Grimoire", "cloudmusic.exe", "Rrhar'il", "ncm:1890892652");
                var missDiffId = store.TryLookupKnownDuration("Rrhar'il", "Team Grimoire", "cloudmusic.exe", "Rrhar'il", "ncm:999999");
                storeLookupOk = hit is { } d && Math.Abs(d.TotalSeconds - 132.6) < 0.05 && missDiffId is null;
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }

            Check("听感时间轴含耳机偏移/前瞻与歌词零偏差、先发新时间轴不误杀、历史已知时长首帧精准兜底",
                syncExactOk && earlyNewAllowed && genuineStaleBlocked && storeLookupOk,
                $"sync={syncExactOk}({audiblePos.TotalSeconds:F3}s vs {lyricPos.TotalSeconds:F3}s), earlyNew={earlyNewAllowed}, staleBlk={genuineStaleBlocked}, store={storeLookupOk}");
        }

        // 3. 纯矢量程序化几何资源与离线像素渲染核验（STA 线程，零位图、零 BlurEffect）
        var staOk = RunOnSta(() =>
        {
            var phraseGeo = RrharilAssets.GetPhraseGeometry(1.0);
            var phraseGeoCached = RrharilAssets.GetPhraseGeometry(1.0);
            var featherMask = RrharilAssets.GetRightFeatherMask();

            var proceduralAssetsOk = RrharilAssets.DialOuterBezelArcs.IsFrozen
                && RrharilAssets.HourChevronHand.IsFrozen
                && RrharilAssets.MinuteChevronHand.IsFrozen
                && RrharilAssets.KaleidoArcOuter.IsFrozen
                && RrharilAssets.PrismVerticalCrystal.IsFrozen
                && RrharilAssets.PrismHorizontalCrystal.IsFrozen
                && featherMask.IsFrozen
                && phraseGeo.IsFrozen
                && ReferenceEquals(phraseGeo, phraseGeoCached)
                && phraseGeo.Bounds.Width > 100.0;
            Check("原创程序化矢量几何冻结复用与运行时原生字形构建（零内嵌位图/零字体曲线拷贝）", proceduralAssetsOk,
                $"phraseW={phraseGeo.Bounds.Width:F1}, cachedRefEq={ReferenceEquals(phraseGeo, phraseGeoCached)}");

            // 离线直接渲染第 4 幕（左棱镜万花筒 + 右发光台词）与第 5 幕（深/浅双主题终章星棱）核验非空像素
            var phrasePixelsOk = VerifyPhraseKaleidoscopePixels(out var phrasePixelDetail);
            var finaleDarkOk = VerifyFinalePrismPixels(dark: true, out var finaleDarkDetail);
            var finaleLightOk = VerifyFinalePrismPixels(dark: false, out var finaleLightDetail);
            var finalePixelsOk = finaleDarkOk && finaleLightOk;
            Check("原创第 4 幕棱镜万花筒（左光轮+右字形）与第 5 幕终章星棱（深/浅双主题）真像素渲染非空",
                phrasePixelsOk && finalePixelsOk,
                $"phrase=({phrasePixelDetail}), finaleDark=({finaleDarkDetail}), finaleLight=({finaleLightDetail})");

            // 4. ActivityScheduler SongShowPhase 唤醒与真窗口渲染（深浅双主题 + 展开星棱徽章）
            var provider = new FakeMediaProvider();
            using var scheduler = new ActivityScheduler();
            scheduler.Register(provider);
            var wakeCount = 0;
            scheduler.WinnerChanged += _ => Interlocked.Increment(ref wakeCount);

            var baseAct = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "Rrhar'il",
                Subtitle = "Team Grimoire",
                AlbumTitle = "Rrhar'il",
                TrackDuration = TimeSpan.FromSeconds(132.63),
                TrackPosition = TimeSpan.FromSeconds(60.0),
                Progress = 60.0 / 132.63,
                Artwork = CreateCoverBitmap(),
                HasTransportControls = true,
                IsPlaying = true,
                IsInstrumental = true,
                WantsMainSlot = true,
            };
            provider.Push(baseAct);
            var wakesBeforeBell = wakeCount;
            provider.Push(baseAct with { TrackPosition = TimeSpan.FromSeconds(130.15) });
            var bellWokeScheduler = wakeCount > wakesBeforeBell
                && (scheduler.Peek()?.SongShowPhase == RrharilPhase.Phi);
            Check("ActivityScheduler 在 02:10.105 Normal→Phi 跃迁必唤醒 UI", bellWokeScheduler,
                $"wakes={wakesBeforeBell}->{wakeCount}, phase={scheduler.Peek()?.SongShowPhase}");

            long nowMs = 1_000_000;
            var win = new IslandWindow();
            try
            {
                win.ClockMsOverrideForTest = () => nowMs;
                win.Width = 880;
                win.Height = 200;

                // 4a. 切歌淡入兼容：从常规曲目（40px 高）切入 Rrhar'il 时，首帧必须弹簧平滑展开 + 交叉淡入，绝不一帧 SnapTo 硬切
                var normalPrevTrack = baseAct with
                {
                    Title = "Previous Normal Track",
                    Subtitle = "Other Artist",
                    AlbumTitle = "Other Album",
                    TrackDuration = TimeSpan.FromSeconds(210),
                    TrackPosition = TimeSpan.FromSeconds(50),
                    Progress = 50.0 / 210.0,
                    IsInstrumental = false,
                };
                win.SetActivityForTest(normalPrevTrack);
                StepFrames(win, ref nowMs, 35);
                var prevH = win.RrharilCurrentPillHeightForTest;

                win.SetActivityForTest(baseAct with { TrackPosition = TimeSpan.FromSeconds(0.25), Progress = 0.25 / 132.63 });
                StepFrames(win, ref nowMs, 1);
                var hFrame1 = win.RrharilCurrentPillHeightForTest;
                var enterFrame1 = win.RrharilEnterProgressForTest;
                var rrOpFrame1 = win.RrharilShow.Opacity;
                var artOpFrame1 = win.CompactArt.Opacity;

                StepFrames(win, ref nowMs, 30);
                var hSettled = win.RrharilCurrentPillHeightForTest;
                var enterSettled = win.RrharilEnterProgressForTest;
                var artOpSettled = win.CompactArt.Opacity;

                var smoothEntryOk = prevH < 45.0
                    && hFrame1 > prevH && hFrame1 < 61.0
                    && enterFrame1 > 0.01 && enterFrame1 < 0.35
                    && rrOpFrame1 < 0.5 && artOpFrame1 > 0.5
                    && hSettled > 62.5 && enterSettled >= 0.99 && artOpSettled < 0.05;
                Check("切歌进场弹簧平滑展开（40→64px 不硬切）且与常规胶囊交叉淡入淡出", smoothEntryOk,
                    $"h={prevH:F1}->{hFrame1:F1}->{hSettled:F1}, enter={enterFrame1:F2}->{enterSettled:F2}, rrOp1={rrOpFrame1:F2}, artOp={artOpFrame1:F2}->{artOpSettled:F2}");

                win.SetActivityForTest(baseAct with { TrackPosition = TimeSpan.FromSeconds(2.4) });
                win.ForceRrharilTimeForTest(2.4);
                StepFrames(win, ref nowMs, 4);
                var clockActive = win.IsRrharilShowActiveForTest && win.RrharilFrameForTest.Phase == RrharilPhase.Clock;

                if (!string.IsNullOrEmpty(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    SaveShot(win, Path.Combine(shotDir, "rrharil_clock_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));
                }

                // 开场 0..1.28s 往上的棱镜光弧必须完整贯穿 310px 胶囊左右，绝不在胶囊中部截断
                win.ForceRrharilTimeForTest(96.0 * RrharilChoreography.TickUnitSeconds);
                StepFrames(win, ref nowMs, 4);
                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "rrharil_opening_lines_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                var openingLinesFullSpanOk = VerifyOpeningLinesNotTruncated(win, out var openingDetail);
                Check("开场向上扫动棱镜光弧完整贯穿整个胶囊左右，零截断", openingLinesFullSpanOk, openingDetail);

                win.ForceRrharilTimeForTest(10.5);
                StepFrames(win, ref nowMs, 4);
                var atActive = win.IsRrharilShowActiveForTest
                    && win.RrharilFrameForTest.Phase == RrharilPhase.At
                    && Math.Abs(win.RrharilFrameForTest.PillHeight - 54.0) < 0.05;

                win.ForceRrharilTimeForTest(16.9);
                StepFrames(win, ref nowMs, 4);
                var phraseActive = win.IsRrharilShowActiveForTest
                    && win.RrharilFrameForTest.Phase == RrharilPhase.Phrase
                    && win.RrharilGlowOverlay.Visibility == Visibility.Visible;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "rrharil_phrase_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                win.ForceRrharilTimeForTest(130.55);
                StepFrames(win, ref nowMs, 4);
                var phiActive = win.IsRrharilShowActiveForTest
                    && win.RrharilFrameForTest.Phase == RrharilPhase.Phi
                    && win.RrharilGlowOverlay.Visibility == Visibility.Collapsed;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "rrharil_phi_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                // 切换浅色主题截屏验收 Clock / AT 17 / Phrase / Finale / Expanded Emblem
                win.SetLightSurfaceForTest(light: true, immediate: true);
                StepFrames(win, ref nowMs, 4);

                if (!string.IsNullOrEmpty(shotDir))
                {
                    win.ForceRrharilTimeForTest(2.4);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "rrharil_clock_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                    win.ForceRrharilTimeForTest(10.5);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "rrharil_at_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                    win.ForceRrharilTimeForTest(16.9);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "rrharil_phrase_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                    win.ForceRrharilTimeForTest(130.55);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "rrharil_phi_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));
                }

                // 减弱动态效果模式下立即关闭演出并归零（0% CPU）
                var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
                var reducedOk = false;
                try
                {
                    win.ForceRrharilTimeForTest(16.9);
                    StepFrames(win, ref nowMs, 2);
                    MotionPreferences.ReducedMotionOverrideForTest = true;
                    StepFrames(win, ref nowMs, 4);
                    reducedOk = !win.IsRrharilShowActiveForTest
                        && win.RrharilShow.Visibility == Visibility.Collapsed
                        && win.RrharilGlowOverlay.Visibility == Visibility.Collapsed;
                }
                finally
                {
                    MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                }

                // 展开音乐卡片应让位关闭演出并展示右上角原创星棱矢量徽章
                win.ToggleExpanded();
                StepFrames(win, ref nowMs, 40);
                var expandedEmblemOk = !win.IsRrharilShowActiveForTest
                    && win.ExpandedArtistEmblem.Visibility == Visibility.Visible
                    && win.ExpandedArtistEmblem.CurrentKindForTest == IslandWindow.ArtistIntroKind.Rrharil;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveExpandedShot(win, Path.Combine(shotDir, "rrharil_expanded_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                Check("IslandWindow 真窗口五幕接管、岛外光晕联动、ReducedMotion 零开销退避与展开卡原创星棱徽章",
                    clockActive && atActive && phraseActive && phiActive && reducedOk && expandedEmblemOk,
                    $"clock={clockActive}, at={atActive}, phrase={phraseActive}, phi={phiActive}, reduced={reducedOk}, emblem={expandedEmblemOk}");
            }
            finally
            {
                win.Close();
            }
        });

        Check("STA 真窗口集成测试无未捕获异常", staOk);
        Console.WriteLine($"RrharilShowTests: {passed} passed, {failed} failed.");
        return failed == 0;
    }

    private static bool RunOnSta(Action action)
    {
        Exception? caught = null;
        var t = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    Application.Current!.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    Application.Current!.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (caught is not null)
        {
            Console.WriteLine($"  [ERR] {caught}");
            return false;
        }
        return true;
    }

    private static void StepFrames(IslandWindow win, ref long nowMs, int count)
    {
        for (var i = 0; i < count; i++)
        {
            nowMs += 16;
            win.StepRenderFrameForTest(0.016);
        }
    }

    private static BitmapSource CreateCoverBitmap()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var g = new LinearGradientBrush(Color.FromRgb(0xFF, 0x7A, 0x59), Color.FromRgb(0xA4, 0x6B, 0xFF), 45);
            g.Freeze();
            dc.DrawRectangle(g, null, new Rect(0, 0, 64, 64));
        }
        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static void SaveShot(IslandWindow win, string path, Color bgColor)
    {
        var w = 680.0;
        var h = 168.0;
        win.IslandBody.Measure(new Size(w, h));
        win.IslandBody.Arrange(new Rect(0, 0, w, h));
        win.IslandBody.UpdateLayout();

        var rtb = new RenderTargetBitmap((int)w * 2, (int)h * 2, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(bgColor);
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var vb = new VisualBrush(win.IslandBody) { Stretch = Stretch.None, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
            dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void SaveExpandedShot(IslandWindow win, string path, Color bgColor)
    {
        var bw = 560.0;
        var bh = Math.Max(184.0, win.CanvasHeight);
        win.IslandBody.Measure(new Size(bw, bh));
        win.IslandBody.Arrange(new Rect(0, 0, bw, bh));
        win.IslandBody.UpdateLayout();

        const int shotW = 470;
        const int shotH = 212;
        var cropX = (bw - shotW) * 0.5;
        var cropY = (bh - shotH) * 0.5;
        var rtb = new RenderTargetBitmap(shotW * 2, shotH * 2, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(bgColor);
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, shotW, shotH));
            var vb = new VisualBrush(win.IslandBody)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(cropX, cropY, shotW, shotH),
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, shotW, shotH));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static bool VerifyOpeningLinesNotTruncated(IslandWindow win, out string detail)
    {
        var w = 310;
        var h = 64;
        var view = new RrharilShowView { Width = w, Height = h };
        var frame = RrharilTrackMatcher.EvaluateFrame(96.0 * RrharilChoreography.TickUnitSeconds, 132.63);
        view.UpdateState(frame, lightSurface: 0.0, pixelsPerDip: 1.0, artwork: null);
        view.Measure(new Size(w, h));
        view.Arrange(new Rect(0, 0, w, h));
        view.UpdateLayout();

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(view);
        var stride = w * 4;
        var pixels = new byte[stride * h];
        rtb.CopyPixels(pixels, stride, 0);

        static int CountInk(byte[] buf, int stride, int x0, int x1, int y0, int y1)
        {
            var count = 0;
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    if (buf[(y * stride) + (x * 4) + 3] >= 40) count++;
                }
            }
            return count;
        }

        var leftInk = CountInk(pixels, stride, 45, 114, 16, 28);
        var rightInk = CountInk(pixels, stride, 220, 289, 16, 28);
        var farRightInk = CountInk(pixels, stride, 295, 308, 16, 28);
        var ratio = rightInk > 0 ? (double)leftInk / rightInk : 0.0;
        var ok = leftInk > 100 && rightInk > 100 && farRightInk > 20 && ratio >= 0.90 && ratio <= 1.12;
        detail = $"leftInk={leftInk}, rightInk={rightInk}, farRightInk={farRightInk}, ratio={ratio:F2}";
        return ok;
    }

    private static bool VerifyPhraseKaleidoscopePixels(out string detail)
    {
        const int w = 346;
        const int h = 74;
        var view = new RrharilShowView { Width = w, Height = h };
        var frame = RrharilTrackMatcher.EvaluateFrame(16.9, 132.63);
        view.UpdateState(frame, lightSurface: 0.0, pixelsPerDip: 1.0, artwork: null);
        view.Measure(new Size(w, h));
        view.Arrange(new Rect(0, 0, w, h));
        view.UpdateLayout();

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(view);
        var stride = w * 4;
        var pixels = new byte[stride * h];
        rtb.CopyPixels(pixels, stride, 0);

        static int CountBright(byte[] buf, int stride, int x0, int x1, int y0, int y1)
        {
            var count = 0;
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var off = (y * stride) + (x * 4);
                    var lum = buf[off + 2] + buf[off + 1] + buf[off];
                    if (buf[off + 3] >= 180 && lum >= 380) count++;
                }
            }
            return count;
        }

        var leftPrismBright = CountBright(pixels, stride, 10, 105, 8, 66);
        var rightTextBright = CountBright(pixels, stride, 125, 332, 16, 58);
        var ok = leftPrismBright > 250 && rightTextBright > 400;
        detail = $"leftPrism={leftPrismBright}, rightText={rightTextBright}";
        return ok;
    }

    private static bool VerifyFinalePrismPixels(bool dark, out string detail)
    {
        const int w = 99;
        const int h = 59;
        var view = new RrharilShowView { Width = w, Height = h };
        var frame = RrharilTrackMatcher.EvaluateFrame(130.55, 132.63);
        view.UpdateState(frame, lightSurface: dark ? 0.0 : 1.0, pixelsPerDip: 1.0, artwork: null);
        view.Measure(new Size(w, h));
        view.Arrange(new Rect(0, 0, w, h));
        view.UpdateLayout();

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(view);
        var stride = w * 4;
        var pixels = new byte[stride * h];
        rtb.CopyPixels(pixels, stride, 0);

        // Compare center emblem region against corner backdrop color to ensure high-contrast original vector rendering
        var bgB = pixels[0];
        var bgG = pixels[1];
        var bgR = pixels[2];
        var contrasted = 0;
        for (var y = 10; y < h - 10; y++)
        {
            for (var x = 25; x < w - 25; x++)
            {
                var off = (y * stride) + (x * 4);
                var diff = Math.Abs(pixels[off] - bgB) + Math.Abs(pixels[off + 1] - bgG) + Math.Abs(pixels[off + 2] - bgR);
                if (diff > 75) contrasted++;
            }
        }
        var ok = contrasted > 160;
        detail = $"contrasted={contrasted}";
        return ok;
    }

    private sealed class FakeMediaProvider : IIslandProvider
    {
        public string Id => "media";
        public event Action<IslandActivity?>? ActivityChanged;
        public System.Threading.Tasks.Task StartAsync() => System.Threading.Tasks.Task.CompletedTask;
        public void Stop() { }
        public void Push(IslandActivity? act) => ActivityChanged?.Invoke(act);
    }
}
