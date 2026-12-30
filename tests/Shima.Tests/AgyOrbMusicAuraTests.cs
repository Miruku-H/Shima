using System.IO;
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
/// 回归测试与 2× 真窗口视觉验收：右侧全部悬浮气泡（32×32 圆球至 250×32 宽胶囊，覆盖 Pill / Expanded / Dot 三态）的
/// 统一音乐融合层（方案 2 琉璃光球 + 方案 4 共振丝弦）。
/// 覆盖 FullOrb（Agent 运行球/预警胶囊）、OrbHalo（AirPods/蓝牙摘戴、音量/静音、单点隐私）与
/// CapsulePerimeter（Wi-Fi/No Wi-Fi、U 盘 in/out、整点/通知横幅、2–3 点隐私、模型/切歌/插件胶囊）无缝形态形变、
/// 独立 6 条音频频谱球免叠加额外光球、跑道周缘净空守卫、展开态与灵动点态右球适配、AudioPulse 按需保活、
/// 静音/暂停/减动效 0% 空闲开销与暗/亮双岛视觉验收。
/// </summary>
public sealed class AgyOrbMusicAuraTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(AgyOrbMusicAuraTests), () => Run(), output);

    private sealed class FakeMediaProvider : IIslandProvider
    {
        public string Id => "media";
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Publish(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 右侧全悬浮气泡音乐融合层（FullOrb / OrbHalo / CapsulePerimeter · 琉璃+丝弦）自检 ===");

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

        RunRendererUnitTests(Check);
        RunIslandIntegrationAndShotTests(Check, shotDir);

        Console.WriteLine($"  汇总：{pass}/{pass + fail} 通过");
        return fail == 0;
    }

    private static void RunRendererUnitTests(Action<string, bool, string> check)
    {
        var ok = RunSta(() =>
        {
            // 1. 伴生色派生与灰白回落
            var darkComp = AgyOrbMusicAura.DeriveCompanionColor(Color.FromRgb(0xF5, 0x9E, 0x7A), lightSurface: false);
            var lightComp = AgyOrbMusicAura.DeriveCompanionColor(Color.FromRgb(0xC8, 0x5E, 0x24), lightSurface: true);
            var aura = new AgyOrbMusicAura();
            aura.SetLightSurface(false);
            aura.SetPalette(Color.FromRgb(0xDC, 0xDC, 0xDC)); // 近中性灰应回落温润暖珊瑚金
            var fallbackPair = aura.ActiveColors;

            check(
                "双色派生与中性灰回落：非灰主色生成独立伴生色，灰白封面自动回落暖珊瑚金不发灰",
                darkComp != Color.FromRgb(0xF5, 0x9E, 0x7A)
                && lightComp != Color.FromRgb(0xC8, 0x5E, 0x24)
                && fallbackPair.Primary.R > fallbackPair.Primary.B + 30
                && fallbackPair.Primary != fallbackPair.Secondary,
                $"darkComp={darkComp}, lightComp={lightComp}, fallback={fallbackPair}");

            // 2. FullOrb -> OrbHalo -> CapsulePerimeter -> FullOrb 连续形态形变，全程保活双丝弦，暂停彻底归零
            aura.SetPalette(Color.FromRgb(0xFF, 0xB8, 0xD9), Color.FromRgb(0xD8, 0x92, 0xFF));
            aura.SetMode(AgyOrbMusicAuraMode.FullOrb);
            aura.SetBubbleWidth(32.0);
            aura.SetActive(true);
            float[] beat = [0.92f, 0.78f, 0.66f, 0.58f, 0.50f, 0.42f];
            for (var i = 0; i < 60; i++)
                aura.Step(beat, 1.0 / 60.0);

            var fullPresence = aura.Presence;
            var fullSilk = aura.SilkPresence;
            var fullRadius = aura.OrbitRadius;
            var fullBlend = aura.PerimeterBlend;
            var fullEnergy = aura.Energy;

            // 切换为 OrbHalo（如单点隐私球 r=12.6）：丝弦不断层，无缝外扩到外圈
            aura.SetHaloRadius(AgyOrbMusicAura.PrivacyHaloRadius);
            aura.SetMode(AgyOrbMusicAuraMode.OrbHalo);
            for (var i = 0; i < 60; i++)
                aura.Step(beat, 1.0 / 60.0);
            var haloPresence = aura.Presence;
            var haloSilk = aura.SilkPresence;
            var haloRadius = aura.OrbitRadius;
            var haloBlend = aura.PerimeterBlend;

            // 切换为 CapsulePerimeter（如 140px 宽胶囊）：丝弦持续点亮并延展为跑道内周
            aura.SetBubbleWidth(140.0);
            aura.SetMode(AgyOrbMusicAuraMode.CapsulePerimeter);
            for (var i = 0; i < 60; i++)
                aura.Step(beat, 1.0 / 60.0);
            var capPresence = aura.Presence;
            var capSilk = aura.SilkPresence;
            var capRadius = aura.OrbitRadius;
            var capBlend = aura.PerimeterBlend;

            // 切回 FullOrb：平滑回缩回 r=8.6 内环
            aura.SetBubbleWidth(32.0);
            aura.SetMode(AgyOrbMusicAuraMode.FullOrb);
            for (var i = 0; i < 60; i++)
                aura.Step(beat, 1.0 / 60.0);
            var backRadius = aura.OrbitRadius;
            var backBlend = aura.PerimeterBlend;

            // 音乐暂停：彻底归零并释放动态渲染
            aura.SetActive(false);
            for (var i = 0; i < 120; i++)
                aura.Step(default, 1.0 / 60.0);

            var settledPresence = aura.Presence;
            var settledSilk = aura.SilkPresence;
            var settledEnergy = aura.Energy;
            var settledActive = aura.IsVisualActive;

            check(
                "三模式连续形变与暂停归零：FullOrb(8.6) ↔ OrbHalo(12.6) ↔ CapsulePerimeter(13.2) 丝弦始终连贯不灭，暂停后全部归零停渲",
                fullPresence > 0.95 && fullSilk > 0.95 && Math.Abs(fullRadius - 8.6) < 0.05 && fullBlend < 0.01 && fullEnergy > 0.55
                && haloPresence > 0.95 && haloSilk > 0.95 && Math.Abs(haloRadius - 12.6) < 0.05 && haloBlend > 0.99
                && capPresence > 0.95 && capSilk > 0.95 && Math.Abs(capRadius - 13.2) < 0.05 && capBlend > 0.99
                && Math.Abs(backRadius - 8.6) < 0.05 && backBlend < 0.01
                && !settledActive && settledPresence == 0.0 && settledSilk == 0.0 && settledEnergy == 0.0,
                $"full=({fullPresence:F2},{fullSilk:F2},r={fullRadius:F2},b={fullBlend:F2}), halo=(r={haloRadius:F2},b={haloBlend:F2}), cap=(r={capRadius:F2},b={capBlend:F2}), back=(r={backRadius:F2},b={backBlend:F2}), settled=({settledActive},{settledPresence:F2})");

            // 3. 静音稳态 0% CPU 收敛守卫：三种模式在无声输入下都能完全收敛到 IsTransitioning=false
            aura.SetBubbleWidth(110.0);
            aura.SetMode(AgyOrbMusicAuraMode.CapsulePerimeter);
            aura.SetActive(true);
            for (var i = 0; i < 120; i++)
                aura.Step(default, 1.0 / 60.0);
            var silentSettled = aura.Presence == 1.0 && aura.SilkPresence == 1.0 && !aura.IsTransitioning;
            aura.Reset();
            check(
                "静音稳态 0% CPU 收敛：激活但无频谱输入时平滑到位后 IsTransitioning 归 false",
                silentSettled,
                $"presence={aura.Presence:F3}, silk={aura.SilkPresence:F3}, trans={aura.IsTransitioning}");

            // 4. 几何边界与中部文字净空守卫（满峰频谱 [1..1] 下仍严守内壁零裁切且与居中文字留足净空）
            float[] maxBeat = [1f, 1f, 1f, 1f, 1f, 1f];

            aura.SetBubbleWidth(68.0);
            aura.SnapForTest(true, maxBeat, presence: 1.0, phaseTime: 0.85, mode: AgyOrbMusicAuraMode.FullOrb);
            var fullWarnGeo = aura.MeasureSilkGeometryForTest();
            var fullWarnOk = fullWarnGeo.MinX >= 3.3 && fullWarnGeo.MaxX <= 28.7
                && fullWarnGeo.MinY >= 3.3 && fullWarnGeo.MaxY <= 28.7;

            aura.SetBubbleWidth(32.0);
            aura.SnapForTest(true, maxBeat, presence: 1.0, phaseTime: 1.15, mode: AgyOrbMusicAuraMode.OrbHalo, haloRadius: AgyOrbMusicAura.DefaultHaloRadius);
            var haloGeo = aura.MeasureSilkGeometryForTest();
            var haloOk = haloGeo.MinX >= 1.05 && haloGeo.MaxX <= 30.95
                && haloGeo.MinY >= 1.05 && haloGeo.MaxY <= 30.95;

            var capWidths = new[] { 48.0, 84.0, 140.0, 250.0 };
            var allCapsOk = true;
            var capDetail = string.Empty;
            foreach (var cw in capWidths)
            {
                aura.SetBubbleWidth(cw);
                aura.SnapForTest(true, maxBeat, presence: 1.0, phaseTime: 1.45, mode: AgyOrbMusicAuraMode.CapsulePerimeter);
                var g = aura.MeasureSilkGeometryForTest();
                var okW = g.MinX >= 1.05 && g.MaxX <= cw - 1.05
                    && g.MinY >= 1.05 && g.MaxY <= 30.95
                    && g.MinCenterTextBandDist >= 3.8;
                if (!okW)
                {
                    allCapsOk = false;
                    capDetail = $"w={cw}: x=[{g.MinX:F2},{g.MaxX:F2}], y=[{g.MinY:F2},{g.MaxY:F2}], clearance={g.MinCenterTextBandDist:F2}";
                    break;
                }
            }

            check(
                "全尺寸几何边界与文字净空：预警球左聚焦不遮右侧%、OrbHalo 与 48–250px 跑道胶囊严守内壁零溢界且中部文字净空 ≥3.8px",
                fullWarnOk && haloOk && allCapsOk,
                $"fullWarnOk={fullWarnOk}, haloOk={haloOk}, allCapsOk={allCapsOk} {capDetail}");

            // 5. 减弱动态效果守卫
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
                aura.SetBubbleWidth(32.0);
                aura.SetMode(AgyOrbMusicAuraMode.FullOrb);
                aura.SetActive(true);
                aura.Step(beat, 1.0 / 60.0);
                MotionPreferences.ReducedMotionOverrideForTest = true;
                aura.Step(beat, 1.0 / 60.0);
                var clearedOnReduced = !aura.IsVisualActive && aura.Presence == 0.0 && aura.SilkPresence == 0.0;
                aura.SetActive(true);
                var staysOff = !aura.IsVisualActive && aura.Presence == 0.0;
                check(
                    "减弱动态效果守卫：开启 IsReducedMotion 后立即归零且拒绝重新激活",
                    clearedOnReduced && staysOff,
                    $"cleared={clearedOnReduced}, staysOff={staysOff}, presence={aura.Presence:F3}");
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            }

            // 6. 气泡宽度钳位（支持 32 圆球至 250 宽胶囊）与异常值安全
            aura.SetBubbleWidth(double.NaN);
            var nanW = aura.BubbleWidth;
            aura.SetBubbleWidth(186.5);
            var bannerW = aura.BubbleWidth;
            aura.SetBubbleWidth(400.0);
            var maxW = aura.BubbleWidth;
            check(
                "气泡宽度安全钳位：NaN 回落 32、宽胶囊精确跟随 186.5、超大值钳位至 260 上限",
                Math.Abs(nanW - 32.0) < 0.01 && Math.Abs(bannerW - 186.5) < 0.01 && Math.Abs(maxW - AgyOrbMusicAura.CanvasWidth) < 0.01,
                $"nanW={nanW}, bannerW={bannerW}, maxW={maxW}");

            return true;
        });

        if (!ok)
            check("AgyOrbMusicAura STA 单元环境", false, "STA 线程执行异常");
    }

    private static void RunIslandIntegrationAndShotTests(Action<string, bool, string> check, string? shotDir)
    {
        var ok = RunSta(() =>
        {
            var win = new IslandWindow();
            using var scheduler = new ActivityScheduler();
            var fakeMedia = new FakeMediaProvider();
            scheduler.Register(fakeMedia);
            using var audio = new AudioPulse();
            var demandChangedCount = 0;

            try
            {
                typeof(AudioPulse).GetProperty(nameof(AudioPulse.IsAvailable))!.SetValue(audio, true);
                win.BindAudio(audio);
                win.BindScheduler(scheduler);
                win.AudioDemandChanged += () => demandChangedCount++;
                win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                win.SetDotMode(false);
                win.Show();
                FlushUi(DispatcherPriority.Loaded);

                var agyAct = MakeAgyActivity();
                var regularMusic = MakeMediaActivity("Cathedral of Light", "Miruku Ensemble", Color.FromRgb(0xF5, 0xA6, 0x7A), lyric: "Into the golden nave we rise", lyricSub: "循着鎏金穹顶步入圣殿");
                var kafMusic = MakeMediaActivity("不可解", "花譜 (KAF)", Color.FromRgb(0xB0, 0xB0, 0xB0), lyric: "僕らの叫びが響く夜に", lyricSub: "我们的呐喊回响在夜空");
                var mikuMusic = MakeMediaActivity("Tell Your World", "初音ミク", Color.FromRgb(0xB0, 0xB0, 0xB0), lyric: "形のない気持ち 忘れないように", lyricSub: "为了不忘却这份无形的心意");
                var instCoverAccent = Color.FromRgb(0x5A, 0xA8, 0xF5);
                var instMusic = MakeMediaActivity("Moonlight Sonata", "Beethoven", instCoverAccent, isInstrumental: true);
                float[] richBeat = [0.88f, 0.72f, 0.68f, 0.56f, 0.54f, 0.44f];

                // 场景 1：非音乐栏（AGY 额度）+ 5 个 Agent 运行 + 后台播歌 → FullOrb 融合层激活且保活 WASAPI 采集
                scheduler.Pin(AgyQuotaProvider.ProviderKey, agyAct);
                fakeMedia.Publish(regularMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                SnapIsland(win);

                check(
                    "非音乐栏运行球融合：非音乐栏 + Agent(5) + 播歌 → FullOrb（琉璃+内环丝弦）激活并保活后台频谱采集",
                    win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.FullOrb
                    && win.NeedsBackgroundSpectrum
                    && !win.IsMediaPulseOrbDisplayed
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.AgyOrbMusicAuraView.Presence > 0.9
                    && win.AgyOrbMusicAuraView.SilkPresence > 0.9
                    && demandChangedCount > 0,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, needBg={win.NeedsBackgroundSpectrum}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, presence={win.AgyOrbMusicAuraView.Presence:F2}, silk={win.AgyOrbMusicAuraView.SilkPresence:F2}");

                // 场景 2：切回歌词/音乐主栏 + 右侧仍有 Agent 运行球 → 光球与丝弦始终保持激活
                win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
                SnapIsland(win);
                check(
                    "歌词页始终生效（有右侧运行球）：主岛体在歌词/音乐页且右侧悬浮 Agent(5) → FullOrb 保持常亮",
                    win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.FullOrb
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.NeedsMainSpectrum
                    && win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, needMain={win.NeedsMainSpectrum}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 3：歌词/音乐主栏 + 右侧没有任何悬浮元素 → 绝不凭空生球，融合层关闭
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                check(
                    "歌词页无右侧悬浮时零冗余：Agent 结束且右侧无其他悬浮气泡 → 关闭融合层且不凭空弹出独立右球",
                    !win.IsAgyOrbMusicAuraActive
                    && !win.IsMediaPulseOrbDisplayed
                    && win.AgyOrbMusicAuraView.Opacity < 0.01
                    && !win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mediaOrb={win.IsMediaPulseOrbDisplayed}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 4：32×32 圆形悬浮球全面适配（AirPods/蓝牙摘戴 SplitGlyph + 单点隐私圆球）→ OrbHalo 外圈琉璃+丝弦
                var airPodsEarToast = new IslandActivity
                {
                    ProviderId = "airpods-ear",
                    Id = "airpods-ear:resumed",
                    Title = "已自动继续播放",
                    Glyph = "\uE7F6",
                    AccentColor = Color.FromRgb(0x34, 0xC7, 0x59),
                    Priority = ActivityPriority.High,
                    AutoDismissAfter = TimeSpan.FromSeconds(2),
                    WantsMainSlot = false,
                };
                win.SetActivitySetForTest(new ActivitySet(regularMusic, airPodsEarToast));
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                SnapIsland(win);
                var earHaloOk = win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.OrbHalo
                    && Math.Abs(win.AgyOrbMusicAuraView.HaloRadius - AgyOrbMusicAura.DefaultHaloRadius) < 0.02
                    && win.AgyOrbMusicAuraView.SilkPresence > 0.9
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.SplitGlyph.Opacity > 0.9;

                win.SetActivitySetForTest(new ActivitySet(regularMusic, null));
                win.SetPrivacyDemoOverride(new PrivacyStatus(false, true, false));
                SnapIsland(win);
                var privacy1DotOk = win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.OrbHalo
                    && Math.Abs(win.AgyOrbMusicAuraView.HaloRadius - AgyOrbMusicAura.PrivacyHaloRadius) < 0.02
                    && win.AgyOrbMusicAuraView.SilkPresence > 0.9
                    && win.AgyOrbMusicAuraView.Opacity > 0.9;

                check(
                    "32px 圆形悬浮球全面适配（OrbHalo）：AirPods/蓝牙摘戴球与单点隐私球均点亮琉璃+外圈共振丝弦",
                    earHaloOk && privacy1DotOk,
                    $"earHaloOk={earHaloOk}, privacy1DotOk={privacy1DotOk}");

                // 场景 5：右侧宽胶囊全面适配（2 点隐私、Wi-Fi W2、U 盘 E: in、整点报时 8:00 PM）→ CapsulePerimeter 跑道周缘丝弦
                win.SetPrivacyDemoOverride(new PrivacyStatus(true, true, false));
                SnapIsland(win);
                var privacy2DotCapOk = win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.CapsulePerimeter
                    && win.AgyOrbMusicAuraView.BubbleWidth > 45.0
                    && win.AgyOrbMusicAuraView.Opacity > 0.9;
                win.SetPrivacyDemoOverride(default);
                SnapIsland(win);

                // Wi-Fi W2 液态波纹胶囊：扫光期柔和承托（0.46）→ 完播后自动提升至 0.72 展现完整周缘丝弦
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, spectrum: null); // 解除快照锁以验证动态亮度过渡
                var wifiOn = NetworkStatusProvider.BuildTransitionActivity(
                    NetworkConnectivityState.Offline, NetworkConnectivityState.Online, "Home-5G")!;
                win.SetActivitySetForTest(new ActivitySet(regularMusic, wifiOn));
                for (var i = 0; i < 16; i++) win.StepRenderFrameForTest(0.016);
                var wifiMidAuraOk = win.IsWifiLiquidPillVisibleForTest
                    && win.IsWifiLiquidAnimating
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.CapsulePerimeter
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.AgyOrbMusicAuraView.IntensityScale < 0.55;
                SnapIsland(win);
                var wifiSettledAuraOk = win.IsWifiLiquidPillVisibleForTest
                    && !win.IsWifiLiquidAnimating
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.CapsulePerimeter
                    && win.AgyOrbMusicAuraView.IntensityScale > 0.68
                    && win.AgyOrbMusicAuraView.BubbleWidth >= WifiLiquidSignalView.MinBubbleWidth - 0.5;

                // U 盘接入 E: in 宽胶囊
                var usbIn = UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: true, detail: null);
                win.SetActivitySetForTest(new ActivitySet(regularMusic, usbIn));
                SnapIsland(win);
                var usbCapOk = win.IsTransientSplitPillVisibleForTest
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.CapsulePerimeter
                    && win.AgyOrbMusicAuraView.BubbleWidth > 60.0
                    && win.AgyOrbMusicAuraView.Opacity > 0.9;
                win.SetActivitySetForTest(new ActivitySet(regularMusic, null));
                SnapIsland(win);

                // 整点报时 8:00 PM 通知胶囊
                win.TriggerClockTopOfHourForTest(new DateTime(2026, 12, 29, 20, 0, 0));
                SnapIsland(win);
                var chimeCapOk = win.IsMilestoneBannerActive
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.CapsulePerimeter
                    && win.AgyOrbMusicAuraView.BubbleWidth > 60.0
                    && win.AgyOrbMusicAuraView.Opacity > 0.9;
                win.ExpireMilestoneBannerForTest();
                SnapIsland(win);

                check(
                    "宽胶囊悬浮窗全面适配（CapsulePerimeter）：2 点隐私、Wi-Fi W2（0.46→0.72 礼让过渡）、U 盘 E: in 与整点报时均启用跑道周缘丝弦",
                    privacy2DotCapOk && wifiMidAuraOk && wifiSettledAuraOk && usbCapOk && chimeCapOk,
                    $"priv2={privacy2DotCapOk}, wifiMid={wifiMidAuraOk}, wifiSettled={wifiSettledAuraOk}, usb={usbCapOk}, chime={chimeCapOk}");

                // 场景 6：展开态（Expanded · AirPods 耳机电量卡展开）与灵动点态（Dot）右侧悬浮球同样适配音频！
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                win.HandleAirPodsStatusUpdate(
                    new AirPodsStatus(
                        DeviceName: "AirPods Pro",
                        LeftPct: 95,
                        RightPct: 92,
                        CasePct: 80,
                        LeftCharging: false,
                        RightCharging: false,
                        CaseCharging: false,
                        IsLidOpen: true,
                        IsConnected: true,
                        ModelName: "AirPods Pro 2",
                        IsOsBluetoothConnected: true),
                    isInitialConnection: true);
                win.SetPrivacyDemoOverride(new PrivacyStatus(false, true, false));
                SnapIsland(win);
                var expandedAirPodsOrbOk = win.IsAirPodsCardActive
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.OrbHalo
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.NeedsBackgroundSpectrum;

                win.SetPrivacyDemoOverride(default);
                SnapIsland(win);
                var expandedClearedOk = win.IsAirPodsCardActive
                    && !win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Opacity < 0.01
                    && !win.NeedsBackgroundSpectrum;
                win.HandleAirPodsDisconnected();
                SnapIsland(win);

                // Dot 灵动点态 + 静音瞬时小圆（IsPrivacyTransient）→ 同样启用 OrbHalo 音乐融合
                win.SetDotMode(true);
                var muteToast = new IslandActivity
                {
                    ProviderId = "volume",
                    Id = "volume:muted",
                    Title = "已静音",
                    Glyph = "\uE74F",
                    Priority = ActivityPriority.High,
                    AutoDismissAfter = TimeSpan.FromSeconds(2),
                    WantsMainSlot = false,
                };
                win.SetActivitySetForTest(new ActivitySet(regularMusic, muteToast));
                SnapIsland(win);
                var dotModeOrbOk = win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.OrbHalo
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.NeedsBackgroundSpectrum;
                win.SetActivitySetForTest(new ActivitySet(regularMusic, null));
                win.SetDotMode(false);
                SnapIsland(win);

                check(
                    "展开态（AirPods 卡片）与灵动点态（Dot）右球适配：右侧有悬浮球时激活 OrbHalo 并保活音频，撤下即归零",
                    expandedAirPodsOrbOk && expandedClearedOk && dotModeOrbOk,
                    $"expandedAirPods={expandedAirPodsOrbOk}, expandedCleared={expandedClearedOk}, dotMode={dotModeOrbOk}");

                // 场景 7：切回非音乐栏并暂停后台音乐 → 融合层退场并释放后台音频采集需求
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(false);
                SnapIsland(win);
                check(
                    "音乐暂停释放：后台暂停后关闭融合层并释放 NeedsBackgroundSpectrum",
                    !win.IsAgyOrbMusicAuraActive && !win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 8：设置开关「后台听歌律动小球」关闭时同步尊重关闭，重开即时恢复
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                win.SetBackgroundMusicOrbEnabled(false);
                SnapIsland(win);
                var disabledOk = !win.IsAgyOrbMusicAuraActive && !win.NeedsBackgroundSpectrum;
                win.SetBackgroundMusicOrbEnabled(true);
                SnapIsland(win);
                var reEnabledOk = win.IsAgyOrbMusicAuraActive && win.NeedsBackgroundSpectrum;
                check(
                    "用户开关尊重：关闭后台听歌律动小球时同步停用融合层，重开即时恢复",
                    disabledOk && reEnabledOk,
                    $"disabledOk={disabledOk}, reEnabledOk={reEnabledOk}");

                // 场景 9：非音乐栏 Agent 结束且仍在播歌 → 切回独立 6 条音频频谱小球，不再叠加额外琉璃/丝弦并平滑退场归零
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, spectrum: null); // 解除快照锁以验证真实淡出归零
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                check(
                    "音频条免叠加：Agent 停止切回独立 6 条音频频谱球时平滑退去额外光球/丝弦，仅保留纯净频谱条与后台音频采集",
                    win.IsMediaPulseOrbDisplayed
                    && !win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Presence == 0.0
                    && !win.AgyOrbMusicAuraView.IsVisualActive
                    && win.AgyOrbMusicAuraView.Opacity < 0.01
                    && win.NeedsBackgroundSpectrum,
                    $"mediaOrb={win.IsMediaPulseOrbDisplayed}, auraActive={win.IsAgyOrbMusicAuraActive}, presence={win.AgyOrbMusicAuraView.Presence:F3}, auraOp={win.AgyOrbMusicAuraView.Opacity:F3}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 10：艺人主题（花譜樱粉紫 / 初音冰蓝青瓷）与纯音乐跟随歌曲封面原色（绝不强制变黄）
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);

                fakeMedia.Publish(kafMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35);
                var kafColors = win.AgyOrbMusicAuraView.ActiveColors;

                fakeMedia.Publish(mikuMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35);
                var mikuColors = win.AgyOrbMusicAuraView.ActiveColors;

                fakeMedia.Publish(instMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35);
                var instColors = win.AgyOrbMusicAuraView.ActiveColors;
                var expectedInstSecondary = AgyOrbMusicAura.DeriveCompanionColor(instCoverAccent, lightSurface: false);

                // 同时验证独立 6 条频谱小球在纯音乐下也跟随歌曲封面原色，不强制变黄
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                var instMediaOrbAccent = win.MediaSplitSpectrumBars.AccentColorForTest;

                check(
                    "艺人双色与纯音乐原色跟随：花譜樱粉+绯紫、初音冰蓝+青瓷、纯音乐（含琉璃融合层与 6 条频谱球）直跟歌曲封面色不强制变黄",
                    kafColors.Primary == Color.FromRgb(0xFF, 0xB8, 0xD9)
                    && kafColors.Secondary == Color.FromRgb(0xD8, 0x92, 0xFF)
                    && mikuColors.Primary == Color.FromRgb(0x7A, 0xDA, 0xFF)
                    && mikuColors.Secondary == Color.FromRgb(0x5E, 0xEA, 0xD4)
                    && instColors.Primary == instCoverAccent
                    && instColors.Secondary == expectedInstSecondary
                    && instMediaOrbAccent == instCoverAccent,
                    $"kaf={kafColors}, miku={mikuColors}, inst={instColors}, mediaOrb={instMediaOrbAccent}, expectedInst=({instCoverAccent},{expectedInstSecondary})");

                // 场景 11：上下文 85% 预警展宽胶囊自适应
                fakeMedia.Publish(regularMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetAgyRunningTasksOverrideForTest(MakeWarningTasks(5, 0.85));
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                SnapIsland(win);
                var alertWidenedOk = win.IsAgyContextSplitAlertActive
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.FullOrb
                    && win.AgyOrbMusicAuraView.BubbleWidth > 50.0;
                check(
                    "85% 预警胶囊自适应：气泡横向展宽时融合层裁切同步拓宽且保持 FullOrb 聚焦左侧",
                    alertWidenedOk,
                    $"alertActive={win.IsAgyContextSplitAlertActive}, auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, bubbleW={win.AgyOrbMusicAuraView.BubbleWidth:F1}");

                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    var shotsOk = ExportVisualVerificationShots(win, fakeMedia, agyAct, regularMusic, kafMusic, mikuMusic, richBeat, shotDir);
                    check("2× 真窗口离屏截图导出（覆盖全形态圆球/宽胶囊/Wi-Fi/蓝牙摘戴/U盘/整点/隐私/展开AirPods/亮岛）", shotsOk, $"dir={shotDir}");
                }

                return true;
            }
            finally
            {
                win.Close();
            }
        });

        if (!ok)
            check("IslandWindow STA 集成环境", false, "STA 线程执行异常");
    }

    private static bool ExportVisualVerificationShots(
        IslandWindow win,
        FakeMediaProvider fakeMedia,
        IslandActivity agyAct,
        IslandActivity regularMusic,
        IslandActivity kafMusic,
        IslandActivity mikuMusic,
        float[] richBeat,
        string shotDir)
    {
        var rootGrid = (FrameworkElement)win.Content;
        var tiles = new List<(string Label, BitmapSource Bitmap, double BubbleCenterXInTile, double BubbleWidth)>();

        void Capture(string fileName, string label, bool lightBackdrop, int cropHeightDip = 66)
        {
            SnapIsland(win);
            var (bmp, bubbleCxDip, bubbleWDip) = RenderIslandTile(rootGrid, win, lightBackdrop, cropHeightDip);
            SavePng(bmp, Path.Combine(shotDir, fileName));
            tiles.Add((label, bmp, bubbleCxDip, bubbleWDip));
        }

        // 1. 暗岛 · 歌词页 + 5 Agent 运行球（FullOrb 内环 r=8.6）
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetAgyRunningTasksOverrideForTest(null);
        win.SetPrivacyDemoOverride(default);
        win.HandleAirPodsDisconnected();
        win.SetDotMode(false);
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("01-fullorb-5agents-coral.png", "1. FullOrb · 歌词页 + 5 Agent 运行球（暖珊瑚内环 r=8.6 琉璃+丝弦）", lightBackdrop: true);

        // 2. 暗岛 · 歌词页 + AirPods/蓝牙摘戴 32px 圆球（OrbHalo 外环 r=12.4，花譜樱粉）
        fakeMedia.Publish(kafMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetAgyRunningForTest(false);
        var earToast = new IslandActivity
        {
            ProviderId = "airpods-ear",
            Id = "airpods-ear:resumed",
            Title = "已自动继续播放",
            Glyph = "\uE7F6",
            AccentColor = Color.FromRgb(0x34, 0xC7, 0x59),
            Priority = ActivityPriority.High,
            AutoDismissAfter = TimeSpan.FromSeconds(2),
            WantsMainSlot = false,
        };
        win.SetActivitySetForTest(new ActivitySet(kafMusic, earToast));
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.85, mode: AgyOrbMusicAuraMode.OrbHalo, intensityScale: 0.90, haloRadius: AgyOrbMusicAura.DefaultHaloRadius);
        Capture("02-orbhalo-bluetooth-ear-kaf.png", "2. OrbHalo · 歌词页 + AirPods/蓝牙摘戴圆球（花譜樱粉外圈丝弦 r=12.4）", lightBackdrop: true);

        // 3. 暗岛 · 歌词页 + Wi-Fi W2 液态胶囊（CapsulePerimeter 周缘丝弦，初音青瓷）
        fakeMedia.Publish(mikuMusic);
        FlushUi(DispatcherPriority.Background);
        var wifiOn = NetworkStatusProvider.BuildTransitionActivity(
            NetworkConnectivityState.Offline, NetworkConnectivityState.Online, "Home-5G")!;
        win.SetActivitySetForTest(new ActivitySet(mikuMusic, wifiOn));
        SnapIsland(win);
        win.SnapWifiLiquidForTest(WifiLiquidMode.Connected, WifiLiquidSignalView.AnimationDurationSeconds);
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 2.15, mode: AgyOrbMusicAuraMode.CapsulePerimeter, intensityScale: 0.72);
        Capture("03-capsule-wifi-miku.png", "3. CapsulePerimeter · 歌词页 + Wi-Fi 液态胶囊（初音冰蓝青瓷周缘丝弦）", lightBackdrop: true);

        // 4. 暗岛 · 歌词页 + U 盘 E: in 胶囊（CapsulePerimeter 周缘丝弦，暖珊瑚）
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        var usbIn = UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: true, detail: null);
        win.SetActivitySetForTest(new ActivitySet(regularMusic, usbIn));
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.55, mode: AgyOrbMusicAuraMode.CapsulePerimeter, intensityScale: 0.82);
        Capture("04-capsule-usb-in.png", "4. CapsulePerimeter · 歌词页 + U 盘 E: in 胶囊（暖珊瑚跑道周缘丝弦）", lightBackdrop: true);

        // 5. 暗岛 · 歌词页 + 整点报时 8:00 PM 通知胶囊（CapsulePerimeter，花譜樱粉）
        fakeMedia.Publish(kafMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivitySetForTest(new ActivitySet(kafMusic, null));
        win.TriggerClockTopOfHourForTest(new DateTime(2026, 12, 29, 20, 0, 0));
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.95, mode: AgyOrbMusicAuraMode.CapsulePerimeter, intensityScale: 0.80);
        Capture("05-capsule-chime-kaf.png", "5. CapsulePerimeter · 歌词页 + 整点报时 8:00 PM（花譜樱粉周缘丝弦，文字净空）", lightBackdrop: true);
        win.ExpireMilestoneBannerForTest();

        // 6. 暗岛 · 歌词页 + 2 点隐私胶囊 48×32（CapsulePerimeter，初音青瓷）
        fakeMedia.Publish(mikuMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivitySetForTest(new ActivitySet(mikuMusic, null));
        win.SetPrivacyDemoOverride(new PrivacyStatus(true, true, false));
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 2.35, mode: AgyOrbMusicAuraMode.CapsulePerimeter, intensityScale: 0.62);
        Capture("06-capsule-privacy-2dot.png", "6. CapsulePerimeter · 歌词页 + 双点隐私胶囊 48px（绿/橙点清晰不遮挡）", lightBackdrop: true);
        win.SetPrivacyDemoOverride(default);

        // 7. 暗岛 · AGY 栏 + 独立 6 条音频频谱球（本身已是音频条，不叠加额外光球/丝弦，保持纯净 6 条频谱）
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(agyAct, agyRunningOverride: false);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(false, null, presence: 0.0);
        Capture("07-clean-media6bar.png", "7. 纯净音频条 · AGY 栏 + 独立 6 条频谱球（已有音频条，不叠加额外光球/丝弦）", lightBackdrop: true);

        // 8. 暗岛 · 歌词页 + 85% 上下文预警胶囊（FullOrb 左聚焦退让）
        win.SetAgyRunningTasksOverrideForTest(MakeWarningTasks(5, 0.85));
        win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.70, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("08-fullorb-warning85.png", "8. FullOrb · 歌词页 + 85% 预警胶囊（丝弦左聚焦不遮挡 85%）", lightBackdrop: true);
        win.SetAgyRunningTasksOverrideForTest(null);

        // 9. 暗岛 · 展开态 AirPods 耳机卡片 + 右侧隐私圆球（Expanded + OrbHalo，花譜樱粉）
        fakeMedia.Publish(kafMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(kafMusic, agyRunningOverride: false);
        win.HandleAirPodsStatusUpdate(
            new AirPodsStatus(
                DeviceName: "AirPods Pro",
                LeftPct: 95,
                RightPct: 92,
                CasePct: 80,
                LeftCharging: false,
                RightCharging: false,
                CaseCharging: false,
                IsLidOpen: true,
                IsConnected: true,
                ModelName: "AirPods Pro 2",
                IsOsBluetoothConnected: true),
            isInitialConnection: true);
        win.SetPrivacyDemoOverride(new PrivacyStatus(false, true, false));
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.90, mode: AgyOrbMusicAuraMode.OrbHalo, intensityScale: 0.66, haloRadius: AgyOrbMusicAura.PrivacyHaloRadius);
        Capture("09-expanded-airpods-rightorb.png", "9. Expanded · AirPods 连接卡片展开 + 右侧悬浮球（OrbHalo 同步音乐律动）", lightBackdrop: true, cropHeightDip: 152);
        win.SetPrivacyDemoOverride(default);
        win.HandleAirPodsDisconnected();

        // 10. 亮岛 · 歌词页 + U 盘 E: in 宽胶囊（CapsulePerimeter 白瓷高对比深色琉璃+周缘丝弦）
        win.SetLightSurfaceForTest(true, immediate: true);
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivitySetForTest(new ActivitySet(regularMusic, usbIn));
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.55, mode: AgyOrbMusicAuraMode.CapsulePerimeter, intensityScale: 0.82);
        Capture("10-light-capsule-usb-in.png", "10. 亮岛 CapsulePerimeter · 白瓷歌词页 + U 盘 E: in 胶囊（高对比深琉璃+周缘丝弦）", lightBackdrop: false);

        var sheet = BuildContactSheet(tiles);
        var sheetPath = Path.Combine(shotDir, "contact-sheet-full-2x.png");
        SavePng(sheet, sheetPath);
        return File.Exists(sheetPath);
    }

    private static (BitmapSource Bitmap, double BubbleCenterXInTile, double BubbleWidth) RenderIslandTile(
        FrameworkElement rootGrid,
        IslandWindow win,
        bool lightBackdrop,
        int cropHeightDip = 66)
    {
        const double scale = 2.0;
        const double winW = 880.0;
        var winH = Math.Max(168.0, Math.Ceiling(win.Height));
        rootGrid.Measure(new Size(winW, winH));
        rootGrid.Arrange(new Rect(0, 0, winW, winH));
        rootGrid.UpdateLayout();
        FlushUi(DispatcherPriority.Render);

        var full = new RenderTargetBitmap(
            (int)Math.Ceiling(winW * scale),
            (int)Math.Ceiling(winH * scale),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        full.Render(rootGrid);
        full.Freeze();

        const double cropXDip = 440.0 - 250.0;
        const int cropX = (int)(cropXDip * scale);
        const int cropY = 0;
        const int cropW = (int)(590 * scale);
        var cropH = Math.Min(full.PixelHeight, (int)(cropHeightDip * scale));
        var cropped = new CroppedBitmap(full, new Int32Rect(cropX, cropY, cropW, cropH));
        cropped.Freeze();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bgBrush = new LinearGradientBrush(
                lightBackdrop ? Color.FromRgb(0xF1, 0xEA, 0xE0) : Color.FromRgb(0x23, 0x28, 0x32),
                lightBackdrop ? Color.FromRgb(0xE3, 0xD8, 0xC8) : Color.FromRgb(0x1B, 0x1F, 0x28),
                new Point(0, 0),
                new Point(1, 1));
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, cropW / scale, cropH / scale));
            dc.DrawImage(cropped, new Rect(0, 0, cropW / scale, cropH / scale));
        }

        var composed = new RenderTargetBitmap(cropW, cropH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        composed.Render(dv);
        composed.Freeze();

        double bubbleCenterXInTile;
        double bubbleWidth;
        if (win.AgyOrbMusicAuraView.Opacity < 0.01 && win.MediaSplitSpectrumBars.Opacity > 0.5)
        {
            var specBounds = win.MediaSplitSpectrumBars.TransformToAncestor(rootGrid)
                .TransformBounds(new Rect(0, 0, win.MediaSplitSpectrumBars.Width, win.MediaSplitSpectrumBars.Height));
            bubbleCenterXInTile = (specBounds.Left + (specBounds.Width * 0.5)) - cropXDip;
            bubbleWidth = 32.0;
        }
        else
        {
            var auraBounds = win.AgyOrbMusicAuraView.TransformToAncestor(rootGrid)
                .TransformBounds(new Rect(0, 0, win.AgyOrbMusicAuraView.BubbleWidth, AgyOrbMusicAura.CanvasHeight));
            bubbleCenterXInTile = (auraBounds.Left + (auraBounds.Width * 0.5)) - cropXDip;
            bubbleWidth = win.AgyOrbMusicAuraView.BubbleWidth;
        }
        return (composed, bubbleCenterXInTile, bubbleWidth);
    }

    private static BitmapSource BuildContactSheet(
        IReadOnlyList<(string Label, BitmapSource Bitmap, double BubbleCenterXInTile, double BubbleWidth)> tiles)
    {
        const double scale = 2.0;
        const double pad = 16.0;
        const double labelH = 20.0;
        const double tileW = 590.0;
        const double zoomBoxW = 196.0;
        const double gapY = 12.0;

        var totalH = pad * 2.0;
        for (var i = 0; i < tiles.Count; i++)
            totalH += labelH + (tiles[i].Bitmap.PixelHeight / scale) + gapY;

        var sheetW = pad + tileW + 12.0 + zoomBoxW + pad;
        var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var labelBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F));
        labelBrush.Freeze();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEC)), null, new Rect(0, 0, sheetW, totalH));
            var y = pad;
            for (var i = 0; i < tiles.Count; i++)
            {
                var (label, bmp, bubbleCxDip, bubbleWDip) = tiles[i];
                var tileH = bmp.PixelHeight / scale;
                var ft = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.5, labelBrush, scale);
                dc.DrawText(ft, new Point(pad, y));

                var imgY = y + labelH;
                dc.DrawImage(bmp, new Rect(pad, imgY, tileW, tileH));

                var zoomDrawH = Math.Min(tileH, 66.0);
                var cropSpanDip = Math.Clamp(bubbleWDip + 34.0, 96.0, 148.0);
                var srcW = Math.Min((int)(cropSpanDip * scale), bmp.PixelWidth);
                var srcH = Math.Min((int)(Math.Round(cropSpanDip * (zoomDrawH / zoomBoxW)) * scale), bmp.PixelHeight);
                var srcX = (int)Math.Round((bubbleCxDip * scale) - (srcW * 0.5));
                srcX = Math.Clamp(srcX, 0, Math.Max(0, bmp.PixelWidth - srcW));
                var orbCrop = new CroppedBitmap(bmp, new Int32Rect(srcX, (int)(2 * scale), srcW, srcH));
                orbCrop.Freeze();
                dc.DrawImage(orbCrop, new Rect(pad + tileW + 12.0, imgY, zoomBoxW, zoomDrawH));

                y += labelH + tileH + gapY;
            }
        }

        var rtb = new RenderTargetBitmap(
            (int)Math.Ceiling(sheetW * scale),
            (int)Math.Ceiling(totalH * scale),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static IslandActivity MakeAgyActivity() => new()
    {
        ProviderId = AgyQuotaProvider.ProviderKey,
        Id = "agy-quota-pill",
        Title = "GNeon · XHigh + GNeon · High",
        Subtitle = "G 5h 79% · 4h 41m (23:11)",
        Glyph = "\uE9D9",
        AccentColor = Color.FromRgb(0x30, 0xD1, 0x58),
        Priority = ActivityPriority.Normal,
    };

    private static IslandActivity MakeMediaActivity(
        string title,
        string artist,
        Color accent,
        bool isInstrumental = false,
        string? lyric = null,
        string? lyricSub = null) => new()
    {
        ProviderId = "media",
        Id = $"track-{title}",
        Title = title,
        Subtitle = artist,
        Lyric = lyric,
        LyricSub = lyricSub,
        Glyph = "\uE8D6",
        AccentColor = accent,
        Priority = ActivityPriority.Normal,
        IsPlaying = true,
        HasTransportControls = true,
        IsInstrumental = isInstrumental,
    };

    private static IReadOnlyList<AgyRunningTaskInfo> MakeWarningTasks(int count, double usageFraction)
    {
        var max = 512_000L;
        var used = (long)Math.Round(max * usageFraction);
        var ctx = new AgyContextWindowSnapshot(
            UsedTokens: used,
            MaxContextTokens: max,
            Categories: [new AgyContextCategorySlice(AgyContextCategoryKind.ChatMessages, false, used)],
            SampledAtMs: 1000)
        {
            IsProviderReported = true,
        };
        var list = new List<AgyRunningTaskInfo>(count);
        for (var i = 0; i < count; i++)
        {
            list.Add(new AgyRunningTaskInfo(
                TaskKey: $"task-{i + 1}",
                Phase: "Thinking",
                Elapsed: TimeSpan.FromSeconds(42 + (i * 7)),
                ModelName: "Gemini 4 Neon (XHigh)",
                Context: i == 0 ? ctx : null));
        }
        return list;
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
