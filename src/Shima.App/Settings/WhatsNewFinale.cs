using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Settings;

/// <summary>
/// Short-lived transparent stage. The comparison window keeps its opaque Chrome and ClearType.
/// Position the captured page and the inscription in one physical coordinate space, including
/// when the dialog was dragged across the boundary between two different DPI settings.
/// </summary>
internal sealed class WhatsNewFinale : Window
{
    private readonly DispatcherTimer _timeout;
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastFrame = TimeSpan.MinValue;
    private bool _hooked;

    internal WhatsNewFinaleScene Scene { get; }
    internal bool IsRenderingHookedForTest => _hooked;

    internal WhatsNewFinale(FrameworkElement page, string version, bool light)
    {
        var source = new Rect(page.PointToScreen(default), page.PointToScreen(new Point(page.ActualWidth, page.ActualHeight)));
        var hwnd = new WindowInteropHelper(GetWindow(page)).Handle;
        var screen = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
        var center = new Point(screen.Left + screen.Width * 0.5, screen.Top + screen.Height * 0.5);
        var size = Math.Min(source.Width, Math.Min(screen.Width * 0.98, screen.Height * 1.5));
        var stage = new Rect(center.X - size / 2, center.Y - size * 0.32, size, size * 0.64);
        stage.Union(source);
        stage.Inflate(8, 8);

        // Render only our own WPF root. No desktop capture, disk cache or per-frame readback.
        var dpi = VisualTreeHelper.GetDpi(page);
        var scale = Math.Min(2, dpi.DpiScaleX);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.ActualWidth * scale),
            (int)Math.Ceiling(page.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(page);
        bitmap.Freeze();

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = stage.Left / dpi.DpiScaleX;
        Top = stage.Top / dpi.DpiScaleY;
        Width = stage.Width / dpi.DpiScaleX;
        Height = stage.Height / dpi.DpiScaleY;

        var leftPx = (int)Math.Floor(stage.Left);
        var topPx = (int)Math.Floor(stage.Top);
        Point Local(Point p) => new((p.X - leftPx) / dpi.DpiScaleX, (p.Y - topPx) / dpi.DpiScaleY);
        var pageRect = new Rect(Local(source.TopLeft), Local(source.BottomRight));
        Scene = new WhatsNewFinaleScene(bitmap, pageRect, Local(center), size / dpi.DpiScaleX, version, light);
        Title = Scene.Caption;
        Content = Scene;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            WindowCentering.MoveWindowPhysicalTopLeft(handle, leftPx, topPx,
                (int)Math.Ceiling(stage.Width) + 1, (int)Math.Ceiling(stage.Height) + 1);
            var actual = VisualTreeHelper.GetDpi(this);
            Scene.RenderTransform = new ScaleTransform(dpi.DpiScaleX / actual.DpiScaleX, dpi.DpiScaleY / actual.DpiScaleY);
        };

        // A lost rendering device must not leave a hidden tour or an unresponsive overlay.
        _timeout = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(WhatsNewFinaleScene.DurationMs + 1200)
        };
        _timeout.Tick += OnTimeout;
        Loaded += (_, _) => _timeout.Start();
        ContentRendered += OnFirstFrame;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        PreviewMouseDown += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
    }

    private void OnFirstFrame(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstFrame;
        if (!IsVisible) return;
        _clock.Start();
        CompositionTarget.Rendering += OnFrame;
        _hooked = true;
    }

    private void OnTimeout(object? sender, EventArgs e) => Close();

    private void OnFrame(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs frame)
        {
            if (frame.RenderingTime == _lastFrame) return;
            _lastFrame = frame.RenderingTime;
        }

        var ms = _clock.Elapsed.TotalMilliseconds;
        if (ms >= WhatsNewFinaleScene.DurationMs || MotionPreferences.IsReducedMotion
            || !IsVisible || WindowState == WindowState.Minimized || SystemParameters.HighContrast)
        {
            Close();
            return;
        }
        Scene.Seek(ms);
    }

    protected override void OnClosed(EventArgs e)
    {
        ContentRendered -= OnFirstFrame;
        _timeout.Stop();
        _timeout.Tick -= OnTimeout;
        if (_hooked)
        {
            CompositionTarget.Rendering -= OnFrame;
            _hooked = false;
        }
        base.OnClosed(e);
    }
}
