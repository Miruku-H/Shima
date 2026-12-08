using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using IslandX.Interop;

namespace IslandX.Core;

/// <summary>
/// 当前音频输出端点与一键切换目标的状态快照。
/// </summary>
public sealed record AudioOutputState(
    string? CurrentId,
    string CurrentName,
    bool IsAirPodsActive,
    bool CanSwitch,
    string? TargetId,
    string? TargetName,
    bool TargetIsAirPods);

/// <summary>
/// 零依赖 CoreAudio 输出端点切换服务（Built-in Speaker &lt;-&gt; AirPods / 耳机）与实时麦克风占用检测器。
/// 所有 COM 访问均在 MTA 安全路径执行，所有中间接口在 finally 中显式释放以杜绝长期运行泄漏。
/// </summary>
public sealed class AudioDeviceService : IDisposable
{
    internal sealed record AudioEndpointInfo(string Id, string FriendlyName);

    private static readonly AudioOutputState EmptyOutput = new(
        CurrentId: null,
        CurrentName: "",
        IsAirPodsActive: false,
        CanSwitch: false,
        TargetId: null,
        TargetName: null,
        TargetIsAirPods: false);

    // 麦克风会话轮询：隐私气泡另有 ConsentStore 注册表变更通知兜底即时性；
    // 端点通知已挂载且无麦克风占用时退避至 5s（60s 做一次防漏全刷新），麦克风占用期间切回 2s 快速侦测结束。
    private static readonly TimeSpan MicPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IdleMicPollInterval = TimeSpan.FromSeconds(5);
    private const int FullRefreshEveryNTicks = 3;
    private const int RegisteredFullRefreshEveryNTicks = 12;
    private const int RefreshModeNone = 0;
    private const int RefreshModeMicOnly = 1;
    private const int RefreshModeFull = 2;

    private readonly AirPodsService? _airPods;
    private readonly Func<(bool Success, string? SwitchedToName, AudioOutputState? UpdatedOutput)>? _toggleOutputOverride;
    private readonly object _lifecycleLock = new();
    private readonly object _stateLock = new();

    private AudioOutputState _currentOutput = EmptyOutput;
    private bool _isMicrophoneInUse;
    private string? _lastKnownAirPodsName;

    private AudioInterop.IMMDeviceEnumerator? _notifyEnumerator;
    private EndpointNotificationClient? _notificationClient;
    private System.Threading.Timer? _pollTimer;

    private bool _running;
    private bool _disposed;
    private long _generation;
    private int _refreshRunning;
    private int _pendingRefreshMode;
    private int _pollTickCount;
    private TimeSpan _currentPollInterval = MicPollInterval;

    public AudioDeviceService(AirPodsService? airPods = null)
    {
        _airPods = airPods;
    }

    internal AudioDeviceService(
        Func<(bool Success, string? SwitchedToName, AudioOutputState? UpdatedOutput)> toggleOutputOverride,
        AudioOutputState? initialOutput = null,
        AirPodsService? airPods = null)
    {
        _airPods = airPods;
        _toggleOutputOverride = toggleOutputOverride ?? throw new ArgumentNullException(nameof(toggleOutputOverride));
        if (initialOutput is not null)
            _currentOutput = initialOutput;
    }

    public AudioOutputState CurrentOutput
    {
        get
        {
            lock (_stateLock) return _currentOutput;
        }
    }

    public bool IsMicrophoneInUse
    {
        get
        {
            lock (_stateLock) return _isMicrophoneInUse;
        }
    }

    public event Action<AudioOutputState>? OutputChanged;

    public event Action<bool>? MicrophoneInUseChanged;

