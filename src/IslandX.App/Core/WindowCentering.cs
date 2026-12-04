using System;
using System.Runtime.InteropServices;
using System.Windows;
using IslandX.Interop;

namespace IslandX.Core;

/// <summary>
/// 窗口物理居中与屏幕旋转自适应核心计算。
/// 纯逻辑计算：计算物理居中坐标、DPI 换算、漂移判定、对称性判定。
/// </summary>
public static class WindowCentering
{
    public const int WM_DISPLAYCHANGE = NativeMethods.WM_DISPLAYCHANGE;
    public const int WM_DPICHANGED = NativeMethods.WM_DPICHANGED;

    /// <summary>
    /// 判断 Win32 消息是否为显示器变更或 DPI 变更消息。
    /// </summary>
    public static bool IsDisplayOrDpiChanged(int msg) =>
        msg is WM_DISPLAYCHANGE or WM_DPICHANGED;

    /// <summary>
    /// 显示器工作区物理矩形（以物理像素为单位）。
    /// </summary>
    public readonly record struct MonitorWorkArea(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// <summary>
    /// 从 Win32 RECT 转换为 MonitorWorkArea。
    /// </summary>
    internal static MonitorWorkArea FromRect(NativeMethods.RECT rect) =>
        new(rect.Left, rect.Top, rect.Right, rect.Bottom);

    /// <summary>
    /// 计算物理居中的 Left 坐标（以 DIP 为单位）。
    /// 满足PROJECT.md接口契约：
    /// CalculatePhysicalCenteredLeft(double monitorLeftDip, double monitorWidthDip, double windowWidthDip)
    /// </summary>
    public static double CalculatePhysicalCenteredLeft(double monitorLeftDip, double monitorWidthDip, double windowWidthDip)
    {
        return monitorLeftDip + (monitorWidthDip - windowWidthDip) / 2.0;
    }

    /// <summary>
    /// 基于工作区物理矩形与 DPI 换算计算窗口在 WPF DIP 坐标系下的物理居中坐标。
    /// </summary>
    public static (double Left, double Top) Calculate(
        MonitorWorkArea workArea,
        double windowWidthDip,
        double dpiScaleX,
        double dpiScaleY = 0)
    {
        if (!double.IsFinite(dpiScaleX) || dpiScaleX <= 0) dpiScaleX = 1.0;
        if (!double.IsFinite(dpiScaleY) || dpiScaleY <= 0) dpiScaleY = dpiScaleX;

        double workDipLeft = workArea.Left / dpiScaleX;
        double workDipTop = workArea.Top / dpiScaleY;
        double workDipWidth = workArea.Width / dpiScaleX;

        double targetLeft = CalculatePhysicalCenteredLeft(workDipLeft, workDipWidth, windowWidthDip);
        double targetTop = workDipTop;

        return (targetLeft, targetTop);
    }

    /// <summary>
    /// 尝试通过窗口句柄获取所在显示器的工作区 DIP 矩形与 DPI 缩放比。
    /// 满足PROJECT.md接口契约：
    /// TryGetMonitorWorkAreaDip(IntPtr hWnd, out Rect workAreaDip, out double dpiScaleX, out double dpiScaleY)
    /// </summary>
    public static bool TryGetMonitorWorkAreaDip(IntPtr hWnd, out Rect workAreaDip, out double dpiScaleX, out double dpiScaleY)
    {
        workAreaDip = Rect.Empty;
        dpiScaleX = 1.0;
        dpiScaleY = 1.0;

        if (hWnd == IntPtr.Zero) return false;

        IntPtr hMonitor = NativeMethods.MonitorFromWindow(hWnd, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        if (hMonitor == IntPtr.Zero) return false;

        var mi = new NativeMethods.MONITORINFO();
        mi.cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>();
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref mi)) return false;

        uint winDpi = NativeMethods.GetDpiForWindow(hWnd);
        if (winDpi > 0)
        {
            dpiScaleX = winDpi / 96.0;
            dpiScaleY = dpiScaleX;
        }

        double left = mi.rcWork.Left / dpiScaleX;
        double top = mi.rcWork.Top / dpiScaleY;
        double width = mi.rcWork.Width / dpiScaleX;
        double height = mi.rcWork.Height / dpiScaleY;

        workAreaDip = new Rect(left, top, width, height);
        return true;
    }

    /// <summary>
    /// 判断当前 Left 坐标是否已在物理居中容差范围内。
    /// 满足PROJECT.md接口契约：
    /// IsPhysicallyCentered(double currentLeft, double monitorLeftDip, double monitorWidthDip, double windowWidthDip, double toleranceDip = 1.0)
    /// </summary>
    public static bool IsPhysicallyCentered(
        double currentLeft,
        double monitorLeftDip,
        double monitorWidthDip,
        double windowWidthDip,
        double toleranceDip = 1.0)
    {
        double targetLeft = CalculatePhysicalCenteredLeft(monitorLeftDip, monitorWidthDip, windowWidthDip);
        return Math.Abs(currentLeft - targetLeft) <= toleranceDip;
    }

    /// <summary>
    /// 判断窗口当前坐标 (Left, Top) 是否相对于目标坐标发生漂移。
    /// tolerance 默认为 0.5 DIP（在 200% DPI 下对应 1 物理像素），避免微小浮点误差频繁触发纠偏。
    /// </summary>
    public static bool IsDrifted(
        double currentLeft,
        double currentTop,
        double targetLeft,
        double targetTop,
        double tolerance = 0.5)
    {
        return Math.Abs(currentLeft - targetLeft) > tolerance || Math.Abs(currentTop - targetTop) > tolerance;
    }

    /// <summary>
    /// 校验窗口在工作区内的左右物理像素边距是否对称（误差在 1 物理像素内）。
    /// </summary>
    public static bool IsPhysicallySymmetric(
        MonitorWorkArea workArea,
        double windowLeftDip,
        double windowWidthDip,
        double dpiScaleX)
    {
        if (!double.IsFinite(dpiScaleX) || dpiScaleX <= 0) dpiScaleX = 1.0;

        double leftPhys = (windowLeftDip * dpiScaleX) - workArea.Left;
        double rightPhys = workArea.Right - ((windowLeftDip + windowWidthDip) * dpiScaleX);

        return Math.Abs(leftPhys - rightPhys) <= 1.0;
    }
}
