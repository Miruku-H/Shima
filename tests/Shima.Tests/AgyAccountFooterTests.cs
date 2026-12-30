using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Shima;
using Shima.Core;
using Shima.Providers;

namespace Shima.Tests;

/// <summary>
/// Bug #5 回归套件：AGY 额度卡片底部多账号分段条自适应双行堆叠、零左右裁切、
/// 超满宽动态柔边渐隐 OpacityMask（缓存复用冻结画刷）、圆角内裁切、选中项自动居中与画布高度无底边裁切。
/// </summary>
public sealed class AgyAccountFooterTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(AgyAccountFooterTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== AGY 底部多账号栏自适应堆叠与柔边渐隐回归测试 ===");

        var passed = 0;
        var failed = 0;
        var results = new List<(string Name, bool Ok, string Detail)>();

        void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                passed++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                failed++;
                Console.WriteLine($"  ✗ {name} — {detail}");
            }
        }

        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                RunStaCases(results);
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        if (staEx is not null)
        {
            Check("STA 测试宿主执行无未捕获异常", false, staEx.ToString());
        }
        else
        {
            foreach (var (name, ok, detail) in results)
                Check(name, ok, detail);
        }

        Console.WriteLine($"AGY 底栏专项：{passed}/{passed + failed} 通过");
        return failed == 0;
    }

    private static void EnsureWpfApplication()
    {
        if (Application.Current is null)
        {
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
            };
            app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
        else
        {
            Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
    }

    private static void RunStaCases(List<(string Name, bool Ok, string Detail)> results)
    {
        EnsureWpfApplication();
        var prevLang = Loc.Current;
        var win = new IslandWindow
        {
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
        };

        try
        {
            Loc.SetLanguage(UiLanguage.En, notify: false);
            var baseNow = new DateTimeOffset(2026, 12, 24, 18, 12, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
            const long MinMs = 60_000L;
            const long HourMs = 3_600_000L;
            const long DayMs = 24 * HourMs;

            var demoBase = AgyQuotaProvider.CreateDemoSnapshot(baseNow);

            // Long standby summary matching user screenshot: "Alt: 5h 27% 1h 14m (19:26) · 7d 2d 15h (12-27 09:16)"
            var longStandbyPools = new List<AgyPoolGroup>
            {
                new(
                    Key: "gemini",
                    DisplayName: "Gemini",
                    ShortName: "Gemini",
                    Window5h: new AgyPoolWindow("gemini-5h", "5h", 0.27, 0.27, baseNow + (74 * MinMs), baseNow - 5_000, false, AgyQuotaTone.Warning, 120_000, 12),
                    WindowWeekly: new AgyPoolWindow("gemini-weekly", "weekly", 0.68, 0.68, baseNow + (2 * DayMs) + (15 * HourMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 500_000, 40)),
                new(
                    Key: "3p",
                    DisplayName: "Claude",
                    ShortName: "3P",
                    Window5h: new AgyPoolWindow("3p-5h", "5h", 0.80, 0.80, baseNow + (3 * HourMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 40_000, 4),
                    WindowWeekly: new AgyPoolWindow("3p-weekly", "weekly", 0.85, 0.85, baseNow + (4 * DayMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 140_000, 15)),
            };

            // Short standby summary: "Alt: 5h Ready · 7d Ready"
            var shortStandbyPools = new List<AgyPoolGroup>
            {
                new(
                    Key: "gemini",
                    DisplayName: "Gemini",
                    ShortName: "Gemini",
                    Window5h: new AgyPoolWindow("gemini-5h", "5h", 1.0, 1.0, baseNow - MinMs, baseNow - (10 * MinMs), true, AgyQuotaTone.Ok, 0, 0),
                    WindowWeekly: new AgyPoolWindow("gemini-weekly", "weekly", 1.0, 1.0, baseNow - MinMs, baseNow - (10 * MinMs), true, AgyQuotaTone.Ok, 0, 0)),
            };

            static void LayoutAgyCard(IslandWindow w)
            {
                var h = Math.Max(460.0, w.AgyQuotaTargetHeight);
                w.AgyQuotaContent.Measure(new Size(400, h));
                w.AgyQuotaContent.Arrange(new Rect(0, 0, 400, h));
                w.AgyQuotaContent.UpdateLayout();
            }

            // ---- Case 1: 5 accounts (George, Miruku, kaf, 小号, 小号2) + long standby summary ----
            var fiveAccounts = new List<AgyAccountQuota>
            {
                new(1, "Account 1", IsActive: false, Pools: longStandbyPools, LastSampleAtMs: baseNow - 10_000, AccountKey: "A1", Alias: "George"),
                new(2, "Account 2", IsActive: true,  Pools: demoBase.Pools,   LastSampleAtMs: baseNow - 5_000,  AccountKey: "A2", Alias: "Miruku"),
                new(3, "Account 3", IsActive: false, Pools: shortStandbyPools, LastSampleAtMs: baseNow - 60_000, AccountKey: "A3", Alias: "kaf"),
                new(4, "Account 4", IsActive: false, Pools: shortStandbyPools, LastSampleAtMs: baseNow - 90_000, AccountKey: "A4", Alias: "小号"),
                new(5, "Account 5", IsActive: false, Pools: shortStandbyPools, LastSampleAtMs: baseNow - 120_000, AccountKey: "A5", Alias: "小号2"),
            };
            var fiveSnap = demoBase with { Accounts = fiveAccounts };
            win.RenderAgyQuotaSnapshotForTest(fiveSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);

            var sv5 = win.AgyQuotaAccountScrollViewer;
            var sum5 = win.AgyQuotaFooterSummary;
            var sum5Natural = MeasureNaturalTextWidth(sum5);
            var allFiveFullyVisible = win.AgyQuotaAccountSegments.Children.Count == 5
                && win.AgyQuotaAccountSegments.ActualWidth <= sv5.ViewportWidth + 0.5;
            var case1Ok = win.IsAgyFooterStackedForTest
                && Grid.GetRow(win.AgyQuotaAccountTrack) == 0
                && Grid.GetRow(sum5) == 1
                && sv5.MaxWidth >= 388.0
                && sv5.ScrollableWidth <= 0.5
                && sv5.HorizontalOffset <= 0.5
                && sv5.OpacityMask is null
                && !win.IsAgyAccountFadeLeftForTest
                && !win.IsAgyAccountFadeRightForTest
                && allFiveFullyVisible
                && sum5.ActualWidth >= 388.0
                && sum5Natural <= sum5.ActualWidth + 0.5
                && sum5.Text.Contains("27%", StringComparison.Ordinal)
                && sum5.Text.Contains("7d", StringComparison.Ordinal);

            results.Add((
                "5 账号 (George/Miruku/kaf/小号/小号2) + 长备号摘要：自动双行堆叠、账号全宽零左右裁切且摘要无挤压截断",
                case1Ok,
                $"stacked={win.IsAgyFooterStackedForTest}, rows=({Grid.GetRow(win.AgyQuotaAccountTrack)},{Grid.GetRow(sum5)}), "
                + $"maxW={sv5.MaxWidth:F1}, scrollW={sv5.ScrollableWidth:F1}, off={sv5.HorizontalOffset:F1}, mask={sv5.OpacityMask is not null}, "
                + $"segW={win.AgyQuotaAccountSegments.ActualWidth:F1}/vp={sv5.ViewportWidth:F1}, "
                + $"sumW={sum5.ActualWidth:F1}(nat={sum5Natural:F1},text='{sum5.Text}')"));

            // ---- Case 2: 2 short accounts + short summary -> sleek single-row ----
            var twoAccounts = new List<AgyAccountQuota>
            {
                new(1, "Account 1", IsActive: false, Pools: shortStandbyPools, LastSampleAtMs: baseNow - 20_000, AccountKey: "B1", Alias: "Acct 1"),
                new(2, "Account 2", IsActive: true,  Pools: demoBase.Pools,    LastSampleAtMs: baseNow - 5_000,  AccountKey: "B2", Alias: "Acct 2"),
            };
            var twoSnap = demoBase with { Accounts = twoAccounts };
            win.RenderAgyQuotaSnapshotForTest(twoSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);

            var singleRowHeight = win.AgyQuotaTargetHeight;
            var sv2 = win.AgyQuotaAccountScrollViewer;
            var sum2 = win.AgyQuotaFooterSummary;
            var sum2Natural = MeasureNaturalTextWidth(sum2);
            var case2Ok = !win.IsAgyFooterStackedForTest
                && Grid.GetRow(win.AgyQuotaAccountTrack) == 0
                && Grid.GetRow(sum2) == 0
                && Grid.GetColumn(sum2) == 1
                && sv2.ScrollableWidth <= 0.5
                && sv2.HorizontalOffset <= 0.5
                && sv2.OpacityMask is null
                && sum2Natural <= sum2.ActualWidth + 0.5;

            results.Add((
                "2 短账号 + 短备号摘要：保持单行紧凑布局、零滚动零遮罩且摘要无截断",
                case2Ok,
                $"stacked={win.IsAgyFooterStackedForTest}, row={Grid.GetRow(sum2)}, col={Grid.GetColumn(sum2)}, "
                + $"scrollW={sv2.ScrollableWidth:F1}, mask={sv2.OpacityMask is not null}, sumW={sum2.ActualWidth:F1}(nat={sum2Natural:F1},text='{sum2.Text}')"));

            // ---- Case 3: 10 accounts genuinely overflowing full card width -> soft dynamic OpacityMask + cache + rounded clip + reveal + reset ----
            var tenAccounts = new List<AgyAccountQuota>(10);
            for (var idx = 1; idx <= 10; idx++)
            {
                tenAccounts.Add(new AgyAccountQuota(
                    Index: idx,
                    Label: $"Account {idx}",
                    IsActive: idx == 1,
                    Pools: idx == 2 ? longStandbyPools : demoBase.Pools,
                    LastSampleAtMs: baseNow - (idx * 10_000L),
                    AccountKey: $"C{idx:X2}",
                    Alias: idx switch
                    {
                        1 => "George",
                        2 => "Miruku",
                        3 => "Workspace",
                        4 => "Studio",
                        5 => "Research",
                        _ => $"Backup {idx}",
                    }));
            }
            var tenSnap = demoBase with { Accounts = tenAccounts };
            win.RenderAgyQuotaSnapshotForTest(tenSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);

            var sv10 = win.AgyQuotaAccountScrollViewer;
            var scrollable10 = sv10.ScrollableWidth;
            var clipOk = sv10.Clip is RectangleGeometry rg
                && rg.IsFrozen
                && Math.Abs(rg.RadiusX - 7.0) < 0.05
                && Math.Abs(rg.RadiusY - 7.0) < 0.05;

            // Start (offset = 0): right-only fade
            win.ScrollAgyAccountSegmentsToOffsetForTest(0.0);
            var startMask = sv10.OpacityMask as LinearGradientBrush;
            var startFadeOk = startMask is { IsFrozen: true }
                && !win.IsAgyAccountFadeLeftForTest
                && win.IsAgyAccountFadeRightForTest
                && startMask.GradientStops.Count >= 3
                && startMask.GradientStops[0].Color.A == 255
                && startMask.GradientStops[^1].Color.A == 0;

            // Middle: both-side fade
            var midTarget = scrollable10 * 0.5;
            win.ScrollAgyAccountSegmentsToOffsetForTest(midTarget);
            var midMask1 = sv10.OpacityMask as LinearGradientBrush;
            var midFadeOk = midMask1 is { IsFrozen: true }
                && win.IsAgyAccountFadeLeftForTest
                && win.IsAgyAccountFadeRightForTest
                && midMask1.GradientStops.Count == 4
                && midMask1.GradientStops[0].Color.A == 0
                && midMask1.GradientStops[^1].Color.A == 0;

            // End: left-only fade
            win.ScrollAgyAccountSegmentsToOffsetForTest(scrollable10);
            var endMask = sv10.OpacityMask as LinearGradientBrush;
            var endFadeOk = endMask is { IsFrozen: true }
                && win.IsAgyAccountFadeLeftForTest
                && !win.IsAgyAccountFadeRightForTest
                && endMask.GradientStops.Count >= 3
                && endMask.GradientStops[0].Color.A == 0
                && endMask.GradientStops[^1].Color.A == 255;

            // Return to middle -> exact frozen brush instance reused from cache (zero per-frame GC churn)
            win.ScrollAgyAccountSegmentsToOffsetForTest(midTarget);
            var midMask2 = sv10.OpacityMask as LinearGradientBrush;
            var cacheReusedOk = ReferenceEquals(midMask1, midMask2);

            // Select Account #10 -> EnsureAgyAccountSegmentVisible brings it cleanly to end
            var sel10 = win.SelectAgyQuotaAccountForTest(10, baseNow);
            LayoutAgyCard(win);
            var offAfterSel10 = sv10.HorizontalOffset;
            var revealEndOk = sel10 && offAfterSel10 >= scrollable10 - 2.0 && win.IsAgyAccountFadeLeftForTest && !win.IsAgyAccountFadeRightForTest;

            // Select Account #1 -> returns cleanly to start
            var sel1 = win.SelectAgyQuotaAccountForTest(1, baseNow);
            LayoutAgyCard(win);
            var offAfterSel1 = sv10.HorizontalOffset;
            var revealStartOk = sel1 && offAfterSel1 <= 0.5 && !win.IsAgyAccountFadeLeftForTest && win.IsAgyAccountFadeRightForTest;

            // Now shrink back to 5 accounts (fits inside 394px) -> offset resets to 0 and OpacityMask clears to null
            win.ScrollAgyAccountSegmentsToOffsetForTest(scrollable10);
            win.RenderAgyQuotaSnapshotForTest(fiveSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);
            var resetAfterShrinkOk = sv10.ScrollableWidth <= 0.5
                && sv10.HorizontalOffset <= 0.5
                && sv10.OpacityMask is null
                && !win.IsAgyAccountFadeLeftForTest
                && !win.IsAgyAccountFadeRightForTest;

            var case3Ok = scrollable10 > 40.0
                && clipOk
                && startFadeOk
                && midFadeOk
                && endFadeOk
                && cacheReusedOk
                && revealEndOk
                && revealStartOk
                && resetAfterShrinkOk;

            results.Add((
                "10 账号溢出全宽：动态左右柔边 OpacityMask（起/中/末三态 + 冻结缓存复用）、7px 圆角裁切、选中居中与缩回零溢出自动归零",
                case3Ok,
                $"scrollW={scrollable10:F1}, clip={clipOk}, start={startFadeOk}, mid={midFadeOk}, end={endFadeOk}, "
                + $"cache={cacheReusedOk}, sel10={revealEndOk}(off={offAfterSel10:F1}), sel1={revealStartOk}(off={offAfterSel1:F1}), reset5={resetAfterShrinkOk}"));

            // ---- Case 4: Card measured height & _canvasHeight expand properly in stacked mode + worst-case wrap + zero idle CPU ----
            var stackedHeight = win.AgyQuotaTargetHeight;
            var stackedDesiredH = win.AgyQuotaBody.DesiredSize.Height;
            var stackedHeightGrew = stackedHeight > singleRowHeight + 10.0;
            var stackedFitsCard = stackedDesiredH > 0
                && (stackedDesiredH + (2 * win.AgyQuotaVerticalPadding)) <= stackedHeight + 1.0
                && win.AgyCanvasHeightForTest >= stackedHeight;

            // Worst-case stress: 4 running models wrapping onto 2 badge rows + 5h/7d reset + ETA + 4 models + 5-account stacked footer
            var etaPools = new List<AgyPoolGroup>
            {
                new(
                    Key: "gemini",
                    DisplayName: "Gemini",
                    ShortName: "Gemini",
                    Window5h: new AgyPoolWindow("gemini-5h", "5h", 0.42, 0.42, baseNow + (2 * HourMs), baseNow - 5_000, false, AgyQuotaTone.Warning, 200_000, 20),
                    WindowWeekly: new AgyPoolWindow("gemini-weekly", "weekly", 0.65, 0.65, baseNow + (3 * DayMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 900_000, 90),
                    FiveHourEstimatedDepletion: TimeSpan.FromMinutes(48)),
                new(
                    Key: "3p",
                    DisplayName: "Claude",
                    ShortName: "3P",
                    Window5h: new AgyPoolWindow("3p-5h", "5h", 0.55, 0.55, baseNow + (3 * HourMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 110_000, 10),
                    WindowWeekly: new AgyPoolWindow("3p-weekly", "weekly", 0.72, 0.72, baseNow + (4 * DayMs), baseNow - 5_000, false, AgyQuotaTone.Ok, 450_000, 42)),
            };
            var wrappedRunning = new AgyRunningConversation[]
            {
                new("r1", "Gemini 4 Neon (XHigh)", "G4 Neon · XHigh", "gemini", "generating"),
                new("r2", "Claude Opus 5.5 (High)", "Opus 5.5 · High", "3p", "tool"),
                new("r3", "Gemini 4 Hydrogen (XHigh)", "G4 Hydrogen · XHigh", "gemini", "generating"),
                new("r4", "Claude Sonnet 5.5 (Medium)", "Sonnet 5.5 · Med", "3p", "tool"),
            };
            var worstSnap = fiveSnap with
            {
                Pools = etaPools,
                Running = wrappedRunning,
                Accounts = new List<AgyAccountQuota>
                {
                    fiveAccounts[0],
                    fiveAccounts[1] with { Pools = etaPools },
                    fiveAccounts[2],
                    fiveAccounts[3],
                    fiveAccounts[4],
                },
            };
            win.RenderAgyQuotaSnapshotForTest(worstSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);
            var worstDesiredH = win.AgyQuotaBody.DesiredSize.Height;
            var worstTargetH = win.AgyQuotaTargetHeight;
            var worstCanvasH = win.AgyCanvasHeightForTest;
            var worstFitsOk = win.IsAgyFooterStackedForTest
                && worstDesiredH > 0
                && (worstDesiredH + (2 * win.AgyQuotaVerticalPadding)) <= worstTargetH + 1.0
                && worstCanvasH >= worstTargetH;

            // Live animated refresh: 2 accounts (single-row) -> 5 accounts (stacked) expands height & canvas and settles with 0% idle CPU
            win.RenderAgyQuotaSnapshotForTest(twoSnap, baseNow, resetSelectedAccount: true);
            LayoutAgyCard(win);
            var beforeRefreshH = win.AgyQuotaTargetHeight;
            _ = win.RefreshAgyQuotaSnapshotAnimatedForTest(fiveSnap, baseNow + 1_000);
            for (var i = 0; i < 180 && win.IsRenderHooked; i++)
                win.StepRenderFrameForTest(0.016);
            LayoutAgyCard(win);
            var afterRefreshH = win.AgyQuotaTargetHeight;
            var afterRefreshCanvasH = win.AgyCanvasHeightForTest;
            var refreshGrowAndIdleOk = win.IsAgyFooterStackedForTest
                && afterRefreshH > beforeRefreshH + 10.0
                && afterRefreshCanvasH >= afterRefreshH
                && !win.IsRenderHooked;

            var case4Ok = stackedHeightGrew && stackedFitsCard && worstFitsOk && refreshGrowAndIdleOk;
            results.Add((
                "双行堆叠高度与画布同步扩容（含极端 2 行胶囊 + ETA + 4 模型 + 堆叠底栏）且稳态零渲染钩子",
                case4Ok,
                $"singleH={singleRowHeight:F1}, stackedH={stackedHeight:F1}(desired={stackedDesiredH:F1},canvas={win.AgyCanvasHeightForTest:F1}), "
                + $"worst={worstFitsOk}(desired={worstDesiredH:F1},target={worstTargetH:F1},canvas={worstCanvasH:F1}), "
                + $"refresh={refreshGrowAndIdleOk}({beforeRefreshH:F1}->{afterRefreshH:F1},canvas={afterRefreshCanvasH:F1},hooked={win.IsRenderHooked})"));
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
            win.Close();
        }
    }

    private static double MeasureNaturalTextWidth(TextBlock tb)
    {
        var probe = new TextBlock
        {
            Text = tb.Text,
            FontFamily = tb.FontFamily,
            FontSize = tb.FontSize,
            FontWeight = tb.FontWeight,
            FontStyle = tb.FontStyle,
        };
        Typography.SetNumeralAlignment(probe, Typography.GetNumeralAlignment(tb));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }
}
