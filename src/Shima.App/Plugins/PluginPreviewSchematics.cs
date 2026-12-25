using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Shima.Core;
using static Shima.Core.Loc;

namespace Shima.Plugins;

internal enum PluginPreviewMode
{
    DedicatedModule,
    ClockEmbedded,
    GroupedHub,
}

internal sealed record PluginPreviewMetadata(
    string PluginId,
    PluginPreviewMode Mode,
    string Caption,
    string ModeBadgeText,
    bool HasRightSplit = false,
    bool RamClockOnly = false);

/// <summary>
/// Pure-WPF vector Dynamic Island preview schematics for Settings → Plugins cards.
/// Zero idle CPU: no timers, no animations, no network or disk I/O; all brushes frozen.
/// </summary>
internal static class PluginPreviewSchematics
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Warm-cream editorial stage palette
    private static readonly Brush StageBg = Frozen(0xFF, 0xF3, 0xF0, 0xE6);
    private static readonly Brush StageBorder = Frozen(0xFF, 0xE4, 0xE0, 0xD2);
    private static readonly Brush CaptionFg = Frozen(0xFF, 0x6B, 0x68, 0x5E);
    private static readonly Brush HintFg = Frozen(0xFF, 0x6B, 0x68, 0x5E);

    // Mode pill palettes
    private static readonly Brush DedicatedPillBg = Frozen(0xFF, 0xE2, 0xED, 0xE6);
    private static readonly Brush DedicatedPillBorder = Frozen(0xFF, 0xC4, 0xDE, 0xCB);
    private static readonly Brush DedicatedPillFg = Frozen(0xFF, 0x18, 0x79, 0x4E);

    private static readonly Brush ClockPillBg = Frozen(0xFF, 0xE3, 0xEE, 0xF5);
    private static readonly Brush ClockPillBorder = Frozen(0xFF, 0xC2, 0xD8, 0xE8);
    private static readonly Brush ClockPillFg = Frozen(0xFF, 0x1D, 0x5A, 0x7A);

    private static readonly Brush HubPillBg = Frozen(0xFF, 0xE9, 0xE5, 0xD8);
    private static readonly Brush HubPillBorder = Frozen(0xFF, 0xD7, 0xD2, 0xC3);
    private static readonly Brush HubPillFg = Frozen(0xFF, 0x5C, 0x59, 0x50);

    // Mini dark Dynamic Island silhouette palette
    private static readonly Brush IslandBg = Frozen(0xFF, 0x14, 0x14, 0x13);
    private static readonly Brush IslandBorder = Frozen(0x26, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandPrimaryFg = Frozen(0xFA, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandSecondaryFg = Frozen(0xA6, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandMutedFg = Frozen(0x78, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandSubCardBg = Frozen(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandTrackBg = Frozen(0x24, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandDividerBg = Frozen(0x26, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandChipBg = Frozen(0x1C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandChipBorder = Frozen(0x28, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandSegmentBg = Frozen(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandSegmentBorder = Frozen(0x1E, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandSegmentActiveBg = Frozen(0x2C, 0xFF, 0xFF, 0xFF);
    private static readonly Brush IslandCheckboxBorder = Frozen(0x66, 0xFF, 0xFF, 0xFF);

    // Semantic accents inside mini dark island
    private static readonly Brush MintFg = Frozen(0xFF, 0x6E, 0xE7, 0xB7);
    private static readonly Brush EmeraldFill = Frozen(0xFF, 0x34, 0xC7, 0x59);
    private static readonly Brush TealFill = Frozen(0xFF, 0x34, 0xD3, 0x99);
    private static readonly Brush EmeraldPulse = Frozen(0xFF, 0x10, 0xB9, 0x81);
    private static readonly Brush EmeraldHalo = Frozen(0x2B, 0x10, 0xB9, 0x81);
    private static readonly Brush EmeraldChipBg = Frozen(0x26, 0x10, 0xB9, 0x81);
    private static readonly Brush EmeraldChipBorder = Frozen(0x58, 0x34, 0xD3, 0x99);
    private static readonly Brush SampleBadgeBg = Frozen(0x26, 0x34, 0xD3, 0x99);
    private static readonly Brush AmberDot = Frozen(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly Brush AmberText = Frozen(0xFF, 0xFC, 0xD3, 0x4D);
    private static readonly Brush AmberChipBg = Frozen(0x28, 0xF5, 0x9E, 0x0B);
    private static readonly Brush AmberChipBorder = Frozen(0x58, 0xFB, 0xBF, 0x24);
    private static readonly Brush AmberChipFg = Frozen(0xFF, 0xFD, 0xE6, 0x8A);
    private static readonly Brush SkyFill = Frozen(0xFF, 0x60, 0xA5, 0xFA);
    private static readonly Brush PastelNoteFg = Frozen(0xFF, 0x3D, 0x2E, 0x4F);
    private static readonly Brush AlbumArtBrush = CreateAlbumArtBrush();

    // Mini bottom toolbar hint palette
    private static readonly Brush MiniBarBg = Frozen(0xFF, 0x1C, 0x1B, 0x19);
    private static readonly Brush MiniBarBorder = Frozen(0x24, 0xFF, 0xFF, 0xFF);
    private static readonly Brush MiniBarMutedDot = Frozen(0x48, 0xFF, 0xFF, 0xFF);
    private static readonly Brush MiniBarDedicatedBg = Frozen(0x36, 0x18, 0x79, 0x4E);
    private static readonly Brush MiniBarDedicatedBorder = Frozen(0xFF, 0x34, 0xD3, 0x99);
    private static readonly Brush MiniBarHubBg = Frozen(0x26, 0xFF, 0xFF, 0xFF);
    private static readonly Brush MiniBarHubBorder = Frozen(0x70, 0xFF, 0xFF, 0xFF);

    private static readonly Geometry LightningGeometry = FrozenGeometry("M 4.5,0 L 0.4,5.4 L 3.4,5.4 L 2.2,9.8 L 7.6,3.9 L 4.5,3.9 Z");
    private static readonly Geometry CheckmarkGeometry = FrozenGeometry("M 2,5.6 L 4.4,8 L 8.8,2.8");
    private static readonly Geometry RightSlotArcGeometry = FrozenGeometry("M 8,1.5 A 6.5,6.5 0 1 1 2.2,11");

    internal static string ModePillLabel(PluginPreviewMode mode) => mode switch
    {
        PluginPreviewMode.DedicatedModule => Pick("Dedicated module", "独立模块"),
        PluginPreviewMode.ClockEmbedded => Pick("In Clock", "时钟内嵌"),
        _ => Pick("Plugins hub", "插件合集"),
    };

    internal static PluginPreviewMetadata? GetMetadata(FrameworkElement element) =>
        element.Tag as PluginPreviewMetadata;

    internal static FrameworkElement CreateBuiltInPreview(
        string pluginId,
        PluginPreviewMode mode,
        bool ramClockOnly = false)
    {
        var hc = SystemParameters.HighContrast;
        var normalized = (pluginId ?? string.Empty).Trim();

        FrameworkElement body;
        var isRamClockBody = false;

        switch (normalized)
        {
            case JapaneseStudyPlugin.Id:
            case "japanese-study":
                body = BuildJapaneseStudyIsland(hc);
                break;

            case RamCleanerPlugin.Id:
                isRamClockBody = ramClockOnly || mode == PluginPreviewMode.ClockEmbedded;
                body = isRamClockBody ? BuildRamClockIsland(hc) : BuildRamStandaloneIsland(hc);
                break;

            case CodexPackage.Id:
                body = BuildCodexQuotaIsland(hc);
                break;

            case QuotaSample.Id:
            case "quota-sample":
                body = BuildQuotaSampleIsland(hc);
                break;

            case SedentaryReminderPlugin.Id:
                body = BuildSedentaryIsland(hc);
                break;

            case QuickNotesPlugin.Id:
                body = BuildQuickNotesIsland(hc);
                break;

            default:
                return CreateExternalPreview(
                    string.IsNullOrWhiteSpace(normalized) ? Pick("Plugin", "插件") : normalized,
                    summary: null,
                    hasRightSplit: false,
                    mode: mode,
                    icon: null,
                    explicitPluginId: normalized);
        }

        return BuildStage(
            pluginId: normalized,
            mode: mode,
            body: body,
            hc: hc,
            hasRightSplit: false,
            ramClockOnly: isRamClockBody);
    }

    internal static FrameworkElement CreateExternalPreview(
        string name,
        string? summary,
        bool hasRightSplit,
        PluginPreviewMode mode,
        ImageSource? icon = null) =>
        CreateExternalPreview(name, summary, hasRightSplit, mode, icon, explicitPluginId: null);

    private static FrameworkElement CreateExternalPreview(
        string name,
        string? summary,
        bool hasRightSplit,
        PluginPreviewMode mode,
        ImageSource? icon,
        string? explicitPluginId)
    {
        var hc = SystemParameters.HighContrast;
        var displayName = string.IsNullOrWhiteSpace(name)
            ? Pick("Community plugin", "社区插件")
            : name.Trim();
        var displaySummary = string.IsNullOrWhiteSpace(summary)
            ? Pick("Dynamic Island card plugin", "灵动岛卡片插件")
            : summary.Trim();

        var body = BuildExternalIsland(displayName, displaySummary, hasRightSplit, icon, hc);
        var id = string.IsNullOrWhiteSpace(explicitPluginId) ? "external:" + displayName : explicitPluginId;
        return BuildStage(
            pluginId: id,
            mode: mode,
            body: body,
            hc: hc,
            hasRightSplit: hasRightSplit,
            ramClockOnly: false);
    }

    private static Border BuildStage(
        string pluginId,
        PluginPreviewMode mode,
        FrameworkElement body,
        bool hc,
        bool hasRightSplit,
        bool ramClockOnly)
    {
        var captionText = Pick("Island preview", "灵动岛示意图");
        var badgeText = ModePillLabel(mode);

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = new TextBlock
        {
            Text = captionText,
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = hc ? SystemColors.ControlTextBrush : CaptionFg,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        header.Children.Add(caption);

        var pill = BuildModePill(mode, badgeText, hc);
        Grid.SetColumn(pill, 1);
        header.Children.Add(pill);

        var centerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        centerHost.Children.Add(body);

        var hint = BuildToolbarHint(mode, hc);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(centerHost);
        stack.Children.Add(hint);

        var stage = new Border
        {
            Background = hc ? SystemColors.ControlBrush : StageBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : StageBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 11),
            Margin = new Thickness(0, 8, 0, 0),
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Focusable = false,
            Child = stack,
            Tag = new PluginPreviewMetadata(
                PluginId: pluginId,
                Mode: mode,
                Caption: captionText,
                ModeBadgeText: badgeText,
                HasRightSplit: hasRightSplit,
                RamClockOnly: ramClockOnly),
        };
        TextOptions.SetTextFormattingMode(stage, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(stage, TextRenderingMode.Grayscale);
        AutomationProperties.SetName(stage, $"{captionText} · {badgeText}");
        return stage;
    }

    private static Border BuildModePill(PluginPreviewMode mode, string label, bool hc)
    {
        Brush bg;
        Brush border;
        Brush fg;
        if (hc)
        {
            bg = SystemColors.ControlBrush;
            border = mode == PluginPreviewMode.GroupedHub
                ? SystemColors.ControlDarkBrush
                : SystemColors.HighlightBrush;
            fg = SystemColors.ControlTextBrush;
        }
        else
        {
            (bg, border, fg) = mode switch
            {
                PluginPreviewMode.DedicatedModule => (DedicatedPillBg, DedicatedPillBorder, DedicatedPillFg),
                PluginPreviewMode.ClockEmbedded => (ClockPillBg, ClockPillBorder, ClockPillFg),
                _ => (HubPillBg, HubPillBorder, HubPillFg),
            };
        }

        return new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7.5, 1.5, 7.5, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                FontFamily = UiFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
            },
        };
    }

    private static Border CreateIslandShell(double width, double cornerRadius, Thickness padding, bool hc, UIElement child)
    {
        return new Border
        {
            Width = width,
            Background = hc ? SystemColors.WindowBrush : IslandBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : IslandBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = padding,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Child = child,
        };
    }

    private static FrameworkElement BuildJapaneseStudyIsland(bool hc)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var album = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = hc ? SystemColors.HighlightBrush : AlbumArtBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE8D6",
                FontFamily = IconFont,
                FontSize = 11,
                Foreground = hc ? SystemColors.HighlightTextBrush : PastelNoteFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        grid.Children.Add(album);

        var lyricStack = new StackPanel
        {
            Margin = new Thickness(9, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var primaryLine = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 10.2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var primaryBrush = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg;
        var mintBrush = hc ? SystemColors.HighlightBrush : MintFg;
        primaryLine.Inlines.Add(new Run("冬の寒さ") { Foreground = primaryBrush, FontWeight = FontWeights.Medium });
        primaryLine.Inlines.Add(new Run("（さむさ）") { Foreground = mintBrush, FontWeight = FontWeights.SemiBold });
        primaryLine.Inlines.Add(new Run("が溶けた") { Foreground = primaryBrush, FontWeight = FontWeights.Medium });

        var secondaryLine = new TextBlock
        {
            Text = Pick("Winter's chill melted", "冬日寒意已消融"),
            FontFamily = UiFont,
            FontSize = 9,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        lyricStack.Children.Add(primaryLine);
        lyricStack.Children.Add(secondaryLine);
        Grid.SetColumn(lyricStack, 1);
        grid.Children.Add(lyricStack);

        var barsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 14,
        };
        double[] barHeights = [6.5, 13, 9.5, 5.5];
        for (var i = 0; i < barHeights.Length; i++)
        {
            barsPanel.Children.Add(new Border
            {
                Width = 2.4,
                Height = barHeights[i],
                CornerRadius = new CornerRadius(1.2),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(i == 0 ? 0 : 2.2, 0, 0, 0),
                Background = hc
                    ? SystemColors.HighlightBrush
                    : (i is 1 or 2 ? MintFg : IslandSecondaryFg),
            });
        }
        Grid.SetColumn(barsPanel, 2);
        grid.Children.Add(barsPanel);

        return CreateIslandShell(320, 18, new Thickness(9, 6, 11, 6), hc, grid);
    }

    private static FrameworkElement BuildRamClockIsland(bool hc)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var clockCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        clockCluster.Children.Add(new TextBlock
        {
            Text = "\uE823",
            FontFamily = IconFont,
            FontSize = 11.5,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5.5, 0),
        });
        clockCluster.Children.Add(new TextBlock
        {
            Text = "19:47",
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        clockCluster.Children.Add(new TextBlock
        {
            Text = "12/24",
            FontFamily = UiFont,
            FontSize = 9.5,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 1, 0, 0),
        });
        grid.Children.Add(clockCluster);

        var divider = new Border
        {
            Width = 1,
            Height = 16,
            Background = hc ? SystemColors.ControlDarkBrush : IslandDividerBg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
        };
        Grid.SetColumn(divider, 2);
        grid.Children.Add(divider);

        var btnContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        btnContent.Children.Add(new Path
        {
            Data = LightningGeometry,
            Fill = hc ? SystemColors.HighlightTextBrush : MintFg,
            Width = 8,
            Height = 10,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        });
        btnContent.Children.Add(new TextBlock
        {
            Text = Pick("Clean RAM", "清理内存"),
            FontFamily = UiFont,
            FontSize = 10,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.HighlightTextBrush : MintFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var cleanChip = new Border
        {
            Background = hc ? SystemColors.HighlightBrush : EmeraldChipBg,
            BorderBrush = hc ? SystemColors.HighlightBrush : EmeraldChipBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(8.5, 3, 9, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = btnContent,
        };
        Grid.SetColumn(cleanChip, 3);
        grid.Children.Add(cleanChip);

        return CreateIslandShell(296, 18, new Thickness(12, 6, 8, 6), hc, grid);
    }

    private static FrameworkElement BuildRamStandaloneIsland(bool hc)
    {
        var stack = new StackPanel();

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleCluster.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = hc ? SystemColors.HighlightBrush : EmeraldPulse,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        titleCluster.Children.Add(new TextBlock
        {
            Text = Pick("RAM Cleaner", "内存清理"),
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleCluster.Children.Add(new TextBlock
        {
            Text = "10.9 / 16 GB",
            FontFamily = UiFont,
            FontSize = 9.2,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0.5, 0, 0),
        });
        topRow.Children.Add(titleCluster);

        var pctBadge = new Border
        {
            Background = hc ? SystemColors.HighlightBrush : EmeraldChipBg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "68%",
                FontFamily = UiFont,
                FontSize = 9.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = hc ? SystemColors.HighlightTextBrush : MintFg,
            },
        };
        Grid.SetColumn(pctBadge, 1);
        topRow.Children.Add(pctBadge);
        stack.Children.Add(topRow);

        var bar = BuildProgressBar(68, hc ? SystemColors.HighlightBrush : TealFill, hc, height: 5);
        bar.Margin = new Thickness(0, 7.5, 0, 8);
        stack.Children.Add(bar);

        var bottomRow = new Grid();
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bottomRow.Children.Add(new TextBlock
        {
            Text = Pick("No UAC · Safe trim", "零提权 · 安全整理"),
            FontFamily = UiFont,
            FontSize = 9,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var actionChip = new Border
        {
            Background = hc ? SystemColors.HighlightBrush : EmeraldChipBg,
            BorderBrush = hc ? SystemColors.HighlightBrush : EmeraldChipBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8.5, 2, 8.5, 2),
            Child = new TextBlock
            {
                Text = Pick("Clean memory", "一键清理内存"),
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.HighlightTextBrush : MintFg,
            },
        };
        Grid.SetColumn(actionChip, 1);
        bottomRow.Children.Add(actionChip);
        stack.Children.Add(bottomRow);

        return CreateIslandShell(320, 15, new Thickness(12, 8.5, 12, 9), hc, stack);
    }

    private static FrameworkElement BuildCodexQuotaIsland(bool hc)
    {
        var stack = new StackPanel();

        // Top row: pulse + Codex Quota + Team pill | GPT-6.3 chip
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pulseHost = new Grid { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        pulseHost.Children.Add(new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = hc ? SystemColors.ControlDarkBrush : EmeraldHalo,
        });
        pulseHost.Children.Add(new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = hc ? SystemColors.HighlightBrush : EmeraldPulse,
        });
        leftHeader.Children.Add(pulseHost);
        leftHeader.Children.Add(new TextBlock
        {
            Text = "Codex Quota",
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        leftHeader.Children.Add(new Border
        {
            Background = hc ? SystemColors.ControlBrush : IslandChipBg,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 0.5, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "Team",
                FontFamily = UiFont,
                FontSize = 8.8,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            },
        });
        header.Children.Add(leftHeader);

        var modelChip = new Border
        {
            Background = hc ? SystemColors.ControlBrush : IslandChipBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : IslandChipBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "GPT-6.3",
                FontFamily = UiFont,
                FontSize = 8.8,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            },
        };
        Grid.SetColumn(modelChip, 1);
        header.Children.Add(modelChip);
        stack.Children.Add(header);

        // Middle row: 2 side-by-side quota pool sub-cards
        var pools = new Grid { Margin = new Thickness(0, 6.5, 0, 6.5) };
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pool5h = BuildQuotaSubCard("5h", 84, hc ? SystemColors.HighlightBrush : EmeraldFill, hc);
        var pool7d = BuildQuotaSubCard("7d", 62, hc ? SystemColors.HighlightBrush : EmeraldFill, hc);
        Grid.SetColumn(pool7d, 2);
        pools.Children.Add(pool5h);
        pools.Children.Add(pool7d);
        stack.Children.Add(pools);

        // Bottom row: multi-account pill switcher
        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var switcherTrack = new Border
        {
            Background = hc ? SystemColors.ControlBrush : IslandSegmentBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : IslandSegmentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2, 1.5, 2, 1.5),
        };
        var switcherPanel = new StackPanel { Orientation = Orientation.Horizontal };

        var activeAcctContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        activeAcctContent.Children.Add(new Ellipse
        {
            Width = 4.5,
            Height = 4.5,
            Fill = hc ? SystemColors.HighlightTextBrush : EmeraldFill,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        });
        activeAcctContent.Children.Add(new TextBlock
        {
            Text = Pick("Main", "主号"),
            FontFamily = UiFont,
            FontSize = 9.2,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.HighlightTextBrush : IslandPrimaryFg,
        });
        switcherPanel.Children.Add(new Border
        {
            Background = hc ? SystemColors.HighlightBrush : IslandSegmentActiveBg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            Child = activeAcctContent,
        });
        switcherPanel.Children.Add(new TextBlock
        {
            Text = Pick("Alt", "副号"),
            FontFamily = UiFont,
            FontSize = 9,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 6, 0),
        });
        switcherTrack.Child = switcherPanel;
        footer.Children.Add(switcherTrack);

        var resetHint = new TextBlock
        {
            Text = Pick("Resets in 2h", "2 小时后重置"),
            FontFamily = UiFont,
            FontSize = 8.6,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(resetHint, 1);
        footer.Children.Add(resetHint);
        stack.Children.Add(footer);

        return CreateIslandShell(332, 15, new Thickness(11, 8, 11, 8), hc, stack);
    }

    private static FrameworkElement BuildQuotaSampleIsland(bool hc)
    {
        var stack = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Border
        {
            Background = hc ? SystemColors.HighlightBrush : SampleBadgeBg,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5.5, 1, 5.5, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Pick("Sample", "样例"),
                FontFamily = UiFont,
                FontSize = 9.2,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.HighlightTextBrush : MintFg,
            },
        });
        left.Children.Add(new TextBlock
        {
            Text = Pick("Codex Sample", "Codex 样例"),
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        });
        header.Children.Add(left);

        var readOnlyLabel = new TextBlock
        {
            Text = Pick("Read-only", "只读"),
            FontFamily = UiFont,
            FontSize = 8.8,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(readOnlyLabel, 1);
        header.Children.Add(readOnlyLabel);
        stack.Children.Add(header);

        var pools = new Grid { Margin = new Thickness(0, 6.5, 0, 6) };
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        pools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sample5h = BuildQuotaSubCard("5h", 72, hc ? SystemColors.HighlightBrush : TealFill, hc);
        var sample7d = BuildQuotaSubCard("7d", 45, hc ? SystemColors.HighlightBrush : TealFill, hc);
        Grid.SetColumn(sample7d, 2);
        pools.Children.Add(sample5h);
        pools.Children.Add(sample7d);
        stack.Children.Add(pools);

        stack.Children.Add(new TextBlock
        {
            Text = Pick("Offline demo data", "离线模拟数据"),
            FontFamily = UiFont,
            FontSize = 8.8,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
        });

        return CreateIslandShell(316, 15, new Thickness(11, 8, 11, 8), hc, stack);
    }

    private static FrameworkElement BuildSedentaryIsland(bool hc)
    {
        var stack = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = hc ? SystemColors.HighlightBrush : AmberDot,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        left.Children.Add(new TextBlock
        {
            Text = Pick("Stand-up reminder", "久坐提醒"),
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(left);

        var elapsed = new TextBlock
        {
            Text = Pick("42 / 45 min focused", "已专注 42 / 45 分钟"),
            FontFamily = UiFont,
            FontSize = 9.2,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : AmberText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(elapsed, 1);
        header.Children.Add(elapsed);
        stack.Children.Add(header);

        var bar = BuildProgressBar(93, hc ? SystemColors.HighlightBrush : AmberDot, hc, height: 5);
        bar.Margin = new Thickness(0, 7.5, 0, 8);
        stack.Children.Add(bar);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        footer.Children.Add(new TextBlock
        {
            Text = Pick("Auto-resets when away", "离开键鼠自动清零"),
            FontFamily = UiFont,
            FontSize = 8.8,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var breakChip = new Border
        {
            Background = hc ? SystemColors.HighlightBrush : AmberChipBg,
            BorderBrush = hc ? SystemColors.HighlightBrush : AmberChipBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8.5, 2, 8.5, 2),
            Child = new TextBlock
            {
                Text = Pick("Take a break", "休息一下"),
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.HighlightTextBrush : AmberChipFg,
            },
        };
        Grid.SetColumn(breakChip, 1);
        footer.Children.Add(breakChip);
        stack.Children.Add(footer);

        return CreateIslandShell(320, 15, new Thickness(12, 8.5, 12, 8.5), hc, stack);
    }

    private static FrameworkElement BuildQuickNotesIsland(bool hc)
    {
        var stack = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var segTrack = new Border
        {
            Background = hc ? SystemColors.ControlBrush : IslandSegmentBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : IslandSegmentBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2, 1.5, 2, 1.5),
        };
        var segPanel = new StackPanel { Orientation = Orientation.Horizontal };
        segPanel.Children.Add(new Border
        {
            Background = hc ? SystemColors.HighlightBrush : IslandSegmentActiveBg,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 1.5, 8, 1.5),
            Child = new TextBlock
            {
                Text = Pick("To-do", "待办"),
                FontFamily = UiFont,
                FontSize = 9.5,
                FontWeight = FontWeights.Medium,
                Foreground = hc ? SystemColors.HighlightTextBrush : IslandPrimaryFg,
            },
        });
        segPanel.Children.Add(new TextBlock
        {
            Text = Pick("Notes", "便签"),
            FontFamily = UiFont,
            FontSize = 9.5,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 7, 0),
        });
        segTrack.Child = segPanel;
        header.Children.Add(segTrack);

        var countText = new TextBlock
        {
            Text = "1 / 2",
            FontFamily = UiFont,
            FontSize = 8.8,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandMutedFg,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(countText, 1);
        header.Children.Add(countText);
        stack.Children.Add(header);

        var list = new StackPanel { Margin = new Thickness(2, 7, 2, 0) };
        list.Children.Add(BuildChecklistRow(
            done: true,
            text: Pick("Check release list", "检查发版清单"),
            hc: hc));
        var openRow = BuildChecklistRow(
            done: false,
            text: Pick("Polish plugin guide", "整理插件说明"),
            hc: hc);
        openRow.Margin = new Thickness(0, 4.5, 0, 0);
        list.Children.Add(openRow);
        stack.Children.Add(list);

        return CreateIslandShell(316, 15, new Thickness(11, 8, 11, 8.5), hc, stack);
    }

    private static StackPanel BuildChecklistRow(bool done, string text, bool hc)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Border box;
        if (done)
        {
            box = new Border
            {
                Width = 11.5,
                Height = 11.5,
                CornerRadius = new CornerRadius(3),
                Background = hc ? SystemColors.HighlightBrush : EmeraldFill,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
                Child = new Path
                {
                    Data = CheckmarkGeometry,
                    Stroke = hc ? SystemColors.HighlightTextBrush : IslandPrimaryFg,
                    StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = 8.5,
                    Height = 8.5,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }
        else
        {
            box = new Border
            {
                Width = 11.5,
                Height = 11.5,
                CornerRadius = new CornerRadius(3),
                BorderBrush = hc ? SystemColors.ControlTextBrush : IslandCheckboxBorder,
                BorderThickness = new Thickness(1.2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
            };
        }
        row.Children.Add(box);

        var label = new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 9.8,
            FontWeight = done ? FontWeights.Normal : FontWeights.Medium,
            Foreground = hc
                ? SystemColors.ControlTextBrush
                : (done ? IslandMutedFg : IslandPrimaryFg),
            TextDecorations = done ? TextDecorations.Strikethrough : null,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        row.Children.Add(label);
        return row;
    }

    private static FrameworkElement BuildExternalIsland(
        string name,
        string summary,
        bool hasRightSplit,
        ImageSource? icon,
        bool hc)
    {
        var cardStack = new StackPanel();

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        UIElement iconInner;
        if (icon is not null)
        {
            var img = new Image
            {
                Source = icon,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconInner = img;
        }
        else
        {
            iconInner = new TextBlock
            {
                Text = "\uEA86",
                FontFamily = IconFont,
                FontSize = 10.5,
                Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var iconFrame = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = hc ? SystemColors.ControlBrush : IslandChipBg,
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconInner,
        };
        topRow.Children.Add(iconFrame);

        var titleText = new TextBlock
        {
            Text = name,
            FontFamily = UiFont,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandPrimaryFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 6, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        Grid.SetColumn(titleText, 1);
        topRow.Children.Add(titleText);

        var liveBadge = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        liveBadge.Children.Add(new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = hc ? SystemColors.HighlightBrush : TealFill,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        });
        liveBadge.Children.Add(new TextBlock
        {
            Text = Pick("Live", "已接入"),
            FontFamily = UiFont,
            FontSize = 8.6,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(liveBadge, 2);
        topRow.Children.Add(liveBadge);
        cardStack.Children.Add(topRow);

        cardStack.Children.Add(new TextBlock
        {
            Text = summary,
            FontFamily = UiFont,
            FontSize = 9.2,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            Margin = new Thickness(0, 5.5, 0, 7),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        });

        cardStack.Children.Add(BuildProgressBar(66, hc ? SystemColors.HighlightBrush : SkyFill, hc, height: 4));

        var mainCard = CreateIslandShell(hasRightSplit ? 256 : 316, 15, new Thickness(11, 8.5, 11, 9), hc, cardStack);
        if (!hasRightSplit)
            return mainCard;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(mainCard);

        var ringHost = new Grid { Width = 17, Height = 17, HorizontalAlignment = HorizontalAlignment.Center };
        ringHost.Children.Add(new Ellipse
        {
            Width = 16,
            Height = 16,
            Stroke = hc ? SystemColors.ControlDarkBrush : IslandTrackBg,
            StrokeThickness = 2.2,
        });
        ringHost.Children.Add(new Path
        {
            Data = RightSlotArcGeometry,
            Stroke = hc ? SystemColors.HighlightBrush : TealFill,
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
        });

        var bubbleStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        bubbleStack.Children.Add(ringHost);
        bubbleStack.Children.Add(new TextBlock
        {
            Text = Pick("Right", "微胶囊"),
            FontFamily = UiFont,
            FontSize = 8,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2.5, 0, 0),
        });

        var rightBubble = CreateIslandShell(56, 13, new Thickness(5, 5, 5, 5), hc, bubbleStack);
        rightBubble.Height = 46;
        rightBubble.Margin = new Thickness(7, 0, 0, 0);
        rightBubble.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(rightBubble);
        return row;
    }

    private static Border BuildQuotaSubCard(string label, int percent, Brush fillBrush, bool hc)
    {
        var inner = new StackPanel();

        var top = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        top.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiFont,
            FontSize = 9.2,
            Foreground = hc ? SystemColors.ControlTextBrush : IslandSecondaryFg,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var pctText = new TextBlock
        {
            Text = $"{percent}%",
            FontFamily = UiFont,
            FontSize = 9.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = hc ? SystemColors.ControlTextBrush : fillBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(pctText, 1);
        top.Children.Add(pctText);
        inner.Children.Add(top);

        inner.Children.Add(BuildProgressBar(percent, fillBrush, hc, height: 3.8));

        return new Border
        {
            Background = hc ? SystemColors.ControlBrush : IslandSubCardBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : Brushes.Transparent,
            BorderThickness = hc ? new Thickness(1) : new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7.5, 4.5, 7.5, 5.5),
            Child = inner,
        };
    }

    private static Border BuildProgressBar(int percent, Brush fillBrush, bool hc, double height)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        var radius = height / 2.0;

        var barGrid = new Grid { Height = height };
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - clamped, GridUnitType.Star) });

        if (clamped > 0)
        {
            barGrid.Children.Add(new Border
            {
                Background = fillBrush,
                CornerRadius = new CornerRadius(radius),
            });
        }

        return new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(radius),
            Background = hc ? SystemColors.ControlDarkBrush : IslandTrackBg,
            Child = barGrid,
        };
    }

    private static FrameworkElement BuildToolbarHint(PluginPreviewMode mode, bool hc)
    {
        if (mode == PluginPreviewMode.ClockEmbedded)
        {
            return new TextBlock
            {
                Text = Pick("Lives inside Clock pill — no extra tile", "随时间胶囊显示，不占工具栏格子"),
                FontFamily = UiFont,
                FontSize = 9.5,
                Foreground = hc ? SystemColors.ControlTextBrush : HintFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 7, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 7, 0, 0),
        };

        var dotsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        for (var i = 0; i < 3; i++)
        {
            dotsPanel.Children.Add(new Ellipse
            {
                Width = 4.5,
                Height = 4.5,
                Fill = hc ? SystemColors.ControlDarkBrush : MiniBarMutedDot,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 1 : 4, 0, 0, 0),
            });
        }

        var isDedicated = mode == PluginPreviewMode.DedicatedModule;
        var activeCell = new Border
        {
            Width = isDedicated ? 18 : 20,
            Height = 13.5,
            CornerRadius = new CornerRadius(4.5),
            Margin = new Thickness(5, 0, 1, 0),
            Background = hc
                ? SystemColors.HighlightBrush
                : (isDedicated ? MiniBarDedicatedBg : MiniBarHubBg),
            BorderBrush = hc
                ? SystemColors.HighlightBrush
                : (isDedicated ? MiniBarDedicatedBorder : MiniBarHubBorder),
            BorderThickness = new Thickness(1),
            Child = isDedicated
                ? new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = hc ? SystemColors.HighlightTextBrush : MintFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
                : new TextBlock
                {
                    Text = "\uEA86",
                    FontFamily = IconFont,
                    FontSize = 8.5,
                    Foreground = hc ? SystemColors.HighlightTextBrush : IslandPrimaryFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
        };
        dotsPanel.Children.Add(activeCell);

        var miniCapsule = new Border
        {
            Background = hc ? SystemColors.WindowBrush : MiniBarBg,
            BorderBrush = hc ? SystemColors.ControlDarkBrush : MiniBarBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9.5),
            Padding = new Thickness(6, 2.5, 5, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = dotsPanel,
        };
        row.Children.Add(miniCapsule);

        row.Children.Add(new TextBlock
        {
            Text = isDedicated
                ? Pick("Own tile in right-click toolbar", "右键工具栏拥有独立格子")
                : Pick("Grouped in Plugins toolbar tile", "归入右键工具栏「插件」格子"),
            FontFamily = UiFont,
            FontSize = 9.5,
            Foreground = hc ? SystemColors.ControlTextBrush : HintFg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        return row;
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateAlbumArtBrush()
    {
        var brush = new LinearGradientBrush(
            Color.FromRgb(0xF6, 0xD5, 0xC8),
            Color.FromRgb(0xD6, 0xC8, 0xF5),
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Geometry FrozenGeometry(string pathData)
    {
        var g = Geometry.Parse(pathData);
        g.Freeze();
        return g;
    }
}
