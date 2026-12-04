using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using IslandX;
using IslandX.Contracts;
using IslandX.Core;
using IslandX.Providers;

namespace WeatherProbe;

internal static class SideAlertsTests
{
    public static (int Passed, int Failed) Run()
    {
        Console.WriteLine("=== 右侧快捷状态轻提示回归测试（#1 大写/麦静音 · #3 亮度 · #7 下载完成 · #8 省电/勿扰）===");
        var passed = 0;
        var failed = 0;

        void RunCase(string name, Func<(bool Ok, string Detail)> body)
        {
            try
            {
                var (ok, detail) = body();
                if (ok)
                {
                    passed++;
                    Console.WriteLine($"  ✓ {name}");
                }
                else
                {
                    failed++;
                    Console.WriteLine($"  ✗ {name} —— {detail}");
                }
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"  ✗ {name} —— 抛出异常 {ex.GetType().Name}: {ex.Message}");
            }
        }

        RunCase("1. ToggleEdgeFilter / BrightnessEdgeFilter / FocusAssistEdgeFilter 基线静默与翻转去重", () =>
        {
            var tf = new SideAlertsProvider.ToggleEdgeFilter();
            tf.Seed(false);
            var tDup = tf.TryAccept(false);
            var tFlip1 = tf.TryAccept(true);
            var tDup2 = tf.TryAccept(true);
            var tFlip2 = tf.TryAccept(false);

            var bf = new SideAlertsProvider.BrightnessEdgeFilter();
            var bBase = bf.TryAccept(50, out _);
            var bDup = bf.TryAccept(50, out _);
            var bStep = bf.TryAccept(75, out var bVal1);
            var bClamp = bf.TryAccept(140, out var bVal2);

            var ff = new SideAlertsProvider.FocusAssistEdgeFilter();
            ff.Seed(FocusAssistMode.Off);
            var fDup = ff.TryAccept(FocusAssistMode.Off);
            var fPrio = ff.TryAccept(FocusAssistMode.PriorityOnly);
            var fAlarm = ff.TryAccept(FocusAssistMode.AlarmsOnly);
            var fParseOk = SideAlertsProvider.ParseFocusAssistProfile(0) == FocusAssistMode.Off
                && SideAlertsProvider.ParseFocusAssistProfile(1) == FocusAssistMode.PriorityOnly
                && SideAlertsProvider.ParseFocusAssistProfile(2) == FocusAssistMode.AlarmsOnly;

            var ok = !tDup && tFlip1 && !tDup2 && tFlip2
                && !bBase && !bDup && bStep && bVal1 == 75 && bClamp && bVal2 == 100
                && !fDup && fPrio && fAlarm && fParseOk;
            return (ok, $"t=({tDup},{tFlip1},{tDup2},{tFlip2}), b=({bBase},{bDup},{bStep}:{bVal1},{bClamp}:{bVal2}), f=({fDup},{fPrio},{fAlarm},{fParseOk})");
        });

        RunCase("2. TryReadPowerBroadcastBrightness 正确解析 Win32 POWERBROADCAST_SETTING 负载", () =>
        {
            var ptr = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.WriteInt32(ptr, 16, 4);
                Marshal.WriteInt32(ptr, 20, 68);
                var ok4 = SideAlertsProvider.TryReadPowerBroadcastBrightness(ptr, out var pct4) && pct4 == 68;

                Marshal.WriteInt32(ptr, 16, 1);
                Marshal.WriteByte(ptr, 20, 95);
                var ok1 = SideAlertsProvider.TryReadPowerBroadcastBrightness(ptr, out var pct1) && pct1 == 95;

                Marshal.WriteInt32(ptr, 16, 4);
                Marshal.WriteInt32(ptr, 20, 180);
                var rejectOutOfRange = !SideAlertsProvider.TryReadPowerBroadcastBrightness(ptr, out _);

                return (ok4 && ok1 && rejectOutOfRange, $"ok4={ok4}({pct4}), ok1={ok1}({pct1}), rej={rejectOutOfRange}");
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        });

