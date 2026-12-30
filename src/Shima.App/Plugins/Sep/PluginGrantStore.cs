using System.IO;
using System.Text.Json;
using Shima.Core;

namespace Shima.Plugins;

internal sealed class PluginGrantStore(string? root = null)
{
    private static readonly object Sync = new();
    private readonly string _path = Path.Combine(root ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shima"), "plugin-grants.json");
    private sealed record Grant(string Source, string PackageDigest);

    public bool IsGranted(string instanceId, string source, string packageDigest)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(source) ||
            string.IsNullOrWhiteSpace(packageDigest)) return false;
        lock (Sync)
            return Read().TryGetValue(instanceId, out var grant) && grant == new Grant(source, packageDigest);
    }

    public void SetGranted(string instanceId, string source, string packageDigest, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDigest);
        lock (Sync)
        {
            PluginLocalPath.Check(_path);
            var grants = Read(forUpdate: true);
            if (enabled) grants[instanceId] = new Grant(source, packageDigest);
            else if (!grants.Remove(instanceId)) return;
            var serialized = JsonSerializer.Serialize(grants);
            if (System.Text.Encoding.UTF8.GetByteCount(serialized) > 64 * 1024) throw new IOException("Grant store full.");
            AtomicFile.WriteText(_path, serialized);
        }
    }

    private Dictionary<string, Grant> Read(bool forUpdate = false)
    {
        try
        {
            PluginLocalPath.Check(_path);
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > 64 * 1024) throw new IOException("Grant store full.");
            return JsonSerializer.Deserialize<Dictionary<string, Grant>>(file,
                new JsonSerializerOptions { AllowDuplicateProperties = false, MaxDepth = 3 }) ?? throw new JsonException();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException ex) when (forUpdate) { throw new IOException("Invalid grant store.", ex); }
        catch (Exception ex) when (!forUpdate && ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Diag.RecordSwallowed("PluginGrantStore", ex);
            return [];
        }
    }
}
