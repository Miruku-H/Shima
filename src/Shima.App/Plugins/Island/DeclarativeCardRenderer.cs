using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core;

namespace Shima.Plugins;

/// <summary>Only validated data reaches this visual tree. No markup, URLs or plugin-supplied styles.</summary>
internal sealed class DeclarativeCardRenderer : ScrollViewer
{
    private readonly Action<string> _choose;
    private readonly Action<string> _retry;
    private readonly Action<string, string>? _invokeAction;
    private readonly PluginSegmentedControl _tabs;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _source = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _age = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _footer = new() { Margin = new Thickness(0, 10, 0, 0) };
    private string? _selected;
    private string? _package;
    private bool _reset;
    private UiLanguage? _language;
    public bool Light { get; private set; }
    internal PluginSegmentedControl PluginTabsForTest => _tabs;

    public DeclarativeCardRenderer(Action<string> choose, Action<string> retry, Action<string, string>? invokeAction = null)
    {
        _choose = choose;
        _retry = retry;
        _invokeAction = invokeAction;
        // 禁用 ScrollViewer 自身焦点，避免 OnMouseLeftButtonDown 吞掉空白区点击导致无法点击收回卡片
        Focusable = false;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        PanningMode = PanningMode.VerticalOnly;
        _tabs = new PluginSegmentedControl(id => _choose(id))
        {
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        Content = new StackPanel { Children = { _tabs, _rows, _footer } };
    }

    private static readonly DependencyProperty WheelOffsetProperty = DependencyProperty.Register(
        "WheelOffset", typeof(double), typeof(DeclarativeCardRenderer),
        new PropertyMetadata(0d, (o, e) => ((ScrollViewer)o).ScrollToVerticalOffset((double)e.NewValue!)));

    private double _goal;
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (ScrollableHeight <= 0) return;
        if (IsInsideHorizontallyScrollableSegmentedControl(e.OriginalSource, this)) return;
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

    internal static bool IsInsideHorizontallyScrollableSegmentedControl(object? originalSource, DependencyObject boundary)
    {
        var current = originalSource as DependencyObject;
        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is PluginSegmentedControl segmented)
                return segmented.Child is ScrollViewer sv && sv.ScrollableWidth > 0.5;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    public void ScrollToHomeIfChanged()
    {
        if (!_reset) return;
        _reset = false;
        BeginAnimation(WheelOffsetProperty, null);
        SetValue(WheelOffsetProperty, 0d);
        ScrollToHome();
    }

    public static Brush Tone(string? tone, bool light) => tone switch
    {
        "ok" => light ? Brushes.DarkGreen : Brushes.MediumAquamarine,
        "warning" or "warn" => light ? Brushes.SaddleBrown : Brushes.Khaki,
        "error" or "critical" or "danger" => light ? Brushes.Firebrick : Brushes.LightSalmon,
        _ => light ? Brushes.DarkSlateBlue : Brushes.LightSkyBlue
    };

    private Brush Muted => Light ? Brushes.DimGray : Brushes.Silver;
    private TextBlock Label(string? text, double size = 12, bool muted = false) =>
        new() { Text = text ?? "", TextWrapping = TextWrapping.Wrap, FontSize = size,
            Foreground = muted ? Muted : Foreground, VerticalAlignment = VerticalAlignment.Center };

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly SolidColorBrush PillLightSelectedBg = FreezeBrush(0xFF, 0x1D, 0x1D, 0x1F);
    private static readonly SolidColorBrush PillDarkSelectedBg = FreezeBrush(0xFF, 0xF2, 0xF0, 0xE8);
    private static readonly SolidColorBrush PillDarkSelectedFg = FreezeBrush(0xFF, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush PillLightIdleBg = FreezeBrush(0x10, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush PillDarkIdleBg = FreezeBrush(0x16, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush PillLightBorder = FreezeBrush(0x22, 0x14, 0x14, 0x13);
    private static readonly SolidColorBrush PillDarkBorder = FreezeBrush(0x24, 0xFF, 0xFF, 0xFF);

    private static readonly ControlTemplate PillButtonTemplate = BuildPillButtonTemplate();

    private static ControlTemplate BuildPillButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private Button Command(string title, string id, Action<string> action, bool selected = false)
    {
        var label = Label(title);
        if (selected) label.Foreground = Light ? Brushes.White : PillDarkSelectedFg;
        var button = new Button
        {
            Content = label, MaxWidth = 320, Padding = new Thickness(11, 4, 11, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 3, 6, 3), Cursor = Cursors.Hand,
            Background = selected
                ? (Light ? PillLightSelectedBg : PillDarkSelectedBg)
                : (Light ? PillLightIdleBg : PillDarkIdleBg),
            BorderThickness = new Thickness(selected ? 0 : 1),
            BorderBrush = Light ? PillLightBorder : PillDarkBorder,
            Template = PillButtonTemplate,
        };
        button.Click += (_, e) => { e.Handled = true; action(id); };
        return button;
    }

    public void Update(PluginView view, IReadOnlyList<PluginView> enabled, bool light)
    {
        var changed = _language != Loc.Current || Light != light || _selected != view.Id || _package != view.PackageDirectory;
        _reset |= _selected != view.Id;
        Light = light;
        _language = Loc.Current;
        Foreground = light ? Brushes.Black : Brushes.WhiteSmoke;
        _selected = view.Id;
        _package = view.PackageDirectory;
        var entries = enabled.Select(x => (x.Id, x.Name)).ToArray();
        if (entries.Length > 1)
        {
            _tabs.Visibility = Visibility.Visible;
            _tabs.SetItems(entries, view.Id, light, animate: !changed);
        }
        else
        {
            _tabs.Visibility = Visibility.Collapsed;
        }

        var sample = view.Freshness == PluginFreshness.Expired ? null : view.Snapshot;
        var stale = view.Freshness != PluginFreshness.Fresh;
        _rows.Opacity = stale ? 0.65 : 1;
        var index = 0;
        if (sample is { Blocks.Length: > 0 })
        {
            foreach (var block in sample.Blocks)
                if (!stale || block is not PluginActions) Patch(index++, block, changed);
            if (view.Status != null) Patch(index++, new PluginText(view.Status, true), changed);
        }
        else Patch(index++, new PluginText(view.Status ?? sample?.Summary ?? Loc.Pick("No current data", "暂无有效数据"), false), changed);
        while (_rows.Children.Count > index) _rows.Children.RemoveAt(index);

        var time = (view.LastObservedAt ?? view.Snapshot?.ObservedAt)?.ToLocalTime().ToString("g");
        _age.Text = stale && time != null ? Loc.Pick($"Last updated {time}", $"上次更新于 {time}") : "";
        _age.Visibility = _age.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _age.Foreground = _source.Foreground = Muted;
        _source.Text = $"{view.Name}  ·  {view.Source}";
        var retry = stale && view.AllowRetry;
        if (changed || _footer.Children.Count != (retry ? 3 : 2))
        {
            _footer.Children.Clear();
            _footer.Children.Add(_age);
            if (retry) _footer.Children.Add(Command(view.Id == CodexPackage.Id
                ? Loc.Pick("Refresh", "立即刷新") : Loc.Pick("Check again", "重新检查"), view.Id, _retry));
            _footer.Children.Add(_source);
        }
    }

    private void Patch(int i, PluginBlock block, bool force)
    {
        if (i < _rows.Children.Count)
        {
            var row = (FrameworkElement)_rows.Children[i];
            if (!force && SameBlock(row.Tag, block)) return;
            if (!force && row is ProgressRow progress && block is PluginProgress value)
            {
                progress.Update(value, Light);
                return;
            }
            _rows.Children.RemoveAt(i);
        }
        FrameworkElement element = block switch
        {
            PluginHeader heading => Header(heading),
            PluginProgress p => new ProgressRow(p, Light),
            PluginText text => Label(text.Content, 12, text.Muted),
            PluginActions actions when !actions.Items.IsEmpty => ActionRow(actions),
            _ => throw new InvalidOperationException("Unsupported validated block.")
        };
        element.Tag = block;
        element.Margin = new Thickness(0, i == 0 ? 0 : 10, 4, 0);
        _rows.Children.Insert(i, element);
    }

    private static bool SameBlock(object? existing, PluginBlock next)
    {
        if (existing is PluginActions prevActions && next is PluginActions nextActions)
            return prevActions.Items.SequenceEqual(nextActions.Items);
        return Equals(existing, next);
    }

    private WrapPanel ActionRow(PluginActions actions)
    {
        var panel = new WrapPanel();
        var count = 0;
        foreach (var item in actions.Items)
        {
            if (count >= 3) break;
            if (item.Id == "refresh")
            {
                panel.Children.Add(Command(Loc.Pick("Refresh", "立即刷新"), _selected!, _retry));
                count++;
            }
            else if (_invokeAction is not null)
            {
                var actionId = item.Id;
                panel.Children.Add(Command(item.Label, _selected!, id => _invokeAction(id, actionId)));
                count++;
            }
            else
            {
                panel.Children.Add(Command(item.Label, _selected!, _retry));
                count++;
            }
        }
        return panel;
    }

    private DockPanel Header(PluginHeader header)
    {
        var panel = new DockPanel();
        if (header.Icon is { } icon)
        {
            if (icon is "gauge" or "clock" or "info" or "book")
            {
                var glyph = Label(icon switch
                {
                    "gauge" => "\uE9D9",
                    "clock" => "\uE823",
                    "book" => "\uE736",
                    _ => "\uE946",
                }, 18);
                glyph.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                glyph.Margin = new Thickness(0, 0, 10, 0);
                panel.Children.Add(glyph);
            }
            else if (_package is not null && PluginIconLoader.LoadPng(_package, icon) is { } png)
                panel.Children.Add(new Image { Source = png, Height = 18, Width = 18, Margin = new Thickness(0, 0, 10, 0) });
        }
        if (header.Badge is { } badge)
        {
            var label = Label(badge.Text);
            label.Foreground = Tone(badge.Tone, Light);
            label.MaxWidth = 100;
            DockPanel.SetDock(label, Dock.Right);
            panel.Children.Add(label);
        }
        var title = Label(header.Title, 15);
        title.FontWeight = FontWeights.SemiBold;
        var stack = new StackPanel { Children = { title } };
        if (header.Subtitle is not null) stack.Children.Add(Label(header.Subtitle, 11, true));
        panel.Children.Add(stack);
        return panel;
    }

    internal sealed class ProgressRow : StackPanel
    {
        private readonly TextBlock _label = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _caption = new() { FontSize = 12, MaxWidth = 220, TextWrapping = TextWrapping.Wrap };
        internal readonly ProgressBar Bar = new() { Minimum = 0, Maximum = 1, Height = 5,
            BorderThickness = new Thickness(0), Margin = new Thickness(0, 5, 0, 0) };

        public ProgressRow(PluginProgress value, bool light)
        {
            DockPanel.SetDock(_caption, Dock.Right);
            Children.Add(new DockPanel { Children = { _caption, _label } });
            Children.Add(Bar);
            Update(value, light);
        }

        public void Update(PluginProgress value, bool light)
        {
            Tag = value;
            _label.Text = value.Label;
            _caption.Text = value.ValueText ?? $"{value.Value:0%}";
            Bar.Value = value.Value;
            Bar.Foreground = Tone(value.Tone, light);
            Bar.Background = light ? Brushes.Gainsboro : Brushes.DarkSlateGray;
        }
    }
}
