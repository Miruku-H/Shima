using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using Shima.Providers;
using Shima.Rendering;

namespace WeatherProbe;

internal static partial class ShowcaseShotsExporter
{
    private sealed record MotionFrameEntry(BitmapSource Frame, int DelayMs, string Phase);

    private sealed record MotionManifest(
        string Name,
        int Fps,
        int Width,
        int Height,
        int CropX,
        int CropY,
        int TopMinPx,
        int TopMaxPx,
        int FrameCount,
        int[] DelaysMs,
        string[] Phases);

    private sealed class MotionStubProvider(string id) : IIslandProvider
    {
        public string Id => id;
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    public static bool RunMotionCaptures(string outDir, string repoRoot, string? filter = null)
    {
        Directory.CreateDirectory(outDir);
        Console.WriteLine($"=== 录制 Shima 原生 WPF 展开/收起动画序列 -> {outDir} ===");

        AppConfig.BlockDefaultPathWritesForTests = true;
        var prevLang = Loc.Current;
        var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;

        return RunSta(() =>
        {
            MotionPreferences.ReducedMotionOverrideForTest = false;
            var dayArt = LoadCroppedArtwork(Path.Combine(repoRoot, "site", "shima-hero-day.jpg"), 0.27, 0.08, 0.46, 0.82);
            var nowMs = new DateTimeOffset(2026, 12, 17, 10, 42, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();

            bool Want(string key) =>
                string.IsNullOrWhiteSpace(filter)
                || filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(f => string.Equals(f, key, StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith(f, StringComparison.OrdinalIgnoreCase));

            try
            {
                if (Want("spring"))
                    CaptureMusicSpringSequence(outDir, dayArt);

                if (Want("energy"))
                    CaptureEnergySpringSequence(outDir);

                if (Want("rain"))
                    CaptureRainSpringSequence(outDir);

                foreach (var lang in new[] { UiLanguage.Zh, UiLanguage.En })
                {
                    var langCode = lang == UiLanguage.Zh ? "zh" : "en";
                    foreach (var light in new[] { false, true })
                    {
                        var tone = light ? "light" : "dark";
                        var key = $"codex-{langCode}-{tone}";
                        if (Want(key) || Want("codex"))
                            CaptureCodexSpringSequence(outDir, key, lang, light);
                    }
                }

                foreach (var light in new[] { false, true })
                {
                    var tone = light ? "light" : "dark";

                    var quotaKey = $"quota-{tone}";
                    if (Want(quotaKey) || Want("quota"))
                        CaptureAgyQuotaSwitchSequence(outDir, quotaKey, nowMs, light);

                    var dropKey = $"drop-{tone}";
                    if (Want(dropKey) || Want("drop"))
                        CaptureFileShelfSequence(outDir, dropKey, light);

                    var pasteKey = $"paste-{tone}";
                    if (Want(pasteKey) || Want("paste"))
                        CaptureClipboardShelfSequence(outDir, pasteKey, dayArt, light);

                    var toolsKey = $"tools-{tone}";
                    if (Want(toolsKey) || Want("tools"))
                        CaptureToolbarPopSequence(outDir, toolsKey, light);

                    var reportKey = $"report-{tone}";
                    if (Want(reportKey) || Want("report"))
                        CaptureContextReportSequence(outDir, reportKey, nowMs, light);

                    var privacyKey = $"privacy-{tone}";
                    if (Want(privacyKey) || Want("privacy"))
                        CapturePrivacySplitSequence(outDir, privacyKey, light);
                }

                Console.WriteLine("=== 全部原生 WPF 动画序列录制完成 ===");
                return true;
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                Loc.SetLanguage(prevLang, notify: false);
            }
        }, timeoutMs: 240_000);
    }

    // -------------------------------------------------------------------------
    // 1. Music Pill <-> Expanded Player (120 Hz raw frames: genuine expand + genuine collapse)
    // -------------------------------------------------------------------------
    private static void CaptureMusicSpringSequence(string outDir, BitmapSource dayArt)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        using var audioPulse = new AudioPulse();
        using var simulatedDevice = new AudioDeviceService(
            () => (false, null, null),
            new AudioOutputState(
                "demo-spk",
                "Speakers",
                IsAirPodsActive: false,
                CanSwitch: true,
                TargetId: "demo-ap",
                TargetName: "AirPods Pro",
                TargetIsAirPods: true,
                OutputLatencyMs: 0,
                LatencyProfileLabel: "Built-in Speakers",
                Transport: AudioTransportKind.WiredOrBuiltIn),
            volumeOverride: (_, _) => new MusicVolumeState(68, false));

        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            typeof(AudioPulse).GetProperty(nameof(AudioPulse.IsAvailable))!.SetValue(audioPulse, true);
            win.BindAudio(audioPulse);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.TimelineSnapshotOverrideForTest = () => new MediaTimelineSnapshot(
                Position: TimeSpan.FromSeconds(86),
                Duration: TimeSpan.FromSeconds(228),
                CanSeek: true,
                IsPlaying: true);

            var musicAct = MakeMediaActivity(
                "Cathedral of Light",
                "Miruku Ensemble",
                86.0 / 228.0,
                dayArt,
                Color.FromRgb(0x63, 0xA8, 0xF2));

            win.SetLightSurfaceForTest(false, immediate: true);
            win.SnapExpandedActivityForTest(musicAct);
            win.BindAudioDevice(simulatedDevice);
            WaitForVolumeReady(win);
            win.SimulateProgressHoverForTest(false, immediate: true);
            win.RefreshProgressForTest();
            FlushUi(DispatcherPriority.Render);

            // Collapse cleanly to settled compact pill before starting the expand/collapse recording
            win.ToggleExpanded();
            StepUntilSettled(win, 260, 1.0 / 120.0);
            ApplyAliveSpectrum(win, 0.0);
            FlushUi(DispatcherPriority.Render);

            const double captureH = 230.0;
            var frames = new List<MotionFrameEntry>(260);
            var root = (FrameworkElement)win.Content;

            // Compact hold
            win.DetachRenderClockForTest();
            frames.Add(new(CaptureRoot(root, 880, captureH), 1400, "compact_hold"));

            // Real WPF EXPAND (deterministic 120 Hz — zero wall-clock interference)
            win.ToggleExpanded();
            win.DetachRenderClockForTest();
            WaitForVolumeReady(win);
            win.DetachRenderClockForTest();
            const double dt = 1.0 / 120.0;
            var t = 0.0;
            for (var i = 0; i < 180 && win.HasMovingSpringsForTest; i++)
            {
                t += dt;
                win.StepRenderFrameForTest(dt);
                win.DetachRenderClockForTest();
                ApplyAliveSpectrum(win, t);
                win.RefreshProgressForTest();
                frames.Add(new(CaptureRoot(root, 880, captureH), 8, "expand"));
            }

            // Ensure settled expanded hold frame
            win.StepRenderFrameForTest(0.0);
            win.DetachRenderClockForTest();
            win.RefreshProgressForTest();
            frames.Add(new(CaptureRoot(root, 880, captureH), 2100, "expanded_hold"));

            // Real WPF COLLAPSE (deterministic 120 Hz — genuine collapse springs, NOT reversed expand!)
            win.ToggleExpanded();
            win.DetachRenderClockForTest();
            for (var i = 0; i < 180 && win.HasMovingSpringsForTest; i++)
            {
                t += dt;
                win.StepRenderFrameForTest(dt);
                win.DetachRenderClockForTest();
                ApplyAliveSpectrum(win, t);
                frames.Add(new(CaptureRoot(root, 880, captureH), 8, "collapse"));
            }

            win.StepRenderFrameForTest(0.0);
            win.DetachRenderClockForTest();
            ApplyAliveSpectrum(win, 0.0);
            frames.Add(new(CaptureRoot(root, 880, captureH), 8, "collapse_end"));

            SaveSequence(outDir, "spring", fps: 120, frames, symmetricCenter: true, padPx: 2);
        }
        finally
        {
            win.Close();
        }
    }

