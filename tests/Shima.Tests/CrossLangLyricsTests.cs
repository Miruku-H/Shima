using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Shima.Core;

namespace Shima.Tests;

/// <summary>
/// Apple Music 跨语言别名匹配、NetEase cloudsearch/pc 双结构解析与 LRCLIB 专辑回退回归测试。
/// 全程使用 Mock HTTP，纯确定性、零外部网络依赖、零磁盘污染。
/// </summary>
public sealed class CrossLangLyricsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(CrossLangLyricsTests), () => Run(), output);

    private const string AppleMusicSourceId = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";

    public static bool Run()
    {
        Console.WriteLine("=== Apple Music 跨语言歌词别名匹配与 LRCLIB 专辑回退回归自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. Chance meeting / KAF / Crazy for you / 330s 跨语言命中 邂逅，同时拒绝 Remix 与同名异艺人 ----
        {
            var kafOriginal = new LyricsService.SearchCandidate(
                "2026787183",
                "邂逅",
                ["花譜"],
                "狂想",
                330_213,
                TitleAliases: ["Chance meeting"],
                ArtistAliases: ["kaf", "かふ", "花谱"],
                AlbumAliases: ["Crazy for you"]);

            var kafRemix = new LyricsService.SearchCandidate(
                "2137411615",
                "邂逅(ueil Remix)",
                ["花譜"],
                "狂想γ",
                264_966,
                TitleAliases: ["Chance meeting(ueil Remix)"],
                ArtistAliases: ["kaf", "かふ", "花谱"]);

            var bryanFerry = new LyricsService.SearchCandidate(
                "1451926272",
                "Chance Meeting",
                ["The Bryan Ferry Orchestra"],
                "Babylon Berlin (Music from the Original TV Series)",
                267_650);

            var pickedNormalOrder = LyricsService.SelectBestCandidate(
                [kafOriginal, kafRemix, bryanFerry],
                "Chance meeting", "KAF", "Crazy for you", TimeSpan.FromSeconds(330));

            var pickedReversed = LyricsService.SelectBestCandidate(
                [bryanFerry, kafRemix, kafOriginal],
                "Chance meeting", "KAF", "Crazy for you", TimeSpan.FromSeconds(330));

            // 即使不给时长，Remix 与无关艺人仍必须被硬拒
            var rejectedRemixAndWrongArtist = LyricsService.SelectBestCandidate(
                [kafRemix, bryanFerry],
                "Chance meeting", "KAF", "Crazy for you", wantedDuration: null);

            // 明确请求 Remix 且时长匹配时可命中 Remix
            var pickedWantedRemix = LyricsService.SelectBestCandidate(
                [kafOriginal, kafRemix, bryanFerry],
                "Chance meeting (ueil Remix)", "KAF", "狂想γ", TimeSpan.FromSeconds(265));

            // 同条件平手时主标题精确匹配（1000）优先于别名精确匹配（920）
            var primaryExactWins = LyricsService.SelectBestCandidate(
                [
                    new LyricsService.SearchCandidate("10", "別名曲", ["Artist"], "Album", 200_000, TitleAliases: ["Same Title"]),
                    new LyricsService.SearchCandidate("20", "Same Title", ["Artist"], "Album", 200_000),
                ],
                "Same Title", "Artist", "Album", TimeSpan.FromSeconds(200));

            Check("Chance meeting / KAF / Crazy for you 命中 邂逅(2026787183)，硬拒 ueil Remix 与 Bryan Ferry，主标题平手胜出",
                pickedNormalOrder == "2026787183"
                && pickedReversed == "2026787183"
                && rejectedRemixAndWrongArtist is null
                && pickedWantedRemix == "2137411615"
                && primaryExactWins == "20",
                $"normal={pickedNormalOrder}, rev={pickedReversed}, rej={rejectedRemixAndWrongArtist ?? "null"}, remix={pickedWantedRemix}, primary={primaryExactWins}");
        }

        // ---- 2. 双结构 JSON 解析：cloudsearch/pc (ar/al/dt/alia/tns) 与 search/get (artists/album/duration/alias/transNames) ----
        {
            const string cloudSearchJson = """
                {
                  "code": 200,
                  "result": {
                    "songs": [
                      {
                        "id": 2026787183,
                        "name": "邂逅",
                        "alia": ["Chance meeting"],
                        "tns": [],
                        "dt": 330213,
                        "ar": [{ "name": "花譜", "alias": ["kaf", "かふ "], "tns": ["花谱"] }],
                        "al": { "name": "狂想", "tns": ["Crazy for you"] }
                      },
                      {
                        "id": "9999&evil=1",
                        "name": "Injected",
                        "dt": 180000,
                        "ar": [{ "name": "Bad" }],
                        "al": { "name": "Bad" }
                      }
                    ]
                  }
                }
                """;

            const string legacySearchJson = """
                {
                  "code": 200,
                  "result": {
                    "songs": [
                      {
                        "id": 1862376787,
                        "name": "Flow",
                        "alias": ["Flow Alias"],
                        "transNames": ["流动"],
                        "duration": 154545,
                        "artists": [{ "name": "RUQOA", "alias": ["ruqoa-alt"], "trans": "露可亚" }],
                        "album": { "name": "Flow", "transNames": ["流动专辑"] }
                      }
                    ]
                  }
                }
                """;

            using var cloudDoc = JsonDocument.Parse(cloudSearchJson);
            var cloudCands = LyricsService.ParseSearchCandidates(cloudDoc.RootElement);
            var cloudOk = cloudCands.Count == 1
                && cloudCands[0].Id == "2026787183"
                && cloudCands[0].Name == "邂逅"
                && cloudCands[0].DurationMs == 330_213
                && cloudCands[0].AlbumName == "狂想"
                && cloudCands[0].TitleAliases is ["Chance meeting"]
                && cloudCands[0].Artists is ["花譜"]
                && cloudCands[0].ArtistAliases is ["kaf", "かふ", "花谱"]
                && cloudCands[0].AlbumAliases is ["Crazy for you"];

            using var legacyDoc = JsonDocument.Parse(legacySearchJson);
            var legacyCands = LyricsService.ParseSearchCandidates(legacyDoc.RootElement);
            var legacyOk = legacyCands.Count == 1
                && legacyCands[0].Id == "1862376787"
                && legacyCands[0].Name == "Flow"
                && legacyCands[0].DurationMs == 154_545
                && legacyCands[0].AlbumName == "Flow"
                && legacyCands[0].TitleAliases is ["Flow Alias", "流动"]
                && legacyCands[0].Artists is ["RUQOA"]
                && legacyCands[0].ArtistAliases is ["ruqoa-alt", "露可亚"]
                && legacyCands[0].AlbumAliases is ["流动专辑"];

            Check("ParseSearchCandidates 完整解析 cloudsearch/pc 与 search/get 双结构，自动裁剪空白并拦截非法注入 ID",
                cloudOk && legacyOk,
                $"cloudOk={cloudOk}(n={cloudCands.Count}), legacyOk={legacyOk}(n={legacyCands.Count})");
        }

        // ---- 3. 修饰词硬门禁：主标题与命中别名均拒绝 remix/live/slowed/inst，且未命中动画 OP/ED 附注不误伤 ----
        {
            // 主标题带硬修饰词，即使别名干净也拒绝
            var rejPrimaryLive = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("1", "邂逅 (Live)", ["花譜"], "Live", 330_000, TitleAliases: ["Chance meeting"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));
            var rejPrimaryInst = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("2", "邂逅 (Instrumental)", ["花譜"], "Album", 330_000, TitleAliases: ["Chance meeting"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));

            // 主标题干净但命中别名带硬修饰词，同样拒绝
            var rejAliasRemix = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("3", "邂逅", ["花譜"], "Album", 330_000, TitleAliases: ["Chance meeting (ueil Remix)"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));
            var rejAliasLive = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("4", "邂逅", ["花譜"], "Album", 330_000, TitleAliases: ["Chance meeting (Live)"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));
            var rejAliasSlowed = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("5", "邂逅", ["花譜"], "Album", 330_000, TitleAliases: ["Chance meeting (Slowed)"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));
            var rejAliasInst = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("6", "邂逅", ["花譜"], "Album", 330_000, TitleAliases: ["Chance meeting (Off Vocal)"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));

            // 未命中的动画 OP/ED / 电影插曲附注或副标题不触发误拒
            var allowAnimeOpNote = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("7", "紅蓮華", ["LiSA"], "紅蓮華", 236_000, TitleAliases: ["TV动画《鬼灭之刃》片头曲", "现场纪念版附注"])],
                "紅蓮華", "LiSA", "紅蓮華", TimeSpan.FromSeconds(236));
            var allowOtherAliasNote = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("8", "邂逅", ["花譜"], "狂想", 330_213, TitleAliases: ["Chance meeting", "某动画现场插曲"], ArtistAliases: ["kaf"])],
                "Chance meeting", "KAF", null, TimeSpan.FromSeconds(330));
            var allowApologizeSubtitle = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("9", "Apologize", ["Timbaland", "OneRepublic"], "Apologize", 185_120, TitleAliases: ["Timbaland Remix"])],
                "Apologize", "Timbaland / OneRepublic", "Apologize", TimeSpan.FromSeconds(185));

            Check("硬修饰词在主标题和命中别名上均硬拒绝（remix/live/slowed/inst），未命中动画 OP/插曲附注不误伤",
                rejPrimaryLive is null && rejPrimaryInst is null
                && rejAliasRemix is null && rejAliasLive is null && rejAliasSlowed is null && rejAliasInst is null
                && allowAnimeOpNote == "7" && allowOtherAliasNote == "8" && allowApologizeSubtitle == "9",
                $"prim=({rejPrimaryLive},{rejPrimaryInst}), alias=({rejAliasRemix},{rejAliasLive},{rejAliasSlowed},{rejAliasInst}), allow=({allowAnimeOpNote},{allowOtherAliasNote},{allowApologizeSubtitle})");
        }

        // ---- 4. 艺人别名防蹭热度、无艺人严格门禁与多艺人不重复计分 ----
        {
            // 垃圾投稿人长别名（"周杰伦的迷妹"）不得通过子串匹配蹭到 "周杰伦"
            var rejectSpamArtistAlias = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("101", "晴天", ["沈幼楚"], "杂集", 269_000, ArtistAliases: ["周杰伦的迷妹", "翻唱精选"])],
                "晴天", "周杰伦", null, TimeSpan.FromSeconds(269));

            // 无艺人信息时，别名同样执行精确/核心精确门禁，拒绝子串包含（"Love" 不匹配别名 "Love Story"）
            var rejectNoArtistAliasSubstring = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("102", "恋の物語", ["Taylor Swift"], "Fearless", 235_000, TitleAliases: ["Love Story"])],
                "Love", "", null, TimeSpan.FromSeconds(235));
            var acceptNoArtistAliasExact = LyricsService.SelectBestCandidate(
                [new LyricsService.SearchCandidate("103", "愛", ["Artist"], "Album", 235_000, TitleAliases: ["Love"])],
                "Love", "", null, TimeSpan.FromSeconds(235));

            // 双艺人合作曲：单艺人带多个别名不得重复计数成 2 个艺人，应让真正双艺人候选胜出
            var multiArtistWinner = LyricsService.SelectBestCandidate(
                [
                    new LyricsService.SearchCandidate("201", "Duet", ["花譜"], "Solo", 200_000, ArtistAliases: ["kaf", "かふ", "花谱"]),
                    new LyricsService.SearchCandidate("202", "Duet", ["花譜", "Guiano"], "Collab", 200_000, ArtistAliases: ["kaf", "かふ"]),
                ],
                "Duet", "KAF & Guiano", null, TimeSpan.FromSeconds(200));

            Check("艺人别名精确匹配拦截垃圾长别名、无艺人时别名同样禁用子串、多艺人不把单人多别名重复计分",
                rejectSpamArtistAlias is null
                && rejectNoArtistAliasSubstring is null
                && acceptNoArtistAliasExact == "103"
                && multiArtistWinner == "202",
                $"spam={rejectSpamArtistAlias ?? "null"}, noArtSub={rejectNoArtistAliasSubstring ?? "null"}, noArtExact={acceptNoArtistAliasExact}, multi={multiArtistWinner}");
        }

        // ---- 5. Apple Music 专辑发行后缀归一与专辑译名加成 ----
        {
            var normOk = LyricsService.NormalizeAlbumForMatch("Flow - Single") == "flow"
                && LyricsService.NormalizeAlbumForMatch("Idol - EP") == "idol"
                && LyricsService.NormalizeAlbumForMatch("Album — EP") == "album"
                && LyricsService.NormalizeAlbumForMatch("Flow (Single)") == "flow"
                && LyricsService.NormalizeAlbumForMatch("Flow [EP]") == "flow"
                && LyricsService.NormalizeAlbumForMatch("Flow（Single）") == "flow"
                && LyricsService.NormalizeAlbumForMatch("EP") == "ep"
                && LyricsService.NormalizeAlbumForMatch("Single Ladies") == "singleladies";

            // 平手候选下，"Flow - Single" 正确命中专辑 "Flow"；"Crazy for you" 正确命中专辑 "狂想" (tns="Crazy for you")
            var flowAlbumTiebreak = LyricsService.SelectBestCandidate(
                [
                    new LyricsService.SearchCandidate("301", "Flow", ["RUQOA"], "Random Compilation", 154_545),
                    new LyricsService.SearchCandidate("302", "Flow", ["RUQOA"], "Flow", 154_545),
                ],
                "Flow", "RUQOA", "Flow - Single", TimeSpan.FromSeconds(154));

            var transAlbumTiebreak = LyricsService.SelectBestCandidate(
                [
                    new LyricsService.SearchCandidate("401", "邂逅", ["花譜"], "其他合辑", 330_213, TitleAliases: ["Chance meeting"], ArtistAliases: ["kaf"]),
                    new LyricsService.SearchCandidate("402", "邂逅", ["花譜"], "狂想", 330_213, TitleAliases: ["Chance meeting"], ArtistAliases: ["kaf"], AlbumAliases: ["Crazy for you"]),
                ],
                "Chance meeting", "KAF", "Crazy for you", TimeSpan.FromSeconds(330));

            Check("专辑后缀归一（- Single / - EP / (Single) / (EP)）与专辑译名加成准确决胜",
                normOk && flowAlbumTiebreak == "302" && transAlbumTiebreak == "402",
                $"normOk={normOk}, flow={flowAlbumTiebreak}, trans={transAlbumTiebreak}");
        }

        // ---- 6. NetEase 搜索路由：cloudsearch 正常命中不双发 / 404 与空结果回退 search/get / -460 绝不回退 ----
        {
            var (routeOk, routeDetail) = RunSearchRoutingTestsAsync().GetAwaiter().GetResult();
            Check("NetEase 搜索路由：cloudsearch 命中零双发、404/空结果干净回退 search/get、-460 冷却绝不二次请求",
                routeOk, routeDetail);
        }

        // ---- 7. LRCLIB 专辑回退与门禁保护 ----
        {
            var (lrclibOk, lrclibDetail) = RunLrclibAlbumFallbackTestsAsync().GetAwaiter().GetResult();
            Check("LRCLIB 专辑回退：404/无同步词在正时长下无专辑重试一次，无时长/429/503/instrumental:true 零重试且严格校核 ±3s",
                lrclibOk, lrclibDetail);
        }

        // ---- 8. 端到端 Mock Apple Music：Chance meeting/KAF 双语歌词 & Flow/RUQOA 纯音乐识别 ----
        {
            var (e2eOk, e2eDetail) = RunAppleMusicEndToEndTestsAsync().GetAwaiter().GetResult();
            Check("端到端 Apple Music Mock：Chance meeting/KAF 命中双语歌词且跳过 AMLL，Flow/RUQOA 识别纯音乐",
                e2eOk, e2eDetail);
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static async Task<(bool Ok, string Detail)> RunSearchRoutingTestsAsync()
    {
        var timeout = TimeSpan.FromSeconds(3);

        // (a) cloudsearch 正常命中 -> 只打 1 次 cloudsearch，绝不打 /api/search/get
        {
            var cloudCalls = 0;
            var legacyCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("/api/cloudsearch/pc", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref cloudCalls);
                    return Json("""{"code":200,"result":{"songs":[{"id":10001,"name":"邂逅","alia":["Chance meeting"],"dt":330213,"ar":[{"name":"花譜","alias":["kaf"]}],"al":{"name":"狂想","tns":["Crazy for you"]}}]}}""");
                }
                if (url.Contains("/api/search/get", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref legacyCalls);
                    return Json("""{"code":200,"result":{"songs":[]}}""");
                }
                if (url.Contains("/api/song/lyric?id=10001", StringComparison.Ordinal))
                {
                    return Json("""{"code":200,"lrc":{"lyric":"[00:10.00]CloudHit"}}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = false };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "Chance meeting", "KAF", null, AppleMusicSourceId, true, "Crazy for you", TimeSpan.FromSeconds(330), timeout).ConfigureAwait(false);

            if (cloudCalls != 1 || legacyCalls != 0 || src != LyricSourceKind.NetEaseLrc || lines is not [{ Text: "CloudHit" }])
                return (false, $"(a) cloudsearch hit failed: cloud={cloudCalls}, legacy={legacyCalls}, src={src}");
        }

        // (b) cloudsearch 返回 404 -> 回退 /api/search/get 成功
        {
            var cloudCalls = 0;
            var legacyCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("/api/cloudsearch/pc", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref cloudCalls);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                if (url.Contains("/api/search/get", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref legacyCalls);
                    return Json("""{"code":200,"result":{"songs":[{"id":10002,"name":"LegacySong","artists":[{"name":"Singer"}],"duration":200000}]}}""");
                }
                if (url.Contains("/api/song/lyric?id=10002", StringComparison.Ordinal))
                {
                    return Json("""{"code":200,"lrc":{"lyric":"[00:05.00]Fallback404OK"}}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = false };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "LegacySong", "Singer", null, AppleMusicSourceId, false, null, TimeSpan.FromSeconds(200), timeout).ConfigureAwait(false);

            if (cloudCalls != 1 || legacyCalls != 1 || src != LyricSourceKind.NetEaseLrc || lines is not [{ Text: "Fallback404OK" }])
                return (false, $"(b) 404 fallback failed: cloud={cloudCalls}, legacy={legacyCalls}, src={src}");
        }

        // (c) cloudsearch 返回空 songs:[] -> 回退 /api/search/get 成功
        {
            var cloudCalls = 0;
            var legacyCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("/api/cloudsearch/pc", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref cloudCalls);
                    return Json("""{"code":200,"result":{"songs":[]}}""");
                }
                if (url.Contains("/api/search/get", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref legacyCalls);
                    return Json("""{"code":200,"result":{"songs":[{"id":10003,"name":"EmptyCloud","artists":[{"name":"Singer"}],"duration":200000}]}}""");
                }
                if (url.Contains("/api/song/lyric?id=10003", StringComparison.Ordinal))
                {
                    return Json("""{"code":200,"lrc":{"lyric":"[00:05.00]FallbackEmptyOK"}}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = false };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "EmptyCloud", "Singer", null, AppleMusicSourceId, false, null, TimeSpan.FromSeconds(200), timeout).ConfigureAwait(false);

            if (cloudCalls != 1 || legacyCalls != 1 || src != LyricSourceKind.NetEaseLrc || lines is not [{ Text: "FallbackEmptyOK" }])
                return (false, $"(c) empty fallback failed: cloud={cloudCalls}, legacy={legacyCalls}, src={src}");
        }

        // (d) cloudsearch 返回 code=-460 -> 立即进入主机级冷却，绝不二次请求 /api/search/get
        {
            var cloudCalls = 0;
            var legacyCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("/api/cloudsearch/pc", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref cloudCalls);
                    return Json("""{"code":-460,"msg":"cheating"}""");
                }
                if (url.Contains("/api/search/get", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref legacyCalls);
                    return Json("""{"code":200,"result":{"songs":[]}}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = false };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            svc.TryGetWithSource("RateLimitedCloud", "Singer", null, AppleMusicSourceId, false, out _, out _, () => ready.TrySetResult(), null, TimeSpan.FromSeconds(200));
            await ready.Task.WaitAsync(timeout).ConfigureAwait(false);

            if (cloudCalls != 1 || legacyCalls != 0 || !svc.IsNetEaseCoolingDown)
                return (false, $"(d) -460 guard failed: cloud={cloudCalls}, legacy={legacyCalls}, cool={svc.IsNetEaseCoolingDown}");
        }

        return (true, "all 4 NetEase search routing cases passed");
    }

    private static async Task<(bool Ok, string Detail)> RunLrclibAlbumFallbackTestsAsync()
    {
        var timeout = TimeSpan.FromSeconds(3);

        // (a) 带专辑 404 + 正时长 -> 重试一次不带 album_name 且保留 duration，成功拿到同步歌词
        {
            var urls = new List<string>();
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    lock (urls) urls.Add(url);
                    if (url.Contains("album_name=", StringComparison.Ordinal))
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    return Json("""{"duration":213.2,"instrumental":false,"syncedLyrics":"[00:10.00]RecoveredWithoutAlbum\n"}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "Idol", "YOASOBI", null, AppleMusicSourceId, false, "Idol - Single", TimeSpan.FromSeconds(213), timeout).ConfigureAwait(false);

            var ok = src == LyricSourceKind.Lrclib
                && lines is [{ Text: "RecoveredWithoutAlbum" }]
                && urls.Count == 2
                && urls[0].Contains("album_name=", StringComparison.Ordinal)
                && urls[0].Contains("duration=213", StringComparison.Ordinal)
                && !urls[1].Contains("album_name=", StringComparison.Ordinal)
                && urls[1].Contains("duration=213", StringComparison.Ordinal);
            if (!ok) return (false, $"(a) 404 album fallback failed: src={src}, urls=[{string.Join(" | ", urls)}]");
        }

        // (b) 带专辑返回 200 但无 syncedLyrics（instrumental:false）+ 正时长 -> 重试一次不带 album_name 成功
        {
            var lrclibCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref lrclibCalls);
                    if (url.Contains("album_name=", StringComparison.Ordinal))
                        return Json("""{"duration":213,"instrumental":false,"syncedLyrics":null,"plainLyrics":"Unsynced only"}""");
                    return Json("""{"duration":213,"instrumental":false,"syncedLyrics":"[00:12.00]SyncedFromFallback\n"}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "Idol", "YOASOBI", null, AppleMusicSourceId, false, "Idol - Single", TimeSpan.FromSeconds(213), timeout).ConfigureAwait(false);

            if (lrclibCalls != 2 || src != LyricSourceKind.Lrclib || lines is not [{ Text: "SyncedFromFallback" }])
                return (false, $"(b) 200-no-synced fallback failed: calls={lrclibCalls}, src={src}");
        }

        // (c) duration 为 null 时绝不无专辑重试（无时长锁存在版本错配风险）
        {
            var lrclibCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref lrclibCalls);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                return Json("""{"code":200,"result":{"songs":[]}}""");
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var (lines, _) = await FetchWithSourceAsync(
                svc, "NoDurTrack", "Art", null, AppleMusicSourceId, false, "Some - Single", duration: null, timeout).ConfigureAwait(false);

            if (lrclibCalls != 1 || lines is not null)
                return (false, $"(c) null duration should not retry: calls={lrclibCalls}");
        }

        // (d) 429 与 503 绝不无专辑重试
        foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
        {
            var lrclibCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref lrclibCalls);
                    var resp = new HttpResponseMessage(status);
                    resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
                    return resp;
                }
                return Json("""{"code":200,"result":{"songs":[]}}""");
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            svc.TryGetWithSource("TransientTrack", "Art", null, AppleMusicSourceId, false, out _, out _, () => ready.TrySetResult(), "Some - Single", TimeSpan.FromSeconds(200));
            await ready.Task.WaitAsync(timeout).ConfigureAwait(false);

            if (lrclibCalls != 1)
                return (false, $"(d) {status} should not retry: calls={lrclibCalls}");
        }

        // (e) 首请求已确认 instrumental:true 时绝不无专辑重试，且返回规范纯音乐提示
        {
            var lrclibCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref lrclibCalls);
                    return Json("""{"duration":154,"instrumental":true,"syncedLyrics":null}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "Flow", "RUQOA", null, AppleMusicSourceId, false, "Flow - Single", TimeSpan.FromSeconds(154), timeout).ConfigureAwait(false);

            if (lrclibCalls != 1 || src != LyricSourceKind.Lrclib || lines is not [{ Text: var t }] || !Lyrics.IsInstrumentalNotice(t))
                return (false, $"(e) instrumental:true should not retry: calls={lrclibCalls}, src={src}");
        }

        // (f) 回退响应仍严格执行 ±3s 时长锁（超差 60s 必须拒绝）
        {
            var lrclibCalls = 0;
            using var handler = new MockHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref lrclibCalls);
                    if (url.Contains("album_name=", StringComparison.Ordinal))
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    return Json("""{"duration":260,"instrumental":false,"syncedLyrics":"[00:10.00]WrongVersionDuration\n"}""");
                }
                return Json("""{"code":200,"result":{"songs":[]}}""");
            });

            using var svc = new LyricsService(handler) { EnableAmllTtml = false, EnableLrclib = true };
            var (lines, src) = await FetchWithSourceAsync(
                svc, "DurLockTrack", "Art", null, AppleMusicSourceId, false, "Wrong Album", TimeSpan.FromSeconds(200), timeout).ConfigureAwait(false);

            if (lrclibCalls != 2 || lines is not null || src != LyricSourceKind.None)
                return (false, $"(f) fallback ±3s lock failed: calls={lrclibCalls}, src={src}");
        }

        return (true, "all 6 LRCLIB album fallback cases passed");
    }

    private static async Task<(bool Ok, string Detail)> RunAppleMusicEndToEndTestsAsync()
    {
        var timeout = TimeSpan.FromSeconds(3);
        var requestedUrls = new List<string>();
        var gate = new object();

        using var handler = new MockHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            lock (gate) requestedUrls.Add(url);

            if (url.StartsWith("https://lrclib.net/api/get?", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (url.Contains("/api/cloudsearch/pc", StringComparison.Ordinal))
            {
                if (url.Contains("Chance", StringComparison.OrdinalIgnoreCase))
                {
                    return Json("""
                        {
                          "code": 200,
                          "result": {
                            "songs": [
                              {
                                "id": 1451926272,
                                "name": "Chance Meeting",
                                "alia": [],
                                "tns": [],
                                "dt": 267650,
                                "ar": [{ "name": "The Bryan Ferry Orchestra" }],
                                "al": { "name": "Babylon Berlin" }
                              },
                              {
                                "id": 2137411615,
                                "name": "邂逅(ueil Remix)",
                                "alia": [],
                                "tns": ["Chance meeting(ueil Remix)"],
                                "dt": 264966,
                                "ar": [{ "name": "花譜", "alias": ["kaf", "かふ"], "tns": ["花谱"] }],
                                "al": { "name": "狂想γ" }
                              },
                              {
                                "id": 2026787183,
                                "name": "邂逅",
                                "alia": ["Chance meeting"],
                                "tns": [],
                                "dt": 330213,
                                "ar": [{ "name": "花譜", "alias": ["kaf", "かふ"], "tns": ["花谱"] }],
                                "al": { "name": "狂想", "tns": ["Crazy for you"] }
                              }
                            ]
                          }
                        }
                        """);
                }
                if (url.Contains("Flow", StringComparison.OrdinalIgnoreCase))
                {
                    return Json("""
                        {
                          "code": 200,
                          "result": {
                            "songs": [
                              {
                                "id": 1862376787,
                                "name": "Flow",
                                "alia": [],
                                "tns": [],
                                "dt": 154545,
                                "ar": [{ "name": "RUQOA" }],
                                "al": { "name": "Flow" }
                              }
                            ]
                          }
                        }
                        """);
                }
            }

            if (url.Contains("/api/song/lyric?id=2026787183", StringComparison.Ordinal))
            {
                return Json("""
                    {
                      "code": 200,
                      "lrc": { "lyric": "[00:20.00]君と出会えた奇跡\n[00:25.00]世界が変わった\n" },
                      "tlyric": { "lyric": "[00:20.00]与你邂逅的奇迹\n[00:25.00]世界就此改变\n" }
                    }
                    """);
            }

            if (url.Contains("/api/song/lyric?id=1862376787", StringComparison.Ordinal))
            {
                return Json("""{"code":200,"pureMusic":true,"lrc":{"lyric":""}}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var svc = new LyricsService(handler) { EnableAmllTtml = true, EnableLrclib = true };

        var (kafLines, kafSrc) = await FetchWithSourceAsync(
            svc, "Chance meeting", "KAF", null, AppleMusicSourceId, true, "Crazy for you", TimeSpan.FromSeconds(330), timeout).ConfigureAwait(false);

        var (flowLines, flowSrc) = await FetchWithSourceAsync(
            svc, "Flow", "RUQOA", null, AppleMusicSourceId, true, "Flow - Single", TimeSpan.FromSeconds(154), timeout).ConfigureAwait(false);

        List<string> snapshot;
        lock (gate) snapshot = [.. requestedUrls];

        var noAmll = !snapshot.Any(static u => u.Contains(".ttml", StringComparison.OrdinalIgnoreCase));
        var noLegacyFallback = !snapshot.Any(static u => u.Contains("/api/search/get", StringComparison.Ordinal));
        var cloudCount = snapshot.Count(static u => u.Contains("/api/cloudsearch/pc", StringComparison.Ordinal));

        var kafOk = kafSrc == LyricSourceKind.NetEaseLrc
            && kafLines is { Length: 2 }
            && kafLines[0] == new LyricLine(TimeSpan.FromSeconds(20), "君と出会えた奇跡", "与你邂逅的奇迹")
            && kafLines[1] == new LyricLine(TimeSpan.FromSeconds(25), "世界が変わった", "世界就此改变");

        var flowOk = flowSrc == LyricSourceKind.NetEaseLrc
            && flowLines is [{ Text: var flowTxt }]
            && Lyrics.IsInstrumentalNotice(flowTxt);

        var ok = kafOk && flowOk && noAmll && noLegacyFallback && cloudCount == 2;
        return (ok, $"kaf={kafOk}({kafSrc}), flow={flowOk}({flowSrc}), noAmll={noAmll}, noLegacy={noLegacyFallback}, cloudCount={cloudCount}");
    }

    private static async Task<(LyricLine[]? Lines, LyricSourceKind Source)> FetchWithSourceAsync(
        LyricsService svc,
        string title,
        string artist,
        string? genreTag,
        string? sourceAppId,
        bool wantTranslation,
        string? album,
        TimeSpan? duration,
        TimeSpan timeout)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!svc.TryGetWithSource(
            title, artist, genreTag, sourceAppId, wantTranslation,
            out var lines, out var source, () => ready.TrySetResult(), album, duration))
        {
            await ready.Task.WaitAsync(timeout).ConfigureAwait(false);
            svc.TryGetWithSource(
                title, artist, genreTag, sourceAppId, wantTranslation,
                out lines, out source, null, album, duration);
        }
        return (lines, source);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
