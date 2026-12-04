using System.Threading;

namespace IslandX.Core;

/// <summary>
/// 单实例互斥锁与跨进程唤醒信号。
///
/// 解决"已有实例在后台运行或刚退出收尾时，用户点击开始菜单 / exe 毫无反应"的问题：
/// 1. 采用每用户会话隔离的 Local\ 命名空间，并兼容旧实例异常崩溃留下的 AbandonedMutexException。
/// 2. 已有实例正常运行时，二次启动不再静默退出，而是立即通过命名事件唤醒已有实例显形并置顶。
/// 3. 旧实例刚触发退出、唤醒句柄已关闭但仍在清理线程时，短暂等待接管，避免"刚退完点不开"。
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultMutexName = @"Local\IslandX.SingleInstance.v1";
    public const string DefaultWakeEventName = @"Local\IslandX.Wakeup.v1";

    private readonly string _wakeEventName;
    private readonly Lock _gate = new();
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _wakeEvent;
    private RegisteredWaitHandle? _waitRegistration;
    private bool _disposed;

    public bool IsPrimaryInstance => _ownsMutex;

    private SingleInstanceGuard(string wakeEventName, Mutex? mutex, bool ownsMutex)
    {
        _wakeEventName = wakeEventName;
        _mutex = mutex;
        _ownsMutex = ownsMutex;
    }

    /// <summary>
    /// 为非默认隔离桌面（如自动化测试使用的 <c>exebox-*</c>）生成带桌面后缀的内核对象名，
    /// 避免 <c>ISLANDX_ALLOW_NONDEFAULT_DESKTOP=1</c> 测试实例占用或干扰用户真实 <c>Default</c> 桌面的单实例锁。
    /// </summary>
    public static string BuildScopedName(string baseName, string? desktopName)
    {
        ArgumentNullException.ThrowIfNull(baseName);

        if (string.IsNullOrWhiteSpace(desktopName) || DesktopSession.IsInteractiveDesktopName(desktopName))
            return baseName;

        var trimmed = desktopName.Trim();
        var len = Math.Min(trimmed.Length, 128);
        var sanitized = string.Create(len, trimmed, static (dst, src) =>
        {
            for (var i = 0; i < dst.Length; i++)
            {
                var c = src[i];
                dst[i] = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_';
            }
        });

        return $"{baseName}.desk_{sanitized}";
    }

    public static SingleInstanceGuard AcquireOrSignal(
        string mutexName = DefaultMutexName,
        string wakeEventName = DefaultWakeEventName,
        int shutdownTakeoverMs = 1500)
    {
        string? currentDesktop = null;
        if (string.Equals(mutexName, DefaultMutexName, StringComparison.Ordinal))
        {
            currentDesktop = DesktopSession.GetCurrentDesktopName();
            mutexName = BuildScopedName(mutexName, currentDesktop);
        }

        if (string.Equals(wakeEventName, DefaultWakeEventName, StringComparison.Ordinal))
        {
            currentDesktop ??= DesktopSession.GetCurrentDesktopName();
            wakeEventName = BuildScopedName(wakeEventName, currentDesktop);
        }

        Mutex? mutex = null;

        try
        {
            mutex = new Mutex(initiallyOwned: false, name: mutexName);

            // 1. 快速路径：无其它实例时 0ms 拿到锁
            if (TryWaitMutex(mutex, 0))
            {
                return new SingleInstanceGuard(wakeEventName, mutex, ownsMutex: true);
            }

            // 2. 已有实例正在运行：优先发唤醒信号，让已有岛体立刻显形并置顶
            if (TrySignalWakeup(wakeEventName))
            {
                mutex.Dispose();
                return new SingleInstanceGuard(wakeEventName, mutex: null, ownsMutex: false);
            }

            // 3. 唤醒句柄不存在：旧实例可能正在退出收尾或处于极早期启动，短暂等待接管
            if (shutdownTakeoverMs > 0 && TryWaitMutex(mutex, shutdownTakeoverMs))
            {
                return new SingleInstanceGuard(wakeEventName, mutex, ownsMutex: true);
            }

            // 若等待期间旧实例刚完成早期启动并注册好唤醒句柄，再补发一次唤醒
            TrySignalWakeup(wakeEventName);
            mutex.Dispose();
            return new SingleInstanceGuard(wakeEventName, mutex: null, ownsMutex: false);
        }
        catch (UnauthorizedAccessException)
        {
            // 同会话中已有更高权限实例持有同名互斥锁：尝试唤醒后优雅退出
            mutex?.Dispose();
            TrySignalWakeup(wakeEventName);
            return new SingleInstanceGuard(wakeEventName, mutex: null, ownsMutex: false);
        }
        catch
        {
            mutex?.Dispose();
            throw;
        }
    }

    /// <summary>主实例注册跨进程唤醒监听。</summary>
    public void StartListening(Action onWakeRequested)
    {
        ArgumentNullException.ThrowIfNull(onWakeRequested);

        lock (_gate)
        {
            if (_disposed || !_ownsMutex || _wakeEvent is not null) return;

            _wakeEvent = new EventWaitHandle(
                initialState: false,
                mode: EventResetMode.AutoReset,
                name: _wakeEventName);

            _waitRegistration = ThreadPool.RegisterWaitForSingleObject(
                _wakeEvent,
                (state, timedOut) =>
                {
                    if (timedOut || _disposed) return;
                    try
                    {
                        ((Action)state!).Invoke();
                    }
                    catch (Exception ex)
                    {
                        Diag.Log($"[single-instance] 唤醒回调异常: {ex.Message}");
                    }
                },
                onWakeRequested,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
    }

    public static bool TrySignalWakeup(string wakeEventName = DefaultWakeEventName)
    {
        if (string.Equals(wakeEventName, DefaultWakeEventName, StringComparison.Ordinal))
        {
            wakeEventName = BuildScopedName(wakeEventName, DesktopSession.GetCurrentDesktopName());
        }

        try
        {
            if (!EventWaitHandle.TryOpenExisting(wakeEventName, out var existing))
                return false;

            using (existing)
            {
                return existing.Set();
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool TryWaitMutex(Mutex mutex, int timeoutMs)
    {
        try
        {
            return mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            // 前一个实例异常崩毁未释放互斥锁；捕获该异常时当前线程已合法获得锁所有权
            return true;
        }
    }

    public void Dispose()
    {
        Mutex? mutexToRelease;
        bool owns;
        RegisteredWaitHandle? reg;
        EventWaitHandle? wake;

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            reg = _waitRegistration;
            _waitRegistration = null;
            wake = _wakeEvent;
            _wakeEvent = null;

            mutexToRelease = _mutex;
            _mutex = null;
            owns = _ownsMutex;
            _ownsMutex = false;
        }

        if (reg is not null)
        {
            try { reg.Unregister(waitObject: null); } catch { }
        }

        if (wake is not null)
        {
            try { wake.Dispose(); } catch { }
        }

        if (mutexToRelease is not null)
        {
            if (owns)
            {
                try { mutexToRelease.ReleaseMutex(); } catch { }
            }
            try { mutexToRelease.Dispose(); } catch { }
        }
    }
}