    private static void ApplyAliveSpectrum(IslandWindow win, double t)
    {
        float[] vals =
        [
            (float)(0.42 + 0.16 * Math.Sin(t * 6.2 + 0.0)),
            (float)(0.82 + 0.14 * Math.Sin(t * 5.4 + 1.1)),
            (float)(0.62 + 0.18 * Math.Sin(t * 7.1 + 2.2)),
            (float)(0.90 + 0.08 * Math.Sin(t * 4.8 + 3.0)),
            (float)(0.58 + 0.18 * Math.Sin(t * 6.6 + 4.1)),
            (float)(0.38 + 0.15 * Math.Sin(t * 5.9 + 5.0)),
        ];
        win.Spectrum.SetValues(vals);
    }

    // -------------------------------------------------------------------------
    // 2. Battery + Energy Saver (60 Hz: genuine WPF collapse + genuine WPF expand)
    // -------------------------------------------------------------------------
    private static void CaptureEnergySpringSequence(string outDir)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        using var powerSaverSvc = new PowerSaverService(new DemoPowerSaverBackend());
        using var powerProvider = new PowerProvider(null, powerSaverSvc);
        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.BindPower(powerProvider);
            win.BindPowerSaver(powerProvider);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.SetLightSurfaceForTest(false, immediate: true);
            win.SnapExpandedActivityForTest(MakeBatteryActivity());
            win.RefreshPowerSaverUiForTest();
            win.RefreshProgressForTest();
            FlushUi(DispatcherPriority.Render);