    public void Start()
    {
        long generation;
        lock (_lifecycleLock)
        {
            if (_disposed || _running) return;

            _running = true;
            generation = ++_generation;
            Interlocked.Exchange(ref _pollTickCount, 0);
            Interlocked.Exchange(ref _pendingRefreshMode, RefreshModeNone);

            if (_airPods is not null)
            {
                _lastKnownAirPodsName = GetConnectedAirPodsName();
                _airPods.StatusChanged += OnAirPodsStatusChanged;
                _airPods.LidOpenedOrConnected += OnAirPodsStatusChanged;
                _airPods.Disconnected += OnAirPodsDisconnected;
            }
        }

        // 在线程池（MTA）上异步注册 CoreAudio 端点通知回调并完成首轮状态快照，
        // 不阻塞调用方（启动时为 UI 线程）；首轮快照通过 OutputChanged / MicrophoneInUseChanged 事件送达
        _ = Task.Run(() =>
        {
            AudioInterop.IMMDeviceEnumerator? enumerator = null;
            EndpointNotificationClient? client = null;
            bool registered = false;

            try
            {
                enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
                client = new EndpointNotificationClient(this, generation);
                if (enumerator.RegisterEndpointNotificationCallback(client) == 0)
                {
                    registered = true;
                }
            }
            catch (Exception ex)
            {
                Diag.Log($"[AudioDevice] 注册端点通知失败: 0x{ex.HResult:X8}");
            }

            lock (_lifecycleLock)
            {
                if (_disposed || !_running || _generation != generation)
                {
                    // Start 期间已收到 Stop/Dispose，立即清理刚创建的 COM 对象
                    ReleaseNotificationRegistration(enumerator, registered ? client : null);
                    return;
                }

                if (registered)
                {
                    _notifyEnumerator = enumerator;
                    _notificationClient = client;
                }
                else
                {
                    ReleaseNotificationRegistration(enumerator, null);
                }

                var initialPollInterval = registered ? IdleMicPollInterval : MicPollInterval;
                _currentPollInterval = initialPollInterval;
                _pollTimer = new System.Threading.Timer(
                    OnPollTimerTick,
                    generation,
                    initialPollInterval,
                    initialPollInterval);
            }

            // 首轮完整快照（受 generation 保护，Stop/Dispose 后自动跳过）
            ScheduleRefresh(generation, fullRefresh: true);
        });
    }

    public void Stop()
    {
        AudioInterop.IMMDeviceEnumerator? enumerator;
        EndpointNotificationClient? client;
        System.Threading.Timer? timer;

        lock (_lifecycleLock)
        {
            if (!_running && _pollTimer is null && _notifyEnumerator is null && _notificationClient is null)
                return;

            _running = false;
            _generation++;
            Interlocked.Exchange(ref _pendingRefreshMode, RefreshModeNone);
            Interlocked.Exchange(ref _pollTickCount, 0);

            if (_airPods is not null)
            {
                _airPods.StatusChanged -= OnAirPodsStatusChanged;
                _airPods.LidOpenedOrConnected -= OnAirPodsStatusChanged;
                _airPods.Disconnected -= OnAirPodsDisconnected;
            }

            timer = _pollTimer;
            _pollTimer = null;

            enumerator = _notifyEnumerator;
            _notifyEnumerator = null;

            client = _notificationClient;
            _notificationClient = null;
        }

        try { timer?.Dispose(); } catch { }

        if (enumerator is not null)
        {
            RunOnMta(() => ReleaseNotificationRegistration(enumerator, client));
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
    }

    public void RefreshNow()
    {
        if (IsDisposed()) return;

        var (output, micInUse) = RunOnMta(QuerySnapshotCore);
        ApplySnapshot(output, micInUse);
    }

    public bool TryToggleOutput(out string? switchedToName)
    {
        switchedToName = null;
        if (IsDisposed()) return false;

        var result = RunOnMta(ExecuteToggleOutput);
        var finalized = FinalizeToggleResult(result);
        switchedToName = finalized.SwitchedToName;
        return finalized.Success;
    }

    /// <summary>
    /// 异步切换默认音频输出端点：COM 枚举与 IPolicyConfig 调用全程在 MTA 线程执行，
    /// 绝不在 STA/UI 调用线程上同步等待，切换完成后更新状态并触发 <see cref="OutputChanged"/>。
    /// </summary>
    public async Task<(bool Success, string? SwitchedToName)> TryToggleOutputAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (IsDisposed()) return (false, null);

        var result = await RunOnMtaAsync(ExecuteToggleOutput, ct).ConfigureAwait(false);
        var finalized = FinalizeToggleResult(result);
        ct.ThrowIfCancellationRequested();
        return finalized;
    }

    private bool IsDisposed()
    {
        lock (_lifecycleLock)
        {
            return _disposed;
        }
    }

    private (bool Success, string? SwitchedToName, AudioOutputState? UpdatedOutput) ExecuteToggleOutput()
        => _toggleOutputOverride is not null ? _toggleOutputOverride() : ToggleOutputCore();

    private (bool Success, string? SwitchedToName) FinalizeToggleResult(
        (bool Success, string? SwitchedToName, AudioOutputState? UpdatedOutput) result)
    {
        if (IsDisposed()) return (false, null);

        if (result.UpdatedOutput is not null)
        {
            ApplyOutputState(result.UpdatedOutput);
        }

        return result.Success
            ? (true, result.SwitchedToName)
            : (false, null);
    }

