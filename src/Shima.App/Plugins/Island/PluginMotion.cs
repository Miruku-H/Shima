using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Plugins;

internal enum PluginTransitionMode
{
    HorizontalSlide,
    VerticalSwap,
    SubtleFade,
}

/// <summary>
/// 插件视图层统一的自适配动效基础设施（零第三方 NuGet、静止 0% CPU）：
/// - 与主岛 <c>ShelfContent</c> / <c>AgyQuotaContent</c> 保持同源弹簧与缓动语言；
/// - 自动适配 <see cref="MotionPreferences.IsReducedMotion"/>（减弱动态时零帧瞬切，不挂动画时钟）；
/// - 统一提供滑动分段胶囊（<see cref="PluginSegmentedControl"/>）与快照交叉淡入滑移容器（<see cref="PluginTransitionContainer"/>），
///   让所有内置及后续插件卡片天然共享一致的灵动岛流体交互，而无需各插件重复手写动画。
/// </summary>
internal static class PluginMotion
{
    internal const double CardSwitchStiffness = 280.0;
    internal const double CardSwitchDamping = 33.5;
    internal const double CardSwitchOutShiftPx = 3.0;
    internal const double CardSwitchInShiftPx = 4.0;

    internal const double CardRefreshStiffness = 230.0;
    internal const double CardRefreshDamping = 30.3;
    internal const double CardRefreshOutShiftPx = 2.0;
    internal const double CardRefreshInShiftPx = 2.5;

    internal static readonly TimeSpan SegmentSlideDuration = TimeSpan.FromMilliseconds(220);
    internal static readonly TimeSpan HorizontalSwapDuration = TimeSpan.FromMilliseconds(230);
    internal static readonly TimeSpan VerticalSwapDuration = TimeSpan.FromMilliseconds(210);
    internal static readonly TimeSpan SubtleFadeDuration = TimeSpan.FromMilliseconds(160);

    internal static bool ShouldAnimate => !MotionPreferences.IsReducedMotion;

    internal static IEasingFunction EaseOut => CachedEaseOut;
    private static readonly CubicEase CachedEaseOut = CreateFrozenEase();

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    internal static void FadeElement(UIElement element, bool visible)
    {
        if (!ShouldAnimate)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = visible ? 1.0 : 0.0;
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (visible)
        {
            var wasCollapsed = element.Visibility != Visibility.Visible;
            element.Visibility = Visibility.Visible;
            var from = wasCollapsed ? 0.0 : element.Opacity;
            var anim = new DoubleAnimation(from, 1.0, SubtleFadeDuration)
            {
                EasingFunction = EaseOut,
                FillBehavior = FillBehavior.Stop,
            };
            element.Opacity = 1.0;
            element.BeginAnimation(UIElement.OpacityProperty, anim);
        }
        else
        {
            if (element.Visibility != Visibility.Visible) return;
            var anim = new DoubleAnimation(element.Opacity, 0.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = EaseOut,
                FillBehavior = FillBehavior.Stop,
            };
            anim.Completed += (_, _) =>
            {
                if (element.Opacity <= 0.01)
                    element.Visibility = Visibility.Collapsed;
            };
            element.Opacity = 0.0;
            element.BeginAnimation(UIElement.OpacityProperty, anim);
        }
    }

    internal static void CrossfadeText(TextBlock textBlock, string nextText)
    {
        if (string.Equals(textBlock.Text, nextText, StringComparison.Ordinal))
            return;

        textBlock.Text = nextText;
        if (!ShouldAnimate || !textBlock.IsLoaded || textBlock.Visibility != Visibility.Visible)
        {
            textBlock.BeginAnimation(UIElement.OpacityProperty, null);
            textBlock.Opacity = 1.0;
            return;
        }

        var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        textBlock.Opacity = 1.0;
        textBlock.BeginAnimation(UIElement.OpacityProperty, anim);
    }
}