            const double captureH = 200.0;
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(140);

            // Start on settled expanded battery card
            frames.Add(new(CaptureRoot(root, 880, captureH), 2400, "expanded_hold"));

            // Real WPF COLLAPSE (step 120 Hz, sample 60 Hz)
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "collapse", onStep: () => win.RefreshProgressForTest());
            frames.Add(new(CaptureRoot(root, 880, captureH), 1600, "compact_hold"));

            // Real WPF EXPAND (step 120 Hz, sample 60 Hz)
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "expand", onStep: () => win.RefreshProgressForTest());

            SaveSequence(outDir, "energy", fps: 60, frames, symmetricCenter: true, padPx: 2);
        }
        finally
        {
            win.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 3. Weather Rain Forecast (60 Hz: genuine WPF collapse + expand, bright white bars!)
    // -------------------------------------------------------------------------
    private static void CaptureRainSpringSequence(string outDir)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.SetLightSurfaceForTest(false, immediate: true);
            win.SnapExpandedActivityForTest(MakeRainWeatherActivity());
            win.Chart.InvalidateVisual();
            FlushUi(DispatcherPriority.Render);

            const double captureH = 200.0;
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(140);

            frames.Add(new(CaptureRoot(root, 880, captureH), 2400, "expanded_hold"));

            // Real WPF COLLAPSE
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "collapse", onStep: () => win.Chart.InvalidateVisual());
            frames.Add(new(CaptureRoot(root, 880, captureH), 1600, "compact_hold"));

            // Real WPF EXPAND
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "expand", onStep: () => win.Chart.InvalidateVisual());

            SaveSequence(outDir, "rain", fps: 60, frames, symmetricCenter: true, padPx: 2);
        }
        finally
        {
            win.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 4. Codex Plugin Card <-> Compact Peek (60 Hz, ZH/EN x Dark/Light)
    // -------------------------------------------------------------------------
    private static void CaptureCodexSpringSequence(string outDir, string name, UiLanguage lang, bool light)
    {
        Loc.SetLanguage(lang, notify: false);
        var tempHostRoot = Directory.CreateTempSubdirectory("shima-motion-codex-");
        using var scheduler = new ActivityScheduler();
        var clock = new MotionStubProvider("clock");
        scheduler.Register(clock);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, tempHostRoot.FullName);
        var store = host.Store;
        var win = new IslandWindow();

        try
        {
            var baseNow = new DateTimeOffset(2026, 12, 23, 14, 12, 0,
                TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 23, 14, 12, 0))).ToUniversalTime();
            win.PluginClockOverrideForTest = () => baseNow;
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.BindScheduler(scheduler);
            win.AttachPlugins(host);
            win.Show();
            win.SetAgyRunningForTest(false);
            FlushUi(DispatcherPriority.Loaded);

            win.BindViews(AppConfig.DefaultToolbarOrder.Select(id => new IslandView(
                "X", id, id, () => null)).ToArray());

            var dualWindows = new[]
            {
                new CodexQuotaWindowData("primary", 300, null, 74, baseNow.AddHours(2).AddMinutes(18),
                    BurnRatePercentPerHour: 18, EstimatedDepletion: TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(15))),
                new CodexQuotaWindowData("secondary", 10080, null, 61, baseNow.AddDays(5).AddHours(13).AddMinutes(48)),
            };
            var obs = baseNow.AddMinutes(-2);
            var snap = new PluginSnapshot("codex-main", 10, obs, 900, "Codex", null, []);
            CodexQuotaData.Attach(snap, new CodexQuotaData([.. dualWindows], obs, null, false));
            store.Upsert(new PluginView(
                CodexPackage.Id,
                CodexMonitor.Name,
                CodexMonitor.Attribution,
                snap,
                PluginFreshness.Fresh,
                LastObservedAt: obs));
            store.SetRight(null);

            win.SetLightSurfaceForTest(light, immediate: true);
            win.ClickToolbarViewForTest("plugins");
            StepUntilSettled(win, 260, 1.0 / 120.0);

            // Expand into Codex card
            win.ToggleExpanded();
            StepUntilSettled(win, 260, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            var captureH = Math.Max(290.0, Math.Ceiling(win.Height));
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(140);

            // Hold expanded Codex card
            frames.Add(new(CaptureRoot(root, 880, captureH), 2100, "expanded_hold"));

            // Real WPF COLLAPSE (card -> compact Codex peek pill)
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "collapse");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1700, "compact_hold"));

            // Real WPF EXPAND (compact Codex peek pill -> card)
            win.ToggleExpanded();
            RecordSpringsAt60Hz(win, root, captureH, frames, "expand");

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: true, padPx: 2);
        }
        finally
        {
            win.Close();
            try { tempHostRoot.Delete(recursive: true); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // 5. AGY Quota Account Switch (60 Hz: real top-anchored (300,31) liquid resize + crossfade)
    // -------------------------------------------------------------------------
    private static void CaptureAgyQuotaSwitchSequence(string outDir, string name, long nowMs, bool light)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            var agySnap = MakeModernAgySnapshot(nowMs);
            win.SetLightSurfaceForTest(light, immediate: true);
            win.RenderAgyQuotaSnapshotForTest(agySnap, nowMs, resetSelectedAccount: true);
            StepUntilSettled(win, 240, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            var captureH = Math.Max(430.0, Math.Ceiling(win.Height));
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(140);

            // Hold Main account (Index 2)
            frames.Add(new(CaptureRoot(root, 880, captureH), 2000, "main_hold"));

            // Real WPF account switch to Alt (Index 1)
            if (!win.SelectAgyQuotaAccountAnimatedForTest(1, nowMs))
                throw new InvalidOperationException("Failed to switch AGY quota demo to Alt account (index 1).");
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_alt");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1800, "alt_hold"));

            // Real WPF account switch back to Main (Index 2)
            if (!win.SelectAgyQuotaAccountAnimatedForTest(2, nowMs))
                throw new InvalidOperationException("Failed to switch AGY quota demo back to Main account (index 2).");
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_main");

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: true, padPx: 0);
        }
        finally
        {
            win.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 6. File Shelf (60 Hz: real top-anchored (300,31) resize + _shelfSwap crossfade)
    // -------------------------------------------------------------------------
    private static void CaptureFileShelfSequence(string outDir, string name, bool light)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-motion-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        var win = new IslandWindow();
        ShelfStore? shelfStore = null;

        try
        {
            var sampleFilesDir = Path.Combine(tmpDir, "files");
            Directory.CreateDirectory(sampleFilesDir);
            var f1 = Path.Combine(sampleFilesDir, "Shima-Design-Notes.pdf");
            var f2 = Path.Combine(sampleFilesDir, "sunset-bay-mark.png");
            File.WriteAllBytes(f1, new byte[1_468_006]);
            File.WriteAllBytes(f2, new byte[253_952]);

            shelfStore = new ShelfStore(tmpDir);
            shelfStore.AddFiles([f1, f2], isTemporary: false);

            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.BindShelf(shelfStore);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.SetLightSurfaceForTest(light, immediate: true);
            win.OpenShelf(ShelfMode.Files);
            StepUntilSettled(win, 240, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            var captureH = Math.Max(220.0, Math.Ceiling(win.Height));
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(160);

            // 2 files hold
            frames.Add(new(CaptureRoot(root, 880, captureH), 1800, "two_files"));

            // Clear to 0 files (real WPF top-anchored shrink + crossfade)
            shelfStore.ClearAll();
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_empty");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1500, "empty"));

            // Add 1 file (real WPF crossfade)
            shelfStore.AddFiles([f1], isTemporary: false);
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_one");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1500, "one_file"));

            // Add 2nd file (real WPF top-anchored grow + crossfade)
            shelfStore.AddFiles([f2], isTemporary: false);
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_two");

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: true, padPx: 0);
        }
        finally
        {
            win.Close();
            shelfStore?.Dispose();
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // 7. Clipboard Shelf (60 Hz: real top-anchored (300,31) resize + _shelfSwap crossfade)
    // -------------------------------------------------------------------------
    private static void CaptureClipboardShelfSequence(string outDir, string name, BitmapSource dayArt, bool light)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var tmpDir = Path.Combine(Path.GetTempPath(), $"shima-motion-clip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        var win = new IslandWindow();
        ShelfStore? shelfStore = null;

        try
        {
            shelfStore = new ShelfStore(tmpDir);
            shelfStore.AddText("https://github.com/Miruku-H/Shima");
            shelfStore.AddImage(dayArt);

            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.BindShelf(shelfStore);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.SetLightSurfaceForTest(light, immediate: true);
            win.OpenShelf(ShelfMode.Clipboard);
            StepUntilSettled(win, 240, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            // Pre-ensure capture height fits 3 clipboard items cleanly without changing crop during sequence
            const double captureH = 260.0;
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(200);

            // 2 items (image + link)
            frames.Add(new(CaptureRoot(root, 880, captureH), 1800, "two_items"));

            // Add 3rd item (#D97757) -> real WPF top-anchored grow!
            shelfStore.AddText("#D97757");
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_three");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1700, "three_items"));

            // Remove top item (#D97757) -> back to 2 items (smooth upward shrink)
            shelfStore.Remove(shelfStore.Clipboard[0]);
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_two_mid");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1300, "two_items_mid"));

            // Remove image -> 1 item (link, smooth upward shrink)
            shelfStore.Remove(shelfStore.Clipboard[0]);
            RecordSpringsAt60Hz(win, root, captureH, frames, "to_one");
            frames.Add(new(CaptureRoot(root, 880, captureH), 1500, "one_item"));

            // Add image back -> 2 items (smooth downward grow back to exact frame 0)
            shelfStore.AddImage(dayArt);
            RecordSpringsAt60Hz(win, root, captureH, frames, "back_to_two");

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: true, padPx: 0);
        }
        finally
        {
            win.Close();
            shelfStore?.Dispose();
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // 8. Right-Click Toolbar (60 Hz: exact WPF BackEase 0.45 pop from beneath capsule)
    // -------------------------------------------------------------------------
    private static void CaptureToolbarPopSequence(string outDir, string name, bool light)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.BindViews(BuildSampleViews(win, MakeAgyPeekActivity(), MakeRainWeatherActivity(), MakeBatteryActivity()));
            win.SetLightSurfaceForTest(light, immediate: true);
            win.SetActivityForTest(MakeClockActivity("10:42", "Thu, Dec 17"), agyRunningOverride: false);
            StepUntilSettled(win, 240, 1.0 / 120.0);

            // Prepare toolbar geometry & layout cleanly via instant open
            win.SetToolbarOpenInstantForTest(true);
            StepUntilSettled(win, 120, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            var captureH = Math.Max(140.0, Math.Ceiling(win.Height));
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(90);

            var openScaleEase = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
            var openFadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var closeEase = new CubicEase { EasingMode = EasingMode.EaseIn };

            // Start open (matches reduced-motion static tools-*.png)
            win.Toolbar.Visibility = Visibility.Visible;
            win.Toolbar.Opacity = 1.0;
            win.ToolbarScale.ScaleX = 1.0;
            win.ToolbarScale.ScaleY = 1.0;
            FlushUi(DispatcherPriority.Render);
            frames.Add(new(CaptureRoot(root, 880, captureH), 1900, "open_hold"));

            // Real WPF CLOSE: Scale 1.0 -> 0.94 (150ms CubicEase EaseIn), Opacity 1 -> 0 (140ms CubicEase EaseIn)
            const double frameMs = 1000.0 / 60.0;
            for (var ms = frameMs; ms <= 150.0 + 0.1; ms += frameMs)
            {
                var ts = Math.Clamp(ms / 150.0, 0.0, 1.0);
                var to = Math.Clamp(ms / 140.0, 0.0, 1.0);
                var s = 1.0 - (0.06 * closeEase.Ease(ts));
                var op = 1.0 - closeEase.Ease(to);
                win.ToolbarScale.ScaleX = s;
                win.ToolbarScale.ScaleY = s;
                win.Toolbar.Opacity = op;
                FlushUi(DispatcherPriority.Render);
                frames.Add(new(CaptureRoot(root, 880, captureH), 17, "close"));
            }

            // Closed hold
            win.Toolbar.Visibility = Visibility.Collapsed;
            win.Toolbar.Opacity = 0.0;
            FlushUi(DispatcherPriority.Render);
            frames.Add(new(CaptureRoot(root, 880, captureH), 1500, "closed_hold"));

            // Real WPF OPEN: Scale 0.86 -> 1.0 (340ms BackEase Amplitude=0.45 EaseOut), Opacity 0 -> 1 (150ms CubicEase EaseOut)
            win.Toolbar.Visibility = Visibility.Visible;
            for (var ms = frameMs; ms <= 340.0 + 0.1; ms += frameMs)
            {
                var ts = Math.Clamp(ms / 340.0, 0.0, 1.0);
                var to = Math.Clamp(ms / 150.0, 0.0, 1.0);
                var s = 0.86 + (0.14 * openScaleEase.Ease(ts));
                var op = openFadeEase.Ease(to);
                win.ToolbarScale.ScaleX = s;
                win.ToolbarScale.ScaleY = s;
                win.Toolbar.Opacity = op;
                FlushUi(DispatcherPriority.Render);
                frames.Add(new(CaptureRoot(root, 880, captureH), 17, "open"));
            }

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: true, padPx: 2);
        }
        finally
        {
            win.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 9. AGY Tasks + Context Preview (60 Hz: stationary island/tasks, real BackEase 0.25 pop-out)
    // -------------------------------------------------------------------------
    private static void CaptureContextReportSequence(string outDir, string name, long nowMs, bool light)
    {
        var previous = Loc.Current;
        Loc.SetLanguage(light ? UiLanguage.En : UiLanguage.Zh, notify: false);
        var island = new IslandWindow();
        var preview = new AgyContextPreviewWindow();

        try
        {
            var activity = MakeAgyPeekActivity();
            AgyContextCategorySlice[] breakdown =
            [
                new(AgyContextCategoryKind.ChatMessages, false, 312_000),
                new(AgyContextCategoryKind.SystemPrompt, true, 32_000),
                new(AgyContextCategoryKind.Tools, true, 26_000),
                new(AgyContextCategoryKind.McpTools, true, 21_000),
                new(AgyContextCategoryKind.Rules, true, 16_000),
                new(AgyContextCategoryKind.Skills, true, 12_000),
                new(AgyContextCategoryKind.Subagents, true, 7_000),
                new(AgyContextCategoryKind.Plugins, true, 4_080),
            ];
            AgyRunningTaskInfo[] tasks =
            [
                new("demo-1", "Generating", TimeSpan.FromSeconds(65), activity.Title, new(220_000, 1_000_000, [], nowMs)),
                new("demo-2", "Tool", TimeSpan.FromSeconds(122), "Opus 5.5 · High",
                    new(breakdown.Sum(s => s.Tokens), 512_000, breakdown, nowMs, EstimatedTimeToFull: TimeSpan.FromMinutes(18)),
                    new(3, 1, 1, 0, 0, 5, 10)),
                new("demo-3", "Thinking", TimeSpan.FromSeconds(78), "G4 Hydrogen · High", new(410_000, 1_000_000, [], nowMs)),
            ];

            island.Show();
            island.SetDotMode(false);
            island.SetLightSurfaceForTest(light, immediate: true);
            island.SetActivityForTest(activity, agyRunningOverride: true);
            StepUntilSettled(island, 240, 1.0 / 120.0);
            island.SetAgyTasksPopoverOpenForTest(true, tasks);
            StepUntilSettled(island, 240, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            var root = (FrameworkElement)island.Content;
            var mainBmp = CaptureRoot(root, island.Width, island.Height);

            Rect Bounds(UIElement e) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
            preview.ShowForRow(tasks[1], Bounds(island.AgyTasksPopover), Bounds(island.AgyTasksPopoverRows.Children[1]),
                new Rect(0, 0, 1920, 1080), light, IslandWindow.ResolveUiFont(), animate: false);
            FlushUi(DispatcherPriority.Loaded);
            FlushUi(DispatcherPriority.Render);
            var panelElem = (FrameworkElement)preview.Content;
            var panelBmp = CaptureElementBitmap(panelElem, preview.ActualWidth, preview.ActualHeight);

            var compW = Math.Ceiling(Math.Max(mainBmp.Width, preview.Left + panelBmp.Width) + 12.0);
            var compH = Math.Ceiling(Math.Max(mainBmp.Height, preview.Top + panelBmp.Height) + 12.0);

            BitmapSource Compose(double opacity, double shiftX, double scale)
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawImage(mainBmp, new Rect(0, 0, mainBmp.Width, mainBmp.Height));
                    if (opacity > 0.002)
                    {
                        dc.PushOpacity(opacity);
                        var tg = new TransformGroup();
                        tg.Children.Add(new ScaleTransform(scale, scale, 0.0, panelBmp.Height * 0.5));
                        tg.Children.Add(new TranslateTransform(preview.Left + shiftX, preview.Top));
                        dc.PushTransform(tg);
                        dc.DrawImage(panelBmp, new Rect(0, 0, panelBmp.Width, panelBmp.Height));
                        dc.Pop();
                        dc.Pop();
                    }
                }
                var rtb = new RenderTargetBitmap(
                    (int)Math.Ceiling(compW * Scale),
                    (int)Math.Ceiling(compH * Scale),
                    96.0 * Scale,
                    96.0 * Scale,
                    PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }

            var openScaleEase = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut };
            var openFadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var closeEase = new CubicEase { EasingMode = EasingMode.EaseIn };
            const double frameMs = 1000.0 / 60.0;

            var frames = new List<MotionFrameEntry>(60);

            // Start open (matches reduced-motion static report-dark.png / context-light.png)
            frames.Add(new(Compose(1.0, 0.0, 1.0), 2100, "open_hold"));

            // Real WPF HidePreview (130ms CubicEase EaseIn: shift 0->-5, scale 1.0->0.96, opacity 1->0)
            for (var ms = frameMs; ms <= 130.0 + 0.1; ms += frameMs)
            {
                var p = closeEase.Ease(Math.Clamp(ms / 130.0, 0.0, 1.0));
                frames.Add(new(Compose(1.0 - p, -5.0 * p, 1.0 - (0.04 * p)), 17, "close"));
            }

            // Closed hold (island + tasks popover stay rock-solid stationary!)
            frames.Add(new(Compose(0.0, -6.0, 0.96), 1500, "closed_hold"));

            // Real WPF ShowForRow (220ms BackEase 0.25 shift -6->0 & scale 0.96->1.0, 160ms CubicEase opacity 0->1)
            for (var ms = frameMs; ms <= 220.0 + 0.1; ms += frameMs)
            {
                var ps = openScaleEase.Ease(Math.Clamp(ms / 220.0, 0.0, 1.0));
                var po = openFadeEase.Ease(Math.Clamp(ms / 160.0, 0.0, 1.0));
                frames.Add(new(Compose(po, -6.0 * (1.0 - ps), 0.96 + (0.04 * ps)), 17, "open"));
            }

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: false, padPx: 0);
        }
        finally
        {
            preview.ForceDisposeClose();
            island.Close();
            Loc.SetLanguage(previous, notify: false);
        }
    }

    // -------------------------------------------------------------------------
    // 10. Privacy 3-Dot Right Split Bubble (60 Hz: genuine WPF _splitWidth spring!)
    // -------------------------------------------------------------------------
    private static void CapturePrivacySplitSequence(string outDir, string name, bool light)
    {
        Loc.SetLanguage(UiLanguage.En, notify: false);
        var win = new IslandWindow();
        try
        {
            win.SetSurfaceThemeMode(SurfaceThemeMode.Auto);
            win.SetDotMode(false);
            win.Show();
            FlushUi(DispatcherPriority.Loaded);

            win.SetLightSurfaceForTest(light, immediate: true);
            win.SetActivityForTest(MakeClockActivity("10:42", "Thu, Dec 17"), agyRunningOverride: false);
            StepUntilSettled(win, 240, 1.0 / 120.0);

            var states = new[]
            {
                new PrivacyStatus(CameraActive: true, MicrophoneActive: true, LocationActive: true),
                new PrivacyStatus(CameraActive: true, MicrophoneActive: false, LocationActive: false),
                new PrivacyStatus(CameraActive: true, MicrophoneActive: true, LocationActive: false),
                new PrivacyStatus(CameraActive: false, MicrophoneActive: false, LocationActive: true),
                new PrivacyStatus(CameraActive: true, MicrophoneActive: true, LocationActive: true),
            };

            win.SetPrivacyDemoOverride(states[0]);
            StepUntilSettled(win, 240, 1.0 / 120.0);
            FlushUi(DispatcherPriority.Render);

            const double captureH = 72.0;
            var root = (FrameworkElement)win.Content;
            var frames = new List<MotionFrameEntry>(160);

            frames.Add(new(CaptureRoot(root, 880, captureH), 1800, "all3"));

            for (var s = 1; s < states.Length; s++)
            {
                win.SetPrivacyDemoOverride(states[s]);
                RecordSpringsAt60Hz(win, root, captureH, frames, $"to_state_{s}");
                if (s < states.Length - 1)
                    frames.Add(new(CaptureRoot(root, 880, captureH), 1600, $"state_{s}_hold"));
            }

            SaveSequence(outDir, name, fps: 60, frames, symmetricCenter: false, padPx: 0);
        }
        finally
        {
            win.Close();
        }
    }

    // -------------------------------------------------------------------------
    // Shared Real-WPF Frame Stepping & Union-Crop Writer
    // -------------------------------------------------------------------------
    private static void RecordSpringsAt60Hz(
        IslandWindow win,
        FrameworkElement root,
        double captureH,
        List<MotionFrameEntry> frames,
        string phase,
        Action? onStep = null)
    {
        const double dt120 = 1.0 / 120.0;
        win.DetachRenderClockForTest();
        for (var i = 0; i < 120 && win.HasMovingSpringsForTest; i++)
        {
            win.StepRenderFrameForTest(dt120);
            if (win.HasMovingSpringsForTest)
                win.StepRenderFrameForTest(dt120);
            win.DetachRenderClockForTest();
            onStep?.Invoke();
            frames.Add(new(CaptureRoot(root, 880, captureH), 17, phase));
        }

        win.StepRenderFrameForTest(0.0);
        win.DetachRenderClockForTest();
        onStep?.Invoke();
    }

    private static BitmapSource CaptureRoot(FrameworkElement root, double widthDip, double heightDip)
    {
        root.UpdateLayout();
        var pxW = Math.Max(1, (int)Math.Ceiling(widthDip * Scale));
        var pxH = Math.Max(1, (int)Math.Ceiling(heightDip * Scale));
        var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * Scale, 96.0 * Scale, PixelFormats.Pbgra32);
        rtb.Render(root);
        rtb.Freeze();
        return rtb;
    }

    private static void SaveSequence(
        string rootOutDir,
        string name,
        int fps,
        List<MotionFrameEntry> frames,
        bool symmetricCenter,
        int padPx)
    {
        if (frames.Count == 0)
            throw new InvalidOperationException($"Sequence '{name}' produced 0 frames.");

        var seqDir = Path.Combine(rootOutDir, name);
        if (Directory.Exists(seqDir))
            Directory.Delete(seqDir, recursive: true);
        Directory.CreateDirectory(seqDir);

        var srcW = frames[0].Frame.PixelWidth;
        var srcH = frames[0].Frame.PixelHeight;
        int unionMinX = srcW, unionMinY = srcH, unionMaxX = -1, unionMaxY = -1;
        int topMin = srcH, topMax = -1;

        var stride = srcW * 4;
        var pixels = new byte[stride * srcH];

        foreach (var entry in frames)
        {
            var f = entry.Frame;
            if (f.PixelWidth != srcW || f.PixelHeight != srcH)
                throw new InvalidOperationException($"Sequence '{name}' had inconsistent frame size.");
            f.CopyPixels(pixels, stride, 0);

            int fMinY = srcH;
            for (var y = 0; y < srcH; y++)
            {
                var row = y * stride;
                for (var x = 0; x < srcW; x++)
                {
                    if (pixels[row + (x * 4) + 3] > 6)
                    {
                        if (x < unionMinX) unionMinX = x;
                        if (x > unionMaxX) unionMaxX = x;
                        if (y < unionMinY) unionMinY = y;
                        if (y > unionMaxY) unionMaxY = y;
                        if (y < fMinY) fMinY = y;
                    }
                }
            }

            if (fMinY < srcH)
            {
                if (fMinY < topMin) topMin = fMinY;
                if (fMinY > topMax) topMax = fMinY;
            }
        }

        if (unionMaxX < unionMinX || unionMaxY < unionMinY)
            throw new InvalidOperationException($"Sequence '{name}' frames were completely transparent.");

        int cropX, cropW;
        if (symmetricCenter)
        {
            var cx = srcW / 2;
            var half = Math.Max(cx - unionMinX, unionMaxX - cx + 1) + padPx;
            cropX = Math.Max(0, cx - half);
            cropW = Math.Min(srcW - cropX, half * 2);
        }
        else
        {
            cropX = Math.Max(0, unionMinX - padPx);
            var right = Math.Min(srcW - 1, unionMaxX + padPx);
            cropW = right - cropX + 1;
        }

        var cropY = Math.Max(0, unionMinY - padPx);
        var bottom = Math.Min(srcH - 1, unionMaxY + padPx);
        var cropH = bottom - cropY + 1;

        // Ensure even dimensions for WebM (VP9 yuva420p requires even width & height)
        if ((cropW & 1) == 1 && cropX + cropW < srcW) cropW++;
        if ((cropH & 1) == 1 && cropY + cropH < srcH) cropH++;

        var cropRect = new Int32Rect(cropX, cropY, cropW, cropH);
        var delays = new int[frames.Count];
        var phases = new string[frames.Count];

        for (var i = 0; i < frames.Count; i++)
        {
            var cropped = new CroppedBitmap(frames[i].Frame, cropRect);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(cropped));
            using (var fs = File.Create(Path.Combine(seqDir, $"f{i:D4}.png")))
                enc.Save(fs);
            delays[i] = frames[i].DelayMs;
            phases[i] = frames[i].Phase;
        }

        var manifest = new MotionManifest(
            Name: name,
            Fps: fps,
            Width: cropW,
            Height: cropH,
            CropX: cropX,
            CropY: cropY,
            TopMinPx: topMin,
            TopMaxPx: topMax,
            FrameCount: frames.Count,
            DelaysMs: delays,
            Phases: phases);

        File.WriteAllText(
            Path.Combine(seqDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "  [OK] {0,-18} {1,3}f @ {2,3}Hz  {3}x{4}  topY=[{5}..{6}] (drift={7}px)",
            name, frames.Count, fps, cropW, cropH, topMin, topMax, topMax - topMin));
    }
}
