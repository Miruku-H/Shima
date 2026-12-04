using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using IslandX.Contracts;
using IslandX.Core;
using IslandX.Interop;
using IslandX.Providers;

namespace WeatherProbe;

public static class AuditRegressionTests
{
    public static bool Run()
    {
        Console.WriteLine("=== 易错缺陷回归自检（COM / 并发 / 直辖市预警 / 分页去重 / 配置原子性）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. GeoLocation 直辖市解析（无 state 字段时回落 city，且不重复进 Locals）----
        var bj = GeoLocation.ParseRegion(
            """{"address":{"city":"北京市","city_district":"朝阳区"},"display_name":"某街道, 朝阳区, 北京市, 中国"}""");
        Check("直辖市无 state 时回落 city 并去重提取 city_district",
            bj is { Province: "北京市" } && bj.Value.Locals.SequenceEqual(["朝阳区"]),
            $"得到 {(bj is null ? "null" : bj.Value.ToConfigText())}");

        // ---- 2. Weather.MatchAlerts 直辖市台名与区划精确过滤 ----
        var now = new DateTime(2026, 8, 25, 12, 0, 0);
        var freshTime = now.AddMinutes(-20).ToString("yyyy/MM/dd HH:mm");
        var shAlerts = new[]
        {
            new WeatherAlert("sh1", "上海中心气象台发布暴雨黄色预警信号", freshTime),
            new WeatherAlert("sh2", "上海市浦东新区气象台发布大风蓝色预警信号", freshTime),
            new WeatherAlert("sh3", "上海市崇明区气象台发布雷电黄色预警信号", freshTime),
        };
        var shCity = new Region("上海市", []);
        var shMatched = Weather.MatchAlerts(shAlerts, shCity, new DateTimeOffset(now, Weather.ChinaStandardOffset));
        Check("上海市空 Locals 匹配上海中心气象台且不误报外区",
            shMatched.Length == 1 && shMatched[0].Id == "sh1",
            $"命中 [{string.Join(",", shMatched.Select(a => a.Id))}]");

        if (bj is { } bjRegion)
        {
            var bjAlerts = new[]
            {
                new WeatherAlert("bj1", "北京市气象台发布大风蓝色预警信号", freshTime),
                new WeatherAlert("bj2", "北京市房山区气象台发布暴雨蓝色预警信号", freshTime),
            };
            var bjMatched = Weather.MatchAlerts(bjAlerts, bjRegion, new DateTimeOffset(now, Weather.ChinaStandardOffset));
            Check("北京市朝阳区匹配市台且屏蔽其它郊区",
                bjMatched.Length == 1 && bjMatched[0].Id == "bj1",
                $"命中 [{string.Join(",", bjMatched.Select(a => a.Id))}]");
        }

        // ---- 3. WeatherProvider 多页拉取部分失败时不误清未拉到页的已播报预警 ----
        var announced = new HashSet<string>(["p1", "p2"]);
        var page1Only = new[] { new WeatherAlert("p1", "a", freshTime), new WeatherAlert("p3", "c", freshTime) };
        WeatherProvider.ApplyAlertDeduplication(announced, page1Only, partialFetch: true, out var freshPartial);
        Check("分页部分失败时保留 page2 已有预警 ID 不触发重播",
            announced.Contains("p1") && announced.Contains("p2") && announced.Contains("p3")
            && freshPartial.Length == 1 && freshPartial[0].Id == "p3",
            $"announced=[{string.Join(",", announced)}]");

        var announcedFull = new HashSet<string>(["p1", "p2"]);
        WeatherProvider.ApplyAlertDeduplication(announcedFull, page1Only, partialFetch: false, out _);
        Check("完整拉取时正常清理已解除预警 ID",
            announcedFull.Contains("p1") && announcedFull.Contains("p3") && !announcedFull.Contains("p2"),
            $"announcedFull=[{string.Join(",", announcedFull)}]");

        // ---- 4. AudioInterop [PreserveSig] 与激活上下文常量校验 ----
        var comTypes = new[]
        {
            typeof(AudioInterop.IMMDeviceEnumerator),
            typeof(AudioInterop.IMMDevice),
            typeof(AudioInterop.IAudioClient),
            typeof(AudioInterop.IAudioCaptureClient),
            typeof(AudioInterop.IAudioEndpointVolume),
        };
        var allPreserveSig = comTypes.All(t => t.GetMethods().All(m =>
            (m.MethodImplementationFlags & MethodImplAttributes.PreserveSig) != 0
            && m.ReturnType == typeof(int)));
        Check("WASAPI 五个出站 COM 接口全部显式标注 PreserveSig 且返回 int HRESULT",
            allPreserveSig && AudioInterop.CLSCTX_INPROC_SERVER == 1 && AudioInterop.CLSCTX_ALL == 0x17,
            "COM PreserveSig 或 CLSCTX 常量不一致");

        // ---- 5. AudioPulse 采样分析、默认端点防抖与安全释放 ----
        using (var silentPulse = new AudioPulse())
        using (var pulse = new AudioPulse())
        {
            float[] silence = [0f, 0f, 0f, 0f, 0f, 0f];
            silentPulse.ProcessFloatSamplesForTest(silence, channels: 2);
            var silenceZero = silentPulse.Level == 0f && !silentPulse.IsActive;

            // 同相立体声交织波形（每帧 L=R），确保真实产生非零有效电平与活跃态而非空洞断言
            float[] tone = [0.25f, 0.25f, -0.5f, -0.5f, 0.25f, 0.25f];
            pulse.ProcessFloatSamplesForTest(tone, channels: 2);
            var signalPositive = pulse.Level > 0f && pulse.Level <= 1f && pulse.IsActive;

            var ignoreCapture = pulse.TriggerDefaultDeviceChangedForTest(1 /* eCapture */, AudioInterop.EConsole, "dev-2", "dev-1");
            var ignoreSame = pulse.TriggerDefaultDeviceChangedForTest(AudioInterop.ERender, AudioInterop.EConsole, "dev-1", "dev-1");
            var acceptNew = pulse.TriggerDefaultDeviceChangedForTest(AudioInterop.ERender, AudioInterop.EConsole, "dev-2", "dev-1");
            Check("AudioPulse 采样电平响应与默认端点过滤（静音归零、同相立体声抬升、忽略录音/同设备）",
                silenceZero && signalPositive && !ignoreCapture && !ignoreSame && acceptNew && pulse.DeviceEpoch == 1,
                $"silenceZero={silenceZero}(lvl={silentPulse.Level:F4}), signalPos={signalPositive}(lvl={pulse.Level:F4}, active={pulse.IsActive}), epoch={pulse.DeviceEpoch}");
        }

        // ---- 6. MediaSessionProvider.ComputeTimelinePosition 超过 10 秒不再截断并按时长钳位 ----
        var tBase = new DateTime(2026, 8, 25, 12, 0, 0, DateTimeKind.Utc);
        var (extPos, extDur) = MediaSessionProvider.ComputeTimelinePosition(
            raw: TimeSpan.FromSeconds(30),
            duration: TimeSpan.FromSeconds(120),
            isPlaying: true,
            lastUpdatedUtc: tBase,
            nowUtc: tBase.AddSeconds(25),
            prevReported: TimeSpan.FromSeconds(30),
            prevReportedAtUtc: tBase);
        var (clampPos, _) = MediaSessionProvider.ComputeTimelinePosition(
            raw: TimeSpan.FromSeconds(110),
            duration: TimeSpan.FromSeconds(120),
            isPlaying: true,
            lastUpdatedUtc: tBase,
            nowUtc: tBase.AddSeconds(25),
            prevReported: TimeSpan.FromSeconds(110),
            prevReportedAtUtc: tBase);
        Check("时间轴外推支持长曲持续推进且不超过总时长",
            extPos == TimeSpan.FromSeconds(55) && extDur == TimeSpan.FromSeconds(120) && clampPos == TimeSpan.FromSeconds(120),
            $"ext={extPos}, clamp={clampPos}");

        // ---- 7. AppConfig 原子写入与越界参数规范化 ----
        var tmpDir = Path.Combine(Path.GetTempPath(), $"islandx-cfg-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tmpDir);
            var cfgPath = Path.Combine(tmpDir, "config.json");
            var cfg = new AppConfig
            {
                LyricOffsetMs = 5000,
                Latitude = 39.9,
                Longitude = null,
                WeatherRegion = "   ",
                ExpandHotkey = "  Ctrl+Alt+I  ",
            };
            cfg.SaveToFile(cfgPath);
            var reloaded = AppConfig.LoadFromFile(cfgPath);
            Check("AppConfig 原子落盘并规范化越界偏移、不成对坐标与空白字符串",
                reloaded.LyricOffsetMs == 1000
                && reloaded.Latitude is null && reloaded.Longitude is null
                && reloaded.WeatherRegion is null
                && reloaded.ExpandHotkey == "Ctrl+Alt+I",
                $"offset={reloaded.LyricOffsetMs}, lat={reloaded.Latitude}, hk={reloaded.ExpandHotkey}");
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }

        // ---- 8. SingleInstanceGuard 单实例唤醒、退出接管与 AbandonedMutex 恢复 ----
        var testSuffix = Guid.NewGuid().ToString("N");
        var testMutex = $@"Local\IslandX.Test.Mutex.{testSuffix}";
        var testWake = $@"Local\IslandX.Test.Wake.{testSuffix}";
        using (var wakeFired = new ManualResetEventSlim(false))
        {
            var primary = SingleInstanceGuard.AcquireOrSignal(testMutex, testWake, shutdownTakeoverMs: 300);
            primary.StartListening(() => wakeFired.Set());

            // 必须在独立线程模拟第二个进程（同一线程对 Windows Mutex 是可重入的）
            bool secondaryIsPrimary = true;
            var secondThread = new Thread(() =>
            {
                using var secondary = SingleInstanceGuard.AcquireOrSignal(testMutex, testWake, shutdownTakeoverMs: 300);
                secondaryIsPrimary = secondary.IsPrimaryInstance;
            });
            secondThread.Start();
            secondThread.Join(3000);
            var woken = wakeFired.Wait(2000);

            Check("单实例运行期二次启动自动唤醒已有主实例而非静默吞掉",
                primary.IsPrimaryInstance && !secondaryIsPrimary && woken,
                $"primary={primary.IsPrimaryInstance}, secondary={secondaryIsPrimary}, woken={woken}");

            primary.Dispose();

            // 模拟旧实例刚进入退出（无唤醒句柄，150ms 后释放互斥锁），新实例等待后顺利接管
            using var heldReady = new ManualResetEventSlim(false);
            var exitingThread = new Thread(() =>
            {
                using var m = new Mutex(initiallyOwned: true, name: testMutex);
                heldReady.Set();
                Thread.Sleep(150);
                m.ReleaseMutex();
            });
            exitingThread.Start();
            heldReady.Wait(1000);

            using var takeover = SingleInstanceGuard.AcquireOrSignal(testMutex, testWake, shutdownTakeoverMs: 1200);
            exitingThread.Join(1000);
            Check("旧实例退出收尾释放锁后新实例可在等待窗口内顺利接管启动",
                takeover.IsPrimaryInstance,
                $"takeover={takeover.IsPrimaryInstance}");
        }

        // 模拟前实例崩溃遗留 AbandonedMutex（线程持有锁后直接结束未 ReleaseMutex）
        var abandonedMutexName = $@"Local\IslandX.Test.Abandoned.{testSuffix}";
        var abandonedWakeName = $@"Local\IslandX.Test.AbandonedWake.{testSuffix}";
        using var abandonedReady = new ManualResetEventSlim(false);
        using var holdAbandonedAlive = new ManualResetEventSlim(false);
        // 先打开第二个句柄确保内核 Mutex 对象在崩溃线程退出后依然存活并处于 Abandoned 状态
        using var watcherHandle = new Mutex(initiallyOwned: false, name: abandonedMutexName);
        var crashThread = new Thread(() =>
        {
            var m = new Mutex(initiallyOwned: false, name: abandonedMutexName);
            m.WaitOne();
            abandonedReady.Set();
            holdAbandonedAlive.Wait(1000);
            GC.KeepAlive(m);
            // 刻意不调用 ReleaseMutex 即退出线程，制造系统级 AbandonedMutex
        });
        crashThread.Start();
        abandonedReady.Wait(1000);
        holdAbandonedAlive.Set();
        crashThread.Join(1000);
        using (var recovered = SingleInstanceGuard.AcquireOrSignal(abandonedMutexName, abandonedWakeName, shutdownTakeoverMs: 500))
        {
            Check("旧进程异常崩溃留下的遗弃互斥锁可被新实例安全接管",
                recovered.IsPrimaryInstance,
                $"recovered={recovered.IsPrimaryInstance}");
        }

        // ---- 9. Diag.WriteCrash 在未开启 ISLANDX_DIAG 时也能稳定落盘并轮转 ----
        var crashDir = Path.Combine(Path.GetTempPath(), $"islandx-crash-{testSuffix}");
        try
        {
            var crashFile = Path.Combine(crashDir, "crash.log");
            Diag.WriteCrash("StartupTest", new InvalidOperationException("simulated-boom"), crashFile);
            var text = File.Exists(crashFile) ? File.ReadAllText(crashFile) : "";
            Check("常开崩溃日志在默认模式下正常写入异常堆栈与进程上下文",
                text.Contains("StartupTest") && text.Contains("InvalidOperationException") && text.Contains("simulated-boom"),
                $"len={text.Length}");

            // 写入 >256KB 后再次记录应触发 crash.log.1 轮转
            File.WriteAllText(crashFile, new string('x', 270_000));
            Diag.WriteCrash("RotateTest", "after-rotate", crashFile);
            var rotatedExists = File.Exists(crashFile + ".1");
            var newText = File.ReadAllText(crashFile);
            Check("崩溃日志超过 256KB 自动轮转且保留新记录",
                rotatedExists && newText.Contains("RotateTest") && newText.Length < 10_000,
                $"rotated={rotatedExists}, newLen={newText.Length}");
        }
        finally
        {
            try { if (Directory.Exists(crashDir)) Directory.Delete(crashDir, recursive: true); } catch { }
        }

        // ---- 10. AudioPulse 空闲超时保持会话常驻（防止 10ms 超时误断连引起频谱消失与胶囊闪烁）----
        using (var livePulse = new AudioPulse())
        {
            var stoppedRet = livePulse.SleepUnlessStopped(1);
            livePulse.Start();
            var runningTimeoutRet = livePulse.SleepUnlessStopped(5);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!livePulse.IsAvailable && string.IsNullOrEmpty(livePulse.LastError) && sw.ElapsedMilliseconds < 800)
            {
                Thread.Sleep(15);
            }

            var becameAvailable = livePulse.IsAvailable;
            var remainedStable = true;
            if (becameAvailable)
            {
                // 连续观察 260ms（跨越 20+ 次 10ms 空包等待），IsAvailable 必须全程保持 true 且不重建会话
                for (var i = 0; i < 13; i++)
                {
                    Thread.Sleep(20);
                    if (!livePulse.IsAvailable || livePulse.SessionStartCount != 1)
                    {
                        remainedStable = false;
                        break;
                    }
                }
            }

            livePulse.Stop();
            var afterStopRet = livePulse.SleepUnlessStopped(1);

            Check("AudioPulse 空闲等待超时不误断连，会话持续稳定无重连抖动",
                !stoppedRet && runningTimeoutRet && !afterStopRet
                && (!becameAvailable || (remainedStable && livePulse.SessionStartCount == 1)),
                $"stopped={stoppedRet}, run={runningTimeoutRet}, avail={becameAvailable}, stable={remainedStable}, starts={livePulse.SessionStartCount}, err={livePulse.LastError}");
        }

        // ---- 11. DesktopSession 隔离桌面防幽灵锁与 SingleInstanceGuard 桌面作用域后缀 ----
        var curDesktop = DesktopSession.GetCurrentDesktopName();
        Check("DesktopSession.IsInteractiveDesktopName 正确放行 Default/空值并拦截 exebox/Winlogon 隔离桌面",
            DesktopSession.IsInteractiveDesktopName("Default")
            && DesktopSession.IsInteractiveDesktopName("default")
            && DesktopSession.IsInteractiveDesktopName(null)
            && DesktopSession.IsInteractiveDesktopName("   ")
            && !DesktopSession.IsInteractiveDesktopName("exebox-T53SA23HX")
            && !DesktopSession.IsInteractiveDesktopName("Winlogon")
            && !DesktopSession.IsInteractiveDesktopName("Disconnect")
            && !string.IsNullOrWhiteSpace(curDesktop)
            && !curDesktop.Contains('\0'),
            $"curDesktop={curDesktop ?? "(null)"}");

        Check("DesktopSession.ShouldAllowProcessStartup 支持环境变量 1 显式放行且默认阻断非交互桌面",
            DesktopSession.ShouldAllowProcessStartup(desktopName: "Default", allowOverrideEnv: "0")
            && !DesktopSession.ShouldAllowProcessStartup(desktopName: "exebox-T53SA23HX", allowOverrideEnv: "0")
            && !DesktopSession.ShouldAllowProcessStartup(desktopName: "exebox-T53SA23HX", allowOverrideEnv: "")
            && DesktopSession.ShouldAllowProcessStartup(desktopName: "exebox-T53SA23HX", allowOverrideEnv: "1"),
            "ShouldAllowProcessStartup 判定不符合预期");

        var unscopedDefault = SingleInstanceGuard.BuildScopedName(SingleInstanceGuard.DefaultMutexName, "Default");
        var unscopedLower = SingleInstanceGuard.BuildScopedName(SingleInstanceGuard.DefaultMutexName, "default");
        var unscopedNull = SingleInstanceGuard.BuildScopedName(SingleInstanceGuard.DefaultMutexName, null);
        var scopedExebox = SingleInstanceGuard.BuildScopedName(SingleInstanceGuard.DefaultMutexName, "exebox-test");
        var scopedSanitized = SingleInstanceGuard.BuildScopedName(SingleInstanceGuard.DefaultWakeEventName, @"WinSta0\exebox:1");
        Check("SingleInstanceGuard.BuildScopedName 保持 Default 原名并为 exebox 等隔离桌面追加安全后缀",
            unscopedDefault == SingleInstanceGuard.DefaultMutexName
            && unscopedLower == SingleInstanceGuard.DefaultMutexName
            && unscopedNull == SingleInstanceGuard.DefaultMutexName
            && scopedExebox == $@"{SingleInstanceGuard.DefaultMutexName}.desk_exebox-test"
            && scopedSanitized == $@"{SingleInstanceGuard.DefaultWakeEventName}.desk_WinSta0_exebox_1",
            $"default={unscopedDefault}, exebox={scopedExebox}, sanitized={scopedSanitized}");

        // ---- 12. 长卡片（6 行 Clipboard / AGY 额度）+ 右键工具栏同屏窗口高度防截断 ----
        {
            string? toolbarClipError = null;
            string toolbarDiag = "";
            var sta = new Thread(() =>
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "IslandX_ToolbarHeightTest_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(tempDir);
                    if (System.Windows.Application.Current is null)
                    {
                        var app = new System.Windows.Application
                        {
                            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown,
                        };
                        app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                        app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                    }

                    using var store = new ShelfStore(tempDir);
                    for (var i = 1; i <= 10; i++)
                    {
                        store.AddText($"Clipboard test item #{i} for tall shelf height");
                    }

                    var win = new IslandX.IslandWindow();
                    win.BindShelf(store);
                    win.BindViews(
                    [
                        new IslandView("\uE8D6", "Now playing", "media", () => null),
                        new IslandView("\uE753", "Rain", "weather", () => null),
                        new IslandView("\uE823", "Clock", "clock", () => null),
                        new IslandView("\uE83E", "Battery", "power", () => null),
                        new IslandView("\uE9D9", "AGY Quota", "agy-quota", () => null),
                        new IslandView("\uE8C8", "Clipboard", "shelf:clipboard", () => null, () => win.OpenShelf(ShelfMode.Clipboard)),
                        new IslandView("\uE8B7", "Files", "shelf:files", () => null, () => win.OpenShelf(ShelfMode.Files)),
                    ]);

                    // 场景 A：先开 6 行 Clipboard 撑高画布，再切到 AGY 额度卡，展开工具栏后再切回 6 行 Clipboard
                    win.OpenShelf(ShelfMode.Clipboard);
                    win.ShowAgyQuotaDemo(useLive: false);
                    win.SetToolbarOpen(true);
                    win.OpenShelf(ShelfMode.Clipboard);
                    win.UpdateToolbarPosition(298);

                    var requiredAfterSwitch = Math.Ceiling(win.ToolbarShift.Y + (win.Toolbar.Height * 1.12) + 4);
                    var heightAfterSwitch = win.Height;

                    // 场景 B：切到空 Files 再切回 6 行 Clipboard（工具栏保持打开）
                    win.OpenShelf(ShelfMode.Files);
                    win.OpenShelf(ShelfMode.Clipboard);
                    win.UpdateToolbarPosition(298);

                    var requiredAfterFiles = Math.Ceiling(win.ToolbarShift.Y + (win.Toolbar.Height * 1.12) + 4);
                    var heightAfterFiles = win.Height;

                    // 场景 C：工具栏打开时动态新增条目让卡片长高（模拟 2 行 -> 6 行）
                    win.SetToolbarOpen(false);
                    while (store.Clipboard.Count > 2) store.Remove(store.Clipboard[^1]);
                    win.OpenShelf(ShelfMode.Clipboard);
                    win.SetToolbarOpen(true);
                    for (var i = 1; i <= 8; i++) store.AddText($"New copied line {i}");
                    win.UpdateToolbarPosition(298);

                    var requiredAfterGrow = Math.Ceiling(win.ToolbarShift.Y + (win.Toolbar.Height * 1.12) + 4);
                    var heightAfterGrow = win.Height;

                    // 场景 D：模拟极端更高卡片（如 360px 弹簧过冲），UpdateToolbarPosition 兜底防裁切必须同步托高窗口
                    win.UpdateToolbarPosition(360);
                    var requiredExtreme = Math.Ceiling(win.ToolbarShift.Y + (win.Toolbar.Height * 1.12) + 4);
                    var heightExtreme = win.Height;

                    toolbarDiag = $"A:{heightAfterSwitch:F1}/{requiredAfterSwitch:F1}, B:{heightAfterFiles:F1}/{requiredAfterFiles:F1}, C:{heightAfterGrow:F1}/{requiredAfterGrow:F1}, D:{heightExtreme:F1}/{requiredExtreme:F1}";

                    if (heightAfterSwitch < requiredAfterSwitch
                        || heightAfterFiles < requiredAfterFiles
                        || heightAfterGrow < requiredAfterGrow
                        || heightExtreme < requiredExtreme)
                    {
                        toolbarClipError = $"窗口高度不足以容纳工具栏 ({toolbarDiag})";
                    }

                    win.Close();
                }
                catch (Exception ex)
                {
                    toolbarClipError = ex.ToString();
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join(15000);

            Check("长中转卡（6 行 Clipboard）与右键工具栏切换/增长时窗口高度完整容纳工具栏与阴影（不截断）",
                toolbarClipError is null && !string.IsNullOrEmpty(toolbarDiag),
                toolbarClipError ?? "STA 线程超时");
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }
}
