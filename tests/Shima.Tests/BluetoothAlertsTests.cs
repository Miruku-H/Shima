using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;

namespace Shima.Tests;

/// <summary>
/// 蓝牙右侧边轻提示回归自检：验证已配对设备的连接、断开、低电量提醒正常弹出，
/// 且右键工具栏中不新增蓝牙入口、弹窗点击回调为空、关闭开关时即时清理队列并归零 CPU。
/// </summary>
public sealed class BluetoothAlertsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(BluetoothAlertsTests), () => Run(), output);

    internal static bool Run()
    {
        Console.WriteLine("=== Bluetooth Side Alerts Self-Test ===");
        int pass = 0, fail = 0;
        void Check(bool ok, string label)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {label}"); }
            else { fail++; Console.WriteLine($"  ✗ {label}"); }
        }

        // 1. 电量解析边界
        Check(BluetoothBattery.ReadLevel((byte)0) == 0 && BluetoothBattery.ReadLevel((byte)100) == 100
            && BluetoothBattery.ReadLevel(19U) == 19 && BluetoothBattery.ReadLevel(-1) == null
            && BluetoothBattery.ReadLevel((byte)255) == null && BluetoothBattery.ReadLevel(null) == null,
            "Bluetooth battery parser bounds valid percentages");

        // 2. 状态跃迁与低电量滞回（启动基线静默，连接/断开/低电量触发，回充 >=25% 重置滞回）
        var transitions = new BluetoothTransitions();
        var mouse = new BluetoothRow("mouse", "MX Master", 80);
        Check(transitions.Update([mouse]).Count == 0, "Startup snapshot stays quiet");
        var keyboard = new BluetoothRow("kb", "Keychron", 18);
        var arrived = transitions.Update([mouse, keyboard]);
        Check(arrived.Count == 1 && arrived[0].Kind == BluetoothNoticeKind.Low && arrived[0].Row.Name == "Keychron",
            "Low-battery device alerts once on arrival");
        Check(transitions.Update([mouse, keyboard with { Battery = 22 }]).Count == 0,
            "Low-battery alert obeys 25% hysteresis");
        var rearmed = transitions.Update([mouse, keyboard with { Battery = 30 }]);
        Check(rearmed.Count == 0 && transitions.Update([mouse, keyboard with { Battery = 15 }]).Count == 1,
            "Charging to >=25% rearms low-battery alert");
        var connected = transitions.Update([mouse, keyboard with { Battery = 15 }, new BluetoothRow("pad", "Gamepad", 65)]);
        Check(connected.Count == 1 && connected[0].Kind == BluetoothNoticeKind.Connected && connected[0].Row.Name == "Gamepad",
            "Normal newly connected device raises Connected notice");
        var removed = transitions.Update([mouse, keyboard with { Battery = 15 }]);
        Check(removed.Count == 1 && removed[0].Kind == BluetoothNoticeKind.Disconnected && removed[0].Row.Name == "Gamepad",
            "Disconnected device raises Disconnected notice");

        // 3. 工具栏严格不包含蓝牙入口
        var cfg = new AppConfig { BluetoothEnabled = true };
        var toolbarIds = Shima.App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: true);
        Check(!toolbarIds.Contains("bluetooth") && !Shima.App.ToolbarCatalog.Ids.Contains("bluetooth"),
            "Right-click toolbar contains no Bluetooth button");

        // 4. IslandWindow STA：连接/断开右侧轻提示弹出、无弹窗点击回调、关闭开关立即清理
        var staOk = RunSta(() =>
        {
            var prevLang = Loc.Current;
            var win = new IslandWindow();
            try
            {
                Loc.SetLanguage(UiLanguage.En, notify: false);
                win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                win.SetDotMode(false);
                win.Show();
                FlushUi(DispatcherPriority.Loaded);

                win.SetActivityForTest(new IslandActivity
                {
                    ProviderId = "media",
                    Id = "media:test",
                    Title = "Track",
                    Subtitle = "Artist",
                    Glyph = "\uE8D6",
                    Priority = ActivityPriority.Normal,
                    IsPlaying = true,
                    HasTransportControls = true,
                }, agyRunningOverride: false);
                StepUntilSettled(win);

                win.SetBluetoothEnabled(true);
                win.PublishBluetoothRowsForTest([mouse]); // baseline
                Check(!win.IsMilestoneBannerActive, "Initial Bluetooth baseline emits no banner");

                win.PublishBluetoothRowsForTest([mouse, new BluetoothRow("pad", "Gamepad", 75)]);
                StepUntilSettled(win);
                Check(win.IsMilestoneBannerActive
                    && win.MilestoneBannerText == "Connected · Gamepad"
                    && win.MilestoneSplitBannerGlyph.Visibility == Visibility.Visible
                    && win.MilestoneSplitBannerGlyph.Text == "\uE702"
                    && !win.MilestoneSplitBannerHost.IsHitTestVisible
                    && !win.IsRenderHooked,
                    "Connected Bluetooth side banner renders non-clickable pill and settles to 0% CPU");

                win.ExpireMilestoneBannerForTest();
                StepUntilSettled(win);

                win.PublishBluetoothRowsForTest([mouse]);
                StepUntilSettled(win);
                Check(win.IsMilestoneBannerActive && win.MilestoneBannerText == "Disconnected · Gamepad",
                    "Disconnected Bluetooth side banner renders cleanly");

                var pad = new BluetoothRow("pad", "Gamepad", 75);
                win.PublishBluetoothRowsForTest([mouse, pad]);
                win.PublishBluetoothRowsForTest([mouse]);
                win.PublishBluetoothRowsForTest([mouse, pad with { Key = "PAD" }]);
                Check(win.MilestoneBannerText == "Connected · Gamepad" && win.MilestoneBannerQueueCount == 0,
                    "Rapid reconnect replaces stale state for this device without replaying disconnection");

                var otherPad = pad with { Key = "pad2" };
                win.PublishBluetoothRowsForTest([mouse, pad, otherPad]);
                Check(win.MilestoneBannerText == "Connected · Gamepad" && win.MilestoneBannerQueueCount == 1,
                    "Same name does not merge two distinct Bluetooth devices");
                win.PublishBluetoothRowsForTest([mouse, pad]);
                win.PublishBluetoothRowsForTest([mouse, pad, otherPad with { Battery = 12 }]);
                Check(win.MilestoneBannerText == "Connected · Gamepad" && win.MilestoneBannerQueueCount == 1,
                    "Queued changes collapse per device and do not replace another device's active alert");
                win.ExpireMilestoneBannerForTest();
                Check(win.MilestoneBannerText == "Low · 12% · Gamepad" && win.MilestoneBannerQueueCount == 0,
                    "Only the latest queued device state remains");

                win.SetBluetoothEnabled(false);
                StepUntilSettled(win);
                Check(!win.IsMilestoneBannerActive && !win.IsRenderHooked,
                    "Disabling Bluetooth alerts immediately clears active banner and unhooks render");

                return true;
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
                win.Close();
            }
        });
        Check(staOk, "Bluetooth side-banner STA host completed cleanly");

        Console.WriteLine($"  Summary: {pass}/{pass + fail} passed");
        return fail == 0;
    }

    private static void StepUntilSettled(IslandWindow win, int maxFrames = 180)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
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
        var ok = false;
        Exception? err = null;
        var t = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                ok = body();
            }
            catch (Exception ex) { err = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(30));
        if (err is not null) Console.WriteLine($"  ✗ STA exception: {err}");
        return ok && err is null;
    }
}
