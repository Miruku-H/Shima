using Shima.Core;

namespace Shima.Providers;

internal sealed record LyricVersion(string Label, Func<CancellationToken, Task<bool>> Apply);

public sealed partial class MediaSessionProvider
{
    private bool _hasManualLyrics;

    private void ClearTrackLyricsLocked()
    {
        _lyricLines = null;
        _hasManualLyrics = false;
    }

    // Late metadata and automatic source preferences only affect automatic matches.
    private bool InvalidateAutomaticLyricsLocked()
    {
        if (_hasManualLyrics) return false;
        _lyricLines = null;
        _lyricConfigGeneration++;
        return TrySetCurrentLyricSourceLocked(LyricSourceKind.None);
    }

    // A manual selection only changes the current playback. Do not poison the auto-match cache.
    internal async Task<LyricVersion[]> FindLyricVersionsAsync(string key, CancellationToken ct)
    {
        LyricsService service;
        string title, artist;
        long track, revision;
        lock (_stateLock)
        {
            if (_disposed || _lyrics is null || GetCurrentTrackOffsetTarget()?.TrackKey != key
                || _lyricFetchSuspendDepth != 0 || LyricsService.IsPlaceholderOrUnsearchableTitle(_cachedTitle))
                return [];
            service = _lyrics;
            title = _cachedTitle;
            artist = _cachedSearchArtist;
            track = _seekGeneration;
            revision = _lyricConfigGeneration;
        }

        bool StillCurrent() => !_disposed && _lyrics == service && _seekGeneration == track
            && _lyricConfigGeneration == revision && _lyricFetchSuspendDepth == 0
            && GetCurrentTrackOffsetTarget()?.TrackKey == key;

        var results = await service.SearchVersionsAsync(title, artist, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lock (_stateLock) if (!StillCurrent()) return [];
        return results.DistinctBy(c => c.Id).Take(12).Select(c =>
        {
            var time = c.DurationMs is > 0 and < 86400000
                ? $" · {c.DurationMs / 60000}:{c.DurationMs / 1000 % 60:00}" : "";
            var album = string.IsNullOrWhiteSpace(c.AlbumName) ? "" : $" · {c.AlbumName}";
            var label = $"{c.Name} · {string.Join(" / ", c.Artists)}{time}{album}";
            return new LyricVersion(label, token => Apply(c.Id, token));
        }).ToArray();

        async Task<bool> Apply(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_stateLock) if (!StillCurrent()) return false;
            var match = await service.FetchNetEaseLyricsAsync(id, token).ConfigureAwait(false);
            if (match.Lines is not { Length: > 0 } lines || !lines.Any(l => !string.IsNullOrWhiteSpace(l.Text))) return false;
            bool changed;
            lock (_stateLock)
            {
                if (token.IsCancellationRequested || !StillCurrent()) return false;
                _lyricConfigGeneration++;
                _lyricLines = lines;
                _hasManualLyrics = true;
                changed = TrySetCurrentLyricSourceLocked(match.Source);
            }
            if (changed) NotifyLyricSourceChanged(match.Source);
            SchedulePublishFromCache();
            return true;
        }
    }
}
