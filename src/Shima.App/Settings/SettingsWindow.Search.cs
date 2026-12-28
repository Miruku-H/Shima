using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Settings;

public partial class SettingsWindow
{
    private static readonly Brush SearchCardBgBrush = CreateFrozenBrush(0xFF, 0xFA, 0xF9, 0xF5);
    private static readonly Brush SearchCardBorderBrush = CreateFrozenBrush(0xFF, 0xE5, 0xE2, 0xD6);
    private static readonly Brush SearchCardHoverBgBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SearchCardHoverBorderBrush = CreateFrozenBrush(0xFF, 0xC2, 0xBD, 0xB0);
    private static readonly Brush SearchCardSelectedBgBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Brush SearchCardSelectedBorderBrush = CreateFrozenBrush(0xFF, 0x14, 0x14, 0x13);
    private static readonly Brush SearchTitleBrush = CreateFrozenBrush(0xFF, 0x14, 0x14, 0x13);
    private static readonly Brush SearchDescBrush = CreateFrozenBrush(0xFF, 0x69, 0x67, 0x5F);
    private static readonly Brush SearchPathBgBrush = CreateFrozenBrush(0xFF, 0xEE, 0xEC, 0xE2);
    private static readonly Brush SearchPathBorderBrush = CreateFrozenBrush(0xFF, 0xE2, 0xDF, 0xD2);
    private static readonly Brush SearchPathFgBrush = CreateFrozenBrush(0xFF, 0x5E, 0x5D, 0x59);
    private static readonly Brush SearchHighlightFillBrush = CreateFrozenBrush(0x22, 0xD9, 0x77, 0x06);
    private static readonly Brush SearchHighlightStrokeBrush = CreateFrozenBrush(0xC0, 0xD9, 0x77, 0x06);
    private static readonly Pen SearchHighlightPen = CreateFrozenPen(SearchHighlightStrokeBrush, 1.5);
    private static readonly Brush SearchAccentGradientBrush = CreateFrozenAccentGradient();

    private sealed record SearchCardRefs(
        Button Button,
        Border Shell,
        Border AccentBar,
        TextBlock TitleText,
        TextBlock? DescText,
        Border PathBadge,
        TextBlock PathText);

    private bool _isSearchActive;
    private bool _suppressSearchTextChanged;
    private IReadOnlyList<SettingsSearchHit> _searchHits = [];
    private readonly List<SearchCardRefs> _searchCards = [];
    private int _selectedSearchIndex = -1;

    private AdornerLayer? _activeHighlightLayer;
    private SearchTargetHighlightAdorner? _activeHighlightAdorner;
    private DispatcherTimer? _highlightCleanupTimer;

