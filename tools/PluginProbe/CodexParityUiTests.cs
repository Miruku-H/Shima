using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using Shima.Settings;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class CodexParityUiTests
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
        TestModelAndCompactPeek();
        TestIslandCardAndMultiAccountUi(root);
        TestSettingsAccountManagerUi(root);
        Console.WriteLine("PASS Codex Parity UI · card / peek / multi-account / settings");
    }

    private static DateTimeOffset BaseNowUtc()
    {
        var local = new DateTime(2026, 12, 24, 15, 30, 0);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
    }

    private static PluginView BuildLiveCodexView(
        DateTimeOffset nowUtc,
        double pct5h,
        double pct7d,
        string? planType = "pro",
        string? accountKey = "aaaaaaaaaaaaaaaa")
    {
        var obs = nowUtc.AddSeconds(-25);
        var quota = new QuotaCardData(
            Status: QuotaStatus.Ok,
            IsSample: false,
            SyncedAtUtc: obs,
            Windows:
            [
                new QuotaWindowData("primary", "5 hours", 300, pct5h, nowUtc.AddHours(2).AddMinutes(15), 14.0, nowUtc.AddHours(1).AddMinutes(40)),
                new QuotaWindowData("secondary", "7 days", 10080, pct7d, nowUtc.AddDays(4).AddHours(6), null, null),
            ],
            AccountKey: accountKey,
            PlanType: planType);
        var snap = new PluginSnapshot("codex-live", 42, obs, 900, "Codex", new PluginRightSplit($"{(int)pct5h}%", "ok", pct5h / 100.0), [], quota);
        return new PluginView(CodexPackage.Id, CodexMonitor.Name, CodexMonitor.Attribution, snap, PluginFreshness.Fresh, LastObservedAt: obs);
    }

    private static CodexMultiAccountSnapshot BuildTwoAccountParity(
        DateTimeOffset nowUtc,
        bool standbyFiveHourReset = true,
        bool running = true,
        bool includeTopModels = true)
    {
        var acct1 = new CodexAccountEntry(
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
                new CodexAccountWindowSnapshot("primary", 300, 84.0, nowUtc.AddHours(2).AddMinutes(15), 14.0, TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(40)), IsReset: false),
                new CodexAccountWindowSnapshot("secondary", 10080, 62.0, nowUtc.AddDays(4).AddHours(6)),
            ]);

        var acct2Windows = standbyFiveHourReset
            ? new[]
            {
                new CodexAccountWindowSnapshot("primary", 300, 100.0, nowUtc.AddMinutes(-5), IsReset: true),
                new CodexAccountWindowSnapshot("secondary", 10080, 91.0, nowUtc.AddDays(5).AddHours(3), IsReset: false),
            }
            : new[]
            {
                new CodexAccountWindowSnapshot("primary", 300, 82.0, nowUtc.AddHours(2).AddMinutes(15), IsReset: false),
                new CodexAccountWindowSnapshot("secondary", 10080, 77.0, nowUtc.AddDays(5).AddHours(3), IsReset: false),
            };

        var acct2 = new CodexAccountEntry(
            AccountKey: "2222222222222222",
            Index: 2,
            Alias: standbyFiveHourReset ? "副号" : null,
            PlanType: "plus",
            IsActive: false,
            IsHidden: false,
            IsCachedStandby: true,
            LastObservedAt: nowUtc.AddMinutes(-12),
            Windows: acct2Windows);

        var runningList = running
            ? new[]
            {
                new AgyRunningConversation("s1", "gpt-5.4", "GPT-5.4", "codex", "generating"),
                new AgyRunningConversation("s2", "gpt-5.4", "GPT-5.4", "codex", "thinking"),
                new AgyRunningConversation("s3", "o3", "o3", "codex", "tool"),
            }
            : Array.Empty<AgyRunningConversation>();

        var nowMs = nowUtc.ToUnixTimeMilliseconds();
        var topModels = includeTopModels
            ? new[]
            {
                new AgyModelUsage("gpt-5.4", "GPT-5.4", "codex", 42, 1_450_000, nowMs, IsActive: true),
                new AgyModelUsage("o3", "o3", "codex", 18, 620_000, nowMs - 60_000, IsActive: false),
                new AgyModelUsage("gpt-5.3-codex", "GPT-5.3", "codex", 9, 210_000, nowMs - 120_000, IsActive: false),
                new AgyModelUsage("o4-mini", "o4-mini", "codex", 4, 80_000, nowMs - 180_000, IsActive: false),
            }
            : Array.Empty<AgyModelUsage>();

        var telemetry = new CodexTelemetrySnapshot(
            ActiveModelName: "gpt-5.4",
            ActiveModelShortName: "GPT-5.4",
            TopModels: topModels,
            Running: runningList,
            RunningTasks: [],
            ObservedAtMs: nowUtc.ToUnixTimeMilliseconds());

        return new CodexMultiAccountSnapshot(
            ActiveAccountKey: acct1.AccountKey,
            VisibleAccounts: [acct1, acct2],
            AllAccounts: [acct1, acct2],
            Telemetry: telemetry);
    }

    private static void TestModelAndCompactPeek()
    {
        var original = Loc.Current;
        var now = BaseNowUtc();
        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var view = BuildLiveCodexView(now, pct5h: 84, pct7d: 62);
            var parityReset = BuildTwoAccountParity(now, standbyFiveHourReset: true, running: true, includeTopModels: true);

            // 1. Active account model parity
            var activeModel = CodexQuotaModelBuilder.BuildCard(view, now, parityReset, selectedAccountKey: null);
            Check(!activeModel.IsStandbyView && activeModel.PlanType == "Pro", "Model: active view resolves Pro plan type");
            Check(activeModel.ModelCapsules.Length == 2
                && activeModel.ModelCapsules[0] == new CodexModelCapsule("GPT-5.4 ×2", true)
                && activeModel.ModelCapsules[1] == new CodexModelCapsule("o3", true),
                "Model: running conversations grouped into GPT-5.4 ×2 and o3 capsules");
            Check(activeModel.TopModels.Length == 3
                && activeModel.TopModels[0].DisplayName == "GPT-5.4"
                && activeModel.TopModels[0].TokensText == "1.5M",
                "Model: active view caps 7d TopModels at 3 formatted via AgyQuotaFormat.FormatTokens");
            Check(activeModel.Accounts.Length == 2
                && activeModel.Accounts[0].IsSelected && activeModel.Accounts[0].IsActive && activeModel.Accounts[0].Label == "主号"
                && !activeModel.Accounts[1].IsSelected && !activeModel.Accounts[1].IsActive && activeModel.Accounts[1].Label == "副号",
                "Model: multi-account tabs preserve active indicator and custom aliases");
            Check(activeModel.StandbySummaryText == "备用 副号 · 5h 已恢复",
                $"Model: ZH standby ready footer summary ({activeModel.StandbySummaryText})");

            // 2. Active view with non-reset standby (82% · 2h15m)
            var parityCountdown = BuildTwoAccountParity(now, standbyFiveHourReset: false, running: false, includeTopModels: true);
            var idleActive = CodexQuotaModelBuilder.BuildCard(view, now, parityCountdown, selectedAccountKey: null);
            Check(idleActive.ModelCapsules.Length == 1
                && idleActive.ModelCapsules[0] == new CodexModelCapsule("GPT-5.4", false),
                "Model: idle telemetry falls back to single muted ActiveModelShortName capsule");
            Check(idleActive.StandbySummaryText == "备用 账号 2 · 5h 82% · 2h15m",
                $"Model: ZH standby countdown summary ({idleActive.StandbySummaryText})");

            // 3. Standby view with IsReset = true offline projection + TopModels suppressed
            var standbyModel = CodexQuotaModelBuilder.BuildCard(view, now, parityReset, selectedAccountKey: "2222222222222222");
            Check(standbyModel.IsStandbyView && standbyModel.PlanType == "Plus" && standbyModel.TopModels.IsDefaultOrEmpty,
                "Model: standby view flags IsStandbyView, uses standby PlanType, hides TopModels");
            Check(standbyModel.Windows.Length == 2
                && standbyModel.Windows[0].IsReset
                && standbyModel.Windows[0].PercentText == "100%"
                && standbyModel.Windows[0].CountdownText == "已恢复"
                && string.IsNullOrEmpty(standbyModel.Windows[0].ResetClockText),
                "Model: standby offline reset window renders 100% + 已恢复");
            Check(standbyModel.StandbySummaryText == "备用账号缓存数据",
                $"Model: standby footer text ({standbyModel.StandbySummaryText})");

            // 4. Hidden/missing selected key auto-falls back to active
            var fallbackModel = CodexQuotaModelBuilder.BuildCard(view, now, parityReset, selectedAccountKey: "deadbeef00000000");
            Check(!fallbackModel.IsStandbyView && fallbackModel.ViewedAccountKey == "1111111111111111",
                "Model: unknown/hidden selectedAccountKey auto-falls back to active account");

            // 5. EN localization check
            Loc.SetLanguage(UiLanguage.En, notify: false);
            var enActive = CodexQuotaModelBuilder.BuildCard(view, now, parityReset, null);
            var enCountdown = CodexQuotaModelBuilder.BuildCard(view, now, parityCountdown, null);
            var enStandby = CodexQuotaModelBuilder.BuildCard(view, now, parityReset, "2222222222222222");
            Check(enActive.StandbySummaryText == "Standby 副号 · 5h Ready", $"Model: EN standby ready ({enActive.StandbySummaryText})");
            Check(enCountdown.StandbySummaryText == "Standby Acct 2 · 5h 82% · 2h15m", $"Model: EN standby countdown ({enCountdown.StandbySummaryText})");
            Check(enStandby.Windows[0].CountdownText == "Ready" && enStandby.StandbySummaryText == "Cached standby snapshot",
                "Model: EN standby Ready & Cached standby snapshot");

            // 6. QuotaSample ignores live parity snapshot completely
            var sampleSnap = new PluginSnapshot("sample", 1, now, 900, "Sample", null, [new PluginProgress("5h", 0.74, "74%", "ok")]);
            CodexQuotaData.Attach(sampleSnap, new CodexQuotaData([], now, IsSample: true));
            var sampleView = new PluginView(CodexPackage.Id, QuotaSample.Name, QuotaSample.Attribution, sampleSnap, PluginFreshness.Fresh, LastObservedAt: now);
            var sampleCard = CodexQuotaModelBuilder.BuildCard(sampleView, now, parityReset, "2222222222222222");
            var samplePeek = CodexQuotaModelBuilder.BuildCompactPeek(sampleView, now, parityReset);
            Check(sampleCard.IsSample && !sampleCard.IsStandbyView && sampleCard.Accounts.IsDefaultOrEmpty
                && sampleCard.ModelCapsules.IsDefaultOrEmpty && samplePeek.Title == "Codex",
                "Model: QuotaSample stays strictly isolated from live Codex parity snapshot");

            // 7. Compact peek with live telemetry shows active/running model title + tightest window
            var runningOnlyGpt = parityReset with
            {
                Telemetry = parityReset.Telemetry with
                {
                    Running =
                    [
                        new AgyRunningConversation("s1", "gpt-5.4", "GPT-5.4", "codex", "generating"),
                        new AgyRunningConversation("s2", "gpt-5.4", "GPT-5.4", "codex", "thinking"),
                    ],
                },
            };
            var peekTight7d = CodexQuotaModelBuilder.BuildCompactPeek(BuildLiveCodexView(now, pct5h: 88, pct7d: 35), now, runningOnlyGpt);
            Check(peekTight7d.Title == "GPT-5.4 ×2" && peekTight7d.FullSubtitle.StartsWith("7d 35%", StringComparison.Ordinal),
                $"Peek: running model title + tightest window first ({peekTight7d.Title} | {peekTight7d.FullSubtitle})");

            var idlePeek = CodexQuotaModelBuilder.BuildCompactPeek(BuildLiveCodexView(now, pct5h: 40, pct7d: 85), now, parityCountdown);
            Check(idlePeek.Title == "GPT-5.4" && idlePeek.FullSubtitle.StartsWith("5h 40%", StringComparison.Ordinal),
                $"Peek: idle active model title + tightest 5h first ({idlePeek.Title} | {idlePeek.FullSubtitle})");
        }
        finally
        {
            Loc.SetLanguage(original, notify: false);
        }
    }

    private static void SimulateWpfLeftClick(UIElement target)
    {
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = Mouse.MouseDownEvent });
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = Mouse.MouseUpEvent });
    }

    private static void SettleFrames(IslandWindow island, string name, bool save = false)
    {
        var frames = 0;
        while (island.IsRenderHooked && frames < 360)
        {
            island.StepRenderFrameForTest(1d / 120);
            frames++;
        }
        island.UpdateLayout();
        if (save)
            Save(island.IslandBody, name);
    }

    private static void TestIslandCardAndMultiAccountUi(string root)
    {
        var original = Loc.Current;
        var origReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var now = BaseNowUtc();
        var tempDir = Directory.CreateTempSubdirectory("shima-codex-parity-island-");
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

            clock.Emit(new IslandActivity { Id = "time", ProviderId = "clock", Title = "15:30", MainSlotWeight = IslandSlotWeights.ClockFallback });
            var liveView = BuildLiveCodexView(now, pct5h: 84, pct7d: 62);
            var parity = BuildTwoAccountParity(now, standbyFiveHourReset: true, running: true, includeTopModels: true);
            island.CodexParitySnapshotOverrideForTest = parity;
            store.Upsert(liveView);
            Drain();
            SettleFrames(island, "codex-parity-init");

            // 1. Collapsed & not peeking: CodexTelemetryChanged does zero idle render work
            Check(!island.IsRenderHooked, "Island: settled idle before telemetry notification");
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            Check(!island.IsRenderHooked && !island.PluginCardOpen && !island.PluginPeekActive,
                "Island: CodexTelemetryChanged stays 0% idle when collapsed & not peeking");

            // 2. Compact peek live update on CodexTelemetryChanged
            island.BindViews(AppConfig.DefaultToolbarOrder.Select(id => new IslandView("X", id, id, () => null)).ToArray());
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && !island.PluginCardOpen,
                "Island: enter compact Codex peek");
            SettleFrames(island, "codex-parity-peek-zh-dark", save: true);
            Check(island.PluginPeekTitleForTest.Contains("GPT-5.4 ×2", StringComparison.Ordinal)
                && island.PluginPeekSubtitleForTest.Contains("7d 62%", StringComparison.Ordinal),
                $"Island: compact peek shows running model title & tightest window ({island.PluginPeekTitleForTest} | {island.PluginPeekSubtitleForTest})");

            // Change telemetry to idle "o3" and verify coalesced refresh updates compact peek
            var idleTelemetryParity = parity with
            {
                Telemetry = parity.Telemetry with
                {
                    Running = [],
                    ActiveModelName = "o3",
                    ActiveModelShortName = "o3",
                },
            };
            island.CodexParitySnapshotOverrideForTest = idleTelemetryParity;
            island.NotifyCodexTelemetryChangedForTest();
            island.NotifyCodexTelemetryChangedForTest(); // coalesced duplicate
            Drain();
            Check(island.PluginPeekTitleForTest == "o3",
                $"Island: coalesced CodexTelemetryChanged updates compact peek live ({island.PluginPeekTitleForTest})");

            // Restore running parity & open expanded card
            island.CodexParitySnapshotOverrideForTest = parity;
            island.ToggleExpanded();
            SettleFrames(island, "codex-parity-active-zh-dark", save: true);
            var card = island.ActiveCodexCardForTest!;
            Check(card is not null
                && card.IsPlanBadgeVisible && card.PlanBadgeText == "Pro"
                && card.IsModelCapsulesVisible && card.ModelCapsuleCount == 2
                && card.IsTopModelsVisible && card.TopModelRowCount == 3
                && card.IsAccountFooterVisible && card.AccountSegmentCount == 2
                && card.StandbySummaryText == "备用 副号 · 5h 已恢复"
                && island.CurrentHeight >= card.ActualHeight + 32,
                $"Island: active Codex card renders plan, capsules, top3, switcher, summary without clipping (h={island.CurrentHeight:F1}, content={card?.ActualHeight:F1})");

            // Light surface parity
            island.SetLightSurfaceForTest(true, immediate: true);
            SettleFrames(island, "codex-parity-active-zh-light", save: true);
            island.SetLightSurfaceForTest(false, immediate: true);
            SettleFrames(island, "codex-parity-active-zh-dark-back");

            // 3. Click standby account segment via real WPF click -> switches view without collapsing
            var segBorders = card!.GetAccountSegmentBordersForTest();
            Check(segBorders.Count == 2, "Island: two clickable account segments present");
            SimulateWpfLeftClick(segBorders[1]);
            Drain();
            SettleFrames(island, "codex-parity-standby-zh-dark", save: true);
            Check(island.PluginCardOpen
                && island.SelectedCodexAccountKeyForTest == "2222222222222222"
                && card.IsHeaderBadgeVisible && card.HeaderBadgeText == "备用账号"
                && card.PlanBadgeText == "Plus"
                && !card.IsTopModelsVisible
                && card.StandbySummaryText == "备用账号缓存数据"
                && card.CurrentModel!.Windows[0].PercentText == "100%"
                && card.CurrentModel.Windows[0].CountdownText == "已恢复"
                && !card.BodyTransitionForTest.IsTransitionActiveForTest,
                "Island: clicking standby segment swaps to standby view cleanly and respects ReducedMotion");

            // 4. Standby selection persists across live active refresh
            store.Upsert(BuildLiveCodexView(now.AddSeconds(30), pct5h: 79, pct7d: 60));
            Drain();
            Check(island.SelectedCodexAccountKeyForTest == "2222222222222222" && card.CurrentModel!.IsStandbyView,
                "Island: standby selection stays pinned across live active refreshes");

            // 5. Hiding/removing the selected standby account auto-falls back to active
            var singleAccountParity = parity with
            {
                VisibleAccounts = [parity.VisibleAccounts[0]],
            };
            island.CodexParitySnapshotOverrideForTest = singleAccountParity;
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            Check(island.SelectedCodexAccountKeyForTest is null
                && !card.CurrentModel!.IsStandbyView
                && !card.IsAccountFooterVisible
                && card.IsTopModelsVisible,
                "Island: removing/hiding selected standby account auto-falls back to active account");

            // 6. Multi-account footer stacking (6 short accounts fit cleanly with zero clipping) + 10-account horizontal ScrollViewer & mouse-wheel support
            var sixAccounts = Enumerable.Range(1, 6).Select(i => new CodexAccountEntry(
                AccountKey: $"acc000000000000{i}",
                Index: i,
                Alias: i == 1 ? "主账号" : $"备用{i}",
                PlanType: "pro",
                IsActive: i == 1,
                IsHidden: false,
                IsCachedStandby: i != 1,
                LastObservedAt: now.AddMinutes(-i),
                Windows:
                [
                    new CodexAccountWindowSnapshot("primary", 300, 100 - (i * 8), now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 80, now.AddDays(5)),
                ])).ToArray();
            island.CodexParitySnapshotOverrideForTest = parity with
            {
                ActiveAccountKey = sixAccounts[0].AccountKey,
                VisibleAccounts = sixAccounts,
                AllAccounts = sixAccounts,
            };
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island, "codex-parity-6accts-zh-dark", save: true);
            var acctScroll = card.AccountScrollViewerForTest;
            Check(card.AccountSegmentCount == 6
                && card.IsAccountFooterStackedForTest
                && !acctScroll.Focusable
                && acctScroll.ScrollableWidth <= 0.5
                && !string.IsNullOrEmpty(card.StandbySummaryText)
                && card.ActualWidth <= 401.0,
                $"Island: 6 short accounts stack cleanly to full width with zero clipping (w={card.ActualWidth:F1}, scrollable={acctScroll.ScrollableWidth:F1}, summary='{card.StandbySummaryText}')");

            var tenAccounts = Enumerable.Range(1, 10).Select(i => new CodexAccountEntry(
                AccountKey: $"acc0000000000{i:D2}",
                Index: i,
                Alias: i == 1 ? "主账号" : $"备用号{i}",
                PlanType: "pro",
                IsActive: i == 1,
                IsHidden: false,
                IsCachedStandby: i != 1,
                LastObservedAt: now.AddMinutes(-i),
                Windows:
                [
                    new CodexAccountWindowSnapshot("primary", 300, 100 - (i * 6), now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 80, now.AddDays(5)),
                ])).ToArray();
            island.CodexParitySnapshotOverrideForTest = parity with
            {
                ActiveAccountKey = tenAccounts[0].AccountKey,
                VisibleAccounts = tenAccounts,
                AllAccounts = tenAccounts,
            };
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island, "codex-parity-10accts-zh-dark", save: true);
            Check(card.AccountSegmentCount == 10
                && !acctScroll.Focusable
                && acctScroll.ScrollableWidth > 10
                && !string.IsNullOrEmpty(card.StandbySummaryText)
                && card.ActualWidth <= 401.0,
                $"Island: 10+ accounts stay bounded with horizontal ScrollViewer (w={card.ActualWidth:F1}, scrollable={acctScroll.ScrollableWidth:F1}, summary='{card.StandbySummaryText}')");

            var wheelRight = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            card.AccountTrackForTest.RaiseEvent(wheelRight);
            Drain();
            Check(wheelRight.Handled && acctScroll.HorizontalOffset > 10,
                $"Island: mouse wheel horizontally scrolls overflowing account strip (offset={acctScroll.HorizontalOffset:F1})");

            var wheelLeft = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            card.AccountTrackForTest.RaiseEvent(wheelLeft);
            Drain();
            Check(wheelLeft.Handled && acctScroll.HorizontalOffset < 1.0,
                "Island: reverse mouse wheel scrolls account strip back to 0");

            // 7. EN screenshot + click-to-collapse resets _selectedCodexAccountKey
            Loc.SetLanguage(UiLanguage.En, notify: true);
            island.CodexParitySnapshotOverrideForTest = parity;
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island, "codex-parity-active-en-dark", save: true);
            Check(card.StandbySummaryText == "Standby 副号 · 5h Ready",
                $"Island: EN active card footer localized ({card.StandbySummaryText})");

            // 8. Animated 120fps account switch parity (matches AGY Quota):
            //    full-card PluginSwapSnapshot + _pluginSwap spring in lockstep with _height,
            //    zero competing 60fps inner _bodyTransition horizontal slide, zero rebuild on unchanged telemetry!
            MotionPreferences.ReducedMotionOverrideForTest = false;
            var currentView = store.Find(CodexPackage.Id)!;
            var unchangedRebuild = card.Update(currentView, [currentView], false, now, parity, null);
            Check(!unchangedRebuild, "CodexQuotaCardView: unchanged telemetry update skips visual tree rebuild");
            _ = card.Update(currentView, [currentView], false, now.AddSeconds(60), parity, null);
            var beforeSync = card.SyncText;
            var syncOnlyRebuild = card.Update(currentView, [currentView], false, now.AddSeconds(66), parity, null);
            Check(!syncOnlyRebuild
                && !string.Equals(card.SyncText, beforeSync, StringComparison.Ordinal)
                && card.SyncText.StartsWith("Updated ", StringComparison.Ordinal),
                $"CodexQuotaCardView: sync-only tick updates text in-place without rebuild ({beforeSync} -> {card.SyncText})");

            island.PluginClockOverrideForTest = () => now;
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            SettleFrames(island, "codex-switch-active-before", save: true);
            var activeH = island.CurrentHeight;

            var animatedSegs = card.GetAccountSegmentBordersForTest();
            Check(animatedSegs.Count == 2, "Animated switch: two account segments ready");
            SimulateWpfLeftClick(animatedSegs[1]);
            Drain();

            Check(island.IsPluginSwapActiveForTest
                && !card.BodyTransitionForTest.IsTransitionActiveForTest
                && island.IsRenderHooked,
                "Animated switch: uses unified 120fps PluginSwapSnapshot spring instead of inner 60fps horizontal slide");

            // Capture mid-transition frames at ~42ms (5 frames @ 120fps) and ~100ms (12 frames @ 120fps)
            for (var f = 0; f < 5; f++) island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();
            Save(island.IslandBody, "codex-switch-to-standby-mid-42ms");
            Check(island.IsPluginSwapActiveForTest && !card.BodyTransitionForTest.IsTransitionActiveForTest,
                "Animated switch: mid-transition 42ms frame keeps unified swap active cleanly");

            for (var f = 0; f < 7; f++) island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();
            Save(island.IslandBody, "codex-switch-to-standby-mid-100ms");

            SettleFrames(island, "codex-switch-to-standby-settled", save: true);
            var standbyH = island.CurrentHeight;
            Check(!island.IsPluginSwapActiveForTest
                && !island.IsRenderHooked
                && standbyH < activeH - 40.0
                && island.SelectedCodexAccountKeyForTest == "2222222222222222",
                $"Animated switch: shrinks smoothly from {activeH:F1} to {standbyH:F1} and settles at 0% idle CPU");

            // Switch back standby -> active (expanding smoothly) and verify mid-transition + settle
            var backSegs = card.GetAccountSegmentBordersForTest();
            SimulateWpfLeftClick(backSegs[0]);
            Drain();
            Check(island.IsPluginSwapActiveForTest && !card.BodyTransitionForTest.IsTransitionActiveForTest,
                "Animated switch back: activates unified 120fps swap on expansion");
            for (var f = 0; f < 6; f++) island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();
            Save(island.IslandBody, "codex-switch-back-active-mid-50ms");
            SettleFrames(island, "codex-switch-back-active-settled", save: true);
            Check(!island.IsPluginSwapActiveForTest
                && !island.IsRenderHooked
                && Math.Abs(island.CurrentHeight - activeH) <= 1.5
                && island.SelectedCodexAccountKeyForTest is null,
                $"Animated switch back: expands cleanly back to {island.CurrentHeight:F1} and settles at 0% idle CPU");

            MotionPreferences.ReducedMotionOverrideForTest = true;
            Check(card.SelectAccountForTest("2222222222222222") && island.SelectedCodexAccountKeyForTest == "2222222222222222",
                "Island: select standby before collapse");
            island.Collapse();
            Drain();
            Check(!island.PluginCardOpen && island.SelectedCodexAccountKeyForTest is null,
                "Island: collapsing Codex card resets selected standby account key");
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = origReduced;
            island.CodexParitySnapshotOverrideForTest = null;
            island.PluginClockOverrideForTest = null;
            Loc.SetLanguage(original, notify: false);
            island.Close();
            tempDir.Delete(recursive: true);
        }
    }

    private static void TestSettingsAccountManagerUi(string root)
    {
        var original = Loc.Current;
        var now = DateTimeOffset.UtcNow;
        var tempDir = Directory.CreateTempSubdirectory("shima-codex-parity-settings-");
        using var plugins = new PluginHost(Dispatcher.CurrentDispatcher, tempDir.FullName);
        plugins.Start();
        var cfg = new AppConfig
        {
            Language = UiLanguage.Zh,
            PersistencePathOverride = Path.Combine(tempDir.FullName, "config.json"),
        };
        var bridge = new SettingsBridge
        {
            Config = cfg, Plugins = plugins, ToggleExpanded = () => { }, Exit = () => { },
            SetDotMode = v => cfg.DotMode = v, SetPulse = v => cfg.PulseEnabled = v,
            SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v, SetLyrics = v => cfg.LyricsEnabled = v,
            SetLyricTranslation = v => cfg.LyricTranslation = v, SetLyricOffset = v => cfg.LyricOffsetMs = v,
            SetWeather = v => cfg.WeatherEnabled = v,
            SetLocation = (lat, lon, region) => (cfg.Latitude, cfg.Longitude, cfg.WeatherRegion) = (lat, lon, region),
            HotkeyLabel = _ => null, SetHotkey = (_, spec) => spec, SubscribeHotkeyFired = _ => { },
            UnsubscribeHotkeyFired = _ => { }, SetAutoStart = _ => true, AutoStartEnabled = () => false,
            SetStartMenu = _ => true, StartMenuRegistered = () => false, OpenConfigFolder = () => { },
            Providers = [],
        };

        SettingsWindow? win = null;
        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            SettingsWindowHost.Show(bridge, SettingsNavigationTarget.Plugins);
            Drain();
            win = Application.Current.Windows.OfType<SettingsWindow>().Single();
            win.UpdateLayout();
            Drain();

            PluginSettings Panel() => (PluginSettings)win.PluginSettingsHost.Children[0];
            var page = Panel();
            page.MonitorManage.IsExpanded = true;
            win.UpdateLayout();
            Drain();

            // 1. Empty state (0 visible & 0 hidden -> no fake fallback slots!)
            Check(page.CodexAccountsTitleForTest == "Codex 账号"
                && page.IsCodexEmptyHintVisibleForTest
                && page.GetCodexAliasBoxesForTest().Count == 0
                && !page.IsCodexHiddenRestoreRowVisibleForTest,
                "Settings: empty Codex accounts shows calm empty hint with zero fake slots");

            // 2. Seed 2 accounts -> cards appear with active dot/badge & live QuotaSummary
            var store = plugins.Monitor.AccountStoreForTest;
            var key1 = store.RecordLiveSnapshot("raw-acct-1", "pro",
                [
                    new CodexAccountWindowSnapshot("primary", 300, 88.0, now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 94.0, now.AddDays(6)),
                ], now, out _);
            var key2 = store.RecordLiveSnapshot("raw-acct-2", "plus",
                [
                    new CodexAccountWindowSnapshot("primary", 300, 42.0, now.AddHours(1)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 75.0, now.AddDays(5)),
                ], now.AddSeconds(1), out _);
            // Switch back to acct 1 as active
            store.RecordLiveSnapshot("raw-acct-1", "pro",
                [
                    new CodexAccountWindowSnapshot("primary", 300, 88.0, now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 94.0, now.AddDays(6)),
                ], now.AddSeconds(2), out _);

            page.SyncCodexAccountsForTest();
            win.UpdateLayout();
            Drain();
            Save(win.RenderRoot, "codex-settings-accounts-zh");

            var boxes = page.GetCodexAliasBoxesForTest();
            var dots = page.GetCodexActiveDotsForTest();
            var badges = page.GetCodexActiveBadgesForTest();
            var summaries = page.GetCodexSummaryTextsForTest();
            Check(page.CodexAccountsTitleForTest == "Codex 账号（2）"
                && !page.IsCodexEmptyHintVisibleForTest
                && boxes.Count == 2
                && dots[0].Visibility == Visibility.Visible && badges[0].Visibility == Visibility.Visible
                && dots[1].Visibility == Visibility.Collapsed && badges[1].Visibility == Visibility.Collapsed
                && summaries[0].Text == "5h 88% · 7d 94%"
                && summaries[1].Text == "5h 42% · 7d 75%",
                $"Settings: 2 Codex account cards show active dot/badge and live summaries ('{summaries[0].Text}', '{summaries[1].Text}')");

            // 3. Focus-safe alias editing: typing + structural change defers rebuild without destroying focused TextBox
            var focusedBox = boxes[0];
            focusedBox.Focus();
            Keyboard.Focus(focusedBox);
            Drain();
            Check(focusedBox.IsKeyboardFocusWithin, "Settings: alias TextBox acquired keyboard focus");

            focusedBox.Text = "主号@secret";
            Drain();
            Check(focusedBox.Text == "主号secret", $"Settings: '@' stripped live while typing ('{focusedBox.Text}')");
            focusedBox.Text = " 主号甲 ";

            // Structural change: add a 3rd account AND update acct 1's quota summary while box[0] is focused
            store.RecordLiveSnapshot("raw-acct-3", "team",
                [new CodexAccountWindowSnapshot("primary", 300, 100.0, now.AddHours(5))], now.AddSeconds(3), out _);
            store.RecordLiveSnapshot("raw-acct-1", "pro",
                [
                    new CodexAccountWindowSnapshot("primary", 300, 81.0, now.AddHours(2)),
                    new CodexAccountWindowSnapshot("secondary", 10080, 92.0, now.AddDays(6)),
                ], now.AddSeconds(4), out _);
            page.SyncCodexAccountsForTest();
            Drain();

            Check(page.IsCodexAccountsRebuildDeferredForTest
                && ReferenceEquals(focusedBox, page.GetCodexAliasBoxesForTest()[0])
                && focusedBox.IsKeyboardFocusWithin
                && focusedBox.Text == " 主号甲 "
                && page.GetCodexSummaryTextsForTest()[0].Text == "5h 81% · 7d 92%",
                "Settings: structural change while editing defers rebuild, preserves focused TextBox instance/text, and updates QuotaSummary in-place");

            // Press Enter to commit sanitized alias
            focusedBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(focusedBox)!, 0, Key.Enter)
            { RoutedEvent = UIElement.KeyDownEvent });
            Drain();
            Check(plugins.GetCodexSettingsAccounts().Single(a => a.Key == key1).Alias == "主号甲",
                "Settings: Enter commits sanitized alias to store");

            // Move focus away to an enabled control -> triggers deferred structural rebuild to show all 3 accounts
            page.MonitorSwitch.Focus();
            Keyboard.Focus(page.MonitorSwitch);
            Drain();
            Check(!page.IsCodexAccountsRebuildDeferredForTest
                && page.GetCodexAliasBoxesForTest().Count == 3
                && page.CodexAccountsTitleForTest == "Codex 账号（3）"
                && page.GetCodexAliasBoxesForTest()[0].Text == "主号甲",
                "Settings: LostKeyboardFocus flushes deferred rebuild cleanly with 3 accounts and preserved alias");

            // Verify >6-char alias truncates to 6 chars via SanitizeAlias on LostFocus
            var box2 = page.GetCodexAliasBoxesForTest()[1];
            box2.Focus();
            Keyboard.Focus(box2);
            Drain();
            box2.Text = "123456789";
            page.MonitorSwitch.Focus();
            Keyboard.Focus(page.MonitorSwitch);
            Drain();
            Check(plugins.GetCodexSettingsAccounts().Single(a => a.Key == key2).Alias == "123456"
                && page.GetCodexAliasBoxesForTest()[1].Text == "123456",
                "Settings: LostFocus commits and sanitizes >6-char alias to max 6 chars");

            // 4. Hide accounts -> restore row + individual "↺" chip + Restore all + EN bilingual check
            var removeBtns = page.GetCodexRemoveButtonsForTest();
            Check(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(removeBtns[1])),
                "Settings: remove button has AutomationProperties.Name");
            removeBtns[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(page.GetCodexAliasBoxesForTest().Count == 2
                && page.CodexAccountsTitleForTest == "Codex 账号（2）"
                && page.IsCodexHiddenRestoreRowVisibleForTest
                && page.CodexHiddenSummaryForTest == "已隐藏 1 个账号"
                && page.GetCodexRestoreSingleButtonsForTest().Count == 1
                && page.GetCodexRestoreSingleButtonsForTest()[0].Content.ToString()!.StartsWith("↺ ", StringComparison.Ordinal),
                "Settings: hiding account updates count and shows individual ↺ restore chip");

            // Hide 3rd account too so 2 are hidden
            page.GetCodexRemoveButtonsForTest()[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(page.GetCodexAliasBoxesForTest().Count == 1 && page.GetCodexRestoreSingleButtonsForTest().Count == 2,
                "Settings: hiding second standby account shows 2 individual restore chips");

            // Restore account 2 individually via its "↺" chip
            var restoreAcct2 = page.GetCodexRestoreSingleButtonsForTest().Single(b => Equals(b.Tag, key2));
            restoreAcct2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(page.GetCodexAliasBoxesForTest().Count == 2 && page.GetCodexRestoreSingleButtonsForTest().Count == 1,
                "Settings: individual ↺ chip restores exact hidden account");

            // Switch to EN and verify all visible strings & AutomationProperties.Name localize cleanly
            cfg.Language = UiLanguage.En;
            Loc.SetLanguage(UiLanguage.En);
            Drain();
            page = Panel();
            win.UpdateLayout();
            Drain();
            Save(win.RenderRoot, "codex-settings-accounts-en");
            Check(page.CodexAccountsTitleForTest == "Codex accounts (2)"
                && page.IsCodexHiddenRestoreRowVisibleForTest
                && page.CodexHiddenSummaryForTest == "1 hidden"
                && page.CodexRestoreAllButtonForTest.Content.ToString() == "Restore all"
                && AutomationProperties.GetName(page.CodexRestoreAllButtonForTest).Contains("Restore all", StringComparison.Ordinal),
                $"Settings: EN bilingual labels localized ({page.CodexAccountsTitleForTest}, {page.CodexHiddenSummaryForTest})");

            // Restore all hidden accounts
            page.CodexRestoreAllButtonForTest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(page.CodexAccountsTitleForTest == "Codex accounts (3)"
                && !page.IsCodexHiddenRestoreRowVisibleForTest
                && page.GetCodexAliasBoxesForTest().Count == 3,
                "Settings: Restore all brings back remaining hidden accounts and collapses restore row");

            // Sanity: empty state EN title has no "(0)"
            plugins.Monitor.AccountStoreForTest.DeletePersistedFiles();
            page.SyncCodexAccountsForTest();
            Drain();
            Check(page.CodexAccountsTitleForTest == "Codex accounts" && page.IsCodexEmptyHintVisibleForTest,
                "Settings: EN empty state title is 'Codex accounts' without (0)");
        }
        finally
        {
            if (win is not null && !win.IsClosedForTest) win.Close();
            Loc.SetLanguage(original, notify: false);
            tempDir.Delete(recursive: true);
        }
    }
}
