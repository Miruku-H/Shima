using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Plugins;

/// <summary>
/// 岛体展开态的原生 WPF「待办与速记」交互卡片：
/// - 复用 <see cref="PluginMotion"/> 底层自适配动效（滑动胶囊分段条、方向性快照交叉淡化、减弱动态零帧瞬切、静止 0% CPU）；
/// - 继承自 <see cref="ScrollViewer"/> 且 <c>Focusable=False</c>，点击非交互空白区可正常冒泡至主岛收回卡片；
/// - 点击输入框时通过宿主回调短暂释放 <c>WS_EX_NOACTIVATE</c> 以接收键盘输入，回车添加、Esc 或失焦立即恢复不抢焦点；
/// - 同时提供一键「从剪贴板速记」按钮，不碰键盘也能随手记下刚复制的内容。
/// </summary>
internal sealed class QuickNotesCardView : ScrollViewer
{
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly QuickNotesPlugin _plugin;
    private readonly Action<string> _choosePlugin;
    private readonly Action _beginTextInput;
    private readonly Action _endTextInput;
    private readonly Func<string?> _readClipboard;
    private readonly Action<string> _writeClipboard;

    private readonly PluginSegmentedControl _pluginTabs;
    private readonly DockPanel _headerRow = new();
    private readonly TextBlock _titleText = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _countText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
    private readonly Button _clearDoneBtn = new();

    private readonly PluginSegmentedControl _filterStrip;
    private readonly Border _composerShell = new() { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(5, 4, 5, 4), Margin = new Thickness(0, 8, 0, 0) };
    private readonly PluginSegmentedControl _kindStrip;
    internal readonly TextBox InputBox = new()
    {
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        VerticalContentAlignment = VerticalAlignment.Center,
        FontSize = 12.5,
        MaxLength = QuickNotesPlugin.MaxItemChars,
        AcceptsReturn = false,
    };
    private readonly TextBlock _placeholder = new()
    {
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
        Margin = new Thickness(4, 0, 0, 0),
    };
    private readonly Button _pasteBtn = new();
    private readonly Button _addBtn = new();

