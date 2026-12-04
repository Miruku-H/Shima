using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using IslandX.Contracts;
using IslandX.Core;
using IslandX.Providers;

namespace WeatherProbe;

public static class MediaLyricsTests
{
    public static bool Run()
    {
        Console.WriteLine("=== 墙内加载与歌词精准度专项回归自检 ===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. LRC [offset:+/-ms]、译文继承偏移、4-6 位小数秒、制作人员行过滤 ----
        var lrcPositiveOffset = """
            [offset:1200]
            [00:01.000]前奏贴零保护
            [00:05.000]合声：周杰伦
            [00:06.000]合声编写：某某
            [00:07.000]录音工程：杨瑞代
            [00:08.000]混音工程：林迈可
            [00:09.000]OP : JVR Music
            [00:10.000]When the night falls
            [00:12.3456]四位小数歌词
            """;
        var tlyricNoOffsetTag = """
            [00:10.000]当夜幕降临
            """;
        var parsedPos = Lyrics.Parse(lrcPositiveOffset, tlyricNoOffsetTag);
        Check("LRC 正数 offset 提前时间轴、译文继承偏移不丢翻译、过滤合声/录音工程且支持4位小数",
            parsedPos.Length == 3
            && parsedPos[0] is { Text: "前奏贴零保护" } && parsedPos[0].Time == TimeSpan.Zero
            && parsedPos[1] is { Text: "When the night falls", Translation: "当夜幕降临" }
            && Math.Abs((parsedPos[1].Time - TimeSpan.FromMilliseconds(8800)).TotalMilliseconds) < 1
            && parsedPos[2] is { Text: "四位小数歌词" }
            && Math.Abs((parsedPos[2].Time - TimeSpan.FromSeconds(12.3456 - 1.2)).TotalMilliseconds) < 1,
            $"count={parsedPos.Length}, items=[{string.Join(" | ", parsedPos.Select(x => $"{x.Time.TotalSeconds:F3}:{x.Text}/{x.Translation}"))}]");

        var parsedNeg = Lyrics.Parse("[offset:-450]\n[00:10.000]延后歌词\n");
        Check("LRC 负数 offset 延后时间轴",
            parsedNeg.Length == 1
            && Math.Abs((parsedNeg[0].Time - TimeSpan.FromMilliseconds(10450)).TotalMilliseconds) < 1,
            $"time={parsedNeg.FirstOrDefault().Time}");

        // ---- 2. NCM-0 毒化拦截与 NFD 假名合成归一 ----
        Check("ExtractNcmId 拦截 NCM-0 / NCM-000 并正常提取有效 ID",
            LyricsService.ExtractNcmId("NCM-0") is null
            && LyricsService.ExtractNcmId("Pop NCM-000") is null
            && LyricsService.ExtractNcmId("Rock NCM-186016") == "186016"
            && LyricsService.KeyOf("Exoplanetary Mirage", "Artist", "NCM-0") == "q:Exoplanetary Mirage\0Artist",
            $"ncm0={LyricsService.ExtractNcmId("NCM-0")}, key={LyricsService.KeyOf("Exoplanetary Mirage", "Artist", "NCM-0")}");

        var nfdKana = "好きなのて\u3099。";
        var nfcKana = "好きなので。";
        Check("Normalize 对 NFD 浊音假名做 FormKC 合成，不再丢失浊点",
            LyricsService.Normalize(nfdKana) == LyricsService.Normalize(nfcKana),
            $"nfd={LyricsService.Normalize(nfdKana)}, nfc={LyricsService.Normalize(nfcKana)}");

        // ---- 3. SelectBestCandidate 版本修饰词 / 艺人门禁 / 时长接近度评分 ----
        var slowedCandidates = new LyricsService.SearchCandidate[]
        {
            new("2061508316", "TIRED OF PROBLEMS", ["NUEKI", "TOLCHONOV"], "TIRED OF PROBLEMS", 109_268),
            new("2061508318", "TIRED OF PROBLEMS (SLOWED)", ["NUEKI", "TOLCHONOV"], "TIRED OF PROBLEMS", 129_942),
        };
        var pickedSlowed = LyricsService.SelectBestCandidate(
            slowedCandidates, "TIRED OF PROBLEMS (SLOWED)", "NUEKI / TOLCHONOV", "TIRED OF PROBLEMS", TimeSpan.FromMilliseconds(129_942));
        var pickedNormal = LyricsService.SelectBestCandidate(
            slowedCandidates.Reverse().ToArray(), "TIRED OF PROBLEMS", "NUEKI / TOLCHONOV", "TIRED OF PROBLEMS", TimeSpan.FromMilliseconds(109_268));
        Check("SelectBestCandidate 严格区分原速版与 (SLOWED) 降速版",
            pickedSlowed == "2061508318" && pickedNormal == "2061508316",
            $"slowed={pickedSlowed}, normal={pickedNormal}");

        var apologizeCandidates = new LyricsService.SearchCandidate[]
        {
            new("21803604", "Apologize", ["Timbaland", "OneRepublic"], "Compilation Hits", 192_500),
            new("5043882", "Apologize", ["Timbaland", "OneRepublic"], "Shock Value", 184_399),
        };
        var pickedApologize = LyricsService.SelectBestCandidate(
            apologizeCandidates, "Apologize", "Timbaland / OneRepublic", "Shock Value", TimeSpan.FromMilliseconds(184_399));
        Check("SelectBestCandidate 同名同艺人多版本优先命中精确时长与专辑",
            pickedApologize == "5043882",
            $"picked={pickedApologize}");

        var shishamoCandidates = new LyricsService.SearchCandidate[]
        {
            new("33735066", "好きなので。", ["翻唱投稿者"], "Cover", 117_472),
            new("38019747", "好きなので。", ["SHISHAMO"], "SHISHAMO 3", 269_013),
        };
        var pickedShishamo = LyricsService.SelectBestCandidate(
            shishamoCandidates, nfdKana, "SHISHAMO", "SHISHAMO 3", TimeSpan.FromMilliseconds(269_013));
        var rejectedWrongArtist = LyricsService.SelectBestCandidate(
            [new("999", "晴天", ["完全无关翻唱者"], "某翻唱辑", 269_000)],
            "晴天", "周杰伦", "叶惠美", TimeSpan.FromSeconds(269));
        Check("SelectBestCandidate 拒绝零交集艺人翻唱并兼容 NFD 标题匹配原唱",
            pickedShishamo == "38019747" && rejectedWrongArtist is null,
            $"shishamo={pickedShishamo}, wrongArtist={rejectedWrongArtist ?? "null"}");

        // ---- 4. LyricsService 瞬态风控码 (-460) 不污染负缓存 & 歌词封面共享搜索 ID ----
        var (throttleOk, throttleDetail) = RunThrottleAndDedupTestsAsync().GetAwaiter().GetResult();
        Check("LyricsService 遇到 code=-460 不固化空缓存，且歌词与封面共享单次搜索请求",
            throttleOk, throttleDetail);

        // ---- 5. MediaSessionProvider.AdvanceTimelinePosition 暂停恢复零跳秒与新鲜时间轴补偿 ----
        TestTimelineStateMachine(Check);

        // ---- 6. FastHttp IPv4 优先排序 & ActivityScheduler 并发启动 ----
        var mixedIps = new[]
        {
            IPAddress.Parse("240e:1c:200::1"),
            IPAddress.Parse("2001:4860:4860::8888"),
            IPAddress.Parse("59.111.160.195"),
            IPAddress.Parse("115.236.118.33"),
        };
        var orderedIps = FastHttp.OrderAddressesIpv4First(mixedIps);
        Check("FastHttp.OrderAddressesIpv4First 将 IPv4 排在 IPv6 之前且保持同族相对顺序",
            orderedIps.Count == 4
            && orderedIps[0].Equals(IPAddress.Parse("59.111.160.195"))
            && orderedIps[1].Equals(IPAddress.Parse("115.236.118.33"))
            && orderedIps[2].Equals(IPAddress.Parse("240e:1c:200::1"))
            && orderedIps[3].Equals(IPAddress.Parse("2001:4860:4860::8888")),
            string.Join(", ", orderedIps));

        var (schedOk, schedDetail) = RunSchedulerConcurrencyTestAsync().GetAwaiter().GetResult();
        Check("ActivityScheduler.StartAllAsync 并行启动 Provider，慢组件与异常组件不阻塞兄弟组件",
            schedOk, schedDetail);

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static void TestTimelineStateMachine(Action<string, bool, string> check)
    {
        var t0 = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
        var dur = TimeSpan.FromSeconds(240);

        // 场景 A：播放到 80s -> 暂停 3 分钟 -> 恢复播放（播放器未刷新 LastUpdatedTime，raw 仍为 80s）
        TimeSpan lastRep = TimeSpan.MinValue;
        DateTime lastRepUtc = DateTime.MinValue;
        DateTime lastTlUtc = DateTime.MinValue;
        long lastRepTick = 0;
        bool wasPlaying = false;

        var tlStamp = t0;
        var (p1, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(80), dur, isPlaying: true, tlStamp, t0, 10_000,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        // 播放推进 2s -> 82s
        var (p2, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(80), dur, isPlaying: true, tlStamp, t0.AddSeconds(2), 12_000,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        // 在 82s 处暂停（播放器上报 raw=82s，tlStamp=t0+2s）
        var pauseStamp = t0.AddSeconds(2);
        var (pPause, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(82), dur, isPlaying: false, pauseStamp, t0.AddSeconds(2), 12_000,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        // 暂停整整 180s 后恢复播放（raw 仍为 82s，LastUpdatedTime 仍是暂停时的 pauseStamp）
        var (pResumeLong, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(82), dur, isPlaying: true, pauseStamp, t0.AddSeconds(182), 192_000,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        // 恢复后继续播 1.5s -> 83.5s
        var (pAfterResume, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(82), dur, isPlaying: true, pauseStamp, t0.AddSeconds(183.5), 193_500,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);

        check("长暂停（3分钟）恢复播放不把暂停时长外推成跳秒",
            p1 == TimeSpan.FromSeconds(80)
            && p2 == TimeSpan.FromSeconds(82)
            && pPause == TimeSpan.FromSeconds(82)
            && pResumeLong == TimeSpan.FromSeconds(82)
            && pAfterResume == TimeSpan.FromSeconds(83.5),
            $"p1={p1}, p2={p2}, pause={pPause}, resume={pResumeLong}, after={pAfterResume}");

        // 场景 B：短暂停（1.5s < 5s 新鲜度阈值）恢复播放，LastUpdatedTime 未变，同样不得误加 1.5s
        var shortPauseTime = t0.AddSeconds(184);
        MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(84), dur, isPlaying: false, shortPauseTime, shortPauseTime, 194_000,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        var (pResumeShort, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(84), dur, isPlaying: true, shortPauseTime, shortPauseTime.AddSeconds(1.5), 195_500,
            ref lastRep, ref lastRepUtc, ref lastTlUtc, ref lastRepTick, ref wasPlaying);
        check("短暂停（1.5s < 5s）恢复播放不误把暂停前时间戳当作新鲜滞后",
            pResumeShort == TimeSpan.FromSeconds(84),
            $"resumeShort={pResumeShort}");

        // 场景 C：中途首次接入正在播放的歌曲（播放器 2.2s 前刚刷新过 raw=30s），以及非法 1601 时间戳防护
        TimeSpan freshRep = TimeSpan.MinValue, staleRep = TimeSpan.MinValue;
        DateTime freshRepUtc = DateTime.MinValue, staleRepUtc = DateTime.MinValue;
        DateTime freshTlUtc = DateTime.MinValue, staleTlUtc = DateTime.MinValue;
        long freshTick = 0, staleTick = 0;
        bool freshWas = false, staleWas = false;

        var (pMidAttach, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(30), dur, isPlaying: true, t0.AddMilliseconds(-2200), t0, 50_000,
            ref freshRep, ref freshRepUtc, ref freshTlUtc, ref freshTick, ref freshWas);
        var (pEpochAttach, _) = MediaSessionProvider.AdvanceTimelinePosition(
            TimeSpan.FromSeconds(30), dur, isPlaying: true, DateTime.MinValue, t0, 50_000,
            ref staleRep, ref staleRepUtc, ref staleTlUtc, ref staleTick, ref staleWas);
        check("首次接入新鲜时间轴自动补偿滞后（+2.2s），且忽略 1601 纪元无效时间戳",
            pMidAttach == TimeSpan.FromMilliseconds(32_200)
            && pEpochAttach == TimeSpan.FromSeconds(30),
            $"midAttach={pMidAttach}, epochAttach={pEpochAttach}");
    }

    private static async Task<(bool Ok, string Detail)> RunThrottleAndDedupTestsAsync()
    {
        // 1) 测试 code=-460 不污染 _cache
        var lyricCalls = 0;
        using var throttleHandler = new MockHttpHandler(req =>
        {
            var n = Interlocked.Increment(ref lyricCalls);
            var body = n == 1
                ? """{"code":-460,"msg":"cheating"}"""
                : """{"code":200,"lrc":{"lyric":"[00:28.940]故事的小黄花\n"},"tlyric":{"lyric":""}}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        });

        using var svc1 = new LyricsService(throttleHandler);
        svc1.TryGet("晴天", "周杰伦", "NCM-186016", out _);

        var ready1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var poisoned = false;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2500)
        {
            await Task.Delay(20);
            if (lyricCalls >= 1)
            {
                var hit = svc1.TryGet("晴天", "周杰伦", "NCM-186016", out var checkLines, () => ready1.TrySetResult(true));
                if (hit && checkLines is null)
                {
                    poisoned = true;
                    break;
                }
                if (hit && checkLines is { Length: > 0 })
                {
                    ready1.TrySetResult(true);
                    break;
                }
                if (lyricCalls >= 2) break;
            }
        }

        if (poisoned) return (false, "code=-460 被错误写入负缓存");
        await ready1.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var ok1 = svc1.TryGet("晴天", "周杰伦", "NCM-186016", out var recoveredLines)
            && recoveredLines is [{ Text: "故事的小黄花" }];
        if (!ok1) return (false, $"重试后未恢复歌词, calls={lyricCalls}");

        // 2) 测试无 NCM-ID 时 TryGet 与 FetchAlbumArtworkBytesAsync 共享单次搜索
        var searchCalls = 0;
        using var dedupHandler = new MockHttpHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (url.Contains("/api/search/get", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref searchCalls);
                return Json("""{"code":200,"result":{"songs":[{"id":186016,"name":"晴天","artists":[{"name":"周杰伦"}],"album":{"name":"叶惠美"},"duration":269000}]}}""");
            }
            if (url.Contains("/api/song/lyric", StringComparison.Ordinal))
            {
                return Json("""{"code":200,"lrc":{"lyric":"[00:10.000]合声：周杰伦\n[00:28.940]故事的小黄花\n"},"tlyric":{"lyric":""}}""");
            }
            if (url.Contains("/api/song/detail", StringComparison.Ordinal))
            {
                return Json("""{"code":200,"songs":[{"id":186016,"album":{"picUrl":"http://p1.music.126.net/test.jpg"}}]}""");
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]),
            };

            static HttpResponseMessage Json(string s) => new(HttpStatusCode.OK)
            {
                Content = new StringContent(s, Encoding.UTF8, "application/json"),
            };
        });

        using var svc2 = new LyricsService(dedupHandler);
        var ready2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        svc2.TryGet("晴天", "周杰伦", null, out _, () => ready2.TrySetResult(true), "叶惠美", TimeSpan.FromSeconds(269));
        var artTask = svc2.FetchAlbumArtworkBytesAsync("晴天", "周杰伦", null, "叶惠美", TimeSpan.FromSeconds(269));

        var artBytes = await artTask.WaitAsync(TimeSpan.FromSeconds(2));
        await ready2.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var hasLyrics = svc2.TryGet("晴天", "周杰伦", null, out var lines2)
            && lines2 is [{ Text: "故事的小黄花" }];

        return (searchCalls == 1 && artBytes is { Length: 4 } && hasLyrics,
            $"searchCalls={searchCalls}, artLen={artBytes?.Length ?? -1}, hasLyrics={hasLyrics}");
    }

    private static async Task<(bool Ok, string Detail)> RunSchedulerConcurrencyTestAsync()
    {
        using var scheduler = new ActivityScheduler();
        var fastStartedAtMs = -1L;
        var sw = Stopwatch.StartNew();

        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.Register(new DelegateProvider("slow", async () => await slowGate.Task));
        scheduler.Register(new DelegateProvider("boom", () => throw new InvalidOperationException("simulated failure")));
        scheduler.Register(new DelegateProvider("fast", () =>
        {
            fastStartedAtMs = sw.ElapsedMilliseconds;
            return Task.CompletedTask;
        }));

        var startAllTask = scheduler.StartAllAsync();
        await Task.Delay(40);
        var fastRanWhileSlowBlocked = fastStartedAtMs >= 0 && !startAllTask.IsCompleted;

        slowGate.TrySetResult();
        await startAllTask.WaitAsync(TimeSpan.FromSeconds(2));

        return (fastRanWhileSlowBlocked, $"fastStartedAtMs={fastStartedAtMs}");
    }

    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class DelegateProvider(string id, Func<Task> onStart) : IIslandProvider
    {
        public string Id { get; } = id;
        public event Action<IslandActivity?>? ActivityChanged { add { } remove { } }
        public Task StartAsync() => onStart();
        public void Stop() { }
    }
}
