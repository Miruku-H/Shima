using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Providers;
using static Shima.Core.Loc;

namespace Shima.Settings
{
    public partial class SettingsWindow
    {
        private void MountPluginSettings()
        {
            var previous = PluginSettingsHost.Children.OfType<Plugins.PluginSettings>().FirstOrDefault();
            PluginSettingsHost.Children.Clear();
            var help = CreateHelpButton(Pick("About the Codex sample", "了解 Codex 额度样例"),
                Pick("This sample reads one local file. It never runs a separate program or accesses your Codex account. Show Plugins under Features → Right-click toolbar layout to open the card from the island.",
                    "样例只读取一个本机文件，不启动其他程序，也不访问你的 Codex 账户。在「功能 → 右键工具栏布局」中打开「插件」，即可从岛上查看卡片。"));
            var liveHelp = CreateHelpButton(Pick("About Codex quota monitor", "了解 Codex 额度监控"),
                Pick("Uses the local Codex client every five minutes. A reminder appears when remaining quota drops to 15%. Show Plugins under Features → Right-click toolbar layout.",
                    "通过本机 Codex 客户端每 5 分钟读取一次，剩余额度降至 15% 时提醒。在「功能 → 右键工具栏布局」打开「插件」后，可从岛上查看卡片。"));
            var jpHelp = CreateHelpButton(Pick("About Japanese Furigana", "了解日语初学者注音"),
                Pick("Applies only to Japanese songs. Uses the song's romaji track to align and annotate kanji as 漢字（かな） on the compact pill and in the expanded study card. Chinese and English songs are never modified.",
                    "仅对日语歌曲生效。利用歌曲自带的罗马音轨自动对齐汉字并标注为「漢字（かな）」，同时支持收起态微胶囊歌词与展开态插件伴学卡。中文和英文歌曲不受影响。"));
            var ramHelp = CreateHelpButton(Pick("About memory cleaner", "了解内存清理插件"),
                Pick("Trims inactive background app working sets using Windows APIs with zero UAC elevation. Automatically skips Shima and core system processes. Lives directly inside the expanded Clock capsule by default without taking up a standalone plugin slot.",
                    "无需管理员权限即可整理后台应用工作集，自动跳过 Shima 与系统核心进程（如 dwm）。开启后默认仅内嵌在展开态时钟胶囊内，不额外占用独立插件卡片位。"));
            var sedentaryHelp = CreateHelpButton(Pick("About break reminder", "了解久坐提醒"),
                Pick("Estimates continuous desk time from system input idle time and screen locks without recording keystrokes, camera, or network activity. Reminders pause during fullscreen.",
                    "仅根据系统键鼠空闲时长与锁屏状态统计连续使用时间，不记录按键内容、不碰摄像头也不联网；全屏游戏或演示期间自动延后提醒。"));
            var notesHelp = CreateHelpButton(Pick("About todos & quick notes", "了解待办与速记"),
                Pick("Stores lightweight todos and quick sticky notes locally using Windows DPAPI encryption. Never uploaded or included in shared settings exports.",
                    "在灵动岛上随手记录待办事项与便签速记，正文经 Windows DPAPI 加密存在本机，绝不上传云端，也不会随分享配置导出。"));
            var panel = new Plugins.PluginSettings(_bridge, help, liveHelp, jpHelp, ramHelp, sedentaryHelp, notesHelp, ConfirmCompanion,
                previous?.ToolbarPromptActive == true);
            panel.Manage.IsExpanded = previous?.Manage.IsExpanded == true;
            panel.MonitorManage.IsExpanded = previous?.MonitorManage.IsExpanded == true;
            panel.JpManage.IsExpanded = previous?.JpManage.IsExpanded == true;
            panel.RamManage.IsExpanded = previous?.RamManage.IsExpanded == true;
            panel.SedentaryManage.IsExpanded = previous?.SedentaryManage.IsExpanded == true;
            panel.NotesManage.IsExpanded = previous?.NotesManage.IsExpanded == true;
            panel.Explore.IsExpanded = previous?.Explore.IsExpanded == true;
            panel.DeveloperOptions.IsExpanded = previous?.DeveloperOptions.IsExpanded == true;
            PluginSettingsHost.Children.Add(panel);
        }

        private bool ConfirmCompanion()
        {
            if (_isClosed) return false;
            ModalDimOverlay.Visibility = Visibility.Visible;
            try { return new Plugins.CompanionConsent { Owner = this }.ShowDialog() == true; }
            finally { if (!_isClosed) ModalDimOverlay.Visibility = Visibility.Collapsed; }
        }
    }
}

namespace Shima.Plugins
{
    internal partial class PluginSettings : UserControl
    {
        private sealed record CodexAliasRowRefs(
            string Key,
            int Index,
            Border ChipCard,
            Border ActiveDot,
            TextBlock PrefixLabel,
            Border ActiveBadgeBorder,
            TextBlock ActiveBadgeText,
            TextBox Box,
            TextBlock Placeholder,
            Button RemoveBtn,
            TextBlock SummaryText);

        private static readonly Brush CodexPrefixBrush = FrozenBrush(0xFF, 0x3E, 0x3D, 0x39);
        private static readonly Brush CodexActivePrefixBrush = FrozenBrush(0xFF, 0x14, 0x14, 0x13);
        private static readonly Brush CodexPlaceholderBrush = FrozenBrush(0xFF, 0x69, 0x67, 0x5F);
        private static readonly Brush CodexCardBgBrush = FrozenBrush(0xFF, 0xF3, 0xF0, 0xE6);
        private static readonly Brush CodexCardBorderBrush = FrozenBrush(0xFF, 0xE2, 0xDF, 0xD2);
        private static readonly Brush CodexActiveCardBgBrush = FrozenBrush(0xFF, 0xF7, 0xF9, 0xF4);
        private static readonly Brush CodexActiveCardBorderBrush = FrozenBrush(0xFF, 0xC4, 0xDE, 0xCB);
        private static readonly Brush CodexActiveDotBrush = FrozenBrush(0xFF, 0x1F, 0x9D, 0x4D);
        private static readonly Brush CodexActiveBadgeBgBrush = FrozenBrush(0x1E, 0x1F, 0x9D, 0x4D);
        private static readonly Brush CodexActiveBadgeFgBrush = FrozenBrush(0xFF, 0x16, 0x61, 0x34);
        private static readonly Brush CodexSummaryBrush = FrozenBrush(0xFF, 0x69, 0x67, 0x5F);

        private static Brush FrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private readonly record struct PreviewRenderKey(
            UiLanguage Language,
            bool HighContrast,
            PluginPreviewMode Mode,
            bool RamClockOnly);

        private readonly SettingsBridge? _bridge;
        private readonly PluginHost? _host;
        private bool _sync;
        private bool _syncingCodexAliases;
        private bool _subscribed;
        private bool _toolbarPromptActive;
        private bool _armedClearAllNotes;
        private HashSet<string> _knownEnabledIds = new(StringComparer.Ordinal);
        private string?[] _rightIds = [];
        private readonly Func<bool> _confirm;
        private readonly Dictionary<string, PreviewRenderKey> _builtInPreviewKeys = new(StringComparer.Ordinal);
        private readonly List<CodexAliasRowRefs> _codexAliasInputs = [];
        private readonly List<Button> _codexRestoreSingleButtons = [];
        private string _codexAccountsSignature = string.Empty;
        private string _codexHiddenChipsSignature = string.Empty;
        private bool _codexAccountsRebuildDeferred;
        private int _codexTelemetryRefreshQueued;

        internal bool ToolbarPromptActive => _toolbarPromptActive;
        internal bool IsToolbarPromptVisible => ToolbarHiddenBanner.Visibility == Visibility.Visible;
        internal bool IsRamDedicatedRowVisibleForTest => RamDedicatedRow.Visibility == Visibility.Visible;
        internal bool IsCodexAccountsRebuildDeferredForTest => _codexAccountsRebuildDeferred;
        internal bool IsCodexEmptyHintVisibleForTest => CodexAccountsEmptyHintPanel.Visibility == Visibility.Visible;
        internal bool IsCodexHiddenRestoreRowVisibleForTest => CodexHiddenRestoreRow.Visibility == Visibility.Visible;
        internal string CodexAccountsTitleForTest => CodexAccountsTitleText.Text;
        internal string CodexHiddenSummaryForTest => CodexHiddenSummaryText.Text;
        internal Button CodexRestoreAllButtonForTest => CodexRestoreHiddenButton;
        internal IReadOnlyList<Button> GetCodexRestoreSingleButtonsForTest() => _codexRestoreSingleButtons;
        internal void SyncCodexAccountsForTest() => SyncCodexAccounts();

        internal FrameworkElement? GetBuiltInPreviewElementForTest(string pluginId) => pluginId switch
        {
            JapaneseStudyPlugin.Id => JpPreviewHost.Content as FrameworkElement,
            RamCleanerPlugin.Id => RamPreviewHost.Content as FrameworkElement,
            CodexPackage.Id => MonitorPreviewHost.Content as FrameworkElement,
            QuotaSample.Id => SamplePreviewHost.Content as FrameworkElement,
            SedentaryReminderPlugin.Id => SedentaryPreviewHost.Content as FrameworkElement,
            QuickNotesPlugin.Id => NotesPreviewHost.Content as FrameworkElement,
            _ => null,
        };