/// <summary>
/// 灵动岛插件通用滑动胶囊分段条（深/浅自适应、120/240fps 平滑滑块、静止 0% CPU）：
/// 用于顶部插件切换栏、待办筛选栏（全部 / 待办 / 便签）与输入模式切换（待办 / 便签）。
/// 点击轨道或标签均吞掉鼠标事件，不会误触发外层岛体点击收回。
/// </summary>
internal sealed class PluginSegmentedControl : Border
{
    private static readonly Brush DarkTrackBg = Frozen(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkTrackBorder = Frozen(0x1C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSelectedBg = Frozen(0x2B, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSelectedBorder = Frozen(0x28, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSelectedFg = Frozen(0xFA, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkUnselectedFg = Frozen(0x8C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkHoverBg = Frozen(0x14, 0xFF, 0xFF, 0xFF);

    private static readonly Brush LightTrackBg = Frozen(0x0B, 0x00, 0x00, 0x00);
    private static readonly Brush LightTrackBorder = Frozen(0x18, 0x00, 0x00, 0x00);
    private static readonly Brush LightSelectedBg = Frozen(0x1E, 0x00, 0x00, 0x00);
    private static readonly Brush LightSelectedBorder = Frozen(0x24, 0x00, 0x00, 0x00);
    private static readonly Brush LightSelectedFg = Frozen(0xF5, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightUnselectedFg = Frozen(0x94, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightHoverBg = Frozen(0x0E, 0x00, 0x00, 0x00);

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private sealed class SegmentSlot
    {
        public required string Id { get; init; }
        public required Border Cell { get; init; }
        public required TextBlock Label { get; init; }
        public bool Hovering { get; set; }
    }

    private static readonly DependencyProperty HorizontalScrollOffsetProperty = DependencyProperty.Register(
        nameof(HorizontalScrollOffset), typeof(double), typeof(PluginSegmentedControl),
        new PropertyMetadata(0d, (o, e) => ((PluginSegmentedControl)o)._scroll.ScrollToHorizontalOffset((double)e.NewValue!)));

    private double HorizontalScrollOffset
    {
        get => (double)GetValue(HorizontalScrollOffsetProperty);
        set => SetValue(HorizontalScrollOffsetProperty, value);
    }

    private readonly Action<string> _onSelect;
    private readonly bool _compact;
    private readonly ScrollViewer _scroll;
    private readonly Grid _inner = new();
    private readonly Border _indicator;
    private readonly TranslateTransform _indicatorShift = new();
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly List<SegmentSlot> _slots = [];

    private string? _selectedId;
    private bool _light;
    private bool _hasPositionedOnce;
    private bool _pendingAnimate;
    private int _layoutSyncGen;
    private int _scrollAnimGen;
    private double _scrollGoal;
    private bool _scrollAnimating;

    internal string? SelectedId => _selectedId;
    internal int SegmentCount => _slots.Count;
    internal int SelectedIndex => _slots.FindIndex(s => string.Equals(s.Id, _selectedId, StringComparison.Ordinal));
    internal double IndicatorXForTest => _indicatorShift.X;
    internal double IndicatorWidthForTest => double.IsNaN(_indicator.Width) ? _indicator.ActualWidth : _indicator.Width;
    internal bool IsIndicatorPositionedForTest => _hasPositionedOnce;
    internal double ScrollableWidthForTest => _scroll.ScrollableWidth;
    internal double HorizontalOffsetForTest => _scroll.HorizontalOffset;
    internal double ViewportWidthForTest => _scroll.ViewportWidth;
    internal double ExtentWidthForTest => _scroll.ExtentWidth;
    internal bool IsScrollViewerFocusableForTest => _scroll.Focusable;

    public PluginSegmentedControl(Action<string> onSelect, bool compact = false)
    {
        _onSelect = onSelect;
        _compact = compact;

        CornerRadius = new CornerRadius(compact ? 7.5 : 9);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(2);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;

        _indicator = new Border
        {
            CornerRadius = new CornerRadius(compact ? 5.5 : 7),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Opacity = 0,
            RenderTransform = _indicatorShift,
        };

        _inner.Children.Add(_indicator);
        _inner.Children.Add(_row);

        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.HorizontalOnly,
            Focusable = false,
            CanContentScroll = false,
            Content = _inner,
        };
        Child = _scroll;

        // 吞掉轨道空白缝隙的点击，避免点偏 1px 时误收回卡片
        MouseLeftButtonDown += (_, e) => e.Handled = true;
        MouseLeftButtonUp += (_, e) => e.Handled = true;

        // 仅当横向确实溢出可滚时拦截滚轮做横向平滑滚动；未溢出时放行给外层卡片垂直滚动
        PreviewMouseWheel += OnHorizontalMouseWheel;
        MouseWheel += OnHorizontalMouseWheel;

        _row.SizeChanged += (_, _) => SyncIndicatorPosition(animate: _pendingAnimate);
        _scroll.SizeChanged += (_, _) => SyncIndicatorPosition(animate: false);
        Loaded += (_, _) => SyncIndicatorPosition(animate: false);
        Unloaded += (_, _) => StopIndicatorAnimations();
    }

    public void SetItems(IReadOnlyList<(string Id, string Label)> items, string selectedId, bool light, bool animate = true)
    {
        var prevSelected = _selectedId;
        var idsChanged = _slots.Count != items.Count;
        if (!idsChanged)
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (!string.Equals(_slots[i].Id, items[i].Id, StringComparison.Ordinal))
                {
                    idsChanged = true;
                    break;
                }
            }
        }

        _light = light;
        _selectedId = selectedId;

        if (idsChanged)
        {
            _hasPositionedOnce = false;
            StopIndicatorAnimations();
            _slots.Clear();
            _row.Children.Clear();

            var uiFont = IslandWindow.ResolveUiFont();
            var fontSize = _compact ? 11.0 : 10.5;
            var pad = _compact
                ? new Thickness(7.5, 2.5, 7.5, 2.5)
                : (items.Count >= 4 ? new Thickness(7, 2.5, 7, 2.5) : new Thickness(9, 3, 9, 3));
            var maxLabelW = items.Count >= 4 ? 86.0 : 132.0;

            foreach (var (id, label) in items)
            {
                var tb = new TextBlock
                {
                    Text = label,
                    FontFamily = uiFont,
                    FontSize = fontSize,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = maxLabelW,
                };
                var cell = new Border
                {
                    CornerRadius = new CornerRadius(_compact ? 5.5 : 7),
                    Padding = pad,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = tb,
                };
                AutomationProperties.SetName(cell, label);

                var slot = new SegmentSlot { Id = id, Cell = cell, Label = tb };
                cell.MouseEnter += (_, _) =>
                {
                    slot.Hovering = true;
                    ApplySlotBrushes();
                };
                cell.MouseLeave += (_, _) =>
                {
                    slot.Hovering = false;
                    ApplySlotBrushes();
                };
                cell.MouseLeftButtonDown += (_, e) => e.Handled = true;
                cell.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (!string.Equals(_selectedId, slot.Id, StringComparison.Ordinal))
                        _onSelect(slot.Id);
                };

                _slots.Add(slot);
                _row.Children.Add(cell);
            }
        }
        else
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (!string.Equals(_slots[i].Label.Text, items[i].Label, StringComparison.Ordinal))
                {
                    _slots[i].Label.Text = items[i].Label;
                    AutomationProperties.SetName(_slots[i].Cell, items[i].Label);
                }
            }
        }

        ApplyThemeBrushes();
        ApplySlotBrushes();

        var selectionChanged = !string.Equals(prevSelected, selectedId, StringComparison.Ordinal);
        var shouldAnimate = animate && selectionChanged && _hasPositionedOnce && PluginMotion.ShouldAnimate;
        _pendingAnimate = shouldAnimate;

        var gen = ++_layoutSyncGen;
        if (IsLoaded && _row.ActualWidth > 1)
        {
            // 若标签文字同时变化（例如计数更新），等本帧布局排好后再计算精确坐标
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (gen != _layoutSyncGen) return;
                SyncIndicatorPosition(animate: shouldAnimate);
            });
        }
        else
        {
            SyncIndicatorPosition(animate: false);
        }
    }

