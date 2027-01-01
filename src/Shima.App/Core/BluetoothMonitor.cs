using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Shima.Core;

internal sealed record BluetoothRow(string Key, string Name, int? Battery, Guid Container = default);
internal enum BluetoothNoticeKind { Connected, Disconnected, Low }
internal sealed record BluetoothNotice(BluetoothRow Row, BluetoothNoticeKind Kind);

internal sealed class BluetoothTransitions
{
    private Dictionary<string, BluetoothRow>? _previous;
    private readonly HashSet<string> _low = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<BluetoothNotice> Update(IReadOnlyList<BluetoothRow> rows)
    {
        var now = rows.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var notices = new List<BluetoothNotice>();
        if (_previous is not null)
        {
            foreach (var prior in _previous.Values)
            {
                if (now.ContainsKey(prior.Key)) continue;
                _low.Remove(prior.Key);
                notices.Add(new(prior, BluetoothNoticeKind.Disconnected));
            }
        }
        foreach (var row in now.Values)
        {
            if (row.Battery is >= 25) _low.Remove(row.Key);
            var low = row.Battery is <= 20 && _low.Add(row.Key);
            if (_previous is null) continue; // startup / resume baseline
            if (low) notices.Add(new(row, BluetoothNoticeKind.Low));
            else if (!_previous.ContainsKey(row.Key)) notices.Add(new(row, BluetoothNoticeKind.Connected));
        }
        _previous = now;
        return notices;
    }
}

/// <summary>Only paired endpoints participate. Battery values are read from the OS on the worker thread.</summary>
internal sealed class BluetoothMonitor : IDisposable
{
    private const string Connected = "System.Devices.Aep.IsConnected";
    private const string Paired = "System.Devices.Aep.IsPaired";
    private const string Container = "System.Devices.Aep.ContainerId";
    private const string Battery = "System.Devices.BatteryLife";
    private readonly object _gate = new();
    private readonly List<DeviceWatcher> _watchers = [];
    private readonly HashSet<DeviceWatcher> _starting = [];
    private readonly Dictionary<string, (DeviceWatcher Owner, DeviceInformation Device)> _known =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Threading.Timer _timer;
    private bool _disposed, _reading, _again, _started;
    private long _revision;
    private readonly Action<BluetoothMonitor, BluetoothRow[], bool> _publish;

    internal BluetoothMonitor(Action<BluetoothMonitor, BluetoothRow[], bool> publish)
    {
        _publish = publish;
        _timer = new(_ => Read(), null, Timeout.Infinite, Timeout.Infinite);
    }