    /// <summary>
    /// 纯函数端点分类与切换目标选择（无 COM 依赖，供单测直接覆盖所有边界场景）。
    /// </summary>
    internal static AudioOutputState SelectOutputState(
        IReadOnlyList<AudioEndpointInfo> endpoints,
        string? currentDefaultId,
        string? knownAirPodsName = null)
    {
        if (endpoints is null || endpoints.Count == 0)
            return EmptyOutput;

        AudioEndpointInfo? current = null;
        if (!string.IsNullOrWhiteSpace(currentDefaultId))
        {
            for (int i = 0; i < endpoints.Count; i++)
            {
                if (string.Equals(endpoints[i].Id, currentDefaultId, StringComparison.OrdinalIgnoreCase))
                {
                    current = endpoints[i];
                    break;
                }
            }
        }

        current ??= endpoints[0];
        bool isCurrentAirPods = IsAirPodsOrHeadphone(current.FriendlyName, knownAirPodsName);

        if (endpoints.Count < 2)
        {
            return new AudioOutputState(
                CurrentId: current.Id,
                CurrentName: current.FriendlyName,
                IsAirPodsActive: isCurrentAirPods,
                CanSwitch: false,
                TargetId: null,
                TargetName: null,
                TargetIsAirPods: false);
        }

        AudioEndpointInfo? target = isCurrentAirPods
            ? SelectTargetFromAirPods(endpoints, current, knownAirPodsName)
            : SelectTargetFromSpeakerOrOther(endpoints, current, knownAirPodsName);

        if (target is null)
        {
            return new AudioOutputState(
                CurrentId: current.Id,
                CurrentName: current.FriendlyName,
                IsAirPodsActive: isCurrentAirPods,
                CanSwitch: false,
                TargetId: null,
                TargetName: null,
                TargetIsAirPods: false);
        }

        return new AudioOutputState(
            CurrentId: current.Id,
            CurrentName: current.FriendlyName,
            IsAirPodsActive: isCurrentAirPods,
            CanSwitch: true,
            TargetId: target.Id,
            TargetName: target.FriendlyName,
            TargetIsAirPods: IsAirPodsOrHeadphone(target.FriendlyName, knownAirPodsName));
    }

    internal static (IReadOnlyList<AudioEndpointInfo> Endpoints, string? DefaultId) EnumerateActiveRenderEndpoints()
    {
        return RunOnMta(EnumerateActiveRenderEndpointsCore);
    }

