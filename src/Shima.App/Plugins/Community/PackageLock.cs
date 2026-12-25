using System.Collections.Frozen;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static Shima.Plugins.SepPayloadValidator;

namespace Shima.Plugins;

internal sealed record PackageLock(string Repository, long RepoId, long OwnerId, string SubDir, string Version,
    string Arch, long ReleaseId, long AssetId, int ByteSize, string Sha256, string Tag, string Asset, string Manifest, bool Paused)
{
    internal const int MaxArchive = 16 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, MaxDepth = 14,
        NumberHandling = JsonNumberHandling.Strict, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };
    internal static string Platform => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
        System.Runtime.InteropServices.Architecture.Arm64 ? "win-arm64" : "win-x64";
    internal string Origin => $"github:{OwnerId}/{RepoId}/{Repository}/{SubDir}";
    internal string Download => $"https://github.com/{Repository}/releases/download/{Tag}/{Asset}";
    internal bool Locked => !Paused && ReleaseId > 0 && AssetId > 0 && ByteSize is > 0 and <= MaxArchive &&
        Regex.IsMatch(Sha256, @"\A[a-f0-9]{64}\z") && Regex.IsMatch(Asset, @"\A[a-zA-Z0-9_.-]{1,120}\.zip\z") &&
        (Tag == Version || Tag == "v" + Version);
    internal static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal static readonly FrozenSet<string> ReservedBuiltInIds = new[]
    {
        CodexPackage.Id,
        "codex-quota-sample", // Retired built-in. Never let a community package reuse its grants or data.
        JapaneseStudyPlugin.Id,
        RamCleanerPlugin.Id,
        SedentaryReminderPlugin.Id,
        QuickNotesPlugin.Id,
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static bool IsReservedBuiltInId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ReservedBuiltInIds.Contains(id);

    private static readonly Version CurrentVersion = typeof(PackageLock).Assembly.GetName().Version!;
    private static void CheckMinimum(string minimum)
    {
        Require(Regex.IsMatch(minimum, @"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}\z"));
        if (System.Version.Parse(minimum) > CurrentVersion) throw new NotSupportedException("Newer host required.");
    }

    internal PackageInfo Inspect(bool official)
    {
        Require(RepoId > 0 && OwnerId > 0 && Arch is "win-x64" or "win-arm64" &&
            Regex.IsMatch(Repository, @"\A[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z") &&
            Regex.IsMatch(Version, @"\A[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}\z") &&
            (SubDir == "" || SafePluginArchiveExtractor.ValidName(SubDir)) && (!official || Locked));
        return Parse(Encoding.UTF8.GetBytes(Manifest), root =>
        {
            static void Only(JsonElement el, params string[] names) =>
                Require(el.EnumerateObject().All(x => names.Contains(x.Name)));
            Only(root, "schemaVersion", "id", "version", "minShimaVersion", "name", "summary", "author",
                "runtime", "slots", "permissions");
            var id = Text(root, "id", 32);
            Require(root.GetProperty("schemaVersion").GetInt32() == 1 &&
                Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9-]{1,31}\z") && SafePluginArchiveExtractor.ValidName(id) &&
                !IsReservedBuiltInId(id) && Text(root, "version") == Version);
            CheckMinimum(Text(root, "minShimaVersion"));
            var runtime = root.GetProperty("runtime");
            var kind = Text(runtime, "kind");
            var author = root.GetProperty("author");
            Only(author, "name");
            var permissions = root.GetProperty("permissions");
            Only(permissions, "actions");
            var slots = Strings(root.GetProperty("slots"));
            var actions = Strings(permissions.GetProperty("actions"));
            Require(slots.Contains("expanded_card") && slots.All(x => x is "expanded_card" or "right_split" or "transient_notice"));
            string? entry = null;
            LocalMapping? map = null;
            if (kind == "stdio")
            {
                Only(runtime, "kind", "protocolMajor", "entry");
                Require(runtime.GetProperty("protocolMajor").GetInt32() == 1 && (actions.IsEmpty || actions is ["invoke"]));
                var entries = runtime.GetProperty("entry");
                Only(entries, "win-x64", "win-arm64");
                foreach (var rid in new[] { "win-x64", "win-arm64" })
                {
                    string path = Text(entries, rid, 160);
                    Require(SafePluginArchiveExtractor.ValidName(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                }
                entry = Text(entries, Arch);
            }
            else if (kind == "local-json")
            {
                Only(runtime, "kind", "source", "field", "min", "max", "unit");
                var fields = runtime.GetProperty("field").EnumerateArray().Select(v => v.GetString() ?? "").ToArray();
                var min = runtime.GetProperty("min").GetDouble();
                var max = runtime.GetProperty("max").GetDouble();
                var unit = Text(runtime, "unit", 6);
                Require(runtime.GetProperty("source").GetInt32() == 1 && fields.Length is >= 1 and <= 6 &&
                    fields.All(f => Regex.IsMatch(f, @"\A[a-zA-Z_][a-zA-Z0-9_-]{0,31}\z")) &&
                    max > min && double.IsFinite(max - min) && Regex.IsMatch(unit, @"\A[a-zA-Z%°\u4e00-\u9fff]+\z") &&
                    actions.IsEmpty && !slots.Contains("transient_notice"));
                map = new(fields, min, max, unit);
            }
            else
            {
                Only(runtime, "kind", "dataVersion");
                Require(kind == "file-snapshot" && runtime.GetProperty("dataVersion").GetInt32() == 1 && actions.IsEmpty);
            }
            string[] Localized(string key, int max)
            {
                var obj = root.GetProperty(key);
                Only(obj, "zh", "en");
                return [Text(obj, "en", max), Text(obj, "zh", max)];
            }
            return new PackageInfo(this, official, new(id, Version, slots, actions), Localized("name", 64),
                Localized("summary", 256), Text(author, "name", 64), entry, map);
        });
    }
}

internal sealed record PackageInfo(PackageLock Pin, bool Official, PluginManifest Contract, string[] Names,
    string[] Summaries, string Author, string? Entry, LocalMapping? Map)
{
    internal string Id => Contract.Id;
    internal string Name => Core.Loc.Pick(Names[0], Names[1]);
    internal string Summary => Core.Loc.Pick(Summaries[0], Summaries[1]);
    internal string Source => (Official ? "signed:" : "community:") + Pin.Origin;
    internal bool CanInstall => Pin.Locked && (Official || Map != null) && Pin.Arch == PackageLock.Platform;
    internal string Badge => Official ? Core.Loc.Pick("Official pick", "官方精选") :
        Core.Loc.Pick("Community · Not officially reviewed", "社区 · 未经官方审核");
}

internal sealed record LocalMapping(string[] Fields, double Min, double Max, string Unit)
{
    internal PluginSnapshot Read(byte[] bytes, long seq, bool right) => Parse(bytes, root =>
    {
        foreach (string field in Fields) root = root.GetProperty(field);
        double value = root.GetDouble();
        Require(value >= Min && value <= Max);
        double ratio = (value - Min) / (Max - Min);
        var label = Fields[^1];
        var text = value.ToString("G6", CultureInfo.InvariantCulture) + Unit;
        return new PluginSnapshot("local", seq, DateTimeOffset.UtcNow, 300, $"{label} {text}",
            right && text.Length <= 16 ? new(text, "neutral", ratio) : null, [new PluginProgress(label, ratio, text, "neutral")]);
    });
}
