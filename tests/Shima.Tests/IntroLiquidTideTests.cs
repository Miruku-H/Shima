using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Shima.Settings;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

/// <summary>
/// 长前奏（≥12s）I-02B 潋滟水纹潮 + 首句 V7-A 退潮托字协同 + 全局「减弱动态效果」取消彩窗与前奏水波回归自检。
/// 支持可选导出 2x DPI 离屏真窗口截图（黑/白双岛、普通/花譜/初音色板、V7-A 退潮托字、减弱动态归零及设置页开关）。
/// </summary>
public sealed class IntroLiquidTideTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(IntroLiquidTideTests), () => Run(), output);

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 长前奏 I-02B 潋滟水纹潮 & 全局减弱动态（取消彩窗与水波）自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. Lyrics.ResolveIntroVocalTime：12s 阈值、制作行/段落标签剥离、纯音乐排除与脏 LRC 上限护栏 ----
        {
            var shortLines = Lyrics.Parse("[00:11.99]Almost twelve");
            var exact12 = Lyrics.Parse("[00:12.00]Right on twelve");
            var withCredits = Lyrics.Parse("""
                [00:01.00]作词 : Foo
                [00:02.50]作曲 : Bar
                [00:04.00][Intro]
                [00:05.00]♪
                [00:18.50]First real vocal line
                """);
            var instrumental = Lyrics.Parse("[00:00.00]纯音乐，请欣赏");
            var tooLongAbs = Lyrics.Parse("[01:35.00]Ninety five seconds");
            var ratio40 = Lyrics.Parse("[00:40.00]Forty seconds vocal");

            var rShort = Lyrics.ResolveIntroVocalTime(shortLines, TimeSpan.FromSeconds(200));
            var r12 = Lyrics.ResolveIntroVocalTime(exact12, TimeSpan.FromSeconds(200));
            var rCredits = Lyrics.ResolveIntroVocalTime(withCredits, TimeSpan.FromSeconds(210));
            var rInst = Lyrics.ResolveIntroVocalTime(instrumental, TimeSpan.FromSeconds(200));
            var rTooLong = Lyrics.ResolveIntroVocalTime(tooLongAbs, TimeSpan.FromSeconds(300));
            var rRatioRejected = Lyrics.ResolveIntroVocalTime(ratio40, TimeSpan.FromSeconds(80));  // 50% > 45%
            var rRatioAccepted = Lyrics.ResolveIntroVocalTime(ratio40, TimeSpan.FromSeconds(120)); // 33.3% <= 45%
            var rNull = Lyrics.ResolveIntroVocalTime(null);
            var rEmpty = Lyrics.ResolveIntroVocalTime([]);

            Check("Lyrics.ResolveIntroVocalTime：≥12s 生效、<12s/纯音乐/>90s/>45%占比拦截，自动剥离制作行与音符占位",
                rShort is null
                && r12 == TimeSpan.FromSeconds(12)
                && rCredits == TimeSpan.FromSeconds(18.5)
                && rInst is null
                && rTooLong is null
                && rRatioRejected is null
                && rRatioAccepted == TimeSpan.FromSeconds(40)
                && rNull is null
                && rEmpty is null,
                $"short={rShort}, exact12={r12}, credits={rCredits}, inst={rInst}, tooLong={rTooLong}, rej={rRatioRejected}, acc={rRatioAccepted}");
        }

        // ---- 2. AppConfig.ReducedMotion 持久化、复制、导出与重置 + SettingsSearchEngine 检索 ----
        {
            var cfg = new AppConfig { ReducedMotion = true };
            var json = cfg.ExportToJson();
            var target = new AppConfig();
            var importedOk = target.TryImportFromJson(json, out _) && target.ReducedMotion;

            target.ResetSection(SettingsSection.General);
            var resetOk = !target.ReducedMotion;

            var prevLang = Loc.Current;
            var now = new DateTime(2026, 12, 28, 8, 30, 0);
            bool searchOk;
            string searchDetail;
            try
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var h1 = SettingsSearchEngine.Search("减弱动态", now);
                var h2 = SettingsSearchEngine.Search("彩窗", now);
                var h3 = SettingsSearchEngine.Search("水波", now);
                Loc.SetLanguage(UiLanguage.En, notify: false);
                var h4 = SettingsSearchEngine.Search("reduce motion", now);
                var h5 = SettingsSearchEngine.Search("rose window", now);

                searchOk = h1.Any(h => h.Entry.TargetName == "ReducedMotionBox")
                    && h2.Any(h => h.Entry.TargetName == "ReducedMotionBox")
                    && h3.Any(h => h.Entry.TargetName == "ReducedMotionBox")
                    && h4.Any(h => h.Entry.TargetName == "ReducedMotionBox")
                    && h5.Any(h => h.Entry.TargetName == "ReducedMotionBox");
                searchDetail = $"zh={h1.FirstOrDefault()?.Entry.TargetName}, rose={h2.FirstOrDefault()?.Entry.TargetName}, wave={h3.FirstOrDefault()?.Entry.TargetName}, en={h4.FirstOrDefault()?.Entry.TargetName}";
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
            }

            Check("AppConfig.ReducedMotion 导出/导入/General 重置与设置页中英搜索（减弱动态/彩窗/水波）全部命中",
                importedOk && resetOk && searchOk,
                $"imported={importedOk}, reset={resetOk}, search={searchOk} ({searchDetail})");
        }

        // ---- 3. MediaSessionProvider + ActivityScheduler 端到端：2.2s 浮现边界唤醒、短前奏/纯音乐静音 ----
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-intro-tide-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpDir);
            long clk = 100_000;
            var provider = new MediaSessionProvider(
                new RecentMediaStore(tmpDir),
                netEaseSignalProbe: null,
                clockMs: () => clk,
                unbiasedClockMs: () => clk);
            try
            {
                var emitted = new List<IslandActivity>();
                provider.ActivityChanged += act => { if (act is not null) emitted.Add(act); };

                var dur = TimeSpan.FromSeconds(210);
                var longIntro = Lyrics.Parse("""
                    [00:18.00]First verse begins
                    [00:24.00]Second line
                    """);
                provider.SetSyntheticTrackForTest("Spotify.exe", "Long Intro Track", "Artist", trackDuration: dur, isPlayingNow: true);
                provider.SetSyntheticLyricsForTest(longIntro, bypassTitleHold: true);

                var t0 = new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(1.5), dur, t0);
                var beforeEmerge = emitted.Last();

                clk += 1000;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(2.5), dur, t0.AddSeconds(1));
                var afterEmerge = emitted.Last();

                clk += 16_000;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(18.5), dur, t0.AddSeconds(17));
                var atVocal = emitted.Last();

                var schedulerNotifies = 0;
                using var sched = new ActivityScheduler(() => clk);
                var fake = new FakeMediaProvider();
                sched.Register(fake);
                sched.WinnerChanged += _ => schedulerNotifies++;
                fake.Push(beforeEmerge);
                fake.Push(beforeEmerge with { LyricPosition = TimeSpan.FromSeconds(1.9) }); // 仍未过 2.2s：静默
                fake.Push(afterEmerge); // 跨过 2.2s：IntroWaveReady false -> true，触发通知
                var afterCross = schedulerNotifies;
                fake.Push(afterEmerge with { LyricPosition = TimeSpan.FromSeconds(4.0) }); // 播放中常规推进：静默但 Peek 更新
                var duringPlay = schedulerNotifies;
                var peekPos = sched.Peek()?.LyricPosition;

                // 短前奏与纯音乐不得带 IntroVocalEnd
                var shortLyrics = Lyrics.Parse("[00:08.00]Short intro line");
                provider.SetSyntheticLyricsForTest(shortLyrics, bypassTitleHold: true);
                clk += 500;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(3.0), dur, t0.AddSeconds(18));
                var shortAct = emitted.Last();

                var instLyrics = Lyrics.Parse("[00:00.00]纯音乐，请欣赏");
                provider.SetSyntheticLyricsForTest(instLyrics, bypassTitleHold: true);
                clk += 500;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(3.0), dur, t0.AddSeconds(19));
                var instAct = emitted.Last();

                var ok = beforeEmerge.IntroVocalEnd == TimeSpan.FromSeconds(18) && !beforeEmerge.IntroWaveReady
                    && afterEmerge.IntroVocalEnd == TimeSpan.FromSeconds(18) && afterEmerge.IntroWaveReady
                    && atVocal.Lyric == "First verse begins" && atVocal.IntroVocalEnd is null && !atVocal.IntroWaveReady
                    && afterCross == 2 && duringPlay == 2 && peekPos == TimeSpan.FromSeconds(4.0)
                    && shortAct.IntroVocalEnd is null
                    && instAct.IntroVocalEnd is null;

                Check("Provider + Scheduler：2.2s 浮现边界精准唤醒 UI、播放推进静默 Peek、短前奏与纯音乐不触发",
                    ok,
                    $"before={beforeEmerge.IntroVocalEnd}/{beforeEmerge.IntroWaveReady}, after={afterEmerge.IntroVocalEnd}/{afterEmerge.IntroWaveReady}, vocal={atVocal.Lyric}/{atVocal.IntroVocalEnd}, notifies={afterCross}/{duringPlay}, peek={peekPos}, short={shortAct.IntroVocalEnd}, inst={instAct.IntroVocalEnd}");
            }
            finally
            {
                provider.Stop();
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        // ---- 4. WPF STA：渲染器物理/零分配/调色板 + IslandWindow 全生命周期 + V7-A 退潮托字 + 全局减弱动态取消彩窗与水波 ----
        var staResults = RunStaChecks(shotDir);
        foreach (var (name, ok, detail) in staResults)
            Check(name, ok, detail);

        Console.WriteLine($"  IntroLiquidTideTests 汇总：{pass} 通过，{fail} 失败");
        return fail == 0;
    }

    private static List<(string Name, bool Ok, string Detail)> RunStaChecks(string? shotDir)
    {
        var results = new List<(string Name, bool Ok, string Detail)>();

        var sta = new Thread(() =>
        {
            var prevOverride = MotionPreferences.ReducedMotionOverrideForTest;
            var prevUser = MotionPreferences.UserReducedMotion;
            var prevLang = Loc.Current;
            try
            {
                EnsureWpfApplication();
                if (!string.IsNullOrWhiteSpace(shotDir))
                    Directory.CreateDirectory(shotDir);

                MotionPreferences.UserReducedMotion = false;
                MotionPreferences.ReducedMotionOverrideForTest = false;

                // 4a. IntroLiquidTideView 6 频段音律物理、零每帧堆分配、深浅/艺人调色板与 2x 实绘几何更新
                results.Add(CheckRendererPhysicsAndAlloc());

                // 4b. IslandWindow 完整前奏水波生命周期、5s 入场门禁/已锁存续航、歌名掠光与恢复、V7-A 退潮托字、暂停归零与全局减弱动态
                var win = new IslandWindow();
                try
                {
                    var nowMs = 200_000L;
                    win.ClockMsOverrideForTest = () => nowMs;
                    win.Width = 880;
                    win.Height = 200;

                    var cover = CreateCoverBitmap(Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0xF5, 0x9E, 0x0B));
                    var vocalEnd = TimeSpan.FromSeconds(18);
                    var beatSpec = new float[] { 0.88f, 0.72f, 0.68f, 0.60f, 0.78f, 0.74f };
                    win.SetIntroSpectrumForTest(beatSpec);

                    var baseIntro = new IslandActivity
                    {
                        Id = "media:current",
                        ProviderId = "media",
                        Priority = ActivityPriority.Normal,
                        Title = "Nocturne of Dawn",
                        Subtitle = "Miruku",
                        Artwork = cover,
                        AccentColor = Color.FromRgb(0x52, 0xA8, 0xFF),
                        IsPlaying = true,
                        HasTransportControls = true,
                        WantsMainSlot = true,
                        IntroVocalEnd = vocalEnd,
                        LyricPosition = TimeSpan.FromSeconds(1.6),
                    };

                    // (i) < 2.2s 驻留期内保持安静不显水波
                    win.SetActivityForTest(baseIntro);
                    StepFrames(win, ref nowMs, 25);
                    var silentBefore22 = !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible;

                    // (ii) 跨过 2.2s 浮现水波，推进到中段 (~10.5s) 校验波前、透明度、歌名掠光与高刷挂帧
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(3.2) });
                    StepFrames(win, ref nowMs, 10);
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(10.5) });
                    StepFrames(win, ref nowMs, 25);

                    var activeMid = win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility == Visibility.Visible
                        && win.IntroTideAlphaForTest > 0.85
                        && win.IntroTideProgressForTest is > 0.40 and < 0.75
                        && win.CompactTitle.Foreground is LinearGradientBrush
                        && win.IsRenderHooked;

                    if (!string.IsNullOrWhiteSpace(shotDir))
                    {
                        SaveShot(win, Path.Combine(shotDir, "01-dark-default-mid.png"));

                        win.SetLightSurfaceForTest(light: true, immediate: true);
                        StepFrames(win, ref nowMs, 4);
                        SaveShot(win, Path.Combine(shotDir, "02-light-default-mid.png"));
                        win.SetLightSurfaceForTest(light: false, immediate: true);
                        StepFrames(win, ref nowMs, 4);
                    }

                    // (iii) 已锁存的曲目推进到 15.8s（剩余 2.2s < 5s）不得被中途掐断
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(15.8) });
                    StepFrames(win, ref nowMs, 8);
                    var stayedLatchedNearEnd = win.IsIntroTideActiveForTest && win.IntroTideProgressForTest > 0.80;

                    // (iv) 新曲直接空降到 14.5s（剩余 3.5s < 5s，未锁存）：入口门禁拦截，绝不冒出短命水波
                    var lateSong = baseIntro with
                    {
                        Title = "Late Entry Track",
                        LyricPosition = TimeSpan.FromSeconds(14.5),
                    };
                    win.SetActivityForTest(lateSong);
                    StepFrames(win, ref nowMs, 15);
                    var lateEntryBlocked = !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible;

                    // (v) 切回原曲并回拖到 1.0s (< 2.2s)：解除锁存并恢复歌名画刷
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(5.0) });
                    StepFrames(win, ref nowMs, 12);
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(1.0) });
                    StepFrames(win, ref nowMs, 10);
                    var seekBackCleared = !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible
                        && win.CompactTitle.Foreground is SolidColorBrush;

                    results.Add((
                        "STA 4b. 前奏水波门槛与锁存：<2.2s静默、中段激活+歌名掠光、已锁存自然续播、空降<5s拦截、回拖清锁恢复",
                        silentBefore22 && activeMid && stayedLatchedNearEnd && lateEntryBlocked && seekBackCleared,
                        $"before22={silentBefore22}, mid={activeMid}(prog={win.IntroTideProgressForTest:F2}), latched={stayedLatchedNearEnd}, lateBlocked={lateEntryBlocked}, seekCleared={seekBackCleared}"));

                    // 4c. V7-A 首句退潮托字协同：拍岸 -> 首句起飞同步触发 Ebb-and-Lift -> 0.92s 双双完播回归 0% CPU
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(8.0) });
                    StepFrames(win, ref nowMs, 20);
                    win.SetActivityForTest(baseIntro with { LyricPosition = TimeSpan.FromSeconds(17.78) });
                    StepFrames(win, ref nowMs, 10);
                    var firstLyric = baseIntro with
                    {
                        IntroVocalEnd = null,
                        Lyric = "Dawn breaks over glass",
                        LyricSub = "晨光漫过琉璃窗",
                        Cue = new LyricCue(TimeSpan.FromSeconds(18), 1),
                        LyricPosition = TimeSpan.FromSeconds(18.02),
                    };
                    win.SetActivityForTest(firstLyric);
                    StepFrames(win, ref nowMs, 18); // ~288ms 飞字 + 退潮光雾中段

                    var handoffBothActive = win.KineticTitleLyric.Visibility == Visibility.Visible
                        && win.IsIntroEbbActiveForTest
                        && win.IntroLiquidTide.EbbMistAlphaForTest > 0.10
                        && win.CompactTitle.Foreground is SolidColorBrush;

                    if (!string.IsNullOrWhiteSpace(shotDir))
                    {
                        SaveShot(win, Path.Combine(shotDir, "05-dark-v7a-ebb-handoff.png"));
                        win.SetLightSurfaceForTest(light: true, immediate: true);
                        StepFrames(win, ref nowMs, 1);
                        SaveShot(win, Path.Combine(shotDir, "06-light-v7a-ebb-handoff.png"));
                        win.SetLightSurfaceForTest(light: false, immediate: true);
                    }

                    // 推进越过 0.92s 且等待胶囊弹簧稳态：水波与飞字彻底退净、歌词满显且摘帧 0% CPU
                    StepFrames(win, ref nowMs, 110);
                    var handoffSettled = !win.IsIntroEbbActiveForTest
                        && !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible
                        && win.KineticTitleLyric.Visibility != Visibility.Visible
                        && win.LyricGroup.Opacity > 0.95
                        && !win.IsRenderHooked;

                    results.Add((
                        "STA 4c. V7-A 首句退潮托字协同：飞字期同步展开退潮光雾与星芒，完播双双退净并摘除渲染（0% CPU）",
                        handoffBothActive && handoffSettled,
                        $"bothActive={handoffBothActive}(ebb={win.IsIntroEbbActiveForTest},mist={win.IntroLiquidTide.EbbMistAlphaForTest:F2}), settled={handoffSettled}(hooked={win.IsRenderHooked},lyricOp={win.LyricGroup.Opacity:F2})"));

                    // 4d. 暂停归稳 0% 空闲 CPU
                    win.SetActivityForTest(baseIntro with { Title = "Pause Test Track", LyricPosition = TimeSpan.FromSeconds(7.5) });
                    StepFrames(win, ref nowMs, 25);
                    var playingHooked = win.IsIntroTideActiveForTest && win.IsRenderHooked;
                    win.SetIntroSpectrumForTest(new float[AudioPulse.BandCount]);
                    win.SetActivityForTest(baseIntro with { Title = "Pause Test Track", LyricPosition = TimeSpan.FromSeconds(7.5), IsPlaying = false });
                    StepFrames(win, ref nowMs, 130); // 让弹簧涌浪与星沫彻底阻尼归零
                    var pausedZeroCpu = !win.IsRenderHooked;

                    results.Add((
                        "STA 4d. 播放暂停后涌浪阻尼与星沫自然归寂并自动摘帧（0% 空闲 CPU）",
                        playingHooked && pausedZeroCpu,
                        $"playingHooked={playingHooked}, pausedZeroCpu={pausedZeroCpu}, surge={win.IntroLiquidTide.SurgeOffsetForTest:F3}"));

                    // 4e-pre (4g). 艺人开场（花譜 K01 / 初音 M04 / Alan Walker AW-2 + H1 + KE05 谢幕）后接长前奏水波适配：
                    // 动效结束瞬间必须以实际交接时刻为起点从最左侧（progress≈0、alpha≈0）柔缓浮现并完整扫至首句前 280ms，
                    // 绝不可沿用固定 2.2s 起点导致刚谢幕就硬弹在 1/3 处；同步覆盖同曲重播、回拖至交接点前及余量 <5s 拦截。
                    win.SetIntroSpectrumForTest(beatSpec);

                    var originMathOk = Math.Abs(IslandWindow.ResolveIntroTideOriginSeconds(1.5, 2.2) - 2.2) < 1e-6
                        && Math.Abs(IslandWindow.ResolveIntroTideOriginSeconds(6.18, 2.2) - 6.18) < 1e-6
                        && Math.Abs(IslandWindow.ResolveIntroTideOriginSeconds(double.NaN, 2.2) - 2.2) < 1e-6;

                    var kafLongIntro = baseIntro with
                    {
                        Title = "死んでしまったのだろうか",
                        Subtitle = "花譜",
                        AccentColor = Color.FromRgb(0xFF, 0x8C, 0xC6),
                        IntroVocalEnd = TimeSpan.FromSeconds(15),
                        LyricPosition = TimeSpan.Zero,
                    };
                    var kafPos = 0.0;
                    win.SetActivityForTest(kafLongIntro);
                    AdvancePlayback(win, kafLongIntro, ref kafPos, 3.5, ref nowMs);
                    var kafHiddenDuringIntro = win.IsKafIntroActiveForTest
                        && !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible;

                    kafPos = FinishArtistIntroPlayback(win, kafLongIntro, kafPos, ref nowMs, maxSeconds: 5.0);
                    var kafHandoffProg = win.IntroTideProgressForTest;
                    var kafHandoffAlpha = win.IntroTideAlphaForTest;
                    var kafOriginSec = win.IntroTideOriginSecondsForTest;
                    var kafStartsAtLeftEdge = !win.IsKafIntroActiveForTest
                        && win.IsIntroTideActiveForTest
                        && kafOriginSec >= 5.5
                        && kafHandoffProg < 0.05
                        && kafHandoffAlpha < 0.15;

                    AdvancePlayback(win, kafLongIntro, ref kafPos, 0.35, ref nowMs);
                    var kafMidFadeAlpha = win.IntroTideAlphaForTest;
                    var kafMidFadeProg = win.IntroTideProgressForTest;
                    var kafSmoothFadeIn = kafMidFadeAlpha is > 0.15 and < 0.90 && kafMidFadeProg < 0.12;
                    if (!string.IsNullOrWhiteSpace(shotDir))
                        SaveShot(win, Path.Combine(shotDir, "03a-dark-kaf-handoff-early.png"));

                    AdvancePlayback(win, kafLongIntro, ref kafPos, 0.45, ref nowMs);
                    var kafFullBloom = win.IntroTideAlphaForTest > 0.95;
                    if (!string.IsNullOrWhiteSpace(shotDir))
                        SaveShot(win, Path.Combine(shotDir, "03b-dark-kaf-handoff-bloom.png"));

                    var targetMid = (kafOriginSec + (15.0 - 0.28)) * 0.5;
                    if (targetMid > kafPos)
                        AdvancePlayback(win, kafLongIntro, ref kafPos, targetMid - kafPos, ref nowMs);
                    var kafMidProgress = win.IntroTideProgressForTest;
                    var kafMidOk = kafMidProgress is > 0.42 and < 0.58;
                    if (!string.IsNullOrWhiteSpace(shotDir))
                        SaveShot(win, Path.Combine(shotDir, "03-dark-kaf-mid.png"));

                    // 回拖到交接点前（3.5s ∈ [2.2s, ~6.2s)）：起点自然回落且不向前跳变
                    win.SetActivityForTest(kafLongIntro with { LyricPosition = TimeSpan.FromSeconds(3.5) });
                    StepFrames(win, ref nowMs, 2);
                    var kafSeekBackProg = win.IntroTideProgressForTest;
                    var kafSeekBackOk = win.IsIntroTideActiveForTest && kafSeekBackProg < 0.05;
                    kafPos = 3.5;
                    AdvancePlayback(win, kafLongIntro, ref kafPos, 6.0, ref nowMs);
                    var kafAfterSeekBackOk = win.IntroTideProgressForTest is > 0.40 and < 0.65;

                    // 推进至拍岸并接力 V7-A 首句退潮托字
                    AdvancePlayback(win, kafLongIntro, ref kafPos, 14.78 - kafPos, ref nowMs);
                    var kafNearShore = win.IntroTideProgressForTest > 0.95;
                    win.SetActivityForTest(kafLongIntro with
                    {
                        IntroVocalEnd = null,
                        Lyric = "死んでしまったのだろうか",
                        LyricSub = "难道已经死去了吗",
                        Cue = new LyricCue(TimeSpan.FromSeconds(15), 1),
                        LyricPosition = TimeSpan.FromSeconds(15.02),
                    });
                    StepFrames(win, ref nowMs, 14);
                    var kafEbbHandoffOk = win.IsIntroEbbActiveForTest && win.KineticTitleLyric.Visibility == Visibility.Visible;
                    StepFrames(win, ref nowMs, 80);

                    // 切到他曲再切回同一首花譜曲目：旧锁存彻底清除，开场结束后仍从 0% 柔缓启程
                    win.SetActivityForTest(baseIntro with { Title = "Short Filler", Subtitle = "Other", IntroVocalEnd = null, LyricPosition = TimeSpan.FromSeconds(1.0) });
                    StepFrames(win, ref nowMs, 6);
                    var kafReplayPos = StepPlaybackThroughArtistIntro(win, kafLongIntro, ref nowMs, maxSeconds: 8.0);
                    var kafReplayOk = !win.IsKafIntroActiveForTest
                        && win.IsIntroTideActiveForTest
                        && win.IntroTideProgressForTest < 0.05
                        && win.IntroTideAlphaForTest < 0.15;

                    // 初音未来 M04 与 Alan Walker AW-2 同步验证
                    var mikuLongIntro = baseIntro with
                    {
                        Title = "Tell Your World",
                        Subtitle = "Hatsune Miku",
                        AccentColor = Color.FromRgb(0x52, 0xDC, 0xFF),
                        IntroVocalEnd = TimeSpan.FromSeconds(15),
                        LyricPosition = TimeSpan.Zero,
                    };
                    var mikuEndPos = StepPlaybackThroughArtistIntro(win, mikuLongIntro, ref nowMs, maxSeconds: 8.0);
                    var mikuHandoffOk = !win.IsMikuIntroActiveForTest
                        && win.IsIntroTideActiveForTest
                        && win.IntroTideProgressForTest < 0.05
                        && win.IntroTideAlphaForTest < 0.15;
                    if (!string.IsNullOrWhiteSpace(shotDir))
                    {
                        var mikuShotPos = mikuEndPos;
                        AdvancePlayback(win, mikuLongIntro, ref mikuShotPos, 4.40, ref nowMs);
                        SaveShot(win, Path.Combine(shotDir, "04-dark-miku-mid.png"));
                    }

                    var awLongIntro = baseIntro with
                    {
                        Title = "Faded",
                        Subtitle = "Alan Walker",
                        AccentColor = Color.FromRgb(0x64, 0xA8, 0xFF),
                        IntroVocalEnd = TimeSpan.FromSeconds(15),
                        LyricPosition = TimeSpan.Zero,
                    };
                    var awEndPos = StepPlaybackThroughArtistIntro(win, awLongIntro, ref nowMs, maxSeconds: 8.0);
                    var awHandoffOk = !win.IsAlanWalkerIntroActiveForTest
                        && win.IsIntroTideActiveForTest
                        && win.IntroTideProgressForTest < 0.05
                        && win.IntroTideAlphaForTest < 0.15;

                    // 艺人开场结束后剩余时间 <5s（12s 前奏自 1.6s 起播 → 谢幕时 ~7.8s，仅剩 ~4.2s < 5s）：仍遵守 5s 门禁不强起短命水波
                    var kafShortRem = kafLongIntro with
                    {
                        Title = "Short Remaining After Kaf",
                        IntroVocalEnd = TimeSpan.FromSeconds(12),
                        LyricPosition = TimeSpan.FromSeconds(1.6),
                    };
                    var kafShortEndPos = StepPlaybackThroughArtistIntro(win, kafShortRem, ref nowMs, maxSeconds: 8.0);
                    AdvancePlayback(win, kafShortRem, ref kafShortEndPos, 0.30, ref nowMs);
                    var kafShortRemBlocked = !win.IsKafIntroActiveForTest
                        && !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible;

                    results.Add((
                        "STA 4g. 艺人开场（花譜/初音/AW）谢幕后接前奏水波：从最左 0% 柔缓浮现不跳至 1/3，含同曲重播、回拖与 <5s 拦截",
                        originMathOk && kafHiddenDuringIntro && kafStartsAtLeftEdge && kafSmoothFadeIn && kafFullBloom
                        && kafMidOk && kafSeekBackOk && kafAfterSeekBackOk && kafNearShore && kafEbbHandoffOk
                        && kafReplayOk && mikuHandoffOk && awHandoffOk && kafShortRemBlocked,
                        $"math={originMathOk}, hidden={kafHiddenDuringIntro}, startEdge={kafStartsAtLeftEdge}(orig={kafOriginSec:F2},prog={kafHandoffProg:F3},a={kafHandoffAlpha:F3}), fade={kafSmoothFadeIn}(a={kafMidFadeAlpha:F3},p={kafMidFadeProg:F3}), bloom={kafFullBloom}, mid={kafMidOk}({kafMidProgress:F2}), seekBack={kafSeekBackOk}({kafSeekBackProg:F3})->{kafAfterSeekBackOk}, shore={kafNearShore}, ebb={kafEbbHandoffOk}, replay={kafReplayOk}(t={kafReplayPos:F2}), miku={mikuHandoffOk}(t={mikuEndPos:F2}), aw={awHandoffOk}(t={awEndPos:F2}), shortBlocked={kafShortRemBlocked}"));

                    // 4e. 全局「减弱动态效果」（MotionPreferences.UserReducedMotion）：同时取消间奏彩窗与前奏水波并退回歌名
                    win.SetIntroSpectrumForTest(beatSpec);
                    // 先进入正常间奏玫瑰彩窗
                    var roseAct = baseIntro with
                    {
                        Title = "Interlude Calm Check",
                        IntroVocalEnd = null,
                        Lyric = null,
                        Cue = new LyricCue(TimeSpan.FromSeconds(40), 0, TimeSpan.FromSeconds(56)),
                        LyricPosition = TimeSpan.FromSeconds(46),
                    };
                    win.SetActivityForTest(roseAct);
                    StepFrames(win, ref nowMs, 55);
                    var roseWasActive = win.InterludeRose.Opacity > 0.85 && win.TitleGroup.Opacity < 0.2;

                    // 打开应用内全局减弱动态（解除测试 override，使 UserReducedMotion 生效）
                    MotionPreferences.ReducedMotionOverrideForTest = null;
                    MotionPreferences.UserReducedMotion = true;
                    win.OnReducedMotionChanged();
                    StepFrames(win, ref nowMs, 6);

                    var roseCanceledClean = MotionPreferences.IsReducedMotion
                        && win.InterludeRose.Opacity == 0
                        && win.RoseWings.Opacity == 0
                        && win.TitleGroup.Opacity > 0.95
                        && !win.IsRenderHooked;

                    if (!string.IsNullOrWhiteSpace(shotDir))
                        SaveShot(win, Path.Combine(shotDir, "07a-rm-interlude-canceled.png"));

                    // 再验证减弱动态下进入 ≥12s 长前奏：同样彻底取消水波，保持清晰标题与 0% CPU
                    win.SetActivityForTest(baseIntro with { Title = "Reduced Motion Intro", LyricPosition = TimeSpan.FromSeconds(9.0) });
                    StepFrames(win, ref nowMs, 25);
                    var introCanceledUnderRm = !win.IsIntroTideActiveForTest
                        && !win.IsIntroEbbActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible
                        && win.TitleGroup.Opacity > 0.95
                        && !win.IsRenderHooked;

                    if (!string.IsNullOrWhiteSpace(shotDir))
                        SaveShot(win, Path.Combine(shotDir, "07b-rm-intro-canceled.png"));

                    // 验证运行中的前奏水波在用户中途打开减弱动态时也能瞬间清零
                    MotionPreferences.UserReducedMotion = false;
                    MotionPreferences.ReducedMotionOverrideForTest = false;
                    win.OnReducedMotionChanged();
                    win.SetActivityForTest(baseIntro with { Title = "Live Toggle RM", LyricPosition = TimeSpan.FromSeconds(8.5) });
                    StepFrames(win, ref nowMs, 25);
                    var liveTideWasOn = win.IsIntroTideActiveForTest && win.IntroLiquidTide.Visibility == Visibility.Visible;

                    MotionPreferences.ReducedMotionOverrideForTest = null;
                    MotionPreferences.UserReducedMotion = true;
                    win.OnReducedMotionChanged();
                    StepFrames(win, ref nowMs, 4);
                    var liveTideCanceled = !win.IsIntroTideActiveForTest
                        && win.IntroLiquidTide.Visibility != Visibility.Visible
                        && win.CompactTitle.Foreground is SolidColorBrush
                        && !win.IsRenderHooked;

                    results.Add((
                        "STA 4e. 全局减弱动态开关：同时彻底取消间奏玫瑰彩窗与前奏水波，回归清晰歌名且 0% 空闲 CPU",
                        roseWasActive && roseCanceledClean && introCanceledUnderRm && liveTideWasOn && liveTideCanceled,
                        $"roseWasOn={roseWasActive}, roseCanceled={roseCanceledClean}(roseOp={win.InterludeRose.Opacity:F2},titleOp={win.TitleGroup.Opacity:F2},hooked={win.IsRenderHooked}), introBlocked={introCanceledUnderRm}, liveWasOn={liveTideWasOn}, liveCanceled={liveTideCanceled}"));
                }
                finally
                {
                    win.SetIntroSpectrumForTest(null);
                    win.Close();
                    FlushDispatcher(DispatcherPriority.Loaded);
                }

                // 4f. SettingsWindow 通用页：减弱动态开关存在、切换回调生效并导出 2x 设置页截图
                MotionPreferences.UserReducedMotion = false;
                MotionPreferences.ReducedMotionOverrideForTest = false;
                results.Add(CheckSettingsWindowReducedMotionToggle(shotDir));
            }
            catch (Exception ex)
            {
                results.Add(("STA 执行异常", false, ex.ToString()));
            }
            finally
            {
                MotionPreferences.UserReducedMotion = prevUser;
                MotionPreferences.ReducedMotionOverrideForTest = prevOverride;
                Loc.SetLanguage(prevLang, notify: false);
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(45_000))
            results.Add(("STA 线程超时", false, "超过 45 秒未完成"));

        return results;
    }

    private static (string Name, bool Ok, string Detail) CheckRendererPhysicsAndAlloc()
    {
        // 调色板区分度（黑/白双岛 × 普通/花譜/初音）
        var pDefDark = IntroLiquidTideView.ResolvePalette(IslandWindow.ArtistIntroKind.None, Color.FromRgb(0x40, 0x90, 0xFF), 0.0);
        var pDefLight = IntroLiquidTideView.ResolvePalette(IslandWindow.ArtistIntroKind.None, Color.FromRgb(0x40, 0x90, 0xFF), 1.0);
        var pKafDark = IntroLiquidTideView.ResolvePalette(IslandWindow.ArtistIntroKind.Kaf, null, 0.0);
        var pMikuDark = IntroLiquidTideView.ResolvePalette(IslandWindow.ArtistIntroKind.Miku, null, 0.0);
        var palettesDistinct = pDefDark.Accent != pKafDark.Accent
            && pKafDark.Accent != pMikuDark.Accent
            && pDefDark.Gold != pDefLight.Gold;

        // 标题掠光画刷原地复用（同引用 0 分配）
        LinearGradientBrush? gleam = null;
        var g1 = IntroLiquidTideView.UpdateTitleGleamBrush(ref gleam, Colors.White, IslandWindow.ArtistIntroKind.None, null, 0.0, 80.0, 160.0, 0.9, 0.2, 0.6);
        var g2 = IntroLiquidTideView.UpdateTitleGleamBrush(ref gleam, Colors.White, IslandWindow.ArtistIntroKind.None, null, 0.0, 110.0, 160.0, 0.9, 0.4, 0.8);
        var gleamReused = ReferenceEquals(g1, g2) && g1.StartPoint.X != 80.0 - 38.0;

        // 6 频段音律物理响应 + 零堆分配 + 2x 离屏实绘像素递增
        var view = new IntroLiquidTideView { Width = 340, Height = 40 };
        view.Measure(new Size(340, 40));
        view.Arrange(new Rect(0, 0, 340, 40));

        float[] beat = [0.92f, 0.78f, 0.72f, 0.64f, 0.85f, 0.80f];
        for (var i = 0; i < 15; i++)
        {
            view.StepAndUpdate(0.016, beat, 340, 40, 0.0, IslandWindow.ArtistIntroKind.None, null, 0.25, 1.0, 0.0, 0.0, 0.0, isPlaying: true, inEbbHandoff: false);
        }
        var energyBeat = view.TotalEnergyForTest;
        var surgeBeat = view.SurgeOffsetForTest;

        // 测量 StepAndUpdate 连续 60 帧堆分配（必须严格 0 字节）
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 60; i++)
        {
            view.StepAndUpdate(0.008, beat, 340, 40, 0.0, IslandWindow.ArtistIntroKind.None, null, 0.25 + (i * 0.005), 1.0, 0.0, 0.0, 0.0, isPlaying: true, inEbbHandoff: false);
        }
        var stepAllocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        // 验证 ReusablePolygon 原地更新确实让 2x 实绘右半区非透明像素显著增多
        int CountRightHalfVisiblePixels(double progress)
        {
            view.StepAndUpdate(0.016, beat, 340, 40, 0.0, IslandWindow.ArtistIntroKind.None, null, progress, 1.0, 0.0, 0.0, 0.0, isPlaying: true, inEbbHandoff: false);
            view.UpdateLayout();
            var rtb = new RenderTargetBitmap(680, 80, 192, 192, PixelFormats.Pbgra32);
            rtb.Render(view);
            var px = new byte[680 * 80 * 4];
            rtb.CopyPixels(px, 680 * 4, 0);
            var count = 0;
            for (var y = 0; y < 80; y++)
            {
                var row = y * 680 * 4;
                for (var x = 360; x < 640; x++)
                {
                    if (px[row + (x * 4) + 3] > 18) count++;
                }
            }
            return count;
        }

        var rightPxAt25 = CountRightHalfVisiblePixels(0.25);
        var rightPxAt80 = CountRightHalfVisiblePixels(0.80);

        // 暂停静音后涌浪平滑归零，IsAnimating 归 false
        float[] zero = [0f, 0f, 0f, 0f, 0f, 0f];
        for (var i = 0; i < 120; i++)
        {
            view.StepAndUpdate(0.016, zero, 340, 40, 0.0, IslandWindow.ArtistIntroKind.None, null, 0.80, 1.0, 0.0, 0.0, 0.0, isPlaying: false, inEbbHandoff: false);
        }
        var settledWhenPaused = !view.IsAnimating && Math.Abs(view.SurgeOffsetForTest) < 0.08;

        var ok = palettesDistinct
            && gleamReused
            && energyBeat > 0.45 && surgeBeat > 1.2
            && stepAllocBytes == 0
            && rightPxAt80 > rightPxAt25 + 4000
            && settledWhenPaused;

        return (
            "STA 4a. IntroLiquidTideView：6频段真实律动、0字节/帧 StepAndUpdate 分配、画刷复用、2x实绘几何随进度推进与暂停归寂",
            ok,
            $"pal={palettesDistinct}, gleamReuse={gleamReused}, energy={energyBeat:F2}, surge={surgeBeat:F2}, alloc={stepAllocBytes}B, rightPx={rightPxAt25}->{rightPxAt80}, pausedIdle={settledWhenPaused}");
    }

    private static (string Name, bool Ok, string Detail) CheckSettingsWindowReducedMotionToggle(string? shotDir)
    {
        Loc.SetLanguage(UiLanguage.Zh, notify: false);
        var cfg = new AppConfig { ReducedMotion = false };
        var callbackCount = 0;
        var lastVal = false;
        var bridge = new SettingsBridge
        {
            Config = cfg,
            ToggleExpanded = () => { },
            Exit = () => { },
            ResetPosition = () => { },
            OpenClipboardShelf = () => { },
            OpenFilesShelf = () => { },
            SetDotMode = v => cfg.DotMode = v,
            SetDotClickOnly = v => cfg.DotClickOnly = v,
            SetHoverAutoExpand = v => cfg.HoverAutoExpand = v,
            SetReducedMotion = v => { callbackCount++; lastVal = v; cfg.ReducedMotion = v; },
            SetChristmasHatEnabled = v => cfg.ChristmasHatEnabled = v,
            SetMedia = v => cfg.MediaEnabled = v,
            SetAirPodsEnabled = v => cfg.AirPodsEnabled = v,
            SetShelfEnabled = v => cfg.ShelfEnabled = v,
            IsProviderEnabled = _ => true,
            SetProviderEnabled = (_, _) => { },
            SetPulse = v => cfg.PulseEnabled = v,
            SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
            SetLyrics = v => cfg.LyricsEnabled = v,
            SetLyricTranslation = v => cfg.LyricTranslation = v,
            SetLyricOffset = v => cfg.LyricOffsetMs = v,
            SetLyricOffsetHeadphone = v => cfg.LyricOffsetHeadphoneMs = v,
            SetLyricAutoLatencyEnabled = v => cfg.LyricAutoLatencyEnabled = v,
            SetWeather = v => cfg.WeatherEnabled = v,
            SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
            HotkeyLabel = _ => string.Empty,
            SetHotkey = (_, spec) => spec,
            SubscribeHotkeyFired = _ => { },
            UnsubscribeHotkeyFired = _ => { },
            SetAutoStart = _ => true,
            AutoStartEnabled = () => false,
            SetStartMenu = _ => true,
            StartMenuRegistered = () => false,
            OpenConfigFolder = () => { },
            Providers = [],
        };

        var win = new SettingsWindow(bridge);
        try
        {
            win.SelectTabForTest(0);
            FlushDispatcher(DispatcherPriority.Loaded);

            var box = win.FindName("ReducedMotionBox") as System.Windows.Controls.CheckBox;
            var hint = win.FindName("ReducedMotionHintText") as System.Windows.Controls.TextBlock;
            var foundOk = box is not null && hint is not null
                && box.Visibility == Visibility.Visible
                && box.IsChecked == false
                && hint.Text.Contains("玫瑰彩窗", StringComparison.Ordinal);

            if (box is not null)
            {
                box.IsChecked = true;
                FlushDispatcher(DispatcherPriority.Background);
            }

            var toggledOk = callbackCount == 1 && lastVal && cfg.ReducedMotion;

            if (!string.IsNullOrWhiteSpace(shotDir) && win.Content is FrameworkElement root)
            {
                root.Measure(new Size(860, 680));
                root.Arrange(new Rect(0, 0, 860, 680));
                root.UpdateLayout();
                var rtb = new RenderTargetBitmap(860 * 2, 680 * 2, 192, 192, PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(shotDir, "08-settings-general-reduced-motion.png"));
                enc.Save(fs);
            }

            return (
                "STA 4f. SettingsWindow 通用页：减弱动态开关与说明文字渲染完整，点击直达 SetReducedMotion 回调",
                foundOk && toggledOk,
                $"found={foundOk}, cb={callbackCount}, lastVal={lastVal}, cfg={cfg.ReducedMotion}");
        }
        finally
        {
            if (!win.IsClosedForTest)
                win.Close();
            FlushDispatcher(DispatcherPriority.Loaded);
        }
    }

    private static void StepFrames(IslandWindow win, ref long nowMs, int count)
    {
        for (var i = 0; i < count; i++)
        {
            nowMs += 16;
            win.StepRenderFrameForTest(0.016);
        }
    }

    private static double StepPlaybackThroughArtistIntro(
        IslandWindow win,
        IslandActivity baseTrack,
        ref long nowMs,
        double maxSeconds)
    {
        var posSec = baseTrack.LyricPosition.TotalSeconds;
        win.SetActivityForTest(baseTrack);
        return FinishArtistIntroPlayback(win, baseTrack, posSec, ref nowMs, maxSeconds);
    }

    private static double FinishArtistIntroPlayback(
        IslandWindow win,
        IslandActivity baseTrack,
        double posSec,
        ref long nowMs,
        double maxSeconds)
    {
        var elapsed = 0.0;
        var sincePush = 0.0;
        while (elapsed < maxSeconds && (win.IsKafIntroActiveForTest || win.IsMikuIntroActiveForTest || win.IsAlanWalkerIntroActiveForTest))
        {
            nowMs += 16;
            posSec += 0.016;
            elapsed += 0.016;
            sincePush += 0.016;
            if (sincePush >= 0.096)
            {
                sincePush = 0.0;
                win.SetActivityForTest(baseTrack with { LyricPosition = TimeSpan.FromSeconds(posSec) });
            }
            win.StepRenderFrameForTest(0.016);
        }
        return posSec;
    }

    private static void AdvancePlayback(
        IslandWindow win,
        IslandActivity baseTrack,
        ref double posSec,
        double seconds,
        ref long nowMs)
    {
        var steps = Math.Max(1, (int)Math.Round(seconds / 0.016));
        var sincePush = 0.0;
        for (var i = 0; i < steps; i++)
        {
            nowMs += 16;
            posSec += 0.016;
            sincePush += 0.016;
            if (sincePush >= 0.096 || i == steps - 1)
            {
                sincePush = 0.0;
                win.SetActivityForTest(baseTrack with { LyricPosition = TimeSpan.FromSeconds(posSec) });
            }
            win.StepRenderFrameForTest(0.016);
        }
    }

    private static void LayoutWindow(IslandWindow win)
    {
        var w = !double.IsNaN(win.Width) && win.Width > 0 ? win.Width : 880.0;
        var h = Math.Max(168.0, win.CanvasHeight + 28.0);
        win.IslandBody.Measure(new Size(w, h));
        win.IslandBody.Arrange(new Rect(0, 0, w, h));
        win.IslandBody.UpdateLayout();
    }

    private static void SaveShot(IslandWindow win, string path)
    {
        LayoutWindow(win);
        const int w = 520;
        const int h = 112;
        var bw = !double.IsNaN(win.Width) && win.Width > 0 ? win.Width : 880.0;
        var bh = Math.Max(168.0, win.CanvasHeight + 28.0);
        var cropX = (bw - w) * 0.5;
        var cropY = Math.Max(0.0, (bh - h) * 0.5);
        var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(0xF1, 0xEE, 0xE6));
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            var vb = new VisualBrush(win.IslandBody)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(cropX, cropY, w, h),
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static BitmapSource CreateCoverBitmap(Color c0, Color c1)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var g = new LinearGradientBrush(c0, c1, 45);
            g.Freeze();
            dc.DrawRectangle(g, null, new Rect(0, 0, 64, 64));
        }
        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static void EnsureWpfApplication()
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
    }

    private static void FlushDispatcher(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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
