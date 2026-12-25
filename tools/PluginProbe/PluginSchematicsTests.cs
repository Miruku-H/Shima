using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class PluginSchematicsTests
{
    private const double CardWidth = 560;
    private const double MinHeight = 84;
    private const double MaxHeight = 185;
    private const string ShotEnvVar = "SHIMA_EXPORT_SCHEMATICS_SHOT";
    private static string DefaultShotPath => Path.Combine(Path.GetTempPath(), "shima-plugin-previews.png");

    private sealed record BuiltInCase(string Label, string PluginId, PluginPreviewMode Mode, bool RamClockOnly = false);

    private static readonly BuiltInCase[] BuiltInCases =
    [
        new("Japanese Furigana", JapaneseStudyPlugin.Id, PluginPreviewMode.DedicatedModule),
        new("RAM Cleaner (Clock)", RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, RamClockOnly: true),
        new("RAM Cleaner (Standalone)", RamCleanerPlugin.Id, PluginPreviewMode.DedicatedModule, RamClockOnly: false),
        new("Codex Quota", CodexPackage.Id, PluginPreviewMode.DedicatedModule),
        new("Codex Sample", QuotaSample.Id, PluginPreviewMode.GroupedHub),
        new("Sedentary Reminder", SedentaryReminderPlugin.Id, PluginPreviewMode.DedicatedModule),
        new("Quick Notes", QuickNotesPlugin.Id, PluginPreviewMode.GroupedHub),
    ];

    public static void Run()
    {
        var originalLanguage = Loc.Current;
        try
        {
            VerifyModePillLabels();
            VerifyLanguageSuite(UiLanguage.Zh);
            VerifyLanguageSuite(UiLanguage.En);
            VerifyAliasAndFallbackIds();

            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ShotEnvVar)))
            {
                ExportContactSheetZh();
            }

            Console.WriteLine("PASS Plugin Preview Schematics · 6 built-ins (both RAM modes) + community + ZH/EN + layout bounds");
        }
        finally
        {
            Loc.SetLanguage(originalLanguage, notify: false);
        }
    }

    private static void VerifyModePillLabels()
    {
        var modes = Enum.GetValues<PluginPreviewMode>();
        Check(modes.Length == 3, "PluginPreviewMode has 3 modes");

        foreach (var lang in new[] { UiLanguage.Zh, UiLanguage.En })
        {
            Loc.SetLanguage(lang, notify: false);
            var labels = modes.Select(PluginPreviewSchematics.ModePillLabel).ToArray();
            Check(labels.All(s => !string.IsNullOrWhiteSpace(s)), $"ModePillLabel non-empty ({lang})");
            Check(labels.Distinct(StringComparer.Ordinal).Count() == modes.Length,
                $"ModePillLabel distinct across 3 modes ({lang}): {string.Join(" / ", labels)}");
        }

        Loc.SetLanguage(UiLanguage.Zh, notify: false);
        var zhDedicated = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.DedicatedModule);
        var zhClock = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.ClockEmbedded);
        var zhHub = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.GroupedHub);

        Loc.SetLanguage(UiLanguage.En, notify: false);
        var enDedicated = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.DedicatedModule);
        var enClock = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.ClockEmbedded);
        var enHub = PluginPreviewSchematics.ModePillLabel(PluginPreviewMode.GroupedHub);

        Check(zhDedicated != enDedicated && zhClock != enClock && zhHub != enHub,
            "ModePillLabel differs between ZH and EN");
    }

    private static void VerifyLanguageSuite(UiLanguage language)
    {
        Loc.SetLanguage(language, notify: false);
        var expectedCaption = language == UiLanguage.Zh ? "灵动岛示意图" : "Island preview";

        foreach (var item in BuiltInCases)
        {
            var element = PluginPreviewSchematics.CreateBuiltInPreview(item.PluginId, item.Mode, item.RamClockOnly);
            var meta = PluginPreviewSchematics.GetMetadata(element);
            Check(meta is not null, $"{item.Label} ({language}) exposes PluginPreviewMetadata");
            Check(meta!.PluginId == item.PluginId, $"{item.Label} ({language}) pluginId matches");
            Check(meta.Mode == item.Mode, $"{item.Label} ({language}) mode matches");
            Check(meta.Caption == expectedCaption, $"{item.Label} ({language}) caption = {meta.Caption}");
            Check(meta.ModeBadgeText == PluginPreviewSchematics.ModePillLabel(item.Mode),
                $"{item.Label} ({language}) mode pill = {meta.ModeBadgeText}");
            Check(meta.RamClockOnly == item.RamClockOnly, $"{item.Label} ({language}) ramClockOnly flag");

            var (w, h) = MeasureAndVerifyBounds(element, $"{item.Label} ({language})");
            VerifyTextsPresent(element, expectedCaption, meta.ModeBadgeText, $"{item.Label} ({language})");
            Console.WriteLine($"  [{language}] {item.Label}: {w:F1}x{h:F1}");
        }

        var icon = CreateSampleIcon();
        var externalCases = new[]
        {
            (Label: "External (no split, no icon)", Name: "Pomodoro Focus", Summary: (string?)"Track focus cycles & break intervals on the island.", Split: false, Mode: PluginPreviewMode.GroupedHub, Icon: (ImageSource?)null),
            (Label: "External (right split + icon)", Name: "GitHub PR Pulse", Summary: (string?)"Live review queue, CI status & compact right capsule.", Split: true, Mode: PluginPreviewMode.DedicatedModule, Icon: (ImageSource?)icon),
            (Label: "External (null summary + long name)", Name: "Very Long Community Plugin Title That Should Truncate Cleanly Without Horizontal Overflow", Summary: (string?)null, Split: true, Mode: PluginPreviewMode.GroupedHub, Icon: (ImageSource?)icon),
        };

        foreach (var ext in externalCases)
        {
            var element = PluginPreviewSchematics.CreateExternalPreview(ext.Name, ext.Summary, ext.Split, ext.Mode, ext.Icon);
            var meta = PluginPreviewSchematics.GetMetadata(element);
            Check(meta is not null && meta.HasRightSplit == ext.Split && meta.Mode == ext.Mode,
                $"{ext.Label} ({language}) metadata");
            Check(meta!.Caption == expectedCaption && meta.ModeBadgeText == PluginPreviewSchematics.ModePillLabel(ext.Mode),
                $"{ext.Label} ({language}) localized header & pill");

            var (w, h) = MeasureAndVerifyBounds(element, $"{ext.Label} ({language})");
            VerifyTextsPresent(element, expectedCaption, meta.ModeBadgeText, $"{ext.Label} ({language})");
            Console.WriteLine($"  [{language}] {ext.Label}: {w:F1}x{h:F1}");
        }
    }

    private static void VerifyAliasAndFallbackIds()
    {
        Loc.SetLanguage(UiLanguage.Zh, notify: false);
        var jpAlias = PluginPreviewSchematics.CreateBuiltInPreview("japanese-study", PluginPreviewMode.DedicatedModule);
        MeasureAndVerifyBounds(jpAlias, "Alias japanese-study");

        var sampleAlias = PluginPreviewSchematics.CreateBuiltInPreview("quota-sample", PluginPreviewMode.GroupedHub);
        MeasureAndVerifyBounds(sampleAlias, "Alias quota-sample");

        var unknown = PluginPreviewSchematics.CreateBuiltInPreview("custom-unknown-id", PluginPreviewMode.GroupedHub);
        var meta = PluginPreviewSchematics.GetMetadata(unknown);
        Check(meta is not null && meta.PluginId == "custom-unknown-id", "Unknown built-in ID falls back gracefully");
        MeasureAndVerifyBounds(unknown, "Unknown ID fallback");
    }

    private static (double Width, double Height) MeasureAndVerifyBounds(FrameworkElement element, string label)
    {
        var host = new Border
        {
            Width = CardWidth,
            Background = Brushes.Transparent,
            Child = element,
        };
        host.Measure(new Size(CardWidth, double.PositiveInfinity));
        var desiredHeight = host.DesiredSize.Height;
        Check(double.IsFinite(desiredHeight) && desiredHeight > 0, $"{label} finite positive DesiredHeight ({desiredHeight:F1})");

        host.Arrange(new Rect(0, 0, CardWidth, desiredHeight));
        host.UpdateLayout();

        var actualW = element.ActualWidth;
        var actualH = element.ActualHeight;
        Check(double.IsFinite(actualW) && actualW > 0 && actualW <= CardWidth + 0.5,
            $"{label} ActualWidth in (0, {CardWidth}]: {actualW:F1}");
        Check(double.IsFinite(actualH) && actualH >= MinHeight && actualH <= MaxHeight,
            $"{label} ActualHeight in [{MinHeight}, {MaxHeight}]: {actualH:F1}");

        // Verify no descendant overflows horizontally outside the card width
        var maxChildRight = FindMaxDescendantRight(element, element);
        Check(maxChildRight <= actualW + 1.0,
            $"{label} zero horizontal overflow (maxChildRight={maxChildRight:F1} <= {actualW:F1})");

        return (actualW, actualH);
    }

    private static double FindMaxDescendantRight(Visual root, Visual current)
    {
        var maxRight = 0.0;
        if (current is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
        {
            var topLeft = fe.TransformToAncestor(root).Transform(new Point(0, 0));
            maxRight = Math.Max(maxRight, topLeft.X + fe.ActualWidth);
        }

        var count = VisualTreeHelper.GetChildrenCount(current);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(current, i) is Visual child)
                maxRight = Math.Max(maxRight, FindMaxDescendantRight(root, child));
        }

        return maxRight;
    }

    private static void VerifyTextsPresent(DependencyObject root, string caption, string badge, string label)
    {
        var texts = new List<string>();
        CollectText(root, texts);
        Check(texts.Contains(caption), $"{label} contains caption '{caption}'");
        Check(texts.Contains(badge), $"{label} contains mode pill '{badge}'");
    }

    private static void CollectText(DependencyObject node, List<string> acc)
    {
        if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            acc.Add(tb.Text);

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            CollectText(VisualTreeHelper.GetChild(node, i), acc);
    }

    private static ImageSource CreateSampleIcon()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)),
            null,
            new EllipseGeometry(new Point(8, 8), 7, 7)));
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x13)),
            null,
            new RectangleGeometry(new Rect(5.5, 5.5, 5, 5), 1.5, 1.5)));
        var drawing = new DrawingImage(group);
        drawing.Freeze();
        return drawing;
    }

    private static void ExportContactSheetZh()
    {
        Loc.SetLanguage(UiLanguage.Zh, notify: false);
        var envVal = Environment.GetEnvironmentVariable(ShotEnvVar)?.Trim();
        var outputPath = !string.IsNullOrEmpty(envVal) && envVal.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? envVal
            : DefaultShotPath;

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var bgCream = new SolidColorBrush(Color.FromRgb(0xFA, 0xF9, 0xF5));
        var cardBg = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        var cardBorder = new SolidColorBrush(Color.FromRgb(0xE4, 0xE0, 0xD2));
        var titleFg = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x13));
        var subFg = new SolidColorBrush(Color.FromRgb(0x6B, 0x68, 0x5E));

        var items = new (string Title, FrameworkElement Preview)[]
        {
            ("1. 日语初学者注音 · 独立模块",
                PluginPreviewSchematics.CreateBuiltInPreview(JapaneseStudyPlugin.Id, PluginPreviewMode.DedicatedModule)),
            ("2. 内存清理 · 时钟内嵌（默认）",
                PluginPreviewSchematics.CreateBuiltInPreview(RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, ramClockOnly: true)),
            ("3. 内存清理 · 独立插件卡片",
                PluginPreviewSchematics.CreateBuiltInPreview(RamCleanerPlugin.Id, PluginPreviewMode.DedicatedModule, ramClockOnly: false)),
            ("4. Codex 额度监控 · 独立模块",
                PluginPreviewSchematics.CreateBuiltInPreview(CodexPackage.Id, PluginPreviewMode.DedicatedModule)),
            ("5. Codex 额度样例 · 插件合集",
                PluginPreviewSchematics.CreateBuiltInPreview(QuotaSample.Id, PluginPreviewMode.GroupedHub)),
            ("6. 久坐提醒 · 独立模块",
                PluginPreviewSchematics.CreateBuiltInPreview(SedentaryReminderPlugin.Id, PluginPreviewMode.DedicatedModule)),
            ("7. 待办与速记 · 插件合集",
                PluginPreviewSchematics.CreateBuiltInPreview(QuickNotesPlugin.Id, PluginPreviewMode.GroupedHub)),
            ("8. 社区插件（含右侧微胶囊）· 插件合集",
                PluginPreviewSchematics.CreateExternalPreview(
                    "GitHub PR Pulse",
                    "实时追踪待审 PR 与 CI 状态，支持右侧微胶囊常驻。",
                    hasRightSplit: true,
                    mode: PluginPreviewMode.GroupedHub,
                    icon: CreateSampleIcon())),
        };

        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CardWidth + 28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CardWidth + 28) });

        var rowCount = (items.Length + 1) / 2;
        for (var r = 0; r < rowCount; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < items.Length; i++)
        {
            var col = (i % 2) * 2;
            var row = i / 2;

            var cardStack = new StackPanel();
            cardStack.Children.Add(new TextBlock
            {
                Text = items[i].Title,
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = titleFg,
            });
            cardStack.Children.Add(items[i].Preview);

            var card = new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 12, 14, 14),
                Margin = new Thickness(0, 0, 0, 14),
                Child = cardStack,
            };
            Grid.SetColumn(card, col);
            Grid.SetRow(card, row);
            grid.Children.Add(card);
        }

        var rootStack = new StackPanel();
        rootStack.Children.Add(new TextBlock
        {
            Text = "Shima · 灵动岛插件示意图（纯 WPF 矢量 · 2× Contact Sheet）",
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleFg,
        });
        rootStack.Children.Add(new TextBlock
        {
            Text = "6 款内置插件（含内存清理双形态）+ 社区插件（含右侧微胶囊） · 560 DIP 卡片宽 · 0% 静止 CPU",
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 11.5,
            Foreground = subFg,
            Margin = new Thickness(0, 3, 0, 0),
        });
        rootStack.Children.Add(grid);

        var sheetWidth = (CardWidth + 28) * 2 + 16 + 48;
        var sheet = new Border
        {
            Width = sheetWidth,
            Background = bgCream,
            Padding = new Thickness(24, 20, 24, 14),
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            Child = rootStack,
        };
        TextOptions.SetTextFormattingMode(sheet, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(sheet, TextRenderingMode.Grayscale);

        sheet.Measure(new Size(sheetWidth, double.PositiveInfinity));
        var sheetHeight = Math.Ceiling(sheet.DesiredSize.Height);
        sheet.Arrange(new Rect(0, 0, sheetWidth, sheetHeight));
        sheet.UpdateLayout();

        var bmp = new RenderTargetBitmap(
            (int)Math.Ceiling(sheetWidth * 2),
            (int)Math.Ceiling(sheetHeight * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        bmp.Render(sheet);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
        Console.WriteLine($"SHOT {outputPath} ({sheetWidth:F0}x{sheetHeight:F0} @ 192 DPI)");
    }
}
