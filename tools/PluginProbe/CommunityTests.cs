using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class CommunityTests
{
    private static readonly JsonElement Fixture = JsonSerializer.Deserialize<JsonElement>(
        typeof(CommunityTests).Assembly.GetManifestResourceStream("CommunityFixtures")!);
    private static SignedFeed Feed(string key) => Fixture.GetProperty(key).Deserialize<SignedFeed>(PackageLock.Json)!;
    private static PluginCatalog Catalog(string root) => new(root, Fixture.GetProperty("key").GetBytesFromBase64());
    private static byte[] Zip => Fixture.GetProperty("zip").GetBytesFromBase64();
    private static void Wait(Task task)
    {
        Until(() => task.IsCompleted, "operation completed", 100000);
        task.GetAwaiter().GetResult();
    }
    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception e) when (PluginCatalog.Expected(e)) { Check(true, label); return; }
        throw new Exception("Unexpected acceptance: " + label);
    }

    private static byte[] Archive(string manifest, string[] names, int? attrs = null, bool large = false)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            using (var file = zip.CreateEntry("shima-plugin.json").Open()) file.Write(Encoding.UTF8.GetBytes(manifest));
            foreach (var name in names)
            {
                var entry = zip.CreateEntry(name);
                if (attrs.HasValue) entry.ExternalAttributes = attrs.Value;
                using var file = entry.Open();
                if (large) for (int i = 0; i < 513; i++) file.Write(new byte[65536]);
            }
        }
        return data.ToArray();
    }

    private static PackageLock Bound(PackageLock pin, byte[] bytes) =>
        pin with { ByteSize = bytes.Length, Sha256 = PackageLock.Digest(bytes) };

    private static void Archives(string root, PackageLock original)
    {
        var pin = original with { Manifest = original.Manifest.Replace("local-progress","test-process")
            .Replace("local-json", "stdio") };
        var node = System.Text.Json.Nodes.JsonNode.Parse(pin.Manifest)!;
        node["runtime"] = System.Text.Json.Nodes.JsonNode.Parse(
            """{"kind":"stdio","protocolMajor":1,"entry":{"win-x64":"demo.exe","win-arm64":"demo.exe"}}""");
        pin = pin with { Manifest = node.ToJsonString() };
        Check(!pin.Inspect(false).CanInstall, "unreviewed executable is source only");
        void Bad(string[] paths, string label, int? flags = null, bool large = false)
        {
            var bytes = Archive(pin.Manifest, ["demo.exe", .. paths], flags, large);
            Reject(() => SafePluginArchiveExtractor.Install(root, Bound(pin, bytes).Inspect(true), bytes), label);
        }
        foreach (var path in new[] { "../escape", @"C:\evil", "/root", "a/../escape", "CON.txt", "LPT1", "COM9.exe",
            "AUX", "NUL", "PRN", "a:ads", "trailing.", "a\\b", "DEMO.EXE" })
            Bad([path], "archive rejects " + path);
        Bad(["link"], "symlink", unchecked((int)0xa1ff0000));
        Bad(["reparse"], "reparse", 1024);
        Bad(Enumerable.Range(0,256).Select(i => "e" + i).ToArray(), "entry cap");
        Bad(["big.bin"], "expanded size cap", large:true);
        var wrong = Archive(original.Manifest, ["demo.exe"]);
        Reject(() => SafePluginArchiveExtractor.Install(root, Bound(pin, wrong).Inspect(true), wrong), "manifest not from package");
        var good = Archive(pin.Manifest, ["demo.exe","lib/dep.dll"]);
        var dir = SafePluginArchiveExtractor.Install(root, Bound(pin, good).Inspect(true), good);
        Check(File.Exists(Path.Combine(dir, "lib","dep.dll")), "reviewed directory package extracted");
        File.WriteAllText(Path.Combine(dir,"extra"),"unexpected");
        Reject(() => SafePluginArchiveExtractor.Install(root, Bound(pin,good).Inspect(true), good), "modified installed package");
        Check(!Directory.EnumerateFileSystemEntries(Path.Combine(root,"plugins",".staging")).Any(), "staging cleared");
    }

    private static byte[] Topic(PackageLock pin) => JsonSerializer.SerializeToUtf8Bytes(
        new TopicIndex(DateTimeOffset.UtcNow, [pin]), PackageLock.Json);

    internal static void Run(string parent)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var root = Directory.CreateDirectory(Path.Combine(parent,"community")).FullName;
        var catalog = Catalog(root);
        var official = Feed("registry");
        var forged = Feed("registry");
        forged.Body[0] ^= 1;
        Reject(() => catalog.LoadRegistry(forged), "forged signature");
        catalog.LoadRegistry(official);
        var item = catalog.Official.Single();
        var pin = item.Pin;
        Check(!catalog.Eligible(item), "missing revocation list blocks installs");
        catalog.LoadRevocations(Feed("current"));
        Reject(() => catalog.LoadRevocations(Feed("rollback")), "old signed list rejected");
        Check(catalog.Eligible(item) && item.Official, "pinned version and arch");
        var source = Path.Combine(parent,"selected.json");
        File.WriteAllText(source, """{"task":{"progress":74}}""");
        var other = pin with { OwnerId = 7, RepoId = 9, Repository = "someone/fork" };
        catalog.LoadTopic(Topic(other));
        var community = catalog.Community.Single();
        Check(!community.Official && community.CanInstall && item.Badge != community.Badge, "different source has no badge");
        Check(!(other with { Sha256 = "" }).Inspect(false).CanInstall, "missing digest disables install");
        Check(!(other with { Paused = true }).Inspect(false).CanInstall, "replaced package paused");
        foreach (var extra in new[] { "url","path","script","action","button" })
        {
            var bad = pin with { Manifest = pin.Manifest.Replace("\"source\": 1", $"\"source\": 1,\"{extra}\":\"x\"") };
            Reject(() => bad.Inspect(false), "template denies " + extra);
        }
        Reject(() => item.Map!.Read("""{"task":{"progress":101}}"""u8.ToArray(), 1, true), "numeric range");
        Reject(() => item.Map!.Read("""{"task":{"progress":2,"progress":3}}"""u8.ToArray(), 1, true), "duplicate source key");
        Archives(root,pin);
        var store = new PluginStateStore();
        CommunityManager Manager(PluginCatalog c) => new(root, Dispatcher.CurrentDispatcher, store, c);
        using (var manager = Manager(catalog))
        {
            Reject(() => Wait(manager.Install(item, [1,2], source)), "bad ZIP digest");
            Wait(manager.Install(item, Zip, source));
            Check(store.Find(item.Id)?.Snapshot?.RightSplit?.RingValue == .74, "signed package -> selected local value");
            AtomicFile.WriteText(source, """{"task":{"progress":73}}""");
            Until(() => store.Find(item.Id)?.Snapshot?.RightSplit?.RingValue == .73, "atomic source refresh");
            Reject(() => Wait(manager.Install(community,Zip,source)), "same-name fork cannot inherit grant");
            var grant = manager.Installed.Single();
            var grants = new PluginGrantStore(root);
            Check(grants.IsGranted(grant.GrantId, grant.GrantSource, pin.Sha256) &&
                !grants.IsGranted(grant.GrantId, community.Source, pin.Sha256),
                "source bound authorization");
            var config = new AppConfig();
            string backup = Path.Combine(parent, "backup-community.json"), share = Path.Combine(parent,"share-community.json");
            Check(config.TryExportToFile(backup,out _) && config.TryExportShareableToFile(share,out _) &&
                new[]{backup,share}.All(p => !File.ReadAllText(p).Contains(item.Id) && !File.ReadAllText(p).Contains(pin.Sha256)) &&
                config.TryImportFromJson(File.ReadAllText(backup),out _), "backup restore and share contain no grants or plugin IDs");
        }
        var offline = Catalog(root);
        using (var manager = Manager(offline))
        {
            Wait(manager.Start(false));
            Check(manager.Running(item.Id), "offline restart rechecks signed proof");
            Reject(() => offline.LoadRevocations(Feed("rollback")), "persisted high water mark");
            offline.LoadRevocations(Feed("expired"));
            Check(manager.Running(item.Id) && !offline.Eligible(item), "expired list blocks new installs only");
            offline.LoadRevocations(Feed("blocked"));
            Check(!manager.Running(item.Id) && store.Find(item.Id)==null, "revoked session immediately removed");
            Reject(() => offline.LoadRevocations(Feed("forget")), "new list cannot forget revoked digest");
        }
        using (var manager = Manager(Catalog(root)))
        {
            Wait(manager.Start(false));
            Check(!manager.Running(item.Id) && manager.RevocationHit, "known revocations remain offline");
            Wait(manager.Remove(item.Id, true));
            Check(File.Exists(source), "uninstall preserves selected file");
        }
        var sandbox = Directory.CreateDirectory(Path.Combine(parent,"upgrade")).FullName;
        var upgrade = Catalog(sandbox);
        upgrade.LoadRevocations(Feed("current"));
        upgrade.LoadTopic(Topic(other));
        using (var manager = new CommunityManager(sandbox, Dispatcher.CurrentDispatcher, store, upgrade))
        {
            Wait(manager.Install(upgrade.Community.Single(), Zip, source));
            var replacement = Archive(other.Manifest,[]);
            upgrade.LoadTopic(Topic(Bound(other,replacement)));
            Reject(() => Wait(manager.Install(upgrade.Community.Single(), replacement, source)), "same-version asset lock");
            var next = other with { Version = "1.1.0", Tag = "v1.1.0", Manifest = other.Manifest.Replace("1.0.0","1.1.0") };
            var zip = Archive(next.Manifest,[]);
            upgrade.LoadTopic(Topic(Bound(next,zip)));
            Check(upgrade.Eligible(upgrade.Community.Single()), "new release eligible for trial");
            var wrong = Path.Combine(parent, "bad.json");
            File.WriteAllText(wrong,"{}");
            Reject(() => Wait(manager.Install(upgrade.Community.Single(),zip,wrong)), "interrupted trial");
            Check(File.Exists(Path.Combine(sandbox,"plugins",item.Id,"1.1.0","shima-plugin.json")),
                "verified new package reached trial");
            Check(manager.Running(item.Id) && manager.Installed.Single().Pin.Version=="1.0.0" &&
                store.Find(item.Id)?.Snapshot?.RightSplit?.Text=="73%", "authorized old version restored");
            Wait(manager.Install(upgrade.Community.Single(),zip,source));
            Check(manager.Running(item.Id) && manager.Installed.Single().Pin.Version=="1.1.0","successful atomic upgrade");
            File.Delete(Path.Combine(sandbox,"plugin-grants.json"));
            Until(() => !manager.Running(item.Id), "external grant deletion stops session");
        }
        Console.WriteLine("PASS Wave 3 · registry / archives / templates / rollback / revocation");
    }

    internal static void Live(string root)
    {
        var catalog = new PluginCatalog(root);
        Wait(catalog.Refresh());
        var item = catalog.Official.Single(x=>x.Id=="local-progress");
        Check(catalog.Eligible(item) && !catalog.Offline && !catalog.TopicUnavailable, "live dual signatures and topic index");
        var download = PluginCatalog.Package(item, "");
        Wait(download);
        var path = Path.Combine(root,"picked.json");
        File.WriteAllText(path, """{"task":{"progress":42}}""");
        var store = new PluginStateStore();
        using var manager = new CommunityManager(root, Dispatcher.CurrentDispatcher, store, catalog);
        Wait(manager.Install(item,download.Result,path));
        Check(store.Find(item.Id)?.Snapshot?.RightSplit?.Text=="42%", "live locked download and card");
        Wait(manager.Remove(item.Id,true));
        Check(File.Exists(path),"live uninstall kept data");
    }
}