    internal void Start() => _ = Task.Run(() =>
    {
        StartWatcher(() => BluetoothDevice.GetDeviceSelectorFromPairingState(true));
        StartWatcher(() => BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        lock (_gate)
        {
            _started = true;
            Schedule(550);
        }
    });

    private void StartWatcher(Func<string> selector)
    {
        DeviceWatcher? watcher = null;
        try
        {
            watcher = DeviceInformation.CreateWatcher(selector(),
                new[] { Paired, Connected, Container, Battery }, DeviceInformationKind.AssociationEndpoint);
            lock (_gate)
            {
                if (_disposed) return;
                _watchers.Add(watcher);
                _starting.Add(watcher);
                watcher.Added += Added;
                watcher.Updated += Updated;
                watcher.Removed += Removed;
                watcher.EnumerationCompleted += Ready;
                watcher.Stopped += Stopped;
                watcher.Start();
            }
        }
        catch (Exception)
        {
            if (watcher is null) return;
            lock (_gate)
            {
                _watchers.Remove(watcher);
                _starting.Remove(watcher);
            }
            Stop(watcher);
        }
    }

    private void Added(DeviceWatcher watcher, DeviceInformation endpoint)
    {
        lock (_gate)
        {
            if (_disposed || !_watchers.Contains(watcher)) return;
            _known[endpoint.Id] = (watcher, endpoint);
            Schedule(550);
        }
    }

    private void Updated(DeviceWatcher watcher, DeviceInformationUpdate delta)
    {
        lock (_gate)
        {
            if (_disposed || !_known.TryGetValue(delta.Id, out var endpoint) || endpoint.Owner != watcher) return;
            try
            {
                var changes = delta.Properties;
                if (!changes.ContainsKey(Connected) && !changes.ContainsKey(Paired)
                    && !changes.ContainsKey(Container) && !changes.ContainsKey(Battery)
                    && !changes.ContainsKey("System.ItemNameDisplay")) return;
                endpoint.Device.Update(delta);
            }
            catch (Exception) { return; }
            Schedule(550);
        }
    }

    private void Removed(DeviceWatcher watcher, DeviceInformationUpdate delta)
    {
        lock (_gate)
        {
            if (!_disposed && _known.TryGetValue(delta.Id, out var endpoint) && endpoint.Owner == watcher
                && _known.Remove(delta.Id)) Schedule(650);
        }
    }

    private void Ready(DeviceWatcher watcher, object args)
    {
        lock (_gate)
        {
            _starting.Remove(watcher);
            Schedule(550);
        }
    }

    private void Stopped(DeviceWatcher watcher, object args)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _starting.Remove(watcher);
            _watchers.Remove(watcher);
            // A stopped watcher cannot vouch for previously connected endpoints.
            foreach (var id in _known.Where(p => p.Value.Owner == watcher).Select(p => p.Key).ToArray())
                _known.Remove(id);
            Schedule(0);
        }
        Stop(watcher);
    }

    internal void Refresh()
    {
        lock (_gate) Schedule(0);
    }

    private void Schedule(int delay)
    {
        if (_disposed || !_started) return;
        _revision++;
        _timer.Change(_starting.Count == 0 ? delay : 5500, Timeout.Infinite);
    }

    private BluetoothRow[] Snapshot()
    {
        var rows = new Dictionary<string, BluetoothRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, endpoint) in _known.Values)
        {
            var values = endpoint.Properties;
            if (!values.TryGetValue(Connected, out var connected) || connected is not true
                || (values.TryGetValue(Paired, out var paired) && paired is false)) continue;
            values.TryGetValue(Container, out var id);
            values.TryGetValue(Battery, out var battery);
            var container = id is Guid c ? c : Guid.TryParse(id?.ToString(), out var parsed) ? parsed : Guid.Empty;
            var key = container == Guid.Empty ? endpoint.Id : container.ToString("N");
            if (string.IsNullOrWhiteSpace(key)) continue;
            var name = endpoint.Name?.Trim().Replace('\n', ' ').Replace('\r', ' ');
            if (string.IsNullOrEmpty(name)) name = "Bluetooth";
            if (name.Length > 120) name = name[..120];
            var row = new BluetoothRow(key, name, BluetoothBattery.ReadLevel(battery), container);
            if (!rows.TryGetValue(key, out var prior) || prior.Battery is null) rows[key] = row;
        }
        return rows.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void Read()
    {
        long version;
        lock (_gate)
        {
            if (_disposed) return;
            if (_reading) { _again = true; return; }
            _reading = true;
            version = _revision;
        }
        BluetoothRow[] rows = [];
        bool error = false;
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                rows = Snapshot();
                error = _watchers.Count == 0 || _starting.Count != 0;
            }
            var ids = rows.Where(r => r.Container != Guid.Empty).Select(r => r.Container).ToHashSet();
            var levels = BluetoothBattery.ReadFor(ids);
            for (int i = 0; i < rows.Length; i++)
                if (levels.TryGetValue(rows[i].Container, out int level)) rows[i] = rows[i] with { Battery = level };
        }
        catch (Exception) { error = true; }
        finally
        {
            lock (_gate)
            {
                _reading = false;
                if (!_disposed && _again) { _again = false; Schedule(250); }
                else if (!_disposed && version == _revision)
                {
                    if (rows.Length > 0) _timer.Change(120000, Timeout.Infinite);
                    _publish(this, rows, error);
                }
            }
        }
    }

    private void Stop(DeviceWatcher watcher)
    {
        try
        {
            watcher.Added -= Added;
            watcher.Updated -= Updated;
            watcher.Removed -= Removed;
            watcher.EnumerationCompleted -= Ready;
            watcher.Stopped -= Stopped;
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                watcher.Stop();
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        DeviceWatcher[] pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            pending = [.. _watchers];
            _watchers.Clear();
            _starting.Clear();
            _known.Clear();
        }
        foreach (var watcher in pending) Stop(watcher);
    }
}
