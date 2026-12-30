using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Shima.Core;
using Shima.Rendering;

namespace Shima.Settings;

/// <summary>
/// Shima 原生 2×4「查看更新了什么」暖米白宣纸对比弹窗。
/// 采用 3 页 × 4 行 100% 不可点击可视化对比布局、36px 光学门户羽化与逐行错峰交接（silk 预设），
/// 全程零第三方依赖、零 BlurEffect，关闭/最小化/挂起/减弱动态或驻留静态页时严格 0% 空闲 CPU。
/// </summary>
public partial class WhatsNewWindow : Window
{
    private const double DesignWidth = 948.0;
    private const double DesignHeight = 734.0;
    private const double WindowCornerRadius = 20.0;
    private const double RowTotalHeight = 138.0;
    private const double RowTitleHeight = 22.0;
    private const double RowStageHeight = 116.0;
    private const double RowGap = 10.0;
    private const double StageCornerRadius = 14.0;
    private const double DefaultTestVisualPhaseSec = 2.90;

    private static readonly Color DarkLeftSurfaceColor = Color.FromRgb(0xEF, 0xEC, 0xE3);
    private static readonly Color DarkRightSurfaceColor = Color.FromRgb(0xFC, 0xFB, 0xF8);
    private static readonly Color LightLeftSurfaceColor = Color.FromRgb(0xE7, 0xE3, 0xD7);
    private static readonly Color LightRightSurfaceColor = Color.FromRgb(0xF4, 0xF2, 0xEA);

