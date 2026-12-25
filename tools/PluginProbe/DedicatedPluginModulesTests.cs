using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using Shima.Settings;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class DedicatedPluginModulesTests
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
        TestGlyphUniquenessAndMetadata();
        TestDefaultDedicatedTilesAndHubAutoHide(root);
        TestRamCleanerClockOnlyVsStandalone(root);
        TestDedicatedPeekAndCardInteractions(root);
        TestPersistenceShareableExportAndSettingsUi(root);
        TestMultiRowWrapAndCommunityPngIcon(root);
        Console.WriteLine("PASS Dedicated Plugin Modules · glyphs / tiles / peek / card / grouped / export / multi-row");
    }

    private static void TestGlyphUniquenessAndMetadata()
    {
        var original = Loc.Current;
        try
        {
            var cfg = new AppConfig();
            var coreOptions = App.ToolbarCatalog.Options(cfg, _ => true);
            Check(coreOptions.Count == 8, "Dedicated: 8 core toolbar items intact");
            var coreGlyphs = coreOptions.Select(o => o.Glyph).ToHashSet(StringComparer.Ordinal);
            Check(coreGlyphs.Count == 8, "Dedicated: all 8 core toolbar glyphs are unique");

            var builtIns = new[]
            {
                CodexPackage.Id,
                QuotaSample.Id,
                JapaneseStudyPlugin.Id,
                RamCleanerPlugin.Id,
                SedentaryReminderPlugin.Id,
                QuickNotesPlugin.Id,
            };

            var pluginGlyphs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in builtIns)
            {
                var glyph = App.ToolbarCatalog.BuiltInPluginGlyph(id);
                Check(!string.IsNullOrEmpty(glyph) && !coreGlyphs.Contains(glyph) && pluginGlyphs.Add(glyph),
                    $"Dedicated: glyph U+{(int)glyph[0]:X4} for '{id}' has zero collision with core or sibling plugins");
            }

            var fallbackGlyph = App.ToolbarCatalog.BuiltInPluginGlyph("third-party-plugin");
            Check(!coreGlyphs.Contains(fallbackGlyph) && !pluginGlyphs.Contains(fallbackGlyph),
                $"Dedicated: community fallback glyph U+{(int)fallbackGlyph[0]:X4} has zero collision");

            Check(App.ToolbarCatalog.BuiltInPluginPreferPeek(CodexPackage.Id)
                && App.ToolbarCatalog.BuiltInPluginPreferPeek(QuotaSample.Id)
                && !App.ToolbarCatalog.BuiltInPluginPreferPeek(QuickNotesPlugin.Id)
                && !App.ToolbarCatalog.BuiltInPluginPreferPeek(SedentaryReminderPlugin.Id)
                && !App.ToolbarCatalog.BuiltInPluginPreferPeek(JapaneseStudyPlugin.Id)
                && !App.ToolbarCatalog.BuiltInPluginPreferPeek(RamCleanerPlugin.Id)
                && !App.ToolbarCatalog.BuiltInPluginPreferPeek("third-party-plugin"),
                "Dedicated: PreferPeek is true for Codex family and false for card-first / community plugins");

            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            Check(Loc.ToolbarItemLabel("plugin:codex-quota") == "Codex 额度"
                && Loc.ToolbarItemLabel("plugin:codex-quota-sample") == "Codex 样例"
                && Loc.ToolbarItemLabel("plugin:jp-furigana") == "日语注音"
                && Loc.ToolbarItemLabel("plugin:ram-cleaner") == "内存清理"
                && Loc.ToolbarItemLabel("plugin:sedentary-reminder") == "久坐提醒"
                && Loc.ToolbarItemLabel("plugin:quick-notes") == "待办速记"
                && Loc.ToolbarItemLabel("plugin:ext-demo") == "ext-demo"
                && Loc.Plugins.ToolbarPluginBadge == "插件模块"
                && Loc.Plugins.DedicatedToolbarTileLabel.Contains("独立模块", StringComparison.Ordinal),
                "Dedicated: ZH localized labels and plugin badges");

            Loc.SetLanguage(UiLanguage.En, notify: false);
            Check(Loc.ToolbarItemLabel("plugin:codex-quota") == "Codex Quota"
                && Loc.ToolbarItemLabel("plugin:codex-quota-sample") == "Codex Sample"
                && Loc.ToolbarItemLabel("plugin:jp-furigana") == "Japanese Ruby"
                && Loc.ToolbarItemLabel("plugin:ram-cleaner") == "RAM Cleaner"
                && Loc.ToolbarItemLabel("plugin:sedentary-reminder") == "Stand-up Reminder"
                && Loc.ToolbarItemLabel("plugin:quick-notes") == "Quick Notes"
                && Loc.ToolbarItemLabel("plugin:ext-demo") == "ext-demo"
                && Loc.Plugins.ToolbarPluginBadge == "Plugin"
                && Loc.Plugins.DedicatedToolbarTileLabel.Contains("Dedicated", StringComparison.Ordinal),
                "Dedicated: EN localized labels and plugin badges");
        }
        finally
        {
            Loc.SetLanguage(original, notify: false);
        }
    }

    private static void TestDefaultDedicatedTilesAndHubAutoHide(string root)
    {
        var dir = Path.Combine(root, "dedicated-default-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, dir);
        host.Start();
        var cfg = new AppConfig
        {
            MediaEnabled = true,
            WeatherEnabled = true,
            ShelfEnabled = true,
            PersistencePathOverride = Path.Combine(dir, "config.json"),
        };
        // Even if the user previously unhid "plugins", hub must stay auto-hidden when 0 plugins are grouped
        cfg.SetToolbarItemVisible("plugins", true);

        var now = DateTimeOffset.UtcNow;
        host.Store.Upsert(MakeCodexView(now));
        host.Notes.SetEnabled(true);
        host.Sedentary.SetEnabled(true);
        host.JapaneseStudy.SetEnabled(true);
        Drain();

        var bridge = CreateBridge(cfg, host);
        var dedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
        var visible = App.ResolveToolbarViewIds(
            cfg,
            hasLocalAgyInstall: true,
            hasActiveStandalonePlugins: bridge.HasGroupedStandalonePlugins(),
            dedicatedPlugins: dedicated);

        Check(dedicated.Count == 4
            && !bridge.HasGroupedStandalonePlugins()
            && visible.Contains("plugin:codex-quota")
            && visible.Contains("plugin:quick-notes")
            && visible.Contains("plugin:sedentary-reminder")
            && visible.Contains("plugin:jp-furigana")
            && !visible.Contains("plugins"),
            $"Dedicated: 4 enabled plugins create 4 dedicated tiles and auto-hide 'plugins' hub ({string.Join(",", visible)})");

        // PluginStateStore.Select reorders _enabled internally; canonical dedicated order must NOT jump!
        var orderBefore = dedicated.Select(d => d.PluginId).ToArray();
        host.Store.Select(QuickNotesPlugin.Id);
        var orderAfter = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store).Select(d => d.PluginId).ToArray();
        Check(orderBefore.SequenceEqual(orderAfter),
            "Dedicated: PluginStateStore.Select does not reshuffle canonical default tile order");
    }

    private static void TestRamCleanerClockOnlyVsStandalone(string root)
    {
        var dir = Path.Combine(root, "dedicated-ram-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, dir);
        host.Start();
        var cfg = new AppConfig
        {
            PersistencePathOverride = Path.Combine(dir, "config.json"),
        };

        host.RamCleaner.SetEnabled(true);
        Drain();
        var clockOnlyDedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
        var clockOnlyVisible = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: false, hasActiveStandalonePlugins: false, dedicatedPlugins: clockOnlyDedicated);
        Check(host.RamCleaner.Enabled && !host.RamCleaner.ShowStandaloneCard
            && !clockOnlyDedicated.Any(d => d.PluginId == RamCleanerPlugin.Id)
            && !clockOnlyVisible.Contains("plugin:ram-cleaner"),
            "Dedicated: RAM Cleaner in default Clock-only mode does not add a toolbar tile");

        host.RamCleaner.SetShowStandaloneCard(true);
        Drain();
        var standaloneDedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
        var standaloneVisible = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: false, hasActiveStandalonePlugins: false, dedicatedPlugins: standaloneDedicated);
        Check(host.RamCleaner.ShowStandaloneCard
            && standaloneDedicated.Any(d => d.PluginId == RamCleanerPlugin.Id)
            && standaloneVisible.Contains("plugin:ram-cleaner")
            && !standaloneVisible.Contains("plugins"),
            "Dedicated: enabling RAM Cleaner ShowStandaloneCard adds plugin:ram-cleaner tile cleanly");

        host.RamCleaner.SetShowStandaloneCard(false);
        Drain();
        var reverted = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
        Check(!reverted.Any(d => d.PluginId == RamCleanerPlugin.Id),
            "Dedicated: disabling RAM Cleaner ShowStandaloneCard removes plugin:ram-cleaner tile");
    }

    private static void TestDedicatedPeekAndCardInteractions(string root)
    {
        var dir = Path.Combine(root, "dedicated-island-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var now = DateTimeOffset.UtcNow;
        using var scheduler = new ActivityScheduler();
        var clock = new Source("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, dir);
        host.Start();
        var cfg = new AppConfig
        {
            PersistencePathOverride = Path.Combine(dir, "config.json"),
        };
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

        try
        {
            island.BindScheduler(scheduler);
            island.BindPluginGroupingPredicate(cfg.IsPluginGroupedInToolbar);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            clock.Emit(new IslandActivity { Id = "clock:now", ProviderId = "clock", Title = "12:00", MainSlotWeight = IslandSlotWeights.ClockFallback });

            // Enable 3 plugins (all dedicated by default)
            host.Store.Upsert(MakeCodexView(now));
            host.Notes.SetEnabled(true);
            host.Sedentary.SetEnabled(true);
            Drain();
            Check(host.Store.Enabled.Count == 3, "Dedicated UI: 3 standalone plugins enabled");

            void Rebind()
            {
                var dedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
                var hasGrouped = host.Store.Enabled.Any(v => cfg.IsPluginGroupedInToolbar(v.Id));
                var ids = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: false, hasActiveStandalonePlugins: hasGrouped, dedicatedPlugins: dedicated);
                var views = new List<IslandView>();
                foreach (var id in ids)
                {
                    if (App.ToolbarCatalog.TryExtractPluginId(id, out var pid))
                    {
                        var desc = dedicated.Single(d => d.PluginId == pid);
                        views.Add(App.ToolbarCatalog.CreateDedicatedView(desc));
                    }
                    else
                    {
                        views.Add(new IslandView("\uE823", id, id, () => null));
                    }
                }
                island.BindViews(views);
            }

            Rebind();
            Check(island.ToolbarViewIdsForTest.Contains("plugin:codex-quota")
                && island.ToolbarViewIdsForTest.Contains("plugin:quick-notes")
                && island.ToolbarViewIdsForTest.Contains("plugin:sedentary-reminder")
                && !island.ToolbarViewIdsForTest.Contains("plugins"),
                "Dedicated UI: IslandWindow toolbar binds dedicated tiles without 'plugins' hub");

            // 1. Dedicated peek-first: click plugin:codex-quota -> dedicated peek, ONLY codex tile highlighted
            Check(island.ClickToolbarViewForTest("plugin:codex-quota")
                && island.PluginPeekActive
                && !island.PluginCardOpen
                && island.IsPluginPeekDedicatedForTest
                && !island.IsPluginCardDedicatedForTest
                && island.PluginPeekIdForTest == CodexPackage.Id
                && island.LockedViewIdForTest == "plugin:codex-quota",
                "Dedicated UI: clicking plugin:codex-quota enters dedicated peek and locks plugin:codex-quota");
            Check(island.IsToolbarButtonHighlightedForTest("plugin:codex-quota")
                && !island.IsToolbarButtonHighlightedForTest("plugin:quick-notes")
                && !island.IsToolbarButtonHighlightedForTest("plugin:sedentary-reminder"),
                "Dedicated UI: ONLY plugin:codex-quota tile is highlighted in dedicated peek");

            // Click peek pill -> opens dedicated Codex card with _tabTrack COLLAPSED despite 3 enabled plugins!
            island.ToggleExpanded();
            Drain();
            var codexCard = island.ActiveCodexCardForTest;
            var codexTabTrack = codexCard is null ? null : FindFirstDescendant<PluginSegmentedControl>(codexCard);
            Check(island.PluginCardOpen
                && island.IsPluginCardDedicatedForTest
                && island.SelectedPluginIdForTest == CodexPackage.Id
                && codexTabTrack is not null
                && codexTabTrack.Visibility == Visibility.Collapsed,
                "Dedicated UI: opening Codex card from dedicated peek hides _tabTrack despite 3 enabled plugins");

            // Silent Codex renewal keeps _tabTrack collapsed
            host.Store.Upsert(MakeCodexView(now.AddSeconds(15)));
            Drain();
            Check(codexTabTrack!.Visibility == Visibility.Collapsed && island.IsPluginCardDedicatedForTest,
                "Dedicated UI: silent Codex renewal keeps _tabTrack collapsed");

            // Clicking plugin:codex-quota a second time exits cleanly
            Check(island.ClickToolbarViewForTest("plugin:codex-quota")
                && !island.PluginPeekActive
                && !island.PluginCardOpen
                && !island.IsPluginPeekDedicatedForTest
                && !island.IsPluginCardDedicatedForTest
                && island.LockedViewIdForTest is null
                && !island.IsToolbarButtonHighlightedForTest("plugin:codex-quota"),
                "Dedicated UI: clicking plugin:codex-quota again exits dedicated mode and clears highlight");

            // 2. Dedicated card-first: click plugin:quick-notes -> opens QuickNotes card directly with _pluginTabs COLLAPSED!
            Check(island.ClickToolbarViewForTest("plugin:quick-notes")
                && island.PluginCardOpen
                && !island.PluginPeekActive
                && island.IsPluginCardDedicatedForTest
                && island.SelectedPluginIdForTest == QuickNotesPlugin.Id
                && island.LockedViewIdForTest == "plugin:quick-notes",
                "Dedicated UI: clicking plugin:quick-notes opens dedicated card directly without peek step");
            var notesCard = (QuickNotesCardView)island.PluginContent.Content;
            Check(notesCard.PluginTabsForTest.Visibility == Visibility.Collapsed
                && island.IsToolbarButtonHighlightedForTest("plugin:quick-notes")
                && !island.IsToolbarButtonHighlightedForTest("plugin:codex-quota"),
                "Dedicated UI: QuickNotes dedicated card hides _pluginTabs and highlights ONLY plugin:quick-notes");

            // Switch directly to another dedicated card-first tile (sedentary-reminder)
            Check(island.ClickToolbarViewForTest("plugin:sedentary-reminder")
                && island.PluginCardOpen
                && island.IsPluginCardDedicatedForTest
                && island.SelectedPluginIdForTest == SedentaryReminderPlugin.Id
                && island.LockedViewIdForTest == "plugin:sedentary-reminder",
                "Dedicated UI: switching to plugin:sedentary-reminder opens dedicated DeclarativeCardRenderer");
            var declCard = (DeclarativeCardRenderer)island.PluginContent.Content;
            Check(declCard.PluginTabsForTest.Visibility == Visibility.Collapsed
                && island.IsToolbarButtonHighlightedForTest("plugin:sedentary-reminder")
                && !island.IsToolbarButtonHighlightedForTest("plugin:quick-notes"),
                "Dedicated UI: DeclarativeCardRenderer dedicated card hides _tabs and moves highlight cleanly");

            // Collapse clears active state & locked view so toolbar button never stays stuck lit
            island.Collapse();
            Drain();
            Check(!island.PluginCardOpen
                && !island.PluginPeekActive
                && !island.IsPluginCardDedicatedForTest
                && island.LockedViewIdForTest is null
                && !island.IsToolbarButtonHighlightedForTest("plugin:sedentary-reminder"),
                "Dedicated UI: collapsing dedicated card-first plugin clears locked view and highlight");

            // 3. Switch QuickNotes + Sedentary to grouped -> removes their dedicated tiles, restores "plugins" hub
            var bridge = CreateBridge(cfg, host);
            bridge.ApplyPluginDedicatedInToolbar(QuickNotesPlugin.Id, dedicated: false);
            Check(cfg.IsPluginGroupedInToolbar(QuickNotesPlugin.Id)
                && !cfg.IsToolbarItemHidden("plugins")
                && bridge.HasGroupedStandalonePlugins(),
                "Dedicated UI: grouping quick-notes sets GroupedToolbarPlugins and auto-unhides 'plugins' hub");

            Rebind();
            Check(!island.ToolbarViewIdsForTest.Contains("plugin:quick-notes")
                && island.ToolbarViewIdsForTest.Contains("plugins")
                && island.ToolbarViewIdsForTest.Contains("plugin:codex-quota")
                && island.ToolbarViewIdsForTest.Contains("plugin:sedentary-reminder"),
                "Dedicated UI: grouped plugin leaves dedicated slots and activates 'plugins' hub");

            // Clicking "plugins" hub picks the grouped plugin (quick-notes), NOT dedicated codex-quota!
            Check(island.ClickToolbarViewForTest("plugins")
                && island.PluginPeekActive
                && !island.IsPluginPeekDedicatedForTest
                && island.PluginPeekIdForTest == QuickNotesPlugin.Id
                && island.LockedViewIdForTest == "plugins"
                && island.IsToolbarButtonHighlightedForTest("plugins")
                && !island.IsToolbarButtonHighlightedForTest("plugin:codex-quota"),
                "Dedicated UI: clicking 'plugins' hub opens grouped plugin peek and lights ONLY 'plugins' tile");

            // Group sedentary-reminder too -> expanding hub shows tabs for the 2 grouped plugins only (NOT codex-quota)
            bridge.ApplyPluginDedicatedInToolbar(SedentaryReminderPlugin.Id, dedicated: false);
            Rebind();
            island.ToggleExpanded();
            Drain();
            var groupedNotesCard = (QuickNotesCardView)island.PluginContent.Content;
            Check(island.PluginCardOpen
                && !island.IsPluginCardDedicatedForTest
                && groupedNotesCard.PluginTabsForTest.Visibility == Visibility.Visible,
                "Dedicated UI: 'plugins' hub card shows _pluginTabs when >=2 plugins are grouped");
            Check(groupedNotesCard.PluginTabsForTest.SelectByIdForTest(SedentaryReminderPlugin.Id)
                && island.SelectedPluginIdForTest == SedentaryReminderPlugin.Id
                && !groupedNotesCard.PluginTabsForTest.SelectByIdForTest(CodexPackage.Id),
                "Dedicated UI: 'plugins' hub tabs include grouped plugins and exclude dedicated codex-quota");

            island.ClickToolbarViewForTest("plugins");
            Check(!island.PluginCardOpen && !island.PluginPeekActive && island.LockedViewIdForTest is null,
                "Dedicated UI: clicking 'plugins' hub again exits hub cleanly");
        }
        finally
        {
            island.Close();
        }
    }

    private static void TestPersistenceShareableExportAndSettingsUi(string root)
    {
        var dir = Path.Combine(root, "dedicated-persist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var cfgPath = Path.Combine(dir, "config.json");
        var cfg = new AppConfig
        {
            Language = UiLanguage.Zh,
            PersistencePathOverride = cfgPath,
        };

        // 1. Order, hidden & grouped persistence + snapshot/restore + ResetToolbarPreferences
        cfg.SetToolbarOrder(["plugin:codex-quota", "clock", "plugin:third-party-foo", "media"]);
        Check(cfg.SetToolbarItemHidden("plugin:codex-quota", true), "Dedicated Config: hide plugin:codex-quota");
        Check(cfg.SetToolbarItemHidden("plugin:third-party-foo", true), "Dedicated Config: hide external plugin tile");
        Check(cfg.SetPluginGroupedInToolbar("quick-notes", true), "Dedicated Config: group quick-notes");
        Check(cfg.SetPluginGroupedInToolbar("third-party-foo", true), "Dedicated Config: group external plugin");
        Check(cfg.TrySave(out _), "Dedicated Config: save isolated config.json");

        var reloaded = AppConfig.LoadFromFile(cfgPath);
        Check(reloaded.ToolbarOrder.SequenceEqual(["plugin:codex-quota", "clock", "plugin:third-party-foo", "media"])
            && reloaded.IsToolbarItemHidden("plugin:codex-quota")
            && reloaded.IsPluginGroupedInToolbar("quick-notes")
            && reloaded.IsPluginGroupedInToolbar("QUICK-NOTES")
            && !reloaded.IsPluginDedicatedInToolbar("quick-notes")
            && reloaded.IsPluginDedicatedInToolbar("codex-quota"),
            "Dedicated Config: order, hidden, and grouped plugin preferences round-trip cleanly");

        // Snapshot + restore
        var snap = reloaded.CaptureUserSettingsSnapshot();
        reloaded.ResetToolbarPreferences();
        Check(reloaded.ToolbarOrder.Count == 0
            && reloaded.ToolbarHiddenItems.SequenceEqual(["plugins"])
            && reloaded.GroupedToolbarPlugins.Count == 0,
            "Dedicated Config: ResetToolbarPreferences clears order, hidden items (except plugins), and grouped plugins");
        reloaded.RestoreUserSettingsSnapshot(snap);
        Check(reloaded.IsPluginGroupedInToolbar("quick-notes") && reloaded.IsToolbarItemHidden("plugin:codex-quota"),
            "Dedicated Config: Capture/RestoreUserSettingsSnapshot preserves GroupedToolbarPlugins");

        // Shareable export keeps built-in plugin tiles & built-in grouped IDs, strips arbitrary third-party IDs
        var sharePath = Path.Combine(dir, "share.json");
        Check(reloaded.TryExportShareableToFile(sharePath, out _), "Dedicated Config: shareable export succeeds");
        var shareJson = File.ReadAllText(sharePath);
        Check(shareJson.Contains("\"plugin:codex-quota\"", StringComparison.Ordinal)
            && shareJson.Contains("\"quick-notes\"", StringComparison.Ordinal)
            && !shareJson.Contains("third-party-foo", StringComparison.Ordinal),
            "Dedicated Config: shareable export preserves built-in plugin:codex-quota & quick-notes and strips third-party-foo");

        // 2. SettingsWindow -> Features -> Right-click toolbar layout renders dedicated plugin rows with warm badge, reorder & toggle
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, dir);
        host.Start();
        host.Store.Upsert(MakeCodexView(DateTimeOffset.UtcNow));
        host.Notes.SetEnabled(true);
        Drain();

        var uiCfg = new AppConfig
        {
            Language = UiLanguage.Zh,
            PersistencePathOverride = Path.Combine(dir, "ui-config.json"),
        };
        var bridge = CreateBridge(uiCfg, host);
        SettingsWindow? win = null;
        try
        {
            SettingsWindowHost.Show(bridge, SettingsNavigationTarget.Features);
            Drain();
            win = Application.Current.Windows.OfType<SettingsWindow>().Single();
            win.UpdateLayout();
            Drain();

            var rowIds = win.GetToolbarRowProviderIdsForTest();
            Check(rowIds.Contains("plugin:codex-quota") && rowIds.Contains("plugin:quick-notes"),
                $"Dedicated Settings: toolbar layout lists dedicated plugin rows ({string.Join(",", rowIds)})");
            Check(win.HasToolbarPluginBadgeForTest("plugin:codex-quota")
                && win.HasToolbarPluginBadgeForTest("plugin:quick-notes")
                && !win.HasToolbarPluginBadgeForTest("clock")
                && !win.HasToolbarPluginBadgeForTest("plugins"),
                "Dedicated Settings: plugin rows show Plugin pill badge while core rows do not");

            // Move plugin:codex-quota up one slot
            var idxBefore = rowIds.ToList().IndexOf("plugin:codex-quota");
            win.GetToolbarMoveUpButtonsForTest()[idxBefore].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            var idxAfter = win.GetToolbarRowProviderIdsForTest().ToList().IndexOf("plugin:codex-quota");
            Check(idxAfter == idxBefore - 1 && uiCfg.ToolbarOrder.Contains("plugin:codex-quota"),
                "Dedicated Settings: Move Up reorders plugin:codex-quota and persists to ToolbarOrder");

            // Toggle visibility switch off -> hides plugin:codex-quota in config
            var toggle = win.GetToolbarVisibilitySwitchesForTest()[idxAfter];
            toggle.IsChecked = false;
            Drain();
            Check(uiCfg.IsToolbarItemHidden("plugin:codex-quota"),
                "Dedicated Settings: visibility toggle hides plugin:codex-quota cleanly");
            toggle.IsChecked = true;
            Drain();
            Check(!uiCfg.IsToolbarItemHidden("plugin:codex-quota"),
                "Dedicated Settings: visibility toggle unhides plugin:codex-quota cleanly");
        }
        finally
        {
            if (win is not null && !win.IsClosedForTest) win.Close();
        }
    }

    private static void TestMultiRowWrapAndCommunityPngIcon(string root)
    {
        var dir = Path.Combine(root, "dedicated-wrap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pngPath = Path.Combine(dir, "icon.png");
        WriteValid16x16Png(pngPath);

        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        try
        {
            island.Show();

            // 14 views -> single row, direct Border children inside ToolbarItems (backwards compatible)
            var views14 = Enumerable.Range(1, 14)
                .Select(i => new IslandView("\uE7C3", $"Plugin {i}", $"plugin:ext-{i}", () => null))
                .ToArray();
            island.BindViews(views14);
            island.UpdateLayout();
            Check(island.ToolbarRowCountForTest == 1
                && island.Toolbar.Width <= 880
                && island.ToolbarItems.Children.OfType<Border>().Count() == 14,
                $"Dedicated Wrap: 14 views stay single-row ({island.Toolbar.Width:F0}×{island.Toolbar.Height:F0})");

            // 18 views -> balanced 2 rows, fits well inside 880px window width!
            var views18 = Enumerable.Range(1, 18)
                .Select(i => new IslandView(
                    "\uE7C3",
                    $"Plugin {i}",
                    $"plugin:ext-{i}",
                    () => null,
                    IconPath: i == 1 ? "icon.png" : null,
                    PackageDirectory: i == 1 ? dir : null))
                .ToArray();
            island.BindViews(views18);
            island.SetToolbarOpenInstantForTest(true);
            island.UpdateLayout();
            Check(island.ToolbarRowCountForTest == 2
                && island.ToolbarViewCountForTest == 18
                && island.Toolbar.Width <= 880
                && island.Toolbar.Height > 50
                && island.Height >= island.ToolbarShift.Y + island.Toolbar.Height,
                $"Dedicated Wrap: 18 views wrap into 2 balanced rows inside 880px ({island.Toolbar.Width:F0}×{island.Toolbar.Height:F0}, winH={island.Height:F0})");

            // Validated community PNG icon rendered as Image inside its tile
            Check(island.HasToolbarPngIconForTest("plugin:ext-1")
                && !island.HasToolbarPngIconForTest("plugin:ext-2"),
                "Dedicated Wrap: community plugin with valid PNG renders Image icon while others use Fluent glyph");

            // 29 views -> balanced 3 rows, still fits inside 880px!
            var views29 = Enumerable.Range(1, 29)
                .Select(i => new IslandView("\uE7C3", $"Plugin {i}", $"plugin:ext-{i}", () => null))
                .ToArray();
            island.BindViews(views29);
            island.UpdateLayout();
            Check(island.ToolbarRowCountForTest == 3
                && island.ToolbarViewCountForTest == 29
                && island.Toolbar.Width <= 880,
                $"Dedicated Wrap: 29 views wrap into 3 balanced rows inside 880px ({island.Toolbar.Width:F0}×{island.Toolbar.Height:F0})");
        }
        finally
        {
            island.Close();
        }
    }

    private static PluginView MakeCodexView(DateTimeOffset nowUtc)
    {
        var obs = nowUtc.AddSeconds(-20);
        var snap = new PluginSnapshot(
            "codex-main",
            1,
            obs,
            900,
            "Codex",
            new PluginRightSplit("74%", "ok", 0.74),
            []);
        CodexQuotaData.Attach(snap, new CodexQuotaData(
            [
                new CodexQuotaWindowData("primary", 300, null, 74, nowUtc.AddHours(2)),
                new CodexQuotaWindowData("secondary", 10080, null, 61, nowUtc.AddDays(5)),
            ],
            obs));
        return new PluginView(CodexPackage.Id, CodexMonitor.Name, CodexMonitor.Attribution, snap, PluginFreshness.Fresh, LastObservedAt: obs);
    }

    private static SettingsBridge CreateBridge(AppConfig cfg, PluginHost plugins) => new()
    {
        Config = cfg,
        Plugins = plugins,
        ToggleExpanded = () => { },
        Exit = () => { },
        SetDotMode = v => cfg.DotMode = v,
        SetPulse = v => cfg.PulseEnabled = v,
        SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
        SetLyrics = v => cfg.LyricsEnabled = v,
        SetLyricTranslation = v => cfg.LyricTranslation = v,
        SetLyricOffset = v => cfg.LyricOffsetMs = v,
        SetWeather = v => cfg.WeatherEnabled = v,
        SetLocation = (lat, lon, region) => (cfg.Latitude, cfg.Longitude, cfg.WeatherRegion) = (lat, lon, region),
        HotkeyLabel = _ => null,
        SetHotkey = (_, spec) => spec,
        SubscribeHotkeyFired = _ => { },
        UnsubscribeHotkeyFired = _ => { },
        SetAutoStart = _ => true,
        AutoStartEnabled = () => false,
        SetStartMenu = _ => true,
        StartMenuRegistered = () => false,
        OpenConfigFolder = () => { },
        Providers = [new ProviderToggle("power", "Power", _ => { })],
    };

    private static T? FindFirstDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched) return matched;
            if (FindFirstDescendant<T>(child) is { } nested) return nested;
        }

        foreach (var logical in LogicalTreeHelper.GetChildren(root))
        {
            if (logical is not DependencyObject dep) continue;
            if (dep is T matched) return matched;
            if (FindFirstDescendant<T>(dep) is { } nested) return nested;
        }
        return null;
    }

    private static void WriteValid16x16Png(string path)
    {
        var wb = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[16 * 16 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x99;
            pixels[i + 1] = 0xD3;
            pixels[i + 2] = 0x34;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new Int32Rect(0, 0, 16, 16), pixels, 16 * 4, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
