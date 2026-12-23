using System.ComponentModel;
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
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _expiry, _restart;
    private readonly PluginStateStore _store;
    private readonly CodexPackage _package;
    private readonly Action _updated;
    private readonly TimeProvider _clock;
    private PluginCircuit _circuit;
    private PluginFreshnessTracker _tracker;
    private PluginSnapshot? _last;
    private StdioJsonRpcTransport? _transport;
    private FileSystemWatcher? _grantWatcher, _packageWatcher;
    private bool _suspended, _disposed, _right;
    private int _generation, _checking;
    private string? _status;
    private int _failures;

    internal static string Name => Pick("Codex quota monitor", "Codex 额度监控");
    internal static string Attribution => Pick("Reviewed · Runs as you", "已审阅 · 当前用户权限伴生程序");
    internal bool Enabled { get; private set; }
    internal bool CircuitOpen => _status == "paused";
    internal bool Installed => Directory.Exists(_package.Package) || Directory.Exists(_package.Data);
    internal DateTimeOffset? LastSuccess { get; private set; }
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
        TimeProvider? clock = null)
    {
        _dispatcher = dispatcher;
        _store = store;
        _updated = updated;
        _package = new(root);
        _clock = clock ?? TimeProvider.System;
        _tracker = new(_clock);
        _circuit = new(_clock);
        _expiry = new(DispatcherPriority.Normal, dispatcher);
        _expiry.Tick += (_, _) => Publish();
        _restart = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _restart.Tick += (_, _) => { _restart.Stop(); if (Enabled) Launch(); };
    }

    internal void Start(bool confirmed = false)
    {
        if (Enabled || _disposed) return;
        try
        {
            if (!confirmed && !_package.Granted) return;
            if (PluginProcessManager.Elevated) { _status = "elevated"; return; }
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full",
                "Release", null) is not int release || release < 528040) { _status = "framework"; return; }
            if (confirmed) _package.Install();
            _right = _package.Right;
            _circuit = new(_clock);
            _grantWatcher = Watch(_package.Root, "plugin-grants.json");
            _packageWatcher = Watch(_package.Package, "*");
            Enabled = true;
            Launch();
        }
        catch (Exception e) when (Expected(e)) { Stop(); _status = "storage"; }
        finally { _updated(); }
    }

    private FileSystemWatcher Watch(string directory, string filter)
    {
        var watcher = new FileSystemWatcher(directory, filter);
        void Check()
        {
            if (Interlocked.Exchange(ref _checking, 1) == 1) return;
            _dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
            {
                Interlocked.Exchange(ref _checking, 0);
                if (Enabled) CheckAuthorization();
            });
        }
        watcher.Created += (_, _) => Check();
        watcher.Renamed += (_, _) => Check();
        watcher.Changed += (_, _) => Check();
        watcher.Deleted += (_, _) => Check();
        watcher.Error += (_, _) => Check();
        try { watcher.EnableRaisingEvents = true; return watcher; }
        catch { watcher.Dispose(); throw; }
    }

    private bool CheckAuthorization()
    {
        if (!Enabled) return false;
        try
        {
            using var pinned = _package.Pin();
            if (_package.Granted) return true;
        }
        catch (Exception e) when (Expected(e)) { }
        Stop();
        _status = "storage";
        _updated();
        return false;
    }

    private static bool Expected(Exception e) =>
        e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException
            or System.Security.SecurityException or System.Runtime.InteropServices.COMException;

    private async void Launch()
    {
        if (!CheckAuthorization()) return;
        var generation = ++_generation;
        _status = "starting";
        _updated();
        try
        {
            var client = await Task.Run(CodexClient.Find).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                if (generation != _generation || !CheckAuthorization()) return;
                if (client == null)
                {
                    _status = "missing";
                    Publish();
                    return;
                }
                using var pinned = _package.Pin();
                var process = new PluginProcessManager(_package.Executable, _package.Data, "\"" + client + "\"");
                try { _transport = new(process, _dispatcher, _package.Manifest, Accept, _suspended, !IsZh); }
                catch { process.Dispose(); throw; }
                Publish();
            });
        }
        catch (Exception e) when (Expected(e) || e is TaskCanceledException)
        {
            if (!_dispatcher.HasShutdownStarted) _ = _dispatcher.BeginInvoke(() =>
            {
                if (generation == _generation) Failed(RpcFault.Startup);
            });
        }
    }

    private void Accept(Guid sessionId, RpcUpdate update)
    {
        if (_transport?.SessionId != sessionId || !Enabled) return;
        if (update.Fault is { } fault) { Failed(fault); return; }
        if (update.Clear)
        {
            Clear();
            _status = "starting";
        }
        if (update.Snapshot is { } sample && _tracker.TryAccept(sample))
        {
            _last = sample;
            LastSuccess = sample.ObservedAt;
            _status = null;
        }
        if (update.Status != null) _status = update.Status;
        Publish();
        if (!_suspended && update.Notice != null && _tracker.Freshness == PluginFreshness.Fresh)
            _store.Offer(CodexPackage.Id, sessionId.ToString("N") + update.Notice,
                Pick("Codex quota at 15% or less", "Codex 剩余额度已降至 15% 或以下"));
    }

    private void Failed(RpcFault fault)
    {
        Diag.Log($"[plugins] {fault} {++_failures}");
        var previous = LastSuccess;
        Disconnect();
        LastSuccess = previous;
        if (_circuit.Record(fault))
        {
            _status = "paused";
            Publish();
        }
        else
        {
            _status = "retry";
            _restart.Start();
            _updated();
        }
    }

    internal void Retry()
    {
        if (!CheckAuthorization() || _suspended) return;
        if (CircuitOpen || _status == "missing")
        {
            Disconnect();
            _circuit = new(_clock);
            Launch();
        }
        else _transport?.Refresh();
    }

    internal void Suspend(bool value)
    {
        if (_suspended == value) return;
        _suspended = value;
        _expiry.Stop();
        if (!Enabled) return;
        if (!value)
        {
            if (!CheckAuthorization()) return;
            _tracker.Resume();
            if (_store.Find(CodexPackage.Id) != null) Publish();
        }
        _transport?.Suspend(value);
    }

    internal void LanguageChanged()
    {
        if (!Enabled) return;
        if (_transport != null) _transport.SetLanguage(!IsZh);
        Publish();
    }

    private void Publish()
    {
        _expiry.Stop();
        var state = _tracker.Freshness;
        if (state == PluginFreshness.Expired) _last = null;
        _store.Upsert(new PluginView(CodexPackage.Id, Name, Attribution, _last, state, null, LastSuccess,
            _status == null ? null : Status));
        if (_right && _store.RightId != CodexPackage.Id) _store.SetRight(CodexPackage.Id);
        if (!_suspended && _tracker.TimeToNextTransition is { } delay)
        {
            _expiry.Interval = delay + TimeSpan.FromMilliseconds(1);
            _expiry.Start();
        }
        _updated();
    }

    internal void SetRight(bool selected)
    {
        if (Enabled && _right != selected)
        {
            _package.SetRight(selected);
            _right = selected;
        }
    }

    internal void Disable(bool uninstall = false)
    {
        Stop();
        _status = null;
        try
        {
            _package.Revoke();
            if (uninstall) _package.Uninstall();
            else _package.SetRight(false);
        }
        catch (Exception e) when (Expected(e)) { _status = uninstall ? "cleanup" : "storage"; }
        _updated();
    }

    private void Clear()
    {
        _expiry.Stop();
        _tracker = new(_clock);
        _last = null;
        LastSuccess = null;
        _store.Remove(CodexPackage.Id);
    }

    private void Disconnect()
    {
        _generation++;
        var transport = _transport;
        _transport = null;
        _restart.Stop();
        Clear();
        transport?.Dispose();
    }

    private void Stop()
    {
        Enabled = false;
        Disconnect();
        _grantWatcher?.Dispose();
        _packageWatcher?.Dispose();
        _grantWatcher = _packageWatcher = null;
    }

    public void Dispose() { _disposed = true; Stop(); }
}
