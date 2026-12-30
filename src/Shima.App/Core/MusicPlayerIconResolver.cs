using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Shima.Interop;

namespace Shima.Core;

/// <summary>
/// 运行时本机音乐平台识别与 Windows Shell 图标提取器（零内置第三方 Logo，零 NuGet 依赖）。
/// <para>
/// 核心约束：
/// 1. 浏览器黑名单（含 PWA / WebView2 / proxy 宿主）永远优先于音乐平台白名单；
/// 2. 仅覆盖 4 大类 42 个独立音乐/音频播放器，排除综合视频与聊天软件；
/// 3. Shell COM 提取始终在独立后台 STA 线程执行，绝不阻塞 WPF UI 线程或持锁调用；
/// 4. 通过 32 位 BGRA <c>GetDIBits</c> 保留透明通道，自动去预乘输出冻结 <see cref="BitmapSource"/>，
///    拒绝全透明/空白图，并在 <c>finally</c> 中严格释放全部 GDI/COM/句柄资源；
/// 5. 有界缓存（默认 64 条）+ 在途请求去重 + 负缓存冷却，常规 110ms 歌词刷新为纯 O(1) 查表（0% CPU）。
/// </para>
/// </summary>
public sealed partial class MusicPlayerIconResolver
{
    public const int DefaultCacheCapacity = 64;
    public const int DefaultIconPixelSize = 96;
    public static readonly TimeSpan DefaultNegativeCacheTtl = TimeSpan.FromMinutes(5);

    private const int MaxWaitersPerKey = 16;
    private const int MaxConcurrentExtractions = 2;
    private const int MaxIconDimension = 1024;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    private static readonly char[] TokenSeparators = ['\\', '/', '.', '_', '-', '!', ' ', ':', ';', ',', '(', ')', '[', ']', '"', '\''];

    /// <summary>全应用共享单例（供 MediaSessionProvider 及 UI 共用图标内存缓存）。</summary>
    public static MusicPlayerIconResolver Shared { get; } = new();

    private sealed record CacheEntry(ImageSource? Icon, long ExpiresAtMs, long LastAccessSeq);

    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<string, ImageSource?>>> _inFlight = new(StringComparer.Ordinal);
    private readonly Func<string, ImageSource?> _extractor;
    private readonly Func<long> _clockMs;
    private readonly int _maxEntries;
    private readonly long _negativeCacheTtlMs;
    private readonly SemaphoreSlim _extractConcurrency = new(MaxConcurrentExtractions, MaxConcurrentExtractions);
    private long _accessSeq;

    public MusicPlayerIconResolver()
        : this(extractor: null, clockMs: null, maxEntries: DefaultCacheCapacity, negativeCacheTtl: null)
    {
    }

    internal MusicPlayerIconResolver(
        Func<string, ImageSource?>? extractor,
        Func<long>? clockMs = null,
        int maxEntries = DefaultCacheCapacity,
        TimeSpan? negativeCacheTtl = null)
    {
        _extractor = extractor ?? (static appId => ExtractLocalIconOnCurrentSta(appId, DefaultIconPixelSize));
        _clockMs = clockMs ?? (static () => Environment.TickCount64);
        _maxEntries = Math.Clamp(maxEntries, 1, 256);
        _negativeCacheTtlMs = (long)Math.Max(1.0, (negativeCacheTtl ?? DefaultNegativeCacheTtl).TotalMilliseconds);
    }

    // =========================================================================
    // 1. 浏览器黑名单（严格优先） + 42 平台音乐白名单
    // =========================================================================

    private static readonly string[] BrowserExactTokens =
    [
        "chrome",
        "chromium",
        "msedge",
        "edge",
        "firefox",
        "zen",
        "waterfox",
        "floorp",
        "librewolf",
        "brave",
        "arc",
        "opera",
        "operagx",
        "vivaldi",
        "360se",
        "360chrome",
        "360chromex",
        "qqbrowser",
        "quark",
        "quarkbrowser",
        "sogouexplorer",
        "liebao",
        "centbrowser",
        "browser",
        "tor",
        "torbrowser",
        "safari",
        "maxthon",
        "ucbrowser",
        "2345explorer",
        "huaweibrowser",
        "whale",
        "msedgewebview2",
        "webview2",
        "chromepwa",
        "msedgepwa",
        "pwahelper",
    ];

    private static readonly string[] BrowserSubstrings =
    [
        "google.chrome",
        "chrome_proxy",
        "chromepwa",
        "msedge_proxy",
        "msedgewebview2",
        "microsoft.microsoftedge",
        "microsoftedge",
        "brave_proxy",
        "vivaldi_proxy",
        "opera_proxy",
        "browser_proxy",
        "_proxy.exe",
        "._crx_",
        "mozilla.firefox",
        "bravesoftware",
        "thebrowsercompany.arc",
        "naver.whale",
        "opera gx",
        "opera_gx",
        "operagx",
        "360se",
        "360chrome",
        "qqbrowser",
        "sogouexplorer",
        "centbrowser",
        "ucbrowser",
        "2345explorer",
        "huawei.browser",
        "huaweibrowser",
        "yandexbrowser",
        "yandex.browser",
        "yandex_browser",
        "torbrowser",
        "waterfox",
        "librewolf",
        "floorp",
        "maxthon",
        "liebao",
        "vivaldi",
        "safari",
        "quark",
    ];

