using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using Shima.Settings;

namespace Shima.Tests;

/// <summary>
/// 整点报时与自定义时刻功能端到端回归测试：
/// 1. ClockChimeHelper 时间解析、备注清洗、去重排序、跨午夜生效时段与横幅格式化；
/// 2. ClockProvider 频率调度（整点/半点/15分/仅自定义）、生效时段过滤、自定义时刻覆盖与关闭报时不关时钟本体；
/// 3. AppConfig 持久化往返、分享副本隐私剔除（剔除自定义时刻/备注）、ResetSection 与 ResetAll；
/// 4. SettingsSearchEngine 中英双语与拼音检索命中；
/// 5. IslandWindow 与 SettingsWindow 真实 STA 交互、零横向溢出及可选 2× 视觉截图导出。
/// </summary>
public sealed class ClockChimeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(ClockChimeTests), () => Run(), output);

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        public TimeSpan Due { get; private set; }
        public bool Disposed { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (Disposed || period != Timeout.InfiniteTimeSpan)
                throw new InvalidOperationException("必须使用单次定时器");
            Due = dueTime;
            return true;
        }

        public void Fire() => callback(state);
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
        public ManualTimer Timer { get; private set; } = null!;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer = new ManualTimer(callback, state);
            Timer.Change(dueTime, period);
            return Timer;
        }
    }

    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 整点报时与自定义时间回归测试（ClockChimeTests）===");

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
                Console.WriteLine($"  ✗ {name} — {detail}");
            }
        }

        RunHelperUnitTests(Check);
        RunClockProviderTests(Check);
        RunConfigPersistenceTests(Check);
        RunSearchTests(Check);
        RunStaIntegrationTests(Check, shotDir);

        Console.WriteLine($"  汇总：{passed}/{passed + failed} 通过");
        return failed == 0;
    }

    private static void RunHelperUnitTests(Action<string, bool, string> check)
    {
        var parsedOk = ClockChimeHelper.TryParseTimeOfDay("09:30", out var h1, out var m1) && h1 == 9 && m1 == 30
            && ClockChimeHelper.TryParseTimeOfDay("9:5", out var h2, out var m2) && h2 == 9 && m2 == 5
            && ClockChimeHelper.TryParseTimeOfDay("22：15", out var h3, out var m3) && h3 == 22 && m3 == 15
            && ClockChimeHelper.TryParseTimeOfDay("0930", out var h4, out var m4) && h4 == 9 && m4 == 30
            && ClockChimeHelper.TryParseTimeOfDay("930", out var h5, out var m5) && h5 == 9 && m5 == 30
            && ClockChimeHelper.TryParseTimeOfDay("8", out var h6, out var m6) && h6 == 8 && m6 == 0
            && ClockChimeHelper.TryParseTimeOfDay("00:00", out var h7, out var m7) && h7 == 0 && m7 == 0
            && ClockChimeHelper.TryParseTimeOfDay("23:59", out var h8, out var m8) && h8 == 23 && m8 == 59;

        var rejectedOk = !ClockChimeHelper.TryParseTimeOfDay("", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("24:00", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("12:60", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("-1:00", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("1:2:3", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("abc", out _, out _)
            && !ClockChimeHelper.TryParseTimeOfDay("12345", out _, out _);

        check("TryParseTimeOfDay 支持多种 24h 格式并拦截越界与非法文本", parsedOk && rejectedOk,
            $"parsedOk={parsedOk}, rejectedOk={rejectedOk}");

        var labelClean = ClockChimeHelper.SanitizeLabel("  喝水\t\n休息  ") == "喝水 休息"
            && ClockChimeHelper.SanitizeLabel("   ") is null
            && ClockChimeHelper.SanitizeLabel("一二三四五六七八九十十一十二十三十四")?.Length == 16;

        var rawEntries = new List<CustomChimeEntry>
        {
            new(22, 0, "晚安"),
            new(9, 30, "喝水"),
            new(9, 30, "重复项"),
            new(25, 0, "非法小时"),
            new(7, 15, "早安"),
        };
        var sanitized = ClockChimeHelper.SanitizeCustomEntries(rawEntries);
        var entriesOk = sanitized.Count == 3
            && sanitized[0].Time24 == "07:15"
            && sanitized[1].Time24 == "09:30" && sanitized[1].Label == "喝水"
            && sanitized[2].Time24 == "22:00";

        // 上限 24 条保护
        var many = Enumerable.Range(0, 30).Select(i => new CustomChimeEntry(i % 24, i % 60)).ToList();
        var cappedOk = ClockChimeHelper.SanitizeCustomEntries(many).Count == ClockChimeHelper.MaxCustomChimes;

        check("SanitizeLabel 与 SanitizeCustomEntries 去重、升序排序与 24 条上限保护",
            labelClean && entriesOk && cappedOk,
            $"labelClean={labelClean}, count={sanitized.Count}, capped={cappedOk}");

        // 生效时段（日间 + 跨午夜 + 相等全天）
        var dayWindowOk = ClockChimeHelper.IsWithinActiveWindow(8 * 60, true, 8 * 60, 23 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(23 * 60, true, 8 * 60, 23 * 60)
            && !ClockChimeHelper.IsWithinActiveWindow(7 * 60 + 59, true, 8 * 60, 23 * 60)
            && !ClockChimeHelper.IsWithinActiveWindow(23 * 60 + 1, true, 8 * 60, 23 * 60);

        var overnightOk = ClockChimeHelper.IsOvernightWindow(22 * 60, 6 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(22 * 60, true, 22 * 60, 6 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(0, true, 22 * 60, 6 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(6 * 60, true, 22 * 60, 6 * 60)
            && !ClockChimeHelper.IsWithinActiveWindow(12 * 60, true, 22 * 60, 6 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(12 * 60, true, 9 * 60, 9 * 60)
            && ClockChimeHelper.IsWithinActiveWindow(3 * 60, false, 8 * 60, 23 * 60);

        check("IsWithinActiveWindow 日间时段、跨午夜时段与未启用全天判定",
            dayWindowOk && overnightOk,
            $"day={dayWindowOk}, overnight={overnightOk}");

        // 横幅格式化（中英文统一英文 12 小时制）
        var prevLang = Loc.Current;
        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var t1 = ClockChimeHelper.FormatBannerText(new ClockChimeAlert(new DateTime(2026, 12, 28, 20, 0, 0), false));
            var t2 = ClockChimeHelper.FormatBannerText(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), false));
            var t3 = ClockChimeHelper.FormatBannerText(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), true, "喝水"));
            var t4 = ClockChimeHelper.FormatBannerText(new ClockChimeAlert(new DateTime(2026, 12, 28, 0, 15, 0), true, null));

            Loc.SetLanguage(UiLanguage.En, notify: false);
            var t3En = ClockChimeHelper.FormatBannerText(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), true, "Water"));

            check("FormatBannerText 统一 12h 英文时间与可选备注拼接",
                t1 == "8:00 PM"
                && t2 == "9:30 AM"
                && t3 == "9:30 AM · 喝水"
                && t4 == "12:15 AM"
                && t3En == "9:30 AM · Water",
                $"t1='{t1}', t2='{t2}', t3='{t3}', t4='{t4}', t3En='{t3En}'");
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
        }
    }

    private static void RunClockProviderTests(Action<string, bool, string> check)
    {
        var baseTime = new DateTimeOffset(2026, 12, 28, 8, 59, 59, TimeSpan.Zero);
        var time = new ManualTime { Now = baseTime };
        using var clock = new ClockProvider(time);

        var alerts = new List<ClockChimeAlert>();
        var activities = new List<IslandActivity>();
        clock.ActivityChanged += a => { if (a is not null) activities.Add(a); };
        clock.ChimeTriggered += alerts.Add;

        // 1. 半点模式 + 生效时段 09:00–22:00 + 自定义 09:00（覆盖整点合并为一条）+ 自定义 09:17（独立弹出）+ 暂停的 09:30（不覆盖周期半点）
        clock.SetChimeSchedule(new ClockChimeSchedule(
            Enabled: true,
            Interval: ClockChimeIntervalMode.HalfHourly,
            ActiveWindowEnabled: true,
            StartMinutes: 9 * 60,
            EndMinutes: 22 * 60,
            CustomTimes:
            [
                new CustomChimeEntry(9, 0, "晨会", enabled: true),
                new CustomChimeEntry(9, 17, "喝水", enabled: true),
                new CustomChimeEntry(9, 30, "已暂停", enabled: false),
                new CustomChimeEntry(23, 30, "睡前", enabled: true),
            ]));

        clock.StartAsync().GetAwaiter().GetResult();
        var initialSilent = alerts.Count == 0;

        // 09:00 -> 自定义优先合并为 1 条（不重复触发周期整点）
        time.Now = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var at900 = alerts.Count == 1 && alerts[0].IsCustom && alerts[0].CustomLabel == "晨会";

        // 同分钟延迟回调或回拨不重复触发
        time.Now = new DateTimeOffset(2026, 12, 28, 9, 0, 5, TimeSpan.Zero);
        time.Timer.Fire();
        var dedupOk = alerts.Count == 1;

        // 09:15 -> 半点模式不触发
        time.Now = new DateTimeOffset(2026, 12, 28, 9, 15, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var skip915 = alerts.Count == 1;

        // 09:17 -> 自定义时刻触发
        time.Now = new DateTimeOffset(2026, 12, 28, 9, 17, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var at917 = alerts.Count == 2 && alerts[1].IsCustom && alerts[1].CustomLabel == "喝水";

        // 09:30 -> 自定义已暂停，回落到周期半点报时（IsCustom=false）
        time.Now = new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var at930 = alerts.Count == 3 && !alerts[2].IsCustom && alerts[2].ScheduledTime.Minute == 30;

        // 23:00 -> 超出 09:00–22:00 生效时段，周期报时静默
        time.Now = new DateTimeOffset(2026, 12, 28, 23, 0, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var skip2300 = alerts.Count == 3;

        // 23:30 -> 自定义时刻不受周期生效时段抑制，照常触发
        time.Now = new DateTimeOffset(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var at2330 = alerts.Count == 4 && alerts[3].IsCustom && alerts[3].CustomLabel == "睡前";

        check("ClockProvider 半点周期、同分钟自定义合并、暂停项回落与跨时段自定义触发",
            initialSilent && at900 && dedupOk && skip915 && at917 && at930 && skip2300 && at2330,
            $"count={alerts.Count}, init={initialSilent}, 900={at900}, dedup={dedupOk}, 915={skip915}, 917={at917}, 930={at930}, 2300={skip2300}, 2330={at2330}");

        // 2. 15 分模式 + 仅自定义模式 + 关闭总开关（不影响时钟本体 ActivityChanged）
        alerts.Clear();
        clock.SetChimeSchedule(new ClockChimeSchedule(
            Enabled: true,
            Interval: ClockChimeIntervalMode.QuarterHourly,
            ActiveWindowEnabled: false,
            StartMinutes: 0,
            EndMinutes: 0,
            CustomTimes: []));
        time.Now = new DateTimeOffset(2026, 12, 29, 0, 15, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var q15Ok = alerts.Count == 1 && alerts[0].ScheduledTime.Minute == 15;

        clock.SetChimeSchedule(new ClockChimeSchedule(
            Enabled: true,
            Interval: ClockChimeIntervalMode.CustomOnly,
            ActiveWindowEnabled: false,
            StartMinutes: 0,
            EndMinutes: 0,
            CustomTimes: [new CustomChimeEntry(1, 5, "吃药")]));
        time.Now = new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.Zero);
        time.Timer.Fire();
        time.Now = new DateTimeOffset(2026, 12, 29, 1, 5, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var customOnlyOk = alerts.Count == 2 && alerts[1].IsCustom && alerts[1].CustomLabel == "吃药";

        var actBeforeDisable = activities.Count;
        clock.SetChimeSchedule(new ClockChimeSchedule(
            Enabled: false,
            Interval: ClockChimeIntervalMode.QuarterHourly,
            ActiveWindowEnabled: false,
            StartMinutes: 0,
            EndMinutes: 0,
            CustomTimes: [new CustomChimeEntry(2, 0, "禁用测试")]));
        time.Now = new DateTimeOffset(2026, 12, 29, 2, 0, 0, TimeSpan.Zero);
        time.Timer.Fire();
        var disabledKeepsClockOk = alerts.Count == 2
            && activities.Count == actBeforeDisable + 1
            && activities[^1].Title == "02:00";

        check("ClockProvider 15分/仅自定义模式及关闭报时开关后时钟本体持续刷新",
            q15Ok && customOnlyOk && disabledKeepsClockOk,
            $"q15={q15Ok}, customOnly={customOnlyOk}, disabledKeepsClock={disabledKeepsClockOk}");
    }

    private static void RunConfigPersistenceTests(Action<string, bool, string> check)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"shima-chime-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var cfgPath = Path.Combine(dir, "config.json");
            var sharePath = Path.Combine(dir, "share.json");
            var cfg = new AppConfig
            {
                PersistencePathOverride = cfgPath,
                ClockChimeInterval = ClockChimeIntervalMode.HalfHourly,
                ClockChimeActiveWindowEnabled = true,
                ClockChimeStartMinutes = 22 * 60,
                ClockChimeEndMinutes = 6 * 60,
                ClockChimeCustomTimes =
                [
                    new CustomChimeEntry(14, 30, "站立活动"),
                    new CustomChimeEntry(9, 15, "喝水"),
                ],
            };
            cfg.SetProviderEnabled(ClockChimeHelper.ChimeProviderId, false);
            cfg.Save();

            var reloaded = AppConfig.LoadFromFile(cfgPath);
            var roundtripOk = !reloaded.IsProviderEnabled(ClockChimeHelper.ChimeProviderId)
                && reloaded.ClockChimeInterval == ClockChimeIntervalMode.HalfHourly
                && reloaded.ClockChimeActiveWindowEnabled
                && reloaded.ClockChimeStartMinutes == 22 * 60
                && reloaded.ClockChimeEndMinutes == 6 * 60
                && reloaded.ClockChimeCustomTimes.Count == 2
                && reloaded.ClockChimeCustomTimes[0].Time24 == "09:15"
                && reloaded.ClockChimeCustomTimes[1].Time24 == "14:30";

            // 分享副本自动脱敏：剔除个人自定义时刻与备注
            var shareOk = reloaded.TryExportShareableToFile(sharePath, out _);
            var shareJson = shareOk ? File.ReadAllText(sharePath) : string.Empty;
            var strippedCustom = shareOk
                && !shareJson.Contains("ClockChimeCustomTimes", StringComparison.Ordinal)
                && !shareJson.Contains("喝水", StringComparison.Ordinal)
                && shareJson.Contains("HalfHourly", StringComparison.Ordinal);

            // ResetSection(Modules) 仅重置功能开关（恢复启用），保留自定义时刻与时段
            reloaded.ResetSection(SettingsSection.Modules);
            var resetModulesOk = reloaded.IsProviderEnabled(ClockChimeHelper.ChimeProviderId)
                && reloaded.ClockChimeInterval == ClockChimeIntervalMode.HalfHourly
                && reloaded.ClockChimeCustomTimes.Count == 2;

            // ResetAll 恢复默认整点、关闭时段并清空自定义时刻
            reloaded.ResetAll();
            var resetAllOk = reloaded.IsProviderEnabled(ClockChimeHelper.ChimeProviderId)
                && reloaded.ClockChimeInterval == ClockChimeIntervalMode.Hourly
                && !reloaded.ClockChimeActiveWindowEnabled
                && reloaded.ClockChimeStartMinutes == ClockChimeHelper.DefaultStartMinutes
                && reloaded.ClockChimeEndMinutes == ClockChimeHelper.DefaultEndMinutes
                && reloaded.ClockChimeCustomTimes.Count == 0;

            check("AppConfig 报时配置持久化往返、分享副本剔除个人时刻、ResetSection 与 ResetAll",
                roundtripOk && strippedCustom && resetModulesOk && resetAllOk,
                $"roundtrip={roundtripOk}, share={strippedCustom}, resetMod={resetModulesOk}, resetAll={resetAllOk}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void RunSearchTests(Action<string, bool, string> check)
    {
        var prevLang = Loc.Current;
        try
        {
            var now = new DateTime(2026, 12, 28, 12, 0, 0);
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            var h1 = SettingsSearchEngine.Search("整点报时", now);
            var h2 = SettingsSearchEngine.Search("自定义时间", now);
            var h3 = SettingsSearchEngine.Search("zdbs", now);
            var h4 = SettingsSearchEngine.Search("免打扰", now);

            Loc.SetLanguage(UiLanguage.En, notify: false);
            var h5 = SettingsSearchEngine.Search("hourly chime", now);
            var h6 = SettingsSearchEngine.Search("custom time", now);

            static bool Top2(IReadOnlyList<SettingsSearchHit> hits)
                => hits.Take(2).Any(h => h.Entry.TargetName == "ClockChimeSection");

            check("SettingsSearchEngine 中英双语与拼音检索命中 ClockChimeSection",
                Top2(h1) && Top2(h2) && Top2(h3) && Top2(h4) && Top2(h5) && Top2(h6),
                $"h1={Top2(h1)}, h2={Top2(h2)}, h3={Top2(h3)}, h4={Top2(h4)}, h5={Top2(h5)}, h6={Top2(h6)}");
        }
        finally
        {
            Loc.SetLanguage(prevLang, notify: false);
        }
    }

    private static void RunStaIntegrationTests(Action<string, bool, string> check, string? shotDir)
    {
        Exception? staEx = null;
        var results = new List<(string Name, bool Ok, string Detail)>();

        var t = new Thread(() =>
        {
            try
            {
                RunStaBody(results, shotDir);
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        if (staEx is not null)
        {
            check("STA 实窗集成测试无未捕获异常", false, staEx.ToString());
            return;
        }

        foreach (var (name, ok, detail) in results)
            check(name, ok, detail);
    }

    private static void RunStaBody(List<(string Name, bool Ok, string Detail)> results, string? shotDir)
    {
        EnsureWpfApplication();
        var prevLang = Loc.Current;
        var tempDir = Path.Combine(Path.GetTempPath(), $"shima-chime-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempCfgPath = Path.Combine(tempDir, "config.json");

        IslandWindow? island = null;
        SettingsWindow? settings = null;

        try
        {
            Loc.SetLanguage(UiLanguage.Zh, notify: false);

            // 1. IslandWindow 周期报时 vs 自定义备注报时 vs 预览行为
            island = new IslandWindow
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
            };
            island.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
            island.SetDotMode(false);
            island.Show();
            FlushUi(DispatcherPriority.Loaded);

            var clockAct = new IslandActivity
            {
                Id = "clock:now",
                ProviderId = "clock",
                Priority = ActivityPriority.Low,
                Glyph = "",
                Title = "09:30",
                Subtitle = "12月28日 · 星期一",
            };
            var musicAct = new IslandActivity
            {
                Id = "media:test",
                ProviderId = "media",
                Priority = ActivityPriority.Normal,
                MainSlotWeight = IslandSlotWeights.MediaPlaying,
                Glyph = "\uE8D6",
                Title = "Starlight",
                Subtitle = "Muse",
                IsPlaying = true,
                HasTransportControls = true,
                WantsMainSlot = true,
            };

            // 主岛停在时钟视图时：周期半点报时免打扰；自定义时刻（带备注）仍照常弹出并显示色点
            island.SetActivitySetForTest(new ActivitySet(clockAct, null));
            StepUntilSettled(island, 150);

            island.TriggerClockChimeForTest(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), IsCustom: false));
            StepUntilSettled(island, 120);
            var periodicSuppressedOnClock = !island.IsMilestoneBannerActive;

            island.TriggerClockChimeForTest(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), IsCustom: true, CustomLabel: "喝水"));
            StepUntilSettled(island, 180);
            var customShownOnClock = island.IsMilestoneBannerActive
                && island.MilestoneBannerText == "9:30 AM · 喝水"
                && island.IsMilestoneBannerDotVisible
                && island.MilestoneSplitBannerGlyph.Visibility == Visibility.Collapsed
                && !island.IsRenderHooked;

            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                Directory.CreateDirectory(shotDir);
                CaptureIslandShot(island, Path.Combine(shotDir, "03-island-dark-custom-chime.png"), lightBackdrop: true);
                island.SetLightSurfaceForTest(true, immediate: true);
                CaptureIslandShot(island, Path.Combine(shotDir, "04-island-light-custom-chime.png"), lightBackdrop: false);
                island.SetLightSurfaceForTest(false, immediate: true);
            }

            island.ExpireMilestoneBannerForTest();
            StepUntilSettled(island, 150);

            // 主岛在音乐视图时：周期半点报时正常弹出，无色点无图标
            island.SetActivitySetForTest(new ActivitySet(musicAct, null));
            StepUntilSettled(island, 150);
            island.TriggerClockChimeForTest(new ClockChimeAlert(new DateTime(2026, 12, 28, 9, 30, 0), IsCustom: false));
            StepUntilSettled(island, 180);
            var periodicShownOnMusic = island.IsMilestoneBannerActive
                && island.MilestoneBannerText == "9:30 AM"
                && !island.IsMilestoneBannerDotVisible
                && island.MilestoneSplitBannerGlyph.Visibility == Visibility.Collapsed
                && !island.IsRenderHooked;

            island.ExpireMilestoneBannerForTest();
            StepUntilSettled(island, 150);

            // 预览即使停在时钟视图也强制弹出
            island.SetActivitySetForTest(new ActivitySet(clockAct, null));
            StepUntilSettled(island, 150);
            island.PreviewClockChime(new ClockChimeAlert(new DateTime(2026, 12, 28, 20, 0, 0), IsCustom: false));
            StepUntilSettled(island, 180);
            var previewShownOnClock = island.IsMilestoneBannerActive
                && island.MilestoneBannerText == "8:00 PM"
                && !island.IsRenderHooked;

            results.Add((
                "IslandWindow 周期半点免打扰、自定义备注时刻在时钟态弹出及预览强弹且停稳 0% CPU",
                periodicSuppressedOnClock && customShownOnClock && periodicShownOnMusic && previewShownOnClock,
                $"suppressed={periodicSuppressedOnClock}, customClock={customShownOnClock}, periodicMusic={periodicShownOnMusic}, preview={previewShownOnClock}"));

            // 2. SettingsWindow 系统弹窗 6 宫格 + 整点报时自定义时间面板交互
            var cfg = new AppConfig
            {
                Language = UiLanguage.Zh,
                PersistencePathOverride = tempCfgPath,
            };
            var previewCalls = 0;
            var bridge = new SettingsBridge
            {
                Config = cfg,
                ToggleExpanded = () => { },
                Exit = () => { },
                SetDotMode = v => cfg.DotMode = v,
                SetPulse = v => cfg.PulseEnabled = v,
                SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
                SetLyrics = v => cfg.LyricsEnabled = v,
                SetLyricTranslation = v => cfg.LyricTranslation = v,
                SetLyricOffset = v => cfg.LyricOffsetMs = v,
                SetWeather = v => cfg.WeatherEnabled = v,
                SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
                IsProviderEnabled = id => cfg.IsProviderEnabled(id),
                SetProviderEnabled = (id, on) => cfg.SetProviderEnabled(id, on),
                PreviewClockChime = () => previewCalls++,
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
                    new ProviderToggle("power", "电源", on => cfg.SetProviderEnabled("power", on)),
                    new ProviderToggle("volume", "音量", on => cfg.SetProviderEnabled("volume", on)),
                    new ProviderToggle("usb", "U 盘插拔", on => cfg.SetProviderEnabled("usb", on)),
                    new ProviderToggle("network", "网络状态", on => cfg.SetProviderEnabled("network", on)),
                    new ProviderToggle("side-alerts", "快捷状态轻提示", on => cfg.SetProviderEnabled("side-alerts", on)),
                    new ProviderToggle(ClockProvider.ChimeToggleId, "整点报时", on => cfg.SetProviderEnabled(ClockProvider.ChimeToggleId, on)),
                ],
            };

            settings = new SettingsWindow(bridge)
            {
                Left = -20000,
                Top = -20000,
                ShowActivated = false,
            };
            settings.Show();
            settings.SelectTabForTest(1);
            settings.SystemDrawer.IsExpanded = true;
            FlushUi(DispatcherPriority.Loaded);

            var gridCountOk = settings.ProviderList.Children.Count == 6
                && settings.ClockChimeSection.Visibility == Visibility.Visible;

            // 切到仅自定义：隐藏生效时段行、显示空态提示
            bridge.ApplyClockChimeInterval(ClockChimeIntervalMode.CustomOnly);
            FlushUi(DispatcherPriority.Loaded);
            var customOnlyUiOk = settings.ClockChimeActiveWindowRow.Visibility == Visibility.Collapsed
                && settings.ClockChimeEmptyHintBorder.Visibility == Visibility.Visible;

            // 切回半点并开启生效时段，输入跨午夜 22:00–06:00
            bridge.ApplyClockChimeInterval(ClockChimeIntervalMode.HalfHourly);
            settings.ClockChimeWindowBox.IsChecked = true;
            FlushUi(DispatcherPriority.Loaded);
            var rangeShownOk = settings.ClockChimeRangeInputsPanel.Visibility == Visibility.Visible;
            settings.ClockChimeStartBox.Text = "22:00";
            settings.ClockChimeEndBox.Text = "6:00";
            settings.ClockChimeEndBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            FlushUi(DispatcherPriority.Loaded);
            var overnightSavedOk = cfg.ClockChimeActiveWindowEnabled
                && cfg.ClockChimeStartMinutes == 22 * 60
                && cfg.ClockChimeEndMinutes == 6 * 60
                && settings.ClockChimeActiveWindowHintText.Text == Loc.Settings.ClockChimeActiveWindowOvernightHint;

            // 非法自定义时间 -> 显示内联错误，不写入配置
            settings.AddCustomChimeForTest("25:99", "无效");
            FlushUi(DispatcherPriority.Loaded);
            var invalidBlockedOk = settings.ClockChimeErrorText.Visibility == Visibility.Visible
                && cfg.ClockChimeCustomTimes.Count == 0;

            // 正常添加两条自定义时刻 -> 自动升序排序且清空错误
            settings.AddCustomChimeForTest("15:00", "站立拉伸");
            settings.AddCustomChimeForTest("09:30", "喝水");
            FlushUi(DispatcherPriority.Loaded);
            var addedChipsOk = settings.ClockChimeErrorText.Visibility == Visibility.Collapsed
                && settings.GetClockChimeChipCountForTest() == 2
                && cfg.ClockChimeCustomTimes.Count == 2
                && cfg.ClockChimeCustomTimes[0].Time24 == "09:30"
                && cfg.ClockChimeCustomTimes[0].Label == "喝水"
                && cfg.ClockChimeCustomTimes[1].Time24 == "15:00";

            // 点击试弹按钮
            settings.ClockChimePreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FlushUi(DispatcherPriority.Loaded);
            var previewBtnOk = previewCalls == 1;

            // 零横向溢出（中文）+ 可选 2× 截图
            var zhNoOverflow = settings.ContentScroll.ExtentWidth <= settings.ContentScroll.ViewportWidth + 0.5;
            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                settings.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                SaveElementPng2x(settings.SystemDrawer, Path.Combine(shotDir, "01-settings-system-drawer-zh.png"));
            }

            // 切英文校验双语与零横向溢出 + 可选 2× 截图
            Loc.SetLanguage(UiLanguage.En, notify: true);
            FlushUi(DispatcherPriority.Loaded);
            var enNoOverflow = settings.ContentScroll.ExtentWidth <= settings.ContentScroll.ViewportWidth + 0.5
                && settings.ClockChimeTitleText.Text == Loc.Settings.ClockChimeTitle;
            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                settings.UpdateLayout();
                FlushUi(DispatcherPriority.Render);
                SaveElementPng2x(settings.SystemDrawer, Path.Combine(shotDir, "02-settings-system-drawer-en.png"));
            }

            // 暂停第 0 条、删除第 1 条
            settings.ToggleClockChimeChipForTest(0);
            FlushUi(DispatcherPriority.Loaded);
            var toggledChipOk = !cfg.ClockChimeCustomTimes[0].Enabled;

            settings.RemoveClockChimeChipForTest(1);
            FlushUi(DispatcherPriority.Loaded);
            var removedChipOk = cfg.ClockChimeCustomTimes.Count == 1
                && settings.GetClockChimeChipCountForTest() == 1;

            // 关闭「整点报时」开关 -> 收起自定义时间配置区；重新打开 -> 恢复显示
            var chimeBox = settings.ProviderList.Children
                .OfType<Border>()
                .Select(b => b.Child as CheckBox)
                .LastOrDefault();
            var collapseRestoreOk = false;
            if (chimeBox is not null)
            {
                chimeBox.IsChecked = false;
                FlushUi(DispatcherPriority.Loaded);
                var collapsed = !cfg.IsProviderEnabled(ClockProvider.ChimeToggleId)
                    && settings.ClockChimeSection.Visibility == Visibility.Collapsed;
                chimeBox.IsChecked = true;
                FlushUi(DispatcherPriority.Loaded);
                var restored = cfg.IsProviderEnabled(ClockProvider.ChimeToggleId)
                    && settings.ClockChimeSection.Visibility == Visibility.Visible;
                collapseRestoreOk = collapsed && restored;
            }

            results.Add((
                "SettingsWindow 系统弹窗 6 项网格、报时频率/跨午夜时段/自定义时刻增删启停、中英双语零溢出与总开关折叠",
                gridCountOk && customOnlyUiOk && rangeShownOk && overnightSavedOk
                && invalidBlockedOk && addedChipsOk && previewBtnOk
                && zhNoOverflow && enNoOverflow && toggledChipOk && removedChipOk && collapseRestoreOk,
                $"grid={gridCountOk}, customOnly={customOnlyUiOk}, range={rangeShownOk}, overnight={overnightSavedOk}, invalid={invalidBlockedOk}, chips={addedChipsOk}, preview={previewBtnOk}, zhOv={zhNoOverflow}, enOv={enNoOverflow}, toggle={toggledChipOk}, remove={removedChipOk}, fold={collapseRestoreOk}"));
        }
        finally
        {
            try { settings?.Close(); } catch { }
            try { island?.Close(); } catch { }
            Loc.SetLanguage(prevLang, notify: false);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void StepUntilSettled(IslandWindow win, int maxFrames)
    {
        for (var i = 0; i < maxFrames; i++)
        {
            win.StepRenderFrameForTest(0.016);
            if (!win.IsRenderHooked && i >= 6) break;
        }
        FlushUi(DispatcherPriority.Render);
    }

    private static void CaptureIslandShot(IslandWindow win, string path, bool lightBackdrop)
    {
        win.StepRenderFrameForTest(0.0);
        FlushUi(DispatcherPriority.Render);
        var rootGrid = (FrameworkElement)win.Content;
        var w = Math.Max(1, (int)Math.Ceiling(rootGrid.ActualWidth * 2.0));
        var h = Math.Max(1, (int)Math.Ceiling(rootGrid.ActualHeight * 2.0));
        var rtb = new RenderTargetBitmap(w, h, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = lightBackdrop ? Color.FromRgb(0xF6, 0xF4, 0xEC) : Color.FromRgb(0x18, 0x1A, 0x20);
            dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, rootGrid.ActualWidth, rootGrid.ActualHeight));
            dc.DrawRectangle(new VisualBrush(rootGrid), null, new Rect(0, 0, rootGrid.ActualWidth, rootGrid.ActualHeight));
        }
        rtb.Render(dv);
        SavePng(rtb, path);
    }

    private static void SaveElementPng2x(FrameworkElement element, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var w = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * 2.0));
        var h = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * 2.0));
        var rtb = new RenderTargetBitmap(w, h, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF6, 0xF4, 0xEC)), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        rtb.Render(dv);
        SavePng(rtb, path);
    }

    private static void SavePng(BitmapSource bmp, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static void EnsureWpfApplication()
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
    }

    private static void FlushUi(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
