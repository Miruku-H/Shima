using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Core;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Shima.Providers.Media;

/// <summary>单次封面准备（读取、哈希去重与解码）的不可变结果。</summary>
internal readonly record struct MediaArtworkOutcome(
    bool Updated,
    bool Cleared,
    string? Hash,
    ImageSource? Image,
    Color? Accent,
    byte[]? Bytes);

/// <summary>刷新首帧（120ms 预算内）的封面解析结果，超时时携带后台任务供延迟提交。</summary>
internal readonly record struct InitialArtworkResolution(
    bool ArtReady,
    bool InitialTrackChanged,
    string BaselineThumbHash,
    MediaArtworkOutcome Outcome,
    Task<MediaArtworkOutcome> Task);

/// <summary>封面追查期间读到的精简曲目身份快照，用于检测追查期间是否已切歌。</summary>
internal readonly record struct ChaseTrackIdentity(
    string Title,
    string Artist,
    string SearchArtist,
    string Album,
    string SourceAppId,
    string Genre,
    IRandomAccessStreamReference? Thumbnail);

/// <summary>追查步进时向协调器核对当前缓存曲目身份的判定结果。</summary>
internal readonly record struct ChaseInspectionResult(
    bool Valid,
    bool TrackChanged,
    long Generation,
    string BaselineHash,
    string Title,
    string Artist,
    string Genre);

/// <summary>追查耗尽后，同专辑相同封面的兜底采信状态。</summary>
internal readonly record struct SameAlbumFallbackState(
    bool NeedsAccept,
    long Generation,
    string Title,
    string Artist,
    string Genre);

/// <summary>在线专辑封面兜底拉取参数。</summary>
internal readonly record struct OnlineArtworkFallbackRequest(
    bool ShouldFetch,
    string Title,
    string Artist,
    string SearchArtist,
    string Genre,
    string? Album,
    TimeSpan? Duration);

/// <summary>在线专辑封面兜底拉取开始前的有效性检查结果。</summary>
internal readonly record struct OnlineArtworkBeginResult(
    bool Valid,
    long Generation,
    LyricsService? Lyrics);

/// <summary>超过 120ms 预算转入后台延迟提交的封面任务上下文。</summary>
internal readonly record struct DeferredArtworkRequest(
    GlobalSystemMediaTransportControlsSession Session,
    string Title,
    string Artist,
    string SearchArtist,
    string Album,
    TimeSpan? TrackDuration,
    string Genre,
    bool HasRealTitle,
    IRandomAccessStreamReference? Thumbnail,
    string BaselineThumbHash,
    bool HadTrackChange,
    long ExpectedArtVersion,
    Task<MediaArtworkOutcome> ArtTask);

/// <summary>延迟封面提交后的后续动作指示。</summary>
internal readonly record struct DeferredArtworkCommitResult(
    bool Matched,
    bool ShouldChase,
    bool ShouldFallbackArtwork);

/// <summary>
/// 封面内存缓存与版本状态容器（所有可变成员由协调器在其状态锁内访问，零额外锁争用）。
/// 负责维护解码后的冻结 <see cref="ImageSource"/>、主色、内容哈希、旧曲滞留基线哈希以及原始字节所有权。
/// </summary>
internal sealed class MediaArtworkCache
{
    public ImageSource? Artwork { get; private set; }
    public byte[]? ArtworkBytes { get; private set; }
    public Color? Accent { get; private set; }
    public string ThumbnailHash { get; private set; } = "";
    public string StaleTrackThumbHash { get; private set; } = "";
    public long ArtVersion { get; private set; }

    public bool HasBytes => ArtworkBytes is { Length: > 0 };
    public bool HasImage => Artwork is not null;

    /// <summary>返回用于内容哈希去重的基线哈希（优先当前封面哈希，否则沿用切歌遗留哈希）。</summary>
    public string ResolveBaselineHash()
        => MediaCoverArtFetcher.ResolveBaselineHash(ThumbnailHash, StaleTrackThumbHash);