    private readonly TextBlock _feedbackText = new()
    {
        FontSize = 11,
        Margin = new Thickness(2, 5, 0, 0),
        Visibility = Visibility.Collapsed,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly StackPanel _listPanel = new();
    private readonly PluginTransitionContainer _listTransition;
    private readonly TextBlock _footerText = new() { FontSize = 11, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _feedbackTimer;

    private QuickNoteKind _composeKind = QuickNoteKind.Todo;
    private QuickNoteFilter _lastRenderedFilter = QuickNoteFilter.All;
    private string? _lastListFingerprint;
    private bool _hasRenderedOnce;
    private bool? _pendingTransitionOverride;
    private PluginTransitionMode _pendingTransitionMode = PluginTransitionMode.VerticalSwap;
    private int _pendingTransitionDirection;
    public bool Light { get; private set; }

    internal PluginSegmentedControl FilterStripForTest => _filterStrip;
    internal PluginSegmentedControl KindStripForTest => _kindStrip;
    internal PluginSegmentedControl PluginTabsForTest => _pluginTabs;
    internal PluginTransitionContainer ListTransitionForTest => _listTransition;
    internal QuickNoteKind ComposeKindForTest => _composeKind;

    public QuickNotesCardView(
        QuickNotesPlugin plugin,
        Action<string> choosePlugin,
        Action beginTextInput,
        Action endTextInput,
        Func<string?>? readClipboard = null,
        Action<string>? writeClipboard = null)
    {
        _plugin = plugin;
        _choosePlugin = choosePlugin;
        _beginTextInput = beginTextInput;
        _endTextInput = endTextInput;
        _readClipboard = readClipboard ?? TryReadSystemClipboard;
        _writeClipboard = writeClipboard ?? TryWriteSystemClipboard;

        // 关键：ScrollViewer 默认 Focusable=True 会在 OnMouseLeftButtonDown 中设 e.Handled=True，
        // 阻断事件冒泡到主岛导致“点击卡片空白区无法收回”。禁用 ScrollViewer 自身焦点即可恢复点击收回。
        Focusable = false;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        PanningMode = PanningMode.VerticalOnly;

        _pluginTabs = new PluginSegmentedControl(id => _choosePlugin(id))
        {
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        _filterStrip = new PluginSegmentedControl(OnFilterSelected)
        {
            Margin = new Thickness(0, 8, 0, 0),
        };
        _kindStrip = new PluginSegmentedControl(OnComposeKindSelected, compact: true)
        {
            Margin = new Thickness(0, 0, 6, 0),
        };
        _listTransition = new PluginTransitionContainer(_listPanel)
        {
            Margin = new Thickness(0, 8, 0, 0),
        };

        _feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            PluginMotion.FadeElement(_feedbackText, visible: false);
        };
        Unloaded += (_, _) =>
        {
            _feedbackTimer.Stop();
            _listTransition.ResetImmediate();
            _endTextInput();
        };

        BuildLayout();
    }

    private static readonly DependencyProperty WheelOffsetProperty = DependencyProperty.Register(
        "WheelOffset", typeof(double), typeof(QuickNotesCardView),
        new PropertyMetadata(0d, (o, e) => ((ScrollViewer)o).ScrollToVerticalOffset((double)e.NewValue!)));

    private double _goal;
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (ScrollableHeight <= 0) return;
        if (DeclarativeCardRenderer.IsInsideHorizontallyScrollableSegmentedControl(e.OriginalSource, this)) return;
        e.Handled = true;
        _goal = Math.Clamp((HasAnimatedProperties ? _goal : VerticalOffset) - e.Delta * 0.45, 0, ScrollableHeight);
        if (MotionPreferences.IsReducedMotion)
        {
            BeginAnimation(WheelOffsetProperty, null);
            ScrollToVerticalOffset(_goal);
            return;
        }
        var animation = new DoubleAnimation(VerticalOffset, _goal, TimeSpan.FromMilliseconds(150))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        SetValue(WheelOffsetProperty, _goal);
        BeginAnimation(WheelOffsetProperty, animation);
    }

    private void OnFilterSelected(string id)
    {
        var next = id switch
        {
            "todos" => QuickNoteFilter.Todos,
            "notes" => QuickNoteFilter.Notes,
            _ => QuickNoteFilter.All,
        };
        if (next == _plugin.Filter) return;

        var dir = (int)next > (int)_plugin.Filter ? 1 : -1;
        _pendingTransitionOverride = true;
        _pendingTransitionMode = PluginTransitionMode.HorizontalSlide;
        _pendingTransitionDirection = dir;
        _listTransition.CaptureSnapshot();
        _plugin.SetFilter(next);
    }

    private void OnComposeKindSelected(string id)
    {
        var next = string.Equals(id, "note", StringComparison.Ordinal) ? QuickNoteKind.Note : QuickNoteKind.Todo;
        if (next == _composeKind) return;
        _composeKind = next;
        SyncComposerCopy(animate: true);
        SyncKindStrip(Light, animate: true);
    }

    private void BuildLayout()
    {
        // 顶栏：图标 + 标题 + 计数 + 清理已完成
        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new TextBlock
        {
            FontFamily = IconFont,
            Text = "\uE762",
            FontSize = 16,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleLeft.Children.Add(icon);
        titleLeft.Children.Add(_titleText);
        titleLeft.Children.Add(_countText);

        ConfigurePillButton(_clearDoneBtn, () =>
        {
            var removed = _plugin.ClearCompleted();
            if (removed > 0) ShowFeedback(Loc.Pick($"Cleared {removed} done", $"已清理 {removed} 条已完成"));
        });
        DockPanel.SetDock(_clearDoneBtn, Dock.Right);
        _headerRow.Children.Add(_clearDoneBtn);
        _headerRow.Children.Add(titleLeft);

        // 内联速记输入条：[待办|便签 滑动胶囊] [输入框] [剪贴板速记] [+]
        // 阻止点击输入栏空白边角时误触发外层岛体点击收回
        _composerShell.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _composerShell.MouseLeftButtonUp += (_, e) => e.Handled = true;

        var composerGrid = new Grid();
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_kindStrip, 0);
        composerGrid.Children.Add(_kindStrip);

        var inputHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        InputBox.TextChanged += (_, _) => _placeholder.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        InputBox.PreviewMouseDown += (_, _) =>
        {
            _beginTextInput();
            InputBox.Focus();
        };
        InputBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitInput();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Keyboard.ClearFocus();
                _endTextInput();
            }
        };
        InputBox.LostKeyboardFocus += (_, _) => _endTextInput();
        inputHost.Children.Add(_placeholder);
        inputHost.Children.Add(InputBox);
        Grid.SetColumn(inputHost, 1);
        composerGrid.Children.Add(inputHost);

