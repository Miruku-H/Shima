using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace Shima.Core;

/// <summary>
/// 针对国内网络 / 双栈环境的 HTTP 连接工厂。
///
/// 问题根因：
/// 1. Windows 双栈环境下许多域名的 AAAA（IPv6）路由在墙内/校园网容易丢包黑洞，
///    默认 <see cref="SocketsHttpHandler"/> 会按地址顺序逐个串行阻塞到完整请求超时（8–12s）才失败；
/// 2. 国内接口（如网易云 music.163.com）走系统代理或 WPAD 自动探测反而多一跳延迟或撞限流，
///    而代理失效时直连应零阻塞接管；反之受限内网又需要无缝回落系统代理。
///
/// 策略：开启 gzip/deflate/br 解压 + IPv4 优先并行的 Happy Eyeballs 建连竞速（150ms 错峰），
/// 彻底消除单栈 IPv6 黑洞与 WPAD 探测卡顿。
/// </summary>
internal static class FastHttp
{
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan HappyEyeballsDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>常规文本/JSON 响应上限（2 MB），防止无 Content-Length 或压缩炸弹撑爆内存。</summary>
    internal const int DefaultMaxResponseBytes = 2 * 1024 * 1024;

    /// <summary>大型 JSON 列表响应上限（4 MB，如全国气象预警全量列表）。</summary>
    internal const int LargeMaxResponseBytes = 4 * 1024 * 1024;

    /// <summary>
    /// 统一的可识别 User-Agent（含版本与项目地址），供 Nominatim / 天气等第三方服务识别来源。
    /// 例：<c>Shima/0.1.1 (+https://github.com/Miruku-H/Shima)</c>
    /// </summary>
    internal static readonly string UserAgent = BuildUserAgent();

    private static string BuildUserAgent()
    {
        string version = "0.0.0";
        try
        {
            var v = typeof(FastHttp).Assembly.GetName().Version;
            if (v is not null)
                version = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("FastHttp", ex);
            // 版本读取失败时使用占位版本，不影响请求
        }

        return $"Shima/{version} (+https://github.com/Miruku-H/Shima)";
    }

