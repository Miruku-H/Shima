using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Providers;

namespace Shima;

public partial class IslandWindow
{
    private DispatcherTimer? _expandedClockTimer;
    private (DateTime Date, TimeSpan Offset, TimeZoneInfo Zone, UiLanguage Language)? _clockDetails;
    private bool _expandedClockRamHovering;
    private bool _expandedClockRamPressed;

    // 离屏渲染与回归共用同一套本地时间转换，无需改系统时间或时区。
    internal Func<(DateTimeOffset UtcNow, TimeZoneInfo Zone)>? ExpandedClockSourceForTest { get; set; }
    internal bool IsExpandedClockRunningForTest => _expandedClockTimer?.IsEnabled == true;
    internal bool IsExpandedClockRamButtonVisible => ClockRamCleanButton.Visibility == Visibility.Visible;
    internal double PillWidthForTest => _pillWidth;

    private bool IsClockRamEnabled => _pluginHost?.RamCleaner is { Enabled: true };

    private void WireClockRamButtonInteractions()
    {
        ClockRamCleanButton.MouseEnter += (_, _) =>
        {
            _expandedClockRamHovering = true;
            UpdateClockRamButtonVisuals();
        };
        ClockRamCleanButton.MouseLeave += (_, _) =>
        {
            _expandedClockRamHovering = false;
            _expandedClockRamPressed = false;
            UpdateClockRamButtonVisuals();
        };
        ClockRamCleanButton.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _islandBodyPressed = false;
            _expandedClockRamPressed = true;
            UpdateClockRamButtonVisuals();
        };
        ClockRamCleanButton.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _islandBodyPressed = false;
            var wasPressed = _expandedClockRamPressed;
            _expandedClockRamPressed = false;
            UpdateClockRamButtonVisuals();
            if (wasPressed) _pluginHost?.RamCleaner.TryStartClean();
        };
    }

    private void SyncClockRamVisuals(bool resizePill = true)
    {
        if (_isClosed) return;
        UpdateClockRamButtonVisuals();
    }

    private void UpdateClockRamButtonVisuals()
    {
        var isClock = _activity?.ProviderId == "clock";
        var show = isClock && IsClockRamEnabled;

        ClockRamCleanButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var ram = _pluginHost!.RamCleaner;
        ClockRamCleanLabel.Text = ram.BuildExpandedButtonText();
        ClockRamCleanButton.ToolTip = ram.BuildTooltipText();

        var t = Math.Clamp(_lightSurface.Current, 0.0, 1.0);
        var pct = ram.CurrentMemory?.EffectiveLoadPercent ?? 0;
        var feedback = ram.IsShowingFeedback;
        var high = !feedback && !ram.IsCleaning && pct >= 85;

        ApplyClockRamPillBrush(ClockRamCleanButton, ClockRamCleanGlyph, ClockRamCleanLabel,
            t, _expandedClockRamHovering, _expandedClockRamPressed, feedback, high);
    }

    private static void ApplyClockRamPillBrush(
        System.Windows.Controls.Border button,
        System.Windows.Controls.TextBlock glyph,
        System.Windows.Controls.TextBlock label,
        double lightSurface,
        bool hovering,
        bool pressed,
        bool feedback,
        bool highLoad)
    {
        Color darkBg, lightBg, darkBorder, lightBorder, darkFg, lightFg;
        byte alphaDark = pressed ? (byte)0x38 : hovering ? (byte)0x2A : (byte)0x1C;
        byte alphaLight = pressed ? (byte)0x2E : hovering ? (byte)0x22 : (byte)0x14;

        if (feedback)
        {
            darkBg = Color.FromArgb(alphaDark, 0x34, 0xD3, 0x99);
            lightBg = Color.FromArgb(alphaLight, 0x10, 0x89, 0x5B);
            darkBorder = Color.FromArgb(0x5A, 0x34, 0xD3, 0x99);
            lightBorder = Color.FromArgb(0x48, 0x10, 0x89, 0x5B);
            darkFg = Color.FromArgb(0xFA, 0xA7, 0xF3, 0xD0);
            lightFg = Color.FromArgb(0xFF, 0x0F, 0x6D, 0x48);
        }
        else if (highLoad)
        {
            darkBg = Color.FromArgb(alphaDark, 0xFB, 0xBF, 0x24);
            lightBg = Color.FromArgb(alphaLight, 0xC2, 0x67, 0x0A);
            darkBorder = Color.FromArgb(0x5A, 0xFB, 0xBF, 0x24);
            lightBorder = Color.FromArgb(0x48, 0xC2, 0x67, 0x0A);
            darkFg = Color.FromArgb(0xFA, 0xFD, 0xE6, 0x8A);
            lightFg = Color.FromArgb(0xFF, 0x9A, 0x4D, 0x06);
        }
        else
        {
            darkBg = Color.FromArgb(alphaDark, 0xFF, 0xFF, 0xFF);
            lightBg = Color.FromArgb(alphaLight, 0x1D, 0x1D, 0x1F);
            darkBorder = Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF);
            lightBorder = Color.FromArgb(0x2B, 0x1D, 0x1D, 0x1F);
            darkFg = Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF);
            lightFg = Color.FromArgb(0xEB, 0x1D, 0x1D, 0x1F);
        }

        button.Background = LerpFrozenBrush(darkBg, lightBg, lightSurface);
        button.BorderBrush = LerpFrozenBrush(darkBorder, lightBorder, lightSurface);
        var fg = LerpFrozenBrush(darkFg, lightFg, lightSurface);
        glyph.Foreground = fg;
        label.Foreground = fg;
    }

    internal bool ClickExpandedClockRamButtonForTest()
    {
        if (!IsExpandedClockRamButtonVisible || _pluginHost is null) return false;
        return _pluginHost.RamCleaner.TryStartClean();
    }

    private void OnSystemTimeChanged()
    {
        if (_isClosed) return;
        // Windows 改时区后，不能继续使用 .NET 缓存的旧 Local。
        TimeZoneInfo.ClearCachedData();
        _clockProvider?.RefreshSystemTime();
        SyncExpandedClock();
    }

    private void SyncExpandedClock()
    {
        if (_isClosed) return;
        var isClock = _activity?.ProviderId == "clock";
        ExpandedClockLayout.Visibility = isClock ? Visibility.Visible : Visibility.Collapsed;
        ExpandedLayout.Visibility = isClock ? Visibility.Collapsed : Visibility.Visible;
        UpdateClockRamButtonVisuals();

        // 收起动画沿用最后一帧。隐藏、切卡或弹层盖住时不保留秒级唤醒。
        if (_renderingSuspended || !isClock || _expandedOpacity.Target <= 0 || (!IsVisible && ExpandedClockSourceForTest is null))
        {
            StopExpandedClock();
            return;
        }

        var wasRunning = _expandedClockTimer?.IsEnabled == true;
        if (_expandedClockTimer is null)
        {
            _expandedClockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _expandedClockTimer.Tick += (_, _) => SyncExpandedClock();
        }

        if (!wasRunning && IsClockRamEnabled)
        {
            _pluginHost!.RamCleaner.SetClockExpanded(true);
            UpdateClockRamButtonVisuals();
        }
        else if (!IsClockRamEnabled)
        {
            _pluginHost?.RamCleaner.SetClockExpanded(false);
        }

        var (utcNow, zone) = ExpandedClockSourceForTest?.Invoke() ?? (DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        var local = TimeZoneInfo.ConvertTime(utcNow, zone);
        ExpandedRollingClock.SetText(local.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            animate: wasRunning && !MotionPreferences.IsReducedMotion);

        var details = (local.Date, local.Offset, zone, Loc.Current);
        if (_clockDetails != details)
        {
            ExpandedClockDate.Text = ClockProvider.FormatExpandedDate(local);
            ExpandedClockOffset.Text = Loc.Pick("Local time · ", "本地时间 · ") + ClockProvider.FormatUtcOffset(local.Offset);
            ExpandedClockZone.Text = ClockProvider.FormatZoneName(zone);
            _clockDetails = details;
        }

        // 每次按实时时间重新对齐下一个秒边界，不累加调度延迟。
        _expandedClockTimer.Interval = TimeSpan.FromMilliseconds(1000 - local.Millisecond);
        _expandedClockTimer.Start();
    }

    private void StopExpandedClock()
    {
        _expandedClockTimer?.Stop();
        _pluginHost?.RamCleaner.SetClockExpanded(false);
    }
}