    private static Brush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static Brush CreateFrozenAccentGradient()
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromRgb(0xF7, 0xAB, 0x56), 0.0),
                new(Color.FromRgb(0xF0, 0x5B, 0x78), 0.56),
                new(Color.FromRgb(0x47, 0x9B, 0x92), 1.0),
            },
            new Point(0, 0),
            new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    // ---- 自动化测试辅助接口 ----

    internal void SetSearchQueryForTest(string query)
    {
        if (_isClosed) return;
        var text = query ?? string.Empty;
        _suppressSearchTextChanged = true;
        try
        {
            SettingsSearchBox.Text = text;
        }
        finally
        {
            _suppressSearchTextChanged = false;
        }

        UpdateSearchChromeVisibility();
        RunSearchQuery(text);
    }

    internal int SearchResultCountForTest => _searchHits.Count;

    internal IReadOnlyList<string> GetSearchResultIdsForTest()
    {
        var ids = new string[_searchHits.Count];
        for (var i = 0; i < _searchHits.Count; i++)
            ids[i] = _searchHits[i].Entry.Id;
        return ids;
    }

    internal bool ActivateSearchResultForTest(int index)
    {
        if (_isClosed || index < 0 || index >= _searchHits.Count)
            return false;

        ActivateSearchHit(_searchHits[index]);
        return true;
    }

    internal bool IsSearchOverlayVisibleForTest => SearchResultsOverlay.Visibility == Visibility.Visible;

    // ---- 初始化与事件接线 ----

    private void WireUpSearch()
    {
        SettingsSearchShell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject dep && IsDescendantOf(dep, SettingsSearchClearButton))
                return;
            if (!SettingsSearchBox.IsKeyboardFocusWithin)
            {
                SettingsSearchBox.Focus();
                SettingsSearchBox.CaretIndex = SettingsSearchBox.Text.Length;
            }
        };

        SettingsSearchBox.TextChanged += (_, _) =>
        {
            if (_suppressSearchTextChanged || _isClosed) return;
            UpdateSearchChromeVisibility();
            RunSearchQuery(SettingsSearchBox.Text);
        };

        SettingsSearchBox.GotKeyboardFocus += (_, _) => UpdateSearchChromeVisibility();
        SettingsSearchBox.LostKeyboardFocus += (_, _) => UpdateSearchChromeVisibility();
        SettingsSearchBox.PreviewKeyDown += OnSearchBoxPreviewKeyDown;

        SettingsSearchClearButton.Click += (_, _) => ClearSearch(restoreFocus: true);

        UpdateSearchChromeVisibility();
    }

    private void DisposeSearch()
    {
        ClearSearchHighlight();
        if (_highlightCleanupTimer is not null)
        {
            _highlightCleanupTimer.Stop();
            _highlightCleanupTimer = null;
        }
    }

    private void ApplySearchLocalization()
    {
        if (_isClosed) return;

        var fullPlaceholder = Loc.Settings.SearchPlaceholder;
        SettingsSearchPlaceholder.Text = FormatCompactSearchPlaceholder(fullPlaceholder);
        SettingsSearchShortcutText.Text = Loc.Settings.SearchShortcutHint;

        SettingsSearchShell.ToolTip = Loc.Settings.SearchTooltip;
        SettingsSearchBox.ToolTip = Loc.Settings.SearchTooltip;
        AutomationProperties.SetName(SettingsSearchBox, fullPlaceholder);
        AutomationProperties.SetHelpText(SettingsSearchBox, Loc.Settings.SearchTooltip);

        SettingsSearchClearButton.ToolTip = Loc.Settings.SearchClearTooltip;
        AutomationProperties.SetName(SettingsSearchClearButton, Loc.Settings.SearchClearTooltip);

        SearchEmptyTitleText.Text = Loc.Settings.SearchEmptyTitle;
        SearchEmptyHintText.Text = Loc.Settings.SearchEmptyHint;

        if (_isSearchActive)
            RunSearchQuery(SettingsSearchBox.Text);
    }

    private static string FormatCompactSearchPlaceholder(string placeholder)
    {
        const string suffix = "(Ctrl+K)";
        var idx = placeholder.IndexOf(suffix, StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? placeholder[..idx].TrimEnd() : placeholder;
    }

    private void RefreshSearchVisualsForThemeChange()
    {
        if (_isClosed) return;
        if (_isSearchActive)
            RenderSearchResults();
    }

    private void FocusSettingsSearchBox()
    {
        if (_isClosed) return;
        CloseHelp();
        SettingsSearchBox.Focus();
        SettingsSearchBox.SelectAll();
        UpdateSearchChromeVisibility();
    }

    private void UpdateSearchChromeVisibility()
    {
        var hasText = !string.IsNullOrEmpty(SettingsSearchBox.Text);
        var focused = SettingsSearchBox.IsKeyboardFocusWithin;
        SettingsSearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        SettingsSearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        SettingsSearchShortcutPill.Visibility = !hasText && !focused ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryClearSearchOnEscape()
    {
        if (!_isSearchActive && string.IsNullOrWhiteSpace(SettingsSearchBox.Text))
            return false;

        var wasInSearchBox = SettingsSearchBox.IsKeyboardFocusWithin;
        ClearSearch(restoreFocus: wasInSearchBox);
        if (!wasInSearchBox && IsLoaded)
            _navButtons[_activeTab].Focus();
        return true;
    }

    private void ClearSearch(bool restoreFocus)
    {
        if (_isClosed) return;
        ClearSearchQuietly();

        var (title, subtitle) = Loc.Settings.PageMeta(_activeTab);
        PageEyebrowText.Text = GetPageEyebrow(_activeTab);
        PageTitle.Text = title;
        PageSubtitle.Text = subtitle;
        UpdateResetButton();

        if (restoreFocus && IsLoaded)
            SettingsSearchBox.Focus();
    }

    private void ClearSearchQuietly()
    {
        _isSearchActive = false;
        _searchHits = [];
        _selectedSearchIndex = -1;
        _searchCards.Clear();
        SearchResultsList.Children.Clear();
        SearchEmptyStateCard.Visibility = Visibility.Collapsed;
        SearchResultsOverlay.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrEmpty(SettingsSearchBox.Text))
        {
            _suppressSearchTextChanged = true;
            try
            {
                SettingsSearchBox.Text = string.Empty;
            }
            finally
            {
                _suppressSearchTextChanged = false;
            }
        }

        UpdateSearchChromeVisibility();
    }

    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosed) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var hasMods = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != ModifierKeys.None;
        if (hasMods) return;

        if (key == Key.Down)
        {
            if (_searchHits.Count > 0)
            {
                var next = _selectedSearchIndex < 0 ? 0 : (_selectedSearchIndex + 1) % _searchHits.Count;
                SetSelectedSearchIndex(next, bringIntoView: true);
                e.Handled = true;
            }
            return;
        }

        if (key == Key.Up)
        {
            if (_searchHits.Count > 0)
            {
                var prev = _selectedSearchIndex <= 0 ? _searchHits.Count - 1 : _selectedSearchIndex - 1;
                SetSelectedSearchIndex(prev, bringIntoView: true);
                e.Handled = true;
            }
            return;
        }

        if (key == Key.Enter)
        {
            if (_searchHits.Count > 0)
            {
                var idx = _selectedSearchIndex >= 0 && _selectedSearchIndex < _searchHits.Count ? _selectedSearchIndex : 0;
                ActivateSearchHit(_searchHits[idx]);
                e.Handled = true;
            }
            return;
        }

        if (key == Key.Escape)
        {
            if (!string.IsNullOrWhiteSpace(SettingsSearchBox.Text))
            {
                ClearSearch(restoreFocus: true);
                e.Handled = true;
            }
        }
    }

    // ---- 模糊检索与结果渲染 ----

    private IReadOnlyList<DynamicPluginSearchItem>? CollectDynamicPluginSearchItems()
    {
        var panel = PluginSettingsHost.Children.OfType<Plugins.PluginSettings>().FirstOrDefault();
        return panel?.GetDynamicPluginSearchItems();
    }

    private void RunSearchQuery(string? rawQuery)
    {
        if (_isClosed) return;
        var trimmed = (rawQuery ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            if (_isSearchActive)
                ClearSearch(restoreFocus: false);
            return;
        }

        if (_pageSwapActive)
            EndPageTransition();

        _isSearchActive = true;
        var now = _bridge.ClockNow?.Invoke() ?? DateTime.Now;
        _searchHits = SettingsSearchEngine.Search(trimmed, now, CollectDynamicPluginSearchItems(), maxResults: 24);
        _selectedSearchIndex = _searchHits.Count > 0 ? 0 : -1;

        PageEyebrowText.Text = Loc.Settings.SearchHeaderEyebrow;
        PageTitle.Text = Loc.Settings.SearchHeaderTitle;
        PageSubtitle.Text = Loc.Settings.SearchHeaderSubtitle(trimmed, _searchHits.Count);
        ResetPageButton.Visibility = Visibility.Collapsed;
        SearchResultsOverlay.Visibility = Visibility.Visible;

        RenderSearchResults();
        SearchResultsScroll.ScrollToTop();
    }

    private void RenderSearchResults()
    {
        SearchResultsList.Children.Clear();
        _searchCards.Clear();

        if (_searchHits.Count == 0)
        {
            SearchEmptyTitleText.Text = Loc.Settings.SearchEmptyTitle;
            SearchEmptyHintText.Text = Loc.Settings.SearchEmptyHint;
            SearchEmptyStateCard.Visibility = Visibility.Visible;
            return;
        }

        SearchEmptyStateCard.Visibility = Visibility.Collapsed;

        var uiFont = TryFindResource("UiFont") as FontFamily ?? ResolveUiFont();
        var cardFocusVisual = TryFindResource("WarmCardFocusVisual") as Style;

        for (var i = 0; i < _searchHits.Count; i++)
        {
            var index = i;
            var hit = _searchHits[i];
            var card = BuildSearchResultCard(hit, index, uiFont, cardFocusVisual);
            _searchCards.Add(card);
            SearchResultsList.Children.Add(card.Button);
        }

        ApplySearchCardSelectionVisuals();
    }

    private SearchCardRefs BuildSearchResultCard(
        SettingsSearchHit hit,
        int index,
        FontFamily uiFont,
        Style? cardFocusVisual)
    {
        var accentBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = SearchAccentGradientBrush,
            Margin = new Thickness(6, 10, 0, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
        };

        var titleText = new TextBlock
        {
            Text = hit.Title,
            FontFamily = uiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = SearchTitleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var pathText = new TextBlock
        {
            Text = hit.PathLabel,
            FontFamily = uiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = SearchPathFgBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var pathBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = SearchPathBgBrush,
            BorderBrush = SearchPathBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = pathText,
        };

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(pathBadge, 1);
        topRow.Children.Add(titleText);
        topRow.Children.Add(pathBadge);

        var bodyStack = new StackPanel
        {
            Margin = new Thickness(11, 10, 14, 10),
        };
        bodyStack.Children.Add(topRow);

        TextBlock? descText = null;
        if (!string.IsNullOrWhiteSpace(hit.Description))
        {
            descText = new TextBlock
            {
                Text = hit.Description,
                FontFamily = uiFont,
                FontSize = 11.5,
                Foreground = SearchDescBrush,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 16.5,
                MaxHeight = 34,
                Margin = new Thickness(0, 3, 0, 0),
            };
            bodyStack.Children.Add(descText);
        }

        var layoutGrid = new Grid();
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(accentBar, 0);
        Grid.SetColumn(bodyStack, 1);
        layoutGrid.Children.Add(accentBar);
        layoutGrid.Children.Add(bodyStack);

        var shell = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = SearchCardBgBrush,
            BorderBrush = SearchCardBorderBrush,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Child = layoutGrid,
        };

        var button = new Button
        {
            Cursor = Cursors.Hand,
            Focusable = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 7),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Content = shell,
            Template = CreatePlainSearchCardButtonTemplate(),
        };
        if (cardFocusVisual is not null)
            button.FocusVisualStyle = cardFocusVisual;

        AutomationProperties.SetName(button, $"{hit.Title} · {hit.PathLabel}");
        if (!string.IsNullOrWhiteSpace(hit.Description))
            AutomationProperties.SetHelpText(button, hit.Description);

        var card = new SearchCardRefs(button, shell, accentBar, titleText, descText, pathBadge, pathText);

        button.MouseEnter += (_, _) =>
        {
            if (_selectedSearchIndex != index)
                ApplyCardVisual(card, isSelected: false, isHovered: true);
        };
        button.MouseLeave += (_, _) =>
        {
            if (_selectedSearchIndex != index)
                ApplyCardVisual(card, isSelected: false, isHovered: false);
        };
        button.GotKeyboardFocus += (_, _) => SetSelectedSearchIndex(index, bringIntoView: false);
        button.Click += (_, _) => ActivateSearchHit(hit);

        return card;
    }

    private static ControlTemplate? _searchCardButtonTemplate;

    private static ControlTemplate CreatePlainSearchCardButtonTemplate()
    {
        if (_searchCardButtonTemplate is not null)
            return _searchCardButtonTemplate;

        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);
        template.VisualTree = presenter;
        template.Seal();
        _searchCardButtonTemplate = template;
        return template;
    }

    private void SetSelectedSearchIndex(int index, bool bringIntoView)
    {
        if (index < 0 || index >= _searchCards.Count) return;
        _selectedSearchIndex = index;
        ApplySearchCardSelectionVisuals();
        if (bringIntoView)
            _searchCards[index].Button.BringIntoView();
    }

    private void ApplySearchCardSelectionVisuals()
    {
        for (var i = 0; i < _searchCards.Count; i++)
        {
            var card = _searchCards[i];
            var isSelected = i == _selectedSearchIndex;
            ApplyCardVisual(card, isSelected, isHovered: !isSelected && card.Button.IsMouseOver);
        }
    }

    private void ApplyCardVisual(SearchCardRefs card, bool isSelected, bool isHovered)
    {
        if (HighContrastMode)
        {
            card.Shell.Background = isSelected ? SystemColors.HighlightBrush : SystemColors.WindowBrush;
            card.Shell.BorderBrush = isSelected ? SystemColors.HighlightTextBrush : SystemColors.WindowTextBrush;
            card.AccentBar.Visibility = Visibility.Collapsed;
            var fg = isSelected ? SystemColors.HighlightTextBrush : SystemColors.WindowTextBrush;
            card.TitleText.Foreground = fg;
            card.TitleText.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium;
            if (card.DescText is not null) card.DescText.Foreground = fg;
            card.PathBadge.Background = SystemColors.WindowBrush;
            card.PathBadge.BorderBrush = SystemColors.WindowTextBrush;
            card.PathText.Foreground = SystemColors.WindowTextBrush;
            return;
        }

        if (isSelected)
        {
            card.Shell.Background = SearchCardSelectedBgBrush;
            card.Shell.BorderBrush = SearchCardSelectedBorderBrush;
            card.AccentBar.Visibility = Visibility.Visible;
            card.TitleText.FontWeight = FontWeights.SemiBold;
        }
        else if (isHovered)
        {
            card.Shell.Background = SearchCardHoverBgBrush;
            card.Shell.BorderBrush = SearchCardHoverBorderBrush;
            card.AccentBar.Visibility = Visibility.Hidden;
            card.TitleText.FontWeight = FontWeights.Medium;
        }
        else
        {
            card.Shell.Background = SearchCardBgBrush;
            card.Shell.BorderBrush = SearchCardBorderBrush;
            card.AccentBar.Visibility = Visibility.Hidden;
            card.TitleText.FontWeight = FontWeights.Medium;
        }

        card.TitleText.Foreground = SearchTitleBrush;
        if (card.DescText is not null) card.DescText.Foreground = SearchDescBrush;
        card.PathBadge.Background = SearchPathBgBrush;
        card.PathBadge.BorderBrush = SearchPathBorderBrush;
        card.PathText.Foreground = SearchPathFgBrush;
    }

    // ---- 命中跳转、自动展开抽屉、平滑定位与琥珀高亮 ----

    private void ActivateSearchHit(SettingsSearchHit hit)
    {
        if (_isClosed) return;
        var entry = hit.Entry;

        ClearSearchQuietly();
        ClearSearchHighlight();

        if (entry.TabIndex == TabPlugins && PluginSettingsHost.Children.Count == 0)
            MountPluginSettings();

        SwitchToTab(entry.TabIndex, animate: false);

        FrameworkElement? target = null;
        if (entry.IsPluginPanelTarget)
        {
            var pluginPanel = PluginSettingsHost.Children.OfType<Plugins.PluginSettings>().FirstOrDefault();
            if (pluginPanel is null)
            {
                MountPluginSettings();
                pluginPanel = PluginSettingsHost.Children.OfType<Plugins.PluginSettings>().FirstOrDefault();
            }

            target = pluginPanel?.ResolveSearchTarget(entry.TargetName, entry.DrawerName, entry.DynamicPluginId);
        }
        else
        {
            if (!string.IsNullOrEmpty(entry.DrawerName) && FindName(entry.DrawerName) is Expander drawer)
                drawer.IsExpanded = true;

            if (string.Equals(entry.TargetName, nameof(DotClickOnlyBox), StringComparison.Ordinal)
                && DotClickOnlyRow.Visibility != Visibility.Visible)
            {
                target = DotModeBox;
            }
            else if (string.Equals(entry.TargetName, nameof(MonitorSelectCombo), StringComparison.Ordinal)
                && MonitorSelectRow.Visibility != Visibility.Visible)
            {
                target = MonitorTargetSegRoot;
            }
            else if (string.Equals(entry.TargetName, nameof(ClockChimeSection), StringComparison.Ordinal)
                && ClockChimeSection.Visibility != Visibility.Visible)
            {
                target = ProviderList;
            }
            else if (!string.IsNullOrEmpty(entry.TargetName))
            {
                target = FindName(entry.TargetName) as FrameworkElement;
            }
        }

        if (target is null) return;

        if (IsLoaded)
        {
            ContentScroll.UpdateLayout();
        }
        else
        {
            var size = new Size(Width, Height);
            RootGrid.Measure(size);
            RootGrid.Arrange(new Rect(size));
            RootGrid.UpdateLayout();
        }

        ScrollToSearchTarget(target);
        HighlightSearchTarget(target);

        if (IsLoaded)
        {
            var isHotkeyBox = _hotkeyRows.Values.Any(r => ReferenceEquals(r.Box, target));
            if (!isHotkeyBox && target is Control ctrl && ctrl.Focusable && ctrl.IsEnabled && ctrl.IsVisible)
                ctrl.Focus();
            else
                _navButtons[_activeTab].Focus();
        }
    }

    private void ScrollToSearchTarget(FrameworkElement target)
    {
        if (_isClosed || _activeTab < 0 || _activeTab >= _pages.Length) return;
        var activePage = _pages[_activeTab];
        if (!activePage.IsAncestorOf(target)) return;

        StopSmoothScroll();
        var top = target.TranslatePoint(new Point(0, 0), activePage).Y;
        var desired = Math.Clamp(top - 80.0, 0.0, ContentScroll.ScrollableHeight);

        if (!IsLoaded || _renderingSuspended || MotionPreferences.IsReducedMotion || ContentScroll.ScrollableHeight <= 0.5)
        {
            ContentScroll.ScrollToVerticalOffset(desired);
            return;
        }

        if (_pageSwapActive) EndPageTransition();
        _visualScrollOffset = ContentScroll.VerticalOffset;
        _scrollTargetOffset = desired;
        CacheMovingSurface(activePage);
        _scrollLastTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnSmoothScrollRendering;
        _smoothScrollHooked = true;
        ContentScroll.ScrollToVerticalOffset(_scrollTargetOffset);
    }

    private void HighlightSearchTarget(FrameworkElement target)
    {
        ClearSearchHighlight();
        if (_isClosed || !IsLoaded) return;

        var layer = AdornerLayer.GetAdornerLayer(target);
        if (layer is null) return;

        var isCard = target is Border;
        var adorner = new SearchTargetHighlightAdorner(target, HighContrastMode, isCard);
        layer.Add(adorner);
        _activeHighlightLayer = layer;
        _activeHighlightAdorner = adorner;

        _highlightCleanupTimer ??= new DispatcherTimer();
        _highlightCleanupTimer.Stop();
        _highlightCleanupTimer.Tick -= OnHighlightCleanupTick;
        _highlightCleanupTimer.Tick += OnHighlightCleanupTick;

        if (MotionPreferences.IsReducedMotion)
        {
            adorner.Opacity = 1.0;
            _highlightCleanupTimer.Interval = TimeSpan.FromMilliseconds(900);
            _highlightCleanupTimer.Start();
            return;
        }

        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.68, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(480)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(720)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        });
        anim.Completed += (_, _) =>
        {
            if (ReferenceEquals(_activeHighlightAdorner, adorner))
                ClearSearchHighlight();
        };

        adorner.BeginAnimation(OpacityProperty, anim);
        _highlightCleanupTimer.Interval = TimeSpan.FromMilliseconds(1150);
        _highlightCleanupTimer.Start();
    }

    private void OnHighlightCleanupTick(object? sender, EventArgs e) => ClearSearchHighlight();

    private void ClearSearchHighlight()
    {
        _highlightCleanupTimer?.Stop();
        if (_activeHighlightAdorner is not null)
        {
            _activeHighlightAdorner.BeginAnimation(OpacityProperty, null);
            _activeHighlightLayer?.Remove(_activeHighlightAdorner);
            _activeHighlightAdorner = null;
            _activeHighlightLayer = null;
        }
    }

    private sealed class SearchTargetHighlightAdorner : Adorner
    {
        private readonly bool _highContrast;
        private readonly bool _isCard;

        public SearchTargetHighlightAdorner(UIElement adornedElement, bool highContrast, bool isCard)
            : base(adornedElement)
        {
            _highContrast = highContrast;
            _isCard = isCard;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width <= 0.5 || size.Height <= 0.5) return;

            var padX = _isCard ? 2.5 : 6.0;
            var padY = _isCard ? 2.5 : 4.0;
            var radius = _isCard ? 15.0 : 9.0;
            var rect = new Rect(-padX, -padY, size.Width + (padX * 2.0), size.Height + (padY * 2.0));

            var fill = _highContrast ? Brushes.Transparent : SearchHighlightFillBrush;
            Pen pen;
            if (_highContrast)
            {
                pen = new Pen(SystemColors.HighlightBrush, 2.0);
                pen.Freeze();
            }
            else
            {
                pen = SearchHighlightPen;
            }

            drawingContext.DrawRoundedRectangle(fill, pen, rect, radius, radius);
        }
    }
}
