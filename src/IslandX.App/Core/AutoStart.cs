using Microsoft.Win32;

namespace IslandX.Core;

/// <summary>
/// 开机自启，走 HKCU 的 Run 键。
///
/// 不用启动文件夹：那是个用户能看见也能随手删掉的 .lnk，状态查询还得解析快捷方式。
/// 也不用计划任务：那需要管理员权限，而这只是个托盘小程序。
/// HKCU\...\Run 不需要提权，读写都是一行。
/// </summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "IslandX";

    /// <summary>
    /// 当前是否已注册。比较的是可执行文件路径本身（兼容带或不带 --autostart 参数）——
    /// 程序被移动过之后，注册表里还留着指向旧位置的项，那种情况应视为"未启用"并允许重新写入。
    /// </summary>
    public static bool IsEnabled
    {
        get
        {
            if (string.IsNullOrEmpty(Environment.ProcessPath)) return false;

            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                if (key?.GetValue(ValueName) is not string registered) return false;
                return MatchesCommandLine(registered, Environment.ProcessPath, out _);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>若当前已启用自启但注册表仍为不带 --autostart 的旧格式，则静默升级为带参数命令行。</summary>
    public static void UpgradeCommandLineIfNeeded()
    {
        if (string.IsNullOrEmpty(Environment.ProcessPath)) return;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is not string registered) return;

            if (MatchesCommandLine(registered, Environment.ProcessPath, out var hasAutoStart)
                && !hasAutoStart)
            {
                key.SetValue(ValueName, CommandLine, RegistryValueKind.String);
            }
        }
        catch
        {
            // 策略限制或权限不足时静默忽略
        }
    }

    /// <summary>判断本次进程启动参数是否包含 --autostart（忽略大小写）。</summary>
    public static bool IsAutoStartLaunch(string[]? args)
    {
        if (args is null || args.Length == 0) return false;
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>设置开机自启。返回是否达到了期望状态。</summary>
    public static bool Set(bool enabled)
    {
        if (enabled && string.IsNullOrEmpty(Environment.ProcessPath)) return false;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key is null) return false;

            if (enabled) key.SetValue(ValueName, CommandLine, RegistryValueKind.String);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 可执行文件路径，带引号并附加 --autostart —— 路径里有空格时不加引号，
    /// 系统会把 "C:\Program Files\..." 拆成两个参数，启动直接失败。
    /// </summary>
    private static string CommandLine
    {
        get
        {
            var path = Environment.ProcessPath ?? "";
            return $"\"{path}\" --autostart";
        }
    }

    internal static bool MatchesCommandLine(string? registered, string? processPath, out bool hasAutoStartArg)
    {
        hasAutoStartArg = false;
        if (string.IsNullOrWhiteSpace(registered) || string.IsNullOrWhiteSpace(processPath))
            return false;

        var trimmed = registered.Trim();
        string exeToken;
        string remainder;

        if (trimmed.StartsWith('"'))
        {
            var closeQuote = trimmed.IndexOf('"', 1);
            if (closeQuote <= 1) return false;
            exeToken = trimmed[1..closeQuote];
            remainder = trimmed[(closeQuote + 1)..].Trim();
        }
        else if (string.Equals(trimmed, processPath.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            exeToken = trimmed;
            remainder = string.Empty;
        }
        else
        {
            var firstSpace = trimmed.IndexOfAny([' ', '\t']);
            if (firstSpace < 0)
            {
                exeToken = trimmed;
                remainder = string.Empty;
            }
            else
            {
                exeToken = trimmed[..firstSpace];
                remainder = trimmed[(firstSpace + 1)..].Trim();
            }
        }

        if (!string.Equals(exeToken.Trim(), processPath.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrEmpty(remainder))
        {
            hasAutoStartArg = false;
            return true;
        }

        if (string.Equals(remainder, "--autostart", StringComparison.OrdinalIgnoreCase))
        {
            hasAutoStartArg = true;
            return true;
        }

        return false;
    }
}
