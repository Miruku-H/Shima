using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Rendering;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

/// <summary>
/// Apple Music / iTunes SMTC 元数据规范化专项回归套件（100% 离线隔离，不触碰用户配置与真实媒体会话）：
/// 覆盖：
/// 1. IsAppleMusicSource 来源识别（Apple Music UWP AUMID / iTunes / 大小写 / 非 Apple 播放器排斥）；
/// 2. NormalizeTrackMetadata 在空专辑且存在带空白 U+2014 长破折号时的首段拆分与多破折号专辑保留；
/// 3. 边界护栏：非空专辑不拆、非 Apple 播放器不拆、空左侧/空右侧/无空白破折号/连字符/短破折号/null 与纯空白；
/// 4. MediaSessionProvider 集成链路：快照发布、TrackLyricOffsetTarget、RecentMediaStore、LyricsService 查询入参，
///    以及下游艺人开场（KAF / Alan Walker / Miku）与 Day'light 匹配兼容性。
/// </summary>
public sealed class AppleMusicMetadataTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(AppleMusicMetadataTests), () => Run(), output);

    private const string AppleMusicAumid = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    public static bool Run()
    {
        Console.WriteLine("=== Apple Music SMTC 元数据拆分与下游兼容回归自检（离线隔离）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                fail++;
                Console.WriteLine($"  ✗ {name} —— {detail}");
            }
        }

        TestSourceDetection(Check);
        TestNormalizationSplits(Check);
        TestNormalizationGuardsAndEdgeCases(Check);
        TestDownstreamMatchers(Check);
        TestProviderIntegration(Check);

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static void TestSourceDetection(Action<string, bool, string> check)
    {
        var positives = new[]
        {
            AppleMusicAumid,
            "appleinc.applemusicwin_nzyj5cx40ttqa!app",
            "AppleMusic.exe",
            "iTunes.exe",
            "AppleInc.iTunes_nzyj5cx40ttqa!iTunes",
            @"C:\Program Files\iTunes\iTunes.exe",
        };

        var negatives = new string?[]
        {
            null,
            "",
            "   ",
            "Spotify.exe",
            "cloudmusic.exe",
            "msedge.exe",
            "chrome.exe",
            "QQMusic.exe",
            "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic",
        };

        var posOk = true;
        var failedPos = "";
        foreach (var src in positives)
        {
            if (!MediaSessionProvider.IsAppleMusicSource(src))
            {
                posOk = false;
                failedPos = src;
                break;
            }
        }

        var negOk = true;
        var failedNeg = "";
        foreach (var src in negatives)
        {
            if (MediaSessionProvider.IsAppleMusicSource(src))
            {
                negOk = false;
                failedNeg = src ?? "<null>";
                break;
            }
        }

        check("IsAppleMusicSource 精确匹配 Apple Music / iTunes 且忽略大小写",
            posOk && negOk,
            $"posOk={posOk}({failedPos}), negOk={negOk}({failedNeg})");
    }

    private static void TestNormalizationSplits(Action<string, bool, string> check)
    {
        var kaf = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "KAF \u2014 Crazy for you", "");
        check("Apple Music 实测样本：KAF — Crazy for you 拆分为 (KAF, Crazy for you)",
            kaf == ("KAF", "Crazy for you"),
            $"actual=({kaf.Artist}, {kaf.Album})");

        var ruqoa = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "RUQOA \u2014 Flow - Single", "");
        check("Apple Music 实测样本：RUQOA — Flow - Single 拆分为 (RUQOA, Flow - Single)",
            ruqoa == ("RUQOA", "Flow - Single"),
            $"actual=({ruqoa.Artist}, {ruqoa.Album})");

        var multiDash = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist \u2014 Album \u2014 Deluxe", "");
        check("多长破折号按首个带空白 U+2014 拆分，保留专辑内破折号",
            multiDash == ("Artist", "Album \u2014 Deluxe"),
            $"actual=({multiDash.Artist}, {multiDash.Album})");

        var itunes1 = MediaSessionProvider.NormalizeTrackMetadata("iTunes.exe", "YOASOBI \u2014 Idol - Single", "");
        var itunes2 = MediaSessionProvider.NormalizeTrackMetadata("AppleInc.iTunes_nzyj5cx40ttqa!iTunes", "Jay Chou \u2014 叶惠美", null);
        check("iTunes 来源同样拆分 Artist — Album（空串与 null 专辑均生效）",
            itunes1 == ("YOASOBI", "Idol - Single") && itunes2 == ("Jay Chou", "叶惠美"),
            $"itunes1=({itunes1.Artist}, {itunes1.Album}), itunes2=({itunes2.Artist}, {itunes2.Album})");

        var multiArtist = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "A & B \u2014 Album", "   ");
        var extraWs = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "  KAF  \u2014  Crazy for you  ", "");
        var tabWs = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "KAF\t\u2014\tCrazy for you", "");
        var unspacedInArtist = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "A\u2014B \u2014 Album", "");
        check("多艺人、纯空白专辑、额外空白/制表符与艺人名含无空白破折号均正确拆分",
            multiArtist == ("A & B", "Album")
            && extraWs == ("KAF", "Crazy for you")
            && tabWs == ("KAF", "Crazy for you")
            && unspacedInArtist == ("A\u2014B", "Album"),
            $"multi=({multiArtist.Artist},{multiArtist.Album}), extraWs=({extraWs.Artist},{extraWs.Album}), tab=({tabWs.Artist},{tabWs.Album}), unspacedInArtist=({unspacedInArtist.Artist},{unspacedInArtist.Album})");
    }

    private static void TestNormalizationGuardsAndEdgeCases(Action<string, bool, string> check)
    {
        var nonEmptyAlbum = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "KAF \u2014 Crazy for you", "Crazy for you");
        check("Apple Music 原始 AlbumTitle 非空时绝不拆分 Artist",
            nonEmptyAlbum == ("KAF \u2014 Crazy for you", "Crazy for you"),
            $"actual=({nonEmptyAlbum.Artist}, {nonEmptyAlbum.Album})");

        var spotify = MediaSessionProvider.NormalizeTrackMetadata("Spotify.exe", "A \u2014 B", "");
        var netease = MediaSessionProvider.NormalizeTrackMetadata("cloudmusic.exe", "A \u2014 B", "");
        var edge = MediaSessionProvider.NormalizeTrackMetadata("msedge.exe", "A \u2014 B", "");
        var chrome = MediaSessionProvider.NormalizeTrackMetadata("chrome.exe", "A \u2014 B", "");
        var unknownSrc = MediaSessionProvider.NormalizeTrackMetadata("", "A \u2014 B", "");
        check("非 Apple Music 播放器（Spotify / 网易云 / 浏览器 / 空来源）绝不拆分",
            spotify == ("A \u2014 B", "")
            && netease == ("A \u2014 B", "")
            && edge == ("A \u2014 B", "")
            && chrome == ("A \u2014 B", "")
            && unknownSrc == ("A \u2014 B", ""),
            $"spotify={spotify}, netease={netease}, edge={edge}, chrome={chrome}, unknown={unknownSrc}");

        var emptyLeft = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, " \u2014 Album", "");
        var emptyLeftMulti = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, " \u2014 Album \u2014 Deluxe", "");
        var emptyRight = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist \u2014 ", "");
        var unspaced = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist\u2014Album", "");
        var halfSpacedLeft = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist \u2014Album", "");
        var halfSpacedRight = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist\u2014 Album", "");
        var asciiHyphen = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist - Album", "");
        var enDash = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Artist \u2013 Album", "");
        var nullInputs = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, null, null);
        var wsInputs = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "   ", "   ");
        var onlyAlbum = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "   ", "  Crazy for you  ");

        check("边界护栏：空左侧/空右侧/无空白破折号/半空白破折号/连字符/短破折号/null 与空白均保持原值不误拆",
            emptyLeft == ("\u2014 Album", "")
            && emptyLeftMulti == ("\u2014 Album \u2014 Deluxe", "")
            && emptyRight == ("Artist \u2014", "")
            && unspaced == ("Artist\u2014Album", "")
            && halfSpacedLeft == ("Artist \u2014Album", "")
            && halfSpacedRight == ("Artist\u2014 Album", "")
            && asciiHyphen == ("Artist - Album", "")
            && enDash == ("Artist \u2013 Album", "")
            && nullInputs == ("", "")
            && wsInputs == ("", "")
            && onlyAlbum == ("", "Crazy for you"),
            $"emptyLeft={emptyLeft}, emptyLeftMulti={emptyLeftMulti}, emptyRight={emptyRight}, unspaced={unspaced}, halfL={halfSpacedLeft}, halfR={halfSpacedRight}, hyphen={asciiHyphen}, enDash={enDash}, null={nullInputs}, ws={wsInputs}, onlyAlbum={onlyAlbum}");
    }

    private static void TestDownstreamMatchers(Action<string, bool, string> check)
    {
        var (kafArtist, kafAlbum) = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "KAF \u2014 Crazy for you", "");
        var (awArtist, awAlbum) = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Alan Walker \u2014 Different World", "");
        var (mikuArtist, mikuAlbum) = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Hatsune Miku \u2014 Tell Your World - EP", "");

        var introOk = IslandWindow.ResolveArtistIntroKind("Chance meeting", kafArtist) == IslandWindow.ArtistIntroKind.Kaf
            && IslandWindow.ResolveArtistIntroKind("Faded", awArtist) == IslandWindow.ArtistIntroKind.AlanWalker
            && IslandWindow.ResolveArtistIntroKind("Tell Your World", mikuArtist) == IslandWindow.ArtistIntroKind.Miku
            && kafAlbum == "Crazy for you"
            && awAlbum == "Different World"
            && mikuAlbum == "Tell Your World - EP";

        check("下游艺人开场识别（KAF / Alan Walker / Miku）与拆分后元数据完全兼容",
            introOk,
            $"kaf=({kafArtist}/{kafAlbum}), aw=({awArtist}/{awAlbum}), miku=({mikuArtist}/{mikuAlbum})");

        using var scene = new TrackSceneFixture();
        var (rrArtist, rrAlbum) = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Demo Band \u2014 Arcade OST", "");
        var (rrExtArtist, rrExtAlbum) = MediaSessionProvider.NormalizeTrackMetadata(AppleMusicAumid, "Demo Band \u2014 Day'light (Extended)", "");
        var rrMatch = TrackSceneTimeline.Matches("Day'light", rrArtist, rrAlbum, null);
        var rrRejectExtended = !TrackSceneTimeline.Matches("Day'light", rrExtArtist, rrExtAlbum, TimeSpan.FromSeconds(125.6));

        check("下游 TrackSceneTimeline 受益于拆分后的 Album 字段（放行 Arcade 专辑并拦截 Extended 专辑）",
            rrMatch && rrRejectExtended,
            $"rrMatch={rrMatch} ({rrArtist}/{rrAlbum}), rrRejectExtended={rrRejectExtended} ({rrExtArtist}/{rrExtAlbum})");
    }

    private static void TestProviderIntegration(Action<string, bool, string> check)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "ShimaProbe_AppleMusicMeta_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var store = new RecentMediaStore(tmpDir);
            var appleHit = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var spotifyDashHit = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var spotifyFallbackHit = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var handler = new StubHttpHandler((req, _) =>
            {
                var uri = req.RequestUri?.AbsoluteUri ?? "";
                if (uri.StartsWith("https://lrclib.net/api/get", StringComparison.OrdinalIgnoreCase))
                {
                    if (uri.Contains("track_name=Chance%20meeting", StringComparison.Ordinal))
                    {
                        appleHit.TrySetResult(uri);
                        var json = """{"id":1,"trackName":"Chance meeting","artistName":"KAF","albumName":"Crazy for you","duration":330,"instrumental":false,"syncedLyrics":"[00:05.00]Hello world\n"}""";
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(json, Encoding.UTF8, "application/json"),
                        });
                    }
                    if (uri.Contains("track_name=KeepDashSong", StringComparison.Ordinal))
                    {
                        spotifyDashHit.TrySetResult(uri);
                        var json = """{"id":2,"trackName":"KeepDashSong","artistName":"A — B","albumName":"","duration":180,"instrumental":false,"syncedLyrics":"[00:05.00]Line\n"}""";
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(json, Encoding.UTF8, "application/json"),
                        });
                    }
                    if (uri.Contains("track_name=AlbumFallbackSong", StringComparison.Ordinal))
                    {
                        spotifyFallbackHit.TrySetResult(uri);
                        var json = """{"id":3,"trackName":"AlbumFallbackSong","artistName":"","albumName":"Only Album","duration":200,"instrumental":false,"syncedLyrics":"[00:05.00]Line\n"}""";
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(json, Encoding.UTF8, "application/json"),
                        });
                    }
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var lyrics = new LyricsService(handler)
            {
                EnableAmllTtml = false,
                EnableLrclib = true,
            };

            long clk = 10_000;
            var provider = new MediaSessionProvider(store, netEaseSignalProbe: null, clockMs: () => clk);
            try
            {
                provider.TranslationMode = LyricTranslationMode.OriginalOnly;
                provider.SetLyricsServiceForTest(lyrics);

                IslandActivity? lastActivity = null;
                provider.ActivityChanged += act => lastActivity = act;

                var t0 = DateTime.UtcNow;
                provider.SetSyntheticTrackForTest(
                    AppleMusicAumid,
                    "Chance meeting",
                    "KAF \u2014 Crazy for you",
                    album: "",
                    trackDuration: TimeSpan.FromSeconds(330),
                    isPlayingNow: true,
                    trackChangedUtc: t0);
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    timelineRaw: TimeSpan.FromSeconds(10),
                    timelineDuration: TimeSpan.FromSeconds(330),
                    timelineUpdatedUtc: t0);

                var appleUrl = appleHit.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                provider.FlushRecentWritesForTestAsync().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

                var offsetTarget = provider.GetCurrentTrackOffsetTarget();
                var expectedOffsetKey = AppConfig.BuildTrackLyricOffsetKey("Chance meeting", "KAF", null);
                var recent = store.GetItems();

                var activityOk = lastActivity is not null
                    && lastActivity.Title == "Chance meeting"
                    && lastActivity.Subtitle == "KAF"
                    && lastActivity.AlbumTitle == "Crazy for you";

                var targetOk = offsetTarget is { } target
                    && target.Title == "Chance meeting"
                    && target.Artist == "KAF"
                    && target.TrackKey == expectedOffsetKey;

                var recentOk = recent.Count == 1
                    && recent[0].Title == "Chance meeting"
                    && recent[0].Artist == "KAF"
                    && recent[0].Album == "Crazy for you"
                    && recent[0].SourceAppDisplayName == "Apple Music";

                var lyricQueryOk = appleUrl.Contains("track_name=Chance%20meeting", StringComparison.Ordinal)
                    && appleUrl.Contains("artist_name=KAF", StringComparison.Ordinal)
                    && appleUrl.Contains("album_name=Crazy%20for%20you", StringComparison.Ordinal)
                    && !appleUrl.Contains("%E2%80%94", StringComparison.OrdinalIgnoreCase);

                check("MediaSessionProvider 端到端集成：Apple Music 拆分结果正确流入快照、单曲偏移键、最近播放与歌词检索",
                    activityOk && targetOk && recentOk && lyricQueryOk,
                    $"activity=({lastActivity?.Subtitle}/{lastActivity?.AlbumTitle}), target=({offsetTarget?.Artist}/{offsetTarget?.TrackKey}), recent=({recent.Count}:{(recent.Count > 0 ? $"{recent[0].Artist}/{recent[0].Album}/{recent[0].SourceAppDisplayName}" : "-")}), url={appleUrl}");

                // 非 Apple 播放器不拆分（快照、单曲偏移键、歌词检索均保留原始 "A — B" 且无 album_name）
                clk += 2_000;
                var t1 = t0.AddSeconds(2);
                provider.SetSyntheticTrackForTest(
                    "Spotify.exe",
                    "KeepDashSong",
                    "A \u2014 B",
                    album: "",
                    trackDuration: TimeSpan.FromSeconds(180),
                    isPlayingNow: true,
                    trackChangedUtc: t1);
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    timelineRaw: TimeSpan.FromSeconds(5),
                    timelineDuration: TimeSpan.FromSeconds(180),
                    timelineUpdatedUtc: t1);

                var spotifyDashUrl = spotifyDashHit.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                var spotifyNoSplitOk = lastActivity is not null
                    && lastActivity.Subtitle == "A \u2014 B"
                    && lastActivity.AlbumTitle is null
                    && provider.GetCurrentTrackOffsetTarget()?.Artist == "A \u2014 B"
                    && spotifyDashUrl.Contains("artist_name=A%20%E2%80%94%20B", StringComparison.OrdinalIgnoreCase)
                    && !spotifyDashUrl.Contains("album_name=", StringComparison.Ordinal);

                // 切到空艺人 + 有专辑曲目，验证展示回落到专辑名而检索艺人保持为空
                clk += 2_000;
                var t2 = t1.AddSeconds(2);
                provider.SetSyntheticTrackForTest(
                    "Spotify.exe",
                    "AlbumFallbackSong",
                    "",
                    album: "Only Album",
                    trackDuration: TimeSpan.FromSeconds(200),
                    isPlayingNow: true,
                    trackChangedUtc: t2);
                provider.PublishSyntheticStateForTest(
                    PlaybackStatus.Playing,
                    timelineRaw: TimeSpan.FromSeconds(5),
                    timelineDuration: TimeSpan.FromSeconds(200),
                    timelineUpdatedUtc: t2);

                var fallbackUrl = spotifyFallbackHit.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                var fallbackOk = lastActivity is not null
                    && lastActivity.Subtitle == "Only Album"
                    && lastActivity.AlbumTitle == "Only Album"
                    && fallbackUrl.Contains("artist_name=&album_name=Only%20Album", StringComparison.Ordinal);

                check("非 Apple 播放器保持原样不拆分，且空艺人回落展示专辑名同时不污染检索艺人字段",
                    spotifyNoSplitOk && fallbackOk,
                    $"noSplit={spotifyNoSplitOk} (url={spotifyDashUrl}), fallback={fallbackOk} (url={fallbackUrl})");
            }
            finally
            {
                provider.Stop();
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }
}
