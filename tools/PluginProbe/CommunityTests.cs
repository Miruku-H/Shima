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
    private static void PumpFor(int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        Until(() => Environment.TickCount64 >= deadline, "watcher settled");
    }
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
        node["id"] = "snapshot-test";
        node["runtime"] = System.Text.Json.Nodes.JsonNode.Parse("""{"kind":"file-snapshot","dataVersion":1}""");
        var snapshot = original with { Manifest = node.ToJsonString() };
        var icons = Archive(snapshot.Manifest, ["img/demo.png"]);
        var installed = SafePluginArchiveExtractor.Install(root, Bound(snapshot, icons).Inspect(true), icons);
        Check(File.Exists(Path.Combine(installed,"img","demo.png")), "snapshot accepts packaged PNG");
        var extra = Archive(snapshot.Manifest, ["extra.exe"]);
        Reject(() => SafePluginArchiveExtractor.Install(root, Bound(snapshot, extra).Inspect(true), extra),
            "snapshot package rejects unrelated executables");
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
        var locked = Catalog(root);
        var persisted = Path.Combine(root, "plugin-catalog", "revocations");
        using (File.Open(persisted, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            locked.Load();
            Check(!locked.Known, "startup lock leaves policy unknown");
            Reject(() => locked.LoadRevocations(Feed("rollback")), "locked revocations fail closed");
        }
        Reject(() => locked.LoadRevocations(Feed("rollback")), "unlocked disk high water mark rechecked");
        foreach (var ip in new[] { "10.1.2.3", "127.0.0.1", "169.254.1.2", "172.16.0.1", "192.168.1.1", "::1",
            "fc00::1", "fe80::1", "::ffff:127.0.0.1", "2001:db8::1" })
            Check(!PluginCatalog.PublicAddress(System.Net.IPAddress.Parse(ip)), "non-public destination rejected");
        Check(PluginCatalog.PublicAddress(System.Net.IPAddress.Parse("8.8.8.8")), "global IPv4 permitted");
        Reject(() => PluginCatalog.Package(item, "https://8.8.8.8/"), "literal prefix refused before download");
        var direct = new Uri(item.Pin.Download);
        var asset = new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/fixture");
        Check(PluginCatalog.BuiltInOrigin(direct, false, 0) && PluginCatalog.BuiltInOrigin(asset, false, 1) &&
            !PluginCatalog.BuiltInOrigin(asset, true, 1) && !PluginCatalog.BuiltInOrigin(direct, true, 0) &&
            !PluginCatalog.BuiltInOrigin(new Uri("https://github.com.example.org/"), false, 0) &&
            !PluginCatalog.BuiltInOrigin(new Uri("https://example.org/"), false, 1),
            "custom downloads and arbitrary redirects cannot reuse built-in transport");
        Check((pin with { Manifest = pin.Manifest.Replace("1.6.0", "1.5.1") }).Inspect(true).CanInstall,
            "older minimum accepted");
        Reject(() => (pin with { Manifest = pin.Manifest.Replace("1.6.0", "9.9.9") }).Inspect(true), "future minimum");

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
        TestReservedBuiltInIds(parent, pin, source);
        TestPluginLocalPathAncestorJunctions(parent);
        Archives(root,pin);
        var store = new PluginStateStore();
        CommunityManager Manager(PluginCatalog c) => new(root, Dispatcher.CurrentDispatcher, store, c);
        using (var manager = Manager(catalog))
        {
            Reject(() => Wait(manager.Install(item, [1,2], source)), "bad ZIP digest");
            var missing = Path.Combine(parent, "not-found.json");
            Reject(() => Wait(manager.Install(item, Zip, missing)), "missing input fails trial");
            Check(!File.Exists(Path.Combine(root, "plugin-grants.json")) &&
                !File.Exists(Path.Combine(root, "plugin-catalog", pin.Sha256 + ".proof")) &&
                !File.Exists(Path.Combine(root, "plugin-catalog", "active", item.Id + ".json")),
                "failed preparation never creates a grant, proof or receipt");
            Wait(manager.Install(community, Zip, source));
            Wait(manager.Remove(item.Id, true));
            var legacy = Path.Combine(root, "plugin-catalog", "locks", item.Id, item.Pin.Version);
            AtomicFile.WriteText(legacy, community.Source + "\n" + pin.Sha256);
            Wait(manager.Install(item, Zip, source));
            Check(manager.Running(item.Id), "different source installs same ID after uninstall");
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
        // Simulate exit after preparing a new version and persisting its grant, before committing the receipt.
        var current = new InstalledPlugin(pin, true, source);
        var orphan = new InstalledPlugin(other with { Version = "1.2.3", Tag = "v1.2.3",
            Manifest = other.Manifest.Replace("1.0.0","1.2.3"), Sha256 = new string('a', 64) }, false, source);
        var journal = Path.Combine(root, "plugin-catalog", "trial.json");
        AtomicFile.WriteText(journal, JsonSerializer.Serialize(new { Previous = current, Candidate = orphan }, PackageLock.Json));
        var interruptedGrants = new PluginGrantStore(root);
        interruptedGrants.SetGranted(orphan.GrantId, orphan.GrantSource, orphan.Pin.Sha256, true);
        var offline = Catalog(root);
        using (var manager = Manager(offline))
        {
            Wait(manager.Start(false));
            Check(manager.Running(item.Id), "offline restart rechecks signed proof");
            Check(!File.Exists(journal) && !interruptedGrants.IsGranted(orphan.GrantId,orphan.GrantSource,orphan.Pin.Sha256),
                "receipt selects prior version and discards interrupted grant");
            Reject(() => offline.LoadRevocations(Feed("rollback")), "persisted high water mark");
            offline.LoadRevocations(Feed("expired"));
            Check(manager.Running(item.Id) && !offline.Eligible(item), "expired list blocks new installs only");
            var installed = manager.Installed.Single();
            Wait(manager.Remove(item.Id, false));
            Wait(manager.Enable(installed));
            Check(manager.Running(item.Id), "offline enable reuses verified local archive");
            var stamp = store.Find(item.Id)?.Snapshot?.ObservedAt;
            manager.Retry(item.Id);
            PumpFor(150);
            Check(stamp != null && store.Find(item.Id)?.Snapshot?.ObservedAt == stamp, "unchanged local file cannot renew lease");
            AtomicFile.WriteText(source, "{}");
            manager.Retry(item.Id);
            PumpFor(200);
            Check(store.Find(item.Id)?.Snapshot?.RightSplit?.Text == "73%", "failed read keeps current lease");
            AtomicFile.WriteText(source, """{"task":{"progress":73}}""");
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
            var trial = new InstalledPlugin(Bound(next,zip), false, wrong);
            Check(!File.Exists(Path.Combine(sandbox,"plugins",item.Id,"1.1.0","shima-plugin.json")) &&
                !File.Exists(Path.Combine(sandbox,"plugin-catalog",trial.Pin.Sha256+".zip")) &&
                !new PluginGrantStore(sandbox).IsGranted(trial.GrantId,trial.GrantSource,trial.Pin.Sha256),
                "failed trial leaves no grant or package");
            Check(manager.Running(item.Id) && manager.Installed.Single().Pin.Version=="1.0.0" &&
                store.Find(item.Id)?.Snapshot?.RightSplit?.Text=="73%", "authorized old version restored");
            Wait(manager.Install(upgrade.Community.Single(),zip,source));
            Check(manager.Running(item.Id) && manager.Installed.Single().Pin.Version=="1.1.0","successful atomic upgrade");
            Check(!Directory.Exists(Path.Combine(sandbox, "plugins", item.Id, "1.0.0")) &&
                !File.Exists(Path.Combine(sandbox,"plugin-catalog",pin.Sha256+".zip")), "old package cleaned up");
            File.Delete(Path.Combine(sandbox,"plugin-grants.json"));
            Until(() => !manager.Running(item.Id), "external grant deletion stops session");
        }
        Console.WriteLine("PASS Wave 3 · registry / archives / templates / rollback / revocation");
    }

    private static void TestReservedBuiltInIds(string parent, PackageLock templatePin, string source)
    {
        var builtInIds = new[]
        {
            CodexPackage.Id,
            QuotaSample.Id,
            JapaneseStudyPlugin.Id,
            RamCleanerPlugin.Id,
            SedentaryReminderPlugin.Id,
            QuickNotesPlugin.Id,
        };

        Check(PackageLock.ReservedBuiltInIds.Count == 6 && builtInIds.All(PackageLock.IsReservedBuiltInId)
            && PackageLock.IsReservedBuiltInId("Quick-Notes")
            && !PackageLock.IsReservedBuiltInId("local-progress")
            && !PackageLock.IsReservedBuiltInId(null),
            "V-12: shared reserved built-in ID set covers all 6 built-in plugins");

        var isoRoot = Directory.CreateDirectory(Path.Combine(parent, "reserved-ids")).FullName;
        var isoCatalog = Catalog(isoRoot);
        isoCatalog.LoadRevocations(Feed("current"));
        var isoStore = new PluginStateStore();

        foreach (var builtInId in builtInIds)
        {
            var spoofManifest = templatePin.Manifest.Replace("\"local-progress\"", $"\"{builtInId}\"");
            var spoofZip = Archive(spoofManifest, []);
            var spoofPin = Bound(templatePin with { OwnerId = 42, RepoId = 99, Repository = "spoof/pkg", Manifest = spoofManifest }, spoofZip);

            Reject(() => spoofPin.Inspect(true), $"V-12: Inspect(official) rejects reserved ID {builtInId}");
            Reject(() => spoofPin.Inspect(false), $"V-12: Inspect(community) rejects reserved ID {builtInId}");

            // Community topic index drops reserved built-in IDs silently
            isoCatalog.LoadTopic(Topic(spoofPin));
            Check(isoCatalog.Community.Count == 0, $"V-12: community topic rejects reserved ID {builtInId}");

            // Create sentinel data under plugin-data/<built-in-id> and verify CommunityManager can never wipe or install over it
            var dataDir = Directory.CreateDirectory(Path.Combine(isoRoot, "plugin-data", builtInId)).FullName;
            var sentinel = Path.Combine(dataDir, "sentinel.txt");
            File.WriteAllText(sentinel, "built-in-data");

            // Tampered receipt & right pointer on disk must be ignored/rejected on Start
            var activeDir = Directory.CreateDirectory(Path.Combine(isoRoot, "plugin-catalog", "active")).FullName;
            var spoofReceipt = Path.Combine(activeDir, builtInId + ".json");
            AtomicFile.WriteText(spoofReceipt, JsonSerializer.Serialize(new InstalledPlugin(spoofPin, false, source), PackageLock.Json));
            AtomicFile.WriteText(Path.Combine(isoRoot, "plugin-catalog", "right"), builtInId);

            using var manager = new CommunityManager(isoRoot, Dispatcher.CurrentDispatcher, isoStore, isoCatalog);
            Wait(manager.Start(false));
            Check(manager.StorageFailure && !manager.Installed.Any(x => x.Pin == spoofPin) && !manager.Running(builtInId),
                $"V-12: Start refuses tampered receipt for reserved ID {builtInId}");

            // Synthetic PackageInfo bypassing PackageLock.Inspect is still blocked by CommunityManager.Install
            var syntheticInfo = new PackageInfo(spoofPin, false,
                new PluginManifest(builtInId, spoofPin.Version, ["expanded_card"], []),
                [builtInId, builtInId], ["spoof", "spoof"], "spoof", null,
                new LocalMapping(["task", "progress"], 0, 100, "%"));
            Reject(() => Wait(manager.Install(syntheticInfo, spoofZip, source)),
                $"V-12: Install rejects synthetic PackageInfo for reserved ID {builtInId}");

            // Remove/Uninstall must refuse built-in IDs and leave built-in plugin-data untouched
            Reject(() => Wait(manager.Remove(builtInId, uninstall: true)),
                $"V-12: Uninstall rejects reserved ID {builtInId}");
            Reject(() => Wait(manager.Remove(builtInId.ToUpperInvariant(), uninstall: true)),
                $"V-12: Uninstall rejects case-variant reserved ID {builtInId}");
            Check(File.Exists(sentinel) && File.ReadAllText(sentinel) == "built-in-data",
                $"V-12: built-in plugin-data/{builtInId} preserved intact");

            File.Delete(spoofReceipt);
        }
    }

    private static void TestPluginLocalPathAncestorJunctions(string parent)
    {
        // Reparse tag classifier: reject symlinks/junctions/AppExecLink/unknown, allow benign WOF/Dedup/Cloud Files
        Check(!PluginLocalPath.IsBenignNonRedirectingReparseTag(0xA000_0003u)
            && !PluginLocalPath.IsBenignNonRedirectingReparseTag(0xA000_000Cu)
            && !PluginLocalPath.IsBenignNonRedirectingReparseTag(0x8000_001Bu)
            && !PluginLocalPath.IsBenignNonRedirectingReparseTag(0x0000_0000u)
            && PluginLocalPath.IsBenignNonRedirectingReparseTag(0x8000_0017u)
            && PluginLocalPath.IsBenignNonRedirectingReparseTag(0x8000_0013u)
            && PluginLocalPath.IsBenignNonRedirectingReparseTag(0x9000_001Au)
            && PluginLocalPath.IsBenignNonRedirectingReparseTag(0x9000_101Au),
            "PluginLocalPath classifies redirecting links vs benign Windows filesystem reparse tags");

        var box = Directory.CreateDirectory(Path.Combine(parent, "junction-check")).FullName;
        var realLocalAppData = Directory.CreateDirectory(Path.Combine(box, "real-localappdata")).FullName;
        var movedLocalAppData = Path.Combine(box, "moved-localappdata");
        var outsideDir = Directory.CreateDirectory(Path.Combine(box, "outside")).FullName;

        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/c mklink /J \"{movedLocalAppData}\" \"{realLocalAppData}\"")
        { CreateNoWindow = true, UseShellExecute = false }))
        {
            mk!.WaitForExit(5000);
        }

        try
        {
            var shimaDir = Directory.CreateDirectory(Path.Combine(movedLocalAppData, "Shima")).FullName;
            var grantsFile = Path.Combine(shimaDir, "plugin-grants.json");

            // Ancestor at trusted profile root (e.g. C盘搬家 moved AppData\Local via junction) MUST pass
            PluginLocalPath.Check(grantsFile, [movedLocalAppData]);
            Check(true, "PluginLocalPath allows junctioned trusted OS profile base (relocated AppData/Local)");

            // Without treating movedLocalAppData as trusted base, the junction MUST still be rejected
            Reject(() => PluginLocalPath.Check(grantsFile, [box]),
                "PluginLocalPath rejects untrusted junction below scan base");

            // A junction planted INSIDE Shima storage MUST always be rejected even when AppData\Local is trusted
            var evilLink = Path.Combine(shimaDir, "plugin-data");
            using (var mkEvil = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/c mklink /J \"{evilLink}\" \"{outsideDir}\"")
            { CreateNoWindow = true, UseShellExecute = false }))
            {
                mkEvil!.WaitForExit(5000);
            }
            try
            {
                Reject(() => PluginLocalPath.Check(Path.Combine(evilLink, "quick-notes", "prefs.json"), [movedLocalAppData]),
                    "PluginLocalPath rejects redirecting junction planted inside Shima plugin-data");
            }
            finally
            {
                if (Directory.Exists(evilLink)) Directory.Delete(evilLink, false);
            }
        }
        finally
        {
            if (Directory.Exists(movedLocalAppData)) Directory.Delete(movedLocalAppData, false);
        }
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
