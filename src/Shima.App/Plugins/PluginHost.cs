using System.IO;
using System.Windows.Threading;
using Shima.Contracts;
using Shima.Core;

namespace Shima.Plugins;

// Each pinned source has its own lifetime. Nothing in AppConfig can start a source.
internal sealed class PluginHost : IDisposable
{
    private const VisualPauseReason HostSuspendMask =
        VisualPauseReason.Desktop | VisualPauseReason.ManualHide | VisualPauseReason.Fullscreen;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _expiry;
    private readonly QuotaSample _sample;
    private PluginFileSnapshotSource? _source;
    private FileSystemWatcher? _grantWatcher, _packageWatcher;
    private PluginFreshnessTracker _tracker = new();
    private PluginSnapshot? _latest;
    private int _generation;
    private SystemPowerStateService? _power;
    private bool _disposed;
    private bool _suspended;
    private bool _codexVisible;
    public PluginStateStore Store { get; } = new();
    internal CodexMonitor Monitor { get; }
    internal CommunityManager Community { get; }
    internal JapaneseStudyPlugin JapaneseStudy { get; }
    internal RamCleanerPlugin RamCleaner { get; }
    internal SedentaryReminderPlugin Sedentary { get; }
    internal QuickNotesPlugin Notes { get; }
    public SampleMode Mode { get; private set; } = SampleMode.Dual;
    public bool Enabled => _source is not null;
    public bool StorageError { get; private set; }
    public bool IsCodexVisible => _codexVisible;
    internal bool IsCodexRunning => Monitor.IsCodexRunning;
    internal int HiddenCodexAccountCount => Monitor.HiddenCodexAccountCount;
    internal CodexMultiAccountSnapshot CodexParitySnapshot => Monitor.GetCodexParitySnapshot();
    internal bool IsSuspendedForTest => _suspended;
    internal bool IsExpiryTimerRunningForTest => _expiry.IsEnabled;
    public event Action? Updated;
    public event Action<bool>? CodexVisibilityChanged;
    public event Action? LyricFormatChanged;
    internal event Action? CodexTelemetryChanged;
    internal event Action<AgyMilestoneEvent>? CodexMilestoneTriggered;

    internal CodexMultiAccountSnapshot GetCodexParitySnapshot() => Monitor.GetCodexParitySnapshot();
    internal IReadOnlyList<CodexSettingsAccountItem> GetCodexSettingsAccounts() => Monitor.GetCodexSettingsAccounts();
    internal void SetCodexAccountAlias(string key, string? alias) => Monitor.SetCodexAccountAlias(key, alias);
    internal void HideCodexAccount(string key) => Monitor.HideCodexAccount(key);
    internal void UnhideCodexAccount(string key) => Monitor.UnhideCodexAccount(key);
    internal void RestoreAllHiddenCodexAccounts() => Monitor.RestoreAllHiddenCodexAccounts();

    public void NotifyCodexVisibility(bool visible)
    {
        if (_disposed || _codexVisible == visible) return;
        _codexVisible = visible;
        Monitor.SetActiveVisibility(visible);
        CodexVisibilityChanged?.Invoke(visible);
    }

