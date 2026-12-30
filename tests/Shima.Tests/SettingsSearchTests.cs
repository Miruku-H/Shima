using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Plugins;
using Shima.Settings;

namespace Shima.Tests;

/// <summary>
/// 设置页四层零依赖模糊搜索引擎回归自检（<see cref="SettingsSearchEngine"/>）：
/// 覆盖中英双语精确匹配、口语痛点词库、全拼/首字母拼音、多词乱序、英文拼写容错、
/// 圣诞帽季节性可见门控、动态社区插件合并、噪音零误命中、性能预算以及 STA 控件目录完整性。
/// </summary>
public sealed class SettingsSearchTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunTupleSuite(nameof(SettingsSearchTests), () => Run(), output);

    private static readonly DateTime ChristmasEve2026 = new(2026, 12, 24, 18, 0, 0);
    private static readonly DateTime ChristmasDay2026 = new(2026, 12, 25, 12, 0, 0);
    private static readonly DateTime BoxingDay2026 = new(2026, 12, 26, 0, 1, 0);
    private static readonly DateTime MidSummer2026 = new(2026, 7, 15, 12, 0, 0);

    public static (int Passed, int Failed) Run()
    {
        Console.WriteLine("=== 设置页模糊搜索引擎自检（SettingsSearchEngine）===");
        var passed = 0;
        var failed = 0;

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                passed++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                failed++;
                Console.WriteLine($"  ✗ {name} —— {detail}");
            }
        }

        static bool HasTarget(IReadOnlyList<SettingsSearchHit> hits, string targetName, int topN = int.MaxValue)
        {
            var limit = Math.Min(topN, hits.Count);
            for (var i = 0; i < limit; i++)
            {
                if (string.Equals(hits[i].Entry.TargetName, targetName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        static string FormatHits(IReadOnlyList<SettingsSearchHit> hits) =>
            hits.Count == 0
                ? "<empty>"
                : string.Join(", ", hits.Take(5).Select(h => $"{h.Entry.TargetName}({h.Score}:{h.MatchReason})"));

        var prevLang = Loc.Current;
        try
        {
            // ---- 1. Catalog 基本健壮性 & Pinyin 覆盖率 ----
            {
                var catalog = SettingsSearchEngine.Catalog;
                var uniqueIds = catalog.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count();
                var validTabs = catalog.All(e => e.TabIndex is >= 0 and <= 4);
                var nonEmptyKeywords = catalog.All(e => e.Keywords is { Length: > 0 });
                Check("Catalog 覆盖 >= 50 项设置且 Id 唯一、TabIndex 合法",
                    catalog.Count >= 50 && uniqueIds == catalog.Count && validTabs && nonEmptyKeywords,
                    $"count={catalog.Count}, uniqueIds={uniqueIds}, validTabs={validTabs}, kwOk={nonEmptyKeywords}");

                // 验证静态 Catalog 中（含中文标题/描述/关键词）出现的所有汉字 100% 均有拼音映射
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var missingChars = new HashSet<char>();
                foreach (var entry in catalog)
                {
                    CollectMissingPinyin(entry.GetTitle(), missingChars);
                    CollectMissingPinyin(entry.GetDescription(), missingChars);
                    CollectMissingPinyin(entry.GetPathLabel(), missingChars);
                    foreach (var kw in entry.Keywords)
                        CollectMissingPinyin(kw, missingChars);
                }

                Check("内置拼音表 100% 覆盖 Catalog 全量中文字符（标题/描述/路径/关键词）",
                    missingChars.Count == 0,
                    $"缺失 {missingChars.Count} 字：{string.Join("", missingChars.Take(40))}");

                var pyOk = SettingsSearchEngine.ToPinyinFull("灵动点") == "lingdongdian"
                    && SettingsSearchEngine.ToPinyinInitials("灵动点") == "ldd"
                    && SettingsSearchEngine.ToPinyinInitials("圣诞帽") == "sdm"
                    && SettingsSearchEngine.ToPinyinInitials("快捷键") == "kjj"
                    && SettingsSearchEngine.ToPinyinInitials("歌词") == "gc"
                    && SettingsSearchEngine.ToPinyinInitials("网易云") == "wyy"
                    && SettingsSearchEngine.ToPinyinInitials("清内存") == "qnc"
                    && SettingsSearchEngine.ToPinyinInitials("久坐提醒") == "jztx"
                    && SettingsSearchEngine.ToPinyinInitials("待办") == "db";
                Check("ToPinyinFull / ToPinyinInitials 核心词条转换准确",
                    pyOk,
                    $"ldd={SettingsSearchEngine.ToPinyinInitials("灵动点")}, full={SettingsSearchEngine.ToPinyinFull("灵动点")}, sdm={SettingsSearchEngine.ToPinyinInitials("圣诞帽")}");
            }

            // ---- 2. 中英双语精确搜索（及跨语言检索） ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var zhDot = SettingsSearchEngine.Search("灵动点模式", ChristmasDay2026);
                var zhLyrics = SettingsSearchEngine.Search("显示逐句歌词", ChristmasDay2026);
                var zhFromEn = SettingsSearchEngine.Search("Dot mode", ChristmasDay2026);

                Loc.SetLanguage(UiLanguage.En, notify: false);
                var enDot = SettingsSearchEngine.Search("Dot mode", ChristmasDay2026);
                var enAutoStart = SettingsSearchEngine.Search("Launch at startup", ChristmasDay2026);
                var enFromZh = SettingsSearchEngine.Search("开机自动启动", ChristmasDay2026);

                Check("中文界面精确查询「灵动点模式」「显示逐句歌词」与跨语言「Dot mode」首位命中",
                    zhDot.Count > 0 && zhDot[0].Entry.TargetName == "DotModeBox"
                    && zhLyrics.Count > 0 && zhLyrics[0].Entry.TargetName == "LyricsBox"
                    && HasTarget(zhFromEn, "DotModeBox", 2),
                    $"zhDot={FormatHits(zhDot)} | zhLyrics={FormatHits(zhLyrics)} | zhFromEn={FormatHits(zhFromEn)}");

                Check("英文界面精确查询「Dot mode」「Launch at startup」与跨语言「开机自动启动」命中",
                    enDot.Count > 0 && enDot[0].Entry.TargetName == "DotModeBox"
                    && enAutoStart.Count > 0 && enAutoStart[0].Entry.TargetName == "AutoStartBox"
                    && enFromZh.Count > 0 && enFromZh[0].Entry.TargetName == "AutoStartBox",
                    $"enDot={FormatHits(enDot)} | enAutoStart={FormatHits(enAutoStart)} | enFromZh={FormatHits(enFromZh)}");
            }

            // ---- 3. 口语 / 痛点场景模糊查询 ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var browserBlock = SettingsSearchEngine.Search("挡浏览器", ChristmasDay2026);
                var playerTiming = SettingsSearchEngine.Search("播放器独立微调", ChristmasDay2026);
                var lyricSlow = SettingsSearchEngine.Search("歌词慢了", ChristmasDay2026);
                var cleanRam = SettingsSearchEngine.Search("清内存", ChristmasDay2026);
                var neteaseMissing = SettingsSearchEngine.Search("网易云不显示", ChristmasDay2026);
                var bossKey = SettingsSearchEngine.Search("老板键", ChristmasDay2026);
                var hat = SettingsSearchEngine.Search("帽子", ChristmasDay2026);
                var autoHide = SettingsSearchEngine.Search("自动隐藏", ChristmasDay2026);

                Check("痛点查询「挡浏览器」命中 DotClickOnlyBox",
                    browserBlock.Count > 0 && browserBlock[0].Entry.TargetName == "DotClickOnlyBox",
                    FormatHits(browserBlock));
                Check("播放器独立微调定位到应用选择器",
                    HasTarget(playerTiming, "LyricPlayerCombo", 1), FormatHits(playerTiming));
                Check("痛点查询「歌词慢了」命中歌词偏移滑块",
                    HasTarget(lyricSlow, "LyricOffsetSlider", 3),
                    FormatHits(lyricSlow));
                Check("痛点查询「清内存」命中 RamCard / CleanRamNow",
                    HasTarget(cleanRam, "RamCard", 3) && HasTarget(cleanRam, "CleanRamNow", 3),
                    FormatHits(cleanRam));
                Check("痛点查询「网易云不显示」首位命中 OpenNetEaseGuideButton",
                    neteaseMissing.Count > 0 && neteaseMissing[0].Entry.TargetName == "OpenNetEaseGuideButton",
                    FormatHits(neteaseMissing));
                Check("痛点查询「老板键」首位命中 HideHotkeyBox",
                    bossKey.Count > 0 && bossKey[0].Entry.TargetName == "HideHotkeyBox",
                    FormatHits(bossKey));
                Check("痛点查询「帽子」（12/25）首位命中 ChristmasHatBox",
                    hat.Count > 0 && hat[0].Entry.TargetName == "ChristmasHatBox",
                    FormatHits(hat));
                Check("口语查询「自动隐藏」命中 FullscreenBehaviorSegRoot",
                    HasTarget(autoHide, "FullscreenBehaviorSegRoot", 2),
                    FormatHits(autoHide));

                var starZh = SettingsSearchEngine.Search("动力", ChristmasDay2026);
                Loc.SetLanguage(UiLanguage.En, notify: false);
                var starEn = SettingsSearchEngine.Search("star", ChristmasDay2026);
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                Check("查询「动力」与「star」命中 AboutStarButton",
                    HasTarget(starZh, "AboutStarButton", 2) && HasTarget(starEn, "AboutStarButton", 2),
                    $"starZh={FormatHits(starZh)} | starEn={FormatHits(starEn)}");
            }

            // ---- 4. 拼音首字母与全拼查询 ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var ldd = SettingsSearchEngine.Search("ldd", ChristmasDay2026);
                var lingdongdian = SettingsSearchEngine.Search("lingdongdian", ChristmasDay2026);
                var sdm = SettingsSearchEngine.Search("sdm", ChristmasDay2026);
                var kjj = SettingsSearchEngine.Search("kjj", ChristmasDay2026);
                var gc = SettingsSearchEngine.Search("gc", ChristmasDay2026);
                var wyy = SettingsSearchEngine.Search("wyy", ChristmasDay2026);
                var qnc = SettingsSearchEngine.Search("qnc", ChristmasDay2026);
                var jztx = SettingsSearchEngine.Search("jztx", ChristmasDay2026);
                var db = SettingsSearchEngine.Search("db", ChristmasDay2026);

                Check("拼音首字母「ldd」与全拼「lingdongdian」命中灵动点设置",
                    HasTarget(ldd, "DotModeBox", 3) && HasTarget(lingdongdian, "DotModeBox", 3),
                    $"ldd={FormatHits(ldd)} | full={FormatHits(lingdongdian)}");
                Check("拼音首字母「sdm」（12/25）首位命中 ChristmasHatBox",
                    sdm.Count > 0 && sdm[0].Entry.TargetName == "ChristmasHatBox",
                    FormatHits(sdm));
                Check("拼音首字母「kjj」命中 HotkeysDrawer",
                    HasTarget(kjj, "HotkeysDrawer", 3),
                    FormatHits(kjj));
                Check("拼音首字母「gc」命中 LyricsBox",
                    HasTarget(gc, "LyricsBox", 3),
                    FormatHits(gc));
                Check("拼音首字母「wyy / qnc / jztx / db」分别命中网易云/内存清理/久坐提醒/待办",
                    HasTarget(wyy, "OpenNetEaseGuideButton", 2)
                    && (HasTarget(qnc, "RamCard", 3) || HasTarget(qnc, "CleanRamNow", 3))
                    && HasTarget(jztx, "SedentaryCard", 2)
                    && HasTarget(db, "NotesCard", 2),
                    $"wyy={FormatHits(wyy)} | qnc={FormatHits(qnc)} | jztx={FormatHits(jztx)} | db={FormatHits(db)}");
            }

            // ---- 5. 多词乱序查询 ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var clickExpand = SettingsSearchEngine.Search("展开 点击", ChristmasDay2026);
                var lyricDelay = SettingsSearchEngine.Search("歌词 延迟", ChristmasDay2026);
                var lyricTrans = SettingsSearchEngine.Search("翻译 歌词", ChristmasDay2026);

                Check("多词乱序「展开 点击」命中 DotClickOnlyBox",
                    clickExpand.Count > 0 && clickExpand[0].Entry.TargetName == "DotClickOnlyBox",
                    FormatHits(clickExpand));
                Check("多词乱序「歌词 延迟」命中歌词偏移/自动延迟",
                    HasTarget(lyricDelay, "LyricOffsetSlider", 4) || HasTarget(lyricDelay, "LyricAutoLatencyBox", 4),
                    FormatHits(lyricDelay));
                Check("多词乱序「翻译 歌词」命中 SegRoot（外语歌翻译）",
                    lyricTrans.Count > 0 && lyricTrans[0].Entry.TargetName == "SegRoot",
                    FormatHits(lyricTrans));
            }

            // ---- 6. 英文拼写容错（Damerau-Levenshtein） ----
            {
                Loc.SetLanguage(UiLanguage.En, notify: false);
                var typoXmas = SettingsSearchEngine.Search("chirstmas", ChristmasDay2026);
                var typoLyrics = SettingsSearchEngine.Search("lyrcis", ChristmasDay2026);
                var typoHover = SettingsSearchEngine.Search("hvoer", ChristmasDay2026);
                var typoAirpods = SettingsSearchEngine.Search("airpdos", ChristmasDay2026);
                var typoBt = SettingsSearchEngine.Search("bluetoth", ChristmasDay2026);

                Check("英文拼写容错「chirstmas」「lyrcis」「hvoer」「airpdos」「bluetoth」全部精准命中",
                    HasTarget(typoXmas, "ChristmasHatBox", 2)
                    && HasTarget(typoLyrics, "LyricsBox", 3)
                    && (HasTarget(typoHover, "HoverAutoExpandBox", 3) || HasTarget(typoHover, "DotClickOnlyBox", 3))
                    && HasTarget(typoAirpods, "AirPodsModuleBox", 3)
                    && HasTarget(typoBt, "AirPodsModuleBox", 3),
                    $"xmas={FormatHits(typoXmas)} | lyrics={FormatHits(typoLyrics)} | hover={FormatHits(typoHover)} | airpods={FormatHits(typoAirpods)} | bt={FormatHits(typoBt)}");
            }

            // ---- 7. 圣诞帽季节性可见门控（仅 2026-12-24 / 25 可见） ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var eveZh = SettingsSearchEngine.Search("圣诞帽", ChristmasEve2026);
                var dayZh = SettingsSearchEngine.Search("圣诞帽", ChristmasDay2026);
                var dayEn = SettingsSearchEngine.Search("santa", ChristmasDay2026);
                var dec26Zh = SettingsSearchEngine.Search("圣诞帽", BoxingDay2026);
                var dec26En = SettingsSearchEngine.Search("santa", BoxingDay2026);
                var julZh = SettingsSearchEngine.Search("圣诞帽", MidSummer2026);
                var julEn = SettingsSearchEngine.Search("santa", MidSummer2026);

                Check("圣诞帽季节门控：2026-12-24/25 命中 ChristmasHatBox，12-26 与 7-15 返回 0 命中",
                    HasTarget(eveZh, "ChristmasHatBox", 1)
                    && HasTarget(dayZh, "ChristmasHatBox", 1)
                    && HasTarget(dayEn, "ChristmasHatBox", 1)
                    && !HasTarget(dec26Zh, "ChristmasHatBox")
                    && !HasTarget(dec26En, "ChristmasHatBox")
                    && !HasTarget(julZh, "ChristmasHatBox")
                    && !HasTarget(julEn, "ChristmasHatBox")
                    && dec26Zh.Count == 0 && dec26En.Count == 0 && julZh.Count == 0 && julEn.Count == 0,
                    $"eve={FormatHits(eveZh)} | day={FormatHits(dayZh)} | dec26Zh={FormatHits(dec26Zh)} | dec26En={FormatHits(dec26En)} | julZh={FormatHits(julZh)}");
            }

            // ---- 8. 动态社区插件合并 ----
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var extras = new DynamicPluginSearchItem[]
                {
                    new("pomodoro-focus", "番茄专注钟", "在灵动岛上开启 25 分钟番茄钟专注计时"),
                    new("stock-ticker", "Stock Ticker", "Live market price pill on the right capsule"),
                };
                var zhDyn = SettingsSearchEngine.Search("番茄专注", ChristmasDay2026, extras);
                var pyDyn = SettingsSearchEngine.Search("fqzz", ChristmasDay2026, extras);
                var enDyn = SettingsSearchEngine.Search("ticker", ChristmasDay2026, extras);
                var afterRemoval = SettingsSearchEngine.Search("ticker", ChristmasDay2026);
                Check("Reused search scores do not retain removed plugins",
                    afterRemoval.All(h => h.Entry.DynamicPluginId is null), FormatHits(afterRemoval));
                var lyricVersions = SettingsSearchEngine.Search("换个歌词版本", ChristmasDay2026);
                Check("Find lyric versions opens the sources drawer",
                    HasTarget(lyricVersions, "SourcesDrawer", 1), FormatHits(lyricVersions));
                var edgeResults = SettingsSearchEngine.Search("闲置自动贴边", ChristmasDay2026);
                var bluetoothResults = SettingsSearchEngine.Search("蓝牙连接提醒", ChristmasDay2026);
                var agentResults = SettingsSearchEngine.Search("AI 任务提醒", ChristmasDay2026);
                Check("Edge hide, Bluetooth alerts and task alerts have searchable settings",
                    HasTarget(edgeResults, "EdgeHideBox", 1) && HasTarget(bluetoothResults, "BluetoothBox", 1)
                        && HasTarget(agentResults, "AgentAlertsBox", 1), FormatHits(edgeResults));

                var dynOk = zhDyn.Count > 0
                    && zhDyn[0].Entry.TabIndex == 3
                    && zhDyn[0].Entry.TargetName == "ExtraInstalled"
                    && zhDyn[0].Entry.IsPluginPanelTarget
                    && zhDyn[0].Entry.DynamicPluginId == "pomodoro-focus"
                    && pyDyn.Any(h => h.Entry.DynamicPluginId == "pomodoro-focus")
                    && enDyn.Any(h => h.Entry.DynamicPluginId == "stock-ticker");

                Check("动态社区插件按中文/拼音/英文正确合并，TabIndex=3 & TargetName=ExtraInstalled & IsPluginPanelTarget=true",
                    dynOk,
                    $"zh={FormatHits(zhDyn)} | py={FormatHits(pyDyn)} | en={FormatHits(enDyn)}");
            }

            // ---- 9. 噪音零误命中、空查询、maxResults 与 <1ms 性能预算 ----
            {
                // 小写、全角、换位及两次替换都应沿用精确评分。字符掩码相同不代表文本相同。
                DynamicPluginSearchItem[] probes = [new("probe-id", "abcdef", "")];
                SettingsSearchHit? Probe(string query) =>
                    SettingsSearchEngine.Search(query, ChristmasDay2026, probes, maxResults: 256)
                        .FirstOrDefault(hit => hit.Entry.DynamicPluginId == "probe-id");
                Check("动态项预筛保留全角、相邻换位和两次替换的精确分数，拒绝同字符集乱序噪音",
                    Probe("ＡＢＣＤＥＦ") is { Score: 1000, MatchReason: "title-exact" }
                    && Probe("abdcef") is { Score: 495, MatchReason: "typo" }
                    && Probe("abxyef") is { Score: 415, MatchReason: "typo" }
                    && Probe("fedcba") is null);

                var garbage = SettingsSearchEngine.Search("zzzzqqqq", ChristmasDay2026);
                var empty = SettingsSearchEngine.Search("   ", ChristmasDay2026);
                var capped = SettingsSearchEngine.Search("快捷键", ChristmasDay2026, maxResults: 3);

                Check("无关噪音「zzzzqqqq」与空白查询返回 0 结果，maxResults 上限生效",
                    garbage.Count == 0 && empty.Count == 0 && capped.Count <= 3 && capped.Count > 0,
                    $"garbage={FormatHits(garbage)}, empty={empty.Count}, capped={capped.Count}");

                // Warm-up then measure 200 queries
                _ = SettingsSearchEngine.Search("灵动点", ChristmasDay2026);
                var queries = new[] { "挡浏览器", "ldd", "lyrcis", "展开 点击", "圣诞帽", "zzzzqqqq", "airpdos", "网易云不显示" };
                var sw = Stopwatch.StartNew();
                const int rounds = 25;
                for (var r = 0; r < rounds; r++)
                {
                    for (var q = 0; q < queries.Length; q++)
                        _ = SettingsSearchEngine.Search(queries[q], ChristmasDay2026);
                }
                sw.Stop();
                var avgMs = sw.Elapsed.TotalMilliseconds / (rounds * queries.Length);
                Check($"单次检索平均延迟 < 1.0 ms（实测 {avgMs:F3} ms）",
                    avgMs < 1.0,
                    $"avgMs={avgMs:F3}");
            }

            // ---- 10. STA 目录完整性：实例化 SettingsWindow + PluginSettings，校验全部 TargetName 与 DrawerName ----
            var (staOk, staDetail) = VerifyCatalogTargetsInSta();
            Check("STA 完整性校验：Catalog 全部静态项 TargetName 与 DrawerName 均解析到真实 WPF 控件",
                staOk,
                staDetail);
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
        }

        Console.WriteLine($"结果：{passed} 通过，{failed} 失败");
        return (passed, failed);
    }

    private static void CollectMissingPinyin(string text, HashSet<char> missing)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (var c in text)
        {
            if (c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF'))
            {
                if (string.IsNullOrEmpty(SettingsSearchEngine.ToPinyinFull(c.ToString())))
                    missing.Add(c);
            }
        }
    }

    private static (bool Ok, string Detail) VerifyCatalogTargetsInSta()
    {
        var ok = false;
        var detail = string.Empty;

        var sta = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                else
                {
                    Application.Current.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    Application.Current.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
                }

                var cfg = new AppConfig
                {
                    MediaEnabled = true,
                    AirPodsEnabled = true,
                    ShelfEnabled = true,
                    WeatherEnabled = true,
                    LyricsEnabled = true,
                };
                var bridge = new SettingsBridge
                {
                    Config = cfg,
                    ToggleExpanded = () => { },
                    Exit = () => { },
                    ResetPosition = () => { },
                    OpenClipboardShelf = () => { },
                    OpenFilesShelf = () => { },
                    SetDotMode = v => cfg.DotMode = v,
                    SetDotClickOnly = v => cfg.DotClickOnly = v,
                    SetHoverAutoExpand = v => cfg.HoverAutoExpand = v,
                    SetChristmasHatEnabled = v => cfg.ChristmasHatEnabled = v,
                    SetMedia = v => cfg.MediaEnabled = v,
                    SetAirPodsEnabled = v => cfg.AirPodsEnabled = v,
                    SetShelfEnabled = v => cfg.ShelfEnabled = v,
                    IsProviderEnabled = _ => true,
                    SetProviderEnabled = (_, _) => { },
                    SetPulse = v => cfg.PulseEnabled = v,
                    SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
                    SetLyrics = v => cfg.LyricsEnabled = v,
                    SetLyricTranslation = v => cfg.LyricTranslation = v,
                    SetLyricOffset = v => cfg.LyricOffsetMs = v,
                    SetLyricOffsetHeadphone = v => cfg.LyricOffsetHeadphoneMs = v,
                    SetLyricAutoLatencyEnabled = v => cfg.LyricAutoLatencyEnabled = v,
                    SetWeather = v => cfg.WeatherEnabled = v,
                    SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
                    HotkeyLabel = _ => string.Empty,
                    SetHotkey = (_, spec) => spec,
                    SubscribeHotkeyFired = _ => { },
                    UnsubscribeHotkeyFired = _ => { },
                    SetAutoStart = _ => true,
                    AutoStartEnabled = () => false,
                    SetStartMenu = _ => true,
                    StartMenuRegistered = () => false,
                    OpenConfigFolder = () => { },
                    Providers =
                    [
                        new ProviderToggle("power", "电源", _ => { }),
                        new ProviderToggle("volume", "音量", _ => { }),
                    ],
                };

                var win = new SettingsWindow(bridge);
                try
                {
                    // 切到插件页确保 MountPluginSettings() 在离屏状态下立即挂载 PluginSettings
                    win.SelectTabForTest(3);
                    FlushDispatcher(DispatcherPriority.Loaded);

                    var pluginPanel = win.PluginSettingsHost.Children.OfType<PluginSettings>().FirstOrDefault();
                    if (pluginPanel is null)
                    {
                        detail = "PluginSettings 未挂载到 PluginSettingsHost";
                        return;
                    }

                    var missing = new List<string>();
                    foreach (var entry in SettingsSearchEngine.Catalog)
                    {
                        FrameworkElement scope = entry.IsPluginPanelTarget ? pluginPanel : win;
                        var targetObj = scope.FindName(entry.TargetName);
                        if (targetObj is not FrameworkElement)
                            missing.Add($"{entry.Id}:Target={entry.TargetName}");

                        if (!string.IsNullOrEmpty(entry.DrawerName))
                        {
                            var drawerObj = scope.FindName(entry.DrawerName);
                            if (drawerObj is not Expander)
                                missing.Add($"{entry.Id}:Drawer={entry.DrawerName}");
                        }
                    }

                    ok = missing.Count == 0;
                    detail = ok
                        ? $"all {SettingsSearchEngine.Catalog.Count} entries resolved"
                        : $"未找到 {missing.Count} 处控件：{string.Join(", ", missing)}";
                }
                finally
                {
                    if (!win.IsClosedForTest)
                        win.Close();
                    FlushDispatcher(DispatcherPriority.Loaded);
                }
            }
            catch (Exception ex)
            {
                ok = false;
                detail = ex.ToString();
            }
        });

        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(25_000))
            return (false, "STA 目录校验线程超时");
        return (ok, detail);
    }

    private static void FlushDispatcher(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
