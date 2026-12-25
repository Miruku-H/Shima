using System.IO;
using System.Windows;
using System.Windows.Threading;
using Shima;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class LifePluginsTests
{
    public static void Run(string root)
    {
        var originalLang = Loc.Current;
        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            TestSedentaryLogic(Path.Combine(root, "life-sedentary"));
            TestQuickNotesLogic(Path.Combine(root, "life-notes"));
            TestSettingsUi(Path.Combine(root, "life-settings"));
            TestIslandAndVisuals(Path.Combine(root, "life-island"));
            Console.WriteLine("PASS Life plugins · Sedentary reminder & Todos/Quick Notes");
        }
        finally
        {
            Loc.SetLanguage(originalLang, notify: false);
        }
    }

    private static void TestSedentaryLogic(string root)
    {
        Directory.CreateDirectory(root);
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        TimeSpan? idle = TimeSpan.FromSeconds(5);
        var store = new PluginStateStore();
        var notices = new List<(string Id, string Key, string Text)>();
        store.Notice += (id, key, text) => notices.Add((id, key, text));

        using var plugin = new SedentaryReminderPlugin(
            Dispatcher.CurrentDispatcher, store, root, () => now, () => idle);
        store.ActionRequested += (id, act) => { if (id == SedentaryReminderPlugin.Id) plugin.HandleAction(act); };

        plugin.Start();
        Check(!plugin.Enabled && !plugin.IsTimerRunningForTest && store.Find(SedentaryReminderPlugin.Id) is null,
            "Sedentary starts disabled with zero timer");

        plugin.SetEnabled(true);
        Check(plugin.Enabled && plugin.IsTimerRunningForTest && store.Find(SedentaryReminderPlugin.Id) is not null,
            "Sedentary enables and publishes card");
        Check(store.Find(SedentaryReminderPlugin.Id)?.Snapshot?.RightSplit?.Text == "0分",
            "Sedentary initial right split is 0m");

        // 活跃 49 分钟不提醒，第 50 分钟提醒一次，后续不刷屏
        for (var m = 1; m <= 49; m++)
        {
            now = now.AddMinutes(1);
            plugin.EvaluateTick();
        }
        Check(Math.Abs(plugin.ActiveMinutes - 49) < 0.01 && notices.Count == 0 && !plugin.IsDue,
            "Sedentary 49 active min does not fire early");

        now = now.AddMinutes(1);
        plugin.EvaluateTick();
        Check(plugin.IsDue && notices.Count == 1 && notices[0].Key == "break-1",
            "Sedentary fires once at 50 min");

        now = now.AddMinutes(1);
        plugin.EvaluateTick();
        Check(notices.Count == 1, "Sedentary does not spam duplicate notices");

        // 推迟 10 分钟：51 -> target 61
        store.InvokeAction(SedentaryReminderPlugin.Id, SedentaryReminderPlugin.SnoozeActionId);
        Check(!plugin.IsDue && plugin.TargetMinutes == 61, "Sedentary snooze adds 10 min from current active time");
        for (var m = 0; m < 10; m++)
        {
            now = now.AddMinutes(1);
            plugin.EvaluateTick();
        }
        Check(plugin.IsDue && notices.Count == 2 && notices[1].Key == "break-2",
            "Sedentary fires again after 10 min snooze");

        // 已休息按钮立即清零
        store.InvokeAction(SedentaryReminderPlugin.Id, SedentaryReminderPlugin.ResetActionId);
        Check(plugin.ActiveMinutes == 0 && !plugin.IsDue && plugin.TargetMinutes == 50,
            "Sedentary reset clears active timer and snooze");

        // 短暂离开 (3 min < 5 min) 暂停累计但不清零
        for (var m = 0; m < 12; m++)
        {
            now = now.AddMinutes(1);
            plugin.EvaluateTick();
        }
        idle = TimeSpan.FromMinutes(3);
        now = now.AddMinutes(1);
        plugin.EvaluateTick();
        Check(Math.Abs(plugin.ActiveMinutes - 12) < 0.01, "Sedentary brief idle pauses without reset");

        // 离开满 5 分钟自动清零
        idle = TimeSpan.FromMinutes(5);
        now = now.AddMinutes(1);
        plugin.EvaluateTick();
        Check(plugin.ActiveMinutes == 0, "Sedentary away >= break threshold auto-resets");

        // 全屏延后：全屏期间不弹提醒，退出全屏立即补发
        idle = TimeSpan.FromSeconds(5);
        plugin.SetIntervalMinutes(30);
        plugin.UpdatePowerReasons(VisualPauseReason.Fullscreen);
        for (var m = 0; m < 30; m++)
        {
            now = now.AddMinutes(1);
            plugin.EvaluateTick();
        }
        Check(plugin.IsDue && plugin.HasPendingDeferredAlert && notices.Count == 2,
            "Sedentary defers notice during fullscreen");
        plugin.UpdatePowerReasons(VisualPauseReason.None);
        Check(!plugin.HasPendingDeferredAlert && notices.Count == 3,
            "Sedentary delivers deferred notice after fullscreen ends");

        // 锁屏停表 + 锁屏超过休息阈值自动清零
        plugin.SetBreakResetMinutes(3);
        plugin.UpdatePowerReasons(VisualPauseReason.Locked);
        Check(!plugin.IsTimerRunningForTest, "Sedentary stops timer while desktop locked");
        now = now.AddMinutes(4);
        plugin.UpdatePowerReasons(VisualPauseReason.None);
        Check(plugin.IsTimerRunningForTest && plugin.ActiveMinutes == 0,
            "Sedentary lock >= break threshold auto-resets and resumes timer");

        // 配置与许可持久化到新实例（含自定义分钟数）
        Check(!SedentaryReminderPlugin.TryParseCustomInterval("", out _)
            && !SedentaryReminderPlugin.TryParseCustomInterval("0", out _)
            && !SedentaryReminderPlugin.TryParseCustomInterval("241", out _)
            && !SedentaryReminderPlugin.TryParseCustomInterval("abc", out _)
            && SedentaryReminderPlugin.TryParseCustomInterval("25", out var parsed25) && parsed25 == 25
            && SedentaryReminderPlugin.TryParseCustomInterval("240", out var parsed240) && parsed240 == 240,
            "Sedentary custom interval parser validates 1..240 bounds");

        plugin.SetIntervalMinutes(25);
        Check(plugin.IntervalMinutes == 25 && plugin.TargetMinutes == 25,
            "Sedentary accepts custom non-preset interval (25 min)");
        for (var m = 0; m < 25; m++)
        {
            now = now.AddMinutes(1);
            plugin.EvaluateTick();
        }
        Check(plugin.IsDue && notices.Count == 4, "Sedentary fires accurately at custom 25 min interval");

        plugin.SetRight(true);
        using var reloaded = new SedentaryReminderPlugin(
            Dispatcher.CurrentDispatcher, new PluginStateStore(), root, () => now, () => idle);
        reloaded.Start();
        Check(reloaded.Enabled && reloaded.IntervalMinutes == 25 && reloaded.BreakResetMinutes == 3,
            "Sedentary restores grant and custom interval across restart");

        plugin.SetEnabled(false);
        Check(!plugin.Enabled && !plugin.IsTimerRunningForTest && store.Find(SedentaryReminderPlugin.Id) is null,
            "Sedentary disable stops timer and removes island projection");
    }

    private static void TestQuickNotesLogic(string root)
    {
        Directory.CreateDirectory(root);
        var now = new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero);
        var store = new PluginStateStore();

        using var notes = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, store, root, () => now);
        notes.Start();
        Check(!notes.Enabled && store.Find(QuickNotesPlugin.Id) is null, "QuickNotes starts disabled");

        notes.SetEnabled(true);
        Check(notes.Enabled && store.Find(QuickNotesPlugin.Id)?.Snapshot?.RightSplit is null,
            "QuickNotes empty list hides right split");

        Check(!notes.TryAdd(QuickNoteKind.Todo, "   ", out var emptyErr) && emptyErr is not null,
            "QuickNotes rejects blank input");

        const string secretText = "秘密待办xyz-DPAPI校验";
        Check(notes.TryAdd(QuickNoteKind.Todo, secretText, out _), "QuickNotes adds todo");
        now = now.AddMinutes(1);
        Check(notes.TryAdd(QuickNoteKind.Todo, "买牛奶", out _), "QuickNotes adds second todo");
        now = now.AddMinutes(1);
        Check(notes.TryAdd(QuickNoteKind.Note, "灵感速记：下版优化彩窗", out _), "QuickNotes adds sticky note");

        // DPAPI 密文验证：磁盘文件不含明文，且带 dpapi:v1: 前缀
        var rawFile = File.ReadAllText(Path.Combine(root, "plugin-data", QuickNotesPlugin.Id, "notes.json"));
        Check(rawFile.Contains(SecureText.Prefix, StringComparison.Ordinal) && !rawFile.Contains(secretText, StringComparison.Ordinal),
            "QuickNotes encrypts note text at rest via Windows DPAPI");

        // 置顶与完成排序
        var noteItem = notes.Items.Single(x => x.Kind == QuickNoteKind.Note);
        var todoA = notes.Items.Single(x => x.Text == secretText);
        var todoB = notes.Items.Single(x => x.Text == "买牛奶");
        Check(notes.TogglePinned(noteItem.Id) && notes.Items[0].Id == noteItem.Id, "Pinned note sorts first");
        Check(notes.ToggleDone(todoA.Id) && notes.Items[^1].Id == todoA.Id, "Completed todo sinks to bottom");
        Check(notes.OpenTodoCount == 1 && notes.CompletedTodoCount == 1 && notes.NoteCount == 1,
            "QuickNotes counts open/done/notes accurately");
        Check(store.Find(QuickNotesPlugin.Id)?.Snapshot?.RightSplit?.Text == "1 待办",
            "QuickNotes right split reflects open todo count");

        // 分类筛选
        notes.SetFilter(QuickNoteFilter.Todos);
        Check(notes.VisibleItems().Count == 2 && notes.VisibleItems().All(x => x.Kind == QuickNoteKind.Todo),
            "QuickNotes Todos filter");
        notes.SetFilter(QuickNoteFilter.Notes);
        Check(notes.VisibleItems().Count == 1 && notes.VisibleItems()[0].Kind == QuickNoteKind.Note,
            "QuickNotes Notes filter");
        notes.SetFilter(QuickNoteFilter.All);

        // 重启后从 DPAPI 解密还原
        var reloadedStore = new PluginStateStore();
        using var reloaded = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, reloadedStore, root, () => now);
        reloaded.Start();
        Check(reloaded.Enabled && reloaded.Items.Count == 3 && reloaded.Items.Any(x => x.Text == secretText),
            "QuickNotes decrypts and restores items on restart");

        // 清理已完成 + 右侧微胶囊切换
        Check(notes.ToggleDone(todoB.Id) && store.Find(QuickNotesPlugin.Id)?.Snapshot?.RightSplit?.Text == "1 便签",
            "QuickNotes right split switches to note count when todos done");
        Check(notes.RemoveItem(noteItem.Id) && store.Find(QuickNotesPlugin.Id)?.Snapshot?.RightSplit?.Text == "已完成",
            "QuickNotes right split shows all done when only completed todos remain");
        Check(notes.ClearCompleted() == 2 && notes.Items.Count == 0 && store.Find(QuickNotesPlugin.Id)?.Snapshot?.RightSplit is null,
            "QuickNotes ClearCompleted empties completed todos and hides split");

        // 上限保护与超长截断
        var longText = new string('あ', 350);
        Check(notes.TryAdd(QuickNoteKind.Note, longText, out _) && notes.Items[0].Text.Length == QuickNotesPlugin.MaxItemChars,
            "QuickNotes caps item length at 300 chars");
        for (var i = 1; i < QuickNotesPlugin.MaxItems; i++)
            Check(notes.TryAdd(QuickNoteKind.Todo, $"item-{i}", out _), $"QuickNotes fill {i}");
        Check(!notes.TryAdd(QuickNoteKind.Todo, "overflow", out var capErr) && capErr is not null,
            "QuickNotes enforces 50-item cap");
        Check(notes.ClearAll() == QuickNotesPlugin.MaxItems && notes.Items.Count == 0, "QuickNotes ClearAll");

        // 验证不会泄露进 AppConfig 分享导出
        var cfg = new AppConfig { PersistencePathOverride = Path.Combine(root, "cfg.json") };
        var sharePath = Path.Combine(root, "share.json");
        Check(cfg.TryExportShareableToFile(sharePath, out _) &&
            !File.ReadAllText(sharePath).Contains(QuickNotesPlugin.Id, StringComparison.Ordinal) &&
            !File.ReadAllText(sharePath).Contains(SedentaryReminderPlugin.Id, StringComparison.Ordinal),
            "Shareable config export never leaks life plugins");

        notes.SetEnabled(false);
        Check(!notes.Enabled && store.Find(QuickNotesPlugin.Id) is null, "QuickNotes disable removes island projection");

        TestQuickNotesDataSafety(Path.Combine(root, "safety"));
    }

    private static void TestQuickNotesDataSafety(string root)
    {
        Directory.CreateDirectory(root);
        var now = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
        var dataDir = Directory.CreateDirectory(Path.Combine(root, "plugin-data", QuickNotesPlugin.Id)).FullName;
        var notesPath = Path.Combine(dataDir, "notes.json");

        // 1. Null-entry guard: {"Version":1,"Entries":[null]} must never throw NRE
        File.WriteAllText(notesPath, """{"Version":1,"Entries":[null]}""");
        var store = new PluginStateStore();
        using (var nullNotes = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, store, root, () => now))
        {
            nullNotes.Start();
            Check(nullNotes.Items.Count == 0 && !nullNotes.StorageError,
                "QuickNotes P2-7: null entry in notes.json handled without NRE");
        }

        // Mixed array: null + null CipherText + valid DPAPI entry
        var validCipher = SecureText.Protect("有效便签");
        var mixedJson = $$"""{"Version":1,"Entries":[null,{"Id":"bad-cipher","Kind":0,"CipherText":null,"Done":false,"Pinned":false,"CreatedAtUtc":"2026-12-24T09:00:00Z"},{"Id":"good-1","Kind":1,"CipherText":"{{validCipher}}","Done":false,"Pinned":false,"CreatedAtUtc":"2026-12-24T09:00:00Z"}]}""";
        File.WriteAllText(notesPath, mixedJson);
        using (var mixedNotes = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, store, root, () => now))
        {
            mixedNotes.Start();
            Check(mixedNotes.Items.Count == 1 && mixedNotes.Items[0].Text == "有效便签",
                "QuickNotes P2-7: mixed null and valid entries recover valid entry cleanly");
        }

        // 2. Transient DPAPI read failure preserves undecryptable raw entries verbatim across saves
        var secretCipherA = SecureText.Protect("机密待办A");
        var secretCipherB = SecureText.Protect("机密便签B");
        var twoEntryJson = $$"""{"Version":1,"Entries":[{"Id":"entry-a","Kind":0,"CipherText":"{{secretCipherA}}","Done":false,"Pinned":false,"CreatedAtUtc":"2026-12-24T09:00:00Z"},{"Id":"entry-b","Kind":1,"CipherText":"{{secretCipherB}}","Done":false,"Pinned":false,"CreatedAtUtc":"2026-12-24T09:01:00Z"}]}""";
        File.WriteAllText(notesPath, twoEntryJson);

        bool TransientUnprotect(string cipher, out string plain)
        {
            if (cipher == secretCipherA) { plain = ""; return false; }
            return SecureText.TryUnprotect(cipher, out plain);
        }

        using (var degraded = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, store, root, () => now, tryUnprotect: TransientUnprotect))
        {
            degraded.SetEnabled(true);
            Check(degraded.HadUnreadableEntries && degraded.PreservedUnreadableCountForTest == 1
                && degraded.Items.Count == 1 && degraded.Items[0].Id == "entry-b",
                "QuickNotes P2-7: tracks unreadable DPAPI entries during LoadNotes");

            Check(degraded.TryAdd(QuickNoteKind.Todo, "新增待办C", out _),
                "QuickNotes P2-7: can still add notes while preserving unreadable entries");
            static bool FilePreservesCipher(string path, string expectedId, string expectedCipher)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.GetProperty("Entries").EnumerateArray().Any(e =>
                    e.GetProperty("Id").GetString() == expectedId
                    && e.GetProperty("CipherText").GetString() == expectedCipher);
            }
            Check(FilePreservesCipher(notesPath, "entry-a", secretCipherA),
                "QuickNotes P2-7: SaveNotes preserves undecryptable raw ciphertext verbatim");

            // Even ClearAll only clears visible items and never wipes hidden unreadable entries
            Check(degraded.ClearAll() == 2 && degraded.Items.Count == 0
                && FilePreservesCipher(notesPath, "entry-a", secretCipherA),
                "QuickNotes P2-7: ClearAll preserves undecryptable raw entries verbatim");
        }

        // After transient DPAPI failure clears, full reload recovers preserved entry A!
        using (var recovered = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, new PluginStateStore(), root, () => now))
        {
            recovered.Start();
            Check(!recovered.HadUnreadableEntries && recovered.Items.Count == 1
                && recovered.Items[0].Id == "entry-a" && recovered.Items[0].Text == "机密待办A",
                "QuickNotes P2-7: preserved DPAPI entry decrypts intact once DPAPI recovers");
        }

        // 3. SaveNotes runs before mutating _items; Protect throwing aborts without writing or mutating memory
        var failProtect = false;
        string FaultyProtect(string plain) => failProtect
            ? throw new System.Security.Cryptography.CryptographicException("Simulated DPAPI failure")
            : SecureText.Protect(plain);

        using (var guarded = new QuickNotesPlugin(Dispatcher.CurrentDispatcher, new PluginStateStore(), root, () => now, protect: FaultyProtect))
        {
            guarded.SetEnabled(true);
            Check(guarded.TryAdd(QuickNoteKind.Todo, "持久待办", out _), "QuickNotes P2-7: baseline add succeeds");
            var todoId = guarded.Items.Single(x => x.Text == "持久待办").Id;
            var baselineBytes = File.ReadAllBytes(notesPath);
            var baselineSnapshot = guarded.Items.ToArray();

            failProtect = true;
            Check(!guarded.TryAdd(QuickNoteKind.Note, "不应写入", out var addErr)
                && addErr is not null && guarded.StorageError
                && guarded.Items.SequenceEqual(baselineSnapshot)
                && File.ReadAllBytes(notesPath).SequenceEqual(baselineBytes),
                "QuickNotes P2-7: TryAdd aborts cleanly with zero disk/memory mutation when Protect throws");

            Check(!guarded.ToggleDone(todoId) && guarded.StorageError
                && guarded.Items.SequenceEqual(baselineSnapshot)
                && File.ReadAllBytes(notesPath).SequenceEqual(baselineBytes),
                "QuickNotes P2-7: ToggleDone rolls back cleanly when Protect throws");

            Check(!guarded.TogglePinned(todoId) && guarded.StorageError
                && guarded.Items.SequenceEqual(baselineSnapshot)
                && File.ReadAllBytes(notesPath).SequenceEqual(baselineBytes),
                "QuickNotes P2-7: TogglePinned rolls back cleanly when Protect throws");

            Check(!guarded.RemoveItem(todoId) && guarded.StorageError
                && guarded.Items.SequenceEqual(baselineSnapshot)
                && File.ReadAllBytes(notesPath).SequenceEqual(baselineBytes),
                "QuickNotes P2-7: RemoveItem rolls back cleanly when Protect throws");

            // Mark todo done while healthy (while entry-a remains open), then test ClearCompleted rollback when Protect throws
            failProtect = false;
            Check(guarded.ToggleDone(todoId), "QuickNotes P2-7: ToggleDone succeeds when healthy");
            var doneBytes = File.ReadAllBytes(notesPath);
            var doneSnapshot = guarded.Items.ToArray();
            failProtect = true;
            Check(guarded.ClearCompleted() == 0 && guarded.StorageError
                && guarded.Items.SequenceEqual(doneSnapshot)
                && File.ReadAllBytes(notesPath).SequenceEqual(doneBytes),
                "QuickNotes P2-7: ClearCompleted rolls back cleanly when Protect throws");

            // ClearAll writes empty list (0 items to protect); test rollback under storage I/O failure (locked notes.json)
            failProtect = false;
            using (File.Open(notesPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check(guarded.ClearAll() == 0 && guarded.StorageError
                    && guarded.Items.SequenceEqual(doneSnapshot),
                    "QuickNotes P2-7: ClearAll rolls back cleanly when disk save fails");
            }
            Check(File.ReadAllBytes(notesPath).SequenceEqual(doneBytes),
                "QuickNotes P2-7: failed ClearAll leaves notes.json bytes untouched");
        }
    }

    private static void TestSettingsUi(string root)
    {
        Directory.CreateDirectory(root);
        using var plugins = new PluginHost(Dispatcher.CurrentDispatcher, root);
        plugins.Start();
        var cfg = new AppConfig
        {
            Language = UiLanguage.Zh,
            PersistencePathOverride = Path.Combine(root, "config.json"),
        };
        var bridge = new Shima.Core.SettingsBridge
        {
            Config = cfg, Plugins = plugins, ToggleExpanded = () => { }, Exit = () => { },
            SetDotMode = v => cfg.DotMode = v, SetPulse = v => cfg.PulseEnabled = v,
            SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v, SetLyrics = v => cfg.LyricsEnabled = v,
            SetLyricTranslation = v => cfg.LyricTranslation = v, SetLyricOffset = v => cfg.LyricOffsetMs = v,
            SetWeather = v => cfg.WeatherEnabled = v, SetLocation = (_, _, _) => { },
            HotkeyLabel = _ => null, SetHotkey = (_, s) => s, SubscribeHotkeyFired = _ => { },
            UnsubscribeHotkeyFired = _ => { }, SetAutoStart = _ => true, AutoStartEnabled = () => false,
            SetStartMenu = _ => true, StartMenuRegistered = () => false, OpenConfigFolder = () => { },
            Providers = [new Shima.Core.ProviderToggle("power", "Power", _ => { })],
        };

        Shima.Settings.SettingsWindowHost.Show(bridge, Shima.Settings.SettingsNavigationTarget.Plugins);
        Drain();
        var win = Application.Current.Windows.OfType<Shima.Settings.SettingsWindow>().Single();
        try
        {
            win.UpdateLayout();
            Drain();
            var page = (PluginSettings)win.PluginSettingsHost.Children[0];
            Check(page.SedentarySwitch.IsChecked == false && page.NotesSwitch.IsChecked == false,
                "Settings life plugin switches default OFF");
            Check(!page.SedentaryManage.IsExpanded && !page.NotesManage.IsExpanded,
                "Settings life plugin drawers default collapsed");

            var sHelp = (System.Windows.Controls.Button)page.SedentaryHelp.Content;
            sHelp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(sHelp.Tag is "Open" && !plugins.Sedentary.Enabled, "Sedentary ? help does not toggle plugin");
            sHelp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

            page.SedentarySwitch.IsChecked = true;
            page.NotesSwitch.IsChecked = true;
            page.SedentaryManage.IsExpanded = true;
            page.NotesManage.IsExpanded = true;
            Drain();
            Check(plugins.Sedentary.Enabled && plugins.Notes.Enabled, "Settings switches enable both life plugins");

            // 自定义久坐间隔：非法值拦截、合法值生效
            page.SedentaryCustomMinutesBox.Text = "999";
            page.SedentaryCustomApplyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Drain();
            Check(plugins.Sedentary.IntervalMinutes == 50 && page.SedentaryCustomFeedback.Visibility == Visibility.Visible,
                "Settings rejects out-of-range custom sedentary minutes");

            page.SedentaryCustomMinutesBox.Text = "35";
            page.SedentaryCustomApplyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Drain();
            Check(plugins.Sedentary.IntervalMinutes == 35 && page.SedentaryIntervalLabel.Text.Contains("35"),
                "Settings applies custom sedentary minutes (35 min)");

            page.NotesQuickInput.Text = "在设置页添加的待办";
            page.NotesAddTodoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Drain();
            Check(plugins.Notes.Items.Any(x => x.Text == "在设置页添加的待办"), "Settings quick add creates todo");

            win.ContentScroll.ScrollToVerticalOffset(360);
            Drain();
            win.UpdateLayout();
            Program.Save(win.RenderRoot, "life-settings-zh");

            page.SedentarySwitch.IsChecked = false;
            page.NotesSwitch.IsChecked = false;
            Drain();
            Check(!plugins.Sedentary.Enabled && !plugins.Notes.Enabled, "Settings switches disable both life plugins");
        }
        finally
        {
            if (!win.IsClosedForTest) win.Close();
            Drain();
        }
    }

    private static void TestIslandAndVisuals(string root)
    {
        Directory.CreateDirectory(root);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Start();
        host.Sedentary.SetEnabled(true);
        host.Notes.SetEnabled(true);
        host.Notes.TryAdd(QuickNoteKind.Todo, "提交 Shima 2.0 细节打磨清单", out _);
        host.Notes.TryAdd(QuickNoteKind.Todo, "核对彩窗 6 款刻度律动截屏", out _);
        host.Notes.TryAdd(QuickNoteKind.Note, "久坐提醒：离开 5 分钟自动清零", out _);
        host.Notes.TogglePinned(host.Notes.Items.Single(x => x.Kind == QuickNoteKind.Note).Id);
        host.Notes.ToggleDone(host.Notes.Items.Single(x => x.Text.Contains("彩窗")).Id);

        using var scheduler = new ActivityScheduler();
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        try
        {
            island.BindScheduler(scheduler);
            island.AttachPlugins(host);
            island.Show();
            island.SetAgyRunningForTest(false);
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(false, immediate: true);

            // 打开插件卡片：验证待办与速记交互视图与暗/亮主题渲染
            host.Store.Select(QuickNotesPlugin.Id);
            island.OpenPluginCard(QuickNotesPlugin.Id);
            Settle(island, "life-notes-dark");
            Check(island.PluginCardOpen && island.PluginContent.Content is QuickNotesCardView notesView &&
                island.PluginContent.ActualHeight > 120, "Island mounts interactive QuickNotesCardView");

            notesView = (QuickNotesCardView)island.PluginContent.Content;
            Check(notesView.FilterStripForTest.SegmentCount == 3
                && notesView.KindStripForTest.SegmentCount == 2
                && notesView.PluginTabsForTest.SegmentCount == 2,
                "QuickNotes mounts shared PluginSegmentedControl strips for filters, compose kind, and plugin tabs");

            // 验证筛选切换与输入模式切换在底层自适配动效容器下流畅切换
            Check(notesView.FilterStripForTest.SelectByIdForTest("todos"), "QuickNotes switches filter to Todos");
            Drain();
            Check(host.Notes.Filter == QuickNoteFilter.Todos && notesView.FilterStripForTest.SelectedId == "todos",
                "QuickNotes Todos filter applied via sliding strip");
            Check(notesView.FilterStripForTest.SelectByIdForTest("notes"), "QuickNotes switches filter to Notes");
            Drain();
            Check(host.Notes.Filter == QuickNoteFilter.Notes && notesView.FilterStripForTest.SelectedId == "notes",
                "QuickNotes Notes filter applied via sliding strip");
            Check(notesView.FilterStripForTest.SelectByIdForTest("all"), "QuickNotes restores All filter");
            Drain();

            Check(notesView.KindStripForTest.SelectByIdForTest("note") && notesView.ComposeKindForTest == QuickNoteKind.Note,
                "QuickNotes compose kind toggle switches to Note via sliding strip");
            Check(notesView.KindStripForTest.SelectByIdForTest("todo") && notesView.ComposeKindForTest == QuickNoteKind.Todo,
                "QuickNotes compose kind toggle switches back to Todo");

            notesView.InputBox.Text = "从岛体直接记下的新待办";
            notesView.SubmitInput();
            Drain();
            Check(host.Notes.Items.Any(x => x.Text == "从岛体直接记下的新待办"), "QuickNotesCardView submits inline todo");

            island.SetLightSurfaceForTest(true, immediate: true);
            Settle(island, "life-notes-light");

            // 切换到久坐提醒卡片并验证底层宿主快照交叉淡化 + 动作回传
            host.Store.Select(SedentaryReminderPlugin.Id);
            island.OpenPluginCard(SedentaryReminderPlugin.Id);
            var swapTriggered = island.IsPluginSwapActiveForTest;
            Settle(island, "life-sedentary-light");
            Check((MotionPreferences.IsReducedMotion || swapTriggered)
                && !island.IsPluginSwapActiveForTest
                && island.PluginContent.Content is DeclarativeCardRenderer
                && !island.PluginTextInputActiveForTest,
                "Switching plugins runs host-level self-adapting swap transition and settles cleanly");

            island.SetLightSurfaceForTest(false, immediate: true);
            Settle(island, "life-sedentary-dark");

            island.Collapse();
            Settle(island, null);
            Check(!island.PluginCardOpen && !island.PluginTextInputActiveForTest && !island.IsRenderHooked,
                "Closing life plugin card detaches render loop (0% idle CPU)");
        }
        finally
        {
            island.Close();
        }
    }

    private static void Settle(IslandWindow island, string? shotName)
    {
        var frames = 0;
        while (island.IsRenderHooked && frames < 360)
        {
            island.StepRenderFrameForTest(1d / 120);
            frames++;
        }
        island.UpdateLayout();
        if (shotName is not null)
            Program.Save(island.IslandBody, shotName);
    }
}
