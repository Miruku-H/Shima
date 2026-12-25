using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using Shima.Providers;

namespace Shima;

public partial class App
{
    // One list controls the island, settings (including preview bridges), and shareable IDs.
    internal static class ToolbarCatalog
    {
        internal const string PluginTilePrefix = "plugin:";

        internal sealed record DedicatedPluginDescriptor(
            string PluginId,
            string Label,
            string Glyph,
            bool PreferPeek,
            string? IconPath = null,
            string? PackageDirectory = null);

        private sealed record Entry(string Id, string Glyph, Func<AppConfig, Func<string, bool>, bool> Enabled,
            Func<string> Title, Func<App, IslandWindow, Func<IslandActivity?>?> Build,
            Func<IslandWindow, Action>? Panel = null);

        private static readonly Entry[] Items =
        [
            new(MediaProviderId, "\uE8D6", (c, _) => c.MediaEnabled,
                () => Loc.Island.ViewNowPlaying, (_, _) => () => null),
            new("weather", "\uE753", (c, _) => c.WeatherEnabled,
                () => Loc.Island.ViewRain, (app, _) => app._weather is { } w ? w.Peek : null),
            new("clock", "\uE823", (_, _) => true, () => Loc.Island.ViewClock, (_, _) => () => null),
            new("power", "\uE83E", (_, enabled) => enabled("power"),
                () => Loc.Island.ViewBattery, (app, _) => app._power is { } p ? p.BuildPeek : null),
            new(AgyQuotaProvider.ProviderKey, "\uE9D9", (_, enabled) => enabled(AgyQuotaProvider.ProviderKey),
                () => Loc.Island.ViewAgyQuota, (app, _) => app._agyQuota is { } a ? a.BuildPeek : null),
            new("shelf:clipboard", "\uE8C8", (c, enabled) => c.ShelfEnabled && enabled("clipboard"),
                () => Loc.Island.ViewClipboard, (_, _) => () => null, w => () => w.OpenShelf(ShelfMode.Clipboard)),
            new("shelf:files", "\uE8B7", (c, _) => c.ShelfEnabled,
                () => Loc.Island.ViewFiles, (_, _) => () => null, w => () => w.OpenShelf(ShelfMode.Files)),
            new("plugins", "\uE74C", (_, enabled) => enabled("plugins"), () => Loc.ToolbarItemLabel("plugins"),
                (_, _) => () => null),
        ];

        private static readonly string[] CanonicalBuiltInPluginOrder =
        [
            CodexPackage.Id,
            QuotaSample.Id,
            JapaneseStudyPlugin.Id,
            RamCleanerPlugin.Id,
            SedentaryReminderPlugin.Id,
            QuickNotesPlugin.Id,
        ];

        internal static readonly HashSet<string> BuiltInShareablePluginIds = new(CanonicalBuiltInPluginOrder, StringComparer.Ordinal);

        internal static readonly IReadOnlyList<string> Ids = Array.AsReadOnly(Items.Select(item => item.Id).ToArray());
        private static readonly Dictionary<string, Entry> ById = Items.ToDictionary(item => item.Id);

        internal static string PluginTileId(string pluginId) => PluginTilePrefix + pluginId;

        internal static bool TryExtractPluginId(string? viewId, out string pluginId)
        {
            if (!string.IsNullOrEmpty(viewId)
                && viewId.StartsWith(PluginTilePrefix, StringComparison.Ordinal)
                && viewId.Length > PluginTilePrefix.Length)
            {
                pluginId = viewId[PluginTilePrefix.Length..];
                return true;
            }

            pluginId = string.Empty;
            return false;
        }

        internal static bool IsShareableToolbarId(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (ById.ContainsKey(id)) return true;
            return TryExtractPluginId(id, out var pluginId) && BuiltInShareablePluginIds.Contains(pluginId);
        }

        /// <summary>
        /// Distinct Segoe Fluent Icons glyph per built-in plugin with zero collision against
        /// the 8 core toolbar glyphs or each other.
        /// </summary>
        internal static string BuiltInPluginGlyph(string pluginId) => pluginId switch
        {
            CodexPackage.Id => "\uE943",           // Code </>
            QuotaSample.Id => "\uE890",            // View / Eye
            JapaneseStudyPlugin.Id => "\uE736",    // Book
            RamCleanerPlugin.Id => "\uE945",       // LightningBolt
            SedentaryReminderPlugin.Id => "\uE916",// Stopwatch
            QuickNotesPlugin.Id => "\uE762",       // CheckboxComposite
            _ => "\uE7C3",                         // Page fallback for community plugins
        };

