using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Core;
using Shima.Settings;

namespace Shima.Tests;

/// <summary>
/// 快捷键「右键双击灵动岛」特殊键端到端回归测试：
/// 1. Hotkey 解析与中英展示（规范化 IslandRightDoubleClick token、兼容别名、不破坏键盘 TryParse）；
/// 2. MouseRightDoubleClickDetector 纯状态机（FirstClick / DoubleClick / CooldownSuppressed / SingleOnly）；
/// 3. 真实 IslandWindow 右键单/双击交互：
///    - 未绑定时单次右键 0ms 立刻呼出/收起工具栏；
///    - 绑定后快速右键双击灵动岛零工具栏闪烁直达目标动作并触发 HotkeyFired；
///    - 绑定后单次右键 240ms 延后照常打开工具栏；慢速双击（工具栏刚弹即收到第 2 击）自动收回工具栏并触发目标动作；
///    - 三连击冷却期不误弹工具栏、冲突拦截、左键/重置立即撤防；
/// 4. 真实 SettingsWindow 特殊键交互（未选框提示、点选框后一键填入、冲突友好提示、中英切换显示、配置往返与零污染）；
/// 可选导出 2x 截图验证设置页视觉排布。
/// </summary>
public sealed class MouseRightDoubleClickHotkeyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(MouseRightDoubleClickHotkeyTests), () => Run(), output);

    public static bool Run(string? shotPath = null)
    {
        Console.WriteLine("=== 快捷键「右键双击灵动岛」特殊键回归测试 ===");

        var passed = 0;
        var failed = 0;
        var results = new List<(string Name, bool Ok, string Detail)>();

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                passed++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                failed++;
                Console.WriteLine($"  ✗ {name} — {detail}");
            }
        }

        // 1. Hotkey 解析与本地化显示
        {
            var prevLang = Loc.Current;
            try
            {
                var okCanonical = Hotkey.TryParseSpecial("IslandRightDoubleClick", out var c1) && c1 == Hotkey.IslandRightDoubleClickToken;
                var okAlias = Hotkey.TryParseSpecial("右键双击灵动岛", out var c2) && c2 == Hotkey.IslandRightDoubleClickToken
                    && Hotkey.TryParseSpecial("右键双击", out var c3) && c3 == Hotkey.IslandRightDoubleClickToken
                    && Hotkey.TryParseSpecial("Double Right-Click Island", out var c4) && c4 == Hotkey.IslandRightDoubleClickToken;
                var kbRejectsSpecial = !Hotkey.TryParse(Hotkey.IslandRightDoubleClickToken, out _, out _, out _);
                var kbStillWorks = Hotkey.TryParse("Ctrl+Alt+I", out _, out _, out var kbLbl) && kbLbl == "Ctrl+Alt+I";

                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var zhDisplay = Hotkey.FormatDisplay(Hotkey.IslandRightDoubleClickToken);
                Loc.SetLanguage(UiLanguage.En, notify: false);
                var enDisplay = Hotkey.FormatDisplay(Hotkey.IslandRightDoubleClickToken);

                Check(
                    "Hotkey「右键双击灵动岛」规范解析、双语展示且不破坏键盘 TryParse 契约",
                    okCanonical && okAlias && kbRejectsSpecial && kbStillWorks
                    && zhDisplay == "右键双击灵动岛" && enDisplay == "Double Right-Click Island",
                    $"canonical={okCanonical}, alias={okAlias}, kbRejects={kbRejectsSpecial}, kb={kbStillWorks}, zh='{zhDisplay}', en='{enDisplay}'");
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
            }
        }

        // 2. MouseRightDoubleClickDetector 纯状态机
        {
            var det = new MouseRightDoubleClickDetector();

            // 正常双击 (间隔 180ms, 位移 3px)
            det.OnButtonDown(1000, 500, 300);
            var up1 = det.OnButtonUp(1040, 501, 300, 500, 18, 18);
            det.OnButtonDown(1180, 503, 302);
            var up2 = det.OnButtonUp(1220, 503, 302, 500, 18, 18);

            // 三连击防抖（80ms 后第 3 击返回 CooldownSuppressed，既不双触也不弹工具栏）
            det.OnButtonDown(1280, 503, 302);
            var up3 = det.OnButtonUp(1300, 503, 302, 500, 18, 18);

            // 超过系统双击时间窗口（600ms）视为新的 FirstClick
            det.Reset();
            det.OnButtonDown(2000, 100, 100);
            _ = det.OnButtonUp(2030, 100, 100, 400, 18, 18);
            det.OnButtonDown(2600, 100, 100);
            var slowUp = det.OnButtonUp(2630, 100, 100, 400, 18, 18);

            // 右键拖拽手势（按下到抬起移动 45px）返回 SingleOnly
            det.Reset();
            det.OnButtonDown(3000, 100, 100);
            _ = det.OnButtonUp(3030, 100, 100, 500, 18, 18);
            det.OnButtonDown(3150, 100, 100);
            var dragUp = det.OnButtonUp(3200, 145, 100, 500, 18, 18);

            // 长按 >350ms 返回 SingleOnly（保留普通右键单点体验）
            det.Reset();
            det.OnButtonDown(4000, 100, 100);
            _ = det.OnButtonUp(4030, 100, 100, 500, 18, 18);
            det.OnButtonDown(4150, 100, 100);
            var holdUp = det.OnButtonUp(4600, 100, 100, 500, 18, 18);

            Check(
                "MouseRightDoubleClickDetector 精准区分 FirstClick / DoubleClick / CooldownSuppressed / SingleOnly",
                up1 == RightClickOutcome.FirstClick
                && up2 == RightClickOutcome.DoubleClick
                && up3 == RightClickOutcome.CooldownSuppressed
                && slowUp == RightClickOutcome.FirstClick
                && dragUp == RightClickOutcome.SingleOnly
                && holdUp == RightClickOutcome.SingleOnly,
                $"up1={up1}, up2={up2}, up3={up3}, slow={slowUp}, drag={dragUp}, hold={holdUp}");
        }

        // 3 & 4. STA 实窗全链路（IslandWindow 岛体右键单/双击 + SettingsWindow 特殊键 UI）
        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                RunStaCases(results, shotPath);
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        if (staEx is not null)
        {
            Check("STA 实窗测试无未捕获异常", false, staEx.ToString());
        }
        else
        {
            foreach (var (name, ok, detail) in results)
                Check(name, ok, detail);
        }

        Console.WriteLine($"右键双击灵动岛快捷键专项：{passed}/{passed + failed} 通过");
        return failed == 0;
    }

    private static void RunStaCases(List<(string Name, bool Ok, string Detail)> results, string? shotPath)
    {
        EnsureWpfApplication();
        var prevLang = Loc.Current;
        var tempDir = Path.Combine(Path.GetTempPath(), $"shima-rdbl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempCfgPath = Path.Combine(tempDir, "config.json");

        IslandWindow? island = null;
        SettingsWindow? settings = null;

        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);

            island = new IslandWindow
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
            };
            island.BindViews([new IslandView("\uE823", "时钟", "clock", () => null)]);
            island.Show();
            FlushUi();

            // 3a. 未绑定时单次右键灵动岛 0ms 立刻开/关工具栏，绝不启延时计时器
            var unboundNoPending = !island.HasIslandRightDoubleClickBinding;
            island.SimulateIslandRightClickForTest(true, 100, 440, 20);
            _ = island.SimulateIslandRightClickForTest(false, 120, 440, 20);
            var unboundOpenedInstant = island.IsToolbarOpenForTest && !island.IsPendingRightClickToolbarForTest;
            island.SimulateIslandRightClickForTest(true, 200, 440, 20);
            _ = island.SimulateIslandRightClickForTest(false, 220, 440, 20);
            var unboundClosedInstant = !island.IsToolbarOpenForTest;

            // 3b. 绑定到 Dot（灵动点模式）后：快速双击零工具栏闪烁、直接切灵动点并触发 HotkeyFired
            var firedKinds = new List<HotkeyKind>();
            island.HotkeyFired += k => firedKinds.Add(k);

            var bound = island.TrySetHotkey(HotkeyKind.Dot, Hotkey.IslandRightDoubleClickToken);
            var conflictResult = island.TrySetHotkey(HotkeyKind.Expand, Hotkey.IslandRightDoubleClickToken);

            island.SimulateIslandRightClickForTest(true, 1000, 440, 20);
            var c1 = island.SimulateIslandRightClickForTest(false, 1030, 440, 20);
            var pendingAfterFirst = island.IsPendingRightClickToolbarForTest && !island.IsToolbarOpenForTest;

            island.SimulateIslandRightClickForTest(true, 1170, 442, 21);
            var c2 = island.SimulateIslandRightClickForTest(false, 1200, 442, 21);
            var dotAfterDbl = island.IsDotModeForTest && !island.IsToolbarOpenForTest && !island.IsPendingRightClickToolbarForTest;

            // 三连击冷却期（80ms 后第 3 击）既不双触也不弹工具栏
            island.SimulateIslandRightClickForTest(true, 1260, 442, 21);
            var c3 = island.SimulateIslandRightClickForTest(false, 1280, 442, 21);
            var tripleSafe = !c3 && island.IsDotModeForTest && !island.IsToolbarOpenForTest && !island.IsPendingRightClickToolbarForTest;

            // 3c. 单次右键延时到期 -> 照常打开工具栏；慢速第 2 击（310ms，仍在系统 500ms 窗口内）自动关工具栏并切回非灵动点
            island.SimulateIslandRightClickForTest(true, 2000, 440, 20);
            _ = island.SimulateIslandRightClickForTest(false, 2030, 440, 20);
            island.FlushPendingRightClickToolbarForTest();
            var singleOpenedToolbar = island.IsToolbarOpenForTest;

            island.SimulateIslandRightClickForTest(true, 2310, 441, 20);
            var slowDbl = island.SimulateIslandRightClickForTest(false, 2340, 441, 20);
            var slowDblClosedToolbarAndToggled = slowDbl && !island.IsToolbarOpenForTest && !island.IsDotModeForTest;

            // 3d. 清除绑定后立即恢复 0ms 单次右键
            var cleared = island.TrySetHotkey(HotkeyKind.Dot, string.Empty);
            var backToUnbound = !island.HasIslandRightDoubleClickBinding && !island.IsPendingRightClickToolbarForTest;

            results.Add((
                "IslandWindow 右键单/双击仲裁（未绑 0ms、绑定零闪烁双击、单点弹工具栏、慢双击回滚工具栏、三连击防抖与冲突拦截）",
                unboundNoPending
                && unboundOpenedInstant
                && unboundClosedInstant
                && bound == Hotkey.IslandRightDoubleClickToken
                && conflictResult is null
                && !c1 && pendingAfterFirst
                && c2 && dotAfterDbl
                && tripleSafe
                && singleOpenedToolbar
                && slowDblClosedToolbarAndToggled
                && firedKinds.Count == 2 && firedKinds[0] == HotkeyKind.Dot && firedKinds[1] == HotkeyKind.Dot
                && cleared == string.Empty
                && backToUnbound,
                $"unbound={unboundOpenedInstant}/{unboundClosedInstant}, bound='{bound}', conflict='{conflictResult}', pend={pendingAfterFirst}, dbl={c2}/{dotAfterDbl}, triple={tripleSafe}, singleTb={singleOpenedToolbar}, slowDbl={slowDblClosedToolbarAndToggled}, fired={firedKinds.Count}, back={backToUnbound}"));

            // 4. SettingsWindow 特殊键交互、冲突提示、中英切换与持久化往返
            var cfg = new AppConfig
            {
                Language = UiLanguage.Zh,
                PersistencePathOverride = tempCfgPath,
            };
            var liveIsland = island;
            var bridge = new SettingsBridge
            {
                Config = cfg,
                ToggleExpanded = () => { },
                Exit = () => { },
                SetDotMode = v => cfg.DotMode = v,
                SetPulse = v => cfg.PulseEnabled = v,
                SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
                SetLyrics = v => cfg.LyricsEnabled = v,
                SetLyricTranslation = v => cfg.LyricTranslation = v,
                SetLyricOffset = v => cfg.LyricOffsetMs = v,
                SetWeather = v => cfg.WeatherEnabled = v,
                SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
                HotkeyLabel = k => liveIsland.HotkeyLabel(k),
                SetHotkey = (k, text) => liveIsland.TrySetHotkey(k, text),
                SubscribeHotkeyFired = h => liveIsland.HotkeyFired += h,
                UnsubscribeHotkeyFired = h => liveIsland.HotkeyFired -= h,
                SetAutoStart = _ => true,
                AutoStartEnabled = () => false,
                SetStartMenu = _ => true,
                StartMenuRegistered = () => false,
                OpenConfigFolder = () => { },
                TryResetSection = section =>
                {
                    if (section == SettingsSection.Hotkeys)
                    {
                        liveIsland.ResetHotkeysToDefault();
                        cfg.ResetSection(SettingsSection.Hotkeys);
                        return cfg.TrySave(out _);
                    }
                    return true;
                },
                Providers = [],
            };

            settings = new SettingsWindow(bridge)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
            };
            settings.Show();
            settings.SelectTabForTest(1); // 功能页
            settings.HotkeysDrawer.IsExpanded = true;
            FlushUi();

            // 未点选输入框直接点「右键双击灵动岛」特殊键 -> 给出明确提示
            settings.TriggerRightDoubleClickSpecialButtonForTest();
            FlushUi();
            var selectFirstHint = settings.GetHotkeySpecialHintTextForTest();

            // 点选「暂隐 / 显示灵动岛」后点「右键双击灵动岛」特殊键 -> 立即填入并持久化规范 token
            settings.SelectHotkeyFieldForTest(HotkeyKind.Hide);
            settings.TriggerRightDoubleClickSpecialButtonForTest();
            FlushUi();
            var zhBox = settings.GetHotkeyBoxTextForTest(HotkeyKind.Hide);
            var zhAwaiting = settings.GetHotkeyStatusTextForTest(HotkeyKind.Hide);
            var savedCanonical = cfg.GetHotkey(HotkeyKind.Hide);

            // 磁盘重读验证持久化
            var reloaded = AppConfig.LoadFromFile(tempCfgPath);
            var diskCanonical = reloaded.GetHotkey(HotkeyKind.Hide);

            // 点选「展开 / 收起」再点「右键双击灵动岛」-> 显示明确占用提示
            settings.SelectHotkeyFieldForTest(HotkeyKind.Expand);
            settings.TriggerRightDoubleClickSpecialButtonForTest();
            FlushUi();
            var conflictStatus = settings.GetHotkeyStatusTextForTest(HotkeyKind.Expand);

            // 切英文 -> 输入框自动刷新为 "Double Right-Click Island"
            Loc.SetLanguage(UiLanguage.En, notify: true);
            FlushUi();
            var enBox = settings.GetHotkeyBoxTextForTest(HotkeyKind.Hide);

            // 可选 2x 截图导出（切回中文展开态展示给人工/目视验收）
            if (!string.IsNullOrWhiteSpace(shotPath))
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: true);
                settings.SelectHotkeyFieldForTest(HotkeyKind.Hide);
                settings.HotkeysDrawer.IsExpanded = true;
                settings.UpdateLayout();
                FlushUi();
                SaveElementPng2x(settings.HotkeysDrawer, shotPath);
            }

            // 重置全部快捷键 -> 清空配置并释放绑定
            bridge.ApplyResetSection(SettingsSection.Hotkeys);
            FlushUi();
            var cleanAfterReset = !island.HasIslandRightDoubleClickBinding
                && cfg.GetHotkey(HotkeyKind.Hide) is null;

            results.Add((
                "SettingsWindow「右键双击灵动岛」特殊键填入、未选框提示、冲突提示、中英同步与配置往返",
                selectFirstHint.Contains("请先点选", StringComparison.Ordinal)
                && zhBox == "右键双击灵动岛"
                && zhAwaiting.Contains("右键双击一下灵动岛", StringComparison.Ordinal)
                && savedCanonical == Hotkey.IslandRightDoubleClickToken
                && diskCanonical == Hotkey.IslandRightDoubleClickToken
                && conflictStatus.Contains("暂隐 / 显示灵动岛", StringComparison.Ordinal)
                && enBox == "Double Right-Click Island"
                && cleanAfterReset,
                $"hint='{selectFirstHint}', zhBox='{zhBox}', await='{zhAwaiting}', saved='{savedCanonical}', disk='{diskCanonical}', conflict='{conflictStatus}', enBox='{enBox}', clean={cleanAfterReset}"));
        }
        finally
        {
            try { settings?.Close(); } catch { }
            try { island?.Close(); } catch { }
            Loc.SetLanguage(prevLang, notify: false);
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch { }
        }
    }

    private static void SaveElementPng2x(FrameworkElement element, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var w = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * 2.0));
        var h = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * 2.0));
        var rtb = new RenderTargetBitmap(w, h, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEC)), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        rtb.Render(dv);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        encoder.Save(fs);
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

    private static void FlushUi()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
    }
}