        internal CheckBox? GetBuiltInDedicatedSwitchForTest(string pluginId) => pluginId switch
        {
            JapaneseStudyPlugin.Id => JpDedicatedSwitch,
            RamCleanerPlugin.Id => RamDedicatedSwitch,
            CodexPackage.Id => MonitorDedicatedSwitch,
            QuotaSample.Id => SampleDedicatedSwitch,
            SedentaryReminderPlugin.Id => SedentaryDedicatedSwitch,
            QuickNotesPlugin.Id => NotesDedicatedSwitch,
            _ => null,
        };

        internal IReadOnlyList<TextBox> GetCodexAliasBoxesForTest()
        {
            var list = new TextBox[_codexAliasInputs.Count];
            for (var i = 0; i < _codexAliasInputs.Count; i++)
                list[i] = _codexAliasInputs[i].Box;
            return list;
        }

        internal IReadOnlyList<Button> GetCodexRemoveButtonsForTest()
        {
            var list = new Button[_codexAliasInputs.Count];
            for (var i = 0; i < _codexAliasInputs.Count; i++)
                list[i] = _codexAliasInputs[i].RemoveBtn;
            return list;
        }

        internal IReadOnlyList<TextBlock> GetCodexSummaryTextsForTest()
        {
            var list = new TextBlock[_codexAliasInputs.Count];
            for (var i = 0; i < _codexAliasInputs.Count; i++)
                list[i] = _codexAliasInputs[i].SummaryText;
            return list;
        }

        internal IReadOnlyList<Border> GetCodexActiveDotsForTest()
        {
            var list = new Border[_codexAliasInputs.Count];
            for (var i = 0; i < _codexAliasInputs.Count; i++)
                list[i] = _codexAliasInputs[i].ActiveDot;
            return list;
        }

        internal IReadOnlyList<Border> GetCodexActiveBadgesForTest()
        {
            var list = new Border[_codexAliasInputs.Count];
            for (var i = 0; i < _codexAliasInputs.Count; i++)
                list[i] = _codexAliasInputs[i].ActiveBadgeBorder;
            return list;
        }

        public PluginSettings(SettingsBridge? bridge, Button help, Button liveHelp, Button jpHelp, Button ramHelp, Button sedentaryHelp, Button notesHelp, Func<bool> confirm, bool preserveToolbarPrompt = false)
        {
            InitializeComponent();
            _bridge = bridge;
            _host = bridge?.Plugins;
            _confirm = confirm;
            InitializeExplorer();
            JpHelp.Content = jpHelp;
            RamHelp.Content = ramHelp;
            MonitorHelp.Content = liveHelp;
            SedentaryHelp.Content = sedentaryHelp;
            NotesHelp.Content = notesHelp;
            HelpHost.Content = help;

            if (SystemParameters.HighContrast)
            {
                ToolbarHiddenBanner.Background = ToolbarBannerIcon.Background = SystemColors.WindowBrush;
                ToolbarHiddenBanner.BorderBrush = SystemColors.WindowTextBrush;
                ((TextBlock)ToolbarBannerIcon.Child).Foreground = SystemColors.WindowTextBrush;
                JpBadge.Background = JpIcon.Background = SystemColors.WindowBrush;
                JpBadgeText.Foreground = ((TextBlock)JpIcon.Child).Foreground = SystemColors.WindowTextBrush;
                RamBadge.Background = RamIcon.Background = SystemColors.WindowBrush;
                RamBadgeText.Foreground = ((TextBlock)RamIcon.Child).Foreground = SystemColors.WindowTextBrush;
                Trust.Background = MonitorIcon.Background = SystemColors.WindowBrush;
                TrustLabel.Foreground = ((TextBlock)MonitorIcon.Child).Foreground = SystemColors.WindowTextBrush;
                Badge.Background = Icon.Background = SystemColors.WindowBrush;
                BadgeText.Foreground = ((TextBlock)Icon.Child).Foreground = SystemColors.WindowTextBrush;
                SedentaryBadge.Background = SedentaryIcon.Background = SystemColors.WindowBrush;
                SedentaryBadgeText.Foreground = ((TextBlock)SedentaryIcon.Child).Foreground = SystemColors.WindowTextBrush;
                NotesBadge.Background = NotesIcon.Background = SystemColors.WindowBrush;
                NotesBadgeText.Foreground = ((TextBlock)NotesIcon.Child).Foreground = SystemColors.WindowTextBrush;
                CodexAccountsTitleText.Foreground = SystemColors.WindowTextBrush;
                CodexAccountsHintText.Foreground = SystemColors.WindowTextBrush;
                CodexAccountsEmptyHintPanel.Background = SystemColors.WindowBrush;
                CodexAccountsEmptyHintPanel.BorderBrush = SystemColors.WindowTextBrush;
                CodexAccountsEmptyHintText.Foreground = SystemColors.WindowTextBrush;
                CodexHiddenSummaryText.Foreground = SystemColors.WindowTextBrush;
            }
            foreach (var minutes in SedentaryReminderPlugin.IntervalChoices)
            {
                var button = new Button
                {
                    Margin = new Thickness(0, 0, 6, 6),
                    Tag = minutes,
                };
                button.SetResourceReference(StyleProperty, "CompactPillButton");
                button.Click += (_, _) => _host?.Sedentary.SetIntervalMinutes(minutes);
                SedentaryIntervals.Children.Add(button);
            }
            foreach (var minutes in SedentaryReminderPlugin.BreakResetChoices)
            {
                var button = new Button
                {
                    Margin = new Thickness(0, 0, 6, 6),
                    Tag = minutes,
                };
                button.SetResourceReference(StyleProperty, "CompactPillButton");
                button.Click += (_, _) => _host?.Sedentary.SetBreakResetMinutes(minutes);
                SedentaryBreaks.Children.Add(button);
            }
            foreach (var jpMode in Enum.GetValues<JapaneseStudyMode>())
            {
                var button = new Button { Margin = new Thickness(0, 0, 6, 6), Tag = jpMode };
                button.SetResourceReference(StyleProperty, "CompactPillButton");
                button.Click += (_, _) => _host?.JapaneseStudy.SetMode(jpMode);
                JpModes.Children.Add(button);
            }
            foreach (var mode in Enum.GetValues<SampleMode>())
            {
                var button = new Button { Margin = new Thickness(0, 0, 6, 6), Tag = mode };
                button.SetResourceReference(StyleProperty, "CompactPillButton");
                button.Click += (_, _) => _host?.ShowSample(mode);
                Samples.Children.Add(button);
            }
            _knownEnabledIds = CaptureEnabledPluginIds();
            _ = preserveToolbarPrompt;
            ApplyLanguage();
            Loaded += (_, _) =>
            {
                if (_subscribed) return;
                _subscribed = true;
                if (_host is not null)
                {
                    _host.Updated += Refresh;
                    _host.Store.Changed += OnStoreChanged;
                    _host.CodexTelemetryChanged += OnCodexTelemetryChanged;
                    if (_host.RamCleaner.Enabled) _host.RamCleaner.RefreshSnapshot();
                }
                if (_bridge is not null)
                    _bridge.Changed += OnBridgeChanged;
                Refresh();
            };
            Unloaded += (_, _) =>
            {
                CommitFocusedCodexAliasBox();
                DetachHostSubscriptions();
            };
            Refresh();
        }