        /// <summary>
        /// Codex family enters compact peek first (matching AGY Quota ergonomics);
        /// interactive utility &amp; community plugins open their expanded card directly.
        /// </summary>
        internal static bool BuiltInPluginPreferPeek(string pluginId) => pluginId switch
        {
            CodexPackage.Id or QuotaSample.Id => true,
            _ => false,
        };

        internal static DedicatedPluginDescriptor DescribePlugin(PluginView view)
        {
            var tileId = PluginTileId(view.Id);
            var label = BuiltInShareablePluginIds.Contains(view.Id)
                ? Loc.ToolbarItemLabel(tileId)
                : (string.IsNullOrWhiteSpace(view.Name) ? view.Id : view.Name);
            var header = view.Snapshot?.Blocks.OfType<PluginHeader>().FirstOrDefault();
            var rawIcon = header?.Icon;
            var iconPath = rawIcon is not null && PluginIconLoader.IsPngPath(rawIcon) ? rawIcon : null;
            return new DedicatedPluginDescriptor(
                PluginId: view.Id,
                Label: label,
                Glyph: BuiltInPluginGlyph(view.Id),
                PreferPeek: BuiltInPluginPreferPeek(view.Id),
                IconPath: iconPath,
                PackageDirectory: view.PackageDirectory);
        }

        /// <summary>
        /// Builds dedicated plugin descriptors in a deterministic canonical order independent of
        /// <see cref="PluginStateStore.Select"/> recency reordering.
        /// </summary>
        internal static IReadOnlyList<DedicatedPluginDescriptor> BuildDedicatedDescriptors(
            AppConfig config,
            PluginStateStore? store)
        {
            if (store is null || store.Enabled.Count == 0)
                return [];

            var byId = new Dictionary<string, PluginView>(store.Enabled.Count, StringComparer.Ordinal);
            foreach (var view in store.Enabled)
            {
                if (config.IsPluginDedicatedInToolbar(view.Id))
                    byId.TryAdd(view.Id, view);
            }

            if (byId.Count == 0)
                return [];

            var result = new List<DedicatedPluginDescriptor>(byId.Count);
            foreach (var builtInId in CanonicalBuiltInPluginOrder)
            {
                if (byId.Remove(builtInId, out var view))
                    result.Add(DescribePlugin(view));
            }

            if (byId.Count > 0)
            {
                var externals = byId.Values.OrderBy(v => v.Id, StringComparer.Ordinal);
                foreach (var view in externals)
                    result.Add(DescribePlugin(view));
            }

            return result;
        }

        internal static IslandView CreateDedicatedView(DedicatedPluginDescriptor plugin)
        {
            var tileId = PluginTileId(plugin.PluginId);
            var label = BuiltInShareablePluginIds.Contains(plugin.PluginId)
                ? Loc.ToolbarItemLabel(tileId)
                : (string.IsNullOrWhiteSpace(plugin.Label) ? plugin.PluginId : plugin.Label);
            var glyph = string.IsNullOrEmpty(plugin.Glyph)
                ? BuiltInPluginGlyph(plugin.PluginId)
                : plugin.Glyph;
            return new IslandView(
                Glyph: glyph,
                Label: label,
                ProviderId: tileId,
                Build: () => null,
                Activate: null,
                PreferPeek: plugin.PreferPeek,
                IconPath: plugin.IconPath,
                PackageDirectory: plugin.PackageDirectory);
        }

        internal static string LocalizedTitle(IslandView view)
        {
            if (ById.TryGetValue(view.ProviderId, out var item))
                return item.Title();
            if (TryExtractPluginId(view.ProviderId, out var pluginId) && BuiltInShareablePluginIds.Contains(pluginId))
                return Loc.ToolbarItemLabel(view.ProviderId);
            return !string.IsNullOrWhiteSpace(view.Label)
                ? view.Label
                : Loc.ToolbarItemLabel(view.ProviderId);
        }

