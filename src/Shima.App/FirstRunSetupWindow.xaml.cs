using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Navigation;
using Shima.Core;
using Shima.Providers;

namespace Shima;

/// <summary>首次启动 3 项核心隐私开关的用户选择结果。</summary>
public readonly record struct FirstRunSetupChoices(
    bool LyricsEnabled,
    bool WeatherEnabled,
    bool ClipboardHistoryEnabled);

/// <summary>
/// 全新安装首次启动欢迎动画落定后展示一次的 3 项核心功能与隐私设置卡。
/// 遵循 Shima 暖米白宣纸美学（#F6F4EC / #FAF9F5 / #EFECE2 / #E8E6DC / #141413 / #5E5D59），
/// 尊重 <see cref="MotionPreferences.IsReducedMotion"/>，静止及关闭后严格 0% 空闲 CPU。
/// </summary>
public partial class FirstRunSetupWindow : Window
{
    private const int DwmwaTransitionsForceDisabled = 3;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    private static FirstRunSetupWindow? _current;

    private readonly AppConfig _config;
    private readonly SettingsBridge? _bridge;
    private bool _loading = true;
    private bool _confirmed;
    private bool _persistedShown;
    private bool _isClosed;

    internal bool IsClosedForTest => _isClosed;
    internal bool WasConfirmedForTest => _confirmed;
    internal FirstRunSetupChoices CurrentChoicesForTest => new(
        LyricsToggle.IsChecked == true,
        WeatherToggle.IsChecked == true,
        ClipboardToggle.IsChecked == true);

    internal static bool IsOpenForTest => _current is not null;

