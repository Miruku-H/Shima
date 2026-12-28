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

namespace WeatherProbe;

/// <summary>
/// 回归测试与 2× 真窗口视觉验收：右侧悬浮气泡内的始终音乐融合层（方案 2 琉璃光球 + 方案 4 环轨共振丝弦）。
/// 覆盖歌词/音乐页常驻（仅右侧有悬浮元素时生效、绝不凭空生球）、Agent 运行球（FullOrb）与
/// 其他右侧悬浮气泡（GlassCavity：6 条频谱球 / 隐私点 / 宽横幅）无缝切态、AudioPulse 按需保活、
/// 暂停/关闭开关/减少动画 0% 空闲开销、艺人双色与 85% 预警胶囊自适应。
/// </summary>
internal static class AgyOrbMusicAuraTests
{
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
        Console.WriteLine("=== 右侧悬浮气泡音乐融合层（始终启用 · 琉璃光球 + 环轨共振丝弦）自检 ===");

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

            // 2. FullOrb -> GlassCavity 平滑收丝弦保琉璃，暂停后完整归零
            aura.SetPalette(Color.FromRgb(0xFF, 0xB8, 0xD9), Color.FromRgb(0xD8, 0x92, 0xFF));
            aura.SetMode(AgyOrbMusicAuraMode.FullOrb);
            aura.SetActive(true);
            float[] beat = [0.92f, 0.78f, 0.66f, 0.58f, 0.50f, 0.42f];
            for (var i = 0; i < 45; i++)
                aura.Step(beat, 1.0 / 60.0);

            var activePresence = aura.Presence;
            var activeSilk = aura.SilkPresence;
            var activeEnergy = aura.Energy;

            // 切换为 GlassCavity（如接力到 6 条频谱球或横幅）：琉璃保持 1.0 不断层，丝弦平滑收束归零
            aura.SetMode(AgyOrbMusicAuraMode.GlassCavity);
            for (var i = 0; i < 90; i++)
                aura.Step(beat, 1.0 / 60.0);
            var glassPresence = aura.Presence;
            var glassSilk = aura.SilkPresence;

            // 音乐暂停：彻底归零并释放动态渲染
            aura.SetActive(false);
            for (var i = 0; i < 120; i++)
                aura.Step(default, 1.0 / 60.0);

            var settledPresence = aura.Presence;
            var settledSilk = aura.SilkPresence;
            var settledEnergy = aura.Energy;
            var settledActive = aura.IsVisualActive;

            check(
                "双模式无缝衔接与暂停归零：FullOrb 琉璃+丝弦全亮，切 GlassCavity 仅丝弦归零而琉璃不断层，暂停后全部归零停渲",
                activePresence > 0.90 && activeSilk > 0.90 && activeEnergy > 0.55
                && glassPresence > 0.95 && glassSilk == 0.0
                && !settledActive && settledPresence == 0.0 && settledSilk == 0.0 && settledEnergy == 0.0,
                $"full=({activePresence:F3},{activeSilk:F3},{activeEnergy:F3}), glass=({glassPresence:F3},{glassSilk:F3}), settled=({settledActive},{settledPresence:F3},{settledSilk:F3},{settledEnergy:F3})");

            // 3. 减弱动态效果守卫
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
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

            // 4. 气泡宽度钳位（支持 32 圆球至 250 宽胶囊）与异常值安全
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
                var instMusic = MakeMediaActivity("Moonlight Sonata", "Beethoven", Color.FromRgb(0x88, 0x99, 0xAA), isInstrumental: true);
                float[] richBeat = [0.88f, 0.72f, 0.68f, 0.56f, 0.54f, 0.44f];

                // 场景 1：非音乐栏（AGY 额度）+ 5 个 Agent 运行 + 后台播歌 → 激活 FullOrb 融合层且保活 WASAPI 采集
                scheduler.Pin(AgyQuotaProvider.ProviderKey, agyAct);
                fakeMedia.Publish(regularMusic);
                FlushUi(DispatcherPriority.Background);
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
                SnapIsland(win);