    private static readonly SolidColorBrush DarkLeftSurfaceBrush = Freeze(new SolidColorBrush(DarkLeftSurfaceColor));
    private static readonly SolidColorBrush DarkRightSurfaceBrush = Freeze(new SolidColorBrush(DarkRightSurfaceColor));
    private static readonly SolidColorBrush DarkCenterDividerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD2, 0xCB, 0xB9)));

    private static readonly SolidColorBrush LightLeftSurfaceBrush = Freeze(new SolidColorBrush(LightLeftSurfaceColor));
    private static readonly SolidColorBrush LightRightSurfaceBrush = Freeze(new SolidColorBrush(LightRightSurfaceColor));
    private static readonly SolidColorBrush LightCenterDividerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC2, 0xBB, 0xA8)));

    private static readonly LinearGradientBrush DarkLeftEnterVeilBrush = BuildPortalEdgeVeilBrush(DarkLeftSurfaceColor, isExit: false);
    private static readonly LinearGradientBrush DarkLeftExitVeilBrush = BuildPortalEdgeVeilBrush(DarkLeftSurfaceColor, isExit: true);
    private static readonly LinearGradientBrush DarkRightEnterVeilBrush = BuildPortalEdgeVeilBrush(DarkRightSurfaceColor, isExit: false);
    private static readonly LinearGradientBrush DarkRightExitVeilBrush = BuildPortalEdgeVeilBrush(DarkRightSurfaceColor, isExit: true);

    private static readonly LinearGradientBrush LightLeftEnterVeilBrush = BuildPortalEdgeVeilBrush(LightLeftSurfaceColor, isExit: false);
    private static readonly LinearGradientBrush LightLeftExitVeilBrush = BuildPortalEdgeVeilBrush(LightLeftSurfaceColor, isExit: true);
    private static readonly LinearGradientBrush LightRightEnterVeilBrush = BuildPortalEdgeVeilBrush(LightRightSurfaceColor, isExit: false);
    private static readonly LinearGradientBrush LightRightExitVeilBrush = BuildPortalEdgeVeilBrush(LightRightSurfaceColor, isExit: true);

    private static readonly SolidColorBrush StageBorderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE2, 0xDE, 0xCF)));
    private static readonly SolidColorBrush RowTitleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x5E, 0x5D, 0x59)));
    private static readonly SolidColorBrush DotActiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x13)));
    private static readonly SolidColorBrush DotIdleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD4, 0xCF, 0xC0)));

    private static readonly Brush PortalGlintBrush = Freeze(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0xD6, 0xA2, 0x5C), 0.10),
            new(Color.FromArgb(0x6B, 0xD6, 0xA2, 0x5C), 0.50),
            new(Color.FromArgb(0x00, 0xD6, 0xA2, 0x5C), 0.90),
        },
        new Point(0.5, 0.0),
        new Point(0.5, 1.0)));

    private enum AnimMode
    {
        Idle = 0,
        Entering = 1,
        Relay = 2,
    }

    private sealed class RelayState
    {
        public int FromPage;
        public int ToPage;
        public long StartTicks;
        public readonly int[] ShownPage = new int[WhatsNewCatalog.RowsPerPage];
        public readonly double[] StartL = new double[WhatsNewCatalog.RowsPerPage];
        public readonly double[] StartR = new double[WhatsNewCatalog.RowsPerPage];
        public readonly double[] StartTitle = new double[WhatsNewCatalog.RowsPerPage];
    }

    private sealed class RowSlot
    {
        public required Grid RowRoot;
        public required TextBlock TitleText;
        public required TranslateTransform TitleTranslate;
        public required Border StageBorder;
        public required Grid StageClipGrid;
        public required Border LeftBg;
        public required Border RightBg;
        public required Border CenterDivider;
        public required Grid LeftViewport;
        public required Grid LeftInner;
        public required ScaleTransform LeftScale;
        public required TranslateTransform LeftTranslate;
        public required Border LeftEnterVeil;
        public required Border LeftExitVeil;
        public required Grid RightViewport;
        public required Grid RightInner;
        public required ScaleTransform RightScale;
        public required TranslateTransform RightTranslate;
        public required Border RightEnterVeil;
        public required Border RightExitVeil;
        public required Border LeftGlint;
        public required Border CenterGlint;
        public required Border RightExitGlint;
        public WhatsNewVisualElement? BeforeVisual;
        public WhatsNewVisualElement? AfterVisual;
        public int DisplayedPage = -1;
        public double ProgressL;
        public double ProgressR;
    }

    private readonly SettingsBridge? _bridge;
    private readonly string _appVersion;
    private readonly RowSlot[] _rows = new RowSlot[WhatsNewCatalog.RowsPerPage];

    private int _currentPage;
    private AnimMode _animMode = AnimMode.Idle;
    private long _cascadeStartTicks;
    private RelayState? _relay;
    private double _animPhaseSec = DefaultTestVisualPhaseSec;

    private bool _desktopSuspended;
    private bool _isClosed;
    private WhatsNewFinale? _finale;
    internal bool IsFinishing => _finale is not null;
    internal WhatsNewFinale? FinaleForTest => _finale;
    private bool _renderHooked;
    private bool _snappedForTest;
    private bool? _forcedLightIsland;
    private TimeSpan _lastRenderStamp = TimeSpan.MinValue;
    private long _lastRenderTicks;

    internal int CurrentPageForTest => _currentPage;
    internal int TotalPagesForTest => WhatsNewCatalog.PageCount;
    internal string PrimaryButtonTextForTest => PrimaryPageButton.Content as string ?? string.Empty;
    internal bool IsClosedForTest => _isClosed;
    internal bool IsRenderingHookedForTest => _renderHooked;
    internal bool HasAnyViewportOpacityMaskForTest
    {
        get
        {
            for (var i = 0; i < _rows.Length; i++)
            {
                if (_rows[i].LeftViewport.OpacityMask is not null || _rows[i].RightViewport.OpacityMask is not null)
                    return true;
            }
            return false;
        }
    }

    public WhatsNewWindow(SettingsBridge? bridge = null)
    {
        SettingsWindow.EnsureHighFrameRateTimelines();
        _bridge = bridge;
        _appVersion = UpdateService.GetCurrentAppVersion();

        InitializeComponent();
        FitToWorkArea();
        BuildRowSlots();
        WireEvents();

        PopulateAllRowsForPage(0);
        RefreshSurfacePalette();
        RefreshChromeCopy();

        if (MotionPreferences.IsReducedMotion)
        {
            SnapCurrentPageSettled();
        }
        else
        {
            StartCascade(syncHook: false);
        }

        Loc.Changed += OnLanguageChanged;
        if (_bridge is not null)
            _bridge.Changed += OnBridgeChanged;

        SizeChanged += (_, _) => UpdateWindowShape();
        Loaded += (_, _) =>
        {
            UpdateWindowShape();
            if (!_snappedForTest)
            {
                if (MotionPreferences.IsReducedMotion)
                {
                    SnapCurrentPageSettled();
                }
                else
                {
                    StartCascade(syncHook: true);
                }
            }
            else
            {
                SyncRenderingHook();
            }
        };
        IsVisibleChanged += (_, _) => SyncRenderingHook();
        StateChanged += (_, _) => SyncRenderingHook();
    }

    internal void SetDesktopSuspended(bool suspended)
    {
        if (_desktopSuspended == suspended) return;
        _desktopSuspended = suspended;
        if (suspended && IsFinishing)
        {
            CloseWindowCore();
            return;
        }
        SyncRenderingHook();
    }

    internal void SnapPageForTest(int pageIndex, bool lightIsland)
    {
        UnhookRendering();
        _snappedForTest = true;
        _forcedLightIsland = lightIsland;
        _relay = null;
        _animMode = AnimMode.Idle;
        _animPhaseSec = DefaultTestVisualPhaseSec;
        _currentPage = Math.Clamp(pageIndex, 0, WhatsNewCatalog.PageCount - 1);

        PopulateAllRowsForPage(_currentPage);
        RefreshSurfacePalette();
        RefreshChromeCopy();

        for (var i = 0; i < _rows.Length; i++)
        {
            ApplyRowDualProgress(i, 1.0, 1.0, isExit: false, exitPEased: 0.0, startTitleOp: 1.0, forceReduced: true);
            UpdateRowVisualsState(i, DefaultTestVisualPhaseSec, reducedMotion: false);
        }

        EnsureLayoutMeasured();
        UpdateWindowShape();
    }

    internal void SnapCascadeForTest(double elapsedMs, int pageIndex, bool lightIsland)
    {
        UnhookRendering();
        _snappedForTest = true;
        _forcedLightIsland = lightIsland;
        _relay = null;
        _animMode = AnimMode.Entering;
        _animPhaseSec = DefaultTestVisualPhaseSec;
        _currentPage = Math.Clamp(pageIndex, 0, WhatsNewCatalog.PageCount - 1);

        PopulateAllRowsForPage(_currentPage);
        RefreshSurfacePalette();
        RefreshChromeCopy();
        EnsureLayoutMeasured();

        EvaluateCascadeAt(Math.Max(0.0, elapsedMs), forceAnimate: true);
        for (var i = 0; i < _rows.Length; i++)
            UpdateRowVisualsState(i, DefaultTestVisualPhaseSec, reducedMotion: false);

        EnsureLayoutMeasured();
        UpdateWindowShape();
    }

    internal void SnapRelayForTest(double elapsedMs, int fromPage, int toPage, bool lightIsland)
    {
        UnhookRendering();
        _snappedForTest = true;
        _forcedLightIsland = lightIsland;
        _animPhaseSec = DefaultTestVisualPhaseSec;

        var clampedFrom = Math.Clamp(fromPage, 0, WhatsNewCatalog.PageCount - 1);
        var clampedTo = Math.Clamp(toPage, 0, WhatsNewCatalog.PageCount - 1);

        _currentPage = clampedTo;
        _animMode = AnimMode.Relay;
        PopulateAllRowsForPage(clampedFrom);

        var relay = new RelayState
        {
            FromPage = clampedFrom,
            ToPage = clampedTo,
            StartTicks = Stopwatch.GetTimestamp(),
        };
        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
        {
            relay.ShownPage[i] = clampedFrom;
            relay.StartL[i] = 1.0;
            relay.StartR[i] = 1.0;
            relay.StartTitle[i] = 1.0;
        }
        _relay = relay;

        RefreshSurfacePalette();
        RefreshChromeCopy();
        EnsureLayoutMeasured();
        EvaluateRelayAt(Math.Max(0.0, elapsedMs), relay, forceAnimate: true);
        for (var i = 0; i < _rows.Length; i++)
            UpdateRowVisualsState(i, DefaultTestVisualPhaseSec, reducedMotion: false);

        EnsureLayoutMeasured();
        UpdateWindowShape();
    }

    internal (double MaxWidthDiff, double MaxHeightDiff, bool RowsHitTestDisabled) MeasureCurrentPageParityForTest()
    {
        EnsureLayoutMeasured();

        var maxWidthDiff = 0.0;
        var maxHeightDiff = 0.0;
        var allDisabled = true;

        for (var i = 0; i < _rows.Length; i++)
        {
            var slot = _rows[i];
            var before = slot.BeforeVisual;
            var after = slot.AfterVisual;
            if (before is null || after is null)
            {
                allDisabled = false;
                continue;
            }

            var bw = before.ActualWidth > 0.0 ? before.ActualWidth : before.Width;
            var aw = after.ActualWidth > 0.0 ? after.ActualWidth : after.Width;
            var bh = before.ActualHeight > 0.0 ? before.ActualHeight : before.Height;
            var ah = after.ActualHeight > 0.0 ? after.ActualHeight : after.Height;

            maxWidthDiff = Math.Max(maxWidthDiff, Math.Abs(bw - aw));
            maxHeightDiff = Math.Max(maxHeightDiff, Math.Abs(bh - ah));

            var rowDisabled = !slot.StageBorder.IsHitTestVisible
                && !slot.StageClipGrid.IsHitTestVisible
                && !slot.LeftViewport.IsHitTestVisible
                && !slot.RightViewport.IsHitTestVisible
                && !slot.TitleText.IsHitTestVisible
                && !before.IsHitTestVisible
                && !after.IsHitTestVisible
                && slot.RowRoot.Cursor == Cursors.Arrow;
            allDisabled &= rowDisabled;
        }

        return (maxWidthDiff, maxHeightDiff, allDisabled);
    }

    internal void ClickPrimaryButtonForTest() => OnPrimaryButtonClick();

    private void EnsureLayoutMeasured()
    {
        if (ActualWidth <= 1.0 || ActualHeight <= 1.0)
        {
            Measure(new Size(Width, Height));
            Arrange(new Rect(0, 0, Width, Height));
        }
        UpdateLayout();
    }

    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        var maxW = Math.Max(680.0, work.Width - 36.0);
        var maxH = Math.Max(540.0, work.Height - 36.0);
        var scale = Math.Min(1.0, Math.Min(maxW / DesignWidth, maxH / DesignHeight));

        if (scale < 0.999)
        {
            Width = Math.Floor(DesignWidth * scale);
            Height = Math.Floor(DesignHeight * scale);
            ContentHost.LayoutTransform = new ScaleTransform(scale, scale);
        }
        else
        {
            Width = DesignWidth;
            Height = DesignHeight;
            ContentHost.LayoutTransform = Transform.Identity;
        }
    }

    private void UpdateWindowShape()
    {
        var w = ActualWidth > 1.0 ? ActualWidth : Width;
        var h = ActualHeight > 1.0 ? ActualHeight : Height;
        if (w <= 1.0 || h <= 1.0) return;

        RootGrid.Clip = Squircle.Build(new Rect(0, 0, w, h), WindowCornerRadius);
        WindowBorderStroke.Data = Squircle.Build(new Rect(0.5, 0.5, w - 1.0, h - 1.0), WindowCornerRadius - 0.5);
    }

    private void BuildRowSlots()
    {
        RowsPanel.Children.Clear();

        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
        {
            var rowRoot = new Grid
            {
                Height = RowTotalHeight,
                Margin = new Thickness(0, 0, 0, i < WhatsNewCatalog.RowsPerPage - 1 ? RowGap : 0),
                Cursor = Cursors.Arrow,
            };
            rowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowTitleHeight) });
            rowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowStageHeight) });

            var titleTranslate = new TranslateTransform();
            var titleText = new TextBlock
            {
                FontSize = 12.0,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowTitleBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(2, 1, 2, 0),
                IsHitTestVisible = false,
                RenderTransform = titleTranslate,
            };
            Grid.SetRow(titleText, 0);
            rowRoot.Children.Add(titleText);

            var stageClipGrid = new Grid
            {
                IsHitTestVisible = false,
                ClipToBounds = true,
            };
            stageClipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stageClipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stageClipGrid.Clip = Squircle.Build(new Rect(0, 0, 902.0, RowStageHeight - 2.0), StageCornerRadius - 1.0);
            stageClipGrid.SizeChanged += static (sender, _) =>
            {
                if (sender is Grid g && g.ActualWidth > 2.0 && g.ActualHeight > 2.0)
                    g.Clip = Squircle.Build(new Rect(0, 0, g.ActualWidth, g.ActualHeight), StageCornerRadius - 1.0);
            };

            var leftBg = new Border { Background = DarkLeftSurfaceBrush, IsHitTestVisible = false };
            Grid.SetColumn(leftBg, 0);
            stageClipGrid.Children.Add(leftBg);

            var rightBg = new Border { Background = DarkRightSurfaceBrush, IsHitTestVisible = false };
            Grid.SetColumn(rightBg, 1);
            stageClipGrid.Children.Add(rightBg);

            var leftScale = new ScaleTransform(1.0, 1.0);
            var leftTranslate = new TranslateTransform();
            var leftInner = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = { leftScale, leftTranslate } },
                IsHitTestVisible = false,
            };
            var leftViewport = new Grid
            {
                ClipToBounds = true,
                IsHitTestVisible = false,
            };
            leftViewport.Children.Add(leftInner);
            var leftEnterVeil = new Border
            {
                Width = WhatsNewMotion.PortalFeatherPx,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = DarkLeftEnterVeilBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            var leftExitVeil = new Border
            {
                Width = WhatsNewMotion.PortalFeatherPx,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = DarkLeftExitVeilBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            leftViewport.Children.Add(leftEnterVeil);
            leftViewport.Children.Add(leftExitVeil);
            Grid.SetColumn(leftViewport, 0);
            stageClipGrid.Children.Add(leftViewport);

            var rightScale = new ScaleTransform(1.0, 1.0);
            var rightTranslate = new TranslateTransform();
            var rightInner = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = { rightScale, rightTranslate } },
                IsHitTestVisible = false,
            };
            var rightViewport = new Grid
            {
                ClipToBounds = true,
                IsHitTestVisible = false,
            };
            rightViewport.Children.Add(rightInner);
            var rightEnterVeil = new Border
            {
                Width = WhatsNewMotion.PortalFeatherPx,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = DarkRightEnterVeilBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            var rightExitVeil = new Border
            {
                Width = WhatsNewMotion.PortalFeatherPx,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = DarkRightExitVeilBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            rightViewport.Children.Add(rightEnterVeil);
            rightViewport.Children.Add(rightExitVeil);
            Grid.SetColumn(rightViewport, 1);
            stageClipGrid.Children.Add(rightViewport);

            var centerDivider = new Border
            {
                Width = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = DarkCenterDividerBrush,
                IsHitTestVisible = false,
            };
            Grid.SetColumnSpan(centerDivider, 2);
            stageClipGrid.Children.Add(centerDivider);

            var leftGlint = new Border
            {
                Width = 3.0,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = PortalGlintBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            Grid.SetColumn(leftGlint, 0);
            stageClipGrid.Children.Add(leftGlint);

            var centerGlint = new Border
            {
                Width = 3.0,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = PortalGlintBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            Grid.SetColumn(centerGlint, 1);
            stageClipGrid.Children.Add(centerGlint);

            var rightExitGlint = new Border
            {
                Width = 3.0,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = PortalGlintBrush,
                Opacity = 0.0,
                IsHitTestVisible = false,
            };
            Grid.SetColumn(rightExitGlint, 1);
            stageClipGrid.Children.Add(rightExitGlint);

            var stageBorder = new Border
            {
                Height = RowStageHeight,
                CornerRadius = new CornerRadius(StageCornerRadius),
                BorderBrush = StageBorderBrush,
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                IsHitTestVisible = false,
                Child = stageClipGrid,
            };
            Grid.SetRow(stageBorder, 1);
            rowRoot.Children.Add(stageBorder);

            RowsPanel.Children.Add(rowRoot);

            _rows[i] = new RowSlot
            {
                RowRoot = rowRoot,
                TitleText = titleText,
                TitleTranslate = titleTranslate,
                StageBorder = stageBorder,
                StageClipGrid = stageClipGrid,
                LeftBg = leftBg,
                RightBg = rightBg,
                CenterDivider = centerDivider,
                LeftViewport = leftViewport,
                LeftInner = leftInner,
                LeftScale = leftScale,
                LeftTranslate = leftTranslate,
                LeftEnterVeil = leftEnterVeil,
                LeftExitVeil = leftExitVeil,
                RightViewport = rightViewport,
                RightInner = rightInner,
                RightScale = rightScale,
                RightTranslate = rightTranslate,
                RightEnterVeil = rightEnterVeil,
                RightExitVeil = rightExitVeil,
                LeftGlint = leftGlint,
                CenterGlint = centerGlint,
                RightExitGlint = rightExitGlint,
            };
        }
    }

    private void WireEvents()
    {
        HeaderDragBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && !IsDescendantOfButton(e.OriginalSource as DependencyObject))
            {
                try { DragMove(); } catch { }
            }
        };

        ReplayButton.Click += (_, _) =>
        {
            _snappedForTest = false;
            StartCascade(syncHook: true);
        };

        CloseWindowButton.Click += (_, _) => CloseWindowCore();

        DotBtn0.Click += (_, _) => NavigateToPage(0);
        DotBtn1.Click += (_, _) => NavigateToPage(1);
        DotBtn2.Click += (_, _) => NavigateToPage(2);

        PrevPageButton.Click += (_, _) =>
        {
            if (_currentPage > 0) NavigateToPage(_currentPage - 1);
        };

        PrimaryPageButton.Click += (_, _) => OnPrimaryButtonClick();

        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    private static bool IsDescendantOfButton(DependencyObject? source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWindowCore();
        }
        else if (e.Key == Key.Left)
        {
            e.Handled = true;
            if (_currentPage > 0) NavigateToPage(_currentPage - 1);
        }
        else if (e.Key == Key.Right)
        {
            e.Handled = true;
            // 末页按右方向键不回绕，防止误跳回首页
            if (_currentPage < WhatsNewCatalog.PageCount - 1)
                NavigateToPage(_currentPage + 1);
        }
    }

    private void OnPrimaryButtonClick()
    {
        if (_isClosed || IsFinishing) return;
        if (_currentPage >= WhatsNewCatalog.PageCount - 1)
        {
            FinishTour();
            return;
        }
        NavigateToPage(_currentPage + 1);
    }

    private void FinishTour()
    {
        if (_desktopSuspended || !IsVisible || WindowState == WindowState.Minimized
            || MotionPreferences.IsReducedMotion || SystemParameters.HighContrast)
        {
            CloseWindowCore();
            return;
        }

        // Finish from the actual pixels on screen, even halfway through a relay.
        UnhookRendering();
        _relay = null;
        _animMode = AnimMode.Idle;
        ContentHost.IsHitTestVisible = false;
        try
        {
            _finale = new WhatsNewFinale(RootGrid, _appVersion, ResolveIsLightIsland());
            _finale.Closed += OnFinaleClosed;
            _finale.ContentRendered += OnFinaleReady;
            _finale.Show();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException
            or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            // A failed capture or a disappearing monitor must never trap the user on Done.
            CloseWindowCore();
        }
    }

    private void OnFinaleReady(object? sender, EventArgs e)
    {
        if (_finale is null || _isClosed) return;
        _finale.ContentRendered -= OnFinaleReady;
        Hide();
    }

    private void OnFinaleClosed(object? sender, EventArgs e)
    {
        _finale = null;
        CloseWindowCore();
    }

    private void CloseWindowCore()
    {
        if (_isClosed) return;
        _isClosed = true;
        CleanupSubscriptionsAndRendering();
        try { Close(); } catch (Exception ex) { Diag.RecordSwallowed("WhatsNewWindow", ex); }
    }

    private void PopulateAllRowsForPage(int pageIdx)
    {
        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
            ReplaceRowVisuals(i, pageIdx);
    }

    private void ReplaceRowVisuals(int rowIdx, int pageIdx)
    {
        var itemIdx = (pageIdx * WhatsNewCatalog.RowsPerPage) + rowIdx;
        if (itemIdx < 0 || itemIdx >= WhatsNewCatalog.Items.Count) return;

        var slot = _rows[rowIdx];
        var item = WhatsNewCatalog.Items[itemIdx];
        var isLight = ResolveIsLightIsland();
        var isZh = Loc.IsZh;

        slot.DisplayedPage = pageIdx;
        slot.TitleText.Text = item.GetTitle(isZh);

        var before = new WhatsNewVisualElement(item, isAfter: false, isLight, isZh);
        var after = new WhatsNewVisualElement(item, isAfter: true, isLight, isZh);
        before.UpdateState(isLight, isZh, _animPhaseSec, MotionPreferences.IsReducedMotion);
        after.UpdateState(isLight, isZh, _animPhaseSec, MotionPreferences.IsReducedMotion);

        slot.BeforeVisual = before;
        slot.AfterVisual = after;

        slot.LeftInner.Children.Clear();
        slot.LeftInner.Children.Add(before);

        slot.RightInner.Children.Clear();
        slot.RightInner.Children.Add(after);
    }

    private void UpdateRowVisualsState(int rowIdx, double phaseSec, bool reducedMotion)
    {
        var slot = _rows[rowIdx];
        var isLight = ResolveIsLightIsland();
        var isZh = Loc.IsZh;
        slot.BeforeVisual?.UpdateState(isLight, isZh, phaseSec, reducedMotion);
        slot.AfterVisual?.UpdateState(isLight, isZh, phaseSec, reducedMotion);
    }

    private bool ResolveIsLightIsland()
    {
        if (_forcedLightIsland is { } forced)
            return forced;

        var mode = _bridge?.SurfaceTheme ?? _bridge?.Config.SurfaceTheme ?? SurfaceThemeMode.Dark;
        return mode == SurfaceThemeMode.Light;
    }

    private void RefreshSurfacePalette()
    {
        var isLight = ResolveIsLightIsland();
        var leftBg = isLight ? LightLeftSurfaceBrush : DarkLeftSurfaceBrush;
        var rightBg = isLight ? LightRightSurfaceBrush : DarkRightSurfaceBrush;
        var divider = isLight ? LightCenterDividerBrush : DarkCenterDividerBrush;
        var leftEnterVeil = isLight ? LightLeftEnterVeilBrush : DarkLeftEnterVeilBrush;
        var leftExitVeil = isLight ? LightLeftExitVeilBrush : DarkLeftExitVeilBrush;
        var rightEnterVeil = isLight ? LightRightEnterVeilBrush : DarkRightEnterVeilBrush;
        var rightExitVeil = isLight ? LightRightExitVeilBrush : DarkRightExitVeilBrush;

        ColHeaderDivider.Background = divider;
        for (var i = 0; i < _rows.Length; i++)
        {
            _rows[i].LeftBg.Background = leftBg;
            _rows[i].RightBg.Background = rightBg;
            _rows[i].CenterDivider.Background = divider;
            _rows[i].LeftEnterVeil.Background = leftEnterVeil;
            _rows[i].LeftExitVeil.Background = leftExitVeil;
            _rows[i].RightEnterVeil.Background = rightEnterVeil;
            _rows[i].RightExitVeil.Background = rightExitVeil;
            UpdateRowVisualsState(i, _animPhaseSec, MotionPreferences.IsReducedMotion);
        }
    }

    private void RefreshChromeCopy()
    {
        var title = Loc.WhatsNew.WindowTitle(_appVersion);
        Title = title;
        HeaderTitleText.Text = title;

        ReplayButton.ToolTip = Loc.WhatsNew.ReplayTooltip;
        CloseWindowButton.ToolTip = Loc.WhatsNew.CloseTooltip;
        ColBeforeText.Text = Loc.WhatsNew.ColumnBefore;
        ColAfterText.Text = Loc.WhatsNew.ColumnAfter;

        PageIndicatorText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{_currentPage + 1} / {WhatsNewCatalog.PageCount}");

        PrevPageButton.Content = $"← {Loc.WhatsNew.PrevButton}";
        PrevPageButton.IsEnabled = _currentPage > 0;

        var isLast = _currentPage >= WhatsNewCatalog.PageCount - 1;
        PrimaryPageButton.Content = isLast
            ? Loc.WhatsNew.DoneButton
            : $"{Loc.WhatsNew.NextButton} →";

        Border[] dots = [DotVisual0, DotVisual1, DotVisual2];
        for (var i = 0; i < dots.Length; i++)
        {
            var isActive = i == _currentPage;
            dots[i].Width = isActive ? 20.0 : 6.0;
            dots[i].Background = isActive ? DotActiveBrush : DotIdleBrush;
        }

        AutomationProperties.SetName(ReplayButton, Loc.WhatsNew.ReplayTooltip);
        AutomationProperties.SetName(CloseWindowButton, Loc.WhatsNew.CloseTooltip);
        AutomationProperties.SetName(PrevPageButton, Loc.WhatsNew.PrevButton);
        AutomationProperties.SetName(PrimaryPageButton, isLast ? Loc.WhatsNew.DoneButton : Loc.WhatsNew.NextButton);

        var isZh = Loc.IsZh;
        for (var i = 0; i < _rows.Length; i++)
        {
            var page = _rows[i].DisplayedPage >= 0 ? _rows[i].DisplayedPage : _currentPage;
            var idx = (page * WhatsNewCatalog.RowsPerPage) + i;
            if (idx >= 0 && idx < WhatsNewCatalog.Items.Count)
                _rows[i].TitleText.Text = WhatsNewCatalog.Items[idx].GetTitle(isZh);
        }
    }

    private void SnapCurrentPageSettled()
    {
        _relay = null;
        _animMode = AnimMode.Idle;
        PopulateAllRowsForPage(_currentPage);
        RefreshChromeCopy();
        for (var i = 0; i < _rows.Length; i++)
        {
            ApplyRowDualProgress(i, 1.0, 1.0, isExit: false, exitPEased: 0.0, startTitleOp: 1.0, forceReduced: true);
            UpdateRowVisualsState(i, DefaultTestVisualPhaseSec, reducedMotion: MotionPreferences.IsReducedMotion);
        }
        SyncRenderingHook();
    }

    private void StartCascade(bool syncHook)
    {
        _snappedForTest = false;
        if (_relay is not null)
        {
            _currentPage = _relay.ToPage;
            _relay = null;
            PopulateAllRowsForPage(_currentPage);
        }

        RefreshChromeCopy();

        if (MotionPreferences.IsReducedMotion)
        {
            SnapCurrentPageSettled();
            return;
        }

        _animMode = AnimMode.Entering;
        _cascadeStartTicks = Stopwatch.GetTimestamp();
        EvaluateCascadeAt(0.0);
        if (syncHook) SyncRenderingHook();
    }

    private void NavigateToPage(int targetIdx)
    {
        var clamped = Math.Clamp(targetIdx, 0, WhatsNewCatalog.PageCount - 1);
        _snappedForTest = false;

        if (clamped == _currentPage && _animMode != AnimMode.Relay)
        {
            StartCascade(syncHook: true);
            return;
        }

        if (MotionPreferences.IsReducedMotion)
        {
            _currentPage = clamped;
            SnapCurrentPageSettled();
            return;
        }

        if (_animMode == AnimMode.Relay && _relay is not null)
        {
            if (clamped == _relay.ToPage) return;
            if (_relay.ShownPage[0] == _relay.FromPage)
            {
                _relay.ToPage = clamped;
                _currentPage = clamped;
                RefreshChromeCopy();
                return;
            }

            _currentPage = _relay.ToPage;
            _relay = null;
        }

        var fromPage = _currentPage;
        var relay = new RelayState
        {
            FromPage = fromPage,
            ToPage = clamped,
            StartTicks = Stopwatch.GetTimestamp(),
        };
        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
        {
            relay.ShownPage[i] = _rows[i].DisplayedPage >= 0 ? _rows[i].DisplayedPage : fromPage;
            relay.StartL[i] = _rows[i].ProgressL;
            relay.StartR[i] = _rows[i].ProgressR;
            relay.StartTitle[i] = (0.55 * _rows[i].ProgressL) + (0.45 * _rows[i].ProgressR);
        }

        _currentPage = clamped;
        _relay = relay;
        _animMode = AnimMode.Relay;
        RefreshChromeCopy();
        SyncRenderingHook();
    }

    private void EvaluateCascadeAt(double elapsedMs, bool forceAnimate = false)
    {
        var rm = !forceAnimate && MotionPreferences.IsReducedMotion;
        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
        {
            if (rm)
            {
                ApplyRowDualProgress(i, 1.0, 1.0, isExit: false, exitPEased: 0.0, startTitleOp: 1.0, forceReduced: true);
            }
            else
            {
                var tLocal = elapsedMs - (i * WhatsNewMotion.RowStaggerMs);
                var uL = Math.Clamp(tLocal / WhatsNewMotion.LeftDurMs, 0.0, 1.0);
                var uR = Math.Clamp((tLocal - WhatsNewMotion.RightDelayMs) / WhatsNewMotion.RightDurMs, 0.0, 1.0);
                ApplyRowDualProgress(
                    i,
                    WhatsNewMotion.EnterEase(uL),
                    WhatsNewMotion.EnterEase(uR),
                    isExit: false,
                    exitPEased: 0.0,
                    startTitleOp: 1.0,
                    forceReduced: false);
            }
        }
    }

    private void EvaluateRelayAt(double elapsedMs, RelayState relay, bool forceAnimate = false)
    {
        var clampedMs = Math.Max(0.0, elapsedMs);
        var rm = !forceAnimate && MotionPreferences.IsReducedMotion;

        for (var i = 0; i < WhatsNewCatalog.RowsPerPage; i++)
        {
            if (rm)
            {
                if (relay.ShownPage[i] != relay.ToPage)
                {
                    ReplaceRowVisuals(i, relay.ToPage);
                    relay.ShownPage[i] = relay.ToPage;
                }
                ApplyRowDualProgress(i, 1.0, 1.0, isExit: false, exitPEased: 0.0, startTitleOp: 1.0, forceReduced: true);
                continue;
            }

            var rowExitEnd = WhatsNewMotion.GetRowExitEndMs(i);
            var rowEnterStart = WhatsNewMotion.GetRowEnterStartMs(i);

            if (clampedMs < rowExitEnd)
            {
                if (relay.ShownPage[i] != relay.FromPage)
                {
                    ReplaceRowVisuals(i, relay.FromPage);
                    relay.ShownPage[i] = relay.FromPage;
                }

                var tLocal = clampedMs - (i * WhatsNewMotion.ExitRowStaggerMs);
                var uR = Math.Clamp(tLocal / WhatsNewMotion.ExitRightDurMs, 0.0, 1.0);
                var uL = Math.Clamp((tLocal - WhatsNewMotion.ExitColDelayMs) / WhatsNewMotion.ExitLeftDurMs, 0.0, 1.0);
                var pR = WhatsNewMotion.ExitEase(uR);
                var pL = WhatsNewMotion.ExitEase(uL);
                var eR = relay.StartR[i] * (1.0 - pR);
                var eL = relay.StartL[i] * (1.0 - pL);
                var rowExitP = 0.5 * (pR + pL);
                ApplyRowDualProgress(i, eL, eR, isExit: true, exitPEased: rowExitP, startTitleOp: relay.StartTitle[i], forceReduced: false);
            }
            else if (clampedMs < rowEnterStart)
            {
                if (relay.ShownPage[i] != relay.ToPage)
                {
                    ReplaceRowVisuals(i, relay.ToPage);
                    relay.ShownPage[i] = relay.ToPage;
                }
                ApplyRowDualProgress(i, 0.0, 0.0, isExit: false, exitPEased: 0.0, startTitleOp: 1.0, forceReduced: false);
            }
            else
            {
                if (relay.ShownPage[i] != relay.ToPage)
                {
                    ReplaceRowVisuals(i, relay.ToPage);
                    relay.ShownPage[i] = relay.ToPage;
                }
                var tEnter = clampedMs - rowEnterStart;
                var uL = Math.Clamp(tEnter / WhatsNewMotion.LeftDurMs, 0.0, 1.0);
                var uR = Math.Clamp((tEnter - WhatsNewMotion.RightDelayMs) / WhatsNewMotion.RightDurMs, 0.0, 1.0);
                ApplyRowDualProgress(
                    i,
                    WhatsNewMotion.EnterEase(uL),
                    WhatsNewMotion.EnterEase(uR),
                    isExit: false,
                    exitPEased: 0.0,
                    startTitleOp: 1.0,
                    forceReduced: false);
            }
        }
    }

    private void ApplyRowDualProgress(
        int rowIdx,
        double eL,
        double eR,
        bool isExit,
        double exitPEased,
        double startTitleOp,
        bool? forceReduced = null)
    {
        var slot = _rows[rowIdx];
        var cL = Math.Clamp(eL, 0.0, 1.0);
        var cR = Math.Clamp(eR, 0.0, 1.0);
        slot.ProgressL = cL;
        slot.ProgressR = cR;

        var rm = forceReduced ?? MotionPreferences.IsReducedMotion;
        var colW = slot.LeftViewport.ActualWidth > 1.0 ? slot.LeftViewport.ActualWidth : 451.0;
        var boxW = slot.BeforeVisual?.Width ?? 292.0;

        var frameL = WhatsNewMotion.EvaluateSideFrame(cL, colW, boxW, isExit, rm);
        var frameR = WhatsNewMotion.EvaluateSideFrame(cR, colW, boxW, isExit, rm);

        ApplySideFrame(slot.LeftInner, slot.LeftScale, slot.LeftTranslate, slot.LeftEnterVeil, slot.LeftExitVeil, frameL);
        ApplySideFrame(slot.RightInner, slot.RightScale, slot.RightTranslate, slot.RightEnterVeil, slot.RightExitVeil, frameR);

        if (isExit)
        {
            slot.LeftGlint.Opacity = 0.0;
            slot.CenterGlint.Opacity = frameL.GlintOpacity;
            slot.RightExitGlint.Opacity = frameR.GlintOpacity;
        }
        else
        {
            slot.RightExitGlint.Opacity = 0.0;
            slot.LeftGlint.Opacity = frameL.GlintOpacity;
            slot.CenterGlint.Opacity = frameR.GlintOpacity;
        }

        var titleE = (0.55 * cL) + (0.45 * cR);
        var titleFrame = WhatsNewMotion.EvaluateTitleFrame(titleE, isExit, exitPEased, startTitleOp, rm);
        slot.TitleTranslate.X = titleFrame.TranslateX;
        slot.TitleText.Opacity = titleFrame.Opacity;
    }

    private static void ApplySideFrame(
        Grid inner,
        ScaleTransform scale,
        TranslateTransform translate,
        Border enterVeil,
        Border exitVeil,
        SideMotionFrame frame)
    {
        translate.X = frame.TranslateX;
        scale.ScaleX = frame.Scale;
        scale.ScaleY = frame.Scale;
        inner.Opacity = frame.Opacity;

        var enterOpacity = (frame.UseMask && !frame.IsExitMask) ? 1.0 : 0.0;
        if (Math.Abs(enterVeil.Opacity - enterOpacity) > 1e-6)
            enterVeil.Opacity = enterOpacity;

        var exitOpacity = (frame.UseMask && frame.IsExitMask) ? 1.0 : 0.0;
        if (Math.Abs(exitVeil.Opacity - exitOpacity) > 1e-6)
            exitVeil.Opacity = exitOpacity;
    }

    private static LinearGradientBrush BuildPortalEdgeVeilBrush(Color surface, bool isExit)
    {
        // 与 36px 光学羽化严格互补（mask 0.00/0.06/0.24/0.58/0.88/1.00 -> veil 1.00/0.94/0.76/0.42/0.12/0.00），
        // 直接在纯色半列门户边缘叠画 36px 柔雾，彻底避免 WPF OpacityMask(RelativeToBoundingBox) 在无背景 Grid 上
        // 锚定到平移子卡片自身左缘导致的「滑行全程缺掉左侧 ~24px、就位清除遮罩才突现」缺陷，且零离屏渲染目标。
        var stops = new GradientStopCollection
        {
            new(Color.FromArgb(0xFF, surface.R, surface.G, surface.B), 0.0),
            new(Color.FromArgb(0xF0, surface.R, surface.G, surface.B), 6.0 / WhatsNewMotion.PortalFeatherPx),
            new(Color.FromArgb(0xC2, surface.R, surface.G, surface.B), 13.0 / WhatsNewMotion.PortalFeatherPx),
            new(Color.FromArgb(0x6B, surface.R, surface.G, surface.B), 21.0 / WhatsNewMotion.PortalFeatherPx),
            new(Color.FromArgb(0x1F, surface.R, surface.G, surface.B), 28.0 / WhatsNewMotion.PortalFeatherPx),
            new(Color.FromArgb(0x00, surface.R, surface.G, surface.B), 1.0),
        };
        var brush = new LinearGradientBrush(
            stops,
            startPoint: isExit ? new Point(1.0, 0.5) : new Point(0.0, 0.5),
            endPoint: isExit ? new Point(0.0, 0.5) : new Point(1.0, 0.5));
        brush.Freeze();
        return brush;
    }

    private bool CurrentVisibleRowsHaveLiveAnimation()
    {
        for (var i = 0; i < _rows.Length; i++)
        {
            if (_rows[i].BeforeVisual?.Item.HasLiveAnimation == true)
                return true;
        }
        return false;
    }

    private void SyncRenderingHook()
    {
        var shouldHook = !_isClosed
            && !IsFinishing
            && !_desktopSuspended
            && !_snappedForTest
            && IsVisible
            && WindowState != WindowState.Minimized
            && !MotionPreferences.IsReducedMotion
            && (_animMode != AnimMode.Idle || CurrentVisibleRowsHaveLiveAnimation());

        if (shouldHook)
        {
            if (!_renderHooked)
            {
                _lastRenderStamp = TimeSpan.MinValue;
                _lastRenderTicks = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += OnCompositionRendering;
                _renderHooked = true;
            }
        }
        else
        {
            UnhookRendering();
        }
    }

    private void UnhookRendering()
    {
        if (!_renderHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_isClosed || _desktopSuspended || _snappedForTest || !IsVisible || WindowState == WindowState.Minimized)
        {
            UnhookRendering();
            return;
        }

        if (MotionPreferences.IsReducedMotion)
        {
            SnapCurrentPageSettled();
            return;
        }

        if (e is RenderingEventArgs re)
        {
            if (re.RenderingTime == _lastRenderStamp) return;
            _lastRenderStamp = re.RenderingTime;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        var dtSec = Math.Clamp((nowTicks - _lastRenderTicks) / (double)Stopwatch.Frequency, 0.0, 0.05);
        _lastRenderTicks = nowTicks;

        _animPhaseSec = (_animPhaseSec + dtSec) % 3600.0;

        if (_animMode == AnimMode.Relay && _relay is not null)
        {
            var elapsedMs = (nowTicks - _relay.StartTicks) * 1000.0 / Stopwatch.Frequency;
            EvaluateRelayAt(elapsedMs, _relay);
            if (elapsedMs >= WhatsNewMotion.TotalRelayMs + 40.0)
            {
                var finalPage = _relay.ToPage;
                EvaluateRelayAt(WhatsNewMotion.TotalRelayMs, _relay);
                _relay = null;
                _currentPage = finalPage;
                _animMode = AnimMode.Idle;
                RefreshChromeCopy();
            }
        }
        else if (_animMode == AnimMode.Entering)
        {
            var elapsedMs = (nowTicks - _cascadeStartTicks) * 1000.0 / Stopwatch.Frequency;
            EvaluateCascadeAt(elapsedMs);
            if (elapsedMs >= WhatsNewMotion.TotalCascadeMs + 40.0)
            {
                EvaluateCascadeAt(WhatsNewMotion.TotalCascadeMs);
                _animMode = AnimMode.Idle;
            }
        }

        for (var i = 0; i < _rows.Length; i++)
        {
            _rows[i].BeforeVisual?.UpdatePhase(_animPhaseSec, reducedMotion: false);
            _rows[i].AfterVisual?.UpdatePhase(_animPhaseSec, reducedMotion: false);
        }

        if (_animMode == AnimMode.Idle && !CurrentVisibleRowsHaveLiveAnimation())
        {
            UnhookRendering();
        }
    }

    private void OnLanguageChanged(UiLanguage _)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnLanguageChanged(_));
            return;
        }

        RefreshChromeCopy();
        for (var i = 0; i < _rows.Length; i++)
            UpdateRowVisualsState(i, _animPhaseSec, MotionPreferences.IsReducedMotion);
    }

    private void OnBridgeChanged()
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnBridgeChanged);
            return;
        }

        RefreshSurfacePalette();
        if (MotionPreferences.IsReducedMotion && (_animMode != AnimMode.Idle || _renderHooked))
        {
            SnapCurrentPageSettled();
        }
        else
        {
            SyncRenderingHook();
        }
    }

    private void CleanupSubscriptionsAndRendering()
    {
        UnhookRendering();
        Loc.Changed -= OnLanguageChanged;
        if (_bridge is not null)
            _bridge.Changed -= OnBridgeChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        if (_finale is { } finale)
        {
            _finale = null;
            finale.Closed -= OnFinaleClosed;
            finale.ContentRendered -= OnFinaleReady;
            finale.Close();
        }
        CleanupSubscriptionsAndRendering();
        for (var i = 0; i < _rows.Length; i++)
        {
            _rows[i].LeftInner.Children.Clear();
            _rows[i].RightInner.Children.Clear();
            _rows[i].BeforeVisual = null;
            _rows[i].AfterVisual = null;
        }
        base.OnClosed(e);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