    /// <summary>
    /// 判断 SMTC <c>SourceAppUserModelId</c> 或可执行路径是否属于浏览器 / 浏览器 PWA 宿主。
    /// 黑名单永远优先于白名单，即使字符串中同时包含 youtube-music / spotify 等字样亦坚决拦截。
    /// </summary>
    public static bool IsBrowserApp(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;

        var raw = sourceAppId.Trim().Trim('"');
        if (raw.Length == 0) return false;

        if (RecentMediaStore.IsBrowserSource(raw))
            return true;

        var lower = raw.ToLowerInvariant();

        // 显式浏览器 / PWA 外壳子串（优先拦截，防 Chrome._crx_youtube-music / msedge_proxy.exe 等伪装）
        for (var i = 0; i < BrowserSubstrings.Length; i++)
        {
            if (lower.Contains(BrowserSubstrings[i], StringComparison.Ordinal))
                return true;
        }

        // 文件名或裸标识符末尾为 _proxy（含带参数场景）
        var fileName = ExtractFileNameLower(lower);
        var stem = StripExeSuffix(fileName);
        if (stem.EndsWith("_proxy", StringComparison.Ordinal))
            return true;

        var tokens = SplitTokens(lower);
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            for (var j = 0; j < BrowserExactTokens.Length; j++)
            {
                if (token == BrowserExactTokens[j])
                    return true;
            }
        }

