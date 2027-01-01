using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Tests;

public sealed class EdgeHideTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(EdgeHideTests), () => Run(), output);

    internal static bool Run()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Verify(); }
            catch (Exception e) { error = e; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(30000)) throw new TimeoutException("EdgeHideTests STA");
        if (error is not null) Console.WriteLine(error);
        return error is null;
    }

    private static void Verify()
    {
        static void Check(bool ok, string item)
        {
            if (!ok) throw new InvalidOperationException(item);
        }
        var cfg = new AppConfig();
        Check(!cfg.EdgeHideEnabled && cfg.EdgeHideDelaySeconds == 5, "opt-in");
        cfg.EdgeHideDelaySeconds = 0;
        cfg.Normalize();
        Check(cfg.EdgeHideDelaySeconds == 5, "unsafe delay");
        if (System.Windows.Application.Current is null)
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
            app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        }
        var win = new IslandWindow();
        var clock = new IslandActivity { Id = "clock", ProviderId = "clock", Title = "10:42", WantsMainSlot = true };
        void Settle()
        {
            for (int i = 0; i < 180; i++) win.StepRenderFrameForTest(0.016);
        }
        try
        {
            win.SetActivityForTest(clock, false);
            Check(!win.EdgeTimerActive, "default timer");
            win.SetEdgeHide(true, 3);
            Check(win.EdgeTimerActive, "idle timer");
            win.ShowWhatsNewPromptPill("2.1.0");
            win.DockAfterIdle();
            Check(!win.IsEdgeDocked && !win.EdgeTimerActive, "upgrade prompt keeps its full minute");
            win.DismissWhatsNewPromptForTest();
            Check(win.EdgeTimerActive, "idle timer resumes after dismissing the upgrade prompt");
            win.DockAfterIdle();
            Settle();
            Check(win.IsEdgeDocked && !win.EdgeTimerActive && win.CurrentVisualState == IslandVisualState.Dot
                && win.TargetWidthForTest == 56 && win.IsHoverZoneHitTestVisible
                && win.CurrentHoverZoneSizeForTest.Height == 4 && Math.Abs(win.LayoutShift.Y + (win.IslandBody.Height - 4) / 2 + 6) < .1,
                "top-edge geometry");
                if (Environment.GetEnvironmentVariable("SHIMA_EDGE_SHOTS") is { Length: > 0 } shots)
                {
                    Directory.CreateDirectory(shots);
                    var root = (FrameworkElement)win.Content;
                    foreach (var light in new[] { false, true })
                    {
                        win.SetLightSurfaceForTest(light);
                        Settle();
                        root.Measure(new Size(880, 168));
                        root.Arrange(new Rect(0, 0, 880, 168));
                        root.UpdateLayout();
                        var bitmap = new RenderTargetBitmap(1760, 336, 192, 192, PixelFormats.Pbgra32);
                        bitmap.Render(root);
                        var pixels = new byte[4 * 10];
                        bitmap.CopyPixels(new Int32Rect(880, 0, 1, 10), pixels, 4, 0);
                        Check(pixels[3] > 200 && pixels[7 * 4 + 3] > 200 && pixels[9 * 4 + 3] < 3, "handle occupies top four DIPs");
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(shots, light ? "edge-light.png" : "edge-dark.png"));
                        png.Save(file);
                    }
                }
            win.SimulatePointerEnterForTest(true);
            Check(win.EdgeRevealPending && win.IsEdgeDocked, "no instant hover");
            win.SimulatePointerLeaveForTest(true);
            Check(win.IsEdgeDocked && !win.EdgeRevealPending, "cancel hover");
            win.SimulatePointerEnterForTest(true);
            win.RevealFromEdge();
            Check(!win.IsEdgeDocked && win.CurrentVisualState == IslandVisualState.Pill, "wake");
            win.SimulatePointerLeaveForTest(true);
            win.DockAfterIdle();
            win.SimulateHoverZoneLeftClickForTest();
            Check(!win.IsEdgeDocked && win.CurrentVisualState == IslandVisualState.Expanded, "click");
            win.Collapse();
            win.DockAfterIdle();
            Check(win.IsEdgeDocked, "redock");
            win.SetActivityForTest(new IslandActivity { Id = "media:demo", ProviderId = "media", Title = "Demo",
                IsPlaying = true, WantsMainSlot = true }, false);
            Check(!win.IsEdgeDocked && !win.EdgeTimerActive, "music wakes");
            var web = new IslandActivity { Id = "media:web", ProviderId = "media", Title = "Video",
                SourceAppId = "chrome.exe", IsPlaying = true, WantsMainSlot = true };
            win.SetActivityForTest(web, false);
            Check(!win.EdgeTimerActive, "browser playback stays by default");
            win.SetEdgeHide(true, 3, hideBrowser: true);
            win.DockAfterIdle();
            Check(win.IsEdgeDocked, "browser playback exception");
            win.SetEdgeHide(true, 3);
            Check(!win.IsEdgeDocked, "browser exception reversible");
            win.SetActivityForTest(clock, false);
            win.DockAfterIdle();
            win.TriggerDownloadCompletedForTest("demo", "demo", () => { });
            Check(!win.IsEdgeDocked && !win.EdgeTimerActive, "notice wakes");
            win.SetDotMode(true);
            Check(win.CurrentVisualState == IslandVisualState.Dot && win.TargetWidthForTest == 68, "classic dot unchanged");
            win.SetManuallyHidden(true);
            Check(!win.EdgeTimerActive && !win.IsEdgeDocked, "manual hide");
        }
        finally { win.Close(); }

        // A pinned clock does not receive a new winning activity when the background
        // player changes. The browser exception still needs to follow that source.
        var folder = Directory.CreateTempSubdirectory("shima-edge-media-");
        var pinned = new IslandWindow();
        using var scheduler = new ActivityScheduler();
        var provider = new MediaSessionProvider(new RecentMediaStore(folder.FullName));
        try
        {
            scheduler.Register(provider);
            scheduler.Pin("clock", clock);
            pinned.BindScheduler(scheduler);
            pinned.SetActivityForTest(clock, false);
            pinned.BindMedia(provider);
            pinned.SetMediaPulseEnabled(false);
            pinned.SetEdgeHide(true, 3, hideBrowser: true);
            void Play(string source)
            {
                provider.SetSyntheticTrackForTest(source, "Sample", isPlayingNow: true);
                provider.PublishSyntheticStateForTest(PlaybackStatus.Playing);
                pinned.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Check(scheduler.CurrentOf("media") is { IsPlaying: true, AccentColor: null } media
                    && media.SourceAppId == source && scheduler.Peek()?.ProviderId == "clock", "pinned media setup");
            }
            Play("chrome.exe");
            pinned.DockAfterIdle();
            Check(pinned.IsEdgeDocked, "background browser can dock");
            Play("demo-player.exe");
            Check(!pinned.IsEdgeDocked && !pinned.EdgeTimerActive, "background native player wakes pinned clock");
            Play("chrome.exe");
            Check(pinned.EdgeTimerActive, "returning to the browser rearms pinned clock idle timer");
        }
        finally
        {
            pinned.Close();
            scheduler.StopAll();
            // Stop closes the queue to new writes but accepted history updates may still own a temp file.
            provider.FlushRecentWritesForTestAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            folder.Delete(recursive: true);
        }
    }
}
