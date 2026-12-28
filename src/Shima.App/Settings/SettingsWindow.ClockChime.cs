using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Shima.Core;
using Shima.Providers;

namespace Shima.Settings;

public partial class SettingsWindow
{
    private static readonly ClockChimeIntervalMode[] ClockChimeIntervalOptions =
    [
        ClockChimeIntervalMode.Hourly,
        ClockChimeIntervalMode.HalfHourly,
        ClockChimeIntervalMode.QuarterHourly,
        ClockChimeIntervalMode.CustomOnly,
    ];

    private static readonly Brush ChimeChipEnabledBgBrush = Frozen(0xFF, 0xFA, 0xF9, 0xF5);
    private static readonly Brush ChimeChipDisabledBgBrush = Frozen(0xFF, 0xF1, 0xEE, 0xE4);
    private static readonly Brush ChimeChipBorderBrush = Frozen(0xFF, 0xDF, 0xDC, 0xD0);
    private static readonly Brush ChimeChipDisabledBorderBrush = Frozen(0xFF, 0xE6, 0xE3, 0xD7);
    private static readonly Brush ChimeChipDotOnBrush = Frozen(0xFF, 0x1F, 0x9D, 0x4D);
    private static readonly Brush ChimeChipDotOffBrush = Frozen(0xFF, 0xB5, 0xB1, 0xA4);
    private static readonly Brush ChimeChipTimeOnBrush = Frozen(0xFF, 0x14, 0x14, 0x13);
    private static readonly Brush ChimeChipTimeOffBrush = Frozen(0xFF, 0x8A, 0x87, 0x7E);
    private static readonly Brush ChimeChipNoteBrush = Frozen(0xFF, 0x5E, 0x5D, 0x59);
    private static readonly Brush ChimeChipRemoveBrush = Frozen(0xFF, 0x7A, 0x78, 0x70);

    private SlidingSegmentStrip<ClockChimeIntervalMode>? _clockChimeIntervalSeg;
    private bool _syncingClockChime;
    private string _clockChimeChipsSignature = string.Empty;
    private readonly List<(Button ToggleBtn, Button RemoveBtn)> _clockChimeChipButtons = [];

