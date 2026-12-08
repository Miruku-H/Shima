using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using IslandX.Core;
using IslandX.Interop;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace IslandX.Tray;

/// <summary>
/// 托盘驻留入口。
///
/// 左键单击直接切换岛体展开态；右键改为弹出自定义 WPF 暗色 G3 Squircle 弹层
/// （<see cref="TrayMenuWindow"/>），复用同一窗口实例与 HWND，不再挂载旧版 WinForms <c>ContextMenuStrip</c>。
/// </summary>
public sealed class TrayIconHost : IDisposable
{
    /// <summary>
    /// 防止"右键再次点击托盘图标以关闭菜单"时因 MouseDown 先触发 Deactivated 隐藏、
    /// 随后 MouseUp 立即把菜单重新弹开的防抖窗口（毫秒）。
    /// </summary>
    private const long ReopenBounceGuardMs = 180;
    private static readonly TimeSpan PopupIdleReleaseDelay = TimeSpan.FromSeconds(30);

    private readonly SettingsBridge _bridge;
    private WinForms.NotifyIcon? _notifyIcon;
    private Icon? _trayIcon;
    private TrayMenuWindow? _popup;
    private System.Windows.Threading.DispatcherTimer? _popupReleaseTimer;
    private bool _releasingStalePopup;

    private IntPtr _iconHandle;
    private int _iconSizePx;
    private long _lastDeactivatedCloseTick;
    private bool _disposed;

    public TrayIconHost(SettingsBridge bridge)
    {
        _bridge = bridge;

        try
        {
            _iconSizePx = GetTraySmallIconSize();
            _trayIcon = CreateIcon(_iconSizePx, out _iconHandle);
            _notifyIcon = new WinForms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = Loc.Tray.NotifyIconText,
                Visible = true,
            };

            Loc.Changed += OnLanguageChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            // 左键单击直接切换展开态
            _notifyIcon.MouseClick += (_, e) =>
            {
                if (_disposed || e.Button != WinForms.MouseButtons.Left) return;
                InvokeOnUiThread(() => _bridge.ToggleExpanded());
            };

            // 右键抬起弹出/收起自定义 WPF 弹层菜单（不挂 ContextMenuStrip）
            _notifyIcon.MouseUp += (_, e) =>
            {
                if (_disposed || e.Button != WinForms.MouseButtons.Right) return;
                var cursor = WinForms.Cursor.Position;
                InvokeOnUiThread(() => ToggleMenuAt(cursor));
            };
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void RefreshMenuState()
    {
        if (_disposed) return;
        InvokeOnUiThread(() =>
        {
            if (_disposed) return;
            if (_notifyIcon is not null)
                _notifyIcon.Text = Loc.Tray.NotifyIconText;
            _popup?.RefreshState();
        });
    }

    private void OnLanguageChanged(UiLanguage _) => RefreshMenuState();

    private void ToggleMenuAt(Point cursorScreenPx)
    {
        if (_disposed) return;

        // 菜单当前正开着：本次右键视为收起（仅隐藏，保留 HWND 复用）
        if (_popup is { IsVisible: true })
        {
            HidePopup();
            return;
        }

        // 刚在极短时间内因失焦（右键按下落在托盘图标上）收起过：吞掉本次抬起，避免瞬间重弹
        if (ShouldSuppressReopen(_lastDeactivatedCloseTick, Environment.TickCount64, ReopenBounceGuardMs))
        {
            _lastDeactivatedCloseTick = 0;
            return;
        }

        _popupReleaseTimer?.Stop();
        var popup = _popup ??= CreatePopup();
        popup.ShowAtCursor(cursorScreenPx);
    }

    private TrayMenuWindow CreatePopup()
    {
        var popup = new TrayMenuWindow(_bridge);

        popup.MenuHidden += (_, _) =>
        {
            if (popup.ClosedByDeactivate)
                _lastDeactivatedCloseTick = Environment.TickCount64;
            SchedulePopupIdleRelease();
        };

        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_popup, popup))
                _popup = null;

