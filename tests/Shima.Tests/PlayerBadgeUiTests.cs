using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Rendering;

namespace Shima.Tests;

/// <summary>
/// Option B 展开音乐卡片右上角播放平台图标 WPF UI 专项回归测试与 2x 离屏视觉验收套件：
/// 1. 显示边界：仅展开音乐卡且 SourceAppIcon 非空时显示 20×20 徽章；浏览器/未命中白名单及非音乐卡（时钟/天气/电池/插件）与空态均 Collapsed 占 0px 且零残留；
/// 2. 并排共生：普通曲目徽章贴右对齐，艺人专属徽章（KAF K01 / Miku / AW / Day'light）可见时精准左移 8 DIP 并排且垂直居中，零遮挡封面；
/// 3. 跑马灯/标题预算：UpdateExpandedMarqueeBudgets 精确扣除单徽章（30 DIP）、单艺人章（38 DIP）与双章并排（66 DIP）宽度，超长歌名/副标题零重叠；
/// 4. 深浅自适应细描边：0.75px G3 圆角细环在深色岛（#1AFFFFFF）与浅色白岛（#24000000）之间干净切换，白底 Apple Music 图标在白岛上边缘清晰；
/// 5. 零闲置开销：稳定态无常驻渲染钩子（IsRenderHooked == false），无额外计时器；
/// 6. 可选导出 5 态真实 2x WPF 离屏验收截图（传入 shotDir 或设置环境变量 SHIMA_BADGE_SHOT_DIR）。
/// </summary>
public sealed class PlayerBadgeUiTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(PlayerBadgeUiTests), () => Run(), output);

    private const double ShotScale = 2.0;
    private const string AppleMusicAumid = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
    private const string NetEaseExe = "cloudmusic.exe";

    public static bool Run() => Run(Environment.GetEnvironmentVariable("SHIMA_BADGE_SHOT_DIR"));

    public static bool Run(string? shotDir)
    {
        Console.WriteLine("=== 展开音乐卡 Option B 平台图标 WPF UI 自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                fail++;
                Console.WriteLine($"  ✗ {name} —— {detail}");
            }
        }

        // 预留宽度纯公式断言（覆盖 4 种组合：无章 0 / 单平台 30 / 单艺人 38 / 双章并排 66）
        Check(
            "头部右侧预留宽度公式（0 / 30 / 38 / 66 DIP）精确匹配 Option B 设计",
            Math.Abs(IslandWindow.ComputeExpandedHeaderRightReserve(false, false) - 0.0) < 0.01
            && Math.Abs(IslandWindow.ComputeExpandedHeaderRightReserve(true, false) - 30.0) < 0.01
            && Math.Abs(IslandWindow.ComputeExpandedHeaderRightReserve(false, true) - 38.0) < 0.01
            && Math.Abs(IslandWindow.ComputeExpandedHeaderRightReserve(true, true) - 66.0) < 0.01,
            $"none={IslandWindow.ComputeExpandedHeaderRightReserve(false, false)}, badge={IslandWindow.ComputeExpandedHeaderRightReserve(true, false)}, emblem={IslandWindow.ComputeExpandedHeaderRightReserve(false, true)}, both={IslandWindow.ComputeExpandedHeaderRightReserve(true, true)}");

        var staResults = RunSta(() => ExecuteWpfChecks(shotDir));
        foreach (var (name, ok, detail) in staResults)
            Check(name, ok, detail);

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static List<(string Name, bool Ok, string Detail)> ExecuteWpfChecks(string? shotDir)
    {
        var results = new List<(string, bool, string)>();
        var win = new IslandWindow();

        try
        {
            var nowMs = 200_000L;
            win.ClockMsOverrideForTest = () => nowMs;
            win.TimelineSnapshotOverrideForTest = () => new MediaTimelineSnapshot(
                Position: TimeSpan.FromSeconds(102),
                Duration: TimeSpan.FromSeconds(240),
                CanSeek: true,
                IsPlaying: false);

            var appleIcon = MusicPlayerIconResolver.TryExtractLocalIcon(AppleMusicAumid, 96)
                ?? CreateSyntheticIcon(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x11, 0x11, 0x11));
            var netEaseIcon = MusicPlayerIconResolver.TryExtractLocalIcon(NetEaseExe, 96)
                ?? CreateSyntheticIcon(Color.FromRgb(0xE6, 0x00, 0x26), Color.FromRgb(0xFF, 0xFF, 0xFF));

            var kafCover = CreateCoverBitmap(Color.FromRgb(0x30, 0x24, 0x4E), Color.FromRgb(0xF0, 0x62, 0x92));
            var normalCover = CreateCoverBitmap(Color.FromRgb(0x1C, 0x3D, 0x7A), Color.FromRgb(0x4E, 0x8F, 0xE8));

            var baseMedia = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Priority = ActivityPriority.Normal,
                Title = "TWILIGHT",
                Subtitle = "RADWIMPS",
                Artwork = normalCover,
                AccentColor = Color.FromRgb(0x52, 0x9E, 0xFF),
                IsPlaying = false,
                HasTransportControls = true,
                Progress = 102.0 / 240.0,
                WantsMainSlot = true,
            };

            // 1. 深色岛 + 网易云单图标（无艺人徽章）
            win.SetLightSurfaceForTest(false, immediate: true);
            var netEaseNormal = baseMedia with
            {
                SourceAppId = NetEaseExe,
                SourceAppName = "网易云音乐",
                SourceAppIcon = netEaseIcon,
            };
            win.SetActivityForTest(netEaseNormal);
            win.ToggleExpanded();
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);

            var soloHeaderBounds = GetBoundsInHeader(win.ExpandedHeaderRow, win.ExpandedHeaderRow);
            var soloBadgeBounds = GetBoundsInHeader(win.ExpandedPlayerBadge, win.ExpandedHeaderRow);
            var soloArtBounds = GetBoundsInExpandedLayout(win.ExpandedArt, win.ExpandedLayout);
            var soloBadgeInLayout = GetBoundsInExpandedLayout(win.ExpandedPlayerBadge, win.ExpandedLayout);
            var soloRimColor = (win.ExpandedPlayerBadgeRim.Stroke as SolidColorBrush)?.Color;

            results.Add((
                "普通音乐曲目（网易云）右上角单独显示 20×20 平台徽章、贴右对齐、零遮挡封面且 Tooltip 正确",
                win.ExpandedPlayerBadge.Visibility == Visibility.Visible
                && win.ExpandedArtistEmblem.Visibility == Visibility.Collapsed
                && ReferenceEquals(win.ExpandedPlayerBadgeIcon.Source, netEaseIcon)
                && Equals(win.ExpandedPlayerBadge.ToolTip, "网易云音乐")
                && Math.Abs(win.ExpandedPlayerBadge.ActualWidth - 20.0) < 0.5
                && Math.Abs(win.ExpandedPlayerBadge.ActualHeight - 20.0) < 0.5
                && Math.Abs(soloHeaderBounds.Right - soloBadgeBounds.Right) <= 1.0
                && soloBadgeInLayout.Left >= soloArtBounds.Right + 16.0
                && Math.Abs(win.ExpandedPlayerBadgeRim.StrokeThickness - 0.75) < 0.01
                && soloRimColor == Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
                $"vis={win.ExpandedPlayerBadge.Visibility}, emblem={win.ExpandedArtistEmblem.Visibility}, size={win.ExpandedPlayerBadge.ActualWidth:F1}x{win.ExpandedPlayerBadge.ActualHeight:F1}, headerR={soloHeaderBounds.Right:F1}, badgeR={soloBadgeBounds.Right:F1}, artR={soloArtBounds.Right:F1}, badgeLayoutL={soloBadgeInLayout.Left:F1}, rim={soloRimColor}"));

            results.Add((
                "展开音乐卡带平台徽章进入稳定态后无活跃渲染钩子（0% 闲置 CPU）",
                !win.IsRenderHooked && !win.IsProgressTimerRunningForTest,
                $"IsRenderHooked={win.IsRenderHooked}, IsProgressTimerRunning={win.IsProgressTimerRunningForTest}"));

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                Directory.CreateDirectory(shotDir);
                RenderExpandedCardShot(
                    win,
                    Path.Combine(shotDir, "02-dark-netease-solo.png"),
                    darkBackdrop: false);
            }

            // 2. 深色岛 + Apple Music + KAF《Flower girl》（平台徽章 + K01 樱花徽章 8 DIP 并排）
            var kafApple = baseMedia with
            {
                Title = "Flower girl",
                Subtitle = "花譜 (KAF)",
                Artwork = kafCover,
                AccentColor = Color.FromRgb(0xF0, 0x8C, 0xAE),
                SourceAppId = AppleMusicAumid,
                SourceAppName = "Apple Music",
                SourceAppIcon = appleIcon,
            };
            win.SetActivityForTest(kafApple);
            StepUntilSettled(win, ref nowMs, maxFrames: 260);
            LayoutExpanded(win);

            var badgeBounds = GetBoundsInHeader(win.ExpandedPlayerBadge, win.ExpandedHeaderRow);
            var emblemBounds = GetBoundsInHeader(win.ExpandedArtistEmblem, win.ExpandedHeaderRow);
            var titleBounds = GetBoundsInHeader(win.ExpandedTitle, win.ExpandedHeaderRow);
            var gapBetween = emblemBounds.Left - badgeBounds.Right;
            var badgeCenterY = (badgeBounds.Top + badgeBounds.Bottom) * 0.5;
            var emblemCenterY = (emblemBounds.Top + emblemBounds.Bottom) * 0.5;

            results.Add((
                "KAF 专属徽章与 Apple Music 平台徽章同行并排：精准 8 DIP 间距、垂直居中、零重叠",
                win.ExpandedPlayerBadge.Visibility == Visibility.Visible
                && win.ExpandedArtistEmblem.Visibility == Visibility.Visible
                && win.ExpandedArtistEmblem.CurrentKindForTest == IslandWindow.ArtistIntroKind.Kaf
                && ReferenceEquals(win.ExpandedPlayerBadgeIcon.Source, appleIcon)
                && Equals(win.ExpandedPlayerBadge.ToolTip, "Apple Music")
                && Math.Abs(gapBetween - 8.0) <= 0.75
                && Math.Abs(badgeCenterY - emblemCenterY) <= 1.0
                && titleBounds.Right <= badgeBounds.Left - 9.0,
                $"badge={badgeBounds}, emblem={emblemBounds}, gap={gapBetween:F2}, cyDiff={Math.Abs(badgeCenterY - emblemCenterY):F2}, titleR={titleBounds.Right:F1}"));

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                RenderExpandedCardShot(
                    win,
                    Path.Combine(shotDir, "01-dark-apple-kaf-coexist.png"),
                    darkBackdrop: false);
            }

            // 3. 浅色白岛 + Apple Music + KAF 徽章（验证 #24000000 细描边环自适应切换）
            win.SetLightSurfaceForTest(true, immediate: true);
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);

            var lightRimColor = (win.ExpandedPlayerBadgeRim.Stroke as SolidColorBrush)?.Color;
            results.Add((
                "浅色白岛模式细描边环自动切为 #24000000（白底 Apple Music 图标轮廓清晰不融白）",
                win.IsLightSurfaceForTest
                && lightRimColor == Color.FromArgb(0x24, 0x00, 0x00, 0x00)
                && win.ExpandedPlayerBadge.Visibility == Visibility.Visible,
                $"isLight={win.IsLightSurfaceForTest}, rim={lightRimColor}"));

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                RenderExpandedCardShot(
                    win,
                    Path.Combine(shotDir, "03-light-apple-kaf-hairline.png"),
                    darkBackdrop: true);
            }

            // 4. 跑马灯/标题预算精确扣除 + 浅色白岛超长歌名/副标题零重叠验证
            const string veryLongTitle = "不可解弐 Q3 魔法の無い世界 特別記念完全版 — Flower girl (Live at Nippon Budokan Extended Edition)";
            const string veryLongSubtitle = "花譜 (KAF) × KAMITSUBAKI STUDIO Special Philharmonic Collaboration";

            var longNone = baseMedia with
            {
                Title = "Very Long Symphony Movement Number Seven With Extra Extended Subtitle Text For MaxWidth Check",
                Subtitle = "Normal Artist Ensemble With A Very Long Collaboration Name For Truncation Check",
                SourceAppId = null,
                SourceAppName = null,
                SourceAppIcon = null,
            };
            win.SetActivityForTest(longNone);
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);
            var budgetNone = win.ExpandedTitle.MaxWidth;
            var widthNone = win.ExpandedContent.Width;

            var longBadgeOnly = longNone with
            {
                SourceAppId = AppleMusicAumid,
                SourceAppName = "Apple Music",
                SourceAppIcon = appleIcon,
            };
            win.SetActivityForTest(longBadgeOnly);
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);
            var budgetBadgeOnly = win.ExpandedTitle.MaxWidth;
            var widthBadgeOnly = win.ExpandedContent.Width;

            var longEmblemOnly = baseMedia with
            {
                Title = veryLongTitle,
                Subtitle = veryLongSubtitle,
                Artwork = kafCover,
                SourceAppId = null,
                SourceAppName = null,
                SourceAppIcon = null,
            };
            win.SetActivityForTest(longEmblemOnly);
            StepUntilSettled(win, ref nowMs, maxFrames: 260);
            LayoutExpanded(win);
            var budgetEmblemOnly = win.ExpandedTitle.MaxWidth;
            var widthEmblemOnly = win.ExpandedContent.Width;
            var soloEmblemMarginLeft = win.ExpandedArtistEmblem.Margin.Left;

            var longBoth = longEmblemOnly with
            {
                SourceAppId = AppleMusicAumid,
                SourceAppName = "Apple Music",
                SourceAppIcon = appleIcon,
            };
            win.SetActivityForTest(longBoth);
            StepUntilSettled(win, ref nowMs, maxFrames: 260);
            LayoutExpanded(win);
            var budgetBoth = win.ExpandedTitle.MaxWidth;
            var widthBoth = win.ExpandedContent.Width;

            var longTitleBounds = GetBoundsInHeader(win.ExpandedTitle, win.ExpandedHeaderRow);
            var longSubBounds = GetBoundsInHeader(win.ExpandedSubtitle, win.ExpandedHeaderRow);
            var longBadgeBounds = GetBoundsInHeader(win.ExpandedPlayerBadge, win.ExpandedHeaderRow);
            var longEmblemBounds = GetBoundsInHeader(win.ExpandedArtistEmblem, win.ExpandedHeaderRow);

            results.Add((
                "UpdateExpandedMarqueeBudgets 精确扣除单徽章（30 DIP）、单艺人章（38 DIP）与双章并排（66 DIP）宽度",
                Math.Abs(widthNone - 480.0) < 0.5
                && Math.Abs(widthBadgeOnly - 480.0) < 0.5
                && Math.Abs(widthEmblemOnly - 480.0) < 0.5
                && Math.Abs(widthBoth - 480.0) < 0.5
                && Math.Abs((budgetNone - budgetBadgeOnly) - 30.0) < 0.5
                && Math.Abs((budgetNone - budgetEmblemOnly) - 38.0) < 0.5
                && Math.Abs((budgetNone - budgetBoth) - 66.0) < 0.5
                && Math.Abs(win.ExpandedSubtitle.MaxWidth - budgetBoth) < 0.5
                && Math.Abs(soloEmblemMarginLeft - 10.0) < 0.5,
                $"widths=({widthNone:F0},{widthBadgeOnly:F0},{widthEmblemOnly:F0},{widthBoth:F0}), budgets=({budgetNone:F1},{budgetBadgeOnly:F1},{budgetEmblemOnly:F1},{budgetBoth:F1}), subMax={win.ExpandedSubtitle.MaxWidth:F1}, soloEmblemMargin={soloEmblemMarginLeft:F1}"));

            results.Add((
                "浅色白岛超长歌名 + 超长副标题 + 双章并排：文本与图标严格零重叠且保留安全间距",
                longTitleBounds.Right <= longBadgeBounds.Left - 9.0
                && longSubBounds.Right <= longBadgeBounds.Left - 9.0
                && longBadgeBounds.Right <= longEmblemBounds.Left - 7.25
                && !longTitleBounds.IntersectsWith(longBadgeBounds)
                && !longSubBounds.IntersectsWith(longBadgeBounds),
                $"titleR={longTitleBounds.Right:F1}, subR={longSubBounds.Right:F1}, badge=[{longBadgeBounds.Left:F1}..{longBadgeBounds.Right:F1}], emblemL={longEmblemBounds.Left:F1}"));

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                RenderExpandedCardShot(
                    win,
                    Path.Combine(shotDir, "04-light-long-title-coexist.png"),
                    darkBackdrop: true);
            }

            // 5. 深色岛 + 浏览器媒体（SourceAppIcon == null）-> 徽章完全隐藏占 0px，切回深色细环同步恢复
            win.SetLightSurfaceForTest(false, immediate: true);
            var browserMedia = baseMedia with
            {
                Title = "Lo-Fi Study Stream (Browser)",
                Subtitle = "YouTube · Chrome",
                SourceAppId = "chrome.exe",
                SourceAppName = null,
                SourceAppIcon = null,
            };
            win.SetActivityForTest(browserMedia);
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);

            var darkRimAfterReturn = (win.ExpandedPlayerBadgeRim.Stroke as SolidColorBrush)?.Color;
            results.Add((
                "浏览器/无图标媒体卡片严格隐藏平台徽章（Collapsed, 0px, Source/ToolTip 清空）且深色细环恢复 #1AFFFFFF",
                win.ExpandedPlayerBadge.Visibility == Visibility.Collapsed
                && win.ExpandedPlayerBadge.ActualWidth == 0.0
                && win.ExpandedPlayerBadgeIcon.Source is null
                && win.ExpandedPlayerBadge.ToolTip is null
                && win.ExpandedArtistEmblem.Visibility == Visibility.Collapsed
                && darkRimAfterReturn == Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
                $"vis={win.ExpandedPlayerBadge.Visibility}, w={win.ExpandedPlayerBadge.ActualWidth}, src={win.ExpandedPlayerBadgeIcon.Source is not null}, tip={win.ExpandedPlayerBadge.ToolTip}, rim={darkRimAfterReturn}"));

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                RenderExpandedCardShot(
                    win,
                    Path.Combine(shotDir, "05-dark-browser-hidden.png"),
                    darkBackdrop: false);
            }

            // 6. 非音乐卡片（时钟 / 天气 / 电池 / 插件）即使误带 SourceAppIcon 也严格不显示
            var nonMusicOk = true;
            var nonMusicDetail = string.Empty;
            string[] nonMusicProviders = ["clock", "weather", "power", "plugin:demo"];
            foreach (var providerId in nonMusicProviders)
            {
                var nonMusic = new IslandActivity
                {
                    Id = $"{providerId}:item",
                    ProviderId = providerId,
                    Priority = ActivityPriority.Normal,
                    Title = providerId == "clock" ? "18:30" : $"Sample {providerId}",
                    Subtitle = "Subtitle",
                    Glyph = "\uE823",
                    WantsMainSlot = true,
                    SourceAppId = AppleMusicAumid,
                    SourceAppName = "Apple Music",
                    SourceAppIcon = appleIcon,
                };
                win.SetActivityForTest(nonMusic);
                StepUntilSettled(win, ref nowMs);
                LayoutExpanded(win);
                if (win.ExpandedPlayerBadge.Visibility != Visibility.Collapsed
                    || win.ExpandedPlayerBadge.ActualWidth != 0.0
                    || win.ExpandedPlayerBadgeIcon.Source is not null
                    || win.ExpandedPlayerBadge.ToolTip is not null)
                {
                    nonMusicOk = false;
                    nonMusicDetail = $"provider={providerId} leaked badge vis={win.ExpandedPlayerBadge.Visibility}, w={win.ExpandedPlayerBadge.ActualWidth}";
                    break;
                }
            }
            results.Add(("非音乐卡片（时钟/天气/电池/插件）即使携带图标属性也严格隐藏（0px 零泄露）", nonMusicOk, nonMusicDetail));

            // 7. 切歌 / 晚到图标 / 空闲态无残留验证：先有 Apple Music -> 切空态 null -> 再来无图标媒体 -> 异步晚到 NetEase 图标
            win.SetActivityForTest(kafApple);
            StepUntilSettled(win, ref nowMs, maxFrames: 260);
            win.SetActivityForTest(null);
            StepUntilSettled(win, ref nowMs);
            var clearedOnNull = win.ExpandedPlayerBadge.Visibility == Visibility.Collapsed
                && win.ExpandedPlayerBadgeIcon.Source is null
                && win.ExpandedPlayerBadge.ToolTip is null;

            var latePending = baseMedia with
            {
                Title = "Late Icon Track",
                Subtitle = "Async Player",
                SourceAppId = NetEaseExe,
                SourceAppName = "网易云音乐",
                SourceAppIcon = null,
            };
            win.SetActivityForTest(latePending);
            StepUntilSettled(win, ref nowMs);
            var hiddenWhilePending = win.ExpandedPlayerBadge.Visibility == Visibility.Collapsed
                && win.ExpandedPlayerBadgeIcon.Source is null;

            win.SetActivityForTest(latePending with { SourceAppIcon = netEaseIcon });
            StepUntilSettled(win, ref nowMs);
            LayoutExpanded(win);
            var shownOnLateArrival = win.ExpandedPlayerBadge.Visibility == Visibility.Visible
                && ReferenceEquals(win.ExpandedPlayerBadgeIcon.Source, netEaseIcon)
                && Equals(win.ExpandedPlayerBadge.ToolTip, "网易云音乐")
                && !win.IsRenderHooked;

            results.Add((
                "空态清零与异步晚到图标即时刷新（零旧图标残留且无常驻渲染钩子）",
                clearedOnNull && hiddenWhilePending && shownOnLateArrival,
                $"clearedOnNull={clearedOnNull}, hiddenWhilePending={hiddenWhilePending}, shownOnLateArrival={shownOnLateArrival}, hooked={win.IsRenderHooked}"));
        }
        finally
        {
            win.Close();
        }

        return results;
    }

    private static Rect GetBoundsInHeader(FrameworkElement element, FrameworkElement headerRow)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return Rect.Empty;
        var origin = element.TransformToAncestor(headerRow).Transform(new Point(0, 0));
        return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
    }

    private static Rect GetBoundsInExpandedLayout(FrameworkElement element, FrameworkElement layout)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return Rect.Empty;
        var origin = element.TransformToAncestor(layout).Transform(new Point(0, 0));
        return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
    }

    private static void LayoutExpanded(IslandWindow win)
    {
        var w = 560.0;
        var h = Math.Max(192.0, win.CanvasHeight);
        win.IslandBody.Measure(new Size(w, h));
        win.IslandBody.Arrange(new Rect(0, 0, w, h));
        win.IslandBody.UpdateLayout();
        win.RefreshProgressForTest();
        win.IslandBody.UpdateLayout();
    }

    private static void StepUntilSettled(IslandWindow win, ref long nowMs, int maxFrames = 160)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
        {
            nowMs += 16;
            win.StepRenderFrameForTest(0.016);
        }
        win.StepRenderFrameForTest(0.0);
        FlushUi(DispatcherPriority.Background);
    }

    private static void FlushUi(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RenderExpandedCardShot(IslandWindow win, string outputPath, bool darkBackdrop)
    {
        var canvasW = 560.0;
        var canvasH = Math.Max(196.0, win.CanvasHeight);
        LayoutExpanded(win);

        var pxW = Math.Max(1, (int)Math.Ceiling(canvasW * ShotScale));
        var pxH = Math.Max(1, (int)Math.Ceiling(canvasH * ShotScale));
        var elemRtb = new RenderTargetBitmap(pxW, pxH, 96.0 * ShotScale, 96.0 * ShotScale, PixelFormats.Pbgra32);
        elemRtb.Render(win.IslandBody);
        elemRtb.Freeze();

        var trimmed = TrimTransparent(elemRtb, padPx: 8);
        var trimDipW = trimmed.PixelWidth / ShotScale;
        var trimDipH = trimmed.PixelHeight / ShotScale;
        var finalW = Math.Max(520.0, Math.Ceiling(trimDipW + 48.0));
        var finalH = Math.Max(228.0, Math.Ceiling(trimDipH + 40.0));
        var drawX = (finalW - trimDipW) * 0.5;
        var drawY = (finalH - trimDipH) * 0.5;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = darkBackdrop
                ? new LinearGradientBrush(Color.FromRgb(0x14, 0x16, 0x1C), Color.FromRgb(0x1E, 0x22, 0x2B), new Point(0, 0), new Point(1, 1))
                : new LinearGradientBrush(Color.FromRgb(0xF6, 0xF4, 0xEC), Color.FromRgb(0xEB, 0xE7, 0xDC), new Point(0, 0), new Point(1, 1));
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, finalW, finalH));
            dc.DrawImage(trimmed, new Rect(drawX, drawY, trimDipW, trimDipH));
        }

        var outPxW = Math.Max(1, (int)Math.Ceiling(finalW * ShotScale));
        var outPxH = Math.Max(1, (int)Math.Ceiling(finalH * ShotScale));
        var outRtb = new RenderTargetBitmap(outPxW, outPxH, 96.0 * ShotScale, 96.0 * ShotScale, PixelFormats.Pbgra32);
        outRtb.Render(dv);
        outRtb.Freeze();

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(outRtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }

    private static BitmapSource TrimTransparent(BitmapSource src, int padPx)
    {
        var w = src.PixelWidth;
        var h = src.PixelHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        src.CopyPixels(pixels, stride, 0);

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            var row = y * stride;
            for (var x = 0; x < w; x++)
            {
                if (pixels[row + (x * 4) + 3] > 6)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY) return src;
        minX = Math.Max(0, minX - padPx);
        minY = Math.Max(0, minY - padPx);
        maxX = Math.Min(w - 1, maxX + padPx);
        maxY = Math.Min(h - 1, maxY + padPx);

        var crop = new CroppedBitmap(src, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        crop.Freeze();
        return crop;
    }

    private static BitmapSource CreateCoverBitmap(Color topLeft, Color bottomRight)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var g = new LinearGradientBrush(topLeft, bottomRight, new Point(0, 0), new Point(1, 1));
            g.Freeze();
            dc.DrawRectangle(g, null, new Rect(0, 0, 176, 176));

            var glow = new RadialGradientBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            glow.Freeze();
            dc.DrawEllipse(glow, null, new Point(56, 52), 70, 70);
        }
        var rtb = new RenderTargetBitmap(176, 176, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static BitmapSource CreateSyntheticIcon(Color fill, Color glyph)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(fill);
            bg.Freeze();
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, 96, 96), 24, 24);

            var fg = new SolidColorBrush(glyph);
            fg.Freeze();
            dc.DrawEllipse(fg, null, new Point(48, 48), 22, 22);
        }
        var rtb = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static T RunSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            EnsureAppResources();
            return action();
        }

        T? result = default;
        Exception? error = null;
        var sta = new Thread(() =>
        {
            try
            {
                EnsureAppResources();
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(60_000))
            throw new TimeoutException("PlayerBadgeUiTests STA thread timed out (60s)");
        if (error is not null)
            throw error;
        return result!;
    }

    private static void EnsureAppResources()
    {
        if (Application.Current is null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
        else
        {
            Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
    }
}
