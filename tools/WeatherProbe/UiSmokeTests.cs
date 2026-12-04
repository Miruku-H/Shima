using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IslandX;
using IslandX.Core;
using IslandX.Interop;
using IslandX.Settings;
using IslandX.Tray;

namespace WeatherProbe;

/// <summary>
/// 托盘弹出菜单（TrayMenuWindow）与设置窗口（SettingsWindow）的几何回归、STA 冒烟校验与 2x DPI 离屏截图工具。
/// </summary>
public static class UiSmokeTests
{
    public static bool Run()
    {
        Console.WriteLine("=== 托盘弹层与设置窗口回归自检（TrayMenuWindow / TrayIconHost / SettingsWindow）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. TrayMenuWindow.ComputeMenuCardBounds & ComputeWindowOrigin 多 DPI / 边界夹紧 ----
        {
            var cardSize = new Size(260, 440);
            var shadow = new Thickness(16, 12, 16, 20);

            // (a) 100% DPI 1920x1080 底部任务栏右下角：菜单应贴于工作区底边/右边内侧 8 DIP，不越界
            var work100 = new Rect(0, 0, 1920, 1040);
            var bottomRightCursor = new Point(1880, 1060);
            var brCard = TrayMenuWindow.ComputeMenuCardBounds(bottomRightCursor, work100, cardSize);
            var brOrigin = TrayMenuWindow.ComputeWindowOrigin(bottomRightCursor, work100, cardSize, shadow);
            var brOk = brCard.Right <= work100.Right - 8.0 + 1e-6
                && brCard.Bottom <= work100.Bottom - 8.0 + 1e-6
                && brCard.Left >= work100.Left + 8.0 - 1e-6
                && brCard.Top >= work100.Top + 8.0 - 1e-6
                && Math.Abs(brOrigin.X - (brCard.Left - shadow.Left)) < 1e-6
                && Math.Abs(brOrigin.Y - (brCard.Top - shadow.Top)) < 1e-6;

            // (b) 150% DPI 顶部任务栏左上角：光标落在上部 35% 内应改为向下展开，四边保持 >= 8 DIP 间距
            var work150TopBar = new Rect(0, 32, 1280, 688);
            var topLeftCursor = new Point(24, 16);
            var tlCard = TrayMenuWindow.ComputeMenuCardBounds(topLeftCursor, work150TopBar, cardSize);
            var tlOk = tlCard.Left >= work150TopBar.Left + 8.0 - 1e-6
                && tlCard.Top >= work150TopBar.Top + 8.0 - 1e-6
                && tlCard.Right <= work150TopBar.Right - 8.0 + 1e-6
                && tlCard.Bottom <= work150TopBar.Bottom - 8.0 + 1e-6;

            // (c) 200% DPI 窄屏右下角 + 极小工作区容错（不产出 NaN/Infinity）
            var work200 = new Rect(0, 0, 960, 500);
            var br200Card = TrayMenuWindow.ComputeMenuCardBounds(new Point(940, 520), work200, cardSize);
            var br200Ok = br200Card.Left >= 8.0 - 1e-6
                && br200Card.Top >= 8.0 - 1e-6
                && br200Card.Right <= work200.Right - 8.0 + 1e-6
                && br200Card.Bottom <= work200.Bottom - 8.0 + 1e-6;

            var tinyWork = new Rect(100, 50, 200, 300);
            var tinyCard = TrayMenuWindow.ComputeMenuCardBounds(new Point(150, 340), tinyWork, cardSize);
            var tinyOk = double.IsFinite(tinyCard.X) && double.IsFinite(tinyCard.Y)
                && tinyCard.Width == cardSize.Width && tinyCard.Height == cardSize.Height;

            Check("TrayMenuWindow.ComputeMenuCardBounds / ComputeWindowOrigin 多 DPI 与四边夹紧正确",
                brOk && tlOk && br200Ok && tinyOk,
                $"br={brCard} origin={brOrigin} (ok={brOk}), tl={tlCard} (ok={tlOk}), br200={br200Card} (ok={br200Ok}), tiny={tinyCard} (ok={tinyOk})");
        }

        // ---- 2. TrayIconHost.ShouldSuppressReopen 防右键二次重弹窗口 ----
        {
            var zeroDisabled = !TrayIconHost.ShouldSuppressReopen(0, 100);
            var negDisabled = !TrayIconHost.ShouldSuppressReopen(-5, 100);
            var at0Suppressed = TrayIconHost.ShouldSuppressReopen(10_000, 10_000);
            var at120Suppressed = TrayIconHost.ShouldSuppressReopen(10_000, 10_120);
            var at180Suppressed = TrayIconHost.ShouldSuppressReopen(10_000, 10_180);
            var at181Allowed = !TrayIconHost.ShouldSuppressReopen(10_000, 10_181);
            var backTickAllowed = !TrayIconHost.ShouldSuppressReopen(10_000, 9_999);

            Check("TrayIconHost.ShouldSuppressReopen 在 0..180ms 抑制重弹且越界/异常时间戳放行",
                zeroDisabled && negDisabled && at0Suppressed && at120Suppressed && at180Suppressed
                && at181Allowed && backTickAllowed,
                $"zero={zeroDisabled}, neg={negDisabled}, t0={at0Suppressed}, t120={at120Suppressed}, t180={at180Suppressed}, t181={at181Allowed}, back={backTickAllowed}");
        }

        // ---- 3. STA 冒烟校验：TrayMenuWindow 与 SettingsWindow 状态同步、图标唯一、SegRoot 宽度非零 ----
        var staResults = RunStaSmokeChecks();
        foreach (var (name, ok, detail) in staResults)
            Check(name, ok, detail);

        Console.WriteLine($"结果：{pass} 通过，{fail} 失败");
        return fail == 0;
    }

    /// <summary>
    /// 离屏 2x DPI（192 DPI）无裁切渲染 TrayMenuWindow 与 SettingsWindow 全部页面为 PNG。
    /// </summary>
    public static bool RenderScreenshots(string outDir)
    {
        Console.WriteLine($"=== 2x DPI 离屏 UI 截图渲染 → {outDir} ===");
        Directory.CreateDirectory(outDir);

        var results = new List<(string Name, bool Ok, string Info)>();
        var sta = new Thread(() =>
        {
            try
            {
                EnsureWpfApplication();

                void RenderLanguagePack(UiLanguage lang, string suffix)
                {
                    Loc.SetLanguage(lang, notify: false);

                    // 1) tray-menu-normal{suffix}.png
                    {
                        var cfg = CreateSampleConfig(mediaEnabled: true, shelfEnabled: true, dotMode: false);
                        cfg.Language = lang;
                        var bridge = CreateSampleBridge(cfg, agyEnabled: true, autoStart: true, startMenu: true);
                        var menu = new TrayMenuWindow(bridge);
                        try
                        {
                            var size = menu.PrepareForRenderTest();
                            FlushDispatcher(DispatcherPriority.Loaded);
                            var fileName = $"tray-menu-normal{suffix}.png";
                            var path = Path.Combine(outDir, fileName);
                            var (ok, info) = RenderElementToPng(menu.RenderRoot, path, size.Width, size.Height, pad: 12, scale: 2.0);
                            results.Add((fileName, ok, info));
                        }
                        finally
                        {
                            menu.CloseMenu();
                        }
                    }

                    // 2) tray-menu-minimal{suffix}.png
                    {
                        var cfg = CreateSampleConfig(mediaEnabled: false, shelfEnabled: false, dotMode: true);
                        cfg.Language = lang;
                        var bridge = CreateSampleBridge(cfg, agyEnabled: false, autoStart: false, startMenu: false);
                        var menu = new TrayMenuWindow(bridge);
                        try
                        {
                            var size = menu.PrepareForRenderTest();
                            FlushDispatcher(DispatcherPriority.Loaded);
                            var fileName = $"tray-menu-minimal{suffix}.png";
                            var path = Path.Combine(outDir, fileName);
                            var (ok, info) = RenderElementToPng(menu.RenderRoot, path, size.Width, size.Height, pad: 12, scale: 2.0);
                            results.Add((fileName, ok, info));
                        }
                        finally
                        {
                            menu.CloseMenu();
                        }
                    }

                    // 3..7) SettingsWindow 5 tabs (Page 0..4)
                    {
                        var cfg = CreateSampleConfig(mediaEnabled: true, shelfEnabled: true, dotMode: false);
                        cfg.Language = lang;
                        cfg.AirPodsEnabled = true;
                        cfg.AirPodsEarDetection = true;
                        cfg.PulseEnabled = true;
                        cfg.LyricsEnabled = true;
                        cfg.LyricTranslation = LyricTranslationMode.Both;
                        cfg.LyricOffsetMs = -150;
                        cfg.WeatherEnabled = true;
                        cfg.Latitude = 31.2304;
                        cfg.Longitude = 121.4737;
                        cfg.WeatherRegion = "上海市";

                        var bridge = CreateSampleBridge(cfg, agyEnabled: true, autoStart: true, startMenu: true);
                        var win = new SettingsWindow(bridge);
                        try
                        {
                            (int Tab, string FileName)[] tabs =
                            [
                                (0, $"settings-tab0-general{suffix}.png"),
                                (1, $"settings-tab1-modules{suffix}.png"),
                                (2, $"settings-tab2-music{suffix}.png"),
                                (3, $"settings-tab3-weather{suffix}.png"),
                                (4, $"settings-tab4-hotkeys{suffix}.png"),
                                (5, $"settings-tab5-about{suffix}.png"),
                            ];

                            foreach (var (tab, fileName) in tabs)
                            {
                                win.SelectTabForTest(tab);
                                FlushDispatcher(DispatcherPriority.Loaded);
                                win.SelectTabForTest(tab);
                                var path = Path.Combine(outDir, fileName);
                                var (ok, info) = RenderElementToPng(win.RenderRoot, path, win.Width, win.Height, pad: 20, scale: 2.0);
                                results.Add((fileName, ok, info));
                            }
                        }
                        finally
                        {
                            win.Close();
                        }
                    }
                }

                try
                {
                    RenderLanguagePack(UiLanguage.En, "");
                    RenderLanguagePack(UiLanguage.Zh, "-zh");
                }
                finally
                {
                    Loc.SetLanguage(UiLanguage.En, notify: false);
                }
            }
            catch (Exception ex)
            {
                results.Add(("STA UI 渲染无异常", false, ex.ToString()));
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(45_000))
            results.Add(("STA UI 渲染在 45s 内完成", false, "STA 线程超时"));

        var pass = 0;
        var fail = 0;
        foreach (var (name, ok, info) in results)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name} — {info}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} — {info}"); }
        }
        Console.WriteLine($"截图渲染结果：{pass} 成功，{fail} 失败");
        return fail == 0 && pass == 16;
    }