    private bool HasClockChimeProviderToggle()
    {
        for (var i = 0; i < _bridge.Providers.Count; i++)
        {
            if (string.Equals(_bridge.Providers[i].Id, ClockProvider.ChimeToggleId, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool IsClockChimeSectionVisible()
        => HasClockChimeProviderToggle() && _bridge.IsProviderEnabled(ClockProvider.ChimeToggleId);

    private void BuildClockChimeSegmentStrip(FontFamily uiFont, Style? cellStyle)
    {
        _clockChimeIntervalSeg ??= new SlidingSegmentStrip<ClockChimeIntervalMode>(
            ClockChimeIntervalSegRoot,
            ClockChimeIntervalOptions,
            Loc.Settings.ClockChimeIntervalOptionLabel,
            picked =>
            {
                if (_loading || _syncingClockChime) return;
                _bridge.ApplyClockChimeInterval(picked);
                SyncClockChimeControls(forceFields: false);
            },
            uiFont,
            RetentionSegPadding,
            CompactRetentionFontSize,
            6.5,
            cellStyle);
    }

    private void WireClockChimeEvents()
    {
        SystemDrawer.Expanded += (_, _) =>
        {
            SyncClockChimeControls(forceFields: false);
            RefreshSegmentLabelsAndPosition(animate: false);
        };

        ClockChimeIntervalSegRoot.SizeChanged += (_, _) =>
        {
            if (PageModules.Visibility == Visibility.Visible && ClockChimeSection.Visibility == Visibility.Visible)
                _clockChimeIntervalSeg?.ApplyCurrent(animate: false);
        };

        Toggle(ClockChimeWindowBox, enabled =>
        {
            if (_syncingClockChime) return;
            _bridge.ApplyClockChimeActiveWindow(enabled, _bridge.ClockChimeStartMinutes, _bridge.ClockChimeEndMinutes);
            SyncClockChimeControls(forceFields: false);
        });

        ClockChimeStartBox.LostFocus += (_, _) => CommitClockChimeWindowBounds();
        ClockChimeStartBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitClockChimeWindowBounds();
            e.Handled = true;
        };

        ClockChimeEndBox.LostFocus += (_, _) => CommitClockChimeWindowBounds();
        ClockChimeEndBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitClockChimeWindowBounds();
            e.Handled = true;
        };

        ClockChimeTimeInput.TextChanged += (_, _) =>
        {
            ClockChimeTimePlaceholder.Visibility = string.IsNullOrEmpty(ClockChimeTimeInput.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ClearClockChimeError();
        };
        ClockChimeLabelInput.TextChanged += (_, _) =>
        {
            ClockChimeLabelPlaceholder.Visibility = string.IsNullOrEmpty(ClockChimeLabelInput.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        };

        ClockChimeTimeInput.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            TryAddCustomChimeFromInputs();
            e.Handled = true;
        };
        ClockChimeLabelInput.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            TryAddCustomChimeFromInputs();
            e.Handled = true;
        };

        ClockChimeAddButton.Click += (_, _) => TryAddCustomChimeFromInputs();
        ClockChimePreviewButton.Click += (_, _) => _bridge.ApplyPreviewClockChime();
    }

    private void CommitPendingClockChimeInput()
    {
        if (ClockChimeStartBox.IsKeyboardFocusWithin || ClockChimeEndBox.IsKeyboardFocusWithin)
            CommitClockChimeWindowBounds();
    }

    private void SyncClockChimeControls(bool forceFields)
    {
        var visible = IsClockChimeSectionVisible();
        ClockChimeSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;

        var interval = _bridge.ClockChimeInterval;
        var windowOn = _bridge.ClockChimeActiveWindowEnabled;
        var startMin = _bridge.ClockChimeStartMinutes;
        var endMin = _bridge.ClockChimeEndMinutes;
        var customTimes = _bridge.ClockChimeCustomTimes;

        _syncingClockChime = true;
        try
        {
            ClockChimePreviewButton.Visibility = _bridge.PreviewClockChime is not null
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (_clockChimeIntervalSeg is not null)
            {
                var shouldAnimate = _activeTab == TabModules && SystemDrawer.IsExpanded && IsLoaded;
                if (_clockChimeIntervalSeg.Current != interval)
                    _clockChimeIntervalSeg.Select(interval, animate: shouldAnimate, Dispatcher, () => _isClosed);
                else if (shouldAnimate)
                    _clockChimeIntervalSeg.ApplyCurrent(animate: false);
            }

            var showWindowRow = interval != ClockChimeIntervalMode.CustomOnly;
            ClockChimeActiveWindowRow.Visibility = showWindowRow ? Visibility.Visible : Visibility.Collapsed;
            ClockChimeWindowBox.IsChecked = windowOn;
            ClockChimeRangeInputsPanel.Visibility = showWindowRow && windowOn ? Visibility.Visible : Visibility.Collapsed;

            if (forceFields || !ClockChimeStartBox.IsKeyboardFocusWithin)
                ClockChimeStartBox.Text = ClockChimeHelper.FormatTime24(startMin);
            if (forceFields || !ClockChimeEndBox.IsKeyboardFocusWithin)
                ClockChimeEndBox.Text = ClockChimeHelper.FormatTime24(endMin);

            ClockChimeActiveWindowHintText.Text = !windowOn
                ? Loc.Settings.ClockChimeActiveWindowAllDay
                : ClockChimeHelper.IsOvernightWindow(startMin, endMin)
                    ? Loc.Settings.ClockChimeActiveWindowOvernightHint
                    : Loc.Settings.ClockChimeActiveWindowRangeHint;

            ClockChimeCustomTimesHintText.Text = customTimes.Count > 0
                ? Loc.Settings.ClockChimeCustomTimesCount(customTimes.Count, ClockChimeHelper.MaxCustomChimes)
                : Loc.Settings.ClockChimeCustomTimesHint;

            var showEmptyCustomOnly = interval == ClockChimeIntervalMode.CustomOnly && customTimes.Count == 0;
            ClockChimeEmptyHintBorder.Visibility = showEmptyCustomOnly ? Visibility.Visible : Visibility.Collapsed;

            ClockChimeTimePlaceholder.Visibility = string.IsNullOrEmpty(ClockChimeTimeInput.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ClockChimeLabelPlaceholder.Visibility = string.IsNullOrEmpty(ClockChimeLabelInput.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

            RebuildClockChimeChips(customTimes, forceRebuild: forceFields);
        }
        finally
        {
            _syncingClockChime = false;
        }
    }

    private void LocalizeClockChimeControls()
    {
        ClockChimeTitleText.Text = Loc.Settings.ClockChimeTitle;
        ClockChimeHintText.Text = Loc.Settings.ClockChimeHint;
        ClockChimePreviewButton.Content = Loc.Settings.ClockChimePreviewButton;
        ClockChimePreviewButton.ToolTip = Loc.Settings.ClockChimePreviewTooltip;
        ClockChimeIntervalLabelText.Text = Loc.Settings.ClockChimeIntervalLabel;
        ClockChimeActiveWindowLabelText.Text = Loc.Settings.ClockChimeActiveWindowLabel;
        ClockChimeCustomTimesLabelText.Text = Loc.Settings.ClockChimeCustomTimesLabel;
        ClockChimeTimePlaceholder.Text = Loc.Settings.ClockChimeTimePlaceholder;
        ClockChimeLabelPlaceholder.Text = Loc.Settings.ClockChimeLabelPlaceholder;
        ClockChimeAddButton.Content = Loc.Settings.ClockChimeAddButton;
        ClockChimeEmptyHintText.Text = Loc.Settings.ClockChimeEmptyCustomOnlyHint;

        _clockChimeChipsSignature = string.Empty;
        SyncClockChimeControls(forceFields: false);
    }

    private void SyncClockChimeAccessibility()
    {
        AutomationProperties.SetName(ClockChimePreviewButton, Loc.Settings.ClockChimePreviewButton);
        AutomationProperties.SetHelpText(ClockChimePreviewButton, Loc.Settings.ClockChimePreviewTooltip);
        _clockChimeIntervalSeg?.SetAccessibility(Loc.Settings.ClockChimeIntervalLabel, Loc.Settings.ClockChimeHint);
        AutomationProperties.SetName(ClockChimeWindowBox, Loc.Settings.ClockChimeActiveWindowLabel);
        AutomationProperties.SetHelpText(ClockChimeWindowBox, Loc.Settings.ClockChimeActiveWindowRangeHint);
        AutomationProperties.SetName(ClockChimeStartBox, Loc.Settings.ClockChimeStartTimeName);
        AutomationProperties.SetName(ClockChimeEndBox, Loc.Settings.ClockChimeEndTimeName);
        AutomationProperties.SetName(ClockChimeTimeInput, Loc.Settings.ClockChimeCustomTimesLabel);
        AutomationProperties.SetHelpText(ClockChimeTimeInput, Loc.Settings.ClockChimeInvalidTimeError);
        AutomationProperties.SetName(ClockChimeLabelInput, Loc.Settings.ClockChimeLabelPlaceholder);
        AutomationProperties.SetName(ClockChimeAddButton, Loc.Settings.ClockChimeAddButton);
    }

    private void CommitClockChimeWindowBounds()
    {
        if (_loading || _syncingClockChime) return;

        var startValid = ClockChimeHelper.TryParseTimeOfDay(ClockChimeStartBox.Text, out var sh, out var sm);
        var endValid = ClockChimeHelper.TryParseTimeOfDay(ClockChimeEndBox.Text, out var eh, out var em);

        if (!startValid || !endValid)
        {
            ShowClockChimeError(Loc.Settings.ClockChimeInvalidTimeError);
            SyncClockChimeControls(forceFields: true);
            return;
        }

        ClearClockChimeError();
        var startMin = sh * 60 + sm;
        var endMin = eh * 60 + em;
        _bridge.ApplyClockChimeActiveWindow(_bridge.ClockChimeActiveWindowEnabled, startMin, endMin);
        SyncClockChimeControls(forceFields: true);
    }

    private void TryAddCustomChimeFromInputs()
    {
        if (_loading || _syncingClockChime) return;

        if (!ClockChimeHelper.TryParseTimeOfDay(ClockChimeTimeInput.Text, out var hour, out var minute))
        {
            ShowClockChimeError(Loc.Settings.ClockChimeInvalidTimeError);
            return;
        }

        var label = ClockChimeHelper.SanitizeLabel(ClockChimeLabelInput.Text);
        var current = _bridge.ClockChimeCustomTimes;
        var next = new List<CustomChimeEntry>(current.Count + 1);
        var replaced = false;

        for (var i = 0; i < current.Count; i++)
        {
            var entry = current[i];
            if (entry.Hour == hour && entry.Minute == minute)
            {
                next.Add(new CustomChimeEntry(hour, minute, label, enabled: true));
                replaced = true;
            }
            else
            {
                next.Add(entry);
            }
        }

        if (!replaced)
        {
            if (current.Count >= ClockChimeHelper.MaxCustomChimes)
            {
                ShowClockChimeError(Loc.Settings.ClockChimeLimitReachedError(ClockChimeHelper.MaxCustomChimes));
                return;
            }
            next.Add(new CustomChimeEntry(hour, minute, label, enabled: true));
        }

        ClearClockChimeError();
        _bridge.ApplyClockChimeCustomTimes(next);
        ClockChimeTimeInput.Clear();
        ClockChimeLabelInput.Clear();
        SyncClockChimeControls(forceFields: false);
    }

    private void ToggleCustomChimeEntry(int hour, int minute)
    {
        var current = _bridge.ClockChimeCustomTimes;
        var next = new List<CustomChimeEntry>(current.Count);
        var changed = false;
        for (var i = 0; i < current.Count; i++)
        {
            var entry = current[i];
            if (entry.Hour == hour && entry.Minute == minute)
            {
                next.Add(entry with { Enabled = !entry.Enabled });
                changed = true;
            }
            else
            {
                next.Add(entry);
            }
        }
        if (!changed) return;

        ClearClockChimeError();
        _bridge.ApplyClockChimeCustomTimes(next);
        SyncClockChimeControls(forceFields: false);
    }

    private void RemoveCustomChimeEntry(int hour, int minute)
    {
        var current = _bridge.ClockChimeCustomTimes;
        var next = new List<CustomChimeEntry>(current.Count);
        var removed = false;
        for (var i = 0; i < current.Count; i++)
        {
            var entry = current[i];
            if (entry.Hour == hour && entry.Minute == minute)
            {
                removed = true;
                continue;
            }
            next.Add(entry);
        }
        if (!removed) return;

        ClearClockChimeError();
        _bridge.ApplyClockChimeCustomTimes(next);
        SyncClockChimeControls(forceFields: false);
    }

    private void ShowClockChimeError(string message)
    {
        ClockChimeErrorText.Text = message;
        ClockChimeErrorText.Visibility = Visibility.Visible;
    }

    private void ClearClockChimeError()
    {
        ClockChimeErrorText.Visibility = Visibility.Collapsed;
        ClockChimeErrorText.Text = string.Empty;
    }

    private void RebuildClockChimeChips(IReadOnlyList<CustomChimeEntry> entries, bool forceRebuild)
    {
        var sigBuilder = new StringBuilder(entries.Count * 16);
        sigBuilder.Append(Loc.Current).Append('|');
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            sigBuilder.Append(e.Time24).Append(':').Append(e.Enabled ? '1' : '0').Append(':').Append(e.Label ?? "").Append(';');
        }
        var sig = sigBuilder.ToString();
        if (!forceRebuild && string.Equals(sig, _clockChimeChipsSignature, StringComparison.Ordinal))
            return;

        _clockChimeChipsSignature = sig;
        ClockChimeChipsPanel.Children.Clear();
        _clockChimeChipButtons.Clear();

        if (entries.Count == 0)
        {
            ClockChimeChipsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        ClockChimeChipsPanel.Visibility = Visibility.Visible;
        var uiFont = ResolveUiFont();
        var toggleTip = Loc.Settings.ClockChimeToggleChipTooltip;
        var removeTip = Loc.Settings.ClockChimeRemoveChipTooltip;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var h = entry.Hour;
            var m = entry.Minute;

            var innerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var toggleContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            toggleContent.Children.Add(new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = entry.Enabled ? ChimeChipDotOnBrush : ChimeChipDotOffBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            });
            toggleContent.Children.Add(new TextBlock
            {
                Text = entry.Time24,
                FontFamily = uiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = entry.Enabled ? ChimeChipTimeOnBrush : ChimeChipTimeOffBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (!string.IsNullOrWhiteSpace(entry.Label))
            {
                toggleContent.Children.Add(new TextBlock
                {
                    Text = $" · {entry.Label}",
                    FontFamily = uiFont,
                    FontSize = 11,
                    Foreground = entry.Enabled ? ChimeChipNoteBrush : ChimeChipTimeOffBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 140,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }

            var toggleBtn = new Button
            {
                Content = toggleContent,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2, 1, 4, 1),
                Cursor = Cursors.Hand,
                ToolTip = toggleTip,
                Template = CreateFlatChipButtonTemplate(),
            };
            var chipName = string.IsNullOrWhiteSpace(entry.Label) ? entry.Time24 : $"{entry.Time24} {entry.Label}";
            AutomationProperties.SetName(toggleBtn, chipName);
            AutomationProperties.SetHelpText(toggleBtn, toggleTip);
            toggleBtn.Click += (_, _) => ToggleCustomChimeEntry(h, m);

            var removeBtn = new Button
            {
                Content = new TextBlock
                {
                    Text = "×",
                    FontFamily = uiFont,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = ChimeChipRemoveBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Width = 18,
                Height = 18,
                Cursor = Cursors.Hand,
                ToolTip = removeTip,
                Margin = new Thickness(2, 0, 0, 0),
                Template = CreateFlatChipButtonTemplate(),
            };
            AutomationProperties.SetName(removeBtn, $"{removeTip} {entry.Time24}");
            removeBtn.Click += (_, _) => RemoveCustomChimeEntry(h, m);

            innerRow.Children.Add(toggleBtn);
            innerRow.Children.Add(removeBtn);

            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = entry.Enabled ? ChimeChipEnabledBgBrush : ChimeChipDisabledBgBrush,
                BorderBrush = entry.Enabled ? ChimeChipBorderBrush : ChimeChipDisabledBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3, 4, 3),
                Margin = new Thickness(0, 0, 6, 6),
                Child = innerRow,
            };

            _clockChimeChipButtons.Add((toggleBtn, removeBtn));
            ClockChimeChipsPanel.Children.Add(chip);
        }
    }

    private static ControlTemplate CreateFlatChipButtonTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(Border));
        factory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        factory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        factory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding(nameof(Control.Padding))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
        });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.AppendChild(presenter);
        return new ControlTemplate(typeof(Button)) { VisualTree = factory };
    }

    internal int GetClockChimeChipCountForTest() => _clockChimeChipButtons.Count;

    internal void AddCustomChimeForTest(string timeText, string? label = null)
    {
        ClockChimeTimeInput.Text = timeText;
        ClockChimeLabelInput.Text = label ?? string.Empty;
        TryAddCustomChimeFromInputs();
    }

    internal void ToggleClockChimeChipForTest(int index)
        => _clockChimeChipButtons[index].ToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal void RemoveClockChimeChipForTest(int index)
        => _clockChimeChipButtons[index].RemoveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