    internal bool SelectByIdForTest(string id)
    {
        var exists = _slots.Any(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (!exists) return false;
        if (!string.Equals(_selectedId, id, StringComparison.Ordinal))
            _onSelect(id);
        return true;
    }

    private void ApplyThemeBrushes()
    {
        Background = _light ? LightTrackBg : DarkTrackBg;
        BorderBrush = _light ? LightTrackBorder : DarkTrackBorder;
        _indicator.Background = _light ? LightSelectedBg : DarkSelectedBg;
        _indicator.BorderBrush = _light ? LightSelectedBorder : DarkSelectedBorder;
    }

    private void ApplySlotBrushes()
    {
        var selectedFg = _light ? LightSelectedFg : DarkSelectedFg;
        var unselectedFg = _light ? LightUnselectedFg : DarkUnselectedFg;
        var hoverBg = _light ? LightHoverBg : DarkHoverBg;

        foreach (var slot in _slots)
        {
            var isSelected = string.Equals(slot.Id, _selectedId, StringComparison.Ordinal);
            slot.Label.Foreground = isSelected ? selectedFg : unselectedFg;
            slot.Label.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium;
            slot.Cell.Background = !isSelected && slot.Hovering ? hoverBg : Brushes.Transparent;
        }
    }

    private void SyncIndicatorPosition(bool animate)
    {
        _pendingAnimate = false;
        var idx = SelectedIndex;
        if (idx < 0)
        {
            _indicator.Opacity = 0;
            return;
        }

        var cell = _slots[idx].Cell;
        if (_row.ActualWidth <= 0 || cell.ActualWidth <= 0)
            return;

        var origin = cell.TranslatePoint(new Point(0, 0), _inner);
        var targetX = origin.X;
        var targetW = cell.ActualWidth;
        if (!double.IsFinite(targetX) || !double.IsFinite(targetW) || targetW <= 0)
            return;

        var canAnimate = animate && _hasPositionedOnce && PluginMotion.ShouldAnimate && IsVisible;
        _hasPositionedOnce = true;
        _indicator.Opacity = 1.0;

        if (!canAnimate)
        {
            StopIndicatorAnimations();
            _indicatorShift.X = targetX;
            _indicator.Width = targetW;
            EnsureSegmentVisible(targetX, targetW, animate: false);
            return;
        }

        var currentX = _indicatorShift.X;
        var currentW = double.IsNaN(_indicator.Width) ? targetW : _indicator.Width;

        var animX = new DoubleAnimation(currentX, targetX, PluginMotion.SegmentSlideDuration)
        {
            EasingFunction = PluginMotion.EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        _indicatorShift.X = targetX;
        _indicatorShift.BeginAnimation(TranslateTransform.XProperty, animX);

        var animW = new DoubleAnimation(currentW, targetW, PluginMotion.SegmentSlideDuration)
        {
            EasingFunction = PluginMotion.EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        _indicator.Width = targetW;
        _indicator.BeginAnimation(WidthProperty, animW);

        EnsureSegmentVisible(targetX, targetW, animate: true);
    }

    private void OnHorizontalMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _scroll.ScrollableWidth <= 0.5) return;
        e.Handled = true;
        var currentBase = _scrollAnimating ? _scrollGoal : _scroll.HorizontalOffset;
        var target = Math.Clamp(currentBase - e.Delta * 0.45, 0, _scroll.ScrollableWidth);
        ScrollToHorizontalTarget(target, animate: PluginMotion.ShouldAnimate && IsVisible);
    }

    private void EnsureSegmentVisible(double targetX, double targetW, bool animate)
    {
        var scrollable = _scroll.ScrollableWidth;
        var viewport = _scroll.ViewportWidth;
        if (scrollable <= 0.5 || viewport <= 0)
        {
            if (_scroll.HorizontalOffset > 0)
                ScrollToHorizontalTarget(0, animate: false);
            return;
        }

        var currentOffset = _scrollAnimating ? _scrollGoal : _scroll.HorizontalOffset;
        var edgePad = Math.Min(8.0, Math.Max(0, (viewport - targetW) * 0.25));
        double desired = currentOffset;

        if (targetW >= viewport)
        {
            desired = Math.Clamp(targetX, 0, scrollable);
        }
        else if (targetX < currentOffset + edgePad)
        {
            desired = Math.Max(0, targetX - edgePad);
        }
        else if (targetX + targetW > currentOffset + viewport - edgePad)
        {
            desired = Math.Min(scrollable, targetX + targetW + edgePad - viewport);
        }

        if (Math.Abs(desired - currentOffset) > 0.5)
            ScrollToHorizontalTarget(desired, animate);
    }

    private void ScrollToHorizontalTarget(double target, bool animate)
    {
        var clamped = Math.Clamp(target, 0, Math.Max(0, _scroll.ScrollableWidth));
        _scrollGoal = clamped;

        if (!animate || !PluginMotion.ShouldAnimate || !IsVisible)
        {
            StopScrollAnimation();
            HorizontalScrollOffset = clamped;
            _scroll.ScrollToHorizontalOffset(clamped);
            return;
        }

        var from = _scroll.HorizontalOffset;
        if (Math.Abs(from - clamped) <= 0.5)
        {
            StopScrollAnimation();
            HorizontalScrollOffset = clamped;
            _scroll.ScrollToHorizontalOffset(clamped);
            return;
        }

        var gen = ++_scrollAnimGen;
        _scrollAnimating = true;
        var anim = new DoubleAnimation(from, clamped, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = PluginMotion.EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) =>
        {
            if (gen == _scrollAnimGen)
            {
                _scrollAnimating = false;
                _scroll.ScrollToHorizontalOffset(clamped);
            }
        };
        HorizontalScrollOffset = clamped;
        BeginAnimation(HorizontalScrollOffsetProperty, anim);
    }

    private void StopScrollAnimation()
    {
        _scrollAnimGen++;
        _scrollAnimating = false;
        BeginAnimation(HorizontalScrollOffsetProperty, null);
    }

    private void StopIndicatorAnimations()
    {
        _indicatorShift.BeginAnimation(TranslateTransform.XProperty, null);
        _indicator.BeginAnimation(WidthProperty, null);
        StopScrollAnimation();
    }
}

/// <summary>
/// 灵动岛插件卡片内部内容区通用快照交叉淡化与方向滑移容器：
/// 复刻主岛 <c>ShelfContent</c> / <c>AgyQuotaContent</c> 的旧视图 <see cref="RenderTargetBitmap"/> 过渡方案，
/// 动画完毕立刻释放位图与动画时钟，保持静止 0% CPU 且不干扰同级输入框焦点。
/// </summary>
internal sealed class PluginTransitionContainer : Grid
{
    private readonly Image _snapshot;
    private readonly TranslateTransform _outShift = new();
    private readonly Border _host;
    private readonly TranslateTransform _inShift = new();

