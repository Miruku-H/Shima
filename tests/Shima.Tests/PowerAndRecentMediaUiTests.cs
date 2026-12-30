using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Interop;
using Shima.Providers;
using Xunit;

namespace Shima.Tests;

/// <summary>
/// STA WPF UI integration tests for Battery Energy Saver toggle, idle dock Music tab,
/// Recently Played card interactions, and seamless live-playback takeover with 0% idle CPU.
/// Migrated from WeatherProbe.Program.RunPowerAndRecentMediaUiTests.
/// </summary>
public sealed class PowerAndRecentMediaUiTests
{
    [Fact]
    public void PowerSaverCard_AndRecentMediaDockIntegration_WorkCleanly()
    {
        using var _ = new ShimaTestHarness.ConfigGuardScope(nameof(PowerSaverCard_AndRecentMediaDockIntegration_WorkCleanly));

        ShimaTestHarness.RunSta(() =>
        {
            var tmpArtDir = Path.Combine(Path.GetTempPath(), "shima-uishots-" + Guid.NewGuid().ToString("N"));
            try
            {
                ShimaTestHarness.EnsureWpfApplication();
                Loc.SetLanguage(UiLanguage.En, notify: false);

                var rawPower = new NativeMethods.SYSTEM_POWER_STATUS
                {
                    ACLineStatus = 1,
                    BatteryFlag = 8,
                    BatteryLifePercent = 96,
                    BatteryLifeTime = -1,
                };

                var fakeSaverBackend = new FakePowerSaverBackend();
                using var saverSvc = new PowerSaverService(fakeSaverBackend, delayWait: _ => true);
                using var power = new PowerProvider(
                    airPods: null,
                    powerStatusReader: () => (true, rawPower),
                    pollInterval: TimeSpan.FromHours(1),
                    powerSaver: saverSvc);
                power.StartAsync().GetAwaiter().GetResult();

                using var scheduler = new ActivityScheduler();
                var clock = new ClockProvider();
                scheduler.Register(clock);
                scheduler.Register(power);
                clock.StartAsync().GetAwaiter().GetResult();

                var win = new IslandWindow();
                try
                {
                    win.BindScheduler(scheduler);
                    win.BindPower(power);
                    win.BindPowerSaver(power);

                    var weatherDemo = new IslandActivity
                    {
                        Id = "weather:peek",
                        ProviderId = "weather",
                        Priority = ActivityPriority.High,
                        Glyph = "\uE753",
                        Title = "17° Partly cloudy",
                        Subtitle = "Feels 16° · no rain",
                        Chart = [0.92, 0.65, 0.50, 0.68, 0.78, 0.90, 0.78, 0.65, 0.24, 0.08, 0.08, 0.50],
                        ChartCaption = null,
                        WantsMainSlot = true,
                    };

                    var views = new List<IslandView>
                    {
                        new("\uE8D6", "Now playing", "media", () => null),
                        new("\uE753", "Rain", "weather", () => weatherDemo),
                        new("\uE823", "Clock", clock.Id, () => null),
                        new("\uE83E", "Battery", power.Id, power.BuildPeek),
                        new("\uE9D9", "AGY Quota", AgyQuotaProvider.ProviderKey, () => null),
                        new("\uE8C8", "Clipboard", "shelf:clipboard", () => null, () => win.OpenShelf(ShelfMode.Clipboard)),
                        new("\uE8B7", "Files", "shelf:files", () => null, () => win.OpenShelf(ShelfMode.Files)),
                    };
                    win.BindViews(views);
                    ShimaTestHarness.FlushUi(DispatcherPriority.Background);

                    // 1) Battery OFF with no audio controls
                    var batteryOff = power.BuildPeek()! with
                    {
                        Subtitle = "Charging · User AirPods: L 100%  R 100%",
                    };
                    win.SnapExpandedActivityForTest(batteryOff);
                    win.RefreshPowerSaverUiForTest();

                    Assert.Equal(Visibility.Visible, win.PowerSaverButton.Visibility);
                    Assert.Equal(34.0, win.PowerSaverButton.Width);
                    Assert.Equal(34.0, win.PowerSaverButton.Height);
                    Assert.Same(win.PowerSaverGlyph, win.PowerSaverButton.Child);
                    Assert.Equal(Loc.Island.PowerSaverTooltipOff, win.PowerSaverButton.ToolTip);
                    Assert.Equal(0, win.PowerSaverButton.Margin.Left);
                    Assert.Equal(Visibility.Collapsed, win.AudioOutputButton.Visibility);
                    var pfOff = Assert.IsType<SolidColorBrush>(win.ProgressFill.Background);
                    Assert.Equal(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), pfOff.Color);

                    // 2) Toggle Energy Saver ON
                    Assert.True(power.ToggleEnergySaver());
                    ShimaTestHarness.FlushUi(DispatcherPriority.Background);
                    var batteryOn = power.BuildPeek()! with
                    {
                        Subtitle = "Charging · Energy Saver · User AirPods: L 100%  R 100%",
                    };
                    win.SnapExpandedActivityForTest(batteryOn);
                    win.RefreshPowerSaverUiForTest();

                    Assert.True(power.IsEnergySaverOn);
                    Assert.Equal(Visibility.Visible, win.PowerSaverButton.Visibility);
                    Assert.Equal(Loc.Island.PowerSaverTooltipOn, win.PowerSaverButton.ToolTip);
                    var gOn = Assert.IsType<SolidColorBrush>(win.PowerSaverGlyph.Foreground);
                    Assert.Equal(Color.FromRgb(0x34, 0xC7, 0x59), gOn.Color);
                    var pfOn = Assert.IsType<SolidColorBrush>(win.ProgressFill.Background);
                    Assert.Equal(Color.FromRgb(0xF5, 0xB8, 0x2E), pfOn.Color);

                    // 3) No AirPods sibling -> PowerSaverButton aligns flush left
                    win.TransportPanel.Visibility = Visibility.Collapsed;
                    win.RefreshPowerSaverUiForTest();
                    Assert.Equal(Visibility.Visible, win.PowerSaverButton.Visibility);
                    Assert.Equal(0, win.PowerSaverButton.Margin.Left);

                    // 4) Switching to Weather restores default white ProgressFill & hides PowerSaverButton
                    win.SnapExpandedActivityForTest(weatherDemo);
                    Assert.Equal(Visibility.Collapsed, win.PowerSaverButton.Visibility);
                    var pfW = Assert.IsType<SolidColorBrush>(win.ProgressFill.Background);
                    Assert.Equal(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), pfW.Color);

                    // 5) Idle dock music tab remains clickable
                    win.SetPeekForTest(views[1]);
                    ShimaTestHarness.FlushUi(DispatcherPriority.Background);
                    win.SnapExpandedActivityForTest(weatherDemo);
                    win.SetToolbarOpenInstantForTest(true);
                    Assert.Null(scheduler.CurrentOf("media"));
                    Assert.True(win.IsToolbarViewUsableForTest("media"));

                    // 6) Clicking Music tab opens Recently Played card
                    Directory.CreateDirectory(tmpArtDir);
                    var art1 = WriteSyntheticCoverPng(Path.Combine(tmpArtDir, "cover1.png"), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x8B, 0x5C, 0xF6));
                    var art2 = WriteSyntheticCoverPng(Path.Combine(tmpArtDir, "cover2.png"), Color.FromRgb(0xEC, 0x48, 0x99), Color.FromRgb(0xF9, 0x73, 0x16));
                    var fixedNow = new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.FromHours(8));
                    var sampleTracks = new List<RecentMediaItem>
                    {
                        new()
                        {
                            Title = "晴天",
                            Artist = "周杰伦",
                            Album = "叶惠美",
                            SourceAppId = "cloudmusic.exe",
                            SourceAppDisplayName = "NetEase Music",
                            PlayedAtUtc = fixedNow.AddMinutes(-5).ToUniversalTime(),
                            ArtworkPath = art1,
                            AccentColorHex = "#60A5FA",
                        },
                        new()
                        {
                            Title = "Spring Day",
                            Artist = "BTS",
                            Album = "You Never Walk Alone",
                            SourceAppId = "Spotify.exe",
                            SourceAppDisplayName = "Spotify",
                            PlayedAtUtc = fixedNow.AddMinutes(-38).ToUniversalTime(),
                            ArtworkPath = art2,
                            AccentColorHex = "#F472B6",
                        },
                        new()
                        {
                            Title = "夜に駆ける",
                            Artist = "YOASOBI",
                            Album = "THE BOOK",
                            SourceAppId = "cloudmusic.exe",
                            SourceAppDisplayName = "NetEase Music",
                            PlayedAtUtc = fixedNow.AddHours(-2).ToUniversalTime(),
                            ArtworkPath = null,
                            AccentColorHex = "#F59E0B",
                        },
                        new()
                        {
                            Title = "Bohemian Rhapsody",
                            Artist = "Queen",
                            Album = "A Night at the Opera",
                            SourceAppId = "MSEdge",
                            SourceAppDisplayName = "Edge",
                            PlayedAtUtc = fixedNow.AddDays(-1).ToUniversalTime(),
                            ArtworkPath = null,
                            AccentColorHex = null,
                        },
                        new()
                        {
                            Title = "Should Be Trimmed Past 4",
                            Artist = "Extra",
                            PlayedAtUtc = fixedNow.AddDays(-2).ToUniversalTime(),
                        },
                    };

                    Assert.True(win.ClickToolbarViewForTest("media"));
                    ShimaTestHarness.FlushUi(DispatcherPriority.Background);
                    Assert.True(win.IsRecentMediaActive);

                    string? resumedTitle = null;
                    win.RenderRecentMediaForTest(sampleTracks, fixedNow, item =>
                    {
                        resumedTitle = item.Title;
                        return Task.FromResult(true);
                    });
                    win.SetToolbarOpenInstantForTest(true);

                    Assert.True(win.IsRecentMediaActive);
                    Assert.Equal(Visibility.Visible, win.RecentMediaContent.Visibility);
                    Assert.True(win.RecentMediaContent.Opacity > 0.95);
                    Assert.Equal(Visibility.Visible, win.RecentPlayerPanel.Visibility);
                    Assert.Equal("晴天", win.RecentPlayerTitle.Text);
                    Assert.Equal(Visibility.Collapsed, win.RecentMediaEmptyPanel.Visibility);
                    Assert.True(Math.Abs(win.RecentMediaTargetHeight - 176) <= 1.0);

                    // Step next/prev and trigger resume
                    win.StepRecentPlayerTrackForTest(+1);
                    Assert.Equal("Spring Day", win.DisplayedRecentMediaItem?.Title);
                    win.StepRecentPlayerTrackForTest(-1);
                    win.ClickRecentMediaItemForTest(win.DisplayedRecentMediaItem ?? sampleTracks[0]);

                    var waitDeadline = Environment.TickCount64 + 3000;
                    while (Volatile.Read(ref resumedTitle) is null && Environment.TickCount64 < waitDeadline)
                    {
                        ShimaTestHarness.FlushUi(DispatcherPriority.Background);
                        Thread.Sleep(15);
                    }
                    ShimaTestHarness.FlushUi(DispatcherPriority.Background);
                    Assert.Equal("晴天", Volatile.Read(ref resumedTitle));

                    // Empty state
                    win.RenderRecentMediaForTest([], fixedNow);
                    win.SetToolbarOpenInstantForTest(true);
                    Assert.True(win.IsRecentMediaActive);
                    Assert.Equal(Visibility.Visible, win.RecentMediaEmptyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, win.RecentPlayerPanel.Visibility);
                    Assert.Equal("No recent media", win.RecentMediaEmptyTitle.Text);

                    // Live media arrival -> seamless takeover & 0% idle CPU
                    win.SetToolbarOpenInstantForTest(false);
                    win.RenderRecentMediaForTest(sampleTracks, fixedNow);
                    var liveTrack = new IslandActivity
                    {
                        Id = "media:live",
                        ProviderId = "media",
                        Priority = ActivityPriority.Normal,
                        Glyph = "\uE8D6",
                        Title = "七里香",
                        Subtitle = "周杰伦",
                        Progress = 0.42,
                        HasTransportControls = true,
                        IsPlaying = true,
                    };
                    win.SetActivityForTest(liveTrack, agyRunningOverride: false);
                    for (var i = 0; i < 240 && win.IsRenderHooked; i++)
                        win.StepRenderFrameForTest(0.016);

                    Assert.False(win.IsRecentMediaActive);
                    Assert.True(win.RecentMediaContent.Opacity < 0.01);
                    Assert.Equal(Visibility.Collapsed, win.RecentMediaContent.Visibility);
                    Assert.True(win.ExpandedContent.Opacity > 0.95);
                    Assert.Equal("七里香", win.ExpandedTitle.Text);
                    Assert.Equal(Visibility.Visible, win.PrevButton.Visibility);
                    Assert.Equal(Visibility.Visible, win.PlayButton.Visibility);
                    Assert.False(win.IsRenderHooked);
                }
                finally
                {
                    win.Close();
                    clock.Stop();
                }
            }
            finally
            {
                try { if (Directory.Exists(tmpArtDir)) Directory.Delete(tmpArtDir, recursive: true); } catch { }
            }
        }, timeoutMs: 25_000);
    }

    private static string WriteSyntheticCoverPng(string path, Color topLeft, Color bottomRight)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var grad = new LinearGradientBrush(topLeft, bottomRight, new Point(0, 0), new Point(1, 1));
            dc.DrawRoundedRectangle(grad, null, new Rect(0, 0, 96, 96), 14, 14);
            var circle = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            dc.DrawEllipse(circle, null, new Point(48, 48), 22, 22);
            var inner = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            dc.DrawEllipse(inner, null, new Point(48, 48), 7, 7);
        }
        var rtb = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    private sealed class FakePowerSaverBackend : IPowerSaverBackend
    {
        private bool _wnfOn;
        private Action? _onChanged;

        public PowerSaverHardwareSnapshot ReadSnapshot() => new(
            HasSystemPower: true,
            HasBattery: true,
            IsOnAcPower: true,
            BatteryPercent: 96,
            LegacyBatterySaverFlag: false,
            WinRtEnergySaverOn: false,
            SupportsWnfEnergySaver: true,
            WnfEnergySaverOn: _wnfOn,
            DcThresholdPercent: 10,
            CanWriteDcThreshold: true);

        public bool TrySetWnfEnergySaver(bool enable, out int errorCode)
        {
            _wnfOn = enable;
            errorCode = 0;
            _onChanged?.Invoke();
            return true;
        }

        public bool TryReadDcThreshold(out uint threshold) { threshold = 10; return true; }
        public bool TryWriteDcThreshold(uint threshold, out uint errorCode) { errorCode = 0; return true; }
        public void Subscribe(Action onChanged) => _onChanged = onChanged;
        public void Unsubscribe() => _onChanged = null;
        public void Dispose() => _onChanged = null;
    }
}
