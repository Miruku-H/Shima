using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shima.Core;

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
    private const string CloudSearchApi = "https://music.163.com/api/cloudsearch/pc";
    private const string SearchApi = "https://music.163.com/api/search/get";
    private const string LyricApi = "https://music.163.com/api/song/lyric";
    private const string SongDetailApi = "https://music.163.com/api/song/detail";
    private const string LrclibGetApi = "https://lrclib.net/api/get";

    private const string NetEaseUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Shima";
    private const string NetEaseReferer = "https://music.163.com";
    private const string ExternalUserAgent = "Shima/1.3 (https://github.com/Miruku-H/Shima)";

    /// <summary>AMLL TTML 社区精校逐字词库镜像（按国内友好度排序，每节点短超时 1.5s）。</summary>
    private static readonly string[] AmllTtmlMirrors =
    [
        "https://amll-ttml-db.gbclstudio.cn/ncm-lyrics/{0}.ttml",
        "https://cdn.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/ncm-lyrics/{0}.ttml",
        "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/main/ncm-lyrics/{0}.ttml",
    ];

    private static readonly TimeSpan AmllMirrorTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan LrclibTimeout = TimeSpan.FromSeconds(5);
    private const int MaxAmllNotFoundCache = 500;
    private const double LrclibMaxDurationDiffSec = 3.0;
    private const long LrclibDefaultRetryAfterMs = 30_000;
    private const long LrclibMinRetryAfterMs = 1_000;
    private const long LrclibMaxRetryAfterMs = 600_000;

    /// <summary>InfLink 塞在 Genre 里的前缀。</summary>
    private const string NcmPrefix = "NCM-";

    private readonly HttpClient? _customHttp;
    private HttpClient? _directHttp;
    private HttpClient? _proxyHttp;
    private HttpClient? _externalProxyHttp;
    private HttpClient? _externalDirectHttp;
    private bool _disposed;
    private int _createdClientCount;
    private volatile bool _preferProxy;
    private volatile bool _enableAmllTtml = true;
    private volatile bool _enableLrclib = true;

    /// <summary>已解析的歌词与主源类型，按曲目键 + 路由开关缓存。null 值也缓存 —— 表示"查过了，没有"，别反复请求。</summary>
    private readonly Dictionary<string, (LyricLine[]? Lines, LyricSourceKind Source)> _cache = [];

    /// <summary>AMLL 明确返回 404 的网易云曲目 ID 负缓存（有界 FIFO，上限 500），避免反复探测不存在的 TTML。</summary>
    private readonly HashSet<string> _amllNotFound = new(StringComparer.Ordinal);
    private readonly Queue<string> _amllNotFoundOrder = new();

    /// <summary>LRCLIB 收到 429/503 Retry-After 后的服务级冷却截止时间戳（Environment.TickCount64）。</summary>
    private long _lrclibCooldownUntilMs;

    /// <summary>网易云接口收到 -460 限流后的主机级冷却截止时间戳（Environment.TickCount64）与连续限流次数。</summary>
    private long _netEaseCooldownUntilMs;
    private int _netEaseRateLimitFailures;

    /// <summary>当前活跃曲目的歌词拉取取消源；切歌或会话分离时由调用方取消在途请求，避免旧歌继续占带宽/触发限流。</summary>
    private CancellationTokenSource? _activeLyricCts;

    /// <summary>服务生命周期取消源（仅在 Dispose 时取消），供跨调用共享的 _idInFlight 搜索任务使用，避免单个调用方取消波及其他等待者。</summary>
    private readonly CancellationTokenSource _disposeCts = new();

    private sealed class NetEaseRateLimitException(int code)
        : HttpRequestException($"NetEase API rate limited (code {code})")
    {
        public int Code { get; } = code;
    }

    /// <summary>缓存代数，调用 <see cref="ClearLyricCache"/> 时递增，防止清空前在途请求回写陈旧条目。</summary>
    private int _cacheGeneration;

    /// <summary>歌曲搜索 ID 缓存，避免同一首歌同时拉歌词和拉封面时重复搜索。</summary>
    private readonly Dictionary<string, string?> _idCache = [];

    /// <summary>歌曲封面 URL 缓存。</summary>
    private readonly Dictionary<string, string?> _picCache = [];

    /// <summary>正在飞的请求（按曲目键记录当前活跃的取消令牌），避免同一首歌被并发拉多次，同时允许取消后的旧请求立即被新请求接替。</summary>
    private readonly Dictionary<string, CancellationToken> _inFlight = [];
    private readonly Dictionary<string, Task<string?>> _idInFlight = [];
    private readonly Dictionary<string, Task<string?>> _picInFlight = [];
    private readonly Dictionary<string, Task<byte[]?>> _artInFlight = [];

    /// <summary>
    /// 瞬态失败（网络错误/超时/-460 限流）的负缓存：key → (连续失败次数, 下次允许请求的 TickCount64)。
    /// 不写入正式缓存以免固化为空，但在退避期内不再发请求 —— 否则 TryGet 每 110ms 就会重新拉一次。
    /// 成功（或得到确定结果）后清除。
    /// </summary>
    private readonly Dictionary<string, (int Failures, long RetryAtMs)> _lyricBackoff = [];
    private readonly Dictionary<string, (int Failures, long RetryAtMs)> _idBackoff = [];
    private readonly Dictionary<string, (int Failures, long RetryAtMs)> _picBackoff = [];
    private readonly Dictionary<string, (int Failures, long RetryAtMs)> _artBackoff = [];

    /// <summary>
    /// 指数退避阶梯（毫秒）。首档取 1s 而非 5s：既消除 110ms 级的紧密重试，
    /// 又让一次偶发 -460 能较快恢复（探针 RunThrottleAndDedupTestsAsync 要求 2.5s 内重试成功）。
    /// </summary>
    private static readonly int[] BackoffStepsMs = [1_000, 5_000, 15_000, 60_000, 300_000];

    /// <summary>远程封面下载上限，防止异常/恶意响应撑爆内存或喂给 WIC 超大图。</summary>
    private const long MaxArtworkBytes = 4 * 1024 * 1024;

    /// <summary>歌词与搜索 JSON 文本响应上限（2 MB），防止压缩炸弹或无界响应撑爆内存。</summary>
    private const int MaxTextResponseBytes = FastHttp.DefaultMaxResponseBytes;

    /// <summary>封面图只允许来自网易云图床（p1/p2/p3/p4.music.126.net 等）。</summary>
    private const string ArtworkHostSuffix = ".music.126.net";

    private readonly object _gate = new();

    private string _lastError = "-";
    private int _cacheHits;
    private int _fetches;
    private int _misses;

    public LyricsService()
    {
        // 所有 HttpClient 按需惰性创建（复用 FastHttp 的进程级直连/代理 SocketsHttpHandler），
        // 避免构造阶段或从未触发回落通道时预分配 4 组连接池与 TLS 缓存。
    }

    internal LyricsService(HttpMessageHandler handler, bool disposeHandler = false)
    {
        _customHttp = new HttpClient(handler, disposeHandler) { Timeout = TimeSpan.FromSeconds(8) };
    }

    internal int CreatedClientCountForTest => Volatile.Read(ref _createdClientCount);

    internal HttpClient GetDirectHttpForTest() => GetDirectHttp();
    internal HttpClient GetProxyHttpForTest() => GetProxyHttp();

    private HttpClient GetDirectHttp()
        => GetOrCreateClient(ref _directHttp, TimeSpan.FromSeconds(5), bypassProxy: true, netEaseHeaders: true);

    private HttpClient GetProxyHttp()
        => GetOrCreateClient(ref _proxyHttp, TimeSpan.FromSeconds(6), bypassProxy: false, netEaseHeaders: true);

    private HttpClient GetExternalProxyHttp()
        => GetOrCreateClient(ref _externalProxyHttp, TimeSpan.FromSeconds(5), bypassProxy: false, netEaseHeaders: false);

    private HttpClient GetExternalDirectHttp()
        => GetOrCreateClient(ref _externalDirectHttp, TimeSpan.FromSeconds(5), bypassProxy: true, netEaseHeaders: false);

    private HttpClient GetOrCreateClient(ref HttpClient? slot, TimeSpan timeout, bool bypassProxy, bool netEaseHeaders)
    {
        var existing = Volatile.Read(ref slot);
        if (existing is not null)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
            return existing;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (slot is not null) return slot;
            var client = FastHttp.CreateClient(timeout, bypassProxy);
            if (netEaseHeaders) ConfigureNetEaseHeaders(client);
            Volatile.Write(ref slot, client);
            Interlocked.Increment(ref _createdClientCount);
            return client;
        }
    }

    private static HttpClient ConfigureNetEaseHeaders(HttpClient client)
    {
        // 不带 Referer 时接口会返回 -460「网络太拥挤」
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", NetEaseUserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", NetEaseReferer);
        return client;
    }

    /// <summary>是否启用 AMLL TTML 社区精校逐字词库（仅网易云精确 ID 生效）。</summary>
    public bool EnableAmllTtml
    {
        get => _enableAmllTtml;
        set => _enableAmllTtml = value;
    }

    /// <summary>是否启用 LRCLIB 开源时长校核词库（非网易云优先 + 网易云无词兜底）。</summary>
    public bool EnableLrclib
    {
        get => _enableLrclib;
        set => _enableLrclib = value;
    }

    /// <summary>清空歌词缓存、退避表与 AMLL 404 负缓存，使运行期切换歌词源立即生效。</summary>
    public void ClearLyricCache()
    {
        CancellationTokenSource? oldCts;
        lock (_gate)
        {
            _cache.Clear();
            _lyricBackoff.Clear();
            _amllNotFound.Clear();
            _amllNotFoundOrder.Clear();
            Volatile.Write(ref _netEaseCooldownUntilMs, 0);
            _netEaseRateLimitFailures = 0;
            _cacheGeneration++;
            oldCts = _activeLyricCts;
            _activeLyricCts = null;
        }
        DisposeCts(oldCts);
    }

    /// <summary>
    /// 取消当前仍在途的歌词网络拉取（由播放器在明确切歌或会话分离时调用）。
    /// 不污染正式缓存与退避状态；独立并发调用者（如多版本测试）不被打断。
    /// </summary>
    public void CancelPendingLyricFetches()
    {
        CancellationTokenSource? oldCts;
        lock (_gate)
        {
            oldCts = _activeLyricCts;
            _activeLyricCts = null;
        }
        DisposeCts(oldCts);
    }

    private static void DisposeCts(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch (Exception ex) { Diag.RecordSwallowed("LyricsService", ex); }
        try { cts.Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("LyricsService", ex); }
    }

    /// <summary>判断标题是否为空、已知占位符或非曲目路径/URL，避免把无效会话标题外发到歌词/封面接口。</summary>
    internal static bool IsPlaceholderOrUnsearchableTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        var trimmed = title.Trim();
        if (string.Equals(trimmed, Loc.Island.UnknownTrack, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "未知曲目", StringComparison.Ordinal)
            || string.Equals(trimmed, "Unknown Track", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (trimmed.Length >= 3 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
        {
            return true;
        }
        return false;
    }

    internal bool IsNetEaseCoolingDown => Environment.TickCount64 < Volatile.Read(ref _netEaseCooldownUntilMs);

    private void RegisterNetEaseRateLimit()
    {
        lock (_gate)
        {
            _netEaseRateLimitFailures++;
            var delay = BackoffStepsMs[Math.Min(_netEaseRateLimitFailures, BackoffStepsMs.Length) - 1];
            var until = Environment.TickCount64 + delay;
            if (until > _netEaseCooldownUntilMs)
                Volatile.Write(ref _netEaseCooldownUntilMs, until);
        }
    }

    private void ResetNetEaseRateLimit()
    {
        if (Volatile.Read(ref _netEaseCooldownUntilMs) == 0 && _netEaseRateLimitFailures == 0) return;
        lock (_gate)
        {
            _netEaseRateLimitFailures = 0;
            Volatile.Write(ref _netEaseCooldownUntilMs, 0);
        }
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
        => TryGetWithSource(
            title,
            artist,
            genreTag,
            sourceAppId: null,
            wantTranslation: true,
            out lines,
            out _,
            onReady,
            album,
            duration);

    /// <summary>
    /// 多源单一主轴取歌词（非阻塞）。命中缓存时同步返回歌词及主源类型，
    /// 未命中则返回 false 并在后台按播放器来源与配置优先级拉取，就绪后触发 <paramref name="onReady"/>。
    /// </summary>
    public bool TryGetWithSource(
        string title,
        string artist,
        string? genreTag,
        string? sourceAppId,
        bool wantTranslation,
        out LyricLine[]? lines,
        out LyricSourceKind source,
        Action? onReady = null,
        string? album = null,
        TimeSpan? duration = null)
    {
        lines = null;
        source = LyricSourceKind.None;

        if (IsPlaceholderOrUnsearchableTitle(title) && ExtractNcmId(genreTag) is null)
        {
            return true;   // 没有有效曲目信息或属于占位符，不外发网络请求
        }

        var isNetEase = IsNetEaseSource(sourceAppId, genreTag);
        var useAmll = _enableAmllTtml;
        var useLrclib = _enableLrclib;
        var key = BuildLyricCacheKey(title, artist, genreTag, album, duration, isNetEase, wantTranslation, useAmll, useLrclib);

        int generation;
        CancellationToken fetchCt;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var cached))
            {
                lines = cached.Lines;
                source = cached.Source;
                Interlocked.Increment(ref _cacheHits);
                return true;
            }

            // 瞬态失败退避期内：仍视为"还没拿到"，但不发请求
            if (IsBackingOffLocked(_lyricBackoff, key)) return false;

            if (_inFlight.TryGetValue(key, out var existingCt) && !existingCt.IsCancellationRequested)
                return false;   // 已经在拉且未被取消
            generation = _cacheGeneration;
            _activeLyricCts ??= new CancellationTokenSource();
            fetchCt = _activeLyricCts.Token;
            _inFlight[key] = fetchCt;
        }

        _ = FetchAsync(
            key,
            generation,
            title,
            artist,
            genreTag,
            album,
            duration,
            isNetEase,
            wantTranslation,
            useAmll,
            useLrclib,
            onReady,
            fetchCt);
        return false;
    }

    internal static bool IsNetEaseSource(string? sourceAppId, string? genreTag)
    {
        if (ExtractNcmId(genreTag) is not null) return true;
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
        return sourceAppId.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase)
            || sourceAppId.Contains("netease", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildLyricCacheKey(
        string title,
        string artist,
        string? genreTag,
        string? album,
        TimeSpan? duration,
        bool isNetEase,
        bool wantTranslation,
        bool useAmll,
        bool useLrclib)
    {
        var baseKey = KeyOf(title, artist, genreTag, album, duration);
        return $"{baseKey}\x1f{(isNetEase ? '1' : '0')}{(wantTranslation ? '1' : '0')}{(useAmll ? '1' : '0')}{(useLrclib ? '1' : '0')}";
    }

    private async Task FetchAsync(
        string key,
        int generation,
        string title,
        string artist,
        string? genreTag,
        string? album,
        TimeSpan? duration,
        bool isNetEase,
        bool wantTranslation,
        bool useAmll,
        bool useLrclib,
        Action? onReady,
        CancellationToken cancellationToken)
    {
        LyricLine[]? parsed = null;
        var source = LyricSourceKind.None;
        var transientError = false;
        var canceledByTrackSwitch = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _fetches);

            if (isNetEase)
            {
                var exactNcmId = ExtractNcmId(genreTag);
                var netEaseTransient = false;

                // 1. 网易云精确曲号优先尝试 AMLL TTML 精校逐字词库
                if (exactNcmId is not null && useAmll)
                {
                    var ttmlLines = await FetchAmllTtmlAsync(exactNcmId, cancellationToken).ConfigureAwait(false);
                    if (ttmlLines is { Length: > 0 })
                    {
                        parsed = ttmlLines;
                        source = LyricSourceKind.AmllTtml;
                    }
                }

                // 2. 网易云主源（yrc > lrc）；主机级 -460 冷却时直接短路并允许继续回退 LRCLIB
                var netEaseConfirmedInstrumental = false;
                var netEaseCreditsOnly = false;
                var lrclibConfirmedInstrumental = false;
                if (parsed is null)
                {
                    try
                    {
                        var ncmId = exactNcmId
                            ?? await ResolveSearchIdAsync(title, artist, album, duration, cancellationToken).ConfigureAwait(false);
                        if (ncmId is not null)
                        {
                            (parsed, source, netEaseConfirmedInstrumental, netEaseCreditsOnly) =
                                await FetchNetEaseLyricsAsync(ncmId, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
                    {
                        if (ex is not OperationCanceledException) Diag.RecordSwallowed("LyricsService", ex);
                        netEaseTransient = true;
                        Volatile.Write(ref _lastError, ex.GetType().Name);
                    }
                }

                // 3. 网易云无词、仅制作人行或限流冷却时回退 LRCLIB（优先采纳 LRCLIB 真实人声歌词，防新歌误判纯音乐）
                if (parsed is null && !netEaseConfirmedInstrumental && useLrclib)
                {
                    var (lrclibLines, lrclibTransient, lrclibInst) = await FetchLrclibAsync(title, artist, album, duration, cancellationToken)
                        .ConfigureAwait(false);
                    if (lrclibLines is { Length: > 0 })
                    {
                        parsed = lrclibLines;
                        source = LyricSourceKind.Lrclib;
                    }
                    else
                    {
                        if (lrclibInst) lrclibConfirmedInstrumental = true;
                        if (lrclibTransient) transientError = true;
                    }
                }

                if (parsed is null && netEaseTransient)
                {
                    transientError = true;
                }

                // 4. 无标签纯音乐识别兜底（网络错误时绝不误判）：
                // 命中网易云 pureMusic/nolyric、网易云仅制作人行且无其他源人声、LRCLIB instrumental:true 或曲名显式标注纯音乐/伴奏
                if (parsed is null && !transientError
                    && (netEaseConfirmedInstrumental
                        || lrclibConfirmedInstrumental
                        || netEaseCreditsOnly
                        || Lyrics.HasExplicitInstrumentalTitle(title)))
                {
                    parsed = Lyrics.CreateSyntheticInstrumentalLines();
                    source = netEaseConfirmedInstrumental || netEaseCreditsOnly
                        ? LyricSourceKind.NetEaseLrc
                        : lrclibConfirmedInstrumental
                            ? LyricSourceKind.Lrclib
                            : LyricSourceKind.None;
                }
            }
            else
            {
                var lrclibTransient = false;
                var lrclibConfirmedInstrumental = false;
                var netEaseConfirmedInstrumental = false;
                var netEaseCreditsOnly = false;

                // 1. 非网易云播放器优先尝试 LRCLIB 时长校核主源
                if (useLrclib)
                {
                    (var lrclibLines, lrclibTransient, lrclibConfirmedInstrumental) =
                        await FetchLrclibAsync(title, artist, album, duration, cancellationToken).ConfigureAwait(false);
                    if (lrclibLines is { Length: > 0 })
                    {
                        parsed = lrclibLines;
                        source = LyricSourceKind.Lrclib;

                        // 外语歌需要译文、或日语歌缺少音标/罗马音时，用 MAD 门禁安全补全网易云译文/音标（绝不改动主时间轴）
                        var needTranslation = wantTranslation
                            && !HasAnyTranslation(lrclibLines)
                            && !LooksLikelyChinese(lrclibLines);
                        var needPhonetic = !HasAnyPhonetic(lrclibLines)
                            && LooksLikelyJapanese(lrclibLines);

                        if ((needTranslation || needPhonetic) && !IsNetEaseCoolingDown)
                        {
                            try
                            {
                                var ncmId = await ResolveSearchIdAsync(title, artist, album, duration, cancellationToken)
                                    .ConfigureAwait(false);
                                if (ncmId is not null)
                                {
                                    var (ncmLines, _, _, _) = await FetchNetEaseLyricsAsync(ncmId, cancellationToken).ConfigureAwait(false);
                                    if (ncmLines is { Length: > 0 }
                                        && ((needTranslation && HasAnyTranslation(ncmLines))
                                            || (needPhonetic && HasAnyPhonetic(ncmLines))))
                                    {
                                        var aligned = Lyrics.AttachAlignedTranslationsDetailed(
                                            lrclibLines,
                                            ncmLines,
                                            out var alignOutcome,
                                            attachTranslations: needTranslation,
                                            attachPhonetics: needPhonetic || wantTranslation);
                                        if (alignOutcome == Lyrics.TranslationAlignmentOutcome.Attached)
                                        {
                                            parsed = aligned;
                                            if (HasAnyTranslation(aligned))
                                                source = LyricSourceKind.LrclibWithNetEaseTranslation;
                                        }
                                    }
                                }
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                Diag.RecordSwallowed("LyricsService", ex);
                                // 译文/音标补全失败不影响已拿到的 LRCLIB 主时间轴
                            }
                        }
                    }
                }

                // 2. 回退到网易云时长校核搜索（yrc > lrc）；LRCLIB 已明确确认 instrumental:true 时不再拿人声搜索覆盖
                if (parsed is null && !lrclibConfirmedInstrumental)
                {
                    try
                    {
                        var ncmId = await ResolveSearchIdAsync(title, artist, album, duration, cancellationToken).ConfigureAwait(false);
                        if (ncmId is not null)
                        {
                            (parsed, source, netEaseConfirmedInstrumental, netEaseCreditsOnly) =
                                await FetchNetEaseLyricsAsync(ncmId, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
                    {
                        if (ex is not OperationCanceledException) Diag.RecordSwallowed("LyricsService", ex);
                        transientError = true;
                        Volatile.Write(ref _lastError, ex.GetType().Name);
                    }

                    if (parsed is null && lrclibTransient)
                    {
                        transientError = true;
                    }
                }

                // 3. 无标签纯音乐识别兜底（非网易云路径同样覆盖 LRCLIB instrumental:true、网易云 pureMusic/nolyric/仅制作人行与曲名标识）
                if (parsed is null && !transientError
                    && (lrclibConfirmedInstrumental
                        || netEaseConfirmedInstrumental
                        || netEaseCreditsOnly
                        || Lyrics.HasExplicitInstrumentalTitle(title)))
                {
                    parsed = Lyrics.CreateSyntheticInstrumentalLines();
                    source = lrclibConfirmedInstrumental
                        ? LyricSourceKind.Lrclib
                        : netEaseConfirmedInstrumental || netEaseCreditsOnly
                            ? LyricSourceKind.NetEaseLrc
                            : LyricSourceKind.None;
                }
            }

            if (parsed is null) Interlocked.Increment(ref _misses);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            canceledByTrackSwitch = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            if (ex is not OperationCanceledException) Diag.RecordSwallowed("LyricsService", ex);
            transientError = true;
            Volatile.Write(ref _lastError, ex.GetType().Name);
            Interlocked.Increment(ref _misses);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("LyricsService", ex);
            Volatile.Write(ref _lastError, ex.GetType().Name);
            Interlocked.Increment(ref _misses);
        }
        finally
        {
            lock (_gate)
            {
                if (!canceledByTrackSwitch && generation == _cacheGeneration)
                {
                    // 仅在非瞬态网络/超时/限流错误（或已成功拿到歌词）时写入缓存，
                    // 避免一次短暂超时或 -460 限流把整首歌永久缓存为 null。
                    if (!transientError || parsed is not null)
                    {
                        if (_cache.Count > 200) _cache.Clear();
                        _cache[key] = (parsed, parsed is not null ? source : LyricSourceKind.None);
                        _lyricBackoff.Remove(key);
                    }
                    else
                    {
                        RegisterTransientFailureLocked(_lyricBackoff, key);
                    }
                }

                if (_inFlight.TryGetValue(key, out var activeCt) && activeCt == cancellationToken)
                {
                    _inFlight.Remove(key);
                }
            }

            if (!canceledByTrackSwitch)
            {
                try { onReady?.Invoke(); } catch (Exception ex) { Diag.RecordSwallowed("LyricsService", ex); }
            }
        }
    }

    internal async Task<(LyricLine[]? Lines, LyricSourceKind Source, bool ConfirmedInstrumental, bool CreditsOnlyCandidate)> FetchNetEaseLyricsAsync(
        string ncmId, CancellationToken cancellationToken = default)
    {
        var (yrc, ytlrc, lrc, tlyric, romalrc, yromalrc, pureMusic, noLyric, uncollected) =
            await FetchLyricAsync(ncmId, cancellationToken).ConfigureAwait(false);
        var parsedYrc = Lyrics.ParseYrcAligned(yrc, ytlrc, lrc, tlyric, yromalrc, romalrc);
        if (Array.Exists(parsedYrc, static l => l.Text.Length > 0))
        {
            return (parsedYrc, LyricSourceKind.NetEaseYrc, false, false);
        }

        var parsedLrc = Lyrics.Parse(lrc, tlyric, romalrc);
        if (parsedLrc.Length > 0)
        {
            return (parsedLrc, LyricSourceKind.NetEaseLrc, false, false);
        }

        if (pureMusic || noLyric)
        {
            return (null, LyricSourceKind.None, true, false);
        }

        var creditsOnly = !uncollected && (Lyrics.HasCreditsOnlyLyrics(lrc) || Lyrics.HasCreditsOnlyLyrics(yrc));
        return (null, LyricSourceKind.None, false, creditsOnly);
    }

    private async Task<LyricLine[]?> FetchAmllTtmlAsync(string ncmId, CancellationToken cancellationToken = default)
    {
        var validId = ValidateNetEaseTrackId(ncmId);
        if (validId is null) return null;

        lock (_gate)
        {
            if (_amllNotFound.Contains(validId)) return null;
        }

        foreach (var mirrorTemplate in AmllTtmlMirrors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = string.Format(CultureInfo.InvariantCulture, mirrorTemplate, validId);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(AmllMirrorTimeout);

            try
            {
                using var response = await SendExternalGetAsync(url, cts.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    RecordAmllNotFound(validId);
                    return null;
                }

                if (!response.IsSuccessStatusCode) continue;

                var xml = await FastHttp.ReadStringCappedAsync(response, MaxTextResponseBytes, cts.Token).ConfigureAwait(false);
                if (xml is null) continue;

                var lines = Lyrics.ParseTtml(xml);
                if (lines.Length > 0) return lines;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("LyricsService", ex);
                // 单镜像超时或异常：静默切换下一镜像，绝不拖慢播放
            }
        }

        return null;
    }

    private void RecordAmllNotFound(string ncmId)
    {
        lock (_gate)
        {
            if (!_amllNotFound.Add(ncmId)) return;
            _amllNotFoundOrder.Enqueue(ncmId);
            while (_amllNotFound.Count > MaxAmllNotFoundCache && _amllNotFoundOrder.TryDequeue(out var oldest))
            {
                _amllNotFound.Remove(oldest);
            }
        }
    }

    private async Task<(LyricLine[]? Lines, bool TransientError, bool ConfirmedInstrumental)> FetchLrclibAsync(
        string title,
        string artist,
        string? album,
        TimeSpan? duration,
        CancellationToken cancellationToken = default)
    {
        if (IsPlaceholderOrUnsearchableTitle(title)) return (null, false, false);
        cancellationToken.ThrowIfCancellationRequested();

        if (Environment.TickCount64 < Volatile.Read(ref _lrclibCooldownUntilMs))
        {
            return (null, true, false);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(LrclibTimeout);

        var hasAlbum = !string.IsNullOrWhiteSpace(album);
        var hasPositiveDuration = duration is { } d && d > TimeSpan.Zero;

        var first = await FetchLrclibOnceAsync(title, artist, album, duration, cts.Token, cancellationToken)
            .ConfigureAwait(false);

        if (first.Lines is { Length: > 0 }
            || first.TransientError
            || first.ConfirmedInstrumental
            || !first.RetryableMiss
            || !hasAlbum
            || !hasPositiveDuration)
        {
            return (first.Lines, first.TransientError, first.ConfirmedInstrumental);
        }

        // Apple Music 等播放器会上报译名专辑（如 "Crazy for you"）或 "- Single"/"- EP" 后缀，
        // 导致带 album_name 的请求返回 404 或无同步歌词；在已知正时长（严格 ±3s 锁）的前提下，
        // 共享剩余超时重试一次不带 album_name 的请求。
        var retry = await FetchLrclibOnceAsync(title, artist, album: null, duration, cts.Token, cancellationToken)
            .ConfigureAwait(false);
        return (retry.Lines, retry.TransientError, retry.ConfirmedInstrumental);
    }

    private async Task<(LyricLine[]? Lines, bool TransientError, bool ConfirmedInstrumental, bool RetryableMiss)> FetchLrclibOnceAsync(
        string title,
        string artist,
        string? album,
        TimeSpan? duration,
        CancellationToken effectiveCt,
        CancellationToken callerCt)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _lrclibCooldownUntilMs))
        {
            return (null, true, false, false);
        }

        var url = new StringBuilder(LrclibGetApi);
        url.Append("?track_name=").Append(Uri.EscapeDataString(title.Trim()));
        url.Append("&artist_name=").Append(Uri.EscapeDataString((artist ?? "").Trim()));
        if (!string.IsNullOrWhiteSpace(album))
        {
            url.Append("&album_name=").Append(Uri.EscapeDataString(album.Trim()));
        }
        if (duration is { } d && d > TimeSpan.Zero)
        {
            url.Append("&duration=").Append((long)Math.Round(d.TotalSeconds));
        }

        try
        {
            using var response = await SendExternalGetAsync(url.ToString(), effectiveCt).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                ApplyLrclibCooldown(response);
                return (null, true, false, false);
            }

            if (response.StatusCode == HttpStatusCode.RequestTimeout)
            {
                return (null, true, false, false);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (null, false, false, true);
            }

            var statusCode = (int)response.StatusCode;
            if (statusCode is >= 400 and < 500)
            {
                return (null, false, false, false);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, true, false, false);
            }

            var body = await FastHttp.ReadStringCappedAsync(response, MaxTextResponseBytes, effectiveCt).ConfigureAwait(false);
            if (body is null)
            {
                return (null, true, false, false);
            }
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, true, false, false);

            if (duration is { } playingDur && playingDur > TimeSpan.Zero)
            {
                if (!root.TryGetProperty("duration", out var durEl)
                    || durEl.ValueKind != JsonValueKind.Number
                    || !durEl.TryGetDouble(out var respDurSec)
                    || !double.IsFinite(respDurSec)
                    || respDurSec <= 0
                    || Math.Abs(respDurSec - playingDur.TotalSeconds) > LrclibMaxDurationDiffSec)
                {
                    return (null, false, false, true);
                }
            }

            if (root.TryGetProperty("instrumental", out var instEl) && instEl.ValueKind == JsonValueKind.True)
            {
                return (null, false, true, false);
            }

            if (!root.TryGetProperty("syncedLyrics", out var syncedEl) || syncedEl.ValueKind != JsonValueKind.String)
            {
                return (null, false, false, true);
            }

            var synced = syncedEl.GetString();
            if (string.IsNullOrWhiteSpace(synced)) return (null, false, false, true);

            var parsed = Lyrics.Parse(synced);
            return parsed.Length > 0 ? (parsed, false, false, false) : (null, false, false, true);
        }
        catch (OperationCanceledException) when (callerCt.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (ex is not OperationCanceledException) Diag.RecordSwallowed("LyricsService", ex);
            return (null, true, false, false);
        }
    }

    private void ApplyLrclibCooldown(HttpResponseMessage response)
    {
        var delayMs = LrclibDefaultRetryAfterMs;
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            var clampedMs = Math.Clamp(delta.TotalMilliseconds, LrclibMinRetryAfterMs, LrclibMaxRetryAfterMs);
            delayMs = (long)Math.Ceiling(clampedMs);
        }
        else if (retryAfter?.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                var clampedMs = Math.Clamp(remaining.TotalMilliseconds, LrclibMinRetryAfterMs, LrclibMaxRetryAfterMs);
                delayMs = (long)Math.Ceiling(clampedMs);
            }
        }

        delayMs = Math.Clamp(delayMs, LrclibMinRetryAfterMs, LrclibMaxRetryAfterMs);
        var until = Environment.TickCount64 + delayMs;
        lock (_gate)
        {
            if (until > _lrclibCooldownUntilMs)
            {
                Volatile.Write(ref _lrclibCooldownUntilMs, until);
            }
        }
    }

    private async Task<HttpResponseMessage> SendExternalGetAsync(string url, CancellationToken cancellationToken)
    {
        if (_customHttp is not null)
        {
            using var req = CreateExternalGetRequest(url);
            return await _customHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            using var req = CreateExternalGetRequest(url);
            return await GetExternalProxyHttp().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException) when (FastHttp.HasSystemProxyFor(new Uri(url)))
        {
            using var fallbackReq = CreateExternalGetRequest(url);
            return await GetExternalDirectHttp().SendAsync(fallbackReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static HttpRequestMessage CreateExternalGetRequest(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", ExternalUserAgent);
        return req;
    }

    private static bool HasAnyTranslation(LyricLine[] lines)
        => Array.Exists(lines, static l => !string.IsNullOrWhiteSpace(l.Translation));

    private static bool HasAnyPhonetic(LyricLine[] lines)
        => Array.Exists(lines, static l => !string.IsNullOrWhiteSpace(l.Phonetic));

    internal static bool LooksLikelyJapanese(LyricLine[] lines)
    {
        int kana = 0, hangul = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            foreach (var c in line.Text)
            {
                if ((c is >= '\u3041' and <= '\u3096') || (c is >= '\u30A1' and <= '\u30FA'))
                {
                    kana++;
                }
                else if ((c is >= '\uAC00' and <= '\uD7AF')
                    || (c is >= '\u1100' and <= '\u11FF')
                    || (c is >= '\u3130' and <= '\u318F'))
                {
                    hangul++;
                }
            }
        }

        return kana >= 3 && kana > hangul;
    }

    internal static bool LooksLikelyChinese(LyricLine[] lines)
    {
        int han = 0, kanaOrHangul = 0, otherLetters = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            foreach (var c in line.Text)
            {
                if ((c is >= '\u4E00' and <= '\u9FFF')
                    || (c is >= '\u3400' and <= '\u4DBF')
                    || (c is >= '\uF900' and <= '\uFAFF'))
                {
                    han++;
                }
                else if ((c is >= '\u3040' and <= '\u30FF')
                    || (c is >= '\uAC00' and <= '\uD7AF')
                    || (c is >= '\u1100' and <= '\u11FF')
                    || (c is >= '\u3130' and <= '\u318F'))
                {
                    kanaOrHangul++;
                }
                else if (char.IsLetter(c))
                {
                    otherLetters++;
                }
            }
        }

        if (han == 0) return false;
        if (kanaOrHangul >= 3) return false;
        return han >= otherLetters;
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

    private Task<string?> ResolveSearchIdAsync(
        string title, string artist, string? album, TimeSpan? duration, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        var searchKey = KeyOf(title, artist, null, album, duration);
        TaskCompletionSource<string?> tcs;
        CancellationToken sharedCt;
        lock (_gate)
        {
            if (_disposed)
                return Task.FromException<string?>(new ObjectDisposedException(nameof(LyricsService)));
            if (_idCache.TryGetValue(searchKey, out var cached)) return Task.FromResult(cached);
            if (_idInFlight.TryGetValue(searchKey, out var inFlight))
                return cancellationToken.CanBeCanceled ? inFlight.WaitAsync(cancellationToken) : inFlight;

            // 主机级 -460 冷却或单曲退避期内直接按瞬态失败上抛，不向网易云发新请求
            if (IsNetEaseCoolingDown)
                return Task.FromException<string?>(new NetEaseRateLimitException(-460));
            if (IsBackingOffLocked(_idBackoff, searchKey))
                return Task.FromException<string?>(new HttpRequestException("search id lookup backing off"));

            // 先登记占位再启动：避免工作同步完成、finally 先 Remove 后才登记导致的永久陈旧条目。
            // 共享搜索任务仅受服务生命周期取消，各调用方各自通过 WaitAsync(cancellationToken) 独立取消。
            tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idInFlight[searchKey] = tcs.Task;
            sharedCt = _disposeCts.Token;
        }

        _ = RunInFlightAsync(_idInFlight, searchKey, tcs,
            () => ResolveSearchIdCoreAsync(searchKey, title, artist, album, duration, sharedCt));
        return cancellationToken.CanBeCanceled ? tcs.Task.WaitAsync(cancellationToken) : tcs.Task;
    }

    /// <summary>
    /// 执行去重请求：完成后先按"键 + 任务实例"移除占位，再把结果/异常转交给占位任务。
    /// </summary>
    private async Task RunInFlightAsync<T>(
        Dictionary<string, Task<T>> inFlight, string key, TaskCompletionSource<T> tcs, Func<Task<T>> work)
    {
        T result = default!;
        Exception? error = null;
        try
        {
            result = await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("LyricsService", ex);
            error = ex;
        }

        lock (_gate)
        {
            if (inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, tcs.Task))
                inFlight.Remove(key);
        }

        if (error is null) tcs.TrySetResult(result);
        else tcs.TrySetException(error);
    }

    private static bool IsBackingOffLocked(Dictionary<string, (int Failures, long RetryAtMs)> backoff, string key)
        => backoff.TryGetValue(key, out var entry) && Environment.TickCount64 < entry.RetryAtMs;

    private static void RegisterTransientFailureLocked(
        Dictionary<string, (int Failures, long RetryAtMs)> backoff, string key)
    {
        var failures = backoff.TryGetValue(key, out var prev) ? prev.Failures + 1 : 1;
        var delay = BackoffStepsMs[Math.Min(failures, BackoffStepsMs.Length) - 1];
        if (backoff.Count > 200 && !backoff.ContainsKey(key)) backoff.Clear();
        backoff[key] = (failures, Environment.TickCount64 + delay);
    }

    private async Task<string?> ResolveSearchIdCoreAsync(
        string searchKey, string title, string artist, string? album, TimeSpan? duration, CancellationToken cancellationToken)
    {
        string? resolved = null;
        var transientError = false;
        var canceledByCaller = false;

        try
        {
            resolved = await SearchIdAsync(title, artist, album, duration, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            canceledByCaller = true;
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            transientError = true;
            Volatile.Write(ref _lastError, ex.GetType().Name);
            // 继续上抛：否则调用方拿到 null 会当成"确实没搜到"，把歌词/封面永久缓存为空
            throw;
        }
        finally
        {
            if (!canceledByCaller)
            {
                lock (_gate)
                {
                    if (!transientError || resolved is not null)
                    {
                        if (_idCache.Count > 200) _idCache.Clear();
                        _idCache[searchKey] = resolved;
                        _idBackoff.Remove(searchKey);
                    }
                    else
                    {
                        RegisterTransientFailureLocked(_idBackoff, searchKey);
                    }
                }
            }
        }

        return resolved;
    }

    /// <summary>
    /// 搜歌曲 ID。**按变体阶梯逐个试**，命中即止 —— 见 <see cref="QueryVariants"/>。
    /// </summary>
    private async Task<string?> SearchIdAsync(
        string title, string artist, string? album, TimeSpan? duration, CancellationToken cancellationToken)
    {
        var seenQueries = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (t, a) in BuildSearchSteps(title, artist))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cleanedArtist = CleanSearchArtist(a);
            var sig = $"{t}\0{cleanedArtist}";
            if (!seenQueries.Add(sig)) continue;

            var id = await SearchOnceAsync(t, cleanedArtist, title, artist, album, duration, cancellationToken).ConfigureAwait(false);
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
        long DurationMs,
        IReadOnlyList<string>? TitleAliases = null,
        IReadOnlyList<string>? ArtistAliases = null,
        IReadOnlyList<string>? AlbumAliases = null);

    [GeneratedRegex(@"\s*(?:[-–—]\s*(?:Single|EP)|[\(\[（【]\s*(?:Single|EP)\s*[\)\]）】])\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlbumReleaseSuffixRegex();

    internal static string NormalizeAlbumForMatch(string? album)
    {
        if (string.IsNullOrWhiteSpace(album)) return "";
        var stripped = AlbumReleaseSuffixRegex().Replace(album.Trim(), "").Trim();
        return Normalize(stripped.Length > 0 ? stripped : album);
    }

    /// <summary>
    /// 解析网易云搜索结果，兼容 <c>/api/cloudsearch/pc</c>（<c>ar</c>/<c>al</c>/<c>dt</c>/<c>alia</c>/<c>tns</c>）
    /// 与 <c>/api/search/get</c>（<c>artists</c>/<c>album</c>/<c>duration</c>/<c>alias</c>/<c>transNames</c>）双结构，
    /// 提取标题别名、艺人别名/译名与专辑译名以支持跨语言精确匹配。
    /// </summary>
    internal static List<SearchCandidate> ParseSearchCandidates(JsonElement root)
    {
        var candidates = new List<SearchCandidate>();
        if (root.ValueKind != JsonValueKind.Object) return candidates;
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) return candidates;
        if (!result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return candidates;

        foreach (var song in songs.EnumerateArray())
        {
            if (song.ValueKind != JsonValueKind.Object) continue;

            var id = ReadId(song);
            var name = ReadTrimmedString(song, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

            var titleAliases = new List<string>();
            CollectStringArray(song, "alia", titleAliases);
            CollectStringArray(song, "alias", titleAliases);
            CollectStringArray(song, "tns", titleAliases);
            CollectStringArray(song, "transNames", titleAliases);

            var artists = new List<string>();
            var artistAliases = new List<string>();
            JsonElement arArr = default;
            var hasArtists = (song.TryGetProperty("ar", out arArr) && arArr.ValueKind == JsonValueKind.Array)
                || (song.TryGetProperty("artists", out arArr) && arArr.ValueKind == JsonValueKind.Array);
            if (hasArtists)
            {
                foreach (var ar in arArr.EnumerateArray())
                {
                    if (ar.ValueKind != JsonValueKind.Object) continue;
                    if (ReadTrimmedString(ar, "name") is { } arName)
                    {
                        artists.Add(arName);
                    }
                    CollectStringArray(ar, "alias", artistAliases);
                    CollectStringArray(ar, "tns", artistAliases);
                    CollectStringArray(ar, "transNames", artistAliases);
                    if (ReadTrimmedString(ar, "trans") is { } arTrans)
                    {
                        AddUnique(artistAliases, arTrans);
                    }
                }
            }

            string? albumName = null;
            var albumAliases = new List<string>();
            JsonElement alObj = default;
            var hasAlbum = (song.TryGetProperty("al", out alObj) && alObj.ValueKind == JsonValueKind.Object)
                || (song.TryGetProperty("album", out alObj) && alObj.ValueKind == JsonValueKind.Object);
            if (hasAlbum)
            {
                albumName = ReadTrimmedString(alObj, "name");
                CollectStringArray(alObj, "tns", albumAliases);
                CollectStringArray(alObj, "transNames", albumAliases);
                CollectStringArray(alObj, "alias", albumAliases);
            }

            long durationMs = 0;
            if (song.TryGetProperty("dt", out var dtEl) && dtEl.ValueKind == JsonValueKind.Number
                && dtEl.TryGetInt64(out var dtVal) && dtVal > 0)
            {
                durationMs = dtVal;
            }
            else if (song.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number
                && durEl.TryGetInt64(out var durVal) && durVal > 0)
            {
                durationMs = durVal;
            }

            candidates.Add(new SearchCandidate(
                id,
                name,
                artists,
                albumName,
                durationMs,
                titleAliases.Count > 0 ? titleAliases : null,
                artistAliases.Count > 0 ? artistAliases : null,
                albumAliases.Count > 0 ? albumAliases : null));
        }

        return candidates;

        static string? ReadTrimmedString(JsonElement obj, string prop)
        {
            if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String) return null;
            var s = el.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        static void CollectStringArray(JsonElement obj, string prop, List<string> target)
        {
            if (!obj.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s)) AddUnique(target, s);
            }
        }

        static void AddUnique(List<string> target, string value)
        {
            for (var i = 0; i < target.Count; i++)
            {
                if (string.Equals(target[i], value, StringComparison.Ordinal)) return;
            }
            target.Add(value);
        }
    }

    private async Task<string?> SearchOnceAsync(
        string searchTitle,
        string searchArtist,
        string wantedTitle,
        string wantedArtist,
        string? wantedAlbum,
        TimeSpan? wantedDuration,
        CancellationToken cancellationToken)
    {
        var candidates = await SearchVersionsAsync(searchTitle, searchArtist, cancellationToken).ConfigureAwait(false);
        return SelectBestCandidate(candidates, wantedTitle, wantedArtist, wantedAlbum, wantedDuration);
    }

    internal async Task<List<SearchCandidate>> SearchVersionsAsync(
        string searchTitle, string searchArtist, CancellationToken cancellationToken)
    {
        var keyword = Uri.EscapeDataString($"{searchTitle} {searchArtist}".Trim());

        // 1. 优先走 /api/cloudsearch/pc（返回完整艺人别名 ar[].alias / ar[].tns 与专辑译名 al.tns）
        List<SearchCandidate>? candidates = null;
        try
        {
            var json = await GetStringResilientAsync($"{CloudSearchApi}?s={keyword}&type=1&limit=15", cancellationToken)
                .ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            EnsureApiSuccess(doc.RootElement);
            candidates = ParseSearchCandidates(doc.RootElement);
        }
        catch (NetEaseRateLimitException)
        {
            // -460 限流立即上抛，绝不二次请求 /api/search/get 加重风控
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            if (ex is not OperationCanceledException) Diag.RecordSwallowed("LyricsService", ex);
            // 非限流失败（如 404/接口变动或测试 mock 仅处理 /api/search/get）允许回退
        }

        if (candidates is { Count: > 0 })
        {
            return candidates;
        }

        // 2. cloudsearch 失败或返回空列表时回退 /api/search/get；已处于 -460 冷却时直接短路
        if (IsNetEaseCoolingDown)
        {
            throw new NetEaseRateLimitException(-460);
        }

        var fallbackJson = await GetStringResilientAsync($"{SearchApi}?s={keyword}&type=1&limit=15", cancellationToken)
            .ConfigureAwait(false);
        using var fallbackDoc = JsonDocument.Parse(fallbackJson);
        EnsureApiSuccess(fallbackDoc.RootElement);
        return ParseSearchCandidates(fallbackDoc.RootElement);
    }

    /// <summary>
    /// 校验网易云曲目 ID 必须严格由正 ASCII 数字组成（拒绝 &amp;、#、/、空白或任何非数字注入字符），
    /// 并去除前导零，拒绝全零或空串。
    /// </summary>
    internal static string? ValidateNetEaseTrackId(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;

        for (var i = 0; i < raw.Length; i++)
        {
            if (!char.IsAsciiDigit(raw[i])) return null;
        }

        var trimmed = raw.AsSpan().TrimStart('0');
        return trimmed.Length == 0 ? null : trimmed.ToString();
    }

    internal static string? ReadId(JsonElement song)
    {
        if (!song.TryGetProperty("id", out var idEl)) return null;
        return idEl.ValueKind switch
        {
            JsonValueKind.Number when idEl.TryGetInt64(out var num) && num > 0 => num.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String => ValidateNetEaseTrackId(idEl.GetString()),
            _ => null,
        };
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
        var wantedCanonicalQualifiers = CanonicalizeQualifiers(wantedQualifiers);
        var wantedHardQualifiers = ExtractHardQualifierGroups(wantedQualifiers);
        var wantedArtists = SplitArtists(wantedArtist);
        var normWantedArtists = wantedArtists.Select(Normalize).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var normWantedAlbum = NormalizeAlbumForMatch(wantedAlbum);
        var wantedMs = wantedDuration is { } d && d > TimeSpan.Zero ? d.TotalMilliseconds : 0.0;

        string? bestId = null;
        var bestScore = int.MinValue;

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var normCandTitle = Normalize(c.Name);
            var hasPrimaryTitle = normCandTitle.Length > 0;
            var hasTitleAliases = c.TitleAliases is { Count: > 0 };
            if (!hasPrimaryTitle && !hasTitleAliases) continue;

            // 1. 标题硬门禁：支持主标题与跨语言别名（alia/tns，权重略低于主标题保证原名平分胜出）；
            //    无艺人信息时拒绝宽松子串包含（如 "Love" 误匹配 "Love Story"），
            //    并拒绝缺艺人且缺时长的单字符极短标题。
            var titleScore = 0;
            var titleExactOrCore = false;
            string? matchedTitleAlias = null;

            if (hasPrimaryTitle)
            {
                var primaryExact = string.Equals(normWantedTitle, normCandTitle, StringComparison.Ordinal);
                var primaryCoreExact = !primaryExact && coreWantedTitle.Length > 0
                    && string.Equals(coreWantedTitle, Normalize(StripParensAndFeat(c.Name)), StringComparison.Ordinal);
                var primaryContains = !primaryExact && !primaryCoreExact
                    && (normWantedTitle.Contains(normCandTitle, StringComparison.Ordinal)
                        || normCandTitle.Contains(normWantedTitle, StringComparison.Ordinal));
                if (primaryExact)
                {
                    titleScore = 1000;
                    titleExactOrCore = true;
                }
                else if (primaryCoreExact)
                {
                    titleScore = 650;
                    titleExactOrCore = true;
                }
                else if (primaryContains)
                {
                    titleScore = 300;
                }
            }

            if (hasTitleAliases)
            {
                var bestAliasScore = 0;
                var bestAliasExactOrCore = false;
                string? bestAliasRaw = null;

                foreach (var alias in c.TitleAliases!)
                {
                    var normAlias = Normalize(alias);
                    if (normAlias.Length == 0) continue;

                    var aliasExact = string.Equals(normWantedTitle, normAlias, StringComparison.Ordinal);
                    var aliasCoreExact = !aliasExact && coreWantedTitle.Length > 0
                        && string.Equals(coreWantedTitle, Normalize(StripParensAndFeat(alias)), StringComparison.Ordinal);
                    var aliasContains = !aliasExact && !aliasCoreExact
                        && Math.Min(normWantedTitle.Length, normAlias.Length) >= 2
                        && (normWantedTitle.Contains(normAlias, StringComparison.Ordinal)
                            || normAlias.Contains(normWantedTitle, StringComparison.Ordinal));

                    int curScore;
                    bool curExactOrCore;
                    if (aliasExact)
                    {
                        curScore = 920;
                        curExactOrCore = true;
                    }
                    else if (aliasCoreExact)
                    {
                        curScore = 600;
                        curExactOrCore = true;
                    }
                    else if (aliasContains)
                    {
                        curScore = 260;
                        curExactOrCore = false;
                    }
                    else
                    {
                        continue;
                    }

                    if (curScore > bestAliasScore)
                    {
                        bestAliasScore = curScore;
                        bestAliasExactOrCore = curExactOrCore;
                        bestAliasRaw = alias;
                    }
                }

                if (bestAliasScore > titleScore
                    || (normWantedArtists.Count == 0 && !titleExactOrCore && bestAliasExactOrCore))
                {
                    titleScore = bestAliasScore;
                    titleExactOrCore = bestAliasExactOrCore;
                    matchedTitleAlias = bestAliasRaw;
                }
            }

            if (titleScore == 0) continue;

            if (normWantedArtists.Count == 0)
            {
                if (!titleExactOrCore) continue;
                if (normWantedTitle.Length < 2 && wantedMs <= 0) continue;
                if (wantedMs > 0 && c.DurationMs > 0 && Math.Abs(c.DurationMs - wantedMs) > 10_000) continue;
            }
            else
            {
                // 有艺人时同样执行时长硬上限，防止 TV Size / Radio Edit / Extended / Live 错配
                if (wantedMs > 0 && c.DurationMs > 0 && Math.Abs(c.DurationMs - wantedMs) > MaxArtistDurationDiffMs) continue;
            }

            var score = titleScore;

            // 2. 艺人匹配：有期望艺人且候选带艺人列表/别名时，零交集直接拒绝；
            //    主艺人名支持重叠匹配，艺人别名/译名采用归一后精确相等（防止网易云垃圾投稿人的长段别名蹭热度误配）。
            var hasCandArtists = c.Artists.Count > 0 || (c.ArtistAliases is { Count: > 0 });
            if (normWantedArtists.Count > 0 && hasCandArtists)
            {
                var normCandArtists = c.Artists.Select(Normalize).Where(x => x.Length > 0).ToList();
                var normCandArtistAliases = c.ArtistAliases is { Count: > 0 }
                    ? c.ArtistAliases.Select(Normalize).Where(x => x.Length > 0).ToList()
                    : null;

                var matchedCount = 0;
                foreach (var wa in normWantedArtists)
                {
                    var matchedPrimary = normCandArtists.Any(ca => ArtistsOverlap(wa, ca));
                    var matchedAlias = !matchedPrimary && normCandArtistAliases is not null
                        && normCandArtistAliases.Any(ca => string.Equals(wa, ca, StringComparison.Ordinal));
                    if (matchedPrimary || matchedAlias) matchedCount++;
                }

                if (matchedCount == 0) continue;

                score += matchedCount == normWantedArtists.Count ? 800 : 400 + (matchedCount * 80);
            }

            // 3. 版本修饰词一致性（节奏/人声冲突修饰词硬拒；其余修饰词按规范组评分加减）：
            //    始终检查主标题 c.Name；若通过标题别名命中则并入该命中别名的修饰词，
            //    既拦截别名里的 Remix/Live/Slowed/Inst，又避免未命中别名里的动画 OP/ED/插曲附注误伤原曲。
            var candQualifiers = ExtractQualifiers(c.Name);
            if (matchedTitleAlias is not null)
            {
                candQualifiers.UnionWith(ExtractQualifiers(matchedTitleAlias));
            }
            var candHardQualifiers = ExtractHardQualifierGroups(candQualifiers);
            if (!wantedHardQualifiers.SetEquals(candHardQualifiers)) continue;

            var candCanonicalQualifiers = CanonicalizeQualifiers(candQualifiers);
            foreach (var q in wantedCanonicalQualifiers)
            {
                score += candCanonicalQualifiers.Contains(q) ? 700 : -950;
            }
            foreach (var q in candCanonicalQualifiers)
            {
                if (!wantedCanonicalQualifiers.Contains(q)) score -= 950;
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

            // 5. 专辑一致加成（兼容 Apple Music "- Single"/"- EP" 后缀与专辑译名 al.tns）
            if (normWantedAlbum.Length > 0)
            {
                var albumMatched = false;
                if (!string.IsNullOrWhiteSpace(c.AlbumName))
                {
                    var normCandAlbum = NormalizeAlbumForMatch(c.AlbumName);
                    if (normCandAlbum.Length > 0 &&
                        (normWantedAlbum.Contains(normCandAlbum, StringComparison.Ordinal)
                         || normCandAlbum.Contains(normWantedAlbum, StringComparison.Ordinal)))
                    {
                        albumMatched = true;
                    }
                }

                if (!albumMatched && c.AlbumAliases is { Count: > 0 })
                {
                    foreach (var albumAlias in c.AlbumAliases)
                    {
                        var normCandAlbumAlias = NormalizeAlbumForMatch(albumAlias);
                        if (normCandAlbumAlias.Length > 0 &&
                            (normWantedAlbum.Contains(normCandAlbumAlias, StringComparison.Ordinal)
                             || normCandAlbumAlias.Contains(normWantedAlbum, StringComparison.Ordinal)))
                        {
                            albumMatched = true;
                            break;
                        }
                    }
                }

                if (albumMatched)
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

    /// <summary>有艺人参与搜索匹配时的最大允许时长差（毫秒），拦截 TV Size / Extended / Live 错配。</summary>
    private const double MaxArtistDurationDiffMs = 15_000.0;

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

    private static string? TryMapHardQualifierGroup(string qualifier) => qualifier switch
    {
        "inst" or "instrumental" or "offvocal" or "karaoke" or "纯音乐" or "伴奏" => "instrumental",
        "slowed" or "降速" => "slowed",
        "spedup" or "speedup" or "nightcore" or "加速" => "spedup",
        "live" or "现场" => "live",
        "remix" or "dj" => "remix",
        "cover" or "翻唱" => "cover",
        "acoustic" or "unplugged" => "acoustic",
        "acapella" => "acapella",
        "tvsize" => "tvsize",
        "升调" or "降调" => "pitch",
        _ => null,
    };

    /// <summary>
    /// 将改变节奏、时长或人声存在性的版本修饰词归一化为语义组；
    /// 期望曲目与候选曲目的硬修饰词组集合必须完全一致，避免原曲与伴奏/降速/现场/Remix 互配。
    /// </summary>
    private static HashSet<string> ExtractHardQualifierGroups(HashSet<string> qualifiers)
    {
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in qualifiers)
        {
            if (TryMapHardQualifierGroup(q) is { } group) groups.Add(group);
        }
        return groups;
    }

    private static HashSet<string> CanonicalizeQualifiers(HashSet<string> qualifiers)
    {
        var canonical = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in qualifiers)
        {
            canonical.Add(TryMapHardQualifierGroup(q) ?? q);
        }
        return canonical;
    }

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
    /// 拉一首歌的逐字歌词（<c>yrc</c>/<c>ytlrc</c>）与传统逐行歌词（<c>lrc</c>/<c>tlyric</c>）。
    ///
    /// <c>lv=-1&amp;tv=-1&amp;yv=-1&amp;ytv=-1</c> 会在同一次响应里一并返回四条轨道
    /// （旧参数 <c>lv=1</c> 在部分曲目上会返回空），网易云桌面端 3.x 实际展示的是
    /// <c>yrc</c> + <c>ytlrc</c> 时间轴，由 <see cref="Lyrics.ParseBest"/> 优先采用并在缺失时回退到 <c>lrc</c> + <c>tlyric</c>。
    /// </summary>
    private async Task<(string? Yrc, string? Ytlrc, string? Lrc, string? Tlyric, string? Romalrc, string? Yromalrc, bool PureMusic, bool NoLyric, bool Uncollected)> FetchLyricAsync(
        string id, CancellationToken cancellationToken = default)
    {
        var validId = ValidateNetEaseTrackId(id)
            ?? throw new InvalidDataException("invalid NetEase track id");
        var json = await GetStringResilientAsync($"{LyricApi}?id={validId}&lv=-1&tv=-1&yv=-1&ytv=-1&rv=-1&yrv=-1", cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        EnsureApiSuccess(root);

        return (
            Read(root, "yrc"),
            Read(root, "ytlrc"),
            Read(root, "lrc"),
            Read(root, "tlyric"),
            Read(root, "romalrc"),
            Read(root, "yromalrc"),
            ReadBool(root, "pureMusic"),
            ReadBool(root, "nolyric"),
            ReadBool(root, "uncollected"));

        static string? Read(JsonElement root, string field)
            => root.TryGetProperty(field, out var block)
            && block.ValueKind == JsonValueKind.Object
            && block.TryGetProperty("lyric", out var text)
            && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;

        static bool ReadBool(JsonElement root, string field)
            => root.TryGetProperty(field, out var el) && el.ValueKind == JsonValueKind.True;
    }

    private void EnsureApiSuccess(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("code", out var codeEl)
            && codeEl.ValueKind == JsonValueKind.Number
            && codeEl.TryGetInt32(out var code))
        {
            if (code == -460)
            {
                RegisterNetEaseRateLimit();
                throw new NetEaseRateLimitException(code);
            }
            if (code != 200)
            {
                throw new HttpRequestException($"NetEase API returned code {code}");
            }
            ResetNetEaseRateLimit();
        }
    }

    /// <summary>
    /// 网易云接口偶尔不回 JSON，而是回一张 HTML（风控验证页、错误页、校园网/酒店的认证页）。
    /// 那种情况下 <c>JsonDocument.Parse</c> 抛 <see cref="JsonException"/>，以前落进"非瞬态"分支，
    /// 被当成"这首歌没有歌词/封面"**永久缓存**，于是整个会话再也拿不到。
    /// 这里提前识别并按 <see cref="HttpRequestException"/> 上抛：走已有的瞬态退避（1s → 5min）
    /// 稍后重试，且主通道拿到 HTML 时也会像网络失败一样切到另一条通道再试一次。
    /// </summary>
    private static string EnsureJsonBody(string body)
    {
        var span = body.AsSpan().TrimStart();
        if (span.Length > 0 && span[0] == '\uFEFF') span = span[1..].TrimStart();
        if (span.Length == 0 || (span[0] != '{' && span[0] != '['))
        {
            var kind = span.Length > 0 && span[0] == '<' ? "HTML" : "non-JSON";
            throw new HttpRequestException($"NetEase API returned {kind} response");
        }
        return body;
    }

    private async Task<string> GetStringResilientAsync(string url, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsNetEaseCoolingDown)
        {
            throw new NetEaseRateLimitException(-460);
        }

        if (_customHttp is not null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", NetEaseUserAgent);
            req.Headers.TryAddWithoutValidation("Referer", NetEaseReferer);
            var body = await FastHttp.SendAndReadStringCappedAsync(_customHttp, req, MaxTextResponseBytes, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidDataException("NetEase API response exceeds size cap");
            return EnsureJsonBody(body);
        }

        var useProxyFirst = _preferProxy;
        var primary = useProxyFirst ? GetProxyHttp() : GetDirectHttp();

        try
        {
            return EnsureJsonBody(await GetStringCappedAsync(primary, url, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            // 若直连失败且没有可用系统代理，不必做重复回落；反之（如 proxy 挂了、返回异常超大页或直连被校园网挡）立刻切通道
            if (!useProxyFirst && !FastHttp.HasSystemProxyFor(new Uri(url)))
            {
                throw;
            }

            var fallback = useProxyFirst ? GetDirectHttp() : GetProxyHttp();
            var result = EnsureJsonBody(await GetStringCappedAsync(fallback, url, cancellationToken).ConfigureAwait(false));
            _preferProxy = !useProxyFirst;
            return result;
        }
    }

    private static async Task<string> GetStringCappedAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        var body = await FastHttp.SendAndReadStringCappedAsync(client, req, MaxTextResponseBytes, ct)
            .ConfigureAwait(false);
        return body ?? throw new InvalidDataException("NetEase API response exceeds size cap");
    }

    private async Task<byte[]> GetBytesResilientAsync(string url)
    {
        if (!IsAllowedArtworkUrl(url))
            throw new InvalidOperationException("artwork host not allowed");

        if (_customHttp is not null)
        {
            return await GetBytesCappedAsync(_customHttp, url).ConfigureAwait(false);
        }

        var useProxyFirst = _preferProxy;
        var primary = useProxyFirst ? GetProxyHttp() : GetDirectHttp();

        try
        {
            return await GetBytesCappedAsync(primary, url).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            if (!useProxyFirst && !FastHttp.HasSystemProxyFor(new Uri(url)))
            {
                throw;
            }

            var fallback = useProxyFirst ? GetDirectHttp() : GetProxyHttp();
            var result = await GetBytesCappedAsync(fallback, url).ConfigureAwait(false);
            _preferProxy = !useProxyFirst;
            return result;
        }
    }

    /// <summary>
    /// 带上限的下载：先看 Content-Length，再边读边计数，超过 <see cref="MaxArtworkBytes"/> 立即中止。
    /// 整个下载（含读正文）受客户端 Timeout 约束 —— ResponseHeadersRead 下 HttpClient.Timeout 不覆盖正文读取。
    /// </summary>
    private static async Task<byte[]> GetBytesCappedAsync(HttpClient client, string url)
    {
        using var cts = client.Timeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(client.Timeout);
        try
        {
            using var response = await client
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is long declared && declared > MaxArtworkBytes)
                throw new InvalidDataException($"artwork too large: {declared} bytes");

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxArtworkBytes)
                    throw new InvalidDataException("artwork exceeds size cap");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException ex) when (ex is not TaskCanceledException && cts.IsCancellationRequested)
        {
            // 统一成 TaskCanceledException，以便上层按瞬态超时处理（含代理回落）
            throw new TaskCanceledException("artwork download timed out", ex);
        }
    }

    /// <summary>仅允许 https 且主机以 .music.126.net 结尾的封面地址（默认端口、无用户信息）。</summary>
    internal static bool IsAllowedArtworkUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return false;
        return uri.IdnHost.EndsWith(ArtworkHostSuffix, StringComparison.OrdinalIgnoreCase);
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
    internal static string Normalize(string value) => Lyrics.NormalizeText(value);

    // 无确切曲号时，搜索、歌词、封面和各自的在途请求与退避共用版本键。
    // 时长按 10 秒分桶：既能区分 90s TV Size 与 240s 完整版，又防止播放器/流媒体 1~4 秒时长微调导致整条搜索链重复跑。
    internal static string KeyOf(string title, string artist, string? genreTag,
        string? album = null, TimeSpan? duration = null)
    {
        if (ExtractNcmId(genreTag) is { } id) return $"ncm:{id}";
        var key = $"q:{title}\0{artist}";
        var albumKey = Normalize(album ?? "");
        var bucketSeconds = duration is { } d && d > TimeSpan.Zero
            ? Math.Max(10L, (long)Math.Round(d.TotalSeconds / 10.0) * 10L)
            : 0L;
        return albumKey.Length == 0 && bucketSeconds == 0 ? key : $"{key}\0{albumKey}\0{bucketSeconds}";
    }

    /// <summary>
    /// 获取当前曲目的网易云高清专辑封面图 URL。
    /// </summary>
    public Task<string?> FetchAlbumPicUrlAsync(
        string title, string artist, string? genreTag, string? album = null, TimeSpan? duration = null)
    {
        if (IsPlaceholderOrUnsearchableTitle(title) && ExtractNcmId(genreTag) is null)
            return Task.FromResult<string?>(null);

        var key = KeyOf(title, artist, genreTag, album, duration);
        TaskCompletionSource<string?> tcs;
        lock (_gate)
        {
            if (_picCache.TryGetValue(key, out var cached)) return Task.FromResult(cached);
            if (_picInFlight.TryGetValue(key, out var inFlight)) return inFlight;
            if (IsBackingOffLocked(_picBackoff, key)) return Task.FromResult<string?>(null);

            // 先登记占位再启动（同 ResolveSearchIdAsync）
            tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _picInFlight[key] = tcs.Task;
        }

        _ = RunInFlightAsync(_picInFlight, key, tcs,
            () => FetchAlbumPicUrlCoreAsync(key, title, artist, genreTag, album, duration));
        return tcs.Task;
    }

    private async Task<string?> FetchAlbumPicUrlCoreAsync(
        string key, string title, string artist, string? genreTag, string? album, TimeSpan? duration)
    {
        string? url = null;
        var transientError = false;

        try
        {
            var id = ValidateNetEaseTrackId(
                ExtractNcmId(genreTag)
                ?? await ResolveSearchIdAsync(title, artist, album, duration).ConfigureAwait(false));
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
                            // 只接受网易云图床，其它主机一律视为无封面
                            if (!IsAllowedArtworkUrl(url))
                            {
                                System.Diagnostics.Debug.WriteLine("[lyrics] 封面 URL 主机不在白名单，已忽略");
                                url = null;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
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
                    _picBackoff.Remove(key);
                }
                else
                {
                    RegisterTransientFailureLocked(_picBackoff, key);
                }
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
        if (IsPlaceholderOrUnsearchableTitle(title) && ExtractNcmId(genreTag) is null)
            return Task.FromResult<byte[]?>(null);

        var key = KeyOf(title, artist, genreTag, album, duration);
        TaskCompletionSource<byte[]?> tcs;
        lock (_gate)
        {
            if (_artInFlight.TryGetValue(key, out var inFlight)) return inFlight;
            if (IsBackingOffLocked(_artBackoff, key)) return Task.FromResult<byte[]?>(null);

            // 先登记占位再启动（同 ResolveSearchIdAsync）
            tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _artInFlight[key] = tcs.Task;
        }

        _ = RunInFlightAsync(_artInFlight, key, tcs,
            () => FetchAlbumArtworkBytesCoreAsync(key, title, artist, genreTag, album, duration));
        return tcs.Task;
    }

    private async Task<byte[]?> FetchAlbumArtworkBytesCoreAsync(
        string key, string title, string artist, string? genreTag, string? album, TimeSpan? duration)
    {
        var url = await FetchAlbumPicUrlAsync(title, artist, genreTag, album, duration).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(url)) return null;

        var smallUrl = url.Contains('?') ? $"{url}&param=200y200" : $"{url}?param=200y200";
        try
        {
            var bytes = await GetBytesResilientAsync(smallUrl).ConfigureAwait(false);
            lock (_gate) _artBackoff.Remove(key);
            return bytes;
        }
        catch
        {
            try
            {
                var bytes = await GetBytesResilientAsync(url).ConfigureAwait(false);
                lock (_gate) _artBackoff.Remove(key);
                return bytes;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[lyrics] 下载封面图片失败: {ex.Message}");
                if (ex is HttpRequestException or TaskCanceledException)
                {
                    lock (_gate) RegisterTransientFailureLocked(_artBackoff, key);
                }
                return null;
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? oldCts;
        HttpClient? directHttp;
        HttpClient? proxyHttp;
        HttpClient? externalProxyHttp;
        HttpClient? externalDirectHttp;
        lock (_gate)
        {
            if (_disposed) return;
            Volatile.Write(ref _disposed, true);
            oldCts = _activeLyricCts;
            _activeLyricCts = null;
            directHttp = _directHttp;
            _directHttp = null;
            proxyHttp = _proxyHttp;
            _proxyHttp = null;
            externalProxyHttp = _externalProxyHttp;
            _externalProxyHttp = null;
            externalDirectHttp = _externalDirectHttp;
            _externalDirectHttp = null;
        }
        DisposeCts(oldCts);
        DisposeCts(_disposeCts);
        _customHttp?.Dispose();
        directHttp?.Dispose();
        proxyHttp?.Dispose();
        externalProxyHttp?.Dispose();
        externalDirectHttp?.Dispose();
    }
}
