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
    internal bool IsSuspendedForTest => _suspended;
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
    private string TrialFile => Local("plugin-catalog", "trial.json");
    private sealed record Trial(InstalledPlugin? Previous, InstalledPlugin Candidate);
    private string RightFile => Local("plugin-catalog", "right");

    internal async Task Start(bool online = true)
    {
        try
        {
            if (!Directory.Exists(Local("plugin-catalog"))) return;
            Catalog.Load();
            try { RecoverTrial(); }
            catch (Exception e) when (Expected(e)) { CleanupPending = true; }
            if (File.Exists(RightFile))
            {
                var right = File.ReadAllText(RightFile);
                _right = PackageLock.IsReservedBuiltInId(right) ? null : right;
            }
            var dir = Local("plugin-catalog", "active");
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json").Take(64))
            {
                try
                {
                    if (PackageLock.IsReservedBuiltInId(Path.GetFileNameWithoutExtension(file)))
                        throw new InvalidDataException("Reserved built-in plugin ID.");
                    var row = Decode<InstalledPlugin>(SmallFile(file, 512 * 1024));
                    var info = row.Info;
                    if (PackageLock.IsReservedBuiltInId(info.Id) || !info.CanInstall || file != Receipt(info.Id))
                        throw new InvalidDataException();
                    Catalog.CheckPublisher(info);
                    _installed[info.Id] = row;
                }
                catch (Exception e) when (Expected(e))
        {
            StorageFailure = true;
            Diag.Log($"[plugins/community] Start storage failure: {e.GetType().Name}: {e.Message}");
        }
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
                    catch (Exception e) when (Expected(e))
        {
            StorageFailure = true;
            Diag.Log($"[plugins/community] Start storage failure: {e.GetType().Name}: {e.Message}");
        }
                }
            }
            finally { _gate.Release(); }
        }
        catch (Exception e) when (Expected(e))
        {
            StorageFailure = true;
            Diag.Log($"[plugins/community] Start storage failure: {e.GetType().Name}: {e.Message}");
        }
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
                catch (Exception e) when (Expected(e))
        {
            StorageFailure = true;
            Diag.Log($"[plugins/community] Start storage failure: {e.GetType().Name}: {e.Message}");
        }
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

    // Grants and receipts live in separate files. Record both sides first, then use
    // the atomic receipt replacement as the commit point, including after a crash.
    private void RecoverTrial()
    {
        Trial trial;
        try { trial = Decode<Trial>(SmallFile(TrialFile, 1024 * 1024)); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        var next = trial.Candidate;
        var id = next.Info.Id;
        if (PackageLock.IsReservedBuiltInId(id) || !next.Info.CanInstall || trial.Previous is { } previous &&
            (PackageLock.IsReservedBuiltInId(previous.Info.Id) || !previous.Info.CanInstall || previous.Info.Id != id))
            throw new InvalidDataException();
        InstalledPlugin? active;
        try { active = Decode<InstalledPlugin>(SmallFile(Receipt(id), 512 * 1024)); }
        catch (FileNotFoundException) { active = null; }
        catch (DirectoryNotFoundException) { active = null; }
        if (active != next && active != trial.Previous) throw new InvalidDataException();
        var unused = active == next ? trial.Previous : next;
        if (unused != null)
        {
            if (unused.GrantId != active?.GrantId)
                Grant(unused, false);
            if (unused.Pin.Version != active?.Pin.Version)
            {
                var dir = Local("plugins", id, unused.Pin.Version);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            if (unused.Pin.Sha256 != active?.Pin.Sha256) DeleteArchive(unused);
        }
        var pending = Zip(next) + ".pending";
        PluginLocalPath.Check(pending);
        File.Delete(pending);
        File.Delete(TrialFile);
    }

    private void DeleteArchive(InstalledPlugin row)
    {
        File.Delete(Zip(row));
        File.Delete(Local("plugin-catalog", row.Pin.Sha256 + ".proof"));
    }

    private string CheckVersionLock(PackageInfo item, string identity)
    {
        var source = PackageLock.Digest(System.Text.Encoding.UTF8.GetBytes(item.Source));
        var pin = Local("plugin-catalog", "locks", source, item.Id, item.Pin.Version);
        var legacy = Local("plugin-catalog", "locks", item.Id, item.Pin.Version);
        foreach (var path in new[] { pin, legacy })
        {
            string saved;
            try { saved = System.Text.Encoding.UTF8.GetString(SmallFile(path)); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if (path == legacy && !saved.StartsWith(item.Source + "\n", StringComparison.Ordinal)) continue;
            if (saved != identity) throw new InvalidDataException("Replaced version.");
        }
        return pin;
    }

    internal async Task Install(PackageInfo item, byte[] bytes, string? selectedFile)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed || PackageLock.IsReservedBuiltInId(item.Id) || !Catalog.Eligible(item) || item.Entry == null && selectedFile == null)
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
            RecoverTrial();
            string identity = item.Source + "\n" + item.Pin.Sha256;
            string pin = CheckVersionLock(item, identity);
            if (old?.Pin.Version == item.Pin.Version && old.Pin.Sha256 != item.Pin.Sha256)
                throw new InvalidDataException("Replaced version.");
            if (bytes.Length != item.Pin.ByteSize || PackageLock.Digest(bytes) != item.Pin.Sha256)
                throw new InvalidDataException("Package digest.");
            AtomicFile.WriteText(TrialFile, JsonSerializer.Serialize(new Trial(old, next), PackageLock.Json));
            try
            {
                await Task.Run(() => SafePluginArchiveExtractor.Install(_root, item, bytes));
                if (_disposed || !Catalog.Eligible(item)) throw new InvalidDataException();
                AtomicFile.WriteText(pin, identity);
                Catalog.SaveProof(item);
                var archive = Zip(next);
                var tmp = archive + ".pending";
                PluginLocalPath.Check(tmp);
                await File.WriteAllBytesAsync(tmp, bytes);
                File.Move(tmp, archive, true);
                Watch();
                var wasRunning = Running(id);
                Stop(id);
                try { await Activate(next, trial: true); }
                catch
                {
                    if (wasRunning && old != null && Authorized(old)) await Activate(old, false);
                    throw;
                }
            }
            finally
            {
                try { RecoverTrial(); }
                catch (Exception e) when (Expected(e)) { CleanupPending = true; }
            }
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    internal async Task Enable(InstalledPlugin row)
    {
        await _gate.WaitAsync();
        try
        {
            RecoverTrial();
            var id = row.Info.Id;
            if (PackageLock.IsReservedBuiltInId(id) || !_installed.TryGetValue(id, out var current) || current != row || Running(id))
                throw new InvalidDataException();
            await Activate(row, trial: false, enable: true);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    private async Task Activate(InstalledPlugin row, bool trial, bool enable = false)
    {
        var info = row.Info;
        if (PackageLock.IsReservedBuiltInId(info.Id))
            throw new InvalidDataException("Reserved built-in plugin ID.");
        Catalog.CheckProof(info);
        var directory = await Task.Run(() => SafePluginArchiveExtractor.Install(_root, info, SmallFile(Zip(row), PackageLock.MaxArchive)));
        bool preparing = trial || enable;
        bool Allowed() => preparing
            ? !_disposed && !Catalog.Revoked(row.Pin.Sha256) && (!trial || Catalog.Eligible(info))
            : Authorized(row);
        if (!Allowed()) throw new UnauthorizedAccessException();
        var data = Local("plugin-data", info.Id);
        Directory.CreateDirectory(data);
        var session = new PackageSession(info, directory, data, row.SourceFile, _store, _dispatcher,
            Allowed, () => { Stop(info.Id); Changed?.Invoke(); });
        _pending.Add(row.Pin.Sha256, session);
        try
        {
            await session.Prepare(_suspended);
            if (!session.Healthy || !Allowed()) throw new InvalidDataException();
            if (preparing)
            {
                Catalog.CheckProof(info);
                Grant(row, true);
                preparing = false;
                if (!Authorized(row)) throw new UnauthorizedAccessException();
                if (trial) AtomicFile.WriteText(Receipt(info.Id), JsonSerializer.Serialize(row, PackageLock.Json));
            }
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
            if (PackageLock.IsReservedBuiltInId(id))
                throw new InvalidDataException("Reserved built-in plugin ID.");
            RecoverTrial();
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
                DeleteArchive(row);
                File.Delete(Receipt(id));
                _installed.Remove(id);
            }
            catch (Exception e) when (Expected(e)) { CleanupPending = true; }
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    internal void SetRight(string? id)
    {
        if (id == null || PackageLock.IsReservedBuiltInId(id) || !_live.ContainsKey(id)) id = null;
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
