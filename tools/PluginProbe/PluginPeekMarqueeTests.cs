using System.IO;
using System.Windows;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class PluginPeekMarqueeTests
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
        var originalLang = Loc.Current;
        var originalReduced = MotionPreferences.ReducedMotionOverrideForTest;
        var baseNow = new DateTimeOffset(new DateTime(2026, 12, 24, 15, 30, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 24, 15, 30, 0))).ToUniversalTime();
        var currentNow = baseNow;

        var tempDir = Path.Combine(root, "peek-marquee-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempDir);
        var store = host.Store;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            Loc.SetLanguage(UiLanguage.En, notify: false);
            MotionPreferences.ReducedMotionOverrideForTest = false;
            island.PluginClockOverrideForTest = () => currentNow;
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.BindViews(AppConfig.DefaultToolbarOrder.Select(id => new IslandView("X", id, id, () => null)).ToArray());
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

            var liveView = BuildLiveCodexView(baseNow, pct5h: 66, pct7d: 50);
            store.Upsert(liveView);
            island.CodexParitySnapshotOverrideForTest = BuildParity(baseNow, "GPT-6.3 Astra · High");
            Drain();
            SettleSprings(island);

            // 1. Long title "GPT-6.3 Astra · High" -> scrolls smoothly past 1.2s dwell via main render loop
            Check(island.ClickToolbarViewForTest("plugins") && island.PluginPeekActive && !island.PluginCardOpen,
                "PeekMarquee: enter compact Codex peek");
            Drain();
            island.UpdateLayout();

            var titleMarquee = island.PluginPeekTitleMarqueeForTest;
            var subtitleMarquee = island.PluginPeekSubtitleMarqueeForTest;

            Check(titleMarquee.DrivenExternally && subtitleMarquee.DrivenExternally,
                "PeekMarquee: both PluginPeekTitle and PluginPeekSubtitle are externally driven");
            Check(island.PluginPeekTitleForTest == "GPT-6.3 Astra · High",
                $"PeekMarquee: title text matches ({island.PluginPeekTitleForTest})");
            Check(titleMarquee.ActualWidth > 100.0 && titleMarquee.ActualWidth <= titleMarquee.MaxWidth + 0.5,
                $"PeekMarquee: title layout ActualWidth bounded by MaxWidth ({titleMarquee.ActualWidth:F1} <= {titleMarquee.MaxWidth:F1})");
            Check(titleMarquee.MeasureTextWidthForTest() > titleMarquee.ActualWidth + 0.5,
                $"PeekMarquee: title text overflows viewport ({titleMarquee.MeasureTextWidthForTest():F1} > {titleMarquee.ActualWidth:F1})");
            Check(titleMarquee.IsScrolling && titleMarquee.NeedsFrames && island.IsRenderHooked,
                "PeekMarquee: long title starts scrolling and requests render frames");
            Check(!titleMarquee.IsRenderHookedForTest && !subtitleMarquee.IsRenderHookedForTest,
                "PeekMarquee: external driver prevents self-hooking CompositionTarget.Rendering");

            // Step past 1.2s initial dwell (~2.0s total) via IslandWindow's main render loop
            StepFrames(island, frames: 120, dt: 1.0 / 60.0);
            Check(titleMarquee.ScrollOffset > 10.0,
                $"PeekMarquee: ScrollOffset advances past 1.2s dwell ({titleMarquee.ScrollOffset:F1}px)");

            // 5. Live tick updating subtitle while title stays "GPT-6.3 Astra · High" preserves scroll phase
            var offsetBeforeTick = titleMarquee.ScrollOffset;
            var subtitleBeforeTick = island.PluginPeekSubtitleForTest;
            currentNow = baseNow.AddHours(2);
            island.TriggerPluginLiveTickForTest();
            island.UpdateLayout();
            var subtitleAfterTick = island.PluginPeekSubtitleForTest;
            Check(!string.Equals(subtitleBeforeTick, subtitleAfterTick, StringComparison.Ordinal),
                $"PeekMarquee: live tick updated subtitle ({subtitleBeforeTick} -> {subtitleAfterTick})");
            Check(island.PluginPeekTitleForTest == "GPT-6.3 Astra · High"
                && titleMarquee.IsScrolling
                && titleMarquee.ScrollOffset >= offsetBeforeTick - 0.01,
                $"PeekMarquee: live tick preserves title ScrollOffset without resetting to 0 ({offsetBeforeTick:F2} -> {titleMarquee.ScrollOffset:F2})");

            // 3a. Switching away from peek -> open expanded card pauses marquees
            island.ToggleExpanded();
            Drain();
            SettleSprings(island);
            Check(island.PluginCardOpen
                && !titleMarquee.IsScrolling && !titleMarquee.NeedsFrames
                && !subtitleMarquee.IsScrolling && !subtitleMarquee.NeedsFrames,
                "PeekMarquee: opening expanded card pauses plugin peek marquees");

            // Return to compact peek -> resumes scrolling
            island.ToggleExpanded();
            Drain();
            island.UpdateLayout();
            Check(island.PluginPeekActive && !island.PluginCardOpen
                && titleMarquee.IsScrolling && titleMarquee.NeedsFrames,
                "PeekMarquee: closing card back to peek resumes scrolling");

            // 3b. Visual pause (Hidden) -> SetRenderingSuspended(true) pauses all marquees cleanly
            island.SetVisualPauseForTest(VisualPauseReason.Hidden, true);
            Drain();
            Check(!titleMarquee.IsScrolling && !titleMarquee.NeedsFrames
                && !subtitleMarquee.IsScrolling && !subtitleMarquee.NeedsFrames
                && !island.IsRenderHooked,
                "PeekMarquee: SetVisualPauseForTest(Hidden, true) pauses marquees and unhooks render");

            island.SetVisualPauseForTest(VisualPauseReason.Hidden, false);
            Drain();
            island.UpdateLayout();
            Check(titleMarquee.IsScrolling && titleMarquee.NeedsFrames && island.IsRenderHooked,
                "PeekMarquee: clearing Hidden visual pause resumes scrolling and hooks render");

            // 4. Reduced motion disables scrolling and resets ScrollOffset to 0
            MotionPreferences.ReducedMotionOverrideForTest = true;
            Check(!titleMarquee.IsScrolling && !titleMarquee.NeedsFrames && titleMarquee.ScrollOffset == 0.0,
                "PeekMarquee: ReducedMotionOverrideForTest disables scrolling and reports ScrollOffset == 0");
            StepFrames(island, frames: 90, dt: 1.0 / 60.0);
            Check(titleMarquee.ScrollOffset == 0.0,
                "PeekMarquee: ReducedMotion keeps ScrollOffset == 0 across stepped frames");
            MotionPreferences.ReducedMotionOverrideForTest = false;
            Drain();
            island.UpdateLayout();

            // 6. Long subtitle overflowing tight pill cap -> PluginPeekSubtitle scrolls smoothly
            island.RenderPluginPeekForTest(maxPillWidth: 195.0);
            Drain();
            island.UpdateLayout();
            Check(subtitleMarquee.Visibility == Visibility.Visible
                && subtitleMarquee.ActualWidth > 0.5
                && subtitleMarquee.ActualWidth <= subtitleMarquee.MaxWidth + 0.5
                && subtitleMarquee.MeasureTextWidthForTest() > subtitleMarquee.ActualWidth + 0.5
                && subtitleMarquee.IsScrolling
                && subtitleMarquee.NeedsFrames,
                $"PeekMarquee: overflowing subtitle under tight pill cap scrolls (text={subtitleMarquee.MeasureTextWidthForTest():F1}, actual={subtitleMarquee.ActualWidth:F1}, max={subtitleMarquee.MaxWidth:F1})");
            StepFrames(island, frames: 120, dt: 1.0 / 60.0);
            Check(subtitleMarquee.ScrollOffset > 10.0,
                $"PeekMarquee: overflowing subtitle ScrollOffset advances past dwell ({subtitleMarquee.ScrollOffset:F1}px)");

            // Restore full cap and test short title "Codex" -> 0% idle CPU
            island.CodexParitySnapshotOverrideForTest = null;
            island.RenderPluginPeekForTest(maxPillWidth: 480.0);
            Drain();
            island.UpdateLayout();
            SettleSprings(island);
            Check(island.PluginPeekTitleForTest == "Codex",
                $"PeekMarquee: short title resolved to Codex ({island.PluginPeekTitleForTest})");
            Check(!titleMarquee.IsScrolling && !titleMarquee.NeedsFrames
                && !subtitleMarquee.IsScrolling && !subtitleMarquee.NeedsFrames
                && !island.IsRenderHooked && !island.HasActiveAnimationForTest,
                "PeekMarquee: short title Codex and fitting subtitle stay static with 0% idle CPU");

            // 3c. Re-enable long title then exit peek -> pauses marquees and settles idle
            island.CodexParitySnapshotOverrideForTest = BuildParity(currentNow, "GPT-6.3 Astra · High");
            island.NotifyCodexTelemetryChangedForTest();
            Drain();
            island.UpdateLayout();
            Check(titleMarquee.IsScrolling && titleMarquee.NeedsFrames,
                "PeekMarquee: long title active before exiting peek");

            island.ExitPluginPeek();
            Drain();
            SettleSprings(island);
            Check(!island.PluginPeekActive
                && !titleMarquee.IsScrolling && !titleMarquee.NeedsFrames
                && !subtitleMarquee.IsScrolling && !subtitleMarquee.NeedsFrames
                && !island.IsRenderHooked,
                "PeekMarquee: exiting peek pauses marquees and settles to 0% idle CPU");

            Console.WriteLine("PASS Plugin Peek Marquee · scroll / idle / pause / reduced-motion / live-tick / tight-subtitle");
        }
        finally
        {
            MotionPreferences.ReducedMotionOverrideForTest = originalReduced;
            Loc.SetLanguage(originalLang, notify: false);
            island.Close();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void StepFrames(IslandWindow island, int frames, double dt)
    {
        for (var i = 0; i < frames; i++)
            island.StepRenderFrameForTest(dt);
        island.UpdateLayout();
    }

    private static void SettleSprings(IslandWindow island, int maxFrames = 360)
    {
        var frames = 0;
        while (island.IsRenderHooked && frames < maxFrames)
        {
            island.StepRenderFrameForTest(1.0 / 120.0);
            frames++;
        }
        island.UpdateLayout();
    }

    private static PluginView BuildLiveCodexView(DateTimeOffset nowUtc, double pct5h, double pct7d)
    {
        var obs = nowUtc.AddSeconds(-25);
        var quota = new QuotaCardData(
            Status: QuotaStatus.Ok,
            IsSample: false,
            SyncedAtUtc: obs,
            Windows:
            [
                new QuotaWindowData("primary", "5 hours", 300, pct5h, nowUtc.AddHours(2).AddMinutes(15), 14.0, nowUtc.AddHours(1).AddMinutes(40)),
                new QuotaWindowData("secondary", "7 days", 10080, pct7d, nowUtc.AddDays(2).AddHours(15).AddMinutes(16), null, null),
            ],
            AccountKey: "aaaaaaaaaaaaaaaa",
            PlanType: "pro");
        var snap = new PluginSnapshot("codex-live", 42, obs, 900, "Codex", new PluginRightSplit($"{(int)pct5h}%", "ok", pct5h / 100.0), [], quota);
        return new PluginView(CodexPackage.Id, CodexMonitor.Name, CodexMonitor.Attribution, snap, PluginFreshness.Fresh, LastObservedAt: obs);
    }

    private static CodexMultiAccountSnapshot BuildParity(DateTimeOffset nowUtc, string modelShortName)
    {
        var acct = new CodexAccountEntry(
            AccountKey: "aaaaaaaaaaaaaaaa",
            Index: 1,
            Alias: null,
            PlanType: "pro",
            IsActive: true,
            IsHidden: false,
            IsCachedStandby: false,
            LastObservedAt: nowUtc.AddSeconds(-25),
            Windows:
            [
                new CodexAccountWindowSnapshot("primary", 300, 66.0, nowUtc.AddHours(2).AddMinutes(15), 14.0, TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(40)), IsReset: false),
                new CodexAccountWindowSnapshot("secondary", 10080, 50.0, nowUtc.AddDays(2).AddHours(15).AddMinutes(16)),
            ]);

        var telemetry = new CodexTelemetrySnapshot(
            ActiveModelName: modelShortName,
            ActiveModelShortName: modelShortName,
            TopModels: [],
            Running: [],
            RunningTasks: [],
            ObservedAtMs: nowUtc.ToUnixTimeMilliseconds());

        return new CodexMultiAccountSnapshot(
            ActiveAccountKey: acct.AccountKey,
            VisibleAccounts: [acct],
            AllAccounts: [acct],
            Telemetry: telemetry);
    }
}