    /// <summary>清空当前展示的封面缓存（保留 <see cref="StaleTrackThumbHash"/> 供追查对比）。</summary>
    public void Clear()
    {
        Artwork = null;
        ArtworkBytes = null;
        Accent = null;
        ThumbnailHash = "";
    }

    /// <summary>彻底清空封面缓存与旧曲滞留哈希。</summary>
    public void ClearAll()
    {
        Clear();
        StaleTrackThumbHash = "";
    }

    /// <summary>切歌但新图未就绪时清空当前封面，同时记下旧曲哈希防止旧字节被误当新图。</summary>
    public void ClearForTrackSwitch(string prevThumbHash)
    {
        Clear();
        StaleTrackThumbHash = prevThumbHash;
    }

    /// <summary>将单次封面解析结果原子提交到缓存。</summary>
    public void Apply(MediaArtworkOutcome outcome, bool retainBytes)
    {
        if (outcome.Cleared)
        {
            ClearAll();
        }
        else if (outcome.Updated)
        {
            ThumbnailHash = outcome.Hash!;
            StaleTrackThumbHash = "";
            Artwork = outcome.Image;
            ArtworkBytes = retainBytes ? outcome.Bytes : null;
            Accent = outcome.Accent;
        }
    }

    /// <summary>测试辅助：直接写入解码图与主色。</summary>
    public void ApplyDirectForTest(ImageSource? image, Color? accent)
    {
        Artwork = image;
        Accent = accent;
    }

    /// <summary>应用在线兜底拉取到的专辑封面与主色。</summary>
    public void ApplyOnlineFallback(ImageSource image, Color? accent, byte[] bytes, bool retainBytes)
    {
        Artwork = image;
        ArtworkBytes = retainBytes ? bytes : null;
        Accent = accent;
    }

    /// <summary>取出用于落盘的封面原始字节，并释放缓存中的字节引用。</summary>
    public byte[]? TakeBytesForRecord(byte[]? freshBytes)
    {
        var bytes = freshBytes is { Length: > 0 } ? freshBytes : ArtworkBytes;
        ArtworkBytes = null;
        return bytes;
    }

    /// <summary>在暂停/待落盘阶段暂存原始封面字节，供恢复播放时写入最近播放。</summary>
    public void RetainBytesIfPresent(byte[]? freshBytes)
    {
        if (freshBytes is { Length: > 0 })
            ArtworkBytes = freshBytes;
    }

    /// <summary>显式释放暂存的原始封面字节以降低常驻内存。</summary>
    public void DropBytes() => ArtworkBytes = null;

    /// <summary>递增封面提交代次，用于过滤过期的延迟封面回填。</summary>
    public long NextVersion() => ++ArtVersion;
}

/// <summary>
/// 封面抓取器与主会话协调器之间的解耦宿主接口，避免反向依赖具体 Provider 实现。
/// </summary>
internal interface IMediaArtworkCoordinator
{
    bool IsDisposed { get; }
    Task<bool> TryEnterRefreshGateAsync(int timeoutMs);
    void ExitRefreshGateAndDrainPending();
    GlobalSystemMediaTransportControlsSession? GetCurrentSession();
    ChaseInspectionResult InspectChaseState(GlobalSystemMediaTransportControlsSession session, ChaseTrackIdentity observed);
    void RequestFullRefresh();
    void OnArtworkDecoded(string hash);
    bool TryCommitChaseArtwork(
        GlobalSystemMediaTransportControlsSession session,
        long generation,
        string title,
        string artist,
        string genre,
        MediaArtworkOutcome outcome,
        bool isSameAlbumFallback);
    SameAlbumFallbackState TryGetSameAlbumFallbackState(GlobalSystemMediaTransportControlsSession session);
    bool IsTrackChangedDuringSameAlbumFallback(GlobalSystemMediaTransportControlsSession session, ChaseTrackIdentity observed);
    OnlineArtworkFallbackRequest TryGetOnlineFallbackRequest();
    OnlineArtworkBeginResult TryBeginOnlineFallback(
        string title,
        string artist,
        string searchArtist,
        string genre,
        string? album,
        TimeSpan? duration);
    void TryCommitOnlineFallback(
        LyricsService lyrics,
        long generation,
        string title,
        string artist,
        string genre,
        ImageSource image,
        Color? accent,
        byte[] bytes);
    DeferredArtworkCommitResult TryCommitDeferredArtwork(
        DeferredArtworkRequest request,
        MediaArtworkOutcome outcome,
        Action cancelChaseBeforePublish);
    void LogDiag(string category, string message);
}

