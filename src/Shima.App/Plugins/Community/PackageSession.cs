using System.IO;
using System.Windows.Threading;
using static Shima.Plugins.SafePluginArchiveExtractor;
using static Shima.Core.Loc;

namespace Shima.Plugins;

internal sealed class PackageSession(PackageInfo info, string directory, string data, string? source,
    PluginStateStore store, Dispatcher dispatcher, Func<bool> authorized, Action failed) : IDisposable
{
    private readonly PluginFreshnessTracker _lease = new();
    private readonly DispatcherTimer _expiry = new(DispatcherPriority.Background, dispatcher);
    private FileSystemWatcher? _watcher;
    private StdioJsonRpcTransport? _transport;
    private PluginSnapshot? _last;
    private int _pending;
    private long _seq;
    private bool _active, _disposed, _paused, _reading, _again;
    internal bool Healthy => !_disposed && (_transport?.Ready ?? true);

    internal async Task Prepare(bool paused)
    {
        _paused = paused;
        _expiry.Tick += (_, _) =>
        {
            _expiry.Stop();
            Publish();
        };
        if (!authorized()) throw new UnauthorizedAccessException();
        if (info.Entry != null)
        {
            if (!info.Official) throw new UnauthorizedAccessException();
            string exe = Path.Combine(directory, info.Entry);
            PluginLocalPath.Check(exe);
            using var pin = File.OpenRead(exe);
            var child = new PluginProcessManager(exe, data);
            try { _transport = new(child, dispatcher, info.Contract, Accept, paused, !IsZh); }
            catch { child.Dispose(); throw; }
            long deadline = Environment.TickCount64 + 5000;
            while (!Healthy)
            {
                if (_disposed || _transport.Failed || Environment.TickCount64 >= deadline) throw new IOException("Handshake failed.");
                await Task.Delay(25);
            }
            return;
        }

        if (source == null) throw new InvalidDataException("Choose a file.");
        CheckLocal(source);
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(source)!, Path.GetFileName(source));
        void Refresh()
        {
            if (Interlocked.Exchange(ref _pending, 1) != 0) return;
            dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref _pending, 0);
                Retry();
            });
        }
        _watcher.Changed += (_, _) => Refresh();
        _watcher.Created += (_, _) => Refresh();
        _watcher.Renamed += (_, _) => Refresh();
        _watcher.Deleted += (_, _) => Refresh();
        _watcher.Error += (_, _) => Refresh();
        var first = await Task.Run(Read);
        if (!_lease.TryAccept(first)) throw new InvalidDataException("Invalid observation.");
        _last = first;
        if (!_disposed) _watcher.EnableRaisingEvents = true;
    }

    private static void CheckLocal(string file)
    {
        if (!Path.IsPathFullyQualified(file) || file.StartsWith('\\') || file.StartsWith('/') ||
            !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(file)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException();
        PluginLocalPath.Check(file);
    }

    private PluginSnapshot Read()
    {
        CheckLocal(source!);
        var bytes = SmallFile(source!, out var written);
        if (info.Map == null) return SepPayloadValidator.ParseSnapshot(bytes, info.Contract);
        // A retry, resume or spurious watcher event does not create a new observation.
        return info.Map.Read(bytes, Interlocked.Increment(ref _seq), info.Contract.Slots.Contains("right_split"))
            with { ObservedAt = written };
    }

    internal void Activate()
    {
        _active = true;
        Publish();
    }

    private void Accept(Guid session, RpcUpdate update)
    {
        if (_disposed || session != _transport?.SessionId) return;
        if (update.Fault != null)
        {
            if (_active) failed();
            return;
        }
        if (update.Clear) _last = null;
        if (update.Snapshot != null && _lease.TryAccept(update.Snapshot)) _last = update.Snapshot;
        Publish();
        if (!_paused && _active && update.Notice != null && _last != null && authorized())
            store.Offer(info.Id, session.ToString("N") + update.Notice, _last.Summary);
    }

    private void Publish()
    {
        _expiry.Stop();
        if (!_active || _disposed || _paused) return;
        if (!authorized()) { failed(); return; }
        var state = _last == null ? PluginFreshness.Expired : _lease.Freshness;
        store.Upsert(new(info.Id, info.Name, info.Badge, state == PluginFreshness.Expired ? null : _last, state,
            directory, _last?.ObservedAt, AllowRetry: info.Map == null));
        if (_lease.TimeToNextTransition is { } delay)
        {
            _expiry.Interval = delay + TimeSpan.FromMilliseconds(5);
            _expiry.Start();
        }
    }

    internal async void Retry()
    {
        if (_disposed || !_active || _paused) return;
        if (!authorized()) { failed(); return; }
        if (_transport != null) { _transport.Refresh(); return; }
        if (_reading) { _again = true; return; }
        _reading = true;
        do
        {
            _again = false;
            try
            {
                var next = await Task.Run(Read);
                if (!_disposed && _lease.TryAccept(next)) _last = next;
            }
            catch (Exception e) when (PluginCatalog.Expected(e)) { /* Preserve the last valid observation until its lease expires. */ }
            Publish();
            if (_again) await Task.Delay(100);
        } while (_again && !_disposed && !_paused);
        _reading = false;
    }

    internal void Suspend(bool value)
    {
        if (_paused == value || _disposed) return;
        _paused = value;
        _transport?.Suspend(value);
        _expiry.Stop();
        if (!value)
        {
            _lease.Resume();
            Publish();
            if (_transport == null) Retry();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_active) store.Remove(info.Id);
        _expiry.Stop();
        _watcher?.Dispose();
        _transport?.Dispose();
    }
}
