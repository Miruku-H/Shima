using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Shima.Core;

internal readonly record struct MemorySnapshot(ulong TotalBytes, ulong AvailableBytes, uint LoadPercent)
{
    public ulong UsedBytes => TotalBytes > AvailableBytes ? TotalBytes - AvailableBytes : 0;
    public double UsedRatio => TotalBytes > 0 ? Math.Clamp((double)UsedBytes / TotalBytes, 0.0, 1.0) : 0.0;
    public uint EffectiveLoadPercent => LoadPercent is > 0 and <= 100
        ? LoadPercent
        : (uint)Math.Clamp((int)Math.Round(UsedRatio * 100.0), 0, 100);
}

internal readonly record struct MemoryCleanResult(
    MemorySnapshot Before,
    MemorySnapshot After,
    long FreedBytes,
    int TrimmedProcesses,
    int SkippedProcesses,
    DateTimeOffset CompletedAt);

internal interface IMemoryCleanerBackend
{
    MemorySnapshot ReadMemory();
    MemoryCleanResult CleanWorkingSets();
}

/// <summary>
/// 零第三方依赖、零提权（0 UAC）的 Windows 工作集内存整理器：
/// 使用 GlobalMemoryStatusEx 读取全局物理内存，并用最小权限 OpenProcess + K32EmptyWorkingSet
/// 收缩当前用户后台进程工作集；跳过 Shima 自身与核心系统/合成器进程，绝不触发 UAC 或拖垮桌面合成器。
/// </summary>
internal sealed class WindowsMemoryCleanerBackend : IMemoryCleanerBackend
{
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TrimAccess = ProcessSetQuota | ProcessQueryLimitedInformation;

    // 显式跳过系统核心、合成器与音频引擎进程，防止工作集收缩导致 dwm 或音频瞬时抖动。
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle",
        "System",
        "Registry",
        "Memory Compression",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "dwm",
        "audiodg",
        "fontdrvhost",
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static bool IsProtectedProcessName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && ProtectedProcessNames.Contains(name.Trim());

    public MemorySnapshot ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
            return default;
        return new MemorySnapshot(status.TotalPhys, status.AvailPhys, status.MemoryLoad);
    }

    public MemoryCleanResult CleanWorkingSets()
    {
        var before = ReadMemory();
        var selfPid = Environment.ProcessId;
        var trimmed = 0;
        var skipped = 0;

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex) { Diag.RecordSwallowed("MemoryCleaner", ex); return new MemoryCleanResult(before, before, 0, 0, 0, DateTimeOffset.UtcNow); }

        foreach (var proc in processes)
        {
            try
            {
                var pid = proc.Id;
                if (pid <= 4 || pid == selfPid)
                {
                    skipped++;
                    continue;
                }

                string? name = null;
                try { name = proc.ProcessName; } catch (Exception ex) { Diag.RecordSwallowed("MemoryCleaner", ex); }
                if (IsProtectedProcessName(name))
                {
                    skipped++;
                    continue;
                }

                var handle = OpenProcess(TrimAccess, false, (uint)pid);
                if (handle == IntPtr.Zero)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    if (K32EmptyWorkingSet(handle)) trimmed++;
                    else skipped++;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("MemoryCleaner", ex);
                skipped++;
            }
            finally
            {
                proc.Dispose();
            }
        }

        var after = ReadMemory();
        var freed = after.AvailableBytes > before.AvailableBytes
            ? (long)(after.AvailableBytes - before.AvailableBytes)
            : 0L;
        return new MemoryCleanResult(before, after, freed, trimmed, skipped, DateTimeOffset.UtcNow);
    }

    internal static string FormatGigabytes(ulong bytes)
    {
        var gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    }

    internal static string? FormatFreed(long freedBytes)
    {
        const long minDisplayBytes = 10L * 1024 * 1024; // < 10 MB 诚实显示「已整理」而非误导性 0 MB
        if (freedBytes < minDisplayBytes) return null;
        var mb = freedBytes / (1024.0 * 1024.0);
        if (mb >= 1024.0)
            return (mb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        return ((int)Math.Round(mb)).ToString(CultureInfo.InvariantCulture) + " MB";
    }

    internal static string? FormatFreedCompact(long freedBytes)
    {
        const long minDisplayBytes = 10L * 1024 * 1024;
        if (freedBytes < minDisplayBytes) return null;
        var mb = freedBytes / (1024.0 * 1024.0);
        if (mb >= 1024.0)
            return (mb / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + "G";
        return ((int)Math.Round(mb)).ToString(CultureInfo.InvariantCulture) + "M";
    }
}
