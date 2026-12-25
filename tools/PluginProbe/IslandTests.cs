using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;

namespace PluginProbe;

internal static class IslandTests
{
    private sealed class Source(string id) : IIslandProvider
    {
        public string Id => id;
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException($"Island: {name}");
        Console.WriteLine($"PASS Island: {name}");
    }

    private static PluginView Sample(string id, long seq, double value) =>
        new(id, "Sample", "Fixture", new PluginSnapshot("demo", seq, DateTimeOffset.UtcNow, 900, "Sample",
            new PluginRightSplit($"{value:P0}", "ok", value),
            [new PluginProgress("Remaining", value, null, "ok")]), PluginFreshness.Fresh);

    private static PluginView StructuredCodexView(
        DateTimeOffset nowUtc,
        CodexQuotaWindowData[] windows,
        PluginFreshness freshness = PluginFreshness.Fresh,
        DateTimeOffset? observedAt = null,
        string? status = null,
        string? statusCode = null,
        bool isSample = false,
        string? rightText = null)
    {
        var obs = observedAt ?? nowUtc.AddSeconds(-30);
        PluginSnapshot? snap = null;
        if (freshness != PluginFreshness.Expired)
        {
            var split = rightText is not null ? new PluginRightSplit(rightText, "ok", 0.74) : null;
            snap = new PluginSnapshot("codex-main", 10, obs, 900, "Codex", split, []);
            CodexQuotaData.Attach(snap, new CodexQuotaData([.. windows], obs, statusCode, isSample));
        }

        return new PluginView(
            isSample ? QuotaSample.Id : CodexPackage.Id,
            isSample ? QuotaSample.Name : CodexMonitor.Name,
            isSample ? QuotaSample.Attribution : CodexMonitor.Attribution,
            snap,
            freshness,
            LastObservedAt: obs,
            Status: status);
    }

    private static void SettleFrames(IslandWindow island, string name, bool expectTransition = false, bool save = false)
    {
        var frames = 0;
        while (island.IsRenderHooked && frames < 360)
        {
            island.StepRenderFrameForTest(1d / 120);
            frames++;
        }
        island.UpdateLayout();
        Check(!island.IsRenderHooked && (!expectTransition || frames > 0),
            $"{name}: render detached after {frames} simulated frames");
        if (save)
            Program.Save(island.IslandBody, name);
    }

