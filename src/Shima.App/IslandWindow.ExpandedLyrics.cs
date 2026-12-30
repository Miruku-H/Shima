using System.Windows;
using Shima.Core;
using Sheet = Shima.Providers.MediaSessionProvider.ExpandedLyricsSnapshot;

namespace Shima;

public partial class IslandWindow
{
    private Sheet? _expandedSheet;

    private Sheet? LiveSheet() => _activity is { ProviderId: MediaViewId } activity
        ? _mediaProvider?.GetExpandedLyricsSnapshot(activity.Title, activity.Subtitle) : null;

    private void ResetExpandedLyrics()
    {
        ProgressLyricTip.Visibility = Visibility.Collapsed;
        ProgressLyricTip.Text = "";
        _expandedSheet = null;
    }

    private void SyncExpandedLyrics(bool show)
    {
        if (!show || _renderingSuspended || _isClosed || _activity!.IsInstrumental || LiveSheet() is not { } sheet)
        {
            if (_expandedSheet is not null || ProgressLyricTip.Text.Length > 0) ResetExpandedLyrics();
            return;
        }
        _expandedSheet = sheet;
    }

    private void UpdateProgressLyricTip(TimeSpan position)
    {
        string? text = null;
        if (_expandedSheet is { } sheet)
        {
            var hit = Lyrics.ResolveDisplay(sheet.Lines, position + sheet.Shift).Line;
            text = Lyrics.Present(hit, sheet.Mode).Main;
        }
        text ??= "";
        if (ProgressLyricTip.Text == text) return;
        ProgressLyricTip.Text = text;
        ProgressLyricTip.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
