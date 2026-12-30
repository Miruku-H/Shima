using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Rendering;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

/// <summary>
/// 间奏彩窗（Rose Window）识别精准度与防前后跳变专项回归自检：
/// 覆盖 LRC/YRC/TTML 间奏占位符识别、RoseInterludeStabilizer 边界滞回与防回弹、
/// MediaSessionProvider 真实 SMTC 抖动端到端链路、RoseClockTracker + WPF STA IslandWindow 进度单调性、
/// 真实前/后跳转即时对齐、样式锁定以及暂停/恢复稳定性。
/// 全部用例零写盘污染真实 %APPDATA%\Shima\config.json。
/// </summary>
public sealed class RoseSyncTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(RoseSyncTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== 间奏彩窗（Rose Window）识别与防前后跳变专项自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. LRC / YRC / TTML 间奏识别精准度：纯音符、间奏标记、尾部占位裁剪与防误伤 ----
        {
            var lrcWithMarkers = Lyrics.Parse("""
                [00:03.00]♪
                [00:08.00]Music makes me feel alive
                [00:13.00]♪
                [00:16.00]Solo dance in the dark
                [00:20.00]♪
                [00:25.00]~
                [00:34.00]Back from the first interlude
                [00:38.00](Guitar Solo)
                [00:52.00]Back from guitar solo
                [00:56.00]（间奏）
                [01:10.00]Final vocal line
                [01:15.00]♪
                """);

            var introMarker = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(5));
            var realMusicLine = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(10));
            var shortSymbolGap = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(14.5));
            var realSoloLine = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(17));
            var mergedSymbolRose = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(27));
            var guitarSoloRose = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(44));
            var zhInterludeRose = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(62));
            var outroSymbol = Lyrics.ResolveDisplay(lrcWithMarkers, TimeSpan.FromSeconds(78));

            var yrcPaddedSymbol = Lyrics.ParseYrc("""
                [10000,18000](10000,1200,0)Hold (11200,1800,0)on(13000,15000,0)♪
                [20000,2000](20000,2000,0)(Guitar Solo)
                [28000,3000](28000,3000,0)Next vocal
                """);
            var yrcRose = Lyrics.ResolveDisplay(yrcPaddedSymbol, TimeSpan.FromSeconds(21));

            var ttmlPaddedSymbol = Lyrics.ParseTtml("""
                <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
                  <p begin="00:10.000" end="00:28.000"><span begin="00:10.000" end="00:13.000">Echoes</span><span begin="00:13.000" end="00:28.000"> ♪ </span></p>
                  <p begin="00:18.000" end="00:22.000"><span>~</span></p>
                  <p begin="00:28.000" end="00:31.000"><span begin="00:28.000" end="00:31.000">After break</span></p>
                </div></body></tt>
                """);
            var ttmlRose = Lyrics.ResolveDisplay(ttmlPaddedSymbol, TimeSpan.FromSeconds(20));

            var ok1 = introMarker.Line is null && introMarker.Cue is null
                && realMusicLine.Line?.Text == "Music makes me feel alive" && realMusicLine.Cue?.End is null
                && shortSymbolGap.Line?.Text == "Music makes me feel alive" && shortSymbolGap.Cue?.End is null
                && realSoloLine.Line?.Text == "Solo dance in the dark" && realSoloLine.Cue?.End is null
                && mergedSymbolRose.Line is null && mergedSymbolRose.Cue == new LyricCue(TimeSpan.FromSeconds(20), 0, TimeSpan.FromSeconds(34))
                && guitarSoloRose.Line is null && guitarSoloRose.Cue == new LyricCue(TimeSpan.FromSeconds(38), 0, TimeSpan.FromSeconds(52))
                && zhInterludeRose.Line is null && zhInterludeRose.Cue == new LyricCue(TimeSpan.FromSeconds(56), 0, TimeSpan.FromSeconds(70))
                && outroSymbol.Line is null && outroSymbol.Cue is null
                && yrcRose.Line is null && yrcRose.Cue == new LyricCue(TimeSpan.FromSeconds(13), 0, TimeSpan.FromSeconds(28))
                && ttmlRose.Line is null && ttmlRose.Cue == new LyricCue(TimeSpan.FromSeconds(13), 0, TimeSpan.FromSeconds(28));

            Check("LRC/YRC/TTML 准确识别 ♪/~/间奏/(Guitar Solo) 为真实间奏并合并连续占位，不误伤真实歌词与前尾奏",
                ok1,
                $"intro={introMarker.Cue}, music={realMusicLine.Line?.Text}, short={shortSymbolGap.Line?.Text}, merged={mergedSymbolRose.Cue}, guitar={guitarSoloRose.Cue}, zh={zhInterludeRose.Cue}, yrc={yrcRose.Cue}, ttml={ttmlRose.Cue}");
        }

        // ---- 2. RoseInterludeStabilizer：边界抖动不反复进出、间奏内单调不倒走、预展开锁存、退场防回弹 ----
        {
            var lines = Lyrics.Parse("""
                [00:10.00]Before interlude
                [00:18.00]
                [00:30.00]After interlude
                [00:36.00]Next line
                """);
            var expectedCue = new LyricCue(TimeSpan.FromSeconds(18), 0, TimeSpan.FromSeconds(30));
            var stab = new RoseInterludeStabilizer();

            long tick = 10_000;
            // 进入间奏边界 18.05s，随后立刻出现 -650ms / -350ms 反向抖动（落回 17.40s）
            var e0 = stab.Resolve(lines, TimeSpan.FromMilliseconds(18_050), true, 1.0, tick, 0, false);
            tick += 110;
            var e1 = stab.Resolve(lines, TimeSpan.FromMilliseconds(17_400), true, 1.0, tick, 0, false);
            tick += 110;
            var e2 = stab.Resolve(lines, TimeSpan.FromMilliseconds(17_700), true, 1.0, tick, 0, false);
            tick += 110;
            var e3 = stab.Resolve(lines, TimeSpan.FromMilliseconds(18_380), true, 1.0, tick, 0, false);

            var entryHeldOk = e0.Cue == expectedCue
                && e1.Cue == expectedCue && e1.Position >= e0.Position
                && e2.Cue == expectedCue && e2.Position >= e1.Position
                && e3.Cue == expectedCue && e3.Position >= e2.Position;

            // 间奏中段连续 ±200ms..±800ms 剧烈前后抖动：必须严格单调且绝不瞬移超过每帧阻尼上限
            var monotonic = true;
            var stayedInRose = true;
            var noWildForwardJump = true;
            var prevPos = e3.Position;
            var baseMediaMs = 18_380.0;
            int[] wobbles = [700, -750, 620, -680, 400, -500, 800, -800, 250, -300, 0, 500, -450, 0];
            for (var i = 0; i < wobbles.Length; i++)
            {
                tick += 110;
                baseMediaMs += 110;
                var noisyPos = TimeSpan.FromMilliseconds(baseMediaMs + wobbles[i]);
                var res = stab.Resolve(lines, noisyPos, true, 1.0, tick, 0, false);
                if (res.Cue != expectedCue) stayedInRose = false;
                if (res.Position < prevPos) monotonic = false;
                if ((res.Position - prevPos).TotalMilliseconds > 260.0) noWildForwardJump = false;
                prevPos = res.Position;
            }

            // 预展开边界（29.75s <= 280ms 剩余）锁存：即使回跳 -700ms 到 29.05s 也不得取消 OpeningAfterInterlude
            var stabPre = new RoseInterludeStabilizer();
            long preTick = 20_000;
            var p0 = stabPre.Resolve(lines, TimeSpan.FromMilliseconds(29_750), true, 1.0, preTick, 0, false);
            preTick += 110;
            var p1 = stabPre.Resolve(lines, TimeSpan.FromMilliseconds(29_050), true, 1.0, preTick, 0, false);
            var preOpenStillLatched = p0.Cue == expectedCue
                && p1.Cue == expectedCue
                && (expectedCue.End!.Value - p0.Position).TotalMilliseconds <= IslandActivity.RosePreOpenLeadMs
                && (expectedCue.End!.Value - p1.Position).TotalMilliseconds <= IslandActivity.RosePreOpenLeadMs
                && p1.Position >= p0.Position;

            // 自然跨过 30.00s 退出到下一句歌词后，紧接着收到 -650ms 回跳（29.35s）不得弹回已结束的彩窗
            preTick += 300;
            var pExit = stabPre.Resolve(lines, TimeSpan.FromMilliseconds(30_150), true, 1.0, preTick, 0, false);
            preTick += 110;
            var pBounceBack = stabPre.Resolve(lines, TimeSpan.FromMilliseconds(29_350), true, 1.0, preTick, 0, false);
            var exitGuardOk = pExit.Cue?.End is null && pExit.Line?.Text == "After interlude"
                && pBounceBack.Cue?.End is null && pBounceBack.Line?.Text == "After interlude";

            Check("RoseInterludeStabilizer 拦截 ±200~±800ms 抖动、入口/预展开/退场边界零反复横跳且严格单调",
                entryHeldOk && monotonic && stayedInRose && noWildForwardJump && preOpenStillLatched && exitGuardOk,
                $"entry={entryHeldOk}, mono={monotonic}, stayed={stayedInRose}, noJump={noWildForwardJump}, preOpen={preOpenStillLatched}, exitGuard={exitGuardOk}");

            // ---- 3. 真实用户跳转（>= 2.0s 前/后跳、跳出间奏、回拖进间奏、偏移变更与暂停/恢复）立即精准重同步 ----
            var stabSeek = new RoseInterludeStabilizer();
            long sTick = 30_000;
            var sIn = stabSeek.Resolve(lines, TimeSpan.FromSeconds(25), true, 1.0, sTick, 0, false);
            // 间奏内真实回拖 -3.0s（25s -> 22s）
            sTick += 110;
            var sBackIn = stabSeek.Resolve(lines, TimeSpan.FromSeconds(22), true, 1.0, sTick, 0, false);
            // 间奏内真实前跳 +4.0s（22s -> 26s）
            sTick += 110;
            var sFwdIn = stabSeek.Resolve(lines, TimeSpan.FromSeconds(26), true, 1.0, sTick, 0, false);
            // 真实回拖离开间奏（26s -> 12s）
            sTick += 110;
            var sBackOut = stabSeek.Resolve(lines, TimeSpan.FromSeconds(12), true, 1.0, sTick, 0, false);
            // 真实前跳回间奏并自然退出，随后真实回拖 -5.0s（30.2s -> 25.0s）重新进入间奏
            sTick += 110;
            _ = stabSeek.Resolve(lines, TimeSpan.FromMilliseconds(29_900), true, 1.0, sTick, 0, false);
            sTick += 200;
            var sNatExit = stabSeek.Resolve(lines, TimeSpan.FromMilliseconds(30_200), true, 1.0, sTick, 0, false);
            sTick += 110;
            var sReenterByRealSeek = stabSeek.Resolve(lines, TimeSpan.FromSeconds(25), true, 1.0, sTick, 0, false);

            // 暂停 15 秒后恢复：不前漂也不回弹
            sTick += 110;
            var sPause = stabSeek.Resolve(lines, TimeSpan.FromMilliseconds(24_800), false, 1.0, sTick, 0, false);
            sTick += 15_000;
            var sResume = stabSeek.Resolve(lines, TimeSpan.FromMilliseconds(24_800), true, 1.0, sTick, 0, false);
            // 偏移量变更立即解锁重同步
            sTick += 110;
            var sOffsetChanged = stabSeek.Resolve(lines, TimeSpan.FromMilliseconds(24_500), true, 1.0, sTick, 500, false);

            var seekOk = sIn.Cue == expectedCue
                && sBackIn.Cue == expectedCue && sBackIn.Position == TimeSpan.FromSeconds(22)
                && sFwdIn.Cue == expectedCue && sFwdIn.Position == TimeSpan.FromSeconds(26)
                && sBackOut.Cue?.End is null && sBackOut.Line?.Text == "Before interlude"
                && sNatExit.Line?.Text == "After interlude"
                && sReenterByRealSeek.Cue == expectedCue && sReenterByRealSeek.Position == TimeSpan.FromSeconds(25)
                && sPause.Position == TimeSpan.FromSeconds(25) && sResume.Position == TimeSpan.FromSeconds(25)
                && sOffsetChanged.Position == TimeSpan.FromMilliseconds(24_500);

            Check("真实前/后跳转（>= 2s）、离场/重入、偏移调整与长暂停恢复全部精准同步无锁死",
                seekOk,
                $"backIn={sBackIn.Position}, fwdIn={sFwdIn.Position}, backOut={sBackOut.Line?.Text}, reenter={sReenterByRealSeek.Cue}/{sReenterByRealSeek.Position}, pause={sPause.Position}, resume={sResume.Position}, offset={sOffsetChanged.Position}");
        }

        // ---- 4. MediaSessionProvider 端到端链路：真实 SMTC 剧烈抖动（含显式回退与 3s 单次更新）下彩窗零闪烁且严格单调 ----
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-rose-sync-{Guid.NewGuid():N}");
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

                var dur = TimeSpan.FromSeconds(180);
                var lines = Lyrics.Parse("""
                    [00:10.00]Before drop
                    [00:18.00]♪
                    [00:34.00]After drop
                    """);
                provider.SetSyntheticTrackForTest("Spotify.exe", "Interlude Song", "Artist", trackDuration: dur, isPlayingNow: true);
                provider.SetSyntheticLyricsForTest(lines, bypassTitleHold: true);

                var t0 = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
                var expectedRose = new LyricCue(TimeSpan.FromSeconds(18), 0, TimeSpan.FromSeconds(34));

                // 1) 刚跨过 18.0s 入口，紧接着 SMTC 推送 -450ms / -750ms 原始回退（会穿透 AdvanceTimelinePosition 的 ExplicitBackwardRawSeekMs）
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromMilliseconds(18_100), dur, t0);
                clk += 110;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromMilliseconds(17_650), dur, t0.AddMilliseconds(110));
                clk += 110;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromMilliseconds(17_500), dur, t0.AddMilliseconds(220));
                clk += 110;
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromMilliseconds(18_400), dur, t0.AddMilliseconds(330));

                // 2) 中段剧烈 ±700ms 往返抖动
                var trueMs = 18_400;
                int[] smtcNoise = [650, -700, 550, -600, 750, -500, 200, -350, 0];
                foreach (var noise in smtcNoise)
                {
                    clk += 220;
                    trueMs += 220;
                    provider.PublishSyntheticStateForTest(
                        PlaybackStatus.Playing,
                        TimeSpan.FromMilliseconds(trueMs + noise),
                        dur,
                        t0.AddMilliseconds(clk - 100_000));
                }

                var allInRose = emitted.Count >= 10 && emitted.TrueForAll(a => a.Cue == expectedRose);
                var providerMonotonic = true;
                for (var i = 1; i < emitted.Count; i++)
                {
                    if (emitted[i].LyricPosition < emitted[i - 1].LyricPosition)
                    {
                        providerMonotonic = false;
                        break;
                    }
                }

                // 3) 真实后退跳转 -8.0s 回到人声句（必须立刻退出彩窗）
                clk += 110;
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    TimeSpan.FromSeconds(12),
                    dur,
                    t0.AddMilliseconds(clk - 100_000));
                var exitedOnRealSeek = emitted[^1].Cue?.End is null && emitted[^1].Lyric == "Before drop";

                // 4) 真实前进跳转进间奏，暂停 8 秒后恢复，位置保持稳定
                clk += 110;
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    TimeSpan.FromSeconds(24),
                    dur,
                    t0.AddMilliseconds(clk - 100_000));
                var beforePausePos = emitted[^1].LyricPosition;

                clk += 110;
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Paused,
                    TimeSpan.FromMilliseconds(23_800),
                    dur,
                    t0.AddMilliseconds(clk - 100_000));
                var pausedPos = emitted[^1].LyricPosition;

                clk += 8_000;
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    TimeSpan.FromMilliseconds(23_800),
                    dur,
                    t0.AddMilliseconds(clk - 100_000 - 8_000));
                var resumedPos = emitted[^1].LyricPosition;
                var pauseResumeStable = Math.Abs((pausedPos - beforePausePos).TotalMilliseconds) < 250
                    && resumedPos == pausedPos
                    && emitted[^1].Cue == expectedRose;

                Check("MediaSessionProvider 端到端：SMTC ±700ms 剧烈抖动下彩窗零退出/零倒走，真实跳转与暂停恢复精准响应",
                    allInRose && providerMonotonic && exitedOnRealSeek && pauseResumeStable,
                    $"count={emitted.Count}, allRose={allInRose}, mono={providerMonotonic}, exitSeek={exitedOnRealSeek}({emitted[^1].Lyric}), pauseResume={pauseResumeStable}(before={beforePausePos}, pause={pausedPos}, resume={resumedPos})");
            }
            finally
            {
                provider.Stop();
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        // ---- 5. RoseSelection 艺人延迟补全不重抽 + RoseClockTracker + 真实 WPF STA IslandWindow 渲染校验 ----
        {
            var sel = new RoseSelection(new Random(42));
            var baseRoseAct = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "Nocturne",
                Subtitle = null,
                IsPlaying = true,
                Cue = new LyricCue(TimeSpan.FromSeconds(18), 0, TimeSpan.FromSeconds(30)),
                LyricPosition = TimeSpan.FromSeconds(20),
                WantsMainSlot = true,
            };
            var firstDraw = sel.Observe(baseRoseAct);
            var pickedVariant = sel.Selected;
            var backfillSame = !sel.Observe(baseRoseAct with { Subtitle = "Miruku" }) && sel.Selected == pickedVariant;
            var differentArtistRedraw = sel.Observe(baseRoseAct with { Subtitle = "Other Artist" });

            Check("RoseSelection 同段补全普通艺人不重抽样式，真正换曲/换艺人正常重抽",
                firstDraw && backfillSame && differentArtistRedraw,
                $"first={firstDraw}, backfillSame={backfillSame}, diffRedraw={differentArtistRedraw}");

            var artistPicks = new RoseSelection(new Random(52));
            var kafAct = baseRoseAct with { Subtitle = "花譜" };
            var backfilled = artistPicks.Observe(baseRoseAct) && artistPicks.Selected != RoseVariant.Kaf
                && artistPicks.Observe(kafAct) && artistPicks.IsArtistCorrection && artistPicks.Selected == RoseVariant.Kaf
                && !artistPicks.Observe(baseRoseAct) && !artistPicks.IsArtistCorrection
                && !artistPicks.Observe(kafAct) && artistPicks.Selected == RoseVariant.Kaf;
            var titled = baseRoseAct with { Title = "花譜 - Nocturne" };
            var corrected = artistPicks.Observe(titled) && !artistPicks.IsArtistCorrection && artistPicks.Selected == RoseVariant.Kaf
                && artistPicks.Observe(titled with { Subtitle = "初音未来" }) && artistPicks.IsArtistCorrection
                && artistPicks.Selected != RoseVariant.Kaf;
            Check("同一间奏补全艺人时仅在专属归属变更时切换，歌手字段优先于曲名",
                backfilled && corrected, $"backfilled={backfilled}, corrected={corrected}");

            var aliases = true;
            foreach (var artist in new[] { "花譜", "花谱", "KAF", "かふ", "カフ" })
                aliases &= artistPicks.Observe(baseRoseAct with { Subtitle = artist })
                    && !artistPicks.IsArtistCorrection && artistPicks.Selected == RoseVariant.Kaf;
            var excluded = true;
            foreach (var artist in new[] { "KAFU", "Kafka", "カフェ", "カフカ", "Alan Walker feat. KAF" })
                excluded &= artistPicks.Observe(baseRoseAct with { Subtitle = artist })
                    && !artistPicks.IsArtistCorrection && artistPicks.Selected != RoseVariant.Kaf;
            excluded &= artistPicks.Observe(baseRoseAct with { Title = "百花谱" }) && artistPicks.Selected != RoseVariant.Kaf;
            Check("专属间奏复用开场艺人仲裁，识别花譜别名并排除相似词及更优先艺人",
                aliases && excluded, $"aliases={aliases}, excluded={excluded}");

            // RoseClockTracker 纯时钟：120fps 外推略超前于 110ms 到达的推进样本时绝不锯齿倒走；真实回拖/前跳立即对齐
            var clock = new IslandWindow.RoseClockTracker();
            var cue = new LyricCue(TimeSpan.FromSeconds(18), 0, TimeSpan.FromSeconds(34));
            long tMs = 50_000;
            var c0 = clock.Evaluate(cue, TimeSpan.FromSeconds(20), true, 1.0, tMs);
            var clockMonotonic = true;
            var prevC = c0;
            // 模拟 110ms Provider 样本存在 20~60ms IPC 延迟（新样本单调推进但略落后于 120fps 外推值）及小幅正向波动
            double[] providerSamplesMs = [20_070, 20_160, 20_240, 20_650, 20_690, 20_780, 20_900, 21_010];
            var lastSentSample = TimeSpan.FromSeconds(20);
            foreach (var sampleMs in providerSamplesMs)
            {
                for (var f = 0; f < 12; f++)
                {
                    tMs += 8;
                    var cur = clock.Evaluate(cue, lastSentSample, true, 1.0, tMs);
                    if (cur < prevC) clockMonotonic = false;
                    prevC = cur;
                }
                tMs += 14;
                lastSentSample = TimeSpan.FromMilliseconds(sampleMs);
                var afterSample = clock.Evaluate(cue, lastSentSample, true, 1.0, tMs);
                if (afterSample < prevC) clockMonotonic = false;
                prevC = afterSample;
            }
            // Provider 显式回退（用户偏移/回拖）与 >= 1.5s 真实前跳立即对齐
            tMs += 16;
            var snappedBack = clock.Evaluate(cue, TimeSpan.FromSeconds(19.5), true, 1.0, tMs);
            tMs += 16;
            var snappedFwd = clock.Evaluate(cue, TimeSpan.FromSeconds(25.0), true, 1.0, tMs);

            Check("RoseClockTracker：120fps 外推遇滞后/正向波动样本严格单调零锯齿，显式回退与真跳立即对齐",
                clockMonotonic
                && snappedBack == TimeSpan.FromSeconds(19.5)
                && snappedFwd == TimeSpan.FromSeconds(25.0),
                $"mono={clockMonotonic}, back={snappedBack}, fwd={snappedFwd}");

            // WPF STA 真实全链路（MediaSessionProvider -> ActivityScheduler -> IslandWindow）校验
            var (staOk, staDetail) = RunStaRoseWindowSyncCheck();
            Check("WPF STA 全链路（Provider->Scheduler->IslandWindow）：SMTC ±750ms 抖动下彩窗进度与刻度严格单调、边界不闪烁、样式不重抽，真跳/暂停恢复准确",
                staOk, staDetail);
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static (bool Ok, string Detail) RunStaRoseWindowSyncCheck()
    {
        var ok = false;
        var detail = "STA 未执行";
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
                else
                {
                    Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
                }

                var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-rose-sta-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tmpDir);
                long nowMs = 200_000;
                var provider = new MediaSessionProvider(
                    new RecentMediaStore(tmpDir),
                    netEaseSignalProbe: null,
                    clockMs: () => nowMs,
                    unbiasedClockMs: () => nowMs);
                using var scheduler = new ActivityScheduler(() => nowMs);
                var win = new IslandWindow();
                try
                {
                    win.ClockMsOverrideForTest = () => nowMs;
                    win.Width = 880;
                    win.Height = 200;
                    scheduler.Register(provider);
                    win.BindScheduler(scheduler);

                    var dur = TimeSpan.FromSeconds(180);
                    var lines = Lyrics.Parse("""
                        [00:10.00]Before rose
                        [00:18.00]♪
                        [00:34.00]After rose
                        """);
                    var t0 = new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc);
                    provider.SetSyntheticTrackForTest("Spotify.exe", "Cathedral Sync", "Miruku", trackDuration: dur, isPlayingNow: true);
                    provider.SetSyntheticLyricsForTest(lines, bypassTitleHold: true);

                    void Pump() => win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                    // 进入间奏（22.0s）并跑稳入场弹簧
                    provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, TimeSpan.FromSeconds(22), dur, t0);
                    Pump();
                    for (var i = 0; i < 40; i++)
                    {
                        nowMs += 16;
                        win.StepRenderFrameForTest(0.016);
                    }

                    var lockedVariant = win.InterludeRose.Variant;
                    var prevProgress = win.InterludeRose.Progress;
                    var prevTicks = RoseDialTicks.LitTickCount(prevProgress);
                    var prevPos = win.RoseDisplayedPosForTest;

                    var monotonicProgress = true;
                    var monotonicTicks = true;
                    var variantLocked = true;
                    var stayedVisible = true;

                    // 经真实 MediaSessionProvider 注入持续 ±250ms..±750ms SMTC 抖动样本，每样本间步进 112ms 渲染帧
                    var mediaMs = 22_640.0;
                    int[] jitterSamples = [-350, +680, -750, +500, -650, +300, -400, +200, -250];
                    foreach (var j in jitterSamples)
                    {
                        provider.PublishSyntheticStateForTest(
                            PlaybackStatus.Playing,
                            TimeSpan.FromMilliseconds(mediaMs + j),
                            dur,
                            t0.AddMilliseconds(nowMs - 200_000));
                        Pump();
                        for (var f = 0; f < 7; f++)
                        {
                            nowMs += 16;
                            mediaMs += 16;
                            win.StepRenderFrameForTest(0.016);

                            var p = win.InterludeRose.Progress;
                            var ticks = RoseDialTicks.LitTickCount(p);
                            if (p < prevProgress - 1e-9 || win.RoseDisplayedPosForTest < prevPos)
                                monotonicProgress = false;
                            if (ticks < prevTicks)
                                monotonicTicks = false;
                            if (win.InterludeRose.Variant != lockedVariant)
                                variantLocked = false;
                            if (win.InterludeRose.Opacity < 0.85)
                                stayedVisible = false;

                            prevProgress = p;
                            prevTicks = ticks;
                            prevPos = win.RoseDisplayedPosForTest;
                        }
                    }

                    // 真实回拖 -4.0s（>= 1.5s）必须立刻降低 Progress 且保留同样式
                    var seekBackTarget = prevPos - TimeSpan.FromSeconds(4);
                    provider.PublishSyntheticStateForTest(
                        PlaybackStatus.Playing,
                        seekBackTarget,
                        dur,
                        t0.AddMilliseconds(nowMs - 200_000));
                    Pump();
                    nowMs += 16;
                    win.StepRenderFrameForTest(0.016);
                    var realSeekBackOk = win.InterludeRose.Progress < prevProgress - 0.15
                        && win.InterludeRose.Variant == lockedVariant;

                    // 暂停 5 秒期间进度冻结不动，恢复后平滑前进
                    var pausedTarget = TimeSpan.FromSeconds(24);
                    provider.PublishSyntheticStateForTest(
                        PlaybackStatus.Paused,
                        pausedTarget,
                        dur,
                        t0.AddMilliseconds(nowMs - 200_000));
                    Pump();
                    nowMs += 16;
                    win.StepRenderFrameForTest(0.016);
                    var pausedProg = win.InterludeRose.Progress;
                    nowMs += 5_000;
                    win.StepRenderFrameForTest(0.016);
                    var stillPausedProg = win.InterludeRose.Progress;

                    provider.PublishSyntheticStateForTest(
                        PlaybackStatus.Playing,
                        pausedTarget,
                        dur,
                        t0.AddMilliseconds(nowMs - 200_000 - 5_000));
                    Pump();
                    nowMs += 16;
                    win.StepRenderFrameForTest(0.016);
                    var resumeProg0 = win.InterludeRose.Progress;
                    for (var i = 0; i < 6; i++)
                    {
                        nowMs += 16;
                        win.StepRenderFrameForTest(0.016);
                    }
                    var resumeProgAfter = win.InterludeRose.Progress;
                    var pauseOk = Math.Abs(stillPausedProg - pausedProg) < 1e-6
                        && Math.Abs(resumeProg0 - pausedProg) < 0.002
                        && resumeProgAfter > resumeProg0 + 0.004;

                    ok = monotonicProgress && monotonicTicks && variantLocked && stayedVisible && realSeekBackOk && pauseOk;
                    detail = $"monoP={monotonicProgress}, monoTicks={monotonicTicks}, varLock={variantLocked}, vis={stayedVisible}, seekBack={realSeekBackOk}, pause={pauseOk}(p={pausedProg:F4},still={stillPausedProg:F4},res0={resumeProg0:F4},res1={resumeProgAfter:F4})";
                }
                finally
                {
                    win.Close();
                    provider.Stop();
                    try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
                }
            }
            catch (Exception ex)
            {
                ok = false;
                detail = ex.ToString();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(20_000)) return (false, "STA 超时");
        return (ok, detail);
    }
}
