using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Shima.Core;

namespace Shima.Plugins;

internal sealed class CodexPackage
{
    internal const string Id = "codex-quota", Version = "1.0.0", Origin = "builtin:shima/codex-quota";
    internal const string Entry = "Shima.CodexQuota.exe";
    internal string Root { get; }
    internal string Package { get; }
    internal string Data { get; }
    internal string Executable => Path.Combine(Package, Entry);
    private string ManifestFile => Path.Combine(Package, "shima-plugin.json");
    private string Preference => Path.Combine(Data, "right");
    private readonly PluginGrantStore _grants;
    private readonly byte[] _manifest = Resource("CodexManifest"), _program = Resource("CodexQuota");
    internal PluginManifest Manifest { get; }
    internal string Digest { get; }
    internal bool Granted => _grants.IsGranted(Id, Origin, Digest);
    internal bool Right => File.Exists(Preference);

    private sealed record StoredGrant(string Source, string PackageDigest);

    // Detects an active grant from an earlier built-in Shima release (same Id + Origin, different
    // valid SHA-256 package digest) so upgrading Shima smoothly reinstalls the updated embedded
    // companion without losing user consent. Never matches ungranted, revoked, or foreign grants.
    internal bool HasPriorBuiltinGrant()
    {
        var grantsPath = Path.Combine(Root, "plugin-grants.json");
        try
        {
            PluginLocalPath.Check(grantsPath);
            using var file = new FileStream(grantsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length == 0 || file.Length > 64 * 1024) return false;
            var grants = JsonSerializer.Deserialize<Dictionary<string, StoredGrant>>(file,
                new JsonSerializerOptions { AllowDuplicateProperties = false, MaxDepth = 3 });
            if (grants is null || !grants.TryGetValue(Id, out var grant) || grant is null)
                return false;
            return string.Equals(grant.Source, Origin, StringComparison.Ordinal)
                && IsSha256Hex(grant.PackageDigest)
                && !string.Equals(grant.PackageDigest, Digest, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Diag.RecordSwallowed("CodexPackage", e);
            return false;
        }
    }

    private static bool IsSha256Hex(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
            if (!hex) return false;
        }
        return true;
    }

    internal CodexPackage(string root)
    {
        Root = Path.GetFullPath(root);
        _grants = new(Root);
        Package = Path.Combine(Root, "plugins", Id, Version);
        Data = Path.Combine(Root, "plugin-data", Id);
        Manifest = SepPayloadValidator.ParseManifest(_manifest, managed: true);
        Digest = Convert.ToHexString(SHA256.HashData([.. SHA256.HashData(_manifest), .. SHA256.HashData(_program)]));
    }

    private static byte[] Resource(string name)
    {
        using var resource = typeof(CodexPackage).Assembly.GetManifestResourceStream("Shima.Plugins." + name)!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal void SetRight(bool value)
    {
        PluginLocalPath.Check(Preference);
        if (value) AtomicFile.WriteText(Preference, "1");
        else if (File.Exists(Preference)) File.Delete(Preference);
    }

    internal void Revoke() => _grants.SetGranted(Id, Origin, Digest, false);

    internal void Install()
    {
        PluginLocalPath.Check(Executable);
        PluginLocalPath.Check(ManifestFile);
        PluginLocalPath.Check(Data);
        Directory.CreateDirectory(Package);
        Directory.CreateDirectory(Data);
        Write(Executable, _program);
        Write(ManifestFile, _manifest);
        using var pinned = Pin();
        _grants.SetGranted(Id, Origin, Digest, true);
    }

    private static void Write(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    // Pin the verified executable across CreateProcess. Reject injected side files (including CLR config).
    internal FileStream Pin()
    {
        PluginLocalPath.Check(Executable);
        PluginLocalPath.Check(ManifestFile);
        PluginLocalPath.Check(Data);
        if (!Directory.Exists(Data) || Directory.EnumerateFileSystemEntries(Package).Count() != 2)
            throw new IOException("Unexpected package contents.");
        using var meta = Verify(ManifestFile, _manifest);
        return Verify(Executable, _program);
    }

    private static FileStream Verify(string file, byte[] expected)
    {
        var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (input.Length != expected.Length || !SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(expected)))
                throw new IOException("Package changed.");
            return input;
        }
        catch { input.Dispose(); throw; }
    }

    internal void Uninstall()
    {
        foreach (var directory in new[] { Package, Data })
        {
            PluginLocalPath.Check(directory);
            if (!Directory.Exists(directory)) continue;
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                PluginLocalPath.Check(path);
                // Never follow a directory tree or delete files outside the reviewed package inventory.
                if (path == ManifestFile || path == Executable || path == Preference)
                    DeleteWithRetry(path);
            }
            DeleteDirectoryWithRetry(directory);
        }
    }

    private static void DeleteWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void DeleteDirectoryWithRetry(string directory)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: false);
                return;
            }
            catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
