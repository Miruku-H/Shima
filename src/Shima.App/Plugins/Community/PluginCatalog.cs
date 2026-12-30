using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Shima.Core;
using static Shima.Plugins.SafePluginArchiveExtractor;

namespace Shima.Plugins;

internal sealed record SignedFeed(byte[] Body, byte[] Signature, DateTimeOffset Verified);
internal sealed record Revocations(long Sequence, DateTimeOffset ExpiresAt, string[] Sha256);
internal sealed record Registry(PackageLock[] Items);
internal sealed record TopicIndex(DateTimeOffset UpdatedAt, PackageLock[] Items);

internal sealed class PluginCatalog
{
    private const int MaxFeed = 2 * 1024 * 1024;
    private const string Edge = "https://shima.miruku.tech/plugins/";
    private const string Raw = "https://raw.githubusercontent.com/Miruku-H/shima-plugins-registry/main/";
    // Built-in, fixed HTTPS origins use the platform's normal transport. Never
    // grant that trust to a user prefix, catalog field or arbitrary Location.
    private static readonly HttpClient BuiltIn = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient PublicOnly = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        ConnectCallback = ConnectPublic
    })
        { Timeout = TimeSpan.FromSeconds(20) };
    private readonly byte[] _key;
    private readonly string _root;
    private readonly SemaphoreSlim _refresh = new(1);
    private SignedFeed? _registry, _revoked;
    private Revocations? _policy;
    internal bool Current => _policy?.ExpiresAt > DateTimeOffset.UtcNow;
    internal DateTimeOffset? Verified => _revoked?.Verified;
    internal bool Known => _policy != null;
    internal bool Revoked(string hash) => _policy == null || _policy.Sha256.Contains(hash);
    internal IReadOnlyList<PackageInfo> Official { get; private set; } = [];
    internal IReadOnlyList<PackageInfo> Community { get; private set; } = [];
    internal bool Offline { get; private set; }
    internal bool TopicUnavailable { get; private set; }
    internal event Action? Changed;

    internal PluginCatalog(string root, byte[]? testKey = null)
    {
        _root = Path.Combine(root, "plugin-catalog");
        _key = testKey ?? Convert.FromBase64String("O3RE7Kxg/h3kFSF7QDY2uD+bN7SoqfoPV8yhM2CtLhs=");
    }

    internal static bool Expected(Exception e) => e is IOException or InvalidDataException or JsonException or HttpRequestException
        or OperationCanceledException or UnauthorizedAccessException or ArgumentException or FormatException
        or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or OverflowException;

    private string FileAt(string name)
    {
        var path = Path.Combine(_root, name);
        PluginLocalPath.Check(path);
        return path;
    }

    internal static T Decode<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, PackageLock.Json) ?? throw new JsonException();

    private T Verify<T>(SignedFeed feed)
    {
        if (feed.Body.Length > MaxFeed || !Ed25519Verifier.Verify(_key, feed.Body, feed.Signature))
            throw new InvalidDataException("Unsigned feed.");
        return Decode<T>(feed.Body);
    }

    internal void Load()
    {
        try { LoadRevocations(Decode<SignedFeed>(SmallFile(FileAt("revocations"), MaxFeed * 2)), false); }
        catch (Exception e) when (Expected(e)) { Offline = true; }
        try { LoadRegistry(Decode<SignedFeed>(SmallFile(FileAt("registry"), MaxFeed * 2)), false); }
        catch (Exception e) when (Expected(e)) { Offline = true; }
        try { LoadTopic(SmallFile(FileAt("community"), MaxFeed)); }
        catch (Exception e) when (Expected(e)) { TopicUnavailable = true; }
    }

    internal void LoadRevocations(SignedFeed feed, bool persist = true)
    {
        // A sharing violation during startup must not reset the signed high-water mark.
        // Probe directly: File.Exists also returns false for some access failures.
        if (persist && _policy == null)
        {
            try { LoadRevocations(Decode<SignedFeed>(SmallFile(FileAt("revocations"), MaxFeed * 2)), false); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        var next = Verify<Revocations>(feed);
        if (next.Sequence < 1 || next.Sha256.Any(x => x is null || x.Length != 64 || !x.All(Uri.IsHexDigit) || x != x.ToLowerInvariant()) ||
            _policy != null && (next.Sequence < _policy.Sequence ||
                next.Sequence == _policy.Sequence && !feed.Body.AsSpan().SequenceEqual(_revoked!.Body) ||
                _policy.Sha256.Except(next.Sha256).Any())) throw new InvalidDataException("Revocation rollback.");
        if (persist) AtomicFile.WriteText(FileAt("revocations"), JsonSerializer.Serialize(feed, PackageLock.Json));
        _policy = next;
        _revoked = feed;
        Changed?.Invoke();
    }

    private static PackageInfo[] Inspect(PackageLock[] items, bool official)
    {
        var result = new List<PackageInfo>();
        foreach (var item in items)
        {
            try
            {
                if (item == null) throw new JsonException();
                if (item.Arch == PackageLock.Platform) result.Add(item.Inspect(official));
            }
            catch (NotSupportedException ex) { Diag.RecordSwallowed("PluginCatalog", ex); /* A newer host requirement affects only this item. */ }
            catch (Exception e) when (!official && Expected(e)) { /* Isolate malformed community descriptions. */ }
        }
        return result.ToArray();
    }

    internal void LoadRegistry(SignedFeed feed, bool persist = true)
    {
        var packages = Inspect(Verify<Registry>(feed).Items, true);
        if (packages.GroupBy(x => (x.Id, x.Pin.Version)).Any(g => g.Count() > 1)) throw new JsonException();
        if (persist) AtomicFile.WriteText(FileAt("registry"), JsonSerializer.Serialize(feed, PackageLock.Json));
        _registry = feed;
        Official = packages;
    }

    internal void LoadTopic(byte[] body)
    {
        var items = Inspect(Decode<TopicIndex>(body).Items, false);
        Community = items.DistinctBy(x => x.Pin.RepoId).GroupBy(x => x.Pin.OwnerId).SelectMany(g => g.Take(3))
            .Where(x => !Official.Any(o => o.Pin.RepoId == x.Pin.RepoId && o.Pin.SubDir == x.Pin.SubDir))
            .Take(200).ToArray();
        TopicUnavailable = false;
    }

    internal bool Eligible(PackageInfo item) => Current && item.CanInstall && !Revoked(item.Pin.Sha256) &&
        (item.Official ? Official : Community).Any(x => x.Pin == item.Pin);

    internal void SaveProof(PackageInfo item)
    {
        if (!Eligible(item)) throw new InvalidDataException();
        if (item.Official)
            AtomicFile.WriteText(FileAt(item.Pin.Sha256 + ".proof"), JsonSerializer.Serialize(_registry, PackageLock.Json));
    }

    internal void CheckProof(PackageInfo item)
    {
        if (Revoked(item.Pin.Sha256)) throw new InvalidDataException();
        CheckPublisher(item);
    }

    internal void CheckPublisher(PackageInfo item)
    {
        if (!item.CanInstall) throw new InvalidDataException();
        if (!item.Official) return;
        var proof = Decode<SignedFeed>(SmallFile(FileAt(item.Pin.Sha256 + ".proof"), MaxFeed * 2));
        if (!Verify<Registry>(proof).Items.Contains(item.Pin)) throw new InvalidDataException("Unknown publisher.");
    }

    internal async Task Refresh(bool discovery = true, bool force = false)
    {
        await _refresh.WaitAsync();
        try
        {
            Offline = false;
            foreach (var name in new[] { "revoked.json", "registry.json" })
            {
                bool ok = false;
                foreach (var source in new[] { Edge, Raw })
                {
                    try
                    {
                        var body = await Download(source + name, MaxFeed);
                        var sig = Convert.FromBase64String(Encoding.ASCII.GetString(await Download(source + name + ".sig", 256)));
                        var feed = new SignedFeed(body, sig, DateTimeOffset.UtcNow);
                        if (name == "revoked.json") LoadRevocations(feed);
                        else LoadRegistry(feed);
                        ok = true;
                        break;
                    }
                    catch (Exception e) when (Expected(e)) { }
                }
                if (!ok) Offline = true;
            }
            if (!discovery) return;
            try
            {
                var file = FileAt("community");
                if (!force && !TopicUnavailable && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddHours(-6)) return;
                var body = await Download(Edge + "community-index.json", MaxFeed);
                LoadTopic(body);
                AtomicFile.WriteText(file, Encoding.UTF8.GetString(body));
            }
            catch (Exception e) when (Expected(e)) { TopicUnavailable = true; }
        }
        finally { _refresh.Release(); Changed?.Invoke(); }
    }

    // Special-purpose ranges are excluded even when reached through a redirect or DNS alias.
    private static readonly IPNetwork[] Excluded = new[]
    {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
        "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15",
        "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20"
    }.Select(IPNetwork.Parse).ToArray();
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");

    internal static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return (address.AddressFamily == AddressFamily.InterNetwork || GlobalV6.Contains(address)) &&
            !Excluded.Any(range => range.Contains(address));
    }

    private static async ValueTask<Stream> ConnectPublic(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var target = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(target.Host, token).ConfigureAwait(false);
        if (addresses.Length == 0 || !addresses.All(PublicAddress)) throw new HttpRequestException("Invalid destination.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Connect to the exact validated addresses, without a second DNS lookup.
            await socket.ConnectAsync(addresses, target.Port, token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    private static bool ValidEndpoint(Uri uri) => uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns &&
        !uri.IsLoopback && !IPAddress.TryParse(uri.IdnHost, out _) && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    internal static Task<byte[]> Package(PackageInfo info, string prefix)
    {
        if (!info.CanInstall) throw new InvalidDataException();
        if (prefix.Length > 0)
        {
            var uri = new Uri(prefix, UriKind.Absolute);
            if (!ValidEndpoint(uri) || uri.Query != "" || !prefix.EndsWith('/')) throw new InvalidDataException();
        }
        return Download(prefix + info.Pin.Download, info.Pin.ByteSize, custom: prefix.Length > 0);
    }

    internal static bool BuiltInOrigin(Uri uri, bool custom, int hop)
    {
        if (custom || !ValidEndpoint(uri) || !uri.IsDefaultPort) return false;
        if (hop == 0) return uri.Host == "github.com" ||
            uri.AbsoluteUri.StartsWith(Edge, StringComparison.Ordinal) ||
            uri.AbsoluteUri.StartsWith(Raw, StringComparison.Ordinal);
        return uri.Host == "release-assets.githubusercontent.com" &&
            uri.AbsolutePath.StartsWith("/github-production-release-asset/", StringComparison.Ordinal);
    }

    private static async Task<byte[]> Download(string url, int limit, bool custom = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var uri = new Uri(url);
        for (int i = 0; i < 5; i++)
        {
            if (!ValidEndpoint(uri)) throw new InvalidDataException();
            bool builtIn = BuiltInOrigin(uri, custom, i);
            var client = builtIn ? BuiltIn : PublicOnly;
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location != null)
            {
                // Only the fixed GitHub release route may enter its first-party CDN.
                custom |= !builtIn || uri.Host != "github.com";
                uri = new Uri(uri, response.Headers.Location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException();
            using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + count > limit) throw new InvalidDataException();
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        throw new IOException();
    }
}
