using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Settings;

namespace Shima.Tests;

/// <summary>
/// 诊断环形缓冲区、突发去重、严格隐私脱敏、导出报告与设置页搜索/UI 回归自检：
/// 1. 环形缓冲区 512 容量上限与覆盖顺序；
/// 2. 同源突发异常与轻量警告在 5s 窗口内的去重折叠（×N）及窗口过期后新建条目；
/// 3. 严格隐私脱敏（用户主目录、邮箱、Bearer/JWT/API 密钥、个人报时备注、坐标/城市、AGY 别名/盐、单曲键零泄露，crash.log 尾部截断 ≤16 KB 并脱敏）；
/// 4. SettingsSearchEngine 中英文检索命中 ExportDiagnosticsButton；
/// 5. STA 模式下 SettingsWindow 关于页导出诊断文件与内联状态回执（零真实配置污染）。
/// </summary>
public sealed class DiagExportTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(DiagExportTests), () => Run(), output);

    private static readonly DateTime TestDate = new(2026, 12, 25, 12, 0, 0);

    public static bool Run()
    {
        Console.WriteLine("=== 诊断日志环形缓冲与导出自检（DiagExportTests）===");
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

        var prevLang = Loc.Current;
        var prevClock = Diag.MonotonicMsProviderForTest;
        var tempDir = Path.Combine(Path.GetTempPath(), $"shima-diag-test-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(tempDir);

            // ---- 1. Ring buffer wrap-around (512 cap) ----
            {
                long fakeNowMs = 1_000;
                Diag.MonotonicMsProviderForTest = () => fakeNowMs;
                Diag.ClearRingForTest();

                const int totalInserted = 600;
                for (var i = 0; i < totalInserted; i++)
                {
                    fakeNowMs += 10;
                    Diag.RecordSwallowed($"Area-{i:D3}", new InvalidOperationException($"msg-{i}"));
                }

                var snap = Diag.GetRingSnapshot();
                var expectedFirst = $"Area-{totalInserted - Diag.RingCapacity:D3}";
                var expectedLast = $"Area-{totalInserted - 1:D3}";
                var orderedOk = snap.Count == Diag.RingCapacity
                    && snap[0].Area == expectedFirst
                    && snap[^1].Area == expectedLast
                    && snap[10].Area == $"Area-{totalInserted - Diag.RingCapacity + 10:D3}";

                Check("环形缓冲区 512 上限回绕且保持时间升序（保留最近 512 条）",
                    orderedOk,
                    $"count={snap.Count}, first={snap.FirstOrDefault().Area}, last={snap.LastOrDefault().Area}");
            }

            // ---- 2. Duplicate-burst rate-limiting / collapsing & window expiry ----
            {
                long fakeNowMs = 10_000;
                Diag.MonotonicMsProviderForTest = () => fakeNowMs;
                Diag.ClearRingForTest();

                for (var i = 0; i < 50; i++)
                {
                    fakeNowMs += 50; // total 2500ms < 5000ms window
                    Diag.RecordSwallowed("HotLoop", new IOException($"transient-{i}"), member: "PollTick");
                }

                var afterBurst = Diag.GetRingSnapshot();
                Check("热循环同源异常在 5s 窗口内折叠为单条并准确计数 (×50)",
                    afterBurst.Count == 1
                    && afterBurst[0].Area == "HotLoop"
                    && afterBurst[0].Member == "PollTick"
                    && afterBurst[0].ExceptionType == nameof(IOException)
                    && afterBurst[0].RepeatCount == 50,
                    $"count={afterBurst.Count}, repeats={afterBurst.FirstOrDefault().RepeatCount}");

                // Interleaved bursts within window
                for (var i = 0; i < 10; i++)
                {
                    fakeNowMs += 20;
                    Diag.RecordWarning("WarnA", "something slowed", member: "Check");
                    Diag.RecordWarning("WarnB", "fallback engaged", member: "Check");
                }

                var afterInterleaved = Diag.GetRingSnapshot();
                var warnA = afterInterleaved.FirstOrDefault(e => e.Area == "WarnA");
                var warnB = afterInterleaved.FirstOrDefault(e => e.Area == "WarnB");
                Check("交错突发与 RecordWarning 轻量告警各自折叠且互不干扰",
                    afterInterleaved.Count == 3
                    && warnA.ExceptionType == "Warning" && warnA.RepeatCount == 10
                    && warnB.ExceptionType == "Warning" && warnB.RepeatCount == 10,
                    $"count={afterInterleaved.Count}, warnA={warnA.RepeatCount}, warnB={warnB.RepeatCount}");

                // Expire burst window and record again -> must allocate a fresh slot
                fakeNowMs += Diag.BurstCollapseWindowMs + 500;
                Diag.RecordSwallowed("HotLoop", new IOException("after-window"), member: "PollTick");
                var afterExpiry = Diag.GetRingSnapshot();
                Check("超过折叠窗口后同源异常开启新条目（RepeatCount=1）",
                    afterExpiry.Count == 4 && afterExpiry[^1].Area == "HotLoop" && afterExpiry[^1].RepeatCount == 1,
                    $"count={afterExpiry.Count}, lastRep={afterExpiry.LastOrDefault().RepeatCount}");

                var reportWithRepeats = Diag.BuildDiagnosticReport(null, Path.Combine(tempDir, "missing-crash.log"));
                Check("诊断报告正确输出折叠计数 (×50)",
                    reportWithRepeats.Contains("(×50)", StringComparison.Ordinal)
                    && reportWithRepeats.Contains("[HotLoop/PollTick] IOException", StringComparison.Ordinal),
                    "missing (×50) marker in report");
            }

            // ---- 3. Privacy sanitization & diagnostic report zero-leak check ----
            {
                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var rawSensitive =
                    $"Profile={userProfile}\\AppData\\Local\\secret.txt | " +
                    @"Other=C:\Users\SecretAlice\Documents\private.docx | " +
                    "Slash=D:/Users/SecretBob/file.log | " +
                    "Email=alice.secret+tag@example.com | " +
                    "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdef1234567890 | " +
                    "api_key=sk_live_1234567890abcdefghij | password=Hunter2Secret!";

                var sanitized = Diag.SanitizeForDiagnostics(rawSensitive);
                var sanitizeOk =
                    !sanitized.Contains("SecretAlice", StringComparison.OrdinalIgnoreCase)
                    && !sanitized.Contains("SecretBob", StringComparison.OrdinalIgnoreCase)
                    && !sanitized.Contains("alice.secret", StringComparison.OrdinalIgnoreCase)
                    && !sanitized.Contains("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal)
                    && !sanitized.Contains("sk_live_1234567890abcdefghij", StringComparison.Ordinal)
                    && !sanitized.Contains("Hunter2Secret", StringComparison.Ordinal)
                    && (string.IsNullOrWhiteSpace(userProfile) || !sanitized.Contains(userProfile, StringComparison.OrdinalIgnoreCase))
                    && sanitized.Contains("~\\AppData\\Local\\secret.txt", StringComparison.Ordinal)
                    && sanitized.Contains("~\\Documents\\private.docx", StringComparison.Ordinal)
                    && sanitized.Contains("[redacted-email]", StringComparison.Ordinal);

                Check("SanitizeForDiagnostics 彻底脱敏用户主目录、邮箱、Authorization/Bearer/JWT/API Key/密码",
                    sanitizeOk,
                    $"sanitized={sanitized}");

                var compound = Diag.SanitizeForDiagnostics(
                    "Cookie: first=dummy; session=cookieCanary; theme=dark\n" +
                    """{"access_token":"jsonCanary","password":"two wordsCanary","ok":true}""" + "\n" +
                    "client_secret:\n  splitFieldCanary\n" +
                    "key=sk-proj-1234567890abcdefkeyCanary\n" +
                    "user=ann@example.test status=ready");
                Check("复合 Cookie、带引号的字段与多词口令脱敏，保留下一行和非敏感字段",
                    !compound.Contains("Canary", StringComparison.Ordinal)
                    && compound.Contains("status=ready", StringComparison.Ordinal)
                    && compound.Contains("\"ok\":true", StringComparison.Ordinal));

                // Full report with sensitive AppConfig fields + oversized >20 KB crash.log
                Diag.ClearRingForTest();
                Diag.RecordSwallowed(
                    "ProbeArea",
                    new InvalidOperationException(@"Failed opening C:\Users\LeakUser\notes.db for leak@example.org with token=mysecretvalue123"));

                var cfg = new AppConfig
                {
                    PersistencePathOverride = Path.Combine(tempDir, "test-config.json"),
                    Language = UiLanguage.Zh,
                    SurfaceTheme = SurfaceThemeMode.Auto,
                    ReducedMotion = true,
                    Latitude = 39.9042,
                    Longitude = 116.4074,
                    WeatherRegion = "SecretProvinceSecretCity",
                    TargetMonitorDeviceName = @"\\.\DISPLAY_SECRET_99",
                    AgyAccountAliases = new Dictionary<string, string>(StringComparer.Ordinal) { ["opaque-key-1"] = "BossAcct" },
                    AgyAccountKeySalt = "SUPER_SECRET_SALT_VALUE",
                    ClockChimeCustomTimes =
                    [
                        new CustomChimeEntry(13, 35, "Take secret meds"),
                    ],
                };
                cfg.SetTrackLyricOffsetMs("t:secret song|secret artist", 120);

                var tempCrashLog = Path.Combine(tempDir, "crash.log");
                var crashPrefix = "Authorization: Bearer " + new string('X', 20 * 1024) + "splitLineCanary";
                var crashTailPayload =
                    "\n=== Crash Entry ===\n" +
                    @"Exe=C:\Users\CrashUser\SecretDir\Shima.exe" + "\n" +
                    "Contact=crashuser@example.com\n" +
                    "Header=Bearer secret_token_xyz_99999999\n";
                File.WriteAllText(tempCrashLog, crashPrefix + crashTailPayload, new UTF8Encoding(false));

                var report = Diag.BuildDiagnosticReport(cfg, tempCrashLog);

                string[] forbiddenSubstrings =
                [
                    "splitLineCanary",
                    "Take secret meds",
                    "13:35",
                    "39.9042",
                    "116.4074",
                    "SecretProvinceSecretCity",
                    "BossAcct",
                    "SUPER_SECRET_SALT_VALUE",
                    "DISPLAY_SECRET_99",
                    "secret song",
                    "secret artist",
                    "LeakUser",
                    "leak@example.org",
                    "mysecretvalue123",
                    "CrashUser",
                    "crashuser@example.com",
                    "secret_token_xyz_99999999",
                ];

                var leaked = forbiddenSubstrings.Where(s => report.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();
                var hasExpectedSections =
                    report.Contains("=== Shima Diagnostic Report ===", StringComparison.Ordinal)
                    && report.Contains("[Environment]", StringComparison.Ordinal)
                    && report.Contains("ShimaVersion:", StringComparison.Ordinal)
                    && report.Contains("ReducedMotion:", StringComparison.Ordinal)
                    && report.Contains("Displays:", StringComparison.Ordinal)
                    && report.Contains("[Config]", StringComparison.Ordinal)
                    && report.Contains("CustomChimeCount=1", StringComparison.Ordinal)
                    && report.Contains("HasManualCoordinates=True", StringComparison.Ordinal)
                    && report.Contains("HasManualRegion=True", StringComparison.Ordinal)
                    && report.Contains("PerTrackOffsetsCount=1", StringComparison.Ordinal)
                    && report.Contains("[SwallowedExceptions]", StringComparison.Ordinal)
                    && report.Contains("~\\notes.db", StringComparison.Ordinal)
                    && report.Contains("[CrashLogTail]", StringComparison.Ordinal)
                    && report.Contains("truncated to last 16384 bytes", StringComparison.Ordinal)
                    && report.Contains("~\\SecretDir\\Shima.exe", StringComparison.Ordinal);

                Check("BuildDiagnosticReport 包含全部环境/脱敏配置/环形日志/16KB 截断崩溃尾且零隐私字段泄露",
                    leaked.Count == 0 && hasExpectedSections,
                    $"leaked=[{string.Join(", ", leaked)}], sectionsOk={hasExpectedSections}");
            }

            // ---- 4. SettingsSearchEngine ZH & EN discovery ----
            {
                static bool HitsDiag(IReadOnlyList<SettingsSearchHit> hits) =>
                    hits.Any(h => h.Entry.TargetName == "ExportDiagnosticsButton"
                        && h.Entry.TabIndex == 4
                        && h.Entry.DrawerName is null);

                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var zh1 = SettingsSearchEngine.Search("诊断", TestDate);
                var zh2 = SettingsSearchEngine.Search("日志", TestDate);
                var zh3 = SettingsSearchEngine.Search("导出诊断信息", TestDate);
                var zhPy = SettingsSearchEngine.Search("zd", TestDate);

                Loc.SetLanguage(UiLanguage.En, notify: false);
                var en1 = SettingsSearchEngine.Search("diagnostics", TestDate);
                var en2 = SettingsSearchEngine.Search("log", TestDate);
                var en3 = SettingsSearchEngine.Search("export", TestDate);
                var en4 = SettingsSearchEngine.Search("export diagnostics", TestDate);

                Check("SettingsSearchEngine 中文检索「诊断 / 日志 / 导出诊断信息 / zd」全部命中 ExportDiagnosticsButton",
                    HitsDiag(zh1) && HitsDiag(zh2) && HitsDiag(zh3) && HitsDiag(zhPy),
                    $"zh1={zh1.Count}, zh2={zh2.Count}, zh3={zh3.Count}, zhPy={zhPy.Count}");

                Check("SettingsSearchEngine 英文检索「diagnostics / log / export / export diagnostics」全部命中 ExportDiagnosticsButton",
                    HitsDiag(en1) && HitsDiag(en2) && HitsDiag(en3) && HitsDiag(en4),
                    $"en1={en1.Count}, en2={en2.Count}, en3={en3.Count}, en4={en4.Count}");
            }

            // ---- 5. STA SettingsWindow About UI & ExportDiagnosticsToPath ----
            {
                var (uiOk, uiDetail) = VerifySettingsExportUiInSta(tempDir);
                Check("STA SettingsWindow 关于页导出诊断信息按钮、双语切换、UTF-8 落盘与状态回执通过",
                    uiOk,
                    uiDetail);
            }
        }
        finally
        {
            Diag.MonotonicMsProviderForTest = prevClock;
            Diag.ClearRingForTest();
            Loc.SetLanguage(prevLang, notify: false);
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
            catch { /* temp cleanup best-effort */ }
        }

        Console.WriteLine($"结果：{passed} 通过，{failed} 失败");
        return failed == 0;
    }

    private static (bool Ok, string Detail) VerifySettingsExportUiInSta(string tempDir)
    {
        var ok = false;
        var detail = string.Empty;

        var sta = new Thread(() =>
        {
            SettingsWindow? win = null;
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
                    Language = UiLanguage.En,
                    PersistencePathOverride = Path.Combine(tempDir, "sta-config.json"),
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
                };

                Loc.SetLanguage(UiLanguage.En, notify: false);
                win = new SettingsWindow(bridge);
                win.SelectTabForTest(4);

                var enTextOk = string.Equals(
                    win.ExportDiagnosticsButton.Content as string,
                    Loc.Settings.ExportDiagnosticsButton,
                    StringComparison.Ordinal);

                Loc.SetLanguage(UiLanguage.Zh, notify: true);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                var zhTextOk = string.Equals(
                    win.ExportDiagnosticsButton.Content as string,
                    Loc.Settings.ExportDiagnosticsButton,
                    StringComparison.Ordinal);

                var outFile = Path.Combine(tempDir, "shima-diagnostics-test.txt");
                var exported = win.ExportDiagnosticsToPathForTest(outFile, out var err);
                var fileText = exported && File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : string.Empty;
                var feedbackVisible = win.DiagnosticsExportFeedbackText.Visibility == Visibility.Visible
                    && !string.IsNullOrWhiteSpace(win.DiagnosticsExportFeedbackText.Text);

                ok = enTextOk && zhTextOk && exported
                    && fileText.Contains("=== Shima Diagnostic Report ===", StringComparison.Ordinal)
                    && feedbackVisible;
                detail = $"enTextOk={enTextOk}, zhTextOk={zhTextOk}, exported={exported}, err={err}, feedbackVisible={feedbackVisible}";
            }
            catch (Exception ex)
            {
                ok = false;
                detail = $"{ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                try { win?.Close(); } catch { }
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.IsBackground = true;
        sta.Start();
        if (!sta.Join(TimeSpan.FromSeconds(20)))
            return (false, "STA UI 验证超时");
        return (ok, detail);
    }
}
