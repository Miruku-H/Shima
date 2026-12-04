using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IslandX.Core;

/// <summary>
/// 歌词获取。GSMTC 只给标题/艺人，歌词得另找来源 —— 这里走网易云的公开接口。
///
/// 两条匹配路径：
/// 1. **精确**：SMTC 的 Genre 字段里带 <c>NCM-{id}</c>（id > 0）时直接按 ID 取词。
///    这是 InfLink 插件塞进去的（见 README），装了它才有。
/// 2. **搜索**：拿标题 + 艺人去搜，对候选按标题/版本词/艺人/时长/专辑综合打分挑选。
///    同名翻唱、Live 版、Slowed/Remix 都可能把时间轴彻底带偏，宁可不给也别给错的。
///
/// ⚠ 这个类会**联网**，把当前播放的曲目名发到 music.163.com。
/// 所以歌词功能默认关闭，由用户显式开启（见 AppConfig.LyricsEnabled）。
/// </summary>
public sealed partial class LyricsService : IDisposable
{
    private const string SearchApi = "https://music.163.com/api/search/get";
    private const string LyricApi = "https://music.163.com/api/song/lyric";
    private const string SongDetailApi = "https://music.163.com/api/song/detail";

    /// <summary>InfLink 塞在 Genre 里的前缀。</summary>
    private const string NcmPrefix = "NCM-";

    private readonly HttpClient? _customHttp;
    private readonly HttpClient? _directHttp;
    private readonly HttpClient? _proxyHttp;
    private volatile bool _preferProxy;

    /// <summary>已解析的歌词，按曲目键缓存。null 值也缓存 —— 表示"查过了，没有"，别反复请求。</summary>
    private readonly Dictionary<string, LyricLine[]?> _cache = [];

    /// <summary>歌曲搜索 ID 缓存，避免同一首歌同时拉歌词和拉封面时重复搜索。</summary>
    private readonly Dictionary<string, string?> _idCache = [];

    /// <summary>歌曲封面 URL 缓存。</summary>
    private readonly Dictionary<string, string?> _picCache = [];

    /// <summary>正在飞的请求，避免同一首歌被并发拉多次。</summary>
    private readonly HashSet<string> _inFlight = [];
    private readonly Dictionary<string, Task<string?>> _idInFlight = [];
    private readonly Dictionary<string, Task<string?>> _picInFlight = [];
    private readonly Dictionary<string, Task<byte[]?>> _artInFlight = [];

    private readonly object _gate = new();

    private string _lastError = "-";
    private int _cacheHits;
    private int _fetches;
    private int _misses;

    public LyricsService()
    {
        // 国内域名默认直连 + Happy Eyeballs（绕开 WPAD/海外代理与 IPv6 黑洞）；
        // 若处于必须走代理的受限内网，失败时自动切换到系统代理并记住通道偏好。
        _directHttp = ConfigureHeaders(FastHttp.CreateClient(TimeSpan.FromSeconds(5), bypassProxy: true));
        _proxyHttp = ConfigureHeaders(FastHttp.CreateClient(TimeSpan.FromSeconds(6), bypassProxy: false));
    }

    internal LyricsService(HttpMessageHandler handler, bool disposeHandler = false)
    {
        _customHttp = ConfigureHeaders(new HttpClient(handler, disposeHandler) { Timeout = TimeSpan.FromSeconds(8) });
    }

