using System.Drawing;
using System.Drawing.Drawing2D;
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

    private readonly SettingsBridge _bridge;
    private WinForms.NotifyIcon? _notifyIcon;
    private Icon? _trayIcon;
    private TrayMenuWindow? _popup;

    private IntPtr _iconHandle;
    private long _lastDeactivatedCloseTick;
    private bool _disposed;

    public TrayIconHost(SettingsBridge bridge)
    {
        _bridge = bridge;

        try
        {
            _trayIcon = CreateIcon(out _iconHandle);
            _notifyIcon = new WinForms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = Loc.Tray.NotifyIconText,
                Visible = true,
            };

            Loc.Changed += OnLanguageChanged;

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
        };

        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_popup, popup))
                _popup = null;

            if (popup.ClosedByDeactivate)
                _lastDeactivatedCloseTick = Environment.TickCount64;
        };

        return popup;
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

    /// <summary>
    /// 画一个和岛体同形的托盘图标：深色胶囊 + 一点高光。
    /// 不用外部 .ico 资源，省掉一个构建产物，也保证与岛体外观一致。
    /// </summary>
    private static Icon CreateIcon(out IntPtr handle)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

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
