using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Shima.Contracts;
using Shima.Core;
using static Shima.Core.Loc;

namespace Shima.Plugins;

/// <summary>
/// 内置可选（默认关闭）的日语初学者假名注音伴学插件。
///
/// 设计约束：
/// 1. 授权与偏好独立存于 <see cref="PluginGrantStore"/> 与 <c>plugin-data/jp-furigana/prefs.json</c>，
///    绝不写入 <c>AppConfig.Providers</c>，绝不随配置分享导出，也不受设置页重置自动启用；
/// 2. 纯事件驱动（响应媒体活动变化、模式切换、语言切换），零后台定时器，空闲 0% CPU；
/// 3. 仅在识别到日语歌曲/歌词时生效，中/英/韩歌曲零改动、零分配快速放行。
/// </summary>
internal sealed class JapaneseStudyPlugin : IDisposable
{
    public const string Id = "jp-furigana";
    public const string Origin = "builtin:shima/jp-furigana";
    public const string Activity = "jp-furigana-study";
    public const string Version = "1.0.0";
    public const string ToggleModeActionId = "toggle-mode";

    private static readonly string PackageDigest = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Origin}@{Version}")));

    public static string Name => Pick("Japanese Furigana", "日语初学者注音");
    public static string Attribution => Pick("Built-in · Study companion", "内置伴学");
    public static string Badge => Pick("Built-in · Study", "内置伴学");

    private readonly Dispatcher _dispatcher;
    private readonly PluginStateStore _store;
    private readonly PluginGrantStore _grants;
    private readonly string _root;
    private readonly string _prefsPath;
    private readonly Action _updated;
    private readonly Action _lyricFormatChanged;
    private FileSystemWatcher? _grantWatcher;
    private IslandActivity? _lastMedia;
    private string? _trackKey;
    private bool _trackConfirmedJapanese;
    private bool _right;
    private bool _disposed;
    private long _seq;

    public bool Enabled { get; private set; }
    public JapaneseStudyMode Mode { get; private set; } = JapaneseStudyMode.Furigana;
    public bool StorageError { get; private set; }

    public JapaneseStudyPlugin(
        Dispatcher dispatcher,
        PluginStateStore store,
        string root,
        Action updated,
        Action lyricFormatChanged)
    {
        _dispatcher = dispatcher;
        _store = store;
        _root = Path.GetFullPath(root);
        _grants = new PluginGrantStore(_root);
        _prefsPath = Path.Combine(_root, "plugin-data", Id, "prefs.json");
        _updated = updated;
        _lyricFormatChanged = lyricFormatChanged;
    }

    public void Start()
    {
        if (_disposed) return;
        StorageError = false;
        try
        {
            var (mode, right) = ReadPrefs();
            Mode = mode;
            _right = right;
            if (!_grants.IsGranted(Id, Origin, PackageDigest)) return;
            Activate();
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Stop();
            StorageError = true;
            Diag.Log($"[plugins/jp] Start storage failure: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || enabled == Enabled) return;
        StorageError = false;
        try
        {
            if (enabled)
            {
                var (mode, right) = ReadPrefs();
                Mode = mode;
                _right = right;
                SavePrefs(Mode, _right);
                _grants.SetGranted(Id, Origin, PackageDigest, true);
                Activate();
            }
            else
            {
                Stop();
                _right = false;
                TrySavePrefs(Mode, false);
                _grants.SetGranted(Id, Origin, PackageDigest, false);
            }
            _lyricFormatChanged();
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Stop();
            StorageError = true;
            Diag.Log($"[plugins/jp] SetEnabled storage failure: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _updated();
        }
    }

    public void SetMode(JapaneseStudyMode mode)
    {
        if (_disposed || !Enum.IsDefined(mode) || Mode == mode) return;
        StorageError = false;
        Mode = mode;
        try
        {
            if (Enabled) SavePrefs(Mode, _right);
            else TrySavePrefs(Mode, _right);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            StorageError = true;
            Diag.Log($"[plugins/jp] SetMode storage failure: {ex.GetType().Name}: {ex.Message}");
        }

        if (Enabled)
        {
            Publish();
            _lyricFormatChanged();
        }
        _updated();
    }

    public void InvokeAction(string actionId)
    {
        if (_disposed || !Enabled) return;
        if (!string.Equals(actionId, ToggleModeActionId, StringComparison.Ordinal)) return;
        SetMode(Mode == JapaneseStudyMode.Furigana ? JapaneseStudyMode.Romaji : JapaneseStudyMode.Furigana);
    }

    public void SetRight(bool selected)
    {
        if (_disposed || !Enabled || _right == selected) return;
        _right = selected;
        TrySavePrefs(Mode, _right);
    }

    public void LanguageChanged()
    {
        if (_disposed || !Enabled) return;
        Publish();
    }

    /// <summary>接收媒体活动变化（事件驱动，无定时器）。</summary>
    public void UpdateMediaActivity(IslandActivity? activity)
    {
        if (_disposed) return;

        if (activity is not null && !string.Equals(activity.ProviderId, "media", StringComparison.Ordinal))
            return;

        if (SameMediaContent(_lastMedia, activity)) return;

        _lastMedia = activity;
        if (activity is null)
        {
            _trackKey = null;
            _trackConfirmedJapanese = false;
        }
        else
        {
            var key = MakeTrackKey(activity);
            if (!string.Equals(_trackKey, key, StringComparison.Ordinal))
            {
                _trackKey = key;
                _trackConfirmedJapanese = JapaneseFurigana.IsJapaneseTrackOrLine(activity.Title)
                    || JapaneseFurigana.IsJapaneseTrackOrLine(activity.Subtitle);
            }

            if (!_trackConfirmedJapanese && !activity.IsInstrumental)
            {
                var sourceText = GetSourceLyricText(activity);
                if (JapaneseFurigana.IsJapaneseTrackOrLine(sourceText, activity.LyricPhonetic))
                    _trackConfirmedJapanese = true;
            }
        }

        if (Enabled) Publish();
    }

    /// <summary>
    /// 格式化收起态紧凑微胶囊歌词。未启用或非日语曲目时零分配原样返回。
    /// </summary>
    public (string? Line, string? Sub) FormatCompactLyric(IslandActivity activity, string? line, string? sub)
    {
        if (!Enabled
            || string.IsNullOrWhiteSpace(line)
            || activity.IsInstrumental
            || !string.Equals(activity.ProviderId, "media", StringComparison.Ordinal))
        {
            return (line, sub);
        }

        // 「只显示译文」模式下主行已是中文译文而非日语原文，保持译文不被罗马音覆盖
        if (activity.LyricOriginal is not null
            && !string.Equals(line, activity.LyricOriginal, StringComparison.Ordinal))
        {
            return (line, sub);
        }

        var trackIsJp = IsTrackJapanese(activity);
        return JapaneseFurigana.FormatCompact(line, sub, activity.LyricPhonetic, Mode, trackIsJp);
    }

    private void Activate()
    {
        DisconnectWatcher();
        _grantWatcher = WatchGrants();
        Enabled = true;
        Publish();
        if (_right && _store.RightId is null) _store.SetRight(Id);
    }

    private FileSystemWatcher? WatchGrants()
    {
        if (!Directory.Exists(_root)) return null;
        var watcher = new FileSystemWatcher(_root, "plugin-grants.json");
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
        if (!Enabled || _disposed) return false;
        try
        {
            if (_grants.IsGranted(Id, Origin, PackageDigest)) return true;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            StorageError = true;
        }

        Stop();
        _lyricFormatChanged();
        _updated();
        return false;
    }

    private void Publish()
    {
        if (!Enabled || _disposed) return;
        var snapshot = BuildSnapshot();
        _store.Upsert(new PluginView(
            Id,
            Name,
            Attribution,
            snapshot,
            PluginFreshness.Fresh,
            PackageDirectory: null,
            LastObservedAt: snapshot.ObservedAt,
            Status: null,
            AllowRetry: false));
        _updated();
    }

    private PluginSnapshot BuildSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var seq = ++_seq;
        var toggleLabel = Mode == JapaneseStudyMode.Furigana
            ? Pick("Switch to Romaji", "切换假名/罗马音 · 假名")
            : Pick("Switch to Furigana", "切换假名/罗马音 · 罗马音");
        var actions = new PluginActions([new PluginAction(ToggleModeActionId, toggleLabel)]);

        var media = _lastMedia;
        if (media is not null)
        {
            var sourceText = media.IsInstrumental ? null : GetSourceLyricText(media);
            var translation = GetTranslationText(media);
            var trackIsJp = IsTrackJapanese(media);
            var view = JapaneseFurigana.Analyze(sourceText, media.LyricPhonetic, translation, trackIsJp);

            if (trackIsJp || view.IsJapanese)
            {
                var blocks = ImmutableArray.CreateBuilder<PluginBlock>(5);
                var title = ClampText(media.Title, 80, Name);
                var artist = string.IsNullOrWhiteSpace(media.Subtitle) ? null : ClampText(media.Subtitle, 120, "");
                blocks.Add(new PluginHeader(
                    title,
                    artist,
                    "book",
                    new PluginBadge(Pick("JP Study", "日语伴学"), "ok")));

                if (view.IsJapanese && !string.IsNullOrWhiteSpace(view.FuriganaText))
                {
                    blocks.Add(new PluginText(ClampText(view.FuriganaText, 240, view.PlainText), Muted: false));
                    if (!string.IsNullOrWhiteSpace(view.Romaji))
                        blocks.Add(new PluginText(ClampText(view.Romaji, 240, ""), Muted: false));
                    if (!string.IsNullOrWhiteSpace(view.Translation))
                        blocks.Add(new PluginText(ClampText(view.Translation, 240, ""), Muted: true));
                }
                else
                {
                    blocks.Add(new PluginText(Pick("Listening for Japanese lyrics…", "正在等待日语歌词…"), Muted: true));
                }

                blocks.Add(actions);

                var summary = view.IsJapanese && !string.IsNullOrWhiteSpace(view.FuriganaText)
                    ? ClampText(view.FuriganaText, 120, title)
                    : title;
                var rightSplit = new PluginRightSplit(IsZh ? "日·仮" : "JP", "ok", null);
                return new PluginSnapshot(Activity, seq, now, 3600, summary, rightSplit, blocks.ToImmutable());
            }
        }

        // 空闲或非日语曲目：静默待命卡，不占右侧微胶囊
        var modeSubtitle = Mode == JapaneseStudyMode.Furigana
            ? Pick("Mode · Furigana 漢字（かな）", "当前模式 · 假名括号 漢字（かな）")
            : Pick("Mode · Romaji", "当前模式 · 罗马音");
        var standbyText = Pick("Waiting for a Japanese track...", "等待日语歌曲播放…");
        var standbyBlocks = ImmutableArray.Create<PluginBlock>(
            new PluginHeader(Name, modeSubtitle, "book", new PluginBadge(Pick("Standby", "待命"), "neutral")),
            new PluginText(standbyText, Muted: true),
            actions);
        return new PluginSnapshot(Activity, seq, now, 3600, standbyText, null, standbyBlocks);
    }

    private bool IsTrackJapanese(IslandActivity activity)
    {
        if (_trackConfirmedJapanese && string.Equals(_trackKey, MakeTrackKey(activity), StringComparison.Ordinal))
            return true;
        return JapaneseFurigana.IsJapaneseTrackOrLine(activity.Title)
            || JapaneseFurigana.IsJapaneseTrackOrLine(activity.Subtitle);
    }

    private static string? GetSourceLyricText(IslandActivity activity)
    {
        if (!string.IsNullOrWhiteSpace(activity.LyricOriginal)) return activity.LyricOriginal.Trim();
        return string.IsNullOrWhiteSpace(activity.Lyric) ? null : activity.Lyric.Trim();
    }

    private static string? GetTranslationText(IslandActivity activity)
    {
        if (activity.LyricOriginal is not null
            && !string.IsNullOrWhiteSpace(activity.Lyric)
            && !string.Equals(activity.Lyric.Trim(), activity.LyricOriginal.Trim(), StringComparison.Ordinal))
        {
            return activity.Lyric.Trim();
        }
        return string.IsNullOrWhiteSpace(activity.LyricSub) ? null : activity.LyricSub.Trim();
    }

    private static string MakeTrackKey(IslandActivity activity) =>
        $"{activity.Title}\0{activity.Subtitle ?? ""}";

    private static bool SameMediaContent(IslandActivity? a, IslandActivity? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return string.Equals(a.Title, b.Title, StringComparison.Ordinal)
            && string.Equals(a.Subtitle, b.Subtitle, StringComparison.Ordinal)
            && string.Equals(a.Lyric, b.Lyric, StringComparison.Ordinal)
            && string.Equals(a.LyricSub, b.LyricSub, StringComparison.Ordinal)
            && string.Equals(a.LyricPhonetic, b.LyricPhonetic, StringComparison.Ordinal)
            && string.Equals(a.LyricOriginal, b.LyricOriginal, StringComparison.Ordinal)
            && a.IsInstrumental == b.IsInstrumental;
    }

    private static string ClampText(string? value, int maxLen, string fallback)
    {
        var trimmed = value?.Trim() ?? "";
        if (trimmed.Length == 0) return fallback;
        return trimmed.Length <= maxLen ? trimmed : trimmed[..(maxLen - 1)] + "…";
    }

    private sealed record Prefs(JapaneseStudyMode Mode, bool Right);

    private (JapaneseStudyMode Mode, bool Right) ReadPrefs()
    {
        PluginLocalPath.Check(_prefsPath);
        if (File.Exists(_prefsPath) && new FileInfo(_prefsPath).Length <= 512)
        {
            try
            {
                if (JsonSerializer.Deserialize<Prefs>(File.ReadAllBytes(_prefsPath)) is { } value
                    && Enum.IsDefined(value.Mode))
                {
                    return (value.Mode, value.Right);
                }
            }
            catch (JsonException ex) { Diag.RecordSwallowed("JapaneseStudyPlugin", ex); /* 偏好损坏时回落默认模式 */ }
        }
        return (JapaneseStudyMode.Furigana, false);
    }

    private void SavePrefs(JapaneseStudyMode mode, bool right)
    {
        PluginLocalPath.Check(_prefsPath);
        AtomicFile.WriteText(_prefsPath, JsonSerializer.Serialize(new Prefs(mode, right)));
    }

    private void TrySavePrefs(JapaneseStudyMode mode, bool right)
    {
        try { SavePrefs(mode, right); }
        catch (Exception ex) when (IsStorageFailure(ex)) { }
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException;

    private void DisconnectWatcher()
    {
        _grantWatcher?.Dispose();
        _grantWatcher = null;
    }

    private void Stop()
    {
        DisconnectWatcher();
        Enabled = false;
        _store.Remove(Id);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