/// <summary>
/// 媒体封面抓取、缩略图流读取（带超时取消与原生流防泄漏）、内容哈希去重、
/// 跨线程冻结解码与主色提取、渐进追查及在线兜底拉取器。
/// </summary>
internal sealed class MediaCoverArtFetcher
{
    /// <summary>
    /// 追查缩略图的间隔（毫秒，逐次递增）。累计约 15 秒。
    /// 前几档对付"换歌时播放器晚几百毫秒才换图"；后两档是给图还在下载的情形留的 ——
    /// 流媒体播放器首次播一首歌时，封面可能要好几秒才落地。每一档只是一次属性读取，
    /// 成功或换歌立刻取消，所以尾巴拉长几乎不花什么。
    /// </summary>
    internal static readonly int[] ChaseDelaysMs = [180, 400, 800, 1500, 2600, 4000, 6000];

    /// <summary>单张缩略图允许读取的最大字节数（16 MB 防异常流 OOM）。</summary>
    internal const ulong MaxThumbnailBytes = 16 * 1024 * 1024;

    /// <summary>首帧刷新同步等待封面解码的预算上限（毫秒）；超时即先发元数据再异步补图。</summary>
    internal const int InitialArtworkWaitBudgetMs = 120;

    private CancellationTokenSource? _chaseCts;

    /// <summary>纯判据：切歌初始读缩略图与追查期应当沿用的基线哈希，防止旧歌缩略图被当成新封面直接采信并取消追查。</summary>
    internal static string ResolveBaselineHash(string cachedThumbHash, string staleTrackThumbHash)
        => !string.IsNullOrEmpty(cachedThumbHash) ? cachedThumbHash : staleTrackThumbHash;

    /// <summary>纯判据：当前状态是否具备触发在线专辑封面兜底的条件。</summary>
    internal static bool ShouldRequestOnlineFallback(
        bool lyricsEnabled, bool hasRealTitle, bool hasCachedArtwork, bool hasThumbRef)
        => lyricsEnabled && hasRealTitle && !hasCachedArtwork && !hasThumbRef;

