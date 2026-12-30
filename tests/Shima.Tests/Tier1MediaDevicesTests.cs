using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Core;
using Shima.Providers;

namespace Shima.Tests;

/// <summary>
/// Tier-1 媒体与设备修复专项回归测试：
/// - V-10: <see cref="FastHttp.ReadStringCappedAsync"/> 严格字节上限（含分块无 Content-Length 与 gzip 压缩炸弹防护）
/// - #89 P2-8: <see cref="LyricsService.ValidateNetEaseTrackId"/> / <see cref="LyricsService.ReadId"/> 曲目 ID 注入拦截
/// - V-11: <see cref="RecentMediaStore"/> DPAPI 瞬态加密失败保护磁盘历史与待重试状态
/// - V-17: <see cref="SideAlertsProvider"/> CoreAudio COM 全 MTA 生命周期（STA 调用 StartAsync/Stop/Dispose 不跨套间）
/// </summary>
public sealed class Tier1MediaDevicesTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(Tier1MediaDevicesTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== Tier-1 媒体与设备修复回归自检（V-10 / P2-8 / V-11 / V-17）===");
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

        // ---- 1. FastHttp.ReadStringCappedAsync: 正常边界、精确等于上限、超限分块不 OOM ----
        {
            var payload = new string('a', 1024);
            using var okResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            var withinCap = FastHttp.ReadStringCappedAsync(okResp, 2048).GetAwaiter().GetResult();

            using var exactResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "text/plain"),
            };
            var atExactCap = FastHttp.ReadStringCappedAsync(exactResp, 1024).GetAwaiter().GetResult();

            // 模拟无限/超大无 Content-Length 分块流（256 MB 理论总量，设置 32 KB 上限），验证读取总量被严格截断在上限附近
            var chunkedStream = new CountingRepeatingStream(totalBytes: 256L * 1024 * 1024, fillByte: (byte)'x');
            using var chunkedResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(chunkedStream),
            };
            var oversizedChunked = FastHttp.ReadStringCappedAsync(chunkedResp, 32 * 1024).GetAwaiter().GetResult();

            // 验证流式读取确实在 32 KB + 1 字节处立刻中止，绝未读入剩余 255+ MB
            var boundedRead = chunkedStream.TotalBytesDelivered <= (32 * 1024) + 1;
            Check("FastHttp.ReadStringCappedAsync 接受上限内/等边界文本并即时中止超大无 Content-Length 分块流",
                withinCap == payload
                && atExactCap == payload
                && oversizedChunked is null
                && boundedRead,
                $"within={withinCap?.Length}, exact={atExactCap?.Length}, over={oversizedChunked is not null}, delivered={chunkedStream.TotalBytesDelivered}");
        }

        // ---- 2. FastHttp.ReadStringCappedAsync + gzip 压缩炸弹（AutomaticDecompression 剥离 Content-Length 后依然受控） ----
        {
            // 构造 2 MB 全零文本并 gzip 压缩为 ~2 KB，经 DecompressionMethods.All 解压后尝试以 64 KB 上限读取
            var rawUncompressed = new byte[2 * 1024 * 1024];
            Array.Fill(rawUncompressed, (byte)'Z');
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    gz.Write(rawUncompressed, 0, rawUncompressed.Length);
                }
                compressed = ms.ToArray();
            }

            // 模拟 AutomaticDecompression 解压后的无 Content-Length GZipStream 响应
            using var compressedInput = new MemoryStream(compressed, writable: false);
            using var decompressingStream = new GZipStream(compressedInput, CompressionMode.Decompress);
            using var gzipResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(decompressingStream),
            };
            var bombResult = FastHttp.ReadStringCappedAsync(gzipResp, 64 * 1024).GetAwaiter().GetResult();

            // 合法小型 gzip 响应在上限内应完整解码返回
            var smallPlain = """{"ok":true,"msg":"你好世界"}""";
            byte[] smallGzip;
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    var bytes = Encoding.UTF8.GetBytes(smallPlain);
                    gz.Write(bytes, 0, bytes.Length);
                }
                smallGzip = ms.ToArray();
            }
            using var smallInput = new MemoryStream(smallGzip, writable: false);
            using var smallDecompress = new GZipStream(smallInput, CompressionMode.Decompress);
            using var smallResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(smallDecompress),
            };
            smallResp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            var smallResult = FastHttp.ReadStringCappedAsync(smallResp, 64 * 1024).GetAwaiter().GetResult();

            Check("FastHttp.ReadStringCappedAsync 拦截 gzip 压缩炸弹并正常解码上限内 gzip UTF-8 响应",
                compressed.Length < 16 * 1024
                && bombResult is null
                && smallResult == smallPlain,
                $"compressed={compressed.Length}B, bombNull={bombResult is null}, smallOk={smallResult == smallPlain}");
        }

        // ---- 2b. GeoLocation.TryResolveRegionAsync 拦截超大响应（> DefaultMaxResponseBytes）且流式提前中止 ----
        {
            var oversizedGeoStream = new CountingRepeatingStream(totalBytes: 16L * 1024 * 1024, fillByte: (byte)' ');
            using var geoHandler = new DelegateHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(oversizedGeoStream),
            });
            using var geoHttp = new HttpClient(geoHandler, disposeHandler: false);
            var region = GeoLocation.TryResolveRegionAsync(
                geoHttp,
                new GeoLocation.Coordinate(39.9, 116.4, "manual")).GetAwaiter().GetResult();
            var geoBounded = oversizedGeoStream.TotalBytesDelivered <= FastHttp.DefaultMaxResponseBytes + 1;

            Check("GeoLocation.TryResolveRegionAsync 对超限响应提前截断并返回 null (geo/ResponseTooLarge)",
                region is null
                && GeoLocation.LastError == "geo/ResponseTooLarge"
                && geoBounded,
                $"region={region}, lastErr={GeoLocation.LastError}, delivered={oversizedGeoStream.TotalBytesDelivered}");
        }

        // ---- 3. LyricsService ID 校验与 URL 注入拦截 (#89 P2-8) ----
        {
            var validNumeric = LyricsService.ValidateNetEaseTrackId("1419449691") == "1419449691";
            var validLeadingZero = LyricsService.ValidateNetEaseTrackId("00012345") == "12345";

            string?[] badIds =
            [
                null,
                "",
                "0",
                "0000",
                "-12345",
                "12345&lv=1&evil=1",
                "12345#fragment",
                "12345/../../admin",
                " 12345 ",
                "12345\r\nX-Injected: 1",
                "12345abc",
                "１２３４５", // 全角数字非 ASCII
            ];
            var allBadRejected = badIds.All(id => LyricsService.ValidateNetEaseTrackId(id) is null);

            static string? ParseSongId(string json)
            {
                using var doc = JsonDocument.Parse(json);
                return LyricsService.ReadId(doc.RootElement);
            }

            var jsonNumOk = ParseSongId("""{"id": 186016}""") == "186016";
            var jsonStrOk = ParseSongId("""{"id": "186016"}""") == "186016";
            var jsonZeroRejected = ParseSongId("""{"id": 0}""") is null && ParseSongId("""{"id": -5}""") is null;
            var jsonInjectRejected = ParseSongId("""{"id": "186016&evil=true"}""") is null
                && ParseSongId("""{"id": "186016#hash"}""") is null
                && ParseSongId("""{"id": "186016/path"}""") is null;

            // 端到端搜索回归：恶意搜索接口返回含注入字符的曲目 ID 时，绝不拼接请求 /api/song/lyric
            var requestedUrls = new List<string>();
            using var mockHandler = new DelegateHttpHandler(req =>
            {
                var url = req.RequestUri?.AbsoluteUri ?? "";
                lock (requestedUrls) requestedUrls.Add(url);

                if (url.Contains("/api/search/get", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"code":200,"result":{"songs":[{"id":"186016&lv=999#inject","name":"Injection Song","artists":[{"name":"Tester"}],"duration":200000}]}}""",
                            Encoding.UTF8,
                            "application/json"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var lyricsSvc = new LyricsService(mockHandler, disposeHandler: false)
            {
                EnableAmllTtml = false,
                EnableLrclib = false,
            };
            using var done = new ManualResetEventSlim(false);
            lyricsSvc.TryGetWithSource(
                "Injection Song", "Tester", null, "cloudmusic.exe", true,
                out _, out _, onReady: () => done.Set(), duration: TimeSpan.FromSeconds(200));
            var completed = done.Wait(TimeSpan.FromSeconds(5));
            bool noLyricUrlRequested;
            lock (requestedUrls)
            {
                noLyricUrlRequested = requestedUrls.Count >= 1
                    && !requestedUrls.Any(u => u.Contains("/api/song/lyric", StringComparison.Ordinal)
                                            || u.Contains("evil", StringComparison.Ordinal)
                                            || u.Contains("inject", StringComparison.Ordinal));
            }

            Check("LyricsService.ValidateNetEaseTrackId / ReadId 严格校验正 ASCII 数字并拦截 URL 注入",
                validNumeric && validLeadingZero && allBadRejected
                && jsonNumOk && jsonStrOk && jsonZeroRejected && jsonInjectRejected
                && completed && noLyricUrlRequested,
                $"valid=({validNumeric},{validLeadingZero}), badRej={allBadRejected}, json=({jsonNumOk},{jsonStrOk},{jsonZeroRejected},{jsonInjectRejected}), e2e=({completed},{noLyricUrlRequested})");
        }

        // ---- 4. RecentMediaStore DPAPI 瞬态加密失败保护磁盘历史与待重试状态 (V-11) ----
        {
            var dir = Path.Combine(Path.GetTempPath(), $"shima-tier1-recent-{Guid.NewGuid():N}");
            try
            {
                var failDpapi = false;
                var png = CreateTinyPngBytes();
                var store = new RecentMediaStore(
                    dir,
                    maxItems: 10,
                    protectText: plain => failDpapi
                        ? throw new CryptographicException("simulated transient DPAPI failure")
                        : SecureText.Protect(plain));

                var t0 = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
                var first = store.RecordTrack("晴天", "周杰伦", "叶惠美", "cloudmusic.exe", t0, png, "#DC143C");
                var initialDiskBytes = File.ReadAllBytes(store.DataPath);
                var artExistsBefore = first?.ArtworkPath is not null && File.Exists(first.ArtworkPath);

                // 模拟 DPAPI 瞬态故障：新增曲目必须中止写盘、保留磁盘原文件与封面，并保持 HasPendingSave == true
                failDpapi = true;
                store.RecordTrack("夜曲", "周杰伦", "十一月的萧邦", "cloudmusic.exe", t0.AddMinutes(3));

                var diskBytesDuringFailure = File.ReadAllBytes(store.DataPath);
                var diskUnchanged = initialDiskBytes.SequenceEqual(diskBytesDuringFailure);
                var pendingWhileFailed = store.HasPendingSave;
                var artStillExists = first?.ArtworkPath is not null && File.Exists(first.ArtworkPath);

                // 从磁盘冷重读确认原有历史 100% 完好，绝未被空列表覆写
                var verifierBeforeRecovery = new RecentMediaStore(dir);
                verifierBeforeRecovery.Load();
                var intactOnDisk = verifierBeforeRecovery.Count == 1
                    && verifierBeforeRecovery.GetItems()[0].Title == "晴天";

                // 模拟 DPAPI 恢复：RetryPendingSave 成功落盘两条完整历史并清除 HasPendingSave
                failDpapi = false;
                store.RetryPendingSave();
                var pendingCleared = !store.HasPendingSave;

                var verifierAfterRecovery = new RecentMediaStore(dir);
                verifierAfterRecovery.Load();
                var recoveredItems = verifierAfterRecovery.GetItems();
                var recoveredOk = recoveredItems.Count == 2
                    && recoveredItems[0].Title == "夜曲"
                    && recoveredItems[1].Title == "晴天"
                    && !string.IsNullOrEmpty(recoveredItems[1].ArtworkPath)
                    && File.Exists(recoveredItems[1].ArtworkPath);

                Check("RecentMediaStore DPAPI 瞬态失败时不覆写磁盘历史/封面、保留重试标记并在恢复后完整补写",
                    artExistsBefore && diskUnchanged && pendingWhileFailed && artStillExists
                    && intactOnDisk && pendingCleared && recoveredOk,
                    $"artBefore={artExistsBefore}, unchanged={diskUnchanged}, pending={pendingWhileFailed}, artAfter={artStillExists}, intact={intactOnDisk}, cleared={pendingCleared}, recovered={recoveredOk}({recoveredItems.Count})");
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        // ---- 5. SideAlertsProvider CoreAudio COM 全 MTA 生命周期 (V-17) ----
        {
            ApartmentState? callerApartment = null;
            ApartmentState? bindApartment = null;
            ApartmentState? teardownApartment = null;
            Exception? staError = null;
            bool lifecycleOk = false;

            var staThread = new Thread(() =>
            {
                try
                {
                    callerApartment = Thread.CurrentThread.GetApartmentState();
                    var fakeNative = new NoopSideAlertsNative();
                    using var provider = new SideAlertsProvider(
                        powerProvider: null,
                        downloadsDirOverride: null,
                        clock: null,
                        enableNativeHooks: true,
                        native: fakeNative,
                        hookDispatcherOverride: null,
                        enableMicWatcher: true,
                        downloadsResolver: () => null);

                    // 从 STA 线程触发 StartAsync -> COM 绑定必须切至 MTA 执行且不阻塞/死锁
                    var startTask = provider.StartAsync();
                    startTask.Wait(TimeSpan.FromSeconds(5));
                    bindApartment = provider.LastMicBindApartmentForTest;

                    // 快速重入 Stop -> StartAsync -> Dispose 均必须安全清理，COM 卸载同样在 MTA 执行
                    provider.Stop();
                    provider.WaitMicMtaForTestAsync().Wait(TimeSpan.FromSeconds(5));
                    teardownApartment = provider.LastMicTeardownApartmentForTest;

                    provider.StartAsync().Wait(TimeSpan.FromSeconds(5));
                    provider.Dispose();
                    provider.WaitMicMtaForTestAsync().Wait(TimeSpan.FromSeconds(5));

                    lifecycleOk = !provider.IsActive;
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            var joined = staThread.Join(TimeSpan.FromSeconds(15));

            Check("SideAlertsProvider 在 STA 线程调用 StartAsync/Stop/Dispose 时 CoreAudio COM 绑定与释放全程运行于 MTA",
                joined && staError is null && lifecycleOk
                && callerApartment == ApartmentState.STA
                && bindApartment == ApartmentState.MTA
                && teardownApartment == ApartmentState.MTA,
                $"joined={joined}, err={staError?.GetType().Name}:{staError?.Message}, caller={callerApartment}, bind={bindApartment}, teardown={teardownApartment}, lifecycle={lifecycleOk}");
        }

        Console.WriteLine($"  Tier-1 媒体与设备自检结果：{pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static byte[] CreateTinyPngBytes()
    {
        var wb = new WriteableBitmap(8, 8, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[8 * 8 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x3C;
            pixels[i + 1] = 0x14;
            pixels[i + 2] = 0xDC;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, 8, 8), pixels, 8 * 4, 0);
        wb.Freeze();

        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        encoder.Save(ms);
        return ms.ToArray();
    }

    private sealed class CountingRepeatingStream(long totalBytes, byte fillByte) : Stream
    {
        private long _remaining = totalBytes;

        public long TotalBytesDelivered { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0 || count <= 0) return 0;
            var toCopy = (int)Math.Min(count, _remaining);
            Array.Fill(buffer, fillByte, offset, toCopy);
            _remaining -= toCopy;
            TotalBytesDelivered += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_remaining <= 0 || buffer.Length == 0) return ValueTask.FromResult(0);
            var toCopy = (int)Math.Min(buffer.Length, _remaining);
            buffer.Span[..toCopy].Fill(fillByte);
            _remaining -= toCopy;
            TotalBytesDelivered += toCopy;
            return ValueTask.FromResult(toCopy);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelegateHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class NoopSideAlertsNative : SideAlertsProvider.ISideAlertsNative
    {
        public IntPtr SetLowLevelKeyboardHook(SideAlertsProvider.LowLevelKeyboardProc proc) => IntPtr.Zero;
        public bool UnhookWindowsHookEx(IntPtr hook) => true;
        public IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam) => IntPtr.Zero;
        public int ReadVirtualKeyCode(IntPtr lParam) => 0;
        public bool ReadCapsLockOn() => false;
        public bool TryRegisterBrightness(SideAlertsProvider.DeviceNotifyCallbackRoutine callback, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            return false;
        }
        public void UnregisterBrightness(IntPtr handle) { }
    }
}
