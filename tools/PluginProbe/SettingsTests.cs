using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Plugins;
using Shima.Settings;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class SettingsTests
{
    public static void Run(string root, bool explorer = false)
    {
        foreach (var background in new[] { "#FAF9F5", "#F6F4EC", "#F3F0E6", "#EFECE2" })
        {
            var ratio = (Luminance(background) + .05) / (Luminance("#69675F") + .05);
            Check(ratio >= 4.5, $"Contrast on {background} = {ratio:F2}:1");
        }
        using var plugins = new PluginHost(Dispatcher.CurrentDispatcher, root);
        plugins.Start();
        var cfg = new AppConfig
        {
            Language = UiLanguage.Zh, WeatherEnabled = true, MediaEnabled = true, LyricsEnabled = true,
            PersistencePathOverride = Path.Combine(root, "config.json")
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
            Providers = [new ProviderToggle("power", "Power", _ => { })],
        };
        Check(bridge.ToolbarItems.Count == 8 && bridge.ToolbarItems[^1].ProviderId == "plugins" &&
            46 * bridge.ToolbarItems.Count + 4 == 372, "Toolbar fallback lists eight entries / 372 DIP");
        Check(!bridge.ToolbarItems[^1].IsVisibleInToolbar, "Plugin toolbar entry defaults off");
        var win = Navigate(SettingsNavigationTarget.About);
        Check(win.ActiveTabIndex == 4 && win.UpdateCheckButton.IsKeyboardFocused, "First open to About");
        Check(ReferenceEquals(win, Navigate(SettingsNavigationTarget.FeaturesWeather)), "Existing window reused");
        CheckWeather(win, "Reactivation to weather");
        win.Close();
        Drain();
        win = Navigate(SettingsNavigationTarget.FeaturesWeather);
        try
        {
            CheckWeather(win, "First open to weather");
            Console.WriteLine($"Display scale {VisualTreeHelper.GetDpi(win).DpiScaleX:P0}, OS high contrast {SystemParameters.HighContrast}");
            Save(win.RenderRoot, "weather-zh");
            Check(ReferenceEquals(win, Navigate(SettingsNavigationTarget.About)) && win.ActiveTabIndex == 4 &&
                win.UpdateCheckButton.IsKeyboardFocused, "Reactivation to About");
            Check(!win.DataDrawer.IsExpanded && !win.ResetAllButton.IsVisible, "Restore defaults kept collapsed");
            cfg.Latitude = 12.3;
            cfg.Longitude = 54.3;
            cfg.WeatherRegion = "fixture";
            Check(bridge.TryClearWeatherLocation() && cfg.Latitude is null && cfg.Longitude is null &&
                cfg.WeatherRegion is null && cfg.WeatherEnabled, "Clear location preserves weather switch");
            win.SelectTabForTest(1);
            win.WeatherDrawer.IsExpanded = false;
            win.ContentScroll.ScrollToTop();
            Drain();
            Save(win.RenderRoot, "features-zh");
            Check(!win.HotkeysDrawer.IsExpanded, "Shortcuts drawer starts closed");
            Navigate(SettingsNavigationTarget.Shortcuts);
            Check(win.ActiveTabIndex == 1 && win.HotkeysDrawer.IsExpanded && win.ExpandHotkeyBox.IsVisible,
                "Shortcuts live under Features");
            win.ContentScroll.ScrollToBottom();
            Drain();
            Save(win.RenderRoot, "shortcuts-zh");
            win.SelectTabForTest(2);
            Check(!win.TimingDrawer.IsExpanded && !win.SourcesDrawer.IsExpanded, "Advanced music options start closed");
            Drain();
            Save(win.RenderRoot, "music-zh");
            win.TimingDrawer.IsExpanded = true;
            Drain();
            Until(() => Math.Abs(win.PageShift.Y) < .1 && win.ContentScroll.VerticalOffset > 0,
                "Expanded timing drawer reaches scroll anchor");
            Save(win.RenderRoot, "timing-zh");

            Navigate(SettingsNavigationTarget.Plugins);
            PluginSettings Panel() => (PluginSettings)win.PluginSettingsHost.Children[0];
            var page = Panel();
            Check(page.FindName("SampleTitle") is null && page.GetBuiltInPreviewElementForTest(QuotaSample.Id) is null,
                "Retired debug quota has no card or preview");
            Check(!page.NotesManage.IsExpanded && !page.NotesSwitch.IsChecked!.Value && !win.ResetPageButton.IsVisible,
                "Plugin defaults are off, managed separately");
            Check(!page.MonitorSwitch.IsChecked!.Value && !plugins.Monitor.Enabled, "Live monitor starts off");
            Until(() => Math.Abs(win.NavPillYForTest - win.NavPlugins.TranslatePoint(default, win.NavStack).Y) < .1
                && Math.Abs(win.PageShift.Y) < .1, "Plugin navigation reached its final position");
            Check(!page.Explore.IsExpanded && !page.DeveloperOptions.IsExpanded, "Explorer defaults closed");
            if (explorer)
            {
                page.Explore.IsExpanded = true;
                Until(() => page.Reload.IsEnabled && page.Available.Children.Count > 0, "Explore signed catalog", 100000);
                page.DeveloperOptions.IsExpanded = true;
                win.ContentScroll.ScrollToBottom();
                Drain();
                Check(page.ImportOptions.Children.Count > 0 && page.SafetyStatus.Text.Contains("上次核验"),
                    "ZIP import and policy date");
                Save(win.RenderRoot, "explore-zh");
                var item = plugins.Community.Catalog.Official.First();
                var dialog = new CompanionConsent(item) { Owner = win };
                dialog.ContentRendered += (_, _) =>
                {
                    Check(dialog.Cancel.IsKeyboardFocused, "curated confirmation focuses Cancel");
                    Save(dialog.Surface, "package-zh");
                    dialog.DialogResult = false;
                };
                dialog.ShowDialog();
                return;
            }
            Save(win.RenderRoot, "quota-settings");
            void CancelConsent(string name)
            {
                bool focused = false, columns = false;
                win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    var prompt = Application.Current.Windows.OfType<CompanionConsent>().Single();
                    try
                    {
                        focused = prompt.Cancel.IsKeyboardFocused && prompt.Owner == win && win.ModalDimOverlay.IsVisible;
                        columns = prompt.LeftPane.ActualWidth > 100 && prompt.RightPane.ActualWidth > 100
                            && prompt.HostHeading.Text.Length > 0 && prompt.Boundary.Text.Length > 0;
                        Save(prompt.Surface, name);
                    }
                    finally { prompt.DialogResult = false; }
                });
                page.MonitorSwitch.IsChecked = true;
                Drain();
                Check(focused && columns && page.MonitorSwitch.IsChecked == false && !win.ModalDimOverlay.IsVisible
                    && !plugins.Monitor.Enabled && !plugins.Monitor.Installed, name + " cancel focus, boundary columns, no grant");
            }
            CancelConsent("consent-zh");
            Check(!page.IsToolbarPromptVisible, "Canceled consent does not show hidden-toolbar banner");
            var help = (Button)page.NotesHelp.Content;
            Check(help.ActualWidth == 28 && help.ActualHeight == 28 &&
                AutomationProperties.GetName(help).Length > 1, "Named 28 DIP target");
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(help.Tag is "Open" && !plugins.Notes.Enabled && !page.IsToolbarPromptVisible, "Help does not toggle plugin or show banner");
            Escape(win);
            Check(help.Tag is null && help.IsKeyboardFocused && !win.IsClosedForTest, "Esc dismisses help and returns focus");

            // Verify all 6 built-in plugin cards mount non-null vector schematics with live metadata (ZH)
            void CheckBuiltInSchematic(PluginSettings p, string pluginId, PluginPreviewMode expectedMode, bool expectedRamClockOnly = false)
            {
                var el = p.GetBuiltInPreviewElementForTest(pluginId);
                Check(el is not null, $"Schematic mounted on '{pluginId}' card");
                var meta = PluginPreviewSchematics.GetMetadata(el!);
                Check(meta is not null
                    && meta.PluginId == pluginId
                    && meta.Mode == expectedMode
                    && meta.RamClockOnly == expectedRamClockOnly
                    && meta.ModeBadgeText == PluginPreviewSchematics.ModePillLabel(expectedMode)
                    && meta.Caption == (Loc.Current == UiLanguage.Zh ? "灵动岛示意图" : "Island preview"),
                    $"Schematic metadata on '{pluginId}' matches {expectedMode} (ramClockOnly={expectedRamClockOnly}, lang={Loc.Current})");
            }

            CheckBuiltInSchematic(page, JapaneseStudyPlugin.Id, PluginPreviewMode.DedicatedModule);
            CheckBuiltInSchematic(page, RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, expectedRamClockOnly: true);
            CheckBuiltInSchematic(page, CodexPackage.Id, PluginPreviewMode.DedicatedModule);
            CheckBuiltInSchematic(page, SedentaryReminderPlugin.Id, PluginPreviewMode.DedicatedModule);
            CheckBuiltInSchematic(page, QuickNotesPlugin.Id, PluginPreviewMode.DedicatedModule);
            Check(!page.IsRamDedicatedRowVisibleForTest
                && page.JpDedicatedSwitch.IsChecked == true
                && page.MonitorDedicatedSwitch.IsChecked == true
                && page.SedentaryDedicatedSwitch.IsChecked == true
                && page.NotesDedicatedSwitch.IsChecked == true
                && page.NotesDedicatedLabel.Text == Loc.Plugins.DedicatedToolbarTileLabel
                && page.NotesDedicatedDesc.Text == Loc.Plugins.DedicatedToolbarTileDesc,
                "All 5 built-in dedicated toggles initialized with localized labels and RAM row hidden in Clock-only mode");

            // Focus-safe signature cache: bridge refresh with unchanged preview state must NOT replace WPF schematic element
            var cachedNotesPreview = page.GetBuiltInPreviewElementForTest(QuickNotesPlugin.Id);
            bridge.NotifyChanged();
            Drain();
            Check(ReferenceEquals(cachedNotesPreview, page.GetBuiltInPreviewElementForTest(QuickNotesPlugin.Id)),
                "Unchanged Refresh/Bridge notification keeps schematic instance without tearing down WPF tree");

            static bool HasPreviewText(DependencyObject root, string text)
            {
                if (root is TextBlock block)
                {
                    // The lyric uses individually colored runs, which can be split by formatting marks in Text.
                    var content = string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
                    if (content.Contains(text, StringComparison.Ordinal)) return true;
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                    if (HasPreviewText(VisualTreeHelper.GetChild(root, i), text)) return true;
                return false;
            }
            plugins.JapaneseStudy.SetMode(JapaneseStudyMode.Romaji);
            plugins.Sedentary.SetIntervalMinutes(37);
            Drain();
            const string original = "冬の寒さが溶けた";
            const string romaji = "Fuyu no samusa ga toketa";
            var romanPreview = page.GetBuiltInPreviewElementForTest(JapaneseStudyPlugin.Id)!;
            Check(HasPreviewText(romanPreview, original) && HasPreviewText(romanPreview, romaji),
                "Japanese preview follows the Romaji setting");
            Check(HasPreviewText(page.GetBuiltInPreviewElementForTest(SedentaryReminderPlugin.Id)!, "/ 37"),
                "Break preview follows the custom interval");
            Check(ReferenceEquals(cachedNotesPreview, page.GetBuiltInPreviewElementForTest(QuickNotesPlugin.Id)),
                "Changing a preview does not rebuild unrelated cards");
            plugins.JapaneseStudy.SetMode(JapaneseStudyMode.Furigana);
            plugins.Sedentary.SetIntervalMinutes(SedentaryReminderPlugin.DefaultIntervalMinutes);
            Drain();

            const string annotated = "冬（ふゆ）の寒（さむ）さが溶（と）けた";
            Check(JapaneseFurigana.FormatCompact(original, null, romaji, JapaneseStudyMode.Furigana).Line == annotated
                && HasPreviewText(page.GetBuiltInPreviewElementForTest(JapaneseStudyPlugin.Id)!, annotated),
                "Japanese preview matches the compact lyric, including the reading of 溶");

            // Embedded-only RAM Cleaner (default) must NOT show the standalone "plugins" toolbar banner
            page.RamSwitch.IsChecked = true;
            Drain();
            Check(plugins.RamCleaner.Enabled && !plugins.RamCleaner.ShowStandaloneCard
                && plugins.Store.Find(RamCleanerPlugin.Id) is null && !page.IsToolbarPromptVisible
                && !page.IsRamDedicatedRowVisibleForTest,
                "Enabling embedded-only RAM Cleaner does not add standalone plugin, dedicated toggle, or toolbar banner");
            CheckBuiltInSchematic(page, RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, expectedRamClockOnly: true);

            // Opting into standalone RAM card switches schematic to DedicatedModule, reveals dedicated toggle, and shows ZERO false-alarm banner
            page.RamStandaloneSwitch.IsChecked = true;
            Drain();
            Check(plugins.RamCleaner.ShowStandaloneCard && plugins.Store.Find(RamCleanerPlugin.Id) is not null
                && page.IsRamDedicatedRowVisibleForTest && page.RamDedicatedSwitch.IsChecked == true
                && !page.IsToolbarPromptVisible,
                "Opting into standalone RAM card publishes plugin with visible dedicated tile and zero false-alarm banner");
            CheckBuiltInSchematic(page, RamCleanerPlugin.Id, PluginPreviewMode.DedicatedModule, expectedRamClockOnly: false);

            // Explicitly hiding plugin:ram-cleaner DOES trigger the hidden-toolbar banner
            var ramTileId = Shima.App.ToolbarCatalog.PluginTileId(RamCleanerPlugin.Id);
            bridge.ApplyToolbarItemVisible(ramTileId, false);
            Drain();
            Check(page.IsToolbarPromptVisible,
                "Explicitly hiding enabled dedicated RAM tile triggers hidden-toolbar banner");
            bridge.ApplyToolbarItemVisible(ramTileId, true);
            Drain();
            Check(!page.IsToolbarPromptVisible,
                "Unhiding dedicated RAM tile clears hidden-toolbar banner");

            page.RamStandaloneSwitch.IsChecked = false;
            page.RamSwitch.IsChecked = false;
            Drain();
            Check(!plugins.RamCleaner.Enabled && !page.IsToolbarPromptVisible && !page.IsRamDedicatedRowVisibleForTest,
                "Disabling RAM Cleaner cleanly hides dedicated toggle and toolbar banner");
            CheckBuiltInSchematic(page, RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, expectedRamClockOnly: true);

            // Record other toolbar items and shortcuts before enabling notes
            var beforeOtherItems = bridge.ToolbarItems
                .Where(t => t.ProviderId != "plugins")
                .Select(t => (t.ProviderId, t.IsVisibleInToolbar))
                .ToArray();
            var beforePluginsHotkey = cfg.PluginsHotkey;

            page.NotesSwitch.IsChecked = true;
            Until(() => plugins.Store.Enabled.FirstOrDefault()?.Snapshot is not null, "Master switch enables local notes");
            Drain();
            var notesTileId = Shima.App.ToolbarCatalog.PluginTileId(QuickNotesPlugin.Id);
            Check(!page.IsToolbarPromptVisible
                && bridge.ToolbarItems.Single(t => t.ProviderId == notesTileId).IsVisibleInToolbar
                && !bridge.ToolbarItems.Single(t => t.ProviderId == "plugins").IsVisibleInToolbar,
                "Enabling notes in default Dedicated mode exposes dedicated tile immediately with zero false-alarm banner");
            Check(plugins.Store.RightId is null, "Right capsule stays independent when enabling plugin");

            // Toggling dedicated switch OFF switches schematic to GroupedHub and auto-unhides Plugins hub
            page.NotesDedicatedSwitch.IsChecked = false;
            Drain();
            Check(!bridge.IsPluginDedicatedInToolbar(QuickNotesPlugin.Id)
                && bridge.HasGroupedStandalonePlugins()
                && bridge.ToolbarItems.Single(t => t.ProviderId == "plugins").IsVisibleInToolbar
                && !page.IsToolbarPromptVisible,
                "Turning off dedicated toggle groups notes into Plugins hub and auto-unhides hub");
            CheckBuiltInSchematic(page, QuickNotesPlugin.Id, PluginPreviewMode.GroupedHub);

            // Explicitly hiding Plugins hub while grouped notes is enabled triggers inline banner
            bridge.ApplyToolbarItemVisible("plugins", false);
            Drain();
            Check(page.IsToolbarPromptVisible && !bridge.ToolbarItems.Single(t => t.ProviderId == "plugins").IsVisibleInToolbar,
                "Hiding Plugins hub while a grouped plugin is enabled shows inline banner");
            Save(win.RenderRoot, "plugins-toolbar-banner-zh");

            page.RightChoice.SelectedIndex = 1;
            Check(plugins.Store.RightId == QuickNotesPlugin.Id, "Settings selects right capsule");
            page.NotesManage.IsExpanded = true;
            Drain();
            Save(win.RenderRoot, "plugins-zh");

            cfg.Language = UiLanguage.En;
            Loc.SetLanguage(UiLanguage.En);
            Drain();
            page = Panel();
            CancelConsent("consent-en");
            Check(page.NotesTitle.Text.Contains("Quick Notes") && page.NotesManage.IsExpanded && page.IsToolbarPromptVisible,
                "English labels preserve drawer state and hidden-toolbar banner");
            Check(page.NotesDedicatedLabel.Text == Loc.Plugins.DedicatedToolbarTileLabel
                && page.NotesDedicatedDesc.Text == Loc.Plugins.DedicatedToolbarTileDesc
                && page.NotesDedicatedSwitch.IsChecked == false,
                "English switch re-localizes dedicated tile labels and preserves grouped toggle state");
            CheckBuiltInSchematic(page, JapaneseStudyPlugin.Id, PluginPreviewMode.DedicatedModule);
            CheckBuiltInSchematic(page, RamCleanerPlugin.Id, PluginPreviewMode.ClockEmbedded, expectedRamClockOnly: true);
            CheckBuiltInSchematic(page, CodexPackage.Id, PluginPreviewMode.DedicatedModule);
            CheckBuiltInSchematic(page, QuickNotesPlugin.Id, PluginPreviewMode.GroupedHub);
            CheckBuiltInSchematic(page, SedentaryReminderPlugin.Id, PluginPreviewMode.DedicatedModule);
            Save(win.RenderRoot, "plugins-toolbar-banner-en");

            win.Width = 640;
            win.Height = 480;
            Drain();
            win.UpdateLayout();
            Check(win.ContentScroll.ExtentWidth <= win.ContentScroll.ViewportWidth + 1 &&
                page.NotesManage.ActualWidth > 0 && win.NavAbout.ActualHeight > 0, "Small window width and controls");
            Save(win.RenderRoot, "plugins-en-small");

            // 1-click button unhides "plugins" hub for grouped notes, hides banner, and touches nothing else
            var beforeRevealOtherItems = bridge.ToolbarItems
                .Where(t => t.ProviderId != "plugins")
                .Select(t => (t.ProviderId, t.IsVisibleInToolbar))
                .ToArray();
            Check(beforeOtherItems.SequenceEqual(beforeRevealOtherItems),
                "Grouped notes leaves all core toolbar items untouched");
            page.ShowToolbarPluginsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(!page.IsToolbarPromptVisible && bridge.ToolbarItems.Single(t => t.ProviderId == "plugins").IsVisibleInToolbar,
                "One-click button reveals plugins toolbar item and hides banner");
            var afterOtherItems = bridge.ToolbarItems
                .Where(t => t.ProviderId != "plugins")
                .Select(t => (t.ProviderId, t.IsVisibleInToolbar))
                .ToArray();
            Check(beforeRevealOtherItems.SequenceEqual(afterOtherItems) && cfg.PluginsHotkey == beforePluginsHotkey &&
                plugins.Store.RightId == QuickNotesPlugin.Id,
                "Toolbar reveal preserves other items, shortcuts and right capsule");

            // Toggling dedicated switch back ON restores DedicatedModule schematic and plugin:<id> tile
            page.NotesDedicatedSwitch.IsChecked = true;
            Drain();
            Check(bridge.IsPluginDedicatedInToolbar(QuickNotesPlugin.Id)
                && !bridge.HasGroupedStandalonePlugins()
                && bridge.ToolbarItems.Single(t => t.ProviderId == notesTileId).IsVisibleInToolbar,
                "Turning dedicated toggle back ON restores dedicated notes toolbar tile");
            CheckBuiltInSchematic(page, QuickNotesPlugin.Id, PluginPreviewMode.DedicatedModule);

            // Hiding "plugins" hub when 0 plugins are grouped must NOT trigger false-alarm banner
            bridge.ApplyToolbarItemVisible("plugins", false);
            Drain();
            Check(!page.IsToolbarPromptVisible,
                "Hiding unused Plugins hub while notes is Dedicated does not show false-alarm banner");

            // Explicitly hiding dedicated notes tile DOES trigger banner; 1-click Show reveals ONLY notes tile (keeps unused hub hidden)
            bridge.ApplyToolbarItemVisible(notesTileId, false);
            Drain();
            Check(page.IsToolbarPromptVisible,
                "Explicitly hiding enabled dedicated plugin tile shows inline banner");
            page.ShowToolbarPluginsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(!page.IsToolbarPromptVisible
                && bridge.ToolbarItems.Single(t => t.ProviderId == notesTileId).IsVisibleInToolbar
                && cfg.IsToolbarItemHidden("plugins"),
                "One-click Show unhides dedicated plugin tile without needlessly unhiding unused Plugins hub");

            // Built-in plugin StorageError must surface PluginHost.HasAnyStorageError and StorageWarning banner
            page.NotesSwitch.IsChecked = false;
            Drain();
            var grantsPath = Path.Combine(root, "plugin-grants.json");
            var prevGrants = File.Exists(grantsPath) ? File.ReadAllText(grantsPath) : null;
            try
            {
                File.WriteAllText(grantsPath, "{corrupt");
                plugins.Notes.SetEnabled(true);
                Drain();
                Check(!plugins.Notes.Enabled && plugins.Notes.StorageError && plugins.HasAnyStorageError
                    && page.StorageWarning.Visibility == Visibility.Visible,
                    "Built-in plugin StorageError surfaces PluginHost.HasAnyStorageError and StorageWarning banner");
            }
            finally
            {
                if (prevGrants is not null) File.WriteAllText(grantsPath, prevGrants);
                else if (File.Exists(grantsPath)) File.Delete(grantsPath);
                plugins.Notes.SetEnabled(true);
                Drain();
            }

            // Enabling another dedicated plugin when visible suppresses banner
            plugins.Store.Upsert(new PluginView("already-visible-test", "Test", "Built-in", null, PluginFreshness.Fresh));
            Drain();
            Check(!page.IsToolbarPromptVisible, "Visible dedicated tile suppresses banner on new plugin");

            // Simultaneous hidden grouped hub + hidden dedicated tile -> 1-click Show unhides BOTH cleanly
            bridge.ApplyPluginDedicatedInToolbar("already-visible-test", false);
            bridge.ApplyToolbarItemVisible("plugins", false);
            bridge.ApplyToolbarItemVisible(notesTileId, false);
            Drain();
            Check(page.IsToolbarPromptVisible,
                "Simultaneously hiding grouped Plugins hub and dedicated tile triggers inline banner");
            page.ShowToolbarPluginsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Drain();
            Check(!page.IsToolbarPromptVisible
                && !cfg.IsToolbarItemHidden("plugins")
                && !cfg.IsToolbarItemHidden(notesTileId),
                "One-click Show unhides both hidden Plugins hub and hidden dedicated tile together");

            plugins.Store.Remove("already-visible-test");
            bridge.ApplyPluginDedicatedInToolbar("already-visible-test", true);
            bridge.ApplyToolbarItemVisible("plugins", false);
            Drain();
            win.SetValue(SettingsWindow.HighContrastModeProperty, true);
            Drain();
            help = (Button)page.NotesHelp.Content;
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(help.Tag is "Open" && win.HighContrastMode, "High contrast help branch");
            Escape(win);
            Save(win.RenderRoot, "plugins-en-contrast");
            win.SetValue(SettingsWindow.HighContrastModeProperty, false);
            page.RightChoice.IsDropDownOpen = true;
            Escape(win);
            Check(!page.RightChoice.IsDropDownOpen && !win.IsClosedForTest, "Esc closes dropdown first");
            win.SetFullScreenForTest(true, new Rect(0, 0, 810, 668));
            Escape(win);
            Check(!win.IsFullScreen && !win.IsClosedForTest, "Esc exits fullscreen next");
            page.NotesSwitch.IsChecked = false;
            Check(!plugins.Notes.Enabled && plugins.Store.RightId is null, "Master switch removes slot");
            Escape(win);
            Check(win.IsClosedForTest, "Final Esc closes settings");
        }
        finally { if (!win.IsClosedForTest) win.Close(); }

        SettingsWindow Navigate(SettingsNavigationTarget target)
        {
            SettingsWindowHost.Show(bridge, target);
            Drain();
            var window = Application.Current.Windows.OfType<SettingsWindow>().Single();
            window.UpdateLayout();
            Drain();
            return window;
        }
    }

    private static double Luminance(string rgb)
    {
        var color = (Color)ColorConverter.ConvertFromString(rgb);
        return .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
    }

    private static void CheckWeather(SettingsWindow win, string label)
    {
        var offset = win.WeatherBox.TranslatePoint(new Point(), win.ContentScroll).Y;
        Check(win.ActiveTabIndex == 1 && win.WeatherDrawer.IsExpanded && win.WeatherBox.IsKeyboardFocused &&
            offset >= -1 && offset < win.ContentScroll.ActualHeight, $"{label} (offset {offset:F1})");
    }

    private static void Escape(Window win)
    {
        win.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win)!, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Drain();
    }
}
