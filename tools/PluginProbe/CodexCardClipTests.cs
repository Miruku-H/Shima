using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class CodexCardClipTests
{
    private sealed class Source(string id) : IIslandProvider
    {
        public string Id => id;
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    public static void Run(string root)
    {
        TestCodexCardClipAndCanvasLifecycle();
        TestAccountFooterStackingAndEdgeFade();
        TestCompactScreenVerticalScrollCap();
        TestGenericAndQuickNotesOpenReopen();
        Console.WriteLine("PASS Codex Card Clip · canvas / renewal / alignment / account switch / footer stacking / scroll / generic");
    }

    private static DateTimeOffset BaseNowUtc()
    {
        var local = new DateTime(2026, 12, 24, 15, 30, 0);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
    }

    private static PluginView BuildFullCodexView(
        DateTimeOffset nowUtc,
        DateTimeOffset? observedAt = null,
        PluginFreshness freshness = PluginFreshness.Fresh,
        string? status = null,
        bool includeEta = true,
        double pct5h = 84,
        double pct7d = 62)
    {
        var obs = observedAt ?? nowUtc.AddSeconds(-25);
        var quota = new QuotaCardData(
            Status: QuotaStatus.Ok,
            IsSample: false,
            SyncedAtUtc: obs,
            Windows:
            [
                new QuotaWindowData(
                    "primary",
                    "5 hours",
                    300,
                    pct5h,
                    nowUtc.AddHours(2).AddMinutes(15),
                    includeEta ? 14.0 : null,
                    includeEta ? nowUtc.AddHours(1).AddMinutes(40) : null),
                new QuotaWindowData(
                    "secondary",
                    "7 days",
                    10080,
                    pct7d,
                    nowUtc.AddDays(2).AddHours(15),
                    null,
                    null),
            ],
            AccountKey: "1111111111111111",
            PlanType: "pro");
        var snap = new PluginSnapshot(
            "codex-live",
            42,
            obs,
            900,
            "Codex",
            new PluginRightSplit($"{(int)pct5h}%", "ok", pct5h / 100.0),
            [],
            quota);
        return new PluginView(
            CodexPackage.Id,
            CodexMonitor.Name,
            CodexMonitor.Attribution,
            snap,
            freshness,
            LastObservedAt: obs,
            Status: status);
    }

    private static CodexMultiAccountSnapshot BuildRichParity(
        DateTimeOffset nowUtc,
        bool includeTopModels = true,
        bool includeRunning = true,
        int accountCount = 2)
    {
        var accounts = new List<CodexAccountEntry>
        {
            new(
                AccountKey: "1111111111111111",
                Index: 1,
                Alias: "主号",
                PlanType: "pro",
                IsActive: true,
                IsHidden: false,
                IsCachedStandby: false,
                LastObservedAt: nowUtc.AddSeconds(-25),
                Windows:
                [
                    new CodexAccountWindowSnapshot(
                        "primary",
                        300,
                        84.0,
                        nowUtc.AddHours(2).AddMinutes(15),
                        14.0,
                        TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(40)),
                        IsReset: false),
                    new CodexAccountWindowSnapshot(
                        "secondary",
                        10080,
                        62.0,
                        nowUtc.AddDays(2).AddHours(15),
                        IsReset: false),
                ]),
        };

        for (var i = 2; i <= accountCount; i++)
        {
            accounts.Add(new CodexAccountEntry(
                AccountKey: i < 10 ? new string((char)('0' + i), 16) : $"acct0000000000{i:D2}",
                Index: i,
                Alias: i == 2 ? "副号" : $"备用号{i}",
                PlanType: "plus",
                IsActive: false,
                IsHidden: false,
                IsCachedStandby: true,
                LastObservedAt: nowUtc.AddMinutes(-8 * i),
                Windows:
                [
                    new CodexAccountWindowSnapshot("primary", 300, 100.0, nowUtc.AddMinutes(-5), IsReset: true),
                    new CodexAccountWindowSnapshot("secondary", 10080, 70.0, nowUtc.AddDays(2).AddHours(15), IsReset: false),
                ]));
        }

        var nowMs = nowUtc.ToUnixTimeMilliseconds();
        var running = includeRunning
            ? new[]
            {
                new AgyRunningConversation("s1", "gpt-5.4", "GPT-5.4", "codex", "generating"),
                new AgyRunningConversation("s2", "gpt-5.4", "GPT-5.4", "codex", "thinking"),
                new AgyRunningConversation("s3", "o3", "o3", "codex", "tool"),
            }
            : Array.Empty<AgyRunningConversation>();

        var topModels = includeTopModels
            ? new[]
            {
                new AgyModelUsage("gpt-5.4", "GPT-5.4", "codex", 42, 1_450_000, nowMs, IsActive: true),
                new AgyModelUsage("o3", "o3", "codex", 18, 620_000, nowMs - 60_000, IsActive: false),
                new AgyModelUsage("gpt-5.3-codex", "GPT-5.3", "codex", 9, 210_000, nowMs - 120_000, IsActive: false),
            }
            : Array.Empty<AgyModelUsage>();

        return new CodexMultiAccountSnapshot(
            ActiveAccountKey: accounts[0].AccountKey,
            VisibleAccounts: accounts,
            AllAccounts: accounts,
            Telemetry: new CodexTelemetrySnapshot(
                ActiveModelName: "gpt-5.4",
                ActiveModelShortName: "GPT-5.4",
                TopModels: topModels,
                Running: running,
                RunningTasks: [],
                ObservedAtMs: nowMs));
    }

    private static void SettleFrames(IslandWindow island, int maxFrames = 360)
    {
        var frames = 0;
        while (island.IsRenderHooked && frames < maxFrames)
        {
            island.StepRenderFrameForTest(1d / 120);
            frames++;
        }
        island.UpdateLayout();
        Drain();
        island.UpdateLayout();
    }

    private static void DrainBackground() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static Rect BoundsInContentHost(IslandWindow island, FrameworkElement element)
    {
        var transform = element.TransformToAncestor(island.ContentHost);
        return transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var grand in FindDescendants<T>(child))
                yield return grand;
        }
    }

    private static void AssertCardFitsSquircleCleanly(
        IslandWindow island,
        FrameworkElement card,
        double expectedPadV,
        string label,
        bool requireSymmetricalBottom = true)
    {
        island.UpdateLayout();
        var canvas = island.CanvasHeight;
        var squircleH = island.CurrentHeight;
        var squircleTop = (canvas - squircleH) / 2.0;
        var squircleBottom = squircleTop + squircleH;

        Check(canvas >= island.ExpectedPluginCardCanvasHeightForTest - 0.5,
            $"{label}: canvas ({canvas:F1}) >= ShelfCanvasFor({island.PluginCardTargetHeightForTest:F1}) ({island.ExpectedPluginCardCanvasHeightForTest:F1})");
        Check(island.Height >= island.ExpectedRequiredWindowHeightForTest - 0.5,
            $"{label}: Window.Height ({island.Height:F1}) >= required ({island.ExpectedRequiredWindowHeightForTest:F1})");
        Check(island.IslandBody.ActualHeight >= canvas - 0.5,
            $"{label}: IslandBody.ActualHeight ({island.IslandBody.ActualHeight:F1}) matches canvas ({canvas:F1})");

        var cardBounds = BoundsInContentHost(island, card);
        var topMargin = cardBounds.Top - squircleTop;
        var bottomMargin = squircleBottom - cardBounds.Bottom;

        Check(card.ActualHeight > 20, $"{label}: card rendered non-empty height ({card.ActualHeight:F1})");
        Check(topMargin >= expectedPadV - 1.5 && topMargin <= expectedPadV + 1.5,
            $"{label}: exact top padding ({topMargin:F2}px vs {expectedPadV:F1}px, no top-rim collision)");
        Check(bottomMargin >= expectedPadV - 1.5,
            $"{label}: bottom fits strictly inside squircle (bottomMargin={bottomMargin:F2}px >= {expectedPadV - 1.5:F1}px)");
        if (requireSymmetricalBottom)
        {
            Check(Math.Abs(topMargin - bottomMargin) <= 2.0,
                $"{label}: symmetrical top/bottom margin (top={topMargin:F2}px, bottom={bottomMargin:F2}px)");
        }
        Check(cardBounds.Top >= -0.5 && cardBounds.Bottom <= canvas + 0.5,
            $"{label}: card bounds [{cardBounds.Top:F1}, {cardBounds.Bottom:F1}] inside canvas [0, {canvas:F1}]");
        if (island.ContentHost.Clip is { } clip)
        {
            var clipBounds = clip.Bounds;
            Check(clipBounds.Top >= -0.5 && clipBounds.Bottom <= canvas + 0.5,
                $"{label}: ContentHost.Clip [{clipBounds.Top:F1}, {clipBounds.Bottom:F1}] unclipped by canvas [0, {canvas:F1}]");
        }
    }

    private static void TestCodexCardClipAndCanvasLifecycle()
    {
        var originalLang = Loc.Current;
        var originalReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var now = BaseNowUtc();
        var tempDir = Directory.CreateTempSubdirectory("shima-codex-clip-");
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempDir.FullName);
        var store = host.Store;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            Loc.SetLanguage(UiLanguage.En, notify: false);
            MotionPreferences.ReducedMotionOverrideForTest = false;
            island.PluginClockOverrideForTest = () => now;
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(false, immediate: true);
            island.BindViews(AppConfig.DefaultToolbarOrder.Select(id => new IslandView("X", id, id, () => null)).ToArray());

            clock.Emit(new IslandActivity
            {
                Id = "time",
                ProviderId = "clock",
                Title = "15:30",
                MainSlotWeight = IslandSlotWeights.ClockFallback,
            });
            Drain();
            SettleFrames(island);
            DrainBackground();

            // Verify idle baseline: 140px canvas and 168px window height
            Check(Math.Abs(island.CanvasHeight - island.DefaultCanvasHeight) <= 0.5
                && Math.Abs(island.DefaultCanvasHeight - 140.0) <= 0.5,
                $"Clip #1: idle canvas starts at 140px ({island.CanvasHeight:F1})");

            // Add second plugin so multi-plugin tab strip ALSO renders inside the full active card
            store.Upsert(new PluginView(
                "demo.helper",
                "Helper",
                "Local",
                new PluginSnapshot("h", 1, now, 900, "Helper", null, [new PluginText("ok", false)]),
                PluginFreshness.Fresh));

            var fullView = BuildFullCodexView(
                now,
                freshness: PluginFreshness.Stale,
                status: "Refresh failed — showing previous snapshot while retrying");
            var richParity = BuildRichParity(now, includeTopModels: true, includeRunning: true, accountCount: 2);
            island.CodexParitySnapshotOverrideForTest = richParity;
            store.Upsert(fullView);
            Drain();

            // 1. Initial open from 140px idle canvas with FULL active Codex card (tabs + header + plan + capsules + 2 pools w/ reset & ETA + warning strip + 3 top models + 2 accounts footer + attribution footer)
            island.OpenPluginCard(CodexPackage.Id);
            Check(island.PluginCardOpen && island.ActiveCodexCardForTest is not null,
                "Clip #1: full Codex card opened");
            Check(island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5 && island.CanvasHeight > 300,
                $"Clip #1: immediate canvas expansion from 140px before first frame (canvas={island.CanvasHeight:F1}, target={island.PluginCardTargetHeightForTest:F1})");
            Check(island.Height >= island.ExpectedRequiredWindowHeightForTest - 0.5 && island.Height > 300,
                $"Clip #1: immediate Window.Height expansion before first frame (winH={island.Height:F1})");

            SettleFrames(island);
            var card = island.ActiveCodexCardForTest!;
            Check(card.IsPlanBadgeVisible
                && card.IsModelCapsulesVisible
                && card.IsWarningStripVisible
                && card.IsTopModelsVisible && card.TopModelRowCount == 3
                && card.IsAccountFooterVisible && card.AccountSegmentCount == 2,
                "Clip #1: all full-card sections rendered (plan, capsules, warning strip, 3 top models, 2-account footer)");

            var measuredFull = card.MeasureContentHeight(400, card.MaxHeight);
            Check(Math.Abs(card.ActualHeight - measuredFull) <= 1.0,
                $"Clip #1: MeasureContentHeight ({measuredFull:F2}) matches rendered ActualHeight ({card.ActualHeight:F2})");
            Check(!card.ContentScrollViewerForTest.Focusable,
                "Clip #1: inner Codex vertical ScrollViewer has Focusable=false");
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Clip #1 initial full card");

            // Verify bottom attribution footer text is strictly inside card & squircle (no half-slicing!)
            var footerTextBlock = FindDescendants<TextBlock>(card)
                .FirstOrDefault(tb => tb.Text.Contains(CodexMonitor.Attribution, StringComparison.Ordinal));
            Check(footerTextBlock is not null, "Clip #1: attribution footer TextBlock located in visual tree");
            var footerBounds = BoundsInContentHost(island, footerTextBlock!);
            var squircleTop = (island.CanvasHeight - island.CurrentHeight) / 2.0;
            var squircleBottom = squircleTop + island.CurrentHeight;
            Check(footerBounds.Bottom <= squircleBottom - 18.0 && footerBounds.Top > squircleTop + 20.0,
                $"Clip #1: footer [{footerBounds.Top:F1}, {footerBounds.Bottom:F1}] strictly inside squircle [{squircleTop:F1}, {squircleBottom:F1}]");

            // Verify header title is >= 18px below squircle top (no top-rim collision!)
            var titleTextBlock = FindDescendants<TextBlock>(card)
                .FirstOrDefault(tb => tb.Text == CodexMonitor.Name);
            Check(titleTextBlock is not null, "Clip #1: title TextBlock located in visual tree");
            var titleBounds = BoundsInContentHost(island, titleTextBlock!);
            Check(titleBounds.Top >= squircleTop + 18.0,
                $"Clip #1: header title top ({titleBounds.Top:F1}) safely below squircle top ({squircleTop:F1})");

            // 2. Close -> let MaybeShrinkShelfCanvas() shrink back to 140 -> re-open -> canvas & Window.Height expand immediately
            island.Collapse();
            SettleFrames(island);
            DrainBackground();
            Check(!island.PluginCardOpen
                && Math.Abs(island.CanvasHeight - island.DefaultCanvasHeight) <= 0.5
                && island.Height <= island.ExpectedRequiredWindowHeightForTest + 0.5,
                $"Clip #2: after close & shrink canvas returned to 140px (canvas={island.CanvasHeight:F1}, winH={island.Height:F1})");

            island.OpenPluginCard(CodexPackage.Id);
            Check(island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5 && island.CanvasHeight > 300,
                $"Clip #2: re-open expands canvas immediately from 140px (canvas={island.CanvasHeight:F1})");
            Check(island.Height >= island.ExpectedRequiredWindowHeightForTest - 0.5 && island.Height > 300,
                $"Clip #2: re-open expands Window.Height immediately (winH={island.Height:F1})");
            SettleFrames(island);
            card = island.ActiveCodexCardForTest!;
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Clip #2 re-open after shrink");

            // 3. OnPluginCardRenewed growing content height -> _pluginCardHeight, _canvasHeight, Window.Height all grow
            island.Collapse();
            SettleFrames(island);
            DrainBackground();
            store.Remove("demo.helper");

            var minimalView = BuildFullCodexView(now, freshness: PluginFreshness.Fresh, status: null, includeEta: false);
            island.CodexParitySnapshotOverrideForTest = null;
            store.Upsert(minimalView);
            island.OpenPluginCard(CodexPackage.Id);
            SettleFrames(island);

            var heightBeforeRenew = island.PluginCardTargetHeightForTest;
            var canvasBeforeRenew = island.CanvasHeight;
            var winBeforeRenew = island.Height;
            AssertCardFitsSquircleCleanly(island, island.ActiveCodexCardForTest!, expectedPadV: 20.0, "Clip #3 before renewal");

            // Attach richer parity (capsules + 3 top models + 2 accounts) and upsert same visual snapshot with newer ObservedAt -> fires Renewed (NOT Changed!)
            var changedCount = 0;
            var renewedCount = 0;
            Action<string> onChanged = _ => changedCount++;
            Action<string> onRenewed = _ => renewedCount++;
            store.Changed += onChanged;
            store.Renewed += onRenewed;
            try
            {
                island.CodexParitySnapshotOverrideForTest = richParity;
                var renewedView = BuildFullCodexView(
                    now,
                    observedAt: now.AddSeconds(-5),
                    freshness: PluginFreshness.Fresh,
                    status: null,
                    includeEta: false);
                store.Upsert(renewedView);
            }
            finally
            {
                store.Changed -= onChanged;
                store.Renewed -= onRenewed;
            }

            Check(renewedCount == 1 && changedCount == 0,
                $"Clip #3: store fired Renewed without Changed (renewed={renewedCount}, changed={changedCount})");
            Check(island.PluginCardTargetHeightForTest > heightBeforeRenew + 80,
                $"Clip #3: OnPluginCardRenewed grew _pluginCardHeight ({heightBeforeRenew:F1} -> {island.PluginCardTargetHeightForTest:F1})");
            Check(island.CanvasHeight > canvasBeforeRenew + 80 && island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5,
                $"Clip #3: OnPluginCardRenewed grew _canvasHeight ({canvasBeforeRenew:F1} -> {island.CanvasHeight:F1})");
            Check(island.Height > winBeforeRenew + 80 && island.Height >= island.ExpectedRequiredWindowHeightForTest - 0.5,
                $"Clip #3: OnPluginCardRenewed grew Window.Height ({winBeforeRenew:F1} -> {island.Height:F1})");

            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, island.ActiveCodexCardForTest!, expectedPadV: 20.0, "Clip #3 after renewal growth");

            // 4. Active <-> Standby account switching (including with toolbar open, reproducing Symptom #2)
            card = island.ActiveCodexCardForTest!;
            var resetLabel = Loc.Island.AgyResetLabel;

            // Open toolbar to reproduce tall-window Symptom #2 environment
            island.SetToolbarOpen(true);
            SettleFrames(island);

            // Switch Active -> Standby
            Check(card.SelectAccountForTest("2222222222222222") && island.SelectedCodexAccountKeyForTest == "2222222222222222",
                "Clip #4: switched Active -> Standby");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Clip #4 Standby view (toolbar open)");

            var standbyResetTb = FindDescendants<TextBlock>(card)
                .FirstOrDefault(tb => tb.Text == resetLabel);
            Check(standbyResetTb is not null, "Clip #4: Standby Reset label present");
            var standbyResetBounds = BoundsInContentHost(island, standbyResetTb!);
            var standbyAcctBounds = BoundsInContentHost(island, card.AccountTrackForTest);
            var standbyCardBounds = BoundsInContentHost(island, card);
            var standbySquircleBottom = ((island.CanvasHeight - island.CurrentHeight) / 2.0) + island.CurrentHeight;
            Check(standbyResetBounds.Bottom <= standbyCardBounds.Bottom + 0.5
                && standbyResetBounds.Bottom < standbyAcctBounds.Top
                && standbyAcctBounds.Bottom <= standbyCardBounds.Bottom + 0.5
                && standbyAcctBounds.Bottom <= standbySquircleBottom - 18.0,
                $"Clip #4: Standby Reset [{standbyResetBounds.Top:F1},{standbyResetBounds.Bottom:F1}] and AccountTrack [{standbyAcctBounds.Top:F1},{standbyAcctBounds.Bottom:F1}] unclipped inside card & squircle (sqBottom={standbySquircleBottom:F1})");

            // Switch Standby -> Active (grows taller again with 3 top models!)
            Check(card.SelectAccountForTest("1111111111111111") && island.SelectedCodexAccountKeyForTest is null,
                "Clip #4: switched Standby -> Active");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Clip #4 Active view restored (toolbar open)");

            var activeResetTb = FindDescendants<TextBlock>(card)
                .FirstOrDefault(tb => tb.Text == resetLabel);
            Check(activeResetTb is not null, "Clip #4: Active Reset label present");
            var activeResetBounds = BoundsInContentHost(island, activeResetTb!);
            var activeAcctBounds = BoundsInContentHost(island, card.AccountTrackForTest);
            var activeCardBounds = BoundsInContentHost(island, card);
            var activeSquircleBottom = ((island.CanvasHeight - island.CurrentHeight) / 2.0) + island.CurrentHeight;
            Check(activeResetBounds.Bottom <= activeCardBounds.Bottom + 0.5
                && activeAcctBounds.Bottom <= activeCardBounds.Bottom + 0.5
                && activeAcctBounds.Bottom <= activeSquircleBottom - 18.0,
                $"Clip #4: Active Reset & AccountTrack unclipped inside card & squircle (sqBottom={activeSquircleBottom:F1})");

            island.SetToolbarOpen(false);
            SettleFrames(island);
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = originalReduced;
            island.CodexParitySnapshotOverrideForTest = null;
            island.CodexMaxContentHeightOverrideForTest = null;
            island.PluginClockOverrideForTest = null;
            Loc.SetLanguage(originalLang, notify: false);
            island.Close();
            tempDir.Delete(recursive: true);
        }
    }

    private static void TestAccountFooterStackingAndEdgeFade()
    {
        var originalLang = Loc.Current;
        var originalReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var now = BaseNowUtc();
        var tempDir = Directory.CreateTempSubdirectory("shima-codex-footer-");
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempDir.FullName);
        var store = host.Store;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            MotionPreferences.ReducedMotionOverrideForTest = true;
            island.PluginClockOverrideForTest = () => now;
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(false, immediate: true);

            clock.Emit(new IslandActivity
            {
                Id = "time",
                ProviderId = "clock",
                Title = "15:30",
                MainSlotWeight = IslandSlotWeights.ClockFallback,
            });
            Drain();
            SettleFrames(island);

            store.Upsert(BuildFullCodexView(now, freshness: PluginFreshness.Fresh, status: null, includeEta: false));

            // 1. 2 short accounts + short summary -> stays sleek single-row with no opacity mask
            var twoAcctParity = BuildRichParity(now, includeTopModels: false, includeRunning: false, accountCount: 2);
            island.CodexParitySnapshotOverrideForTest = twoAcctParity;
            island.OpenPluginCard(CodexPackage.Id);
            SettleFrames(island);

            var card = island.ActiveCodexCardForTest!;
            Check(card.IsAccountFooterVisible
                && !card.IsAccountFooterStackedForTest
                && card.AccountScrollViewerForTest.ScrollableWidth <= 0.5
                && card.AccountScrollViewerForTest.OpacityMask is null,
                $"Footer #1: 2 accounts stay single-row without overflow or mask (scrollable={card.AccountScrollViewerForTest.ScrollableWidth:F1})");
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Footer #1 2-account single-row");
            var twoRowHeight = island.PluginCardTargetHeightForTest;

            // 2. 5 accounts (e.g. George / Miruku / kaf / 小号 / 小号2) + standby summary -> stacks cleanly into 2 rows with ZERO left/right pill clipping!
            var fiveAliases = new[] { "George", "Miruku", "kaf", "小号", "小号2" };
            var fiveAccounts = fiveAliases.Select((alias, idx) => new CodexAccountEntry(
                AccountKey: $"five00000000000{idx + 1}",
                Index: idx + 1,
                Alias: alias,
                PlanType: idx == 0 ? "pro" : "plus",
                IsActive: idx == 0,
                IsHidden: false,
                IsCachedStandby: idx != 0,
                LastObservedAt: now.AddMinutes(-(idx + 1)),
                Windows:
                [
                    new CodexAccountWindowSnapshot("primary", 300, 80 - (idx * 10), now.AddHours(2).AddMinutes(15)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 75, now.AddDays(4)),
                ])).ToArray();
            island.CodexParitySnapshotOverrideForTest = twoAcctParity with
            {
                ActiveAccountKey = fiveAccounts[0].AccountKey,
                VisibleAccounts = fiveAccounts,
                AllAccounts = fiveAccounts,
            };
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island);

            var fiveScroll = card.AccountScrollViewerForTest;
            Check(card.IsAccountFooterStackedForTest
                && fiveScroll.ScrollableWidth <= 0.5
                && fiveScroll.HorizontalOffset <= 0.5
                && fiveScroll.OpacityMask is null
                && card.AccountTrackForTest.ActualWidth <= 400.5
                && island.PluginCardTargetHeightForTest > twoRowHeight + 10.0,
                $"Footer #2: 5 accounts cleanly stack to full width with zero pill clipping (stacked={card.IsAccountFooterStackedForTest}, trackW={card.AccountTrackForTest.ActualWidth:F1}, scrollable={fiveScroll.ScrollableWidth:F1}, h={twoRowHeight:F1}->{island.PluginCardTargetHeightForTest:F1})");
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Footer #2 5-account stacked");

            // 3. 10 accounts genuinely overflow 400px -> stacked + dynamic soft horizontal edge-fade OpacityMask!
            var tenAccounts = Enumerable.Range(1, 10).Select(i => new CodexAccountEntry(
                AccountKey: $"ten00000000000{i:D2}",
                Index: i,
                Alias: i == 1 ? "主账号" : $"备用号{i}",
                PlanType: "pro",
                IsActive: i == 1,
                IsHidden: false,
                IsCachedStandby: i != 1,
                LastObservedAt: now.AddMinutes(-i),
                Windows:
                [
                    new CodexAccountWindowSnapshot("primary", 300, 90 - (i * 5), now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 80, now.AddDays(5)),
                ])).ToArray();
            island.CodexParitySnapshotOverrideForTest = twoAcctParity with
            {
                ActiveAccountKey = tenAccounts[0].AccountKey,
                VisibleAccounts = tenAccounts,
                AllAccounts = tenAccounts,
            };
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island);

            var tenScroll = card.AccountScrollViewerForTest;
            Check(card.IsAccountFooterStackedForTest
                && tenScroll.ScrollableWidth > 40.0
                && tenScroll.HorizontalOffset <= 0.5
                && tenScroll.OpacityMask is LinearGradientBrush startMask
                && startMask.GradientStops.First().Color.A == 255
                && startMask.GradientStops.Last().Color.A == 0,
                $"Footer #3: 10 accounts overflow full width with right-only edge fade at start (scrollable={tenScroll.ScrollableWidth:F1})");
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "Footer #3 10-account overflow");

            // Scroll to middle -> both left and right soft edge fades active
            tenScroll.ScrollToHorizontalOffset(tenScroll.ScrollableWidth / 2.0);
            Drain();
            Check(tenScroll.OpacityMask is LinearGradientBrush midMask
                && midMask.GradientStops.First().Color.A == 0
                && midMask.GradientStops.Last().Color.A == 0,
                $"Footer #3: mid-scroll activates both left & right soft edge fades (offset={tenScroll.HorizontalOffset:F1})");

            // Scroll to end -> left-only soft edge fade active
            tenScroll.ScrollToHorizontalOffset(tenScroll.ScrollableWidth);
            Drain();
            Check(tenScroll.OpacityMask is LinearGradientBrush endMask
                && endMask.GradientStops.First().Color.A == 0
                && endMask.GradientStops.Last().Color.A == 255,
                $"Footer #3: end-scroll switches to left-only soft edge fade (offset={tenScroll.HorizontalOffset:F1})");

            // Drop back to 5 accounts -> resets HorizontalOffset to 0 and clears OpacityMask to null
            island.CodexParitySnapshotOverrideForTest = twoAcctParity with
            {
                ActiveAccountKey = fiveAccounts[0].AccountKey,
                VisibleAccounts = fiveAccounts,
                AllAccounts = fiveAccounts,
            };
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island);
            Check(tenScroll.ScrollableWidth <= 0.5
                && tenScroll.HorizontalOffset <= 0.5
                && tenScroll.OpacityMask is null,
                "Footer #3: returning to 5 fitting accounts resets HorizontalOffset=0 and clears OpacityMask");
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = originalReduced;
            island.CodexParitySnapshotOverrideForTest = null;
            island.PluginClockOverrideForTest = null;
            Loc.SetLanguage(originalLang, notify: false);
            island.Close();
            tempDir.Delete(recursive: true);
        }
    }

    private static void TestCompactScreenVerticalScrollCap()
    {
        var originalLang = Loc.Current;
        var originalReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var now = BaseNowUtc();
        var tempDir = Directory.CreateTempSubdirectory("shima-codex-scrollcap-");
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempDir.FullName);
        var store = host.Store;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            Loc.SetLanguage(UiLanguage.En, notify: false);
            MotionPreferences.ReducedMotionOverrideForTest = true;
            island.PluginClockOverrideForTest = () => now;
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(false, immediate: true);

            clock.Emit(new IslandActivity
            {
                Id = "time",
                ProviderId = "clock",
                Title = "15:30",
                MainSlotWeight = IslandSlotWeights.ClockFallback,
            });
            Drain();
            SettleFrames(island);

            // Simulate compact screen cap (240px max content) with full 10-account Codex card
            island.CodexMaxContentHeightOverrideForTest = 240.0;
            island.CodexParitySnapshotOverrideForTest = BuildRichParity(now, includeTopModels: true, includeRunning: true, accountCount: 10);
            store.Upsert(BuildFullCodexView(now, freshness: PluginFreshness.Stale, status: "Refresh failed while retrying"));
            island.OpenPluginCard(CodexPackage.Id);
            SettleFrames(island);

            var card = island.ActiveCodexCardForTest!;
            var scroll = card.ContentScrollViewerForTest;
            Check(Math.Abs(card.ActualHeight - 240.0) <= 1.0 && scroll.ScrollableHeight > 60.0,
                $"ScrollCap: card capped cleanly at 240px with vertical scroll (actual={card.ActualHeight:F1}, scrollable={scroll.ScrollableHeight:F1})");
            AssertCardFitsSquircleCleanly(island, card, expectedPadV: 20.0, "ScrollCap compact screen");

            // Wheel on card body scrolls vertically instead of silent flat clipping
            var wheelDown = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            card.BodyTransitionForTest.RaiseEvent(wheelDown);
            Drain();
            Check(wheelDown.Handled && scroll.VerticalOffset > 10.0,
                $"ScrollCap: mouse wheel scrolls card vertically (offset={scroll.VerticalOffset:F1})");

            // Wheel on overflowing 10-account strip STILL scrolls account strip horizontally (not stolen by vertical scroll)
            var vertBefore = scroll.VerticalOffset;
            var wheelAcct = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            card.AccountTrackForTest.RaiseEvent(wheelAcct);
            Drain();
            Check(wheelAcct.Handled
                && card.AccountScrollViewerForTest.HorizontalOffset > 10.0
                && Math.Abs(scroll.VerticalOffset - vertBefore) < 0.5,
                $"ScrollCap: 10-account strip preserves horizontal wheel scroll (hOffset={card.AccountScrollViewerForTest.HorizontalOffset:F1})");
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = originalReduced;
            island.CodexParitySnapshotOverrideForTest = null;
            island.CodexMaxContentHeightOverrideForTest = null;
            island.PluginClockOverrideForTest = null;
            Loc.SetLanguage(originalLang, notify: false);
            island.Close();
            tempDir.Delete(recursive: true);
        }
    }

    private static void TestGenericAndQuickNotesOpenReopen()
    {
        var originalReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var now = BaseNowUtc();
        var tempDir = Directory.CreateTempSubdirectory("shima-generic-clip-");
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempDir.FullName);
        var store = host.Store;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            MotionPreferences.ReducedMotionOverrideForTest = true;
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(false, immediate: true);

            clock.Emit(new IslandActivity
            {
                Id = "time",
                ProviderId = "clock",
                Title = "15:30",
                MainSlotWeight = IslandSlotWeights.ClockFallback,
            });
            Drain();
            SettleFrames(island);
            DrainBackground();

            // 5A. QuickNotesCardView open -> close & shrink to 140 -> reopen
            host.Notes.SetEnabled(true);
            for (var i = 1; i <= 4; i++)
                host.Notes.TryAdd(QuickNoteKind.Todo, $"Verify card clip regression item #{i}", out _);

            island.OpenPluginCard(QuickNotesPlugin.Id);
            Check(island.PluginCardOpen
                && island.PluginContent.Content is QuickNotesCardView
                && island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5
                && island.CanvasHeight > 220,
                $"Clip #5 QuickNotes open: canvas expanded immediately ({island.CanvasHeight:F1})");
            SettleFrames(island);
            var notesCard = (QuickNotesCardView)island.PluginContent.Content;
            AssertCardFitsSquircleCleanly(island, notesCard, expectedPadV: 18.0, "Clip #5 QuickNotes initial open");

            // Verify PluginTransitionContainer Border host works on QuickNotes filter switch
            Check(notesCard.FilterStripForTest.SelectByIdForTest("todos"), "Clip #5 QuickNotes filter switch");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, notesCard, expectedPadV: 18.0, "Clip #5 QuickNotes after filter switch");

            island.Collapse();
            SettleFrames(island);
            DrainBackground();
            Check(Math.Abs(island.CanvasHeight - island.DefaultCanvasHeight) <= 0.5,
                $"Clip #5 QuickNotes shrunk canvas back to 140px ({island.CanvasHeight:F1})");

            island.OpenPluginCard(QuickNotesPlugin.Id);
            Check(island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5 && island.CanvasHeight > 220,
                $"Clip #5 QuickNotes reopen: canvas expanded immediately ({island.CanvasHeight:F1})");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, (QuickNotesCardView)island.PluginContent.Content, expectedPadV: 18.0, "Clip #5 QuickNotes reopen");

            island.Collapse();
            SettleFrames(island);
            DrainBackground();
            host.Notes.SetEnabled(false);

            // 5B. DeclarativeCardRenderer open -> close & shrink to 140 -> reopen
            var richDeclarative = new PluginView(
                "decl.tall",
                "Tall Declarative",
                "Fixture",
                new PluginSnapshot(
                    "decl-1",
                    1,
                    now,
                    900,
                    "Tall summary",
                    null,
                    [
                        new PluginHeader("Tall Declarative", "Subtitle details", "gauge", new PluginBadge("OK", "ok")),
                        new PluginProgress("CPU Usage", 0.42, "42%", "ok"),
                        new PluginProgress("Memory Usage", 0.71, "71%", "warn"),
                        new PluginProgress("Disk Cache", 0.88, "88%", "critical"),
                        new PluginText("Detailed status line verifying declarative card fits cleanly with symmetrical vertical padding.", false),
                        new PluginActions([new PluginAction("refresh", "Refresh")]),
                    ]),
                PluginFreshness.Fresh,
                LastObservedAt: now);
            store.Upsert(richDeclarative);

            island.OpenPluginCard("decl.tall");
            Check(island.PluginCardOpen
                && island.PluginContent.Content is DeclarativeCardRenderer
                && island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5
                && island.CanvasHeight > 200,
                $"Clip #5 Declarative open: canvas expanded immediately ({island.CanvasHeight:F1})");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, (DeclarativeCardRenderer)island.PluginContent.Content, expectedPadV: 18.0, "Clip #5 Declarative initial open");

            island.Collapse();
            SettleFrames(island);
            DrainBackground();
            Check(Math.Abs(island.CanvasHeight - island.DefaultCanvasHeight) <= 0.5,
                $"Clip #5 Declarative shrunk canvas back to 140px ({island.CanvasHeight:F1})");

            island.OpenPluginCard("decl.tall");
            Check(island.CanvasHeight >= island.ExpectedPluginCardCanvasHeightForTest - 0.5 && island.CanvasHeight > 200,
                $"Clip #5 Declarative reopen: canvas expanded immediately ({island.CanvasHeight:F1})");
            SettleFrames(island);
            AssertCardFitsSquircleCleanly(island, (DeclarativeCardRenderer)island.PluginContent.Content, expectedPadV: 18.0, "Clip #5 Declarative reopen");
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = originalReduced;
            island.Close();
            tempDir.Delete(recursive: true);
        }
    }
}