    private static List<(string Name, bool Ok, string Detail)> RunStaSmokeChecks()
    {
        var results = new List<(string Name, bool Ok, string Detail)>();
        var sta = new Thread(() =>
        {
            try
            {
                EnsureWpfApplication();

                // (a) TrayMenuWindow 正常态 vs 极简态 + 图标零重复
                {
                    var cfg = CreateSampleConfig(mediaEnabled: true, shelfEnabled: true, dotMode: false);
                    var agyOn = true;
                    var bridge = CreateSampleBridge(
                        cfg,
                        agyEnabled: agyOn,
                        autoStart: true,
                        startMenu: true,
                        getProvider: id => id == "agy-quota" ? agyOn : cfg.IsProviderEnabled(id));
                    var menu = new TrayMenuWindow(bridge);
                    try
                    {
                        var normalSize = menu.PrepareForRenderTest();
                        FlushDispatcher(DispatcherPriority.Loaded);

                        var glyphs = CollectVisiblePuaGlyphs(menu.RenderRoot);
                        var uniqueGlyphs = glyphs.Distinct().Count();
                        var normalOk = normalSize.Width == 292.0
                            && normalSize.Height > 220.0
                            && menu.BrandTitleText.Text == "Shima"
                            && menu.StatePillText.Text == "Pill"
                            && menu.ThemeAutoButton.IsChecked == true
                            && menu.AppearanceRow.Visibility == Visibility.Visible
                            && menu.ShelfSection.Visibility == Visibility.Visible
                            && menu.Backdrop.Data is not null
                            && glyphs.Count == 8
                            && uniqueGlyphs == glyphs.Count;

                        // 切到极简模式：关闭中转站、切灵动点模式与深色外观
                        cfg.MediaEnabled = false;
                        cfg.ShelfEnabled = false;
                        cfg.DotMode = true;
                        cfg.SurfaceTheme = SurfaceThemeMode.Dark;
                        agyOn = false;
                        bridge.NotifyChanged();
                        var minimalSize = menu.PrepareForRenderTest();
                        FlushDispatcher(DispatcherPriority.Loaded);

                        var minimalOk = menu.StatePillText.Text == "Dot"
                            && menu.ThemeDarkButton.IsChecked == true
                            && menu.ShelfSection.Visibility == Visibility.Collapsed
                            && minimalSize.Height < normalSize.Height - 20.0;

                        // 双语切换冒烟：切到中文后实时刷新托盘文案与状态徽章，再恢复英文
                        var zhTrayOk = false;
                        try
                        {
                            Loc.SetLanguage(UiLanguage.Zh);
                            FlushDispatcher(DispatcherPriority.Loaded);
                            var zhDot = menu.StatePillText.Text == "灵动点"
                                && menu.ExitButtonLabel.Text == "退出 Shima";
                            cfg.DotMode = false;
                            bridge.NotifyChanged();
                            FlushDispatcher(DispatcherPriority.Loaded);
                            var zhPill = menu.StatePillText.Text == "胶囊态";
                            zhTrayOk = zhDot && zhPill;
                        }
                        finally
                        {
                            Loc.SetLanguage(UiLanguage.En);
                            FlushDispatcher(DispatcherPriority.Loaded);
                        }

                        results.Add((
                            "TrayMenuWindow STA 冒烟：G3 轮廓完整、8 枚图标零重复、三态外观与极简折叠及 En↔Zh 实时同步",
                            normalOk && minimalOk && zhTrayOk,
                            $"normal={normalSize}(brand='{menu.BrandTitleText.Text}',pill='{menu.StatePillText.Text}',glyphs={glyphs.Count}/{uniqueGlyphs}), minimal={minimalSize}(dark={menu.ThemeDarkButton.IsChecked},shelfVis={menu.ShelfSection.Visibility}), zh={zhTrayOk}"));
                    }
                    finally
                    {
                        menu.CloseMenu();
                    }
                }

                // (b) SettingsWindow 5 标签切换、功能模块过滤、SegRoot 非零宽度与音乐模块关闭联动
                {
                    var cfg = CreateSampleConfig(mediaEnabled: true, shelfEnabled: true, dotMode: false);
                    cfg.LyricTranslation = LyricTranslationMode.Both;
                    var bridge = CreateSampleBridge(cfg, agyEnabled: true, autoStart: true, startMenu: true);
                    var win = new SettingsWindow(bridge);
                    try
                    {
                        // 检查左侧 6 导航图标零重复（含 About）
                        var navGlyphs = new[]
                        {
                            win.NavGeneral.Tag as string ?? "",
                            win.NavModules.Tag as string ?? "",
                            win.NavMusic.Tag as string ?? "",
                            win.NavWeather.Tag as string ?? "",
                            win.NavHotkeys.Tag as string ?? "",
                            win.NavAbout.Tag as string ?? "",
                        };
                        var navUniqueOk = navGlyphs.All(g => g.Length == 1) && navGlyphs.Distinct().Count() == 6;

                        var allTabsOk = true;
                        var modulesProviderCount = -1;
                        var segIndicatorW = 0.0;
                        var segIndicatorH = 0.0;
                        var switchesVisualOk = true;

                        static bool IsSwitchVisually(CheckBox box, bool expectedOn)
                        {
                            box.ApplyTemplate();
                            if (box.Template?.FindName("Track", box) is not Border track
                                || box.Template.FindName("Knob", box) is not Border knob
                                || track.Background is not SolidColorBrush bg)
                            {
                                return false;
                            }

                            return expectedOn
                                ? bg.Color.A >= 0xE0 && knob.HorizontalAlignment == HorizontalAlignment.Right
                                : bg.Color.A <= 0x50 && knob.HorizontalAlignment == HorizontalAlignment.Left;
                        }

                        for (var t = 0; t < 6; t++)
                        {
                            win.SelectTabForTest(t);
                            FlushDispatcher(DispatcherPriority.Loaded);
                            win.SelectTabForTest(t);

                            if (win.ActiveTabIndex != t || win.Backdrop.Data is null || win.ContentShell.Clip is null)
                                allTabsOk = false;

                            if (t == 0)
                            {
                                switchesVisualOk &= IsSwitchVisually(win.DotModeBox, expectedOn: false)
                                    && IsSwitchVisually(win.AutoStartBox, expectedOn: true)
                                    && IsSwitchVisually(win.StartMenuBox, expectedOn: true);
                            }
                            else if (t == 1)
                            {
                                modulesProviderCount = win.ProviderList.Children.Count;
                                switchesVisualOk &= IsSwitchVisually(win.MediaEnabledBox, expectedOn: true)
                                    && IsSwitchVisually(win.AgyQuotaBox, expectedOn: true);
                            }
                            else if (t == 2)
                            {
                                switchesVisualOk &= IsSwitchVisually(win.PulseBox, expectedOn: true)
                                    && IsSwitchVisually(win.LyricsBox, expectedOn: true);
                                var indicator = win.SegRoot.Children.OfType<Border>().FirstOrDefault();
                                if (indicator is not null)
                                {
                                    segIndicatorW = indicator.Width;
                                    segIndicatorH = indicator.Height;
                                }
                            }
                            else if (t == 3)
                            {
                                switchesVisualOk &= IsSwitchVisually(win.WeatherBox, expectedOn: true);
                            }
                        }

                        // 验证关闭 MediaEnabled 后 Page 3 横幅可见且子控件置灰禁用
                        cfg.MediaEnabled = false;
                        bridge.NotifyChanged();
                        win.SelectTabForTest(2);
                        FlushDispatcher(DispatcherPriority.Loaded);
                        var mediaDisabledUiOk = win.MediaDisabledBanner.Visibility == Visibility.Visible
                            && !win.MusicControlsPanel.IsEnabled
                            && win.MusicControlsPanel.Opacity < 0.6;

                        // 双语切换冒烟：切到中文验证标题、导航与双分段指示条重算，再恢复英文
                        var zhSettingsOk = false;
                        var langIndW = 0.0;
                        try
                        {
                            Loc.SetLanguage(UiLanguage.Zh);
                            FlushDispatcher(DispatcherPriority.Loaded);
                            win.SelectTabForTest(0);
                            FlushDispatcher(DispatcherPriority.Loaded);
                            win.SelectTabForTest(0);
                            langIndW = win.LangSegRoot.Children.OfType<Border>().FirstOrDefault()?.Width ?? 0.0;
                            win.SelectTabForTest(2);
                            FlushDispatcher(DispatcherPriority.Loaded);
                            win.SelectTabForTest(2);
                            var zhSegW = win.SegRoot.Children.OfType<Border>().FirstOrDefault()?.Width ?? 0.0;
                            zhSettingsOk = win.Title == "Shima 设置"
                                && (win.NavGeneral.Content as string) == "通用与外观"
                                && langIndW > 20.0
                                && zhSegW > 40.0;
                        }
                        finally
                        {
                            Loc.SetLanguage(UiLanguage.En);
                            FlushDispatcher(DispatcherPriority.Loaded);
                        }

                        results.Add((
                            "SettingsWindow STA 冒烟：6 页切换正常、导航图标零重复、胶囊开关 ON/OFF 视觉准确、系统提醒排除核心模块、SegRoot/LangSegRoot 白胶囊宽度>0 且 En↔Zh 联动生效",
                            navUniqueOk && allTabsOk && switchesVisualOk && modulesProviderCount == 4 && segIndicatorW > 40.0 && segIndicatorH > 16.0 && mediaDisabledUiOk && zhSettingsOk,
                            $"navUnique={navUniqueOk}, tabs={allTabsOk}, switchesVis={switchesVisualOk}, sysProviders={modulesProviderCount}, seg=({segIndicatorW:F1}x{segIndicatorH:F1}), langW={langIndW:F1}, mediaOffUi={mediaDisabledUiOk}, zh={zhSettingsOk}"));
                    }
                    finally
                    {
                        win.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                results.Add(("STA UI 冒烟校验无异常", false, ex.ToString()));
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(30_000))
            results.Add(("STA UI 冒烟在 30s 内完成", false, "STA 线程超时"));

        return results;
    }

    private static AppConfig CreateSampleConfig(bool mediaEnabled, bool shelfEnabled, bool dotMode)
    {
        return new AppConfig
        {
            DotMode = dotMode,
            MediaEnabled = mediaEnabled,
            AirPodsEnabled = true,
            ShelfEnabled = shelfEnabled,
            PulseEnabled = true,
            AirPodsEarDetection = true,
            LyricsEnabled = true,
            LyricTranslation = LyricTranslationMode.Both,
            LyricOffsetMs = 0,
            WeatherEnabled = true,
        };
    }

    private static SettingsBridge CreateSampleBridge(
        AppConfig cfg,
        bool agyEnabled,
        bool autoStart,
        bool startMenu,
        Func<string, bool>? getProvider = null)
    {
        var providerStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["power"] = true,
            ["volume"] = true,
            ["usb"] = true,
            ["network"] = true,
            ["clipboard"] = cfg.ShelfEnabled,
            ["agy-quota"] = agyEnabled,
        };

        var bridge = new SettingsBridge
        {
            Config = cfg,
            ToggleExpanded = () => { },
            Exit = () => { },
            ResetPosition = () => { },
            OpenClipboardShelf = () => { },
            OpenFilesShelf = () => { },
            SetDotMode = v => cfg.DotMode = v,
            SetMedia = v => cfg.MediaEnabled = v,
            SetAirPodsEnabled = v => cfg.AirPodsEnabled = v,
            SetShelfEnabled = v => cfg.ShelfEnabled = v,
            IsProviderEnabled = getProvider ?? (id => providerStates.TryGetValue(id, out var on) ? on : true),
            SetProviderEnabled = (id, v) => providerStates[id] = v,
            SetPulse = v => cfg.PulseEnabled = v,
            SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
            SetLyrics = v => cfg.LyricsEnabled = v,
            SetLyricTranslation = v => cfg.LyricTranslation = v,
            SetLyricOffset = v => cfg.LyricOffsetMs = v,
            SetWeather = v => cfg.WeatherEnabled = v,
            SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
            SetPhira = _ => { },
            HotkeyLabel = k => k == HotkeyKind.Expand ? "Ctrl+Shift+Space" : "Ctrl+Shift+D",
            SetHotkey = (_, spec) => spec,
            SubscribeHotkeyFired = _ => { },
            UnsubscribeHotkeyFired = _ => { },
            SetAutoStart = _ => true,
            AutoStartEnabled = () => autoStart,
            SetStartMenu = _ => true,
            StartMenuRegistered = () => startMenu,
            OpenConfigFolder = () => { },
            Providers =
            [
                new ProviderToggle("power", "电源", v => providerStates["power"] = v),
                new ProviderToggle("volume", "音量", v => providerStates["volume"] = v),
                new ProviderToggle("usb", "U 盘插拔", v => providerStates["usb"] = v),
                new ProviderToggle("network", "网络状态", v => providerStates["network"] = v),
                new ProviderToggle("clipboard", "剪贴板 / 截图", v => providerStates["clipboard"] = v),
                new ProviderToggle("agy-quota", "AGY 额度", v => providerStates["agy-quota"] = v),
            ],
        };
        return bridge;
    }

    private static List<string> CollectVisiblePuaGlyphs(DependencyObject root)
    {
        var list = new List<string>();
        Walk(root, list);
        return list;

        static void Walk(DependencyObject node, List<string> sink)
        {
            if (node is UIElement ue && ue.Visibility != Visibility.Visible)
                return;

            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            {
                if (tb.Text.Length == 1 && tb.Text[0] is >= '\uE000' and <= '\uF8FF')
                    sink.Add(tb.Text);
            }

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                Walk(VisualTreeHelper.GetChild(node, i), sink);
        }
    }

    private static (bool Ok, string Info) RenderElementToPng(
        FrameworkElement element,
        string outputPath,
        double elemW,
        double elemH,
        double pad,
        double scale)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        element.Measure(new Size(elemW, elemH));
        element.Arrange(new Rect(0, 0, elemW, elemH));
        element.UpdateLayout();

        var elemPxW = Math.Max(1, (int)Math.Ceiling(elemW * scale));
        var elemPxH = Math.Max(1, (int)Math.Ceiling(elemH * scale));
        var elemRtb = new RenderTargetBitmap(elemPxW, elemPxH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        elemRtb.Render(element);
        elemRtb.Freeze();

        // Programmatic anti-solid-color check directly on the rendered element pixels
        var rawStride = elemPxW * 4;
        var rawPixels = new byte[rawStride * elemPxH];
        elemRtb.CopyPixels(rawPixels, rawStride, 0);

        var distinctColors = new HashSet<uint>();
        double sumLuma = 0;
        double sumLumaSq = 0;
        var opaqueCount = 0;

        for (var y = 0; y < elemPxH; y += 2)
        {
            var rowOff = y * rawStride;
            for (var x = 0; x < elemPxW; x += 2)
            {
                var p = rowOff + (x * 4);
                var a = rawPixels[p + 3];
                if (a < 20) continue;
                var b = rawPixels[p];
                var g = rawPixels[p + 1];
                var r = rawPixels[p + 2];
                var rgb = ((uint)(r >> 2) << 12) | ((uint)(g >> 2) << 6) | (uint)(b >> 2);
                distinctColors.Add(rgb);
                var luma = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                sumLuma += luma;
                sumLumaSq += luma * luma;
                opaqueCount++;
            }
        }

        var mean = opaqueCount > 0 ? sumLuma / opaqueCount : 0;
        var variance = opaqueCount > 0 ? Math.Max(0.0, (sumLumaSq / opaqueCount) - (mean * mean)) : 0;
        var stdDev = Math.Sqrt(variance);

        // Composite onto a clean mid-dark slate backdrop so squircle outline, 1px stroke, and shadow are crisp
        var outW = elemW + (pad * 2);
        var outH = elemH + (pad * 2);
        var outPxW = Math.Max(1, (int)Math.Ceiling(outW * scale));
        var outPxH = Math.Max(1, (int)Math.Ceiling(outH * scale));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new LinearGradientBrush(
                Color.FromRgb(0x28, 0x30, 0x42),
                Color.FromRgb(0x18, 0x1D, 0x2A),
                new Point(0, 0),
                new Point(1, 1));
            dc.DrawRectangle(bg, null, new Rect(0, 0, outW, outH));
            dc.DrawImage(elemRtb, new Rect(pad, pad, elemW, elemH));
        }

        var outRtb = new RenderTargetBitmap(outPxW, outPxH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        outRtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(outRtb));
        using (var fs = File.Create(outputPath))
            encoder.Save(fs);

        var bytes = new FileInfo(outputPath).Length;
        var ok = bytes > 4096 && opaqueCount > 1000 && distinctColors.Count >= 30 && stdDev >= 10.0;
        var info = $"{outputPath} ({outPxW}x{outPxH}, {bytes}B, opaque={opaqueCount}, colors={distinctColors.Count}, lumaStdDev={stdDev:F2})";
        return (ok, info);
    }

    private static void FlushDispatcher(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void EnsureWpfApplication()
    {
        if (Application.Current is null)
        {
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
            };
            app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
        else
        {
            Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
    }
}
