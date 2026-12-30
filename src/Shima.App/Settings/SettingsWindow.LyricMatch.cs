using System.Windows;
using System.Windows.Controls;
using Shima.Core;
using Shima.Providers;

namespace Shima.Settings;

public partial class SettingsWindow
{
    private CancellationTokenSource? _versionRequest;
    private void ClearLyricVersions()
    {
        _versionRequest?.Cancel();
        _versionRequest = null;
        LyricVersions.ItemsSource = null;
        LyricVersions.Visibility = Visibility.Collapsed;
        LyricMatchStatus.Text = "";
        FindLyricsButton.IsEnabled = LyricVersions.IsEnabled = true;
    }

    private void FindLyricsClick(object sender, RoutedEventArgs e)
    {
        ClearLyricVersions();
        _ = MatchLyricsAsync(null);
    }

    private void LyricVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && LyricVersions.SelectedItem is LyricVersion version)
            _ = MatchLyricsAsync(version);
    }

    private async Task MatchLyricsAsync(LyricVersion? version)
    {
        if (_isClosed || !_bridge.Config.LyricsEnabled || _bridge.CurrentTrackOffsetTarget is not { } track
            || _bridge.FindLyricVersions is not { } find || _versionRequest is not null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_closeCts.Token);
        request.CancelAfter(TimeSpan.FromSeconds(12));
        _versionRequest = request;
        bool Active() => !_isClosed && _versionRequest == request && _bridge.CurrentTrackOffsetTarget == track;
        FindLyricsButton.IsEnabled = LyricVersions.IsEnabled = false;
        LyricMatchStatus.Text = Loc.Pick("Looking up lyrics…", "正在查询…");
        try
        {
            if (version is null)
            {
                var versions = await find(track.TrackKey, request.Token);
                if (!Active()) return;
                LyricVersions.ItemsSource = versions;
                LyricVersions.Visibility = versions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                LyricMatchStatus.Text = versions.Length == 0
                    ? Loc.Pick("No other matches", "未找到其他版本")
                    : Loc.Pick("Select for this playback", "选择后仅本次播放生效");
                if (versions.Length > 0 && IsActive) LyricVersions.IsDropDownOpen = true;
            }
            else
            {
                var applied = await version.Apply(request.Token);
                if (!Active()) return;
                if (applied) ClearLyricVersions();
                else LyricVersions.SelectedIndex = -1;
                LyricMatchStatus.Text = applied
                    ? Loc.Pick("Changed for this playback", "已切换，仅本次播放生效")
                    : Loc.Pick("Unavailable. Try another.", "无法使用，请尝试其他版本");
            }
        }
        catch (Exception ex)
        {
            if (Active())
            {
                LyricVersions.SelectedIndex = -1;
                LyricMatchStatus.Text = Loc.Pick("Could not load. Try again.", "获取失败，请重试");
                Diag.Log($"Lyric version lookup: {ex.GetType().Name}");
            }
        }
        finally
        {
            if (_versionRequest == request)
            {
                _versionRequest = null;
                FindLyricsButton.IsEnabled = LyricVersions.IsEnabled = true;
            }
        }
    }
}