    private static HttpClient ConfigureHeaders(HttpClient client)
    {
        // 不带 Referer 时接口会返回 -460「网络太拥挤」
        client.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) IslandX");
        client.DefaultRequestHeaders.Add("Referer", "https://music.163.com");
        return client;
    }

    /// <summary>最近一次失败原因，供探针诊断。</summary>
    public string LastError => Volatile.Read(ref _lastError);

    /// <summary>缓存命中数 / 网络请求数 / 匹配失败数。</summary>
    public int CacheHits => Volatile.Read(ref _cacheHits);
    public int Fetches => Volatile.Read(ref _fetches);
    public int Misses => Volatile.Read(ref _misses);

    /// <summary>
    /// 取歌词。**不阻塞**：缓存里有就同步返回，没有就返回 false 并在后台去拉，
    /// 拉到之后通过 <paramref name="onReady"/> 回调。
    /// </summary>
    public bool TryGet(string title, string artist, string? genreTag,
        out LyricLine[]? lines, Action? onReady = null)
        => TryGet(title, artist, genreTag, out lines, onReady, album: null, duration: null);

    public bool TryGet(string title, string artist, string? genreTag,
        out LyricLine[]? lines, Action? onReady, string? album, TimeSpan? duration)
    {
        var key = KeyOf(title, artist, genreTag);
        lines = null;

        if (string.IsNullOrWhiteSpace(title))
        {
            return true;   // 没有曲目信息，不算"还没拿到"
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out lines))
            {
                Interlocked.Increment(ref _cacheHits);
                return true;
            }

            if (!_inFlight.Add(key)) return false;   // 已经在拉了
        }

        _ = FetchAsync(key, title, artist, genreTag, album, duration, onReady);
        return false;
    }

    private async Task FetchAsync(
        string key,
        string title,
        string artist,
        string? genreTag,
        string? album,
        TimeSpan? duration,
        Action? onReady)
    {
        LyricLine[]? parsed = null;
        var transientError = false;

        try
        {
            Interlocked.Increment(ref _fetches);

            var id = ExtractNcmId(genreTag)
                ?? await ResolveSearchIdAsync(title, artist, album, duration).ConfigureAwait(false);
            if (id is not null)
            {
                var (lrc, translation) = await FetchLyricAsync(id).ConfigureAwait(false);
                parsed = Lyrics.Parse(lrc, translation);
                if (parsed.Length == 0) parsed = null;
            }

            if (parsed is null) Interlocked.Increment(ref _misses);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            transientError = true;
            Volatile.Write(ref _lastError, ex.GetType().Name);
            Interlocked.Increment(ref _misses);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _lastError, ex.GetType().Name);
            Interlocked.Increment(ref _misses);
        }
        finally
        {
            lock (_gate)
            {
                // 仅在非瞬态网络/超时/限流错误（或已成功拿到歌词）时写入缓存，
                // 避免一次短暂超时或 -460 限流把整首歌永久缓存为 null。
                if (!transientError || parsed is not null)
                {
                    if (_cache.Count > 200) _cache.Clear();
                    _cache[key] = parsed;
                }

                _inFlight.Remove(key);
            }

            try { onReady?.Invoke(); } catch { }
        }
    }

    /// <summary>
    /// 从 Genre 里抠出网易云歌曲 ID。InfLink 的格式是 <c>NCM-123456</c>。
    /// 注意忽略 <c>NCM-0</c>（实测 InfLink 在部分歌曲/切换瞬间会上报 ncm_id=0）：
    /// "0" 不是有效歌曲 ID，放行会导致直接请求 id=0 并把 "ncm:0" 污染进缓存。
    /// </summary>
    internal static string? ExtractNcmId(string? genreTag)
    {
        if (string.IsNullOrWhiteSpace(genreTag)) return null;

        var idx = genreTag.IndexOf(NcmPrefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        var span = genreTag.AsSpan(idx + NcmPrefix.Length);
        var end = 0;
        while (end < span.Length && char.IsAsciiDigit(span[end])) end++;
        if (end == 0) return null;

        var raw = span[..end].TrimStart('0');
        return raw.Length == 0 ? null : raw.ToString();
    }

    private Task<string?> ResolveSearchIdAsync(string title, string artist, string? album, TimeSpan? duration)
    {
        var searchKey = KeyOf(title, artist, genreTag: null);
        lock (_gate)
        {
            if (_idCache.TryGetValue(searchKey, out var cached)) return Task.FromResult(cached);
            if (_idInFlight.TryGetValue(searchKey, out var inFlight)) return inFlight;

            var task = ResolveSearchIdCoreAsync(searchKey, title, artist, album, duration);
            _idInFlight[searchKey] = task;
            return task;
        }
    }

    private async Task<string?> ResolveSearchIdCoreAsync(
        string searchKey, string title, string artist, string? album, TimeSpan? duration)
    {
        string? resolved = null;
        var transientError = false;

        try
        {
            resolved = await SearchIdAsync(title, artist, album, duration).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            transientError = true;
            Volatile.Write(ref _lastError, ex.GetType().Name);
        }
        finally
        {
            lock (_gate)
            {
                if (!transientError || resolved is not null)
                {
                    if (_idCache.Count > 200) _idCache.Clear();
                    _idCache[searchKey] = resolved;
                }
                _idInFlight.Remove(searchKey);
            }
        }

        return resolved;
    }

    /// <summary>
    /// 搜歌曲 ID。**按变体阶梯逐个试**，命中即止 —— 见 <see cref="QueryVariants"/>。
    /// </summary>
    private async Task<string?> SearchIdAsync(string title, string artist, string? album, TimeSpan? duration)
    {
        var seenQueries = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (t, a) in BuildSearchSteps(title, artist))
        {
            var cleanedArtist = CleanSearchArtist(a);
            var sig = $"{t}\0{cleanedArtist}";
            if (!seenQueries.Add(sig)) continue;

            var id = await SearchOnceAsync(t, cleanedArtist, title, artist, album, duration).ConfigureAwait(false);
            if (id is not null) return id;
        }

        return null;
    }

    private static IEnumerable<(string Title, string Artist)> BuildSearchSteps(string title, string artist)
    {
        foreach (var v in QueryVariants(title, artist))
        {
            yield return v;
        }

        // 兜底：若标题带 "feat. ..." / "(...)" 或多合作艺人长串导致网易云精确搜索无结果，
        // 剥掉附注后缀并只留主艺人再试一次（比对时仍用完整的原始 title/artist 校验）。
        var primaryArtist = SplitArtists(artist).FirstOrDefault() ?? artist;
        var strippedTitle = StripParensAndFeat(title);
        if (!string.Equals(strippedTitle, title, StringComparison.Ordinal)
            || !string.Equals(primaryArtist, artist, StringComparison.Ordinal))
        {
            yield return (strippedTitle, primaryArtist);

            var st = ChineseText.ToSimplified(strippedTitle);
            var sa = ChineseText.ToSimplified(primaryArtist);
            if (!string.Equals(st, strippedTitle, StringComparison.Ordinal)
                || !string.Equals(sa, primaryArtist, StringComparison.Ordinal))
            {
                yield return (st, sa);
            }
        }
    }

    private static string CleanSearchArtist(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return "";
        return artist.Replace('/', ' ').Replace('、', ' ').Trim();
    }

    [GeneratedRegex(@"\s*(?:[\(\[（【][^\)\]）】]*[\)\]）】]|(?:feat\.?|ft\.?)\s+.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingDecoratorRegex();

    private static string StripParensAndFeat(string title)
    {
        var stripped = TrailingDecoratorRegex().Replace(title, "").Trim();
        return stripped.Length > 0 ? stripped : title;
    }

    /// <summary>
    /// 搜索用的查询变体，按"最接近原样"到"最宽松"排列。命中一个就不再往下试。
    ///
    /// **为什么需要变体**：Spotify 按原始曲库给元数据，华语歌常常是繁体
    /// （实测 <c>我還年輕 我還年輕 / 老王樂隊</c>），而网易云索引的是简体 ——
    /// 拿繁体串去搜一条结果都没有。
    ///
    /// **为什么不一上来就转**：<c>LCMapStringEx</c> 是逐字映射，日文汉字也会被改
    /// （<c>月が綺麗ね…</c> → <c>月が绮丽ね…</c>，实测），那会把本来能搜到的日文歌搜坏。
    /// 所以顺序是"原样优先、转换兜底"，而不是"统一规范化"。
    /// </summary>
    internal static IEnumerable<(string Title, string Artist)> QueryVariants(string title, string artist)
    {
        yield return (title, artist);

        var st = ChineseText.ToSimplified(title);
        var sa = ChineseText.ToSimplified(artist);

        // 转出来一模一样就别再发一次
        if (!string.Equals(st, title, StringComparison.Ordinal)
            || !string.Equals(sa, artist, StringComparison.Ordinal))
        {
            yield return (st, sa);
        }
    }

    internal readonly record struct SearchCandidate(
        string Id,
        string Name,
        IReadOnlyList<string> Artists,
        string? AlbumName,
        long DurationMs);

    private async Task<string?> SearchOnceAsync(
        string searchTitle,
        string searchArtist,
        string wantedTitle,
        string wantedArtist,
        string? wantedAlbum,
        TimeSpan? wantedDuration)
    {
        var keyword = Uri.EscapeDataString($"{searchTitle} {searchArtist}".Trim());
        var json = await GetStringResilientAsync($"{SearchApi}?s={keyword}&type=1&limit=15").ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        EnsureApiSuccess(doc.RootElement);

        if (!doc.RootElement.TryGetProperty("result", out var result)) return null;
        if (!result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return null;

        var candidates = new List<SearchCandidate>();
        foreach (var song in songs.EnumerateArray())
        {
            var id = ReadId(song);
            var name = song.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

            var artists = new List<string>();
            if (song.TryGetProperty("artists", out var arArr) && arArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var ar in arArr.EnumerateArray())
                {
                    if (ar.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String
                        && an.GetString() is { } arName && !string.IsNullOrWhiteSpace(arName))
                    {
                        artists.Add(arName);
                    }
                }
            }

            string? albumName = null;
            if (song.TryGetProperty("album", out var alObj) && alObj.ValueKind == JsonValueKind.Object
                && alObj.TryGetProperty("name", out var alName) && alName.ValueKind == JsonValueKind.String)
            {
                albumName = alName.GetString();
            }

            long durationMs = 0;
            if (song.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number)
            {
                durEl.TryGetInt64(out durationMs);
            }

            candidates.Add(new SearchCandidate(id, name, artists, albumName, durationMs));
        }

        return SelectBestCandidate(candidates, wantedTitle, wantedArtist, wantedAlbum, wantedDuration);

        static string? ReadId(JsonElement song)
        {
            if (!song.TryGetProperty("id", out var idEl)) return null;
            var id = idEl.ValueKind switch
            {
                JsonValueKind.Number when idEl.TryGetInt64(out var num) => num > 0 ? num.ToString() : null,
                JsonValueKind.String => idEl.GetString(),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(id) || id == "0" ? null : id;
        }
    }

    /// <summary>
    /// 从搜索候选中挑最可靠的一条。
    /// 只按第一条 TitleMatches 直接采信会把 (SLOWED) 匹配到原版、把同名翻唱匹配成原唱；
    /// 这里综合校验标题、版本修饰词、艺人重叠、时长与专辑匹配。
    /// </summary>
    internal static string? SelectBestCandidate(
        IReadOnlyList<SearchCandidate> candidates,
        string wantedTitle,
        string wantedArtist,
        string? wantedAlbum = null,
        TimeSpan? wantedDuration = null)
    {
        if (candidates.Count == 0 || string.IsNullOrWhiteSpace(wantedTitle)) return null;

        var normWantedTitle = Normalize(wantedTitle);
        var coreWantedTitle = Normalize(StripParensAndFeat(wantedTitle));
        if (normWantedTitle.Length == 0) return null;

        var wantedQualifiers = ExtractQualifiers(wantedTitle);
        var wantedArtists = SplitArtists(wantedArtist);
        var normWantedArtists = wantedArtists.Select(Normalize).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var normWantedAlbum = !string.IsNullOrWhiteSpace(wantedAlbum) ? Normalize(wantedAlbum) : "";
        var wantedMs = wantedDuration is { } d && d > TimeSpan.Zero ? d.TotalMilliseconds : 0.0;

        string? bestId = null;
        var bestScore = int.MinValue;

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var normCandTitle = Normalize(c.Name);
            if (normCandTitle.Length == 0) continue;

            // 1. 标题硬门禁
            var titleExact = string.Equals(normWantedTitle, normCandTitle, StringComparison.Ordinal);
            var titleCoreExact = !titleExact && coreWantedTitle.Length > 0
                && string.Equals(coreWantedTitle, Normalize(StripParensAndFeat(c.Name)), StringComparison.Ordinal);
            var titleContains = normWantedTitle.Contains(normCandTitle, StringComparison.Ordinal)
                || normCandTitle.Contains(normWantedTitle, StringComparison.Ordinal);
            if (!titleExact && !titleCoreExact && !titleContains) continue;

            var score = titleExact ? 1000 : (titleCoreExact ? 650 : 300);

            // 2. 艺人匹配：有期望艺人且候选带艺人列表时，零交集直接拒绝
            if (normWantedArtists.Count > 0 && c.Artists.Count > 0)
            {
                var normCandArtists = c.Artists.Select(Normalize).Where(x => x.Length > 0).ToList();
                var matchedCount = 0;
                foreach (var wa in normWantedArtists)
                {
                    if (normCandArtists.Any(ca => ArtistsOverlap(wa, ca))) matchedCount++;
                }

                if (matchedCount == 0) continue;

                score += matchedCount == normWantedArtists.Count ? 800 : 400 + (matchedCount * 80);
            }

            // 3. 版本修饰词一致性（Slowed / Sped Up / Live / Remix / Cover / Instrumental ...）
            var candQualifiers = ExtractQualifiers(c.Name);
            foreach (var q in wantedQualifiers)
            {
                score += candQualifiers.Contains(q) ? 700 : -950;
            }
            foreach (var q in candQualifiers)
            {
                if (!wantedQualifiers.Contains(q)) score -= 950;
            }

            // 4. 时长接近度（有效消除不同版本 / 串烧 / 电台剪辑的偏移）
            if (wantedMs > 0 && c.DurationMs > 0)
            {
                var diffMs = Math.Abs(c.DurationMs - wantedMs);
                score += diffMs switch
                {
                    < 1500 => 500,
                    < 4000 => 250,
                    < 10000 => 50,
                    > 30000 => -600,
                    _ => -100,
                };
            }

            // 5. 专辑一致加成
            if (normWantedAlbum.Length > 0 && !string.IsNullOrWhiteSpace(c.AlbumName))
            {
                var normCandAlbum = Normalize(c.AlbumName);
                if (normCandAlbum.Length > 0 &&
                    (normWantedAlbum.Contains(normCandAlbum, StringComparison.Ordinal)
                     || normCandAlbum.Contains(normWantedAlbum, StringComparison.Ordinal)))
                {
                    score += 300;
                }
            }

            // 同分保留搜排更靠前者
            score -= i * 2;

            // 要求起码是合理匹配（比如不能无端接受版本严重冲突的翻唱/Live）
            if (score <= 0) continue;

            if (score > bestScore)
            {
                bestScore = score;
                bestId = c.Id;
            }
        }

        return bestId;
    }

    private static bool ArtistsOverlap(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        if (Math.Min(a.Length, b.Length) < 2) return false;
        return a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal);
    }

    private static List<string> SplitArtists(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return [];
        var normalized = artist.Normalize(NormalizationForm.FormKC);
        return normalized
            .Split(['/', ',', '、', '&', ';', '；', '+', '×'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static readonly HashSet<string> SingleWordQualifiers = new(StringComparer.Ordinal)
    {
        "slowed", "spedup", "speedup", "nightcore", "reverb", "remix", "vip", "live",
        "cover", "inst", "instrumental", "offvocal", "karaoke", "acoustic", "unplugged",
        "acapella", "tvsize", "8d", "dj",
    };

    private static readonly string[] CjkQualifiers =
    [
        "纯音乐", "伴奏", "翻唱", "现场", "降速", "加速", "升调", "降调",
    ];

    internal static HashSet<string> ExtractQualifiers(string title)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(title)) return result;

        var k = ChineseText.ToSimplified(title.Normalize(NormalizationForm.FormKC)).ToLowerInvariant();
        foreach (var cq in CjkQualifiers)
        {
            if (k.Contains(cq, StringComparison.Ordinal)) result.Add(cq);
        }

        var tokens = new List<string>();
        var cur = new StringBuilder();
        foreach (var ch in k)
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                cur.Append(ch);
            }
            else if (cur.Length > 0)
            {
                tokens.Add(cur.ToString());
                cur.Clear();
            }
        }
        if (cur.Length > 0) tokens.Add(cur.ToString());

        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (SingleWordQualifiers.Contains(tok))
            {
                result.Add(tok);
            }

            if (i + 1 < tokens.Count)
            {
                var pair = tok + tokens[i + 1];
                if (SingleWordQualifiers.Contains(pair))
                {
                    result.Add(pair);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 拉一首歌的原文与译文。
    ///
    /// <c>tv=-1</c> 那个参数一直都在，只是以前没解析 <c>tlyric</c> —— 译文本来就在同一个响应里，
    /// 不需要任何翻译服务，也不多一次请求。
    /// </summary>
    private async Task<(string? Lyric, string? Translation)> FetchLyricAsync(string id)
    {
        var json = await GetStringResilientAsync($"{LyricApi}?id={id}&lv=1&kv=1&tv=-1").ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        EnsureApiSuccess(root);

        return (Read(root, "lrc"), Read(root, "tlyric"));

        static string? Read(JsonElement root, string field)
            => root.TryGetProperty(field, out var block)
            && block.ValueKind == JsonValueKind.Object
            && block.TryGetProperty("lyric", out var text)
            && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;
    }

    private static void EnsureApiSuccess(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("code", out var codeEl)
            && codeEl.ValueKind == JsonValueKind.Number
            && codeEl.TryGetInt32(out var code)
            && code != 200)
        {
            throw new HttpRequestException($"NetEase API returned code {code}");
        }
    }

    private async Task<string> GetStringResilientAsync(string url)
    {
        if (_customHttp is not null)
        {
            return await _customHttp.GetStringAsync(url).ConfigureAwait(false);
        }

        var useProxyFirst = _preferProxy;
        var primary = useProxyFirst ? _proxyHttp! : _directHttp!;
        var fallback = useProxyFirst ? _directHttp! : _proxyHttp!;

        try
        {
            return await primary.GetStringAsync(url).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // 若直连失败且没有可用系统代理，不必做重复回落；反之（如 proxy 挂了或直连被校园网挡）立刻切通道
            if (!useProxyFirst && !FastHttp.HasSystemProxyFor(new Uri(url)))
            {
                throw;
            }

            var result = await fallback.GetStringAsync(url).ConfigureAwait(false);
            _preferProxy = !useProxyFirst;
            return result;
        }
    }

    private async Task<byte[]> GetBytesResilientAsync(string url)
    {
        if (_customHttp is not null)
        {
            return await _customHttp.GetByteArrayAsync(url).ConfigureAwait(false);
        }

        var useProxyFirst = _preferProxy;
        var primary = useProxyFirst ? _proxyHttp! : _directHttp!;
        var fallback = useProxyFirst ? _directHttp! : _proxyHttp!;

        try
        {
            return await primary.GetByteArrayAsync(url).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (!useProxyFirst && !FastHttp.HasSystemProxyFor(new Uri(url)))
            {
                throw;
            }

            var result = await fallback.GetByteArrayAsync(url).ConfigureAwait(false);
            _preferProxy = !useProxyFirst;
            return result;
        }
    }

    /// <summary>
    /// 标题是否算对得上。搜索结果第一条经常是同名翻唱或 remix，
    /// 直接采信会给出完全不相干的词 —— 那比没有歌词更糟。
    /// </summary>
    internal static bool TitleMatches(string wanted, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;

        var a = Normalize(wanted);
        var b = Normalize(candidate);
        if (a.Length == 0 || b.Length == 0) return false;

        return a.Contains(b, StringComparison.Ordinal)
            || b.Contains(a, StringComparison.Ordinal);
    }

    /// <summary>
    /// 比对用的规范形式：FormKC 归一（合成 NFD 假名浊音、全角转半角）、去掉标点空白、转小写、统一到简体。
    ///
    /// 先 FormKC 是必要的：如「好きなのて\u3099。」在 NFD 下浊音记号不是 LetterOrDigit，
    /// 不先合成为「好きなので。」会被剥掉浊音导致平假名出错。
    /// </summary>
    internal static string Normalize(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var kc = value.Normalize(NormalizationForm.FormKC);
        var buffer = new char[kc.Length];
        var len = 0;

        foreach (var c in kc)
        {
            if (char.IsLetterOrDigit(c)) buffer[len++] = char.ToLowerInvariant(c);
        }

        return ChineseText.ToSimplified(new string(buffer, 0, len));
    }

    internal static string KeyOf(string title, string artist, string? genreTag)
        => ExtractNcmId(genreTag) is { } id ? $"ncm:{id}" : $"q:{title}\0{artist}";

    /// <summary>
    /// 获取当前曲目的网易云高清专辑封面图 URL。
    /// </summary>
    public Task<string?> FetchAlbumPicUrlAsync(
        string title, string artist, string? genreTag, string? album = null, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(title) && ExtractNcmId(genreTag) is null)
            return Task.FromResult<string?>(null);

        var key = KeyOf(title, artist, genreTag);
        lock (_gate)
        {
            if (_picCache.TryGetValue(key, out var cached)) return Task.FromResult(cached);
            if (_picInFlight.TryGetValue(key, out var inFlight)) return inFlight;

            var task = FetchAlbumPicUrlCoreAsync(key, title, artist, genreTag, album, duration);
            _picInFlight[key] = task;
            return task;
        }
    }

    private async Task<string?> FetchAlbumPicUrlCoreAsync(
        string key, string title, string artist, string? genreTag, string? album, TimeSpan? duration)
    {
        string? url = null;
        var transientError = false;

        try
        {
            var id = ExtractNcmId(genreTag)
                ?? await ResolveSearchIdAsync(title, artist, album, duration).ConfigureAwait(false);
            if (id is not null)
            {
                var json = await GetStringResilientAsync($"{SongDetailApi}/?id={id}&ids=[{id}]").ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                EnsureApiSuccess(doc.RootElement);
                if (doc.RootElement.TryGetProperty("songs", out var songs) &&
                    songs.ValueKind == JsonValueKind.Array &&
                    songs.GetArrayLength() > 0)
                {
                    var first = songs[0];
                    if (first.TryGetProperty("album", out var alObj) &&
                        alObj.TryGetProperty("picUrl", out var picUrlProp) &&
                        picUrlProp.ValueKind == JsonValueKind.String)
                    {
                        var rawUrl = picUrlProp.GetString();
                        if (!string.IsNullOrWhiteSpace(rawUrl))
                        {
                            url = rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                ? "https://" + rawUrl[7..]
                                : rawUrl;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            transientError = true;
            System.Diagnostics.Debug.WriteLine($"[lyrics] 获取封面 URL 网络失败: {ex.Message}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[lyrics] 获取封面 URL 失败: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (!transientError || url is not null)
                {
                    if (_picCache.Count > 200) _picCache.Clear();
                    _picCache[key] = url;
                }
                _picInFlight.Remove(key);
            }
        }

        return url;
    }

    /// <summary>
    /// 下载曲目的网易云高清专辑封面图字节。
    /// 自动追加 ?param=200y200 裁剪尺寸，耗费流量极小且极快。
    /// </summary>
    public Task<byte[]?> FetchAlbumArtworkBytesAsync(
        string title, string artist, string? genreTag, string? album = null, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(title) && ExtractNcmId(genreTag) is null)
            return Task.FromResult<byte[]?>(null);

        var key = KeyOf(title, artist, genreTag);
        lock (_gate)
        {
            if (_artInFlight.TryGetValue(key, out var inFlight)) return inFlight;

            var task = FetchAlbumArtworkBytesCoreAsync(key, title, artist, genreTag, album, duration);
            _artInFlight[key] = task;
            return task;
        }
    }

    private async Task<byte[]?> FetchAlbumArtworkBytesCoreAsync(
        string key, string title, string artist, string? genreTag, string? album, TimeSpan? duration)
    {
        try
        {
            var url = await FetchAlbumPicUrlAsync(title, artist, genreTag, album, duration).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(url)) return null;

            var smallUrl = url.Contains('?') ? $"{url}&param=200y200" : $"{url}?param=200y200";
            try
            {
                return await GetBytesResilientAsync(smallUrl).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    return await GetBytesResilientAsync(url).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[lyrics] 下载封面图片失败: {ex.Message}");
                    return null;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _artInFlight.Remove(key);
            }
        }
    }

    public void Dispose()
    {
        _customHttp?.Dispose();
        _directHttp?.Dispose();
        _proxyHttp?.Dispose();
    }
}