        RunCase("3. DownloadCompletionFilter 过滤浏览器临时文件/自身备份并防 2.5s 重复触发", () =>
        {
            var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            var filter = new SideAlertsProvider.DownloadCompletionFilter(() => now);

            var ignoreCr = !filter.TryAcceptCreated(@"C:\Temp\report.pdf.crdownload", out _);
            var ignorePart = !filter.TryAcceptCreated(@"C:\Temp\video.mp4.part", out _);
            var ignoreSelf = !filter.TryAcceptCreated(@"C:\Temp\IslandX.exe.backup-20261202-120000", out _);
            var ignoreIni = !filter.TryAcceptCreated(@"C:\Temp\desktop.ini", out _);

            var acceptRename = filter.TryAcceptRename(@"C:\Temp\notes.zip.crdownload", @"C:\Temp\notes.zip", out var ev1)
                && ev1.FileName == "notes.zip";

            // 1 秒内同路径重复通知被吸收
            now = now.AddSeconds(1.0);
            var dedupWithinWindow = !filter.TryAcceptCreated(@"C:\Temp\notes.zip", out _);

            // 超过 2.5s 后允许再次触发
            now = now.AddSeconds(2.0);
            var allowAfterWindow = filter.TryAcceptCreated(@"C:\Temp\notes.zip", out _);

            var ok = ignoreCr && ignorePart && ignoreSelf && ignoreIni
                && acceptRename && dedupWithinWindow && allowAfterWindow;
            return (ok, $"ign=({ignoreCr},{ignorePart},{ignoreSelf},{ignoreIni}), ren={acceptRename}, dedup={dedupWithinWindow}, after={allowAfterWindow}");
        });

