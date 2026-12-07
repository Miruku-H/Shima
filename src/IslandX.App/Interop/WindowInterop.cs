using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;

namespace IslandX.Interop;

internal static class WindowInterop
{
    /// <summary>
    /// 把 WPF 窗口改造成"悬浮件"：点击不抢焦点、不进 Alt+Tab、不占任务栏。
    /// 必须在 SourceInitialized 之后调用（此时 HWND 才存在）。
    /// </summary>
    internal static void MakeOverlay(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var exStyle = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    /// <summary>
    /// 重新抢占置顶层级。其他置顶窗口（输入法候选、部分播放器）会盖住岛体，
    /// 所以需要低频巡检把自己抬回去。
    /// </summary>
    internal static void ReassertTopmost(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        NativeMethods.SetWindowPos(
            hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// 前台是否为全屏应用（独占全屏游戏、无边框全屏游戏、浏览器 F11 / 视频全屏、投影模式），此时岛体应当隐藏、
    /// 且不再周期性重申置顶。
    /// 刻意不认 ImmersiveApp：开始菜单打开时也是这个值，认了岛就会跟着消失。
    /// </summary>
    /// <param name="islandHwnd">岛体窗口句柄；给出时几何判定只认与岛体同一显示器上的全屏窗口（多屏时副屏全屏不影响主屏岛体）。</param>
    internal static bool ShouldYieldToFullscreen(IntPtr islandHwnd = default)
    {
        // 截屏工具的冻结覆层（Win+Shift+S ScreenClippingHost / Snipaste / PixPin 等）本身就位于顶层；
        // 若期间将岛体设为 Hidden，截屏结束覆层撤走后岛体会空窗消失片刻再回来，故截屏期间不触发隐藏。
        if (IsForegroundScreenshotOverlay())
            return false;

        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0
            && state is NativeMethods.UserNotificationState.Busy
                or NativeMethods.UserNotificationState.RunningD3dFullScreen
                or NativeMethods.UserNotificationState.PresentationMode)
        {
            return true;
        }

        // QUNS 对无边框全屏（多数现代游戏、浏览器 F11 / 网页视频全屏）并不总能报出 BUSY，补一道几何判定。
        return IsForegroundCoveringMonitor(islandHwnd);
    }

    private static readonly string[] ScreenshotOverlayProcesses =
    [
        "ScreenClippingHost",
        "SnippingTool",
        "Snipaste",
        "PixPin",
        "ShareX",
        "FSCapture",
    ];

    internal static bool IsScreenshotOverlayProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        var clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
        for (var i = 0; i < ScreenshotOverlayProcesses.Length; i++)
        {
            if (string.Equals(clean, ScreenshotOverlayProcesses[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsForegroundScreenshotOverlay()
    {
        try
        {
            var fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            _ = NativeMethods.GetWindowThreadProcessId(fg, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return false;

            using var proc = Process.GetProcessById((int)pid);
            return IsScreenshotOverlayProcessName(proc.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>不参与全屏判定的系统外壳窗口类（桌面、任务栏、开始菜单 / 搜索 / 任务视图等沉浸式外壳）。</summary>
    private static readonly string[] ShellClassNames =
    [
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame",
        "TaskSwitcherWnd",
        "ForegroundStaging",
        "LockScreenControllerProxyWindow",
    ];

    /// <summary>
    /// 前台窗口（非外壳 / 桌面 / 本进程窗口）是否覆盖其所在显示器的完整物理边界且没有标题栏。
    /// 去掉标题栏这一条是为了排除"任务栏自动隐藏 + 最大化"这类边框溢出到显示器外的普通窗口。
    /// </summary>
    private static bool IsForegroundCoveringMonitor(IntPtr islandHwnd)
    {
        try
        {
            var fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == NativeMethods.GetShellWindow() || fg == NativeMethods.GetDesktopWindow()) return false;
            if (!NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg)) return false;

            _ = NativeMethods.GetWindowThreadProcessId(fg, out var pid);
            if (pid == (uint)Environment.ProcessId) return false;

            var buf = new char[256];
            var len = NativeMethods.GetClassName(fg, buf, buf.Length);
            if (len > 0)
            {
                var cls = new string(buf, 0, len);
                foreach (var shell in ShellClassNames)
                {
                    if (string.Equals(cls, shell, StringComparison.Ordinal)) return false;
                }
            }

            var style = (long)NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_STYLE);
            if ((style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION) return false;

            if (!NativeMethods.GetWindowRect(fg, out var wr)) return false;

            var monitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;
            if (islandHwnd != IntPtr.Zero
                && NativeMethods.MonitorFromWindow(islandHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) != monitor)
            {
                return false;
            }

            var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(monitor, ref mi)) return false;

            var mr = mi.rcMonitor;
            return mr.Width > 0 && mr.Height > 0
                && wr.Left <= mr.Left && wr.Top <= mr.Top
                && wr.Right >= mr.Right && wr.Bottom >= mr.Bottom;
        }
        catch
        {
            return false;
        }
    }
}
