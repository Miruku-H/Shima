using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IslandX.Core;

/// <summary>
/// 最近播放媒体条目（不可变快照）。
/// 数据仅存于本机 <c>%LOCALAPPDATA%\IslandX\recent-media.json</c>，
/// 缩略图缓存于 <c>%LOCALAPPDATA%\IslandX\recent-art\</c>，不联网、不上传。
/// </summary>
public sealed record RecentMediaItem
{
    public required string Title { get; init; }
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string SourceAppId { get; init; } = "";
    public string SourceAppDisplayName { get; init; } = "";
    public DateTimeOffset PlayedAtUtc { get; init; }

    /// <summary>本地缓存封面缩略图的绝对路径；无封面或文件缺失时为 null。</summary>
    public string? ArtworkPath { get; init; }

    /// <summary>封面提取的主色调（#RRGGBB）；无封面或未提取时为 null。</summary>
    public string? AccentColorHex { get; init; }

    /// <summary>来源播放器的曲目 ID（如网易云 <c>ncm:1419449691</c>），用于冷启动精准恢复对应歌曲。</summary>
    public string? SourceTrackId { get; init; }

    /// <summary>上次暂停或退出时的播放进度（秒）；未知时为 null。</summary>
    public double? LastPositionSeconds { get; init; }

    /// <summary>曲目总时长（秒）；未知时为 null。</summary>
    public double? DurationSeconds { get; init; }
}

/// <summary>
/// 最近播放媒体历史持久化存储：
/// - MRU 排序，按规范化后的 Title + Artist 去重，重播自动顶置并刷新时间戳；
/// - 上限 10 条（可配置），超限自动淘汰最旧条目并清理孤立封面缓存文件；
/// - 原子落盘（临时文件 + 覆盖替换），UTF-8 编码，损坏 JSON 自动备份并静默回落空列表；
/// - 支持自定义目录构造，便于离线确定性单元测试。
/// </summary>
public sealed class RecentMediaStore
{
    public const int DefaultMaxItems = 10;
    public const string DataFileName = "recent-media.json";
    public const string ArtworkFolderName = "recent-art";

    private const int CurrentSchemaVersion = 1;
    private const int MaxArtworkDecodePixels = 160;
    private const int MaxArtworkInputBytes = 16 * 1024 * 1024;
    private const int JpegQualityLevel = 88;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _dataDir;
    private readonly string _dataPath;
    private readonly string _artworkDir;
    private readonly int _maxItems;
    private readonly Lock _gate = new();
    private readonly List<RecentMediaItem> _items = [];

    public string DataDir => _dataDir;
    public string DataPath => _dataPath;
    public string ArtworkDir => _artworkDir;
    public int MaxItems => _maxItems;

    /// <summary>最近播放列表或封面发生变化时触发（可能在后台线程触发，UI 需自行 marshal）。</summary>
    public event Action? Changed;

    /// <summary>当前最近播放快照（按最近播放倒序，线程安全不可变副本）。</summary>
    public IReadOnlyList<RecentMediaItem> Items => GetItems();