    private static void CaptureSampleAndRedesignedCodexShots(IslandWindow island, PluginStateStore store)
    {
        var root = Directory.CreateTempSubdirectory("shima-card-");
        var original = Loc.Current;
        // Deterministic local clock: 2026-12-23 14:12 local -> 5h reset at 16:30 (2h 18m), 7d reset in 5d 13h
        var baseNow = new DateTimeOffset(2026, 12, 23, 14, 12, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 23, 14, 12, 0))).ToUniversalTime();
        island.PluginClockOverrideForTest = () => baseNow;

        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var sample = new QuotaSample(root.FullName);
            sample.Enable();
            var sampleSnap = SepPayloadValidator.ParseSnapshot(File.ReadAllBytes(sample.SnapshotPath), sample.Manifest);
            island.PluginClockOverrideForTest = () => sampleSnap.ObservedAt.AddSeconds(20);
            store.Upsert(new PluginView(QuotaSample.Id, QuotaSample.Name, QuotaSample.Attribution,
                sampleSnap, PluginFreshness.Fresh, sample.Package, sampleSnap.ObservedAt));
            island.SetLightSurfaceForTest(false, immediate: true);
            store.SetRight(QuotaSample.Id);
            SettleFrames(island, "island-split", expectTransition: true, save: true);
            Check(island.PluginSplitShown && island.PluginSplitText.Text == "74%" &&
                island.PluginSplit.Opacity > 0.99 && island.IsPluginSplitHitTestVisibleForTest,
                "real sample right split visible and clickable");

            // Clickable right-split directly opens the right-split plugin
            Check(island.ClickPluginSplitForTest() && island.PluginCardOpen && island.SelectedPluginIdForTest == QuotaSample.Id,
                "clicking PluginSplit opens exact right-split plugin");
            SettleFrames(island, "codex-card-sample-zh-dark", expectTransition: true, save: true);
            Check(island.ActiveCodexCardForTest is { RenderedPoolColumns: 2, IsHeaderBadgeVisible: true } sampleCard &&
                sampleCard.HeaderBadgeText.Contains("样例"), "redesigned sample card 2-col with sample badge");
            island.SetLightSurfaceForTest(true, immediate: true);
            SettleFrames(island, "island-dual-light", save: true);
            island.Collapse();
            SettleFrames(island, "island-split-light", expectTransition: true, save: true);
            store.Remove(QuotaSample.Id);
            island.PluginClockOverrideForTest = () => baseNow;

            // Structured 2-window Codex Quota with live countdown + exact local reset clock + burn-rate ETA
            var dualWindows = new[]
            {
                new CodexQuotaWindowData("primary", 300, null, 74, baseNow.AddHours(2).AddMinutes(18),
                    BurnRatePercentPerHour: 18, EstimatedDepletion: TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(15))),
                new CodexQuotaWindowData("secondary", 10080, null, 61, baseNow.AddDays(5).AddHours(13).AddMinutes(48)),
            };
            var liveDual = StructuredCodexView(baseNow, dualWindows, observedAt: baseNow.AddMinutes(-2), rightText: "74%");
            store.Upsert(liveDual);
            store.SetRight(null); // Verify compact peek works even with Right Split = None!

            // 1. Compact Plugin Peek (ZH dark & light, EN dark & light)
            island.SetLightSurfaceForTest(false, immediate: true);
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && !island.PluginCardOpen,
                "toolbar enters compact Codex peek with Right Split = None");
            SettleFrames(island, "codex-peek-zh-dark", expectTransition: true, save: true);
            Check(island.PluginPeekTitleForTest == "Codex" &&
                island.PluginPeekSubtitleForTest.Contains("5h 74%") &&
                island.PluginPeekSubtitleForTest.Contains("2时18分") &&
                island.PluginPeekSubtitleForTest.Contains("16:30") &&
                island.PluginPeekSubtitleForTest.Contains("7d 61%"),
                "ZH compact peek shows 5h %, countdown, reset time, and 7d %");
            island.SetLightSurfaceForTest(true, immediate: true);
            SettleFrames(island, "codex-peek-zh-light", save: true);

            Loc.SetLanguage(UiLanguage.En, notify: true);
            island.SetLightSurfaceForTest(false, immediate: true);
            SettleFrames(island, "codex-peek-en-dark", save: true);
            Check(island.PluginPeekSubtitleForTest.Contains("5h 74%") &&
                island.PluginPeekSubtitleForTest.Contains("2h 18m") &&
                island.PluginPeekSubtitleForTest.Contains("16:30"),
                "EN compact peek shows localized countdown and clock");
            island.SetLightSurfaceForTest(true, immediate: true);
            SettleFrames(island, "codex-peek-en-light", save: true);

            // 2. Expand into Redesigned Codex Quota Card (EN & ZH, Dark & Light)
            island.ToggleExpanded();
            Check(island.PluginCardOpen && island.PluginPeekActive, "clicking compact peek expands card while staying locked");
            SettleFrames(island, "codex-card-en-light", expectTransition: true, save: true);
            island.SetLightSurfaceForTest(false, immediate: true);
            SettleFrames(island, "codex-card-en-dark", save: true);

            Loc.SetLanguage(UiLanguage.Zh, notify: true);
            island.SetLightSurfaceForTest(false, immediate: true);
            SettleFrames(island, "codex-card-zh-dark", save: true);
            Check(island.ActiveCodexCardForTest is { RenderedPoolColumns: 2, RenderedPoolCardCount: 2, IsRefreshButtonVisible: true, IsStatePanelVisible: false } zhCard &&
                zhCard.SyncText.Contains("14:10"), "redesigned ZH Codex card 2-col with sync time and circular refresh");
            island.SetLightSurfaceForTest(true, immediate: true);
            SettleFrames(island, "codex-card-zh-light", save: true);

            // Verify refresh callback works on sleek icon button
            string? retriedId = null;
            Action<string> retrySpy = id => retriedId = id;
            store.RetryRequested += retrySpy;
            island.ActiveCodexCardForTest!.TriggerRefreshForTest();
            store.RetryRequested -= retrySpy;
            Check(retriedId == CodexPackage.Id, "sleek header refresh triggers store retry");

            // 3. Test ALL state views on redesigned Codex card
            island.SetLightSurfaceForTest(false, immediate: true);

            // Single-window auto-adaptation to 1 column + silent sync-time renewal (no animation replay)
            store.Upsert(StructuredCodexView(baseNow, [dualWindows[0]], observedAt: baseNow.AddMinutes(-5)));
            SettleFrames(island, "codex-card-1win-dark", save: true);
            Check(island.ActiveCodexCardForTest is { RenderedPoolColumns: 1, RenderedPoolCardCount: 1 } &&
                island.ActiveCodexCardForTest.SyncText.Contains("14:07"), "1-window adapts cleanly to 1 column");
            var visualChanges = 0;
            Action<string> changeSpy = _ => visualChanges++;
            store.Changed += changeSpy;
            store.Upsert(StructuredCodexView(baseNow, [dualWindows[0]], observedAt: baseNow.AddSeconds(-10)));
            store.Changed -= changeSpy;
            Check(visualChanges == 0 && !island.IsRenderHooked && island.ActiveCodexCardForTest!.SyncText == "刚刚",
                "identical value renewal updates sync time silently without animation replay");

            // Exhausted (0% · Used up) + Recovered (100% · Recovered)
            var exhaustedAndRecovered = new[]
            {
                new CodexQuotaWindowData("primary", 300, null, 0, baseNow.AddHours(1).AddMinutes(42)),
                new CodexQuotaWindowData("secondary", 10080, null, 100, baseNow.AddDays(7), IsRecovered: true),
            };
            store.Upsert(StructuredCodexView(baseNow, exhaustedAndRecovered));
            SettleFrames(island, "codex-card-exhausted-dark", save: true);
            Check(island.ActiveCodexCardForTest!.CurrentModel!.Windows[0].IsExhausted &&
                island.ActiveCodexCardForTest.CurrentModel.Windows[1].IsRecovered,
                "exhausted and recovered badges rendered cleanly");

            // Passed reset timestamp before server refresh: NEVER fabricate 100%
            var resetWaiting = new[]
            {
                new CodexQuotaWindowData("primary", 300, null, 12, baseNow.AddMinutes(-1)),
            };
            store.Upsert(StructuredCodexView(baseNow, resetWaiting));
            Check(island.ActiveCodexCardForTest!.CurrentModel!.Windows[0].RemainingPercent == 12 &&
                island.ActiveCodexCardForTest.CurrentModel.Windows[0].IsWaitingResetRefresh &&
                island.ActiveCodexCardForTest.CurrentModel.Windows[0].PercentText == "12%",
                "reset time elapsed never fabricates 100% before server refresh");

            // Stale (900s+) dimmed + warning strip on refresh failure
            store.Upsert(StructuredCodexView(baseNow, dualWindows, PluginFreshness.Stale, baseNow.AddMinutes(-18),
                status: "暂时刷新失败，请稍后重试"));
            SettleFrames(island, "codex-card-stale-dark", save: true);
            Check(island.ActiveCodexCardForTest is { IsHeaderBadgeVisible: true, IsWarningStripVisible: true } staleCard &&
                staleCard.CurrentModel!.IsDimmed &&
                island.CurrentHeight >= staleCard.ActualHeight + 32,
                $"stale view dims card without clipping (island={island.CurrentHeight:F1}, content={island.ActiveCodexCardForTest!.ActualHeight:F1})");

            // Missing data (null RemainingPercent, never 0%)
            store.Upsert(StructuredCodexView(baseNow,
                [new CodexQuotaWindowData("primary", 300, null, null, baseNow.AddHours(2))]));
            SettleFrames(island, "codex-card-missing-dark", save: true);
            Check(island.ActiveCodexCardForTest is { IsStatePanelVisible: true } &&
                island.ActiveCodexCardForTest.CurrentModel!.State == CodexQuotaStateKind.Missing &&
                island.ActiveCodexCardForTest.CurrentModel.Windows[0].IsMissing &&
                !island.ActiveCodexCardForTest.CurrentModel.Windows[0].PercentText.Contains("0%"),
                "missing data shows honest empty state, never 0%");

            // Connecting / LoginRequired / MissingClient / Expired / Paused
            foreach (var (fresh, statusText, expectedState) in new[]
            {
                (PluginFreshness.Expired, "正在连接 Codex…", CodexQuotaStateKind.Connecting),
                (PluginFreshness.Expired, "尚未登录，请回到 Codex 客户端登录", CodexQuotaStateKind.LoginRequired),
                (PluginFreshness.Expired, "未找到兼容的 Codex 客户端", CodexQuotaStateKind.MissingClient),
                (PluginFreshness.Expired, (string?)null, CodexQuotaStateKind.Expired),
                (PluginFreshness.Expired, "已自动暂停", CodexQuotaStateKind.Paused),
            })
            {
                store.Upsert(StructuredCodexView(baseNow, [], fresh, baseNow.AddMinutes(-35), statusText));
                Check(island.ActiveCodexCardForTest is { IsStatePanelVisible: true } &&
                    island.ActiveCodexCardForTest.CurrentModel!.State == expectedState,
                    $"state view renders {expectedState}");
            }

            // Legacy ManagedProbe.CardFixture() compatibility check
            var legacy = ManagedProbe.CardFixture();
            store.Upsert(new PluginView(CodexPackage.Id, CodexMonitor.Name, CodexMonitor.Attribution,
                legacy, PluginFreshness.Fresh, LastObservedAt: legacy.ObservedAt));
            Check(island.ActiveCodexCardForTest is { RenderedPoolColumns: 2, RenderedPoolCardCount: 2 },
                "legacy CardFixture renders cleanly in redesigned 2-col Codex card");

            // Collapse returns to compact peek, clicking toolbar again unlocks
            island.Collapse();
            SettleFrames(island, "codex-collapse-to-peek", expectTransition: true);
            Check(!island.PluginCardOpen && island.PluginPeekActive, "collapse returns to compact peek");
            Check(island.ClickToolbarViewForTest("plugins") && !island.PluginPeekActive && !island.PluginCardOpen,
                "second toolbar click unlocks peek");
            SettleFrames(island, "codex-unlocked", expectTransition: true);
            store.Remove(CodexPackage.Id);
        }
        finally
        {
            island.PluginClockOverrideForTest = null;
            island.ExitPluginPeek(unlockToolbar: true, applyState: false);
            store.Remove(QuotaSample.Id);
            store.Remove(CodexPackage.Id);
            Loc.SetLanguage(original, notify: false);
            root.Delete(recursive: true);
        }
    }

    private static void SimulateWpfLeftClick(UIElement target)
    {
        // Mouse.MouseDownEvent / MouseUpEvent 是 WPF 真实冒泡事件；内部会沿可视树每层触发 MouseLeftButtonDown/Up
        target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
        { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent });
        target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
        { RoutedEvent = System.Windows.Input.Mouse.MouseUpEvent });
    }

    public static void Run()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["IconFont"] ??= new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        app.Resources["UiFont"] ??= new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        var media = new Source("media");
        var agy = new Source("agy-quota");
        scheduler.Register(clock);
        scheduler.Register(media);
        scheduler.Register(agy);

        var tempHostRoot = Directory.CreateTempSubdirectory("shima-plugin-host-vis-");
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempHostRoot.FullName);
        var store = host.Store;
        var visibilityEvents = new List<bool>();
        host.CodexVisibilityChanged += v => visibilityEvents.Add(v);

        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        try
        {
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            var settingsOpened = 0;
            store.SettingsRequested += () => settingsOpened++;
            island.BindViews(AppConfig.DefaultToolbarOrder.Select(id => new IslandView(
                "X", id, id,
                id == "agy-quota"
                    ? () => new IslandActivity { Id = "agy:peek", ProviderId = "agy-quota", Title = "AGY", Subtitle = "G 5h 50%", MainSlotWeight = IslandSlotWeights.BackgroundTask }
                    : () => null,
                id == "shelf:clipboard" ? () => island.OpenShelf(ShelfMode.Clipboard) : null)).ToArray());
            Check(island.Toolbar.Width == 372 && island.ToolbarViewCountForTest == 8, "Actual eight-button layout");
            Check(island.ClickToolbarViewForTest("plugins") && settingsOpened == 1 && !island.PluginCardOpen && !island.PluginPeekActive,
                "No enabled plugins opens settings without locking");

            var changes = 0;
            scheduler.WinnerChanged += _ => changes++;
            clock.Emit(new IslandActivity { Id = "time", ProviderId = "clock", Title = "10:00",
                MainSlotWeight = IslandSlotWeights.ClockFallback });
            long seq = 0;
            foreach (var state in new[] { "playing", "paused", "clock" })
            {
                media.Emit(state == "clock" ? null : new IslandActivity { Id = state, ProviderId = "media",
                    Title = state, IsPlaying = state == "playing", MainSlotWeight = state == "playing"
                        ? IslandSlotWeights.MediaPlaying : IslandSlotWeights.MediaPaused });
                island.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var before = changes;
                store.Upsert(Sample("one", ++seq, .74));
                store.SetRight("one");

                // Click toolbar "plugins" -> enters AGY-style compact peek & locks
                Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && !island.PluginCardOpen &&
                    island.LockedViewIdForTest == "plugins", state + " toolbar enters compact peek & locks");
                Check(!island.PluginSplitShown, state + " redundant right split hidden while peeking same plugin");

                // Click island -> expands into plugin card (DeclarativeCardRenderer for third-party plugin)
                island.ToggleExpanded();
                Check(island.PluginCardOpen && island.PluginPeekActive, state + " clicking compact peek expands card");
                Check(!island.CanFollowCursorJumpNow() && island.RevealFromActivation(false) && island.PluginCardOpen,
                    "activation preserves plugin card on current display");
                var card = (DeclarativeCardRenderer)island.PluginContent.Content;
                ProgressBar Bar()
                {
                    var rows = (StackPanel)((StackPanel)card.Content).Children[1];
                    return ((DeclarativeCardRenderer.ProgressRow)rows.Children[0]).Bar;
                }
                var bar = Bar();
                Check(island.PluginCardOpen && bar.Value == .74 && !island.PluginSplitShown, state + " overlay");
                store.Upsert(Sample("one", ++seq, .73));
                Check(ReferenceEquals(bar, Bar()) && bar.Value == .73 && changes == before &&
                    scheduler.Peek()?.ProviderId == (state == "clock" ? "clock" : "media"), state + " live delta; main unchanged");
                Check(!island.OfferPluginNotice("one", "self", "same"), "own notice suppressed");

                // Collapse returns to compact peek (still locked)
                island.Collapse();
                Check(!island.PluginCardOpen && island.PluginPeekActive && island.LockedViewIdForTest == "plugins",
                    state + " collapse returns to compact peek");

                // Second toolbar click unlocks & restores previous activity
                Check(island.ClickToolbarViewForTest("plugins") && !island.PluginCardOpen && !island.PluginPeekActive &&
                    island.LockedViewIdForTest is null, state + " toolbar click unlocks to underlying activity");
                Check(island.CurrentVisualState != IslandVisualState.Expanded, "no latent expansion after unlock");
                store.Upsert(Sample("one", ++seq, .72));
                Check(!island.PluginCardOpen && bar.Value == .73, "unsubscribe on close");
            }

            // Switching FROM locked AGY -> "plugins" compact peek -> switch to AGY -> switch to Shelf
            Check(island.ClickToolbarViewForTest("agy-quota") && island.LockedViewIdForTest == "agy-quota",
                "lock AGY first");
            store.SetRight(null); // Right Split = None
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && !island.PluginCardOpen &&
                island.LockedViewIdForTest == "plugins" && island.PeekingProviderIdForTest is null,
                "switch from locked AGY -> plugins compact peek (Right Split = None)");
            Check(island.ClickToolbarViewForTest("agy-quota") && !island.PluginPeekActive &&
                island.LockedViewIdForTest == "agy-quota",
                "switch from locked plugins -> AGY cleanly unlocks plugin peek");
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive,
                "re-lock plugins compact peek");
            Check(island.ClickToolbarViewForTest("clock") && !island.PluginPeekActive &&
                island.LockedViewIdForTest == "clock",
                "switch from locked plugins -> clock cleanly unlocks plugin peek");
            Check(island.ClickToolbarViewForTest("clock") && island.LockedViewIdForTest is null,
                "unlock clock");

            // Codex visibility hook verification (peek / expanded card / right-split / suspended)
            var now = DateTimeOffset.UtcNow;
            store.Upsert(StructuredCodexView(now, [new CodexQuotaWindowData("primary", 300, null, 74, now.AddHours(2))], rightText: "74%"));
            Check(!host.IsCodexVisible, "Codex not visible before peek/card/right-split");
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive &&
                island.PluginPeekIdForTest == CodexPackage.Id && host.IsCodexVisible && island.IsPluginLiveTickRunningForTest,
                "Codex prioritized in peek, visibility hook = true, live tick armed");
            island.ToggleExpanded();
            Check(island.PluginCardOpen && host.IsCodexVisible, "Codex card keeps visibility hook = true");
            island.ClickToolbarViewForTest("plugins");
            Check(!island.PluginPeekActive && !island.PluginCardOpen && !host.IsCodexVisible && !island.IsPluginLiveTickRunningForTest,
                "Unlocking sets visibility hook = false and stops live tick timer (0% idle CPU)");

            // Right-split Codex sets visibility hook = true and clicking opens Codex directly
            store.SetRight(CodexPackage.Id);
            SettleFrames(island, "codex-right-split-clickable", expectTransition: true);
            Check(island.PluginSplitShown && island.IsPluginSplitHitTestVisibleForTest && host.IsCodexVisible,
                "Right-split Codex visible, clickable, and reports visibility hook = true");
            Check(island.ClickPluginSplitForTest() && island.PluginCardOpen && island.SelectedPluginIdForTest == CodexPackage.Id,
                "Clicking right-split bubble opens exact Codex plugin");
            island.Collapse();
            store.Remove(CodexPackage.Id);
            Check(!host.IsCodexVisible, "Disabling Codex resets visibility hook = false");

            // Multi-plugin switching & active-plugin disable fallback
            store.SetRight(null);
            store.Upsert(Sample("one", ++seq, .71));
            store.Upsert(Sample("two", ++seq, .60));
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && island.PluginPeekIdForTest == "one",
                "multi-plugin peek starts on first enabled");
            island.ToggleExpanded();
            // Switch to "two" via card
            island.OpenPluginCard();
            store.Select("two");
            store.Remove("one");
            Check(island.PluginPeekActive && island.PluginPeekIdForTest == "two" && island.SelectedPluginIdForTest == "two",
                "disabling active plugin seamlessly falls back to next enabled plugin");
            store.Remove("two");
            Check(!island.PluginCardOpen && !island.PluginPeekActive && island.LockedViewIdForTest is null,
                "disabling last enabled plugin exits peek/card and unlocks toolbar");

            // AGY underlying isolation + notice queue isolation
            agy.Emit(new IslandActivity { Id = "agy", ProviderId = "agy-quota", Title = "AGY",
                MainSlotWeight = IslandSlotWeights.MediaPlaying });
            island.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            store.Upsert(Sample("one", ++seq, .72));
            store.SetRight("one");
            island.OpenPluginCard();
            Check(scheduler.Peek()?.ProviderId == "agy-quota" && island.PluginCardOpen && !island.IsAgyQuotaCardVisible,
                "plugin overlay does not expose underlying quota card");
            island.Collapse();
            agy.Emit(null);
            island.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Check(island.PluginSplitShown, "fresh right split restored");
            store.Upsert(Sample("one", ++seq, .72) with { Freshness = PluginFreshness.Stale });
            Check(!island.PluginSplitShown, "stale right split hidden");
            store.Upsert(Sample("one", ++seq, .71));
            store.Upsert(Sample("two", ++seq, .6));
            island.MilestoneClockMsOverrideForTest = 50_000;
            for (var n = 1; n <= 5; n++) island.TriggerBatteryDropMilestoneForTest(n * 10);
            Check(island.MilestoneBannerQueueCount == 4 && !island.PluginSplitShown, "built-in queue full");
            Check(island.OfferPluginNotice("one", "low", "same") && island.MilestoneBannerQueueCount == 4,
                "notice isolated from built-ins");
            for (var n = 1; n <= 5; n++)
            {
                Check(island.MilestoneBannerText == Loc.Island.BatteryDropMilestone(n * 10), $"built-in #{n}");
                island.ExpireMilestoneBannerForTest();
            }
            Check(island.MilestoneBannerText == "same" && island.IsMilestoneBannerActive, "candidate follows built-ins");
            Check(island.OfferPluginNotice("two", "low", "same"), "same text other instance");
            island.ExpireMilestoneBannerForTest();
            Check(island.IsMilestoneBannerActive && island.MilestoneBannerText == "same", "distinct instance delivered");
            store.Remove("two");
            Check(!island.IsMilestoneBannerActive && island.PluginSplitShown, "disable clears notice and restores split");
            island.OpenPluginCard();
            store.Remove("one");
            Check(!island.PluginCardOpen && !island.PluginSplitShown, "disable clears card");

            CaptureSampleAndRedesignedCodexShots(island, store);

            // Auto-collapse (~2.5s leave) + real WPF click-to-collapse + typing protection + toolbar auto-hide
            island.CursorPositionOverrideForTest = () => new Point(-100, -100);
            try
            {
                store.Upsert(Sample("auto-collapse-1", ++seq, .66));
                island.OpenPluginCard("auto-collapse-1");
                SettleFrames(island, "auto-collapse-declarative-open");
                Check(island.PluginCardOpen && island.IsCollapseTimerRunningForTest,
                    "PluginCard schedules leave auto-collapse timer when pointer is outside");
                island.TriggerCollapseTimerTickForTest();
                Check(!island.PluginCardOpen, "PluginCard auto-collapses when leave timer ticks");

                // Real WPF mouse click (bubbling MouseDown + MouseUp) on text inside DeclarativeCardRenderer collapses card
                island.OpenPluginCard("auto-collapse-1");
                SettleFrames(island, "click-collapse-declarative-open");
                var declCard = (DeclarativeCardRenderer)island.PluginContent.Content;
                var declRows = (StackPanel)((StackPanel)declCard.Content).Children[1];
                var declChild = (UIElement)declRows.Children[0];
                SimulateWpfLeftClick(declChild);
                Check(!island.PluginCardOpen, "Clicking non-interactive DeclarativeCardRenderer collapses PluginCard");

                // QuickNotes: clicking interactive filter strip keeps card open; typing blocks auto-collapse; clicking non-interactive content collapses card
                host.Notes.SetEnabled(true);
                island.OpenPluginCard(QuickNotesPlugin.Id);
                SettleFrames(island, "click-collapse-notes-open");
                var notesCard = (QuickNotesCardView)island.PluginContent.Content;
                SimulateWpfLeftClick(notesCard.FilterStripForTest);
                Check(island.PluginCardOpen, "Clicking QuickNotes segmented filter strip does not collapse card");

                // Simulate typing focus via PreviewMouseDown on InputBox -> blocks auto-collapse
                notesCard.InputBox.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseDownEvent });
                Check(island.PluginTextInputActiveForTest, "Focusing QuickNotes InputBox activates text input protection");
                island.TriggerCollapseTimerTickForTest();
                Check(island.PluginCardOpen, "Auto-collapse does not close QuickNotes while typing");

                // Clicking non-interactive card area collapses QuickNotes and restores WS_EX_NOACTIVATE
                var notesBody = (UIElement)((StackPanel)notesCard.Content).Children[1]; // header row
                SimulateWpfLeftClick(notesBody);
                Check(!island.PluginCardOpen && !island.PluginTextInputActiveForTest,
                    "Clicking non-interactive QuickNotes area collapses card and restores no-activate");

                host.Notes.SetEnabled(false);
                store.Remove("auto-collapse-1");

                // Toolbar auto-hides "plugins" when 0 standalone plugins are enabled even if user unhid it in config
                var cfg = new AppConfig { MediaEnabled = true, WeatherEnabled = true, ShelfEnabled = true };
                Check(cfg.SetToolbarItemVisible("plugins", true), "Toolbar config allows unhiding plugins");
                var withoutPlugins = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: true, hasActiveStandalonePlugins: false);
                var withPlugins = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: true, hasActiveStandalonePlugins: true);
                Check(!withoutPlugins.Contains("plugins") && withPlugins.Contains("plugins"),
                    "Right-click toolbar auto-hides plugins tile at 0 standalone plugins and auto-restores at >=1");
            }
            finally
            {
                island.CursorPositionOverrideForTest = null;
            }
        }
        finally
        {
            island.Close();
            tempHostRoot.Delete(recursive: true);
        }

        var slot = new PluginNoticeSlot();
        Check(slot.Offer("a", "first", "text", 0) && slot.Take(10001, null) is null, "10s timeout");
        Check(slot.Offer("a", "n", "text", 11000) && slot.Take(11000, null) != null &&
            !slot.Offer("a", "next", "text", 25000) && !slot.Offer("a", "n", "text", 27000), "cooldown and dedup");
        Check(slot.Offer("a", "next", "text", 26000) && slot.Take(26000, null) != null &&
            slot.Offer("b", "next", "text", 26000) && slot.Take(26000, null) != null &&
            !slot.Offer("c", "fourth", "text", 30000) && slot.Offer("c", "fourth", "text", 71000), "global budget");

        TestSegmentedControlOverflow();
    }

    private static void TestSegmentedControlOverflow()
    {
        var sixTabs = new (string Id, string Label)[]
        {
            ("codex", "Codex 额度监控"),
            ("jp", "日语初学者注音"),
            ("ram", "内存清理模块"),
            ("sedentary", "久坐起身提醒"),
            ("notes", "待办与速记本"),
            ("community", "社区任务进度"),
        };

        string? selected = "codex";
        var strip = new PluginSegmentedControl(id => selected = id);
        var hostGrid = new Grid { Width = 380 };
        hostGrid.Children.Add(strip);
        var win = new Window
        {
            Width = 420,
            Height = 120,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            Opacity = 0,
            Content = hostGrid,
        };
        try
        {
            strip.SetItems(sixTabs, "codex", light: false, animate: false);
            win.Show();
            win.UpdateLayout();
            Program.Drain();

            Check(!strip.IsScrollViewerFocusableForTest, "V-15: inner ScrollViewer has Focusable=false");
            Check(strip.ActualWidth <= 380.1
                && strip.ExtentWidthForTest > strip.ViewportWidthForTest
                && strip.ScrollableWidthForTest > 10,
                $"V-15: >=5 plugins stay bounded inside 380px and expose horizontal scroll (width={strip.ActualWidth:F1}, extent={strip.ExtentWidthForTest:F1}, viewport={strip.ViewportWidthForTest:F1})");
            Check(strip.IsIndicatorPositionedForTest
                && strip.IndicatorXForTest >= 0 && strip.IndicatorXForTest < 10
                && strip.IndicatorWidthForTest > 20,
                "V-15: first tab indicator positioned accurately relative to _inner");

            // Selecting the 6th (last) tab scrolls it into view and keeps indicator aligned inside visible viewport
            strip.SetItems(sixTabs, "community", light: false, animate: false);
            Program.Drain();
            win.UpdateLayout();
            var offsetAtEnd = strip.HorizontalOffsetForTest;
            var indLeft = strip.IndicatorXForTest;
            var indRight = indLeft + strip.IndicatorWidthForTest;
            Check(offsetAtEnd > 10
                && indLeft >= offsetAtEnd - 1
                && indRight <= offsetAtEnd + strip.ViewportWidthForTest + 1,
                $"V-15: selecting 6th tab scrolls it into view (offset={offsetAtEnd:F1}, indicator=[{indLeft:F1},{indRight:F1}], viewport={strip.ViewportWidthForTest:F1})");

            // Selecting the 1st tab scrolls smoothly back to 0
            strip.SetItems(sixTabs, "codex", light: false, animate: false);
            Program.Drain();
            win.UpdateLayout();
            Check(strip.HorizontalOffsetForTest < 1.0 && strip.IndicatorXForTest < 10,
                "V-15: selecting 1st tab returns horizontal scroll offset to 0");

            // Mouse wheel scrolls horizontally when scrollable and marks event Handled
            var wheelRight = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            strip.RaiseEvent(wheelRight);
            Check(wheelRight.Handled, "V-15: mouse wheel marked Handled when horizontally scrollable");
            Program.Until(() => strip.HorizontalOffsetForTest > 10,
                "V-15: mouse wheel smoothly scrolls horizontal offset > 10px");

            // Positive wheel delta scrolls back to 0
            var wheelLeft = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, 120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            strip.RaiseEvent(wheelLeft);
            Check(wheelLeft.Handled, "V-15: reverse mouse wheel marked Handled");
            Program.Until(() => strip.HorizontalOffsetForTest < 1.0,
                "V-15: reverse mouse wheel scrolls horizontal offset back to 0");

            // Track click still handles mouse events so it does not bubble to collapse the island
            var trackDown = new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
            strip.RaiseEvent(trackDown);
            Check(trackDown.Handled, "V-15: click on track remains handled");

            // SelectByIdForTest works for 6th tab
            Check(strip.SelectByIdForTest("community") && selected == "community",
                "V-15: 6th tab selectable via callback");

            // When only 2 tabs fit without scrolling, mouse wheel is NOT handled (preserves outer vertical scroll)
            strip.SetItems([("a", "待办"), ("b", "便签")], "a", light: false, animate: false);
            Program.Drain();
            win.UpdateLayout();
            var wheelPassthrough = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            strip.RaiseEvent(wheelPassthrough);
            Check(strip.ScrollableWidthForTest < 0.5 && !wheelPassthrough.Handled,
                "V-15: non-overflowing strip leaves mouse wheel unhandled for outer vertical scroll");
        }
        finally
        {
            win.Close();
        }

        // PL-01 regression: outer DeclarativeCardRenderer & QuickNotesCardView with ScrollableHeight > 0
        // MUST NOT swallow PreviewMouseWheel originating inside a horizontally scrollable PluginSegmentedControl
        TestCardWheelPassthroughForOverflowingTabs();
    }

    private static void TestCardWheelPassthroughForOverflowingTabs()
    {
        var sixViews = new PluginView[]
        {
            new("codex", "Codex 额度监控", "T", new PluginSnapshot("a", 1, DateTimeOffset.UtcNow, 900, "S", null,
                [.. Enumerable.Range(0, 14).Select(i => (PluginBlock)new PluginText($"Long vertical content row #{i} forcing ScrollableHeight > 0", false))]),
                PluginFreshness.Fresh),
            new("jp", "日语初学者注音", "T", null, PluginFreshness.Fresh),
            new("ram", "内存清理模块", "T", null, PluginFreshness.Fresh),
            new("sedentary", "久坐起身提醒", "T", null, PluginFreshness.Fresh),
            new(QuickNotesPlugin.Id, "待办与速记本", "T", null, PluginFreshness.Fresh),
            new("community", "社区任务进度", "T", null, PluginFreshness.Fresh),
        };

        var decl = new DeclarativeCardRenderer(_ => { }, _ => { }) { Width = 380, Height = 160 };
        var winDecl = new Window
        {
            Width = 420, Height = 200, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent, Opacity = 0, Content = decl,
        };
        try
        {
            decl.Update(sixViews[0], sixViews, light: false);
            winDecl.Show();
            winDecl.UpdateLayout();
            Program.Drain();

            var tabs = decl.PluginTabsForTest;
            Check(decl.ScrollableHeight > 10 && tabs.ScrollableWidthForTest > 10,
                $"PL-01: DeclarativeCardRenderer has vertical ({decl.ScrollableHeight:F1}) and tab horizontal ({tabs.ScrollableWidthForTest:F1}) overflow");

            var wheelOnTabs = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            tabs.RaiseEvent(wheelOnTabs);
            Program.Until(() => tabs.HorizontalOffsetForTest > 10,
                "PL-01: DeclarativeCardRenderer lets wheel scroll overflowing PluginTabs horizontally");
            Check(decl.VerticalOffset < 0.5,
                "PL-01: DeclarativeCardRenderer did not vertically scroll when wheel targeted PluginTabs");

            // Wheel on card body outside PluginTabs still scrolls card vertically
            var rowsPanel = (UIElement)((StackPanel)decl.Content).Children[1];
            var wheelOnBody = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            rowsPanel.RaiseEvent(wheelOnBody);
            Check(wheelOnBody.Handled, "PL-01: DeclarativeCardRenderer still handles wheel on body rows");
            Program.Until(() => decl.VerticalOffset > 5,
                "PL-01: DeclarativeCardRenderer scrolls vertically when wheel targets body rows");
        }
        finally { winDecl.Close(); }

        var notesDir = Directory.CreateTempSubdirectory("shima-pl01-notes-");
        try
        {
            var store = new PluginStateStore();
            using var plugin = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, store, notesDir.FullName);
            plugin.SetEnabled(true);
            for (var i = 0; i < 10; i++)
                plugin.TryAdd(QuickNoteKind.Todo, $"PL-01 垂直滚动验证待办条目 #{i}", out _);

            var notesCard = new QuickNotesCardView(plugin, _ => { }, () => { }, () => { }) { Width = 380, Height = 180 };
            var winNotes = new Window
            {
                Width = 420, Height = 220, ShowActivated = false, ShowInTaskbar = false,
                WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent, Opacity = 0, Content = notesCard,
            };
            try
            {
                notesCard.Update(sixViews, light: false);
                winNotes.Show();
                winNotes.UpdateLayout();
                Program.Drain();

                var tabs = notesCard.PluginTabsForTest;
                Check(notesCard.ScrollableHeight > 10 && tabs.ScrollableWidthForTest > 10,
                    $"PL-01: QuickNotesCardView has vertical ({notesCard.ScrollableHeight:F1}) and tab horizontal ({tabs.ScrollableWidthForTest:F1}) overflow");

                var wheelOnTabs = new System.Windows.Input.MouseWheelEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                tabs.RaiseEvent(wheelOnTabs);
                Program.Until(() => tabs.HorizontalOffsetForTest > 10,
                    "PL-01: QuickNotesCardView lets wheel scroll overflowing PluginTabs horizontally");
                Check(notesCard.VerticalOffset < 0.5,
                    "PL-01: QuickNotesCardView did not vertically scroll when wheel targeted PluginTabs");

                // Wheel on non-overflowing KindStrip still passes up to vertical scroll on QuickNotesCardView
                var wheelOnKind = new System.Windows.Input.MouseWheelEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                notesCard.KindStripForTest.RaiseEvent(wheelOnKind);
                Check(wheelOnKind.Handled, "PL-01: QuickNotesCardView handles wheel over non-overflowing KindStrip");
                Program.Until(() => notesCard.VerticalOffset > 5,
                    "PL-01: QuickNotesCardView scrolls vertically when wheel targets non-overflowing inner strip");
            }
            finally { winNotes.Close(); }
        }
        finally { notesDir.Delete(recursive: true); }
    }
}
