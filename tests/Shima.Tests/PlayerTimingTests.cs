using System.IO;
using Shima.Contracts;
using Shima.Providers;
using Shima.Core;
using Shima.Providers.Media;
using Xunit;

namespace Shima.Tests;

public sealed class PlayerTimingTests
{
    [Fact]
    public void ProfilesRoundTripWithoutChangingExistingDeviceOrSongValues()
    {
        var config = new AppConfig { LyricOffsetHeadphoneMs = -315 };
        config.SetTrackLyricOffsetMs("t:test|artist", -2000);
        config.SetPlayerLyricOffsetMs("AppleInc.AppleMusicWin_example!App", -300);
        config.SetPlayerLyricOffsetMs(@"C:\Apps\Other.EXE", 3456);
        config.SetPlayerLyricOffsetMs("browser.exe", -100);
        config.SetPlayerLyricOffsetMs("browser.exe", null);
        var json = config.ExportToJson();
        Assert.DoesNotContain("Apps", json);
        var copy = new AppConfig();
        Assert.True(copy.TryImportFromJson(json, out var error), error);
        Assert.True(copy.TryImportFromJson("{\"LyricOffsetMs\":2500}", out error), error);
        Assert.Equal(-315, copy.ResolveLyricOffsetMs(true));
        Assert.Equal(2000, copy.ResolveLyricOffsetMs(false));
        Assert.Equal(-2000, copy.GetTrackLyricOffsetMs("t:test|artist"));
        Assert.Equal(-300, copy.GetPlayerLyricOffsetMs(LyricPlayer.Key("AppleMusic.exe")));
        Assert.Equal(0, copy.GetPlayerLyricOffsetMs(LyricPlayer.Key("cloudmusic.exe")));
        Assert.Equal(0, copy.GetPlayerLyricOffsetMs(LyricPlayer.Key("iTunes.exe")));
        Assert.Equal(2000, copy.GetPlayerLyricOffsetMs("other"));
        Assert.True(copy.IsLyricPlayerRemoved("browser"));
        Assert.Equal(0, copy.GetPlayerLyricOffsetMs("browser"));
        Assert.NotEqual(LyricPlayer.Key("Vendor.Sample_A!App"), LyricPlayer.Key("Vendor.Sample_B!App"));
        Assert.NotEqual(LyricPlayer.Apple, LyricPlayer.Key("other-applemusic-client.exe"));
    }

    [Fact]
    public async Task SameTitleFollowsThePlayerAndStacksAllThreeOffsets()
    {
        var dir = Directory.CreateTempSubdirectory("Shima-PlayerTiming-");
        var config = new AppConfig { LyricOffsetHeadphoneMs = -315 };
        config.SetPlayerLyricOffsetMs("applemusic", -2000);
        config.SetPlayerLyricOffsetMs("other", 2000);
        var now = 10000L;
        var provider = new MediaSessionProvider(new RecentMediaStore(dir.FullName), null, () => now, () => now)
        {
            LyricOffsetMs = config.ResolveLyricOffsetMs(true),
            PlayerLyricOffsetResolver = config.GetPlayerLyricOffsetMs,
            TrackLyricOffsetResolver = _ => -2000,
        };
        try
        {
            IslandActivity? last = null;
            var changes = 0;
            provider.ActivityChanged += activity => last = activity;
            provider.CurrentTrackChanged += () => changes++;
            void Publish(string app, int expectedOffset)
            {
                now += 2000;
                var duration = TimeSpan.FromMinutes(3);
                var position = TimeSpan.FromSeconds(30);
                provider.SetSyntheticTrackForTest(app, "Test", "Artist", trackDuration: duration);
                provider.PublishSyntheticStateForTest(
                    Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    position, duration, DateTime.UtcNow);
                var expected = LyricsTimingCalibrator.ComputeAudibleTrackPosition(position, app, expectedOffset);
                Assert.Equal(LyricPlayer.Key(app), provider.GetCurrentLyricPlayerKey());
                Assert.NotNull(last?.TrackPosition);
                Assert.InRange(Math.Abs((last.TrackPosition.Value - expected).TotalMilliseconds), 0, 30);
            }
            Publish("cloudmusic.exe", -2315);
            Publish("AppleInc.AppleMusicWin_example!App", -4315);
            Publish("other.exe", -315);
            Publish("cloudmusic.exe", -2315);
            Assert.True(changes >= 4);
        }
        finally
        {
            provider.Stop();
            await provider.FlushRecentWritesForTestAsync().WaitAsync(TimeSpan.FromSeconds(5));
            dir.Delete(true);
        }
    }

    private static TimeSpan Step(MediaTimelineAnchorEngine engine, int rawMs, int clockMs,
        bool appleMusic = true, bool playing = true, int deliveryLag = 0)
    {
        var stamp = DateTime.UnixEpoch.AddYears(55).AddMilliseconds(clockMs);
        var duration = TimeSpan.FromSeconds(210);
        var (position, _) = engine.ComputePosition(TimeSpan.FromMilliseconds(rawMs), duration,
            stamp, playing, 1, stamp.AddMilliseconds(deliveryLag), 10000 + clockMs + deliveryLag,
            0, true, duration, duration, false, false, out _, out _, out _, appleMusic);
        return position!.Value;
    }

    [Fact]
    public void ApplePreservesFractionalProgressAcrossWholeSecondReportsAndRollovers()
    {
        var apple = new MediaTimelineAnchorEngine();
        var other = new MediaTimelineAnchorEngine();
        for (var i = 0; i < 110; i++)
        {
            var elapsed = i * 1027;
            var raw = 10000 + elapsed / 1000 * 1000;
            var lag = i * 13 % 60;
            var at = Step(apple, raw, elapsed, deliveryLag: lag);
            Assert.Equal(10000 + elapsed + lag, at.TotalMilliseconds);
            var normal = Step(other, raw, elapsed, appleMusic: false, deliveryLag: lag);
            if (i == 30) Assert.True(normal < at);
        }
    }

    [Fact]
    public void FractionalReportsSeeksPauseAndSessionChangesReanchor()
    {
        var engine = new MediaTimelineAnchorEngine();
        for (var i = 0; i <= 20; i++) Step(engine, 10000 + i * 1000, i * 1027);
        Assert.Equal(30540, engine.LastValidPosition!.Value.TotalMilliseconds);
        Assert.Equal(60000, Step(engine, 60000, 21567).TotalMilliseconds);
        Assert.Equal(61027, Step(engine, 61000, 22594).TotalMilliseconds);
        Assert.Equal(50000, Step(engine, 50000, 23621).TotalMilliseconds);
        Assert.Equal(50000, Step(engine, 50000, 23621, playing: false).TotalMilliseconds);
        Assert.Equal(50000, Step(engine, 50000, 23621, playing: false, deliveryLag: 4000).TotalMilliseconds);
        engine.ResetForSessionChange(true);
        Assert.Equal(12123, Step(engine, 12123, 30000).TotalMilliseconds);
        Assert.Equal(13150, Step(engine, 13150, 31027).TotalMilliseconds);
    }
}