    private static readonly Lazy<SocketsHttpHandler> SharedDirectHandler = new(
        () => CreateSharedHandler(bypassProxy: true),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<SocketsHttpHandler> SharedProxyHandler = new(
        () => CreateSharedHandler(bypassProxy: false),
        LazyThreadSafetyMode.ExecutionAndPublication);

    internal static bool HasCreatedDirectHandlerForTest => SharedDirectHandler.IsValueCreated;
    internal static bool HasCreatedProxyHandlerForTest => SharedProxyHandler.IsValueCreated;

    private static SocketsHttpHandler CreateSharedHandler(bool bypassProxy) => new()
    {
        UseProxy = !bypassProxy,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = DefaultConnectTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        ConnectCallback = ConnectHappyEyeballsAsync,
    };

    public static HttpClient CreateClient(TimeSpan timeout, bool bypassProxy = false)
    {
        var handler = bypassProxy ? SharedDirectHandler.Value : SharedProxyHandler.Value;
        return new HttpClient(handler, disposeHandler: false) { Timeout = timeout };
    }

    /// <summary>
    /// 流式读取 HTTP 文本响应并强制施加字节上限：
    /// 因 <see cref="SocketsHttpHandler.AutomaticDecompression"/> 启用解压后会剥离 <c>Content-Length</c>，
    /// 本方法先检查声明长度，再按块从解压流读取并累计字节数，一旦超限立即中止并返回 <c>null</c>，
    /// 绝不将无界响应或压缩炸弹缓冲进内存。
    /// </summary>
    internal static async Task<string?> ReadStringCappedAsync(
        HttpResponseMessage response,
        int maxBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        var initialCapacity = response.Content.Headers.ContentLength is long len && len > 0
            ? (int)Math.Min(len, Math.Min(maxBytes, 64 * 1024))
            : 0;
        using var buffer = initialCapacity > 0 ? new MemoryStream(initialCapacity) : new MemoryStream();

        var chunkSize = Math.Min(16 * 1024, maxBytes);
        var chunk = new byte[chunkSize];
        long totalRead = 0;

        while (true)
        {
            var remaining = maxBytes - totalRead;
            // 超限检测：当恰好读满 maxBytes 后，额外探读 1 字节以确认流是否已到达 EOF
            var toRead = remaining == 0 ? 1 : (int)Math.Min(chunk.Length, remaining);
            var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > maxBytes)
                return null;

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
            return "";

        buffer.Position = 0;
        using var reader = new StreamReader(
            buffer,
            ResolveResponseEncoding(response),
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 使用 <see cref="HttpCompletionOption.ResponseHeadersRead"/> 发送请求并流式读取有界正文，
    /// 同时将 <see cref="HttpClient.Timeout"/> 覆盖到正文读取阶段（弥补 ResponseHeadersRead 不计正文超时的问题）。
    /// </summary>
    internal static async Task<string?> SendAndReadStringCappedAsync(
        HttpClient client,
        HttpRequestMessage request,
        int maxBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);

        CancellationTokenSource? timeoutCts = null;
        var effectiveCt = ct;
        if (client.Timeout != Timeout.InfiniteTimeSpan)
        {
            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(client.Timeout);
            effectiveCt = timeoutCts.Token;
        }

        try
        {
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, effectiveCt)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await ReadStringCappedAsync(response, maxBytes, effectiveCt).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ex is not TaskCanceledException && !ct.IsCancellationRequested && timeoutCts is { IsCancellationRequested: true })
        {
            throw new TaskCanceledException("HTTP response read timed out", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    private static Encoding ResolveResponseEncoding(HttpResponseMessage response)
    {
        var charset = response.Content.Headers.ContentType?.CharSet;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim().Trim('"'));
            }
            catch (ArgumentException)
            {
            }
        }

        return Encoding.UTF8;
    }

    /// <summary>
    /// 检测目标 URI 在当前系统配置下是否存在可用代理。
    /// 若系统仅配置了“直接连接”且无 PAC/Proxy，回落代理通道没有意义。
    /// </summary>
    public static bool HasSystemProxyFor(Uri uri)
    {
        try
        {
            var proxy = HttpClient.DefaultProxy;
            if (proxy.IsBypassed(uri)) return false;

            var resolved = proxy.GetProxy(uri);
            return resolved is not null && !Uri.Equals(resolved, uri);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("FastHttp", ex);
            return false;
        }
    }

    internal static IReadOnlyList<IPAddress> OrderAddressesIpv4First(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.Count <= 1) return addresses;

        var ordered = new List<IPAddress>(addresses.Count);
        foreach (var addr in addresses)
        {
            if (addr.AddressFamily == AddressFamily.InterNetwork) ordered.Add(addr);
        }
        foreach (var addr in addresses)
        {
            if (addr.AddressFamily != AddressFamily.InterNetwork) ordered.Add(addr);
        }
        return ordered;
    }

    /// <summary>
    /// RFC 8305 风格地址族交错排序（IPv4 优先起手，IPv4/IPv6 交替排列，保持同族相对顺序）。
    /// 保证在上限（如 4 条）截断时双栈域名同时覆盖 IPv4 与 IPv6（双方均 ≥2 条时各占 2 条），
    /// 既避免国内双栈环境下 IPv6 黑洞拖慢首包，又杜绝纯 IPv6 网络下因 CDN 返回 ≥4 条 A 记录而被截光。
    /// </summary>
    internal static IReadOnlyList<IPAddress> OrderAddressesInterleaved(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.Count <= 1) return addresses;

        var ipv4 = new List<IPAddress>(addresses.Count);
        var other = new List<IPAddress>(addresses.Count);
        foreach (var addr in addresses)
        {
            if (addr.AddressFamily == AddressFamily.InterNetwork) ipv4.Add(addr);
            else other.Add(addr);
        }

        if (ipv4.Count == 0) return other;
        if (other.Count == 0) return ipv4;