    private int _transitionGen;
    private bool _active;

    internal bool IsTransitionActiveForTest => _active;

    public UIElement? Body
    {
        get => _host.Child;
        set => _host.Child = value;
    }

    public PluginTransitionContainer(UIElement body)
    {
        _snapshot = new Image
        {
            Stretch = Stretch.None,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            RenderTransform = _outShift,
        };
        Canvas.SetLeft(_snapshot, 0);
        Canvas.SetTop(_snapshot, 0);

        var overlayCanvas = new Canvas { IsHitTestVisible = false };
        overlayCanvas.Children.Add(_snapshot);

        // 直接使用 Border 承载子视图而非 ContentPresenter，避免未 ApplyTemplate 前可视树为空导致 Measure 漏算高度
        _host = new Border
        {
            Child = body,
            RenderTransform = _inShift,
        };

        Children.Add(overlayCanvas);
        Children.Add(_host);

        Unloaded += (_, _) => ResetImmediate();
    }

    /// <summary>在修改子内容前抓取当前呈现的冻结快照；减弱动态或尚未排布时静默跳过。</summary>
    public void CaptureSnapshot()
    {
        if (!PluginMotion.ShouldAnimate || !IsLoaded)
        {
            ResetImmediate();
            return;
        }

        if (_active)
            ResetImmediate();

        var dipW = _host.ActualWidth;
        var dipH = _host.ActualHeight;
        if (dipW <= 1 || dipH <= 1) return;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var pxW = Math.Max(1, (int)Math.Ceiling(dipW * dpi.DpiScaleX));
            var pxH = Math.Max(1, (int)Math.Ceiling(dipH * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(
                pxW,
                pxH,
                96.0 * dpi.DpiScaleX,
                96.0 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            rtb.Render(_host);
            rtb.Freeze();

            _snapshot.Source = rtb;
            _snapshot.Visibility = Visibility.Visible;
            _snapshot.Opacity = 1.0;
            _outShift.X = 0;
            _outShift.Y = 0;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("PluginMotion", ex);
            _snapshot.Source = null;
            _snapshot.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>执行内容切换动画；减弱动态或无快照时直接落位。</summary>
    public void PlayTransition(PluginTransitionMode mode, int direction = 0)
    {
        if (!PluginMotion.ShouldAnimate || !IsLoaded)
        {
            ResetImmediate();
            return;
        }

        var hasSnapshot = _snapshot.Source is not null;
        if (!hasSnapshot && mode == PluginTransitionMode.SubtleFade)
        {
            ResetImmediate();
            return;
        }

        var gen = ++_transitionGen;
        _active = true;

        var duration = mode switch
        {
            PluginTransitionMode.HorizontalSlide => PluginMotion.HorizontalSwapDuration,
            PluginTransitionMode.VerticalSwap => PluginMotion.VerticalSwapDuration,
            _ => PluginMotion.SubtleFadeDuration,
        };

        var dir = direction < 0 ? -1 : 1;
        var ease = PluginMotion.EaseOut;

        if (hasSnapshot)
        {
            var outFade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(duration.TotalMilliseconds * 0.68))
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop,
            };
            _snapshot.Opacity = 0.0;
            _snapshot.BeginAnimation(OpacityProperty, outFade);

            if (mode == PluginTransitionMode.HorizontalSlide)
            {
                var outSlide = new DoubleAnimation(0.0, -dir * 10.0, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                };
                _outShift.X = -dir * 10.0;
                _outShift.BeginAnimation(TranslateTransform.XProperty, outSlide);
            }
            else if (mode == PluginTransitionMode.VerticalSwap)
            {
                var outSlide = new DoubleAnimation(0.0, -4.5, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                };
                _outShift.Y = -4.5;
                _outShift.BeginAnimation(TranslateTransform.YProperty, outSlide);
            }
        }

        var inFade = new DoubleAnimation(0.0, 1.0, duration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        };
        inFade.Completed += (_, _) =>
        {
            if (gen == _transitionGen)
                ResetImmediate();
        };
        _host.Opacity = 1.0;
        _host.BeginAnimation(OpacityProperty, inFade);

        if (mode == PluginTransitionMode.HorizontalSlide)
        {
            var inSlide = new DoubleAnimation(dir * 12.0, 0.0, duration)
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop,
            };
            _inShift.X = 0.0;
            _inShift.BeginAnimation(TranslateTransform.XProperty, inSlide);
        }
        else if (mode == PluginTransitionMode.VerticalSwap)
        {
            var inSlide = new DoubleAnimation(5.5, 0.0, duration)
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop,
            };
            _inShift.Y = 0.0;
            _inShift.BeginAnimation(TranslateTransform.YProperty, inSlide);
        }
    }

    public void ResetImmediate()
    {
        _transitionGen++;
        _active = false;

        _snapshot.BeginAnimation(OpacityProperty, null);
        _outShift.BeginAnimation(TranslateTransform.XProperty, null);
        _outShift.BeginAnimation(TranslateTransform.YProperty, null);
        _snapshot.Visibility = Visibility.Collapsed;
        _snapshot.Source = null;
        _snapshot.Opacity = 0;
        _outShift.X = 0;
        _outShift.Y = 0;

        _host.BeginAnimation(OpacityProperty, null);
        _inShift.BeginAnimation(TranslateTransform.XProperty, null);
        _inShift.BeginAnimation(TranslateTransform.YProperty, null);
        _host.Opacity = 1.0;
        _inShift.X = 0;
        _inShift.Y = 0;
    }
}
