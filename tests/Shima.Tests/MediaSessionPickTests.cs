using Shima.Core;
using Xunit;

namespace Shima.Tests;

/// <summary>
/// Pure unit tests for MediaSessionPick session selection and same-source detection.
/// Migrated from WeatherProbe.Program.SessionSelfTest.
/// </summary>
public sealed class MediaSessionPickTests
{
    private static MediaSessionInfo S(int i, string app, bool tl, bool genre = false, bool title = true)
        => new(i, app, tl, genre, title);

    [Fact]
    public void Choose_SingleAndEmptyLists()
    {
        Assert.Equal(0, MediaSessionPick.Choose([S(0, "cloudmusic.exe", true)], 0));
        Assert.Equal(-1, MediaSessionPick.Choose([], -1));
    }

    [Fact]
    public void Choose_PrefersRicherSameAppSession_NeverCrossesApps()
    {
        var ncm = new[]
        {
            S(0, "cloudmusic.exe", tl: false),
            S(1, "cloudmusic.exe", tl: true, genre: true),
        };
        Assert.Equal(1, MediaSessionPick.Choose(ncm, 0));
        Assert.Equal(1, MediaSessionPick.Choose(ncm, 1));
        Assert.Equal(1, MediaSessionPick.Choose(ncm, 99));

        var mixed = new[]
        {
            S(0, "chrome.exe", tl: false),
            S(1, "cloudmusic.exe", tl: true, genre: true),
        };
        Assert.Equal(0, MediaSessionPick.Choose(mixed, 0));
        Assert.Equal(1, MediaSessionPick.Choose(mixed, -1));
    }

    [Fact]
    public void Choose_TiesStayPut_TimelineBeatsGenre_TitleBeatsEmpty()
    {
        var tie = new[]
        {
            S(0, "app.exe", tl: true, genre: true),
            S(1, "app.exe", tl: true, genre: true),
        };
        Assert.Equal(1, MediaSessionPick.Choose(tie, 1));

        var tlWins = new[]
        {
            S(0, "app.exe", tl: false, genre: true),
            S(1, "app.exe", tl: true, genre: false),
        };
        Assert.Equal(1, MediaSessionPick.Choose(tlWins, 0));

        var three = new[]
        {
            S(0, "chrome.exe", tl: true, genre: true, title: true),
            S(1, "cloudmusic.exe", tl: false),
            S(2, "cloudmusic.exe", tl: true, genre: true),
        };
        Assert.Equal(2, MediaSessionPick.Choose(three, 1));

        var empty = new[]
        {
            S(0, "app.exe", tl: false, genre: false, title: false),
            S(1, "app.exe", tl: false, genre: false, title: true),
        };
        Assert.Equal(1, MediaSessionPick.Choose(empty, 0));
    }

    [Fact]
    public void SameSource_HandlesCaseAbsolutePathsAndNetEaseAliases()
    {
        var caseMix = new[]
        {
            S(0, "CloudMusic.exe", tl: false),
            S(1, "cloudmusic.exe", tl: true, genre: true),
        };
        Assert.Equal(1, MediaSessionPick.Choose(caseMix, 0));

        var pathMix = new[]
        {
            S(0, @"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe", tl: false),
            S(1, "cloudmusic.exe", tl: true, genre: true),
        };
        Assert.Equal(1, MediaSessionPick.Choose(pathMix, 0));

        Assert.True(MediaSessionPick.IsSameSource("cloudmusic.exe", "netease-player.exe"));
        Assert.False(MediaSessionPick.IsSameSource("cloudmusic.exe", "spotify.exe"));
    }
}
