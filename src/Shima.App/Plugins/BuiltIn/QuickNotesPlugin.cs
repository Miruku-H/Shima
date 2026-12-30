using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Plugins;

internal enum QuickNoteKind { Todo, Note }

internal enum QuickNoteFilter { All, Todos, Notes }

internal sealed record QuickNoteItem(
    string Id,
    QuickNoteKind Kind,
    string Text,
    bool Done,
    bool Pinned,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// 内置可选「待办与速记」插件（默认关闭、零联网、本地 DPAPI 加密存储、静止 0% CPU）：
/// - 统一管理轻量待办（支持勾选完成/置顶/复制/删除）与速记便签（支持置顶/一键复制/删除）；
/// - 全部文本正文通过 Windows DPAPI（<see cref="SecureText"/>）加密后原子落盘至
///   <c>%LOCALAPPDATA%\Shima\plugin-data\quick-notes\notes.json</c>，绝不混入 <c>config.json</c> 或分享导出；
/// - 运行许可独立落 <c>plugin-grants.json</c>，重置设置不会误启用或清空用户便签。
/// </summary>
internal sealed class QuickNotesPlugin : IDisposable
{
    public const string Id = "quick-notes";
    public const string Origin = "builtin:shima/quick-notes";
    public const string Digest = "builtin-quick-notes-v1";
    public const string ActivityId = "quick-notes-main";
    public const int MaxItems = 50;
    public const int MaxItemChars = 300;
    private const long MaxStoreBytes = 128 * 1024;

    public static string Name => Loc.Pick("Todos & Quick Notes", "待办与速记");
    public static string Attribution => Loc.Pick("Built-in · Local encrypted", "内置 · 本地加密");

    internal delegate bool TryUnprotectDelegate(string cipherText, out string plainText);

    private readonly Dispatcher _dispatcher;
    private readonly PluginStateStore _store;
    private readonly PluginGrantStore _grants;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, string> _protect;
    private readonly TryUnprotectDelegate _tryUnprotect;
    private readonly string _root;
    private readonly string _dataDir;
    private readonly string _notesPath;
    private readonly string _prefsPath;
    private readonly List<QuickNoteItem> _items = [];
    private readonly List<StoredEntry> _unreadableEntries = [];

    private bool _hadUnreadableEntries;
    private bool _right;
    private long _seq;
    private bool _disposed;

    public bool Enabled { get; private set; }
    public bool StorageError { get; private set; }
    internal bool HadUnreadableEntries => _hadUnreadableEntries;
    internal int PreservedUnreadableCountForTest => _unreadableEntries.Count;
    public QuickNoteFilter Filter { get; private set; } = QuickNoteFilter.All;
    public IReadOnlyList<QuickNoteItem> Items => _items;
    public int OpenTodoCount => _items.Count(x => x.Kind == QuickNoteKind.Todo && !x.Done);
    public int CompletedTodoCount => _items.Count(x => x.Kind == QuickNoteKind.Todo && x.Done);
    public int TotalTodoCount => _items.Count(x => x.Kind == QuickNoteKind.Todo);
    public int NoteCount => _items.Count(x => x.Kind == QuickNoteKind.Note);

    public event Action? Changed;

    public QuickNotesPlugin(
        Dispatcher dispatcher,
        PluginStateStore store,
        string root,
        Func<DateTimeOffset>? now = null,
        Func<string, string>? protect = null,
        TryUnprotectDelegate? tryUnprotect = null)
    {
        _dispatcher = dispatcher;
        _store = store;
        _root = Path.GetFullPath(root);
        _grants = new PluginGrantStore(_root);
        _dataDir = Path.Combine(_root, "plugin-data", Id);
        _notesPath = Path.Combine(_dataDir, "notes.json");
        _prefsPath = Path.Combine(_dataDir, "prefs.json");
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _protect = protect ?? SecureText.Protect;
        _tryUnprotect = tryUnprotect ?? SecureText.TryUnprotect;
    }

    public void Start() => Run(() =>
    {
        LoadPreferences();
        LoadNotes();
        if (!_grants.IsGranted(Id, Origin, Digest)) return;
        Enabled = true;
        Publish();
        if (_right && _store.RightId is null) _store.SetRight(Id);
    });

    public void SetEnabled(bool enabled) => Run(() =>
    {
        if (enabled == Enabled) return;
        if (enabled)
        {
            LoadPreferences();
            LoadNotes();
            _grants.SetGranted(Id, Origin, Digest, true);
            Enabled = true;
            Publish();
            if (_right && _store.RightId is null) _store.SetRight(Id);
        }
        else
        {
            Enabled = false;
            _grants.SetGranted(Id, Origin, Digest, false);
            _store.Remove(Id);
        }
    });

    public void SetRight(bool selected) => Run(() =>
    {
        if (_right == selected) return;
        _right = selected;
        if (Enabled) SavePreferences();
    });

    public void SetFilter(QuickNoteFilter filter) => Run(() =>
    {
        if (!Enum.IsDefined(filter) || Filter == filter) return;
        Filter = filter;
        SavePreferences();
        if (Enabled) Publish();
    });

    public bool TryAdd(QuickNoteKind kind, string? rawText, out string? error)
    {
        _dispatcher.VerifyAccess();
        error = null;
        if (_disposed) return false;

        var clean = NormalizeText(rawText);
        if (clean.Length == 0)
        {
            error = Loc.Pick("Enter a short note first.", "请先输入一点内容。");
            return false;
        }

        if (_items.Count >= MaxItems)
        {
            error = Loc.Pick($"Limit reached ({MaxItems} items). Remove old ones first.", $"已达上限（{MaxItems} 条），请先清理旧记录。");
            return false;
        }

        var ok = false;
        Run(() =>
        {
            var item = new QuickNoteItem(
                Guid.NewGuid().ToString("N")[..12],
                kind,
                clean,
                Done: false,
                Pinned: false,
                CreatedAtUtc: _now());
            var next = new List<QuickNoteItem>(_items.Count + 1);
            next.AddRange(_items);
            next.Add(item);
            CommitItems(next);
            if (Enabled) Publish();
            ok = true;
        });
        if (!ok && StorageError)
            error = Loc.Pick("Could not save to local storage.", "保存到本机失败，请检查权限。");
        return ok;
    }

    public bool ToggleDone(string itemId)
    {
        var changed = false;
        Run(() =>
        {
            var idx = _items.FindIndex(x => x.Id == itemId);
            if (idx < 0 || _items[idx].Kind != QuickNoteKind.Todo) return;
            var next = new List<QuickNoteItem>(_items);
            next[idx] = next[idx] with { Done = !next[idx].Done };
            CommitItems(next);
            if (Enabled) Publish();
            changed = true;
        });
        return changed;
    }

    public bool TogglePinned(string itemId)
    {
        var changed = false;
        Run(() =>
        {
            var idx = _items.FindIndex(x => x.Id == itemId);
            if (idx < 0) return;
            var next = new List<QuickNoteItem>(_items);
            next[idx] = next[idx] with { Pinned = !next[idx].Pinned };
            CommitItems(next);
            if (Enabled) Publish();
            changed = true;
        });
        return changed;
    }

    public bool RemoveItem(string itemId)
    {
        var removed = false;
        Run(() =>
        {
            var next = new List<QuickNoteItem>(_items);
            if (next.RemoveAll(x => x.Id == itemId) == 0) return;
            CommitItems(next);
            if (Enabled) Publish();
            removed = true;
        });
        return removed;
    }

    public int ClearCompleted()
    {
        var count = 0;
        Run(() =>
        {
            var next = new List<QuickNoteItem>(_items);
            var removed = next.RemoveAll(x => x.Kind == QuickNoteKind.Todo && x.Done);
            if (removed == 0) return;
            CommitItems(next);
            if (Enabled) Publish();
            count = removed;
        });
        return count;
    }

    public int ClearAll()
    {
        var count = 0;
        Run(() =>
        {
            var existing = _items.Count;
            if (existing == 0) return;
            CommitItems([]);
            if (Enabled) Publish();
            count = existing;
        });
        return count;
    }

    public IReadOnlyList<QuickNoteItem> VisibleItems() => Filter switch
    {
        QuickNoteFilter.Todos => _items.Where(x => x.Kind == QuickNoteKind.Todo).ToArray(),
        QuickNoteFilter.Notes => _items.Where(x => x.Kind == QuickNoteKind.Note).ToArray(),
        _ => _items.ToArray(),
    };

    public string FormatSettingsSummary()
    {
        if (_items.Count == 0)
            return Loc.Pick("No todos or notes yet.", "还没有待办或便签。");
        var openTodos = OpenTodoCount;
        var doneTodos = CompletedTodoCount;
        var notes = NoteCount;
        return Loc.Pick(
            $"{openTodos} open · {doneTodos} done · {notes} notes",
            $"{openTodos} 条未完成 · {doneTodos} 条已完成 · {notes} 条便签");
    }

    public void LanguageChanged()
    {
        if (_disposed) return;
        if (Enabled) Publish();
        Changed?.Invoke();
    }

    private static void SortItems(List<QuickNoteItem> items)
    {
        items.Sort(static (a, b) =>
        {
            var aDone = a.Kind == QuickNoteKind.Todo && a.Done ? 1 : 0;
            var bDone = b.Kind == QuickNoteKind.Todo && b.Done ? 1 : 0;
            if (aDone != bDone) return aDone.CompareTo(bDone);
            if (a.Pinned != b.Pinned) return b.Pinned.CompareTo(a.Pinned);
            return b.CreatedAtUtc.CompareTo(a.CreatedAtUtc);
        });
    }

    private void CommitItems(List<QuickNoteItem> nextItems)
    {
        SortItems(nextItems);
        SaveNotes(nextItems);
        _items.Clear();
        _items.AddRange(nextItems);
    }

    private void Publish()
    {
        if (!Enabled) return;

        var now = _now();
        var openTodos = OpenTodoCount;
        var totalTodos = TotalTodoCount;
        var notes = NoteCount;

        PluginRightSplit? split = null;
        if (openTodos > 0)
        {
            double? ring = totalTodos > 0 ? (double)(totalTodos - openTodos) / totalTodos : null;
            split = new PluginRightSplit(
                Loc.Pick($"{openTodos} todo", $"{openTodos} 待办"),
                "neutral",
                ring);
        }
        else if (notes > 0)
        {
            split = new PluginRightSplit(Loc.Pick($"{notes} note", $"{notes} 便签"), "ok", null);
        }
        else if (totalTodos > 0)
        {
            split = new PluginRightSplit(Loc.Pick("All done", "已完成"), "ok", 1.0);
        }

        // 同时维护一份结构化摘要，兼容通用视图/通知与右胶囊；展开态优先走交互式 QuickNotesCardView
        var summary = _items.Count == 0
            ? Loc.Pick("No todos or notes", "暂无待办与速记")
            : Loc.Pick($"{openTodos} open todos · {notes} notes", $"{openTodos} 条待办 · {notes} 条便签");

        var blocks = ImmutableArray.CreateBuilder<PluginBlock>();
        blocks.Add(new PluginHeader(Name, FormatSettingsSummary(), "info",
            openTodos > 0 ? new PluginBadge(Loc.Pick($"{openTodos} open", $"{openTodos} 待办"), "neutral") : null));
        foreach (var item in _items.Take(4))
        {
            var prefix = item.Kind == QuickNoteKind.Todo ? (item.Done ? "✓ " : "○ ") : "• ";
            blocks.Add(new PluginText(prefix + item.Text, item.Done));
        }

        var snapshot = new PluginSnapshot(
            ActivityId,
            ++_seq,
            now,
            LeaseSeconds: 3600,
            summary,
            split,
            blocks.ToImmutable());

        _store.Upsert(new PluginView(
            Id,
            Name,
            Attribution,
            snapshot,
            PluginFreshness.Fresh,
            PackageDirectory: null,
            LastObservedAt: now,
            Status: Filter == QuickNoteFilter.All ? null : Filter.ToString(),
            AllowRetry: false));
        Changed?.Invoke();
    }

    private sealed record StoredEntry(string Id, QuickNoteKind Kind, string CipherText, bool Done, bool Pinned, DateTimeOffset CreatedAtUtc);
    private sealed record StoredDocument(int Version, StoredEntry?[]? Entries);
    private sealed record Prefs(bool Right, QuickNoteFilter Filter);

    private void LoadNotes()
    {
        _items.Clear();
        _unreadableEntries.Clear();
        _hadUnreadableEntries = false;
        PluginLocalPath.Check(_notesPath);
        if (!File.Exists(_notesPath)) return;
        try
        {
            var info = new FileInfo(_notesPath);
            if (info.Length is <= 0 or > MaxStoreBytes) return;
            var doc = JsonSerializer.Deserialize<StoredDocument>(
                File.ReadAllBytes(_notesPath),
                new JsonSerializerOptions { AllowDuplicateProperties = false, MaxDepth = 6 });
            if (doc?.Entries is not { Length: > 0 }) return;

            foreach (var entry in doc.Entries)
            {
                if (entry is null) continue;
                if (string.IsNullOrWhiteSpace(entry.Id) || !Enum.IsDefined(entry.Kind)) continue;
                if (string.IsNullOrWhiteSpace(entry.CipherText)) continue;
                if (!_tryUnprotect(entry.CipherText, out var plain))
                {
                    _hadUnreadableEntries = true;
                    if (_unreadableEntries.Count < MaxItems)
                        _unreadableEntries.Add(entry);
                    continue;
                }
                if (_items.Count >= MaxItems) continue;
                var clean = NormalizeText(plain);
                if (clean.Length == 0) continue;
                _items.Add(new QuickNoteItem(entry.Id, entry.Kind, clean, entry.Done && entry.Kind == QuickNoteKind.Todo,
                    entry.Pinned, entry.CreatedAtUtc));
            }
            SortItems(_items);
        }
        catch (JsonException ex) { Diag.RecordSwallowed("QuickNotesPlugin", ex); }
    }

    private void SaveNotes(IReadOnlyList<QuickNoteItem> items)
    {
        PluginLocalPath.Check(_notesPath);
        var entries = new StoredEntry[items.Count + _unreadableEntries.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            entries[i] = new StoredEntry(
                item.Id,
                item.Kind,
                _protect(item.Text),
                item.Done,
                item.Pinned,
                item.CreatedAtUtc);
        }
        for (var i = 0; i < _unreadableEntries.Count; i++)
            entries[items.Count + i] = _unreadableEntries[i];

        var json = JsonSerializer.Serialize(new StoredDocument(1, entries));
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxStoreBytes)
            throw new IOException("Quick notes storage limit exceeded.");
        AtomicFile.WriteText(_notesPath, json);
    }

    private void LoadPreferences()
    {
        PluginLocalPath.Check(_prefsPath);
        if (!File.Exists(_prefsPath)) return;
        try
        {
            var info = new FileInfo(_prefsPath);
            if (info.Length is <= 0 or > 512) return;
            var prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllBytes(_prefsPath));
            if (prefs is null) return;
            _right = prefs.Right;
            if (Enum.IsDefined(prefs.Filter)) Filter = prefs.Filter;
        }
        catch (JsonException ex) { Diag.RecordSwallowed("QuickNotesPlugin", ex); }
    }

    private void SavePreferences()
    {
        PluginLocalPath.Check(_prefsPath);
        AtomicFile.WriteText(_prefsPath, JsonSerializer.Serialize(new Prefs(_right, Filter)));
    }

    internal static string NormalizeText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var collapsed = raw.ReplaceLineEndings(" ").Trim();
        return collapsed.Length <= MaxItemChars ? collapsed : collapsed[..MaxItemChars].TrimEnd();
    }

    private void Run(Action action)
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        StorageError = false;
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            StorageError = true;
            Diag.Log($"[quick-notes] Storage error: {ex.GetType().Name}: {ex.Message}");
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _store.Remove(Id);
        Changed = null;
    }
}
