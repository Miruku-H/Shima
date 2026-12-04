using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using IslandX.Core;
using IslandX.Providers;

namespace IslandX;

/// <summary>
/// 无活跃媒体时的「最近播放（Recently Played）」灵动岛展开卡片。
///
/// 交互与生命周期约定：
/// - 工具栏左侧音乐图标（\uE8D6）始终可点；无实时媒体时点击展开本卡片，展示最近 3–4 首记录（或优雅空态）；
/// - 点击任意行异步调用 <see cref="MediaSessionProvider.TryResumeOrLaunchAsync"/> 并给出轻提示，不阻塞 UI 线程；
/// - 一旦实时媒体开始播放（SetActivity 收到 ProviderId=="media"），立刻清掉 _recentMediaActive，
///   由 _recentMediaOpacity 与 _expandedOpacity 无缝交叉淡化切回实时 Now Playing 卡片，零闪烁且完整保留歌词/频谱/控件。
/// </summary>
public partial class IslandWindow
{
    private const double RecentMediaCardWidth = 420;
    private const double RecentMediaContentWidth = 380;
    private const double RecentMediaPadV = 18;
    private const double RecentMediaMinHeight = ExpandedHeight;
    private const double RecentMediaMaxHeight = 290;
    private const int RecentMediaMaxRows = 4;
    private const double RecentMediaRowHeight = 44;
    private const double RecentMediaRowGap = 4;
    private const int RecentMediaArtCacheLimit = 16;

    /// <summary>最近播放卡片专属透明度弹簧（ζ≈1.0，无过冲闪烁），在构造函数中注册至 _allSprings。</summary>
    private readonly SpringValue _recentMediaOpacity = new(0, 180, 26.8);