        internal void ApplyLanguage()
        {
            ShowToolbarPluginsButton.Content = Pick(
                "Show in right-click toolbar",
                "在右键工具栏显示");
            AutomationProperties.SetName(ShowToolbarPluginsButton, ShowToolbarPluginsButton.Content.ToString()!);

            JpTitle.Text = JapaneseStudyPlugin.Name;
            JpBadgeText.Text = JapaneseStudyPlugin.Badge;
            JpHint.Text = Pick("Annotate Japanese lyrics with furigana or romaji on the island and in a study card.",
                "为日语歌曲歌词标注假名括号或罗马音，支持收起态微胶囊与展开态伴学卡。");
            JpManage.Header = Pick("Manage", "管理");
            JpOrigin.Text = Pick("Source · Shima built-in study plugin", "来源 · Shima 内置伴学插件") + "  " + JapaneseStudyPlugin.Version;
            AutomationProperties.SetName(JpSwitch, JapaneseStudyPlugin.Name);

            RamTitle.Text = RamCleanerPlugin.Name;
            RamBadgeText.Text = Pick("Built-in · Clock card", "内置 · 时钟内嵌");
            RamHint.Text = Pick("One-click background memory trim inside the expanded Clock capsule, with zero UAC. Does not add a standalone plugin module unless enabled below.",
                "展开时钟胶囊后即可一键整理后台内存，无需管理员权限；默认仅内嵌在时钟内，不占用独立插件模块。");
            RamManage.Header = Pick("Manage", "管理");
            RamStandaloneLabel.Text = Pick("Also show as standalone plugin card", "同时作为独立插件卡片显示");
            CleanRamNow.Content = Pick("Clean memory now", "立即清理内存");
            AutomationProperties.SetName(RamSwitch, RamCleanerPlugin.Name);
            AutomationProperties.SetName(RamStandaloneSwitch, RamStandaloneLabel.Text);

            MonitorTitle.Text = CodexMonitor.Name;
            TrustLabel.Text = CodexMonitor.Attribution;
            MonitorHint.Text = Pick("Show ChatGPT Codex quota and reset times from the local Codex client.",
                "通过本机 Codex 客户端查看 ChatGPT Codex 剩余额度和重置时间。");
            MonitorManage.Header = Pick("Manage", "管理");
            MonitorOrigin.Text = Pick("Publisher · Shima", "发布者 · Shima") + "  " + CodexPackage.Version;
            RefreshMonitor.Content = Pick("Refresh", "立即刷新");
            RemoveMonitor.Content = Pick("Uninstall", "卸载");
            AutomationProperties.SetName(MonitorSwitch, CodexMonitor.Name);
            CodexAccountsHintText.Text = Pick(
                "Local aliases · max 6 chars · never shows email",
                "本地短别名 · 最多 6 字 · 绝不展示邮箱");
            CodexAccountsEmptyHintText.Text = Pick(
                "Accounts appear automatically once Codex quota syncs — switch accounts anytime to manage aliases and visibility here.",
                "同步 Codex 额度后会自动列出已识别的账号；切换账号后可在此自定义短别名与管理显示。");
            CodexRestoreHiddenButton.Content = Pick("Restore all", "全部恢复");
            AutomationProperties.SetName(
                CodexRestoreHiddenButton,
                Pick("Restore all hidden Codex accounts", "恢复全部已隐藏的 Codex 账号"));

            RightLabel.Text = Pick("Right capsule", "右侧微胶囊");
            RightHint.Text = Pick("Choose one plugin. Alerts and lyrics take priority.", "可常驻一个插件。系统提醒和歌词出现时会暂时让位。");
            AutomationProperties.SetName(RightChoice, RightLabel.Text);
            InstalledLabel.Text = Pick("Installed", "已安装");
            SampleTitle.Text = QuotaSample.Name;
            AutomationProperties.SetName(EnabledSwitch, SampleTitle.Text);
            BadgeText.Text = Pick("Built-in · Read only", "内置 · 只读");
            Summary.Text = Pick("Preview how quota windows and stale data look on the island.", "用虚构数据预览额度进度条和过期状态，无需登录。");
            Manage.Header = Pick("Manage", "管理");
            Origin.Text = Pick("Source · Shima offline sample", "来源 · Shima 内置离线样例") + "  1.0.0";
            StorageWarning.Text = Pick("Local storage unavailable. Check file permissions before retrying.", "无法访问本机样例文件，请检查文件权限后重试。");

            SedentaryTitle.Text = SedentaryReminderPlugin.Name;
            SedentaryBadgeText.Text = SedentaryReminderPlugin.Attribution;
            SedentaryHint.Text = Pick("Gentle reminder after continuous desktop use. Resets automatically when you step away or lock.",
                "连续使用电脑满设定时长后温和提醒休息，离开键鼠或锁屏几分钟会自动清零。");
            SedentaryManage.Header = Pick("Manage", "管理");
            SedentaryIntervalLabel.Text = Pick("Reminder interval", "提醒间隔");
            SedentaryCustomLabel.Text = Pick("Custom", "自定义");
            SedentaryCustomUnit.Text = Pick($"min ({SedentaryReminderPlugin.MinIntervalMinutes}–{SedentaryReminderPlugin.MaxIntervalMinutes})",
                $"分钟（{SedentaryReminderPlugin.MinIntervalMinutes}–{SedentaryReminderPlugin.MaxIntervalMinutes}）");
            SedentaryCustomApplyButton.Content = Pick("Apply", "应用");
            AutomationProperties.SetName(SedentaryCustomMinutesBox, Pick("Custom reminder interval in minutes", "自定义提醒间隔分钟数"));
            SedentaryBreakLabel.Text = Pick("Auto-reset when away for", "离开多久自动清零");
            SedentaryResetButton.Content = Pick("Reset timer now", "立即重置计时");
            AutomationProperties.SetName(SedentarySwitch, SedentaryReminderPlugin.Name);

            NotesTitle.Text = QuickNotesPlugin.Name;
            NotesBadgeText.Text = QuickNotesPlugin.Attribution;
            NotesHint.Text = Pick("Keep quick todos and sticky notes on the island. Encrypted locally on this PC.",
                "在灵动岛上随手记待办和便签，支持勾选完成、置顶与剪贴板一键速记，正文仅加密保存在本机。");
            NotesManage.Header = Pick("Manage", "管理");
            NotesQuickAddLabel.Text = Pick("Quick add", "快速记一条");
            NotesAddTodoButton.Content = Pick("Add todo", "添加待办");
            NotesAddNoteButton.Content = Pick("Add note", "添加便签");
            NotesClearDoneButton.Content = Pick("Clear done", "清理已完成");
            NotesClearAllButton.Content = Pick("Clear all", "清空全部");
            AutomationProperties.SetName(NotesSwitch, QuickNotesPlugin.Name);
            AutomationProperties.SetName(NotesQuickInput, NotesQuickAddLabel.Text);

            var tileLabel = Loc.Plugins.DedicatedToolbarTileLabel;
            var tileDesc = Loc.Plugins.DedicatedToolbarTileDesc;
            ApplyDedicatedRowLocalization(JpDedicatedLabel, JpDedicatedDesc, JpDedicatedSwitch, JapaneseStudyPlugin.Name, tileLabel, tileDesc);
            ApplyDedicatedRowLocalization(RamDedicatedLabel, RamDedicatedDesc, RamDedicatedSwitch, RamCleanerPlugin.Name, tileLabel, tileDesc);
            ApplyDedicatedRowLocalization(MonitorDedicatedLabel, MonitorDedicatedDesc, MonitorDedicatedSwitch, CodexMonitor.Name, tileLabel, tileDesc);
            ApplyDedicatedRowLocalization(SampleDedicatedLabel, SampleDedicatedDesc, SampleDedicatedSwitch, QuotaSample.Name, tileLabel, tileDesc);
            ApplyDedicatedRowLocalization(SedentaryDedicatedLabel, SedentaryDedicatedDesc, SedentaryDedicatedSwitch, SedentaryReminderPlugin.Name, tileLabel, tileDesc);
            ApplyDedicatedRowLocalization(NotesDedicatedLabel, NotesDedicatedDesc, NotesDedicatedSwitch, QuickNotesPlugin.Name, tileLabel, tileDesc);

            foreach (var btn in SedentaryIntervals.Children.OfType<Button>())
            {
                if (btn.Tag is int minutes)
                    btn.Content = Pick($"{minutes} min", $"{minutes} 分钟");
            }
            foreach (var btn in SedentaryBreaks.Children.OfType<Button>())
            {
                if (btn.Tag is int minutes)
                    btn.Content = Pick($"{minutes} min", $"{minutes} 分钟");
            }
            foreach (var btn in JpModes.Children.OfType<Button>())
            {
                if (btn.Tag is JapaneseStudyMode jpMode)
                {
                    var label = JpModeName(jpMode);
                    btn.Content = label;
                    AutomationProperties.SetName(btn, label);
                }
            }
            foreach (var btn in Samples.Children.OfType<Button>())
            {
                if (btn.Tag is SampleMode mode)
                {
                    var label = ModeName(mode);
                    btn.Content = label;
                    AutomationProperties.SetName(btn, Pick("Load ", "载入") + label);
                }
            }

            ApplyExplorerLanguage();
            SyncBuiltInPreviews();
            UpdateToolbarBanner();
            if (IsLoaded && Manager is not null)
                DrawCatalog();
        }

        private static void ApplyDedicatedRowLocalization(
            TextBlock label,
            TextBlock desc,
            CheckBox toggle,
            string pluginName,
            string tileLabel,
            string tileDesc)
        {
            label.Text = tileLabel;
            desc.Text = tileDesc;
            AutomationProperties.SetName(toggle, $"{pluginName} · {tileLabel}");
            AutomationProperties.SetHelpText(toggle, tileDesc);
        }

        private void DetachHostSubscriptions()
        {
            if (!_subscribed) return;
            _subscribed = false;
            Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 0);
            if (_host is not null)
            {
                _host.Updated -= Refresh;
                _host.Store.Changed -= OnStoreChanged;
                _host.CodexTelemetryChanged -= OnCodexTelemetryChanged;
            }
            if (_bridge is not null)
                _bridge.Changed -= OnBridgeChanged;
        }