        internal static IReadOnlyList<string> Visible(
            AppConfig config,
            Func<string, bool> enabled,
            IReadOnlyList<DedicatedPluginDescriptor>? dedicatedPlugins = null)
        {
            var candidates = new List<string>(Items.Length + (dedicatedPlugins?.Count ?? 0));
            foreach (var item in Items)
            {
                if (item.Enabled(config, enabled))
                    candidates.Add(item.Id);
            }

            if (dedicatedPlugins is { Count: > 0 })
            {
                var seen = new HashSet<string>(candidates, StringComparer.Ordinal);
                foreach (var plugin in dedicatedPlugins)
                {
                    if (string.IsNullOrWhiteSpace(plugin.PluginId)) continue;
                    var tileId = PluginTileId(plugin.PluginId);
                    if (seen.Add(tileId))
                        candidates.Add(tileId);
                }
            }

            return config.ApplyToolbarPreferences(candidates);
        }

        internal static IReadOnlyList<ToolbarItemOption> Options(
            AppConfig config,
            Func<string, bool> enabled,
            IReadOnlyList<DedicatedPluginDescriptor>? dedicatedPlugins = null)
        {
            var allIds = new List<string>(Ids.Count + (dedicatedPlugins?.Count ?? 0));
            allIds.AddRange(Ids);

            Dictionary<string, DedicatedPluginDescriptor>? byTileId = null;
            if (dedicatedPlugins is { Count: > 0 })
            {
                byTileId = new Dictionary<string, DedicatedPluginDescriptor>(dedicatedPlugins.Count, StringComparer.Ordinal);
                foreach (var plugin in dedicatedPlugins)
                {
                    if (string.IsNullOrWhiteSpace(plugin.PluginId)) continue;
                    var tileId = PluginTileId(plugin.PluginId);
                    if (byTileId.TryAdd(tileId, plugin))
                        allIds.Add(tileId);
                }
            }

            var ordered = config.ApplyToolbarPreferences(allIds, includeHidden: true);
            var options = new List<ToolbarItemOption>(ordered.Count);
            foreach (var id in ordered)
            {
                if (ById.TryGetValue(id, out var core))
                {
                    options.Add(new ToolbarItemOption(
                        id,
                        Loc.ToolbarItemLabel(id),
                        core.Glyph,
                        core.Enabled(config, enabled),
                        !config.IsToolbarItemHidden(id)));
                }
                else if (byTileId is not null && byTileId.TryGetValue(id, out var plugin))
                {
                    var label = BuiltInShareablePluginIds.Contains(plugin.PluginId)
                        ? Loc.ToolbarItemLabel(id)
                        : (string.IsNullOrWhiteSpace(plugin.Label) ? plugin.PluginId : plugin.Label);
                    var glyph = string.IsNullOrEmpty(plugin.Glyph)
                        ? BuiltInPluginGlyph(plugin.PluginId)
                        : plugin.Glyph;
                    options.Add(new ToolbarItemOption(
                        id,
                        label,
                        glyph,
                        IsModuleEnabled: true,
                        IsVisibleInToolbar: !config.IsToolbarItemHidden(id),
                        IsPluginModule: true,
                        IconPath: plugin.IconPath,
                        PackageDirectory: plugin.PackageDirectory));
                }
            }

            return options;
        }

        internal static IReadOnlyList<IslandView> Views(
            App app,
            IslandWindow island,
            IReadOnlyList<string> ids,
            IReadOnlyList<DedicatedPluginDescriptor>? dedicatedPlugins = null)
        {
            Dictionary<string, DedicatedPluginDescriptor>? byTileId = null;
            if (dedicatedPlugins is { Count: > 0 })
            {
                byTileId = new Dictionary<string, DedicatedPluginDescriptor>(dedicatedPlugins.Count, StringComparer.Ordinal);
                foreach (var plugin in dedicatedPlugins)
                {
                    if (!string.IsNullOrWhiteSpace(plugin.PluginId))
                        byTileId.TryAdd(PluginTileId(plugin.PluginId), plugin);
                }
            }

            var views = new List<IslandView>(ids.Count);
            foreach (var id in ids)
            {
                if (ById.TryGetValue(id, out var item))
                {
                    if (item.Build(app, island) is { } build)
                        views.Add(new IslandView(item.Glyph, item.Title(), id, build, item.Panel?.Invoke(island)));
                }
                else if (byTileId is not null && byTileId.TryGetValue(id, out var plugin))
                {
                    views.Add(CreateDedicatedView(plugin));
                }
            }
            return views;
        }
    }
}