        // Yandex 特殊区分：Yandex 浏览器拦截，但独立的 Yandex Music（yandexmusic / yandex.music）放行
        if (HasToken(tokens, "yandex")
            && !lower.Contains("yandexmusic", StringComparison.Ordinal)
            && !HasToken(tokens, "music"))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 匹配 4 大类 42 个音乐/音频播放器白名单（严格在浏览器黑名单放行后执行）。
    /// 命中时返回 <c>true</c> 并输出简洁/本地化的平台展示名（用于 Tooltip）。
    /// </summary>
    public static bool TryMatchMusicPlatform(string? sourceAppId, out string displayName)
    {
        displayName = string.Empty;
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;

        var raw = sourceAppId.Trim().Trim('"');
        if (raw.Length == 0) return false;

        // 硬性底线：浏览器黑名单永远优先于白名单
        if (IsBrowserApp(raw)) return false;

        var lower = raw.ToLowerInvariant();
        var tokens = SplitTokens(lower);

        // ===== 1. 国内主流音乐平台（12） =====

        // 网易云音乐（含 UWP / Win32 / BetterNCM / InfLink / Orpheus）
        if (ContainsAny(lower, "cloudmusic", "netease.cloudmusic", "neteasecloudmusic", "orpheus", "inflink")
            || (HasToken(tokens, "netease") && HasToken(tokens, "music")))
        {
            displayName = Loc.Pick("NetEase Cloud Music", "网易云音乐");
            return true;
        }

        // QQ 音乐（排除 QQ 聊天 qq.exe）
        if (ContainsAny(lower, "qqmusic", "tencent.qqmusic"))
        {
            displayName = Loc.Pick("QQ Music", "QQ 音乐");
            return true;
        }

        // 酷狗概念版 / 酷狗铃声（置于常规酷狗之前以保留更准确名称）
        if (ContainsAny(lower, "kugouconcept", "kgconcept", "kugouring"))
        {
            displayName = Loc.Pick("KuGou Concept", "酷狗概念版");
            return true;
        }

        // 酷狗音乐
        if (ContainsAny(lower, "kugou", "kugoumusic", "kgmusic"))
        {
            displayName = Loc.Pick("KuGou Music", "酷狗音乐");
            return true;
        }

        // 酷我音乐
        if (ContainsAny(lower, "kwmusic", "kuwomusic", "kuwo"))
        {
            displayName = Loc.Pick("Kuwo Music", "酷我音乐");
            return true;
        }

        // 汽水音乐
        if (ContainsAny(lower, "sodamusic", "qishui", "douyinmusic", "luna.music", "bytedance.sodamusic"))
        {
            displayName = Loc.Pick("Soda Music", "汽水音乐");
            return true;
        }

        // 咪咕音乐（精确 token 匹配 migu，避免误伤非音乐应用）
        if (ContainsAny(lower, "migumusic", "migu.music") || HasToken(tokens, "migu"))
        {
            displayName = Loc.Pick("Migu Music", "咪咕音乐");
            return true;
        }

        // 波点音乐
        if (ContainsAny(lower, "bodianmusic", "bodian"))
        {
            displayName = Loc.Pick("Bodian Music", "波点音乐");
            return true;
        }

        // 华为音乐（已由黑名单排除 huawei.browser）
        if (ContainsAny(lower, "huaweimusic", "huawei.music"))
        {
            displayName = Loc.Pick("Huawei Music", "华为音乐");
            return true;
        }

        // 千千音乐 / 千千静听
        if (ContainsAny(lower, "qianqianmusic", "qianqian", "ttplayer", "baidumusic"))
        {
            displayName = Loc.Pick("QianQian Music", "千千音乐");
            return true;
        }

        // 喜马拉雅
        if (ContainsAny(lower, "ximalaya", "ting.ximalaya"))
        {
            displayName = Loc.Pick("Ximalaya", "喜马拉雅");
            return true;
        }

        // 懒人听书
        if (ContainsAny(lower, "lazyaudio", "lanrentingshu"))
        {
            displayName = Loc.Pick("LazyAudio", "懒人听书");
            return true;
        }

        // 豆瓣 FM
        if (ContainsAny(lower, "doubanfm", "douban.fm"))
        {
            displayName = Loc.Pick("Douban FM", "豆瓣 FM");
            return true;
        }

        // ===== 2. 中文社区 / 开源第三方高颜值客户端（11） =====

        if (ContainsAny(lower, "yesplaymusic", "qier222.yesplaymusic"))
        {
            displayName = "YesPlayMusic";
            return true;
        }

        if (ContainsAny(lower, "lx-music", "lxmusic", "cn.toside.music"))
        {
            displayName = Loc.Pick("LX Music", "落雪音乐");
            return true;
        }

        if (ContainsAny(lower, "musicfree", "maotoumao.musicfree"))
        {
            displayName = "MusicFree";
            return true;
        }

        if (ContainsAny(lower, "listen1", "listen1_desktop", "listen 1"))
        {
            displayName = "Listen 1";
            return true;
        }

        if (ContainsAny(lower, "algermusicplayer", "algermusic", "alger-music"))
        {
            displayName = "AlgerMusicPlayer";
            return true;
        }

        if (ContainsAny(lower, "imsyy.splayer", "splayer"))
        {
            displayName = "SPlayer";
            return true;
        }

        if (ContainsAny(lower, "moekoemusic", "moekoe-music", "moekoe"))
        {
            displayName = "MoeKoe Music";
            return true;
        }

        if (ContainsAny(lower, "sh.cider", "cidercollective") || HasToken(tokens, "cider"))
        {
            displayName = "Cider";
            return true;
        }

        if (ContainsAny(lower, "spotube", "oss.krtirtho.spotube"))
        {
            displayName = "Spotube";
            return true;
        }

        if (ContainsAny(lower, "feeluown"))
        {
            displayName = "FeelUOwn";
            return true;
        }

        if (ContainsAny(lower, "saltplayer", "salt-player"))
        {
            displayName = "Salt Player";
            return true;
        }

        if (ContainsAny(lower, "cyrene-music", "cyrenemusic"))
        {
            displayName = "Cyrene Music";
            return true;
        }

        if (ContainsAny(lower, "harmony-music", "harmonymusic"))
        {
            displayName = "Harmony Music";
            return true;
        }

        // ===== 3. 国际主流流媒体平台（10） =====

        if (ContainsAny(lower, "appleinc.applemusicwin", "applemusic"))
        {
            displayName = "Apple Music";
            return true;
        }

        if (ContainsAny(lower, "appleinc.itunes") || HasToken(tokens, "itunes"))
        {
            displayName = "iTunes";
            return true;
        }

        if (ContainsAny(lower, "spotifyab.spotifymusic", "spotify"))
        {
            displayName = "Spotify";
            return true;
        }

        // YouTube Music 独立桌面端（仅在浏览器黑名单放行后匹配）
        if (ContainsAny(lower, "youtube-music", "youtubemusic", "ytmusic", "th-ch.youtube-music", "ytmdesktop", "pear-desktop", "peardesktop"))
        {
            displayName = "YouTube Music";
            return true;
        }

        if (ContainsAny(lower, "tidalhifi", "com.tidal") || HasToken(tokens, "tidal"))
        {
            displayName = "TIDAL";
            return true;
        }

        if (ContainsAny(lower, "amazonmusic", "amazon.music", "amazon-music"))
        {
            displayName = "Amazon Music";
            return true;
        }

        if (ContainsAny(lower, "deezer"))
        {
            displayName = "Deezer";
            return true;
        }

        if (ContainsAny(lower, "qobuz"))
        {
            displayName = "Qobuz";
            return true;
        }

        if (ContainsAny(lower, "soundcloud"))
        {
            displayName = "SoundCloud";
            return true;
        }

        if (ContainsAny(lower, "roonlabs") || HasToken(tokens, "roon"))
        {
            displayName = "Roon";
            return true;
        }

        if (ContainsAny(lower, "kkbox"))
        {
            displayName = "KKBOX";
            return true;
        }

        if (ContainsAny(lower, "linemusic", "line.music", "line-music"))
        {
            displayName = "LINE MUSIC";
            return true;
        }

        if (ContainsAny(lower, "yandexmusic", "yandex.music", "yandex-music", "yandex_music"))
        {
            displayName = "Yandex Music";
            return true;
        }

        // ===== 4. 本地 / Hi-Fi 无损与系统播放器（9） =====

        if (ContainsAny(lower, "foobar2000", "peterpawlowski.foobar2000"))
        {
            displayName = "foobar2000";
            return true;
        }

        if (ContainsAny(lower, "musicbee"))
        {
            displayName = "MusicBee";
            return true;
        }

        if (ContainsAny(lower, "aimp3", "aimp4", "aimp5") || HasToken(tokens, "aimp"))
        {
            displayName = "AIMP";
            return true;
        }

        if (ContainsAny(lower, "microsoft.zunemusic", "zunemusic", "wmplayer", "windowsmediaplayer"))
        {
            displayName = Loc.Pick("Media Player", "媒体播放器");
            return true;
        }

        if (ContainsAny(lower, "audirvana", "audirvanastudio", "audirvanaorigin"))
        {
            displayName = "Audirvāna";
            return true;
        }

        if (ContainsAny(lower, "dopamine"))
        {
            displayName = "Dopamine";
            return true;
        }

        if (ContainsAny(lower, "mediamonkey", "mediamonkeyengine"))
        {
            displayName = "MediaMonkey";
            return true;
        }

        if (ContainsAny(lower, "strawberry"))
        {
            displayName = "Strawberry";
            return true;
        }

        if (ContainsAny(lower, "clementine"))
        {
            displayName = "Clementine";
            return true;
        }

        if (ContainsAny(lower, "winamp"))
        {
            displayName = "Winamp";
            return true;
        }

        if (ContainsAny(lower, "wacup"))
        {
            displayName = "WACUP";
            return true;
        }

        if (ContainsAny(lower, "jriver") || HasTokenPrefix(tokens, "mediacenter"))
        {
            displayName = "JRiver Media Center";
            return true;
        }

        if (ContainsAny(lower, "hqplayer"))
        {
            displayName = "HQPlayer";
            return true;
        }

        return false;
    }