        private void OnCodexTelemetryChanged()
        {
            if (_host is null || !_subscribed) return;
            if (Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 1) != 0)
                return;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 0);
                if (_host is null || !_subscribed) return;
                SyncCodexAccounts();
            });
        }

        private HashSet<string> CaptureEnabledPluginIds()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (_host is null) return ids;
            foreach (var item in _host.Store.Enabled)
                ids.Add(item.Id);
            if (_host.Monitor.Enabled)
                ids.Add(CodexPackage.Id);
            if (_host.JapaneseStudy.Enabled)
                ids.Add(JapaneseStudyPlugin.Id);
            if (_host.RamCleaner is { Enabled: true, ShowStandaloneCard: true })
                ids.Add(RamCleanerPlugin.Id);
            if (_host.Sedentary.Enabled)
                ids.Add(SedentaryReminderPlugin.Id);
            if (_host.Notes.Enabled)
                ids.Add(QuickNotesPlugin.Id);
            if (_host.Enabled)
                ids.Add(QuotaSample.Id);
            return ids;
        }

        private bool ShouldShowHiddenToolbarBanner(out bool hiddenGroupedHub, out List<string> hiddenDedicatedTileIds)
        {
            hiddenGroupedHub = false;
            hiddenDedicatedTileIds = [];
            if (_bridge is null || _host is null) return false;

            if (_bridge.HasGroupedStandalonePlugins() && _bridge.Config.IsToolbarItemHidden("plugins"))
                hiddenGroupedHub = true;

            var enabled = _host.Store.Enabled;
            for (var i = 0; i < enabled.Count; i++)
            {
                var id = enabled[i].Id;
                if (!_bridge.IsPluginDedicatedInToolbar(id)) continue;
                var tileId = App.ToolbarCatalog.PluginTileId(id);
                if (_bridge.Config.IsToolbarItemHidden(tileId))
                    hiddenDedicatedTileIds.Add(tileId);
            }

            return hiddenGroupedHub || hiddenDedicatedTileIds.Count > 0;
        }

        private void ApplyToolbarBannerCopy(bool hiddenGroupedHub, int hiddenDedicatedCount)
        {
            if (hiddenGroupedHub && hiddenDedicatedCount > 0)
            {
                ToolbarBannerTitle.Text = Pick(
                    "Some enabled plugin tiles are hidden in the right-click toolbar",
                    "右键工具栏里有已启用插件的格子处于隐藏状态");
                ToolbarBannerHint.Text = Pick(
                    "Show them to open your plugins directly from the island. Right capsule stays independent.",
                    "显示后，右键灵动岛即可直接打开对应插件或「插件」合集（与下方「右侧微胶囊」互不影响）。");
            }
            else if (hiddenDedicatedCount > 0)
            {
                ToolbarBannerTitle.Text = Pick(
                    "Enabled plugin tile is hidden in the right-click toolbar",
                    "已启用插件的独立格子在右键工具栏中处于隐藏状态");
                ToolbarBannerHint.Text = Pick(
                    "Show hidden plugin tiles below the island to open them directly. Right capsule stays independent.",
                    "显示后，右键灵动岛即可直接点击专属格子打开插件（与下方「右侧微胶囊」互不影响）。");
            }
            else
            {
                ToolbarBannerTitle.Text = Pick(
                    "Plugins icon is hidden in the right-click toolbar",
                    "右键工具栏里的「插件」入口目前隐藏");
                ToolbarBannerHint.Text = Pick(
                    "Show it to open grouped plugins from the island. Right capsule stays independent.",
                    "显示后，右键灵动岛即可查看归入合集的插件缩小态与卡片（与下方「右侧微胶囊」互不影响）。");
            }
        }

        private void OnStoreChanged(string id)
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.InvokeAsync(() => OnStoreChanged(id)); return; }
            CheckActivationAndSyncToolbarPrompt();
            if (Manager is { } manager && manager.Installed.Any(x => string.Equals(x.Info.Id, id, StringComparison.Ordinal)))
                DrawInstalledCards();
        }

        private void OnBridgeChanged()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.InvokeAsync(OnBridgeChanged); return; }
            SyncBuiltInDedicatedSwitches();
            SyncBuiltInPreviews();
            UpdateToolbarBanner();
            if (Manager is { } manager && manager.Installed.Any())
                DrawInstalledCards();
        }

        private void CheckActivationAndSyncToolbarPrompt()
        {
            var current = CaptureEnabledPluginIds();
            var newlyEnabled = false;
            foreach (var id in current)
            {
                if (!_knownEnabledIds.Contains(id))
                    newlyEnabled = true;
            }
            _knownEnabledIds = current;
            UpdateToolbarBanner(bringIntoViewIfNewlyVisible: newlyEnabled);
        }

        internal void OnPluginActivated()
        {
            _knownEnabledIds = CaptureEnabledPluginIds();
            UpdateToolbarBanner(bringIntoViewIfNewlyVisible: true);
        }

        private void UpdateToolbarBanner(bool bringIntoViewIfNewlyVisible = false)
        {
            var show = ShouldShowHiddenToolbarBanner(out var hiddenGroupedHub, out var hiddenDedicatedTileIds);
            var wasVisible = ToolbarHiddenBanner.Visibility == Visibility.Visible;
            _toolbarPromptActive = show;
            if (show)
                ApplyToolbarBannerCopy(hiddenGroupedHub, hiddenDedicatedTileIds.Count);
            ToolbarHiddenBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && !wasVisible && bringIntoViewIfNewlyVisible && IsLoaded)
                ToolbarHiddenBanner.BringIntoView();
        }

        private void ShowPluginsInToolbar(object sender, RoutedEventArgs e)
        {
            if (_bridge is null) return;
            ShouldShowHiddenToolbarBanner(out var hiddenGroupedHub, out var hiddenDedicatedTileIds);
            if (hiddenGroupedHub)
                _bridge.ApplyToolbarItemVisible("plugins", true);
            for (var i = 0; i < hiddenDedicatedTileIds.Count; i++)
                _bridge.ApplyToolbarItemVisible(hiddenDedicatedTileIds[i], true);
            UpdateToolbarBanner();
        }

        private void SyncBuiltInDedicatedSwitches()
        {
            var prevSync = _sync;
            _sync = true;
            try
            {
                var canEdit = _bridge is not null;
                bool Dedicated(string id) => _bridge?.IsPluginDedicatedInToolbar(id) ?? true;

                JpDedicatedSwitch.IsEnabled = canEdit;
                JpDedicatedSwitch.IsChecked = Dedicated(JapaneseStudyPlugin.Id);

                var ramStandalone = _host?.RamCleaner.ShowStandaloneCard == true;
                RamDedicatedRow.Visibility = ramStandalone ? Visibility.Visible : Visibility.Collapsed;
                RamDedicatedSwitch.IsEnabled = canEdit;
                RamDedicatedSwitch.IsChecked = Dedicated(RamCleanerPlugin.Id);

                MonitorDedicatedSwitch.IsEnabled = canEdit;
                MonitorDedicatedSwitch.IsChecked = Dedicated(CodexPackage.Id);

                SampleDedicatedSwitch.IsEnabled = canEdit;
                SampleDedicatedSwitch.IsChecked = Dedicated(QuotaSample.Id);

                SedentaryDedicatedSwitch.IsEnabled = canEdit;
                SedentaryDedicatedSwitch.IsChecked = Dedicated(SedentaryReminderPlugin.Id);

                NotesDedicatedSwitch.IsEnabled = canEdit;
                NotesDedicatedSwitch.IsChecked = Dedicated(QuickNotesPlugin.Id);
            }
            finally
            {
                _sync = prevSync;
            }
        }

        private void SyncBuiltInPreviews()
        {
            var lang = Loc.Current;
            var hc = SystemParameters.HighContrast;
            var ramClockOnly = _host?.RamCleaner.ShowStandaloneCard != true;

            UpdateBuiltInPreview(JpPreviewHost, JapaneseStudyPlugin.Id, lang, hc, ramClockOnly: false);
            UpdateBuiltInPreview(RamPreviewHost, RamCleanerPlugin.Id, lang, hc, ramClockOnly: ramClockOnly);
            UpdateBuiltInPreview(MonitorPreviewHost, CodexPackage.Id, lang, hc, ramClockOnly: false);
            UpdateBuiltInPreview(SamplePreviewHost, QuotaSample.Id, lang, hc, ramClockOnly: false);
            UpdateBuiltInPreview(SedentaryPreviewHost, SedentaryReminderPlugin.Id, lang, hc, ramClockOnly: false);
            UpdateBuiltInPreview(NotesPreviewHost, QuickNotesPlugin.Id, lang, hc, ramClockOnly: false);
        }

        private void UpdateBuiltInPreview(
            ContentPresenter host,
            string pluginId,
            UiLanguage lang,
            bool highContrast,
            bool ramClockOnly)
        {
            var mode = ramClockOnly
                ? PluginPreviewMode.ClockEmbedded
                : ((_bridge?.IsPluginDedicatedInToolbar(pluginId) ?? true)
                    ? PluginPreviewMode.DedicatedModule
                    : PluginPreviewMode.GroupedHub);
            var key = new PreviewRenderKey(lang, highContrast, mode, ramClockOnly);
            if (host.Content is FrameworkElement &&
                _builtInPreviewKeys.TryGetValue(pluginId, out var prev) &&
                prev == key)
            {
                return;
            }

            _builtInPreviewKeys[pluginId] = key;
            host.Content = PluginPreviewSchematics.CreateBuiltInPreview(pluginId, mode, ramClockOnly);
        }

        private void ToggleBuiltInDedicated(string pluginId, CheckBox toggle)
        {
            if (_sync || _bridge is null) return;
            _bridge.ApplyPluginDedicatedInToolbar(pluginId, toggle.IsChecked == true);
            SyncBuiltInDedicatedSwitches();
            SyncBuiltInPreviews();
            UpdateToolbarBanner();
        }

        private void ToggleJpDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(JapaneseStudyPlugin.Id, JpDedicatedSwitch);

        private void ToggleRamDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(RamCleanerPlugin.Id, RamDedicatedSwitch);

        private void ToggleMonitorDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(CodexPackage.Id, MonitorDedicatedSwitch);

        private void ToggleSampleDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(QuotaSample.Id, SampleDedicatedSwitch);

        private void ToggleSedentaryDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(SedentaryReminderPlugin.Id, SedentaryDedicatedSwitch);

        private void ToggleNotesDedicated(object sender, RoutedEventArgs e) =>
            ToggleBuiltInDedicated(QuickNotesPlugin.Id, NotesDedicatedSwitch);

        private static string JpModeName(JapaneseStudyMode mode) => mode switch
        {
            JapaneseStudyMode.Romaji => Pick("Romaji", "罗马音"),
            _ => Pick("Furigana 漢字（かな）", "假名括号 漢字（かな）"),
        };

        private static string ModeName(SampleMode mode) => mode switch
        {
            SampleMode.Single => Pick("One window", "单窗口"),
            SampleMode.Dual => Pick("Two windows", "双窗口"),
            SampleMode.Missing => Pick("Missing", "缺失值"),
            _ => Pick("Stale", "过期")
        };

        private void Refresh()
        {
            _sync = true;
            try
            {
                var jp = _host?.JapaneseStudy;
                var jpEnabled = jp?.Enabled == true;
                JpSwitch.IsEnabled = jp != null;
                JpSwitch.IsChecked = jpEnabled;
                JpModes.IsEnabled = jp != null;
                JpState.Text = jpEnabled
                    ? Pick("Enabled · Active on Japanese tracks", "已启用 · 仅对日语歌曲生效")
                    : Pick("Disabled", "已停用");
                JpModeLabel.Text = Pick("Display mode · ", "显示模式 · ") + JpModeName(jp?.Mode ?? JapaneseStudyMode.Furigana);
                foreach (var child in JpModes.Children.OfType<Button>())
                {
                    var selected = child.Tag is JapaneseStudyMode m && m == (jp?.Mode ?? JapaneseStudyMode.Furigana);
                    child.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                }
                var ram = _host?.RamCleaner;
                RamSwitch.IsEnabled = ram != null;
                RamSwitch.IsChecked = ram?.Enabled == true;
                RamStandaloneSwitch.IsEnabled = ram?.Enabled == true;
                RamStandaloneSwitch.IsChecked = ram?.ShowStandaloneCard ?? false;
                CleanRamNow.IsEnabled = ram is { Enabled: true, IsCleaning: false };
                CleanRamNow.Content = ram?.IsCleaning == true
                    ? Pick("Cleaning…", "正在清理…")
                    : Pick("Clean memory now", "立即清理内存");
                if (ram is { Enabled: true, CurrentMemory: { TotalBytes: > 0 } mem })
                {
                    var used = WindowsMemoryCleanerBackend.FormatGigabytes(mem.UsedBytes);
                    var total = WindowsMemoryCleanerBackend.FormatGigabytes(mem.TotalBytes);
                    RamStatus.Text = Pick($"Current RAM · {used} / {total} ({mem.EffectiveLoadPercent}%)",
                        $"当前内存 · {used} / {total}（{mem.EffectiveLoadPercent}%）");
                    RamStatus.Visibility = Visibility.Visible;
                }
                else
                {
                    RamStatus.Text = "";
                    RamStatus.Visibility = Visibility.Collapsed;
                }
                if (ram?.LastClean is { } last)
                {
                    var freed = WindowsMemoryCleanerBackend.FormatFreed(last.FreedBytes);
                    var at = last.CompletedAt.ToLocalTime().ToString("MM-dd HH:mm:ss");
                    RamLastClean.Text = freed is not null
                        ? Pick($"Last clean · {at} · Freed {freed} ({last.TrimmedProcesses} apps)",
                            $"上次清理 · {at} · 释放 {freed}（已整理 {last.TrimmedProcesses} 个进程）")
                        : Pick($"Last clean · {at} · Trimmed {last.TrimmedProcesses} apps",
                            $"上次清理 · {at} · 已整理 {last.TrimmedProcesses} 个进程");
                }
                else
                {
                    RamLastClean.Text = Pick("Last clean · —", "上次清理 · —");
                }
                var monitor = _host?.Monitor;
                MonitorSwitch.IsEnabled = monitor != null;
                MonitorSwitch.IsChecked = monitor?.Enabled == true;
                MonitorStatus.Text = monitor?.Status ?? "";
                MonitorStatus.Visibility = MonitorStatus.Text == Pick("Disabled", "已停用") ? Visibility.Collapsed : Visibility.Visible;
                MonitorTime.Text = Pick("Last success · ", "上次成功 · ") +
                    (monitor?.LastSuccess?.ToLocalTime().ToString("MM-dd HH:mm:ss") ?? "—");
                RefreshMonitor.IsEnabled = monitor?.Enabled == true;
                RemoveMonitor.IsEnabled = monitor?.Installed == true;
                SyncCodexAccounts();
                var store = _host?.Store;
                var view = store?.Find(QuotaSample.Id);
                var enabled = view is not null;
                var choices = store?.Enabled ?? [];
                var ids = choices.Select(x => x.Id).Prepend(null).ToArray();
                if (!_rightIds.SequenceEqual(ids))
                {
                    _rightIds = ids;
                    RightChoice.ItemsSource = choices.Select(x => x.Name).Prepend(Pick("None", "无")).ToArray();
                }
                RightChoice.SelectedIndex = Array.IndexOf(_rightIds, store?.RightId);
                RightChoice.IsEnabled = choices.Count > 0;
                EnabledSwitch.IsEnabled = _host is not null;
                EnabledSwitch.IsChecked = enabled;
                Samples.IsEnabled = enabled;
                StorageWarning.Visibility = _host?.StorageError == true ? Visibility.Visible : Visibility.Collapsed;
                State.Text = view switch
                {
                    null => Pick("Disabled", "已停用"),
                    { Freshness: PluginFreshness.Fresh } => Pick("Snapshot available", "快照有效"),
                    { Freshness: PluginFreshness.Stale } => Pick("Stale · Right capsule hidden", "快照已过期，已撤下微胶囊"),
                    { LastObservedAt: null } => Pick("Waiting for a valid snapshot", "等待有效快照"),
                    _ => Pick("Expired · Values cleared", "快照已失效，已清除数值")
                };
                UpdatedAt.Text = Pick("Last updated · ", "上次更新 · ") +
                    (view?.LastObservedAt?.ToLocalTime().ToString("MM-dd HH:mm:ss") ?? "—");
                ModeLabel.Text = enabled ? Pick("Sample · ", "切换样例 · ") + ModeName(_host!.Mode)
                    : Pick("Enable to try a sample", "启用后可切换样例");
                var sedentary = _host?.Sedentary;
                SedentarySwitch.IsEnabled = sedentary is not null;
                SedentarySwitch.IsChecked = sedentary?.Enabled == true;
                SedentaryStatus.Text = sedentary?.FormatSettingsStatus() ?? "";
                SedentaryStatus.Visibility = sedentary?.Enabled == true ? Visibility.Visible : Visibility.Collapsed;
                SedentaryResetButton.IsEnabled = sedentary?.Enabled == true;
                SedentaryIntervalLabel.Text = sedentary is not null
                    ? Pick($"Reminder interval · {sedentary.IntervalMinutes} min", $"提醒间隔 · 当前 {sedentary.IntervalMinutes} 分钟")
                    : Pick("Reminder interval", "提醒间隔");
                if (sedentary is not null && !SedentaryCustomMinutesBox.IsKeyboardFocusWithin)
                    SedentaryCustomMinutesBox.Text = sedentary.IntervalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
                SedentaryCustomMinutesBox.IsEnabled = sedentary is not null;
                SedentaryCustomApplyButton.IsEnabled = sedentary is not null;
                foreach (var btn in SedentaryIntervals.Children.OfType<Button>())
                {
                    var selected = sedentary is not null && btn.Tag is int m && m == sedentary.IntervalMinutes;
                    btn.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                    btn.Opacity = selected ? 1.0 : 0.72;
                }
                foreach (var btn in SedentaryBreaks.Children.OfType<Button>())
                {
                    var selected = sedentary is not null && btn.Tag is int m && m == sedentary.BreakResetMinutes;
                    btn.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                    btn.Opacity = selected ? 1.0 : 0.72;
                }

                var notes = _host?.Notes;
                NotesSwitch.IsEnabled = notes is not null;
                NotesSwitch.IsChecked = notes?.Enabled == true;
                NotesSummary.Text = notes?.FormatSettingsSummary() ?? "";
                NotesSummary.Visibility = notes is { Enabled: true } || notes is { Items.Count: > 0 }
                    ? Visibility.Visible : Visibility.Collapsed;
                NotesClearDoneButton.IsEnabled = notes is { CompletedTodoCount: > 0 };
                NotesClearAllButton.IsEnabled = notes is { Items.Count: > 0 };
                if (notes is null || notes.Items.Count == 0)
                {
                    _armedClearAllNotes = false;
                    NotesClearAllButton.Content = Pick("Clear all", "清空全部");
                }
                SyncBuiltInDedicatedSwitches();
                SyncBuiltInPreviews();
                CheckActivationAndSyncToolbarPrompt();
            }
            finally { _sync = false; }
        }

        private void ToggleJp(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantEnable = JpSwitch.IsChecked == true;
            var wasEnabled = _host.JapaneseStudy.Enabled;
            _host.JapaneseStudy.SetEnabled(wantEnable);
            if (wantEnable && !wasEnabled && _host.JapaneseStudy.Enabled)
                OnPluginActivated();
        }

        private void ToggleRam(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantEnable = RamSwitch.IsChecked == true;
            var wasEnabled = _host.RamCleaner.Enabled;
            _host.RamCleaner.SetEnabled(wantEnable);
            if (wantEnable && !wasEnabled && _host.RamCleaner is { Enabled: true, ShowStandaloneCard: true })
                OnPluginActivated();
        }

        private void ToggleRamStandalone(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantShow = RamStandaloneSwitch.IsChecked == true;
            var wasShown = _host.RamCleaner.ShowStandaloneCard;
            _host.RamCleaner.SetShowStandaloneCard(wantShow);
            if (wantShow && !wasShown && _host.RamCleaner is { Enabled: true, ShowStandaloneCard: true })
                OnPluginActivated();
        }

        private void RunRamClean(object sender, RoutedEventArgs e) => _host?.RamCleaner.TryStartClean();

        private void SedentaryCustomKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            CommitSedentaryCustomInterval();
        }

        private void ApplySedentaryCustomInterval(object sender, RoutedEventArgs e) => CommitSedentaryCustomInterval();

        private void CommitSedentaryCustomInterval()
        {
            if (_host is null) return;
            if (!SedentaryReminderPlugin.TryParseCustomInterval(SedentaryCustomMinutesBox.Text, out var minutes))
            {
                SedentaryCustomFeedback.Text = Pick(
                    $"Enter a whole number between {SedentaryReminderPlugin.MinIntervalMinutes} and {SedentaryReminderPlugin.MaxIntervalMinutes} min.",
                    $"请输入 {SedentaryReminderPlugin.MinIntervalMinutes}–{SedentaryReminderPlugin.MaxIntervalMinutes} 之间的整数分钟。");
                SedentaryCustomFeedback.Visibility = Visibility.Visible;
                return;
            }

            _host.Sedentary.SetIntervalMinutes(minutes);
            SedentaryCustomFeedback.Text = Pick(
                $"Reminder interval set to {minutes} min.",
                $"提醒间隔已设为 {minutes} 分钟。");
            SedentaryCustomFeedback.Visibility = Visibility.Visible;
        }

        private void ToggleSedentary(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantEnable = SedentarySwitch.IsChecked == true;
            var wasEnabled = _host.Sedentary.Enabled;
            _host.Sedentary.SetEnabled(wantEnable);
            if (wantEnable && !wasEnabled && _host.Sedentary.Enabled)
                OnPluginActivated();
        }

        private void ResetSedentary(object sender, RoutedEventArgs e) => _host?.Sedentary.ResetNow();

        private void ToggleNotes(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantEnable = NotesSwitch.IsChecked == true;
            var wasEnabled = _host.Notes.Enabled;
            _host.Notes.SetEnabled(wantEnable);
            if (wantEnable && !wasEnabled && _host.Notes.Enabled)
                OnPluginActivated();
        }

        private void NotesInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            AddFromSettings(QuickNoteKind.Todo);
        }

        private void AddTodoFromSettings(object sender, RoutedEventArgs e) => AddFromSettings(QuickNoteKind.Todo);
        private void AddNoteFromSettings(object sender, RoutedEventArgs e) => AddFromSettings(QuickNoteKind.Note);

        private void AddFromSettings(QuickNoteKind kind)
        {
            if (_host is null) return;
            _armedClearAllNotes = false;
            NotesClearAllButton.Content = Pick("Clear all", "清空全部");
            if (_host.Notes.TryAdd(kind, NotesQuickInput.Text, out var err))
            {
                NotesQuickInput.Text = "";
                ShowNotesFeedback(kind == QuickNoteKind.Todo
                    ? Pick("Todo saved.", "已添加待办。")
                    : Pick("Note saved.", "已保存便签。"));
            }
            else if (err is not null)
            {
                ShowNotesFeedback(err);
            }
        }

        private void ClearDoneNotes(object sender, RoutedEventArgs e)
        {
            if (_host is null) return;
            _armedClearAllNotes = false;
            NotesClearAllButton.Content = Pick("Clear all", "清空全部");
            var removed = _host.Notes.ClearCompleted();
            if (removed > 0)
                ShowNotesFeedback(Pick($"Cleared {removed} completed.", $"已清理 {removed} 条已完成待办。"));
        }

        private void ClearAllNotes(object sender, RoutedEventArgs e)
        {
            if (_host is null || _host.Notes.Items.Count == 0) return;
            if (!_armedClearAllNotes)
            {
                _armedClearAllNotes = true;
                NotesClearAllButton.Content = Pick("Confirm clear", "再次点击确认清空");
                ShowNotesFeedback(Pick("Click once more to clear all todos and notes.", "再点一次即可清空全部待办与便签。"));
                return;
            }
            _armedClearAllNotes = false;
            NotesClearAllButton.Content = Pick("Clear all", "清空全部");
            var removed = _host.Notes.ClearAll();
            ShowNotesFeedback(Pick($"Cleared {removed} items.", $"已清空全部 {removed} 条记录。"));
        }

        private void ShowNotesFeedback(string message)
        {
            NotesFeedback.Text = message;
            NotesFeedback.Visibility = Visibility.Visible;
        }
        private void ToggleMonitor(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            if (MonitorSwitch.IsChecked == true)
            {
                var wasEnabled = _host.Monitor.Enabled;
                if (_confirm()) _host.Monitor.Start(confirmed: true);
                Refresh();
                if (!wasEnabled && _host.Monitor.Enabled)
                    OnPluginActivated();
            }
            else _host.Monitor.Disable();
        }

        private void RequestRefresh(object sender, RoutedEventArgs e) => _host?.Monitor.Retry();
        private void Uninstall(object sender, RoutedEventArgs e) => _host?.Monitor.Disable(uninstall: true);

        private void RestoreAllHiddenCodexAccounts(object sender, RoutedEventArgs e)
        {
            if (_host is null) return;
            _host.RestoreAllHiddenCodexAccounts();
            SyncCodexAccounts();
        }

        private void SyncCodexAccounts()
        {
            if (_host is null)
            {
                _codexAccountsRebuildDeferred = false;
                CodexAccountsPanel.Visibility = Visibility.Collapsed;
                return;
            }

            var allItems = _host.GetCodexSettingsAccounts();
            var visibleItems = new List<CodexSettingsAccountItem>(allItems.Count);
            var hiddenItems = new List<CodexSettingsAccountItem>();

            for (var i = 0; i < allItems.Count; i++)
            {
                if (allItems[i].IsHidden) hiddenItems.Add(allItems[i]);
                else visibleItems.Add(allItems[i]);
            }

            var hiddenCount = Math.Max(_host.HiddenCodexAccountCount, hiddenItems.Count);
            CodexAccountsPanel.Visibility = Visibility.Visible;
            SyncCodexHiddenRestoreRow(hiddenItems, hiddenCount);

            var visibleCount = visibleItems.Count;
            CodexAccountsTitleText.Text = visibleCount > 0
                ? Pick($"Codex accounts ({visibleCount})", $"Codex 账号（{visibleCount}）")
                : Pick("Codex accounts", "Codex 账号");
            CodexAccountsHintText.Text = Pick(
                "Local aliases · max 6 chars · never shows email",
                "本地短别名 · 最多 6 字 · 绝不展示邮箱");
            CodexAccountsEmptyHintText.Text = Pick(
                "Accounts appear automatically once Codex quota syncs — switch accounts anytime to manage aliases and visibility here.",
                "同步 Codex 额度后会自动列出已识别的账号；切换账号后可在此自定义短别名与管理显示。");

            var structSig = BuildCodexAccountStructureSignature(visibleItems);
            var sameStructure = string.Equals(structSig, _codexAccountsSignature, StringComparison.Ordinal)
                && _codexAliasInputs.Count == visibleItems.Count;

            if (sameStructure)
            {
                _codexAccountsRebuildDeferred = false;
                UpdateCodexEmptyHintVisibility(visibleItems.Count, hiddenCount);
                if (visibleItems.Count > 0)
                    UpdateCodexAliasRowsInPlace(visibleItems);
                return;
            }

            // Never destroy an alias TextBox while the user is typing in it; defer structural rebuild until LostKeyboardFocus.
            if (HasFocusedCodexAliasBox())
            {
                _codexAccountsRebuildDeferred = true;
                UpdateMatchingCodexAliasRowsInPlace(visibleItems);
                return;
            }

            _codexAccountsRebuildDeferred = false;
            _codexAccountsSignature = structSig;
            CodexAccountsRow.Children.Clear();
            _codexAliasInputs.Clear();
            UpdateCodexEmptyHintVisibility(visibleItems.Count, hiddenCount);

            if (visibleItems.Count == 0)
                return;

            var uiFont = TryFindResource("UiFont") as FontFamily ?? IslandWindow.ResolveUiFont();
            var compactStyle = TryFindResource("CodexCompactAliasTextBox") as Style;
            var removeStyle = TryFindResource("CodexAccountRemoveButton") as Style;
            var highContrast = SystemParameters.HighContrast;

            _syncingCodexAliases = true;
            try
            {
                for (var i = 0; i < visibleItems.Count; i++)
                {
                    var item = visibleItems[i];
                    var key = item.Key;
                    var index = item.Index;
                    var alias = AgyQuotaProvider.SanitizeAlias(item.Alias);
                    var hasSummary = !string.IsNullOrWhiteSpace(item.QuotaSummary);

                    var topRow = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                    };

                    var activeDot = new Border
                    {
                        Width = 6,
                        Height = 6,
                        CornerRadius = new CornerRadius(3),
                        Background = highContrast ? SystemColors.WindowTextBrush : CodexActiveDotBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0),
                        Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed,
                    };
                    topRow.Children.Add(activeDot);

                    var acctLabel = Loc.Island.AgyAccountShort(index);
                    var prefixLabel = new TextBlock
                    {
                        Text = acctLabel,
                        FontFamily = uiFont,
                        FontSize = 11.5,
                        FontWeight = item.IsActive ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = highContrast
                            ? SystemColors.WindowTextBrush
                            : (item.IsActive ? CodexActivePrefixBrush : CodexPrefixBrush),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0),
                    };
                    topRow.Children.Add(prefixLabel);

                    var activeBadgeText = new TextBlock
                    {
                        Text = Loc.Settings.AgyAccountActiveBadge,
                        FontFamily = uiFont,
                        FontSize = 9.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = highContrast ? SystemColors.WindowTextBrush : CodexActiveBadgeFgBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var activeBadgeBorder = new Border
                    {
                        CornerRadius = new CornerRadius(5),
                        Background = highContrast ? SystemColors.WindowBrush : CodexActiveBadgeBgBrush,
                        BorderBrush = highContrast ? SystemColors.WindowTextBrush : Brushes.Transparent,
                        BorderThickness = highContrast ? new Thickness(1) : new Thickness(0),
                        Padding = new Thickness(5, 0.5, 5, 1),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0),
                        Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed,
                        Child = activeBadgeText,
                    };
                    topRow.Children.Add(activeBadgeBorder);

                    var inputHost = new Grid
                    {
                        Width = 58,
                        Height = 22,
                        VerticalAlignment = VerticalAlignment.Center,
                    };

                    var box = new TextBox
                    {
                        Text = alias,
                        MaxLength = 6,
                        Tag = key,
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    if (compactStyle is not null)
                        box.Style = compactStyle;
                    AutomationProperties.SetName(
                        box,
                        Pick($"Short alias for Codex {acctLabel}", $"Codex {acctLabel} 短别名"));
                    AutomationProperties.SetHelpText(box, CodexAccountsHintText.Text);

                    var placeholder = new TextBlock
                    {
                        Text = Loc.Settings.AgyAliasesPlaceholder,
                        FontFamily = uiFont,
                        FontSize = 10.5,
                        Foreground = highContrast ? SystemColors.GrayTextBrush : CodexPlaceholderBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(7, 0, 5, 0),
                        IsHitTestVisible = false,
                        Visibility = string.IsNullOrEmpty(alias) ? Visibility.Visible : Visibility.Collapsed,
                    };

                    var capturedKey = key;
                    var committedForCurrentEdit = false;
                    box.GotKeyboardFocus += (_, _) => committedForCurrentEdit = false;
                    box.TextChanged += (_, _) =>
                    {
                        if (_syncingCodexAliases) return;
                        committedForCurrentEdit = false;
                        if (box.Text.Contains('@', StringComparison.Ordinal))
                        {
                            var caret = box.CaretIndex;
                            var stripped = box.Text.Replace("@", string.Empty, StringComparison.Ordinal);
                            _syncingCodexAliases = true;
                            try
                            {
                                box.Text = stripped;
                                box.CaretIndex = Math.Min(caret, stripped.Length);
                            }
                            finally
                            {
                                _syncingCodexAliases = false;
                            }
                        }
                        placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
                    };
                    box.LostKeyboardFocus += (_, e) =>
                    {
                        if (!IsActiveCodexAliasBox(box)) return;
                        if (!committedForCurrentEdit)
                        {
                            committedForCurrentEdit = true;
                            CommitCodexAliasInput(capturedKey, box, placeholder);
                        }
                        FlushDeferredCodexAccountsRebuild(e.NewFocus as DependencyObject);
                    };
                    box.LostFocus += (_, _) =>
                    {
                        if (!IsActiveCodexAliasBox(box)) return;
                        if (!committedForCurrentEdit)
                        {
                            committedForCurrentEdit = true;
                            CommitCodexAliasInput(capturedKey, box, placeholder);
                        }
                        FlushDeferredCodexAccountsRebuild(newFocus: null);
                    };
                    box.KeyDown += (_, e) =>
                    {
                        if (e.Key != Key.Enter) return;
                        committedForCurrentEdit = true;
                        CommitCodexAliasInput(capturedKey, box, placeholder);
                        e.Handled = true;
                    };

                    inputHost.Children.Add(box);
                    inputHost.Children.Add(placeholder);
                    topRow.Children.Add(inputHost);

                    var removeTip = Pick(
                        "Hide this Codex account from Shima (restorable)",
                        "从 Shima 隐藏此 Codex 账号（可随时恢复）");
                    var removeBtn = new Button
                    {
                        Tag = capturedKey,
                        ToolTip = removeTip,
                        Margin = new Thickness(3, 0, 0, 0),
                    };
                    if (removeStyle is not null)
                        removeBtn.Style = removeStyle;
                    else
                        removeBtn.Content = "×";
                    AutomationProperties.SetName(
                        removeBtn,
                        Pick($"Hide Codex {acctLabel}", $"隐藏 Codex {acctLabel}"));
                    AutomationProperties.SetHelpText(removeBtn, removeTip);
                    removeBtn.Click += (_, _) =>
                    {
                        if (_host is null) return;
                        _host.HideCodexAccount(capturedKey);
                        SyncCodexAccounts();
                    };
                    topRow.Children.Add(removeBtn);

                    var summaryText = new TextBlock
                    {
                        Text = item.QuotaSummary ?? string.Empty,
                        FontFamily = uiFont,
                        FontSize = 9.5,
                        Foreground = highContrast ? SystemColors.WindowTextBrush : CodexSummaryBrush,
                        Margin = new Thickness(1, 2, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Visibility = hasSummary ? Visibility.Visible : Visibility.Collapsed,
                    };
                    Typography.SetNumeralAlignment(summaryText, FontNumeralAlignment.Tabular);

                    var cardContent = new StackPanel();
                    cardContent.Children.Add(topRow);
                    cardContent.Children.Add(summaryText);

                    var chipCard = new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Background = highContrast
                            ? SystemColors.WindowBrush
                            : (item.IsActive ? CodexActiveCardBgBrush : CodexCardBgBrush),
                        BorderBrush = highContrast
                            ? SystemColors.WindowTextBrush
                            : (item.IsActive ? CodexActiveCardBorderBrush : CodexCardBorderBrush),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(6, 2, 4, 2),
                        Margin = new Thickness(0, 0, 5, 4),
                        Child = cardContent,
                    };
                    CodexAccountsRow.Children.Add(chipCard);

                    _codexAliasInputs.Add(new CodexAliasRowRefs(
                        Key: key,
                        Index: index,
                        ChipCard: chipCard,
                        ActiveDot: activeDot,
                        PrefixLabel: prefixLabel,
                        ActiveBadgeBorder: activeBadgeBorder,
                        ActiveBadgeText: activeBadgeText,
                        Box: box,
                        Placeholder: placeholder,
                        RemoveBtn: removeBtn,
                        SummaryText: summaryText));
                }
            }
            finally
            {
                _syncingCodexAliases = false;
            }
        }

        private void SyncCodexHiddenRestoreRow(IReadOnlyList<CodexSettingsAccountItem> hiddenItems, int hiddenCount)
        {
            if (hiddenCount > 0)
            {
                CodexHiddenSummaryText.Text = Pick(
                    hiddenCount == 1 ? "1 hidden" : $"{hiddenCount} hidden",
                    $"已隐藏 {hiddenCount} 个账号");
                CodexRestoreHiddenButton.Content = Pick("Restore all", "全部恢复");
                AutomationProperties.SetName(
                    CodexRestoreHiddenButton,
                    Pick("Restore all hidden Codex accounts", "恢复全部已隐藏的 Codex 账号"));
                CodexHiddenRestoreRow.Visibility = Visibility.Visible;

                var chipsSig = BuildCodexHiddenChipsSignature(hiddenItems);
                if (!string.Equals(chipsSig, _codexHiddenChipsSignature, StringComparison.Ordinal))
                {
                    _codexHiddenChipsSignature = chipsSig;
                    CodexHiddenChipsRow.Children.Clear();
                    _codexRestoreSingleButtons.Clear();

                    var chipStyle = TryFindResource("CodexRestoreChipButton") as Style;
                    var restoreTip = Pick("Restore this Codex account", "恢复此 Codex 账号");
                    for (var i = 0; i < hiddenItems.Count; i++)
                    {
                        var item = hiddenItems[i];
                        var display = !string.IsNullOrEmpty(item.Alias)
                            ? item.Alias
                            : Loc.Island.AgyAccountShort(item.Index);
                        var capturedKey = item.Key;
                        var chip = new Button
                        {
                            Content = $"↺ {display}",
                            Tag = capturedKey,
                            ToolTip = restoreTip,
                        };
                        AutomationProperties.SetName(
                            chip,
                            Pick($"Restore {display}", $"恢复 {display}"));
                        AutomationProperties.SetHelpText(chip, restoreTip);
                        if (chipStyle is not null)
                            chip.Style = chipStyle;
                        chip.Click += (_, _) =>
                        {
                            if (_host is null) return;
                            _host.UnhideCodexAccount(capturedKey);
                            SyncCodexAccounts();
                        };
                        CodexHiddenChipsRow.Children.Add(chip);
                        _codexRestoreSingleButtons.Add(chip);
                    }
                }
            }
            else
            {
                _codexHiddenChipsSignature = string.Empty;
                CodexHiddenChipsRow.Children.Clear();
                _codexRestoreSingleButtons.Clear();
                CodexHiddenRestoreRow.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateCodexEmptyHintVisibility(int visibleCount, int hiddenCount)
        {
            var showEmptyHint = visibleCount == 0 && hiddenCount == 0;
            CodexAccountsEmptyHintPanel.Visibility = showEmptyHint ? Visibility.Visible : Visibility.Collapsed;
            CodexAccountsRow.Visibility = visibleCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateCodexAliasRowsInPlace(IReadOnlyList<CodexSettingsAccountItem> visibleItems)
        {
            _syncingCodexAliases = true;
            try
            {
                for (var i = 0; i < visibleItems.Count; i++)
                    ApplyCodexAliasRowValues(_codexAliasInputs[i], visibleItems[i]);
            }
            finally
            {
                _syncingCodexAliases = false;
            }
        }

        private void UpdateMatchingCodexAliasRowsInPlace(IReadOnlyList<CodexSettingsAccountItem> visibleItems)
        {
            if (_codexAliasInputs.Count == 0 || visibleItems.Count == 0)
                return;

            var byKey = new Dictionary<string, CodexSettingsAccountItem>(visibleItems.Count, StringComparer.Ordinal);
            for (var i = 0; i < visibleItems.Count; i++)
                byKey[visibleItems[i].Key] = visibleItems[i];

            _syncingCodexAliases = true;
            try
            {
                for (var i = 0; i < _codexAliasInputs.Count; i++)
                {
                    var row = _codexAliasInputs[i];
                    if (byKey.TryGetValue(row.Key, out var item))
                        ApplyCodexAliasRowValues(row, item);
                }
            }
            finally
            {
                _syncingCodexAliases = false;
            }
        }

        private static void ApplyCodexAliasRowValues(CodexAliasRowRefs row, CodexSettingsAccountItem item)
        {
            var highContrast = SystemParameters.HighContrast;
            row.ChipCard.Background = highContrast
                ? SystemColors.WindowBrush
                : (item.IsActive ? CodexActiveCardBgBrush : CodexCardBgBrush);
            row.ChipCard.BorderBrush = highContrast
                ? SystemColors.WindowTextBrush
                : (item.IsActive ? CodexActiveCardBorderBrush : CodexCardBorderBrush);
            row.ActiveDot.Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed;
            row.PrefixLabel.FontWeight = item.IsActive ? FontWeights.SemiBold : FontWeights.Normal;
            row.PrefixLabel.Foreground = highContrast
                ? SystemColors.WindowTextBrush
                : (item.IsActive ? CodexActivePrefixBrush : CodexPrefixBrush);
            row.ActiveBadgeBorder.Visibility = item.IsActive ? Visibility.Visible : Visibility.Collapsed;

            var summary = item.QuotaSummary ?? string.Empty;
            row.SummaryText.Text = summary;
            row.SummaryText.Visibility = string.IsNullOrWhiteSpace(summary) ? Visibility.Collapsed : Visibility.Visible;

            if (!row.Box.IsKeyboardFocusWithin)
            {
                var sanitized = AgyQuotaProvider.SanitizeAlias(item.Alias);
                row.Box.Text = sanitized;
                row.Placeholder.Visibility = string.IsNullOrEmpty(sanitized) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private bool HasFocusedCodexAliasBox()
        {
            for (var i = 0; i < _codexAliasInputs.Count; i++)
            {
                if (_codexAliasInputs[i].Box.IsKeyboardFocusWithin)
                    return true;
            }
            return false;
        }

        private bool IsActiveCodexAliasBox(TextBox box)
        {
            for (var i = 0; i < _codexAliasInputs.Count; i++)
            {
                if (ReferenceEquals(_codexAliasInputs[i].Box, box))
                    return true;
            }
            return false;
        }

        private void FlushDeferredCodexAccountsRebuild(DependencyObject? newFocus)
        {
            if (!_codexAccountsRebuildDeferred) return;
            if (HasFocusedCodexAliasBox()) return;

            if (newFocus is not null && IsDescendantOfCodexAccountsRow(newFocus))
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (!_codexAccountsRebuildDeferred || HasFocusedCodexAliasBox()) return;
                    _codexAccountsRebuildDeferred = false;
                    SyncCodexAccounts();
                }));
                return;
            }

            _codexAccountsRebuildDeferred = false;
            SyncCodexAccounts();
        }

        private bool IsDescendantOfCodexAccountsRow(DependencyObject node)
        {
            var current = node;
            while (current is not null)
            {
                if (ReferenceEquals(current, CodexAccountsRow)) return true;
                current = current is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        private void CommitCodexAliasInput(string key, TextBox box, TextBlock placeholder)
        {
            if (_syncingCodexAliases || _host is null) return;

            var sanitized = AgyQuotaProvider.SanitizeAlias(box.Text);
            if (!string.Equals(box.Text, sanitized, StringComparison.Ordinal))
            {
                _syncingCodexAliases = true;
                try
                {
                    box.Text = sanitized;
                }
                finally
                {
                    _syncingCodexAliases = false;
                }
            }

            placeholder.Visibility = string.IsNullOrEmpty(sanitized) ? Visibility.Visible : Visibility.Collapsed;
            _host.SetCodexAccountAlias(key, sanitized);
        }

        private void CommitFocusedCodexAliasBox()
        {
            for (var i = 0; i < _codexAliasInputs.Count; i++)
            {
                var row = _codexAliasInputs[i];
                if (row.Box.IsKeyboardFocusWithin)
                {
                    CommitCodexAliasInput(row.Key, row.Box, row.Placeholder);
                    break;
                }
            }
        }

        private static string BuildCodexAccountStructureSignature(IReadOnlyList<CodexSettingsAccountItem> items)
        {
            if (items.Count == 0) return string.Empty;
            var sb = new StringBuilder(items.Count * 22);
            sb.Append(Loc.Current).Append('#');
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append('|');
                sb.Append(items[i].Index).Append(':').Append(items[i].Key);
            }
            return sb.ToString();
        }

        private static string BuildCodexHiddenChipsSignature(IReadOnlyList<CodexSettingsAccountItem> items)
        {
            if (items.Count == 0) return string.Empty;
            var sb = new StringBuilder(items.Count * 20);
            sb.Append(Loc.Current).Append('#');
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append('|');
                sb.Append(items[i].Index).Append(':').Append(items[i].Key).Append(':').Append(items[i].Alias);
            }
            return sb.ToString();
        }

        private void Toggle(object sender, RoutedEventArgs e)
        {
            if (_sync || _host == null) return;
            var wantEnable = EnabledSwitch.IsChecked == true;
            var wasEnabled = _host.Enabled;
            _host.SetEnabled(wantEnable);
            if (wantEnable && !wasEnabled && _host.Enabled)
                OnPluginActivated();
        }

        private void RightChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_sync && RightChoice.SelectedIndex >= 0) _host?.ChooseRight(_rightIds[RightChoice.SelectedIndex]);
        }
    }
}