    private static readonly Brush RecentRowRestBg = CreateFrozenBrush(0x0E, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentRowHoverBg = CreateFrozenBrush(0x1E, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentRowPressBg = CreateFrozenBrush(0x2B, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentRowRestBorder = CreateFrozenBrush(0x10, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentRowHoverBorder = CreateFrozenBrush(0x26, 0xFF, 0xFF, 0xFF);

    private static readonly Brush RecentArtFallbackBg = CreateFrozenBrush(0x18, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentArtFallbackGlyph = CreateFrozenBrush(0xB8, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentTitleBrush = CreateFrozenBrush(0xF5, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentSubtitleBrush = CreateFrozenBrush(0x8C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentTimeBrush = CreateFrozenBrush(0x70, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentPlayRestBg = CreateFrozenBrush(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentPlayHoverBg = CreateFrozenBrush(0x30, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentPlayRestGlyph = CreateFrozenBrush(0xA6, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RecentPlayHoverGlyph = CreateFrozenBrush(0xFA, 0xFF, 0xFF, 0xFF);

    // 亮面（Adaptive White Island）最近播放配色
    private static readonly Brush LightRecentRowRestBg = CreateFrozenBrush(0x0A, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentRowHoverBg = CreateFrozenBrush(0x15, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentRowPressBg = CreateFrozenBrush(0x20, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentRowRestBorder = CreateFrozenBrush(0x12, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentRowHoverBorder = CreateFrozenBrush(0x24, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentArtFallbackBg = CreateFrozenBrush(0x10, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentArtFallbackGlyph = CreateFrozenBrush(0xB3, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentTitleBrush = CreateFrozenBrush(0xF5, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentSubtitleBrush = CreateFrozenBrush(0x9E, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentTimeBrush = CreateFrozenBrush(0x80, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentPlayRestBg = CreateFrozenBrush(0x10, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentPlayHoverBg = CreateFrozenBrush(0x22, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentPlayRestGlyph = CreateFrozenBrush(0xAD, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentPlayHoverGlyph = CreateFrozenBrush(0xF5, 0x1D, 0x1D, 0x1F);
    private static readonly Brush DarkRecentEmptyBg = CreateFrozenBrush(0x10, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRecentEmptyBorder = CreateFrozenBrush(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRecentEmptyIconBg = CreateFrozenBrush(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRecentEmptyGlyph = CreateFrozenBrush(0x73, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRecentEmptyTitle = CreateFrozenBrush(0xD4, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkRecentEmptySub = CreateFrozenBrush(0x75, 0xFF, 0xFF, 0xFF);
    private static readonly Brush LightRecentEmptyBg = CreateFrozenBrush(0x0A, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentEmptyBorder = CreateFrozenBrush(0x14, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentEmptyIconBg = CreateFrozenBrush(0x12, 0x00, 0x00, 0x00);
    private static readonly Brush LightRecentEmptyGlyph = CreateFrozenBrush(0x8C, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentEmptyTitle = CreateFrozenBrush(0xE6, 0x1D, 0x1D, 0x1F);
    private static readonly Brush LightRecentEmptySub = CreateFrozenBrush(0x8A, 0x1D, 0x1D, 0x1F);

    private readonly Dictionary<string, ImageSource?> _recentArtCache = new(StringComparer.OrdinalIgnoreCase);

    // 封面在后台线程解码（Task.Run + OnLoad + Freeze），解码完成前先显示占位图块，
    // 完成后回 UI 线程把等待中的图块原地换成封面。代次在显式清缓存时 +1，过期的解码结果直接丢弃。
    private readonly Dictionary<string, List<Border>> _recentArtPending = new(StringComparer.OrdinalIgnoreCase);
    private int _recentArtGeneration;

    private MediaSessionProvider? _recentMediaProvider;
    private Action? _recentTracksChangedHandler;
    private Action<UiLanguage>? _recentMediaLanguageHandler;
    private DispatcherTimer? _recentMediaHintTimer;
    private DispatcherTimer? _recentMediaTickTimer;

    private bool _recentMediaActive;
    private bool _recentMediaCardShown;
    private bool _recentMediaOpenedFromPill;
    private double _recentMediaHeight = ExpandedHeight;
    private string? _recentMediaHintFlash;
    private int _recentMediaLaunching;

    // 确定性 STA 测试与截图导出覆盖项（产品路径为 null）
    private IReadOnlyList<RecentMediaItem>? _recentMediaOverrideItems;
    private DateTimeOffset? _recentMediaNowOverride;
    private Func<RecentMediaItem, Task<bool>>? _recentMediaResumeOverride;

    private bool IsLiveMediaActivity =>
        string.Equals(_activity?.ProviderId, "media", StringComparison.Ordinal);

    private bool IsRecentMediaCardVisible =>
        ComputeState() == IslandVisualState.Expanded
        && _shelfMode is null
        && !_airpodsActive
        && _recentMediaActive
        && !IsLiveMediaActivity;

    internal bool IsRecentMediaActive => _recentMediaActive;
    internal double RecentMediaTargetHeight => _recentMediaHeight;

    /// <summary>由 App 在第二阶段注入媒体 Provider，监听最近播放历史变化（传 null 解绑）。</summary>
    public void BindRecentMedia(MediaSessionProvider? provider)
    {
        UnbindRecentMedia();
        if (provider is null) return;

        _recentMediaProvider = provider;
        _recentTracksChangedHandler = () =>
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(OnRecentTracksChanged);
        };
        _recentMediaLanguageHandler = _ =>
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                if (IsRecentMediaCardVisible)
                    RebuildRecentMediaCard();
                if (_toolbarOpen)
                    RefreshToolbarStates();
            });
        };

        provider.RecentTracksChanged += _recentTracksChangedHandler;
        Loc.Changed += _recentMediaLanguageHandler;
    }

    private void UnbindRecentMedia()
    {
        StopRecentMediaTimers();

        if (_recentMediaProvider is not null && _recentTracksChangedHandler is not null)
        {
            _recentMediaProvider.RecentTracksChanged -= _recentTracksChangedHandler;
        }

        if (_recentMediaLanguageHandler is not null)
        {
            Loc.Changed -= _recentMediaLanguageHandler;
        }

        _recentTracksChangedHandler = null;
        _recentMediaLanguageHandler = null;
        _recentMediaProvider = null;
        ResetRecentArtCache();
    }

    private void StopRecentMediaTimers()
    {
        _recentMediaHintTimer?.Stop();
        _recentMediaTickTimer?.Stop();
    }

    private void OnRecentTracksChanged()
    {
        if (_isClosed) return;

        // 封面文件按内容 SHA-256 命名（同路径即同内容），解码成功的缓存可以继续复用，
        // 否则每次切歌整张卡的封面都要重新异步解码、先闪占位图；只丢掉解码失败的条目以便重试。
        PruneFailedRecentArt();

        if (IsRecentMediaCardVisible)
        {
            var prevHeight = _recentMediaHeight;
            RebuildRecentMediaCard();
            if (Math.Abs(_recentMediaHeight - prevHeight) > 0.5)
            {
                EnsureRecentMediaCanvasHeight();
                ApplyState(animate: true);
            }
        }
    }

    /// <summary>从右键工具栏点击音乐图标且无活跃媒体时打开「最近播放」卡片。</summary>
    private void OpenRecentMediaCardFromToolbar()
    {
        if (_isClosed) return;

        ClearCompetingOverlaysFor(OverlayTarget.RecentMedia);

        if (!_recentMediaActive)
            _recentMediaOpenedFromPill = !_expanded;

        _recentMediaActive = true;
        _expanded = true;
        _collapseTimer.Stop();

        if (_snapshotActive) EndContentTransition();

        PrepareRecentMediaForExpanded();
        ApplyState(animate: true);
    }

    /// <summary>关闭最近播放卡片；必要时同步解除无实时媒体时的音乐锁定态。</summary>
    private void CloseRecentMediaCard(bool unlockMedia)
    {
        if (!_recentMediaActive && !_recentMediaCardShown) return;

        var wasOpenedFromPill = _recentMediaOpenedFromPill;
        _recentMediaActive = false;
        _recentMediaOpenedFromPill = false;
        _recentMediaHintFlash = null;
        StopRecentMediaTimers();

        if (unlockMedia)
        {
            _expanded = false;
            if (string.Equals(_lockedView, MediaViewId, StringComparison.Ordinal)
                && _scheduler?.CurrentOf(MediaViewId) is null)
            {
                _lockedView = null;
                _peeking = null;
                _scheduler?.Pin(null, null);
            }
        }
        else if (wasOpenedFromPill && !IsLiveMediaActivity)
        {
            _expanded = false;
        }

        ApplyState(animate: true);
        if (_toolbarOpen) RefreshToolbarStates();
    }

    private void PrepareRecentMediaForExpanded()
    {
        var entering = !_recentMediaCardShown;
        _recentMediaCardShown = true;

        if (entering)
        {
            if (_snapshotActive) EndContentTransition();
            RebuildRecentMediaCard();
            StartRecentMediaTickTimer();
        }
        else if (RecentMediaContent.Visibility != Visibility.Visible)
        {
            RecentMediaContent.Visibility = Visibility.Visible;
        }

        EnsureRecentMediaCanvasHeight();
    }

    private void OnRecentMediaCardClosing()
    {
        _recentMediaCardShown = false;
        _recentMediaHintFlash = null;
        StopRecentMediaTimers();
    }

    private void MaybeCollapseRecentMediaContent()
    {
        if (IsRecentMediaCardVisible) return;
        if (!_height.IsAtRest) return;
        if (!_recentMediaOpacity.IsAtRest || _recentMediaOpacity.Current > 0.004) return;

        if (RecentMediaContent.Visibility == Visibility.Visible)
            RecentMediaContent.Visibility = Visibility.Collapsed;
    }

    private void EnsureRecentMediaCanvasHeight()
    {
        var canvas = Math.Max(_canvasHeight, ShelfCanvasFor(_recentMediaHeight));
        if (canvas > _canvasHeight + 0.5)
        {
            SetCanvasHeight(canvas);
            ApplyVisuals();
        }
        else if (_toolbarOpen)
        {
            ApplyRequiredWindowHeight(ComputeRequiredWindowHeight(_canvasHeight));
        }
    }

    private void StartRecentMediaTickTimer()
    {
        _recentMediaTickTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _recentMediaTickTimer.Stop();
        _recentMediaTickTimer.Tick -= OnRecentMediaTick;
        _recentMediaTickTimer.Tick += OnRecentMediaTick;
        _recentMediaTickTimer.Start();
    }

    private void OnRecentMediaTick(object? sender, EventArgs e)
    {
        if (_isClosed || !IsRecentMediaCardVisible)
        {
            _recentMediaTickTimer?.Stop();
            return;
        }

        if (_recentMediaNowOverride is not null)
            return;

        RebuildRecentMediaCard();
    }

    private IReadOnlyList<RecentMediaItem> GetDisplayRecentMediaItems()
    {
        if (_recentMediaOverrideItems is { } overridden)
            return overridden;

        return _recentMediaProvider?.RecentTracks ?? [];
    }

    private void RebuildRecentMediaCard()
    {
        if (RecentMediaContent.Visibility != Visibility.Visible)
            RecentMediaContent.Visibility = Visibility.Visible;

        var items = GetDisplayRecentMediaItems();
        var visibleCount = Math.Min(RecentMediaMaxRows, items.Count);
        var now = _recentMediaNowOverride ?? DateTimeOffset.UtcNow;

        RecentMediaHeader.Text = Loc.Island.RecentMediaHeader;
        RefreshRecentMediaSub(items.Count);

        RecentMediaRows.Children.Clear();

        if (visibleCount == 0)
        {
            RecentMediaRows.Visibility = Visibility.Collapsed;
            RecentMediaEmptyTitle.Text = Loc.Island.RecentMediaEmptyTitle;
            RecentMediaEmptySubtitle.Text = Loc.Island.RecentMediaEmptySubtitle;
            RecentMediaEmptyPanel.Visibility = Visibility.Visible;
        }
        else
        {
            RecentMediaEmptyPanel.Visibility = Visibility.Collapsed;
            for (var i = 0; i < visibleCount; i++)
            {
                RecentMediaRows.Children.Add(
                    BuildRecentMediaRow(items[i], now, isLast: i == visibleCount - 1));
            }
            RecentMediaRows.Visibility = Visibility.Visible;
        }

        RecentMediaEmptyPanel.InvalidateMeasure();
        RecentMediaRows.InvalidateMeasure();
        RecentMediaBody.InvalidateMeasure();
        RecentMediaBody.Measure(new Size(RecentMediaContentWidth, double.PositiveInfinity));
        var measured = RecentMediaBody.DesiredSize.Height;

        if (measured <= 0)
        {
            measured = visibleCount == 0
                ? 96
                : 30 + (visibleCount * RecentMediaRowHeight) + (Math.Max(0, visibleCount - 1) * RecentMediaRowGap);
        }

        _recentMediaHeight = Math.Clamp(
            Math.Ceiling(measured) + (2 * RecentMediaPadV),
            RecentMediaMinHeight,
            RecentMediaMaxHeight);
    }

    private void RefreshRecentMediaSub(int totalCount)
    {
        if (totalCount <= 0)
        {
            RecentMediaSub.Text = string.Empty;
            return;
        }

        if (!string.IsNullOrWhiteSpace(_recentMediaHintFlash))
        {
            RecentMediaSub.Text = _recentMediaHintFlash;
            return;
        }

        RecentMediaSub.Text = Loc.Island.RecentMediaCountHint(totalCount);
    }

    private void FlashRecentMediaHint(string text, int durationMs = 1800)
    {
        _recentMediaHintFlash = text;
        RecentMediaSub.Text = text;

        _recentMediaHintTimer ??= new DispatcherTimer();
        _recentMediaHintTimer.Stop();
        _recentMediaHintTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        _recentMediaHintTimer.Tick -= OnRecentMediaHintTimeout;
        _recentMediaHintTimer.Tick += OnRecentMediaHintTimeout;
        _recentMediaHintTimer.Start();
    }

    private void OnRecentMediaHintTimeout(object? sender, EventArgs e)
    {
        _recentMediaHintTimer?.Stop();
        if (_isClosed) return;
        _recentMediaHintFlash = null;
        RefreshRecentMediaSub(GetDisplayRecentMediaItems().Count);
    }

    private void ApplyRecentMediaTheme(bool rebuildRowsIfVisible = false)
    {
        var light = _lightSurface.Current > 0.5;
        RecentMediaHeader.Foreground = ThemeExpandedPrimaryBrush;
        RecentMediaSub.Foreground = ThemeSecondaryBrush;
        RecentMediaEmptyPanel.Background = light ? LightRecentEmptyBg : DarkRecentEmptyBg;
        RecentMediaEmptyPanel.BorderBrush = light ? LightRecentEmptyBorder : DarkRecentEmptyBorder;
        RecentMediaEmptyIconBg.Background = light ? LightRecentEmptyIconBg : DarkRecentEmptyIconBg;
        RecentMediaEmptyGlyph.Foreground = light ? LightRecentEmptyGlyph : DarkRecentEmptyGlyph;
        RecentMediaEmptyTitle.Foreground = light ? LightRecentEmptyTitle : DarkRecentEmptyTitle;
        RecentMediaEmptySubtitle.Foreground = light ? LightRecentEmptySub : DarkRecentEmptySub;

        if (rebuildRowsIfVisible && IsRecentMediaCardVisible)
            RebuildRecentMediaCard();
    }

    private Border BuildRecentMediaRow(RecentMediaItem item, DateTimeOffset now, bool isLast)
    {
        var uiFont = ResolveUiFont();
        var iconFont = ResolveIconFont();
        var light = _lightSurface.Current > 0.5;

        var rowRestBg = light ? LightRecentRowRestBg : RecentRowRestBg;
        var rowHoverBg = light ? LightRecentRowHoverBg : RecentRowHoverBg;
        var rowPressBg = light ? LightRecentRowPressBg : RecentRowPressBg;
        var rowRestBorder = light ? LightRecentRowRestBorder : RecentRowRestBorder;
        var rowHoverBorder = light ? LightRecentRowHoverBorder : RecentRowHoverBorder;
        var titleBrush = light ? LightRecentTitleBrush : RecentTitleBrush;
        var subBrush = light ? LightRecentSubtitleBrush : RecentSubtitleBrush;
        var timeBrush = light ? LightRecentTimeBrush : RecentTimeBrush;
        var playRestBg = light ? LightRecentPlayRestBg : RecentPlayRestBg;
        var playHoverBg = light ? LightRecentPlayHoverBg : RecentPlayHoverBg;
        var playRestGlyph = light ? LightRecentPlayRestGlyph : RecentPlayRestGlyph;
        var playHoverGlyph = light ? LightRecentPlayHoverGlyph : RecentPlayHoverGlyph;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 左侧 32×32 圆角缩略图或主色调音符回落块
        var artTile = BuildRecentArtTile(item, iconFont, light);
        Grid.SetColumn(artTile, 0);
        grid.Children.Add(artTile);

        // 中间：曲名 + 艺人/播放器副标题
        var textPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
        };

        var titleText = new TextBlock
        {
            Text = item.Title,
            FontFamily = uiFont,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = titleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        textPanel.Children.Add(titleText);

        var subStr = FormatRecentMediaSubtitle(item);
        if (!string.IsNullOrEmpty(subStr))
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = subStr,
                FontFamily = uiFont,
                FontSize = 11,
                Foreground = subBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            });
        }

        Grid.SetColumn(textPanel, 1);
        grid.Children.Add(textPanel);

        // 右侧：相对时间 + 轻量播放圆标
        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var relTime = RecentMediaStore.FormatRelativeTime(item.PlayedAtUtc, now);
        if (!string.IsNullOrEmpty(relTime))
        {
            var timeText = new TextBlock
            {
                Text = relTime,
                FontFamily = uiFont,
                FontSize = 10.5,
                Foreground = timeBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Typography.SetNumeralAlignment(timeText, FontNumeralAlignment.Tabular);
            rightPanel.Children.Add(timeText);
        }

        var playGlyph = new TextBlock
        {
            Text = "\uE768",
            FontFamily = iconFont,
            FontSize = 9.5,
            Foreground = playRestGlyph,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 0, 0),
            IsHitTestVisible = false,
        };

        var playBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = playRestBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = playGlyph,
        };
        rightPanel.Children.Add(playBadge);

        Grid.SetColumn(rightPanel, 2);
        grid.Children.Add(rightPanel);

        var row = new Border
        {
            Height = RecentMediaRowHeight,
            CornerRadius = new CornerRadius(11),
            Background = rowRestBg,
            BorderBrush = rowRestBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 0, 8, 0),
            Margin = new Thickness(0, 0, 0, isLast ? 0 : RecentMediaRowGap),
            Cursor = Cursors.Hand,
            Child = grid,
            ToolTip = BuildRecentRowTooltip(item),
        };

        var pressed = false;
        row.MouseEnter += (_, _) =>
        {
            row.Background = rowHoverBg;
            row.BorderBrush = rowHoverBorder;
            playBadge.Background = playHoverBg;
            playGlyph.Foreground = playHoverGlyph;
        };
        row.MouseLeave += (_, _) =>
        {
            pressed = false;
            row.Background = rowRestBg;
            row.BorderBrush = rowRestBorder;
            playBadge.Background = playRestBg;
            playGlyph.Foreground = playRestGlyph;
        };
        row.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            pressed = true;
            row.Background = rowPressBg;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var wasPressed = pressed;
            pressed = false;
            row.Background = row.IsMouseOver ? rowHoverBg : rowRestBg;
            if (wasPressed) TriggerRecentMediaResume(item);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            // 允许在列表项上右键正常呼出/收起工具栏
            e.Handled = true;
            ToggleToolbar();
        };

        return row;
    }

    private Border BuildRecentArtTile(RecentMediaItem item, FontFamily iconFont, bool light)
    {
        var artwork = ResolveRecentArtwork(item.ArtworkPath, out var decodePending);
        if (artwork is not null)
        {
            var tile = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ApplyRecentArtToTile(tile, artwork);
            return tile;
        }

        var fallback = BuildRecentArtFallbackTile(item, iconFont, light);
        if (decodePending && item.ArtworkPath is { } pendingPath
            && _recentArtPending.TryGetValue(pendingPath, out var waiters))
        {
            waiters.Add(fallback);
        }
        return fallback;
    }

    private static void ApplyRecentArtToTile(Border tile, ImageSource artwork)
    {
        var imgBrush = new ImageBrush(artwork) { Stretch = Stretch.UniformToFill };
        imgBrush.Freeze();
        tile.Child = null;
        tile.Background = imgBrush;
        RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.HighQuality);
    }

    private Border BuildRecentArtFallbackTile(RecentMediaItem item, FontFamily iconFont, bool light)
    {

        var accent = RecentMediaStore.TryParseAccentHex(item.AccentColorHex);
        Brush tileBg = light ? LightRecentArtFallbackBg : RecentArtFallbackBg;
        Brush glyphFg = light ? LightRecentArtFallbackGlyph : RecentArtFallbackGlyph;
        if (accent is { } c)
        {
            tileBg = CreateFrozenBrush(light ? (byte)0x26 : (byte)0x2E, c.R, c.G, c.B);
            glyphFg = light
                ? CreateFrozenBrush(0xF0, (byte)(c.R * 0.65), (byte)(c.G * 0.65), (byte)(c.B * 0.65))
                : CreateFrozenBrush(0xEB,
                    (byte)Math.Min(255, c.R + 48),
                    (byte)Math.Min(255, c.G + 48),
                    (byte)Math.Min(255, c.B + 48));
        }

        return new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = tileBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE8D6",
                FontFamily = iconFont,
                FontSize = 14,
                Foreground = glyphFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            },
        };
    }

    /// <summary>
    /// 取缓存封面。未命中时：确定性测试 / 截图导出（覆盖列表）路径同步解码，保证一次渲染即完整；
    /// 产品路径把文件读取与解码丢到线程池，<paramref name="pending"/>=true 表示调用方应先显示占位并登记等待。
    /// </summary>
    private ImageSource? ResolveRecentArtwork(string? artworkPath, out bool pending)
    {
        pending = false;
        if (string.IsNullOrWhiteSpace(artworkPath))
            return null;

        if (_recentArtCache.TryGetValue(artworkPath, out var cached))
            return cached;

        if (_recentArtCache.Count >= RecentMediaArtCacheLimit)
            _recentArtCache.Clear();

        if (_recentMediaOverrideItems is not null)
        {
            var loaded = RecentMediaStore.LoadArtwork(artworkPath, decodePixelWidth: 64);
            _recentArtCache[artworkPath] = loaded;
            return loaded;
        }

        pending = true;
        if (!_recentArtPending.ContainsKey(artworkPath))
        {
            _recentArtPending[artworkPath] = [];
            _ = DecodeRecentArtworkAsync(artworkPath, _recentArtGeneration);
        }
        return null;
    }

    private async Task DecodeRecentArtworkAsync(string artworkPath, int generation)
    {
        ImageSource? loaded = null;
        try
        {
            // LoadArtwork 内部 OnLoad + Freeze，冻结后的位图可以跨线程交给 UI
            loaded = await Task.Run(() => RecentMediaStore.LoadArtwork(artworkPath, decodePixelWidth: 64)).ConfigureAwait(false);
        }
        catch
        {
            loaded = null;
        }

        if (_isClosed) return;
        try
        {
            _ = Dispatcher.BeginInvoke(() => CompleteRecentArtworkDecode(artworkPath, generation, loaded));
        }
        catch
        {
            // Dispatcher 已关闭：丢弃
        }
    }

    private void CompleteRecentArtworkDecode(string artworkPath, int generation, ImageSource? loaded)
    {
        if (_isClosed || generation != _recentArtGeneration) return;
        if (!_recentArtPending.Remove(artworkPath, out var waiters)) return;

        if (_recentArtCache.Count >= RecentMediaArtCacheLimit)
            _recentArtCache.Clear();
        _recentArtCache[artworkPath] = loaded;

        if (loaded is null) return;
        foreach (var tile in waiters)
        {
            // 卡片若已重建，旧图块已脱离可视树，改它无害；新图块会直接命中缓存
            ApplyRecentArtToTile(tile, loaded);
        }
    }

    /// <summary>显式清空封面缓存（解绑 Provider / 测试覆盖）：进行中的解码结果作废。</summary>
    private void ResetRecentArtCache()
    {
        _recentArtGeneration++;
        _recentArtCache.Clear();
        _recentArtPending.Clear();
    }

    private void PruneFailedRecentArt()
    {
        List<string>? failed = null;
        foreach (var (path, image) in _recentArtCache)
        {
            if (image is null) (failed ??= []).Add(path);
        }
        if (failed is null) return;
        foreach (var path in failed) _recentArtCache.Remove(path);
    }

    private static string FormatRecentMediaSubtitle(RecentMediaItem item)
    {
        var artist = item.Artist?.Trim() ?? string.Empty;
        var app = !string.IsNullOrWhiteSpace(item.SourceAppDisplayName)
            ? item.SourceAppDisplayName.Trim()
            : RecentMediaStore.ResolveSourceAppDisplayName(item.SourceAppId);

        if (!string.IsNullOrEmpty(artist) && !string.IsNullOrEmpty(app))
            return $"{artist} · {app}";
        if (!string.IsNullOrEmpty(artist))
            return artist;
        if (!string.IsNullOrEmpty(app))
            return app;
        if (!string.IsNullOrWhiteSpace(item.Album))
            return item.Album.Trim();
        return string.Empty;
    }

    private static string BuildRecentRowTooltip(RecentMediaItem item)
    {
        var app = !string.IsNullOrWhiteSpace(item.SourceAppDisplayName)
            ? item.SourceAppDisplayName.Trim()
            : RecentMediaStore.ResolveSourceAppDisplayName(item.SourceAppId);

        return Loc.Island.RecentMediaRowTooltip(item.Title, app);
    }

    private void TriggerRecentMediaResume(RecentMediaItem item)
    {
        if (_isClosed) return;
        if (Interlocked.Exchange(ref _recentMediaLaunching, 1) != 0) return;

        var appName = !string.IsNullOrWhiteSpace(item.SourceAppDisplayName)
            ? item.SourceAppDisplayName.Trim()
            : RecentMediaStore.ResolveSourceAppDisplayName(item.SourceAppId);

        FlashRecentMediaHint(
            Loc.Island.RecentMediaOpeningHint(appName),
            durationMs: 2500);

        var resumeFunc = _recentMediaResumeOverride
            ?? (_recentMediaProvider is { } provider
                ? new Func<RecentMediaItem, Task<bool>>(provider.TryResumeOrLaunchAsync)
                : null);

        if (resumeFunc is null)
        {
            Interlocked.Exchange(ref _recentMediaLaunching, 0);
            FlashRecentMediaHint(Loc.Island.RecentMediaPlayerUnavailable);
            return;
        }

        _ = Task.Run(async () =>
        {
            var ok = false;
            try
            {
                ok = await resumeFunc(item).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Diag.Log($"[RecentMedia] TryResumeOrLaunchAsync 异常: {ex.Message}");
                ok = false;
            }
            finally
            {
                Interlocked.Exchange(ref _recentMediaLaunching, 0);
                if (!_isClosed)
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || !IsRecentMediaCardVisible) return;
                        FlashRecentMediaHint(ok
                            ? Loc.Island.RecentMediaResumed
                            : Loc.Island.RecentMediaUnableToOpen);
                    });
                }
            }
        });
    }

    /// <summary>STA 测试与截图导出入口：用确定性曲目列表与时间戳渲染「最近播放」展开卡片。</summary>
    internal void RenderRecentMediaForTest(
        IReadOnlyList<RecentMediaItem> items,
        DateTimeOffset? nowOverride = null,
        Func<RecentMediaItem, Task<bool>>? resumeOverride = null)
    {
        if (_isClosed) return;

        if (_shelfMode is not null) CloseShelf();
        if (_airpodsActive) CloseAirPodsCard();
        _agyQuotaDemoActive = false;

        _recentMediaOverrideItems = items;
        _recentMediaNowOverride = nowOverride;
        _recentMediaResumeOverride = resumeOverride;
        _recentMediaHintFlash = null;
        _recentMediaHintTimer?.Stop();
        ResetRecentArtCache();

        _recentMediaActive = true;
        _expanded = true;
        _collapseTimer.Stop();
        _peeking = MediaViewId;
        _lockedView = MediaViewId;

        if (_snapshotActive) EndContentTransition();

        RebuildRecentMediaCard();
        _recentMediaCardShown = true;
        EnsureRecentMediaCanvasHeight();
        ApplyState(animate: false);
        ApplyVisuals();
        if (_toolbarOpen) RefreshToolbarStates();
    }

    internal void ClickRecentMediaItemForTest(RecentMediaItem item) => TriggerRecentMediaResume(item);
}
