using System.IO;
using System.Runtime.InteropServices;

namespace Shima.Plugins;

internal static partial class PluginLocalPath
{
    private const uint ReparseTagNameSurrogateBit = 0x2000_0000u;
    private const uint ReparseTagWof = 0x8000_0017u;
    private const uint ReparseTagDedup = 0x8000_0013u;
    private const uint ReparseTagCloudMask = 0xFFFF_0FFFu;
    private const uint ReparseTagCloudBase = 0x9000_001Au;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct WIN32_FIND_DATAW
    {
        internal uint dwFileAttributes;
        internal ulong ftCreationTime;
        internal ulong ftLastAccessTime;
        internal ulong ftLastWriteTime;
        internal uint nFileSizeHigh;
        internal uint nFileSizeLow;
        internal uint dwReserved0;
        internal uint dwReserved1;
        internal fixed char cFileName[260];
        internal fixed char cAlternateFileName[14];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(IntPtr hFindFile);

    // Check each existing component under the OS/profile base directory before using host-managed
    // storage. Ancestors at or above trusted profile roots (%LOCALAPPDATA%, %APPDATA%, %USERPROFILE%,
    // %TEMP%) may legitimately be user/OS directory junctions (e.g. AppData relocated to another drive),
    // while every component below that base is strictly checked against redirecting links.
    internal static void Check(string path) => Check(path, GetDefaultTrustedBaseRoots());

    internal static void Check(string path, IReadOnlyList<string>? trustedBaseRoots)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.Length > 2 && full.AsSpan(2).Contains(':'))
            throw new IOException("Invalid plugin storage path.");

        var root = Path.GetPathRoot(full)!;
        var scanBase = ResolveScanBase(full, root, trustedBaseRoots);
        var relativeStart = scanBase.Length;
        if (relativeStart >= full.Length) return;

        var current = scanBase;
        foreach (var part in full[relativeStart..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                var attrs = File.GetAttributes(current);
                if (attrs.HasFlag(FileAttributes.ReparsePoint) && IsRedirectingReparsePoint(current))
                    throw new IOException("Plugin storage cannot contain links.");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    internal static bool IsBenignNonRedirectingReparseTag(uint tag)
    {
        if ((tag & ReparseTagNameSurrogateBit) != 0) return false;
        if (tag is ReparseTagWof or ReparseTagDedup) return true;
        if ((tag & ReparseTagCloudMask) == ReparseTagCloudBase) return true;
        return false;
    }

    private static bool IsRedirectingReparsePoint(string path)
    {
        // Fail-closed: only known non-redirecting Windows filesystem transparent reparse tags
        // (WOF/CompactOS, Deduplication, OneDrive Cloud Files) are allowed.
        var handle = FindFirstFileW(path, out var data);
        if (handle == InvalidHandleValue)
            return true;
        try
        {
            if ((data.dwFileAttributes & (uint)FileAttributes.ReparsePoint) == 0)
                return false;
            return !IsBenignNonRedirectingReparseTag(data.dwReserved0);
        }
        finally
        {
            _ = FindClose(handle);
        }
    }

    private static string ResolveScanBase(string full, string driveRoot, IReadOnlyList<string>? trustedBaseRoots)
    {
        var best = driveRoot;
        if (trustedBaseRoots is null || trustedBaseRoots.Count == 0)
            return best;

        for (var i = 0; i < trustedBaseRoots.Count; i++)
        {
            var raw = trustedBaseRoots[i];
            if (string.IsNullOrWhiteSpace(raw)) continue;

            string candidate;
            try
            {
                candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            }
            catch (Exception ex)
            {
                Shima.Core.Diag.RecordSwallowed("PluginLocalPath", ex);
                continue;
            }

            if (candidate.Length <= best.Length) continue;
            if (IsSameOrDescendant(full, candidate))
                best = candidate;
        }

        return best;
    }

    private static bool IsSameOrDescendant(string fullPath, string baseDir)
    {
        if (string.Equals(fullPath, baseDir, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = baseDir.EndsWith(Path.DirectorySeparatorChar)
            ? baseDir
            : baseDir + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string[] GetDefaultTrustedBaseRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetTempPath(),
    ];
}