        var ordered = new List<IPAddress>(addresses.Count);
        var max = Math.Max(ipv4.Count, other.Count);
        for (var i = 0; i < max; i++)
        {
            if (i < ipv4.Count) ordered.Add(ipv4[i]);
            if (i < other.Count) ordered.Add(other[i]);
        }
        return ordered;
    }

    internal static async ValueTask<Stream> ConnectHappyEyeballsAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        if (IPAddress.TryParse(host, out var literal))
        {
            return await ConnectSingleAsync(literal, port, cancellationToken).ConfigureAwait(false);
        }

        var rawAddresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (rawAddresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        var ordered = OrderAddressesInterleaved(rawAddresses);
        if (ordered.Count == 1)
        {
            return await ConnectSingleAsync(ordered[0], port, cancellationToken).ConfigureAwait(false);
        }

        var candidateCount = Math.Min(ordered.Count, 4);
        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = new List<Task<Socket>>(candidateCount);
        Exception? lastError = null;

        try
        {
            for (var i = 0; i < candidateCount; i++)
            {
                var attempt = TryConnectSocketAsync(ordered[i], port, raceCts.Token);
                tasks.Add(attempt);

                // 若还有后续候选，先给当前发起的连接一小段独占竞速窗口；超时未成再叠加下一条
                if (i + 1 < candidateCount)
                {
                    var (winner, failed) = await WaitNextSuccessOrDelayAsync(tasks, HappyEyeballsDelay, raceCts.Token)
                        .ConfigureAwait(false);
                    lastError = failed ?? lastError;
                    if (winner is not null)
                    {
                        await raceCts.CancelAsync().ConfigureAwait(false);
                        CleanupLosers(tasks, winner);
                        return new NetworkStream(winner, ownsSocket: true);
                    }
                }
            }

            while (tasks.Count > 0)
            {
                var finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(finished);

                if (finished.IsCompletedSuccessfully)
                {
                    var winner = finished.Result;
                    await raceCts.CancelAsync().ConfigureAwait(false);
                    CleanupLosers(tasks, winner);
                    return new NetworkStream(winner, ownsSocket: true);
                }

                lastError = finished.Exception?.GetBaseException() ?? lastError;
            }
        }
        catch
        {
            await raceCts.CancelAsync().ConfigureAwait(false);
            CleanupLosers(tasks, null);
            throw;
        }

        throw lastError ?? new SocketException((int)SocketError.TimedOut);
    }

    private static async Task<(Socket? Winner, Exception? LastError)> WaitNextSuccessOrDelayAsync(
        List<Task<Socket>> tasks, TimeSpan delay, CancellationToken ct)
    {
        var delayTask = Task.Delay(delay, ct);
        Exception? lastError = null;

        while (tasks.Count > 0)
        {
            var waiting = new Task[tasks.Count + 1];
            for (var i = 0; i < tasks.Count; i++) waiting[i] = tasks[i];
            waiting[tasks.Count] = delayTask;

            var finished = await Task.WhenAny(waiting).ConfigureAwait(false);
            if (finished == delayTask) return (null, lastError);

            var sockTask = (Task<Socket>)finished;
            tasks.Remove(sockTask);

            if (sockTask.IsCompletedSuccessfully)
            {
                return (sockTask.Result, lastError);
            }

            lastError = sockTask.Exception?.GetBaseException() ?? lastError;
        }

        return (null, lastError);
    }

    private static async Task<Socket> TryConnectSocketAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DefaultConnectTimeout);
            await socket.ConnectAsync(new IPEndPoint(address, port), timeoutCts.Token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Stream> ConnectSingleAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = await TryConnectSocketAsync(address, port, ct).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static void CleanupLosers(List<Task<Socket>> tasks, Socket? winner)
    {
        foreach (var task in tasks)
        {
            _ = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && !ReferenceEquals(t.Result, winner))
                {
                    try { t.Result.Dispose(); } catch (Exception ex) { Diag.RecordSwallowed("FastHttp", ex); }
                }
                else if (t.IsFaulted)
                {
                    _ = t.Exception;
                }
            }, TaskScheduler.Default);
        }
    }
}
