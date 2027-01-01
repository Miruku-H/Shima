using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;

namespace Shima;

public partial class IslandWindow
{
    private BluetoothMonitor? _bluetoothMonitor;
    private BluetoothTransitions _bluetoothTransitions = new();
    public bool BluetoothEnabled { get; private set; }

    public void SetBluetoothEnabled(bool enabled)
    {
        if (_isClosed || BluetoothEnabled == enabled) return;
        BluetoothEnabled = enabled;
        if (enabled) Closed += CloseBluetoothService;
        else Closed -= CloseBluetoothService;
        SyncBluetoothSuspension(_renderingSuspended);
    }

    private void CloseBluetoothService(object? sender, EventArgs e) => SyncBluetoothSuspension(true);

    private void SyncBluetoothSuspension(bool suspended)
    {
        if (BluetoothEnabled && !suspended && !_isClosed)
        {
            if (_bluetoothMonitor is not null) return;
            _bluetoothMonitor = new BluetoothMonitor(PublishBluetoothSnapshot);
            _bluetoothMonitor.Start();
            return;
        }

        if (_bluetoothMonitor is null)
        {
            ClearQueuedBluetoothBanners();
            return;
        }

        _bluetoothMonitor.Dispose();
        _bluetoothMonitor = null;
        _bluetoothTransitions = new();
        ClearQueuedBluetoothBanners();
    }

    private void ClearQueuedBluetoothBanners(string? owner = null, bool replacing = false)
    {
        bool Matches(SideBannerItem item) => item.Kind == SideBannerKind.Bluetooth
            && (owner is null || item.OwnerProviderId == owner);

        for (int i = _milestoneBannerQueue.Count; i > 0; i--)
        {
            var item = _milestoneBannerQueue.Dequeue();
            if (!Matches(item)) _milestoneBannerQueue.Enqueue(item);
        }

        if (!replacing && !_isClosed && _activeMilestoneBanner is { } active && Matches(active))
        {
            StopMilestoneBannerTimer();
            AdvanceMilestoneBannerQueue();
        }
    }

    private void PublishBluetoothSnapshot(BluetoothMonitor monitor, BluetoothRow[] rows, bool error)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_isClosed || !ReferenceEquals(_bluetoothMonitor, monitor) || error) return;
            EnqueueBluetoothNotices(rows);
        }, DispatcherPriority.Background);
    }

    private void EnqueueBluetoothNotices(IReadOnlyList<BluetoothRow> rows)
    {
        var notices = _bluetoothTransitions.Update(rows);
        if (_renderingSuspended || _manuallyHidden) return;

        foreach (var notice in notices)
        {
            string name = notice.Row.Name;
            bool low = notice.Kind == BluetoothNoticeKind.Low;
            // The monitor keys by container or endpoint ID. Keep raw IDs out of banners
            // and distinguish identical display names, including the "Bluetooth" fallback.
            var key = Encoding.UTF8.GetBytes(notice.Row.Key.ToUpperInvariant());
            var owner = "bluetooth:" + Convert.ToHexString(SHA256.HashData(key), 0, 8);
            // The dedicated AirPods provider already owns its connect / disconnect presentation.
            if (!low && _airPodsService is not null
                && (name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, ResolveCurrentAirPodsStatus()?.DeviceName, StringComparison.OrdinalIgnoreCase)))
            {
                ClearQueuedBluetoothBanners(owner);
                continue;
            }

            string status = notice.Kind switch
            {
                BluetoothNoticeKind.Connected => Loc.Pick("Connected", "已连接"),
                BluetoothNoticeKind.Disconnected => Loc.Pick("Disconnected", "已断开"),
                _ => Loc.Pick($"Low · {notice.Row.Battery}%", $"低电量 · {notice.Row.Battery}%")
            };

            // A rapid disconnect/reconnect must not leave a stale disconnect queued.
            // Replace this device only, preserving other devices and unrelated alerts.
            ClearQueuedBluetoothBanners(owner, replacing: true);
            TryEnqueueMilestoneBanner(new SideBannerItem(
                SideBannerKind.Bluetooth,
                owner,
                $"{status} · {name}",
                "\uE702",
                false,
                low ? Color.FromRgb(255, 165, 70) : Color.FromRgb(100, 177, 255),
                low ? Color.FromRgb(173, 73, 0) : Color.FromRgb(0, 96, 190),
                DwellMs: 3100,
                ReplaceActiveSameKind: _activeMilestoneBanner?.OwnerProviderId == owner));
        }
    }

    internal void PublishBluetoothRowsForTest(IReadOnlyList<BluetoothRow> rows)
    {
        if (!BluetoothEnabled || _isClosed) return;
        EnqueueBluetoothNotices(rows);
    }
}
