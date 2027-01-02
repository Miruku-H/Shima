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

public sealed class TrackSceneTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(TrackSceneTests), () => Run(), output);

    internal static bool Run(string? shotDir = null)
    {
        using var scene = new TrackSceneFixture();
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

        Console.WriteLine("=== TrackSceneTests (Arcade 单曲五幕彩蛋 + 展开徽章) ===");

        // 1. 全平台 Arcade 版本严格匹配与非游戏版排除
        var matchPositive =
            TrackSceneTimeline.Matches("Day'light", "Demo Band", "Day'light", TimeSpan.FromSeconds(125.63))
            && TrackSceneTimeline.Matches("Day’light", "Demo Band", null, TimeSpan.FromSeconds(132.0))
            && TrackSceneTimeline.Matches("[Official] Demo Band - Day'light (game ver.)[from Arcade]", "YouTube Channel", null, TimeSpan.FromSeconds(133.0))
            && TrackSceneTimeline.Matches("Day'light (game ver.)", "Demo Band", "Arcade", null)
            && TrackSceneTimeline.Matches("Day'light [Arcade]", "Demo Band", null, null);

        var matchNegative =
            !TrackSceneTimeline.Matches("Day'light", "Demo Band", "Day'light", TimeSpan.FromSeconds(252.0))
            && !TrackSceneTimeline.Matches("Day'light (Extended ver.)", "Demo Band", null, TimeSpan.FromSeconds(125.6))
            && !TrackSceneTimeline.Matches("Day'light (Original)", "Demo Band", null, TimeSpan.FromSeconds(125.6))
            && !TrackSceneTimeline.Matches("Day'light (Piano Cover)", "Demo Band", null, TimeSpan.FromSeconds(125.6))
            && !TrackSceneTimeline.Matches("Day'light", "Demo Band", "Day'light", null)
            && !TrackSceneTimeline.Matches("Day'light", "Random Artist", null, TimeSpan.FromSeconds(125.6))
            && !TrackSceneTimeline.Matches("Other track", "Other artist", "Arcade", TimeSpan.FromSeconds(125.6));

        Check("全平台 Arcade 版本匹配与原曲/加长版/翻唱严格排除", matchPositive && matchNegative,
            $"pos={matchPositive}, neg={matchNegative}");

        // 2. 五幕时间轴、右滑严格平行与 收尾 敲钟 精确卡点
        var fClock = TrackSceneTimeline.EvaluateFrame(2.4);
        var fTitle = TrackSceneTimeline.EvaluateFrame(7.2);
        var fAtMid = TrackSceneTimeline.EvaluateFrame(9.1);
        var fPhrase = TrackSceneTimeline.EvaluateFrame(15.5);
        var fNormal = TrackSceneTimeline.EvaluateFrame(60.0);
        var fBeforeBell = TrackSceneTimeline.EvaluateFrame(119.95);
        var fAtBell = TrackSceneTimeline.EvaluateFrame(120.01);

        var slideParallel = true;
        for (var i = 0; i <= 50; i++)
        {
            var ts = TrackScenePack.Active.ExtendAtSeconds + (TrackScenePack.Active.ExtendDurationSeconds * (i / 50.0));
            var fs = TrackSceneTimeline.EvaluateFrame(ts);
            if (Math.Abs(fs.PillHeight - 54.0) > 1e-4) slideParallel = false;
        }

        var beatPulseOk = TrackSceneTimeline.EvaluateBeatScale(1.263 + 0.044) > TrackSceneTimeline.EvaluateBeatScale(1.263) + 0.015;
        var phasesOk = fClock.Phase == TrackScenePhase.Clock
            && fTitle.Phase == TrackScenePhase.Title
            && fAtMid.Phase == TrackScenePhase.Label
            && fPhrase.Phase == TrackScenePhase.Phrase && Math.Abs(fPhrase.PillWidth - 346.0) < 0.1 && Math.Abs(fPhrase.PillHeight - 74.0) < 0.1
            && fNormal.Phase == TrackScenePhase.Normal && !fNormal.IsOverrideActive
            && fBeforeBell.Phase == TrackScenePhase.Normal
            && fAtBell.Phase == TrackScenePhase.End && Math.Abs(fAtBell.PillHeight - 59.0) < 0.1;

        Check("五幕时间轴、右滑恒高平行（54px 零波动）、重拍缩放与 收尾 敲钟徽章",
            phasesOk && slideParallel && beatPulseOk,
            $"phases={phasesOk}, parallel={slideParallel}, beat={beatPulseOk}");

        // 2b. 听感时间轴口径统一（含耳机手动偏移、动画前瞻与管道自校准夹紧）+ 先发新曲时间轴不误杀 2 秒 + 已知时长首帧兜底
        {
            var rawPos = TimeSpan.FromSeconds(14.0);
            var audiblePos = Shima.Providers.MediaSessionProvider.ComputeAudibleTrackPosition(
                rawPos,
                sourceAppId: "cloudmusic.exe",
                offsetMs: -323,
                outputLatencyMs: 188,
                pipelineCalibrationDeltaMs: 40,
                genreTag: "NCM-1234567890");
            var lyricPos = Shima.Providers.MediaSessionProvider.ComputeLyricQueryPosition(
                rawPos,
                sourceAppId: "cloudmusic.exe",
                offsetMs: -323,
                outputLatencyMs: 188,
                pipelineCalibrationDeltaMs: 40,
                genreTag: "NCM-1234567890");
            var syncExactOk = Math.Abs((audiblePos - lyricPos).TotalMilliseconds) < 0.01
                && audiblePos > TimeSpan.FromSeconds(13.89);

            var tSwitch = new DateTime(2026, 12, 19, 8, 0, 10, DateTimeKind.Utc);
            var earlyNewTimelineUtc = tSwitch.AddMilliseconds(-60);
            var staleOldTimelineUtc = tSwitch.AddSeconds(-5);
            // 播放器先推新曲时间轴（pos=0.1s, dur=125.6s）再推新曲名：不得误判为上一首旧时间轴而封杀 2 秒
            var earlyNewAllowed = !Shima.Providers.MediaSessionProvider.IsStalePreSwitchTimeline(
                switchedFromPreviousTrack: true,
                trackChangedUtc: tSwitch,
                trackChangedTickMs: 100_000,
                prevTrackTimelineUpdatedUtc: earlyNewTimelineUtc,
                sampleUpdatedUtc: earlyNewTimelineUtc,
                nowTick: 100_060,
                sampleRaw: TimeSpan.FromMilliseconds(100),
                prevTrackDuration: TimeSpan.FromSeconds(240),
                sampleDuration: TimeSpan.FromSeconds(125.6));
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
                store.RecordTrack("Day'light", "Demo Band", "Day'light", "cloudmusic.exe",
                    sourceTrackId: "ncm:1234567890", durationSeconds: 125.6);
                var hit = store.TryLookupKnownDuration("Day'light", "Demo Band", "cloudmusic.exe", "Day'light", "ncm:1234567890");
                var missDiffId = store.TryLookupKnownDuration("Day'light", "Demo Band", "cloudmusic.exe", "Day'light", "ncm:999999");
                storeLookupOk = hit is { } d && Math.Abs(d.TotalSeconds - 125.6) < 0.05 && missDiffId is null;
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }

            Check("听感时间轴含耳机偏移/前瞻与歌词零偏差、先发新时间轴不误杀、历史已知时长首帧精准兜底",
                syncExactOk && earlyNewAllowed && genuineStaleBlocked && storeLookupOk,
                $"sync={syncExactOk}({audiblePos.TotalSeconds:F3}s vs {lyricPos.TotalSeconds:F3}s), earlyNew={earlyNewAllowed}, staleBlk={genuineStaleBlocked}, store={storeLookupOk}");
        }

        // 3. 内嵌贴图、系统字形与 20fps 视频帧包加载与释放（STA 线程）
        var staOk = RunOnSta(() =>
        {
            var hand = TrackSceneAssets.GetHandSprite();
            var emblem = TrackSceneAssets.GetEmblem();
            var glyphs = TrackSceneAssets.GetPhraseGeometry();
            var frame0 = TrackSceneAssets.GetVideoFrameAt(0.25);
            var frame3 = TrackSceneAssets.GetVideoFrameAt(3.0);
            TrackSceneAssets.ReleaseVideoFrames();
            var frameReload = TrackSceneAssets.GetVideoFrameAt(5.0);

            var assetsOk = hand is { PixelWidth: 24, PixelHeight: 12 }
                && emblem is { PixelWidth: 24, PixelHeight: 12 }
                && glyphs.IsFrozen && glyphs.Bounds.Width > 100 && glyphs.Bounds.Width < 240 && glyphs.Bounds.Height > 10
                && frame0 is { PixelWidth: 24, PixelHeight: 12 }
                && frame3 is { PixelWidth: 24, PixelHeight: 12 }
                && frameReload is { PixelWidth: 24, PixelHeight: 12 };
            Check("本地测试图形、字幕轮廓及视频缓存释放重载", assetsOk,
                $"hand={hand?.PixelWidth}x{hand?.PixelHeight}, emblem={emblem?.PixelWidth}x{emblem?.PixelHeight}, glyphs={glyphs.Bounds.Width}, vid={frame3?.PixelWidth}x{frame3?.PixelHeight}");

            // 4. ActivityScheduler SongShowPhase 唤醒与真窗口渲染（深浅双主题 + 展开 徽章）
            var provider = new FakeMediaProvider();
            using var scheduler = new ActivityScheduler();
            scheduler.Register(provider);
            var wakeCount = 0;
            scheduler.WinnerChanged += _ => Interlocked.Increment(ref wakeCount);

            var baseAct = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "Day'light",
                Subtitle = "Demo Band",
                AlbumTitle = "Day'light",
                TrackDuration = TimeSpan.FromSeconds(125.63),
                TrackPosition = TimeSpan.FromSeconds(60.0),
                Progress = 60.0 / 125.63,
                Artwork = CreateCoverBitmap(),
                HasTransportControls = true,
                IsPlaying = true,
                IsInstrumental = true,
                WantsMainSlot = true,
            };
            provider.Push(baseAct);
            var wakesBeforeBell = wakeCount;
            provider.Push(baseAct with { TrackPosition = TimeSpan.FromSeconds(120.15) });
            var bellWokeScheduler = wakeCount > wakesBeforeBell
                && (scheduler.Peek()?.SongShowPhase == TrackScenePhase.End);
            Check("ActivityScheduler 在 收尾 Normal→End 跃迁必唤醒 UI", bellWokeScheduler,
                $"wakes={wakesBeforeBell}->{wakeCount}, phase={scheduler.Peek()?.SongShowPhase}");

            long nowMs = 1_000_000;
            var win = new IslandWindow();
            try
            {
                win.ClockMsOverrideForTest = () => nowMs;
                win.Width = 880;
                win.Height = 200;

                // 4a. 切歌淡入兼容：从常规曲目（40px 高）切入 Day'light 时，首帧必须弹簧平滑展开 + 交叉淡入，绝不一帧 SnapTo 硬切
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
                var prevH = win.TrackSceneCurrentPillHeightForTest;

                win.SetActivityForTest(baseAct with { TrackPosition = TimeSpan.FromSeconds(0.25), Progress = 0.25 / 125.63 });
                StepFrames(win, ref nowMs, 1);
                var hFrame1 = win.TrackSceneCurrentPillHeightForTest;
                var enterFrame1 = win.TrackSceneEnterProgressForTest;
                var rrOpFrame1 = win.TrackScene.Opacity;
                var artOpFrame1 = win.CompactArt.Opacity;

                StepFrames(win, ref nowMs, 30);
                var hSettled = win.TrackSceneCurrentPillHeightForTest;
                var enterSettled = win.TrackSceneEnterProgressForTest;
                var artOpSettled = win.CompactArt.Opacity;

                var smoothEntryOk = prevH < 45.0
                    && hFrame1 > prevH && hFrame1 < 61.0
                    && enterFrame1 > 0.01 && enterFrame1 < 0.35
                    && rrOpFrame1 < 0.5 && artOpFrame1 > 0.5
                    && hSettled > 62.5 && enterSettled >= 0.99 && artOpSettled < 0.05;
                Check("切歌进场弹簧平滑展开（40→64px 不硬切）且与常规胶囊交叉淡入淡出", smoothEntryOk,
                    $"h={prevH:F1}->{hFrame1:F1}->{hSettled:F1}, enter={enterFrame1:F2}->{enterSettled:F2}, rrOp1={rrOpFrame1:F2}, artOp={artOpFrame1:F2}->{artOpSettled:F2}");

                // 4b. At 阶段后台预加载 frames.bin，消除 当拍 UI 线程冷加载阻塞
                TrackSceneAssets.ReleaseVideoFrames();
                var releasedBeforePreload = !TrackSceneAssets.IsVideoFramePackLoadedForTest;
                win.ForceTrackSceneTimeForTest(9.5);
                StepFrames(win, ref nowMs, 2);
                var swPreload = System.Diagnostics.Stopwatch.StartNew();
                while (!TrackSceneAssets.IsVideoFramePackLoadedForTest && swPreload.ElapsedMilliseconds < 2000)
                    Thread.Sleep(15);
                var preloadedInAt = releasedBeforePreload && TrackSceneAssets.IsVideoFramePackLoadedForTest;
                Check("At 阶段后台静默预加载 动态帧包（第 4 幕 当拍零阻塞）", preloadedInAt,
                    $"released={releasedBeforePreload}, loaded={TrackSceneAssets.IsVideoFramePackLoadedForTest}, waitMs={swPreload.ElapsedMilliseconds}");

                win.SetActivityForTest(baseAct with { TrackPosition = TimeSpan.FromSeconds(2.4) });
                win.ForceTrackSceneTimeForTest(2.4);
                StepFrames(win, ref nowMs, 4);
                var clockActive = win.IsTrackSceneActiveForTest && win.TrackSceneFrameForTest.Phase == TrackScenePhase.Clock;

                if (!string.IsNullOrEmpty(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    SaveShot(win, Path.Combine(shotDir, "scene_clock_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));
                }

                // 开场 0..1.28s 往上的判定线（合成样本）必须完整贯穿 310px 胶囊左右，绝不在胶囊中部截断
                win.ForceTrackSceneTimeForTest(96.0 * TrackScenePack.Active.TickUnitSeconds);
                StepFrames(win, ref nowMs, 4);
                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "scene_opening_lines_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                var openingLinesFullSpanOk = VerifyOpeningLinesNotTruncated(win, out var openingDetail);
                Check("开场向上扫动判定线（合成样本）完整贯穿整个胶囊左右，零截断", openingLinesFullSpanOk, openingDetail);

                win.ForceTrackSceneTimeForTest(10.5);
                StepFrames(win, ref nowMs, 4);
                var atActive = win.IsTrackSceneActiveForTest
                    && win.TrackSceneFrameForTest.Phase == TrackScenePhase.Label
                    && Math.Abs(win.TrackSceneFrameForTest.PillHeight - 54.0) < 0.05;

                win.ForceTrackSceneTimeForTest(16.9);
                StepFrames(win, ref nowMs, 4);
                var phraseActive = win.IsTrackSceneActiveForTest
                    && win.TrackSceneFrameForTest.Phase == TrackScenePhase.Phrase
                    && win.TrackSceneGlowOverlay.Visibility == Visibility.Visible;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "scene_phrase_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                win.ForceTrackSceneTimeForTest(120.55);
                StepFrames(win, ref nowMs, 4);
                var emblemActive = win.IsTrackSceneActiveForTest
                    && win.TrackSceneFrameForTest.Phase == TrackScenePhase.End
                    && win.TrackSceneGlowOverlay.Visibility == Visibility.Collapsed;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveShot(win, Path.Combine(shotDir, "scene_emblem_dark.png"), Color.FromRgb(0x18, 0x16, 0x22));

                // 切换浅色主题截屏验收 Clock / 标签 / Phrase / Expanded Emblem
                win.SetLightSurfaceForTest(light: true, immediate: true);
                StepFrames(win, ref nowMs, 4);

                if (!string.IsNullOrEmpty(shotDir))
                {
                    win.ForceTrackSceneTimeForTest(2.4);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "scene_clock_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                    win.ForceTrackSceneTimeForTest(10.5);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "scene_at_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                    win.ForceTrackSceneTimeForTest(16.9);
                    StepFrames(win, ref nowMs, 4);
                    SaveShot(win, Path.Combine(shotDir, "scene_phrase_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));
                }

                // 展开音乐卡片应让位关闭演出并展示右上角专属 徽章
                win.ToggleExpanded();
                StepFrames(win, ref nowMs, 40);
                var expandedEmblemOk = !win.IsTrackSceneActiveForTest
                    && win.ExpandedArtistEmblem.Visibility == Visibility.Visible
                    && win.ExpandedArtistEmblem.CurrentKindForTest == IslandWindow.ArtistIntroKind.TrackScene;

                if (!string.IsNullOrEmpty(shotDir))
                    SaveExpandedShot(win, Path.Combine(shotDir, "scene_expanded_light.png"), Color.FromRgb(0xF1, 0xEE, 0xE6));

                Check("IslandWindow 真窗口五幕接管、岛外光晕联动与展开卡右上角 徽章",
                    clockActive && atActive && phraseActive && emblemActive && expandedEmblemOk,
                    $"clock={clockActive}, at={atActive}, phrase={phraseActive}, emblem={emblemActive}, emblem={expandedEmblemOk}");
            }
            finally
            {
                win.Close();
                TrackSceneAssets.ReleaseVideoFrames();
            }
        });

        Check("STA 真窗口集成测试无未捕获异常", staOk);
        Console.WriteLine($"TrackSceneTests: {passed} passed, {failed} failed.");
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
        var view = new TrackSceneView { Width = w, Height = h };
        var frame = TrackSceneTimeline.EvaluateFrame(96.0 * TrackScenePack.Active.TickUnitSeconds, 125.63);
        view.UpdateState(frame, lightSurface: 0.0, pixelsPerDip: 1.0, artwork: null);
        view.Measure(new Size(w, h));
        view.Arrange(new Rect(0, 0, w, h));
        view.UpdateLayout();

        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(view);
        var stride = w * 4;
        var pixels = new byte[stride * h];
        rtb.CopyPixels(pixels, stride, 0);

        // Shifted lines must still reach both edges of the clip.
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

        // 归一化为每列平均像素数（左区宽 70 列 vs 右区宽 70 列）
        var leftInk = CountInk(pixels, stride, 45, 114, 16, 28);
        var rightInk = CountInk(pixels, stride, 220, 289, 16, 28);
        var farRightInk = CountInk(pixels, stride, 295, 308, 16, 28);
        var ratio = rightInk > 0 ? (double)leftInk / rightInk : 0.0;
        var ok = leftInk > 100 && rightInk > 100 && farRightInk > 20 && ratio >= 0.90 && ratio <= 1.12;
        detail = $"leftInk={leftInk}, rightInk={rightInk}, farRightInk={farRightInk}, ratio={ratio:F2}";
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