    // =========================================================================
    // 2. 非阻塞有界缓存 + 在途去重 + 负缓存冷却
    // =========================================================================

    /// <summary>纯同步 O(1) 查表，绝不触发任何 Shell/Win32 提取；返回 true 表示命中有效缓存（含未过期负缓存）。</summary>
    public bool TryGetCachedIcon(string? sourceAppId, out ImageSource? icon)
    {
        icon = null;
        if (!TryMatchMusicPlatform(sourceAppId, out _))
            return false;

        var key = NormalizeCacheKey(sourceAppId!);
        var now = _clockMs();
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                if (entry.Icon is not null || now < entry.ExpiresAtMs)
                {
                    _cache[key] = entry with { LastAccessSeq = ++_accessSeq };
                    icon = entry.Icon;
                    return true;
                }
                _cache.Remove(key);
            }
        }
        return false;
    }

    /// <summary>
    /// 非阻塞获取白名单音乐播放器图标：
    /// - 命中缓存时立即 O(1) 返回冻结 <see cref="ImageSource"/>（零 Shell 调用、零分配）；
    /// - 缓存未命中时在后台独立 STA 线程执行一次提取（同 key 在途请求自动合并去重），完成后异步触发 <paramref name="onResolved"/>；
    /// - 非白名单或浏览器来源直接返回 null，不入缓存、不起线程。
    /// </summary>
    public ImageSource? GetOrRequestIcon(string? sourceAppId, Action<string, ImageSource?>? onResolved = null)
    {
        if (!TryMatchMusicPlatform(sourceAppId, out _))
            return null;

        var raw = sourceAppId!.Trim();
        var key = NormalizeCacheKey(raw);
        var now = _clockMs();
        var shouldStart = false;

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                if (entry.Icon is not null || now < entry.ExpiresAtMs)
                {
                    _cache[key] = entry with { LastAccessSeq = ++_accessSeq };
                    return entry.Icon;
                }
                _cache.Remove(key);
            }

            if (_inFlight.TryGetValue(key, out var waiters))
            {
                if (onResolved is not null && waiters.Count < MaxWaitersPerKey)
                    waiters.Add(onResolved);
                return null;
            }

            var newWaiters = new List<Action<string, ImageSource?>>(capacity: 2);
            if (onResolved is not null)
                newWaiters.Add(onResolved);
            _inFlight[key] = newWaiters;
            shouldStart = true;
        }

        if (shouldStart)
        {
            StartBackgroundStaExtraction(key, raw);
        }

        return null;
    }

    internal int CacheCount
    {
        get { lock (_gate) return _cache.Count; }
    }

    internal void ClearCacheForTest()
    {
        lock (_gate) _cache.Clear();
    }

    private void StartBackgroundStaExtraction(string key, string rawSourceAppId)
    {
        // 严格脱离调用线程（哪怕调用方恰好是 WPF UI STA 线程），在独立后台 STA 线程执行 Shell COM，
        // 避免阻塞 UI 渲染，且提取完毕线程即退出（零常驻空闲线程）。
        var thread = new Thread(() => RunBackgroundExtraction(key, rawSourceAppId))
        {
            Name = "Shima.ShellIconExtract",
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void RunBackgroundExtraction(string key, string rawSourceAppId)
    {
        ImageSource? resolved = null;
        var acquired = false;
        try
        {
            _extractConcurrency.Wait();
            acquired = true;
            resolved = _extractor(rawSourceAppId);
            if (resolved is { CanFreeze: true, IsFrozen: false })
            {
                resolved.Freeze();
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[icon-resolver] 提取播放器图标失败 ({rawSourceAppId}): {ex.GetType().Name} - {ex.Message}");
            resolved = null;
        }
        finally
        {
            if (acquired)
            {
                try { _extractConcurrency.Release(); } catch (Exception swallowedEx) { Diag.RecordSwallowed("MusicPlayerIconResolver", swallowedEx); }
            }
        }

        List<Action<string, ImageSource?>>? waiters;
        var now = _clockMs();
        lock (_gate)
        {
            StoreCacheLocked(key, resolved, now);
            _inFlight.Remove(key, out waiters);
        }

        if (waiters is not null)
        {
            for (var i = 0; i < waiters.Count; i++)
            {
                try
                {
                    waiters[i](rawSourceAppId, resolved);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[icon-resolver] 图标回调异常: {ex.Message}");
                }
            }
        }
    }

    private void StoreCacheLocked(string key, ImageSource? icon, long nowMs)
    {
        if (!_cache.ContainsKey(key) && _cache.Count >= _maxEntries)
        {
            EvictLocked(nowMs);
        }

        var expiresAt = icon is not null ? long.MaxValue : nowMs + _negativeCacheTtlMs;
        _cache[key] = new CacheEntry(icon, expiresAt, ++_accessSeq);
    }

    private void EvictLocked(long nowMs)
    {
        // 先清理过期的负缓存条目
        List<string>? expired = null;
        foreach (var kv in _cache)
        {
            if (kv.Value.Icon is null && nowMs >= kv.Value.ExpiresAtMs)
            {
                expired ??= new List<string>();
                expired.Add(kv.Key);
            }
        }
        if (expired is not null)
        {
            for (var i = 0; i < expired.Count; i++)
                _cache.Remove(expired[i]);
        }

        if (_cache.Count < _maxEntries) return;

        // 仍满则淘汰最久未访问（LRU）条目
        string? oldestKey = null;
        var oldestSeq = long.MaxValue;
        foreach (var kv in _cache)
        {
            if (kv.Value.LastAccessSeq < oldestSeq)
            {
                oldestSeq = kv.Value.LastAccessSeq;
                oldestKey = kv.Key;
            }
        }
        if (oldestKey is not null)
            _cache.Remove(oldestKey);
    }

    // =========================================================================
    // 3. 同步 STA 提取入口（供离线测试与 2x 实机截图校验调用；生产路径统一走 GetOrRequestIcon）
    // =========================================================================

    /// <summary>
    /// 同步从本机 Windows Shell 提取白名单音乐播放器图标（返回冻结 <see cref="BitmapSource"/>）。
    /// 若当前线程非 STA，自动在临时 STA 线程执行并等待完成。生产代码请勿在 UI 线程调用此方法。
    /// </summary>
    public static BitmapSource? TryExtractLocalIcon(string? sourceAppId, int pixelSize = DefaultIconPixelSize)
    {
        if (!TryMatchMusicPlatform(sourceAppId, out _))
            return null;

        var raw = sourceAppId!.Trim();
        var size = Math.Clamp(pixelSize, 16, 256);

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return ExtractLocalIconOnCurrentSta(raw, size);

        BitmapSource? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = ExtractLocalIconOnCurrentSta(raw, size);
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
                result = null;
            }
        })
        {
            Name = "Shima.ShellIconExtractSync",
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(5)) ? result : null;
    }

    // =========================================================================
    // 4. 三类 SMTC AUMID 解析 + IShellItemImageFactory 原生提取（仅在 STA 线程执行）
    // =========================================================================

    private static BitmapSource? ExtractLocalIconOnCurrentSta(string rawSourceAppId, int size)
    {
        if (string.IsNullOrWhiteSpace(rawSourceAppId)) return null;
        var raw = rawSourceAppId.Trim().Trim('"');
        if (raw.Length == 0 || raw.IndexOfAny(['\r', '\n', '\0']) >= 0) return null;

        // 形态 (a): Packaged UWP / Store / MSIX AUMID（含 '!'）
        if (raw.Contains('!'))
        {
            if (!IsSafeAppsFolderAumid(raw)) return null;
            return ExtractViaShellItem($@"shell:AppsFolder\{raw}", size);
        }

        // 形态 (b1): KnownFolder GUID 路径（如 {6D809377-...}\NetEase\CloudMusic\cloudmusic.exe）
        if (raw.StartsWith('{'))
        {
            var expanded = TryExpandKnownFolderPath(raw);
            if (!string.IsNullOrEmpty(expanded) && IsSafeLocalExePath(expanded) && File.Exists(expanded))
            {
                var fromExpanded = ExtractViaShellItem(expanded, size);
                if (fromExpanded is not null) return fromExpanded;
            }

            var fallbackFile = Path.GetFileName(raw);
            if (!string.IsNullOrWhiteSpace(fallbackFile))
            {
                var fromFallback = TryExtractFromBareExeName(fallbackFile, size);
                if (fromFallback is not null) return fromFallback;
            }
            return null;
        }

        // 形态 (b2): 完整本机绝对路径
        if (Path.IsPathRooted(raw))
        {
            if (IsSafeLocalExePath(raw) && File.Exists(raw))
            {
                var direct = ExtractViaShellItem(raw, size);
                if (direct is not null) return direct;
            }

            var fileName = Path.GetFileName(raw);
            if (!string.IsNullOrWhiteSpace(fileName))
                return TryExtractFromBareExeName(fileName, size);

            return null;
        }

        // 形态 (c): 裸 Win32 可执行文件名或短别名（如 cloudmusic.exe / Spotify.exe / inflink）
        if (IsSafeAppsFolderAumid(raw))
        {
            var fromAppsFolder = ExtractViaShellItem($@"shell:AppsFolder\{raw}", size);
            if (fromAppsFolder is not null) return fromAppsFolder;
        }

        return TryExtractFromBareExeName(raw, size);
    }

    private static BitmapSource? TryExtractFromBareExeName(string rawName, int size)
    {
        foreach (var exeName in GetCandidateExeNames(rawName))
        {
            var exePath = TryLocateExecutablePath(exeName);
            if (string.IsNullOrEmpty(exePath)) continue;

            var icon = ExtractViaShellItem(exePath, size);
            if (icon is not null) return icon;
        }

        return null;
    }

    private static string? TryLocateExecutablePath(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        // 1) 正在运行的同名进程（最准确，适配用户任意自定义安装目录）
        var fromRunning = TryLocateFromRunningProcess(exeName);
        if (!string.IsNullOrEmpty(fromRunning))
            return fromRunning;

        // 2) Windows Registry App Paths（HKCU 优先，其次 HKLM）
        var fromReg = LookupAppPathRegistry(exeName);
        if (!string.IsNullOrEmpty(fromReg) && IsSafeLocalExePath(fromReg) && File.Exists(fromReg))
            return fromReg;

        // 3) 常见音乐播放器默认安装路径
        foreach (var candidate in GetKnownInstallCandidates(exeName))
        {
            if (IsSafeLocalExePath(candidate) && File.Exists(candidate))
                return candidate;
        }

        // 4) 开始菜单 .lnk 快捷方式目标解析（兼容 D:\Apps 等自定义目录且未运行的播放器）
        var fromShortcut = LookupStartMenuShortcut(exeName);
        if (!string.IsNullOrEmpty(fromShortcut) && IsSafeLocalExePath(fromShortcut) && File.Exists(fromShortcut))
            return fromShortcut;

        return null;
    }

    private static string? TryLocateFromRunningProcess(string exeName)
    {
        var procName = StripExeSuffix(exeName);
        if (string.IsNullOrWhiteSpace(procName)) return null;

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(procName);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
            return null;
        }

        try
        {
            for (var i = 0; i < processes.Length; i++)
            {
                var p = processes[i];
                try
                {
                    var pid = (uint)p.Id;
                    var imagePath = TryQueryProcessImagePath(pid);
                    if (!string.IsNullOrEmpty(imagePath) && IsSafeLocalExePath(imagePath) && File.Exists(imagePath))
                        return imagePath;
                }
                catch (Exception ex)
                {
                    Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
                    // 提权进程或已退出进程直接跳过
                }
            }
        }
        finally
        {
            for (var i = 0; i < processes.Length; i++)
            {
                try { processes[i].Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("MusicPlayerIconResolver", ex); }
            }
        }

        return null;
    }

    private static string? TryQueryProcessImagePath(uint pid)
    {
        if (pid == 0) return null;

        var hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;

        try
        {
            var buf = new char[512];
            var len = (uint)buf.Length;
            var ok = NativeMethods.QueryFullProcessImageName(hProc, 0, buf, ref len);
            if (!ok && Marshal.GetLastWin32Error() == ErrorInsufficientBuffer)
            {
                buf = new char[2048];
                len = (uint)buf.Length;
                ok = NativeMethods.QueryFullProcessImageName(hProc, 0, buf, ref len);
            }

            if (ok && len > 0)
                return new string(buf, 0, (int)len);
        }
        catch (Exception ex) { Diag.RecordSwallowed("MusicPlayerIconResolver", ex); }
        finally
        {
            _ = NativeMethods.CloseHandle(hProc);
        }

        return null;
    }

    private static BitmapSource? ExtractViaShellItem(string parsingName, int size)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var iid = IID_IShellItemImageFactory;
            var hr = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, in iid, out factory);
            if (hr != 0 || factory is null)
                return null;

            hr = factory.GetImage(new SIZE(size, size), SIIGBF.IconOnly | SIIGBF.BiggerSizeOk, out hBitmap);
            if ((hr != 0 || hBitmap == IntPtr.Zero))
            {
                if (hBitmap != IntPtr.Zero)
                {
                    DeleteObject(hBitmap);
                    hBitmap = IntPtr.Zero;
                }

                hr = factory.GetImage(new SIZE(size, size), SIIGBF.IconOnly, out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero)
                    return null;
            }

            return ConvertHBitmapToFrozenBgra32(hBitmap);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (factory is not null && Marshal.IsComObject(factory))
                Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// 通过 32 位 BGRA <c>GetDIBits</c> 读取 <c>HBITMAP</c> 像素并转为冻结 WPF <see cref="BitmapSource"/>。
    /// 绝不使用会丢失透明通道的 GDI+ <c>Image.FromHbitmap</c>；自动识别预乘 BGRA 并无损去预乘为标准 <see cref="PixelFormats.Bgra32"/>；
    /// 空白/全零透明位图直接拒绝返回 null。
    /// </summary>
    private static BitmapSource? ConvertHBitmapToFrozenBgra32(IntPtr hBitmap)
    {
        if (hBitmap == IntPtr.Zero) return null;

        if (GetObjectW(hBitmap, Marshal.SizeOf<BITMAP>(), out var bm) == 0)
            return null;

        var width = bm.bmWidth;
        var height = Math.Abs(bm.bmHeight);
        if (width <= 0 || height <= 0 || width > MaxIconDimension || height > MaxIconDimension)
            return null;

        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };

        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        try
        {
            var lines = GetDIBits(hdc, hBitmap, 0, (uint)height, pixels, ref bmi, 0);
            if (lines == 0) return null;
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, hdc);
        }

        return CreateFrozenBgra32FromPixels(width, height, pixels);
    }

    /// <summary>
    /// 纯像素转换与空白校验（内部可见，供单元测试确定性验证去预乘、透明通道保留与全零透明拒绝）。
    /// </summary>
    internal static BitmapSource? CreateFrozenBgra32FromPixels(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || width > MaxIconDimension || height > MaxIconDimension)
            return null;

        var expectedLength = checked(width * height * 4);
        if (pixels is null || pixels.Length < expectedLength)
            return null;

        var nonZeroAlpha = 0;
        var looksPremultiplied = true;

        for (var i = 0; i < expectedLength; i += 4)
        {
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];
            var a = pixels[i + 3];

            if (a > 0) nonZeroAlpha++;
            if (b > a || g > a || r > a)
                looksPremultiplied = false;
        }

        // 拒绝空白/全零透明图标（防止损坏/占位句柄在 UI 上渲染为空心框）
        if (nonZeroAlpha == 0)
            return null;

        // IShellItemImageFactory 在 Windows 10/11 下通常返回预乘 PARGB：
        // 若直接喂给 PixelFormats.Bgra32，WPF 合成器会二次预乘导致圆角边缘发黑。
        // 此处按像素无损去预乘为标准 straight BGRA32，既保持 PixelFormats.Bgra32 又消除暗边。
        var output = new byte[expectedLength];
        if (looksPremultiplied)
        {
            for (var i = 0; i < expectedLength; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 0)
                {
                    output[i] = 0;
                    output[i + 1] = 0;
                    output[i + 2] = 0;
                    output[i + 3] = 0;
                }
                else if (a == 255)
                {
                    output[i] = pixels[i];
                    output[i + 1] = pixels[i + 1];
                    output[i + 2] = pixels[i + 2];
                    output[i + 3] = 255;
                }
                else
                {
                    var half = a >> 1;
                    output[i] = (byte)Math.Min(255, (pixels[i] * 255 + half) / a);
                    output[i + 1] = (byte)Math.Min(255, (pixels[i + 1] * 255 + half) / a);
                    output[i + 2] = (byte)Math.Min(255, (pixels[i + 2] * 255 + half) / a);
                    output[i + 3] = a;
                }
            }
        }
        else
        {
            Buffer.BlockCopy(pixels, 0, output, 0, expectedLength);
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96.0,
            96.0,
            PixelFormats.Bgra32,
            palette: null,
            output,
            width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // =========================================================================
    // 5. 路径 / 快捷方式 / 注册表辅助（全部拒绝 UNC/网络路径与路径穿越）
    // =========================================================================

    private static string NormalizeCacheKey(string sourceAppId)
        => sourceAppId.Trim().Trim('"').ToLowerInvariant();

    private static string ExtractFileNameLower(string lower)
    {
        var slash = lower.LastIndexOfAny(['\\', '/']);
        var name = slash >= 0 ? lower[(slash + 1)..] : lower;
        var space = name.IndexOf(' ');
        if (space > 0 && name[..space].EndsWith(".exe", StringComparison.Ordinal))
            name = name[..space];
        return name;
    }

    private static string StripExeSuffix(string value)
        => value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;

    private static string[] SplitTokens(string lower)
        => lower.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);

    private static bool HasToken(string[] tokens, string target)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i] == target) return true;
        }
        return false;
    }

    private static bool HasTokenPrefix(string[] tokens, string prefix)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool ContainsAny(string lower, params string[] patterns)
    {
        for (var i = 0; i < patterns.Length; i++)
        {
            if (lower.Contains(patterns[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsSafeAppsFolderAumid(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 256) return false;
        if (raw.Contains("..", StringComparison.Ordinal)) return false;

        foreach (var c in raw)
        {
            if (!(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '!'))
                return false;
        }
        return true;
    }

    internal static bool IsSafeLocalExePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Length < 4 || path.IndexOfAny(['\r', '\n', '\0', '"']) >= 0) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
        if (path.IndexOf(':', 2) >= 0) return false;
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<string> GetCandidateExeNames(string sourceAppId)
    {
        var lower = sourceAppId.ToLowerInvariant();
        if (ContainsAny(lower, "cloudmusic", "netease.cloudmusic", "neteasecloudmusic", "orpheus", "inflink"))
            return ["cloudmusic.exe"];
        if (ContainsAny(lower, "qqmusic"))
            return ["QQMusic.exe"];
        if (ContainsAny(lower, "kugouconcept", "kgconcept"))
            return ["KuGouConcept.exe", "KuGou.exe"];
        if (ContainsAny(lower, "kugou", "kgmusic"))
            return ["KuGou.exe"];
        if (ContainsAny(lower, "kwmusic", "kuwo"))
            return ["kwmusic.exe"];
        if (ContainsAny(lower, "sodamusic", "qishui", "douyinmusic", "luna.music"))
            return ["SodaMusic.exe", "sodamusic.exe"];
        if (ContainsAny(lower, "spotify"))
            return ["Spotify.exe"];
        if (ContainsAny(lower, "yesplaymusic"))
            return ["YesPlayMusic.exe"];
        if (ContainsAny(lower, "lx-music", "lxmusic"))
            return ["lx-music-desktop.exe"];
        if (ContainsAny(lower, "musicfree"))
            return ["MusicFree.exe"];
        if (ContainsAny(lower, "foobar2000"))
            return ["foobar2000.exe"];
        if (ContainsAny(lower, "musicbee"))
            return ["MusicBee.exe"];
        if (ContainsAny(lower, "aimp"))
            return ["AIMP.exe"];

        var file = Path.GetFileName(sourceAppId.Trim().Trim('"'));
        if (!string.IsNullOrWhiteSpace(file)
            && !file.Contains('!')
            && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return [file];
            return [file + ".exe"];
        }

        return [];
    }

    private static IEnumerable<string> GetKnownInstallCandidates(string exeName)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (exeName.Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "NetEase", "CloudMusic", "cloudmusic.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "NetEase", "CloudMusic", "cloudmusic.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "NetEase", "CloudMusic", "cloudmusic.exe");
        }
        else if (exeName.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(roaming)) yield return Path.Combine(roaming, "Spotify", "Spotify.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Microsoft", "WindowsApps", "Spotify.exe");
        }
        else if (exeName.Equals("QQMusic.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "Tencent", "QQMusic", "QQMusic.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "Tencent", "QQMusic", "QQMusic.exe");
        }
        else if (exeName.Equals("KuGou.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "KuGou", "KGMusic", "KuGou.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "KuGou", "KGMusic", "KuGou.exe");
        }
        else if (exeName.Equals("SodaMusic.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "SodaMusic", "SodaMusic.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "SodaMusic", "SodaMusic.exe");
        }
        else if (exeName.Equals("foobar2000.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "foobar2000", "foobar2000.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "foobar2000", "foobar2000.exe");
        }
        else if (exeName.Equals("MusicBee.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "MusicBee", "MusicBee.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "MusicBee", "MusicBee.exe");
        }
    }

    private static string? LookupAppPathRegistry(string exeName)
    {
        var subKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(subKey);
                if (key?.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    var expanded = NormalizeShortcutTargetPath(value);
                    if (!string.IsNullOrEmpty(expanded) && expanded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        return expanded;
                }
            }
            catch (Exception ex) { Diag.RecordSwallowed("MusicPlayerIconResolver", ex); }
        }
        return null;
    }

    private static string? LookupStartMenuShortcut(string exeName)
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        ];

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var lnkName = Path.GetFileNameWithoutExtension(lnk);
                    if (lnkName.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        || lnkName.Contains("卸载", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var target = TryReadShortcutTarget(lnk);
                    if (string.IsNullOrWhiteSpace(target)) continue;

                    if (string.Equals(Path.GetFileName(target), exeName, StringComparison.OrdinalIgnoreCase))
                        return target;
                }
            }
            catch (Exception ex) { Diag.RecordSwallowed("MusicPlayerIconResolver", ex); }
        }

        return null;
    }

    private static string? TryExpandKnownFolderPath(string raw)
    {
        var closeBrace = raw.IndexOf('}');
        if (closeBrace <= 1 || closeBrace + 1 >= raw.Length) return null;

        var guidText = raw[1..closeBrace];
        if (!Guid.TryParse(guidText, out var folderId)) return null;

        var tail = raw[(closeBrace + 1)..].TrimStart('\\', '/');
        if (string.IsNullOrWhiteSpace(tail) || tail.Contains("..", StringComparison.Ordinal))
            return null;

        IntPtr ptr = IntPtr.Zero;
        try
        {
            var hr = SHGetKnownFolderPath(in folderId, 0, IntPtr.Zero, out ptr);
            var baseDir = hr == 0 && ptr != IntPtr.Zero ? Marshal.PtrToStringUni(ptr) : null;
            return string.IsNullOrWhiteSpace(baseDir) ? null : Path.Combine(baseDir, tail);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
            return null;
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
        }
    }

    internal static string? NormalizeShortcutTargetPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"')).Trim().Trim('"');
        return string.IsNullOrEmpty(expanded) ? null : expanded;
    }

    private static string? TryReadShortcutTarget(string linkPath)
    {
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(linkPath, 0);

            var buffer = new char[1024];
            link.GetPath(buffer, buffer.Length, IntPtr.Zero, 4);

            var end = Array.IndexOf(buffer, '\0');
            var raw = new string(buffer, 0, end < 0 ? buffer.Length : end);
            return NormalizeShortcutTargetPath(raw);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MusicPlayerIconResolver", ex);
            return null;
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link))
                Marshal.ReleaseComObject(link);
        }
    }

    // =========================================================================
    // 6. 原生 Win32 / Shell COM 声明
    // =========================================================================

    [Flags]
    private enum SIIGBF : uint
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10,
        CropToSquare = 0x20,
        WideThumbnails = 0x40,
        IconBackground = 0x80,
        ScaleUp = 0x100,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE(int cx, int cy)
    {
        public int cx = cx;
        public int cy = cy;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        in Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(
        in Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObjectW(IntPtr hObject, int nCount, out BITMAP lpObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbmp,
        uint uStartScan,
        uint cScanLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbi,
        uint uUsage);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport,
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile,
            int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszIconPath,
            int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport,
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName,
            [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