    private static AudioEndpointInfo? SelectTargetFromSpeakerOrOther(
        IReadOnlyList<AudioEndpointInfo> endpoints,
        AudioEndpointInfo current,
        string? knownAirPodsName)
    {
        // 第一优先级：存在任意 AirPods / 蓝牙耳机 / 耳机端点时，优先切到音质最高的非 Hands-Free Stereo 端点
        AudioEndpointInfo? bestHeadphone = null;
        int bestHeadphoneScore = int.MinValue;

        for (int i = 0; i < endpoints.Count; i++)
        {
            var ep = endpoints[i];
            if (string.Equals(ep.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!IsAirPodsOrHeadphone(ep.FriendlyName, knownAirPodsName))
                continue;

            int score = ScoreAirPodsCandidate(ep.FriendlyName, knownAirPodsName);
            if (score > bestHeadphoneScore)
            {
                bestHeadphoneScore = score;
                bestHeadphone = ep;
            }
        }

        if (bestHeadphone is not null)
            return bestHeadphone;

        // 兜底：当前未连 AirPods/耳机，但存在 >=2 个活跃输出端点时，切到最佳备选非 Hands-Free 输出
        AudioEndpointInfo? bestFallback = null;
        int bestFallbackScore = int.MinValue;
        bool currentIsBuiltIn = IsBuiltInSpeaker(current.FriendlyName, knownAirPodsName);

        for (int i = 0; i < endpoints.Count; i++)
        {
            var ep = endpoints[i];
            if (string.Equals(ep.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            int score = 0;
            if (!IsHandsFreeProfile(ep.FriendlyName)) score += 500;
            if (!currentIsBuiltIn && IsBuiltInSpeaker(ep.FriendlyName, knownAirPodsName))
                score += ScoreSpeakerCandidate(ep.FriendlyName);

            if (score > bestFallbackScore)
            {
                bestFallbackScore = score;
                bestFallback = ep;
            }
        }

        return bestFallback;
    }

    private static AudioEndpointInfo? SelectTargetFromAirPods(
        IReadOnlyList<AudioEndpointInfo> endpoints,
        AudioEndpointInfo current,
        string? knownAirPodsName)
    {
        // 从 AirPods / 耳机切回时，优先找非耳机类输出（且内置扬声器最高优先级），避免误切到同一耳机的 Hands-Free AG Audio
        AudioEndpointInfo? bestSpeaker = null;
        int bestSpeakerScore = int.MinValue;

        for (int i = 0; i < endpoints.Count; i++)
        {
            var ep = endpoints[i];
            if (string.Equals(ep.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            if (IsAirPodsOrHeadphone(ep.FriendlyName, knownAirPodsName))
                continue;

            int score = IsBuiltInSpeaker(ep.FriendlyName, knownAirPodsName)
                ? 1000 + ScoreSpeakerCandidate(ep.FriendlyName)
                : 100;

            if (score > bestSpeakerScore)
            {
                bestSpeakerScore = score;
                bestSpeaker = ep;
            }
        }

        if (bestSpeaker is not null)
            return bestSpeaker;

        // 极端兜底：机器无扬声器/外接音频，仅存在多个耳机端点时，只允许切到非 Hands-Free 端点（拒绝把 Stereo 降级切向 Hands-Free）
        AudioEndpointInfo? bestAltHeadphone = null;
        int bestAltScore = int.MinValue;

        for (int i = 0; i < endpoints.Count; i++)
        {
            var ep = endpoints[i];
            if (string.Equals(ep.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                continue;

            if (IsHandsFreeProfile(ep.FriendlyName))
                continue;

            int score = ScoreAirPodsCandidate(ep.FriendlyName, knownAirPodsName);
            if (score > bestAltScore)
            {
                bestAltScore = score;
                bestAltHeadphone = ep;
            }
        }

        return bestAltHeadphone;
    }

    private static int ScoreAirPodsCandidate(string name, string? knownAirPodsName)
    {
        int score = 0;
        if (!IsHandsFreeProfile(name)) score += 1000;
        if (MatchesKnownAirPodsName(name, knownAirPodsName)) score += 300;
        if (IsAirPodsBrand(name)) score += 200;
        if (IsStereoProfile(name)) score += 50;
        return score;
    }

    private static int ScoreSpeakerCandidate(string name)
    {
        int score = 0;
        if (ContainsIgnoreCase(name, "Speaker") || ContainsIgnoreCase(name, "扬声器")) score += 200;
        if (ContainsIgnoreCase(name, "Surface")
            || ContainsIgnoreCase(name, "Realtek")
            || ContainsIgnoreCase(name, "Internal")
            || ContainsIgnoreCase(name, "内置"))
        {
            score += 100;
        }
        return score;
    }

    internal static bool IsAirPodsOrHeadphone(string? name, string? knownAirPodsName = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        return MatchesKnownAirPodsName(name, knownAirPodsName)
            || IsAirPodsBrand(name)
            || IsHandsFreeProfile(name)
            || ContainsIgnoreCase(name, "Headphones")
            || ContainsIgnoreCase(name, "Headset")
            || ContainsIgnoreCase(name, "Earbuds")
            || ContainsIgnoreCase(name, "Buds")
            || ContainsIgnoreCase(name, "耳机");
    }

    internal static bool IsBuiltInSpeaker(string? name, string? knownAirPodsName = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (IsAirPodsOrHeadphone(name, knownAirPodsName)) return false;

        return ContainsIgnoreCase(name, "Speaker")
            || ContainsIgnoreCase(name, "扬声器")
            || ContainsIgnoreCase(name, "Realtek")
            || ContainsIgnoreCase(name, "Surface")
            || ContainsIgnoreCase(name, "Internal")
            || ContainsIgnoreCase(name, "内置");
    }

    private static bool MatchesKnownAirPodsName(string name, string? knownAirPodsName)
    {
        if (string.IsNullOrWhiteSpace(knownAirPodsName)) return false;
        var trimmed = knownAirPodsName.Trim();
        return trimmed.Length >= 2 && ContainsIgnoreCase(name, trimmed);
    }

    private static bool IsAirPodsBrand(string name) =>
        ContainsIgnoreCase(name, "AirPods") || ContainsIgnoreCase(name, "Beats");

    private static bool IsHandsFreeProfile(string name) =>
        ContainsIgnoreCase(name, "Hands-Free")
        || ContainsIgnoreCase(name, "Hands Free")
        || ContainsIgnoreCase(name, "AG Audio")
        || ContainsIgnoreCase(name, "免提");

    private static bool IsStereoProfile(string name) =>
        ContainsIgnoreCase(name, "Stereo") || ContainsIgnoreCase(name, "立体声");

    private static bool ContainsIgnoreCase(string source, string value) =>
        source.Contains(value, StringComparison.OrdinalIgnoreCase);

    private (AudioOutputState Output, bool MicInUse) QuerySnapshotCore()
    {
        AudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
            var (endpoints, defaultId) = EnumerateActiveRenderEndpointsWithEnumerator(enumerator);
            var output = SelectOutputState(endpoints, defaultId, GetConnectedAirPodsName());
            bool micInUse = QueryMicrophoneInUseWithEnumerator(enumerator);
            return (output, micInUse);
        }
        catch (Exception ex)
        {
            Diag.Log($"[AudioDevice] 刷新音频状态异常: 0x{ex.HResult:X8}");
            return (CurrentOutput, IsMicrophoneInUse);
        }
        finally
        {
            ReleaseComQuietly(enumerator);
        }
    }

    private bool QueryMicrophoneOnlyCore()
    {
        AudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
            return QueryMicrophoneInUseWithEnumerator(enumerator);
        }
        catch (Exception ex)
        {
            Diag.Log($"[AudioDevice] 刷新麦克风采集状态异常: 0x{ex.HResult:X8}");
            return IsMicrophoneInUse;
        }
        finally
        {
            ReleaseComQuietly(enumerator);
        }
    }

    private (bool Success, string? SwitchedToName, AudioOutputState? UpdatedOutput) ToggleOutputCore()
    {
        AudioInterop.IMMDeviceEnumerator? enumerator = null;
        AudioInterop.IPolicyConfig? policyConfig = null;
        try
        {
            enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
            var knownAirPodsName = GetConnectedAirPodsName();
            var (endpoints, defaultId) = EnumerateActiveRenderEndpointsWithEnumerator(enumerator);
            var currentState = SelectOutputState(endpoints, defaultId, knownAirPodsName);

            if (!currentState.CanSwitch
                || string.IsNullOrWhiteSpace(currentState.TargetId)
                || string.IsNullOrWhiteSpace(currentState.TargetName))
            {
                return (false, null, currentState);
            }

            string targetId = currentState.TargetId;
            string targetName = currentState.TargetName;

            policyConfig = (AudioInterop.IPolicyConfig)new AudioInterop.CPolicyConfigClient();
            int hrConsole = policyConfig.SetDefaultEndpoint(targetId, AudioInterop.EConsole);
            int hrMultimedia = policyConfig.SetDefaultEndpoint(targetId, AudioInterop.EMultimedia);
            int hrComms = policyConfig.SetDefaultEndpoint(targetId, AudioInterop.ECommunications);

            if (hrConsole != 0 || hrMultimedia != 0 || hrComms != 0)
            {
                Diag.Log($"[AudioDevice] SetDefaultEndpoint 失败: console=0x{hrConsole:X8} media=0x{hrMultimedia:X8} comms=0x{hrComms:X8}");
                return (false, null, currentState);
            }

            var (afterEndpoints, afterDefaultId) = EnumerateActiveRenderEndpointsWithEnumerator(enumerator);
            var effectiveDefaultId = string.Equals(afterDefaultId, targetId, StringComparison.OrdinalIgnoreCase)
                ? afterDefaultId
                : targetId;
            var updatedState = SelectOutputState(afterEndpoints, effectiveDefaultId, knownAirPodsName);
            return (true, targetName, updatedState);
        }
        catch (Exception ex)
        {
            Diag.Log($"[AudioDevice] 切换音频输出异常: 0x{ex.HResult:X8}");
            return (false, null, null);
        }
        finally
        {
            ReleaseComQuietly(policyConfig);
            ReleaseComQuietly(enumerator);
        }
    }

    private static (IReadOnlyList<AudioEndpointInfo> Endpoints, string? DefaultId) EnumerateActiveRenderEndpointsCore()
    {
        AudioInterop.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
            return EnumerateActiveRenderEndpointsWithEnumerator(enumerator);
        }
        catch (Exception ex)
        {
            Diag.Log($"[AudioDevice] 枚举渲染端点失败: 0x{ex.HResult:X8}");
            return (Array.Empty<AudioEndpointInfo>(), null);
        }
        finally
        {
            ReleaseComQuietly(enumerator);
        }
    }

    private static (IReadOnlyList<AudioEndpointInfo> Endpoints, string? DefaultId) EnumerateActiveRenderEndpointsWithEnumerator(
        AudioInterop.IMMDeviceEnumerator enumerator)
    {
        string? defaultId = null;
        AudioInterop.IMMDevice? defaultDevice = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(AudioInterop.ERender, AudioInterop.EConsole, out defaultDevice) == 0
                && defaultDevice is not null
                && defaultDevice.GetId(out var id) == 0)
            {
                defaultId = id;
            }
        }
        catch
        {
            // 无默认渲染端点时保持 null
        }
        finally
        {
            ReleaseComQuietly(defaultDevice);
        }

        AudioInterop.IMMDeviceCollection? collection = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(AudioInterop.ERender, AudioInterop.DEVICE_STATE_ACTIVE, out var rawCollectionPtr) != 0
                || rawCollectionPtr == IntPtr.Zero)
            {
                return (Array.Empty<AudioEndpointInfo>(), defaultId);
            }

            try
            {
                collection = (AudioInterop.IMMDeviceCollection)Marshal.GetObjectForIUnknown(rawCollectionPtr);
            }
            finally
            {
                Marshal.Release(rawCollectionPtr);
            }

            if (collection.GetCount(out uint count) != 0 || count == 0)
                return (Array.Empty<AudioEndpointInfo>(), defaultId);

            var list = new List<AudioEndpointInfo>((int)Math.Min(count, 64));
            for (uint i = 0; i < count; i++)
            {
                AudioInterop.IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device is null)
                        continue;

                    if (device.GetId(out var id) != 0 || string.IsNullOrWhiteSpace(id))
                        continue;

                    var friendlyName = ReadDeviceFriendlyName(device);
                    if (string.IsNullOrWhiteSpace(friendlyName))
                        friendlyName = "Audio Output";

                    list.Add(new AudioEndpointInfo(id, friendlyName));
                }
                catch
                {
                    // 单个设备在枚举瞬间离线时跳过
                }
                finally
                {
                    ReleaseComQuietly(device);
                }
            }

