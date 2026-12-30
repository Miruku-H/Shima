using System.Runtime.InteropServices;
using Shima.Contracts;
using Shima.Core;
using Shima.Interop;

namespace Shima.Providers;

/// <summary>
/// 系统音量：调音量或静音时浮出，几秒后自动退场。
///
/// 走 WASAPI 的端点音量回调而不是轮询 —— 轮询要 50ms 一跳才跟手，
/// 那是白挂在常驻占用上的开销；回调只在真的变化时才唤醒我们。
/// 键盘音量键、系统音量合成器、播放器自己调，三种来源都能捕获。
/// </summary>
public sealed class VolumeProvider : IIslandProvider, IDisposable
{
    private static readonly TimeSpan Dwell = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    // CoreAudio COM 生命周期锁（仅在 MTA 线程获取，绝不在 STA/UI 线程或 _gate 内触碰 COM）。
    private readonly Lock _comGate = new();
    // 回调只拿发布锁，绝不等正在向 CoreAudio 反注册的生命周期锁。
    private readonly Lock _publishGate = new();
    private AudioInterop.IMMDeviceEnumerator? _enumerator;
    private AudioInterop.IAudioEndpointVolume? _endpoint;
    private DeviceNotificationClient? _deviceClient;

    /// <summary>
    /// 回调对象必须由我们持有 —— 只交给 COM 的话会被 GC 掉，回调打到空 CCW 上。
    /// <see cref="_activeCallback"/> 受 <see cref="_publishGate"/> 保护，Stop 时立即置空止损；
    /// <see cref="_registeredCallback"/> 受 <see cref="_comGate"/> 保护，留待 MTA 反注册时传入 <c>UnregisterControlChangeNotify</c>。
    /// </summary>
    private VolumeCallback? _activeCallback;
    private VolumeCallback? _registeredCallback;

    /// <summary>
    /// 注册完成的时刻。用来忽略紧随注册之后的回调 ——
    /// 起初这里写的是"吞掉第一个回调"，但 RegisterControlChangeNotify 其实**不会**
    /// 在注册时回灌当前值，那个 flag 于是吞掉了用户第一次真实按键：
    /// 单按一次音量毫无反应，连按才从第二下开始出现。
    /// 换成时间窗口，既能挡住可能存在的初始回灌，又不会吃掉真实操作。
    /// </summary>
    private long _armedTicks;

    private volatile bool _active;
    private long _generation;
    private long _boundGeneration;
    private long _pendingGeneration;
    private int _rebindPending;
    private int _rebindRunning;
    private Task _mtaTask = Task.CompletedTask;
    private ApartmentState? _lastBindApartment;
    private ApartmentState? _lastTeardownApartment;

    public string Id => "volume";

    public event Action<IslandActivity?>? ActivityChanged;

    public string? LastError { get; private set; }

    internal bool IsActive => _active;

    internal ApartmentState? LastBindApartmentForTest
    {
        get { lock (_comGate) return _lastBindApartment; }
    }

    internal ApartmentState? LastTeardownApartmentForTest
    {
        get { lock (_comGate) return _lastTeardownApartment; }
    }

    internal Task WaitMtaForTestAsync() => Volatile.Read(ref _mtaTask);

    public Task StartAsync()
    {
        long generation;
        lock (_gate)
        {
            _active = true;
            generation = Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _pendingGeneration, 0);
            Interlocked.Exchange(ref _rebindPending, 0);
        }

        DisarmCallback();

        // CoreAudio 对象统一在 MTA 上创建与释放（与 AudioDeviceService / SideAlertsProvider 一致）：
        // StartAsync / Stop 通常由 UI（STA）线程调用，绝不在 STA 线程或 _gate 内触碰 MTA COM。
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
        {
            StartOnMta(generation);
            Volatile.Write(ref _mtaTask, Task.CompletedTask);
            return Task.CompletedTask;
        }