        ConfigureIconButton(_pasteBtn, "\uE77F", () =>
        {
            var clip = _readClipboard();
            if (string.IsNullOrWhiteSpace(clip))
            {
                ShowFeedback(Loc.Pick("Clipboard has no text.", "剪贴板里没有可记录的文字。"));
                return;
            }
            if (_plugin.TryAdd(_composeKind, clip, out var err))
                ShowFeedback(Loc.Pick("Captured from clipboard", "已从剪贴板记下"));
            else if (err is not null)
                ShowFeedback(err);
        });
        _pasteBtn.Margin = new Thickness(4, 0, 4, 0);
        Grid.SetColumn(_pasteBtn, 2);
        composerGrid.Children.Add(_pasteBtn);

        ConfigurePillButton(_addBtn, SubmitInput);
        Grid.SetColumn(_addBtn, 3);
        composerGrid.Children.Add(_addBtn);

        _composerShell.Child = composerGrid;

        Content = new StackPanel
        {
            Margin = new Thickness(0, 0, 4, 0),
            Children = { _pluginTabs, _headerRow, _filterStrip, _composerShell, _feedbackText, _listTransition, _footerText },
        };
    }

    internal void SubmitInput()
    {
        if (_plugin.TryAdd(_composeKind, InputBox.Text, out var err))
        {
            InputBox.Text = "";
            ShowFeedback(_composeKind == QuickNoteKind.Todo
                ? Loc.Pick("Todo added", "已添加待办")
                : Loc.Pick("Note saved", "已保存速记"));
        }
        else if (err is not null)
        {
            ShowFeedback(err);
        }
    }

    public void Update(IReadOnlyList<PluginView> enabled, bool light)
    {
        var themeChanged = _hasRenderedOnce && Light != light;
        Light = light;
        var primary = PrimaryBrush(light);
        var muted = MutedBrush(light);
        var surface = SurfaceBrush(light);
        var border = BorderBrushFor(light);

        Foreground = primary;
        _titleText.Foreground = primary;
        _countText.Foreground = muted;
        _footerText.Foreground = muted;
        _feedbackText.Foreground = AccentBrush(light);
        _placeholder.Foreground = muted;
        InputBox.Foreground = primary;
        InputBox.CaretBrush = primary;
        _composerShell.Background = surface;
        _composerShell.BorderBrush = border;

        if (enabled.Count > 1)
        {
            var tabItems = enabled.Select(x => (x.Id, x.Name)).ToArray();
            _pluginTabs.Visibility = Visibility.Visible;
            _pluginTabs.SetItems(tabItems, QuickNotesPlugin.Id, light, animate: _hasRenderedOnce && !themeChanged);
        }
        else
        {
            _pluginTabs.Visibility = Visibility.Collapsed;
        }

        _titleText.Text = QuickNotesPlugin.Name;
        _countText.Text = _plugin.Items.Count == 0
            ? ""
            : Loc.Pick($"{_plugin.OpenTodoCount} open · {_plugin.NoteCount} notes", $"{_plugin.OpenTodoCount} 待办 · {_plugin.NoteCount} 便签");

        _clearDoneBtn.Content = Loc.Pick("Clear done", "清已完成");
        _clearDoneBtn.Visibility = _plugin.CompletedTodoCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyPillVisual(_clearDoneBtn, selected: false, light);

        SyncFilterStrip(light, animate: _hasRenderedOnce && !themeChanged);
        SyncKindStrip(light, animate: false);
        SyncComposerCopy(animate: false);
        ApplyPillVisual(_addBtn, selected: false, light);
        ApplyIconVisual(_pasteBtn, light);
        _pasteBtn.ToolTip = Loc.Pick("Capture from clipboard", "从剪贴板一键速记");
        AutomationProperties.SetName(_pasteBtn, Loc.Pick("Capture from clipboard", "从剪贴板一键速记"));
        AutomationProperties.SetName(InputBox, Loc.Pick("Add a todo or quick note", "输入待办或速记"));

        var visible = _plugin.VisibleItems();
        var nextFingerprint = BuildListFingerprint(_plugin.Filter, visible, Loc.Current);
        var listChanged = _hasRenderedOnce && !string.Equals(nextFingerprint, _lastListFingerprint, StringComparison.Ordinal);

        var useTransition = false;
        var mode = PluginTransitionMode.VerticalSwap;
        var dir = 0;

        if (_pendingTransitionOverride == true)
        {
            useTransition = true;
            mode = _pendingTransitionMode;
            dir = _pendingTransitionDirection;
            _pendingTransitionOverride = null;
        }
        else if (listChanged && !themeChanged)
        {
            useTransition = true;
            if (_plugin.Filter != _lastRenderedFilter)
            {
                mode = PluginTransitionMode.HorizontalSlide;
                dir = (int)_plugin.Filter > (int)_lastRenderedFilter ? 1 : -1;
            }
            else
            {
                mode = PluginTransitionMode.VerticalSwap;
            }
            _listTransition.CaptureSnapshot();
        }
        else if (themeChanged)
        {
            _listTransition.ResetImmediate();
        }

        if (listChanged || themeChanged || !_hasRenderedOnce)
        {
            RebuildItemList(visible, light);
            if (useTransition)
                _listTransition.PlayTransition(mode, dir);
        }

        _lastListFingerprint = nextFingerprint;
        _lastRenderedFilter = _plugin.Filter;
        _hasRenderedOnce = true;
        _footerText.Text = $"{QuickNotesPlugin.Name}  ·  {QuickNotesPlugin.Attribution}";
    }

    private void SyncFilterStrip(bool light, bool animate)
    {
        var items = new (string Id, string Label)[]
        {
            ("all", Loc.Pick($"All ({_plugin.Items.Count})", $"全部 ({_plugin.Items.Count})")),
            ("todos", Loc.Pick($"Todos ({_plugin.TotalTodoCount})", $"待办 ({_plugin.TotalTodoCount})")),
            ("notes", Loc.Pick($"Notes ({_plugin.NoteCount})", $"便签 ({_plugin.NoteCount})")),
        };
        var selectedId = _plugin.Filter switch
        {
            QuickNoteFilter.Todos => "todos",
            QuickNoteFilter.Notes => "notes",
            _ => "all",
        };
        _filterStrip.SetItems(items, selectedId, light, animate);
    }

    private void SyncKindStrip(bool light, bool animate)
    {
        var items = new (string Id, string Label)[]
        {
            ("todo", Loc.Pick("Todo", "待办")),
            ("note", Loc.Pick("Note", "便签")),
        };
        _kindStrip.SetItems(items, _composeKind == QuickNoteKind.Note ? "note" : "todo", light, animate);
    }

    private void SyncComposerCopy(bool animate)
    {
        var nextPlaceholder = _composeKind == QuickNoteKind.Todo
            ? Loc.Pick("Add a todo… (Enter)", "记一条待办…（回车保存）")
            : Loc.Pick("Jot a quick note… (Enter)", "写一条速记…（回车保存）");
        if (animate)
            PluginMotion.CrossfadeText(_placeholder, nextPlaceholder);
        else
            _placeholder.Text = nextPlaceholder;

        _addBtn.Content = Loc.Pick("Add", "添加");
    }

    private static string BuildListFingerprint(QuickNoteFilter filter, IReadOnlyList<QuickNoteItem> items, UiLanguage lang)
    {
        var sb = new StringBuilder(items.Count * 24 + 16);
        sb.Append((int)filter).Append(':').Append((int)lang).Append(':').Append(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            sb.Append('|')
              .Append(item.Id).Append(',')
              .Append((int)item.Kind).Append(',')
              .Append(item.Done ? '1' : '0')
              .Append(item.Pinned ? '1' : '0').Append(',')
              .Append(item.Text);
        }
        return sb.ToString();
    }

    private void RebuildItemList(IReadOnlyList<QuickNoteItem> visible, bool light)
    {
        _listPanel.Children.Clear();
        if (visible.Count == 0)
        {
            _listPanel.Children.Add(new TextBlock
            {
                Text = _plugin.Items.Count == 0
                    ? Loc.Pick("Nothing here yet. Type above or paste from clipboard.", "还没有记录。在上方输入，或点剪贴板图标一键速记。")
                    : Loc.Pick("No items in this view.", "当前分类下还没有记录。"),
                FontSize = 12,
                Foreground = MutedBrush(light),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 4),
            });
            return;
        }

        foreach (var item in visible)
            _listPanel.Children.Add(BuildRow(item, light));
    }

    private Border BuildRow(QuickNoteItem item, bool light)
    {
        var restBg = SurfaceBrush(light);
        var hoverBg = HoverSurfaceBrush(light);
        var row = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = restBg,
            BorderBrush = BorderBrushFor(light),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 6, 6),
            Margin = new Thickness(0, 0, 0, 6),
        };
        row.MouseEnter += (_, _) => row.Background = hoverBg;
        row.MouseLeave += (_, _) => row.Background = restBg;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 左侧：待办可点选勾圈 / 便签柔标
        if (item.Kind == QuickNoteKind.Todo)
        {
            var checkBtn = new Button
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new TextBlock
                {
                    FontFamily = IconFont,
                    Text = item.Done ? "\uE73E" : "\uEA3A",
                    FontSize = item.Done ? 12 : 13,
                    Foreground = item.Done ? OkBrush(light) : MutedBrush(light),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            ApplyBareButtonTemplate(checkBtn);
            AutomationProperties.SetName(checkBtn, item.Done ? Loc.Pick("Mark undone", "取消完成") : Loc.Pick("Mark done", "标记完成"));
            checkBtn.Click += (_, e) => { e.Handled = true; _plugin.ToggleDone(item.Id); };
            Grid.SetColumn(checkBtn, 0);
            grid.Children.Add(checkBtn);
        }
        else
        {
            var marker = new TextBlock
            {
                FontFamily = IconFont,
                Text = "\uE70B",
                FontSize = 13,
                Foreground = AccentBrush(light),
                Margin = new Thickness(3, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(marker, 0);
            grid.Children.Add(marker);
        }

        // 中部：正文 + 时间
        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var body = new TextBlock
        {
            Text = item.Text,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = item.Done ? MutedBrush(light) : PrimaryBrush(light),
            Opacity = item.Done ? 0.72 : 1.0,
            TextDecorations = item.Done ? TextDecorations.Strikethrough : null,
        };
        var meta = new TextBlock
        {
            Text = (item.Pinned ? Loc.Pick("Pinned · ", "置顶 · ") : "") +
                   item.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm"),
            FontSize = 10.5,
            Foreground = MutedBrush(light),
            Margin = new Thickness(0, 2, 0, 0),
        };
        center.Children.Add(body);
        center.Children.Add(meta);
        Grid.SetColumn(center, 1);
        grid.Children.Add(center);

        // 右侧：置顶 / 复制 / 删除
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var pinBtn = new Button();
        ConfigureIconButton(pinBtn, "\uE718", () => _plugin.TogglePinned(item.Id));
        ApplyIconVisual(pinBtn, light, active: item.Pinned);
        pinBtn.ToolTip = item.Pinned ? Loc.Pick("Unpin", "取消置顶") : Loc.Pick("Pin to top", "置顶");
        AutomationProperties.SetName(pinBtn, (string)pinBtn.ToolTip);

        var copyBtn = new Button();
        ConfigureIconButton(copyBtn, "\uE8C8", () =>
        {
            _writeClipboard(item.Text);
            ShowFeedback(Loc.Pick("Copied to clipboard", "已复制到剪贴板"));
        });
        ApplyIconVisual(copyBtn, light);
        copyBtn.ToolTip = Loc.Pick("Copy", "复制");
        AutomationProperties.SetName(copyBtn, (string)copyBtn.ToolTip);

        var delBtn = new Button();
        ConfigureIconButton(delBtn, "\uE74D", () => _plugin.RemoveItem(item.Id));
        ApplyIconVisual(delBtn, light);
        delBtn.ToolTip = Loc.Pick("Delete", "删除");
        AutomationProperties.SetName(delBtn, (string)delBtn.ToolTip);

        actions.Children.Add(pinBtn);
        actions.Children.Add(copyBtn);
        actions.Children.Add(delBtn);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        row.Child = grid;
        return row;
    }

    private void ShowFeedback(string text)
    {
        _feedbackText.Text = text;
        PluginMotion.FadeElement(_feedbackText, visible: true);
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private static void ConfigurePillButton(Button button, Action onClick)
    {
        button.Cursor = Cursors.Hand;
        button.FontSize = 11.5;
        button.Padding = new Thickness(9, 3, 9, 3);
        button.Click += (_, e) => { e.Handled = true; onClick(); };
        ApplyPillTemplate(button);
    }

    private static void ConfigureIconButton(Button button, string glyph, Action onClick)
    {
        button.Width = 24;
        button.Height = 24;
        button.Cursor = Cursors.Hand;
        button.Content = new TextBlock
        {
            FontFamily = IconFont,
            Text = glyph,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, e) => { e.Handled = true; onClick(); };
        ApplyBareButtonTemplate(button);
    }

    private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly SolidColorBrush DarkPrimary = Freeze(0xFF, 0xF5, 0xF5, 0xF7);
    private static readonly SolidColorBrush LightPrimary = Freeze(0xFF, 0x1D, 0x1D, 0x1F);
    private static readonly SolidColorBrush DarkMuted = Freeze(0xA6, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightMuted = Freeze(0xFF, 0x69, 0x67, 0x5F);
    private static readonly SolidColorBrush DarkSurface = Freeze(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightSurface = Freeze(0x10, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush DarkHoverSurface = Freeze(0x22, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightHoverSurface = Freeze(0x18, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush DarkBorder = Freeze(0x24, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightBorder = Freeze(0x22, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush DarkOk = Freeze(0xFF, 0x5E, 0xD1, 0x9B);
    private static readonly SolidColorBrush LightOk = Freeze(0xFF, 0x1F, 0x7A, 0x4C);
    private static readonly SolidColorBrush DarkAccent = Freeze(0xFF, 0xF5, 0xC4, 0x69);
    private static readonly SolidColorBrush LightAccent = Freeze(0xFF, 0xA1, 0x62, 0x07);
    private static readonly SolidColorBrush SelectedDarkFg = Freeze(0xFF, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush SelectedDarkBg = Freeze(0xFF, 0xF2, 0xF0, 0xE8);

    private static void ApplyPillVisual(Button button, bool selected, bool light)
    {
        button.Foreground = selected
            ? (light ? Brushes.White : SelectedDarkFg)
            : PrimaryBrush(light);
        button.Background = selected
            ? (light ? LightPrimary : SelectedDarkBg)
            : SurfaceBrush(light);
        button.BorderBrush = BorderBrushFor(light);
        button.BorderThickness = new Thickness(selected ? 0 : 1);
    }

    private static void ApplyIconVisual(Button button, bool light, bool active = false)
    {
        if (button.Content is TextBlock tb)
            tb.Foreground = active ? AccentBrush(light) : MutedBrush(light);
    }

    private static void ApplyPillTemplate(Button button)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
    }

    private static void ApplyBareButtonTemplate(Button button)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
    }

    private static SolidColorBrush PrimaryBrush(bool light) => light ? LightPrimary : DarkPrimary;
    private static SolidColorBrush MutedBrush(bool light) => light ? LightMuted : DarkMuted;
    private static SolidColorBrush SurfaceBrush(bool light) => light ? LightSurface : DarkSurface;
    private static SolidColorBrush HoverSurfaceBrush(bool light) => light ? LightHoverSurface : DarkHoverSurface;
    private static SolidColorBrush BorderBrushFor(bool light) => light ? LightBorder : DarkBorder;
    private static SolidColorBrush OkBrush(bool light) => light ? LightOk : DarkOk;
    private static SolidColorBrush AccentBrush(bool light) => light ? LightAccent : DarkAccent;

    private static string? TryReadSystemClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch (Exception ex) { Diag.RecordSwallowed("QuickNotesCardView", ex); return null; }
    }

    private static void TryWriteSystemClipboard(string text)
    {
        try { Clipboard.SetText(text); }
        catch (Exception ex) { Diag.RecordSwallowed("QuickNotesCardView", ex); }
    }
}
