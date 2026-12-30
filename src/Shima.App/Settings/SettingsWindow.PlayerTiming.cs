using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using Shima.Core;

namespace Shima.Settings;

public partial class SettingsWindow
{
    private sealed record PlayerChoice(string Key, string Label);
    private readonly HashSet<string> _seenPlayers = [LyricPlayer.Apple, LyricPlayer.NetEase, "qqmusic", "spotify"];
    private string _activePlayer = "";
    private string _selectedPlayer = "";
    private bool _refreshingPlayers;

    private void LocalizePlayerTiming()
    {
        var title = Loc.Settings.LyricOffsetPlayerLabel;
        LyricOffsetPlayerLabelText.Text = title;
        LyricOffsetPlayerHintText.Text = Loc.Settings.LyricOffsetPlayerHint;
        LyricOffsetPlayerResetButton.Content = Loc.Settings.LyricOffsetHeadphoneResetButton;
        LyricPlayerRemoveButton.Content = Loc.Settings.LyricPlayerRemove;
        LyricPlayerRemoveButton.ToolTip = Loc.Settings.LyricPlayerRemoveHint;
        AutomationProperties.SetName(LyricPlayerCombo, title);
        AutomationProperties.SetName(LyricOffsetPlayerSlider, title);
        AutomationProperties.SetName(LyricOffsetPlayerBox, $"{title} (ms)");
        AutomationProperties.SetHelpText(LyricOffsetPlayerSlider, Loc.Settings.LyricOffsetPlayerHint);
        AutomationProperties.SetHelpText(LyricPlayerRemoveButton, Loc.Settings.LyricPlayerRemoveHint);
    }

    private void WirePlayerTiming()
    {
        LyricPlayerCombo.SelectionChanged += (_, _) =>
        {
            if (_refreshingPlayers || _loading || LyricPlayerCombo.SelectedItem is not PlayerChoice choice) return;
            _selectedPlayer = choice.Key;
            ShowPlayerOffset(_bridge.Config.GetPlayerLyricOffsetMs(choice.Key));
        };
        LyricOffsetPlayerSlider.ValueChanged += (_, _) =>
        {
            if (_loading || _refreshingPlayers || _syncingOffset) return;
            ApplyPlayerOffset((int)Math.Round(LyricOffsetPlayerSlider.Value));
        };
        LyricOffsetPlayerBox.LostFocus += (_, _) =>
        {
            CommitPlayerOffset();
            SyncPlayerTiming(false);
        };
        LyricOffsetPlayerBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitPlayerOffset();
            e.Handled = true;
        };
        LyricOffsetPlayerSlider.LostMouseCapture += (_, _) => SyncPlayerTiming(false);
        LyricPlayerCombo.DropDownClosed += (_, _) => SyncPlayerTiming(false);
        LyricOffsetPlayerResetButton.Click += (_, _) => ApplyPlayerOffset(0);
        LyricPlayerRemoveButton.Click += (_, _) =>
        {
            if (_selectedPlayer.Length == 0) return;
            _bridge.ApplyPlayerLyricOffset(_selectedPlayer, null);
            SyncPlayerTiming(true);
            SyncLyricAutoLatency();
        };
        LyricPlayerRestoreButton.Click += (_, _) =>
        {
            if (_activePlayer.Length == 0 || !_bridge.Config.IsLyricPlayerRemoved(_activePlayer)) return;
            _selectedPlayer = _activePlayer;
            _bridge.ApplyPlayerLyricOffset(_selectedPlayer, 0);
            SyncPlayerTiming(true);
            SyncLyricAutoLatency();
        };
    }

    private void SyncPlayerTiming(bool forceFields)
    {
        // 播放器可能在拖动或输入期间切换。先提交到原应用，结束编辑后再跟随新会话。
        if (_refreshingPlayers || LyricOffsetPlayerSlider.IsMouseCaptureWithin || LyricPlayerCombo.IsDropDownOpen
            || (!forceFields && LyricOffsetPlayerBox.IsKeyboardFocusWithin)) return;

        var active = _bridge.GetCurrentLyricPlayerKey?.Invoke() ?? "";
        var offsets = _bridge.Config.PlayerLyricOffsetsMs;
        if (active.Length > 0) _seenPlayers.Add(active);
        var keys = _seenPlayers.Union(offsets.Keys)
            .Where(key => !_bridge.Config.IsLyricPlayerRemoved(key))
            .OrderByDescending(key => key == active).ToArray();
        var labels = keys.ToDictionary(key => key, LyricPlayer.Label);
        var duplicateLabels = labels.Values.GroupBy(label => label, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = keys.Select(key =>
        {
            var label = labels[key];
            if (duplicateLabels.Contains(label)) label += $" ({key})";
            if (key == active) label += Loc.Pick(" · Current", " · 当前");
            return new PlayerChoice(key, label);
        }).ToArray();

        if (active.Length > 0 && active != _activePlayer && keys.Contains(active))
            _selectedPlayer = active;
        else if (!keys.Contains(_selectedPlayer))
            _selectedPlayer = keys.FirstOrDefault() ?? "";
        _activePlayer = active;

        _refreshingPlayers = true;
        try
        {
            if (LyricPlayerCombo.ItemsSource is not PlayerChoice[] previous || !previous.SequenceEqual(choices))
                LyricPlayerCombo.ItemsSource = choices;
            LyricPlayerCombo.SelectedValue = _selectedPlayer;
            LyricPlayerCombo.IsEnabled = LyricPlayerRemoveButton.IsEnabled =
                LyricOffsetPlayerControlsGrid.IsEnabled = choices.Length > 0;
            var removed = _bridge.Config.IsLyricPlayerRemoved(active);
            LyricPlayerRestoreButton.Visibility = removed ? Visibility.Visible : Visibility.Collapsed;
            if (removed) LyricPlayerRestoreButton.Content = Loc.Settings.LyricPlayerRestore(LyricPlayer.Label(active));
        }
        finally { _refreshingPlayers = false; }
        ShowPlayerOffset(_bridge.Config.GetPlayerLyricOffsetMs(_selectedPlayer));
    }

    private void ShowPlayerOffset(int ms)
    {
        _refreshingPlayers = true;
        try
        {
            LyricOffsetPlayerSlider.Value = ms;
            LyricOffsetPlayerBox.Text = ms.ToString(CultureInfo.InvariantCulture);
            LyricOffsetPlayerResetButton.IsEnabled = ms != 0;
        }
        finally { _refreshingPlayers = false; }
    }

    private void CommitPlayerOffset()
    {
        if (_loading || _refreshingPlayers || _selectedPlayer.Length == 0) return;
        if (TryParseLyricOffsetMs(LyricOffsetPlayerBox.Text, out var ms)) ApplyPlayerOffset(ms);
        else ShowPlayerOffset(_bridge.Config.GetPlayerLyricOffsetMs(_selectedPlayer));
    }

    private void ApplyPlayerOffset(int value)
    {
        if (_selectedPlayer.Length == 0 || _bridge.Config.IsLyricPlayerRemoved(_selectedPlayer)) return;
        var ms = AppConfig.ClampLyricOffset(value);
        ShowPlayerOffset(ms);
        if (_bridge.Config.GetPlayerLyricOffsetMs(_selectedPlayer) != ms)
            _bridge.ApplyPlayerLyricOffset(_selectedPlayer, ms);
        SyncLyricAutoLatency();
    }
}
