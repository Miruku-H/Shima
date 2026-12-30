using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;

namespace Shima.Tests;

/// <summary>
/// 天气应用内署名（Open-Meteo CC BY 4.0 + OpenStreetMap ODbL）与首次启动 3 项功能隐私设置卡自检：
/// 1. AppConfig.FirstRunSetupShown 全新默认 false、旧版 config.json 迁移为 true、显式值往返保留、ResetSection/ResetAll 保留、分享导出剔除且局部导入拦截；
/// 2. App.ShouldShowFirstRunSetup 仅在全新安装放行，拦截老用户/只读/恢复/更新后/自动化预览；
/// 3. 天气署名文案与外链 URL（ZH/EN 精确匹配、HTTPS 校验、点击回调）；
/// 4. IslandWindow 展开天气卡署名行：在天气数据/降水/预警卡可见且深浅双表面自适配，在关闭/加载/非天气卡隐藏，不抖动且 0% 空闲 CPU；
/// 5. FirstRunSetupWindow STA 全链路：默认 3 项开关状态（Lyrics OFF / Weather OFF / Clipboard ON）、切换后实时应用并写盘、取消/关闭也持久化 FirstRunSetupShown=true、双语切换、可点击 Open-Meteo/OSM 外链；
/// 6. IslandWindow 启动保护期锁定中绝不提前弹窗，解锁且欢迎完成后平滑触发；
/// 7. 严格零污染 %APPDATA%\Shima\config.json 与 %APPDATA%\IslandX\config.json。
/// </summary>
public sealed class OnboardingAndAttributionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(OnboardingAndAttributionTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== 首次启动 3 项设置卡与天气应用内署名自检（OnboardingAndAttributionTests）===");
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

        var prevLang = Loc.Current;
        var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var tempDir = Path.Combine(Path.GetTempPath(), $"shima-onboarding-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        var appDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var shimaCfgPath = AppConfig.DefaultFilePath;
        var legacyIslandXCfgPath = Path.Combine(appDataDir, "IslandX", "config.json");
        var shimaBefore = SnapshotFile(shimaCfgPath);
        var legacyBefore = SnapshotFile(legacyIslandXCfgPath);

        try
        {
            AppConfig.BlockDefaultPathWritesForTests = true;

            // ---- 1. 全新安装默认 FirstRunSetupShown == false & 隐私默认值 ----
            {
                var missingPath = Path.Combine(tempDir, "non-existent-config.json");
                var fresh = AppConfig.LoadFromFile(missingPath);
                var freshCtor = new AppConfig();

                Check(
                    "全新安装（无 config.json）FirstRunSetupShown=false，且默认 Lyrics=OFF / Weather=OFF / Shelf=ON",
                    !fresh.FirstRunSetupShown
                    && !freshCtor.FirstRunSetupShown
                    && !fresh.LyricsEnabled
                    && !fresh.WeatherEnabled
                    && fresh.ShelfEnabled
                    && fresh.IsProviderEnabled("clipboard"),
                    $"loadShown={fresh.FirstRunSetupShown}, ctorShown={freshCtor.FirstRunSetupShown}, lyrics={fresh.LyricsEnabled}, wx={fresh.WeatherEnabled}, shelf={fresh.ShelfEnabled}");
            }

            // ---- 2. 旧版 config.json（无 FirstRunSetupShown 字段）加载时自动迁移为 true ----
            {
                var legacyPath = Path.Combine(tempDir, "legacy-config.json");
                File.WriteAllText(legacyPath, """
                {
                  "Language": "Zh",
                  "HasSeenWelcome": true,
                  "LyricsEnabled": false,
                  "WeatherEnabled": false,
                  "ShelfEnabled": true
                }
                """);
                var migrated = AppConfig.LoadFromFile(legacyPath);

                var explicitFalsePath = Path.Combine(tempDir, "explicit-false.json");
                File.WriteAllText(explicitFalsePath, """{"FirstRunSetupShown": false, "Language": "En"}""");
                var explicitFalse = AppConfig.LoadFromFile(explicitFalsePath);

                var explicitTruePath = Path.Combine(tempDir, "explicit-true.json");
                File.WriteAllText(explicitTruePath, """{"FirstRunSetupShown": true, "Language": "En"}""");
                var explicitTrue = AppConfig.LoadFromFile(explicitTruePath);

                // ResetSection / ResetAll 必须保留 FirstRunSetupShown，分享导出必须剔除本机会话状态，局部导入必须忽略
                migrated.ResetSection(SettingsSection.General);
                var afterSectionReset = migrated.FirstRunSetupShown;
                migrated.ResetAll();
                var afterResetAll = migrated.FirstRunSetupShown;

                var sharePath = Path.Combine(tempDir, "share.json");
                var shareOk = migrated.TryExportShareableToFile(sharePath, out _);
                var shareJson = shareOk ? File.ReadAllText(sharePath) : string.Empty;
                var strippedFromShare = shareOk && !shareJson.Contains("FirstRunSetupShown", StringComparison.OrdinalIgnoreCase);

                var freshTarget = new AppConfig();
                var rejectSessionOnly = !freshTarget.TryImportFromJson("""{"FirstRunSetupShown": true}""", out _);
                var stillFalseAfterReject = !freshTarget.FirstRunSetupShown;

                // 只读/损坏回落验证：JSON 损坏仍作为默认值，不写入默认路径
                Check(
                    "旧版 config.json 自动迁移 FirstRunSetupShown=true，显式布尔值往返保留，重置保留且分享导出自动脱敏",
                    migrated.FirstRunSetupShown
                    && !explicitFalse.FirstRunSetupShown
                    && explicitTrue.FirstRunSetupShown
                    && afterSectionReset
                    && afterResetAll
                    && strippedFromShare
                    && rejectSessionOnly
                    && stillFalseAfterReject,
                    $"migrated={migrated.FirstRunSetupShown}, expF={explicitFalse.FirstRunSetupShown}, expT={explicitTrue.FirstRunSetupShown}, secReset={afterSectionReset}, allReset={afterResetAll}, shareStrip={strippedFromShare}, rejectOnly={rejectSessionOnly}");
            }

            // ---- 3. App.ShouldShowFirstRunSetup 门控判据 ----
            {
                var allowFresh = App.ShouldShowFirstRunSetup(
                    isReadOnly: false, isRecoveredLaunch: false, firstRunSetupShown: false,
                    justUpdatedLaunch: false, hasAutomationOrPreviewOverride: false);
                var blockShown = App.ShouldShowFirstRunSetup(
                    isReadOnly: false, isRecoveredLaunch: false, firstRunSetupShown: true,
                    justUpdatedLaunch: false, hasAutomationOrPreviewOverride: false);
                var blockReadOnly = App.ShouldShowFirstRunSetup(
                    isReadOnly: true, isRecoveredLaunch: false, firstRunSetupShown: false,
                    justUpdatedLaunch: false, hasAutomationOrPreviewOverride: false);
                var blockRecovered = App.ShouldShowFirstRunSetup(
                    isReadOnly: false, isRecoveredLaunch: true, firstRunSetupShown: false,
                    justUpdatedLaunch: false, hasAutomationOrPreviewOverride: false);
                var blockJustUpdated = App.ShouldShowFirstRunSetup(
                    isReadOnly: false, isRecoveredLaunch: false, firstRunSetupShown: false,
                    justUpdatedLaunch: true, hasAutomationOrPreviewOverride: false);
                var blockAutomation = App.ShouldShowFirstRunSetup(
                    isReadOnly: false, isRecoveredLaunch: false, firstRunSetupShown: false,
                    justUpdatedLaunch: false, hasAutomationOrPreviewOverride: true);

                Check(
                    "App.ShouldShowFirstRunSetup 仅在全新安装放行，拦截已展示/只读/恢复/更新后/自动化预览",
                    allowFresh && !blockShown && !blockReadOnly && !blockRecovered && !blockJustUpdated && !blockAutomation,
                    $"fresh={allowFresh}, shown={blockShown}, ro={blockReadOnly}, rec={blockRecovered}, upd={blockJustUpdated}, auto={blockAutomation}");
            }

            // ---- 4. 天气署名文案与外链 URL（ZH/EN + 安全协议拦截）----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var zhAttr = Loc.Island.WeatherAttributionFullText;
                var zhHint = Loc.Settings.WeatherCardHint;

                Loc.SetLanguage(UiLanguage.En, notify: false);
                var enAttr = Loc.Island.WeatherAttributionFullText;
                var enHint = Loc.Settings.WeatherCardHint;

                var openedUrls = new List<string>();
                WeatherProvider.OpenUrlOverrideForTest = openedUrls.Add;
                bool openMeteoOk, openOsmOk, blockHttp, blockFile;
                try
                {
                    openMeteoOk = WeatherProvider.OpenAttributionUrl(WeatherProvider.OpenMeteoAttributionUrl);
                    openOsmOk = WeatherProvider.OpenAttributionUrl(WeatherProvider.OpenStreetMapAttributionUrl);
                    blockHttp = !WeatherProvider.OpenAttributionUrl("http://open-meteo.com/");
                    blockFile = !WeatherProvider.OpenAttributionUrl("file:///C:/Windows/win.ini");
                }
                finally
                {
                    WeatherProvider.OpenUrlOverrideForTest = null;
                }

                Check(
                    "天气署名文案（ZH/EN）与 Open-Meteo / OpenStreetMap HTTPS 外链校验精确匹配",
                    zhAttr == "天气数据 Open-Meteo · 地名 © OpenStreetMap"
                    && enAttr == "Weather by Open-Meteo · Map © OpenStreetMap"
                    && zhHint.Contains("Open-Meteo", StringComparison.Ordinal)
                    && zhHint.Contains("OpenStreetMap", StringComparison.Ordinal)
                    && enHint.Contains("Open-Meteo", StringComparison.Ordinal)
                    && enHint.Contains("OpenStreetMap", StringComparison.Ordinal)
                    && WeatherProvider.OpenMeteoAttributionUrl == "https://open-meteo.com/"
                    && WeatherProvider.OpenStreetMapAttributionUrl == "https://www.openstreetmap.org/copyright"
                    && openMeteoOk && openOsmOk && blockHttp && blockFile
                    && openedUrls.SequenceEqual(["https://open-meteo.com/", "https://www.openstreetmap.org/copyright"]),
                    $"zh='{zhAttr}', en='{enAttr}', urls=[{string.Join(", ", openedUrls)}]");
            }

            // ---- 5. STA UI 验证：IslandWindow 展开天气卡署名 + FirstRunSetupWindow 3 开关实时生效 + 启动保护期不抢弹 ----
            var staOk = RunSta(() =>
            {
                // 5a. IslandWindow 展开天气卡署名：数据卡可见、双语/双面自适配、点击触发正确 URL、关闭/非天气卡隐藏、0% 空闲 CPU
                var island = new IslandWindow();
                var openedUrls = new List<string>();
                WeatherProvider.OpenUrlOverrideForTest = openedUrls.Add;
                try
                {
                    using var wx = new WeatherProvider();
                    var nowUtc = DateTime.UtcNow;
                    wx.SetSnapshotForTest(
                        temperatureC: 21.4,
                        feelsC: 20.0,
                        weatherCode: 1,
                        hourlyTemps: [18, 19, 20, 21, 22, 23, 22, 21, 20, 19, 18, 17],
                        slots: [new PrecipSlot(nowUtc, 0.0, 10), new PrecipSlot(nowUtc.AddMinutes(15), 0.0, 10)],
                        outlookAtUtc: nowUtc);

                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    var peek = wx.Peek();
                    island.SetActivityForTest(peek, agyRunningOverride: false);
                    island.SetLightSurfaceForTest(false, immediate: true);
                    var darkColor = (island.WeatherOpenMeteoText.Foreground as SolidColorBrush)?.Color;
                    var enVisible = island.IsWeatherAttributionVisible
                        && island.WeatherAttributionDisplayedText == "Weather by Open-Meteo · Map © OpenStreetMap";

                    island.SetLightSurfaceForTest(true, immediate: true);
                    var lightColor = (island.WeatherOpenMeteoText.Foreground as SolidColorBrush)?.Color;
                    var surfaceAdapted = darkColor.HasValue && lightColor.HasValue
                        && darkColor.Value.R > 200 && lightColor.Value.R < 60;

                    Loc.SetLanguage(UiLanguage.Zh, notify: true);
                    FlushDispatcher();
                    var zhVisible = island.IsWeatherAttributionVisible
                        && island.WeatherAttributionDisplayedText == "天气数据 Open-Meteo · 地名 © OpenStreetMap";

                    var clickMeteo = island.ClickWeatherOpenMeteoLinkForTest();
                    var clickOsm = island.ClickWeatherOpenStreetMapLinkForTest();

                    // 关闭提示卡 & 非天气时钟卡均必须隐藏署名行
                    island.SetActivityForTest(WeatherProvider.CreateDisabledPromptActivity(), agyRunningOverride: false);
                    var hiddenOnDisabled = !island.IsWeatherAttributionVisible;
                    island.SetActivityForTest(new IslandActivity
                    {
                        Id = "clock:now",
                        ProviderId = "clock",
                        Priority = ActivityPriority.Low,
                        Glyph = "",
                        Title = "10:00",
                        Subtitle = "Mon, Dec 30",
                    }, agyRunningOverride: false);
                    var hiddenOnClock = !island.IsWeatherAttributionVisible;
                    for (var f = 0; f < 240 && island.IsRenderHooked; f++)
                        island.StepRenderFrameForTest(1.0 / 120.0);
                    var zeroIdleCpu = !island.IsRenderHooked;

                    Check(
                        "IslandWindow 展开天气卡署名行在 ZH/EN 及深浅双岛面自适配、外链可点、非数据卡隐藏且 0% 空闲 CPU",
                        enVisible && zhVisible && surfaceAdapted && clickMeteo && clickOsm
                        && openedUrls.SequenceEqual(["https://open-meteo.com/", "https://www.openstreetmap.org/copyright"])
                        && hiddenOnDisabled && hiddenOnClock && zeroIdleCpu,
                        $"en={enVisible}, zh={zhVisible}, surf={surfaceAdapted}(d={darkColor},l={lightColor}), clicks={clickMeteo}/{clickOsm}, hide={hiddenOnDisabled}/{hiddenOnClock}, idle={zeroIdleCpu}");
                }
                finally
                {
                    WeatherProvider.OpenUrlOverrideForTest = null;
                    island.Close();
                }

                // 5b. FirstRunSetupWindow：默认 3 开关状态 + 切换（Lyrics OFF→ON, Weather OFF→ON, Clipboard ON→OFF）实时应用并落盘
                {
                    var cfgPath = Path.Combine(tempDir, "first-run-apply.json");
                    var cfg = new AppConfig
                    {
                        PersistencePathOverride = cfgPath,
                        Language = UiLanguage.En,
                    };
                    var liveLyrics = cfg.LyricsEnabled;
                    var liveWeather = cfg.WeatherEnabled;
                    var liveShelf = cfg.ShelfEnabled;
                    var notifyCount = 0;

                    var bridge = CreateTestBridge(
                        cfg,
                        setLyrics: v => { cfg.LyricsEnabled = v; liveLyrics = v; },
                        setWeather: v => { cfg.WeatherEnabled = v; liveWeather = v; },
                        setShelf: v => { cfg.ShelfEnabled = v; liveShelf = v; });
                    bridge.Changed += () => notifyCount++;

                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    MotionPreferences.ReducedMotionOverrideForTest = true;

                    var openedFromCard = new List<string>();
                    WeatherProvider.OpenUrlOverrideForTest = openedFromCard.Add;
                    var win = new FirstRunSetupWindow(cfg, bridge);
                    try
                    {
                        var initialDefaultsOk = !win.CurrentChoicesForTest.LyricsEnabled
                            && !win.CurrentChoicesForTest.WeatherEnabled
                            && win.CurrentChoicesForTest.ClipboardHistoryEnabled
                            && win.ConfirmButton.Content as string == "Get started"
                            && win.LyricsTitleText.Text == "Word-timed lyrics"
                            && win.WeatherTitleText.Text == "Weather"
                            && win.ClipboardTitleText.Text == "Clipboard history";

                        // 双语实时切换检查
                        Loc.SetLanguage(UiLanguage.Zh, notify: true);
                        FlushDispatcher();
                        var zhCopyOk = win.ConfirmButton.Content as string == "开始使用"
                            && win.LyricsTitleText.Text == "逐句歌词"
                            && win.WeatherTitleText.Text == "实时天气"
                            && win.ClipboardTitleText.Text == "剪贴板历史";

                        // 点击卡片内的 Open-Meteo / OpenStreetMap 署名外链
                        var cardLinksOk = win.ClickOpenMeteoLinkForTest()
                            && win.ClickOpenStreetMapLinkForTest()
                            && openedFromCard.SequenceEqual(["https://open-meteo.com/", "https://www.openstreetmap.org/copyright"]);

                        // 拨动 3 个开关：Lyrics OFF→ON, Weather OFF→ON, Clipboard ON→OFF 并点「开始使用」
                        win.LyricsToggle.IsChecked = true;
                        win.WeatherToggle.IsChecked = true;
                        win.ClipboardToggle.IsChecked = false;
                        win.ConfirmForTest();
                        FlushDispatcher();

                        var reloaded = AppConfig.LoadFromFile(cfgPath);
                        var appliedOk = win.WasConfirmedForTest
                            && win.IsClosedForTest
                            && cfg.FirstRunSetupShown
                            && cfg.LyricsEnabled && liveLyrics
                            && cfg.WeatherEnabled && liveWeather
                            && !cfg.ShelfEnabled && !liveShelf
                            && notifyCount >= 1
                            && reloaded.FirstRunSetupShown
                            && reloaded.LyricsEnabled
                            && reloaded.WeatherEnabled
                            && !reloaded.ShelfEnabled;

                        Check(
                            "FirstRunSetupWindow 默认 3 开关（OFF/OFF/ON）、双语文案、归属链接与确认后实时应用并持久化全部通过",
                            initialDefaultsOk && zhCopyOk && cardLinksOk && appliedOk,
                            $"init={initialDefaultsOk}, zh={zhCopyOk}, links={cardLinksOk}, applied={appliedOk}(shown={reloaded.FirstRunSetupShown},lyr={reloaded.LyricsEnabled},wx={reloaded.WeatherEnabled},shelf={reloaded.ShelfEnabled})");
                    }
                    finally
                    {
                        WeatherProvider.OpenUrlOverrideForTest = null;
                        if (!win.IsClosedForTest) win.Close();
                    }
                }

                // 5c. FirstRunSetupWindow 直接关闭（Esc / X）也立即持久化 FirstRunSetupShown=true 且不改默认隐私开关
                {
                    var cfgPath = Path.Combine(tempDir, "first-run-dismiss.json");
                    var cfg = new AppConfig { PersistencePathOverride = cfgPath };
                    var win = new FirstRunSetupWindow(cfg, bridge: null);
                    try
                    {
                        win.LyricsToggle.IsChecked = true; // 改了但不点确认，直接关闭应保持原默认
                        win.DismissForTest();
                        FlushDispatcher();

                        var reloaded = AppConfig.LoadFromFile(cfgPath);
                        Check(
                            "FirstRunSetupWindow 取消/关闭后立即持久化 FirstRunSetupShown=true 且不误改默认开关",
                            !win.WasConfirmedForTest
                            && win.IsClosedForTest
                            && cfg.FirstRunSetupShown
                            && !cfg.LyricsEnabled
                            && !cfg.WeatherEnabled
                            && cfg.ShelfEnabled
                            && reloaded.FirstRunSetupShown
                            && !reloaded.LyricsEnabled,
                            $"confirmed={win.WasConfirmedForTest}, shown={reloaded.FirstRunSetupShown}, lyrics={reloaded.LyricsEnabled}");
                    }
                    finally
                    {
                        if (!win.IsClosedForTest) win.Close();
                    }
                }

                // 5d. IslandWindow 启动保护期锁定中绝不弹出首次设置卡；解锁且欢迎落定后正常触发
                {
                    var startupIsland = new IslandWindow();
                    try
                    {
                        var fired = 0;
                        startupIsland.BeginStartupEntranceProtection(StartupTimingBudget.Manual, waitForBannerCompletion: false);
                        startupIsland.NotifyStartupUnlockedForFirstRunSetup(() => fired++, settleDelayMs: 0);
                        FlushDispatcher();
                        var blockedDuringLock = fired == 0 && !startupIsland.IsFirstRunSetupScheduledForTest;

                        startupIsland.CompleteStartupEntranceProtection();
                        startupIsland.SetStartupInteractionLocked(false);
                        startupIsland.NotifyStartupUnlockedForFirstRunSetup(() => fired++, settleDelayMs: 0);
                        PumpUntil(() => fired == 1, timeoutMs: 1000);
                        FlushDispatcher();
                        var firedAfterUnlock = fired == 1;

                        Check(
                            "IslandWindow 启动保护期锁定中不触发首次设置卡，解锁落定后平滑触发一次",
                            blockedDuringLock && firedAfterUnlock,
                            $"blockedDuringLock={blockedDuringLock}, firedAfterUnlock={firedAfterUnlock}(fired={fired})");
                    }
                    finally
                    {
                        startupIsland.Close();
                    }
                }

                return true;
            });

            if (!staOk)
                Check("STA 线程测试执行", false, "STA 执行异常");

            // ---- 6. 零用户配置文件污染（%APPDATA%\Shima\config.json 与 %APPDATA%\IslandX\config.json）----
            {
                var shimaAfter = SnapshotFile(shimaCfgPath);
                var legacyAfter = SnapshotFile(legacyIslandXCfgPath);
                var shimaUntouched = FileSnapshotsEqual(shimaBefore, shimaAfter);
                var legacyUntouched = FileSnapshotsEqual(legacyBefore, legacyAfter);

                Check(
                    "测试全程零污染 %APPDATA%\\Shima\\config.json 与 %APPDATA%\\IslandX\\config.json",
                    shimaUntouched && legacyUntouched,
                    $"shimaUntouched={shimaUntouched}, islandXUntouched={legacyUntouched}");
            }
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
            MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            WeatherProvider.OpenUrlOverrideForTest = null;
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }

        Console.WriteLine($"  OnboardingAndAttributionTests: {pass} 项通过, {fail} 项失败");
        return fail == 0;
    }

    private static SettingsBridge CreateTestBridge(
        AppConfig cfg,
        Action<bool> setLyrics,
        Action<bool> setWeather,
        Action<bool> setShelf) => new()
    {
        Config = cfg,
        ToggleExpanded = () => { },
        Exit = () => { },
        SetDotMode = _ => { },
        SetPulse = _ => { },
        SetAirPodsEarDetection = _ => { },
        SetLyrics = setLyrics,
        SetLyricTranslation = _ => { },
        SetLyricOffset = _ => { },
        SetWeather = setWeather,
        SetShelfEnabled = setShelf,
        SetLocation = (_, _, _) => { },
        IsProviderEnabled = id => cfg.IsProviderEnabled(id),
        SetProviderEnabled = (id, on) => cfg.Providers[id] = on,
        HotkeyLabel = _ => null,
        SetHotkey = (_, _) => null,
        SubscribeHotkeyFired = _ => { },
        UnsubscribeHotkeyFired = _ => { },
        SetAutoStart = _ => true,
        AutoStartEnabled = () => false,
        SetStartMenu = _ => true,
        StartMenuRegistered = () => false,
        OpenConfigFolder = () => { },
    };

    private readonly record struct FileSnapshot(bool Exists, byte[]? Bytes, DateTime? LastWriteUtc);

    private static FileSnapshot SnapshotFile(string path)
    {
        if (!File.Exists(path)) return new FileSnapshot(false, null, null);
        return new FileSnapshot(true, File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
    }

    private static bool FileSnapshotsEqual(FileSnapshot a, FileSnapshot b)
    {
        if (a.Exists != b.Exists) return false;
        if (!a.Exists) return true;
        return a.LastWriteUtc == b.LastWriteUtc
            && a.Bytes is not null && b.Bytes is not null
            && a.Bytes.AsSpan().SequenceEqual(b.Bytes);
    }

    private static bool RunSta(Func<bool> body)
    {
        var result = false;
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
        if (!thread.Join(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("STA OnboardingAndAttributionTests timed out (30s)");
        if (failure is not null)
            throw new InvalidOperationException("STA OnboardingAndAttributionTests failed", failure);
        return result;
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> predicate, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate() && Environment.TickCount64 < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(10);
        }
    }
}
