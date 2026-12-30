using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core;
using Shima.Interop;

namespace Shima.Rendering;

/// <summary>
/// Single-instance reusable transparent overlay window hosting <see cref="AgyContextPreviewCard"/>
/// alongside <c>AgyTasksPopover</c>. Keeps <c>IslandWindow</c> at its fixed 880 DIP DWM surface width,
/// steals zero keyboard focus (<c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c>), opens to the right of the
/// tasks popover with a matching diamond caret, and flips left automatically near screen right edge.
/// </summary>
internal sealed class AgyContextPreviewWindow : Window
{
    internal const double HorizontalGapDip = 9.0;
    internal const double EdgeMarginDip = 8.0;
    internal const double CaretSizeDip = 9.0;
    internal const double PadLeftRightDip = 10.0;
    internal const double PadTopDip = 8.0;
    internal const double PadBottomDip = 12.0;

    internal readonly record struct PreviewPlacement(
        double WindowLeftDip,
        double WindowTopDip,
        double CaretTopDip,
        bool CaretOnRightEdge);

    internal readonly record struct PhysicalPreviewPlacement(
        int PhysicalLeft,
        int PhysicalTop,
        int PhysicalWidth,
        int PhysicalHeight,
        double CaretTopDip,
        bool CaretOnRightEdge);

    private readonly record struct ActivePhysicalAnchor(
        Rect PopoverScreenPx,
        Rect RowScreenPx,
        Rect WorkAreaPx,
        double TargetDpiScaleX,
        double TargetDpiScaleY,
        IntPtr TargetMonitor);

    private readonly Grid _hostGrid;
    private readonly AgyContextPreviewCard _card;
    private readonly Border _caret;
    private readonly TranslateTransform _caretShift = new();
    private readonly TranslateTransform _popShift = new();
    private readonly ScaleTransform _popScale = new(1, 1);

    private bool _lightSurface;
    private bool _isDisposing;
    private bool _isHidingAnimation;
    private bool _caretOnRightEdge;
    private bool _suppressDpiReposition;
    private int _animationGeneration;
    private ActivePhysicalAnchor? _activePhysicalAnchor;
    private PhysicalPreviewPlacement? _lastPhysicalPlacement;

    internal AgyContextPreviewCard Card => _card;
    internal event Action? HiddenCompleted;

