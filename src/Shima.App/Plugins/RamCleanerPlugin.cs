using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Plugins;

/// <summary>
/// 内置按需插件「内存清理」（默认关闭，经 PluginGrantStore 隔离授权，0 UAC，0% 静止 CPU）：
/// - 默认仅内嵌于**展开态时钟胶囊**内（不占独立插件卡片位，也不强制显示工具栏「插件」图标）；
/// - 可在设置抽屉中按需开启「同时作为独立插件模块显示」以供插件卡 / 右侧微胶囊使用；
/// - 仅在展开时钟或独立卡片/右侧微胶囊可见时按需采样，收起或息屏零后台定时器。
/// </summary>
internal sealed class RamCleanerPlugin : IDisposable
{
    public const string Id = "ram-cleaner";
    public const string Origin = "builtin:shima/ram-cleaner";
    public const string Version = "1.0.0";
    private const string ActivityId = "ram-main";
    private const long CleanCooldownMs = 3_000;
    private static readonly TimeSpan FeedbackDuration = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ActivePollInterval = TimeSpan.FromSeconds(10);
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Origin}:{Version}")));

    public static string Name => Loc.Pick("Memory cleaner", "内存清理");
    public static string Attribution => Loc.Pick("Shima · Built-in (No UAC)", "Shima · 内置（零提权）");

    private readonly Dispatcher _dispatcher;
    private readonly PluginStateStore _store;
    private readonly PluginGrantStore _grants;
    private readonly string _root;
    private readonly string _preferencesPath;
    private readonly IMemoryCleanerBackend _backend;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _feedbackTimer;

    private long _seq;
    private long _lastCleanStartMs = -CleanCooldownMs;
    private bool _enabled;
    private bool _showStandaloneCard;
    private bool _clockExpanded;
    private bool _right;
    private bool _cardOpen;
    private bool _suspended;
    private bool _cleaning;
    private bool _disposed;
    private MemorySnapshot? _current;
    private MemoryCleanResult? _lastClean;
    private DateTimeOffset? _feedbackUntilUtc;

    public bool Enabled => _enabled;
    public bool ShowStandaloneCard => _showStandaloneCard;
    public bool StorageError { get; private set; }
    public bool IsCleaning => _cleaning;
    public bool IsShowingFeedback => _feedbackUntilUtc is { } until && _utcNow() < until && _lastClean is not null;
    public MemorySnapshot? CurrentMemory => _current;
    public MemoryCleanResult? LastClean => _lastClean;
    internal bool IsPollTimerRunningForTest => _pollTimer.IsEnabled;
    internal bool IsSuspendedForTest => _suspended;
    internal bool IsRightForTest => _right;
    public event Action? Changed;

    private sealed record Display(bool Right = false, bool ShowStandaloneCard = false);

    public RamCleanerPlugin(
        Dispatcher dispatcher,
        PluginStateStore store,
        string root,
        IMemoryCleanerBackend? backend = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _dispatcher = dispatcher;
        _store = store;
        _root = Path.GetFullPath(root);
        _grants = new PluginGrantStore(_root);
        _preferencesPath = Path.Combine(_root, "plugin-data", Id, "display.json");
        _backend = backend ?? new WindowsMemoryCleanerBackend();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = ActivePollInterval };
        _pollTimer.Tick += (_, _) => RefreshSnapshot();

        _feedbackTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = FeedbackDuration };
        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            _feedbackUntilUtc = null;
            if (_enabled) Publish();
            Changed?.Invoke();
        };
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException;

    public void Start()
    {
        if (_disposed) return;
        StorageError = false;
        bool granted;
        try
        {
            granted = _grants.IsGranted(Id, Origin, Digest);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            StorageError = true;
            Diag.Log($"[ram-cleaner] Start: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        if (!granted) return;
        var pref = ReadDisplay();
        _showStandaloneCard = pref.ShowStandaloneCard;
        _right = pref.ShowStandaloneCard && pref.Right;
        _enabled = true;
        RefreshSnapshot();
        if (_showStandaloneCard && _right && _store.RightId is null) _store.SetRight(Id);
        _right = _showStandaloneCard && _store.RightId == Id;
        SyncPolling();
    }

    public void SetEnabled(bool enabled)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || enabled == _enabled) return;
        StorageError = false;

        if (enabled)
        {
            var pref = ReadDisplay();
            try
            {
                _grants.SetGranted(Id, Origin, Digest, true);
            }
            catch (Exception ex) when (IsStorageFailure(ex))
            {
                _enabled = false;
                StorageError = true;
                Diag.Log($"[ram-cleaner] SetEnabled(true): {ex.GetType().Name}: {ex.Message}");
                Changed?.Invoke();
                return;
            }
            _showStandaloneCard = pref.ShowStandaloneCard;
            _right = pref.ShowStandaloneCard && pref.Right;
            _enabled = true;
            RefreshSnapshot();
            if (_showStandaloneCard && _right && _store.RightId is null) _store.SetRight(Id);
            _right = _showStandaloneCard && _store.RightId == Id;
            SaveDisplay(_right, _showStandaloneCard);
            SyncPolling();
        }
        else
        {
            try
            {
                _grants.SetGranted(Id, Origin, Digest, false);
            }
            catch (Exception ex) when (IsStorageFailure(ex))
            {
                _enabled = true;
                StorageError = true;
                Diag.Log($"[ram-cleaner] SetEnabled(false): {ex.GetType().Name}: {ex.Message}");
                Changed?.Invoke();
                return;
            }
            _enabled = false;
            _right = false;
            _cardOpen = false;
            _cleaning = false;
            _feedbackUntilUtc = null;
            _pollTimer.Stop();
            _feedbackTimer.Stop();
            _store.Remove(Id);
            Changed?.Invoke();
        }
    }

    public void SetShowStandaloneCard(bool show)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _showStandaloneCard == show) return;
        _showStandaloneCard = show;
        if (!show)
        {
            _right = false;
            _cardOpen = false;
            _store.Remove(Id);
        }
        if (_enabled)
        {
            SaveDisplay(_right, _showStandaloneCard);
            if (show) Publish();
        }
        SyncPolling();
        Changed?.Invoke();
    }

    public void SetClockExpanded(bool expanded)
    {
        if (_disposed || _clockExpanded == expanded) return;
        _clockExpanded = expanded;
        if (expanded && _enabled && !_suspended) RefreshSnapshot(notifyChanged: false);
        SyncPolling();
    }

    public void SetRight(bool selected)
    {
        if (_disposed) return;
        _right = _showStandaloneCard && selected;
        if (_enabled) SaveDisplay(_right, _showStandaloneCard);
        SyncPolling();
    }

    public void SetCardOpen(bool open)
    {
        if (_disposed || _cardOpen == open) return;
        _cardOpen = open;
        if (open && _enabled && !_suspended) RefreshSnapshot();
        SyncPolling();
    }

    public void Suspend(bool suspended)
    {
        if (_disposed || _suspended == suspended) return;
        _suspended = suspended;
        if (suspended)
        {
            _pollTimer.Stop();
            return;
        }
        if (_enabled) RefreshSnapshot();
        SyncPolling();
    }

    public void LanguageChanged()
    {
        if (_enabled) Publish();
        Changed?.Invoke();
    }

    public void RefreshSnapshot(bool notifyChanged = true)
    {
        if (_disposed || !_enabled) return;
        _current = _backend.ReadMemory();
        Publish();
        if (notifyChanged) Changed?.Invoke();
    }

    public bool TryStartClean()
    {
        _dispatcher.VerifyAccess();
        if (_disposed || !_enabled || _cleaning) return false;
        var nowMs = Environment.TickCount64;
        if (nowMs - _lastCleanStartMs < CleanCooldownMs && _lastClean is not null) return false;

        _lastCleanStartMs = nowMs;
        _cleaning = true;
        _feedbackTimer.Stop();
        _feedbackUntilUtc = null;
        Publish();
        Changed?.Invoke();

        _ = Task.Run(() =>
        {
            MemoryCleanResult result;
            try { result = _backend.CleanWorkingSets(); }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("RamCleanerPlugin", ex);
                var snap = _backend.ReadMemory();
                result = new MemoryCleanResult(snap, snap, 0, 0, 0, _utcNow());
            }

            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || !_enabled) return;
                _cleaning = false;
                _current = result.After;
                _lastClean = result;
                _feedbackUntilUtc = _utcNow() + FeedbackDuration;
                _feedbackTimer.Stop();
                _feedbackTimer.Interval = FeedbackDuration;
                _feedbackTimer.Start();
                Publish();
                Changed?.Invoke();
            }, DispatcherPriority.Normal);
        });

        return true;
    }

    internal string BuildExpandedButtonText()
    {
        if (_cleaning) return Loc.Pick("Cleaning…", "正在清理…");
        if (IsShowingFeedback && _lastClean is { } clean)
        {
            var freed = WindowsMemoryCleanerBackend.FormatFreed(clean.FreedBytes);
            return freed is not null
                ? Loc.Pick($"Freed {freed}", $"已释放 {freed}")
                : Loc.Pick($"Trimmed · {clean.After.EffectiveLoadPercent}%", $"已整理 · {clean.After.EffectiveLoadPercent}%");
        }
        return _current is { TotalBytes: > 0 } snap
            ? Loc.Pick($"RAM {snap.EffectiveLoadPercent}% · Clean", $"内存 {snap.EffectiveLoadPercent}% · 清理")
            : Loc.Pick("Clean RAM", "一键清理内存");
    }

    internal string? BuildTooltipText()
    {
        if (_current is not { TotalBytes: > 0 } snap) return null;
        var used = WindowsMemoryCleanerBackend.FormatGigabytes(snap.UsedBytes);
        var total = WindowsMemoryCleanerBackend.FormatGigabytes(snap.TotalBytes);
        return Loc.Pick(
            $"Physical RAM {used} / {total} ({snap.EffectiveLoadPercent}%) · Click to trim background working sets (no UAC)",
            $"物理内存 {used} / {total}（{snap.EffectiveLoadPercent}%）· 点击整理后台进程工作集（无需管理员权限）");
    }

    private void SyncPolling()
    {
        if (_disposed || !_enabled || _suspended)
        {
            _pollTimer.Stop();
            return;
        }
        var active = _clockExpanded || (_showStandaloneCard && (_cardOpen || _right));
        if (active)
        {
            if (!_pollTimer.IsEnabled) _pollTimer.Start();
        }
        else
        {
            _pollTimer.Stop();
        }
    }

    private void Publish()
    {
        if (!_enabled) return;
        var snap = _current ?? _backend.ReadMemory();
        _current = snap;
        if (!_showStandaloneCard)
        {
            _store.Remove(Id);
            return;
        }
        var now = _utcNow();

        var pct = snap.EffectiveLoadPercent;
        var tone = pct >= 85 ? "danger" : pct >= 70 ? "warning" : "ok";
        var badgeText = _cleaning
            ? Loc.Pick("Cleaning", "清理中")
            : pct >= 85
                ? Loc.Pick("High", "吃紧")
                : pct >= 70
                    ? Loc.Pick("Moderate", "偏高")
                    : Loc.Pick("Healthy", "充裕");

        var usedText = WindowsMemoryCleanerBackend.FormatGigabytes(snap.UsedBytes);
        var totalText = WindowsMemoryCleanerBackend.FormatGigabytes(snap.TotalBytes);
        var valueText = $"{usedText} / {totalText} ({pct}%)";

        string note;
        if (_cleaning)
        {
            note = Loc.Pick("Trimming background process working sets…", "正在整理后台进程工作集…");
        }
        else if (_lastClean is { } last)
        {
            var freed = WindowsMemoryCleanerBackend.FormatFreed(last.FreedBytes);
            var at = last.CompletedAt.ToLocalTime().ToString("HH:mm:ss");
            note = freed is not null
                ? Loc.Pick($"Last clean ({at}): freed {freed} across {last.TrimmedProcesses} apps.",
                    $"上次清理（{at}）：释放 {freed}（已整理 {last.TrimmedProcesses} 个进程）。")
                : Loc.Pick($"Last clean ({at}): trimmed {last.TrimmedProcesses} apps.",
                    $"上次清理（{at}）：已整理 {last.TrimmedProcesses} 个后台进程。");
        }
        else
        {
            note = Loc.Pick("Trims background app working sets without UAC. Skips Shima and core system processes.",
                "无需管理员权限即可整理后台应用工作集，自动跳过 Shima 与系统核心进程。");
        }

        var summary = Loc.Pick($"RAM {pct}% ({usedText} / {totalText})", $"内存 {pct}%（{usedText} / {totalText}）");
        var blocks = System.Collections.Immutable.ImmutableArray.Create<PluginBlock>(
            new PluginHeader(Name, valueText, "gauge", new PluginBadge(badgeText, tone)),
            new PluginProgress(Loc.Pick("Physical memory", "物理内存占用"), snap.UsedRatio, valueText, tone),
            new PluginText(note, true),
            new PluginActions([new PluginAction("clean", _cleaning ? Loc.Pick("Cleaning…", "清理中…") : Loc.Pick("Clean memory", "一键清理内存"))]));

        var rightSplit = new PluginRightSplit($"{pct}%", tone, snap.UsedRatio);
        var snapshot = new PluginSnapshot(ActivityId, ++_seq, now, 900, summary, rightSplit, blocks);
        _store.Upsert(new PluginView(Id, Name, Attribution, snapshot, PluginFreshness.Fresh, LastObservedAt: now, AllowRetry: false));
    }

    private Display ReadDisplay()
    {
        try
        {
            PluginLocalPath.Check(_preferencesPath);
            if (File.Exists(_preferencesPath) && new FileInfo(_preferencesPath).Length <= 512)
            {
                if (JsonSerializer.Deserialize<Display>(File.ReadAllBytes(_preferencesPath)) is { } value)
                    return value;
            }
        }
        catch (Exception ex) when (ex is JsonException || IsStorageFailure(ex)) { }
        return new Display(Right: false, ShowStandaloneCard: false);
    }

    private void SaveDisplay(bool right, bool showStandaloneCard)
    {
        try
        {
            PluginLocalPath.Check(_preferencesPath);
            AtomicFile.WriteText(_preferencesPath, JsonSerializer.Serialize(new Display(right, showStandaloneCard)));
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Diag.Log($"[ram-cleaner] SaveDisplay: {ex.GetType().Name}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _pollTimer.Stop();
        _feedbackTimer.Stop();
        Changed = null;
    }
}
