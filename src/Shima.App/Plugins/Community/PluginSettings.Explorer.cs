using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static Shima.Core.Loc;

namespace Shima.Plugins;

internal partial class PluginSettings
{
    private bool _working, _requested;
    private CommunityManager? Manager => _host?.Community;

    private string _installedCatalogSignature = string.Empty;

    private void InitializeExplorer()
    {
        ApplyExplorerLanguage();
        Explore.IsEnabled = Manager != null;
        Loaded += (_, _) =>
        {
            if (Manager == null) return;
            Manager.Changed += DrawCatalog;
            DrawCatalog();
            if (Explore.IsExpanded) OpenExplorer(this, new RoutedEventArgs());
        };
        Unloaded += (_, _) => { if (Manager != null) Manager.Changed -= DrawCatalog; };
    }

    private void ApplyExplorerLanguage()
    {
        Explore.Header = Pick("Explore community and developer options", "探索社区与开发者选项");
        Reload.Content = Pick("Refresh catalog", "刷新目录");
        DeveloperLink.Content = Pick("Build a plugin ↗", "开发者模板 ↗");
        DeveloperOptions.Header = Pick("Downloads and offline import", "下载与离线导入");
        PrefixHint.Text = Pick("Optional HTTPS download proxy prefix, ending in /. Applies to ZIP downloads only.",
            "自定义下载代理前缀（可选）。仅用于下载 ZIP，请填写以 / 结尾的 HTTPS 地址。");
        AutomationProperties.SetName(Prefix, PrefixHint.Text);
        ImportHint.Text = Pick("Select the matching package below. Offline ZIP files use the same checks.",
            "选择与本地 ZIP 对应的插件。离线导入也会核对清单和摘要。");
    }

    private ImageSource? TryLoadInstalledPluginIcon(string pluginId)
    {
        var view = _host?.Store.Find(pluginId);
        if (view is null || string.IsNullOrEmpty(view.PackageDirectory)) return null;
        var rawIcon = view.Snapshot?.Blocks.OfType<PluginHeader>().FirstOrDefault()?.Icon;
        if (string.IsNullOrEmpty(rawIcon) || !PluginIconLoader.IsPngPath(rawIcon)) return null;
        return PluginIconLoader.LoadPng(view.PackageDirectory, rawIcon);
    }

