using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Shima.Core;
using static Shima.Core.Loc;

namespace Shima.Plugins;

internal sealed class PluginCircuit(TimeProvider clock)
{
    private readonly Queue<long> _exits = new();
    internal bool Record(RpcFault fault)
    {
        var now = clock.GetTimestamp();
        while (_exits.TryPeek(out var old) && clock.GetElapsedTime(old, now).TotalSeconds > 60) _exits.Dequeue();
        _exits.Enqueue(now);
        return fault is RpcFault.Throttled or RpcFault.Invalid || _exits.Count >= 3;
    }
}

internal sealed class CodexMonitor : IDisposable
{
    private static readonly TimeSpan DefaultAuthDebounce = TimeSpan.FromMilliseconds(700);

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _expiry, _restart, _standbyResetTimer, _authDebounce;
    private DispatcherTimer? _deferredLaunch;
    private readonly PluginStateStore _store;
    private readonly CodexPackage _package;
    private readonly CodexAccountStore _accountStore;
    private readonly CodexUsageReader _usageReader;
    private readonly Action _updated;
    private readonly TimeProvider _clock;
    private readonly string _codexAuthDir;
    private PluginCircuit _circuit;
    private PluginFreshnessTracker _tracker;
    private PluginSnapshot? _last;
    private StdioJsonRpcTransport? _transport;
    private FileSystemWatcher? _grantWatcher, _packageWatcher, _authWatcher;
    private bool _suspended, _disposed, _right, _activeVisible, _resetTrackerOnNextSnapshot, _authWriteTracked;
    private int _generation, _checking, _companionPid, _authEventQueued, _authWatcherGen;
    private int _usageEpoch;
    private DateTime _lastObservedAuthWriteUtc;
    private string? _status;
    private int _failures;

    internal static string Name => Pick("Codex quota monitor", "Codex 额度监控");
    internal static string Attribution => Pick("Reviewed · Runs as you", "已审阅 · 当前用户权限伴生程序");
    internal bool Enabled { get; private set; }
    internal bool IsForeground => _activeVisible && !_suspended;
    internal bool IsCodexRunning => Enabled && _usageReader.IsRunning;
    internal int HiddenCodexAccountCount => _accountStore.HiddenCount;
    internal CodexMultiAccountSnapshot CodexParitySnapshot => GetCodexParitySnapshot();
    internal event Action? CodexTelemetryChanged;
    internal event Action<AgyMilestoneEvent>? CodexMilestoneTriggered;
    internal CodexAccountStore AccountStoreForTest => _accountStore;
    internal CodexUsageReader UsageReaderForTest => _usageReader;
    internal bool IsStandbyResetTimerRunningForTest => _standbyResetTimer.IsEnabled;
    internal bool IsAuthWatcherActiveForTest => _authWatcher is not null;
    internal bool IsAuthDebounceRunningForTest => _authDebounce.IsEnabled;
    internal bool IsSuspendedForTest => _suspended;
    internal bool IsRightForTest => _right;
    internal bool IsRestartTimerRunningForTest => _restart.IsEnabled;
    internal int LaunchGenerationForTest => Volatile.Read(ref _generation);
    internal Func<string?>? FindClientForTest { get; set; }
    internal Func<string, JobBoundProcess>? SpawnCompanionForTest { get; set; }
    internal void SimulateFailureForTest(RpcFault fault = RpcFault.Exit) => Failed(fault);
    internal void InvokeLaunchForTest() => Launch();
    internal bool CircuitOpen => _status == "paused";
    internal bool Installed => Directory.Exists(_package.Package) || Directory.Exists(_package.Data);
    internal DateTimeOffset? LastSuccess { get; private set; }
    internal QuotaStatus DerivedStatus => _status switch
    {
        "starting" => QuotaStatus.Connecting,
        "retry" or "storage" => QuotaStatus.Failed,
        "missing" or "login" or "unsupported" or "paused" or "cleanup" or "elevated" or "framework" => QuotaStatus.Disconnected,
        _ when !Enabled => QuotaStatus.Disconnected,
        _ => _tracker.Freshness switch
        {
            PluginFreshness.Stale => QuotaStatus.Stale,
            PluginFreshness.Expired => QuotaStatus.Expired,
            _ => _last?.Quota?.Status ?? QuotaStatus.Ok
        }
    };
    internal string Status => _status switch
    {
        "missing" => Pick("No compatible Codex client found", "未找到兼容的 Codex 客户端"),
        "login" => Pick("Sign in to the Codex client", "尚未登录，请回到 Codex 客户端登录"),
        "unsupported" => Pick("Quota unavailable for this account", "当前账户不提供限额"),
        "retry" => Pick("Refresh failed. Try again later.", "暂时刷新失败，请稍后重试"),
        "paused" => Pick("Automatically paused", "已自动暂停"),
        "cleanup" => Pick("Pending cleanup", "等待清理"),
        "elevated" => Pick("Restart Shima without administrator privileges", "请以普通用户身份重开 Shima"),
        "framework" => Pick("Missing Windows .NET Framework 4.8", "缺少 Windows .NET Framework 4.8"),
        "storage" => Pick("Check local files and permissions", "请检查本机文件和访问权限"),
        "starting" => Pick("Connecting to Codex…", "正在连接 Codex…"),
        _ when !Enabled => Pick("Disabled", "已停用"),
        _ => _tracker.Freshness switch
        {
            PluginFreshness.Fresh => Pick("Connected", "已连接"),
            PluginFreshness.Stale => Pick("Stale · Right capsule hidden", "数据已过期，已撤下微胶囊"),
            _ => Pick("Expired · Values cleared", "数据已失效，已清除数值")
        }
    };