            if (!_releasingStalePopup && popup.ClosedByDeactivate)
                _lastDeactivatedCloseTick = Environment.TickCount64;
        };

        return popup;
    }

    private void SchedulePopupIdleRelease()
    {
        if (_disposed) return;
        _popupReleaseTimer ??= CreatePopupReleaseTimer();
        _popupReleaseTimer.Stop();
        _popupReleaseTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreatePopupReleaseTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = PopupIdleReleaseDelay,
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_disposed) return;
            if (_popup is { IsVisible: false } stale)
            {
                _popup = null;
                _releasingStalePopup = true;
                try { stale.ForceDisposeClose(); }
                catch { }
                finally { _releasingStalePopup = false; }
            }
        };
        return timer;
    }

    internal static bool ShouldSuppressReopen(long lastDeactivatedTick, long nowTick, long guardMs = ReopenBounceGuardMs)
    {
        if (lastDeactivatedTick <= 0) return false;
        var elapsed = nowTick - lastDeactivatedTick;
        return elapsed >= 0 && elapsed <= guardMs;
    }

    private void HidePopup()
    {
        _popup?.HideMenu(fromDeactivate: false);
    }

    private static void InvokeOnUiThread(Action action)
    {
        var dispatcher = WpfApplication.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;

        if (dispatcher.CheckAccess())
            action();
        else
            _ = dispatcher.BeginInvoke(action);
    }

    // ===== 图标 =====

    private const int SM_CXSMICON = 49;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const int MDT_EFFECTIVE_DPI = 0;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>
    /// 托盘所在（主）显示器当前 DPI 下的系统小图标尺寸（100% 为 16px，150% 为 24px …），
    /// 按实际像素绘制，避免 32px 位图被系统缩放后发糊。
    /// </summary>
    private static int GetTraySmallIconSize()
    {
        uint dpi = 0;
        try
        {
            // 主显示器有效 DPI 会随缩放设置实时变化；GetDpiForSystem 在进程生命周期内固定，仅作兜底
            var monitor = MonitorFromPoint(new System.Drawing.Point(0, 0), MONITOR_DEFAULTTOPRIMARY);
            if (monitor == IntPtr.Zero || GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out dpi, out _) != 0)
                dpi = 0;
        }
        catch
        {
            dpi = 0;
        }

        try
        {
            if (dpi == 0) dpi = GetDpiForSystem();
            if (dpi == 0) dpi = 96;
            var size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
            if (size > 0) return Math.Clamp(size, 16, 256);
            return Math.Clamp((int)Math.Round(16.0 * dpi / 96.0), 16, 256);
        }
        catch
        {
            return 16;
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // SystemEvents 可能在其专用线程上回调，统一回到 UI 线程重建图标
        InvokeOnUiThread(RegenerateIconIfNeeded);
    }

    private void RegenerateIconIfNeeded()
    {
        if (_disposed || _notifyIcon is null) return;

        var size = GetTraySmallIconSize();
        if (size == _iconSizePx) return;

        var oldIcon = _trayIcon;
        var oldHandle = _iconHandle;

        _trayIcon = CreateIcon(size, out _iconHandle);
        _iconSizePx = size;
        _notifyIcon.Icon = _trayIcon;

        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero)
            NativeMethods.DestroyIcon(oldHandle);
    }

    /// <summary>
    /// 画一个和岛体同形的托盘图标：深色胶囊 + 一点高光。
    /// 不用外部 .ico 资源，省掉一个构建产物，也保证与岛体外观一致。
    /// 几何按 32 单位设计，再按实际像素尺寸等比缩放绘制。
    /// </summary>
    private static Icon CreateIcon(int sizePx, out IntPtr handle)
    {
        using var bitmap = new Bitmap(sizePx, sizePx);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(sizePx / 32f, sizePx / 32f);

            using var path = new GraphicsPath();
            var rect = new Rectangle(3, 10, 26, 12);
            path.AddArc(rect.X, rect.Y, rect.Height, rect.Height, 90, 180);
            path.AddArc(rect.Right - rect.Height, rect.Y, rect.Height, rect.Height, 270, 180);
            path.CloseFigure();

            using var body = new SolidBrush(Color.FromArgb(235, 12, 12, 14));
            g.FillPath(body, path);

            using var dot = new SolidBrush(Color.FromArgb(220, 235, 240, 255));
            g.FillEllipse(dot, 8, 14, 4, 4);
        }

        handle = bitmap.GetHicon();
        return Icon.FromHandle(handle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.Changed -= OnLanguageChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        var releaseTimer = _popupReleaseTimer;
        _popupReleaseTimer = null;
        if (releaseTimer is not null)
        {
            InvokeOnUiThread(() => releaseTimer.Stop());
        }

        var popup = _popup;
        _popup = null;
        if (popup is not null)
        {
            InvokeOnUiThread(() => popup.ForceDisposeClose());
        }

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;

        // GetHicon 拿到的句柄要显式销毁，Icon.Dispose 不管它
        if (_iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }
}
