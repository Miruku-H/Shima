using System.Net.Http;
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

public sealed class ExpandedLyricsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(ExpandedLyricsTests), () => Run(), output);

    public static bool Run()
    {
        Exception? error = null;
        void RunOnSta()
        {
            try { Verify(); }
            catch (Exception ex) { error = ex; }
        }
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) RunOnSta();
        else
        {
            var thread = new Thread(RunOnSta);
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(30_000)) throw new TimeoutException("Expanded lyrics STA timeout");
        }
        if (error is not null) Console.WriteLine(error);
        return error is null;
    }

    private sealed class MatchHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var data = request.RequestUri!.AbsolutePath.Contains("search", StringComparison.Ordinal)
                ? """{"code":200,"result":{"songs":[{"id":321,"name":"Demo","ar":[{"name":"Studio"}],"dt":60000},{"id":321,"name":"Demo","dt":60000}]}}"""
                : """{"code":200,"lrc":{"lyric":"[00:01.00]Demo line"}}""";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(data) });
        }
    }

    private static void Verify()
    {
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Expanded lyrics: " + message);
            Console.WriteLine($"  ✓ {message}");
        }

        static TimeSpan S(double n) => TimeSpan.FromSeconds(n);
        LyricLine[] lines =
        [
            new(S(3), "流云写下第一行"),
            new(S(9), ""),
            new(S(9), "微光落在窗台上", "A little light upon the sill"),
            new(S(15), "海风吹过旧站台"),
            new(S(21), ""),
            new(S(38), "街角的花醒来了"),
        ];

        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["UiFont"] ??= new FontFamily("Microsoft YaHei UI, Segoe UI");
        app.Resources["IconFont"] ??= new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        var dir = Directory.CreateTempSubdirectory("shima-expanded-lyrics-");
        var clock = 100_000L;
        var provider = new MediaSessionProvider(new RecentMediaStore(dir.FullName), null, () => clock);
        var win = new IslandWindow();
        try
        {
            var duration = S(60);
            IslandActivity? emitted = null;
            provider.ActivityChanged += a => emitted = a;
            provider.SetSyntheticTrackForTest("TestPlayer.exe", "海边的信", "Shima Studio", trackDuration: duration);
            provider.TranslationMode = LyricTranslationMode.Both;
            provider.SetSyntheticLyricsForTest(lines);
            provider.PublishSyntheticStateForTest(PlaybackStatus.Paused, S(10), duration, DateTime.UtcNow);
            Check(emitted?.Lyric == lines[2].Text, "Synthetic media source published");
            var cover = new DrawingImage(new GeometryDrawing(
                new LinearGradientBrush(Color.FromRgb(0x23, 0x39, 0x72), Color.FromRgb(0xFF, 0xBC, 0x8C), 50),
                null, new RectangleGeometry(new Rect(0, 0, 88, 88))));
            var media = emitted! with { Artwork = cover, Progress = 1.0 / 6 };
            win.BindMedia(provider);
            win.ClockMsOverrideForTest = () => clock;
            var seekable = true;
            var pos = S(10);
            win.TimelineSnapshotOverrideForTest = () => new(pos, duration, seekable, true);
            TimeSpan? sought = null;
            win.SeekOverrideForTest = p => { sought = p; return Task.FromResult(true); };
            win.SetActivityForTest(media);
            win.ToggleExpanded();
            void Layout()
            {
                for (var i = 0; i < 140 && win.IsRenderHooked; i++)
                {
                    clock += 16;
                    win.StepRenderFrameForTest(0.016);
                }
                var w = 560;
                var h = Math.Max(240, win.CanvasHeight);
                win.IslandBody.Measure(new Size(w, h));
                win.IslandBody.Arrange(new Rect(0, 0, w, h));
                win.IslandBody.UpdateLayout();
            }
            Layout();
            Check(Math.Abs(win.TargetHeightForTest - 176) < 0.1
                && win.ProgressLyricTip.Visibility == Visibility.Collapsed,
                "Expanded music card keeps compact 176 DIP height without bottom lyrics strip");

            var shots = Environment.GetEnvironmentVariable("SHIMA_LYRIC_SHOT_DIR");
            void SaveShot(string filename)
            {
                if (string.IsNullOrEmpty(shots)) return;
                Directory.CreateDirectory(shots);
                var bitmap = new RenderTargetBitmap(1120, 480, 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(win.IslandBody);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(shots, filename));
                png.Save(file);
            }
            if (!string.IsNullOrEmpty(shots))
            {
                win.SetLightSurfaceForTest(false, immediate: true);
                Layout();
                SaveShot("expanded-compact-dark.png");
                win.SetLightSurfaceForTest(true, immediate: true);
                Layout();
                SaveShot("expanded-compact-light.png");
                win.SetLightSurfaceForTest(false, immediate: true);
            }

            win.SimulateProgressHoverForTest(true, true, 16.0 / 60);
            Layout();
            Check(win.ProgressLyricTip.Text == lines[3].Text
                && win.ProgressLyricTip.Visibility == Visibility.Visible
                && win.CurrentProgressTipText == "00:16"
                && Math.Abs(win.TargetHeightForTest - 176) < 0.1,
                "Hover preview displays lyric in progress tooltip without growing card height");

            if (!string.IsNullOrEmpty(shots))
            {
                win.SetLightSurfaceForTest(false, immediate: true);
                Layout();
                SaveShot("expanded-hover-tip-dark.png");
                win.SetLightSurfaceForTest(true, immediate: true);
                Layout();
                SaveShot("expanded-hover-tip-light.png");
                win.SetLightSurfaceForTest(false, immediate: true);
            }

            Check(win.SimulateProgressSeekDragForTest(4.0 / 60, false).GetAwaiter().GetResult()
                && win.ProgressLyricTip.Text == lines[0].Text && sought == null,
                "Drag previews lyric without premature seek");
            Check(win.SimulateProgressSeekDragForTest(4.0 / 60).GetAwaiter().GetResult()
                && sought == S(4),
                "Release commits the preview position");

            // Instrumental track clears progress lyric tooltip.
            win.SetActivityForTest(media with { IsInstrumental = true });
            Layout();
            Check(win.ProgressLyricTip.Text == "" && win.ProgressLyricTip.Visibility == Visibility.Collapsed,
                "Instrumental track clears progress lyric tooltip");

            // Switching to a track without lyrics leaves no stale progress lyric tooltip.
            win.SetActivityForTest(media);
            win.SimulateProgressHoverForTest(true, true, 16.0 / 60);
            Layout();
            Check(win.ProgressLyricTip.Text == lines[3].Text, "Hover tip restored on lyric track");
            provider.SetSyntheticTrackForTest("TestPlayer.exe", "New track");
            win.SetActivityForTest(media with { Title = "New track", Lyric = null });
            Layout();
            Check(win.ProgressLyricTip.Text == "" && win.ProgressLyricTip.Visibility == Visibility.Collapsed,
                "No lyrics leaves no stale progress lyric tooltip");

            using var handler = new MatchHandler();
            provider.SetLyricsServiceForTest(new LyricsService(handler));
            provider.SetSyntheticTrackForTest("TestPlayer.exe", "Demo", "Studio", isPlayingNow: true);
            var key = provider.GetCurrentTrackOffsetTarget()!.Value.TrackKey;
            var versions = provider.FindLyricVersionsAsync(key, default).GetAwaiter().GetResult();
            Check(versions.Length == 1 && versions[0].Label.Contains("1:00"), "Version choices with duration, deduplicated");
            Check(versions[0].Apply(default).GetAwaiter().GetResult()
                && provider.GetTrackLyricStateForTest().CachedLines?[0].Text == "Demo line", "Manual lyric version");
            var pending = provider.FindLyricVersionsAsync(key, default).GetAwaiter().GetResult();
            provider.SetSyntheticTrackForTest("TestPlayer.exe", "Changed", "Studio", isPlayingNow: true);
            Check(!pending[0].Apply(default).GetAwaiter().GetResult(), "Stale version cannot overwrite the next song");
            provider.SetLyricsEnabled(false);
            Check(provider.FindLyricVersionsAsync(key, default).GetAwaiter().GetResult().Length == 0, "No matching when disabled");
        }
        finally
        {
            win.Close();
            provider.Stop();
            dir.Delete(recursive: true);
        }
    }
}