        var task = Task.Run(() => StartOnMta(generation));
        Volatile.Write(ref _mtaTask, task);
        return task;
    }

    private void StartOnMta(long generation)
    {
        lock (_comGate)
        {
            // Start 之后、真正绑定之前若已 Stop / 再次 Start，则放弃本轮
            if (!_active || Volatile.Read(ref _generation) != generation) return;

            DisposeComObjectsOnMtaLocked(recordTeardownApartment: false);

            try
            {
                _lastBindApartment = Thread.CurrentThread.GetApartmentState();
                var enumerator = (AudioInterop.IMMDeviceEnumerator)new AudioInterop.MMDeviceEnumerator();
                _enumerator = enumerator;
                _boundGeneration = generation;

                var deviceClient = new DeviceNotificationClient(this, generation);
                var notifyHr = enumerator.RegisterEndpointNotificationCallback(deviceClient);
                if (notifyHr == 0)
                {
                    _deviceClient = deviceClient;
                }

                BindEndpointOnMtaLocked(enumerator, generation);

                if (!_active || Volatile.Read(ref _generation) != generation)
                {
                    DisposeComObjectsOnMtaLocked(recordTeardownApartment: true);
                }
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("VolumeProvider", ex);
                LastError = ex.GetType().Name;
                DisposeComObjectsOnMtaLocked(recordTeardownApartment: true);
            }
        }
    }

    public void Stop()
    {
        long stopGeneration;
        lock (_gate)
        {
            _active = false;
            stopGeneration = Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _pendingGeneration, 0);
            Interlocked.Exchange(ref _rebindPending, 0);
        }

        // 立刻撤销活动回调引用（不碰 _comGate），确保 Stop 返回后绝不再派发迟到的音量回调。
        DisarmCallback();

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
        {
            StopOnMta(stopGeneration);
            Volatile.Write(ref _mtaTask, Task.CompletedTask);
            return;
        }

        var task = Task.Run(() => StopOnMta(stopGeneration));
        Volatile.Write(ref _mtaTask, task);
    }

    public void Dispose() => Stop();

    private void StopOnMta(long stopGeneration)
    {
        lock (_comGate)
        {
            // 若更新一轮的 StartAsync 已在更高代际完成绑定，切勿误拆新连接
            if (_boundGeneration > stopGeneration)
                return;

            DisposeComObjectsOnMtaLocked(recordTeardownApartment: true);
        }
    }

    private void DisposeComObjectsOnMtaLocked(bool recordTeardownApartment)
    {
        var hadObjects = _endpoint is not null || _enumerator is not null;
        UnbindEndpointOnMtaLocked();

        var enumerator = _enumerator;
        var deviceClient = _deviceClient;
        _enumerator = null;
        _deviceClient = null;
        _boundGeneration = 0;

        if (enumerator is not null)
        {
            try
            {
                if (deviceClient is not null)
                    enumerator.UnregisterEndpointNotificationCallback(deviceClient);
            }
            catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); /* 退出路径不抛异常 */ }

            try { Marshal.ReleaseComObject(enumerator); } catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); }
        }

        GC.KeepAlive(deviceClient);

        if (recordTeardownApartment && (hadObjects || _lastBindApartment is not null))
            _lastTeardownApartment = Thread.CurrentThread.GetApartmentState();
    }

    private void UnbindEndpointOnMtaLocked()
    {
        DisarmCallback();

        var endpoint = _endpoint;
        var registered = _registeredCallback;
        _endpoint = null;
        _registeredCallback = null;

        if (endpoint is not null)
        {
            try
            {
                if (registered is not null)
                    endpoint.UnregisterControlChangeNotify(registered);
            }
            catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); /* 退出路径不抛异常 */ }

            try { Marshal.ReleaseComObject(endpoint); } catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); }
        }

        GC.KeepAlive(registered);
    }

    private void BindEndpointOnMtaLocked(AudioInterop.IMMDeviceEnumerator enumerator, long generation)
    {
        UnbindEndpointOnMtaLocked();

        AudioInterop.IMMDevice? device = null;
        try
        {
            var hr = enumerator.GetDefaultAudioEndpoint(
                AudioInterop.ERender, AudioInterop.EConsole, out device);
            if (hr != 0 || device is null)
            {
                LastError = $"endpoint:0x{hr:X8}";
                return;
            }

            var iid = AudioInterop.IID_IAudioEndpointVolume;
            hr = device.Activate(ref iid, AudioInterop.CLSCTX_INPROC_SERVER, IntPtr.Zero, out var raw);
            if (hr != 0 || raw is null)
            {
                LastError = $"activate:0x{hr:X8}";
                return;
            }

            var endpoint = (AudioInterop.IAudioEndpointVolume)raw;
            var callback = new VolumeCallback(this);

            hr = endpoint.RegisterControlChangeNotify(callback);
            if (hr != 0)
            {
                LastError = $"register:0x{hr:X8}";
                try { Marshal.ReleaseComObject(endpoint); } catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); }
                return;
            }

            _endpoint = endpoint;
            _registeredCallback = callback;
            if (_active && Volatile.Read(ref _generation) == generation)
            {
                ArmCallback(callback, Environment.TickCount64);
            }
            LastError = null;
        }
        finally
        {
            if (device is not null)
            {
                try { Marshal.ReleaseComObject(device); } catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); }
            }
        }
    }

    internal void ScheduleRebind(long generation)
    {
        if (!_active || Volatile.Read(ref _generation) != generation) return;

        Interlocked.Exchange(ref _pendingGeneration, generation);
        Interlocked.Exchange(ref _rebindPending, 1);
        if (Interlocked.CompareExchange(ref _rebindRunning, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    Interlocked.Exchange(ref _rebindPending, 0);
                    lock (_comGate)
                    {
                        if (!_active || Volatile.Read(ref _generation) != generation || _enumerator is null)
                            break;

                        BindEndpointOnMtaLocked(_enumerator, generation);
                    }

                    if (Volatile.Read(ref _rebindPending) == 0) break;
                }
            }
            catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); /* 后台重绑不抛未捕获异常 */ }
            finally
            {
                Interlocked.Exchange(ref _rebindRunning, 0);
                var nextGen = Volatile.Read(ref _pendingGeneration);
                if (Volatile.Read(ref _rebindPending) != 0
                    && _active
                    && nextGen == Volatile.Read(ref _generation))
                {
                    ScheduleRebind(nextGen);
                }
            }
        });
    }

    private void ArmCallback(VolumeCallback callback, long now)
    {
        lock (_publishGate)
        {
            _armedTicks = now;
            _activeCallback = callback;
        }
    }

    private void DisarmCallback()
    {
        lock (_publishGate)
        {
            _activeCallback = null;
            _armedTicks = 0;
        }
    }

    internal AudioInterop.IAudioEndpointVolumeCallback BindForTest(long armedTicks)
    {
        _active = true;
        var callback = new VolumeCallback(this);
        ArmCallback(callback, armedTicks);
        return callback;
    }

    internal void SimulateVolumeChangedForTest(bool muted, float level)
    {
        VolumeCallback? current;
        lock (_publishGate) current = _activeCallback;
        if (current is not null) OnVolumeChanged(current, muted, level);
    }

    internal bool SimulateDefaultDeviceChangedForTest(int flow, int role)
    {
        if ((flow != AudioInterop.ERender && flow != AudioInterop.EAll) || role != AudioInterop.EConsole)
            return false;

        ScheduleRebind(Volatile.Read(ref _generation));
        return true;
    }

    private void OnVolumeChanged(VolumeCallback source, bool muted, float level)
    {
        IslandActivity activity;
        lock (_publishGate)
        {
            // 每次绑定创建独立回调。同一端点重开也不能接收上一次注册的延迟通知。
            if (!_active || !ReferenceEquals(source, _activeCallback)) return;
            if (Environment.TickCount64 - _armedTicks < 400) return;

            var clamped = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0f;
            var pct = (int)Math.Round(clamped * 100);
            activity = new IslandActivity
            {
                Id = muted ? "volume:muted" : "volume:level",
                ProviderId = Id,
                Priority = ActivityPriority.High,
                Glyph = GlyphFor(muted, pct),
                Title = muted ? Loc.Island.VolumeMuted : Loc.Island.VolumeTitle,
                Subtitle = muted ? null : $"{pct}%",
                Progress = muted ? 0 : pct / 100.0,
                AutoDismissAfter = Dwell,
            };
        }

        ActivityChanged?.Invoke(activity);
    }

    /// <summary>
    /// 扬声器四档 Volume0–Volume3 = E992–E995，静音 Mute = E74F。
    /// 一律写成 \u 转义，不把字符直接贴进源码 —— 那些码位在编辑器里不可见，
    /// 贴进去看着就是个空字符串，日后改动全凭运气。
    /// </summary>
    private static string GlyphFor(bool muted, int pct) => muted
        ? "\uE74F"
        : pct == 0 ? "\uE992"
        : pct < 34 ? "\uE993"
        : pct < 67 ? "\uE994"
        : "\uE995";

    /// <summary>
    /// COM 回调的接收端。单独一个类而不是让 Provider 自己实现接口 ——
    /// Provider 是 public 的，把 COM 接口挂在它身上会连带暴露出去。
    /// </summary>
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class VolumeCallback(VolumeProvider owner) : AudioInterop.IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr notifyData)
        {
            // 这里在系统线程上跑，抛异常会穿回原生代码，一律吞掉
            try
            {
                if (notifyData == IntPtr.Zero) return 0;

                var data = Marshal.PtrToStructure<AudioInterop.AudioVolumeNotificationData>(notifyData);
                // 音乐卡已即时显示音量，拖动时不重复弹出系统音量活动。
                if (data.EventContext == MusicVolumeService.EventContext) return 0;
                owner.OnVolumeChanged(this, data.Muted, data.MasterVolume);
            }
            catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); /* 回调不能让异常逃逸到 COM */ }

            return 0;
        }
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceNotificationClient : AudioInterop.IMMNotificationClient
    {
        private readonly VolumeProvider _owner;
        private readonly long _generation;

        internal DeviceNotificationClient(VolumeProvider owner, long generation)
        {
            _owner = owner;
            _generation = generation;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string? pwstrDefaultDeviceId)
        {
            try
            {
                if ((flow == AudioInterop.ERender || flow == AudioInterop.EAll)
                    && role == AudioInterop.EConsole)
                {
                    _owner.ScheduleRebind(_generation);
                }
            }
            catch (Exception ex) { Diag.RecordSwallowed("VolumeProvider", ex); /* 回调不能让异常逃逸到 COM */ }

            return 0;
        }

        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => 0;
        public int OnDeviceAdded(string pwstrDeviceId) => 0;
        public int OnDeviceRemoved(string pwstrDeviceId) => 0;
        public int OnPropertyValueChanged(string pwstrDeviceId, AudioInterop.PropertyKey key) => 0;
    }
}
