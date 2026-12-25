using System.IO;
using System.Windows;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class RamCleanerTests
{
    private sealed class FakeBackend : IMemoryCleanerBackend
    {
        public MemorySnapshot Current { get; set; } = new(16UL * 1024 * 1024 * 1024, 2_500_000_000UL, 84);
        public MemorySnapshot AfterClean { get; set; } = new(16UL * 1024 * 1024 * 1024, 4_500_000_000UL, 72);
        public int CleanCalls { get; private set; }
        public int TrimmedCount { get; set; } = 36;

        public MemorySnapshot ReadMemory() => Current;

        public MemoryCleanResult CleanWorkingSets()
        {
            CleanCalls++;
            var before = Current;
            Current = AfterClean;
            var freed = AfterClean.AvailableBytes > before.AvailableBytes
                ? (long)(AfterClean.AvailableBytes - before.AvailableBytes)
                : 0L;
            return new MemoryCleanResult(before, AfterClean, freed, TrimmedCount, 12, DateTimeOffset.UtcNow);
        }
    }

    private sealed class ClockSource : IIslandProvider
    {
        public string Id => "clock";
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(string time, string subtitle) => ActivityChanged?.Invoke(new IslandActivity
        {
            Id = "clock:now",
            ProviderId = "clock",
            Priority = ActivityPriority.Low,
            Glyph = "",
            Title = time,
            Subtitle = subtitle,
            MainSlotWeight = IslandSlotWeights.ClockFallback,
        });
    }

    public static void Run(string root)
    {
        // 1. Core formatting & protected process safety
        Check(WindowsMemoryCleanerBackend.IsProtectedProcessName("dwm")
            && WindowsMemoryCleanerBackend.IsProtectedProcessName("DWM")
            && WindowsMemoryCleanerBackend.IsProtectedProcessName("audiodg")
            && WindowsMemoryCleanerBackend.IsProtectedProcessName("Memory Compression")
            && !WindowsMemoryCleanerBackend.IsProtectedProcessName("chrome")
            && !WindowsMemoryCleanerBackend.IsProtectedProcessName("msedge"),
            "RAM: protected system/DWM processes excluded");

        Check(WindowsMemoryCleanerBackend.FormatFreed(5L * 1024 * 1024) is null
            && WindowsMemoryCleanerBackend.FormatFreed(512L * 1024 * 1024) == "512 MB"
            && WindowsMemoryCleanerBackend.FormatFreed(2L * 1024 * 1024 * 1024) == "2.0 GB"
            && WindowsMemoryCleanerBackend.FormatFreedCompact(1932735283L) == "1.8G",
            "RAM: freed byte formatting");

        var liveMem = new WindowsMemoryCleanerBackend().ReadMemory();
        Check(liveMem.TotalBytes > 0 && liveMem.EffectiveLoadPercent <= 100,
            $"RAM: live GlobalMemoryStatusEx ({WindowsMemoryCleanerBackend.FormatGigabytes(liveMem.TotalBytes)}, {liveMem.EffectiveLoadPercent}%)");

        // 2. Embedded-only default lifecycle (lives ONLY in expanded Clock capsule, NOT a standalone plugin card)
        var ramRoot = Path.Combine(root, "ram-tests");
        Directory.CreateDirectory(ramRoot);
        var fake = new FakeBackend();

        using (var host = new PluginHost(Dispatcher.CurrentDispatcher, ramRoot, fake))
        {
            host.Start();
            Check(!host.RamCleaner.Enabled && !host.RamCleaner.ShowStandaloneCard
                && host.Store.Find(RamCleanerPlugin.Id) is null,
                "RAM: plugin defaults off without grant");

            host.RamCleaner.SetEnabled(true);
            Check(host.RamCleaner.Enabled && !host.RamCleaner.ShowStandaloneCard
                && host.Store.Find(RamCleanerPlugin.Id) is null
                && !host.RamCleaner.IsPollTimerRunningForTest,
                "RAM: enable defaults to embedded-only in expanded Clock (no standalone plugin card, 0 idle polling)");

            // Opting into standalone card publishes to PluginStateStore and allows right split
            host.RamCleaner.SetShowStandaloneCard(true);
            Check(host.RamCleaner.ShowStandaloneCard
                && host.Store.Find(RamCleanerPlugin.Id) is { Freshness: PluginFreshness.Fresh }
                && !host.RamCleaner.IsPollTimerRunningForTest,
                "RAM: optional standalone card publishes fresh SEP view without polling while idle");
            host.ChooseRight(RamCleanerPlugin.Id);
            Check(host.Store.RightId == RamCleanerPlugin.Id
                && host.RamCleaner.IsRightForTest
                && host.RamCleaner.IsPollTimerRunningForTest,
                "RAM V-14: ChooseRight(ram-cleaner) immediately activates right-split poll timer");

            // Switching right split away to another plugin immediately stops RAM poll timer
            host.Sedentary.SetEnabled(true);
            host.ChooseRight(SedentaryReminderPlugin.Id);
            Check(host.Store.RightId == SedentaryReminderPlugin.Id
                && !host.RamCleaner.IsRightForTest
                && !host.RamCleaner.IsPollTimerRunningForTest,
                "RAM V-14: switching right split away to another plugin immediately stops poll timer");

            // Switching back on, then clearing right split to null
            host.ChooseRight(RamCleanerPlugin.Id);
            Check(host.Store.RightId == RamCleanerPlugin.Id && host.RamCleaner.IsPollTimerRunningForTest,
                "RAM V-14: switching right split back to ram-cleaner restarts poll timer");
            host.ChooseRight(null);
            Check(host.Store.RightId is null
                && !host.RamCleaner.IsRightForTest
                && !host.RamCleaner.IsPollTimerRunningForTest,
                "RAM V-14: ChooseRight(null) stops poll timer immediately");

            // Re-pin ram-cleaner right split to verify Start() sync and SetShowStandaloneCard(false) cleanup
            host.ChooseRight(RamCleanerPlugin.Id);
            Check(host.RamCleaner.IsPollTimerRunningForTest, "RAM V-14: right split active before persistence check");

            // Fresh host where another plugin already holds Store.RightId must sync _right = false and NOT poll
            var contendedStore = new PluginStateStore();
            contendedStore.Upsert(new PluginView("other", "Other", "Test", null, PluginFreshness.Fresh));
            contendedStore.SetRight("other");
            using (var contendedRam = new RamCleanerPlugin(Dispatcher.CurrentDispatcher, contendedStore, ramRoot, fake))
            {
                contendedRam.Start();
                Check(contendedRam.Enabled && contendedRam.ShowStandaloneCard
                    && contendedStore.RightId == "other"
                    && !contendedRam.IsRightForTest
                    && !contendedRam.IsPollTimerRunningForTest,
                    "RAM V-14: Start() syncs _right=false when another plugin owns RightId (no phantom polling)");
            }

            // Fresh host with empty RightId restores RightId and starts poll timer cleanly
            var freeStore = new PluginStateStore();
            using (var restoredRam = new RamCleanerPlugin(Dispatcher.CurrentDispatcher, freeStore, ramRoot, fake))
            {
                restoredRam.Start();
                Check(restoredRam.Enabled && restoredRam.ShowStandaloneCard
                    && freeStore.RightId == RamCleanerPlugin.Id
                    && restoredRam.IsRightForTest
                    && restoredRam.IsPollTimerRunningForTest,
                    "RAM V-14: Start() restores standalone right-split and poll timer when RightId is free");
            }

            host.Sedentary.SetEnabled(false);

            // Turning standalone card back off returns cleanly to embedded-only mode
            host.RamCleaner.SetShowStandaloneCard(false);
            Check(!host.RamCleaner.ShowStandaloneCard && host.Store.Find(RamCleanerPlugin.Id) is null
                && host.Store.RightId is null
                && !host.RamCleaner.IsRightForTest
                && !host.RamCleaner.IsPollTimerRunningForTest,
                "RAM: disabling standalone card returns to Clock-only embedded mode and stops poll timer");
        }

        // Reload in fresh host to verify embedded-only persistence across restart
        using (var host = new PluginHost(Dispatcher.CurrentDispatcher, ramRoot, fake))
        {
            host.Start();
            Check(host.RamCleaner.Enabled && !host.RamCleaner.ShowStandaloneCard
                && host.Store.Find(RamCleanerPlugin.Id) is null,
                "RAM: grant and embedded-only mode persist across restart");

            // 3. Island Clock integration: compact pill stays clean (no RAM chip), expanded Clock shows button
            using var scheduler = new ActivityScheduler();
            var clock = new ClockSource();
            scheduler.Register(clock);
            var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
            try
            {
                island.BindScheduler(scheduler);
                island.AttachPlugins(host);
                island.Show();
                island.SetAgyRunningForTest(false);
                island.SetDotMode(false);
                island.SetLightSurfaceForTest(false, immediate: true);

                clock.Emit("18:45", "12月23日 · 星期三");
                Drain();
                var widthWithRamEnabled = island.PillWidthForTest;

                host.RamCleaner.SetEnabled(false);
                Drain();
                var widthWithRamDisabled = island.PillWidthForTest;
                Check(Math.Abs(widthWithRamEnabled - widthWithRamDisabled) < 0.5,
                    $"RAM: compact Clock pill stays narrow without RAM chip ({widthWithRamEnabled:F1} vs {widthWithRamDisabled:F1})");

                host.RamCleaner.SetEnabled(true);
                Drain();
                Check(!host.RamCleaner.IsPollTimerRunningForTest,
                    "RAM: compact Clock does not run background poll timer (0% idle CPU)");

                var frames = 0;
                while (island.IsRenderHooked && frames < 360)
                {
                    island.StepRenderFrameForTest(1d / 120);
                    frames++;
                }
                island.UpdateLayout();
                Save(island.IslandBody, "clock-ram-compact-clean-dark");

                // Expand Clock capsule -> RAM button appears and clean works
                island.ToggleExpanded();
                frames = 0;
                while (island.IsRenderHooked && frames < 360)
                {
                    island.StepRenderFrameForTest(1d / 120);
                    frames++;
                }
                island.UpdateLayout();
                Check(island.CurrentVisualState == IslandVisualState.Expanded
                    && island.IsExpandedClockRamButtonVisible
                    && island.ClockRamCleanLabel.Text.Contains("84%")
                    && host.RamCleaner.IsPollTimerRunningForTest,
                    "RAM: expanded Clock shows memory button and enables on-demand polling");

                Save(island.IslandBody, "clock-ram-expanded-dark");

                Check(island.ClickExpandedClockRamButtonForTest(),
                    "RAM: clicking expanded Clock memory button starts clean");
                Until(() => !host.RamCleaner.IsCleaning && fake.CleanCalls == 1 && host.RamCleaner.IsShowingFeedback,
                    "RAM: async clean completes and enters feedback state");
                Check(island.ClockRamCleanLabel.Text.Contains("已释放"),
                    "RAM: freed feedback rendered on expanded Clock button");
                Check(!host.RamCleaner.TryStartClean(), "RAM: 3s cooldown prevents accidental double clean");

                island.SetLightSurfaceForTest(true, immediate: true);
                island.UpdateLayout();
                Save(island.IslandBody, "clock-ram-expanded-light");

                // Collapse Clock -> stops polling and detaches render hook (0% idle CPU)
                island.Collapse();
                frames = 0;
                while (island.IsRenderHooked && frames < 360)
                {
                    island.StepRenderFrameForTest(1d / 120);
                    frames++;
                }
                island.UpdateLayout();
                Check(!island.IsRenderHooked && !host.RamCleaner.IsPollTimerRunningForTest,
                    "RAM: collapsing Clock stops polling and detaches render hook (0% idle CPU)");

                // Verify optional standalone card still renders cleanly when explicitly enabled
                host.RamCleaner.SetShowStandaloneCard(true);
                Drain();
                island.OpenPluginCard(RamCleanerPlugin.Id);
                Drain();
                Check(island.PluginCardOpen && island.PluginContent.Content is DeclarativeCardRenderer,
                    "RAM: opt-in standalone card opens cleanly in DeclarativeCardRenderer");
                island.Collapse();

                // Disabling removes from store and hides expanded Clock button immediately
                host.RamCleaner.SetEnabled(false);
                Drain();
                Check(!host.RamCleaner.Enabled && host.Store.Find(RamCleanerPlugin.Id) is null
                    && !island.IsExpandedClockRamButtonVisible,
                    "RAM: disable revokes grant and hides expanded Clock button immediately");
            }
            finally { island.Close(); }
        }

        // Verify revocation persists on next startup
        using (var host = new PluginHost(Dispatcher.CurrentDispatcher, ramRoot, fake))
        {
            host.Start();
            Check(!host.RamCleaner.Enabled && host.Store.Find(RamCleanerPlugin.Id) is null,
                "RAM: revoked plugin stays off after restart");
        }

        // PL-02: locked/corrupt plugin-grants.json must never crash WPF; rolls back _enabled & sets StorageError
        var pl02Root = Path.Combine(root, "ram-pl02");
        Directory.CreateDirectory(pl02Root);
        var grantsPath = Path.Combine(pl02Root, "plugin-grants.json");
        var pl02Store = new PluginStateStore();
        using (var ram = new RamCleanerPlugin(Dispatcher.CurrentDispatcher, pl02Store, pl02Root, fake))
        {
            var changedCount = 0;
            ram.Changed += () => changedCount++;

            // (a) Corrupt JSON on SetEnabled(true)
            File.WriteAllText(grantsPath, "{corrupt json");
            ram.SetEnabled(true);
            Check(!ram.Enabled && ram.StorageError && changedCount == 1 && pl02Store.Find(RamCleanerPlugin.Id) is null,
                "RAM PL-02: corrupt plugin-grants.json fails gracefully on enable with rollback and StorageError=true");

            // (b) Locked file on SetEnabled(true)
            File.WriteAllText(grantsPath, "{}");
            using (File.Open(grantsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                ram.SetEnabled(true);
                Check(!ram.Enabled && ram.StorageError && changedCount == 2,
                    "RAM PL-02: locked plugin-grants.json fails gracefully on enable with rollback");
            }

            // (c) Healthy enable clears StorageError, then locked file on SetEnabled(false) rolls back to Enabled=true
            ram.SetEnabled(true);
            Check(ram.Enabled && !ram.StorageError, "RAM PL-02: retry enable succeeds and clears StorageError");

            using (File.Open(grantsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                ram.SetEnabled(false);
                Check(ram.Enabled && ram.StorageError,
                    "RAM PL-02: locked plugin-grants.json on disable rolls back Enabled=true and sets StorageError");
            }

            // (d) Unlocking allows clean disable and clears StorageError
            ram.SetEnabled(false);
            Check(!ram.Enabled && !ram.StorageError,
                "RAM PL-02: retry disable succeeds after unlock and clears StorageError");
        }
    }
}