    /// <summary>计算封面原始字节的 8 字节 SHA-256 十六进制摘要，与 MediaProbe 保持同格式。</summary>
    internal static string ComputeContentHash(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes), 0, 8);

    /// <summary>
    /// 读取缩略图并在内容真的变化时解码（纯异步无共享可变状态，便于原子提交与独立测试）。
    /// </summary>
    internal static async Task<MediaArtworkOutcome> PrepareArtworkAsync(
        IRandomAccessStreamReference? thumbnail,
        string currentHash,
        TimeSpan timeout,
        Action<string>? onDecodedHash = null)
    {
        if (thumbnail is null)
        {
            return currentHash.Length == 0
                ? default
                : new MediaArtworkOutcome(Updated: false, Cleared: true, Hash: null, Image: null, Accent: null, Bytes: null);
        }

        var bytes = await ReadThumbnailBytesAsync(thumbnail, timeout).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return default;

        var hash = ComputeContentHash(bytes);
        if (hash == currentHash) return default;

        var (image, accent) = DecodeArtwork(bytes);

        // 解码失败时不记哈希（避免固化一次偶发失败），也不取消追查
        if (image is null) return default;

        onDecodedHash?.Invoke(hash);
        return new MediaArtworkOutcome(Updated: true, Cleared: false, Hash: hash, Image: image, Accent: accent, Bytes: bytes);
    }

    /// <summary>
    /// 在 120ms 预算内尝试完成首帧封面读取与解码；超时则立即返回未就绪结果并移交后台任务。
    /// </summary>
    internal static async Task<InitialArtworkResolution> ResolveInitialAsync(
        IRandomAccessStreamReference? thumbnail,
        string baselineThumbHash,
        bool skipArtworkIo,
        bool initialTrackChanged,
        TimeSpan timeout,
        Action<string>? onDecodedHash = null)
    {
        if (skipArtworkIo)
        {
            return new InitialArtworkResolution(
                ArtReady: true,
                InitialTrackChanged: false,
                BaselineThumbHash: baselineThumbHash,
                Outcome: default,
                Task: Task.FromResult(default(MediaArtworkOutcome)));
        }

        var artTask = PrepareArtworkAsync(thumbnail, baselineThumbHash, timeout, onDecodedHash);
        MediaArtworkOutcome artOutcome = default;
        var artReady = true;

        if (thumbnail is not null)
        {
            var done = await Task.WhenAny(artTask, Task.Delay(InitialArtworkWaitBudgetMs)).ConfigureAwait(false);
            if (done == artTask)
            {
                artOutcome = await artTask.ConfigureAwait(false);
            }
            else
            {
                artReady = false;
            }
        }
        else
        {
            artOutcome = await artTask.ConfigureAwait(false);
        }

        return new InitialArtworkResolution(artReady, initialTrackChanged, baselineThumbHash, artOutcome, artTask);
    }

    /// <summary>
    /// 带双阶段超时保护读取 WinRT 缩略图流字节；超时后主动取消底层操作并在异步完成时安全 Dispose 流句柄。
    /// </summary>
    internal static async Task<byte[]?> ReadThumbnailBytesAsync(
        IRandomAccessStreamReference thumbnail,
        TimeSpan timeout)
    {
        try
        {
            var openOp = thumbnail.OpenReadAsync();
            var openTask = openOp.AsTask();
            IRandomAccessStreamWithContentType stream;
            try
            {
                stream = await openTask.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                try { openOp.Cancel(); } catch { }
                _ = openTask.ContinueWith(
                    static t =>
                    {
                        if (t.IsCompletedSuccessfully)
                        {
                            try { t.Result?.Dispose(); } catch { }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return null;
            }

            using (stream)
            {
                if (stream.Size == 0 || stream.Size > MaxThumbnailBytes) return null;

                var requested = (uint)stream.Size;
                using var reader = new DataReader(stream);
                var loadOp = reader.LoadAsync(requested);
                uint loaded;
                try
                {
                    loaded = await loadOp.AsTask().WaitAsync(timeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    try { loadOp.Cancel(); } catch { }
                    return null;
                }

                if (loaded == 0) return null;

                var bytes = new byte[loaded];
                reader.ReadBytes(bytes);
                reader.DetachStream();
                return bytes;
            }
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
            System.Diagnostics.Debug.WriteLine($"[media] 缩略图读取失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>将封面字节按 192px 宽度解码为跨线程冻结的 WPF 位图并提取主色。</summary>
    internal static (ImageSource? Image, Color? Accent) DecodeArtwork(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 192;   // 展开态最大只用到 88px，192 足够且省内存
            bitmap.EndInit();
            bitmap.Freeze();                 // 冻结后可跨线程传给 UI

            return (bitmap, ArtworkColor.Extract(bitmap));
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
            System.Diagnostics.Debug.WriteLine($"[media] 封面解码失败: {ex.Message}");
            return (null, null);
        }
    }

    /// <summary>启动渐进式缩略图追查（自动取消上一轮未结束的追查）。</summary>
    internal void StartChase(IMediaArtworkCoordinator host, TimeSpan winRtCallTimeout)
    {
        CancelChase();
        if (host.IsDisposed) return;

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _chaseCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        if (host.IsDisposed)
        {
            CancelChase();
            return;
        }

        RunChaseLoopAsync(host, winRtCallTimeout, cts.Token).SafeFireAndForget("Media.ChaseArtwork");
    }

    /// <summary>原子取消并释放当前追查任务的取消令牌。</summary>
    internal void CancelChase()
    {
        var cts = Interlocked.Exchange(ref _chaseCts, null);
        if (cts is null) return;

        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    /// <summary>等待超过 120ms 预算的延迟封面完成，并交由协调器提交或继续触发追查/在线兜底。</summary>
    internal async Task CompleteDeferredAsync(
        IMediaArtworkCoordinator host,
        DeferredArtworkRequest request,
        TimeSpan winRtCallTimeout)
    {
        try
        {
            var artOutcome = await request.ArtTask.ConfigureAwait(false);
            if (host.IsDisposed) return;

            var commit = host.TryCommitDeferredArtwork(request, artOutcome, CancelChase);
            if (!commit.Matched) return;

            if (!artOutcome.Updated && !artOutcome.Cleared && commit.ShouldChase)
            {
                StartChase(host, winRtCallTimeout);
            }

            if (commit.ShouldFallbackArtwork)
            {
                _ = FetchOnlineFallbackAsync(
                    host,
                    request.Title,
                    request.Artist,
                    request.SearchArtist,
                    request.Genre,
                    request.Album,
                    request.TrackDuration);
            }
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
            System.Diagnostics.Debug.WriteLine($"[media] 延迟封面加载失败: {ex.Message}");
            host.LogDiag("art-deferred", $"延迟封面加载失败 ({ex.GetType().Name}): {ex.Message}");
        }
    }

    /// <summary>在几个递增的时刻重查缩略图，直到它真的换了图、检测到切歌或次数用尽并尝试同专辑/在线兜底。</summary>
    private async Task RunChaseLoopAsync(
        IMediaArtworkCoordinator host,
        TimeSpan winRtCallTimeout,
        CancellationToken ct)
    {
        foreach (var delay in ChaseDelaysMs)
        {
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            if (host.IsDisposed || ct.IsCancellationRequested) return;

            var session = host.GetCurrentSession();
            if (session is null) return;

            // 与 RefreshAsync 共用闸门，避免并发改缓存字段
            if (!await host.TryEnterRefreshGateAsync(400).ConfigureAwait(false)) continue;

            try
            {
                if (host.IsDisposed || ct.IsCancellationRequested || !ReferenceEquals(session, host.GetCurrentSession()))
                    return;

                var identity = await TryReadTrackIdentityAsync(session, winRtCallTimeout).ConfigureAwait(false);
                if (identity is not { } observed) continue;

                var inspection = host.InspectChaseState(session, observed);
                if (!inspection.Valid) return;

                if (inspection.TrackChanged)
                {
                    // 追查封面时已发现曲目切换（可能错过 MediaPropertiesChanged）：立刻转交完整刷新并退出追查
                    host.RequestFullRefresh();
                    return;
                }

                var outcome = await PrepareArtworkAsync(
                    observed.Thumbnail,
                    inspection.BaselineHash,
                    winRtCallTimeout,
                    host.OnArtworkDecoded).ConfigureAwait(false);
                if (!outcome.Updated && !outcome.Cleared) continue;

                var committed = host.TryCommitChaseArtwork(
                    session,
                    inspection.Generation,
                    inspection.Title,
                    inspection.Artist,
                    inspection.Genre,
                    outcome,
                    isSameAlbumFallback: false);

                if (committed && outcome.Updated)
                    return;
            }
            catch (Exception ex)
            {
                // 含 TimeoutException：放弃这一步，闸门在 finally 中释放
                Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
                System.Diagnostics.Debug.WriteLine($"[media] 追查缩略图失败: {ex.Message}");
            }
            finally
            {
                host.ExitRefreshGateAndDrainPending();
            }
        }

        // 同专辑连续切歌兜底：若追查全部耗尽仍无新封面，且播放器依然返回与旧歌一致的有效缩略图，
        // 说明两首歌本来共用同一张专辑封面，此时补采信它，避免同专辑曲目永久停在空白音符。
        if (!host.IsDisposed && !ct.IsCancellationRequested)
        {
            var sameAlbumSession = host.GetCurrentSession();
            if (sameAlbumSession is not null && await host.TryEnterRefreshGateAsync(400).ConfigureAwait(false))
            {
                try
                {
                    var state = host.TryGetSameAlbumFallbackState(sameAlbumSession);
                    if (state.NeedsAccept)
                    {
                        var identity = await TryReadTrackIdentityAsync(sameAlbumSession, winRtCallTimeout).ConfigureAwait(false);
                        if (identity is { } observed)
                        {
                            if (host.IsTrackChangedDuringSameAlbumFallback(sameAlbumSession, observed))
                            {
                                host.RequestFullRefresh();
                                return;
                            }

                            if (observed.Thumbnail is not null)
                            {
                                var sameOutcome = await PrepareArtworkAsync(
                                    observed.Thumbnail,
                                    currentHash: "",
                                    winRtCallTimeout,
                                    host.OnArtworkDecoded).ConfigureAwait(false);
                                if (sameOutcome.Updated)
                                {
                                    var committed = host.TryCommitChaseArtwork(
                                        sameAlbumSession,
                                        state.Generation,
                                        state.Title,
                                        state.Artist,
                                        state.Genre,
                                        sameOutcome,
                                        isSameAlbumFallback: true);
                                    if (committed)
                                        return;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
                }
                finally
                {
                    host.ExitRefreshGateAndDrainPending();
                }
            }
        }

        // 追查用尽后如果依然没有封面，且用户开启了歌词/联网权限且曲目名有效，尝试在线兜底拉取
        var fallbackReq = host.TryGetOnlineFallbackRequest();
        if (fallbackReq.ShouldFetch)
        {
            _ = FetchOnlineFallbackAsync(
                host,
                fallbackReq.Title,
                fallbackReq.Artist,
                fallbackReq.SearchArtist,
                fallbackReq.Genre,
                fallbackReq.Album,
                fallbackReq.Duration);
        }
    }

    /// <summary>带超时读取当前会话的精简曲目身份与缩略图引用（供封面追查检测切歌与同专辑兜底）。</summary>
    internal static async Task<ChaseTrackIdentity?> TryReadTrackIdentityAsync(
        GlobalSystemMediaTransportControlsSession session,
        TimeSpan timeout)
    {
        var props = await MediaPlayerLaunchResolver.TryGetMediaPropertiesWithTimeoutAsync(session, timeout).ConfigureAwait(false);
        if (props is null) return null;

        var appId = "";
        try { appId = (session.SourceAppUserModelId ?? "").Trim(); } catch { }
        var hasRealTitle = !string.IsNullOrWhiteSpace(props.Title);
        var title = hasRealTitle ? props.Title!.Trim() : Loc.Island.UnknownTrack;
        var (rawArtist, album) = NetEaseTrackResolver.NormalizeTrackMetadata(appId, props.Artist, props.AlbumTitle);
        var artist = !string.IsNullOrWhiteSpace(rawArtist) ? rawArtist : album;
        var genre = props.Genres is { Count: > 0 } ? string.Join(" ", props.Genres) : "";
        return new ChaseTrackIdentity(title, artist, rawArtist, album, appId, genre, props.Thumbnail);
    }

    /// <summary>
    /// 当本地媒体控件未提供封面时，异步从网易云获取高清专辑封面兜底（受 LyricsEnabled 隐私开关约束）。
    /// </summary>
    internal static async Task FetchOnlineFallbackAsync(
        IMediaArtworkCoordinator host,
        string title,
        string artist,
        string searchArtist,
        string genre,
        string? album,
        TimeSpan? duration)
    {
        try
        {
            var begin = host.TryBeginOnlineFallback(title, artist, searchArtist, genre, album, duration);
            if (!begin.Valid || begin.Lyrics is not { } lyrics) return;

            var bytes = await lyrics.FetchAlbumArtworkBytesAsync(
                title, searchArtist, genre, album, duration).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0) return;

            var (image, accent) = DecodeArtwork(bytes);
            if (image is null) return;

            host.TryCommitOnlineFallback(lyrics, begin.Generation, title, artist, genre, image, accent, bytes);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MediaCoverArtFetcher", ex);
            System.Diagnostics.Debug.WriteLine($"[media] 封面兜底拉取失败: {ex.Message}");
        }
    }
}
