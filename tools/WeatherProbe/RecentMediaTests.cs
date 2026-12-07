using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IslandX.Core;
using IslandX.Providers;

namespace WeatherProbe;

/// <summary>
/// 最近播放媒体持久化与启动解析离线隔离单元测试（RecentMediaStore + MediaSessionProvider）。
/// 覆盖：JSON 往返与 UTF-8 编码、MRU 去重顶置、上限淘汰、异步封面更新与孤立封面清理、
/// 损坏 JSON 容错、相对时间格式化、线程安全、元数据过滤及播放器启动路径解析。
/// </summary>
public static class RecentMediaTests
{
    public static bool Run()
    {
        Console.WriteLine("=== 最近播放媒体持久化与恢复链路自检（RecentMediaStore / MediaSessionProvider，离线隔离）===");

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

        var pngRed = CreateSolidPngBytes(Colors.Crimson, 32, 32);
        var pngBlue = CreateSolidPngBytes(Colors.RoyalBlue, 32, 32);
        var pngLargeGreen = CreateSolidPngBytes(Colors.SeaGreen, 320, 320);

        // 1. 持久化往返（含中文/日文/emoji 元数据、封面缓存、AccentHex 与 UTF-8 无 BOM）
        {
            var dir = CreateTempDir("RoundTrip");
            try
            {
                var changedCount = 0;
                var store = new RecentMediaStore(dir);
                store.Changed += () => Interlocked.Increment(ref changedCount);

                var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
                var t2 = t1.AddMinutes(4);
                store.RecordTrack(
                    "晴天", "周杰伦", "叶惠美",
                    "{6D809377-6AF0-444B-8957-A3773F02200E}\\NetEase\\CloudMusic\\cloudmusic.exe",
                    t1, pngRed, "#DC143C");
                store.RecordTrack(
                    "好きなので。", "SHISHAMO", "SHISHAMO 3",
                    "Spotify.exe",
                    t2, pngBlue, "4169e1");

                var jsonExists = File.Exists(store.DataPath);
                var jsonText = File.ReadAllText(store.DataPath, Encoding.UTF8);

                var reloaded = new RecentMediaStore(dir);
                reloaded.Load();
                var items = reloaded.GetItems();

                var ok = jsonExists
                    && changedCount == 2
                    && jsonText.Contains("晴天", StringComparison.Ordinal)
                    && items.Count == 2
                    && items[0].Title == "好きなので。"
                    && items[0].Artist == "SHISHAMO"
                    && items[0].SourceAppDisplayName == "Spotify"
                    && items[0].AccentColorHex == "#4169E1"
                    && items[0].PlayedAtUtc == t2
                    && !string.IsNullOrEmpty(items[0].ArtworkPath) && File.Exists(items[0].ArtworkPath)
                    && items[1].Title == "晴天"
                    && items[1].SourceAppDisplayName == "NetEase Music"
                    && items[1].AccentColorHex == "#DC143C"
                    && !string.IsNullOrEmpty(items[1].ArtworkPath) && File.Exists(items[1].ArtworkPath)
                    && RecentMediaStore.LoadArtwork(items[0].ArtworkPath) is not null;

                Check("持久化 JSON 往返、UTF-8 中文保真、封面落盘与重启重载", ok,
                    $"count={items.Count}, t0={items.FirstOrDefault()?.Title}, app0={items.FirstOrDefault()?.SourceAppDisplayName}, art0={items.FirstOrDefault()?.ArtworkPath}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 2. 规范化去重与 MRU 重播顶置（忽略空白/大小写/全半角差异，保留已有封面并刷新时间戳）
        {
            var dir = CreateTempDir("DedupeMru");
            try
            {
                var store = new RecentMediaStore(dir);
                var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

                store.RecordTrack("Cruel Summer", "Taylor Swift", "Lover", "Spotify.exe", t0, pngRed, "#FF2E63");
                store.RecordTrack("夜曲", "周杰伦", "十一月的萧邦", "cloudmusic.exe", t0.AddMinutes(3), pngBlue, "#224488");
                // 重播第一首（带多余空格、不同大小写、无封面字节）-> 应合并顶置、保留原封面和强调色、更新时间戳
                store.RecordTrack("  ｃｒｕｅｌ   summer ", "taylor   swift ", "", "Spotify.exe", t0.AddMinutes(10));

                var items = store.GetItems();
                var ok = items.Count == 2
                    && items[0].Title == "ｃｒｕｅｌ   summer"
                    && items[0].PlayedAtUtc == t0.AddMinutes(10)
                    && items[0].Album == "Lover"
                    && items[0].AccentColorHex == "#FF2E63"
                    && !string.IsNullOrEmpty(items[0].ArtworkPath) && File.Exists(items[0].ArtworkPath)
                    && items[1].Title == "夜曲";

                Check("规范化 Title+Artist 去重、重播顶置 MRU 且保留既有封面/专辑", ok,
                    $"count={items.Count}, head={items.FirstOrDefault()?.Title}, playedAt={items.FirstOrDefault()?.PlayedAtUtc}, art={items.FirstOrDefault()?.ArtworkPath}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 3. 上限淘汰（MaxItems）+ 孤立封面自动清理 + 大图缩略压缩
        {
            var dir = CreateTempDir("MaxPrune");
            try
            {
                var store = new RecentMediaStore(dir, maxItems: 3);
                var t0 = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

                var item1 = store.RecordTrack("Track 1", "Artist A", "", "Spotify.exe", t0, pngLargeGreen, "#2E8B57");
                store.RecordTrack("Track 2", "Artist B", "", "Spotify.exe", t0.AddMinutes(1), pngRed);
                store.RecordTrack("Track 3", "Artist C", "", "Spotify.exe", t0.AddMinutes(2), pngBlue);
                // 写入第 4 条独特曲目（不带封面）-> Track 1 被淘汰，对应的绿色大图缩略图应被自动删除
                store.RecordTrack("Track 4", "Artist D", "", "Spotify.exe", t0.AddMinutes(3));

                var items = store.GetItems();
                var artFiles = Directory.Exists(store.ArtworkDir) ? Directory.GetFiles(store.ArtworkDir) : [];
                var removedArtDeleted = item1?.ArtworkPath is not null && !File.Exists(item1.ArtworkPath);
                var largeThumbResized = RecentMediaStore.LoadArtwork(item1?.ArtworkPath) is null;

                var ok = items.Count == 3
                    && items.Select(x => x.Title).SequenceEqual(["Track 4", "Track 3", "Track 2"])
                    && removedArtDeleted
                    && largeThumbResized
                    && artFiles.Length == 2;

                Check("超过上限自动淘汰最旧条目并清理对应孤立封面文件", ok,
                    $"titles=[{string.Join(",", items.Select(x => x.Title))}], removedArtDeleted={removedArtDeleted}, artFiles={artFiles.Length}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 4. 异步封面延迟更新 + 替换旧封面后清理孤立文件
        {
            var dir = CreateTempDir("AsyncArtUpdate");
            try
            {
                var store = new RecentMediaStore(dir);
                var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
                store.RecordTrack("七里香", "周杰伦", "七里香", "cloudmusic.exe", t0, pngRed, "#AA1122");
                var oldArt = store.GetItems()[0].ArtworkPath;

                var tArt = t0.AddSeconds(2);
                var updated = store.UpdateArtwork("七里香", "周杰伦", pngBlue, "#1144CC", tArt);
                var head = store.GetItems()[0];
                var artFiles = Directory.GetFiles(store.ArtworkDir);

                var ok = updated
                    && head.ArtworkPath != oldArt
                    && !string.IsNullOrEmpty(head.ArtworkPath) && File.Exists(head.ArtworkPath)
                    && oldArt is not null && !File.Exists(oldArt)
                    && head.AccentColorHex == "#1144CC"
                    && head.PlayedAtUtc == tArt
                    && artFiles.Length == 1;

                Check("异步封面更新原地回填路径/强调色/时间戳并删除旧孤立封面", ok,
                    $"updated={updated}, newArt={head.ArtworkPath}, oldExists={(oldArt is not null && File.Exists(oldArt))}, files={artFiles.Length}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 5. 损坏 JSON 容错（备份 .corrupt + 清理全部无引用孤立封面，不抛异常）
        {
            var dir = CreateTempDir("CorruptJson");
            try
            {
                Directory.CreateDirectory(dir);
                var artDir = Path.Combine(dir, RecentMediaStore.ArtworkFolderName);
                Directory.CreateDirectory(artDir);
                var orphan = Path.Combine(artDir, "deadbeef.png");
                File.WriteAllBytes(orphan, pngRed);
                File.WriteAllText(Path.Combine(dir, RecentMediaStore.DataFileName), "{broken-json!!![", Encoding.UTF8);

                var store = new RecentMediaStore(dir);
                store.Load();

                var corruptBackupExists = File.Exists(store.DataPath + ".corrupt");
                var orphanPruned = !File.Exists(orphan);
                var ok = store.GetItems().Count == 0 && corruptBackupExists && orphanPruned;

                Check("损坏 JSON 自动备份 .corrupt 并回落空列表，同时清理无引用封面", ok,
                    $"count={store.GetItems().Count}, backup={corruptBackupExists}, orphanPruned={orphanPruned}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 6. 相对时间格式化 & 来源应用展示名映射
        {
            var now = new DateTimeOffset(2026, 12, 1, 18, 30, 0, TimeSpan.FromHours(8));
            var fJustNow = RecentMediaStore.FormatRelativeTime(now.AddSeconds(-40), now);
            var fMinutes = RecentMediaStore.FormatRelativeTime(now.AddMinutes(-5), now);
            var fHours = RecentMediaStore.FormatRelativeTime(now.AddHours(-2), now);
            var fYesterday = RecentMediaStore.FormatRelativeTime(now.AddDays(-1).AddHours(-1), now);
            var fMonthDay = RecentMediaStore.FormatRelativeTime(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.FromHours(8)), now);
            var fCrossYear = RecentMediaStore.FormatRelativeTime(new DateTimeOffset(2025, 12, 20, 12, 0, 0, TimeSpan.FromHours(8)), now);

            var appNetEase = RecentMediaStore.ResolveSourceAppDisplayName("{6D809377-6AF0-444B-8957-A3773F02200E}\\NetEase\\CloudMusic\\cloudmusic.exe");
            var appZune = RecentMediaStore.ResolveSourceAppDisplayName("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic");
            var appEdge = RecentMediaStore.ResolveSourceAppDisplayName("MSEdge");
            var appSpotify = RecentMediaStore.ResolveSourceAppDisplayName("Spotify.exe");

            var ok = fJustNow == "Just now"
                && fMinutes == "5m ago"
                && fHours == "2h ago"
                && fYesterday == "Yesterday"
                && fMonthDay == "Nov 25"
                && fCrossYear == "Dec 20, 2025"
                && appNetEase == "NetEase Music"
                && appZune == "Media Player"
                && appEdge == "Edge"
                && appSpotify == "Spotify";

            Check("英文相对时间格式化（Just now / Xm ago / Xh ago / Yesterday / MMM d）与应用名解析", ok,
                $"times=[{fJustNow}, {fMinutes}, {fHours}, {fYesterday}, {fMonthDay}, {fCrossYear}], apps=[{appNetEase}, {appZune}, {appEdge}, {appSpotify}]");
        }

        // 7. MediaSessionProvider 元数据卫生规则、启动路径解析与异步串行写入稳定性
        {
            var dir = CreateTempDir("ProviderRules");
            try
            {
                // 卫生规则：拒绝空白/占位标题、拒绝暂停态首次写入；放行冷启动正在播、切歌、同曲补齐艺人
                var rejectFake = !MediaSessionProvider.ShouldRecordRecentTrack(
                    hasRealTitle: false, isPlaying: true, currentTrackRecorded: false, "", "", "", false, "未知曲目", "");
                var rejectPaused = !MediaSessionProvider.ShouldRecordRecentTrack(
                    hasRealTitle: true, isPlaying: false, currentTrackRecorded: false, "", "", "", false, "晴天", "周杰伦");
                var acceptStartupPlaying = MediaSessionProvider.ShouldRecordRecentTrack(
                    hasRealTitle: true, isPlaying: true, currentTrackRecorded: false, "", "", "", false, "晴天", "周杰伦");
                var rejectRepeat = !MediaSessionProvider.ShouldRecordRecentTrack(
                    hasRealTitle: true, isPlaying: true, currentTrackRecorded: true,
                    RecentMediaStore.BuildTrackKey("晴天", "周杰伦"),
                    "晴天", "周杰伦", true, "晴天", "周杰伦");
                var acceptArtistFill = MediaSessionProvider.ShouldRecordRecentTrack(
                    hasRealTitle: true, isPlaying: true, currentTrackRecorded: true,
                    RecentMediaStore.BuildTrackKey("晴天", ""),
                    "晴天", "", true, "晴天", "周杰伦");

                // 启动方案解析：KnownFolder GUID / UWP AUMID / 绝对路径 / 注入拦截
                var knownPlan = MediaSessionProvider.ResolveLaunchPlan(
                    "{6D809377-6AF0-444B-8957-A3773F02200E}\\NetEase\\CloudMusic\\cloudmusic.exe",
                    fileExists: p => p.Equals(@"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe", StringComparison.OrdinalIgnoreCase),
                    resolveKnownFolder: _ => @"C:\Program Files");
                var uwpPlan = MediaSessionProvider.ResolveLaunchPlan(
                    "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic");
                var badInjectionPlan = MediaSessionProvider.ResolveLaunchPlan(
                    "Bad.App!Id && calc.exe");

                // Store 并发写入压力测试（确保线程安全无文件锁冲突）
                var store = new RecentMediaStore(dir, maxItems: 8);
                var tasks = Enumerable.Range(0, 16)
                    .Select(i => System.Threading.Tasks.Task.Run(() =>
                        store.RecordTrack($"Song {i % 6}", "Artist", "", "Spotify.exe",
                            DateTimeOffset.UtcNow.AddSeconds(i), i % 2 == 0 ? pngRed : pngBlue)))
                    .ToArray();
                System.Threading.Tasks.Task.WaitAll(tasks);

                var eventsFired = 0;
                var provider = new MediaSessionProvider(store);
                provider.RecentTracksChanged += () => Interlocked.Increment(ref eventsFired);
                var recentCount = provider.RecentTracks.Count;
                var hasActive = provider.HasActiveMedia;

                var firstItem = provider.RecentTracks[0];
                var removedOk = provider.RemoveRecentTrack(firstItem);
                var afterRemoveCount = provider.RecentTracks.Count;

                // 无活跃会话且来源不可解析时 TryResumeOrLaunchAsync 安全返回 false 不抛异常
                var resumeUnknownOk = !provider.TryResumeOrLaunchAsync(new RecentMediaItem
                {
                    Title = "Ghost Track",
                    Artist = "Ghost",
                    SourceAppId = "NonExistent_Player_XYZ_12345.exe",
                    PlayedAtUtc = DateTimeOffset.UtcNow,
                }).GetAwaiter().GetResult();

                provider.ClearRecentTracks();
                var afterClearCount = provider.RecentTracks.Count;
                var resumeEmptyOk = !provider.TryResumeOrLaunchAsync().GetAwaiter().GetResult();

                var matchInfLink = MediaSessionProvider.MatchesSessionForResume(
                    "InfLink.App",
                    "{6D809377-6AF0-444B-8957-A3773F02200E}\\NetEase\\CloudMusic\\cloudmusic.exe");
                var mismatchApps = !MediaSessionProvider.MatchesSessionForResume("Spotify.exe", "cloudmusic.exe");

                provider.Stop();

                var ok = rejectFake && rejectPaused && acceptStartupPlaying && rejectRepeat && acceptArtistFill
                    && knownPlan is { FileName: @"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe", UseShellExecute: true }
                    && uwpPlan is { FileName: "explorer.exe", Argument: @"shell:AppsFolder\Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", UseShellExecute: false }
                    && badInjectionPlan is null
                    && recentCount == 6
                    && !hasActive
                    && removedOk && afterRemoveCount == 5
                    && afterClearCount == 0
                    && eventsFired >= 2
                    && resumeUnknownOk && resumeEmptyOk
                    && matchInfLink && mismatchApps
                    && File.Exists(store.DataPath);

                Check("MediaSessionProvider 元数据卫生判据、Safe LaunchPlan 解析、事件与安全恢复兜底", ok,
                    $"rules=({rejectFake},{rejectPaused},{acceptStartupPlaying},{rejectRepeat},{acceptArtistFill}), known={knownPlan?.FileName}, uwp={uwpPlan?.Argument}, count={recentCount}, events={eventsFired}, match={matchInfLink}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 8. 补充测试：RecordTrack 对"先标题无艺人、数秒后补艺人"的原地合并去重
        {
            var dir = CreateTempDir("ArtistMerge");
            try
            {
                var store = new RecentMediaStore(dir);
                var t0 = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);
                store.RecordTrack("稻香", "", "", "cloudmusic.exe", t0);
                store.RecordTrack("稻香", "周杰伦", "魔杰座", "cloudmusic.exe", t0.AddSeconds(2), pngRed, "#33AA44");

                var items = store.GetItems();
                var ok = items.Count == 1
                    && items[0].Title == "稻香"
                    && items[0].Artist == "周杰伦"
                    && items[0].Album == "魔杰座"
                    && items[0].AccentColorHex == "#33AA44"
                    && !string.IsNullOrEmpty(items[0].ArtworkPath);

                Check("同曲先到无艺人、随后补齐艺人时原地合并而不产生重复行", ok,
                    $"count={items.Count}, artist={items.FirstOrDefault()?.Artist}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        // 12. 曲目 ID / 上次播放进度持久化、音乐播放器优先挑选与网易云 playingList 本地 ID 反查及 orpheus:// 协议构造
        {
            var dir = CreateTempDir("IdlePlayerAndNcm");
            try
            {
                var store = new RecentMediaStore(dir);
                var t0 = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);
                store.RecordTrack(
                    "Colors (feat. Shion)", "Kirara Magic / Shion", "Colors",
                    "cloudmusic.exe", t0, pngBlue, "#DDB87D",
                    sourceTrackId: "ncm:1419449691", lastPositionSeconds: 161, durationSeconds: 229);
                store.RecordTrack(
                    "Random Short Video", "Someone", "",
                    "Chrome.U45L23M3UC6LVQMGS2EGC5FH7U", t0.AddMinutes(5));

                store.UpdatePlaybackProgress("Colors (feat. Shion)", "Kirara Magic / Shion", 165.0, 229.0);

                var reloaded = new RecentMediaStore(dir);
                reloaded.Load();
                var items = reloaded.GetItems();
                var prefIdx = RecentMediaStore.PickPreferredIdleTrackIndex(items);

                var fakePlayingList = Path.Combine(dir, "playingList");
                File.WriteAllText(fakePlayingList, """
                {
                  "list": [
                    { "id": "1853327677", "track": { "id": 1853327677, "name": "In My Room (feat. KMNZ LIZ)", "artists": [{ "name": "キツネDJ" }, { "name": "KMNZ" }] } },
                    { "id": "1419449691", "track": { "id": 1419449691, "name": "Colors (feat. Shion)", "artists": [{ "name": "Kirara Magic" }] } }
                  ]
                }
                """, Encoding.UTF8);

                var directId = MediaSessionProvider.ResolveNetEaseSongId(items[1], fakePlayingList);
                var fallbackItem = new RecentMediaItem
                {
                    Title = "In My Room (feat. KMNZ LIZ)",
                    Artist = "キツネDJ / KMNZ",
                    SourceAppId = "cloudmusic.exe",
                    SourceAppDisplayName = "NetEase Music",
                    PlayedAtUtc = t0,
                };
                var fallbackId = MediaSessionProvider.ResolveNetEaseSongId(fallbackItem, fakePlayingList);
                var playUri = MediaSessionProvider.BuildNetEasePlayUri(fallbackId);
                var rejectBadUri = MediaSessionProvider.BuildNetEasePlayUri("123;calc.exe") is null;

                var ok = items.Count == 2
                    && prefIdx == 1
                    && items[1].SourceTrackId == "ncm:1419449691"
                    && items[1].LastPositionSeconds == 165.0
                    && items[1].DurationSeconds == 229.0
                    && directId == "1419449691"
                    && fallbackId == "1853327677"
                    && playUri == "orpheus://song/1853327677/?autoplay=1"
                    && rejectBadUri;

                Check("曲目 ID/上次进度持久化、空闲音乐优先挑专用播放器、网易云 playingList 反查与 orpheus:// 校验", ok,
                    $"prefIdx={prefIdx}, direct={directId}, fb={fallbackId}, uri={playUri}, pos={items.ElementAtOrDefault(1)?.LastPositionSeconds}");
            }
            finally
            {
                CleanupTempDir(dir);
            }
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static byte[] CreateSolidPngBytes(Color color, int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();

        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string CreateTempDir(string suffix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"IslandX_RecentMediaTest_{suffix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch { }
    }
}
