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
/// 回归测试与 2× 真窗口视觉验收：
/// 1) 整点报时无时钟图标 + 中英文统一英文 12 小时制（8:00 PM / 12:00 AM）；
/// 2) U 盘接入/弹出右侧胶囊（[图标] E: in / E: out，蓝/绿主题色，中英文统一英文）；
/// 3) Wi-Fi 连接/断开 W2 琉璃波纹胶囊（120fps 扫光与逐弧/红杠动效、完播 0% 空闲 CPU、减动效即时定格与暗/亮双岛适配）。
/// </summary>
public sealed class RightSplitAlertsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(RightSplitAlertsTests), () => Run(), output);

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 右侧整点 12h / U 盘 in-out / Wi-Fi W2 琉璃波纹胶囊自检 ===");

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

        // 1. 纯格式单测：整点 12 小时英文格式在 EN / ZH 均保持一致
        var prevLang = Loc.Current;
        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var h0 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 0, 0, 0));
            var h8 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 8, 0, 0));
            var h12 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 12, 0, 0));
            var h15 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 15, 0, 0));
            var h20 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 20, 0, 0));
            var h23 = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 23, 0, 0));

            Loc.SetLanguage(UiLanguage.En, notify: false);
            var h20En = IslandWindow.FormatTopOfHourBannerText(new DateTime(2026, 12, 27, 20, 0, 0));

            Check(
                "整点 12 小时制格式化：00/08/12/15/20/23 点均输出统一英文 AM/PM",
                h0 == "12:00 AM"
                && h8 == "8:00 AM"
                && h12 == "12:00 PM"
                && h15 == "3:00 PM"
                && h20 == "8:00 PM"
                && h23 == "11:00 PM"
                && h20En == "8:00 PM",
                $"h0={h0}, h8={h8}, h12={h12}, h15={h15}, h20={h20}, h23={h23}");
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
        }

        // 2. WifiLiquidSignalView 渲染器独立单元自检
        RunRendererUnitTests(Check);

        // 3. IslandWindow STA 集成测试 + 可选 2× 视觉截图导出
        RunIslandIntegrationTests(Check, shotDir);

        Console.WriteLine($"  汇总：{pass}/{pass + fail} 通过");
        return fail == 0;
    }

    private static void RunRendererUnitTests(Action<string, bool, string> check)
    {
        var ok = RunSta(() =>
        {
            var view = new WifiLiquidSignalView();

            var connW = WifiLiquidSignalView.MeasureBubbleWidth(WifiLiquidMode.Connected, 1.0);
            var discW = WifiLiquidSignalView.MeasureBubbleWidth(WifiLiquidMode.Disconnected, 1.0);
            check(
                "W2 胶囊宽度测算：Wi-Fi 与 No Wi-Fi 处于合理区间且 No Wi-Fi 更宽",
                connW >= WifiLiquidSignalView.MinBubbleWidth
                && discW > connW
                && discW <= WifiLiquidSignalView.MaxBubbleWidth,
                $"connW={connW}, discW={discW}");

            view.Trigger(WifiLiquidMode.Connected);
            var startedAnim = view.IsAnimating && view.LabelText == "Wi-Fi" && view.ElapsedSeconds == 0.0;
            for (var i = 0; i < 40; i++) view.Step(0.016);
            var midAnim = view.IsAnimating && view.ElapsedSeconds > 0.5 && view.ElapsedSeconds < WifiLiquidSignalView.AnimationDurationSeconds;
            for (var i = 0; i < 50; i++) view.Step(0.016);
            var settled = !view.IsAnimating && Math.Abs(view.ElapsedSeconds - WifiLiquidSignalView.AnimationDurationSeconds) < 0.001;

            check(
                "W2 动效生命周期：触发后 120fps 推进，1.12s 完播自动停渲实现 0% 空闲 CPU",
                startedAnim && midAnim && settled,
                $"started={startedAnim}, mid={midAnim}, settled={settled}, t={view.ElapsedSeconds:F3}");

            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            try
            {
                MotionPreferences.ReducedMotionOverrideForTest = true;
                view.Trigger(WifiLiquidMode.Disconnected);
                var reducedImmediate = !view.IsAnimating
                    && view.LabelText == "No Wi-Fi"
                    && Math.Abs(view.ElapsedSeconds - WifiLiquidSignalView.AnimationDurationSeconds) < 0.001;
                check(
                    "W2 减少动态效果守卫：开启后直接定格终态且不请求帧循环",
                    reducedImmediate,
                    $"anim={view.IsAnimating}, label={view.LabelText}, t={view.ElapsedSeconds:F3}");
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
            }

            view.SetLightMix(1.0);
            var lightOn = view.IsLightSurface;
            view.Reset();
            var resetClean = view.Mode == WifiLiquidMode.None && !view.IsAnimating && view.ElapsedSeconds == 0.0;
            check(
                "W2 亮/暗主题切换与 Reset 彻底归零",
                lightOn && resetClean,
                $"light={lightOn}, reset={resetClean}");

            return true;
        });

        if (!ok)
            check("WifiLiquidSignalView STA 单元测试环境", false, "STA 线程执行异常");
    }

    private static void RunIslandIntegrationTests(Action<string, bool, string> check, string? shotDir)
    {
        var ok = RunSta(() =>
        {
            var prevLang = Loc.Current;
            var win = new IslandWindow();
            try
            {
                win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                win.SetDotMode(false);
                win.Show();
                FlushUi(DispatcherPriority.Loaded);

                var music = MakeMediaActivity("Starlight", "Muse");

                // (1) 中文界面下整点报时：无时钟图标、统一输出 "8:00 PM"
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                win.SetActivitySetForTest(new ActivitySet(music, null));
                StepUntilSettled(win, 180);

                win.TriggerClockTopOfHourForTest(new DateTime(2026, 12, 27, 20, 0, 0));
                StepUntilSettled(win, 180);
                var chimeOk = win.IsMilestoneBannerActive
                    && win.MilestoneBannerText == "8:00 PM"
                    && win.MilestoneSplitBannerGlyph.Visibility == Visibility.Collapsed
                    && win.MilestoneSplitBannerDot.Visibility == Visibility.Collapsed
                    && win.MilestoneSplitBannerHost.Opacity > 0.9
                    && !win.IsRenderHooked;
                check(
                    "中文界面整点报时：无时钟图标，右侧胶囊显示 8:00 PM 且停稳后 0% CPU",
                    chimeOk,
                    $"text='{win.MilestoneBannerText}', glyphVis={win.MilestoneSplitBannerGlyph.Visibility}, dotVis={win.MilestoneSplitBannerDot.Visibility}, op={win.MilestoneSplitBannerHost.Opacity:F2}, hooked={win.IsRenderHooked}");

                win.ExpireMilestoneBannerForTest();
                StepUntilSettled(win, 180);

                // (2) 中文界面下 U 盘接入与弹出：右侧胶囊显示 [U盘图标] E: in / E: out，蓝/绿强调色，不显示纯小圆 SplitGlyph
                var usbIn = UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: true, detail: "Free 28 GB / 64 GB");
                win.SetActivitySetForTest(new ActivitySet(music, usbIn));
                StepUntilSettled(win, 180);
                var usbInColor = (win.TransientSplitPillGlyph.Foreground as SolidColorBrush)?.Color;
                var usbInOk = win.IsTransientSplitPillVisibleForTest
                    && win.TransientSplitPillTextForTest == "E: in"
                    && win.TransientSplitPillGlyphForTest == "\uE88E"
                    && win.SplitGlyph.Opacity < 0.01
                    && win.WifiLiquidPill.Opacity < 0.01
                    && win.CurrentSplitWidth > 60.0
                    && usbInColor == Color.FromRgb(0x60, 0xA5, 0xFA)
                    && !win.IsRenderHooked;
                check(
                    "中文界面 U 盘接入：右侧胶囊显示蓝色图标 + E: in，宽胶囊正常展开且停稳 0% CPU",
                    usbInOk,
                    $"vis={win.IsTransientSplitPillVisibleForTest}, text='{win.TransientSplitPillTextForTest}', w={win.CurrentSplitWidth:F1}, color={usbInColor}, hooked={win.IsRenderHooked}");

                var usbOut = UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: false, detail: null);
                win.SetActivitySetForTest(new ActivitySet(music, usbOut));
                StepUntilSettled(win, 180);
                var usbOutColor = (win.TransientSplitPillGlyph.Foreground as SolidColorBrush)?.Color;
                var usbOutOk = win.IsTransientSplitPillVisibleForTest
                    && win.TransientSplitPillTextForTest == "E: out"
                    && usbOutColor == Color.FromRgb(0x34, 0xC7, 0x59)
                    && !win.IsRenderHooked;
                check(
                    "中文界面 U 盘弹出：右侧胶囊切换为绿色图标 + E: out 且停稳 0% CPU",
                    usbOutOk,
                    $"vis={win.IsTransientSplitPillVisibleForTest}, text='{win.TransientSplitPillTextForTest}', color={usbOutColor}, hooked={win.IsRenderHooked}");

                // 亮岛主题下 USB 颜色自动切高对比深蓝/深绿
                win.SetLightSurfaceForTest(true, immediate: true);
                var usbOutLightColor = (win.TransientSplitPillGlyph.Foreground as SolidColorBrush)?.Color;
                win.SetLightSurfaceForTest(false, immediate: true);
                check(
                    "亮岛主题 U 盘图标自适应深绿高对比色",
                    usbOutLightColor == Color.FromRgb(0x24, 0x8A, 0x3D),
                    $"lightColor={usbOutLightColor}");

                // 撤下 USB 后干净清理回 0% CPU
                win.SetActivitySetForTest(new ActivitySet(music, null));
                StepUntilSettled(win, 180);
                var usbCleared = !win.IsTransientSplitPillVisibleForTest && !win.IsRenderHooked;
                check("U 盘瞬时撤下后胶囊收回且归零", usbCleared, $"vis={win.IsTransientSplitPillVisibleForTest}, hooked={win.IsRenderHooked}");

                // (3) Wi-Fi W2 连接：触发 120fps 扫光动效、胶囊平滑展宽、1.12s 完播后自动摘除渲染钩子
                var wifiOnline = NetworkStatusProvider.BuildTransitionActivity(
                    NetworkConnectivityState.Offline, NetworkConnectivityState.Online, "Home-5G")!;
                win.SetActivitySetForTest(new ActivitySet(music, wifiOnline));
                for (var i = 0; i < 20; i++) win.StepRenderFrameForTest(0.016);
                var wifiConnAnimating = win.IsWifiLiquidPillVisibleForTest
                    && win.WifiLiquidModeForTest == WifiLiquidMode.Connected
                    && win.WifiLiquidLabelForTest == "Wi-Fi"
                    && win.IsWifiLiquidAnimating
                    && win.IsRenderHooked
                    && win.SplitGlyph.Opacity < 0.01
                    && win.TransientSplitPillHost.Opacity < 0.01;

                StepUntilSettled(win, 240);
                var wifiConnSettled = win.IsWifiLiquidPillVisibleForTest
                    && !win.IsWifiLiquidAnimating
                    && !win.IsRenderHooked
                    && win.CurrentSplitWidth >= WifiLiquidSignalView.MinBubbleWidth - 0.5;
                check(
                    "Wi-Fi 连接 W2 琉璃波纹胶囊：120fps 活跃扫光、显示 Wi-Fi，完播后保持显示且 0% 空闲 CPU",
                    wifiConnAnimating && wifiConnSettled,
                    $"anim={wifiConnAnimating}, settled={wifiConnSettled}, w={win.CurrentSplitWidth:F1}, hooked={win.IsRenderHooked}");

                // (4) Wi-Fi W2 断开：切为 No Wi-Fi 并重播反向回撤动效，完播停稳
                var wifiOffline = NetworkStatusProvider.BuildTransitionActivity(
                    NetworkConnectivityState.Online, NetworkConnectivityState.Offline, null)!;
                win.SetActivitySetForTest(new ActivitySet(music, wifiOffline));
                for (var i = 0; i < 16; i++) win.StepRenderFrameForTest(0.016);
                var wifiDiscAnimating = win.IsWifiLiquidPillVisibleForTest
                    && win.WifiLiquidModeForTest == WifiLiquidMode.Disconnected
                    && win.WifiLiquidLabelForTest == "No Wi-Fi"
                    && win.IsWifiLiquidAnimating;

                StepUntilSettled(win, 240);
                var wifiDiscSettled = win.IsWifiLiquidPillVisibleForTest
                    && !win.IsWifiLiquidAnimating
                    && !win.IsRenderHooked
                    && win.CurrentSplitWidth > 80.0;
                check(
                    "Wi-Fi 断开 W2 琉璃波纹胶囊：重播赤红回撤动效、显示 No Wi-Fi，完播停稳 0% CPU",
                    wifiDiscAnimating && wifiDiscSettled,
                    $"anim={wifiDiscAnimating}, settled={wifiDiscSettled}, w={win.CurrentSplitWidth:F1}, hooked={win.IsRenderHooked}");

                // (5) 网络受限（Captive）仍保留原有 32×32 警告圆点不误走 W2
                var wifiCaptive = NetworkStatusProvider.BuildTransitionActivity(
                    NetworkConnectivityState.Online, NetworkConnectivityState.CaptiveOrLocal, "Campus")!;
                win.SetActivitySetForTest(new ActivitySet(music, wifiCaptive));
                StepUntilSettled(win, 180);
                var captiveOrbOk = win.SplitGlyph.Opacity > 0.9
                    && win.SplitGlyph.Text == "\uE7BA"
                    && win.WifiLiquidPill.Opacity < 0.01
                    && Math.Abs(win.CurrentSplitWidth - 32.0) < 0.5;
                check(
                    "网络受限（Captive）保留原 32×32 琥珀警告小圆不误走 W2",
                    captiveOrbOk,
                    $"glyphOp={win.SplitGlyph.Opacity:F2}, w2Op={win.WifiLiquidPill.Opacity:F2}, w={win.CurrentSplitWidth:F1}");

                win.SetActivitySetForTest(new ActivitySet(music, null));
                StepUntilSettled(win, 180);

                // (6) 可选 2× 真窗口视觉验收图
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    var shotOk = ExportVisualShots(win, music, shotDir);
                    check("2× 真窗口接触图导出成功（暗/亮双岛覆盖整点、USB 与 W2 连接/断开）", shotOk, $"dir={shotDir}");
                }

                return true;
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
                win.Close();
            }
        });

        if (!ok)
            check("IslandWindow STA 集成测试环境", false, "STA 线程执行异常");
    }

    private static bool ExportVisualShots(IslandWindow win, IslandActivity music, string shotDir)
    {
        Directory.CreateDirectory(shotDir);
        var rootGrid = (FrameworkElement)win.Content;
        var tiles = new List<(string Label, BitmapSource Bitmap)>();

        void Capture(string fileName, string label, bool lightBackdrop)
        {
            win.StepRenderFrameForTest(0.0);
            FlushUi(DispatcherPriority.Render);
            var bmp = RenderIslandTile(rootGrid, win, lightBackdrop);
            SavePng(bmp, Path.Combine(shotDir, fileName));
            tiles.Add((label, bmp));
        }

        // 1. 暗岛 · 整点报时 8:00 PM（无时钟图标）
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetActivitySetForTest(new ActivitySet(music, null));
        StepUntilSettled(win, 160);
        win.TriggerClockTopOfHourForTest(new DateTime(2026, 12, 27, 20, 0, 0));
        StepUntilSettled(win, 160);
        Capture("01-dark-chime-8pm.png", "暗岛 · 整点报时 8:00 PM（无时钟图标）", lightBackdrop: true);

        // 2. 亮岛 · 整点报时 8:00 PM
        win.SetLightSurfaceForTest(true, immediate: true);
        Capture("02-light-chime-8pm.png", "亮岛 · 整点报时 8:00 PM（无时钟图标）", lightBackdrop: false);
        win.ExpireMilestoneBannerForTest();
        StepUntilSettled(win, 160);

        // 3. 暗岛 · USB 接入 E: in（蓝标）
        win.SetLightSurfaceForTest(false, immediate: true);
        win.SetActivitySetForTest(new ActivitySet(music, UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: true, detail: null)));
        StepUntilSettled(win, 160);
        Capture("03-dark-usb-in.png", "暗岛 · U 盘接入 [图标] E: in（蓝标）", lightBackdrop: true);

        // 4. 暗岛 · USB 弹出 E: out（绿标）
        win.SetActivitySetForTest(new ActivitySet(music, UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: false, detail: null)));
        StepUntilSettled(win, 160);
        Capture("04-dark-usb-out.png", "暗岛 · U 盘弹出 [图标] E: out（绿标）", lightBackdrop: true);

        // 5. 亮岛 · USB 接入 E: in
        win.SetLightSurfaceForTest(true, immediate: true);
        win.SetActivitySetForTest(new ActivitySet(music, UsbDeviceProvider.BuildUsbActivity(["E:"], isArrival: true, detail: null)));
        StepUntilSettled(win, 160);
        Capture("05-light-usb-in.png", "亮岛 · U 盘接入 [图标] E: in（高对比深蓝）", lightBackdrop: false);

        // 6. 暗岛 · W2 Wi-Fi 已连接（扫光中段 0.52s）
        win.SetLightSurfaceForTest(false, immediate: true);
        var wifiOn = NetworkStatusProvider.BuildTransitionActivity(NetworkConnectivityState.Offline, NetworkConnectivityState.Online, "Home-5G")!;
        win.SetActivitySetForTest(new ActivitySet(music, wifiOn));
        StepUntilSettled(win, 200);
        win.SnapWifiLiquidForTest(WifiLiquidMode.Connected, 0.52);
        Capture("06-dark-wifi-w2-connect-mid.png", "暗岛 · Wi-Fi W2 已连接（翠绿琉璃扫光中段 0.52s）", lightBackdrop: true);

        // 7. 暗岛 · W2 Wi-Fi 已断开（赤红回撤 0.56s）
        var wifiOff = NetworkStatusProvider.BuildTransitionActivity(NetworkConnectivityState.Online, NetworkConnectivityState.Offline, null)!;
        win.SetActivitySetForTest(new ActivitySet(music, wifiOff));
        StepUntilSettled(win, 200);
        win.SnapWifiLiquidForTest(WifiLiquidMode.Disconnected, 0.56);
        Capture("07-dark-wifi-w2-disconnect-mid.png", "暗岛 · Wi-Fi W2 已断开（赤红回撤+红杠 0.56s）", lightBackdrop: true);

        // 8. 亮岛 · W2 Wi-Fi 已连接 & 已断开
        win.SetLightSurfaceForTest(true, immediate: true);
        win.SetActivitySetForTest(new ActivitySet(music, wifiOn));
        StepUntilSettled(win, 200);
        win.SnapWifiLiquidForTest(WifiLiquidMode.Connected, 0.52);
        Capture("08-light-wifi-w2-connect-mid.png", "亮岛 · Wi-Fi W2 已连接（白岛翠绿扫光 0.52s）", lightBackdrop: false);

        win.SetActivitySetForTest(new ActivitySet(music, wifiOff));
        StepUntilSettled(win, 200);
        win.SnapWifiLiquidForTest(WifiLiquidMode.Disconnected, 0.58);
        Capture("09-light-wifi-w2-disconnect-mid.png", "亮岛 · Wi-Fi W2 已断开（白岛赤红回撤 0.58s）", lightBackdrop: false);

        var sheet = BuildContactSheet(tiles);
        var sheetPath = Path.Combine(shotDir, "contact-sheet-2x.png");
        SavePng(sheet, sheetPath);
        return File.Exists(sheetPath);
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

        const int cropX = (int)((440 - 240) * scale);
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
        const double zoomBoxW = 176.0;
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

                var srcX = Math.Max(0, bmp.PixelWidth - (int)(220 * scale));
                var srcW = Math.Min((int)(150 * scale), bmp.PixelWidth - srcX);
                var srcH = Math.Min((int)(56 * scale), bmp.PixelHeight);
                var crop = new CroppedBitmap(bmp, new Int32Rect(srcX, (int)(2 * scale), srcW, srcH));
                crop.Freeze();
                dc.DrawImage(crop, new Rect(pad + tileW + 12.0, imgY, zoomBoxW, tileH));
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

    private static IslandActivity MakeMediaActivity(string title, string artist) => new()
    {
        ProviderId = "media",
        Id = $"track-{title}",
        Title = title,
        Subtitle = artist,
        Glyph = "\uE8D6",
        AccentColor = Color.FromRgb(0xF5, 0xA6, 0x7A),
        Priority = ActivityPriority.Normal,
        IsPlaying = true,
        HasTransportControls = true,
    };

    private static void StepUntilSettled(IslandWindow win, int maxFrames = 240, double dt = 0.016)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
            win.StepRenderFrameForTest(dt);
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