    private static TextBlock Label(string text, bool heading = false)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
        label.SetResourceReference(StyleProperty, heading ? "RowLabel" : "Hint");
        return label;
    }

    private static Button Command(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 5, 6, 3) };
        button.SetResourceReference(StyleProperty, "CompactPillButton");
        button.Click += (_, _) => action();
        return button;
    }

    private static Border TrustBadge(PackageInfo item)
    {
        var label = new TextBlock { Text = item.Badge, FontSize = 11, FontWeight = FontWeights.SemiBold,
            Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
                new SolidColorBrush(item.Official ? Color.FromRgb(40,88,69) : Color.FromRgb(117,67,0)) };
        return new Border { Child = label, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7,2,7,2), Margin = new Thickness(0,3,0,3),
            Background = SystemParameters.HighContrast ? SystemColors.WindowBrush :
                new SolidColorBrush(item.Official ? Color.FromRgb(226,237,230) : Color.FromRgb(255,229,175)) };
    }

    private void DrawCatalog()
    {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.InvokeAsync(DrawCatalog); return; }
        if (Manager is not { } manager) return;
        var catalog = manager.Catalog;
        string time = catalog.Verified?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";
        SafetyStatus.Text = (catalog.Current ? "" : Pick("Revocation list expired or missing. Installs and upgrades paused. ",
            "撤回清单已过期或缺失，暂停新增安装和升级。")) +
            (catalog.Offline ? Pick("Offline cache. ", "正在使用离线缓存。") : "") +
            Pick("Last verified · ", "上次核验 · ") + time +
            (catalog.TopicUnavailable ? Pick(" · Community refresh unavailable", " · 社区目录刷新失败") : "");
        DrawInstalledCards();
        DrawAvailableCatalog();
    }

    private void DrawInstalledCards(bool force = false)
    {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.InvokeAsync(() => DrawInstalledCards(force)); return; }
        if (Manager is not { } manager) return;
        var catalog = manager.Catalog;
        var installedList = manager.Installed.ToArray();
        var sig = BuildInstalledCardsSignature(manager, catalog, installedList);
        if (!force && string.Equals(sig, _installedCatalogSignature, StringComparison.Ordinal))
            return;
        _installedCatalogSignature = sig;

        ExtraInstalled.Children.Clear();
        if (manager.RevocationHit) ExtraInstalled.Children.Add(Label(Pick("Revoked packages disabled", "命中撤回清单，已停用相关插件")));
        if (manager.CleanupPending) ExtraInstalled.Children.Add(Label(Pick("Cleanup pending", "等待清理")));
        if (manager.StorageFailure) ExtraInstalled.Children.Add(Label(Pick("Check local files or permissions", "请检查本机插件文件与权限")));
        var tileLabel = Core.Loc.Plugins.DedicatedToolbarTileLabel;
        var tileDesc = Core.Loc.Plugins.DedicatedToolbarTileDesc;
        foreach (var row in installedList)
        {
            var info = row.Info;
            var block = new StackPanel();
            block.Children.Add(Label(info.Name + "  ·  " + info.Pin.Version, true));
            block.Children.Add(TrustBadge(info));
            block.Children.Add(Label(info.Pin.Repository + (manager.Running(info.Id) ?
                Pick(" · Enabled", " · 已启用") : Pick(" · Disabled", " · 已停用"))));

            var hasRightSplit = info.Contract.Slots.Contains("right_split");
            var dedicated = _bridge?.IsPluginDedicatedInToolbar(info.Id) ?? true;
            var loadedPng = TryLoadInstalledPluginIcon(info.Id);
            block.Children.Add(PluginPreviewSchematics.CreateExternalPreview(
                info.Name,
                info.Summary,
                hasRightSplit,
                dedicated ? PluginPreviewMode.DedicatedModule : PluginPreviewMode.GroupedHub,
                loadedPng));

            var dedicatedRow = new Grid { Margin = new Thickness(0, 10, 0, 2) };
            dedicatedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dedicatedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dedicatedTextStack = new StackPanel
            {
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var dedicatedTitle = new TextBlock { Text = tileLabel, TextWrapping = TextWrapping.Wrap };
            dedicatedTitle.SetResourceReference(StyleProperty, "RowLabel");
            var dedicatedSubtitle = new TextBlock
            {
                Text = tileDesc,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            };
            dedicatedSubtitle.SetResourceReference(StyleProperty, "Hint");
            dedicatedTextStack.Children.Add(dedicatedTitle);
            dedicatedTextStack.Children.Add(dedicatedSubtitle);
            dedicatedRow.Children.Add(dedicatedTextStack);

            var dedicatedSwitch = new CheckBox
            {
                IsChecked = dedicated,
                IsEnabled = _bridge is not null && !_working,
                VerticalAlignment = VerticalAlignment.Center,
            };
            dedicatedSwitch.SetResourceReference(StyleProperty, "CompactSwitch");
            AutomationProperties.SetName(dedicatedSwitch, $"{info.Name} · {tileLabel}");
            AutomationProperties.SetHelpText(dedicatedSwitch, tileDesc);
            var capturedId = info.Id;
            void OnDedicatedToggled(object sender, RoutedEventArgs args)
            {
                if (_sync || _bridge is null) return;
                var wantDedicated = ((CheckBox)sender).IsChecked == true;
                _bridge.ApplyPluginDedicatedInToolbar(capturedId, wantDedicated);
                UpdateToolbarBanner();
                DrawInstalledCards();
            }
            dedicatedSwitch.Checked += OnDedicatedToggled;
            dedicatedSwitch.Unchecked += OnDedicatedToggled;
            Grid.SetColumn(dedicatedSwitch, 1);
            dedicatedRow.Children.Add(dedicatedSwitch);
            block.Children.Add(dedicatedRow);

            var controls = new WrapPanel { IsEnabled = !_working };
            if (manager.Running(info.Id))
                controls.Children.Add(Command(Pick("Disable", "停用"), () => RunExplorer(() => manager.Remove(info.Id, false))));
            else if (!catalog.Revoked(row.Pin.Sha256))
                controls.Children.Add(Command(Pick("Enable", "启用"), () => EnableInstalled(row)));
            controls.Children.Add(Command(Pick("Uninstall", "卸载"), () => RunExplorer(() => manager.Remove(info.Id, true))));
            block.Children.Add(controls);
            var card = new Border { Child = block, Margin = new Thickness(0, 10, 0, 0) };
            card.SetResourceReference(StyleProperty, "Card");
            ExtraInstalled.Children.Add(card);
        }
    }

    private string BuildInstalledCardsSignature(CommunityManager manager, PluginCatalog catalog, InstalledPlugin[] installed)
    {
        var sb = new System.Text.StringBuilder(installed.Length * 48 + 32);
        sb.Append(Core.Loc.Current)
          .Append('|').Append(SystemParameters.HighContrast ? '1' : '0')
          .Append('|').Append(_working ? '1' : '0')
          .Append('|').Append(manager.RevocationHit ? '1' : '0')
          .Append(manager.CleanupPending ? '1' : '0')
          .Append(manager.StorageFailure ? '1' : '0');
        for (var i = 0; i < installed.Length; i++)
        {
            var row = installed[i];
            var info = row.Info;
            var view = _host?.Store.Find(info.Id);
            var rawIcon = view?.Snapshot?.Blocks.OfType<PluginHeader>().FirstOrDefault()?.Icon ?? string.Empty;
            sb.Append('#')
              .Append(info.Id).Append(':')
              .Append(info.Pin.Version).Append(':')
              .Append(manager.Running(info.Id) ? '1' : '0').Append(':')
              .Append(catalog.Revoked(row.Pin.Sha256) ? '1' : '0').Append(':')
              .Append((_bridge?.IsPluginDedicatedInToolbar(info.Id) ?? true) ? '1' : '0').Append(':')
              .Append(view?.PackageDirectory ?? string.Empty).Append(':')
              .Append(rawIcon);
        }
        return sb.ToString();
    }

    private void DrawAvailableCatalog()
    {
        if (Manager is not { } manager) return;
        var catalog = manager.Catalog;
        Available.Children.Clear();
        ImportOptions.Children.Clear();
        if (!Explore.IsExpanded) return;
        foreach (var item in catalog.Official.Concat(catalog.Community))
        {
            var box = new StackPanel { Margin = new Thickness(0,14,0,6) };
            box.Children.Add(TrustBadge(item));
            box.Children.Add(Label(item.Name + "   " + item.Pin.Version, true));
            box.Children.Add(Label(item.Summary));
            var hasRightSplit = item.Contract.Slots.Contains("right_split");
            box.Children.Add(PluginPreviewSchematics.CreateExternalPreview(
                item.Name,
                item.Summary,
                hasRightSplit,
                PluginPreviewMode.DedicatedModule));
            var controls = new WrapPanel();
            var pin = item.Pin;
            controls.Children.Add(Command(pin.Repository + " ↗", () => Browse("https://github.com/" + pin.Repository)));
            if (catalog.Eligible(item))
            {
                var installed = manager.Installed.Any(x => x.Info.Id == item.Id);
                controls.Children.Add(Command(installed ? Pick("Update / reselect", "更新或重新选择") : Pick("Install", "安装"),
                    () => InstallFrom(item, false)));
                ImportOptions.Children.Add(Command(item.Name + " · ZIP", () => InstallFrom(item, true)));
            }
            if (pin.Paused) box.Children.Add(Label(Pick("Changed release · Distribution suspended", "同版本换包，已暂停分发")));
            else if (!pin.Locked) box.Children.Add(Label(Pick("No verified digest · Source only", "缺少可核对的摘要，仅展示来源")));
            else if (!item.Official && item.Map == null)
                box.Children.Add(Label(Pick("Information only · Execution unavailable", "仅展示来源，未开放运行")));
            box.Children.Add(controls);
            Available.Children.Add(box);
        }
        Available.IsEnabled = ImportOptions.IsEnabled = Reload.IsEnabled = !_working;
    }

    private void Browse(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (PluginCatalog.Expected(e)) { ExplorerFeedback.Text = Pick("Cannot open browser", "无法打开浏览器"); }
    }
    private void DeveloperSite(object sender, RoutedEventArgs e) => Browse("https://github.com/Miruku-H/shima-plugin-template");
    private void OpenExplorer(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (_requested)
        {
            DrawAvailableCatalog();
            return;
        }
        _requested = true;
        RunExplorer(() => Manager!.Catalog.Refresh());
    }
    private void RefreshCatalog(object sender, RoutedEventArgs e) => RunExplorer(() => Manager!.Catalog.Refresh(force: true));

    private async void RunExplorer(Func<Task> work)
    {
        if (!Dispatcher.CheckAccess() || SynchronizationContext.Current is not System.Windows.Threading.DispatcherSynchronizationContext)
        {
            _ = Dispatcher.InvokeAsync(() => RunExplorer(work));
            return;
        }
        if (_working || Manager == null) return;
        _working = true;
        ExplorerFeedback.Text = Pick("Checking…", "正在核验…");
        DrawCatalog();
        try { await work(); ExplorerFeedback.Text = ""; }
        catch (Exception e) when (PluginCatalog.Expected(e))
        {
            ExplorerFeedback.Text = Pick("Could not complete. Check the source, locked version, file and permissions.",
                "操作未完成。请核对来源、锁定版本、文件和访问权限。");
        }
        finally { _working = false; DrawCatalog(); }
    }

    private void EnableInstalled(InstalledPlugin row) => RunExplorer(async () =>
    {
        if (Window.GetWindow(this) is not Settings.SettingsWindow owner) return;
        owner.ModalDimOverlay.Visibility = Visibility.Visible;
        try { if (new CompanionConsent(row.Info, true, row.SourceFile) { Owner = owner }.ShowDialog() != true) return; }
        finally { owner.ModalDimOverlay.Visibility = Visibility.Collapsed; }
        if (IsLoaded)
        {
            await Manager!.Enable(row);
            if (Manager.Running(row.Info.Id))
                OnPluginActivated();
        }
    });

    private void InstallFrom(PackageInfo info, bool offline) => RunExplorer(async () =>
    {
        if (!Manager!.Catalog.Eligible(info) || Window.GetWindow(this) is not Settings.SettingsWindow owner) return;
        static string? PickFile(Window owner, string ext)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = ext + "|*." + ext, CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        }
        owner.ModalDimOverlay.Visibility = Visibility.Visible;
        try { if (new CompanionConsent(info) { Owner = owner }.ShowDialog() != true) return; }
        finally { owner.ModalDimOverlay.Visibility = Visibility.Collapsed; }
        var source = info.Entry == null ? PickFile(owner, "json") : null;
        if (info.Entry == null && source == null) return;
        byte[] bytes;
        if (offline)
        {
            var path = PickFile(owner, "zip");
            if (path == null) return;
            bytes = await Task.Run(() => SafePluginArchiveExtractor.SmallFile(path, info.Pin.ByteSize));
        }
        else bytes = await PluginCatalog.Package(info, Prefix.Text.Trim());
        if (IsLoaded)
        {
            await Manager.Install(info, bytes, source);
            if (Manager.Running(info.Id))
                OnPluginActivated();
        }
    });
}
