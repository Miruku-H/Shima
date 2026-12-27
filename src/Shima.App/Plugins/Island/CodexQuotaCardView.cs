using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core;

namespace Shima.Plugins;

/// <summary>
/// Dedicated Codex Quota expanded card matching Shima's AGY Quota visual language
/// (dark and adaptive light surfaces, 2-column rounded pool cards with 1-column auto-adaptation,
/// tiered health colors, slim rounded progress bars, live local countdowns, and honest state views).
/// Third-party plugins continue using <see cref="DeclarativeCardRenderer"/>.
/// </summary>
internal sealed class CodexQuotaCardView : Border
{
    private static readonly Brush DarkPrimaryBrush = Frozen(0xFA, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPoolTitleBrush = Frozen(0xF2, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkMutedBrush = Frozen(0x80, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkResetLabelBrush = Frozen(0x66, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkResetTimeBrush = Frozen(0xB3, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkCardSurfaceBrush = Frozen(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkTrackBrush = Frozen(0x24, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkFooterBorderBrush = Frozen(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkIconBgBrush = Frozen(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPillBgBrush = Frozen(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPillHoverBgBrush = Frozen(0x28, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPillBorderBrush = Frozen(0x22, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPillFgBrush = Frozen(0xEB, 0xFF, 0xFF, 0xFF);

    private static readonly Brush DarkToneOkBrush = Frozen(0xFF, 0x34, 0xC7, 0x59);
    private static readonly Brush DarkToneWarningBrush = Frozen(0xFF, 0xFF, 0xD6, 0x0A);
    private static readonly Brush DarkToneCriticalBrush = Frozen(0xFF, 0xFF, 0x45, 0x3A);
    private static readonly Brush DarkToneUnknownBrush = Frozen(0x78, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkDrainEtaBrush = Frozen(0xD4, 0xFF, 0xD6, 0x0A);

    private static readonly Brush DarkSampleBadgeBgBrush = Frozen(0x24, 0x34, 0xD3, 0x99);
    private static readonly Brush DarkSampleBadgeFgBrush = Frozen(0xFF, 0x6E, 0xE7, 0xB7);
    private static readonly Brush DarkStaleBadgeBgBrush = Frozen(0x24, 0xFF, 0xD6, 0x0A);
    private static readonly Brush DarkStaleBadgeFgBrush = Frozen(0xFF, 0xFF, 0xD6, 0x0A);
    private static readonly Brush DarkCriticalBadgeBgBrush = Frozen(0x26, 0xFF, 0x45, 0x3A);
    private static readonly Brush DarkCriticalBadgeFgBrush = Frozen(0xFF, 0xFF, 0x69, 0x61);
    private static readonly Brush DarkRecoveredBadgeBgBrush = Frozen(0x24, 0x34, 0xC7, 0x59);
    private static readonly Brush DarkRecoveredBadgeFgBrush = Frozen(0xFF, 0x63, 0xE6, 0x82);
    private static readonly Brush DarkWarningStripBgBrush = Frozen(0x1C, 0xFF, 0xD6, 0x0A);
    private static readonly Brush DarkWarningStripBorderBrush = Frozen(0x36, 0xFF, 0xD6, 0x0A);
    private static readonly Brush DarkStandbyBadgeBgBrush = Frozen(0x22, 0x60, 0xA5, 0xFA);
    private static readonly Brush DarkStandbyBadgeFgBrush = Frozen(0xFF, 0x93, 0xC5, 0xFD);
    private static readonly Brush DarkPlanBadgeBgBrush = Frozen(0x18, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkPlanBadgeFgBrush = Frozen(0xBA, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkEmeraldDotBrush = Frozen(0xFF, 0x10, 0xB9, 0x81);
    private static readonly Brush DarkEmeraldMutedDotBrush = Frozen(0x88, 0x10, 0xB9, 0x81);
    private static readonly Brush DarkRunningCapsuleBgBrush = Frozen(0x1C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRunningCapsuleBorderBrush = Frozen(0x26, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRunningCapsuleFgBrush = Frozen(0xED, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkIdleCapsuleBgBrush = Frozen(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkIdleCapsuleBorderBrush = Frozen(0x1A, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkIdleCapsuleFgBrush = Frozen(0x9E, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkModelNameBrush = Frozen(0xE6, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkModelStatsBrush = Frozen(0x8F, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkActiveTagBgBrush = Frozen(0x1F, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkActiveTagFgBrush = Frozen(0xD9, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkTrackOuterBgBrush = Frozen(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkTrackOuterBorderBrush = Frozen(0x1C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSegmentSelectedBgBrush = Frozen(0x2B, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSegmentSelectedBorderBrush = Frozen(0x28, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSegmentSelectedFgBrush = Frozen(0xFA, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSegmentUnselectedFgBrush = Frozen(0x8C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkSegmentHoverBgBrush = Frozen(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkAccountLiveDotBrush = Frozen(0xCC, 0x34, 0xC7, 0x59);
    private static readonly Brush DarkReadyBrush = Frozen(0xCC, 0x34, 0xC7, 0x59);

    private static readonly Brush LightPrimaryBrush = Frozen(0xFA, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightPoolTitleBrush = Frozen(0xF2, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightMutedBrush = Frozen(0x8A, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightResetLabelBrush = Frozen(0x75, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightResetTimeBrush = Frozen(0xB3, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightCardSurfaceBrush = Frozen(0x0B, 0x00, 0x00, 0x00);
    private static readonly Brush LightTrackBrush = Frozen(0x1C, 0x00, 0x00, 0x00);
    private static readonly Brush LightFooterBorderBrush = Frozen(0x18, 0x00, 0x00, 0x00);
    private static readonly Brush LightIconBgBrush = Frozen(0x0F, 0x00, 0x00, 0x00);
    private static readonly Brush LightPillBgBrush = Frozen(0x0E, 0x00, 0x00, 0x00);
    private static readonly Brush LightPillHoverBgBrush = Frozen(0x1C, 0x00, 0x00, 0x00);
    private static readonly Brush LightPillBorderBrush = Frozen(0x1C, 0x00, 0x00, 0x00);
    private static readonly Brush LightPillFgBrush = Frozen(0xE8, 0x1D, 0x1D, 0x1F);

    private static readonly Brush LightToneOkBrush = Frozen(0xFF, 0x24, 0x8A, 0x3D);
    private static readonly Brush LightToneWarningBrush = Frozen(0xFF, 0xB2, 0x50, 0x00);
    private static readonly Brush LightToneCriticalBrush = Frozen(0xFF, 0xD7, 0x00, 0x15);
    private static readonly Brush LightToneUnknownBrush = Frozen(0x78, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightDrainEtaBrush = Frozen(0xE6, 0xB2, 0x50, 0x00);

    private static readonly Brush LightSampleBadgeBgBrush = Frozen(0x1A, 0x0D, 0x94, 0x88);
    private static readonly Brush LightSampleBadgeFgBrush = Frozen(0xFF, 0x0F, 0x76, 0x6E);
    private static readonly Brush LightStaleBadgeBgBrush = Frozen(0x1C, 0xB2, 0x50, 0x00);
    private static readonly Brush LightStaleBadgeFgBrush = Frozen(0xFF, 0x9A, 0x45, 0x00);
    private static readonly Brush LightCriticalBadgeBgBrush = Frozen(0x1A, 0xD7, 0x00, 0x15);
    private static readonly Brush LightCriticalBadgeFgBrush = Frozen(0xFF, 0xC4, 0x00, 0x13);
    private static readonly Brush LightRecoveredBadgeBgBrush = Frozen(0x1A, 0x24, 0x8A, 0x3D);
    private static readonly Brush LightRecoveredBadgeFgBrush = Frozen(0xFF, 0x1E, 0x76, 0x34);
    private static readonly Brush LightWarningStripBgBrush = Frozen(0x16, 0xB2, 0x50, 0x00);
    private static readonly Brush LightWarningStripBorderBrush = Frozen(0x36, 0xB2, 0x50, 0x00);
    private static readonly Brush LightStandbyBadgeBgBrush = Frozen(0x1A, 0x00, 0x66, 0xCC);
    private static readonly Brush LightStandbyBadgeFgBrush = Frozen(0xFF, 0x00, 0x55, 0xAA);
    private static readonly Brush LightPlanBadgeBgBrush = Frozen(0x10, 0x00, 0x00, 0x00);
    private static readonly Brush LightPlanBadgeFgBrush = Frozen(0xB3, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightEmeraldDotBrush = Frozen(0xFF, 0x05, 0x96, 0x69);
    private static readonly Brush LightEmeraldMutedDotBrush = Frozen(0x80, 0x05, 0x96, 0x69);
    private static readonly Brush LightRunningCapsuleBgBrush = Frozen(0x12, 0x00, 0x00, 0x00);
    private static readonly Brush LightRunningCapsuleBorderBrush = Frozen(0x20, 0x00, 0x00, 0x00);
    private static readonly Brush LightRunningCapsuleFgBrush = Frozen(0xF2, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightIdleCapsuleBgBrush = Frozen(0x0B, 0x00, 0x00, 0x00);
    private static readonly Brush LightIdleCapsuleBorderBrush = Frozen(0x16, 0x00, 0x00, 0x00);
    private static readonly Brush LightIdleCapsuleFgBrush = Frozen(0xA6, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightModelNameBrush = Frozen(0xEB, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightModelStatsBrush = Frozen(0x99, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightActiveTagBgBrush = Frozen(0x14, 0x00, 0x00, 0x00);
    private static readonly Brush LightActiveTagFgBrush = Frozen(0xD9, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightTrackOuterBgBrush = Frozen(0x0B, 0x00, 0x00, 0x00);
    private static readonly Brush LightTrackOuterBorderBrush = Frozen(0x18, 0x00, 0x00, 0x00);
    private static readonly Brush LightSegmentSelectedBgBrush = Frozen(0x1E, 0x00, 0x00, 0x00);
    private static readonly Brush LightSegmentSelectedBorderBrush = Frozen(0x24, 0x00, 0x00, 0x00);
    private static readonly Brush LightSegmentSelectedFgBrush = Frozen(0xF5, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightSegmentUnselectedFgBrush = Frozen(0x94, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightSegmentHoverBgBrush = Frozen(0x0E, 0x00, 0x00, 0x00);
    private static readonly Brush LightReadyBrush = Frozen(0xE0, 0x24, 0x8A, 0x3D);

    private static readonly DependencyProperty AccountScrollOffsetProperty = DependencyProperty.Register(
        nameof(AccountScrollOffset), typeof(double), typeof(CodexQuotaCardView),
        new PropertyMetadata(0d, (o, e) => ((CodexQuotaCardView)o)._accountScroll.ScrollToHorizontalOffset((double)e.NewValue!)));

    private double AccountScrollOffset
    {
        get => (double)GetValue(AccountScrollOffsetProperty);
        set => SetValue(AccountScrollOffsetProperty, value);
    }

    private static readonly DependencyProperty ContentScrollOffsetProperty = DependencyProperty.Register(
        nameof(ContentScrollOffset), typeof(double), typeof(CodexQuotaCardView),
        new PropertyMetadata(0d, (o, e) => ((CodexQuotaCardView)o)._contentScroll.ScrollToVerticalOffset((double)e.NewValue!)));

    private double ContentScrollOffset
    {
        get => (double)GetValue(ContentScrollOffsetProperty);
        set => SetValue(ContentScrollOffsetProperty, value);
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static Brush ResolveToneBrush(CodexQuotaTone tone, bool light) => tone switch
    {
        CodexQuotaTone.Ok => light ? LightToneOkBrush : DarkToneOkBrush,
        CodexQuotaTone.Warning => light ? LightToneWarningBrush : DarkToneWarningBrush,
        CodexQuotaTone.Critical => light ? LightToneCriticalBrush : DarkToneCriticalBrush,
        _ => light ? LightToneUnknownBrush : DarkToneUnknownBrush,
    };

    private readonly Action<string> _choose;
    private readonly Action<string> _retry;
    private readonly Action<string>? _selectAccount;

    private readonly StackPanel _root = new();
    private readonly ScrollViewer _contentScroll;
    private readonly PluginSegmentedControl _tabTrack;

    private readonly Grid _headerRow = new() { MinHeight = 24, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Border _iconBox;
    private readonly TextBlock _iconGlyph;
    private readonly TextBlock _titleText;
    private readonly Border _planBadge;
    private readonly TextBlock _planBadgeText;
    private readonly Border _headerBadge;
    private readonly TextBlock _headerBadgeText;
    private readonly TextBlock _syncText;
    private readonly Border _refreshButton;
    private readonly TextBlock _refreshGlyph;

    private readonly WrapPanel _modelCapsulesPanel = new()
    {
        Orientation = Orientation.Horizontal,
        MaxWidth = 400,
        Margin = new Thickness(0, 4, 0, 4),
        Visibility = Visibility.Collapsed,
    };

    private readonly StackPanel _bodyStack = new();
    private readonly PluginTransitionContainer _bodyTransition;
    private readonly UniformGrid _poolGrid = new() { Rows = 1, Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
    private readonly Border _statePanel;
    private readonly StackPanel _statePanelStack = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _warningStrip;
    private readonly Border _warningDot;
    private readonly TextBlock _warningText;

    private readonly StackPanel _topModelsSection = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _topModelsTitle;
    private readonly StackPanel _topModelsRows = new();

    private readonly Border _accountFooter;
    private readonly Grid _accountFooterGrid;
    private readonly Border _accountTrack;
    private readonly ScrollViewer _accountScroll;
    private readonly StackPanel _accountSegments = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _standbySummaryText;
    private readonly List<(string AccountKey, Border Segment)> _accountSegmentRefs = [];
    private (bool Left, bool Right, int WidthBucket) _accountMaskKey;

    private readonly Border _footer;
    private readonly TextBlock _footerSourceText;
    private readonly TextBlock _sampleNoticeText;

    private string? _selectedId;
    private bool _refreshHovered;
    private bool _hasRenderedOnce;
    private string? _lastViewedAccountKey;
    private string? _lastRenderFingerprint;
    private string _lastAccountFooterSignature = string.Empty;
    private int _accountScrollAnimGen;
    private double _accountScrollGoal;
    private bool _accountScrollAnimating;
    private int _contentScrollAnimGen;
    private double _contentScrollGoal;
    private bool _contentScrollAnimating;

    internal bool Light { get; private set; }
    internal CodexQuotaCardModel? CurrentModel { get; private set; }
    internal int RenderedPoolColumns => _poolGrid.Visibility == Visibility.Visible ? _poolGrid.Columns : 0;
    internal int RenderedPoolCardCount => _poolGrid.Visibility == Visibility.Visible ? _poolGrid.Children.Count : 0;
    internal bool IsStatePanelVisible => _statePanel.Visibility == Visibility.Visible;
    internal bool IsHeaderBadgeVisible => _headerBadge.Visibility == Visibility.Visible;
    internal string HeaderBadgeText => _headerBadgeText.Text;
    internal bool IsPlanBadgeVisible => _planBadge.Visibility == Visibility.Visible;
    internal string PlanBadgeText => _planBadgeText.Text;
    internal bool IsModelCapsulesVisible => _modelCapsulesPanel.Visibility == Visibility.Visible;
    internal int ModelCapsuleCount => _modelCapsulesPanel.Visibility == Visibility.Visible ? _modelCapsulesPanel.Children.Count : 0;
    internal bool IsTopModelsVisible => _topModelsSection.Visibility == Visibility.Visible;
    internal int TopModelRowCount => _topModelsSection.Visibility == Visibility.Visible ? _topModelsRows.Children.Count : 0;
    internal bool IsAccountFooterVisible => _accountFooter.Visibility == Visibility.Visible;
    internal bool IsAccountFooterStackedForTest { get; private set; }
    internal int AccountSegmentCount => _accountFooter.Visibility == Visibility.Visible ? _accountSegmentRefs.Count : 0;
    internal string StandbySummaryText => _standbySummaryText.Text;
    internal ScrollViewer AccountScrollViewerForTest => _accountScroll;
    internal ScrollViewer ContentScrollViewerForTest => _contentScroll;
    internal Border AccountTrackForTest => _accountTrack;
    internal PluginTransitionContainer BodyTransitionForTest => _bodyTransition;
    internal string SyncText => _syncText.Text;
    internal bool IsRefreshButtonVisible => _refreshButton.Visibility == Visibility.Visible;
    internal bool IsWarningStripVisible => _warningStrip.Visibility == Visibility.Visible;
    internal string FooterText => _footerSourceText.Text;

    internal IReadOnlyList<string> GetModelCapsuleLabelsForTest()
    {
        if (_modelCapsulesPanel.Visibility != Visibility.Visible) return [];
        var labels = new List<string>(_modelCapsulesPanel.Children.Count);
        foreach (var child in _modelCapsulesPanel.Children.OfType<Border>())
        {
            if (child.Tag is string label) labels.Add(label);
        }
        return labels;
    }

    internal IReadOnlyList<Border> GetAccountSegmentBordersForTest()
    {
        var list = new Border[_accountSegmentRefs.Count];
        for (var i = 0; i < _accountSegmentRefs.Count; i++)
            list[i] = _accountSegmentRefs[i].Segment;
        return list;
    }

    internal bool SelectAccountForTest(string accountKey)
    {
        for (var i = 0; i < _accountSegmentRefs.Count; i++)
        {
            if (string.Equals(_accountSegmentRefs[i].AccountKey, accountKey, StringComparison.Ordinal))
            {
                _selectAccount?.Invoke(accountKey);
                return true;
            }
        }
        return false;
    }

    public CodexQuotaCardView(Action<string> choose, Action<string> retry, Action<string>? selectAccount = null)
    {
        _choose = choose;
        _retry = retry;
        _selectAccount = selectAccount;

        var uiFont = IslandWindow.ResolveUiFont();
        var iconFont = IslandWindow.ResolveIconFont();

        _tabTrack = new PluginSegmentedControl(id => _choose(id))
        {
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };

        // Header row: [icon + title + badge] [sync text + sleek circular refresh icon]
        _headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _iconGlyph = new TextBlock
        {
            Text = "\uE9D9",
            FontFamily = iconFont,
            FontSize = 13.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _iconBox = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _iconGlyph,
        };
        leftHeader.Children.Add(_iconBox);

        _titleText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        leftHeader.Children.Add(_titleText);

        _planBadgeText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 9.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _planBadge = new Border
        {
            CornerRadius = new CornerRadius(5.5),
            Padding = new Thickness(5.5, 1, 5.5, 1.5),
            Margin = new Thickness(6, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _planBadgeText,
        };
        leftHeader.Children.Add(_planBadge);

        _headerBadgeText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _headerBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1.5, 6, 2),
            Margin = new Thickness(7, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _headerBadgeText,
        };
        leftHeader.Children.Add(_headerBadge);

        Grid.SetColumn(leftHeader, 0);
        _headerRow.Children.Add(leftHeader);

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };

        _syncText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(_syncText, FontNumeralAlignment.Tabular);
        rightHeader.Children.Add(_syncText);

        _refreshGlyph = new TextBlock
        {
            Text = "\uE72C",
            FontFamily = iconFont,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _refreshButton = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Child = _refreshGlyph,
            Visibility = Visibility.Collapsed,
        };
        _refreshButton.MouseEnter += (_, _) => { _refreshHovered = true; ApplyRefreshButtonBrush(); };
        _refreshButton.MouseLeave += (_, _) => { _refreshHovered = false; ApplyRefreshButtonBrush(); };
        _refreshButton.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _refreshButton.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_selectedId is not null) _retry(_selectedId);
        };
        rightHeader.Children.Add(_refreshButton);

        Grid.SetColumn(rightHeader, 1);
        _headerRow.Children.Add(rightHeader);

        // State panel (missing / connecting / disconnected / expired / paused / error)
        _statePanel = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 14, 14, 14),
            Visibility = Visibility.Collapsed,
            Child = _statePanelStack,
        };

        // Inline subtle warning strip when refresh failed while previous snapshot is still shown
        _warningDot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        };
        _warningText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var warningGrid = new Grid();
        warningGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        warningGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_warningDot, 0);
        Grid.SetColumn(_warningText, 1);
        warningGrid.Children.Add(_warningDot);
        warningGrid.Children.Add(_warningText);
        _warningStrip = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = warningGrid,
        };

        // Top 3 models section (active account only, matching AGY 7d model usage strip)
        _topModelsTitle = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 11,
            Margin = new Thickness(2, 8, 0, 4),
        };
        _topModelsSection.Children.Add(_topModelsTitle);
        _topModelsSection.Children.Add(_topModelsRows);

        _bodyStack.Children.Add(_poolGrid);
        _bodyStack.Children.Add(_statePanel);
        _bodyStack.Children.Add(_warningStrip);
        _bodyStack.Children.Add(_topModelsSection);
        _bodyTransition = new PluginTransitionContainer(_bodyStack);

        // Multi-account switcher bar + standby summary footer (visible when >=2 visible accounts)
        _accountScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.HorizontalOnly,
            Focusable = false,
            CanContentScroll = false,
            Content = _accountSegments,
        };
        _accountScroll.ScrollChanged += (_, _) => UpdateAccountScrollEdgeFade();
        _accountScroll.SizeChanged += (_, _) => UpdateAccountScrollEdgeFade();

        _accountTrack = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 400,
            Child = _accountScroll,
        };
        _accountTrack.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _accountTrack.MouseLeftButtonUp += (_, e) => e.Handled = true;
        _accountTrack.PreviewMouseWheel += OnAccountStripMouseWheel;
        _accountTrack.MouseWheel += OnAccountStripMouseWheel;

        _standbySummaryText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 10.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typography.SetNumeralAlignment(_standbySummaryText, FontNumeralAlignment.Tabular);

        _accountFooterGrid = new Grid();
        _accountFooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _accountFooterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _accountFooterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _accountFooterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_accountTrack, 0);
        Grid.SetColumn(_accountTrack, 0);
        Grid.SetRow(_standbySummaryText, 0);
        Grid.SetColumn(_standbySummaryText, 1);
        _accountFooterGrid.Children.Add(_accountTrack);
        _accountFooterGrid.Children.Add(_standbySummaryText);

        _accountFooter = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _accountFooterGrid,
        };

        // Sample disclaimer (separate calm line above footer so attribution never truncates in ZH or EN)
        _sampleNoticeText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 2, 0),
            Visibility = Visibility.Collapsed,
        };

        // Footer with hairline divider + honest host-generated source attribution
        _footerSourceText = new TextBlock
        {
            FontFamily = uiFont,
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Child = _footerSourceText,
        };

        _root.Children.Add(_tabTrack);
        _root.Children.Add(_headerRow);
        _root.Children.Add(_modelCapsulesPanel);
        _root.Children.Add(_bodyTransition);
        _root.Children.Add(_sampleNoticeText);
        _root.Children.Add(_accountFooter);
        _root.Children.Add(_footer);

        // 内容真正超出屏幕安全高度上限时提供无滚动条平滑垂直滚动，避免硬切底栏
        // 禁用 ScrollViewer 自身焦点，避免吞掉空白区点击导致无法收回卡片
        _contentScroll = new ScrollViewer
        {
            Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            PanningMode = PanningMode.VerticalOnly,
            CanContentScroll = false,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Content = _root,
        };
        Child = _contentScroll;

        PreviewMouseWheel += OnContentMouseWheel;
        Unloaded += (_, _) =>
        {
            StopAccountScrollAnimation();
            StopContentScrollAnimation();
        };
    }

    internal double MeasureContentHeight(double width, double maxHeight = double.PositiveInfinity)
    {
        InvalidateMeasureSubtree(_root);
        _root.Measure(new Size(width, double.PositiveInfinity));
        var naturalHeight = _root.DesiredSize.Height;

        _contentScroll.InvalidateMeasure();
        InvalidateMeasure();

        if (double.IsFinite(maxHeight) && maxHeight > 0)
            return Math.Min(naturalHeight, maxHeight);
        return naturalHeight;
    }

    private static void InvalidateMeasureSubtree(DependencyObject node)
    {
        if (node is UIElement element)
            element.InvalidateMeasure();

        var count = VisualTreeHelper.GetChildrenCount(node);
        if (count > 0)
        {
            for (var i = 0; i < count; i++)
                InvalidateMeasureSubtree(VisualTreeHelper.GetChild(node, i));
        }
        else if (node is ContentControl cc && cc.Content is DependencyObject content)
        {
            InvalidateMeasureSubtree(content);
        }
        else if (node is Decorator dec && dec.Child is DependencyObject child)
        {
            InvalidateMeasureSubtree(child);
        }
        else if (node is Panel panel)
        {
            foreach (UIElement childEl in panel.Children)
                InvalidateMeasureSubtree(childEl);
        }
    }

    private void OnContentMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _contentScroll.ScrollableHeight <= 0.5) return;
        if (DeclarativeCardRenderer.IsInsideHorizontallyScrollableSegmentedControl(e.OriginalSource, this)) return;
        if (IsInsideHorizontallyScrollableAccountTrack(e.OriginalSource)) return;

        e.Handled = true;
        var currentBase = _contentScrollAnimating ? _contentScrollGoal : _contentScroll.VerticalOffset;
        var target = Math.Clamp(currentBase - e.Delta * 0.45, 0, _contentScroll.ScrollableHeight);
        ScrollContentTo(target, animate: PluginMotion.ShouldAnimate && IsVisible);
    }

    private bool IsInsideHorizontallyScrollableAccountTrack(object? originalSource)
    {
        if (_accountScroll.ScrollableWidth <= 0.5) return false;
        var current = originalSource as DependencyObject;
        while (current is not null && !ReferenceEquals(current, this))
        {
            if (ReferenceEquals(current, _accountTrack))
                return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void ScrollContentTo(double target, bool animate)
    {
        var clamped = Math.Clamp(target, 0, Math.Max(0, _contentScroll.ScrollableHeight));
        _contentScrollGoal = clamped;

        if (!animate || !PluginMotion.ShouldAnimate || !IsVisible)
        {
            StopContentScrollAnimation();
            ContentScrollOffset = clamped;
            _contentScroll.ScrollToVerticalOffset(clamped);
            return;
        }

        var from = _contentScroll.VerticalOffset;
        if (Math.Abs(from - clamped) <= 0.5)
        {
            StopContentScrollAnimation();
            ContentScrollOffset = clamped;
            _contentScroll.ScrollToVerticalOffset(clamped);
            return;
        }

        var gen = ++_contentScrollAnimGen;
        _contentScrollAnimating = true;
        var anim = new DoubleAnimation(from, clamped, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = PluginMotion.EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) =>
        {
            if (gen == _contentScrollAnimGen)
            {
                _contentScrollAnimating = false;
                _contentScroll.ScrollToVerticalOffset(clamped);
            }
        };
        ContentScrollOffset = clamped;
        BeginAnimation(ContentScrollOffsetProperty, anim);
    }

    private void StopContentScrollAnimation()
    {
        _contentScrollAnimGen++;
        _contentScrollAnimating = false;
        BeginAnimation(ContentScrollOffsetProperty, null);
    }

    private void ResetContentScrollToHome()
    {
        StopContentScrollAnimation();
        _contentScrollGoal = 0;
        ContentScrollOffset = 0;
        _contentScroll.ScrollToVerticalOffset(0);
    }

    internal void TriggerRefreshForTest()
    {
        if (_selectedId is not null && _refreshButton.Visibility == Visibility.Visible)
            _retry(_selectedId);
    }

    public bool Update(
        PluginView view,
        IReadOnlyList<PluginView> enabled,
        bool light,
        DateTimeOffset nowUtc,
        CodexMultiAccountSnapshot? parity = null,
        string? selectedAccountKey = null)
    {
        var prevSelectedId = _selectedId;
        Light = light;
        _selectedId = view.Id;

        var model = CodexQuotaModelBuilder.BuildCard(view, nowUtc, parity, selectedAccountKey);
        CurrentModel = model;

        var pluginChanged = _hasRenderedOnce
            && !string.Equals(prevSelectedId, view.Id, StringComparison.Ordinal);
        var accountSwitched = _hasRenderedOnce
            && !string.Equals(_lastViewedAccountKey, model.ViewedAccountKey, StringComparison.Ordinal)
            && (!string.IsNullOrEmpty(_lastViewedAccountKey) || !string.IsNullOrEmpty(model.ViewedAccountKey));

        var fingerprint = ComputeRenderFingerprint(view.Id, enabled, light, model);
        if (_hasRenderedOnce && !pluginChanged && !accountSwitched
            && string.Equals(fingerprint, _lastRenderFingerprint, StringComparison.Ordinal))
        {
            if (!string.Equals(_syncText.Text, model.SyncText, StringComparison.Ordinal))
                _syncText.Text = model.SyncText;
            return false;
        }

        if (pluginChanged || accountSwitched)
        {
            ResetContentScrollToHome();
            _bodyTransition.ResetImmediate();
        }

        RebuildTabs(view.Id, enabled, light);
        ApplyHeader(model, light);
        RebuildModelCapsules(model, light);
        RebuildBody(model, light);
        ApplyWarningStrip(model, light);
        RebuildTopModels(model, light);
        RebuildAccountFooter(model, light);
        ApplyFooter(model, light);

        _lastViewedAccountKey = model.ViewedAccountKey;
        _lastRenderFingerprint = fingerprint;
        _hasRenderedOnce = true;
        return true;
    }

    private static string ComputeRenderFingerprint(
        string selectedId,
        IReadOnlyList<PluginView> enabled,
        bool light,
        CodexQuotaCardModel model)
    {
        var sb = new StringBuilder(384);
        sb.Append(light ? 'L' : 'D').Append('|')
          .Append(Loc.IsZh ? 'Z' : 'E').Append('|')
          .Append(selectedId).Append('|');

        if (enabled.Count > 1)
        {
            for (var i = 0; i < enabled.Count; i++)
                sb.Append(enabled[i].Id).Append('=').Append(enabled[i].Name).Append(',');
        }
        sb.Append('|')
          .Append(model.Title).Append('|')
          .Append(model.PlanType).Append('|')
          .Append(model.IsSample ? '1' : '0')
          .Append(model.IsStandbyView ? 'S' : 'A')
          .Append(model.IsDimmed ? 'd' : 'n')
          .Append(model.CanRefresh ? 'r' : '0').Append('|')
          .Append((int)model.State).Append('|')
          .Append((int)model.OverallTone).Append('|')
          .Append(model.StatusMessage).Append('|')
          .Append(model.WarningBanner).Append('|')
          .Append(model.StandbySummaryText).Append('|')
          .Append(model.FooterText).Append('|')
          .Append(model.SampleNotice).Append('|');

        if (!model.ModelCapsules.IsDefaultOrEmpty)
        {
            for (var i = 0; i < model.ModelCapsules.Length; i++)
            {
                var c = model.ModelCapsules[i];
                sb.Append(c.IsRunning ? 'R' : 'I').Append(':').Append(c.Label).Append(',');
            }
        }
        sb.Append('|');

        if (!model.Windows.IsDefaultOrEmpty)
        {
            for (var i = 0; i < model.Windows.Length; i++)
            {
                var w = model.Windows[i];
                sb.Append(w.Key).Append(':')
                  .Append(w.Title).Append(':')
                  .Append(w.PercentText).Append(':')
                  .Append(w.CountdownText).Append(':')
                  .Append(w.ResetClockText).Append(':')
                  .Append(w.DepletionText).Append(':')
                  .Append((int)w.Tone)
                  .Append(w.IsExhausted ? 'X' : '-')
                  .Append(w.IsRecovered ? 'R' : '-')
                  .Append(w.IsMissing ? 'M' : '-')
                  .Append(w.IsReset ? 'Z' : '-')
                  .Append(';');
            }
        }
        sb.Append('|');

        if (!model.TopModels.IsDefaultOrEmpty)
        {
            for (var i = 0; i < model.TopModels.Length; i++)
            {
                var m = model.TopModels[i];
                sb.Append(m.DisplayName).Append(':')
                  .Append(m.TokensText).Append(':')
                  .Append(m.RequestsText).Append(':')
                  .Append(m.IsActive ? '1' : '0').Append(',');
            }
        }
        sb.Append('|');

        if (!model.Accounts.IsDefaultOrEmpty)
        {
            for (var i = 0; i < model.Accounts.Length; i++)
            {
                var a = model.Accounts[i];
                sb.Append(a.AccountKey).Append(':')
                  .Append(a.Label).Append(':')
                  .Append(a.IsActive ? '1' : '0')
                  .Append(a.IsSelected ? '*' : '-').Append(',');
            }
        }

        return sb.ToString();
    }

    private void RebuildTabs(string selectedId, IReadOnlyList<PluginView> enabled, bool light)
    {
        if (enabled.Count <= 1)
        {
            _tabTrack.Visibility = Visibility.Collapsed;
            return;
        }

        var items = enabled.Select(x => (x.Id, x.Name)).ToArray();
        _tabTrack.Visibility = Visibility.Visible;
        _tabTrack.SetItems(items, selectedId, light, animate: false);
    }

    private void ApplyHeader(CodexQuotaCardModel model, bool light)
    {
        _iconBox.Background = light ? LightIconBgBrush : DarkIconBgBrush;
        _iconGlyph.Foreground = model.OverallTone == CodexQuotaTone.Unknown
            ? (light ? LightMutedBrush : DarkMutedBrush)
            : ResolveToneBrush(model.OverallTone, light);

        _titleText.Text = model.Title;
        _titleText.Foreground = light ? LightPrimaryBrush : DarkPrimaryBrush;

        if (!string.IsNullOrWhiteSpace(model.PlanType))
        {
            _planBadge.Visibility = Visibility.Visible;
            _planBadge.Background = light ? LightPlanBadgeBgBrush : DarkPlanBadgeBgBrush;
            _planBadgeText.Foreground = light ? LightPlanBadgeFgBrush : DarkPlanBadgeFgBrush;
            _planBadgeText.Text = model.PlanType;
        }
        else
        {
            _planBadge.Visibility = Visibility.Collapsed;
            _planBadgeText.Text = string.Empty;
        }

        if (model.IsSample)
        {
            _headerBadge.Visibility = Visibility.Visible;
            _headerBadge.Background = light ? LightSampleBadgeBgBrush : DarkSampleBadgeBgBrush;
            _headerBadgeText.Foreground = light ? LightSampleBadgeFgBrush : DarkSampleBadgeFgBrush;
            _headerBadgeText.Text = model.IsDimmed
                ? Loc.Pick("Sample · Stale", "样例 · 已过期")
                : Loc.Pick("Sample", "样例");
        }
        else if (model.IsStandbyView)
        {
            _headerBadge.Visibility = Visibility.Visible;
            _headerBadge.Background = light ? LightStandbyBadgeBgBrush : DarkStandbyBadgeBgBrush;
            _headerBadgeText.Foreground = light ? LightStandbyBadgeFgBrush : DarkStandbyBadgeFgBrush;
            _headerBadgeText.Text = Loc.Pick("Standby", "备用账号");
        }
        else if (model.IsDimmed)
        {
            _headerBadge.Visibility = Visibility.Visible;
            _headerBadge.Background = light ? LightStaleBadgeBgBrush : DarkStaleBadgeBgBrush;
            _headerBadgeText.Foreground = light ? LightStaleBadgeFgBrush : DarkStaleBadgeFgBrush;
            _headerBadgeText.Text = Loc.Pick("Stale", "已过期");
        }
        else
        {
            _headerBadge.Visibility = Visibility.Collapsed;
            _headerBadgeText.Text = string.Empty;
        }

        _syncText.Text = model.SyncText;
        _syncText.Foreground = light ? LightMutedBrush : DarkMutedBrush;

        _refreshButton.Visibility = model.CanRefresh ? Visibility.Visible : Visibility.Collapsed;
        var refreshTip = Loc.Pick("Refresh", "立即刷新");
        _refreshButton.ToolTip = refreshTip;
        AutomationProperties.SetName(_refreshButton, refreshTip);
        ApplyRefreshButtonBrush();
    }

    private void ApplyRefreshButtonBrush()
    {
        _refreshButton.Background = _refreshHovered
            ? (Light ? LightPillHoverBgBrush : DarkPillHoverBgBrush)
            : (Light ? LightPillBgBrush : DarkPillBgBrush);
        _refreshButton.BorderBrush = Light ? LightPillBorderBrush : DarkPillBorderBrush;
        _refreshGlyph.Foreground = Light ? LightPillFgBrush : DarkPillFgBrush;
    }

    private void RebuildBody(CodexQuotaCardModel model, bool light)
    {
        _poolGrid.Children.Clear();
        _statePanelStack.Children.Clear();

        var hasWindows = model.Windows.Length > 0 && model.Windows.Any(w => !w.IsMissing);
        if (!hasWindows)
        {
            _poolGrid.Visibility = Visibility.Collapsed;
            BuildStatePanel(model, light);
            _statePanel.Visibility = Visibility.Visible;
            return;
        }

        _statePanel.Visibility = Visibility.Collapsed;
        _poolGrid.Opacity = model.IsDimmed ? 0.62 : 1.0;

        var cols = model.Windows.Length <= 1 ? 1 : 2;
        _poolGrid.Columns = cols;
        _poolGrid.Rows = (model.Windows.Length + cols - 1) / cols;

        var reserveResetRow = model.Windows.Any(w => !string.IsNullOrEmpty(w.ResetClockText));
        var reserveEtaRow = model.Windows.Any(w => !string.IsNullOrEmpty(w.DepletionText));

        foreach (var window in model.Windows)
        {
            _poolGrid.Children.Add(BuildPoolCard(window, light, reserveResetRow, reserveEtaRow));
        }

        _poolGrid.Visibility = Visibility.Visible;
    }

    private Border BuildPoolCard(
        CodexQuotaWindowModel window,
        bool light,
        bool reserveResetRow,
        bool reserveEtaRow)
    {
        var uiFont = IslandWindow.ResolveUiFont();
        var toneBrush = ResolveToneBrush(window.Tone, light);
        var stack = new StackPanel();

        // Row 1: status dot + window label + optional state badge (Exhausted / Recovered)
        var topHeader = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = toneBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        Grid.SetColumn(dot, 0);
        topHeader.Children.Add(dot);

        var title = new TextBlock
        {
            Text = window.Title,
            FontFamily = uiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = light ? LightPoolTitleBrush : DarkPoolTitleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);
        topHeader.Children.Add(title);

        if (window.IsExhausted)
        {
            var pill = BuildMiniPill(
                Loc.Pick("Used up", "已用完"),
                light ? LightCriticalBadgeBgBrush : DarkCriticalBadgeBgBrush,
                light ? LightCriticalBadgeFgBrush : DarkCriticalBadgeFgBrush,
                uiFont);
            Grid.SetColumn(pill, 2);
            topHeader.Children.Add(pill);
        }
        else if (window.IsRecovered)
        {
            var pill = BuildMiniPill(
                Loc.Pick("Recovered", "已恢复"),
                light ? LightRecoveredBadgeBgBrush : DarkRecoveredBadgeBgBrush,
                light ? LightRecoveredBadgeFgBrush : DarkRecoveredBadgeFgBrush,
                uiFont);
            Grid.SetColumn(pill, 2);
            topHeader.Children.Add(pill);
        }

        stack.Children.Add(topHeader);

        // Row 2: big crisp remaining % + right-aligned live countdown
        var metricRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        metricRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metricRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pctText = new TextBlock
        {
            Text = window.PercentText,
            FontFamily = uiFont,
            FontSize = window.IsMissing ? 14 : 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = window.IsMissing ? (light ? LightMutedBrush : DarkMutedBrush) : toneBrush,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(pctText, 0);
        metricRow.Children.Add(pctText);

        if (!string.IsNullOrEmpty(window.CountdownText))
        {
            var cdText = new TextBlock
            {
                Text = window.CountdownText,
                FontFamily = uiFont,
                FontSize = 11,
                Foreground = window.IsReset
                    ? (light ? LightReadyBrush : DarkReadyBrush)
                    : (light ? LightMutedBrush : DarkMutedBrush),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6, 0, 0, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Typography.SetNumeralAlignment(cdText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(cdText, 1);
            metricRow.Children.Add(cdText);
        }

        stack.Children.Add(metricRow);

        // Row 3: slim rounded progress bar (dual Star columns for exact first-frame proportion)
        var fraction = window.IsMissing ? 0.0 : Math.Clamp((window.RemainingPercent ?? 0.0) / 100.0, 0.0, 1.0);
        var trackGrid = new Grid();
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - fraction, GridUnitType.Star) });

        if (!window.IsMissing && fraction > 0.0001)
        {
            var fill = new Border
            {
                CornerRadius = new CornerRadius(2),
                Background = toneBrush,
            };
            Grid.SetColumn(fill, 0);
            trackGrid.Children.Add(fill);
        }

        stack.Children.Add(new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = light ? LightTrackBrush : DarkTrackBrush,
            ClipToBounds = true,
            Child = trackGrid,
        });

        // Row 4: exact local reset clock (with equal-height spacer when only neighbor shows reset)
        if (!string.IsNullOrEmpty(window.ResetClockText))
        {
            var resetRow = new Grid { Height = 15, Margin = new Thickness(0, 6, 0, 0) };
            resetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var resetLabel = new TextBlock
            {
                Text = Loc.Island.AgyResetLabel,
                FontFamily = uiFont,
                FontSize = 10,
                Foreground = light ? LightResetLabelBrush : DarkResetLabelBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(resetLabel, 0);
            resetRow.Children.Add(resetLabel);

            var resetTime = new TextBlock
            {
                Text = window.ResetClockText,
                FontFamily = uiFont,
                FontSize = 10.5,
                Foreground = light ? LightResetTimeBrush : DarkResetTimeBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Typography.SetNumeralAlignment(resetTime, FontNumeralAlignment.Tabular);
            Grid.SetColumn(resetTime, 1);
            resetRow.Children.Add(resetTime);

            stack.Children.Add(resetRow);
        }
        else if (reserveResetRow)
        {
            stack.Children.Add(new Border { Height = 15, Margin = new Thickness(0, 6, 0, 0) });
        }

        // Row 5: optional burn-rate / estimated depletion line
        if (!string.IsNullOrEmpty(window.DepletionText))
        {
            var etaText = new TextBlock
            {
                Text = window.DepletionText,
                FontFamily = uiFont,
                FontSize = 10,
                Foreground = light ? LightDrainEtaBrush : DarkDrainEtaBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 14,
                Margin = new Thickness(0, 2.5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Typography.SetNumeralAlignment(etaText, FontNumeralAlignment.Tabular);
            stack.Children.Add(etaText);
        }
        else if (reserveEtaRow)
        {
            stack.Children.Add(new Border { Height = 14, Margin = new Thickness(0, 2.5, 0, 0) });
        }

        return new Border
        {
            Background = light ? LightCardSurfaceBrush : DarkCardSurfaceBrush,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(4, 0, 4, 0),
            Child = stack,
        };
    }

    private static Border BuildMiniPill(string text, Brush bg, Brush fg, FontFamily font) => new()
    {
        Background = bg,
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(5.5, 1, 5.5, 1.5),
        Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontFamily = font,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private void BuildStatePanel(CodexQuotaCardModel model, bool light)
    {
        var uiFont = IslandWindow.ResolveUiFont();
        var iconFont = IslandWindow.ResolveIconFont();
        _statePanel.Background = light ? LightCardSurfaceBrush : DarkCardSurfaceBrush;

        var glyph = model.State switch
        {
            CodexQuotaStateKind.Connecting => "\uE895",
            CodexQuotaStateKind.LoginRequired => "\uE77B",
            CodexQuotaStateKind.MissingClient => "\uE7BA",
            CodexQuotaStateKind.Paused or CodexQuotaStateKind.Error => "\uE783",
            CodexQuotaStateKind.Expired => "\uE823",
            _ => "\uE946",
        };
        var accentBrush = model.OverallTone == CodexQuotaTone.Unknown
            ? (light ? LightMutedBrush : DarkMutedBrush)
            : ResolveToneBrush(model.OverallTone, light);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = iconFont,
            FontSize = 14,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        row.Children.Add(new TextBlock
        {
            Text = model.StatusMessage ?? Loc.Pick("No quota data available", "暂无额度数据"),
            FontFamily = uiFont,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = light ? LightPoolTitleBrush : DarkPoolTitleBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _statePanelStack.Children.Add(row);

        var detail = model.State switch
        {
            CodexQuotaStateKind.Missing when !model.IsSample => Loc.Pick(
                "Remaining quota values were omitted by Codex and are not shown as 0%.",
                "未返回剩余百分比，不会按 0% 显示。"),
            CodexQuotaStateKind.Expired => Loc.Pick(
                "Refresh to fetch the latest remaining quota.",
                "点击刷新获取最新剩余额度。"),
            CodexQuotaStateKind.LoginRequired => Loc.Pick(
                "Quota updates automatically after signing in.",
                "登录完成后将自动更新剩余额度。"),
            _ => null,
        };
        if (detail is not null)
        {
            _statePanelStack.Children.Add(new TextBlock
            {
                Text = detail,
                FontFamily = uiFont,
                FontSize = 11,
                Foreground = light ? LightMutedBrush : DarkMutedBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0),
            });
        }

        if (model.CanRefresh && model.State is CodexQuotaStateKind.Expired or CodexQuotaStateKind.Error or CodexQuotaStateKind.Paused or CodexQuotaStateKind.MissingClient)
        {
            var actionText = model.State is CodexQuotaStateKind.Paused or CodexQuotaStateKind.MissingClient
                ? Loc.Pick("Reconnect", "重新连接")
                : Loc.Pick("Refresh now", "立即刷新");
            var pill = BuildInlineActionPill(actionText, light, uiFont);
            pill.Margin = new Thickness(0, 10, 0, 0);
            pill.HorizontalAlignment = HorizontalAlignment.Center;
            _statePanelStack.Children.Add(pill);
        }
    }

    private Border BuildInlineActionPill(string text, bool light, FontFamily uiFont)
    {
        var restBg = light ? LightPillBgBrush : DarkPillBgBrush;
        var hoverBg = light ? LightPillHoverBgBrush : DarkPillHoverBgBrush;
        var border = new Border
        {
            Background = restBg,
            BorderBrush = light ? LightPillBorderBrush : DarkPillBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(12, 4, 12, 4.5),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = uiFont,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = light ? LightPillFgBrush : DarkPillFgBrush,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        border.MouseEnter += (_, _) => border.Background = hoverBg;
        border.MouseLeave += (_, _) => border.Background = restBg;
        border.MouseLeftButtonDown += (_, e) => e.Handled = true;
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_selectedId is not null) _retry(_selectedId);
        };
        return border;
    }

    private void ApplyWarningStrip(CodexQuotaCardModel model, bool light)
    {
        if (string.IsNullOrWhiteSpace(model.WarningBanner))
        {
            _warningStrip.Visibility = Visibility.Collapsed;
            _warningText.Text = string.Empty;
            return;
        }

        _warningStrip.Background = light ? LightWarningStripBgBrush : DarkWarningStripBgBrush;
        _warningStrip.BorderBrush = light ? LightWarningStripBorderBrush : DarkWarningStripBorderBrush;
        _warningDot.Background = light ? LightToneWarningBrush : DarkToneWarningBrush;
        _warningText.Foreground = light ? LightPoolTitleBrush : DarkPoolTitleBrush;
        _warningText.Text = model.WarningBanner;
        _warningStrip.Visibility = Visibility.Visible;
    }

    private void RebuildModelCapsules(CodexQuotaCardModel model, bool light)
    {
        _modelCapsulesPanel.Children.Clear();

        if (model.ModelCapsules.IsDefaultOrEmpty)
        {
            _modelCapsulesPanel.Visibility = Visibility.Collapsed;
            _headerRow.Margin = new Thickness(0, 0, 0, 10);
            return;
        }

        var uiFont = IslandWindow.ResolveUiFont();
        foreach (var capsule in model.ModelCapsules)
        {
            _modelCapsulesPanel.Children.Add(capsule.IsRunning
                ? BuildRunningModelCapsule(uiFont, capsule.Label, light)
                : BuildIdleModelCapsule(uiFont, capsule.Label, light));
        }

        _headerRow.Margin = new Thickness(0, 0, 0, 2);
        _modelCapsulesPanel.Visibility = Visibility.Visible;
    }

    private static Border BuildRunningModelCapsule(FontFamily uiFont, string label, bool light)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = light ? LightEmeraldDotBrush : DarkEmeraldDotBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5.5, 0),
        };
        Grid.SetColumn(dot, 0);
        content.Children.Add(dot);

        var text = new TextBlock
        {
            Text = label,
            FontFamily = uiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = light ? LightRunningCapsuleFgBrush : DarkRunningCapsuleFgBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);

        return new Border
        {
            Tag = label,
            Background = light ? LightRunningCapsuleBgBrush : DarkRunningCapsuleBgBrush,
            BorderBrush = light ? LightRunningCapsuleBorderBrush : DarkRunningCapsuleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2, 8, 2.5),
            Margin = new Thickness(0, 0, 6, 4),
            MaxWidth = 394,
            Child = content,
        };
    }

    private static Border BuildIdleModelCapsule(FontFamily uiFont, string label, bool light)
    {
        var text = new TextBlock
        {
            Text = label,
            FontFamily = uiFont,
            FontSize = 11,
            Foreground = light ? LightIdleCapsuleFgBrush : DarkIdleCapsuleFgBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);

        return new Border
        {
            Tag = label,
            Background = light ? LightIdleCapsuleBgBrush : DarkIdleCapsuleBgBrush,
            BorderBrush = light ? LightIdleCapsuleBorderBrush : DarkIdleCapsuleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2, 7, 2.5),
            Margin = new Thickness(0, 0, 6, 4),
            MaxWidth = 394,
            Child = text,
        };
    }

    private void RebuildTopModels(CodexQuotaCardModel model, bool light)
    {
        _topModelsRows.Children.Clear();

        if (model.IsStandbyView || model.TopModels.IsDefaultOrEmpty)
        {
            _topModelsSection.Visibility = Visibility.Collapsed;
            return;
        }

        _topModelsTitle.Text = Loc.Island.AgyModelUsage7d;
        _topModelsTitle.Foreground = light ? LightMutedBrush : DarkMutedBrush;

        var uiFont = IslandWindow.ResolveUiFont();
        foreach (var item in model.TopModels)
        {
            _topModelsRows.Children.Add(BuildTopModelRow(item, light, uiFont));
        }

        _topModelsSection.Visibility = Visibility.Visible;
    }

    private static UIElement BuildTopModelRow(CodexTopModelItem item, bool light, FontFamily uiFont)
    {
        var row = new Grid
        {
            Height = 20,
            Margin = new Thickness(2, 0, 2, 0),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            Background = item.IsActive
                ? (light ? LightEmeraldDotBrush : DarkEmeraldDotBrush)
                : (light ? LightEmeraldMutedDotBrush : DarkEmeraldMutedDotBrush),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        };
        Grid.SetColumn(dot, 0);
        row.Children.Add(dot);

        var nameGroup = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        nameGroup.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameGroup.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = item.DisplayName,
            FontFamily = uiFont,
            FontSize = 11.5,
            Foreground = light ? LightModelNameBrush : DarkModelNameBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(nameText, 0);
        nameGroup.Children.Add(nameText);

        if (item.IsActive)
        {
            var badge = new Border
            {
                Background = light ? LightActiveTagBgBrush : DarkActiveTagBgBrush,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0.5, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = Loc.Island.AgyActive,
                    FontFamily = uiFont,
                    FontSize = 9.5,
                    Foreground = light ? LightActiveTagFgBrush : DarkActiveTagFgBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(badge, 1);
            nameGroup.Children.Add(badge);
        }

        Grid.SetColumn(nameGroup, 1);
        row.Children.Add(nameGroup);

        var statsStr = string.IsNullOrEmpty(item.RequestsText)
            ? item.TokensText
            : $"{item.TokensText} · {item.RequestsText}";
        var statsText = new TextBlock
        {
            Text = statsStr,
            FontFamily = uiFont,
            FontSize = 11,
            Foreground = light ? LightModelStatsBrush : DarkModelStatsBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        Typography.SetNumeralAlignment(statsText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(statsText, 2);
        row.Children.Add(statsText);

        return row;
    }

    private void RebuildAccountFooter(CodexQuotaCardModel model, bool light)
    {
        if (model.Accounts.IsDefaultOrEmpty || model.Accounts.Length < 2)
        {
            _lastAccountFooterSignature = string.Empty;
            _accountSegments.Children.Clear();
            _accountSegmentRefs.Clear();
            _standbySummaryText.Text = string.Empty;
            _accountFooter.Visibility = Visibility.Collapsed;
            IsAccountFooterStackedForTest = false;
            StopAccountScrollAnimation();
            AccountScrollOffset = 0;
            _accountScroll.ScrollToHorizontalOffset(0);
            _accountScroll.OpacityMask = null;
            _accountMaskKey = default;
            return;
        }

        _accountFooter.BorderBrush = light ? LightFooterBorderBrush : DarkFooterBorderBrush;
        _accountTrack.Background = light ? LightTrackOuterBgBrush : DarkTrackOuterBgBrush;
        _accountTrack.BorderBrush = light ? LightTrackOuterBorderBrush : DarkTrackOuterBorderBrush;
        _standbySummaryText.Foreground = light ? LightMutedBrush : DarkMutedBrush;
        _standbySummaryText.Text = model.StandbySummaryText ?? string.Empty;

        var sig = BuildAccountSegmentsSignature(model, light);
        if (!string.Equals(sig, _lastAccountFooterSignature, StringComparison.Ordinal))
        {
            _lastAccountFooterSignature = sig;
            _accountSegments.Children.Clear();
            _accountSegmentRefs.Clear();

            var uiFont = IslandWindow.ResolveUiFont();
            Border? selectedBorder = null;
            foreach (var acct in model.Accounts)
            {
                var segment = BuildAccountSegment(uiFont, acct, light);
                _accountSegments.Children.Add(segment);
                _accountSegmentRefs.Add((acct.AccountKey, segment));
                if (acct.IsSelected) selectedBorder = segment;
            }

            if (selectedBorder is not null && IsLoaded)
            {
                var captured = selectedBorder;
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
                {
                    EnsureAccountSegmentVisible(captured, animate: PluginMotion.ShouldAnimate && IsVisible);
                    UpdateAccountScrollEdgeFade();
                });
            }
        }

        ApplyAccountFooterLayout();
        _accountFooter.Visibility = Visibility.Visible;
        UpdateAccountScrollEdgeFade();
    }

    private void ApplyAccountFooterLayout()
    {
        const double footerAvailableW = 400.0;
        const double inlineGap = 10.0;

        _accountSegments.InvalidateMeasure();
        _accountSegments.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // BorderThickness (1+1) + Padding (2+2) = 6px
        var trackNaturalW = Math.Ceiling(_accountSegments.DesiredSize.Width) + 6.0;

        var hasSummary = !string.IsNullOrWhiteSpace(_standbySummaryText.Text);
        double summaryNaturalW = 0;
        if (hasSummary)
        {
            _standbySummaryText.MaxWidth = double.PositiveInfinity;
            _standbySummaryText.InvalidateMeasure();
            _standbySummaryText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            summaryNaturalW = Math.Ceiling(_standbySummaryText.DesiredSize.Width);
        }

        var stacked = hasSummary && (trackNaturalW + inlineGap + summaryNaturalW > footerAvailableW - 0.5);
        IsAccountFooterStackedForTest = stacked;

        Grid.SetRow(_accountTrack, 0);
        Grid.SetColumn(_accountTrack, 0);
        Grid.SetColumnSpan(_accountTrack, !hasSummary || stacked ? 2 : 1);
        _accountTrack.MaxWidth = footerAvailableW;

        if (!hasSummary)
        {
            _standbySummaryText.Visibility = Visibility.Collapsed;
            return;
        }

        _standbySummaryText.Visibility = Visibility.Visible;
        if (stacked)
        {
            Grid.SetRow(_standbySummaryText, 1);
            Grid.SetColumn(_standbySummaryText, 0);
            Grid.SetColumnSpan(_standbySummaryText, 2);
            _standbySummaryText.HorizontalAlignment = HorizontalAlignment.Left;
            _standbySummaryText.Margin = new Thickness(2, 5, 0, 0);
            _standbySummaryText.MaxWidth = footerAvailableW - 4.0;
        }
        else
        {
            Grid.SetRow(_standbySummaryText, 0);
            Grid.SetColumn(_standbySummaryText, 1);
            Grid.SetColumnSpan(_standbySummaryText, 1);
            _standbySummaryText.HorizontalAlignment = HorizontalAlignment.Right;
            _standbySummaryText.Margin = new Thickness(inlineGap, 0, 0, 0);
            _standbySummaryText.MaxWidth = double.PositiveInfinity;
        }
    }

    private void UpdateAccountScrollEdgeFade()
    {
        var scrollable = _accountScroll.ScrollableWidth;
        var viewport = _accountScroll.ViewportWidth;
        if (scrollable <= 0.5 || viewport <= 1.0)
        {
            if (_accountScroll.HorizontalOffset > 0.5 || _accountScrollAnimating)
            {
                StopAccountScrollAnimation();
                AccountScrollOffset = 0;
                _accountScroll.ScrollToHorizontalOffset(0);
            }
            if (_accountScroll.OpacityMask is not null)
                _accountScroll.OpacityMask = null;
            _accountMaskKey = default;
            return;
        }

        var offset = _accountScroll.HorizontalOffset;
        var fadeLeft = offset > 0.5;
        var fadeRight = offset < scrollable - 0.5;
        if (!fadeLeft && !fadeRight)
        {
            if (_accountScroll.OpacityMask is not null)
                _accountScroll.OpacityMask = null;
            _accountMaskKey = default;
            return;
        }

        var widthBucket = Math.Max(24, (int)Math.Round(viewport / 4.0) * 4);
        var nextKey = (fadeLeft, fadeRight, widthBucket);
        if (_accountMaskKey == nextKey && _accountScroll.OpacityMask is not null)
            return;

        _accountMaskKey = nextKey;
        var fadePx = Math.Min(16.0, widthBucket * 0.12);
        var frac = Math.Clamp(fadePx / widthBucket, 0.02, 0.25);

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };

        if (fadeLeft)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0));
            brush.GradientStops.Add(new GradientStop(Colors.Black, frac));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Colors.Black, 0.0));
        }

        if (fadeRight)
        {
            brush.GradientStops.Add(new GradientStop(Colors.Black, 1.0 - frac));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Colors.Black, 1.0));
        }

        brush.Freeze();
        _accountScroll.OpacityMask = brush;
    }

    private static string BuildAccountSegmentsSignature(CodexQuotaCardModel model, bool light)
    {
        var sb = new StringBuilder(model.Accounts.Length * 24);
        sb.Append(light ? 'L' : 'D').Append('#');
        foreach (var acct in model.Accounts)
        {
            sb.Append(acct.AccountKey).Append(':')
              .Append(acct.Label).Append(':')
              .Append(acct.IsActive ? '1' : '0')
              .Append(acct.IsSelected ? '*' : '-')
              .Append('|');
        }
        return sb.ToString();
    }

    private Border BuildAccountSegment(FontFamily uiFont, CodexAccountTabModel acct, bool light)
    {
        var selectedBg = light ? LightSegmentSelectedBgBrush : DarkSegmentSelectedBgBrush;
        var selectedBorder = light ? LightSegmentSelectedBorderBrush : DarkSegmentSelectedBorderBrush;
        var selectedFg = light ? LightSegmentSelectedFgBrush : DarkSegmentSelectedFgBrush;
        var unselectedFg = light ? LightSegmentUnselectedFgBrush : DarkSegmentUnselectedFgBrush;
        var hoverBg = light ? LightSegmentHoverBgBrush : DarkSegmentHoverBgBrush;

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (acct.IsActive)
        {
            content.Children.Add(new Border
            {
                Width = 4.5,
                Height = 4.5,
                CornerRadius = new CornerRadius(2.25),
                Background = light ? LightToneOkBrush : DarkAccountLiveDotBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4.5, 0),
            });
        }

        var labelText = new TextBlock
        {
            Text = acct.Label,
            FontFamily = uiFont,
            FontSize = 10.5,
            FontWeight = acct.IsSelected ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = acct.IsSelected ? selectedFg : unselectedFg,
            MaxWidth = 76,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(labelText, FontNumeralAlignment.Tabular);
        content.Children.Add(labelText);

        var segment = new Border
        {
            Tag = acct.AccountKey,
            Background = acct.IsSelected ? selectedBg : Brushes.Transparent,
            BorderBrush = acct.IsSelected ? selectedBorder : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7.5, 2.5, 7.5, 2.5),
            Cursor = Cursors.Hand,
            Child = content,
        };
        AutomationProperties.SetName(segment, acct.Label);

        if (!acct.IsSelected)
        {
            segment.MouseEnter += (_, _) => segment.Background = hoverBg;
            segment.MouseLeave += (_, _) => segment.Background = Brushes.Transparent;
        }

        var capturedKey = acct.AccountKey;
        segment.MouseLeftButtonDown += (_, e) => e.Handled = true;
        segment.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _selectAccount?.Invoke(capturedKey);
        };

        return segment;
    }

    private void OnAccountStripMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _accountScroll.ScrollableWidth <= 0.5) return;
        e.Handled = true;
        var currentBase = _accountScrollAnimating ? _accountScrollGoal : _accountScroll.HorizontalOffset;
        var target = Math.Clamp(currentBase - e.Delta * 0.45, 0, _accountScroll.ScrollableWidth);
        ScrollAccountStripTo(target, animate: PluginMotion.ShouldAnimate && IsVisible);
    }

    private void EnsureAccountSegmentVisible(Border segment, bool animate)
    {
        var scrollable = _accountScroll.ScrollableWidth;
        var viewport = _accountScroll.ViewportWidth;
        if (scrollable <= 0.5)
        {
            if (_accountScroll.HorizontalOffset > 0.5 || _accountScrollAnimating)
                ScrollAccountStripTo(0, animate: false);
            return;
        }
        if (viewport <= 0 || segment.ActualWidth <= 0)
            return;

        var origin = segment.TranslatePoint(new Point(0, 0), _accountSegments);
        if (!double.IsFinite(origin.X)) return;

        var segLeft = origin.X;
        var segRight = segLeft + segment.ActualWidth;
        var currentOffset = _accountScrollAnimating ? _accountScrollGoal : _accountScroll.HorizontalOffset;
        var edgePad = Math.Min(6.0, Math.Max(0, (viewport - segment.ActualWidth) * 0.2));
        var desired = currentOffset;

        if (segLeft < currentOffset + edgePad)
            desired = Math.Max(0, segLeft - edgePad);
        else if (segRight > currentOffset + viewport - edgePad)
            desired = Math.Min(scrollable, segRight + edgePad - viewport);

        if (Math.Abs(desired - currentOffset) > 0.5)
            ScrollAccountStripTo(desired, animate);
    }

    private void ScrollAccountStripTo(double target, bool animate)
    {
        var clamped = Math.Clamp(target, 0, Math.Max(0, _accountScroll.ScrollableWidth));
        _accountScrollGoal = clamped;

        if (!animate || !PluginMotion.ShouldAnimate || !IsVisible)
        {
            StopAccountScrollAnimation();
            AccountScrollOffset = clamped;
            _accountScroll.ScrollToHorizontalOffset(clamped);
            return;
        }

        var from = _accountScroll.HorizontalOffset;
        if (Math.Abs(from - clamped) <= 0.5)
        {
            StopAccountScrollAnimation();
            AccountScrollOffset = clamped;
            _accountScroll.ScrollToHorizontalOffset(clamped);
            return;
        }

        var gen = ++_accountScrollAnimGen;
        _accountScrollAnimating = true;
        var anim = new DoubleAnimation(from, clamped, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = PluginMotion.EaseOut,
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) =>
        {
            if (gen == _accountScrollAnimGen)
            {
                _accountScrollAnimating = false;
                _accountScroll.ScrollToHorizontalOffset(clamped);
            }
        };
        AccountScrollOffset = clamped;
        BeginAnimation(AccountScrollOffsetProperty, anim);
    }

    private void StopAccountScrollAnimation()
    {
        _accountScrollAnimGen++;
        _accountScrollAnimating = false;
        BeginAnimation(AccountScrollOffsetProperty, null);
    }

    private void ApplyFooter(CodexQuotaCardModel model, bool light)
    {
        var hasAccountFooter = _accountFooter.Visibility == Visibility.Visible;
        _footer.BorderBrush = light ? LightFooterBorderBrush : DarkFooterBorderBrush;
        _footer.BorderThickness = hasAccountFooter ? new Thickness(0) : new Thickness(0, 1, 0, 0);
        _footer.Margin = hasAccountFooter ? new Thickness(0, 5, 0, 0) : new Thickness(0, 10, 0, 0);
        _footer.Padding = hasAccountFooter ? new Thickness(0) : new Thickness(0, 8, 0, 0);
        _footerSourceText.Foreground = light ? LightMutedBrush : DarkMutedBrush;
        _footerSourceText.Text = model.FooterText;

        if (!string.IsNullOrWhiteSpace(model.SampleNotice))
        {
            _sampleNoticeText.Foreground = light ? LightMutedBrush : DarkMutedBrush;
            _sampleNoticeText.Text = model.SampleNotice;
            _sampleNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            _sampleNoticeText.Visibility = Visibility.Collapsed;
            _sampleNoticeText.Text = string.Empty;
        }
    }
}
