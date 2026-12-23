using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Shima.Plugins;

internal static class SafePluginArchiveExtractor
{
    internal const int MaxEntries = 256, MaxBytes = 32 * 1024 * 1024;
    private static readonly Regex Device = new(@"\A(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool ValidName(string path) => path.Length is > 0 and <= 200 && path.Split('/').All(part =>
        Regex.IsMatch(part, @"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]{0,99}\z") && !part.EndsWith('.') && !Device.IsMatch(part));

    internal static byte[] SmallFile(string path, int limit = SepPayloadValidator.MaxBytes) =>
        SmallFile(path, out _, limit);

    internal static byte[] SmallFile(string path, out DateTime written, int limit = SepPayloadValidator.MaxBytes)
    {
        PluginLocalPath.Check(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        written = File.GetLastWriteTimeUtc(file.SafeFileHandle);
        if (file.Length <= 0 || file.Length > limit) throw new InvalidDataException("File size.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("File changed.");
        return bytes;
    }

    internal static string Install(string root, PackageInfo info, byte[] zip)
    {
        if (!info.CanInstall || zip.Length != info.Pin.ByteSize || PackageLock.Digest(zip) != info.Pin.Sha256)
            throw new InvalidDataException("Package digest.");
        var destination = Path.Combine(root, "plugins", info.Id, info.Pin.Version);
        var stage = Path.Combine(root, "plugins", ".staging", Guid.NewGuid().ToString("N"));
        PluginLocalPath.Check(stage);
        PluginLocalPath.Check(destination);
        if (Directory.Exists(stage)) throw new IOException();
        Directory.CreateDirectory(stage);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
            if (archive.Entries.Count is < 1 or > MaxEntries || (info.Map != null && archive.Entries.Count != 1))
                throw new InvalidDataException("Entry count.");
            int total = 0;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[32768];
            foreach (var entry in archive.Entries)
            {
                var directory = entry.FullName.EndsWith('/');
                string name = directory ? entry.FullName[..^1] : entry.FullName;
                if (info.Entry == null && !directory && name != "shima-plugin.json" && !PluginIconLoader.IsPngPath(name))
                    throw new InvalidDataException("Snapshot packages only support PNG icons.");
                int type = (entry.ExternalAttributes >> 16) & 0xf000;
                if (!ValidName(name) || !paths.Add(name) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                    type != 0 && type != (directory ? 0x4000 : 0x8000) || entry.Length > MaxBytes - total)
                    throw new InvalidDataException("Entry rejected.");
                var path = Path.Combine(stage, name);
                PluginLocalPath.Check(path);
                if (directory)
                {
                    if (entry.Length != 0) throw new InvalidDataException();
                    Directory.CreateDirectory(path);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = entry.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                int count;
                while ((count = input.Read(buffer)) != 0)
                {
                    if ((total += count) > MaxBytes) throw new InvalidDataException("Expanded size.");
                    output.Write(buffer, 0, count);
                }
                if (output.Length != entry.Length) throw new InvalidDataException("Bad size.");
            }
            var manifest = SmallFile(Path.Combine(stage, "shima-plugin.json"));
            if (!manifest.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(info.Pin.Manifest)) ||
                info.Entry != null && !File.Exists(Path.Combine(stage, info.Entry)))
                throw new InvalidDataException("Manifest or entry mismatch.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (Directory.Exists(destination))
            {
                // A restart or retry may reuse only an exact copy of the same locked archive.
                Compare(stage, destination);
            }
            else Directory.Move(stage, destination);
            return destination;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static void Compare(string expected, string actual)
    {
        PluginLocalPath.Check(actual);
        var entries = Directory.GetFileSystemEntries(expected);
        if (Directory.EnumerateFileSystemEntries(actual).Take(entries.Length + 1).Count() != entries.Length)
            throw new InvalidDataException("Extra files.");
        foreach (var source in entries)
        {
            var target = Path.Combine(actual, Path.GetFileName(source));
            PluginLocalPath.Check(target);
            if (Directory.Exists(source)) Compare(source, target);
            else
            {
                using var file = File.OpenRead(target);
                if (file.Length != new FileInfo(source).Length ||
                    !System.Security.Cryptography.SHA256.HashData(file).AsSpan().SequenceEqual(
                        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))))
                    throw new InvalidDataException("Installed package changed.");
            }
        }
    }
}