    /// <summary>当前最近播放条目数量（线程安全）。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _items.Count;
        }
    }

    /// <summary>统计最近播放数据文件与本地封面缓存目录占用的总字节数（跳过多重解析点，只读且绝不抛异常）。</summary>
    public long GetStorageSizeBytes()
    {
        lock (_gate)
        {
            long total = 0;
            total += SafeFileLength(_dataPath);
            total += SafeDirectoryLength(_artworkDir);
            return total;
        }
    }

    public RecentMediaStore(string? customDataDir = null, int maxItems = DefaultMaxItems)
    {
        _dataDir = string.IsNullOrWhiteSpace(customDataDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IslandX")
            : customDataDir.Trim();
        _dataPath = Path.Combine(_dataDir, DataFileName);
        _artworkDir = Path.Combine(_dataDir, ArtworkFolderName);
        _maxItems = Math.Clamp(maxItems, 1, 50);
    }

    /// <summary>获取线程安全的只读快照。</summary>
    public IReadOnlyList<RecentMediaItem> GetItems()
    {
        lock (_gate)
        {
            return _items.Count == 0 ? [] : _items.ToArray();
        }
    }

    /// <summary>
    /// 从磁盘加载历史记录；遇到损坏 JSON 时备份为 <c>.corrupt</c> 并安全回落空列表，
    /// 同时校验封面文件存在性并清理孤立封面文件。
    /// </summary>
    public void Load()
    {
        var changed = false;

        lock (_gate)
        {
            var prevCount = _items.Count;
            _items.Clear();

            try
            {
                if (!File.Exists(_dataPath))
                {
                    PruneOrphanArtworkLocked();
                    changed = prevCount > 0;
                }
                else
                {
                    var json = File.ReadAllText(_dataPath, Encoding.UTF8);
                    var persisted = JsonSerializer.Deserialize<PersistedPayload>(json, JsonOptions);
                    if (persisted?.Items is not { Count: > 0 })
                    {
                        PruneOrphanArtworkLocked();
                        changed = prevCount > 0;
                    }
                    else
                    {
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        var dirty = false;

                        foreach (var raw in persisted.Items)
                        {
                            if (raw is null || string.IsNullOrWhiteSpace(raw.Title))
                            {
                                dirty = true;
                                continue;
                            }

                            var title = raw.Title.Trim();
                            var artist = (raw.Artist ?? "").Trim();
                            var album = (raw.Album ?? "").Trim();
                            var appId = (raw.SourceAppId ?? "").Trim();
                            var appName = string.IsNullOrWhiteSpace(raw.SourceAppDisplayName)
                                ? ResolveSourceAppDisplayName(appId)
                                : raw.SourceAppDisplayName.Trim();
                            var playedAt = raw.PlayedAtUtc == default
                                ? DateTimeOffset.UtcNow
                                : raw.PlayedAtUtc.ToUniversalTime();
                            var accentHex = NormalizeAccentHex(raw.AccentColorHex);

                            var key = BuildTrackKey(title, artist);
                            if (!seen.Add(key))
                            {
                                dirty = true;
                                continue;
                            }

                            var artPath = ResolveExistingArtworkPath(raw.ArtworkFile, raw.ArtworkPath);
                            if ((!string.IsNullOrWhiteSpace(raw.ArtworkFile) || !string.IsNullOrWhiteSpace(raw.ArtworkPath))
                                && artPath is null)
                            {
                                dirty = true;
                            }

                            var sourceTrackId = NormalizeSourceTrackId(raw.SourceTrackId);
                            var (lastPosSec, durSec) = NormalizeProgressSeconds(raw.LastPositionSeconds, raw.DurationSeconds);

                            _items.Add(new RecentMediaItem
                            {
                                Title = title,
                                Artist = artist,
                                Album = album,
                                SourceAppId = appId,
                                SourceAppDisplayName = appName,
                                PlayedAtUtc = playedAt,
                                ArtworkPath = artPath,
                                AccentColorHex = accentHex,
                                SourceTrackId = sourceTrackId,
                                LastPositionSeconds = lastPosSec,
                                DurationSeconds = durSec,
                            });

                            if (_items.Count >= _maxItems)
                            {
                                if (persisted.Items.Count > _maxItems) dirty = true;
                                break;
                            }
                        }

                        PruneOrphanArtworkLocked();
                        if (dirty) SaveLocked();
                        changed = _items.Count > 0 || prevCount > 0;
                    }
                }
            }
            catch
            {
                BackupCorruptFileLocked();
                _items.Clear();
                PruneOrphanArtworkLocked();
                changed = prevCount > 0;
            }
        }

        if (changed) RaiseChanged();
    }

    /// <summary>
    /// 记录一次播放并顶置为最近一条（MRU）。
    /// 同曲（规范化 Title + Artist 相同）去重并更新时间戳与可用元数据/封面；
    /// 空标题直接忽略并返回 null。
    /// </summary>
    public RecentMediaItem? RecordTrack(
        string title,
        string? artist,
        string? album,
        string? sourceAppId,
        DateTimeOffset? playedAtUtc = null,
        byte[]? artworkBytes = null,
        string? accentColorHex = null,
        string? sourceAppDisplayName = null,
        string? sourceTrackId = null,
        double? lastPositionSeconds = null,
        double? durationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        var normTitle = title.Trim();
        var normArtist = (artist ?? "").Trim();
        var normAlbum = (album ?? "").Trim();
        var normAppId = (sourceAppId ?? "").Trim();
        var playedAt = (playedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var normAccent = NormalizeAccentHex(accentColorHex);
        var normDisplayName = string.IsNullOrWhiteSpace(sourceAppDisplayName)
            ? ResolveSourceAppDisplayName(normAppId)
            : sourceAppDisplayName.Trim();

        RecentMediaItem recorded;

        lock (_gate)
        {
            var key = BuildTrackKey(normTitle, normArtist);
            var existingIdx = FindIndexByKeyLocked(key);

            // 兼容播放器先发标题、几百毫秒后补齐艺人的常见情况：
            // 若队首条目同标题、无艺人、同来源且时间紧邻，原地合并升级而非制造重复项。
            if (existingIdx < 0 && _items.Count > 0 && !string.IsNullOrEmpty(normArtist))
            {
                var head = _items[0];
                if (string.IsNullOrEmpty(head.Artist)
                    && string.Equals(NormalizeKeyPart(head.Title), NormalizeKeyPart(normTitle), StringComparison.Ordinal)
                    && (string.IsNullOrEmpty(head.SourceAppId)
                        || string.IsNullOrEmpty(normAppId)
                        || MediaSessionPick.IsSameSource(head.SourceAppId, normAppId))
                    && (playedAt - head.PlayedAtUtc).Duration() <= TimeSpan.FromSeconds(30))
                {
                    existingIdx = 0;
                }
            }

            RecentMediaItem? existing = existingIdx >= 0 ? _items[existingIdx] : null;

            string? savedArtPath = null;
            if (artworkBytes is { Length: > 0 })
            {
                savedArtPath = SaveArtworkLocked(artworkBytes);
            }

            var finalArtPath = savedArtPath;
            if (finalArtPath is null && existing?.ArtworkPath is { } prevArt && File.Exists(prevArt))
            {
                finalArtPath = prevArt;
            }

            var finalAlbum = !string.IsNullOrEmpty(normAlbum) ? normAlbum : (existing?.Album ?? "");
            var finalAppId = !string.IsNullOrEmpty(normAppId) ? normAppId : (existing?.SourceAppId ?? "");
            var finalDisplayName = !string.IsNullOrEmpty(normDisplayName)
                ? normDisplayName
                : (!string.IsNullOrEmpty(existing?.SourceAppDisplayName)
                    ? existing.SourceAppDisplayName
                    : ResolveSourceAppDisplayName(finalAppId));
            var finalAccent = normAccent ?? existing?.AccentColorHex;
            var finalTrackId = NormalizeSourceTrackId(sourceTrackId) ?? existing?.SourceTrackId;
            var (normPos, normDur) = NormalizeProgressSeconds(lastPositionSeconds, durationSeconds);
            var finalPos = normPos ?? existing?.LastPositionSeconds;
            var finalDur = normDur ?? existing?.DurationSeconds;
            if (finalPos is { } p && finalDur is { } d && p > d) finalPos = d;

            recorded = new RecentMediaItem
            {
                Title = normTitle,
                Artist = normArtist,
                Album = finalAlbum,
                SourceAppId = finalAppId,
                SourceAppDisplayName = finalDisplayName,
                PlayedAtUtc = playedAt,
                ArtworkPath = finalArtPath,
                AccentColorHex = finalAccent,
                SourceTrackId = finalTrackId,
                LastPositionSeconds = finalPos,
                DurationSeconds = finalDur,
            };

            if (existingIdx >= 0)
            {
                _items.RemoveAt(existingIdx);
            }

            _items.Insert(0, recorded);

            while (_items.Count > _maxItems)
            {
                _items.RemoveAt(_items.Count - 1);
            }

            SaveLocked();
            PruneOrphanArtworkLocked();
        }

        RaiseChanged();
        return recorded;
    }

    /// <summary>
    /// 异步封面落地后回填对应条目的 <see cref="RecentMediaItem.ArtworkPath"/>、
    /// <see cref="RecentMediaItem.AccentColorHex"/>（及可选的 <see cref="RecentMediaItem.PlayedAtUtc"/>），
    /// 并清理被替换后不再被引用的旧封面文件。
    /// </summary>
    public bool UpdateArtwork(
        string title,
        string? artist,
        byte[] artworkBytes,
        string? accentColorHex = null,
        DateTimeOffset? playedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(title) || artworkBytes is not { Length: > 0 })
            return false;

        var normTitle = title.Trim();
        var normArtist = (artist ?? "").Trim();
        var normAccent = NormalizeAccentHex(accentColorHex);
        var updated = false;

        lock (_gate)
        {
            var idx = FindIndexByKeyLocked(BuildTrackKey(normTitle, normArtist));

            // 兼容记录时艺人尚空、追查封面时艺人已就绪的情形
            if (idx < 0 && _items.Count > 0 && !string.IsNullOrEmpty(normArtist)
                && string.IsNullOrEmpty(_items[0].Artist)
                && string.Equals(NormalizeKeyPart(_items[0].Title), NormalizeKeyPart(normTitle), StringComparison.Ordinal))
            {
                idx = 0;
            }

            if (idx < 0) return false;

            var savedArtPath = SaveArtworkLocked(artworkBytes);
            if (savedArtPath is null) return false;

            var current = _items[idx];
            var nextAccent = normAccent ?? current.AccentColorHex;
            var nextPlayedAt = playedAtUtc?.ToUniversalTime() ?? current.PlayedAtUtc;
            var nextArtist = string.IsNullOrEmpty(current.Artist) && !string.IsNullOrEmpty(normArtist)
                ? normArtist
                : current.Artist;

            if (string.Equals(current.ArtworkPath, savedArtPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.AccentColorHex, nextAccent, StringComparison.OrdinalIgnoreCase)
                && current.PlayedAtUtc == nextPlayedAt
                && string.Equals(current.Artist, nextArtist, StringComparison.Ordinal))
            {
                return false;
            }

            _items[idx] = current with
            {
                Artist = nextArtist,
                ArtworkPath = savedArtPath,
                AccentColorHex = nextAccent,
                PlayedAtUtc = nextPlayedAt,
            };

            SaveLocked();
            PruneOrphanArtworkLocked();
            updated = true;
        }

        if (updated) RaiseChanged();
        return updated;
    }

    /// <summary>
    /// 原地更新指定曲目的上次播放进度、总时长与可选的曲目 ID（不改变 MRU 顺序）。
    /// 仅在进度变化 >= 1 秒、时长补齐或曲目 ID 补齐时写盘。
    /// </summary>
    public bool UpdatePlaybackProgress(
        string title,
        string? artist,
        double? positionSeconds,
        double? durationSeconds,
        string? sourceTrackId = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;

        var normTitle = title.Trim();
        var normArtist = (artist ?? "").Trim();
        var normTrackId = NormalizeSourceTrackId(sourceTrackId);
        var (normPos, normDur) = NormalizeProgressSeconds(positionSeconds, durationSeconds);
        if (normPos is null && normDur is null && normTrackId is null)
            return false;

        var updated = false;
        lock (_gate)
        {
            var idx = FindIndexByKeyLocked(BuildTrackKey(normTitle, normArtist));
            if (idx < 0 && _items.Count > 0
                && string.Equals(NormalizeKeyPart(_items[0].Title), NormalizeKeyPart(normTitle), StringComparison.Ordinal))
            {
                idx = 0;
            }
            if (idx < 0) return false;

            var current = _items[idx];
            var nextDur = normDur ?? current.DurationSeconds;
            var nextPos = normPos ?? current.LastPositionSeconds;
            if (nextPos is { } p && nextDur is { } d && p > d) nextPos = d;
            var nextTrackId = normTrackId ?? current.SourceTrackId;

            var posChanged = nextPos is { } np && (current.LastPositionSeconds is not { } cp || Math.Abs(np - cp) >= 1.0);
            var durChanged = nextDur is { } nd && (current.DurationSeconds is not { } cd || Math.Abs(nd - cd) >= 1.0);
            var idChanged = !string.Equals(current.SourceTrackId, nextTrackId, StringComparison.Ordinal);

            if (!posChanged && !durChanged && !idChanged)
                return false;

            _items[idx] = current with
            {
                LastPositionSeconds = nextPos,
                DurationSeconds = nextDur,
                SourceTrackId = nextTrackId,
            };
            SaveLocked();
            updated = true;
        }

        if (updated) RaiseChanged();
        return updated;
    }

    private static readonly string[] BrowserIdSubstrings =
    [
        "chrome",
        "chromium",
        "msedge",
        "microsoftedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "waterfox",
        "librewolf",
        "floorp",
        "360se",
        "360chrome",
        "qqbrowser",
        "sogouexplorer",
        "quark",
        "thebrowsercompany.arc",
        "naver.whale",
        "whale.exe",
    ];

    private static readonly HashSet<string> BrowserExactStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "arc",
        "edge",
        "msedge",
        "microsoft edge",
        "chrome",
        "google chrome",
        "firefox",
        "mozilla firefox",
        "brave",
        "brave browser",
        "opera",
        "vivaldi",
        "whale",
        "waterfox",
        "librewolf",
        "zen",
        "floorp",
        "360se",
        "360chrome",
        "qqbrowser",
        "sogouexplorer",
        "quark",
    };

    /// <summary>判断来源应用是否为常见浏览器（用于空闲音乐页优先展示专用音乐播放器曲目及忽略浏览器媒体过滤）。</summary>
    public static bool IsBrowserSource(string? sourceAppId, string? sourceAppDisplayName = null)
    {
        return MatchesBrowserIdentifier(sourceAppId) || MatchesBrowserIdentifier(sourceAppDisplayName);
    }

    private static bool MatchesBrowserIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        for (var i = 0; i < BrowserIdSubstrings.Length; i++)
        {
            if (trimmed.Contains(BrowserIdSubstrings[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (BrowserExactStems.Contains(trimmed))
            return true;

        var stem = ExtractIdentifierStem(trimmed);
        return !string.IsNullOrEmpty(stem) && BrowserExactStems.Contains(stem);
    }

    private static string ExtractIdentifierStem(string value)
    {
        var s = value.Trim().Trim('"');
        if (s.Length == 0) return string.Empty;

        var bangIdx = s.IndexOf('!');
        if (bangIdx > 0)
        {
            var entry = s[(bangIdx + 1)..].Trim();
            if (!string.IsNullOrEmpty(entry) && BrowserExactStems.Contains(entry))
                return entry;
            s = s[..bangIdx];
        }

        var slashIdx = s.LastIndexOfAny(['\\', '/']);
        if (slashIdx >= 0 && slashIdx + 1 < s.Length)
            s = s[(slashIdx + 1)..];

        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];

        var underscoreIdx = s.IndexOf('_');
        if (underscoreIdx > 0)
            s = s[..underscoreIdx];

        var dotIdx = s.LastIndexOf('.');
        if (dotIdx >= 0 && dotIdx + 1 < s.Length)
        {
            var tail = s[(dotIdx + 1)..];
            if (BrowserExactStems.Contains(tail))
                return tail;
        }

        return s.Trim();
    }

    /// <summary>
    /// 选择空闲音乐播放器卡片的默认展示曲目索引：
    /// 优先停在最近一次专用音乐播放器（如网易云 / Spotify / QQ 音乐）的曲目上；
    /// 若所有历史记录都来自浏览器，则回落最新一条（索引 0）。
    /// </summary>
    public static int PickPreferredIdleTrackIndex(IReadOnlyList<RecentMediaItem> items)
    {
        if (items is null || items.Count == 0) return -1;

        for (var i = 0; i < items.Count; i++)
        {
            if (!IsBrowserSource(items[i].SourceAppId, items[i].SourceAppDisplayName))
                return i;
        }

        return 0;
    }

    private static string? NormalizeSourceTrackId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim();
        return clean.Length is > 0 and <= 64 ? clean : null;
    }

    private static (double? Position, double? Duration) NormalizeProgressSeconds(double? position, double? duration)
    {
        double? cleanDur = duration is { } d && double.IsFinite(d) && d > 0 && d <= 86_400 * 7
            ? Math.Round(d, 1)
            : null;
        double? cleanPos = position is { } p && double.IsFinite(p) && p >= 0 && p <= 86_400 * 7
            ? Math.Round(p, 1)
            : null;

        if (cleanPos is { } pos && cleanDur is { } dur && pos > dur)
            cleanPos = dur;

        return (cleanPos, cleanDur);
    }

    /// <summary>删除指定条目并同步清理孤立封面。</summary>
    public bool Remove(RecentMediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Remove(item.Title, item.Artist);
    }

    /// <summary>按规范化 Title + Artist 删除条目并同步清理孤立封面。</summary>
    public bool Remove(string title, string? artist)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;

        var removed = false;
        lock (_gate)
        {
            var idx = FindIndexByKeyLocked(BuildTrackKey(title, artist));
            if (idx >= 0)
            {
                _items.RemoveAt(idx);
                SaveLocked();
                PruneOrphanArtworkLocked();
                removed = true;
            }
        }

        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>清空全部历史记录并清理所有缓存封面。</summary>
    public void Clear()
    {
        var hadItems = false;
        lock (_gate)
        {
            hadItems = _items.Count > 0;
            _items.Clear();
            SaveLocked();
            PruneOrphanArtworkLocked();
        }

        if (hadItems) RaiseChanged();
    }

    // ================= 静态纯函数工具（UI & 测试共用） =================

    /// <summary>将歌名或艺人做 Unicode FormKC 规范化、去首尾空白、折叠连续空白并转小写。</summary>
    public static string NormalizeKeyPart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";

        var normalized = value.Trim().Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(normalized.Length);
        var prevSpace = false;

        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>生成用于去重的规范化曲目键（Title + Artist）。</summary>
    public static string BuildTrackKey(string title, string? artist)
        => $"{NormalizeKeyPart(title)}\0{NormalizeKeyPart(artist)}";

    /// <summary>
    /// 格式化 IslandX 英文风格的相对时间：
    /// <c>Just now</c> / <c>5m ago</c> / <c>2h ago</c> / <c>Yesterday</c> / <c>Dec 1</c>（跨年带年份）。
    /// </summary>
    /// <param name="playedAtUtc">播放时间。</param>
    /// <param name="now">参考当前时刻；为 null 时取本机 <see cref="DateTimeOffset.Now"/>。</param>
    public static string FormatRelativeTime(DateTimeOffset playedAtUtc, DateTimeOffset? now = null)
    {
        var refNow = now ?? DateTimeOffset.Now;
        var refPlayed = playedAtUtc.ToOffset(refNow.Offset);
        var diff = refNow - refPlayed;

        if (diff < TimeSpan.FromMinutes(1))
            return Loc.Island.RelativeJustNow;

        if (diff < TimeSpan.FromHours(1))
            return Loc.Island.RelativeMinutesAgo((int)diff.TotalMinutes);

        if (diff < TimeSpan.FromHours(24))
            return Loc.Island.RelativeHoursAgo((int)diff.TotalHours);

        var dayDiff = (refNow.Date - refPlayed.Date).Days;
        if (dayDiff <= 1)
            return Loc.Island.RelativeYesterday;

        if (Loc.IsZh)
        {
            return refPlayed.Year == refNow.Year
                ? refPlayed.ToString("M月d日", CultureInfo.InvariantCulture)
                : refPlayed.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
        }

        return refPlayed.Year == refNow.Year
            ? refPlayed.ToString("MMM d", CultureInfo.InvariantCulture)
            : refPlayed.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>把 WinRT SMTC 的 <c>SourceAppUserModelId</c> 映射为简洁的英文展示名。</summary>
    public static string ResolveSourceAppDisplayName(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return "";

        var raw = sourceAppId.Trim();
        var lower = raw.ToLowerInvariant();

        if (lower.Contains("cloudmusic") || lower.Contains("netease") || lower.Contains("inflink"))
            return "NetEase Music";
        if (lower.Contains("spotify"))
            return "Spotify";
        if (lower.Contains("qqmusic"))
            return "QQ Music";
        if (lower.Contains("kugou"))
            return "KuGou";
        if (lower.Contains("kwmusic") || lower.Contains("kuwo"))
            return "Kuwo";
        if (lower.Contains("applemusic") || lower.Contains("itunes"))
            return "Apple Music";
        if (lower.Contains("zunemusic") || lower.Contains("windowsmediaplayer"))
            return "Media Player";
        if (lower.Contains("msedge") || lower.Contains("microsoftedge"))
            return "Edge";
        if (lower.Contains("chrome") && !lower.Contains("edge"))
            return "Chrome";
        if (lower.Contains("firefox"))
            return "Firefox";
        if (lower.Contains("brave"))
            return "Brave";
        if (lower.Contains("thebrowsercompany.arc") || lower.EndsWith("\\arc.exe", StringComparison.Ordinal) || lower == "arc.exe")
            return "Arc";
        if (lower.Contains("potplayer"))
            return "PotPlayer";
        if (lower.Contains("vlc"))
            return "VLC";
        if (lower.Contains("bilibili"))
            return "Bilibili";
        if (lower.Contains("yesplaymusic"))
            return "YesPlayMusic";
        if (lower.Contains("lx-music"))
            return "LX Music";
        if (lower.Contains("foobar2000"))
            return "foobar2000";
        if (lower.Contains("musicbee"))
            return "MusicBee";
        if (lower.Contains("telegram"))
            return "Telegram";
        if (lower.Contains("discord"))
            return "Discord";
        if (lower.Contains("wechat") || lower.Contains("weixin"))
            return "WeChat";

        // Packaged AUMID 形如 Publisher.AppName_hash!EntryPoint
        var bangIdx = raw.IndexOf('!');
        if (bangIdx > 0)
        {
            var entry = raw[(bangIdx + 1)..].Trim();
            var pkg = raw[..bangIdx];
            var underscoreIdx = pkg.IndexOf('_');
            if (underscoreIdx > 0) pkg = pkg[..underscoreIdx];

            if (!string.IsNullOrWhiteSpace(entry)
                && !entry.Equals("App", StringComparison.OrdinalIgnoreCase)
                && !entry.Equals("Application", StringComparison.OrdinalIgnoreCase)
                && !entry.Equals("Main", StringComparison.OrdinalIgnoreCase))
            {
                var dotInEntry = entry.LastIndexOf('.');
                return CleanGenericAppLabel(dotInEntry >= 0 ? entry[(dotInEntry + 1)..] : entry);
            }

            var dotInPkg = pkg.LastIndexOf('.');
            return CleanGenericAppLabel(dotInPkg >= 0 ? pkg[(dotInPkg + 1)..] : pkg);
        }

        // 路径或 .exe 文件名（兼容 {GUID}\Vendor\App\app.exe）
        var fileName = Path.GetFileName(raw);
        if (string.IsNullOrWhiteSpace(fileName)) return "";
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^4];

        return CleanGenericAppLabel(fileName);
    }

    /// <summary>将 WPF <see cref="Color"/> 转为 <c>#RRGGBB</c> 字符串。</summary>
    public static string? FormatAccentHex(Color? color)
        => color is { } c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;

    /// <summary>安全解析 <c>#RRGGBB</c> 或 <c>#AARRGGBB</c> 为 WPF <see cref="Color"/>。</summary>
    public static Color? TryParseAccentHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var span = hex.Trim().AsSpan();
        if (span.Length > 0 && span[0] == '#') span = span[1..];

        if (span.Length == 6
            && byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return Color.FromRgb(r, g, b);
        }

        if (span.Length == 8
            && byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a)
            && byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r8)
            && byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g8)
            && byte.TryParse(span[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b8))
        {
            return Color.FromArgb(a, r8, g8, b8);
        }

        return null;
    }

    /// <summary>
    /// 以无文件锁方式解码本地缓存封面并冻结（<see cref="BitmapCacheOption.OnLoad"/>），
    /// 确保淘汰清理孤立文件时不会被 WPF 句柄占用；文件不存在或损坏时安全返回 null。
    /// </summary>
    public static ImageSource? LoadArtwork(string? artworkPath, int decodePixelWidth = 96)
    {
        if (string.IsNullOrWhiteSpace(artworkPath)) return null;

        try
        {
            if (!File.Exists(artworkPath)) return null;

            var bytes = File.ReadAllBytes(artworkPath);
            if (bytes.Length == 0) return null;

            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0)
                bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    // ================= 内部实现 =================

    private int FindIndexByKeyLocked(string key)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (string.Equals(BuildTrackKey(_items[i].Title, _items[i].Artist), key, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private string? ResolveExistingArtworkPath(string? artworkFile, string? legacyFullPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(artworkFile))
            {
                var trimmed = artworkFile.Trim();
                // 防止路径穿越：仅接受单层文件名
                if (string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal))
                {
                    var candidate = Path.Combine(_artworkDir, trimmed);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
            }

            if (!string.IsNullOrWhiteSpace(legacyFullPath))
            {
                var trimmed = legacyFullPath.Trim();
                if (File.Exists(trimmed)) return Path.GetFullPath(trimmed);
            }
        }
        catch { }

        return null;
    }

    private string? SaveArtworkLocked(byte[] artworkBytes)
    {
        if (artworkBytes.Length == 0 || artworkBytes.Length > MaxArtworkInputBytes)
            return null;

        try
        {
            var prepared = PrepareThumbnailBytes(artworkBytes);
            if (prepared is null) return null;

            var (bytesToWrite, ext) = prepared.Value;
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytesToWrite));

            Directory.CreateDirectory(_artworkDir);
            var targetPath = Path.GetFullPath(Path.Combine(_artworkDir, hash + ext));

            if (File.Exists(targetPath))
            {
                var info = new FileInfo(targetPath);
                if (info.Length > 0) return targetPath;
            }

            var tmpPath = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                WriteDurable(tmpPath, bytesToWrite);
                File.Move(tmpPath, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }

            return targetPath;
        }
        catch
        {
            return null;
        }
    }

    private static (byte[] Bytes, string Ext)? PrepareThumbnailBytes(byte[] rawBytes)
    {
        var detectedExt = DetectImageExtension(rawBytes);

        try
        {
            using var probeMs = new MemoryStream(rawBytes);
            var probe = new BitmapImage();
            probe.BeginInit();
            probe.StreamSource = probeMs;
            probe.CacheOption = BitmapCacheOption.OnLoad;
            probe.EndInit();
            probe.Freeze();

            if (probe.PixelWidth <= 0 || probe.PixelHeight <= 0)
                return null;

            // 已经足够小且本身为 PNG/JPG，直接原样缓存以省一次重编码
            if (probe.PixelWidth <= MaxArtworkDecodePixels
                && probe.PixelHeight <= MaxArtworkDecodePixels
                && rawBytes.Length <= 48 * 1024
                && detectedExt is ".png" or ".jpg")
            {
                return (rawBytes, detectedExt);
            }

            // 大图压到 <= 160px 缩略图，避免几十张 1000px 封面占满本地缓存
            BitmapSource toEncode = probe;
            if (probe.PixelWidth > MaxArtworkDecodePixels || probe.PixelHeight > MaxArtworkDecodePixels)
            {
                using var scaleMs = new MemoryStream(rawBytes);
                var scaled = new BitmapImage();
                scaled.BeginInit();
                scaled.StreamSource = scaleMs;
                scaled.CacheOption = BitmapCacheOption.OnLoad;
                if (probe.PixelWidth >= probe.PixelHeight)
                    scaled.DecodePixelWidth = MaxArtworkDecodePixels;
                else
                    scaled.DecodePixelHeight = MaxArtworkDecodePixels;
                scaled.EndInit();
                scaled.Freeze();
                toEncode = scaled;
            }

            using var outMs = new MemoryStream();
            if (detectedExt == ".png" && probe.PixelWidth <= MaxArtworkDecodePixels && probe.PixelHeight <= MaxArtworkDecodePixels)
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(toEncode));
                png.Save(outMs);
                return (outMs.ToArray(), ".png");
            }
            else
            {
                var jpg = new JpegBitmapEncoder { QualityLevel = JpegQualityLevel };
                jpg.Frames.Add(BitmapFrame.Create(toEncode));
                jpg.Save(outMs);
                return (outMs.ToArray(), ".jpg");
            }
        }
        catch
        {
            // 若解码器暂时不可用但字节本身带有标准 PNG/JPEG 文件头且体量可控，允许原样落盘兜底
            if (detectedExt is ".png" or ".jpg" && rawBytes.Length <= 512 * 1024)
            {
                return (rawBytes, detectedExt);
            }

            return null;
        }
    }

    private static string? DetectImageExtension(byte[] bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ".png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";

        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D)
            return ".bmp";

        if (bytes.Length >= 6 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38)
            return ".gif";

        if (bytes.Length >= 12
            && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
            && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return ".webp";
        }

        return null;
    }

    private void PruneOrphanArtworkLocked()
    {
        try
        {
            if (!Directory.Exists(_artworkDir)) return;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _items)
            {
                if (!string.IsNullOrWhiteSpace(item.ArtworkPath))
                {
                    try { referenced.Add(Path.GetFullPath(item.ArtworkPath)); } catch { }
                }
            }

            foreach (var file in Directory.EnumerateFiles(_artworkDir))
            {
                try
                {
                    var full = Path.GetFullPath(file);
                    if (!referenced.Contains(full))
                    {
                        File.Delete(full);
                    }
                }
                catch
                {
                    // 单个文件正被占用时不阻塞其余清理
                }
            }
        }
        catch { }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);

            var payload = new PersistedPayload
            {
                Version = CurrentSchemaVersion,
                Items = _items.Select(item => new PersistedItem
                {
                    Title = item.Title,
                    Artist = string.IsNullOrEmpty(item.Artist) ? null : item.Artist,
                    Album = string.IsNullOrEmpty(item.Album) ? null : item.Album,
                    SourceAppId = string.IsNullOrEmpty(item.SourceAppId) ? null : item.SourceAppId,
                    SourceAppDisplayName = string.IsNullOrEmpty(item.SourceAppDisplayName) ? null : item.SourceAppDisplayName,
                    PlayedAtUtc = item.PlayedAtUtc.ToUniversalTime(),
                    ArtworkFile = ExtractArtworkFileName(item.ArtworkPath),
                    AccentColorHex = item.AccentColorHex,
                    SourceTrackId = item.SourceTrackId,
                    LastPositionSeconds = item.LastPositionSeconds,
                    DurationSeconds = item.DurationSeconds,
                }).ToList(),
            };

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            var tmpPath = $"{_dataPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";

            try
            {
                WriteDurable(tmpPath, Utf8NoBom.GetBytes(json));
                File.Move(tmpPath, _dataPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }
        catch
        {
            // 写盘失败不影响播放和岛体运行
        }
    }

    /// <summary>
    /// 写临时文件并强制落盘（WriteThrough + Flush(true)）后才交给 File.Move 原子替换：
    /// 否则断电时 NTFS 可能只提交了重命名、数据仍在缓存里，留下全零/空的目标文件。
    /// </summary>
    private static void WriteDurable(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, FileOptions.WriteThrough);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(flushToDisk: true);
    }

    private string? ExtractArtworkFileName(string? artworkPath)
    {
        if (string.IsNullOrWhiteSpace(artworkPath)) return null;
        try
        {
            var fullArtDir = Path.GetFullPath(_artworkDir);
            if (!fullArtDir.EndsWith(Path.DirectorySeparatorChar))
                fullArtDir += Path.DirectorySeparatorChar;

            var fullPath = Path.GetFullPath(artworkPath);
            if (fullPath.StartsWith(fullArtDir, StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(fullPath);
        }
        catch { }

        return Path.GetFileName(artworkPath);
    }

    private void BackupCorruptFileLocked()
    {
        try
        {
            if (File.Exists(_dataPath))
                File.Copy(_dataPath, _dataPath + ".corrupt", overwrite: true);
        }
        catch { }
    }

    private static long SafeFileLength(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;
            return Math.Max(0L, info.Length);
        }
        catch
        {
            return 0;
        }
    }

    private static long SafeDirectoryLength(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return 0;
        try
        {
            var dirInfo = new DirectoryInfo(dirPath);
            if (!dirInfo.Exists || (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;

            long total = 0;
            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                        total += Math.Max(0L, file.Length);
                }
                catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[recent-media] Changed 回调异常: {ex.Message}");
        }
    }

    private static string? NormalizeAccentHex(string? hex)
        => TryParseAccentHex(hex) is { } c ? FormatAccentHex(c) : null;

    private static string CleanGenericAppLabel(string raw)
    {
        var s = raw.Trim();
        if (string.IsNullOrEmpty(s)) return "";

        // 纯 16 位十六进制哈希（如 Firefox 某些安装生成的 AUMID）对用户无可读意义
        if (s.Length >= 12 && s.All(Uri.IsHexDigit))
            return "";

        if (s.Length > 1 && s.All(c => !char.IsUpper(c)))
            return char.ToUpperInvariant(s[0]) + s[1..];

        return s;
    }

    private sealed class PersistedPayload
    {
        public int Version { get; set; } = CurrentSchemaVersion;
        public List<PersistedItem>? Items { get; set; }
    }

    private sealed class PersistedItem
    {
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Album { get; set; }
        public string? SourceAppId { get; set; }
        public string? SourceAppDisplayName { get; set; }
        public DateTimeOffset PlayedAtUtc { get; set; }
        public string? ArtworkFile { get; set; }
        public string? ArtworkPath { get; set; }
        public string? AccentColorHex { get; set; }
        public string? SourceTrackId { get; set; }
        public double? LastPositionSeconds { get; set; }
        public double? DurationSeconds { get; set; }
    }
}