                check(
                    "非音乐栏运行球融合：非音乐栏 + Agent(5) + 播歌 → FullOrb（琉璃+丝弦）激活并保活后台频谱采集",
                    win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.FullOrb
                    && win.NeedsBackgroundSpectrum
                    && !win.IsMediaPulseOrbDisplayed
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.AgyOrbMusicAuraView.Presence > 0.9
                    && win.AgyOrbMusicAuraView.SilkPresence > 0.9
                    && demandChangedCount > 0,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, needBg={win.NeedsBackgroundSpectrum}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, presence={win.AgyOrbMusicAuraView.Presence:F2}, silk={win.AgyOrbMusicAuraView.SilkPresence:F2}");

                // 场景 2：切回歌词/音乐主栏 + 右侧仍有 Agent 运行球 → 光球与丝弦始终保持激活！
                win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
                SnapIsland(win);
                check(
                    "歌词页始终生效（有右侧运行球）：主岛体在歌词/音乐页且右侧悬浮 Agent(5) → FullOrb 光球与丝弦保持常亮",
                    win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.FullOrb
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.NeedsMainSpectrum
                    && win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, needMain={win.NeedsMainSpectrum}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 3：歌词/音乐主栏 + 右侧没有任何悬浮元素 → 绝不凭空生出右球，融合层自动关闭
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                check(
                    "歌词页无右侧悬浮时零冗余：Agent 结束且右侧无其他悬浮气泡 → 关闭融合层且不凭空弹出独立右球",
                    !win.IsAgyOrbMusicAuraActive
                    && !win.IsMediaPulseOrbDisplayed
                    && win.AgyOrbMusicAuraView.Opacity < 0.01
                    && !win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, mediaOrb={win.IsMediaPulseOrbDisplayed}, auraOp={win.AgyOrbMusicAuraView.Opacity:F2}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 4：歌词/音乐主栏 + 右侧悬浮其他元素（隐私麦克风圆球）→ GlassCavity 柔和琉璃底光生效且不叠丝弦
                win.SetPrivacyDemoOverride(new PrivacyStatus(false, true, false));
                SnapIsland(win);
                var privacyGlassOk = win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.GlassCavity
                    && win.AgyOrbMusicAuraView.Opacity > 0.9
                    && win.AgyOrbMusicAuraView.IntensityScale < 0.6;
                win.SetPrivacyDemoOverride(default);
                SnapIsland(win);
                var privacyClearedOk = !win.IsAgyOrbMusicAuraActive && win.AgyOrbMusicAuraView.Opacity < 0.01;
                check(
                    "歌词页其他右侧悬浮气泡：隐私传感器圆球弹出时自动切 GlassCavity 柔和琉璃底光，撤下后立即归零",
                    privacyGlassOk && privacyClearedOk,
                    $"privacyGlassOk={privacyGlassOk}, privacyClearedOk={privacyClearedOk}");

                // 场景 5：切回非音乐栏并暂停后台音乐 → 融合层退场并释放后台音频采集需求
                win.SetActivityForTest(agyAct, agyRunningOverride: true, agyRunningCountOverride: 5);
                win.SetBackgroundMediaPulseForTest(false);
                SnapIsland(win);
                check(
                    "音乐暂停释放：后台暂停后关闭融合层并释放 NeedsBackgroundSpectrum",
                    !win.IsAgyOrbMusicAuraActive && !win.NeedsBackgroundSpectrum,
                    $"auraActive={win.IsAgyOrbMusicAuraActive}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 6：设置开关「后台听歌律动小球」关闭时同步尊重关闭，重开即时恢复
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

                // 场景 7：非音乐栏 Agent 结束且仍在播歌 → 切回独立 6 条频谱小球，底层琉璃切换 GlassCavity 持续点亮不断层
                win.SetAgyRunningForTest(false);
                SnapIsland(win);
                check(
                    "结束无缝接力：Agent 停止后切回独立 6 条频谱小球，底层琉璃切至 GlassCavity 持续衔接",
                    win.IsMediaPulseOrbDisplayed
                    && win.IsAgyOrbMusicAuraActive
                    && win.AgyOrbMusicAuraView.Mode == AgyOrbMusicAuraMode.GlassCavity
                    && win.NeedsBackgroundSpectrum,
                    $"mediaOrb={win.IsMediaPulseOrbDisplayed}, auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, needBg={win.NeedsBackgroundSpectrum}");

                // 场景 8：艺人主题（花譜樱粉紫 / 初音冰蓝青瓷）与纯音乐鎏金双色自动联动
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

                check(
                    "艺人/纯音乐双色联动：花譜切樱粉+绯紫、初音切冰蓝+青瓷、纯音乐切圣殿鎏金双色",
                    kafColors.Primary == Color.FromRgb(0xFF, 0xB8, 0xD9)
                    && kafColors.Secondary == Color.FromRgb(0xD8, 0x92, 0xFF)
                    && mikuColors.Primary == Color.FromRgb(0x7A, 0xDA, 0xFF)
                    && mikuColors.Secondary == Color.FromRgb(0x5E, 0xEA, 0xD4)
                    && instColors.Primary == Color.FromRgb(0xF8, 0xD4, 0x86)
                    && instColors.Secondary == Color.FromRgb(0xE5, 0xA4, 0x5C),
                    $"kaf={kafColors}, miku={mikuColors}, inst={instColors}");

                // 场景 9：上下文 85% 预警展宽胶囊自适应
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
                    "85% 预警胶囊自适应：气泡横向展宽时融合层裁切同步拓宽且保持 FullOrb 活跃",
                    alertWidenedOk,
                    $"alertActive={win.IsAgyContextSplitAlertActive}, auraActive={win.IsAgyOrbMusicAuraActive}, mode={win.AgyOrbMusicAuraView.Mode}, bubbleW={win.AgyOrbMusicAuraView.BubbleWidth:F1}");

                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    var shotsOk = ExportVisualVerificationShots(win, fakeMedia, agyAct, regularMusic, kafMusic, mikuMusic, richBeat, shotDir);
                    check("2× 真窗口离屏截图导出（歌词页运行球/花譜/隐私球/独立频谱球/85%预警/亮岛）", shotsOk, $"dir={shotDir}");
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
        var tiles = new List<(string Label, BitmapSource Bitmap)>();

        void Capture(string fileName, string label, bool lightBackdrop)
        {
            SnapIsland(win);
            var bmp = RenderIslandTile(rootGrid, win, lightBackdrop);
            SavePng(bmp, Path.Combine(shotDir, fileName));
            tiles.Add((label, bmp));
        }

        // 1. 暗岛 · 歌词页 + 5 Agent 运行球（核心新需求：歌词页始终亮起琉璃+丝弦）
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetAgyRunningTasksOverrideForTest(null);
        win.SetPrivacyDemoOverride(default);
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("01-lyrics-5agents-coral.png", "暗岛 · 歌词页 + 5 Agent · FullOrb 暖珊瑚琉璃+丝弦", lightBackdrop: true);

        // 2. 暗岛 · 歌词页 + 花譜樱粉歌词 + 5 Agent 运行球
        fakeMedia.Publish(kafMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(kafMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 2.10, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("02-lyrics-5agents-kaf.png", "暗岛 · 歌词页 + 花譜樱粉 + 5 Agent · FullOrb 双色联动", lightBackdrop: true);

        // 3. 暗岛 · 歌词页 + 隐私麦克风圆球（GlassCavity 柔和琉璃底光，无丝弦不抢橙点）
        fakeMedia.Publish(mikuMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(mikuMusic, agyRunningOverride: false);
        win.SetPrivacyDemoOverride(new PrivacyStatus(false, true, false));
        win.SetBackgroundMediaPulseForTest(true, accent: null, spectrum: richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 2.60, mode: AgyOrbMusicAuraMode.GlassCavity, intensityScale: 0.48);
        Capture("03-lyrics-privacy-glass.png", "暗岛 · 歌词页 + 隐私麦克风球 · GlassCavity 柔和初音琉璃", lightBackdrop: true);

        // 4. 暗岛 · 非音乐栏 + 独立 6 条频谱小球（Agent 结束后无缝保留底层琉璃光球）
        win.SetPrivacyDemoOverride(default);
        fakeMedia.Publish(regularMusic);
        FlushUi(DispatcherPriority.Background);
        win.SetActivityForTest(agyAct, agyRunningOverride: false);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.55, mode: AgyOrbMusicAuraMode.GlassCavity, intensityScale: 0.86);
        Capture("04-agy-mediaorb-glass.png", "暗岛 · AGY 栏 + 独立 6 条频谱小球 · GlassCavity 无缝琉璃底光", lightBackdrop: true);

        // 5. 暗岛 · 歌词页 + 85% 上下文预警胶囊（FullOrb 柔和退让不挡百分比）
        win.SetAgyRunningTasksOverrideForTest(MakeWarningTasks(5, 0.85));
        win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.70, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("05-lyrics-warning85.png", "暗岛 · 歌词页 + 85% 预警胶囊 · FullOrb 自适应退让", lightBackdrop: true);

        // 6. 亮岛 · 歌词页 + 5 Agent 白瓷琉璃
        win.SetAgyRunningTasksOverrideForTest(null);
        win.SetLightSurfaceForTest(true, immediate: true);
        win.SetActivityForTest(regularMusic, agyRunningOverride: true, agyRunningCountOverride: 5);
        win.SetBackgroundMediaPulseForTest(true, regularMusic.AccentColor, richBeat);
        win.SetAgyOrbMusicAuraFrameForTest(true, richBeat, presence: 1.0, phaseTime: 1.35, mode: AgyOrbMusicAuraMode.FullOrb, intensityScale: 1.0);
        Capture("06-light-lyrics-5agents.png", "亮岛 · 歌词页 + 5 Agent · 白瓷琉璃+丝弦", lightBackdrop: false);

        var sheet = BuildContactSheet(tiles);
        SavePng(sheet, Path.Combine(shotDir, "contact-sheet-always-2x.png"));
        return File.Exists(Path.Combine(shotDir, "contact-sheet-always-2x.png"));
    }

    private static BitmapSource RenderIslandTile(FrameworkElement rootGrid, IslandWindow win, bool lightBackdrop)
    {
        const double scale = 2.0;
        const double winW = 880.0;
        var winH = Math.Max(120.0, Math.Ceiling(win.Height));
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

        const int cropX = (int)((440 - 250) * scale);
        const int cropY = 0;
        const int cropW = (int)(560 * scale);
        const int cropH = (int)(66 * scale);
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
        return composed;
    }

    private static BitmapSource BuildContactSheet(IReadOnlyList<(string Label, BitmapSource Bitmap)> tiles)
    {
        const double scale = 2.0;
        const double pad = 16.0;
        const double labelH = 20.0;
        const double tileW = 560.0;
        const double tileH = 66.0;
        const double zoomBoxW = 148.0;
        var rowH = labelH + tileH + 12.0;
        var sheetW = pad + tileW + 12.0 + zoomBoxW + pad;
        var sheetH = pad + (tiles.Count * rowH) + pad;

        var typeface = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var labelBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x1D, 0x1F));
        labelBrush.Freeze();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEC)), null, new Rect(0, 0, sheetW, sheetH));
            for (var i = 0; i < tiles.Count; i++)
            {
                var (label, bmp) = tiles[i];
                var y = pad + (i * rowH);
                var ft = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.5, labelBrush, scale);
                dc.DrawText(ft, new Point(pad, y));

                var imgY = y + labelH;
                dc.DrawImage(bmp, new Rect(pad, imgY, tileW, tileH));

                var srcX = Math.Max(0, bmp.PixelWidth - (int)(160 * scale));
                var srcW = Math.Min((int)(120 * scale), bmp.PixelWidth - srcX);
                var srcH = Math.Min((int)(56 * scale), bmp.PixelHeight);
                var orbCrop = new CroppedBitmap(bmp, new Int32Rect(srcX, (int)(2 * scale), srcW, srcH));
                orbCrop.Freeze();
                dc.DrawImage(orbCrop, new Rect(pad + tileW + 12.0, imgY, zoomBoxW, tileH));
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
