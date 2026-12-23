using System.IO;
using System.Net.Http;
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
    private static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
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

    internal async Task Refresh(bool discovery = true)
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
                if (!TopicUnavailable && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddHours(-6)) return;
                var body = await Download(Edge + "community-index.json", MaxFeed);
                LoadTopic(body);
                AtomicFile.WriteText(file, Encoding.UTF8.GetString(body));
            }
            catch (Exception e) when (Expected(e)) { TopicUnavailable = true; }
        }
        finally { _refresh.Release(); Changed?.Invoke(); }
    }

    internal static Task<byte[]> Package(PackageInfo info, string prefix)
    {
        if (!info.CanInstall) throw new InvalidDataException();
        if (prefix.Length > 0)
        {
            var uri = new Uri(prefix, UriKind.Absolute);
            if (uri.Scheme != "https" || uri.IsLoopback || uri.UserInfo != "" || uri.Fragment != "" ||
                uri.Query != "" || !prefix.EndsWith('/')) throw new InvalidDataException();
        }
        return Download(prefix + info.Pin.Download, info.Pin.ByteSize);
    }

    private static async Task<byte[]> Download(string url, int limit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var uri = new Uri(url);
        for (int i = 0; i < 5; i++)
        {
            if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.IsLoopback) throw new InvalidDataException();
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location != null)
            {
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
