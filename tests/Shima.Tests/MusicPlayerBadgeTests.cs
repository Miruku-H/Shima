using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

/// <summary>
/// Option B 音乐平台图标核心解析器与媒体链路专项回归测试：
/// 1. 4 大类 42 平台白名单全覆盖 + 中英文展示名本地化；
/// 2. 浏览器黑名单（含 PWA / WebView2 / proxy 宿主及内嵌音乐名对抗用例）绝对优先拦截；
/// 3. 综合视频/聊天软件（VLC/PotPlayer/mpv/Bilibili/WeChat/Telegram/Discord/QQ）严格排除；
/// 4. ActivityScheduler.IsSameVisual 对 SourceAppIcon 晚到/切换/清空即时触发更新且稳定帧零重刷；
/// 5. 确定性离线缓存测试：后台 STA 线程隔离、在途去重、O(1) 命中、负缓存冷却重试、有界 LRU 淘汰与全零透明拒绝；
/// 6. MediaSessionProvider 合成会话端到端接线（异步图标落地 + 切浏览器零残留）；
/// 7. 本机实机 Windows Shell 提取验证（UWP Apple Music / ZuneMusic 与裸 Win32 cloudmusic.exe）。
/// </summary>
public sealed class MusicPlayerBadgeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(MusicPlayerBadgeTests), () => Run(), output);

    private sealed class StubMediaProvider : IIslandProvider
    {
        public string Id => "media";
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    public static bool Run()
    {
        Console.WriteLine("=== 音乐平台来源白名单 / Shell 图标提取 / 调度接线自检 ===");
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

        TestAllFourWhitelistCategories(Check);
        TestBrowserBlocklistPrecedence(Check);
        TestGeneralVideoAndChatExcluded(Check);
        TestSchedulerIsSameVisualDetectsBadgeChanges(Check);
        TestPixelConversionAndBlankRejection(Check);
        TestShortcutEnvExpansionAndBareExeFallback(Check);
        TestCacheDedupNegativeTtlAndBounds(Check);
        TestMediaSessionProviderWiring(Check);
        TestLiveLocalWindowsShellExtraction(Check);

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static void TestAllFourWhitelistCategories(Action<string, bool, string> check)
    {
        var prevLang = Loc.Current;
        try
        {
            Loc.SetLanguage(UiLanguage.En, notify: false);

            // 1. 国内主流音乐平台（12 类）
            string[] domesticSamples =
            [
                "cloudmusic.exe",
                @"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe",
                "{6D809377-6AF0-444B-8957-A3773F02200E}\\NetEase\\CloudMusic\\cloudmusic.exe",
                "24712m1.NetEaseCloudMusic_abc!App",
                "orpheus.exe",
                "inflink",
                "QQMusic.exe",
                "Tencent.QQMusic_abc!App",
                "KuGou.exe",
                "kugoumusic",
                "kgmusic.exe",
                "kugouconcept.exe",
                "kgconcept",
                "kwmusic.exe",
                "kuwomusic",
                "SodaMusic.exe",
                "qishui.exe",
                "douyinmusic.exe",
                "luna.music",
                "bytedance.sodamusic",
                "migumusic.exe",
                "migu.exe",
                "bodian.exe",
                "bodianmusic",
                "huaweimusic.exe",
                "Huawei.Music_123!App",
                "qianqian.exe",
                "ttplayer.exe",
                "baidumusic.exe",
                "ximalaya.exe",
                "ting.ximalaya",
                "lazyaudio.exe",
                "lanrentingshu",
                "doubanfm.exe",
                "douban.fm",
            ];

            var domesticMissed = FindUnmatched(domesticSamples);
            check($"白名单[国内主流平台] 全覆盖（{domesticSamples.Length} 个样本）",
                domesticMissed.Count == 0,
                $"漏匹配: {string.Join(", ", domesticMissed)}");

            // 验证中英文展示名切换
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var zhNetEaseOk = MusicPlayerIconResolver.TryMatchMusicPlatform("cloudmusic.exe", out var zhNetEase)
                && zhNetEase == "网易云音乐";
            var zhSodaOk = MusicPlayerIconResolver.TryMatchMusicPlatform("sodamusic.exe", out var zhSoda)
                && zhSoda == "汽水音乐";
            Loc.SetLanguage(UiLanguage.En, notify: false);
            var enNetEaseOk = MusicPlayerIconResolver.TryMatchMusicPlatform("cloudmusic.exe", out var enNetEase)
                && enNetEase == "NetEase Cloud Music";
            check("国内平台展示名随 Loc 语言自动双语切换（EN/ZH）",
                zhNetEaseOk && zhSodaOk && enNetEaseOk,
                $"zhNetEase={zhNetEase}, zhSoda={zhSoda}, enNetEase={enNetEase}");

            // 2. 中文社区 / 开源第三方高颜值客户端（11 类）
            string[] ossSamples =
            [
                "YesPlayMusic.exe",
                "qier222.yesplaymusic",
                "lx-music-desktop.exe",
                "lxmusic",
                "cn.toside.music",
                "MusicFree.exe",
                "maotoumao.musicfree",
                "listen1.exe",
                "listen1_desktop",
                "AlgerMusicPlayer.exe",
                "alger-music",
                "SPlayer.exe",
                "imsyy.splayer",
                "MoeKoeMusic.exe",
                "moekoe-music",
                "Cider.exe",
                "sh.cider",
                "cidercollective",
                "Spotube.exe",
                "oss.krtirtho.spotube",
                "feeluown.exe",
                "saltplayer.exe",
                "cyrene-music.exe",
                "harmony-music.exe",
            ];

            var ossMissed = FindUnmatched(ossSamples);
            check($"白名单[中文社区与开源第三方客户端] 全覆盖（{ossSamples.Length} 个样本）",
                ossMissed.Count == 0,
                $"漏匹配: {string.Join(", ", ossMissed)}");

            // 3. 国际主流流媒体平台（10 类）
            string[] globalSamples =
            [
                "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
                "AppleMusic.exe",
                "AppleInc.iTunes_nzyj5cx40ttqa!AppleInc.iTunes",
                "iTunes.exe",
                "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
                "Spotify.exe",
                "youtube-music.exe",
                "th-ch.youtube-music",
                "ytmdesktop.exe",
                "pear-desktop.exe",
                "TIDAL.exe",
                "com.tidal.desktop",
                "AmazonMusic.exe",
                "amazon.music",
                "Deezer.exe",
                "Deezer.62021768415AF_q7m17pa7q8xn0!Deezer.Music",
                "Qobuz.exe",
                "SoundCloud.exe",
                "Roon.exe",
                "roonlabs",
                "KKBOX.exe",
                "linemusic.exe",
                "YandexMusic.exe",
                "ru.yandex.music",
            ];

            var globalMissed = FindUnmatched(globalSamples);
            check($"白名单[国际主流流媒体平台] 全覆盖（{globalSamples.Length} 个样本）",
                globalMissed.Count == 0,
                $"漏匹配: {string.Join(", ", globalMissed)}");

            // 4. 本地 / Hi-Fi 无损与系统播放器（9 类）
            string[] localSamples =
            [
                "foobar2000.exe",
                "PeterPawlowski.foobar2000_abc!App",
                "MusicBee.exe",
                "AIMP.exe",
                "aimp5.exe",
                "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic",
                "wmplayer.exe",
                "WindowsMediaPlayer",
                "Audirvana.exe",
                "audirvanastudio.exe",
                "Dopamine.exe",
                "MediaMonkey.exe",
                "mediamonkeyengine.exe",
                "strawberry.exe",
                "clementine.exe",
                "winamp.exe",
                "wacup.exe",
                "jriver.exe",
                "MediaCenter30.exe",
                "hqplayer.exe",
            ];

            var localMissed = FindUnmatched(localSamples);
            check($"白名单[本地与 Hi-Fi 无损播放器] 全覆盖（{localSamples.Length} 个样本）",
                localMissed.Count == 0,
                $"漏匹配: {string.Join(", ", localMissed)}");
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
        }
    }

    private static void TestBrowserBlocklistPrecedence(Action<string, bool, string> check)
    {
        string[] browserSamples =
        [
            "chrome.exe",
            "Chrome",
            "Google.Chrome",
            "chrome_proxy.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe",
            "ChromePWA",
            "Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod",
            "msedge.exe",
            "MSEdge",
            "Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge",
            "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!App",
            "msedge_proxy.exe",
            "msedgewebview2.exe",
            "MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod",
            "edge.exe",
            "firefox.exe",
            "Mozilla.Firefox",
            "zen.exe",
            "waterfox.exe",
            "floorp.exe",
            "librewolf.exe",
            "brave.exe",
            "BraveSoftware.BraveBrowser",
            "arc.exe",
            "TheBrowserCompany.Arc_abc!App",
            "opera.exe",
            "Opera GX",
            "operagx.exe",
            "vivaldi.exe",
            "360se.exe",
            "360chrome.exe",
            "qqbrowser.exe",
            "quark.exe",
            "sogouexplorer.exe",
            "liebao.exe",
            "centbrowser.exe",
            "yandexbrowser.exe",
            "Yandex.Browser",
            "yandex.exe",
            "browser.exe",
            "tor.exe",
            "safari.exe",
            "maxthon.exe",
            "ucbrowser.exe",
            "2345explorer.exe",
            "Huawei.Browser_123!App",
            // 对抗性 PWA / 代理外壳：即便字符串包含音乐平台名，黑名单也必须绝对拦截
            "Chrome._crx_youtube-music",
            "MSEdge._crx_spotify",
            "msedge_proxy.exe --app=youtube-music",
            "chrome_proxy.exe --app=spotify",
            "chrome_proxy.exe --cloudmusic",
            "firefox.exe (youtube-music)",
            "brave_proxy.exe --yandexmusic",
            "MSEdge.youtube-music",
        ];

        var leaked = new List<string>();
        foreach (var sample in browserSamples)
        {
            if (!MusicPlayerIconResolver.IsBrowserApp(sample)
                || MusicPlayerIconResolver.TryMatchMusicPlatform(sample, out _))
            {
                leaked.Add(sample);
            }
        }

        check($"浏览器与 PWA 黑名单绝对优先拦截（{browserSamples.Length} 个含对抗样本）",
            leaked.Count == 0,
            $"被放行或未识为浏览器: {string.Join(", ", leaked)}");
    }

    private static void TestGeneralVideoAndChatExcluded(Action<string, bool, string> check)
    {
        string[] excludedSamples =
        [
            "",
            "   ",
            "vlc.exe",
            @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            "PotPlayerMini64.exe",
            "PotPlayerMini.exe",
            "mpv.exe",
            "bilibili.exe",
            "WeChat.exe",
            "Weixin.exe",
            "Telegram.exe",
            "Discord.exe",
            "QQ.exe",
            "TIM.exe",
            "obs64.exe",
            "mpc-hc64.exe",
            "308046B0AF4A39CB",
            "decider.exe",
            "maroon.exe",
            "miguel.exe",
        ];

        var wronglyAllowed = new List<string>();
        foreach (var sample in excludedSamples)
        {
            if (MusicPlayerIconResolver.TryMatchMusicPlatform(sample, out var matched))
                wronglyAllowed.Add($"{sample}=>{matched}");
        }

        check($"综合视频/聊天与近似词干扰项严格排除（{excludedSamples.Length} 个样本）",
            wronglyAllowed.Count == 0,
            $"误入白名单: {string.Join(", ", wronglyAllowed)}");
    }

    private static void TestSchedulerIsSameVisualDetectsBadgeChanges(Action<string, bool, string> check)
    {
        var iconA = CreateSolidFrozenBitmap(24, 24, 0xFF, 0x40, 0x80, 0xFF);
        var iconB = CreateSolidFrozenBitmap(24, 24, 0xFF, 0x20, 0xCC, 0x40);

        using var scheduler = new ActivityScheduler(() => 10_000L);
        var provider = new StubMediaProvider();
        var notifications = new List<ActivitySet>();
        scheduler.WinnerChanged += set => notifications.Add(set);
        scheduler.Register(provider);

        var baseActivity = new IslandActivity
        {
            Id = "media:current",
            ProviderId = "media",
            Priority = ActivityPriority.Normal,
            Title = "Flower girl",
            Subtitle = "KAF",
            HasTransportControls = true,
            IsPlaying = true,
            WantsMainSlot = true,
            MainSlotWeight = IslandSlotWeights.MediaPlaying,
            SourceAppId = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
            SourceAppName = "Apple Music",
            SourceAppIcon = null,
        };

        provider.Emit(baseActivity);
        var countInitial = notifications.Count;

        // 相同视觉仅进度变化：不触发重复通知
        provider.Emit(baseActivity with { Progress = 0.25 });
        var countProgressOnly = notifications.Count;

        // 异步 SourceAppIcon 晚到（null -> iconA）：必须触发 UI 刷新
        provider.Emit(baseActivity with { Progress = 0.25, SourceAppIcon = iconA });
        var countIconArrived = notifications.Count;

        // 后续 110ms 刷新复用同一冻结图标引用：不触发重复通知
        provider.Emit(baseActivity with { Progress = 0.26, SourceAppIcon = iconA });
        var countStableRef = notifications.Count;

        // 切换播放器（SourceAppId / SourceAppName / SourceAppIcon 变更）：必须触发更新
        provider.Emit(baseActivity with
        {
            Progress = 0.26,
            SourceAppId = "cloudmusic.exe",
            SourceAppName = "NetEase Cloud Music",
            SourceAppIcon = iconB,
        });
        var countSwitched = notifications.Count;

        // 切回浏览器（SourceAppIcon -> null）：必须触发更新隐藏徽章
        provider.Emit(baseActivity with
        {
            Progress = 0.27,
            SourceAppId = "msedge.exe",
            SourceAppName = null,
            SourceAppIcon = null,
        });
        var countCleared = notifications.Count;

        var ok = countInitial == 1
            && countProgressOnly == 2 // null -> non-null Progress triggers once
            && countIconArrived == 3
            && countStableRef == 3
            && countSwitched == 4
            && countCleared == 5
            && ReferenceEquals(notifications[2].Resident?.SourceAppIcon, iconA)
            && ReferenceEquals(notifications[3].Resident?.SourceAppIcon, iconB)
            && notifications[4].Resident?.SourceAppIcon is null;

        check("ActivityScheduler.IsSameVisual 精准捕获 SourceAppIcon 晚到/切换/清空且稳定帧零重刷",
            ok,
            $"counts=({countInitial},{countProgressOnly},{countIconArrived},{countStableRef},{countSwitched},{countCleared})");
    }

    private static void TestPixelConversionAndBlankRejection(Action<string, bool, string> check)
    {
        // 全零透明（即使 RGB 非零）必须拒绝
        var allZeroAlpha = new byte[4 * 4 * 4];
        for (var i = 0; i < allZeroAlpha.Length; i += 4)
        {
            allZeroAlpha[i] = 200;
            allZeroAlpha[i + 1] = 100;
            allZeroAlpha[i + 2] = 50;
            allZeroAlpha[i + 3] = 0;
        }
        var blankRejected = MusicPlayerIconResolver.CreateFrozenBgra32FromPixels(4, 4, allZeroAlpha) is null;

        // 预乘 PARGB (a=128, b=64, g=32, r=128) -> 无损去预乘为 straight Bgra32 (~128, ~64, 255, 128)
        var pargb = new byte[2 * 2 * 4];
        for (var i = 0; i < pargb.Length; i += 4)
        {
            pargb[i] = 64;
            pargb[i + 1] = 32;
            pargb[i + 2] = 128;
            pargb[i + 3] = 128;
        }
        var converted = MusicPlayerIconResolver.CreateFrozenBgra32FromPixels(2, 2, pargb);
        var readBack = new byte[2 * 2 * 4];
        converted?.CopyPixels(readBack, 2 * 4, 0);

        var pargbOk = converted is not null
            && converted.IsFrozen
            && converted.Format == PixelFormats.Bgra32
            && readBack[3] == 128
            && readBack[2] == 255
            && Math.Abs(readBack[0] - 128) <= 1
            && Math.Abs(readBack[1] - 64) <= 1;

        check("32-bit BGRA 像素转换拒绝全透明空图，并无损去预乘输出冻结 PixelFormats.Bgra32",
            blankRejected && pargbOk,
            $"blankRejected={blankRejected}, pargbOk={pargbOk}, px=({readBack[0]},{readBack[1]},{readBack[2]},{readBack[3]})");
    }

    private static void TestShortcutEnvExpansionAndBareExeFallback(Action<string, bool, string> check)
    {
        // .lnk SLGP_RAWPATH 返回的 %LOCALAPPDATA% / %ProgramFiles% 环境变量必须展开后通过 IsSafeLocalExePath
        var expandedLocal = MusicPlayerIconResolver.NormalizeShortcutTargetPath(@"%LOCALAPPDATA%\Programs\TIDAL\TIDAL.exe");
        var expandedPf = MusicPlayerIconResolver.NormalizeShortcutTargetPath(@"%ProgramFiles%\NetEase\CloudMusic\cloudmusic.exe");
        var envOk = !string.IsNullOrEmpty(expandedLocal)
            && !expandedLocal.Contains('%')
            && MusicPlayerIconResolver.IsSafeLocalExePath(expandedLocal)
            && !string.IsNullOrEmpty(expandedPf)
            && !expandedPf.Contains('%')
            && MusicPlayerIconResolver.IsSafeLocalExePath(expandedPf);

        check("快捷方式环境变量（%LOCALAPPDATA% / %ProgramFiles%）正确展开并通过本地路径校验",
            envOk,
            $"local={expandedLocal}, pf={expandedPf}");

        // 裸名（无 .exe 后缀）回退补全 .exe，同时拦截含 '!' 的 Packaged AUMID
        string[] bareNames = ["TIDAL", "Deezer", "Cider", "Spotube", "Dopamine", "Winamp"];
        var bareOk = true;
        foreach (var bare in bareNames)
        {
            var cands = MusicPlayerIconResolver.GetCandidateExeNames(bare);
            if (cands.Count != 1 || !string.Equals(cands[0], bare + ".exe", StringComparison.OrdinalIgnoreCase))
            {
                bareOk = false;
                break;
            }
        }
        var packagedRejected = MusicPlayerIconResolver.GetCandidateExeNames("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").Count == 0;

        check("裸 Win32 名称自动补全 .exe 候选（TIDAL/Deezer/Cider/Spotube/Dopamine/Winamp）且排除 Packaged AUMID",
            bareOk && packagedRejected,
            $"bareOk={bareOk}, packagedRejected={packagedRejected}");
    }

    private static void TestCacheDedupNegativeTtlAndBounds(Action<string, bool, string> check)
    {
        long nowMs = 1_000;
        var extractCalls = 0;
        var staThreadObserved = false;
        var offCallerThreadObserved = false;
        var callerThreadId = Environment.CurrentManagedThreadId;
        var gate = new ManualResetEventSlim(false);
        var started = new ManualResetEventSlim(false);
        var expectedIcon = CreateSolidFrozenBitmap(48, 48, 0xFF, 0xEE, 0x33, 0x44);

        var resolver = new MusicPlayerIconResolver(
            appId =>
            {
                Interlocked.Increment(ref extractCalls);
                staThreadObserved = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
                offCallerThreadObserved = Thread.CurrentThread.ManagedThreadId != callerThreadId;
                started.Set();
                gate.Wait(TimeSpan.FromSeconds(3));
                return appId.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? expectedIcon : null;
            },
            clockMs: () => Volatile.Read(ref nowMs),
            maxEntries: 3,
            negativeCacheTtl: TimeSpan.FromSeconds(30));

        // 1) 在途去重：连续发起 5 次请求，只执行 1 次后台 STA 提取，且全部回调收到图标
        var callbackCount = 0;
        var allDone = new CountdownEvent(5);
        for (var i = 0; i < 5; i++)
        {
            var syncResult = resolver.GetOrRequestIcon("Spotify.exe", (_, img) =>
            {
                if (ReferenceEquals(img, expectedIcon))
                    Interlocked.Increment(ref callbackCount);
                allDone.Signal();
            });
            if (syncResult is not null)
            {
                check("缓存未命中首次调用必须非阻塞返回 null", false, "首次调用意外同步返回非空");
                return;
            }
        }

        var startedOk = started.Wait(TimeSpan.FromSeconds(3));
        gate.Set();
        var callbacksOk = allDone.Wait(TimeSpan.FromSeconds(3));
        var dedupOk = startedOk && callbacksOk && extractCalls == 1 && callbackCount == 5
            && staThreadObserved && offCallerThreadObserved;

        // 2) 命中缓存：后续调用 O(1) 同步返回且绝不再触发提取器
        var hit1 = resolver.GetOrRequestIcon("spotify.exe");
        var hit2 = resolver.TryGetCachedIcon("SPOTIFY.EXE", out var cachedOut);
        var cacheHitOk = ReferenceEquals(hit1, expectedIcon)
            && hit2 && ReferenceEquals(cachedOut, expectedIcon)
            && extractCalls == 1;

        check("后台 STA 提取隔离 + 在途请求去重 + O(1) 缓存命中",
            dedupOk && cacheHitOk,
            $"started={startedOk}, cb={callbackCount}/5, calls={extractCalls}, sta={staThreadObserved}, offCaller={offCallerThreadObserved}, hit={cacheHitOk}");

        // 3) 负缓存 + 冷却过期重试
        var negDone1 = new ManualResetEventSlim(false);
        _ = resolver.GetOrRequestIcon("tidal.exe", (_, _) => negDone1.Set());
        var neg1Waited = negDone1.Wait(TimeSpan.FromSeconds(3));
        var callsAfterNeg1 = extractCalls;

        // 冷却期内再次请求：命中负缓存，不重复提取
        var stillCachedNeg = resolver.TryGetCachedIcon("tidal.exe", out var negVal) && negVal is null;
        _ = resolver.GetOrRequestIcon("tidal.exe");
        var callsDuringCooldown = extractCalls;

        // 时钟推进超过 30s TTL：自动过期并允许重新提取
        Volatile.Write(ref nowMs, 35_000);
        var negDone2 = new ManualResetEventSlim(false);
        _ = resolver.GetOrRequestIcon("tidal.exe", (_, _) => negDone2.Set());
        var neg2Waited = negDone2.Wait(TimeSpan.FromSeconds(3));
        var callsAfterTtl = extractCalls;

        check("负缓存冷却期防抖 + TTL 到期后自动允许重试",
            neg1Waited && stillCachedNeg && callsDuringCooldown == callsAfterNeg1
            && neg2Waited && callsAfterTtl == callsAfterNeg1 + 1,
            $"neg1={neg1Waited}, cachedNeg={stillCachedNeg}, calls=({callsAfterNeg1},{callsDuringCooldown},{callsAfterTtl})");

        // 4) 有界容量 LRU 淘汰（maxEntries = 3）
        string[] extraApps = ["deezer.exe", "qobuz.exe", "foobar2000.exe", "musicbee.exe"];
        foreach (var app in extraApps)
        {
            var done = new ManualResetEventSlim(false);
            _ = resolver.GetOrRequestIcon(app, (_, _) => done.Set());
            done.Wait(TimeSpan.FromSeconds(3));
        }

        var boundedOk = resolver.CacheCount <= 3;
        check("图标缓存严格受限于有界容量（maxEntries=3 LRU 淘汰）",
            boundedOk,
            $"实际缓存条数={resolver.CacheCount}");

        // 5) 浏览器/非白名单绝不触发提取器也不入缓存
        var callsBeforeBrowser = extractCalls;
        var browserIcon = resolver.GetOrRequestIcon("msedge.exe");
        var vlcIcon = resolver.GetOrRequestIcon("vlc.exe");
        check("浏览器与非白名单来源零提取调用、零缓存污染",
            browserIcon is null && vlcIcon is null && extractCalls == callsBeforeBrowser,
            $"callsBefore={callsBeforeBrowser}, callsAfter={extractCalls}");

        gate.Dispose();
        started.Dispose();
        allDone.Dispose();
        negDone1.Dispose();
        negDone2.Dispose();
    }

    private static void TestMediaSessionProviderWiring(Action<string, bool, string> check)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "shima-badge-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var appleIcon = CreateSolidFrozenBitmap(64, 64, 0xFF, 0xFF, 0x45, 0x60);
            var arrivedEvent = new ManualResetEventSlim(false);
            var resolver = new MusicPlayerIconResolver(
                appId => appId.Contains("applemusic", StringComparison.OrdinalIgnoreCase) ? appleIcon : null);

            var store = new RecentMediaStore(tempDir);
            var provider = new MediaSessionProvider(
                store,
                netEaseSignalProbe: null,
                clockMs: () => 50_000L,
                unbiasedClockMs: () => 50_000L,
                iconResolver: resolver);

            try
            {
                IslandActivity? latest = null;
                provider.ActivityChanged += act => latest = act;
                provider.SourceAppIconArrivedForTest = (appId, icon) =>
                {
                    if (ReferenceEquals(icon, appleIcon))
                        arrivedEvent.Set();
                };

                provider.SetSyntheticTrackForTest(
                    "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App",
                    "Flower girl",
                    "KAF",
                    isPlayingNow: true);
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing);

                var firstHasMeta = latest is not null
                    && latest.SourceAppId == "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App"
                    && latest.SourceAppName == "Apple Music";

                var arrived = arrivedEvent.Wait(TimeSpan.FromSeconds(3));

                // 图标落地后重发：应同步命中缓存并附带冻结 SourceAppIcon
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing);
                var secondHasIcon = latest is not null
                    && ReferenceEquals(latest.SourceAppIcon, appleIcon)
                    && latest.SourceAppName == "Apple Music";

                // 切换到浏览器会话：SourceAppIcon 与 SourceAppName 必须立即清空，绝不残留旧播放器图标
                provider.SetSyntheticTrackForTest("msedge.exe", "YouTube Video", "Channel", isPlayingNow: true);
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing);
                var browserClean = latest is not null
                    && latest.SourceAppId == "msedge.exe"
                    && latest.SourceAppName is null
                    && latest.SourceAppIcon is null;

                check("MediaSessionProvider 异步解析 SourceAppIcon 并在切至浏览器时零残留清空",
                    firstHasMeta && arrived && secondHasIcon && browserClean,
                    $"firstMeta={firstHasMeta}, arrived={arrived}, secondIcon={secondHasIcon}, browserClean={browserClean}");
            }
            finally
            {
                provider.Stop();
                arrivedEvent.Dispose();
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void TestLiveLocalWindowsShellExtraction(Action<string, bool, string> check)
    {
        // 仅验证当前机器上实际已安装的播放器（零内置素材，100% 依赖本机 Windows Shell 实时提取）
        var verifiedCount = 0;

        // 1) UWP Apple Music
        const string appleAumid = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
        var appleIcon = MusicPlayerIconResolver.TryExtractLocalIcon(appleAumid);
        if (appleIcon is not null)
        {
            verifiedCount++;
            var stats = InspectBitmapAlpha(appleIcon);
            var ok = appleIcon.IsFrozen
                && appleIcon.Format == PixelFormats.Bgra32
                && appleIcon.PixelWidth >= 32
                && appleIcon.PixelHeight >= 32
                && stats.NonZeroAlpha > 0;
            check($"实机 Shell 提取 [UWP Apple Music] {appleIcon.PixelWidth}x{appleIcon.PixelHeight} (nonZeroAlpha={stats.NonZeroAlpha}/{stats.TotalPixels}, partialAlpha={stats.PartialAlpha})",
                ok,
                $"frozen={appleIcon.IsFrozen}, fmt={appleIcon.Format}, nonZeroAlpha={stats.NonZeroAlpha}");
        }

        // 2) Win32 裸 exe 名网易云音乐（cloudmusic.exe）
        var netEaseInstalled = File.Exists(@"C:\Program Files\NetEase\CloudMusic\cloudmusic.exe")
            || File.Exists(@"C:\Program Files (x86)\NetEase\CloudMusic\cloudmusic.exe");
        var netEaseIcon = MusicPlayerIconResolver.TryExtractLocalIcon("cloudmusic.exe");
        if (netEaseInstalled || netEaseIcon is not null)
        {
            verifiedCount++;
            var stats = netEaseIcon is not null ? InspectBitmapAlpha(netEaseIcon) : default;
            var ok = netEaseIcon is not null
                && netEaseIcon.IsFrozen
                && netEaseIcon.Format == PixelFormats.Bgra32
                && netEaseIcon.PixelWidth >= 32
                && netEaseIcon.PixelHeight >= 32
                && stats.NonZeroAlpha > 0;
            check($"实机 Shell 提取 [Win32 裸名 cloudmusic.exe] {(netEaseIcon is null ? "null" : $"{netEaseIcon.PixelWidth}x{netEaseIcon.PixelHeight}")} (nonZeroAlpha={stats.NonZeroAlpha}/{stats.TotalPixels}, partialAlpha={stats.PartialAlpha})",
                ok,
                netEaseIcon is null
                    ? "本机已安装网易云但裸名 cloudmusic.exe 提取返回 null"
                    : $"frozen={netEaseIcon.IsFrozen}, fmt={netEaseIcon.Format}, nonZeroAlpha={stats.NonZeroAlpha}");
        }

        // 3) UWP Windows Media Player (ZuneMusic)
        const string zuneAumid = "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic";
        var zuneIcon = MusicPlayerIconResolver.TryExtractLocalIcon(zuneAumid);
        if (zuneIcon is not null)
        {
            verifiedCount++;
            var stats = InspectBitmapAlpha(zuneIcon);
            var ok = zuneIcon.IsFrozen
                && zuneIcon.Format == PixelFormats.Bgra32
                && zuneIcon.PixelWidth >= 32
                && zuneIcon.PixelHeight >= 32
                && stats.NonZeroAlpha > 0;
            check($"实机 Shell 提取 [UWP ZuneMusic] {zuneIcon.PixelWidth}x{zuneIcon.PixelHeight} (nonZeroAlpha={stats.NonZeroAlpha}/{stats.TotalPixels})",
                ok,
                $"frozen={zuneIcon.IsFrozen}, fmt={zuneIcon.Format}, nonZeroAlpha={stats.NonZeroAlpha}");
        }

        // 至少一台本机内置或已装播放器（Win11 自带 ZuneMusic 等）验证通过
        if (verifiedCount == 0)
        {
            Console.WriteLine("  ℹ 当前机器未检测到已安装的 Apple Music / 网易云 / ZuneMusic，跳过实机提取断言");
        }
    }

    private static List<string> FindUnmatched(string[] samples)
    {
        var missed = new List<string>();
        foreach (var sample in samples)
        {
            if (!MusicPlayerIconResolver.TryMatchMusicPlatform(sample, out var name) || string.IsNullOrWhiteSpace(name))
                missed.Add(sample);
        }
        return missed;
    }

    private static BitmapSource CreateSolidFrozenBitmap(int width, int height, byte a, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bmp.Freeze();
        return bmp;
    }

    private readonly record struct BitmapAlphaStats(int TotalPixels, int NonZeroAlpha, int PartialAlpha);

    private static BitmapAlphaStats InspectBitmapAlpha(BitmapSource bmp)
    {
        var w = bmp.PixelWidth;
        var h = bmp.PixelHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        bmp.CopyPixels(pixels, stride, 0);

        var nonZero = 0;
        var partial = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            var a = pixels[i];
            if (a > 0) nonZero++;
            if (a > 0 && a < 255) partial++;
        }

        return new BitmapAlphaStats(w * h, nonZero, partial);
    }
}