    internal CodexMonitor(Dispatcher dispatcher, PluginStateStore store, string root, Action updated,
        TimeProvider? clock = null, string? codexSessionsDir = null, Func<bool>? isExternalCodexAlive = null,
        string? codexAuthDir = null, TimeSpan? authDebounceInterval = null)
    {
        _dispatcher = dispatcher;
        _store = store;
        _updated = updated;
        _package = new(root);
        _clock = clock ?? TimeProvider.System;
        _codexAuthDir = string.IsNullOrWhiteSpace(codexAuthDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
            : Path.GetFullPath(codexAuthDir);
        _accountStore = new CodexAccountStore(_package.Data);
        _usageReader = new CodexUsageReader(
            sessionsDir: codexSessionsDir,
            clock: _clock,
            isExternalCodexAlive: isExternalCodexAlive,
            excludedCompanionPidProvider: () =>
            {
                var pid = Volatile.Read(ref _companionPid);
                return pid > 0 ? pid : null;
            });
        _usageReader.TelemetryChanged += OnUsageTelemetryChanged;
        _usageReader.MilestoneTriggered += OnUsageMilestoneTriggered;
        _usageReader.PassiveRateLimitsObserved += OnPassiveRateLimitsObserved;
        _tracker = new(_clock);
        _circuit = new(_clock);
        _expiry = new(DispatcherPriority.Normal, dispatcher);
        _expiry.Tick += (_, _) => Publish();
        _restart = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _restart.Tick += (_, _) => { _restart.Stop(); if (Enabled && !_suspended) Launch(); };
        _standbyResetTimer = new(DispatcherPriority.Background, dispatcher);
        _standbyResetTimer.Tick += (_, _) => OnStandbyResetTimerTick();
        _authDebounce = new(DispatcherPriority.Background, dispatcher) { Interval = authDebounceInterval ?? DefaultAuthDebounce };
        _authDebounce.Tick += (_, _) => OnAuthDebounceTick();
    }

    internal CodexMultiAccountSnapshot GetCodexParitySnapshot() =>
        _accountStore.GetSnapshot(_usageReader.GetCurrentTelemetryWithLiveElapsed(), _clock.GetUtcNow());

    internal IReadOnlyList<CodexSettingsAccountItem> GetCodexSettingsAccounts() =>
        _accountStore.GetSettingsAccountItems(_clock.GetUtcNow());

    internal void SetCodexAccountAlias(string key, string? alias)
    {
        if (_disposed) return;
        if (_accountStore.SetAlias(key, alias, persistAsync: true))
        {
            CodexTelemetryChanged?.Invoke();
            _updated();
        }
    }

    internal void HideCodexAccount(string key)
    {
        if (_disposed) return;
        if (_accountStore.HideAccount(key, persistAsync: true))
            AccountVisibilityChanged();
    }

    internal void UnhideCodexAccount(string key)
    {
        if (_disposed) return;
        if (_accountStore.UnhideAccount(key, persistAsync: true))
            AccountVisibilityChanged();
    }

    internal void RestoreAllHiddenCodexAccounts()
    {
        if (_disposed) return;
        if (_accountStore.RestoreAllHidden(persistAsync: true))
            AccountVisibilityChanged();
    }

    private void AccountVisibilityChanged()
    {
        ScheduleStandbyResetTimer();
        // The split capsule consumes PluginView directly, independently of the account tabs.
        if (Enabled) Publish();
        else _updated();
        CodexTelemetryChanged?.Invoke();
    }

    private void OnUsageTelemetryChanged(CodexTelemetrySnapshot snapshot)
    {
        _ = snapshot;
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed || !Enabled) return;
            CodexTelemetryChanged?.Invoke();
        });
    }

    private void OnUsageMilestoneTriggered(AgyMilestoneEvent ev)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        var epoch = Volatile.Read(ref _usageEpoch);
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed || !Enabled || _suspended || epoch != _usageEpoch) return;
            CodexMilestoneTriggered?.Invoke(ev);
        });
    }

    private void OnPassiveRateLimitsObserved(CodexPassiveRateLimitObservation obs)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed || !Enabled) return;
            if (!_accountStore.RecordPassiveSnapshot(
                obs.RawAccountKey,
                obs.PlanType,
                obs.Windows,
                obs.ObservedAt,
                out var milestones,
                obs.LegacyAccountKey,
                isLiveFileTail: !obs.IsInitialBackfill,
                persistAsync: true))
            {
                return;
            }
            ScheduleStandbyResetTimer();
            CodexTelemetryChanged?.Invoke();
            if (!_suspended && !obs.IsInitialBackfill)
            {
                foreach (var ev in milestones)
                    CodexMilestoneTriggered?.Invoke(ev);
            }
        });
    }

    private void OnStandbyResetTimerTick()
    {
        _standbyResetTimer.Stop();
        if (_disposed || !Enabled || _suspended) return;
        EvaluateStandbyResetMilestones();
        ScheduleStandbyResetTimer();
    }

    private void EvaluateStandbyResetMilestones()
    {
        var milestones = _accountStore.EvaluateClockMilestones(_clock.GetUtcNow());
        if (milestones.Count == 0) return;
        CodexTelemetryChanged?.Invoke();
        if (!_suspended)
        {
            foreach (var ev in milestones)
                CodexMilestoneTriggered?.Invoke(ev);
        }
    }

    private void ScheduleStandbyResetTimer()
    {
        _standbyResetTimer.Stop();
        if (_disposed || !Enabled || _suspended) return;
        if (_accountStore.ComputeNextStandbyResetDelay(_clock.GetUtcNow()) is { } delay)
        {
            _standbyResetTimer.Interval = delay;
            _standbyResetTimer.Start();
        }
    }

    internal void Start(bool confirmed = false, int deferLaunchMs = 0)
    {
        if (Enabled || _disposed) return;
        try
        {
            var upgrading = !confirmed && !_package.Granted && _package.HasPriorBuiltinGrant();
            if (!confirmed && !_package.Granted && !upgrading) return;
            if (PluginProcessManager.Elevated) { _status = "elevated"; return; }
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full",
                "Release", null) is not int release || release < 528040) { _status = "framework"; return; }
            if (confirmed || upgrading) _package.Install();
            _right = _package.Right;
            _circuit = new(_clock);
            _grantWatcher = Watch(_package.Root, "plugin-grants.json");
            _packageWatcher = Watch(_package.Package, "*");
            Enabled = true;
            _lastObservedAuthWriteUtc = TryGetAuthLastWriteUtc();
            _authWriteTracked = true;
            if (!_suspended) EnsureAuthWatcher();
            _usageReader.SetSuspended(_suspended);
            _usageReader.Start();
            ScheduleStandbyResetTimer();
            if (deferLaunchMs > 0 && !_suspended)
            {
                _status = "starting";
                Publish();
                ScheduleDeferredStartupLaunch(deferLaunchMs);
            }
            else
            {
                Launch();
            }
        }
        catch (Exception e) when (Expected(e)) { Stop(); _status = "storage"; }
        finally { _updated(); }
    }

    private void ScheduleDeferredStartupLaunch(int delayMs)
    {
        _deferredLaunch ??= CreateDeferredLaunchTimer();
        _deferredLaunch.Stop();
        _deferredLaunch.Interval = TimeSpan.FromMilliseconds(Math.Max(50, delayMs));
        _deferredLaunch.Start();
    }

    private DispatcherTimer CreateDeferredLaunchTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_disposed && Enabled && !_suspended && _transport is null)
                Launch();
        };
        return timer;
    }

    // Metadata-only stat for auth.json changes; NEVER opens or reads credential file bytes.
    private DateTime TryGetAuthLastWriteUtc()
    {
        try
        {
            var authPath = Path.Combine(_codexAuthDir, "auth.json");
            return File.Exists(authPath) ? File.GetLastWriteTimeUtc(authPath) : DateTime.MinValue;
        }
        catch (Exception e) when (Expected(e))
        {
            return DateTime.MinValue;
        }
    }

    private static bool IsAuthFileEvent(string? name, string? oldName = null) =>
        string.Equals(name, "auth.json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(oldName, "auth.json", StringComparison.OrdinalIgnoreCase);

    private void EnsureAuthWatcher()
    {
        if (_disposed || !Enabled || _suspended || _authWatcher is not null) return;
        try
        {
            if (!Directory.Exists(_codexAuthDir)) return;
            var watcherGen = Volatile.Read(ref _authWatcherGen);
            var watcher = new FileSystemWatcher(_codexAuthDir, "*")
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size,
            };
            watcher.Created += (_, e) => { if (IsAuthFileEvent(e.Name)) QueueAuthChangeSignal(watcherGen); };
            watcher.Changed += (_, e) => { if (IsAuthFileEvent(e.Name)) QueueAuthChangeSignal(watcherGen); };
            watcher.Deleted += (_, e) => { if (IsAuthFileEvent(e.Name)) QueueAuthChangeSignal(watcherGen); };
            watcher.Renamed += (_, e) => { if (IsAuthFileEvent(e.Name, e.OldName)) QueueAuthChangeSignal(watcherGen); };
            watcher.Error += (_, _) => OnAuthWatcherError(watcherGen);
            try
            {
                watcher.EnableRaisingEvents = true;
                _authWatcher = watcher;
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("CodexMonitor", ex);
                watcher.Dispose();
            }
        }
        catch (Exception e) when (Expected(e))
        {
            // Missing or inaccessible .codex directory must never break startup or monitoring.
        }
    }

    private void DisarmAuthWatcher()
    {
        Interlocked.Increment(ref _authWatcherGen);
        _authDebounce.Stop();
        Interlocked.Exchange(ref _authEventQueued, 0);
        var watcher = _authWatcher;
        _authWatcher = null;
        watcher?.Dispose();
    }

    private void QueueAuthChangeSignal(int watcherGen)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        if (Interlocked.Exchange(ref _authEventQueued, 1) == 1) return;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _authEventQueued, 0);
            if (_disposed || !Enabled || _suspended || watcherGen != Volatile.Read(ref _authWatcherGen)) return;
            _authDebounce.Stop();
            _authDebounce.Start();
        });
    }

    private void OnAuthWatcherError(int watcherGen)
    {
        if (_disposed || _dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed || !Enabled || _suspended || watcherGen != Volatile.Read(ref _authWatcherGen)) return;
            DisarmAuthWatcher();
            EnsureAuthWatcher();
            var currentWrite = TryGetAuthLastWriteUtc();
            if (_authWriteTracked && currentWrite != _lastObservedAuthWriteUtc)
            {
                _lastObservedAuthWriteUtc = currentWrite;
                _authDebounce.Stop();
                _authDebounce.Start();
            }
        });
    }

    private void OnAuthDebounceTick()
    {
        _authDebounce.Stop();
        if (_disposed || !Enabled || _suspended) return;
        var currentAuthWrite = TryGetAuthLastWriteUtc();
        _lastObservedAuthWriteUtc = currentAuthWrite;
        _authWriteTracked = true;
        // auth.json 删除且健康伴生进程已回报 login 未登录态时，不再重复杀进程重拉，
        // 避免登出瞬间的二次震荡；用户重新登录重建 auth.json 后会立即触发重连。
        if (currentAuthWrite == DateTime.MinValue
            && _status == "login"
            && _transport is { Failed: false })
        {
            Diag.Log("[plugins] codex auth removed while already in login state; skipping redundant recycle");
            return;
        }
        ReconnectForAuthChange();
    }

    private void ReconnectForAuthChange()
    {
        if (_disposed || !Enabled || _suspended) return;
        Diag.Log("[plugins] codex auth metadata changed; recycling companion");
        ReconnectFresh(preserveView: _last is not null);
    }

    private void ReconnectFresh(bool preserveView)
    {
        Disconnect(preserveView);
        _circuit = new(_clock);
        EnsureAuthWatcher();
        Launch();
    }

    private void VerifyAuthorizationBackground()
    {
        if (_disposed || !Enabled || Interlocked.Exchange(ref _checking, 1) == 1) return;
        // 在后台线程执行 SHA-256 与授权校验，绝不借 DispatcherPriority.Send 在 UI 线程同步读盘
        _ = Task.Run(() =>
        {
            var authorized = VerifyPackageAuthorized();
            Interlocked.Exchange(ref _checking, 0);
            if (_disposed || _dispatcher.HasShutdownStarted) return;
            if (!authorized)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (!_disposed && Enabled && !VerifyPackageAuthorized())
                    {
                        Stop();
                        _status = "storage";
                        _updated();
                    }
                });
            }
        });
    }

    private FileSystemWatcher Watch(string directory, string filter)
    {
        var watcher = new FileSystemWatcher(directory, filter);
        void Check() => VerifyAuthorizationBackground();
        watcher.Created += (_, _) => Check();
        watcher.Renamed += (_, _) => Check();
        watcher.Changed += (_, _) => Check();
        watcher.Deleted += (_, _) => Check();
        watcher.Error += (_, _) => Check();
        try { watcher.EnableRaisingEvents = true; return watcher; }
        catch { watcher.Dispose(); throw; }
    }

    private bool VerifyPackageAuthorized()
    {
        try
        {
            using var pinned = _package.Pin();
            return _package.Granted;
        }
        catch (Exception e) when (Expected(e))
        {
            return false;
        }
    }

    private bool CheckAuthorization()
    {
        if (!Enabled) return false;
        if (VerifyPackageAuthorized()) return true;
        Stop();
        _status = "storage";
        _updated();
        return false;
    }

    private static bool Expected(Exception e) =>
        e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException
            or System.Security.SecurityException or System.Runtime.InteropServices.COMException;

    private readonly record struct BackgroundLaunchPrep(
        bool Unauthorized,
        string? Client,
        DateTime AuthLastWriteUtc,
        JobBoundProcess? Process);

    private static void DisposeProcessOffUiThread(JobBoundProcess? process)
    {
        if (process is null) return;
        process.TerminateJob();
        ThreadPool.QueueUserWorkItem(static state => ((JobBoundProcess)state!).Dispose(), process);
    }

    private BackgroundLaunchPrep PrepareLaunchInBackground(
        int generation,
        Func<string?> findClient,
        bool spawnProductionCompanion)
    {
        if (!VerifyPackageAuthorized())
            return new BackgroundLaunchPrep(Unauthorized: true, Client: null, DateTime.MinValue, Process: null);

        var client = findClient();
        if (client == null)
            return new BackgroundLaunchPrep(Unauthorized: false, Client: null, DateTime.MinValue, Process: null);

        var authLastWrite = TryGetAuthLastWriteUtc();
        if (!spawnProductionCompanion)
            return new BackgroundLaunchPrep(Unauthorized: false, Client: client, authLastWrite, Process: null);

        if (_disposed || _suspended || Volatile.Read(ref _generation) != generation)
            return new BackgroundLaunchPrep(Unauthorized: false, Client: client, authLastWrite, Process: null);

        FileStream? pinned = null;
        try
        {
            pinned = _package.Pin();
            if (!_package.Granted)
            {
                pinned.Dispose();
                return new BackgroundLaunchPrep(Unauthorized: true, Client: null, DateTime.MinValue, Process: null);
            }
        }
        catch (Exception e) when (Expected(e))
        {
            pinned?.Dispose();
            return new BackgroundLaunchPrep(Unauthorized: true, Client: null, DateTime.MinValue, Process: null);
        }

        using (pinned)
        {
            if (_disposed || _suspended || Volatile.Read(ref _generation) != generation)
                return new BackgroundLaunchPrep(Unauthorized: false, Client: client, authLastWrite, Process: null);

            var process = new PluginProcessManager(_package.Executable, _package.Data, "\"" + client + "\"");
            return new BackgroundLaunchPrep(Unauthorized: false, Client: client, authLastWrite, Process: process);
        }
    }

    private async void Launch()
    {
        if (_suspended || _disposed || !Enabled) return;
        var generation = Interlocked.Increment(ref _generation);
        _status = "starting";
        if (_last is null && _store.Find(CodexPackage.Id) is not null) Publish();
        else _updated();
        JobBoundProcess? unattachedProcess = null;
        try
        {
            var findClient = FindClientForTest ?? CodexClient.Find;
            var spawnOverride = SpawnCompanionForTest;
            var prep = await Task.Run(() => PrepareLaunchInBackground(generation, findClient, spawnOverride is null)).ConfigureAwait(false);
            unattachedProcess = prep.Process;
            await _dispatcher.InvokeAsync(() =>
            {
                var ownedProcess = Interlocked.Exchange(ref unattachedProcess, null);
                if (generation != Volatile.Read(ref _generation) || _suspended || _disposed || !Enabled)
                {
                    DisposeProcessOffUiThread(ownedProcess);
                    return;
                }
                if (prep.Unauthorized)
                {
                    DisposeProcessOffUiThread(ownedProcess);
                    Stop();
                    _status = "storage";
                    _updated();
                    return;
                }
                if (prep.Client == null)
                {
                    DisposeProcessOffUiThread(ownedProcess);
                    ResetSnapshotState();
                    _status = "missing";
                    Publish();
                    return;
                }
                EnsureAuthWatcher();
                _lastObservedAuthWriteUtc = prep.AuthLastWriteUtc;
                _authWriteTracked = true;
                JobBoundProcess process;
                if (spawnOverride is not null)
                {
                    DisposeProcessOffUiThread(ownedProcess);
                    if (!CheckAuthorization()) return;
                    using var pinned = _package.Pin();
                    process = spawnOverride(prep.Client);
                }
                else
                {
                    process = ownedProcess ?? throw new IOException("Companion launch failed.");
                }
                Volatile.Write(ref _companionPid, process.Process.Id);
                try { _transport = new(process, _dispatcher, _package.Manifest, Accept, _suspended, !IsZh, IsForeground); }
                catch
                {
                    Volatile.Write(ref _companionPid, 0);
                    DisposeProcessOffUiThread(process);
                    throw;
                }
                Publish();
            });
        }
        catch (Exception e) when (Expected(e) || e is OperationCanceledException)
        {
            DisposeProcessOffUiThread(Interlocked.Exchange(ref unattachedProcess, null));
            if (!_dispatcher.HasShutdownStarted) _ = _dispatcher.BeginInvoke(() =>
            {
                if (generation == Volatile.Read(ref _generation) && !_disposed && Enabled) Failed(RpcFault.Startup);
            });
        }
        finally
        {
            DisposeProcessOffUiThread(Interlocked.Exchange(ref unattachedProcess, null));
        }
    }

    private bool TryAcceptSnapshot(PluginSnapshot sample)
    {
        if (!_resetTrackerOnNextSnapshot)
            return _tracker.TryAccept(sample);

        var fresh = new PluginFreshnessTracker(_clock);
        if (!fresh.TryAccept(sample))
            return false;

        _tracker = fresh;
        _resetTrackerOnNextSnapshot = false;
        return true;
    }

    private void Accept(Guid sessionId, RpcUpdate update)
    {
        if (_transport?.SessionId != sessionId || !Enabled) return;
        if (update.Fault is { } fault) { Failed(fault); return; }
        if (update.Clear)
        {
            ResetSnapshotState();
            _status = "starting";
        }
        List<AgyMilestoneEvent>? accountMilestones = null;
        var recordedAccount = false;
        if (update.Snapshot is { } sample && TryAcceptSnapshot(sample))
        {
            _last = sample;
            LastSuccess = sample.ObservedAt;
            _status = null;

            if (sample.Quota is { IsSample: false, AccountKey: { Length: > 0 } rawAccountKey } quota)
            {
                var nowUtc = _clock.GetUtcNow();
                var windows = new CodexAccountWindowSnapshot[quota.Windows.Length];
                for (var i = 0; i < quota.Windows.Length; i++)
                {
                    var w = quota.Windows[i];
                    TimeSpan? eta = w.EstimatedDepletionUtc is { } dep && dep > nowUtc
                        ? dep - nowUtc
                        : null;
                    windows[i] = new CodexAccountWindowSnapshot(
                        Key: w.Key,
                        DurationMinutes: w.WindowMinutes,
                        RemainingPercent: w.RemainingPercent,
                        ResetsAt: w.ResetsAtUtc,
                        BurnRatePercentPerHour: w.BurnRatePctPerHour,
                        EstimatedDepletion: eta);
                }

                var activeModelShort = _usageReader.CurrentTelemetry.ActiveModelShortName;
                _accountStore.RecordLiveSnapshot(
                    rawAccountKey,
                    quota.PlanType,
                    windows,
                    quota.SyncedAtUtc,
                    out accountMilestones,
                    activeModelShort,
                    quota.LegacyAccountKey,
                    out var healedPoisonedStandby,
                    persistAsync: true);
                if (healedPoisonedStandby)
                {
                    foreach (var cleanObs in _usageReader.GetCleanPassiveObservations())
                    {
                        _ = _accountStore.RecordPassiveSnapshot(
                            cleanObs.RawAccountKey,
                            cleanObs.PlanType,
                            cleanObs.Windows,
                            cleanObs.ObservedAt,
                            out _,
                            cleanObs.LegacyAccountKey,
                            isLiveFileTail: false,
                            persistAsync: true);
                    }
                }
                recordedAccount = true;
            }
        }
        if (update.Status != null) _status = update.Status;
        Publish();
        if (recordedAccount)
        {
            ScheduleStandbyResetTimer();
            CodexTelemetryChanged?.Invoke();
            if (!_suspended && accountMilestones is { Count: > 0 })
            {
                foreach (var ev in accountMilestones)
                    CodexMilestoneTriggered?.Invoke(ev);
            }
        }
        if (!_suspended && update.Notice != null && _tracker.Freshness == PluginFreshness.Fresh
            && !_accountStore.IsActiveAccountHidden)
        {
            var text = update.NoticeDetail?.Kind == "recovered"
                ? FormatRecoveryNotice(update.NoticeDetail.WindowMinutes, update.NoticeDetail.RemainingPercent)
                : Pick("Codex quota at 15% or less", "Codex 剩余额度已降至 15% 或以下");
            _store.Offer(CodexPackage.Id, sessionId.ToString("N") + update.Notice, text);
        }
    }

    internal static string FormatRecoveryNotice(int? windowMinutes, double? remainingPercent)
    {
        var pct = remainingPercent.HasValue
            ? remainingPercent.Value.ToString("0.##", CultureInfo.InvariantCulture) + "%"
            : "";
        if (IsZh)
        {
            var label = windowMinutes switch
            {
                300 => " 5 小时",
                10080 => " 7 天",
                > 0 => $" {windowMinutes.Value} 分钟",
                _ => " "
            };
            return pct.Length > 0
                ? $"Codex{label}额度已恢复至 {pct}"
                : $"Codex{label}额度已恢复";
        }
        var enLabel = windowMinutes switch
        {
            300 => " 5h",
            10080 => " 7d",
            > 0 => $" {windowMinutes.Value}m",
            _ => ""
        };
        return pct.Length > 0
            ? $"Codex{enLabel} quota recovered to {pct}"
            : $"Codex{enLabel} quota recovered";
    }

    private void Failed(RpcFault fault)
    {
        Diag.Log($"[plugins] {fault} {++_failures}");
        var previous = LastSuccess;
        Disconnect(preserveView: false, removeFromStore: false);
        LastSuccess = previous;
        if (_circuit.Record(fault))
        {
            _status = "paused";
            Publish();
        }
        else
        {
            _status = "retry";
            if (!_suspended) _restart.Start();
            Publish();
        }
    }

    internal void Retry()
    {
        _deferredLaunch?.Stop();
        if (!CheckAuthorization() || _suspended) return;
        EnsureAuthWatcher();
        var currentAuthWrite = TryGetAuthLastWriteUtc();
        var authChanged = _authWriteTracked && currentAuthWrite != _lastObservedAuthWriteUtc;
        if (authChanged)
        {
            _lastObservedAuthWriteUtc = currentAuthWrite;
            _authWriteTracked = true;
        }

        var needsFreshTransport = authChanged
            || _transport is null
            || _transport.Failed
            || CircuitOpen
            || _status is "retry" or "paused" or "missing" or "login" or "unsupported" or "storage" or "cleanup";
        if (needsFreshTransport)
        {
            var preserveView = _last is not null && _status is not ("missing" or "login" or "unsupported");
            ReconnectFresh(preserveView);
            return;
        }

        _transport?.Refresh();
    }

    internal void Suspend(bool value)
    {
        if (_suspended == value) return;
        Interlocked.Increment(ref _usageEpoch);
        var wasForeground = IsForeground;
        _suspended = value;
        _expiry.Stop();
        _standbyResetTimer.Stop();
        _usageReader.SetSuspended(value);
        if (value)
        {
            DisarmAuthWatcher();
            _deferredLaunch?.Stop();
            _restart.Stop();
            if (_transport is null && _status == "starting")
            {
                Interlocked.Increment(ref _generation);
                _status = "retry";
            }
        }
        if (!Enabled) return;
        if (!value)
        {
            _tracker.Resume();
            EvaluateStandbyResetMilestones();
            ScheduleStandbyResetTimer();
            EnsureAuthWatcher();
            var currentAuthWrite = TryGetAuthLastWriteUtc();
            var authChangedWhileSuspended = _authWriteTracked && currentAuthWrite != _lastObservedAuthWriteUtc;
            _lastObservedAuthWriteUtc = currentAuthWrite;
            _authWriteTracked = true;
            if (authChangedWhileSuspended)
            {
                ReconnectForAuthChange();
                return;
            }
            if (_transport is null && _status is null or "retry")
            {
                Launch();
                return;
            }
            VerifyAuthorizationBackground();
            if (_store.Find(CodexPackage.Id) != null) Publish();
        }
        _transport?.Suspend(value);
        var nowForeground = IsForeground;
        if (nowForeground != wasForeground)
            _transport?.SetActiveVisibility(nowForeground);
    }

    internal void LanguageChanged()
    {
        if (!Enabled) return;
        if (_transport != null) _transport.SetLanguage(!IsZh);
        Publish();
        CodexTelemetryChanged?.Invoke();
    }

    private void Publish()
    {
        _expiry.Stop();
        var state = _tracker.Freshness;
        if (state == PluginFreshness.Expired) _last = null;
        // Keep the sample privately for restore. Never project a hidden account's split,
        // plan or quota into the plugin view, even when no standby account is visible.
        var hidden = _last is not null && _accountStore.IsActiveAccountHidden;
        var status = hidden ? Pick("Current account hidden", "已隐藏当前账号") : _status == null ? null : Status;
        _store.Upsert(new PluginView(CodexPackage.Id, Name, Attribution, hidden ? null : _last,
            state, null, hidden ? null : LastSuccess, status));
        if (_right && _store.RightId != CodexPackage.Id) _store.SetRight(CodexPackage.Id);
        if (!_suspended && _tracker.TimeToNextTransition is { } delay)
        {
            _expiry.Interval = delay + TimeSpan.FromMilliseconds(1);
            _expiry.Start();
        }
        _updated();
    }

    internal void SetActiveVisibility(bool isForeground)
    {
        if (_disposed) return;
        var wasForeground = IsForeground;
        _activeVisible = isForeground;
        if (isForeground && Enabled && !_suspended && _deferredLaunch is { IsEnabled: true })
        {
            _deferredLaunch.Stop();
            if (_transport is null) Launch();
        }
        UpdateCadence(wasForeground, openedNow: isForeground);
    }

    internal void SetRight(bool selected)
    {
        if (Enabled && _right != selected)
        {
            _package.SetRight(selected);
            _right = selected;
        }
    }

    private void UpdateCadence(bool wasForeground, bool openedNow)
    {
        var nowForeground = IsForeground;
        if (nowForeground != wasForeground)
            _transport?.SetActiveVisibility(nowForeground);
        else if (openedNow && nowForeground && Enabled && !_suspended && _transport != null &&
                 (LastSuccess == null || _clock.GetUtcNow() - LastSuccess.Value >= TimeSpan.FromSeconds(60)))
            _transport.Refresh();
    }

    internal void Disable(bool uninstall = false)
    {
        _right = false;
        Stop();
        _status = null;
        try
        {
            _package.Revoke();
            if (uninstall)
            {
                _accountStore.DeletePersistedFiles();
                _package.Uninstall();
            }
            else _package.SetRight(false);
        }
        catch (Exception e) when (Expected(e)) { _status = uninstall ? "cleanup" : "storage"; }
        _updated();
    }

    // 仅重置内存中的实时快照与新鲜度状态，绝不在 Enabled 期间调用 _store.Remove：
    // 否则登出/重连/点击打开卡片的瞬间会把 codex-quota 临时踢出 PluginStateStore，
    // 导致工具栏反复重建、已打开的卡片被强拆，以及未登录时点击底栏图标立刻自闭（点不开）。
    private void ResetSnapshotState()
    {
        _expiry.Stop();
        _resetTrackerOnNextSnapshot = false;
        _tracker = new(_clock);
        _last = null;
        LastSuccess = null;
    }

    private void Disconnect(bool preserveView = false, bool removeFromStore = false)
    {
        Interlocked.Increment(ref _generation);
        Volatile.Write(ref _companionPid, 0);
        var transport = _transport;
        _transport = null;
        _deferredLaunch?.Stop();
        _restart.Stop();
        if (preserveView)
        {
            _resetTrackerOnNextSnapshot = true;
        }
        else
        {
            ResetSnapshotState();
            if (removeFromStore) _store.Remove(CodexPackage.Id);
        }
        transport?.Dispose();
    }

    private void Stop()
    {
        Enabled = false;
        Interlocked.Increment(ref _usageEpoch);
        _standbyResetTimer.Stop();
        DisarmAuthWatcher();
        _authWriteTracked = false;
        _usageReader.Stop();
        Disconnect(preserveView: false, removeFromStore: true);
        _grantWatcher?.Dispose();
        _packageWatcher?.Dispose();
        _grantWatcher = _packageWatcher = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _accountStore.FlushPendingWrites();
        _usageReader.TelemetryChanged -= OnUsageTelemetryChanged;
        _usageReader.MilestoneTriggered -= OnUsageMilestoneTriggered;
        _usageReader.PassiveRateLimitsObserved -= OnPassiveRateLimitsObserved;
        _usageReader.Dispose();
        CodexTelemetryChanged = null;
        CodexMilestoneTriggered = null;
    }
}