    public AgyContextPreviewWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        _card = new AgyContextPreviewCard
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(PadLeftRightDip, PadTopDip, PadLeftRightDip, PadBottomDip),
        };

        _caret = new Border
        {
            Width = CaretSizeDip,
            Height = CaretSizeDip,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup
            {
                Children =
                {
                    new RotateTransform(45.0),
                    _caretShift,
                },
            },
        };

        _hostGrid = new Grid
        {
            RenderTransformOrigin = new Point(0.0, 0.5),
            RenderTransform = new TransformGroup
            {
                Children =
                {
                    _popScale,
                    _popShift,
                },
            },
        };
        _hostGrid.Children.Add(_card);
        _hostGrid.Children.Add(_caret);

        Content = _hostGrid;

        SourceInitialized += (_, _) => WindowInterop.MakeOverlay(this);
        Closing += (_, e) =>
        {
            if (!_isDisposing)
            {
                e.Cancel = true;
                HidePreview();
            }
        };
    }

    /// <summary>
    /// Pure deterministic placement calculator: prefers opening to the right of <paramref name="popoverScreenDip"/>
    /// with a 9 DIP gap, auto-flips to the left when right work-area lacks room, and clamps Y + caret cleanly.
    /// </summary>
    internal static PreviewPlacement ComputePreviewPlacement(
        Rect popoverScreenDip,
        Rect rowScreenDip,
        Size cardSizeDip,
        Rect workAreaDip)
    {
        var cardW = Math.Max(AgyContextPreviewCard.CardWidthDip, cardSizeDip.Width);
        var cardH = Math.Max(64.0, cardSizeDip.Height);

        var rightCardLeft = popoverScreenDip.Right + HorizontalGapDip;
        var leftCardLeft = popoverScreenDip.Left - HorizontalGapDip - cardW;

        var rightFits = rightCardLeft + cardW <= workAreaDip.Right - EdgeMarginDip;
        var leftHasMoreRoom = leftCardLeft >= workAreaDip.Left + EdgeMarginDip
            || (popoverScreenDip.Left - workAreaDip.Left) > (workAreaDip.Right - popoverScreenDip.Right);

        bool flipLeft = !rightFits && leftHasMoreRoom;
        double cardLeft = flipLeft
            ? Math.Clamp(leftCardLeft, workAreaDip.Left + EdgeMarginDip, Math.Max(workAreaDip.Left + EdgeMarginDip, workAreaDip.Right - cardW - EdgeMarginDip))
            : Math.Clamp(rightCardLeft, workAreaDip.Left + EdgeMarginDip, Math.Max(workAreaDip.Left + EdgeMarginDip, workAreaDip.Right - cardW - EdgeMarginDip));

        var desiredCardTop = rowScreenDip.Top - 12.0;
        var minCardTop = workAreaDip.Top + 6.0;
        var maxCardTop = Math.Max(minCardTop, workAreaDip.Bottom - cardH - 6.0);
        var cardTop = Math.Clamp(desiredCardTop, minCardTop, maxCardTop);

        var rowCenterY = rowScreenDip.Top + (rowScreenDip.Height * 0.5);
        var caretTop = Math.Clamp(rowCenterY - cardTop - (CaretSizeDip * 0.5), 14.0, Math.Max(14.0, cardH - 22.0));

        return new PreviewPlacement(
            WindowLeftDip: cardLeft - PadLeftRightDip,
            WindowTopDip: cardTop - PadTopDip,
            CaretTopDip: caretTop,
            CaretOnRightEdge: flipLeft);
    }

    /// <summary>
    /// Pure deterministic placement calculator in virtual-screen physical pixels.
    /// Converts anchor/work-area bounds using the target monitor's effective DPI scale so mixed-DPI
    /// multi-monitor positioning never borrows an unowned WPF Window's stale DPI.
    /// </summary>
    internal static PhysicalPreviewPlacement ComputePhysicalPreviewPlacement(
        Rect popoverScreenPx,
        Rect rowScreenPx,
        Size cardSizeDip,
        Rect workAreaPx,
        double targetDpiScaleX,
        double targetDpiScaleY)
    {
        var scaleX = double.IsFinite(targetDpiScaleX) && targetDpiScaleX > 0 ? targetDpiScaleX : 1.0;
        var scaleY = double.IsFinite(targetDpiScaleY) && targetDpiScaleY > 0 ? targetDpiScaleY : scaleX;

        var cardWDip = Math.Max(AgyContextPreviewCard.CardWidthDip, cardSizeDip.Width);
        var cardHDip = Math.Max(64.0, cardSizeDip.Height);

        var popoverTargetDip = new Rect(
            popoverScreenPx.Left / scaleX,
            popoverScreenPx.Top / scaleY,
            popoverScreenPx.Width / scaleX,
            popoverScreenPx.Height / scaleY);
        var rowTargetDip = new Rect(
            rowScreenPx.Left / scaleX,
            rowScreenPx.Top / scaleY,
            rowScreenPx.Width / scaleX,
            rowScreenPx.Height / scaleY);
        var workAreaTargetDip = new Rect(
            workAreaPx.Left / scaleX,
            workAreaPx.Top / scaleY,
            workAreaPx.Width / scaleX,
            workAreaPx.Height / scaleY);

        var dipPlacement = ComputePreviewPlacement(
            popoverTargetDip,
            rowTargetDip,
            new Size(cardWDip, cardHDip),
            workAreaTargetDip);

        var winWDip = cardWDip + (2.0 * PadLeftRightDip);
        var winHDip = cardHDip + PadTopDip + PadBottomDip;

        return new PhysicalPreviewPlacement(
            PhysicalLeft: (int)Math.Round(dipPlacement.WindowLeftDip * scaleX),
            PhysicalTop: (int)Math.Round(dipPlacement.WindowTopDip * scaleY),
            PhysicalWidth: Math.Max(1, (int)Math.Round(winWDip * scaleX)),
            PhysicalHeight: Math.Max(1, (int)Math.Round(winHDip * scaleY)),
            CaretTopDip: dipPlacement.CaretTopDip,
            CaretOnRightEdge: dipPlacement.CaretOnRightEdge);
    }

    internal void ApplyTheme(bool lightSurface)
    {
        _lightSurface = lightSurface;
        _card.ApplyShellTheme(lightSurface);
        UpdateCaretTheme(caretOnRightEdge: _caret.BorderThickness.Right > 0);
    }

    internal void ShowForRow(
        AgyRunningTaskInfo task,
        Rect popoverScreenDip,
        Rect rowScreenDip,
        Rect workAreaDip,
        bool lightSurface,
        FontFamily? uiFont,
        bool animate = true)
    {
        if (_isDisposing) return;

        var wasVisible = IsVisible;
        var wasHiding = _isHidingAnimation;
        _isHidingAnimation = false;
        _animationGeneration++;
        _activePhysicalAnchor = null;
        _lastPhysicalPlacement = null;
        IsHitTestVisible = true;
        _lightSurface = lightSurface;
        _card.Update(task, lightSurface, uiFont);

        var cardSize = MeasureCardSize();
        var placement = ComputePreviewPlacement(popoverScreenDip, rowScreenDip, cardSize, workAreaDip);
        _caretOnRightEdge = placement.CaretOnRightEdge;

        UpdateCaretGeometry(placement.CaretTopDip, placement.CaretOnRightEdge, cardSize.Width);
        Left = placement.WindowLeftDip;
        Top = placement.WindowTopDip;

        PresentAndAnimate(
            wasVisible,
            wasHiding,
            placement.CaretOnRightEdge,
            animate,
            postShowPositionAction: () => WindowInterop.ReassertTopmost(this));
    }

    internal void ShowForRowPhysical(
        AgyRunningTaskInfo task,
        Rect popoverScreenPx,
        Rect rowScreenPx,
        Rect workAreaPx,
        double targetDpiScaleX,
        double targetDpiScaleY,
        IntPtr targetMonitor,
        bool lightSurface,
        FontFamily? uiFont,
        bool animate = true)
    {
        if (_isDisposing) return;

        var wasVisible = IsVisible;
        var wasHiding = _isHidingAnimation;
        _isHidingAnimation = false;
        _animationGeneration++;
        IsHitTestVisible = true;
        _lightSurface = lightSurface;
        _card.Update(task, lightSurface, uiFont);

        var cardSize = MeasureCardSize();
        var placement = ComputePhysicalPreviewPlacement(
            popoverScreenPx,
            rowScreenPx,
            cardSize,
            workAreaPx,
            targetDpiScaleX,
            targetDpiScaleY);
        _caretOnRightEdge = placement.CaretOnRightEdge;
        UpdateCaretGeometry(placement.CaretTopDip, placement.CaretOnRightEdge, cardSize.Width);

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var dpiBefore = VisualTreeHelper.GetDpi(this);
        var currentMonitor = WindowCentering.GetWindowMonitorHandle(hwnd);
        var crossingMonitor = targetMonitor != IntPtr.Zero
            && currentMonitor != IntPtr.Zero
            && currentMonitor != targetMonitor;
        var dpiDiffers = Math.Abs(dpiBefore.DpiScaleX - targetDpiScaleX) > 0.01
            || Math.Abs(dpiBefore.DpiScaleY - targetDpiScaleY) > 0.01;

        _activePhysicalAnchor = new ActivePhysicalAnchor(
            popoverScreenPx,
            rowScreenPx,
            workAreaPx,
            targetDpiScaleX,
            targetDpiScaleY,
            targetMonitor);
        _lastPhysicalPlacement = placement;

        if (!wasVisible || crossingMonitor || dpiDiffers)
        {
            var includeSize = crossingMonitor || dpiDiffers || !wasVisible;
            ApplyPhysicalWindowPos(hwnd, placement, includeSize);

            var dpiAfter = VisualTreeHelper.GetDpi(this);
            if (Math.Abs(dpiAfter.DpiScaleX - dpiBefore.DpiScaleX) > 0.01
                || Math.Abs(dpiAfter.DpiScaleY - dpiBefore.DpiScaleY) > 0.01)
            {
                var effScaleX = dpiAfter.DpiScaleX > 0 ? dpiAfter.DpiScaleX : targetDpiScaleX;
                var effScaleY = dpiAfter.DpiScaleY > 0 ? dpiAfter.DpiScaleY : targetDpiScaleY;
                cardSize = MeasureCardSize();
                placement = ComputePhysicalPreviewPlacement(
                    popoverScreenPx,
                    rowScreenPx,
                    cardSize,
                    workAreaPx,
                    effScaleX,
                    effScaleY);
                _caretOnRightEdge = placement.CaretOnRightEdge;
                _lastPhysicalPlacement = placement;
                UpdateCaretGeometry(placement.CaretTopDip, placement.CaretOnRightEdge, cardSize.Width);
                ApplyPhysicalWindowPos(hwnd, placement, includeSize: true);
            }
            else if (crossingMonitor || dpiDiffers)
            {
                ApplyPhysicalWindowPos(hwnd, placement, includeSize: false);
            }
        }

        PresentAndAnimate(
            wasVisible,
            wasHiding,
            placement.CaretOnRightEdge,
            animate,
            postShowPositionAction: () => ApplyPhysicalWindowPos(hwnd, _lastPhysicalPlacement ?? placement, includeSize: false));
    }

    private Size MeasureCardSize()
    {
        _card.Measure(new Size(AgyContextPreviewCard.CardWidthDip, 520.0));
        return new Size(AgyContextPreviewCard.CardWidthDip, Math.Max(64.0, _card.DesiredSize.Height));
    }

    private void PresentAndAnimate(
        bool wasVisible,
        bool wasHiding,
        bool caretOnRightEdge,
        bool animate,
        Action postShowPositionAction)
    {
        var canAnimate = animate && !MotionPreferences.IsReducedMotion;
        if (!wasVisible || wasHiding)
        {
            _hostGrid.BeginAnimation(OpacityProperty, null);
            _popShift.BeginAnimation(TranslateTransform.XProperty, null);
            _popScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _popScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            _hostGrid.RenderTransformOrigin = caretOnRightEdge ? new Point(1.0, 0.5) : new Point(0.0, 0.5);
            if (canAnimate)
            {
                if (!wasVisible)
                {
                    _hostGrid.Opacity = 0.0;
                    _popShift.X = caretOnRightEdge ? 6.0 : -6.0;
                    _popScale.ScaleX = 0.96;
                    _popScale.ScaleY = 0.96;
                }
            }
            else
            {
                _hostGrid.Opacity = 1.0;
                _popShift.X = 0.0;
                _popScale.ScaleX = 1.0;
                _popScale.ScaleY = 1.0;
            }

            if (!wasVisible) Show();
            postShowPositionAction();

            if (canAnimate)
            {
                var scaleEase = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
                var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
                _hostGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(_hostGrid.Opacity, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = fadeEase });
                _popShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(_popShift.X, 0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = scaleEase });
                _popScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(_popScale.ScaleX, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = scaleEase });
                _popScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(_popScale.ScaleY, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = scaleEase });
            }
        }
        else
        {
            postShowPositionAction();
        }
    }

    private void ApplyPhysicalWindowPos(IntPtr hwnd, PhysicalPreviewPlacement placement, bool includeSize)
    {
        if (hwnd == IntPtr.Zero) return;

        var prevSuppress = _suppressDpiReposition;
        _suppressDpiReposition = true;
        try
        {
            uint flags = NativeMethods.SWP_NOACTIVATE;
            int cx = placement.PhysicalWidth;
            int cy = placement.PhysicalHeight;
            if (!includeSize)
            {
                flags |= NativeMethods.SWP_NOSIZE;
                cx = 0;
                cy = 0;
            }

            _ = NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                placement.PhysicalLeft,
                placement.PhysicalTop,
                cx,
                cy,
                flags);

            if (includeSize && SizeToContent != SizeToContent.WidthAndHeight)
            {
                ClearValue(WidthProperty);
                ClearValue(HeightProperty);
                SizeToContent = SizeToContent.WidthAndHeight;
            }
        }
        finally
        {
            _suppressDpiReposition = prevSuppress;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        if (_isDisposing || _suppressDpiReposition || !IsVisible)
            return;

        if (_activePhysicalAnchor is not { } anchor)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var cardSize = MeasureCardSize();
        var scaleX = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : anchor.TargetDpiScaleX;
        var scaleY = newDpi.DpiScaleY > 0 ? newDpi.DpiScaleY : anchor.TargetDpiScaleY;
        var placement = ComputePhysicalPreviewPlacement(
            anchor.PopoverScreenPx,
            anchor.RowScreenPx,
            cardSize,
            anchor.WorkAreaPx,
            scaleX,
            scaleY);
        _caretOnRightEdge = placement.CaretOnRightEdge;
        _lastPhysicalPlacement = placement;
        UpdateCaretGeometry(placement.CaretTopDip, placement.CaretOnRightEdge, cardSize.Width);
        ApplyPhysicalWindowPos(hwnd, placement, includeSize: false);
    }

    internal void HidePreview(bool animate = false)
    {
        if (!IsVisible)
        {
            if (!_isDisposing)
                HiddenCompleted?.Invoke();
            return;
        }

        var gen = ++_animationGeneration;
        _hostGrid.BeginAnimation(OpacityProperty, null);
        _popShift.BeginAnimation(TranslateTransform.XProperty, null);
        _popScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _popScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        if (animate && !MotionPreferences.IsReducedMotion)
        {
            _isHidingAnimation = true;
            IsHitTestVisible = false;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var targetShiftX = _caretOnRightEdge ? 5.0 : -5.0;
            var fade = new DoubleAnimation(_hostGrid.Opacity, 0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (_isDisposing || gen != _animationGeneration || !_isHidingAnimation) return;
                _isHidingAnimation = false;
                _activePhysicalAnchor = null;
                _lastPhysicalPlacement = null;
                _hostGrid.Opacity = 0.0;
                Hide();
                if (!_isDisposing)
                    HiddenCompleted?.Invoke();
            };
            _hostGrid.BeginAnimation(OpacityProperty, fade);
            _popShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(_popShift.X, targetShiftX, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            _popScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(_popScale.ScaleX, 0.96, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            _popScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(_popScale.ScaleY, 0.96, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            return;
        }

        _isHidingAnimation = false;
        _activePhysicalAnchor = null;
        _lastPhysicalPlacement = null;
        IsHitTestVisible = true;
        _hostGrid.Opacity = 0.0;
        Hide();
        if (!_isDisposing)
            HiddenCompleted?.Invoke();
    }

    internal void ForceDisposeClose()
    {
        if (_isDisposing) return;
        _isDisposing = true;
        HidePreview(animate: false);
        try { Close(); }
        catch (Exception ex) { Diag.RecordSwallowed("AgyContextPreviewWindow", ex); }
    }

    private void UpdateCaretGeometry(double caretTopDip, bool caretOnRightEdge, double cardWidth)
    {
        UpdateCaretTheme(caretOnRightEdge);
        _caretShift.X = caretOnRightEdge
            ? PadLeftRightDip + cardWidth - (CaretSizeDip * 0.5)
            : PadLeftRightDip - (CaretSizeDip * 0.5);
        _caretShift.Y = PadTopDip + caretTopDip;
    }

    private void UpdateCaretTheme(bool caretOnRightEdge)
    {
        _caret.Background = AgyContextPreviewCard.ShellBackground(_lightSurface);
        _caret.BorderBrush = AgyContextPreviewCard.ShellBorder(_lightSurface);
        // Rotated 45° clockwise: Left+Bottom edges point Left; Top+Right edges point Right.
        _caret.BorderThickness = caretOnRightEdge
            ? new Thickness(0, 1, 1, 0)
            : new Thickness(1, 0, 0, 1);
    }
}
