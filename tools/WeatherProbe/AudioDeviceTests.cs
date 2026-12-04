using System.Runtime.InteropServices;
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

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }
}