            return (list, defaultId);
        }
        finally
        {
            ReleaseComQuietly(collection);
        }
    }

    private static string? ReadDeviceFriendlyName(AudioInterop.IMMDevice device)
    {
        AudioInterop.IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(AudioInterop.STGM_READ, out var rawStorePtr) != 0
                || rawStorePtr == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                store = (AudioInterop.IPropertyStore)Marshal.GetObjectForIUnknown(rawStorePtr);
            }
            finally
            {
                Marshal.Release(rawStorePtr);
            }

            var key = AudioInterop.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var propVar) != 0)
                return null;

            try
            {
                return propVar.GetString();
            }
            finally
            {
                _ = AudioInterop.PropVariantClear(ref propVar);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseComQuietly(store);
        }
    }

    private static bool QueryMicrophoneInUseWithEnumerator(AudioInterop.IMMDeviceEnumerator enumerator)
    {
        AudioInterop.IMMDeviceCollection? collection = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(AudioInterop.ECapture, AudioInterop.DEVICE_STATE_ACTIVE, out var rawCollectionPtr) != 0
                || rawCollectionPtr == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                collection = (AudioInterop.IMMDeviceCollection)Marshal.GetObjectForIUnknown(rawCollectionPtr);
            }
            finally
            {
                Marshal.Release(rawCollectionPtr);
            }

            if (collection.GetCount(out uint deviceCount) != 0 || deviceCount == 0)
                return false;

            for (uint i = 0; i < deviceCount; i++)
            {
                AudioInterop.IMMDevice? device = null;
                object? managerRaw = null;
                AudioInterop.IAudioSessionEnumerator? sessionEnumerator = null;

                try
                {
                    if (collection.Item(i, out device) != 0 || device is null)
                        continue;

                    var iid = AudioInterop.IID_IAudioSessionManager2;
                    if (device.Activate(ref iid, AudioInterop.CLSCTX_ALL, IntPtr.Zero, out managerRaw) != 0
                        || managerRaw is null)
                    {
                        continue;
                    }

                    var manager = (AudioInterop.IAudioSessionManager2)managerRaw;
                    if (manager.GetSessionEnumerator(out sessionEnumerator) != 0
                        || sessionEnumerator is null)
                    {
                        continue;
                    }

                    if (sessionEnumerator.GetCount(out int sessionCount) != 0 || sessionCount <= 0)
                        continue;

                    for (int j = 0; j < sessionCount; j++)
                    {
                        AudioInterop.IAudioSessionControl? session = null;
                        try
                        {
                            if (sessionEnumerator.GetSession(j, out session) != 0 || session is null)
                                continue;

                            if (session.GetState(out int state) == 0
                                && state == AudioInterop.AudioSessionStateActive)
                            {
                                return true;
                            }
                        }
                        catch
                        {
                            // 单会话失效不影响后续会话检测
                        }
                        finally
                        {
                            ReleaseComQuietly(session);
                        }
                    }
                }
                catch
                {
                    // 采集端点热插拔或失效时跳过该端点继续扫描其余麦克风
                }
                finally
                {
                    ReleaseComQuietly(sessionEnumerator);
                    ReleaseComQuietly(managerRaw);
                    ReleaseComQuietly(device);
                }
            }

            return false;
        }
        finally
        {
            ReleaseComQuietly(collection);
        }
    }

    private void ApplySnapshot(AudioOutputState output, bool micInUse)
    {
        bool outputChanged = false;
        bool micChanged = false;

        lock (_stateLock)
        {
            if (!_currentOutput.Equals(output))
            {
                _currentOutput = output;
                outputChanged = true;
            }

            if (_isMicrophoneInUse != micInUse)
            {
                _isMicrophoneInUse = micInUse;
                micChanged = true;
            }
        }

        if (outputChanged) SafeInvoke(OutputChanged, output, nameof(OutputChanged));
        if (micChanged)
        {
            UpdatePollCadence(micInUse);
            SafeInvoke(MicrophoneInUseChanged, micInUse, nameof(MicrophoneInUseChanged));
        }
    }

    private void ApplyOutputState(AudioOutputState output)
    {
        bool changed = false;
        lock (_stateLock)
        {
            if (!_currentOutput.Equals(output))
            {
                _currentOutput = output;
                changed = true;
            }
        }

        if (changed) SafeInvoke(OutputChanged, output, nameof(OutputChanged));
    }

    private void ApplyMicrophoneState(bool micInUse)
    {
        bool micChanged = false;
        lock (_stateLock)
        {
            if (_isMicrophoneInUse != micInUse)
            {
                _isMicrophoneInUse = micInUse;
                micChanged = true;
            }
        }

        if (micChanged)
        {
            UpdatePollCadence(micInUse);
            SafeInvoke(MicrophoneInUseChanged, micInUse, nameof(MicrophoneInUseChanged));
        }
    }

    private void UpdatePollCadence(bool micInUse)
    {
        lock (_lifecycleLock)
        {
            if (_disposed || !_running || _pollTimer is null) return;
            var desired = (micInUse || _notificationClient is null)
                ? MicPollInterval
                : IdleMicPollInterval;
            if (desired == _currentPollInterval) return;
            _currentPollInterval = desired;
            try { _pollTimer.Change(desired, desired); }
            catch (ObjectDisposedException) { }
        }
    }

    private void OnPollTimerTick(object? state)
    {
        if (state is long gen)
        {
            int everyN;
            lock (_lifecycleLock)
            {
                everyN = _notificationClient is not null
                    ? RegisteredFullRefreshEveryNTicks
                    : FullRefreshEveryNTicks;
            }
            int tick = Interlocked.Increment(ref _pollTickCount);
            ScheduleRefresh(gen, fullRefresh: (tick % everyN) == 0);
        }
    }

    private void OnAirPodsStatusChanged(AirPodsStatus status)
    {
        var nextName = (status.IsConnected || status.IsOsBluetoothConnected) && !string.IsNullOrWhiteSpace(status.DeviceName)
            ? status.DeviceName
            : null;

        bool changed;
        long gen;
        lock (_lifecycleLock)
        {
            if (_disposed || !_running) return;
            changed = !string.Equals(_lastKnownAirPodsName, nextName, StringComparison.OrdinalIgnoreCase);
            _lastKnownAirPodsName = nextName;
            gen = _generation;
        }

        if (changed) ScheduleRefresh(gen);
    }

    private void OnAirPodsDisconnected()
    {
        bool hadName;
        long gen;
        lock (_lifecycleLock)
        {
            if (_disposed || !_running) return;
            hadName = _lastKnownAirPodsName is not null;
            _lastKnownAirPodsName = null;
            gen = _generation;
        }

        if (hadName) ScheduleRefresh(gen);
    }

    private void ScheduleRefresh(long generation, bool fullRefresh = true)
    {
        lock (_lifecycleLock)
        {
            if (_disposed || !_running || _generation != generation)
                return;
        }

        int targetMode = fullRefresh ? RefreshModeFull : RefreshModeMicOnly;
        while (true)
        {
            int currentPending = Volatile.Read(ref _pendingRefreshMode);
            if (currentPending >= targetMode) break;
            if (Interlocked.CompareExchange(ref _pendingRefreshMode, targetMode, currentPending) == currentPending)
                break;
        }

        if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    int mode = Interlocked.Exchange(ref _pendingRefreshMode, RefreshModeNone);
                    if (mode == RefreshModeNone)
                        break;

                    lock (_lifecycleLock)
                    {
                        if (_disposed || !_running || _generation != generation)
                            break;
                    }

                    if (mode >= RefreshModeFull)
                    {
                        var (output, micInUse) = QuerySnapshotCore();

                        lock (_lifecycleLock)
                        {
                            if (_disposed || !_running || _generation != generation)
                                break;
                        }

                        ApplySnapshot(output, micInUse);
                    }
                    else
                    {
                        bool micInUse = QueryMicrophoneOnlyCore();

                        lock (_lifecycleLock)
                        {
                            if (_disposed || !_running || _generation != generation)
                                break;
                        }

                        ApplyMicrophoneState(micInUse);
                    }

                    if (Volatile.Read(ref _pendingRefreshMode) == RefreshModeNone)
                        break;
                }
            }
            catch (Exception ex)
            {
                Diag.Log($"[AudioDevice] 后台刷新异常: 0x{ex.HResult:X8}");
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRunning, 0);
                int remainingMode = RefreshModeNone;
                lock (_lifecycleLock)
                {
                    if (!_disposed && _running && _generation == generation)
                    {
                        remainingMode = Volatile.Read(ref _pendingRefreshMode);
                    }
                }

                if (remainingMode != RefreshModeNone)
                    ScheduleRefresh(generation, fullRefresh: remainingMode >= RefreshModeFull);
            }
        });
    }

    private string? GetConnectedAirPodsName()
    {
        var status = _airPods?.CurrentStatus;
        if (status is null) return null;
        if (!status.IsConnected && !status.IsOsBluetoothConnected) return null;
        return string.IsNullOrWhiteSpace(status.DeviceName) ? null : status.DeviceName;
    }

    private static Task<T> RunOnMtaAsync<T>(Func<T> action, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<T>(ct);

        // 总是派发到线程池 MTA 执行，确保 STA/UI（以及任意同步上下文）调用方绝不在此同步阻塞等待 COM 结果
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
                return action();

            // 极少数宿主环境下线程池线程若未处于 MTA，显式切到一次性 MTA 线程保证 COM 套间安全
            return RunOnDedicatedMtaThread(action);
        }, ct);
    }

    private static T RunOnDedicatedMtaThread<T>(Func<T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
            Name = "IslandX.AudioMta",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();

        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();

        return result;
    }

    private static T RunOnMta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
            return action();

        return RunOnMtaAsync(action).GetAwaiter().GetResult();
    }

    private static void RunOnMta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
        {
            action();
            return;
        }

        RunOnMtaAsync(() =>
        {
            action();
            return true;
        }).GetAwaiter().GetResult();
    }

    private static void ReleaseNotificationRegistration(
        AudioInterop.IMMDeviceEnumerator? enumerator,
        EndpointNotificationClient? client)
    {
        if (enumerator is not null)
        {
            if (client is not null)
            {
                try { enumerator.UnregisterEndpointNotificationCallback(client); } catch { }
            }

            ReleaseComQuietly(enumerator);
        }
    }

    private static void ReleaseComQuietly(object? comObject)
    {
        if (comObject is null) return;
        try
        {
            if (Marshal.IsComObject(comObject))
                Marshal.ReleaseComObject(comObject);
        }
        catch
        {
            // 释放路径不向外抛异常
        }
    }

    private static void SafeInvoke<T>(Action<T>? handler, T arg, string eventName)
    {
        if (handler is null) return;
        foreach (Action<T> subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber(arg);
            }
            catch (Exception ex)
            {
                Diag.Log($"[AudioDevice] {eventName} 订阅者异常: {ex.GetType().Name}");
            }
        }
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointNotificationClient : AudioInterop.IMMNotificationClient
    {
        private readonly AudioDeviceService _owner;
        private readonly long _generation;

        internal EndpointNotificationClient(AudioDeviceService owner, long generation)
        {
            _owner = owner;
            _generation = generation;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string? pwstrDefaultDeviceId)
        {
            try
            {
                if (flow == AudioInterop.ERender || flow == AudioInterop.ECapture || flow == AudioInterop.EAll)
                    _owner.ScheduleRefresh(_generation);
            }
            catch { }
            return 0;
        }

        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
        {
            try { _owner.ScheduleRefresh(_generation); } catch { }
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            try { _owner.ScheduleRefresh(_generation); } catch { }
            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            try { _owner.ScheduleRefresh(_generation); } catch { }
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, AudioInterop.PropertyKey key)
        {
            try
            {
                if (key.fmtid == AudioInterop.PKEY_Device_FriendlyName.fmtid
                    && key.pid == AudioInterop.PKEY_Device_FriendlyName.pid)
                {
                    _owner.ScheduleRefresh(_generation);
                }
            }
            catch { }
            return 0;
        }
    }
}
