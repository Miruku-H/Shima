using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Shima.Core;

namespace Shima.Settings;

public partial class SettingsWindow
{
    private sealed record HotkeyRow(TextBox Box, TextBlock Label, TextBlock Status, Button Clear);
    private readonly Dictionary<HotkeyKind, HotkeyRow> _hotkeyRows = [];
    private HotkeyKind? _selectedHotkeyKind;

    private void WireHotkeys()
    {
        _hotkeyRows.Add(HotkeyKind.Expand, new(ExpandHotkeyBox, ExpandHotkeyLabelText, ExpandHotkeyStatus, ClearExpandHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Dot, new(DotHotkeyBox, DotHotkeyLabelText, DotHotkeyStatus, ClearDotHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Clipboard, new(ClipboardHotkeyBox, ClipboardHotkeyLabelText, ClipboardHotkeyStatus, ClearClipboardHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Files, new(FilesHotkeyBox, FilesHotkeyLabelText, FilesHotkeyStatus, ClearFilesHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Plugins, new(PluginsHotkeyBox, PluginsHotkeyLabelText, PluginsHotkeyStatus, ClearPluginsHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Settings, new(SettingsHotkeyBox, SettingsHotkeyLabelText, SettingsHotkeyStatus, ClearSettingsHotkeyButton));
        _hotkeyRows.Add(HotkeyKind.Hide, new(HideHotkeyBox, HideHotkeyLabelText, HideHotkeyStatus, ClearHideHotkeyButton));

        foreach (var (kind, row) in _hotkeyRows)
        {
            var captured = kind;
            row.Box.GotKeyboardFocus += (_, _) => SelectHotkeyField(captured);
            row.Box.PreviewMouseLeftButtonDown += (_, _) => SelectHotkeyField(captured);
            row.Box.PreviewKeyDown += (_, e) => CaptureHotkey(captured, e);
            row.Clear.Click += (_, _) => ApplyHotkey(captured, string.Empty);
        }

        HotkeyRightDoubleClickButton.Click += (_, _) => ApplySpecialHotkey(Hotkey.IslandRightDoubleClickToken);

        ResetHotkeysButton.Click += (_, _) =>
        {
            _testTimeout.Stop();
            _awaitingTest = null;
            HotkeySpecialHintText.Visibility = Visibility.Collapsed;
            var ok = _bridge.ApplyResetSection(SettingsSection.Hotkeys);
            foreach (var kind in _hotkeyRows.Keys) ShowHotkey(kind);
            Status(ResetHotkeysFeedback, ok ? Loc.Pick("All shortcuts cleared.", "已清除全部快捷键。") : Loc.Settings.ResetFailed, ok);
        };
    }

    private void SelectHotkeyField(HotkeyKind kind)
    {
        _selectedHotkeyKind = kind;
        HotkeySpecialHintText.Visibility = Visibility.Collapsed;
    }

    private HotkeyKind? ResolveSelectedHotkeyKind()
    {
        foreach (var (kind, row) in _hotkeyRows)
        {
            if (row.Box.IsKeyboardFocusWithin)
                return kind;
        }
        return _selectedHotkeyKind;
    }

    private void ApplySpecialHotkey(string canonicalToken)
    {
        var target = ResolveSelectedHotkeyKind();
        if (target is null)
        {
            Status(HotkeySpecialHintText, Loc.Settings.HotkeySelectFieldFirst, ok: false);
            return;
        }

        HotkeySpecialHintText.Visibility = Visibility.Collapsed;
        ApplyHotkey(target.Value, canonicalToken);
    }

    internal void SelectHotkeyFieldForTest(HotkeyKind kind) => SelectHotkeyField(kind);

    internal void TriggerRightDoubleClickSpecialButtonForTest() => ApplySpecialHotkey(Hotkey.IslandRightDoubleClickToken);

    internal string GetHotkeyBoxTextForTest(HotkeyKind kind) => _hotkeyRows[kind].Box.Text;

    internal string GetHotkeyStatusTextForTest(HotkeyKind kind) => _hotkeyRows[kind].Status.Text;

    internal string GetHotkeySpecialHintTextForTest() =>
        HotkeySpecialHintText.Visibility == Visibility.Visible ? HotkeySpecialHintText.Text : string.Empty;

    private void LocalizeHotkeys()
    {
        HotkeysDrawer.Header = Loc.Settings.NavHotkeys;
        HotkeysCardHintText.Text = Loc.Settings.HotkeysCardHint;
        HotkeySpecialKeysLabel.Text = Loc.Settings.HotkeySpecialKeysLabel;
        HotkeyRightDoubleClickButton.Content = Loc.Settings.HotkeyIslandRightDoubleClick;
        HotkeyRightDoubleClickButton.ToolTip = Loc.Settings.HotkeyRightDoubleClickTooltip;
        AutomationProperties.SetName(HotkeyRightDoubleClickButton, Loc.Settings.HotkeyIslandRightDoubleClick);
        AutomationProperties.SetHelpText(HotkeyRightDoubleClickButton, Loc.Settings.HotkeyRightDoubleClickTooltip);
        HotkeySpecialHintText.Visibility = Visibility.Collapsed;
        ResetHotkeysButton.Content = Loc.Settings.ResetHotkeys;
        ResetHotkeysFeedback.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(ResetHotkeysButton, Loc.Settings.ResetHotkeys);
        AutomationProperties.SetHelpText(ResetHotkeysButton, Loc.Settings.ResetHotkeysHint);
        foreach (var (kind, row) in _hotkeyRows)
        {
            var title = Hotkey.DisplayName(kind);
            row.Label.Text = title;
            row.Box.ToolTip = Loc.Settings.HotkeyBoxTooltip;
            AutomationProperties.SetName(row.Box, title);
            AutomationProperties.SetHelpText(row.Box, Loc.Settings.HotkeysCardHint);
            row.Clear.Content = Loc.Settings.ClearHotkey;
            AutomationProperties.SetName(row.Clear, Loc.Pick($"Clear shortcut for {title}", $"清除「{title}」快捷键"));
            if (kind != _awaitingTest) ShowHotkey(kind);
            else
            {
                var currentRaw = _bridge.HotkeyLabel(kind) ?? _bridge.Config.GetHotkey(kind);
                row.Box.Text = HotkeyText(kind);
                Status(row.Status, FormatAwaitingPrompt(currentRaw ?? row.Box.Text), ok: true);
            }
        }
    }

    private static string FormatAwaitingPrompt(string canonicalOrDisplay)
    {
        var display = Hotkey.FormatDisplay(canonicalOrDisplay);
        return Hotkey.IsIslandRightDoubleClick(canonicalOrDisplay)
            ? Loc.Settings.HotkeyAwaitingRightDoubleClick(display)
            : Loc.Settings.HotkeyAwaitingPress(display);
    }

    private string HotkeyText(HotkeyKind kind)
    {
        var active = _bridge.HotkeyLabel(kind);
        if (!string.IsNullOrEmpty(active)) return Hotkey.FormatDisplay(active);
        var saved = _bridge.Config.GetHotkey(kind);
        return !string.IsNullOrEmpty(saved) ? Hotkey.FormatDisplay(saved) : Loc.Settings.HotkeyNone;
    }

    private void ShowHotkey(HotkeyKind kind)
    {
        var row = _hotkeyRows[kind];
        row.Box.Text = HotkeyText(kind);
        var active = !string.IsNullOrEmpty(_bridge.HotkeyLabel(kind));
        var saved = !string.IsNullOrEmpty(_bridge.Config.GetHotkey(kind));
        row.Clear.IsEnabled = active || saved;
        if (saved && !active) Status(row.Status, Loc.Settings.HotkeyInactive, ok: false);
        else row.Status.Visibility = Visibility.Collapsed;
    }

    private HotkeyKind? FindOtherHotkeyOwner(HotkeyKind targetKind, string requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var reqIsRightDbl = Hotkey.IsIslandRightDoubleClick(requested);
        uint reqMods = 0, reqVk = 0;
        var reqHasCombo = !reqIsRightDbl && Hotkey.TryParse(requested, out reqMods, out reqVk, out _);

        foreach (var other in _hotkeyRows.Keys)
        {
            if (other == targetKind) continue;
            var existing = _bridge.HotkeyLabel(other);
            if (string.IsNullOrEmpty(existing)) continue;
            if (reqIsRightDbl && Hotkey.IsIslandRightDoubleClick(existing))
                return other;
            if (reqHasCombo && Hotkey.TryParse(existing, out var exMods, out var exVk, out _)
                && exMods == reqMods && exVk == reqVk)
                return other;
        }

        return null;
    }

    private void ApplyHotkey(HotkeyKind kind, string requested)
    {
        if (_awaitingTest is { } prev)
        {
            _testTimeout.Stop();
            _awaitingTest = null;
            ShowHotkey(prev);
        }

        ResetHotkeysFeedback.Visibility = Visibility.Collapsed;
        HotkeySpecialHintText.Visibility = Visibility.Collapsed;
        var config = _bridge.Config;
        var previous = config.GetHotkey(kind);
        var active = _bridge.HotkeyLabel(kind);
        var applied = _bridge.SetHotkey(kind, requested);
        if (applied is null)
        {
            ShowHotkey(kind);
            var display = Hotkey.FormatDisplay(requested);
            if (requested.Length == 0)
            {
                Status(StatusOf(kind), Loc.Pick("Couldn’t clear the shortcut.", "未能清除快捷键。"), ok: false);
            }
            else if (FindOtherHotkeyOwner(kind, requested) is { } conflictKind)
            {
                Status(StatusOf(kind), Loc.Settings.HotkeyAlreadyAssigned(display, Hotkey.DisplayName(conflictKind)), ok: false);
            }
            else
            {
                Status(StatusOf(kind), Loc.Settings.HotkeyRegisterFailed(display), ok: false);
            }
            return;
        }

        config.SetHotkey(kind, applied);
        if (!config.TrySave(out _))
        {
            // A saved shortcut may be inactive because another program owns it.
            // Restore the previous on-disk preference and live registration separately.
            config.SetHotkey(kind, previous);
            var restored = _bridge.SetHotkey(kind, active ?? string.Empty) is not null;
            ShowHotkey(kind);
            Status(StatusOf(kind), restored ? Loc.Settings.HotkeySaveFailed : Loc.Settings.HotkeyRestoreFailed, ok: false);
            return;
        }

        ShowHotkey(kind);
        if (applied.Length == 0) return;
        _awaitingTest = kind;
        Status(StatusOf(kind), FormatAwaitingPrompt(applied), ok: true);
        _testTimeout.Start();
    }
}