    public FirstRunSetupWindow(AppConfig config, SettingsBridge? bridge = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _bridge = bridge;

        InitializeComponent();
        FitToWorkArea();
        LoadInitialToggleStates();
        RefreshCopy();
        ApplyHighContrastIfNeeded();
        WireEvents();

        _loading = false;

        Loc.Changed += OnLanguageChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    /// <summary>
    /// 单实例弹出首次启动设置卡（仅在 <c>!config.FirstRunSetupShown</c> 且非只读配置时调用）。
    /// 若已打开则前置激活，关闭时自动清理引用。
    /// </summary>
    public static void ShowOnce(AppConfig config, SettingsBridge? bridge = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.FirstRunSetupShown || config.IsReadOnly) return;

        if (_current is not null)
        {
            if (_current.WindowState == WindowState.Minimized)
                _current.WindowState = WindowState.Normal;
            _current.Activate();
            return;
        }

        var window = new FirstRunSetupWindow(config, bridge);
        _current = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_current, window))
                _current = null;
        };

        window.Show();
        window.Activate();
    }

    internal static void CloseCurrentForTest()
    {
        var current = _current;
        if (current is not null && !current.IsClosedForTest)
            current.Close();
        _current = null;
    }

    /// <summary>
    /// 将 3 项首次启动开关实时应用到 <see cref="AppConfig"/> 与运行中的 <see cref="SettingsBridge"/> / Provider，
    /// 并立即将 <see cref="AppConfig.FirstRunSetupShown"/> 置为 <c>true</c> 持久化（无需重启）。
    /// </summary>
    internal static void ApplyChoices(AppConfig config, SettingsBridge? bridge, FirstRunSetupChoices choices)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.FirstRunSetupShown = true;
        config.LyricsEnabled = choices.LyricsEnabled;
        config.WeatherEnabled = choices.WeatherEnabled;
        config.ShelfEnabled = choices.ClipboardHistoryEnabled;

        if (bridge is not null)
        {
            if (choices.ClipboardHistoryEnabled && !config.IsProviderEnabled("clipboard"))
                bridge.SetProviderEnabled("clipboard", true);

            bridge.SetLyrics(choices.LyricsEnabled);
            bridge.SetWeather(choices.WeatherEnabled);
            bridge.SetShelfEnabled(choices.ClipboardHistoryEnabled);
            _ = config.TrySave(out _);
            bridge.NotifyChanged();
        }
        else
        {
            if (choices.ClipboardHistoryEnabled && !config.IsProviderEnabled("clipboard"))
                config.Providers["clipboard"] = true;
            _ = config.TrySave(out _);
        }
    }

    internal void ConfirmForTest() => OnConfirmClick();

    internal void DismissForTest() => CloseWindowCore();

    internal bool ClickOpenMeteoLinkForTest()
        => WeatherProvider.OpenAttributionUrl(WeatherProvider.OpenMeteoAttributionUrl);

    internal bool ClickOpenStreetMapLinkForTest()
        => WeatherProvider.OpenAttributionUrl(WeatherProvider.OpenStreetMapAttributionUrl);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDwmWindowAttributes();
    }

    private void ApplyDwmWindowAttributes()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var corner = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            var disableWin32Transitions = 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaTransitionsForceDisabled, ref disableWin32Transitions, sizeof(int));
        }
        catch
        {
            // 旧版 Windows 10 不支持 DWM 圆角属性时静默回退，不影响正常显示
        }
    }

    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        MaxWidth = Math.Max(420, work.Width - 36);
        MaxHeight = Math.Max(420, work.Height - 48);
    }

    private void LoadInitialToggleStates()
    {
        LyricsToggle.IsChecked = _config.LyricsEnabled;
        WeatherToggle.IsChecked = _config.WeatherEnabled;
        ClipboardToggle.IsChecked = _config.ShelfEnabled && _config.IsProviderEnabled("clipboard");
    }

    private void WireEvents()
    {
        HeaderDragBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && !IsDescendantOfButton(e.OriginalSource as DependencyObject))
            {
                try { DragMove(); } catch { }
            }
        };

        LanguageToggleButton.Click += (_, _) => ToggleLanguage();
        CloseWindowButton.Click += (_, _) => CloseWindowCore();
        ConfirmButton.Click += (_, _) => OnConfirmClick();

        WireSwitchAnimation(LyricsToggle);
        WireSwitchAnimation(WeatherToggle);
        WireSwitchAnimation(ClipboardToggle);

        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    private void WireSwitchAnimation(CheckBox box)
    {
        box.Checked += (_, _) =>
        {
            if (!_loading) AnimateSwitchKnob(box, turnedOn: true);
        };
        box.Unchecked += (_, _) =>
        {
            if (!_loading) AnimateSwitchKnob(box, turnedOn: false);
        };
    }

    private void AnimateSwitchKnob(CheckBox box, bool turnedOn)
    {
        if (MotionPreferences.IsReducedMotion || !IsLoaded)
            return;

        box.ApplyTemplate();
        if (box.Template?.FindName("Knob", box) is not Border knob)
            return;

        if (knob.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            knob.RenderTransform = tt;
        }

        if (turnedOn)
        {
            var anim = new DoubleAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-18.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(2.5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            anim.Completed += (_, _) => tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else
        {
            var anim = new DoubleAnimation
            {
                From = 18.0,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            anim.Completed += (_, _) => tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.XProperty, anim);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosed) return;

        if (MotionPreferences.IsReducedMotion)
        {
            OuterFrame.Opacity = 1.0;
            WindowScale.ScaleX = 1.0;
            WindowScale.ScaleY = 1.0;
        }
        else
        {
            OuterFrame.Opacity = 0.0;
            WindowScale.ScaleX = 0.98;
            WindowScale.ScaleY = 0.98;

            var dur = TimeSpan.FromMilliseconds(190);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var fade = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                OuterFrame.BeginAnimation(OpacityProperty, null);
                OuterFrame.Opacity = 1.0;
            };

            var scaleX = new DoubleAnimation(0.98, 1.0, dur) { EasingFunction = ease };
            scaleX.Completed += (_, _) =>
            {
                WindowScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                WindowScale.ScaleX = 1.0;
            };

            var scaleY = new DoubleAnimation(0.98, 1.0, dur) { EasingFunction = ease };
            scaleY.Completed += (_, _) =>
            {
                WindowScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                WindowScale.ScaleY = 1.0;
            };

            OuterFrame.BeginAnimation(OpacityProperty, fade);
            WindowScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            WindowScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        }

        Keyboard.Focus(ConfirmButton);
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWindowCore();
        }
    }

    private void ToggleLanguage()
    {
        var next = Loc.IsZh ? UiLanguage.En : UiLanguage.Zh;
        if (_bridge is not null)
        {
            _bridge.ApplyLanguage(next);
        }
        else
        {
            _config.Language = next;
            Loc.SetLanguage(next);
        }
    }

    private void OnLanguageChanged(UiLanguage language)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosed) RefreshCopy();
            });
            return;
        }
        RefreshCopy();
    }

    private void RefreshCopy()
    {
        Title = Loc.FirstRun.WindowTitle;
        EyebrowText.Text = Loc.FirstRun.Eyebrow;
        HeadingText.Text = Loc.FirstRun.Heading;
        SubtitleText.Text = Loc.FirstRun.Subtitle;

        LanguageToggleButton.Content = Loc.FirstRun.LanguageToggleLabel;
        LanguageToggleButton.ToolTip = Loc.FirstRun.LanguageToggleTooltip;
        CloseWindowButton.ToolTip = Loc.FirstRun.CloseTooltip;

        LyricsTitleText.Text = Loc.FirstRun.LyricsTitle;
        LyricsBadgeText.Text = Loc.FirstRun.LyricsBadge;
        LyricsDescText.Text = Loc.FirstRun.LyricsDesc;

        WeatherTitleText.Text = Loc.FirstRun.WeatherTitle;
        WeatherBadgeText.Text = Loc.FirstRun.WeatherBadge;
        WeatherDescPrefixRun.Text = Loc.FirstRun.WeatherDescBeforeOpenMeteo;
        WeatherDescMidRun.Text = Loc.FirstRun.WeatherDescBetweenLinks;
        WeatherDescSuffixRun.Text = Loc.FirstRun.WeatherDescAfterOsm;
        WeatherOpenMeteoHyperlink.ToolTip = Loc.Island.WeatherAttributionOpenMeteoTooltip;
        WeatherOpenStreetMapHyperlink.ToolTip = Loc.Island.WeatherAttributionOpenStreetMapTooltip;

        ClipboardTitleText.Text = Loc.FirstRun.ClipboardTitle;
        ClipboardBadgeText.Text = Loc.FirstRun.ClipboardBadge;
        ClipboardDescText.Text = Loc.FirstRun.ClipboardDesc;

        FooterNoteText.Text = Loc.FirstRun.FooterNote;
        ConfirmButton.Content = Loc.FirstRun.ConfirmButton;

        AutomationProperties.SetName(LyricsToggle, Loc.FirstRun.LyricsTitle);
        AutomationProperties.SetHelpText(LyricsToggle, Loc.FirstRun.LyricsDesc);
        AutomationProperties.SetName(WeatherToggle, Loc.FirstRun.WeatherTitle);
        AutomationProperties.SetHelpText(WeatherToggle, $"{Loc.FirstRun.WeatherDescBeforeOpenMeteo}Open-Meteo{Loc.FirstRun.WeatherDescBetweenLinks}OpenStreetMap{Loc.FirstRun.WeatherDescAfterOsm}");
        AutomationProperties.SetName(ClipboardToggle, Loc.FirstRun.ClipboardTitle);
        AutomationProperties.SetHelpText(ClipboardToggle, Loc.FirstRun.ClipboardDesc);
        AutomationProperties.SetName(LanguageToggleButton, Loc.FirstRun.LanguageToggleTooltip);
        AutomationProperties.SetName(CloseWindowButton, Loc.FirstRun.CloseTooltip);
        AutomationProperties.SetName(ConfirmButton, Loc.FirstRun.ConfirmButton);
    }

    private void ApplyHighContrastIfNeeded()
    {
        if (!SystemParameters.HighContrast) return;

        Background = SystemColors.WindowBrush;
        OuterFrame.Background = SystemColors.WindowBrush;
        OuterFrame.BorderBrush = SystemColors.WindowTextBrush;
        TogglesCard.Background = SystemColors.WindowBrush;
        TogglesCard.BorderBrush = SystemColors.WindowTextBrush;
        Foreground = SystemColors.WindowTextBrush;
        HeadingText.Foreground = SystemColors.WindowTextBrush;
        SubtitleText.Foreground = SystemColors.WindowTextBrush;
        EyebrowText.Foreground = SystemColors.WindowTextBrush;
        FooterNoteText.Foreground = SystemColors.WindowTextBrush;
        LyricsTitleText.Foreground = SystemColors.WindowTextBrush;
        WeatherTitleText.Foreground = SystemColors.WindowTextBrush;
        ClipboardTitleText.Foreground = SystemColors.WindowTextBrush;
        LyricsDescText.Foreground = SystemColors.WindowTextBrush;
        WeatherDescText.Foreground = SystemColors.WindowTextBrush;
        ClipboardDescText.Foreground = SystemColors.WindowTextBrush;
        ConfirmButton.Background = SystemColors.HighlightBrush;
        ConfirmButton.BorderBrush = SystemColors.HighlightBrush;
        ConfirmButton.Foreground = SystemColors.HighlightTextBrush;
    }

    private void OnAttributionHyperlinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        _ = WeatherProvider.OpenAttributionUrl(e.Uri?.AbsoluteUri);
    }

    private void OnConfirmClick()
    {
        if (_isClosed) return;
        _confirmed = true;
        _persistedShown = true;

        var choices = new FirstRunSetupChoices(
            LyricsToggle.IsChecked == true,
            WeatherToggle.IsChecked == true,
            ClipboardToggle.IsChecked == true);
        ApplyChoices(_config, _bridge, choices);

        CloseWindowCore();
    }

    private void MarkShownIfNotPersisted()
    {
        if (_persistedShown) return;
        _persistedShown = true;
        _config.FirstRunSetupShown = true;
        _ = _config.TrySave(out _);
    }

    private void CloseWindowCore()
    {
        if (_isClosed) return;
        MarkShownIfNotPersisted();
        _isClosed = true;
        try { Close(); } catch { }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        Loc.Changed -= OnLanguageChanged;
        MarkShownIfNotPersisted();
    }

    private static bool IsDescendantOfButton(DependencyObject? source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
