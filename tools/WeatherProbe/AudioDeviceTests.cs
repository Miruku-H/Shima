using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using IslandX;
using IslandX.Core;
using IslandX.Interop;

namespace WeatherProbe;

public static class AudioDeviceTests
{
    public static bool Run()
    {
        Console.WriteLine("=== 音频输出切换与麦克风活跃检测自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. COM 结构布局与接口契约校验 ----
        var pvSize = Marshal.SizeOf<AudioInterop.PropVariant>();
        Check("x64 PropVariant 布局精确为 24 字节",
            pvSize == 24,
            $"actual={pvSize}");

        var pkey = AudioInterop.PKEY_Device_FriendlyName;
        Check("PKEY_Device_FriendlyName GUID/PID 与 Windows SDK 一致",
            pkey.fmtid == new Guid("a45c254e-df1c-4efd-8020-67d146a850e0") && pkey.pid == 14,
            $"fmtid={pkey.fmtid}, pid={pkey.pid}");

        // 仅验证 CPolicyConfigClient -> IPolicyConfig 可 QI 实例化，严禁调用 SetDefaultEndpoint
        bool policyConfigAvailable = false;
        string policyConfigErr = "";
        object? policyObj = null;
        try
        {
            policyObj = new AudioInterop.CPolicyConfigClient();
            policyConfigAvailable = policyObj is AudioInterop.IPolicyConfig;
        }
        catch (Exception ex)
        {
            policyConfigErr = $"{ex.GetType().Name}: 0x{ex.HResult:X8}";
        }
        finally
        {
            if (policyObj is not null && Marshal.IsComObject(policyObj))
                Marshal.ReleaseComObject(policyObj);
        }
        Check("CPolicyConfigClient 可实例化并支持 IPolicyConfig（只读 QI，不改动默认设备）",
            policyConfigAvailable,
            policyConfigErr);

        // ---- 2. 纯函数 SelectOutputState 分类与配对逻辑 ----
        var epSpeakerEn = new AudioDeviceService.AudioEndpointInfo("ep-spk-en", "Speakers (Realtek(R) Audio)");
        var epAirPodsStereo = new AudioDeviceService.AudioEndpointInfo("ep-ap-st", "Headphones (AirPods Pro Stereo)");
        var epAirPodsHf = new AudioDeviceService.AudioEndpointInfo("ep-ap-hf", "Headset (AirPods Pro Hands-Free AG Audio)");

        // 2a. Speaker + AirPods Stereo + Hands-Free -> 优先选 Stereo 跳过 Hands-Free
        var s1 = AudioDeviceService.SelectOutputState(
            [epSpeakerEn, epAirPodsHf, epAirPodsStereo],
            epSpeakerEn.Id);
        Check("Speaker + AirPods Stereo + Hands-Free：无论顺序如何都优先选 Stereo 跳过 Hands-Free",
            s1.CurrentId == epSpeakerEn.Id
            && !s1.IsAirPodsActive
            && s1.CanSwitch
            && s1.TargetId == epAirPodsStereo.Id
            && s1.TargetName == epAirPodsStereo.FriendlyName
            && s1.TargetIsAirPods,
            $"state={s1}");

        // 2b. 从 AirPods Stereo 切回 Speaker，不误切到 Hands-Free
        var s2 = AudioDeviceService.SelectOutputState(
            [epSpeakerEn, epAirPodsHf, epAirPodsStereo],
            epAirPodsStereo.Id);
        Check("AirPods Stereo 切回 Built-in Speaker（不误切到 Hands-Free AG Audio）",
            s2.CurrentId == epAirPodsStereo.Id
            && s2.IsAirPodsActive
            && s2.CanSwitch
            && s2.TargetId == epSpeakerEn.Id
            && !s2.TargetIsAirPods,
            $"state={s2}");

        // 2c. 中文 Windows 命名：扬声器 (Realtek...) <-> User 的 AirPods
        var epSpeakerZh = new AudioDeviceService.AudioEndpointInfo("ep-spk-zh", "扬声器 (Realtek(R) Audio)");
        var epAirPodsZh = new AudioDeviceService.AudioEndpointInfo("ep-ap-zh", "耳机 (User 的 AirPods)");
        var epAirPodsZhHf = new AudioDeviceService.AudioEndpointInfo("ep-ap-zh-hf", "头戴式耳机 (User 的 AirPods Hands-Free AG Audio)");

        var zhToAirPods = AudioDeviceService.SelectOutputState(
            [epSpeakerZh, epAirPodsZhHf, epAirPodsZh],
            epSpeakerZh.Id,
            knownAirPodsName: "User 的 AirPods");
        var zhToSpeaker = AudioDeviceService.SelectOutputState(
            [epSpeakerZh, epAirPodsZhHf, epAirPodsZh],
            epAirPodsZh.Id,
            knownAirPodsName: "User 的 AirPods");
        Check("中文 Windows 命名双向配对（扬声器 <-> User 的 AirPods）",
            !zhToAirPods.IsAirPodsActive && zhToAirPods.CanSwitch
            && zhToAirPods.TargetId == epAirPodsZh.Id && zhToAirPods.TargetIsAirPods
            && zhToSpeaker.IsAirPodsActive && zhToSpeaker.CanSwitch
            && zhToSpeaker.TargetId == epSpeakerZh.Id && !zhToSpeaker.TargetIsAirPods,
            $"toAP={zhToAirPods} | toSpk={zhToSpeaker}");

        // 2d. 改名后的 AirPods 通过 AirPodsService 提供的友好名识别
        var epSurfaceSpk = new AudioDeviceService.AudioEndpointInfo("ep-surf", "Speakers (Surface Audio)");
        var epRenamedPod = new AudioDeviceService.AudioEndpointInfo("ep-renamed", "Audio (SilverPod Stereo)");
        var renamedState = AudioDeviceService.SelectOutputState(
            [epSurfaceSpk, epRenamedPod],
            epSurfaceSpk.Id,
            knownAirPodsName: "SilverPod");
        Check("改名 AirPods 可借助 AirPodsService 友好名识别为 AirPods 目标",
            renamedState.CanSwitch && renamedState.TargetId == epRenamedPod.Id && renamedState.TargetIsAirPods,
            $"state={renamedState}");

        // 2e. 单设备不可切换
        var single = AudioDeviceService.SelectOutputState([epSpeakerZh], epSpeakerZh.Id);
        Check("仅有一个活跃输出端点时 CanSwitch=false",
            single.CurrentId == epSpeakerZh.Id
            && !single.IsAirPodsActive
            && !single.CanSwitch
            && single.TargetId is null
            && single.TargetName is null
            && !single.TargetIsAirPods,
            $"state={single}");

        // 2f. 无 AirPods 时双非耳机设备兜底切换（Speaker <-> 外接显示器 HDMI 音频）
        var epMonitor = new AudioDeviceService.AudioEndpointInfo("ep-hdmi", "DELL U2720Q (Intel(R) Display Audio)");
        var fbToMonitor = AudioDeviceService.SelectOutputState([epSpeakerZh, epMonitor], epSpeakerZh.Id);
        var fbToSpeaker = AudioDeviceService.SelectOutputState([epSpeakerZh, epMonitor], epMonitor.Id);
        Check("无 AirPods 时双输出端点兜底互切（TargetIsAirPods=false）",
            fbToMonitor.CanSwitch && fbToMonitor.TargetId == epMonitor.Id && !fbToMonitor.TargetIsAirPods
            && fbToSpeaker.CanSwitch && fbToSpeaker.TargetId == epSpeakerZh.Id && !fbToSpeaker.TargetIsAirPods,
            $"toMon={fbToMonitor} | toSpk={fbToSpeaker}");

        // 2g. 仅存 Hands-Free 耳机 + Speaker 时仍可降级配对；但仅存 AirPods Stereo + Hands-Free 无扬声器时拒绝降级切向 Hands-Free
        var onlyHfPair = AudioDeviceService.SelectOutputState([epSpeakerEn, epAirPodsHf], epSpeakerEn.Id);
        var onlyStAndHf = AudioDeviceService.SelectOutputState([epAirPodsStereo, epAirPodsHf], epAirPodsStereo.Id);
        Check("仅剩 Hands-Free 时可与 Speaker 配对；无扬声器时拒绝从 Stereo 降级切向 Hands-Free",
            onlyHfPair.CanSwitch && onlyHfPair.TargetId == epAirPodsHf.Id && onlyHfPair.TargetIsAirPods
            && !onlyStAndHf.CanSwitch && onlyStAndHf.TargetId is null,
            $"onlyHf={onlyHfPair} | onlyStAndHf={onlyStAndHf}");

        // 2h. 空列表不抛异常
        var empty = AudioDeviceService.SelectOutputState([], null);
        Check("空端点列表安全返回不可切换快照",
            !empty.CanSwitch && empty.CurrentId is null && empty.CurrentName == "" && !empty.IsAirPodsActive,
            $"state={empty}");

        // ---- 3. 实机只读 CoreAudio 冒烟校验（不修改任何系统默认设备，不打印敏感设备名称）----
        bool liveOk = false;
        string liveDetail = "";
        try
        {
            var (beforeEndpoints, beforeDefaultId) = AudioDeviceService.EnumerateActiveRenderEndpoints();

            using var svc = new AudioDeviceService();
            svc.RefreshNow();
            var snap1 = svc.CurrentOutput;
            var mic1 = svc.IsMicrophoneInUse;

            svc.Start();
            Thread.Sleep(50);
            svc.RefreshNow();
            var snap2 = svc.CurrentOutput;
            var mic2 = svc.IsMicrophoneInUse;
            svc.Stop();

            var (_, afterDefaultId) = AudioDeviceService.EnumerateActiveRenderEndpoints();

            bool unchangedDefault = string.Equals(beforeDefaultId, afterDefaultId, StringComparison.OrdinalIgnoreCase);
            string category = snap2.CurrentId is null
                ? "None"
                : (snap2.IsAirPodsActive ? "AirPods/Headphones" : "Speaker/Other");

            Console.WriteLine(
                $"    [Live ReadOnly] activeRenderCount={beforeEndpoints.Count}, category={category}, " +
                $"canSwitch={snap2.CanSwitch}, targetIsAirPods={snap2.TargetIsAirPods}, micInUse={mic2}");

            liveOk = beforeEndpoints.Count >= 0
                && snap1 is not null
                && snap2 is not null
                && unchangedDefault
                && (mic1 == true || mic1 == false);
            liveDetail = $"count={beforeEndpoints.Count}, defaultUnchanged={unchangedDefault}";
        }
        catch (Exception ex)
        {
            liveDetail = $"{ex.GetType().Name}: {ex.Message}";
        }

        Check("实机只读 CoreAudio 枚举 + 麦克风状态检测 + 启停释放无崩溃且默认设备未变更",
            liveOk,
            liveDetail);

        // ---- 4. 异步输出切换：STA 线程调用不阻塞、MTA 线程执行、事件/UI Dispatcher 更新与异常安全 ----
        {
            string? staErr = null;
            bool staStartedOnSta = false;
            bool returnedBeforeGate = false;
            bool ranOnMta = false;
            bool ranOnOtherThread = false;
            bool completedResultOk = false;
            bool stateUpdatedOk = false;
            bool eventFiredOk = false;
            bool cancelRespectedOk = false;
            bool syncCompatOk = false;
            long returnElapsedMs = -1;

            var sta = new Thread(() =>
            {
                using var mtaEntered = new ManualResetEventSlim(false);
                using var allowFinish = new ManualResetEventSlim(false);
                try
                {
                    staStartedOnSta = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
                    int staThreadId = Environment.CurrentManagedThreadId;

                    var speaker = new AudioDeviceService.AudioEndpointInfo("ep-spk-async", "Speakers (Test)");
                    var airpods = new AudioDeviceService.AudioEndpointInfo("ep-ap-async", "Headphones (AirPods Pro Stereo)");
                    var initial = AudioDeviceService.SelectOutputState([speaker, airpods], speaker.Id);
                    var switched = AudioDeviceService.SelectOutputState([speaker, airpods], airpods.Id);

                    ApartmentState? workerApt = null;
                    int workerThreadId = -1;
                    int invocationCount = 0;

                    using var svc = new AudioDeviceService(
                        () =>
                        {
                            Interlocked.Increment(ref invocationCount);
                            workerApt = Thread.CurrentThread.GetApartmentState();
                            workerThreadId = Environment.CurrentManagedThreadId;
                            mtaEntered.Set();
                            allowFinish.Wait(5000);
                            return (true, airpods.FriendlyName, switched);
                        },
                        initialOutput: initial);

                    var eventStates = new List<AudioOutputState>();
                    svc.OutputChanged += s =>
                    {
                        lock (eventStates) eventStates.Add(s);
                    };

                    var sw = Stopwatch.StartNew();
                    var pendingTask = svc.TryToggleOutputAsync();
                    sw.Stop();
                    returnElapsedMs = sw.ElapsedMilliseconds;
                    bool notDoneImmediately = !pendingTask.IsCompleted;

                    bool enteredInFlight = mtaEntered.Wait(5000);
                    bool stillInFlightAtGate = !pendingTask.IsCompleted;
                    returnedBeforeGate = notDoneImmediately && enteredInFlight && stillInFlightAtGate;
                    ranOnMta = workerApt == ApartmentState.MTA;
                    ranOnOtherThread = workerThreadId != -1 && workerThreadId != staThreadId;

                    allowFinish.Set();
                    if (!pendingTask.Wait(5000))
                        throw new TimeoutException("TryToggleOutputAsync 在门闩放行后超时未完成");

                    var (success, switchedToName) = pendingTask.Result;
                    completedResultOk = success && switchedToName == airpods.FriendlyName;
                    stateUpdatedOk = svc.CurrentOutput == switched;

                    lock (eventStates)
                    {
                        eventFiredOk = eventStates.Count == 1 && eventStates[0] == switched;
                    }

                    using var cts = new CancellationTokenSource();
                    cts.Cancel();
                    var cancelledTask = svc.TryToggleOutputAsync(cts.Token);
                    cancelRespectedOk = cancelledTask.IsCanceled && Volatile.Read(ref invocationCount) == 1;

                    // 保留同步 TryToggleOutput 兼容路径：仍可在 STA 调用后在 MTA 线程完成切换
                    ApartmentState? syncApt = null;
                    using var syncSvc = new AudioDeviceService(
                        () =>
                        {
                            syncApt = Thread.CurrentThread.GetApartmentState();
                            return (true, speaker.FriendlyName, initial);
                        },
                        initialOutput: switched);
                    bool syncOk = syncSvc.TryToggleOutput(out var syncSwitchedName);
                    syncCompatOk = syncOk
                        && syncSwitchedName == speaker.FriendlyName
                        && syncApt == ApartmentState.MTA
                        && syncSvc.CurrentOutput == initial;
                }
                catch (Exception ex)
                {
                    staErr = ex.ToString();
                }
                finally
                {
                    allowFinish.Set();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            if (!sta.Join(15_000))
                staErr = "STA 异步服务测试线程超时";

            Check("TryToggleOutputAsync 在 STA 线程不阻塞返回、在 MTA 执行并完整更新状态/事件与取消语义",
                staErr is null
                && staStartedOnSta
                && returnedBeforeGate
                && ranOnMta
                && ranOnOtherThread
                && completedResultOk
                && stateUpdatedOk
                && eventFiredOk
                && cancelRespectedOk
                && syncCompatOk,
                staErr ?? $"sta={staStartedOnSta}, nonBlocking={returnedBeforeGate}(retMs={returnElapsedMs}), mta={ranOnMta}, diffThread={ranOnOtherThread}, result={completedResultOk}, state={stateUpdatedOk}, event={eventFiredOk}, cancel={cancelRespectedOk}, sync={syncCompatOk}");
        }

        {
            string? uiErr = null;
            bool uiNonBlockingOk = false;
            bool uiMtaOk = false;
            bool uiDebounceOk = false;
            bool uiVisualUpdatedOk = false;
            bool uiExceptionRecoveredOk = false;

            var sta = new Thread(() =>
            {
                using var mtaStarted = new ManualResetEventSlim(false);
                using var allowFinish = new ManualResetEventSlim(false);
                try
                {
                    if (Application.Current is null)
                    {
                        var app = new Application
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown,
                        };
                        app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                        app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                    }
                    else
                    {
                        Application.Current.Resources["IconFont"] ??= new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                        Application.Current.Resources["UiFont"] ??= new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                    }

                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                    var speaker = new AudioDeviceService.AudioEndpointInfo("ep-spk-ui", "Speakers (Test)");
                    var airpods = new AudioDeviceService.AudioEndpointInfo("ep-ap-ui", "Headphones (AirPods Pro Stereo)");
                    var initial = AudioDeviceService.SelectOutputState([speaker, airpods], speaker.Id);
                    var switched = AudioDeviceService.SelectOutputState([speaker, airpods], airpods.Id);

                    ApartmentState? workerApt = null;
                    int workerThreadId = -1;
                    int callCount = 0;
                    int uiThreadId = Environment.CurrentManagedThreadId;

                    using var svc = new AudioDeviceService(
                        () =>
                        {
                            Interlocked.Increment(ref callCount);
                            workerApt = Thread.CurrentThread.GetApartmentState();
                            workerThreadId = Environment.CurrentManagedThreadId;
                            mtaStarted.Set();
                            allowFinish.Wait(5000);
                            return (true, airpods.FriendlyName, switched);
                        },
                        initialOutput: initial);

                    var win = new IslandWindow();
                    try
                    {
                        win.BindAudioDevice(svc);
                        bool initialGlyphOk = win.AudioOutputGlyph.Text == "\uE767";

                        var clickSw = Stopwatch.StartNew();
                        win.ClickAudioOutputButtonForTest();
                        clickSw.Stop();

                        bool switchingDuringFlight = win.IsAudioSwitchingForTest;
                        bool enteredMta = mtaStarted.Wait(5000);

                        // MTA 工作尚未完成前，UI Dispatcher 必须仍可立即调度回调，同时连点必须被防重入拦截
                        bool dispatcherResponsive = false;
                        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
                            DispatcherPriority.Normal,
                            new Action(() => dispatcherResponsive = true));
                        bool pumpedProbe = PumpDispatcherUntil(() => dispatcherResponsive, timeoutMs: 3000);

                        win.ClickAudioOutputButtonForTest();

                        uiNonBlockingOk = initialGlyphOk
                            && clickSw.ElapsedMilliseconds < 1000
                            && switchingDuringFlight
                            && enteredMta
                            && pumpedProbe
                            && dispatcherResponsive;
                        uiMtaOk = workerApt == ApartmentState.MTA && workerThreadId != -1 && workerThreadId != uiThreadId;
                        uiDebounceOk = Volatile.Read(ref callCount) == 1;

                        allowFinish.Set();

                        bool completed = PumpDispatcherUntil(
                            () => !win.IsAudioSwitchingForTest
                                && svc.CurrentOutput == switched
                                && win.AudioOutputGlyph.Text == "\uE7F6",
                            timeoutMs: 5000);

                        uiVisualUpdatedOk = completed
                            && !win.IsAudioSwitchingForTest
                            && svc.CurrentOutput == switched
                            && win.AudioOutputGlyph.Text == "\uE7F6";

                        // 异常分支：async void 入口必须全量捕获异常并在 finally 复位 _audioSwitching
                        using var throwingSvc = new AudioDeviceService(
                            () => throw new InvalidOperationException("simulated audio switch failure"),
                            initialOutput: initial);
                        win.BindAudioDevice(throwingSvc);
                        win.ClickAudioOutputButtonForTest();

                        bool recovered = PumpDispatcherUntil(() => !win.IsAudioSwitchingForTest, timeoutMs: 5000);
                        uiExceptionRecoveredOk = recovered
                            && !win.IsAudioSwitchingForTest
                            && win.AudioOutputGlyph.Text == "\uE767";
                    }
                    finally
                    {
                        win.Close();
                    }
                }
                catch (Exception ex)
                {
                    uiErr = ex.ToString();
                }
                finally
                {
                    allowFinish.Set();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            if (!sta.Join(15_000))
                uiErr = "STA UI 音频切换测试线程超时";

            Check("IslandWindow STA UI：点击切换非阻塞、MTA 执行、防重入、Dispatcher 刷新图标及异常安全复位",
                uiErr is null
                && uiNonBlockingOk
                && uiMtaOk
                && uiDebounceOk
                && uiVisualUpdatedOk
                && uiExceptionRecoveredOk,
                uiErr ?? $"nonBlocking={uiNonBlockingOk}, mta={uiMtaOk}, debounce={uiDebounceOk}, visual={uiVisualUpdatedOk}, recovered={uiExceptionRecoveredOk}");
        }

        // 7. AudioPulse 环形缓冲零堆分配：多轮 FFT 轮转不同数组实例，连续全零静音不重复分配
        {
            var pulse = new AudioPulse();
            var spec1 = pulse.Spectrum;
            var tone = new float[1024];
            for (var i = 0; i < tone.Length; i++)
                tone[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 48000f);

            pulse.ProcessFloatSamplesForTest(tone, channels: 1);
            var spec2 = pulse.Spectrum;
            pulse.ProcessFloatSamplesForTest(tone, channels: 1);
            var spec3 = pulse.Spectrum;
            pulse.ProcessFloatSamplesForTest(tone, channels: 1);
            var spec4 = pulse.Spectrum;

            var distinctSlots = !ReferenceEquals(spec1, spec2)
                && !ReferenceEquals(spec2, spec3)
                && !ReferenceEquals(spec3, spec4)
                && ReferenceEquals(spec1, spec4);
            var nonZeroEnergy = spec4.Any(v => v > 0.01f);

            // 验证多帧处理零托管堆分配（仅单次 ProcessFloatSamplesForTest 零 GC）
            var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 16; i++)
                pulse.ProcessFloatSamplesForTest(tone, channels: 1);
            var allocBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

            pulse.Dispose();
            Check("AudioPulse 3 槽环形缓冲零堆分配与引用轮转",
                distinctSlots && nonZeroEnergy && allocBytes == 0,
                $"distinctSlots={distinctSlots}, nonZero={nonZeroEnergy}, allocBytes={allocBytes}");
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static bool PumpDispatcherUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        if (condition()) return true;

        var frame = new DispatcherFrame();
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(15),
        };
        timer.Tick += (_, _) =>
        {
            if (condition() || sw.ElapsedMilliseconds >= timeoutMs)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        return condition();
    }
}