    public PluginHost(Dispatcher dispatcher, string? root = null, IMemoryCleanerBackend? memoryBackend = null)
    {
        _dispatcher = dispatcher;
        _sample = new QuotaSample(root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shima"));
        _expiry = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _expiry.Tick += (_, _) => Publish();
        Monitor = new(dispatcher, Store, _sample.Root, () => Updated?.Invoke());
        Monitor.CodexTelemetryChanged += () => CodexTelemetryChanged?.Invoke();
        Monitor.CodexMilestoneTriggered += ev => CodexMilestoneTriggered?.Invoke(ev);
        Community = new(_sample.Root, dispatcher, Store);
        Community.Changed += () => Updated?.Invoke();
        JapaneseStudy = new(dispatcher, Store, _sample.Root, () => Updated?.Invoke(), () => LyricFormatChanged?.Invoke());
        RamCleaner = new(dispatcher, Store, _sample.Root, memoryBackend);
        RamCleaner.Changed += () => Updated?.Invoke();
        Sedentary = new(dispatcher, Store, _sample.Root);
        Sedentary.Changed += () => Updated?.Invoke();
        Notes = new(dispatcher, Store, _sample.Root);
        Notes.Changed += () => Updated?.Invoke();
        Store.RetryRequested += id =>
        {
            if (id == CodexPackage.Id) Monitor.Retry();
            else if (id == RamCleanerPlugin.Id) RamCleaner.TryStartClean();
            else if (id == QuotaSample.Id) _source?.Refresh();
            else Community.Retry(id);
        };
        Store.ActionInvoked += (id, actionId) =>
        {
            if (id == JapaneseStudyPlugin.Id) JapaneseStudy.InvokeAction(actionId);
            else if (id == RamCleanerPlugin.Id) RamCleaner.TryStartClean();
            else if (id == SedentaryReminderPlugin.Id) Sedentary.HandleAction(actionId);
        };
        Loc.Changed += LanguageChanged;
    }

    private void LanguageChanged(UiLanguage _)
    {
        Publish();
        Monitor.LanguageChanged();
        JapaneseStudy.LanguageChanged();
        RamCleaner.LanguageChanged();
        Sedentary.LanguageChanged();
        Notes.LanguageChanged();
    }

    public void Start() => Run(() =>
    {
        Monitor.Start();
        RamCleaner.Start();
        Sedentary.Start();
        Notes.Start();
        _ = Community.Start();
        JapaneseStudy.Start();
        if (_sample.Authorized()) Attach();
    });

    public void SetEnabled(bool enabled) => Run(() =>
    {
        if (enabled == Enabled) return;
        if (enabled)
        {
            _sample.Enable();
            Attach();
        }
        else
        {
            Stop();
            _sample.Revoke();
        }
    });

    public void ChooseRight(string? id) => Run(() =>
    {
        if (id is not null && Store.Find(id) is null) return;
        Store.SetRight(id);
        Community.SetRight(id);
        Monitor.SetRight(id == CodexPackage.Id);
        JapaneseStudy.SetRight(id == JapaneseStudyPlugin.Id);
        RamCleaner.SetRight(id == RamCleanerPlugin.Id);
        Sedentary.SetRight(id == SedentaryReminderPlugin.Id);
        Notes.SetRight(id == QuickNotesPlugin.Id);
        if (CheckAuthorization()) _sample.SaveDisplay(Mode, id == QuotaSample.Id);
    });

    internal void SetCodexVisibility(bool isForeground)
    {
        if (_disposed) return;
        var changed = _codexVisible != isForeground;
        _codexVisible = isForeground;
        Monitor.SetActiveVisibility(isForeground);
        if (changed) CodexVisibilityChanged?.Invoke(isForeground);
    }

    /// <summary>供主岛收起态歌词渲染层调用的紧凑歌词钩子（未启用或非日语歌曲零分配原样返回）。</summary>
    public (string? Line, string? Sub) FormatCompactLyric(IslandActivity activity, string? line, string? sub) =>
        JapaneseStudy.FormatCompactLyric(activity, line, sub);

    /// <summary>事件驱动接收当前媒体活动，实时同步日语伴学卡。</summary>
    public void OnMediaActivity(IslandActivity? activity) =>
        JapaneseStudy.UpdateMediaActivity(activity);

    public void ShowSample(SampleMode mode) => Run(() =>
    {
        if (!CheckAuthorization() || !Enum.IsDefined(mode)) return;
        // Selecting a fixture explicitly switches the source baseline (including a backdated sample).
        _sample.WriteSample(mode, Store.RightId == QuotaSample.Id);
        Attach();
    });

    private void Attach()
    {
        DisconnectSource();
        if (!Directory.Exists(Path.GetDirectoryName(_sample.SnapshotPath)))
            throw new DirectoryNotFoundException("Plugin data folder is unavailable.");
        var session = _generation;
        var (mode, right) = _sample.ReadDisplay();
        Mode = mode;
        _source = new PluginFileSnapshotSource(_sample.SnapshotPath, _sample.Manifest, snapshot =>
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (session != _generation || snapshot.ActivityId != QuotaSample.Activity ||
                    !CheckAuthorization() || !_tracker.TryAccept(snapshot)) return;
                _latest = snapshot;
                Publish();
            }, DispatcherPriority.Background);
        });
        _grantWatcher = Watch(_sample.Root, "plugin-grants.json");
        _packageWatcher = Watch(_sample.Package, "shima-plugin.json");
        if (!CheckAuthorization()) return;
        _source.Start();
        Publish();
        if (right && Store.RightId == null) Store.SetRight(QuotaSample.Id);
    }

    private FileSystemWatcher Watch(string directory, string name)
    {
        var watcher = new FileSystemWatcher(directory, name);
        void Check() => _dispatcher.BeginInvoke(() => { CheckAuthorization(); });
        watcher.Created += (_, _) => Check();
        watcher.Changed += (_, _) => Check();
        watcher.Deleted += (_, _) => Check();
        watcher.Renamed += (_, _) => Check();
        watcher.Error += (_, _) => Check();
        try
        {
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    private bool CheckAuthorization()
    {
        if (!Enabled) return false;
        try
        {
            if (_sample.Authorized()) return true;
        }
        catch (Exception ex) when (IsStorageFailure(ex)) { StorageError = true; }
        Stop();
        Updated?.Invoke();
        return false;
    }

    internal void BindPower(SystemPowerStateService power)
    {
        if (_power != null) _power.Changed -= PowerChanged;
        _power = power;
        _power.Changed += PowerChanged;
        Sedentary.UpdatePowerReasons(power.Reasons);
        SetDesktopSuspended((power.Reasons & HostSuspendMask) != 0);
    }

    private void PowerChanged(VisualPauseReason previous, VisualPauseReason current)
    {
        Sedentary.UpdatePowerReasons(current);
        bool paused = (current & HostSuspendMask) != 0;
        if (((previous & HostSuspendMask) != 0) != paused) SetDesktopSuspended(paused);
    }

    public void SetDesktopSuspended(bool suspended)
    {
        Community.Suspend(suspended);
        Monitor.Suspend(suspended);
        RamCleaner.Suspend(suspended);
        if (_power is null)
            Sedentary.UpdatePowerReasons(suspended ? VisualPauseReason.Desktop : VisualPauseReason.None);
        _suspended = suspended;
        _expiry.Stop();
        if (suspended || !CheckAuthorization()) return;
        _tracker.Resume();
        Publish();
        _source?.Refresh();
    }

    private void Publish()
    {
        _expiry.Stop();
        if (!Enabled) return;
        var remaining = _tracker.TimeToNextTransition;
        var state = _tracker.Freshness;
        var visible = state != PluginFreshness.Expired && _latest is not null
            ? _sample.Localize(_latest, Mode) : null;
        Store.Upsert(new PluginView(QuotaSample.Id, QuotaSample.Name, QuotaSample.Attribution,
            visible, state, _sample.Package, _latest?.ObservedAt));
        if (!_suspended && remaining.HasValue)
        {
            _expiry.Interval = remaining.Value + TimeSpan.FromMilliseconds(1);
            _expiry.Start();
        }
        Updated?.Invoke();
    }

    private void Run(Action change)
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        StorageError = false;
        try { change(); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Stop();
            StorageError = true;
            Diag.Log($"[plugins] Storage: {ex.GetType().Name}");
        }
        Updated?.Invoke();
    }

    private static bool IsStorageFailure(Exception ex) =>
        // FileSystemWatcher throws ArgumentException if its folder disappears during construction.
        ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException;

    private void DisconnectSource()
    {
        ++_generation;
        _expiry.Stop();
        _source?.Dispose();
        _grantWatcher?.Dispose();
        _packageWatcher?.Dispose();
        _source = null;
        _grantWatcher = _packageWatcher = null;
        _latest = null;
        _tracker = new PluginFreshnessTracker();
    }

    private void Stop()
    {
        DisconnectSource();
        Store.Remove(QuotaSample.Id);
    }

    public void Dispose()
    {
        _disposed = true;
        _codexVisible = false;
        CodexVisibilityChanged = null;
        if (_power != null) _power.Changed -= PowerChanged;
        _power = null;
        Loc.Changed -= LanguageChanged;
        Community.Dispose();
        Monitor.Dispose();
        JapaneseStudy.Dispose();
        RamCleaner.Dispose();
        Sedentary.Dispose();
        Notes.Dispose();
        Stop();
        Updated = null;
        LyricFormatChanged = null;
        CodexTelemetryChanged = null;
        CodexMilestoneTriggered = null;
    }
}
