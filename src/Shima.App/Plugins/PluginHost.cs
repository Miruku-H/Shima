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
    public bool StorageError { get; private set; }
    public bool HasAnyStorageError =>
        StorageError
        || JapaneseStudy.StorageError
        || RamCleaner.StorageError
        || Sedentary.StorageError
        || Notes.StorageError
        || Community.StorageFailure;
    public bool IsCodexVisible => _codexVisible;
    internal bool IsCodexRunning => Monitor.IsCodexRunning;
    internal int HiddenCodexAccountCount => Monitor.HiddenCodexAccountCount;
    internal CodexMultiAccountSnapshot CodexParitySnapshot => Monitor.GetCodexParitySnapshot();
    internal bool IsSuspendedForTest => _suspended;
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

    public PluginHost(
        Dispatcher dispatcher,
        string? root = null,
        IMemoryCleanerBackend? memoryBackend = null,
        string? codexSessionsDir = null,
        string? codexAuthDir = null,
        TimeSpan? codexAuthDebounceInterval = null)
    {
        _dispatcher = dispatcher;
        root ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shima");
        Monitor = new(
            dispatcher,
            Store,
            root,
            () => Updated?.Invoke(),
            codexSessionsDir: codexSessionsDir,
            codexAuthDir: codexAuthDir,
            authDebounceInterval: codexAuthDebounceInterval);
        Monitor.CodexTelemetryChanged += () => CodexTelemetryChanged?.Invoke();
        Monitor.CodexMilestoneTriggered += ev => CodexMilestoneTriggered?.Invoke(ev);
        Community = new(root, dispatcher, Store);
        Community.Changed += () => Updated?.Invoke();
        JapaneseStudy = new(dispatcher, Store, root, () => Updated?.Invoke(), () => LyricFormatChanged?.Invoke());
        RamCleaner = new(dispatcher, Store, root, memoryBackend);
        RamCleaner.Changed += () => Updated?.Invoke();
        Sedentary = new(dispatcher, Store, root);
        Sedentary.Changed += () => Updated?.Invoke();
        Notes = new(dispatcher, Store, root);
        Notes.Changed += () => Updated?.Invoke();
        Store.RetryRequested += id =>
        {
            if (id == CodexPackage.Id) Monitor.Retry();
            else if (id == RamCleanerPlugin.Id) RamCleaner.TryStartClean();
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
    });

    /// <summary>
    /// 启动错峰版本：逐项让出 UI 帧边界并推迟 Codex 伴生子进程冷启，避免所有插件磁盘/DPAPI/子进程在单帧集中爆发。
    /// 若宿主岛体正处于形变过渡期，可通过 <paramref name="yieldWhileMorphing"/> 短暂礼让。
    /// </summary>
    internal async Task StartStaggeredAsync(
        CancellationToken ct,
        int stepDelayMs = 45,
        int codexCompanionDelayMs = 450,
        Func<CancellationToken, Task>? yieldWhileMorphing = null)
    {
        Action[] steps =
        [
            () => RamCleaner.Start(),
            () => Sedentary.Start(),
            () => JapaneseStudy.Start(),
            () => Notes.Start(),
            () => { _ = Community.Start(); },
            () => Monitor.Start(confirmed: false, deferLaunchMs: codexCompanionDelayMs),
        ];

        for (var i = 0; i < steps.Length; i++)
        {
            if (_disposed || ct.IsCancellationRequested || _dispatcher.HasShutdownStarted)
                return;

            if (yieldWhileMorphing is not null)
            {
                await yieldWhileMorphing(ct);
                if (_disposed || ct.IsCancellationRequested || _dispatcher.HasShutdownStarted)
                    return;
            }

            Run(steps[i]);

            if (i + 1 >= steps.Length) break;
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (stepDelayMs > 0 && !_disposed && !ct.IsCancellationRequested)
            {
                try { await Task.Delay(stepDelayMs, ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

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
    }

    private void Run(Action change)
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        StorageError = false;
        try { change(); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            StorageError = true;
            Diag.Log($"[plugins] Storage: {ex.GetType().Name}");
        }
        Updated?.Invoke();
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException;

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
        Updated = null;
        LyricFormatChanged = null;
        CodexTelemetryChanged = null;
        CodexMilestoneTriggered = null;
    }
}