        RunCase("4. 真实 FileSystemWatcher 端到端捕获 .crdownload -> 正式文件重命名（0 轮询）", () =>
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), $"islandx-dltest-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpDir);
            try
            {
                using var done = new ManualResetEventSlim(false);
                DownloadCompletedEvent? captured = null;

                using var provider = new SideAlertsProvider(
                    powerProvider: null,
                    downloadsDirOverride: tmpDir,
                    clock: null,
                    enableNativeHooks: false);

                provider.DownloadCompleted += ev =>
                {
                    captured = ev;
                    done.Set();
                };

                provider.StartAsync().GetAwaiter().GetResult();

                var partPath = Path.Combine(tmpDir, "archive.tar.gz.crdownload");
                var finalPath = Path.Combine(tmpDir, "archive.tar.gz");
                File.WriteAllText(partPath, "payload");
                Thread.Sleep(80);
                var ignoredPart = !done.IsSet;

                File.Move(partPath, finalPath);
                var fired = done.Wait(TimeSpan.FromSeconds(3));
                provider.Stop();

                var ok = ignoredPart && fired && captured is { FileName: "archive.tar.gz" };
                return (ok, $"ignoredPart={ignoredPart}, fired={fired}, file={captured?.FileName ?? "null"}");
            }
            finally
            {
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        });

        RunCase("5. 本机 Win11 WNF Focus Assist 查询可用且零异常", () =>
        {
            var queried = SideAlertsProvider.TryQueryFocusAssist(out var mode);
            var validEnum = Enum.IsDefined(mode);
            return (queried && validEnum, $"queried={queried}, mode={mode}");
        });

        RunCase("6. STA UI：4 类快捷侧边弹窗（就地替换 / 可点击下载 / 电池页免打扰 / 隐私让路 / 双语 / 0 CPU 收起）", () =>
        {
            return RunSta(() =>
            {
                var win = new IslandWindow();
                var prevLang = Loc.Current;
                try
                {
                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    win.SetLightSurfaceForTest(false, immediate: true);
                    win.SetActivityForTest(new IslandActivity
                    {
                        ProviderId = "clock",
                        Id = "clock",
                        Priority = ActivityPriority.Low,
                        Title = "20:05",
                        Subtitle = "Wed, Dec 2",
                    }, agyRunningOverride: false);
                    StepUntilSettled(win, 140);

                    // 1) CapsLock & Brightness 就地平滑替换不堆队列
                    win.TriggerCapsLockForTest(true);
                    StepFrames(win, 30);
                    var capsOnOk = win.IsMilestoneBannerActive && win.MilestoneBannerText == Loc.Island.SideCapsLockOn;
                    win.TriggerCapsLockForTest(false);
                    var capsReplaced = win.MilestoneBannerText == Loc.Island.SideCapsLockOff && win.MilestoneBannerQueueCount == 0;
                    win.ExpireMilestoneBannerForTest();
                    StepUntilSettled(win, 140);

                    win.TriggerBrightnessForTest(40);
                    StepFrames(win, 20);
                    win.TriggerBrightnessForTest(65);
                    win.TriggerBrightnessForTest(80);
                    var brightInPlace = win.IsMilestoneBannerActive
                        && win.MilestoneBannerText == Loc.Island.SideBrightness(80)
                        && win.MilestoneBannerQueueCount == 0;
                    win.ExpireMilestoneBannerForTest();
                    StepUntilSettled(win, 140);

                    // 2) MicMute 中英双语切换准确
                    Loc.SetLanguage(UiLanguage.Zh, notify: false);
                    win.TriggerMicMuteForTest(true);
                    StepFrames(win, 30);
                    var micZhOk = win.MilestoneBannerText == "麦克风已静音";
                    win.ExpireMilestoneBannerForTest();
                    StepUntilSettled(win, 140);

                    // 3) DownloadComplete 支持点击回调并自动关闭
                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    var clicked = false;
                    win.TriggerDownloadCompletedForTest(@"C:\Downloads\demo.zip", "demo.zip", () => clicked = true);
                    StepFrames(win, 80);
                    var dlHitOk = win.MilestoneSplitBannerHost.IsHitTestVisible
                        && win.MilestoneBannerText == Loc.Island.SideDownloadCompleted("demo.zip");
                    var invoked = win.ClickMilestoneBannerForTest();
                    StepUntilSettled(win, 140);
                    var dlCleared = clicked && invoked && !win.IsMilestoneBannerActive && !win.MilestoneSplitBannerHost.IsHitTestVisible;

                    // 4) Energy Saver 在电池页当前视图下免打扰；在时钟页下正常弹出
                    win.SetActivityForTest(new IslandActivity
                    {
                        ProviderId = "power",
                        Id = "power",
                        Priority = ActivityPriority.High,
                        Title = "Battery 60%",
                        Subtitle = "On battery",
                        Glyph = "\uE83E",
                    }, agyRunningOverride: false);
                    StepUntilSettled(win, 120);
                    win.TriggerPowerSaverToggledForTest(true);
                    var powerDndOk = !win.IsMilestoneBannerActive;

                    win.SetActivityForTest(new IslandActivity
                    {
                        ProviderId = "clock",
                        Id = "clock",
                        Priority = ActivityPriority.Low,
                        Title = "20:06",
                        Subtitle = "Wed, Dec 2",
                    }, agyRunningOverride: false);
                    StepUntilSettled(win, 120);
                    win.TriggerPowerSaverToggledForTest(true);
                    StepFrames(win, 40);
                    var powerPopupOk = win.IsMilestoneBannerActive && win.MilestoneBannerText == Loc.Island.SidePowerSaverOn;
                    win.ExpireMilestoneBannerForTest();
                    StepUntilSettled(win, 140);

                    // 5) Focus Assist 弹出且遇到隐私点立刻让路，结束后严格 0 CPU 停稳
                    win.TriggerFocusAssistForTest(FocusAssistMode.PriorityOnly);
                    StepFrames(win, 60);
                    var focusOk = win.IsMilestoneBannerActive && win.MilestoneBannerText == Loc.Island.SideFocusAssistPriority;

                    win.SetPrivacyDemoOverride(new PrivacyStatus(CameraActive: true, MicrophoneActive: false, LocationActive: false));
                    StepFrames(win, 90);
                    var privacyWins = win.PrivacySplitPanel.Opacity > 0.95 && win.MilestoneSplitBannerHost.Opacity < 0.05;
                    win.SetPrivacyDemoOverride(default(PrivacyStatus));
                    win.ExpireMilestoneBannerForTest();
                    StepUntilSettled(win, 180);
                    var idleZeroCpu = !win.IsMilestoneBannerActive && !win.IsRenderHooked;

                    var ok = capsOnOk && capsReplaced && brightInPlace && micZhOk
                        && dlHitOk && dlCleared && powerDndOk && powerPopupOk
                        && focusOk && privacyWins && idleZeroCpu;
                    return (ok, $"caps=({capsOnOk},{capsReplaced}), br={brightInPlace}, micZh={micZhOk}, dl=({dlHitOk},{dlCleared}), pwr=({powerDndOk},{powerPopupOk}), focus={focusOk}, priv={privacyWins}, idle={idleZeroCpu}");
                }
                finally
                {
                    Loc.SetLanguage(prevLang, notify: false);
                    win.Close();
                }
            });
        });

        Console.WriteLine($"  {passed} 项通过，{failed} 项失败");
        return (passed, failed);
    }

    private static (bool Ok, string Detail) RunSta(Func<(bool Ok, string Detail)> body)
    {
        (bool Ok, string Detail) result = (false, "STA 未执行");
        Exception? error = null;

        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                result = body();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(20_000))
            return (false, "STA 超时");

        return error is not null ? (false, $"{error.GetType().Name}: {error.Message}") : result;
    }

    private static void StepFrames(IslandWindow win, int frames)
    {
        for (var i = 0; i < frames; i++)
            win.StepRenderFrameForTest(0.016);
    }

    private static void StepUntilSettled(IslandWindow win, int maxFrames)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
            win.StepRenderFrameForTest(0.016);
        win.StepRenderFrameForTest(0.0);
    }
}
