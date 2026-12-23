using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Shima.Core;
using static Shima.Plugins.PluginCatalog;
using static Shima.Plugins.SafePluginArchiveExtractor;

namespace Shima.Plugins;

// The active receipt is the sole commit point. An interrupted trial leaves the old receipt and grant intact.
internal sealed record InstalledPlugin(PackageLock Pin, bool Official, string? SourceFile)
{
    internal PackageInfo Info => Pin.Inspect(Official);
    internal string GrantId => Info.Id + "@" + Pin.Sha256 + ":" +
        PackageLock.Digest(System.Text.Encoding.UTF8.GetBytes(GrantSource));
    internal string GrantSource => SourceFile == null ? Info.Source : Info.Source + ":file:" +
        PackageLock.Digest(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(SourceFile)));
}

internal sealed class CommunityManager : IDisposable
{
    private readonly string _root;
    private readonly Dispatcher _dispatcher;
    private readonly PluginStateStore _store;
    private readonly PluginGrantStore _grants;
    private readonly Dictionary<string, InstalledPlugin> _installed = [];
    private readonly Dictionary<string, PackageSession> _live = [];
    private readonly Dictionary<string, PackageSession> _pending = [];
    private readonly DispatcherTimer _refresh;
    private FileSystemWatcher? _watch;
    private readonly SemaphoreSlim _gate = new(1);
    private bool _disposed, _suspended;
    private string? _right;
    internal PluginCatalog Catalog { get; }
    internal IEnumerable<InstalledPlugin> Installed => _installed.Values;
    internal event Action? Changed;
    internal bool Running(string id) => _live.ContainsKey(id);
    internal bool CleanupPending { get; private set; }
    internal bool RevocationHit { get; private set; }
    internal bool StorageFailure { get; private set; }

