using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class JapaneseStudyTests
{
    public static void Run(string root)
    {
        TestRomajiToHiragana();
        TestFuriganaAlignmentAndGuards();
        TestLanguageIsolation();
        TestLyricsPhoneticParsing();
        TestPluginLifecycleAndCard(Path.Combine(root, "jp-study"));
        TestLiveIslandCompactRefresh(Path.Combine(root, "jp-island"));
    }

    private static void TestRomajiToHiragana()
    {
        Check(JapaneseFurigana.RomajiToHiragana("mo do re na i to ki wo") == "もどれないときを",
            "JP Romaji: spaced morae + wo");
        Check(JapaneseFurigana.RomajiToHiragana("yo ka tta de sho u") == "よかったでしょう",
            "JP Romaji: sokuon tta + sho");
        Check(JapaneseFurigana.RomajiToHiragana("ma t te") == "まって",
            "JP Romaji: NetEase spaced sokuon");
        Check(JapaneseFurigana.RomajiToHiragana("sha shi shu sho chi tsu fu ji zi di du") == "しゃししゅしょちつふじじぢづ",
            "JP Romaji: Hepburn/Kunrei consonants");
        Check(JapaneseFurigana.RomajiToHiragana("ko n na ni shin'ai hon") == "こんなにしんあいほん",
            "JP Romaji: syllabic n / nn / n'");
        Check(JapaneseFurigana.RomajiToHiragana("hii roo") == "ひいろお",
            "JP Romaji: long vowel hii roo");
        Check(JapaneseFurigana.RomajiToHiragana("tōkyō") == "とうきょう",
            "JP Romaji: macron tōkyō");
        Check(JapaneseFurigana.RomajiToHiragana("wa ta shi wa i ku") == "わたしわいく",
            "JP Romaji: particle wa");
        Check(JapaneseFurigana.RomajiToHiragana("kya gya nya hya bya pya mya rya") == "きゃぎゃにゃひゃびゃぴゃみゃりゃ",
            "JP Romaji: yoon combinations");
    }

    private static void TestFuriganaAlignmentAndGuards()
    {
        Check(JapaneseFurigana.AnnotateWithFurigana(
                "沈むように溶けてゆくように",
                "shi zu mu yo u ni to ke te yu ku yo u ni") == "沈（しず）むように溶（と）けてゆくように",
            "JP Align: 沈むように溶けてゆくように");

        Check(JapaneseFurigana.AnnotateWithFurigana(
                "戻れない時間を",
                "mo do re na i to ki wo") == "戻（もど）れない時間（とき）を",
            "JP Align: ateji 戻れない時間を -> 時間（とき）");

        Check(JapaneseFurigana.AnnotateWithFurigana(
                "ガラスが無駄に集まる",
                "ga ra su ga mu da ni a tsu ma ru") == "ガラスが無駄（むだ）に集（あつ）まる",
            "JP Align: katakana + kanji ガラスが無駄に集まる");

        Check(JapaneseFurigana.AnnotateWithFurigana(
                "どこで何をしても",
                "do ko de na ni wo shi te mo") == "どこで何（なに）をしても",
            "JP Align: どこで何をしても");

        Check(JapaneseFurigana.AnnotateWithFurigana(
                "成し遂げるヒーローがないの",
                "na shi to ge ru hi i ro o ga na i no") == "成（な）し遂（と）げるヒーローがないの",
            "JP Align: katakana prolonged vowel ヒーロー");

        Check(JapaneseFurigana.AnnotateWithFurigana(
                "私は行く",
                "wa ta shi wa i ku") == "私（わたし）は行（い）く",
            "JP Align: particle は <-> わ");

        // Already-annotated guard: zero double parentheses
        const string preAnnotated = "成（な）し遂（と）げるヒーローがないの";
        Check(JapaneseFurigana.HasInlineFurigana(preAnnotated),
            "JP Guard: detects inline furigana");
        Check(JapaneseFurigana.AnnotateWithFurigana(preAnnotated, "na shi to ge ru hi i ro o ga na i no") == preAnnotated,
            "JP Guard: zero double-annotation on pre-annotated line");
        Check(JapaneseFurigana.StripInlineFurigana("ガラスが無駄（むだ）に集（あつ）まる") == "ガラスが無駄に集まる",
            "JP Guard: strips inline furigana cleanly");

        // Safe fallback: all-kanji with no anchors, missing phonetic, or mismatched phonetic
        Check(JapaneseFurigana.AnnotateWithFurigana("東京", "tou kyou") == "東京",
            "JP Fallback: all-kanji line with no kana anchors stays untouched");
        Check(JapaneseFurigana.AnnotateWithFurigana("戻れない時間を", null) == "戻れない時間を",
            "JP Fallback: missing phonetic stays untouched");
        Check(JapaneseFurigana.AnnotateWithFurigana("戻れない時間を", "a i u e o") == "戻れない時間を",
            "JP Fallback: mismatched phonetic stays untouched");

        // V-13: Omitted prolonged vowel still aligns accurately with 1D DP
        Check(JapaneseFurigana.AnnotateWithFurigana("成し遂げるヒーローがないの", "na shi to ge ru hi ro ga na i no")
            == "成（な）し遂（と）げるヒーローがないの",
            "JP V-13: katakana prolonged vowel omission aligns accurately via 1D DP");

        // V-13: 40+ consecutive 'ー' must complete without exponential backtracking (< 50ms)
        var prolonged40 = "私" + new string('ー', 40) + "は行く";
        var prolonged40Romaji = "wa ta shi " + string.Join(' ', Enumerable.Repeat("a", 40)) + " wa i ku";
        // Warm up JIT once
        _ = JapaneseFurigana.AnnotateWithFurigana("私は行く", "wa ta shi wa i ku");
        var sw = Stopwatch.StartNew();
        var aligned40 = JapaneseFurigana.AnnotateWithFurigana(prolonged40, prolonged40Romaji);
        var mismatched40 = JapaneseFurigana.AnnotateWithFurigana(prolonged40, "wa ta shi " + new string('a', 20) + " z");
        var prolonged50 = "私" + new string('ー', 50) + "の夢";
        var aligned50 = JapaneseFurigana.AnnotateWithFurigana(prolonged50, "wa ta shi " + new string('a', 50) + " no yu me");
        sw.Stop();
        Check(aligned40 == "私（わたし）" + new string('ー', 40) + "は行（い）く"
            && mismatched40 == prolonged40
            && aligned50 == "私（わたし）" + new string('ー', 50) + "の夢（ゆめ）"
            && sw.ElapsedMilliseconds < 50,
            $"JP V-13: 40-50 consecutive 'ー' aligned & rejected in {sw.ElapsedMilliseconds}ms (< 50ms)");

        // V-13: Input-length caps (text.Length > 256 or target.Length > 512) early-return original text
        var overText = "私" + new string('あ', 260);
        var overTextPhonetic = "wa ta shi " + new string('a', 260);
        Check(JapaneseFurigana.AnnotateWithFurigana(overText, overTextPhonetic) == overText,
            "JP V-13: text.Length > 256 early-returns original text");

        var shortText = "私は行く";
        var overTargetPhonetic = new string('a', 520);
        Check(JapaneseFurigana.AnnotateWithFurigana(shortText, overTargetPhonetic) == shortText,
            "JP V-13: target.Length > 512 early-returns original text");
    }

    private static void TestLanguageIsolation()
    {
        Check(JapaneseFurigana.IsJapaneseTrackOrLine("戻れない時間を", null),
            "JP Detect: kana line detected");
        Check(JapaneseFurigana.IsJapaneseTrackOrLine("東京", "tou kyou"),
            "JP Detect: kanji + Japanese romaji detected");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("晴天", null),
            "JP Isolate: Chinese title without phonetic ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("晴天", "qing tian"),
            "JP Isolate: Chinese with pinyin ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("这世界那么多人", "zhe shi jie na me duo ren"),
            "JP Isolate: Chinese lyric with pinyin ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("故事的小黄花", "gu shi de xiao huang hua"),
            "JP Isolate: Chinese lyric with xiao/huang pinyin ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("Faded", null),
            "JP Isolate: English title ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("Where are you now", "where are you now"),
            "JP Isolate: English lyric ignored");
        Check(!JapaneseFurigana.IsJapaneseTrackOrLine("사랑해", "sa rang hae"),
            "JP Isolate: Korean lyric ignored");

        var (cnLine, cnSub) = JapaneseFurigana.FormatCompact("故事的小黄花", null, "gu shi de xiao huang hua", JapaneseStudyMode.Furigana);
        Check(cnLine == "故事的小黄花" && cnSub is null,
            "JP Isolate: Chinese FormatCompact untouched");
        var (enLine, enSub) = JapaneseFurigana.FormatCompact("Faded", "褪色", null, JapaneseStudyMode.Romaji);
        Check(enLine == "Faded" && enSub == "褪色",
            "JP Isolate: English FormatCompact untouched");
    }

    private static void TestLyricsPhoneticParsing()
    {
        const string lrc = "[00:10.00]戻れない時間を\n[00:15.00]ガラスが無駄に集まる";
        const string tlyric = "[00:10.00]无法回去的时光\n[00:15.00]玻璃徒劳地聚集";
        const string romalrc = "[00:10.00]mo do re na i to ki wo\n[00:15.00]ga ra su ga mu da ni a tsu ma ru";
        var parsedLrc = Lyrics.Parse(lrc, tlyric, romalrc);
        Check(parsedLrc.Length == 2
            && parsedLrc[0].Text == "戻れない時間を"
            && parsedLrc[0].Translation == "无法回去的时光"
            && parsedLrc[0].Phonetic == "mo do re na i to ki wo"
            && parsedLrc[1].Phonetic == "ga ra su ga mu da ni a tsu ma ru",
            "JP Lyrics: Parse LRC + tlyric + romalrc");

        const string yrc = """
            {"t":0,"c":[{"tx":"作词: テスト"}]}
            [10000,3000](10000,1000,0)戻(11000,1000,0)れない(12000,1000,0)時間を
            """;
        const string ytlrc = "[00:10.00]无法回去的时光";
        const string yromalrc = "[10000,3000](10000,400,0)mo (10400,400,0)do (10800,400,0)re (11200,400,0)na (11600,400,0)i (12000,500,0)to (12500,300,0)ki (12800,200,0)wo";
        var parsedYrc = Lyrics.ParseYrc(yrc, ytlrc, null, yromalrc, null);
        Check(parsedYrc.Length >= 1
            && parsedYrc[0].Text == "戻れない時間を"
            && parsedYrc[0].Translation == "无法回去的时光"
            && parsedYrc[0].Phonetic == "mo do re na i to ki wo",
            "JP Lyrics: ParseYrc + ytlrc + yromalrc");

        var parsedBest = Lyrics.ParseBest(yrc, ytlrc, lrc, tlyric, null, romalrc);
        Check(parsedBest.Length >= 1
            && parsedBest[0].Text == "戻れない時間を"
            && parsedBest[0].Phonetic == "mo do re na i to ki wo",
            "JP Lyrics: ParseBest falls back cleanly to romalrc");

        const string ttml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body>
                <div>
                  <p begin="00:10.000" end="00:13.000">
                    <span begin="00:10.000" end="00:11.000">戻れ</span><span begin="00:11.000" end="00:13.000">ない時間を</span>
                    <span ttm:role="x-roman">mo do re na i to ki wo</span>
                    <span ttm:role="x-translation">无法回去的时光</span>
                  </p>
                </div>
              </body>
            </tt>
            """;
        var parsedTtml = Lyrics.ParseTtml(ttml);
        Check(parsedTtml.Length >= 1
            && parsedTtml[0].Text == "戻れない時間を"
            && parsedTtml[0].Translation == "无法回去的时光"
            && parsedTtml[0].Phonetic == "mo do re na i to ki wo",
            "JP Lyrics: ParseTtml captures x-roman without polluting Text");
    }

    private static void TestPluginLifecycleAndCard(string root)
    {
        Directory.CreateDirectory(root);
        var originalLang = Loc.Current;
        Loc.SetLanguage(UiLanguage.Zh, notify: false);

        var cfg = new AppConfig { PersistencePathOverride = Path.Combine(root, "config.json") };
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Start();

        try
        {
            Check(!host.JapaneseStudy.Enabled && host.Store.Find(JapaneseStudyPlugin.Id) is null,
                "JP Plugin: opt-in OFF by default");

            cfg.ResetSection(SettingsSection.Modules);
            cfg.ResetSection(SettingsSection.Music);
            Check(!host.JapaneseStudy.Enabled,
                "JP Plugin: ResetSection never auto-enables plugin");

            var jpActivity = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "この世界を愛したいんだ",
                Subtitle = "テスト歌手",
                IsPlaying = true,
                HasTransportControls = true,
                Lyric = "戻れない時間を",
                LyricSub = "无法回去的时光",
                LyricPhonetic = "mo do re na i to ki wo",
                MainSlotWeight = IslandSlotWeights.MediaPlaying,
            };

            // Disabled: compact pill hook returns exact unmodified tuple
            var (offLine, offSub) = host.FormatCompactLyric(jpActivity, jpActivity.Lyric, jpActivity.LyricSub);
            Check(offLine == "戻れない時間を" && offSub == "无法回去的时光",
                "JP Plugin: disabled returns untouched compact lyric");

            var refreshCount = 0;
            host.LyricFormatChanged += () => refreshCount++;

            // Enable plugin -> publishes standby card first, then live card on media
            host.JapaneseStudy.SetEnabled(true);
            Check(host.JapaneseStudy.Enabled && refreshCount == 1,
                "JP Plugin: enable fires LyricFormatChanged");

            var standbyView = host.Store.Find(JapaneseStudyPlugin.Id);
            Check(standbyView?.Snapshot is { RightSplit: null } standby
                && standby.Summary.Contains("等待日语歌曲播放"),
                "JP Plugin: idle standby card has null RightSplit");

            // Feed Japanese media activity
            host.OnMediaActivity(jpActivity);
            var activeView = host.Store.Find(JapaneseStudyPlugin.Id);
            Check(activeView?.Snapshot is { RightSplit.Text: "日·仮" } snap
                && snap.Blocks.OfType<PluginHeader>().Any(h => h.Title == "この世界を愛したいんだ" && h.Badge?.Text == "日语伴学")
                && snap.Blocks.OfType<PluginText>().Any(t => !t.Muted && t.Content == "戻（もど）れない時間（とき）を")
                && snap.Blocks.OfType<PluginText>().Any(t => !t.Muted && t.Content == "mo do re na i to ki wo")
                && snap.Blocks.OfType<PluginText>().Any(t => t.Muted && t.Content == "无法回去的时光")
                && snap.Blocks.OfType<PluginActions>().Any(a => a.Items.Any(i => i.Id == JapaneseStudyPlugin.ToggleModeActionId)),
                "JP Plugin: live Study Card has header, furigana, romaji, muted translation, action, and RightSplit");

            // Render in DeclarativeCardRenderer and verify action button invokes toggle-mode
            string? invokedPlugin = null;
            string? invokedAction = null;
            var renderer = new DeclarativeCardRenderer(
                _ => { },
                _ => { },
                (pid, aid) =>
                {
                    invokedPlugin = pid;
                    invokedAction = aid;
                    host.Store.InvokeAction(pid, aid);
                });
            renderer.Update(activeView!, host.Store.Enabled, light: false);
            var rows = (StackPanel)((StackPanel)renderer.Content).Children[1];
            var actionWrap = rows.Children.OfType<WrapPanel>().Single();
            var toggleBtn = actionWrap.Children.OfType<Button>().Single();
            toggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(invokedPlugin == JapaneseStudyPlugin.Id
                && invokedAction == JapaneseStudyPlugin.ToggleModeActionId
                && host.JapaneseStudy.Mode == JapaneseStudyMode.Romaji
                && refreshCount == 2,
                "JP Plugin: Study Card toggle-mode button switches to Romaji and triggers refresh");

            // Compact pill in Romaji mode
            var (romLine, romSub) = host.FormatCompactLyric(jpActivity, jpActivity.Lyric, jpActivity.LyricSub);
            Check(romLine == "戻れない時間を" && romSub == "mo do re na i to ki wo",
                "JP Plugin: Romaji mode puts romaji on compact subtitle");

            // Switch back to Furigana mode
            host.JapaneseStudy.SetMode(JapaneseStudyMode.Furigana);
            var (furiLine, furiSub) = host.FormatCompactLyric(jpActivity, jpActivity.Lyric, jpActivity.LyricSub);
            Check(furiLine == "戻（もど）れない時間（とき）を" && furiSub == "无法回去的时光" && refreshCount == 3,
                "JP Plugin: Furigana mode annotates compact main line and preserves Chinese translation");

            // Non-Japanese track reverts Study Card to standby & leaves compact pill untouched
            var cnActivity = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "晴天",
                Subtitle = "周杰伦",
                IsPlaying = true,
                Lyric = "故事的小黄花",
                LyricSub = null,
                LyricPhonetic = null,
                MainSlotWeight = IslandSlotWeights.MediaPlaying,
            };
            host.OnMediaActivity(cnActivity);
            var cnCard = host.Store.Find(JapaneseStudyPlugin.Id);
            Check(cnCard?.Snapshot is { RightSplit: null } cnSnap && cnSnap.Summary.Contains("等待日语歌曲播放"),
                "JP Plugin: non-Japanese track shows standby card with empty RightSplit");
            var (cnOut, cnOutSub) = host.FormatCompactLyric(cnActivity, cnActivity.Lyric, cnActivity.LyricSub);
            Check(cnOut == "故事的小黄花" && cnOutSub is null,
                "JP Plugin: non-Japanese track compact lyric untouched");

            // Persistence across restart via PluginGrantStore + prefs.json
            host.JapaneseStudy.SetMode(JapaneseStudyMode.Romaji);
            host.ChooseRight(JapaneseStudyPlugin.Id);
            using (var restarted = new PluginHost(Dispatcher.CurrentDispatcher, root))
            {
                restarted.Start();
                Check(restarted.JapaneseStudy.Enabled
                    && restarted.JapaneseStudy.Mode == JapaneseStudyMode.Romaji
                    && restarted.Store.RightId == JapaneseStudyPlugin.Id,
                    "JP Plugin: restart restores grant, mode, and right-slot choice");
            }

            // Shareable export & normal export zero leak
            var sharePath = Path.Combine(root, "share.json");
            var backupPath = Path.Combine(root, "backup.json");
            Check(cfg.TryExportShareableToFile(sharePath, out _)
                && !File.ReadAllText(sharePath).Contains(JapaneseStudyPlugin.Id, StringComparison.OrdinalIgnoreCase)
                && cfg.TryExportToFile(backupPath, out _)
                && !File.ReadAllText(backupPath).Contains(JapaneseStudyPlugin.Id, StringComparison.OrdinalIgnoreCase),
                "JP Plugin: zero leak into AppConfig export / shareable export");

            // Revoking plugin-grants.json immediately disables plugin
            File.Delete(Path.Combine(root, "plugin-grants.json"));
            Until(() => !host.JapaneseStudy.Enabled && host.Store.Find(JapaneseStudyPlugin.Id) is null,
                "JP Plugin: revoked grant immediately disables plugin and removes Study Card");
        }
        finally
        {
            Loc.SetLanguage(originalLang, notify: false);
        }
    }

    private sealed class MockProvider(string id) : IIslandProvider
    {
        public string Id => id;
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    private static void TestLiveIslandCompactRefresh(string root)
    {
        Directory.CreateDirectory(root);
        var originalLang = Loc.Current;
        Loc.SetLanguage(UiLanguage.Zh, notify: false);

        using var scheduler = new ActivityScheduler();
        var media = new MockProvider("media");
        scheduler.Register(media);

        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Start();

        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        try
        {
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetDotMode(false);

            var jpActivity = new IslandActivity
            {
                Id = "media:current",
                ProviderId = "media",
                Title = "この世界を愛したいんだ",
                Subtitle = "テスト歌手",
                IsPlaying = true,
                HasTransportControls = true,
                Lyric = "戻れない時間を",
                LyricSub = "无法回去的时光",
                LyricPhonetic = "mo do re na i to ki wo",
                MainSlotWeight = IslandSlotWeights.MediaPlaying,
            };

            media.Emit(jpActivity);
            Drain();
            Check(island.CurrentCompactLyricForTest == "戻れない時間を"
                && island.CurrentCompactLyricSubForTest == "无法回去的时光",
                "JP Island: disabled shows original compact lyric");

            host.JapaneseStudy.SetEnabled(true);
            Drain();
            Check(island.CurrentCompactLyricForTest == "戻（もど）れない時間（とき）を"
                && island.CurrentCompactLyricSubForTest == "无法回去的时光",
                "JP Island: enabling immediately updates compact pill to Furigana");

            // Feed live media activity into Study Card & capture 200% dark/light study card shots
            host.OnMediaActivity(jpActivity);
            island.SetLightSurfaceForTest(false, immediate: true);
            island.OpenPluginCard(JapaneseStudyPlugin.Id);
            for (var f = 0; island.IsRenderHooked && f < 360; f++)
                island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();
            Check(island.PluginCardOpen && island.SelectedPluginIdForTest == JapaneseStudyPlugin.Id,
                "JP Island: opens Japanese Study Card cleanly");
            Save(island.IslandBody, "jp-study-card-dark");

            island.SetLightSurfaceForTest(true, immediate: true);
            for (var f = 0; island.IsRenderHooked && f < 360; f++)
                island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();
            Save(island.IslandBody, "jp-study-card-light");

            island.Collapse();
            for (var f = 0; island.IsRenderHooked && f < 360; f++)
                island.StepRenderFrameForTest(1d / 120);
            island.UpdateLayout();

            host.JapaneseStudy.SetMode(JapaneseStudyMode.Romaji);
            Drain();
            Check(island.CurrentCompactLyricForTest == "戻れない時間を"
                && island.CurrentCompactLyricSubForTest == "mo do re na i to ki wo",
                "JP Island: switching to Romaji immediately updates compact subtitle");

            host.JapaneseStudy.SetEnabled(false);
            Drain();
            Check(island.CurrentCompactLyricForTest == "戻れない時間を"
                && island.CurrentCompactLyricSubForTest == "无法回去的时光",
                "JP Island: disabling immediately reverts compact pill to original lyric");
        }
        finally
        {
            island.Close();
            Loc.SetLanguage(originalLang, notify: false);
        }
    }
}
