using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using Shima.Providers;
using Shima.Rendering;

namespace Shima.Tests;

/// <summary>
/// Unit, integration, 0% idle/reduced-motion CPU, and 2× real WPF visual screenshot verification
/// for Shima's native 120fps Model Tier Flowing-Light FX (Rev 4 + Rev 5 randomized 4-variant particles).
/// Strictly respects <c>AppConfig.BlockDefaultPathWritesForTests</c> (zero real config pollution).
/// </summary>
public sealed class ModelTierFxTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(ModelTierFxTests), () => Run(), output);

    [Xunit.Fact]
    public void BackgroundSongCannotResizeCodexPeek()
    {
        using var guard = new ShimaTestHarness.ConfigGuardScope(nameof(BackgroundSongCannotResizeCodexPeek));
        using var scene = new TrackSceneFixture();
        ShimaTestHarness.RunSta(() =>
        {
            ShimaTestHarness.EnsureWpfApplication();
            var folder = Directory.CreateTempSubdirectory("shima-rr-peek-");
            try
            {
                using var host = new PluginHost(Dispatcher.CurrentDispatcher, folder.FullName);
                var win = new IslandWindow();
                try
                {
                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    var now = DateTimeOffset.UtcNow;
                    win.PluginClockOverrideForTest = () => now;
                    win.AttachPlugins(host);
                    win.SetDotMode(false);
                    win.SetActivityForTest(new IslandActivity
                    {
                        Id = "clock:now", ProviderId = "clock", Title = "12:30",
                    }, agyRunningOverride: false);
                    host.Store.Upsert(BuildLiveCodexView(now, 33, 79));
                    var codex = BuildCodexParityWithModel(now, "gpt-6.3-astra", "ultra");
                    win.CodexParitySnapshotOverrideForTest = codex;
                    win.ToggleDedicatedPluginFromToolbar(CodexPackage.Id, preferPeek: true);
                    win.ApplyCodexTelemetryForTest(codex.Telemetry, isRunning: true);
                    win.ExpireAgyBannerForTest();
                    SnapIsland(win);
                    var width = win.CurrentWidth;
                    var height = win.CurrentHeight;
                    Xunit.Assert.True(win.PluginPeekActive && width > 310 && height == 40);

                    void AssertPeek()
                    {
                        // The show can be invisible yet still override the springs on each render tick.
                        win.StepRenderFrameForTest(0.016);
                        Xunit.Assert.Equal(height, win.TargetHeightForTest, 2);
                        Xunit.Assert.Equal(width, win.TargetWidthForTest, 2);
                        SnapIsland(win);
                        Xunit.Assert.True(win.PluginPeekActive);
                        Xunit.Assert.False(win.IsTrackSceneActiveForTest);
                        Xunit.Assert.Equal(Visibility.Collapsed, win.TrackScene.Visibility);
                        Xunit.Assert.Equal(Visibility.Collapsed, win.TrackSceneGlowOverlay.Visibility);
                        Xunit.Assert.Equal(height, win.CurrentHeight, 2);
                        Xunit.Assert.Equal(width, win.CurrentWidth, 2);
                    }

                    void Emit(double seconds, bool playing) => win.SetActivityForTest(new IslandActivity
                    {
                        Id = "media:current", ProviderId = "media",
                        Title = "Day'light", Subtitle = "Demo Band",
                        TrackDuration = TimeSpan.FromSeconds(125.63),
                        TrackPosition = TimeSpan.FromSeconds(seconds),
                        Progress = seconds / 125.63, IsPlaying = playing,
                        HasTransportControls = true, IsInstrumental = true, WantsMainSlot = true,
                    }, agyRunningOverride: false);

                    Emit(0.25, true);
                    AssertPeek();
                    Emit(1.7, false);
                    AssertPeek();
                    Emit(16.9, true);
                    AssertPeek();
                    win.ExitPluginPeek();
                    SnapIsland(win);
                    Xunit.Assert.True(win.IsTrackSceneActiveForTest);
                    Xunit.Assert.Equal(TrackScenePhase.Phrase, win.TrackSceneFrameForTest.Phase);

                    win.ToggleDedicatedPluginFromToolbar(CodexPackage.Id, preferPeek: true);
                    AssertPeek();
                    Emit(120.5, false);
                    AssertPeek();
                    win.ExitPluginPeek();
                    SnapIsland(win);
                    Xunit.Assert.True(win.IsTrackSceneActiveForTest);
                    Xunit.Assert.Equal(TrackScenePhase.End, win.TrackSceneFrameForTest.Phase);
                    Emit(70, true);
                    SnapIsland(win);
                    Xunit.Assert.False(win.IsTrackSceneActiveForTest);
                    Xunit.Assert.Equal(40, win.CurrentHeight, 2);
                }
                finally { win.Close(); }
            }
            finally { folder.Delete(recursive: true); }
        });
    }

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 高阶模型内腔流光与随机微粒子 FX（ModelTierFx · 120fps / 零外发光 / 4.4s 同步）自检 ===");

        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                fail++;
                Console.WriteLine($"  ✗ {name} — {detail}");
            }
        }

        RunClassificationAndClockTests(Check);
        RunParticleAndSpinnerTests(Check);
        RunAntiFlashAndContinuityTests(Check);
        RunIslandIntegrationAndShotTests(Check, shotDir);

        Console.WriteLine($"  汇总：{pass}/{pass + fail} 通过");
        return fail == 0;
    }

    private static void RunClassificationAndClockTests(Action<string, bool, string> check)
    {
        // 1. Exact 4-tier classification + Continuous normalization + strict Normal/non-AI rejection
        var xhighOk =
            ModelTierClassifier.ClassifyModel("Gemini 4 Neon (XHigh)") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("GNeon · XHigh") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("GHelium · XHigh") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("GCarbon · XHigh") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("Gemini 4 Neon (Extra High)") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("gemini-4-neon-xhigh") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyModel("Orchestrator (Gemini 4 Neon (XHigh))") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyTitle("GNeon · XHigh + GNeon · High") == ModelTierKind.GeminiXHigh
            && ModelTierClassifier.ClassifyTitle("G4 Neon · XHigh ×2") == ModelTierKind.GeminiXHigh;

        var persistOk =
            ModelTierClassifier.ClassifyModel("GPT-6.3 Astra · Persist") == ModelTierKind.GptPersist
            && ModelTierClassifier.ClassifyModel("GPT-6.3 Astra (Persistent)") == ModelTierKind.GptPersist
            && ModelTierClassifier.ClassifyModel("GPT-6.3 Astra (Continuous)") == ModelTierKind.GptPersist
            && ModelTierClassifier.ClassifyModel("gpt-6.3-astra-continuous") == ModelTierKind.GptPersist
            && ModelTierClassifier.ClassifyModel("Codex · Persist") == ModelTierKind.GptPersist
            && AgyQuotaFormat.ShortenModelName("GPT-6.3 Astra (Continuous)") == "GPT-6.3 Astra · Persist"
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "continuous") == ("GPT-6.3 Astra (Persistent)", "GPT-6.3 Astra · Persist");

        var ultraOk =
            ModelTierClassifier.ClassifyModel("GPT-6.3 Astra · Ultra") == ModelTierKind.GptUltra
            && ModelTierClassifier.ClassifyModel("GPT-6.3 Astra (Ultra)") == ModelTierKind.GptUltra
            && ModelTierClassifier.ClassifyModel("gpt-6.3-astra-ultra") == ModelTierKind.GptUltra
            && ModelTierClassifier.ClassifyModel("o3 · Ultra") == ModelTierKind.GptUltra;

        var maxOk =
            ModelTierClassifier.ClassifyModel("GPT-6.3 Astra · Max") == ModelTierKind.GptMax
            && ModelTierClassifier.ClassifyModel("GPT-6.3 Astra (Max)") == ModelTierKind.GptMax
            && ModelTierClassifier.ClassifyModel("gpt-6.3-astra-max") == ModelTierKind.GptMax
            && ModelTierClassifier.ClassifyModel("Codex · Max") == ModelTierKind.GptMax;

        var noneOk =
            ModelTierClassifier.ClassifyModel("Gemini 4 Neon (High)") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("GNeon · High") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("G4 Neon · Med") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("GPT-5.4 · High") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("GPT-5.3 Codex (XHigh)") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("Claude Opus 5.5 (High)") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("Claude Opus 5.5 (Max)") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("Codex") == ModelTierKind.None
            && ModelTierClassifier.ClassifyModel("AGY Quota") == ModelTierKind.None
            && ModelTierClassifier.ClassifyTitle("10:42") == ModelTierKind.None
            && ModelTierClassifier.ClassifyTitle("Cathedral of Light") == ModelTierKind.None;

        var priorityOk =
            ModelTierClassifier.ClassifyTitle("GNeon · XHigh + GPT-6.3 Astra · Max") == ModelTierKind.GptMax
            && ModelTierClassifier.ClassifyTitle("GNeon · High + GPT-6.3 Astra · Ultra") == ModelTierKind.GptUltra
            && ModelTierClassifier.ClassifyTitle("GNeon · High + GPT-6.3 Astra · Persist") == ModelTierKind.GptPersist;

        var seg = ModelTierClassifier.FindEffortSegment("GNeon · XHigh + GNeon · High", ModelTierKind.GeminiXHigh);
        var segOk = seg.HasEffort
            && "GNeon · XHigh + GNeon · High".Substring(seg.EffortStart, seg.EffortLength) == "XHigh"
            && "GNeon · XHigh + GNeon · High".Substring(seg.SepStart, seg.SepLength) == " · ";

        check(
            "模型分级器与 Continuous/Persist 规范化：4 档高阶精确命中，High/Med/Low/Claude/非AI 严格归 None",
            xhighOk && persistOk && ultraOk && maxOk && noneOk && priorityOk && segOk,
            $"xhigh={xhighOk}, persist={persistOk}, ultra={ultraOk}, max={maxOk}, none={noneOk}, prio={priorityOk}, seg={segOk}");

        // 2. Unified 4.4s Master Clock phase wrap & 0.00ms sync invariant
        var prevClock = ModelTierFxClock.OverrideElapsedSecondsForTest;
        try
        {
            ModelTierFxClock.OverrideElapsedSecondsForTest = 0.0;
            var p0 = ModelTierFxClock.NormalizedPhase;
            ModelTierFxClock.OverrideElapsedSecondsForTest = 2.2;
            var pHalf = ModelTierFxClock.NormalizedPhase;
            ModelTierFxClock.OverrideElapsedSecondsForTest = 4.4;
            var pWrap = ModelTierFxClock.NormalizedPhase;
            ModelTierFxClock.OverrideElapsedSecondsForTest = 6.6;
            var pHalf2 = ModelTierFxClock.NormalizedPhase;
            var pStatic = ModelTierFxClock.EffectivePhase(isStatic: true);

            check(
                "统一 4.4s 主时钟相位：循环取模零跳变且 ReducedMotion 稳定停泊于 0.42 静态帧",
                Math.Abs(p0) < 1e-6
                && Math.Abs(pHalf - 0.5) < 1e-6
                && Math.Abs(pWrap) < 1e-6
                && Math.Abs(pHalf2 - 0.5) < 1e-6
                && Math.Abs(pStatic - 0.42) < 1e-6,
                $"p0={p0:F4}, pHalf={pHalf:F4}, pWrap={pWrap:F4}, pHalf2={pHalf2:F4}, pStatic={pStatic:F4}");
        }
        finally
        {
            ModelTierFxClock.OverrideElapsedSecondsForTest = prevClock;
        }
    }

    private static void RunParticleAndSpinnerTests(Action<string, bool, string> check)
    {
        var ok = RunSta(() =>
        {
            var prevClock = ModelTierFxClock.OverrideElapsedSecondsForTest;
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92;
                MotionPreferences.ReducedMotionOverrideForTest = false;

                // 1. All 4 tiers render non-zero pixels in Dark & Light AND guarantee all 4 randomized particle styles
                ModelTierKind[] tiers =
                [
                    ModelTierKind.GeminiXHigh,
                    ModelTierKind.GptPersist,
                    ModelTierKind.GptUltra,
                    ModelTierKind.GptMax,
                ];

                var allFourStylesCovered = true;
                var allRenderedDarkLight = true;
                var respawnVaried = false;
                var diag = string.Empty;

                foreach (var tier in tiers)
                {
                    var layer = new ModelTierFxLayer { Role = ModelTierFxRole.Pill, Width = 320, Height = 40 };
                    layer.SetPillBounds(new Rect(1, 1, 318, 38), 19.0);

                    foreach (var light in new[] { false, true })
                    {
                        layer.Configure(tier, lightSurface: light, staticOnly: false);
                        var hist = layer.GetParticleStyleHistogramForTest();
                        if (hist[0] < 1 || hist[1] < 1 || hist[2] < 1 || hist[3] < 1)
                        {
                            allFourStylesCovered = false;
                            diag += $"[{tier}/L={light} hist={string.Join(',', hist)}] ";
                        }

                        var nz = RenderAndCountAlpha(layer, 320, 40, scale: 1.0);
                        if (nz < 500)
                        {
                            allRenderedDarkLight = false;
                            diag += $"[{tier}/L={light} nz={nz}] ";
                        }
                    }

                    // Verify randomized respawn genuinely re-rolls styles
                    var before = layer.GetParticleStyleHistogramForTest();
                    for (var trial = 0; trial < 8 && !respawnVaried; trial++)
                    {
                        layer.ForceRespawnAllForTest();
                        var after = layer.GetParticleStyleHistogramForTest();
                        if (after[0] != before[0] || after[1] != before[1] || after[2] != before[2] || after[3] != before[3])
                            respawnVaried = true;
                    }
                }

                check(
                    "4 档随机微粒子引擎：每档 4 种独立样式全覆盖、Dark/Light 均有效实绘且重生随机切换样式",
                    allFourStylesCovered && allRenderedDarkLight && respawnVaried,
                    $"4styles={allFourStylesCovered}, render={allRenderedDarkLight}, respawn={respawnVaried} {diag}");

                // 2. AgySplitSpinner vivid tier tinting + Warning/Critical severity override + neutral None restore
                var sp = new AgySplitSpinner();
                sp.SetRunningCount(3);
                sp.SetLightSurface(false);

                sp.SetModelTier(ModelTierKind.None);
                var neutralColor = SampleDominantRgb(sp, 48, 48, 192.0);

                sp.SetModelTier(ModelTierKind.GeminiXHigh);
                var xhighColor = SampleDominantRgb(sp, 48, 48, 192.0);

                sp.SetModelTier(ModelTierKind.GptPersist);
                var persistColor = SampleDominantRgb(sp, 48, 48, 192.0);

                sp.SetModelTier(ModelTierKind.GptUltra);
                var ultraColor = SampleDominantRgb(sp, 48, 48, 192.0);

                sp.SetModelTier(ModelTierKind.GptMax);
                var maxColor = SampleDominantRgb(sp, 48, 48, 192.0);

                // Warning/Critical MUST override tier color
                sp.SetAlertTone(AgyContextTone.Warning);
                var warnOverridesTier = sp.EffectiveModelTier == ModelTierKind.None;
                sp.SetAlertTone(AgyContextTone.Critical);
                var critOverridesTier = sp.EffectiveModelTier == ModelTierKind.None;
                sp.SetAlertTone(AgyContextTone.Unknown);
                var restoredTier = sp.EffectiveModelTier == ModelTierKind.GptMax;

                var neutralIsWhite = neutralColor.R > 220 && neutralColor.G > 220 && neutralColor.B > 220;
                var xhighIsBlueCyan = xhighColor.B > xhighColor.R + 40;
                var persistIsAquaEmerald = persistColor.G > persistColor.R + 40 && persistColor.B > persistColor.R + 20;
                var ultraIsViolet = ultraColor.B > ultraColor.G + 30 && ultraColor.R > ultraColor.G;
                var maxIsWarmGoldRose = maxColor.R > maxColor.B + 50 && maxColor.G > maxColor.B + 15;

                check(
                    "AgySplitSpinner 主题色光弧：4 档鲜明区分、None 保持纯白、Warning/Critical 上下文告警优先覆盖",
                    neutralIsWhite && xhighIsBlueCyan && persistIsAquaEmerald && ultraIsViolet && maxIsWarmGoldRose
                    && warnOverridesTier && critOverridesTier && restoredTier,
                    $"none={neutralColor}, xhigh={xhighColor}, persist={persistColor}, ultra={ultraColor}, max={maxColor}, overrides=({warnOverridesTier},{critOverridesTier},{restoredTier})");

                return true;
            }
            finally
            {
                ModelTierFxClock.OverrideElapsedSecondsForTest = prevClock;
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            }
        });

        if (!ok)
            check("ModelTierFx STA 粒子与旋转环环境", false, "STA 线程执行异常");
    }

    private static void RunAntiFlashAndContinuityTests(Action<string, bool, string> check)
    {
        var ok = RunSta(() =>
        {
            var prevClock = ModelTierFxClock.OverrideElapsedSecondsForTest;
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
                MotionPreferences.ReducedMotionOverrideForTest = false;
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.5;

                // 1. Hover-spring SetPillBounds (30 frames: 220 -> 236 -> 220px) NEVER re-seeds particles
                var pill = new ModelTierFxLayer { Role = ModelTierFxRole.Pill, Width = 320, Height = 40 };
                pill.SetPillBounds(new Rect(10, 1, 220, 38), 19.0);
                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: false);

                var initialSeedCount = pill.SeedCountForTest;
                var initialSnap = pill.CaptureParticleSnapshotForTest();
                var hoverNoReseed = initialSeedCount == 1 && initialSnap.Length == 16;
                var peakProportionalOk = true;
                var returnExactOk = true;

                for (var f = 1; f <= 15; f++)
                {
                    var w = 220.0 + (16.0 * f / 15.0);
                    var ox = 10.0 - ((w - 220.0) * 0.5);
                    pill.SetPillBounds(new Rect(ox, 1, w, 38), 19.0);
                }

                var peakSnap = pill.CaptureParticleSnapshotForTest();
                if (pill.SeedCountForTest != initialSeedCount || peakSnap.Length != initialSnap.Length)
                {
                    hoverNoReseed = false;
                }
                else
                {
                    var expectedScale = 236.0 / 220.0;
                    for (var i = 0; i < initialSnap.Length; i++)
                    {
                        if (peakSnap[i].Style != initialSnap[i].Style
                            || peakSnap[i].ColorIdx != initialSnap[i].ColorIdx
                            || Math.Abs(peakSnap[i].Life - initialSnap[i].Life) > 1e-9
                            || Math.Abs(peakSnap[i].MaxLife - initialSnap[i].MaxLife) > 1e-9
                            || Math.Abs(peakSnap[i].X - (initialSnap[i].X * expectedScale)) > 1e-5
                            || Math.Abs(peakSnap[i].Y - initialSnap[i].Y) > 1e-5)
                        {
                            peakProportionalOk = false;
                            break;
                        }
                    }
                }

                for (var f = 1; f <= 15; f++)
                {
                    var w = 236.0 - (16.0 * f / 15.0);
                    var ox = 10.0 - ((w - 220.0) * 0.5);
                    pill.SetPillBounds(new Rect(ox, 1, w, 38), 19.0);
                }

                var returnedSnap = pill.CaptureParticleSnapshotForTest();
                if (pill.SeedCountForTest != initialSeedCount || returnedSnap.Length != initialSnap.Length)
                {
                    hoverNoReseed = false;
                }
                else
                {
                    for (var i = 0; i < initialSnap.Length; i++)
                    {
                        if (returnedSnap[i].Style != initialSnap[i].Style
                            || returnedSnap[i].ColorIdx != initialSnap[i].ColorIdx
                            || Math.Abs(returnedSnap[i].X - initialSnap[i].X) > 1e-5
                            || Math.Abs(returnedSnap[i].Y - initialSnap[i].Y) > 1e-5)
                        {
                            returnExactOk = false;
                            break;
                        }
                    }
                }

                // 2. Orb SetOrbBubbleWidth (32 -> 64 -> 32px) & Row OnSelfSizeChanged NEVER re-seed particles
                var orb = new ModelTierFxLayer { Role = ModelTierFxRole.Orb, Width = 64, Height = 32 };
                orb.SetOrbBubbleWidth(32.0);
                orb.Configure(ModelTierKind.GptUltra, lightSurface: false, staticOnly: false);
                var orbSeeds = orb.SeedCountForTest;
                var orbSnap0 = orb.CaptureParticleSnapshotForTest();
                foreach (var bw in new[] { 38.0, 48.0, 64.0, 52.0, 32.0 })
                    orb.SetOrbBubbleWidth(bw);
                var orbSnap1 = orb.CaptureParticleSnapshotForTest();
                var orbNoReseed = orb.SeedCountForTest == orbSeeds && orbSnap0.Length == orbSnap1.Length;
                for (var i = 0; orbNoReseed && i < orbSnap0.Length; i++)
                {
                    if (orbSnap0[i].Style != orbSnap1[i].Style
                        || orbSnap0[i].ColorIdx != orbSnap1[i].ColorIdx
                        || Math.Abs(orbSnap0[i].OrbitRadiusFrac - orbSnap1[i].OrbitRadiusFrac) > 1e-9
                        || Math.Abs(orbSnap0[i].Life - orbSnap1[i].Life) > 1e-9)
                    {
                        orbNoReseed = false;
                    }
                }

                var row = new ModelTierFxLayer { Role = ModelTierFxRole.Row };
                row.Configure(ModelTierKind.GptMax, lightSurface: false, staticOnly: false);
                row.Measure(new Size(300, 24));
                row.Arrange(new Rect(0, 0, 300, 24));
                row.UpdateLayout();
                var rowSeeds = row.SeedCountForTest;
                var rowSnap0 = row.CaptureParticleSnapshotForTest();
                row.Measure(new Size(344, 24));
                row.Arrange(new Rect(0, 0, 344, 24));
                row.UpdateLayout();
                row.Measure(new Size(300, 24));
                row.Arrange(new Rect(0, 0, 300, 24));
                row.UpdateLayout();
                var rowSnap1 = row.CaptureParticleSnapshotForTest();
                var rowNoReseed = row.SeedCountForTest == rowSeeds && rowSnap0.Length == rowSnap1.Length;
                for (var i = 0; rowNoReseed && i < rowSnap0.Length; i++)
                {
                    if (rowSnap0[i].Style != rowSnap1[i].Style
                        || rowSnap0[i].ColorIdx != rowSnap1[i].ColorIdx
                        || Math.Abs(rowSnap0[i].X - rowSnap1[i].X) > 1e-4)
                    {
                        rowNoReseed = false;
                    }
                }

                // 3. Toggling staticOnly / ReducedMotion and brief None -> same-tier NEVER re-seed
                var seedsBeforeFlicker = pill.SeedCountForTest;
                var snapBeforeFlicker = pill.CaptureParticleSnapshotForTest();

                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: true);
                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: false);
                MotionPreferences.ReducedMotionOverrideForTest = true;
                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: true);
                MotionPreferences.ReducedMotionOverrideForTest = false;
                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: false);
                pill.Configure(ModelTierKind.None, lightSurface: false, staticOnly: true);
                var noneCountZero = pill.ParticleCountForTest == 0;
                pill.Configure(ModelTierKind.GeminiXHigh, lightSurface: false, staticOnly: false);

                var snapAfterFlicker = pill.CaptureParticleSnapshotForTest();
                var flickerNoReseed = noneCountZero
                    && pill.SeedCountForTest == seedsBeforeFlicker
                    && snapAfterFlicker.Length == snapBeforeFlicker.Length;
                for (var i = 0; flickerNoReseed && i < snapBeforeFlicker.Length; i++)
                {
                    if (snapAfterFlicker[i].Style != snapBeforeFlicker[i].Style
                        || snapAfterFlicker[i].ColorIdx != snapBeforeFlicker[i].ColorIdx
                        || Math.Abs(snapAfterFlicker[i].X - snapBeforeFlicker[i].X) > 1e-9
                        || Math.Abs(snapAfterFlicker[i].Life - snapBeforeFlicker[i].Life) > 1e-9)
                    {
                        flickerNoReseed = false;
                    }
                }

                // Switching to a genuinely DIFFERENT active tier MUST seed once
                pill.Configure(ModelTierKind.GptMax, lightSurface: false, staticOnly: false);
                var differentTierReseeded = pill.SeedCountForTest == seedsBeforeFlicker + 1;

                check(
                    "零闪动抗重播种：悬停弹簧缩放(30帧)/展开球调宽/行尺寸变化/staticOnly切换/短暂None返回同档均零重随",
                    hoverNoReseed && peakProportionalOk && returnExactOk && orbNoReseed && rowNoReseed && flickerNoReseed && differentTierReseeded,
                    $"hover={hoverNoReseed}, peak={peakProportionalOk}, ret={returnExactOk}, orb={orbNoReseed}, row={rowNoReseed}, flicker={flickerNoReseed}, diffTier={differentTierReseeded}");

                // 4. Continuous uniform organic randomness over 12s stepping (no batch resets, no Y-teleport)
                var lifeRangeOk = true;
                var staggeredOk = true;
                var continuousRespawnsOk = true;
                var noBatchResetOk = true;
                var noCenterTeleportOk = true;
                var diag = string.Empty;

                foreach (var tier in new[] { ModelTierKind.GeminiXHigh, ModelTierKind.GptPersist, ModelTierKind.GptUltra, ModelTierKind.GptMax })
                {
                    var sim = new ModelTierFxLayer { Role = ModelTierFxRole.Pill, Width = 280, Height = 38 };
                    sim.SetPillBounds(new Rect(1, 1, 278, 36), 18.0);
                    sim.Configure(tier, lightSurface: false, staticOnly: false);

                    var seedAtStart = sim.SeedCountForTest;
                    var prev = sim.CaptureParticleSnapshotForTest();
                    double minFrac = 1.0, maxFrac = 0.0;
                    for (var i = 0; i < prev.Length; i++)
                    {
                        if (prev[i].MaxLife < 4.79 || prev[i].MaxLife > 9.61) lifeRangeOk = false;
                        var frac = prev[i].Life / prev[i].MaxLife;
                        if (frac < minFrac) minFrac = frac;
                        if (frac > maxFrac) maxFrac = frac;
                    }
                    if (minFrac > 0.16 || maxFrac < 0.84)
                    {
                        staggeredOk = false;
                        diag += $"[{tier} stagger=({minFrac:F2}..{maxFrac:F2})] ";
                    }

                    var totalTransitions = 0;
                    var maxSingleFrameTransitions = 0;
                    for (var step = 0; step < 750; step++) // 12.0 seconds @ 62.5Hz
                    {
                        sim.Step(0.016);
                        var cur = sim.CaptureParticleSnapshotForTest();
                        var frameChanges = 0;
                        for (var i = 0; i < cur.Length; i++)
                        {
                            if (cur[i].Life < prev[i].Life - 0.1)
                                frameChanges++;
                            if (tier != ModelTierKind.GptPersist && cur[i].RailBand == 0
                                && (cur[i].Y < 36.0 * 0.25 || cur[i].Y > 36.0 * 0.75))
                            {
                                noCenterTeleportOk = false;
                            }
                        }
                        totalTransitions += frameChanges;
                        if (frameChanges > maxSingleFrameTransitions) maxSingleFrameTransitions = frameChanges;
                        prev = cur;
                    }

                    if (sim.SeedCountForTest != seedAtStart || totalTransitions < 10)
                    {
                        continuousRespawnsOk = false;
                        diag += $"[{tier} seeds={sim.SeedCountForTest}/{seedAtStart} trans={totalTransitions}] ";
                    }
                    if (maxSingleFrameTransitions > 4)
                    {
                        noBatchResetOk = false;
                        diag += $"[{tier} maxBatch={maxSingleFrameTransitions}] ";
                    }
                }

                // 5. Periodic 4.4s cycle continuity checks (sweepBoost, lifeEnv, Persist wrap, DotFlare sonar, PhaseGlint, FlowingTextBrush)
                var lifeEnvOk =
                    Math.Abs(ModelTierFxLayer.ComputeLifeEnvelopeForTest(0.0)) < 1e-9
                    && Math.Abs(ModelTierFxLayer.ComputeLifeEnvelopeForTest(1.0)) < 1e-9
                    && Math.Abs(ModelTierFxLayer.ComputeLifeEnvelopeForTest(0.5) - 1.0) < 1e-9;

                var maxBoostJump = 0.0;
                foreach (var xNorm in new[] { 0.08, 0.32, 0.55, 0.88 })
                {
                    var prevVal = ModelTierFxLayer.ComputeSweepBoostFactorForTest(0.0, xNorm);
                    if (Math.Abs(prevVal - 1.0) > 1e-9) maxBoostJump = 1.0;
                    for (var k = 1; k <= 500; k++)
                    {
                        var ph = k / 500.0;
                        var val = ModelTierFxLayer.ComputeSweepBoostFactorForTest(ph, xNorm);
                        var d = Math.Abs(val - prevVal);
                        if (d > maxBoostJump) maxBoostJump = d;
                        prevVal = val;
                    }
                    if (Math.Abs(prevVal - 1.0) > 1e-9) maxBoostJump = 1.0;
                }
                var sweepBoostSmoothOk = maxBoostJump < 0.025;

                // Persist sweep wrap strictly outside [0, w] on both sides of the phase = 1.0 -> 0.0 boundary
                static bool IsOutsideClip(double cx, double rx, double width) => (cx + rx) < 0.0 || (cx - rx) > width;
                var g0 = ModelTierFxLayer.ComputePersistSweepGeometryForTest(240.0, 0.0);
                var gStart = ModelTierFxLayer.ComputePersistSweepGeometryForTest(240.0, 0.0001);
                var gEnd = ModelTierFxLayer.ComputePersistSweepGeometryForTest(240.0, 0.9999);
                var persistWrapSafeOk =
                    IsOutsideClip(g0.UpperX, g0.UpperRx, 240.0)
                    && IsOutsideClip(g0.LowerX, g0.LowerRx, 240.0)
                    && IsOutsideClip(gStart.UpperX, gStart.UpperRx, 240.0)
                    && IsOutsideClip(gStart.LowerX, gStart.LowerRx, 240.0)
                    && IsOutsideClip(gEnd.UpperX, gEnd.UpperRx, 240.0)
                    && IsOutsideClip(gEnd.LowerX, gEnd.LowerRx, 240.0);

                // DotFlare Persist sonar ring fades smoothly from 0.0 at phase = 0.0
                var sonarZeroStart = Math.Abs(ModelTierDotFlare.ComputePersistSonarOpacity(0.0, isStatic: false)) < 1e-9;
                var maxSonarJump = 0.0;
                var prevSonar = 0.0;
                for (var k = 1; k <= 500; k++)
                {
                    var ph = k / 500.0;
                    var op = ModelTierDotFlare.ComputePersistSonarOpacity(ph, isStatic: false);
                    var d = Math.Abs(op - prevSonar);
                    if (d > maxSonarJump) maxSonarJump = d;
                    prevSonar = op;
                }
                var sonarSmoothOk = sonarZeroStart && maxSonarJump < 0.04;

                // PhaseGlint starts and ends completely outside clip with opacity 0
                var glStart = ModelTierPhaseGlint.ComputeGlintFrame(64.0, 0.0);
                var glEnd = ModelTierPhaseGlint.ComputeGlintFrame(64.0, 0.76);
                var phaseGlintOk =
                    Math.Abs(glStart.Opacity) < 1e-9
                    && (glStart.X + glStart.GlintW) <= 0.001
                    && Math.Abs(glEnd.Opacity) < 1e-9
                    && glEnd.X >= 64.0 - 0.001;

                // FlowingTextBrush stops[0] == stops[^1] and horizontal Repeat wrap for all 4 tiers × Dark/Light
                var flowingTextSeamlessOk = true;
                foreach (var tier in new[] { ModelTierKind.GeminiXHigh, ModelTierKind.GptPersist, ModelTierKind.GptUltra, ModelTierKind.GptMax })
                {
                    foreach (var light in new[] { false, true })
                    {
                        var pal = ModelTierPalette.Get(tier, light)!;
                        if (pal.TextBaseStops[0] != pal.TextBaseStops[^1]
                            || pal.TextEffortStops[0] != pal.TextEffortStops[^1])
                        {
                            flowingTextSeamlessOk = false;
                        }
                        var (br, _) = ModelTierPalette.CreateFlowingTextBrush(pal.TextEffortStops);
                        if (br.SpreadMethod != GradientSpreadMethod.Repeat
                            || Math.Abs(br.StartPoint.X) > 1e-9
                            || Math.Abs(br.StartPoint.Y - 0.5) > 1e-9
                            || Math.Abs(br.EndPoint.X - 1.0) > 1e-9
                            || Math.Abs(br.EndPoint.Y - 0.5) > 1e-9)
                        {
                            flowingTextSeamlessOk = false;
                        }
                    }
                }

                check(
                    "均匀连续随机与零周期闪变：12s 逐粒柔淡重生无批次重置、零 Y 瞬移、全 4.4s 相位接缝平滑连续",
                    lifeRangeOk && staggeredOk && continuousRespawnsOk && noBatchResetOk && noCenterTeleportOk
                    && lifeEnvOk && sweepBoostSmoothOk && persistWrapSafeOk && sonarSmoothOk && phaseGlintOk && flowingTextSeamlessOk,
                    $"life={lifeRangeOk}, stag={staggeredOk}, cont={continuousRespawnsOk}, noBatch={noBatchResetOk}, noTel={noCenterTeleportOk}, "
                    + $"env={lifeEnvOk}, boost={sweepBoostSmoothOk}({maxBoostJump:F4}), pWrap={persistWrapSafeOk}, sonar={sonarSmoothOk}({maxSonarJump:F4}), "
                    + $"glint={phaseGlintOk}, text={flowingTextSeamlessOk} {diag}");

                // 6. Outer Pill, Orb & Banner strictly suppress fast background sweeps while keeping calm wash + particles;
                //    Popover Row retains synchronized sweep.
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92; // mid-sweep peak
                var roleGuardOk =
                    !ModelTierFxLayer.ShouldRenderSweepForRole(ModelTierFxRole.Pill)
                    && !ModelTierFxLayer.ShouldRenderSweepForRole(ModelTierFxRole.Orb)
                    && !ModelTierFxLayer.ShouldRenderSweepForRole(ModelTierFxRole.Banner)
                    && ModelTierFxLayer.ShouldRenderSweepForRole(ModelTierFxRole.Row);
                var pillNoSweepRendered = true;
                var orbNoSweepRendered = true;
                var bannerNoSweepRendered = true;
                var rowSweepRendered = true;
                foreach (var tier in new[] { ModelTierKind.GeminiXHigh, ModelTierKind.GptPersist, ModelTierKind.GptUltra, ModelTierKind.GptMax })
                {
                    var pLayer = new ModelTierFxLayer { Role = ModelTierFxRole.Pill, Width = 280, Height = 38 };
                    pLayer.SetPillBounds(new Rect(1, 1, 278, 36), 18.0);
                    pLayer.Configure(tier, lightSurface: false, staticOnly: false);
                    var pNz = RenderAndCountAlpha(pLayer, 280, 38, 1.0);
                    if (pLayer.SweepRenderCountForTest != 0 || pNz < 400) pillNoSweepRendered = false;

                    var oLayer = new ModelTierFxLayer { Role = ModelTierFxRole.Orb, Width = 32, Height = 32 };
                    oLayer.SetOrbBubbleWidth(32.0);
                    oLayer.Configure(tier, lightSurface: false, staticOnly: false);
                    var oNz = RenderAndCountAlpha(oLayer, 32, 32, 1.0);
                    if (oLayer.SweepRenderCountForTest != 0 || oNz < 120) orbNoSweepRendered = false;

                    var bLayer = new ModelTierFxLayer { Role = ModelTierFxRole.Banner, Width = 260, Height = 32 };
                    bLayer.SetBannerBubbleWidth(180.0, 180.0);
                    bLayer.Configure(tier, lightSurface: false, staticOnly: false);
                    var bSeeds = bLayer.SeedCountForTest;
                    bLayer.SetBannerBubbleWidth(72.0, 180.0);
                    bLayer.SetBannerBubbleWidth(180.0, 180.0);
                    var bNz = RenderAndCountAlpha(bLayer, 180, 32, 1.0);
                    if (bLayer.SweepRenderCountForTest != 0 || bLayer.SeedCountForTest != bSeeds || bLayer.ParticleCountForTest != 11 || bNz < 300)
                        bannerNoSweepRendered = false;

                    var rLayer = new ModelTierFxLayer { Role = ModelTierFxRole.Row, Width = 300, Height = 24 };
                    rLayer.Configure(tier, lightSurface: false, staticOnly: false);
                    var rNz = RenderAndCountAlpha(rLayer, 300, 24, 1.0);
                    if (rLayer.SweepRenderCountForTest <= 0 || rNz < 300) rowSweepRendered = false;
                }

                check(
                    "主岛胶囊、(N) 球与启动横幅禁用背景快扫光：仅保留静谧流彩底韵+随机微粒子+流动标题（横幅伸缩零重随），浮层任务行保留同步扫光",
                    roleGuardOk && pillNoSweepRendered && orbNoSweepRendered && bannerNoSweepRendered && rowSweepRendered,
                    $"guard={roleGuardOk}, pillNoSweep={pillNoSweepRendered}, orbNoSweep={orbNoSweepRendered}, bannerNoSweep={bannerNoSweepRendered}, rowSweep={rowSweepRendered}");

                return true;
            }
            finally
            {
                ModelTierFxClock.OverrideElapsedSecondsForTest = prevClock;
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            }
        });

        if (!ok)
            check("ModelTierFx 抗闪动与连续随机 STA 环境", false, "STA 线程执行异常");
    }

    private static void RunIslandIntegrationAndShotTests(Action<string, bool, string> check, string? shotDir)
    {
        var ok = RunSta(() =>
        {
            var prevClock = ModelTierFxClock.OverrideElapsedSecondsForTest;
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            var prevLang = Loc.Current;
            var tmpPluginDir = Path.Combine(Path.GetTempPath(), $"shima-modelfx-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpPluginDir);

            var win = new IslandWindow();
            using var pluginHost = new PluginHost(Dispatcher.CurrentDispatcher, tmpPluginDir);

            try
            {
                Loc.SetLanguage(UiLanguage.En, notify: false);
                MotionPreferences.ReducedMotionOverrideForTest = false;
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92; // mid-sweep peak across all surfaces

                win.AttachPlugins(pluginHost);
                win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                win.SetDotMode(false);
                win.Show();
                FlushUi(DispatcherPriority.Loaded);

                var baseNow = new DateTimeOffset(2026, 12, 29, 14, 30, 0, TimeSpan.FromHours(8));
                var baseNowMs = baseNow.ToUnixTimeMilliseconds();
                win.PluginClockOverrideForTest = () => baseNow.ToUniversalTime();

                // Build realistic 5-row mixed-tier tasks list for Location B popover
                var mixedTasks = BuildFiveMixedTierTasks(baseNowMs);

                // --- 1. Location A1 (AGY Compact Pill) + Location A2 (Detached (N) Orb) + Location B (Popover) ---
                var xhighAct = MakeAgyCompactActivity("GNeon · XHigh", "G 5h 79% · 4h 41m (23:11)");
                win.SetAgyRunningTasksOverrideForTest(mixedTasks);
                win.SetActivityForTest(xhighAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                SnapIsland(win);

                var pillAndOrbActiveOk =
                    win.ActiveCompactModelTierForTest == ModelTierKind.GeminiXHigh
                    && win.ActiveOrbModelTierForTest == ModelTierKind.GeminiXHigh
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && win.CompactModelTierFxView.Opacity == 0.0
                    && win.CompactAgyMarquee.Foreground is SolidColorBrush
                    && win.CompactAgyMarquee.SepBrushForTest is null
                    && win.CompactAgyMarquee.EffortBrushForTest is LinearGradientBrush
                    && win.CompactAgyMarquee.EffortSpanForTest == (8, 5) // "XHigh" in "GNeon · XHigh"
                    && (win.CompactSubtitleViewForTest.Foreground as SolidColorBrush)?.Color == Color.FromArgb(0x8F, 0xFF, 0xFF, 0xFF)
                    && (win.CompactArtBackdropViewForTest.Background as SolidColorBrush)?.Color == Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)
                    && win.AgyOrbModelFxView.Visibility == Visibility.Visible
                    && win.AgyOrbModelFxView.Opacity > 0.95
                    && win.AgySpinner.ModelTier == ModelTierKind.GeminiXHigh
                    && win.IsModelTierFxAnimating
                    && win.IsRenderHooked
                    && win.CompactModelTierFxView.Effect is null
                    && win.AgyOrbModelFxView.Effect is null;

                // Verify effort-only gradient animates live across 4.4s clock even with CompactModelTierFx collapsed
                var shiftAt192 = win.CompactEffortFlowShiftForTest;
                ModelTierFxClock.OverrideElapsedSecondsForTest = 2.64;
                win.StepRenderFrameForTest(0.016);
                var shiftAt264 = win.CompactEffortFlowShiftForTest;
                ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92;
                win.StepRenderFrameForTest(0.016);
                var effortFlowAnimatesOk =
                    Math.Abs(shiftAt192 - (-1.92 / 4.4)) < 1e-3
                    && Math.Abs(shiftAt264 - (-2.64 / 4.4)) < 1e-3
                    && Math.Abs(shiftAt264 - shiftAt192) > 0.1;

                // Open Popover -> inspect all 5 rows + borderless header badge + zero edge glows
                win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: mixedTasks);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);

                var row0Tier = win.GetAgyTaskRowTierForTest(0);
                var row1Tier = win.GetAgyTaskRowTierForTest(1);
                var row2Tier = win.GetAgyTaskRowTierForTest(2);
                var row3Tier = win.GetAgyTaskRowTierForTest(3);
                var row4Tier = win.GetAgyTaskRowTierForTest(4);

                var row0Fx = win.GetAgyTaskRowFxLayerForTest(0);
                var row4Fx = win.GetAgyTaskRowFxLayerForTest(4);
                var row0Phase = win.GetAgyTaskRowPhasePillForTest(0);
                var row4Phase = win.GetAgyTaskRowPhasePillForTest(4);
                var row0Tube = win.GetAgyTaskRowTubeFillForTest(0);
                var row3Tube = win.GetAgyTaskRowTubeFillForTest(3); // 85% warning context row!
                var row3TubeColor = (row3Tube?.Background as SolidColorBrush)?.Color;

                var popoverOk =
                    row0Tier == ModelTierKind.GeminiXHigh
                    && row1Tier == ModelTierKind.GptPersist
                    && row2Tier == ModelTierKind.GptUltra
                    && row3Tier == ModelTierKind.GptMax
                    && row4Tier == ModelTierKind.None
                    && row0Fx?.Visibility == Visibility.Visible
                    && row4Fx?.Visibility == Visibility.Collapsed
                    && row0Phase is { BorderThickness: { Left: 0, Top: 0, Right: 0, Bottom: 0 }, Background: LinearGradientBrush }
                    && row4Phase is { Background: SolidColorBrush }
                    && row0Tube?.Background is LinearGradientBrush
                    && row3TubeColor == Color.FromRgb(0xFF, 0xD6, 0x0A) // >=80% Warning preserved!
                    && win.AgyTasksPopoverPinBadge.BorderThickness == new Thickness(0)
                    && win.AgyTasksPopoverPinBadge.Background is LinearGradientBrush
                    && win.AgyTasksPopoverBorder.Effect is null;

                // Close and reopen Popover with the same active tasks -> row FxLayer instances & seeds preserved!
                var row0SeedsBeforeReopen = row0Fx?.SeedCountForTest ?? -1;
                var pillSeedsBeforeReopen = win.CompactModelTierFxView.SeedCountForTest;
                var orbSeedsBeforeReopen = win.AgyOrbModelFxView.SeedCountForTest;
                win.CloseAgyTasksPopoverForTest(animate: false);
                win.StepRenderFrameForTest(0.016);
                win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: mixedTasks);
                win.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                var row0FxAfterReopen = win.GetAgyTaskRowFxLayerForTest(0);
                var popoverReopenPreservedOk =
                    ReferenceEquals(row0Fx, row0FxAfterReopen)
                    && row0FxAfterReopen is not null
                    && row0FxAfterReopen.SeedCountForTest == row0SeedsBeforeReopen
                    && win.CompactModelTierFxView.SeedCountForTest == pillSeedsBeforeReopen
                    && win.AgyOrbModelFxView.SeedCountForTest == orbSeedsBeforeReopen
                    && win.CompactModelTierFxView.SweepRenderCountForTest == 0
                    && win.AgyOrbModelFxView.SweepRenderCountForTest == 0
                    && win.CompactAgyMarquee.Foreground is SolidColorBrush
                    && win.CompactAgyMarquee.EffortBrushForTest is LinearGradientBrush;

                check(
                    "三端全链路联动（主岛仅思考等级流光 + (N) 展开球完整特效 + Popover 5 行）：零外发光、独立分档、无边框主题徽章、保留 85% 预警色且开合零重随",
                    pillAndOrbActiveOk && effortFlowAnimatesOk && popoverOk && popoverReopenPreservedOk,
                    $"pillOrb={pillAndOrbActiveOk}(ct={win.ActiveCompactModelTierForTest},ot={win.ActiveOrbModelTierForTest},pillVis={win.CompactModelTierFxView.Visibility},effSpan={win.CompactAgyMarquee.EffortSpanForTest},anim={win.IsModelTierFxAnimating},hook={win.IsRenderHooked}), "
                    + $"flow={effortFlowAnimatesOk}({shiftAt192:F3}->{shiftAt264:F3}), "
                    + $"pop={popoverOk}(tiers={row0Tier}/{row1Tier}/{row2Tier}/{row3Tier}/{row4Tier}, warnTube={row3TubeColor}), "
                    + $"reopenPreserved={popoverReopenPreservedOk}(rowRef={ReferenceEquals(row0Fx, row0FxAfterReopen)}, rowSeeds={row0FxAfterReopen?.SeedCountForTest}/{row0SeedsBeforeReopen}, orbSeeds={win.AgyOrbModelFxView.SeedCountForTest}/{orbSeedsBeforeReopen})");

                // --- 2. ReducedMotion 0% CPU + crisp static effort gradient ---
                MotionPreferences.ReducedMotionOverrideForTest = true;
                win.OnReducedMotionChanged();
                var reducedStaticOk =
                    !win.IsModelTierFxAnimating
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && win.CompactAgyMarquee.EffortBrushForTest is LinearGradientBrush
                    && win.AgyOrbModelFxView.Visibility == Visibility.Visible
                    && win.AgyOrbModelFxView.IsStaticOnly;

                // Stop running while ReducedMotion -> full unhook (0% CPU)
                win.CloseAgyTasksPopoverForTest(animate: false);
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                var reducedUnhookedOk = !win.IsModelTierFxAnimating && !win.IsRenderHooked;
                MotionPreferences.ReducedMotionOverrideForTest = false;
                win.OnReducedMotionChanged();

                // Idle (!ResolveAgyRunning) even with ReducedMotion=false -> 0% idle CPU (!IsRenderHooked), static effort gradient kept
                SnapIsland(win);
                var idleUnhookedOk = !win.IsModelTierFxAnimating
                    && !win.IsRenderHooked
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && win.CompactAgyMarquee.EffortBrushForTest is LinearGradientBrush
                    && Math.Abs(win.CompactEffortFlowShiftForTest - (-0.38)) < 1e-3;

                check(
                    "减弱动态效果与空闲 0% CPU：ReducedMotion 与任务停止后均立即摘除渲染循环并保留静态思考等级流光",
                    reducedStaticOk && reducedUnhookedOk && idleUnhookedOk,
                    $"reducedStatic={reducedStaticOk}, reducedUnhook={reducedUnhookedOk}, idleUnhook={idleUnhookedOk}(hook={win.IsRenderHooked}, shift={win.CompactEffortFlowShiftForTest:F3})");

                // --- 3. Switching to High baseline / Clock / Hidden immediately disables FX & unhooks ---
                win.SetActivityForTest(MakeAgyCompactActivity("GNeon · High", "G 5h 91% · 3h 12m"), agyRunningOverride: false);
                SnapIsland(win);
                var normalBaselineOffOk =
                    win.ActiveCompactModelTierForTest == ModelTierKind.None
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && win.CompactAgyMarquee.EffortBrushForTest is null
                    && !win.IsModelTierFxAnimating
                    && !win.IsRenderHooked;

                win.SetActivityForTest(new IslandActivity
                {
                    Id = "clock:now",
                    ProviderId = "clock",
                    Priority = ActivityPriority.Low,
                    Glyph = "\uE823",
                    Title = "14:30",
                    Subtitle = "Tue",
                }, agyRunningOverride: false);
                SnapIsland(win);
                var clockUntouchedOk =
                    win.ActiveCompactModelTierForTest == ModelTierKind.None
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && !win.IsRenderHooked;

                // Pause/Hidden -> 0% CPU
                win.SetActivityForTest(xhighAct, agyRunningOverride: true, agyRunningCountOverride: 3);
                SnapIsland(win);
                var activeBeforePause = win.IsModelTierFxAnimating && win.IsRenderHooked;
                win.SetVisualPauseForTest(VisualPauseReason.Hidden, true);
                var pausedOffOk = !win.IsModelTierFxAnimating && !win.IsRenderHooked;
                win.SetVisualPauseForTest(VisualPauseReason.Hidden, false);
                SnapIsland(win);

                check(
                    "非高阶与隐藏隔离：High 基线 / 时钟 / Hidden 挂起时立即关闭流光层并摘除渲染（0% CPU）",
                    normalBaselineOffOk && clockUntouchedOk && activeBeforePause && pausedOffOk,
                    $"highOff={normalBaselineOffOk}, clockOff={clockUntouchedOk}, beforePause={activeBeforePause}, pausedOff={pausedOffOk}");

                // --- 4. Codex PluginPeek compact pill support across Persist / Ultra / Max ---
                var codexView = BuildLiveCodexView(baseNow.ToUniversalTime(), 86, 72);
                pluginHost.Store.Upsert(codexView);
                win.CodexParitySnapshotOverrideForTest = BuildCodexParityWithModel(baseNow.ToUniversalTime(), "gpt-6.3-astra", "ultra");
                win.ToggleDedicatedPluginFromToolbar(CodexPackage.Id, preferPeek: true);
                win.ApplyCodexTelemetryForTest(win.CodexParitySnapshotOverrideForTest.Telemetry, isRunning: true);
                win.ExpireAgyBannerForTest();
                SnapIsland(win);

                var codexUltraOk =
                    win.PluginPeekActive
                    && win.PluginPeekTitleForTest == "GPT-6.3 Astra · Ultra ×2"
                    && win.ActiveCompactModelTierForTest == ModelTierKind.GptUltra
                    && win.ActiveOrbModelTierForTest == ModelTierKind.GptUltra
                    && win.CompactModelTierFxView.Visibility == Visibility.Collapsed
                    && win.PluginPeekTitleViewForTest.Foreground is SolidColorBrush
                    && win.PluginPeekTitleViewForTest.SepBrushForTest is null
                    && win.PluginPeekTitleViewForTest.EffortBrushForTest is LinearGradientBrush
                    && win.AgyOrbModelFxView.Visibility == Visibility.Visible
                    && win.IsModelTierFxAnimating;

                win.CodexParitySnapshotOverrideForTest = BuildCodexParityWithModel(baseNow.ToUniversalTime(), "gpt-6.3-astra", "continuous");
                win.ApplyCodexTelemetryForTest(win.CodexParitySnapshotOverrideForTest.Telemetry, isRunning: true);
                win.RenderPluginPeekForTest(480);
                win.ExpireAgyBannerForTest();
                SnapIsland(win);

                var codexPersistOk =
                    win.PluginPeekTitleForTest == "GPT-6.3 Astra · Persist ×2"
                    && win.ActiveCompactModelTierForTest == ModelTierKind.GptPersist
                    && win.ActiveOrbModelTierForTest == ModelTierKind.GptPersist;

                win.CodexParitySnapshotOverrideForTest = BuildCodexParityWithModel(baseNow.ToUniversalTime(), "gpt-6.3-astra", "max");
                win.ApplyCodexTelemetryForTest(win.CodexParitySnapshotOverrideForTest.Telemetry, isRunning: true);
                win.RenderPluginPeekForTest(480);
                win.ExpireAgyBannerForTest();
                SnapIsland(win);

                var codexMaxOk =
                    win.PluginPeekTitleForTest == "GPT-6.3 Astra · Max ×2"
                    && win.ActiveCompactModelTierForTest == ModelTierKind.GptMax
                    && win.ActiveOrbModelTierForTest == ModelTierKind.GptMax;

                check(
                    "Codex PluginPeek 主胶囊联动：Ultra / Persist(Continuous) / Max 三档均自动激活对应流光与同步 (N) 球",
                    codexUltraOk && codexPersistOk && codexMaxOk,
                    $"ultra={codexUltraOk}('{win.PluginPeekTitleForTest}'), persist={codexPersistOk}, max={codexMaxOk}");

                // --- 4b. Right-side 2.2s AI startup model banner FX (AgySplitBannerHost) ---
                win.ExitPluginPeek(unlockToolbar: true, applyState: false);
                win.ApplyCodexTelemetryForTest(null, isRunning: false);
                win.SetLightSurfaceForTest(false, immediate: true);
                win.SetAgyRunningTasksOverrideForTest(null);
                // Even when the main island is on a non-AI view (e.g. Clock), starting a high-tier AI pops the right banner with full FX!
                win.SetActivityForTest(new IslandActivity
                {
                    ProviderId = "clock",
                    Id = "clock:banner-fx-test",
                    Title = "09:30",
                    Subtitle = "Wed",
                }, agyRunningOverride: false);
                SnapIsland(win);

                var bannerBaseSnap = AgyQuotaProvider.CreateDemoSnapshot(baseNowMs);
                var bannerTiers = new (string Model, string ShortName, string Pool, ModelTierKind Expected)[]
                {
                    ("Gemini 4 Neon (XHigh)", "G4 Neon · XHigh", "gemini", ModelTierKind.GeminiXHigh),
                    ("GPT-6.3 Astra (Persistent)", "GPT-6.3 Astra · Persist", "codex", ModelTierKind.GptPersist),
                    ("GPT-6.3 Astra (Ultra)", "GPT-6.3 Astra · Ultra", "codex", ModelTierKind.GptUltra),
                    ("GPT-6.3 Astra (Max)", "GPT-6.3 Astra · Max", "codex", ModelTierKind.GptMax),
                };

                var allFourBannersOk = true;
                var bannerFlowShiftsOk = true;
                var bannerDiag = string.Empty;
                foreach (var bt in bannerTiers)
                {
                    win.ApplyAgySnapshotForBannerTest(bannerBaseSnap with { Running = [] }, isRunning: false);
                    SnapIsland(win);

                    ModelTierFxClock.OverrideElapsedSecondsForTest = 0.88;
                    var conv = new AgyRunningConversation($"bn-{bt.Expected}", bt.Model, bt.ShortName, bt.Pool, "generating");
                    win.ApplyAgySnapshotForBannerTest(bannerBaseSnap with { Running = [conv] }, isRunning: true);
                    SnapIsland(win);

                    var shiftA = win.BannerFlowShiftForTest;
                    var textOk = win.AgyBannerText == bt.Model
                        && win.AgySplitBannerText.Inlines.Count >= 2;
                    var activeOk =
                        win.IsAgyBannerActive
                        && win.IsAgyBannerDisplayed
                        && win.ActiveBannerModelTierForTest == bt.Expected
                        && win.AgyBannerModelFxView.Visibility == Visibility.Visible
                        && win.AgyBannerModelFxView.Opacity > 0.95
                        && win.AgyBannerModelFxView.Effect is null
                        && win.AgySplitBannerDotFlareView.Visibility == Visibility.Visible
                        && win.AgySplitBannerDotFlareView.Tier == bt.Expected
                        && win.IsModelTierFxAnimating
                        && win.IsRenderHooked
                        && textOk;

                    ModelTierFxClock.OverrideElapsedSecondsForTest = 2.64;
                    win.StepRenderFrameForTest(0.016);
                    var shiftB = win.BannerFlowShiftForTest;
                    var shifted = Math.Abs(shiftA - (-0.88 / 4.4)) < 1e-3
                        && Math.Abs(shiftB - (-2.64 / 4.4)) < 1e-3
                        && Math.Abs(shiftB - shiftA) > 0.1;
                    if (!activeOk)
                    {
                        allFourBannersOk = false;
                        bannerDiag += $"[{bt.Expected}:act={win.IsAgyBannerActive},t={win.ActiveBannerModelTierForTest},vis={win.AgyBannerModelFxView.Visibility},op={win.AgyBannerModelFxView.Opacity:F2},dot={win.AgySplitBannerDotFlareView.Visibility},txt='{win.AgyBannerText}',inl={win.AgySplitBannerText.Inlines.Count}] ";
                    }
                    if (!shifted) bannerFlowShiftsOk = false;
                }

                // ReducedMotion on active high-tier banner -> static FX stays visible, 0% CPU (!IsRenderHooked)
                MotionPreferences.ReducedMotionOverrideForTest = true;
                win.OnReducedMotionChanged();
                var bannerReducedOk =
                    win.IsAgyBannerDisplayed
                    && win.AgyBannerModelFxView.Visibility == Visibility.Visible
                    && win.AgyBannerModelFxView.IsStaticOnly
                    && !win.IsModelTierFxAnimating
                    && !win.IsRenderHooked;
                MotionPreferences.ReducedMotionOverrideForTest = false;
                win.OnReducedMotionChanged();

                // Expire high-tier banner -> cleans up AgyBannerModelFx + DotFlare and hands off smoothly to (N) orb FX!
                win.ExpireAgyBannerForTest();
                SnapIsland(win);
                var bannerToOrbHandoffOk =
                    !win.IsAgyBannerDisplayed
                    && win.AgyBannerModelFxView.Visibility == Visibility.Collapsed
                    && win.AgyBannerModelFxView.Opacity == 0.0
                    && win.AgySplitBannerDotFlareView.Visibility == Visibility.Collapsed
                    && win.IsAgySpinnerDisplayed
                    && win.AgyOrbModelFxView.Visibility == Visibility.Visible
                    && win.AgyOrbModelFxView.Opacity > 0.95
                    && win.ActiveOrbModelTierForTest == ModelTierKind.GptMax;

                // Baseline High banner ("Claude Opus 5.5 (High)") -> 0% CPU, zero FX layer, zero dot flare
                win.ApplyAgySnapshotForBannerTest(bannerBaseSnap with { Running = [] }, isRunning: false);
                SnapIsland(win);
                var baseConv = new AgyRunningConversation("bn-high", "Claude Opus 5.5 (High)", "Opus 5.5 · High", "3p", "generating");
                win.ApplyAgySnapshotForBannerTest(bannerBaseSnap with { Running = [baseConv] }, isRunning: true);
                SnapIsland(win);
                var baselineBannerZeroFxOk =
                    win.IsAgyBannerDisplayed
                    && win.AgyBannerText == "Claude Opus 5.5 (High)"
                    && win.ActiveBannerModelTierForTest == ModelTierKind.None
                    && win.AgyBannerModelFxView.Visibility == Visibility.Collapsed
                    && win.AgySplitBannerDotFlareView.Visibility == Visibility.Collapsed
                    && !win.IsModelTierFxAnimating
                    && !win.IsRenderHooked;

                win.ApplyAgySnapshotForBannerTest(bannerBaseSnap with { Running = [] }, isRunning: false);
                SnapIsland(win);

                check(
                    "右侧 AI 启动弹出横幅流光特效：4 档高阶（XHigh/Persist/Ultra/Max）在非 AI 栏亦激活柔光+随机微粒+点光晕+流光文字，减弱动态 0% CPU、2.2s 到期无缝交接 (N) 球、High 基线零特效零开销",
                    allFourBannersOk && bannerFlowShiftsOk && bannerReducedOk && bannerToOrbHandoffOk && baselineBannerZeroFxOk,
                    $"all4={allFourBannersOk}({bannerDiag}), flow={bannerFlowShiftsOk}, reduced={bannerReducedOk}, handoff={bannerToOrbHandoffOk}, base0={baselineBannerZeroFxOk}");

                // --- 5. Optional 2× Real WPF Visual Verification Screenshots ---
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    RenderShowcaseSheets(win, pluginHost, baseNow, mixedTasks, shotDir, check);
                }

                return true;
            }
            finally
            {
                ModelTierFxClock.OverrideElapsedSecondsForTest = prevClock;
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                Loc.SetLanguage(prevLang, notify: false);
                try { win.Close(); } catch { }
                try { Directory.Delete(tmpPluginDir, recursive: true); } catch { }
            }
        });

        if (!ok)
            check("ModelTierFx IslandWindow STA 集成环境", false, "STA 线程执行异常");
    }

    private static void RenderShowcaseSheets(
        IslandWindow win,
        PluginHost pluginHost,
        DateTimeOffset baseNow,
        IReadOnlyList<AgyRunningTaskInfo> mixedTasks,
        string shotDir,
        Action<string, bool, string> check)
    {
        var baseNowMs = baseNow.ToUnixTimeMilliseconds();
        var rootGrid = (FrameworkElement)win.Content;
        win.ExitPluginPeek(unlockToolbar: true, applyState: false);
        win.ApplyCodexTelemetryForTest(null, isRunning: false);

        // Helper: capture real WPF compact pill + (N) orb cropped cleanly around the island
        BitmapSource CapturePillAndOrb(string title, string sub, IReadOnlyList<AgyRunningTaskInfo> orbTasks, bool light, bool reducedMotion = false)
        {
            MotionPreferences.ReducedMotionOverrideForTest = reducedMotion;
            win.OnReducedMotionChanged();
            win.SetLightSurfaceForTest(light, immediate: true);
            win.CloseAgyTasksPopoverForTest(animate: false);
            win.SetAgyRunningTasksOverrideForTest(orbTasks);
            win.SetActivityForTest(MakeAgyCompactActivity(title, sub), agyRunningOverride: orbTasks.Count > 0, agyRunningCountOverride: orbTasks.Count);
            SnapIsland(win);
            if (!reducedMotion)
                win.StepRenderFrameForTest(0.016);
            win.UpdateLayout();
            FlushUi(DispatcherPriority.Render);
            return CaptureCrop(win.IslandBody, 560, 140, new Rect(55, 36, 480, 68), scale: 2.0);
        }

        // === Sheet 1: Dark Surface — All 4 Special Tiers + High Baseline + Expanded 5-Row Popover ===
        ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92; // Unified master-clock peak across every surface!
        var darkPills = new (string Label, BitmapSource Image)[]
        {
            ("1. Gemini XHigh (GNeon · XHigh) + (3) Sapphire Orb",
                CapturePillAndOrb("GNeon · XHigh", "G 5h 79% · 4h 41m (23:11)", MakeSingleTierTasks(baseNowMs, "Gemini 4 Neon (XHigh)", 3), light: false)),
            ("2. GPT Persist (GPT-6.3 Astra · Persist) + (2) Emerald-Aqua ∞ Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Persist", "5h 88% · 3h 20m (17:50)", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Persistent)", 2), light: false)),
            ("3. GPT Ultra (GPT-6.3 Astra · Ultra) + (4) Cosmic Indigo-Violet Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Ultra", "5h 74% · 2h 15m (16:45)", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Ultra)", 4), light: false)),
            ("4. GPT Max (GPT-6.3 Astra · Max) + (2) Molten Champagne-Gold Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Max", "5h 62% · 1h 50m (16:20)", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Max)", 2), light: false)),
            ("5. Normal Baseline (GNeon · High) + Neutral White (2) Orb — 100% Untouched",
                CapturePillAndOrb("GNeon · High", "G 5h 91% · 4h 10m (18:40)", MakeSingleTierTasks(baseNowMs, "Gemini 4 Neon (High)", 2), light: false)),
        };

        // Capture real WPF Pill + (5) Orb + Expanded Running tasks Popover (5 mixed rows: XHigh / Persist / Ultra / Max(85% Warn) / High)
        MotionPreferences.ReducedMotionOverrideForTest = false;
        win.OnReducedMotionChanged();
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetAgyRunningTasksOverrideForTest(mixedTasks);
        win.SetActivityForTest(MakeAgyCompactActivity("GNeon · XHigh", "G 5h 79% · 4h 41m (23:11)"), agyRunningOverride: true, agyRunningCountOverride: 5);
        SnapIsland(win);
        win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: mixedTasks);
        win.StepRenderFrameForTest(0.016);
        win.UpdateLayout();
        FlushUi(DispatcherPriority.Render);
        var popWinH = Math.Max(260, Math.Ceiling(win.Height));
        var darkPopoverComposite = CaptureCrop(rootGrid, 880, popWinH, new Rect(220, 0, 656, Math.Min(popWinH, 260)), scale: 2.0);

        var sheet1Path = Path.Combine(shotDir, "wpf-model-tier-fx-dark-showcase.png");
        SaveCompositeSheet(
            sheet1Path,
            "Shima Native WPF 120fps Model Tier Flowing-Light FX — Dark Surface (2x Real WPF RenderTargetBitmap)",
            "Zero Outer/Edge Glows · 4.4s Master-Clock Sync · Randomized 4-Variant Particles · Borderless Themed Orb & Badges",
            darkBackdrop: true,
            darkPills,
            ("Location A1 + A2 + Location B Live Expanded Popover (XHigh / Persist / Ultra / Max+85%Warn / High Baseline)", darkPopoverComposite));

        check("2× 真实 WPF 截图 1 导出（深色全 5 档胶囊 + 旋转球 + 5 行混排展开浮层）",
            File.Exists(sheet1Path) && new FileInfo(sheet1Path).Length > 20_000,
            sheet1Path);

        // === Sheet 2: Adaptive Light Surface + Codex PluginPeek + ReducedMotion Static Snapshot ===
        var lightPills = new (string Label, BitmapSource Image)[]
        {
            ("1. Adaptive Light · Gemini XHigh + (3) Sapphire Orb",
                CapturePillAndOrb("GNeon · XHigh", "G 5h 79% · 4h 41m", MakeSingleTierTasks(baseNowMs, "Gemini 4 Neon (XHigh)", 3), light: true)),
            ("2. Adaptive Light · GPT Persist + (2) Emerald-Teal Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Persist", "5h 88% · 3h 20m", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Persistent)", 2), light: true)),
            ("3. Adaptive Light · GPT Ultra + (4) Royal-Violet Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Ultra", "5h 74% · 2h 15m", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Ultra)", 4), light: true)),
            ("4. Adaptive Light · GPT Max + (2) Amber-Rose Orb",
                CapturePillAndOrb("GPT-6.3 Astra · Max", "5h 62% · 1h 50m", MakeSingleTierTasks(baseNowMs, "GPT-6.3 Astra (Max)", 2), light: true)),
            ("5. ReducedMotion Static Snapshot (Dark · 0% CPU · All 4 Particle Styles)",
                CapturePillAndOrb("GNeon · XHigh", "ReducedMotion · 0% Idle CPU", MakeSingleTierTasks(baseNowMs, "Gemini 4 Neon (XHigh)", 3), light: false, reducedMotion: true)),
        };

        // Light surface expanded popover with all 5 mixed rows
        MotionPreferences.ReducedMotionOverrideForTest = false;
        win.OnReducedMotionChanged();
        win.SetLightSurfaceForTest(true, immediate: true);
        win.SetAgyRunningTasksOverrideForTest(mixedTasks);
        win.SetActivityForTest(MakeAgyCompactActivity("GPT-6.3 Astra · Ultra", "5h 74% · 2h 15m"), agyRunningOverride: true, agyRunningCountOverride: 5);
        SnapIsland(win);
        win.OpenAgyTasksPopoverForTest(pinnedByClick: true, animate: false, overrideTasks: mixedTasks);
        win.StepRenderFrameForTest(0.016);
        win.UpdateLayout();
        FlushUi(DispatcherPriority.Render);
        var lightPopH = Math.Max(260, Math.Ceiling(win.Height));
        var lightPopoverComposite = CaptureCrop(rootGrid, 880, lightPopH, new Rect(220, 0, 656, Math.Min(lightPopH, 260)), scale: 2.0);

        // Codex PluginPeek real compact pill capture (Dark surface · GPT-6.3 Astra · Ultra)
        win.CloseAgyTasksPopoverForTest(animate: false);
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetAgyRunningTasksOverrideForTest(null);
        win.SetAgyRunningForTest(false);
        var codexView = BuildLiveCodexView(baseNow.ToUniversalTime(), 82, 68);
        pluginHost.Store.Upsert(codexView);
        win.CodexParitySnapshotOverrideForTest = BuildCodexParityWithModel(baseNow.ToUniversalTime(), "gpt-6.3-astra", "ultra", singleRunning: true);
        win.ToggleDedicatedPluginFromToolbar(CodexPackage.Id, preferPeek: true);
        win.ApplyCodexTelemetryForTest(win.CodexParitySnapshotOverrideForTest.Telemetry, isRunning: true);
        win.RenderPluginPeekForTest(480);
        win.ExpireAgyBannerForTest();
        SnapIsland(win);
        win.StepRenderFrameForTest(0.016);
        win.UpdateLayout();
        FlushUi(DispatcherPriority.Render);
        var codexPeekBmp = CaptureCrop(win.IslandBody, 560, 140, new Rect(55, 36, 480, 68), scale: 2.0);

        var sheet2Path = Path.Combine(shotDir, "wpf-model-tier-fx-light-and-codex-showcase.png");
        SaveCompositeSheet(
            sheet2Path,
            "Shima Native WPF Model Tier FX — Adaptive Light + Codex PluginPeek + ReducedMotion (2x Real WPF)",
            "Adaptive Light Jewel Palette · Real Codex PluginPeek Pill · Crisp 0% CPU ReducedMotion Snapshot",
            darkBackdrop: false,
            [.. lightPills, ("6. Real Codex PluginPeek Pill (Dark · GPT-6.3 Astra · Ultra) + Synchronized Orb", codexPeekBmp)],
            ("Adaptive Light Expanded Running tasks Popover (Ultra Active Header + 5 Mixed Rows)", lightPopoverComposite));

        check("2× 真实 WPF 截图 2 导出（浅色自适应全档 + Codex PluginPeek 实绘 + 减弱动态静态帧 + 浅色 5 行浮层）",
            File.Exists(sheet2Path) && new FileInfo(sheet2Path).Length > 20_000,
            sheet2Path);

        // === Sheet 3: Right-Side 2.2s AI Startup Model Banner FX (Dark & Adaptive Light across all 4 tiers + High baseline) ===
        win.ExitPluginPeek(unlockToolbar: true, applyState: false);
        win.ApplyCodexTelemetryForTest(null, isRunning: false);
        win.CloseAgyTasksPopoverForTest(animate: false);
        win.SetAgyRunningTasksOverrideForTest(null);
        var bannerSnapBase = AgyQuotaProvider.CreateDemoSnapshot(baseNowMs);

        BitmapSource CaptureStartupBanner(string model, string shortName, string pool, bool light, bool reducedMotion = false)
        {
            MotionPreferences.ReducedMotionOverrideForTest = reducedMotion;
            win.OnReducedMotionChanged();
            win.SetLightSurfaceForTest(light, immediate: true);
            win.ApplyAgySnapshotForBannerTest(bannerSnapBase with { Running = [] }, isRunning: false);
            win.SetActivityForTest(MakeAgyCompactActivity(shortName, "5h 82% · 3h 15m"), agyRunningOverride: false);
            SnapIsland(win);

            var conv = new AgyRunningConversation($"shot-{model}-{light}", model, shortName, pool, "generating");
            win.ApplyAgySnapshotForBannerTest(bannerSnapBase with { Running = [conv] }, isRunning: true);
            SnapIsland(win);
            if (!reducedMotion)
                win.StepRenderFrameForTest(0.016);
            win.UpdateLayout();
            FlushUi(DispatcherPriority.Render);
            return CaptureCrop(rootGrid, 880, 140, new Rect(220, 0, 560, 68), scale: 2.0);
        }

        ModelTierFxClock.OverrideElapsedSecondsForTest = 1.92;
        var darkBanners = new (string Label, BitmapSource Image)[]
        {
            ("1. Dark · Gemini 4 Neon (XHigh) — 2.2s Startup Banner (Wash + 11 Particles + Star Flare + Iridescent Text)",
                CaptureStartupBanner("Gemini 4 Neon (XHigh)", "GNeon · XHigh", "gemini", light: false)),
            ("2. Dark · GPT-6.3 Astra (Persistent) — Emerald-Aqua ∞ Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Persistent)", "GPT-6.3 Astra · Persist", "codex", light: false)),
            ("3. Dark · GPT-6.3 Astra (Ultra) — Cosmic Violet Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Ultra)", "GPT-6.3 Astra · Ultra", "codex", light: false)),
            ("4. Dark · GPT-6.3 Astra (Max) — Molten Champagne-Gold Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Max)", "GPT-6.3 Astra · Max", "codex", light: false)),
            ("5. Dark · Claude Opus 5.5 (High) Baseline — 100% Untouched Neutral (0% CPU)",
                CaptureStartupBanner("Claude Opus 5.5 (High)", "Opus 5.5 · High", "3p", light: false)),
        };

        var lightBanners = new (string Label, BitmapSource Image)[]
        {
            ("6. Light · Gemini 4 Neon (XHigh) Startup Banner",
                CaptureStartupBanner("Gemini 4 Neon (XHigh)", "GNeon · XHigh", "gemini", light: true)),
            ("7. Light · GPT-6.3 Astra (Persistent) Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Persistent)", "GPT-6.3 Astra · Persist", "codex", light: true)),
            ("8. Light · GPT-6.3 Astra (Ultra) Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Ultra)", "GPT-6.3 Astra · Ultra", "codex", light: true)),
            ("9. Light · GPT-6.3 Astra (Max) Startup Banner",
                CaptureStartupBanner("GPT-6.3 Astra (Max)", "GPT-6.3 Astra · Max", "codex", light: true)),
            ("10. Dark · ReducedMotion Static Snapshot (GPT-6.3 Astra (Max) · 0% CPU)",
                CaptureStartupBanner("GPT-6.3 Astra (Max)", "GPT-6.3 Astra · Max", "codex", light: false, reducedMotion: true)),
        };

        MotionPreferences.ReducedMotionOverrideForTest = false;
        win.OnReducedMotionChanged();
        win.ApplyAgySnapshotForBannerTest(bannerSnapBase with { Running = [] }, isRunning: false);

        var sheet3Path = Path.Combine(shotDir, "wpf-model-tier-fx-startup-banner-2x.png");
        SaveDualColumnBannerSheet(
            sheet3Path,
            "Shima Right-Side AI Startup Model Banner (2.2s) — Model Tier Flowing-Light FX (2x Real WPF)",
            "1px-Inset Stadium Clip · Zero Outer Glow · 4.4s Master-Clock Sync · Dot Flare + Iridescent Text + 11 Typography-Safe Particles",
            darkBanners,
            lightBanners);

        check("2× 真实 WPF 截图 3 导出（深/浅双岛 4 档高阶右侧 AI 启动弹出横幅 + High 基线 + 减弱动态静态帧）",
            File.Exists(sheet3Path) && new FileInfo(sheet3Path).Length > 20_000,
            sheet3Path);
    }

    private static void SaveDualColumnBannerSheet(
        string outPath,
        string title,
        string subtitle,
        (string Label, BitmapSource Image)[] leftRows,
        (string Label, BitmapSource Image)[] rightRows)
    {
        const double scale = 2.0;
        const double pad = 24.0;
        const double headerH = 54.0;
        const double colW = 580.0;
        const double colGap = 24.0;
        const double rowH = 98.0;

        var rowsCount = Math.Max(leftRows.Length, rightRows.Length);
        var sheetW = (pad * 2) + (colW * 2) + colGap;
        var sheetH = pad + headerH + (rowsCount * rowH) + pad;

        var titleFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var bodyFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bgBrush = new LinearGradientBrush(Color.FromRgb(0x16, 0x1A, 0x24), Color.FromRgb(0x0E, 0x11, 0x18), 90.0);
        var cardDark = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        var cardLight = new SolidColorBrush(Color.FromRgb(0xD5, 0xDC, 0xE8));
        var labelDark = new SolidColorBrush(Color.FromArgb(0xD8, 0xE2, 0xE8, 0xF0));
        var labelLight = new SolidColorBrush(Color.FromRgb(0x1A, 0x20, 0x2C));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, sheetW, sheetH));
            dc.DrawText(new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, titleFace, 15.5, Brushes.White, scale), new Point(pad, pad));
            dc.DrawText(new FormattedText(subtitle, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 11.5, labelDark, scale), new Point(pad, pad + 24));

            for (var i = 0; i < leftRows.Length; i++)
            {
                var y = pad + headerH + (i * rowH);
                dc.DrawRoundedRectangle(cardDark, null, new Rect(pad, y, colW, rowH - 8), 12, 12);
                dc.DrawText(new FormattedText(leftRows[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 10.5, labelDark, scale), new Point(pad + 12, y + 6));
                dc.DrawImage(leftRows[i].Image, new Rect(pad + 10, y + 22, 560, 68));
            }

            var rx = pad + colW + colGap;
            for (var i = 0; i < rightRows.Length; i++)
            {
                var y = pad + headerH + (i * rowH);
                var isLightCard = i < 4;
                dc.DrawRoundedRectangle(isLightCard ? cardLight : cardDark, null, new Rect(rx, y, colW, rowH - 8), 12, 12);
                dc.DrawText(new FormattedText(rightRows[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 10.5, isLightCard ? labelLight : labelDark, scale), new Point(rx + 12, y + 6));
                dc.DrawImage(rightRows[i].Image, new Rect(rx + 10, y + 22, 560, 68));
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

    private static IReadOnlyList<AgyRunningTaskInfo> BuildFiveMixedTierTasks(long nowMs)
    {
        AgyContextWindowSnapshot Ctx(double frac)
        {
            const long max = 512_000L;
            var used = (long)Math.Round(max * frac);
            return new AgyContextWindowSnapshot(
                used, max,
                [new AgyContextCategorySlice(AgyContextCategoryKind.ChatMessages, false, used)],
                nowMs)
            { IsProviderReported = true };
        }

        return
        [
            new AgyRunningTaskInfo("#fx-1", "Generating", TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(14)), "Gemini 4 Neon (XHigh)", Ctx(0.46), new AgyTaskChecklistProgress(3, 1, 1, 0, 0, 5, 1)),
            new AgyRunningTaskInfo("codex:#fx-2", "Generating", TimeSpan.FromMinutes(8).Add(TimeSpan.FromSeconds(42)), "GPT-6.3 Astra (Persistent)", Ctx(0.58)),
            new AgyRunningTaskInfo("codex:#fx-3", "Thinking", TimeSpan.FromMinutes(1).Add(TimeSpan.FromSeconds(27)), "GPT-6.3 Astra (Ultra)", Ctx(0.64)),
            new AgyRunningTaskInfo("codex:#fx-4", "Generating", TimeSpan.FromMinutes(4).Add(TimeSpan.FromSeconds(5)), "GPT-6.3 Astra (Max)", Ctx(0.85)), // >=80% Warning context preservation check!
            new AgyRunningTaskInfo("#fx-5", "Tool", TimeSpan.FromSeconds(38), "Gemini 4 Neon (High)", Ctx(0.32)),
        ];
    }

    private static IReadOnlyList<AgyRunningTaskInfo> MakeSingleTierTasks(long nowMs, string modelName, int count)
    {
        var list = new List<AgyRunningTaskInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var isCodex = modelName.Contains("GPT", StringComparison.OrdinalIgnoreCase);
            list.Add(new AgyRunningTaskInfo(
                (isCodex ? "codex:" : "") + $"#t-{i + 1}",
                i == 0 ? "Generating" : "Thinking",
                TimeSpan.FromSeconds(45 + (i * 19)),
                modelName,
                new AgyContextWindowSnapshot(220_000, 512_000, [], nowMs) { IsProviderReported = true }));
        }
        return list;
    }

    private static IslandActivity MakeAgyCompactActivity(string title, string subtitle) => new()
    {
        ProviderId = AgyQuotaProvider.ProviderKey,
        Id = $"agy-fx-{title}",
        Title = title,
        Subtitle = subtitle,
        Glyph = "\uE9D9",
        AccentColor = Color.FromRgb(0x34, 0xC7, 0x59),
        Priority = ActivityPriority.Normal,
        WantsMainSlot = true,
    };

    private static PluginView BuildLiveCodexView(DateTimeOffset nowUtc, double pct5h, double pct7d)
    {
        var obs = nowUtc.AddSeconds(-15);
        var quota = new QuotaCardData(
            Status: QuotaStatus.Ok,
            IsSample: false,
            SyncedAtUtc: obs,
            Windows:
            [
                new QuotaWindowData("primary", "5 hours", 300, pct5h, nowUtc.AddHours(2).AddMinutes(15), 10.0, null),
                new QuotaWindowData("secondary", "7 days", 10080, pct7d, nowUtc.AddDays(4), null, null),
            ],
            AccountKey: "aaaa1111bbbb2222",
            PlanType: "pro");
        var snap = new PluginSnapshot("codex-fx", 1, obs, 900, "Codex", null, [], quota);
        return new PluginView(CodexPackage.Id, CodexMonitor.Name, CodexMonitor.Attribution, snap, PluginFreshness.Fresh, LastObservedAt: obs);
    }

    private static CodexMultiAccountSnapshot BuildCodexParityWithModel(DateTimeOffset nowUtc, string rawModel, string effort, bool singleRunning = false)
    {
        var (full, shortName) = CodexUsageReader.FormatCodexModelDisplay(rawModel, effort);
        var nowMs = nowUtc.ToUnixTimeMilliseconds();
        var acct = new CodexAccountEntry(
            "aaaa1111bbbb2222", 1, null, "pro", true, false, false, nowUtc,
            [new CodexAccountWindowSnapshot("primary", 300, 82.0, nowUtc.AddHours(2).AddMinutes(15))]);
        AgyRunningConversation[] running = singleRunning
            ? [new AgyRunningConversation("s1", full, shortName, "codex", "generating")]
            : [
                new AgyRunningConversation("s1", full, shortName, "codex", "generating"),
                new AgyRunningConversation("s2", full, shortName, "codex", "thinking"),
            ];
        AgyRunningTaskInfo[] tasks = singleRunning
            ? [new AgyRunningTaskInfo("#c1", "Generating", TimeSpan.FromSeconds(54), full, new AgyContextWindowSnapshot(210_000, 512_000, [], nowMs) { IsProviderReported = true })]
            : [
                new AgyRunningTaskInfo("#c1", "Generating", TimeSpan.FromSeconds(54), full, new AgyContextWindowSnapshot(210_000, 512_000, [], nowMs) { IsProviderReported = true }),
                new AgyRunningTaskInfo("#c2", "Thinking", TimeSpan.FromSeconds(22), full, new AgyContextWindowSnapshot(120_000, 512_000, [], nowMs) { IsProviderReported = true }),
            ];
        var telemetry = new CodexTelemetrySnapshot(full, shortName, [], running, tasks, nowMs);
        return new CodexMultiAccountSnapshot(acct.AccountKey, [acct], [acct], telemetry);
    }

    private static int RenderAndCountAlpha(FrameworkElement el, int w, int h, double scale)
    {
        el.Measure(new Size(w, h));
        el.Arrange(new Rect(0, 0, w, h));
        el.UpdateLayout();
        var pxW = Math.Max(1, (int)Math.Ceiling(w * scale));
        var pxH = Math.Max(1, (int)Math.Ceiling(h * scale));
        var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        rtb.Render(el);
        var buf = new byte[pxW * pxH * 4];
        rtb.CopyPixels(buf, pxW * 4, 0);
        var nz = 0;
        for (var i = 3; i < buf.Length; i += 4)
            if (buf[i] > 8) nz++;
        return nz;
    }

    private static Color SampleDominantRgb(AgySplitSpinner sp, int pxW, int pxH, double dpi)
    {
        sp.Measure(new Size(AgySplitSpinner.CanvasSize, AgySplitSpinner.CanvasSize));
        sp.Arrange(new Rect(0, 0, AgySplitSpinner.CanvasSize, AgySplitSpinner.CanvasSize));
        sp.UpdateLayout();
        var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(sp);
        var buf = new byte[pxW * pxH * 4];
        rtb.CopyPixels(buf, pxW * 4, 0);
        long rSum = 0, gSum = 0, bSum = 0, count = 0;
        for (var i = 0; i < buf.Length; i += 4)
        {
            var a = buf[i + 3];
            if (a < 180) continue;
            // Ignore inner center pixels where count numeral sits
            var idx = i / 4;
            var x = (idx % pxW) - (pxW * 0.5);
            var y = (idx / pxW) - (pxH * 0.5);
            var dist = Math.Sqrt((x * x) + (y * y));
            if (dist < pxW * 0.28) continue;

            // Un-premultiply
            var r = Math.Min(255, (buf[i + 2] * 255) / a);
            var g = Math.Min(255, (buf[i + 1] * 255) / a);
            var b = Math.Min(255, (buf[i] * 255) / a);
            rSum += r;
            gSum += g;
            bSum += b;
            count++;
        }
        return count == 0
            ? Colors.Black
            : Color.FromRgb((byte)(rSum / count), (byte)(gSum / count), (byte)(bSum / count));
    }

    private static BitmapSource CaptureCrop(FrameworkElement el, double fullW, double fullH, Rect cropDip, double scale)
    {
        var rtb = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(fullW * scale)),
            Math.Max(1, (int)Math.Ceiling(fullH * scale)),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        rtb.Render(el);

        var x = Math.Clamp((int)Math.Floor(cropDip.X * scale), 0, rtb.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Floor(cropDip.Y * scale), 0, rtb.PixelHeight - 1);
        var w = Math.Clamp((int)Math.Ceiling(cropDip.Width * scale), 1, rtb.PixelWidth - x);
        var h = Math.Clamp((int)Math.Ceiling(cropDip.Height * scale), 1, rtb.PixelHeight - y);
        var cropped = new CroppedBitmap(rtb, new Int32Rect(x, y, w, h));
        cropped.Freeze();
        return cropped;
    }

    private static void SaveCompositeSheet(
        string outPath,
        string title,
        string subtitle,
        bool darkBackdrop,
        (string Label, BitmapSource Image)[] rows,
        (string Label, BitmapSource Image) popoverPanel)
    {
        const double scale = 2.0;
        const double pad = 26.0;
        const double headerH = 54.0;
        const double leftColW = 500.0;
        const double rightColW = 656.0;
        const double colGap = 24.0;
        const double rowSlotH = 92.0;

        var sheetW = (pad * 2) + leftColW + colGap + rightColW;
        var leftH = rows.Length * rowSlotH;
        var rightH = 30.0 + (popoverPanel.Image.PixelHeight / scale);
        var sheetH = pad + headerH + Math.Max(leftH, rightH) + pad;

        var titleFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var bodyFace = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var bgBrush = darkBackdrop
            ? new LinearGradientBrush(Color.FromRgb(0x14, 0x17, 0x20), Color.FromRgb(0x0B, 0x0E, 0x15), 90.0)
            : new LinearGradientBrush(Color.FromRgb(0xD8, 0xDF, 0xEB), Color.FromRgb(0xC7, 0xD1, 0xE2), 90.0);
        var cardBg = darkBackdrop
            ? new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        var headingFg = darkBackdrop ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x14, 0x18, 0x22));
        var subFg = darkBackdrop
            ? new SolidColorBrush(Color.FromArgb(0xB8, 0xE2, 0xE8, 0xF0))
            : new SolidColorBrush(Color.FromArgb(0xC8, 0x1E, 0x29, 0x3B));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, sheetW, sheetH));

            var tFt = new FormattedText(title, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, titleFace, 16, headingFg, scale);
            dc.DrawText(tFt, new Point(pad, pad));
            var sFt = new FormattedText(subtitle, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 11.5, subFg, scale);
            dc.DrawText(sFt, new Point(pad, pad + 24));

            var y = pad + headerH;
            for (var i = 0; i < rows.Length; i++)
            {
                var (label, img) = rows[i];
                dc.DrawRoundedRectangle(cardBg, null, new Rect(pad, y, leftColW, rowSlotH - 8), 12, 12);
                var lFt = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 11, subFg, scale);
                dc.DrawText(lFt, new Point(pad + 12, y + 7));
                var imgW = img.PixelWidth / scale;
                var imgH = img.PixelHeight / scale;
                dc.DrawImage(img, new Rect(pad + 10, y + 22, Math.Min(leftColW - 20, imgW), Math.Min(64, imgH)));
                y += rowSlotH;
            }

            // Right column: Expanded Popover live capture
            var rx = pad + leftColW + colGap;
            var ry = pad + headerH;
            var popH = popoverPanel.Image.PixelHeight / scale;
            dc.DrawRoundedRectangle(cardBg, null, new Rect(rx, ry, rightColW, popH + 38), 14, 14);
            var pFt = new FormattedText(popoverPanel.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bodyFace, 11, subFg, scale);
            dc.DrawText(pFt, new Point(rx + 14, ry + 10));
            dc.DrawImage(popoverPanel.Image, new Rect(rx, ry + 30, popoverPanel.Image.PixelWidth / scale, popH));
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

    private static void SnapIsland(IslandWindow win)
    {
        for (var i = 0; i < 180; i++)
            win.StepRenderFrameForTest(0.016);
        win.StepRenderFrameForTest(0.0);
        FlushUi(DispatcherPriority.Background);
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