    internal CommunityManager(string root, Dispatcher dispatcher, PluginStateStore store, PluginCatalog? catalog = null)
    {
        _root = root;
        _dispatcher = dispatcher;
        _store = store;
        _grants = new(root);
        Catalog = catalog ?? new(root);
        Catalog.Changed += Recheck;
        _refresh = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromHours(6) };
        _refresh.Tick += async (_, _) => { if (!_suspended) await Catalog.Refresh(false); };
    }

    private string Local(params string[] segments)
    {
        var file = Path.Combine([_root, .. segments]);
        PluginLocalPath.Check(file);
        return file;
    }

    private string Receipt(string id) => Local("plugin-catalog", "active", id + ".json");
    private string Zip(InstalledPlugin row) => Local("plugin-catalog", row.Pin.Sha256 + ".zip");
    private string RightFile => Local("plugin-catalog", "right");

    internal async Task Start(bool online = true)
    {
        try
        {
            if (!Directory.Exists(Local("plugin-catalog"))) return;
            Catalog.Load();
            if (File.Exists(RightFile)) _right = File.ReadAllText(RightFile);
            var dir = Local("plugin-catalog", "active");
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json").Take(64))
            {
                try
                {
                    var row = Decode<InstalledPlugin>(SmallFile(file, 512 * 1024));
                    var info = row.Info;
                    if (!info.CanInstall || file != Receipt(info.Id)) throw new InvalidDataException();
                    Catalog.CheckPublisher(info);
                    _installed[info.Id] = row;
                }
                catch (Exception e) when (Expected(e)) { StorageFailure = true; }
            }
            if (_installed.Count == 0) return;
            Watch();
            Recheck();
            if (online) _ = Catalog.Refresh(false);
            await _gate.WaitAsync();
            try
            {
                foreach (var row in _installed.Values.ToArray())
                {
                    if (!Authorized(row)) continue;
                    try { await Activate(row, false); }
                    catch (Exception e) when (Expected(e)) { StorageFailure = true; }
                }
            }
            finally { _gate.Release(); }
        }
        catch (Exception e) when (Expected(e)) { StorageFailure = true; }
        finally { Changed?.Invoke(); }
    }

    private void Watch()
    {
        if (_watch != null) return;
        _refresh.Start();
        _watch = new(_root, "plugin-grants.json");
        void Check() => _dispatcher.BeginInvoke(DispatcherPriority.Send, Recheck);
        _watch.Changed += (_, _) => Check();
        _watch.Created += (_, _) => Check();
        _watch.Deleted += (_, _) => Check();
        _watch.Renamed += (_, _) => Check();
        _watch.Error += (_, _) => Check();
        _watch.EnableRaisingEvents = true;
    }

    private bool Authorized(InstalledPlugin row) => !_disposed && !Catalog.Revoked(row.Pin.Sha256) &&
        _grants.IsGranted(row.GrantId, row.GrantSource, row.Pin.Sha256);

    private void Grant(InstalledPlugin row, bool enabled) =>
        _grants.SetGranted(row.GrantId, row.GrantSource, row.Pin.Sha256, enabled);

    private void Recheck()
    {
        if (!_dispatcher.CheckAccess()) { _ = _dispatcher.InvokeAsync(Recheck); return; }
        if (_disposed) return;
        foreach (var (id, row) in _installed.ToArray())
        {
            if (Authorized(row)) continue;
            Stop(id);
            if (Catalog.Known && Catalog.Revoked(row.Pin.Sha256))
            {
                RevocationHit = true;
                try { if (_grants.IsGranted(row.GrantId, row.GrantSource, row.Pin.Sha256)) Grant(row, false); }
                catch (Exception e) when (Expected(e)) { StorageFailure = true; }
            }
        }
        foreach (var (hash, pending) in _pending.ToArray())
            if (Catalog.Revoked(hash)) pending.Dispose();
        Changed?.Invoke();
    }

    private void Stop(string id)
    {
        if (_live.Remove(id, out var previous)) previous.Dispose();
    }

    internal async Task Install(PackageInfo item, byte[] bytes, string? selectedFile)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed || !Catalog.Eligible(item) || item.Entry == null && selectedFile == null)
                throw new InvalidDataException();
            var id = item.Id;
            if (selectedFile != null)
            {
                selectedFile = Path.GetFullPath(selectedFile);
                foreach (string owned in new[] { "plugins", "plugin-data", "plugin-catalog" })
                    if (selectedFile.StartsWith(Local(owned) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Select an external data file.");
            }
            var next = new InstalledPlugin(item.Pin, item.Official, selectedFile);
            _installed.TryGetValue(id, out var old);
            if (old == null && _installed.Count >= 64) throw new InvalidDataException();
            if (old != null && (old.Info.Source != item.Source ||
                Version.Parse(old.Pin.Version) > Version.Parse(item.Pin.Version))) throw new InvalidDataException("Source or downgrade.");
            string pin = Local("plugin-catalog", "locks", id, item.Pin.Version);
            string identity = item.Source + "\n" + item.Pin.Sha256;
            if (File.Exists(pin) && File.ReadAllText(pin) != identity) throw new InvalidDataException("Replaced version.");
            await Task.Run(() => SafePluginArchiveExtractor.Install(_root, item, bytes));
            if (_disposed || !Catalog.Eligible(item)) throw new InvalidDataException();
            AtomicFile.WriteText(pin, identity);
            Catalog.SaveProof(item);
            var archive = Zip(next);
            string tmp = archive + "." + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllBytesAsync(tmp, bytes);
                File.Move(tmp, archive, true);
            }
            finally { File.Delete(tmp); }
            if (_disposed || !Catalog.Eligible(item)) throw new InvalidDataException();
            Watch();
            var wasRunning = Running(id);
            Grant(next, true);
            Stop(id);
            try { await Activate(next, true); }
            catch
            {
                if (old?.GrantId != next.GrantId || !wasRunning) Grant(next, false);
                if (wasRunning && old != null && Authorized(old)) await Activate(old, false);
                throw;
            }
            if (old != null && old.GrantId != next.GrantId) Grant(old, false);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    private async Task Activate(InstalledPlugin row, bool trial)
    {
        var info = row.Info;
        Catalog.CheckProof(info);
        var directory = await Task.Run(() => SafePluginArchiveExtractor.Install(_root, info, SmallFile(Zip(row), PackageLock.MaxArchive)));
        if (!Authorized(row)) throw new UnauthorizedAccessException();
        var data = Local("plugin-data", info.Id);
        Directory.CreateDirectory(data);
        var session = new PackageSession(info, directory, data, row.SourceFile, _store, _dispatcher,
            () => Authorized(row), () => { Stop(info.Id); Changed?.Invoke(); });
        _pending.Add(row.Pin.Sha256, session);
        try
        {
            await session.Prepare(_suspended);
            if (!session.Healthy || !Authorized(row) || trial && !Catalog.Eligible(info)) throw new InvalidDataException();
            if (trial) AtomicFile.WriteText(Receipt(info.Id), JsonSerializer.Serialize(row, PackageLock.Json));
            _installed[info.Id] = row;
            _live[info.Id] = session;
            session.Activate();
            if (_right == info.Id) _store.SetRight(info.Id);
        }
        catch { session.Dispose(); throw; }
        finally { _pending.Remove(row.Pin.Sha256); }
    }

    internal async Task Remove(string id, bool uninstall)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_installed.TryGetValue(id, out var row)) return;
            Stop(id);
            Grant(row, false);
            if (_right == id) SetRight(null);
            if (!uninstall) return;
            // Only host-owned files and directories. Never follow the user's data source.
            CleanupPending = false;
            try
            {
                foreach (var dir in new[] { Local("plugins", id), Local("plugin-data", id) })
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                File.Delete(Zip(row));
                File.Delete(Receipt(id));
                _installed.Remove(id);
            }
            catch (Exception e) when (Expected(e)) { CleanupPending = true; }
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    internal void SetRight(string? id)
    {
        if (id == null || !_live.ContainsKey(id)) id = null;
        if (_right == id) return;
        if (id == null) File.Delete(RightFile);
        else AtomicFile.WriteText(RightFile, id);
        _right = id;
    }
    internal void Retry(string id) { if (_live.TryGetValue(id, out var s)) s.Retry(); }
    internal void Suspend(bool paused)
    {
        _suspended = paused;
        foreach (var s in _live.Values.Concat(_pending.Values).ToArray()) s.Suspend(paused);
    }
    public void Dispose()
    {
        _disposed = true;
        _watch?.Dispose();
        _refresh.Stop();
        Catalog.Changed -= Recheck;
        foreach (var session in _live.Values.Concat(_pending.Values)) session.Dispose();
        _live.Clear();
    }
}
