using System.IO;
using System.Net.Http;
using Shima.Core;
using Shima.Providers;
using Xunit;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

public sealed class ManualLyricVersionTests
{
    private sealed class CandidateHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var json = request.RequestUri!.AbsolutePath.Contains("search", StringComparison.Ordinal)
                ? """{"code":200,"result":{"songs":[{"id":321,"name":"Demo","ar":[{"name":"Studio"}],"dt":60000}]}}"""
                : """{"code":200,"lrc":{"lyric":"[00:01.00]Selected version"}}""";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData(PlaybackStatus.Stopped)]
    [InlineData(PlaybackStatus.Closed)]
    public async Task SelectionSurvivesSameTrackChangesButExpiresBeforeReplay(PlaybackStatus end)
    {
        var dir = Directory.CreateTempSubdirectory("Shima-ManualLyrics-");
        using var handler = new CandidateHandler();
        var provider = new MediaSessionProvider(new RecentMediaStore(dir.FullName), null, () => 10000);
        var duration = TimeSpan.FromSeconds(60);
        var position = TimeSpan.FromSeconds(12);
        try
        {
            provider.SetLyricsServiceForTest(new LyricsService(handler));
            provider.SetSyntheticTrackForTest("Player.exe", "Demo", "Studio", isPlayingNow: true);
            async Task<LyricVersion> Find()
            {
                var target = provider.GetCurrentTrackOffsetTarget()!.Value;
                return Assert.Single(await provider.FindLyricVersionsAsync(target.TrackKey, default));
            }

            var candidate = await Find();
            Assert.True(await candidate.Apply(default));
            var selected = provider.GetTrackLyricStateForTest().CachedLines;
            Assert.Equal("Selected version", selected?[0].Text);
            provider.TranslationMode = LyricTranslationMode.OriginalOnly;
            provider.TranslationMode = LyricTranslationMode.Both;
            provider.SetLyricSources(false, false);
            Assert.Same(selected, provider.GetTrackLyricStateForTest().CachedLines);

            provider.PublishSyntheticStateForTest(PlaybackStatus.Paused, position, duration, DateTime.UtcNow);
            Assert.Same(selected, provider.GetTrackLyricStateForTest().CachedLines);
            provider.SetSyntheticTrackForTest("Player.exe", "Demo", "Studio", genre: "NCM-4321", trackDuration: duration);
            provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, position, duration, DateTime.UtcNow);
            Assert.Same(selected, provider.GetTrackLyricStateForTest().CachedLines);

            var stale = await Find();
            provider.PublishSyntheticStateForTest(end);
            Assert.Null(provider.GetTrackLyricStateForTest().CachedLines);
            Assert.Null(provider.GetCurrentTrackOffsetTarget());
            provider.SetVisualsSuspended(true); // Avoid starting a new automatic search during replay.
            provider.PublishSyntheticStateForTest(PlaybackStatus.Playing, position, duration, DateTime.UtcNow);
            Assert.NotNull(provider.GetCurrentTrackOffsetTarget());
            Assert.False(await stale.Apply(default));
        }
        finally
        {
            provider.Stop();
            await provider.FlushRecentWritesForTestAsync().WaitAsync(TimeSpan.FromSeconds(5));
            dir.Delete(true);
        }
    }
}
