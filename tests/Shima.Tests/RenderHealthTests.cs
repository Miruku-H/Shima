using System.IO;
using System.Runtime.InteropServices;
using Shima;
using Shima.Core;
using Shima.Tray;
using WinForms = System.Windows.Forms;

namespace Shima.Tests;

/// <summary>
/// Feature 2：DWM 崩溃 / WPF 渲染线程假死自愈 + 原生 WinForms 兜底托盘菜单回归测试。
/// </summary>
public sealed class RenderHealthTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(RenderHealthTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== DWM / 渲染线程自愈与 WinForms 兜底托盘回归自检 ===");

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
                Console.WriteLine($"  ✗ {name}{(string.IsNullOrEmpty(detail) ? "" : $" — {detail}")}");
            }
        }

        // ---- 1. HRESULT 分类（直接异常、内层包装、AggregateException、非渲染 COMException） ----
        {
            var uceRender = new COMException("UCEERR_RENDERTHREADFAILURE", RenderHealthGuard.UCEERR_RENDERTHREADFAILURE);
            var uceWin32 = new COMException("UCEERR_WIN32ERROR", RenderHealthGuard.UCEERR_WIN32ERROR);
            var milWin32 = new COMException("MILERR_WIN32ERROR", RenderHealthGuard.MILERR_WIN32ERROR);
            var d3dLost = new COMException("D3DERR_DEVICELOST", RenderHealthGuard.D3DERR_DEVICELOST);
            var d3dRemoved = new COMException("D3DERR_DEVICEREMOVED", RenderHealthGuard.D3DERR_DEVICEREMOVED);
            var wrappedInner = new InvalidOperationException("outer", new System.Windows.Markup.XamlParseException("mid", uceRender));
            var wrappedAgg = new AggregateException(new InvalidOperationException("ok"), d3dRemoved);
            var nonRenderCom = new COMException("E_FAIL", unchecked((int)0x80004005));
            var normalEx = new InvalidOperationException("normal");

            var allDirectDetected = RenderHealthGuard.IsRenderThreadFailure(uceRender)
                && RenderHealthGuard.IsRenderThreadFailure(uceWin32)
                && RenderHealthGuard.IsRenderThreadFailure(milWin32)
                && RenderHealthGuard.IsRenderThreadFailure(d3dLost)
                && RenderHealthGuard.IsRenderThreadFailure(d3dRemoved);
            var innerDetected = RenderHealthGuard.IsRenderThreadFailure(wrappedInner)
                && RenderHealthGuard.TryGetRenderFailureHResult(wrappedInner, out var hr)
                && hr == RenderHealthGuard.UCEERR_RENDERTHREADFAILURE;
            var aggDetected = RenderHealthGuard.IsRenderThreadFailure(wrappedAgg);
            var nonRenderRejected = !RenderHealthGuard.IsRenderThreadFailure(nonRenderCom)
                && !RenderHealthGuard.IsRenderThreadFailure(normalEx)
                && !RenderHealthGuard.IsRenderThreadFailure(null);
            var fatalWired = App.IsFatalException(uceRender)
                && App.IsFatalException(wrappedInner)
                && !App.IsFatalException(nonRenderCom);

            Check("HRESULT 分类精准覆盖 5 类 MIL/D3D 渲染故障（含内层与 AggregateException）且不误判普通 COMException",
                allDirectDetected && innerDetected && aggDetected && nonRenderRejected && fatalWired,
                $"direct={allDirectDetected}, inner={innerDetected}, agg={aggDetected}, rejected={nonRenderRejected}, fatal={fatalWired}");
        }

        // ---- 2. 防死循环预算（120 秒内允许 2 次、第 3 次拒绝、窗口过期后重置、零污染真实 %LOCALAPPDATA%） ----
        {
            var realStatePath = RenderHealthGuard.DefaultRecoveryStatePath;
            var realExistedBefore = File.Exists(realStatePath);
            var realBytesBefore = realExistedBefore ? File.ReadAllBytes(realStatePath) : null;

            var blockedDefaultWrite = false;
            try
            {
                _ = RenderHealthGuard.TryConsumeRecoveryBudget(DateTimeOffset.UtcNow, out _, stateFilePathOverride: null);
            }
            catch (InvalidOperationException)
            {
                blockedDefaultWrite = true;
            }

            var tempDir = Path.Combine(Path.GetTempPath(), $"shima-render-health-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var statePath = Path.Combine(tempDir, "recovery-state.json");
                var t0 = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

                var first = RenderHealthGuard.TryConsumeRecoveryBudget(t0, out var c1, statePath);
                var second = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(45), out var c2, statePath);
                var thirdDenied = !RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(90), out var c3, statePath);
                var afterFirstExpires = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(120), out var c4, statePath);
                var stillCapped = !RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(130), out var c5, statePath);
                var fullReset = RenderHealthGuard.TryConsumeRecoveryBudget(t0.AddSeconds(300), out var c6, statePath);

                var realExistedAfter = File.Exists(realStatePath);
                var realUntouched = realExistedBefore == realExistedAfter
                    && (!realExistedBefore || realBytesBefore!.AsSpan().SequenceEqual(File.ReadAllBytes(realStatePath)));

                Check("防死循环预算：120s 内 2 次放行/第 3 次拒绝/窗口过期重置且严防污染真实 %LOCALAPPDATA%",
                    blockedDefaultWrite && first && c1 == 1
                    && second && c2 == 2
                    && thirdDenied && c3 == 2
                    && afterFirstExpires && c4 == 2
                    && stillCapped && c5 == 2
                    && fullReset && c6 == 1
                    && realUntouched,
                    $"blocked={blockedDefaultWrite}, c=({c1},{c2},{c3},{c4},{c5},{c6}), ok=({first},{second},{thirdDenied},{afterFirstExpires},{stillCapped},{fullReset}), realUntouched={realUntouched}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        // ---- 3. --recovered CLI 参数解析 ----
        {
            var none = !RenderHealthGuard.IsRecoveredLaunch(null)
                && !RenderHealthGuard.IsRecoveredLaunch([])
                && !RenderHealthGuard.IsRecoveredLaunch(["--autostart", "--just-updated", "1.6.0"]);
            var exact = RenderHealthGuard.IsRecoveredLaunch(["--recovered"]);
            var caseInsensitive = RenderHealthGuard.IsRecoveredLaunch(["--autostart", "--RECOVERED"]);

            Check("--recovered 启动参数精确识别（忽略大小写）且不误匹配其它参数",
                none && exact && caseInsensitive,
                $"none={none}, exact={exact}, ci={caseInsensitive}");
        }

        // ---- 4. 一次性渲染探针：通过时立即摘除恢复 0% 空闲 vs 超时触发自愈与预算耗尽降级 ----
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"shima-probe-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var statePath = Path.Combine(tempDir, "recovery-state.json");
                var crashPath = Path.Combine(tempDir, "crash.log");

                // 4a. 探针通过：回调到达 -> 立即释放订阅、不触发重启、不标降级
                var unhooked = false;
                var relaunchCount = 0;
                Action? pendingFrame = null;
                using (var guard = new RenderHealthGuard(
                    requestRelaunch: (_, _) => relaunchCount++,
                    dwmPidProvider: () => 1000,
                    recoveryStatePathOverride: statePath,
                    crashLogPathOverride: crashPath,
                    probeTimeoutMs: 250,
                    subscribeTierChanged: false,
                    renderProbeStarterOverride: onFrame =>
                    {
                        pendingFrame = onFrame;
                        return new ProbeDisposable(() => unhooked = true);
                    }))
                {
                    guard.TriggerLivenessProbe("TestPass");
                    var inFlight = guard.IsProbeInFlight;
                    pendingFrame?.Invoke();
                    var clearedAfterFrame = !guard.IsProbeInFlight && unhooked && !guard.IsRenderDegraded && relaunchCount == 0;

                    Check("渲染存活探针通过：收到首帧即刻摘除回调（0% 空闲）、不触发重启",
                        inFlight && clearedAfterFrame,
                        $"inFlight={inFlight}, unhooked={unhooked}, degraded={guard.IsRenderDegraded}, relaunch={relaunchCount}");
                }

                // 4b. 探针超时：不回调 -> 超时触发降级并调用自愈重启 + 写入 crash.log (RenderRecovery)
                var timeoutUnhooked = false;
                var relaunchSignal = new ManualResetEventSlim(false);
                string? relaunchReason = null;
                var now = new DateTimeOffset(2026, 12, 23, 10, 10, 0, TimeSpan.Zero);
                using (var guard = new RenderHealthGuard(
                    requestRelaunch: (reason, _) =>
                    {
                        relaunchReason = reason;
                        relaunchSignal.Set();
                    },
                    dwmPidProvider: () => 1000,
                    utcNowProvider: () => now,
                    recoveryStatePathOverride: statePath,
                    crashLogPathOverride: crashPath,
                    probeTimeoutMs: 60,
                    subscribeTierChanged: false,
                    renderProbeStarterOverride: _ => new ProbeDisposable(() => timeoutUnhooked = true)))
                {
                    guard.TriggerLivenessProbe("TestTimeout");
                    var fired = relaunchSignal.Wait(1500);
                    var crashText = File.Exists(crashPath) ? File.ReadAllText(crashPath) : "";
                    var crashLogged = crashText.Contains("RenderRecovery", StringComparison.Ordinal)
                        && crashText.Contains("TestTimeout", StringComparison.Ordinal);

                    Check("渲染存活探针超时：标记降级、释放探针、触发自愈重启并写 RenderRecovery 诊断日志",
                        fired && guard.IsRenderDegraded && timeoutUnhooked
                        && relaunchReason is not null && relaunchReason.Contains("TestTimeout", StringComparison.Ordinal)
                        && crashLogged,
                        $"fired={fired}, degraded={guard.IsRenderDegraded}, unhooked={timeoutUnhooked}, reason={relaunchReason}, crashLogged={crashLogged}");
                }

                // 4c. 探针抛渲染 HRESULT -> 立即触发第 2 次自愈；随后预算耗尽的第 3 次不重启但保持降级态
                var exRelaunch = 0;
                using (var guard2 = new RenderHealthGuard(
                    requestRelaunch: (_, _) => exRelaunch++,
                    dwmPidProvider: () => 1000,
                    utcNowProvider: () => now.AddSeconds(10),
                    recoveryStatePathOverride: statePath,
                    crashLogPathOverride: crashPath,
                    probeTimeoutMs: 500,
                    subscribeTierChanged: false,
                    renderProbeStarterOverride: _ => throw new COMException("dead mil", RenderHealthGuard.UCEERR_RENDERTHREADFAILURE)))
                {
                    guard2.TriggerLivenessProbe("TestThrow");
                    Check("渲染探针抛 UCEERR_RENDERTHREADFAILURE 时立即触发自愈重启",
                        exRelaunch == 1 && guard2.IsRenderDegraded,
                        $"relaunch={exRelaunch}, degraded={guard2.IsRenderDegraded}");
                }

                var exhaustedRelaunch = 0;
                var exhaustedDone = new ManualResetEventSlim(false);
                using (var guard3 = new RenderHealthGuard(
                    requestRelaunch: (_, _) => exhaustedRelaunch++,
                    dwmPidProvider: () => 1000,
                    utcNowProvider: () => now.AddSeconds(20),
                    recoveryStatePathOverride: statePath,
                    crashLogPathOverride: crashPath,
                    probeTimeoutMs: 50,
                    subscribeTierChanged: false,
                    renderProbeStarterOverride: _ => new ProbeDisposable(() => exhaustedDone.Set())))
                {
                    guard3.TriggerLivenessProbe("TestBudgetExhausted");
                    var timedOut = exhaustedDone.Wait(1500);
                    Thread.Sleep(30);
                    Check("防死循环预算耗尽时不再循环重启，且保持 IsRenderDegraded=true 以切换 WinForms 托盘菜单",
                        timedOut && exhaustedRelaunch == 0 && guard3.IsRenderDegraded,
                        $"timedOut={timedOut}, relaunch={exhaustedRelaunch}, degraded={guard3.IsRenderDegraded}");
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        // ---- 5. DWM PID 变更触发探针 + 桌面暂停延后恢复 ----
        {
            var livePid = RenderHealthGuard.TryGetCurrentSessionDwmPid();
            var simulatedPid = 1000;
            var desktopPaused = false;
            var probeStarts = 0;
            Action? lastFrameCallback = null;
            long tickMs = 0;

            using var guard = new RenderHealthGuard(
                dwmPidProvider: () => simulatedPid,
                isDesktopPaused: () => desktopPaused,
                recoveryStatePathOverride: Path.Combine(Path.GetTempPath(), $"shima-rh-dwm-{Guid.NewGuid():N}", "recovery-state.json"),
                crashLogPathOverride: Path.Combine(Path.GetTempPath(), $"shima-rh-dwm-{Guid.NewGuid():N}", "crash.log"),
                tickMsProvider: () => tickMs,
                probeTimeoutMs: 5000,
                subscribeTierChanged: false,
                renderProbeStarterOverride: onFrame =>
                {
                    probeStarts++;
                    lastFrameCallback = onFrame;
                    return new ProbeDisposable(() => { });
                });

            var initialCaptured = guard.LastKnownDwmPid == 1000;
            var stableNoTrigger = !guard.CheckDwmRestart("Stable") && probeStarts == 0;

            // DWM 重启（PID 1000 -> 2048）立刻触发一次性探针
            simulatedPid = 2048;
            var restartDetected = guard.CheckDwmRestart("SimulatedCrash") && probeStarts == 1 && guard.LastKnownDwmPid == 2048;
            lastFrameCallback?.Invoke();

            // 锁屏/熄屏暂停期间不误报，恢复桌面后补测
            desktopPaused = true;
            simulatedPid = 3096;
            var deferredWhilePaused = guard.CheckDwmRestart("WhileLocked") && probeStarts == 1 && !guard.IsProbeInFlight;
            desktopPaused = false;
            guard.OnDesktopResumed();
            var resumedProbed = probeStarts == 2;
            lastFrameCallback?.Invoke();

            // GuardTick 节流保护（<2500ms 跳过）
            simulatedPid = 4096;
            tickMs = 1000;
            guard.OnGuardTick(); // 首次记录 tickMs=1000 并检测 3096->4096
            var guardTick1 = probeStarts == 3;
            lastFrameCallback?.Invoke();
            simulatedPid = 5120;
            tickMs = 2000; // 仅过 1000ms，应节流跳过
            guard.OnGuardTick();
            var guardTickThrottled = probeStarts == 3;
            tickMs = 4000; // 超过 2500ms，放行检测 4096->5120
            guard.OnGuardTick();
            var guardTick2 = probeStarts == 4;
            lastFrameCallback?.Invoke();

            Check("DWM PID 变更立即触发一次性探针，锁屏期间延后不误报，GuardTick 带 2500ms 节流（本机读取零异常）",
                initialCaptured && stableNoTrigger && restartDetected
                && deferredWhilePaused && resumedProbed
                && guardTick1 && guardTickThrottled && guardTick2,
                $"livePid={livePid?.ToString() ?? "null"}, init={initialCaptured}, stable={stableNoTrigger}, restart={restartDetected}, defer={deferredWhilePaused}, resume={resumedProbed}, gt=({guardTick1},{guardTickThrottled},{guardTick2})");
        }

        // ---- 6. 托盘 COMException 恢复判据 + 原生 WinForms ContextMenuStrip（3 项：Restart / Toggle / Quit） ----
        {
            var comRender = new COMException("UCEERR_RENDERTHREADFAILURE", RenderHealthGuard.UCEERR_RENDERTHREADFAILURE);
            var recoverableCom = TrayIconHost.IsRecoverablePopupShowException(comRender);
            var attempts = 0;
            var discards = 0;
            var fellBackImmediately = !TrayIconHost.TryShowPopup(
                () => { attempts++; throw comRender; },
                () => discards++,
                out var captured)
                && attempts == 1 && discards == 1 && ReferenceEquals(captured, comRender);

            var staOk = false;
            var staDetail = "";
            var sta = new Thread(() =>
            {
                var prevLang = Loc.Current;
                try
                {
                    var restartHits = 0;
                    var toggleHits = 0;
                    var exitHits = 0;
                    var cfg = new AppConfig { IsReadOnly = true };
                    var bridge = new SettingsBridge
                    {
                        Config = cfg,
                        ToggleExpanded = () => toggleHits++,
                        Restart = () => restartHits++,
                        Exit = () => exitHits++,
                        SetDotMode = _ => { },
                        SetPulse = _ => { },
                        SetAirPodsEarDetection = _ => { },
                        SetLyrics = _ => { },
                        SetLyricTranslation = _ => { },
                        SetLyricOffset = _ => { },
                        SetWeather = _ => { },
                        SetLocation = (_, _, _) => { },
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

                    Loc.SetLanguage(UiLanguage.En, notify: false);
                    using var enMenu = TrayIconHost.CreateFallbackMenu(bridge);
                    var enOk = enMenu is WinForms.ContextMenuStrip
                        && enMenu.Items.Count == 3
                        && enMenu.Items[0].Text == "Restart Shima"
                        && enMenu.Items[1].Text == "Toggle Island"
                        && enMenu.Items[2].Text == "Quit Shima";

                    ((WinForms.ToolStripMenuItem)enMenu.Items[0]).PerformClick();
                    ((WinForms.ToolStripMenuItem)enMenu.Items[1]).PerformClick();
                    ((WinForms.ToolStripMenuItem)enMenu.Items[2]).PerformClick();
                    var clicksOk = restartHits == 1 && toggleHits == 1 && exitHits == 1;

                    Loc.SetLanguage(UiLanguage.Zh, notify: false);
                    using var zhMenu = TrayIconHost.CreateFallbackMenu(bridge);
                    var zhOk = zhMenu.Items.Count == 3
                        && zhMenu.Items[0].Text == "重新启动 Shima"
                        && zhMenu.Items[1].Text == "展开 / 收起灵动岛"
                        && zhMenu.Items[2].Text == "退出 Shima";

                    staOk = enOk && clicksOk && zhOk;
                    staDetail = $"en={enOk}, clicks=({restartHits},{toggleHits},{exitHits}), zh={zhOk}";
                }
                finally
                {
                    Loc.SetLanguage(prevLang, notify: false);
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            Check("托盘 COMException 立即降级至纯 WinForms ContextMenuStrip（Restart / Toggle / Quit 三项双语与点击接线）",
                recoverableCom && fellBackImmediately && staOk,
                $"recoverable={recoverableCom}, immediateFallback={fellBackImmediately}, sta=({staDetail})");
        }

        Console.WriteLine($"结果：{pass} 通过，{fail} 失败");
        return fail == 0;
    }

    private sealed class ProbeDisposable(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                onDispose();
        }
    }
}
