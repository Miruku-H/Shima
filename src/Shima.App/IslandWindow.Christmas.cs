using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Rendering;

namespace Shima;

public partial class IslandWindow
{
    private DispatcherTimer? _christmasBoundary;
    private bool _christmasGreetingPending;
    private bool _christmasSeasonStarted;
    private bool _christmasClockSubscribed;
    private bool? _christmasHatOverride;

    internal static bool HasChristmasHat(DateTime local) =>
        local is { Month: 12, Day: 24 or 25 };

    internal static bool ShouldShowChristmasHat(DateTime local, bool? userPreference) =>
        HasChristmasHat(local) && userPreference != false;

    internal static bool ShouldGreetOnChristmas(DateTime local, AppConfig config, bool recovered) =>
        !recovered && !config.IsReadOnly && !config.HasSeenChristmas2026
        && local is { Year: 2026, Month: 12, Day: 25 };

    public void SetChristmasHatPreference(bool? enabled)
    {
        _christmasHatOverride = enabled;
        RefreshChristmasSeason();
    }

    internal bool? ChristmasHatPreferenceForTest => _christmasHatOverride;

    // Only the real host arms the two local calendar boundaries. No polling or per-frame clock reads.
    internal void StartChristmasSeason()
    {
        _christmasSeasonStarted = true;
        RefreshChristmasSeason();
    }

    private void OnChristmasClockChange(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(RefreshChristmasSeason);
    }

    private void RefreshChristmasSeason()
    {
        if (_isClosed) return;
        var now = DateTime.Now;
        ShowChristmasHatForDate(now);
        if (_christmasHatOverride == false || !_christmasSeasonStarted)
        {
            StopChristmasSeason();
            return;
        }
        var next = HasChristmasHat(now)
            ? new DateTime(now.Year, 12, 26)
            : now < new DateTime(now.Year, 12, 24)
                ? new DateTime(now.Year, 12, 24)
                : new DateTime(now.Year + 1, 12, 24);

        _christmasBoundary ??= new DispatcherTimer(DispatcherPriority.Background);
        _christmasBoundary.Stop();
        _christmasBoundary.Tick -= OnChristmasBoundary;
        _christmasBoundary.Tick += OnChristmasBoundary;
        _christmasBoundary.Interval = TimeSpan.FromMilliseconds(
            Math.Clamp((next - now).TotalMilliseconds + 100, 100, int.MaxValue - 1));
        _christmasBoundary.Start();
        if (!_christmasClockSubscribed)
        {
            Microsoft.Win32.SystemEvents.TimeChanged += OnChristmasClockChange;
            _christmasClockSubscribed = true;
        }
    }

    private void OnChristmasBoundary(object? sender, EventArgs e) => RefreshChristmasSeason();

    private void StopChristmasSeason()
    {
        if (_christmasBoundary is not null)
        {
            _christmasBoundary.Stop();
            _christmasBoundary.Tick -= OnChristmasBoundary;
            _christmasBoundary = null;
        }
        if (_christmasClockSubscribed)
        {
            Microsoft.Win32.SystemEvents.TimeChanged -= OnChristmasClockChange;
            _christmasClockSubscribed = false;
        }
    }

    internal void ShowChristmasHatForDate(DateTime local)
    {
        ChristmasHat.Visibility = ShouldShowChristmasHat(local, _christmasHatOverride) ? Visibility.Visible : Visibility.Collapsed;
        if (ChristmasHat.Visibility == Visibility.Visible)
            PlaceChristmasHat(_width.Current, _height.Current, _radius.Current, _split.Current);
    }

    private void PlaceChristmasHat(double width, double height, double radius, double split)
    {
        if (ChristmasHat.Visibility != Visibility.Visible) return;
        HatTransform.Matrix = ChristmasHatPlacement(width, height, radius, split, _canvasHeight);
    }

    internal static Matrix ChristmasHatPlacement(double width, double height, double radius, double split, double canvas)
    {
        // On the G3 corner the 28°..40° sector is a true arc. Match both its point
        // and tangent. Roll toward the top as the right-hand status bubble emerges.
        split = Math.Clamp(split, 0, 1);
        var r = Math.Clamp(radius, 0, Math.Min(width, height) * .5);
        var angle = (40 - 12 * split) * Math.PI / 180;
        var rise = r * (1 - Math.Cos(angle));
        var x = (BodyCanvasWidth + width) * .5 - r * (1 - Math.Sin(angle));
        var y = (canvas - height) * .5 + rise;
        // Leave at least one DIP of the six-DIP top margin. Shrink for the dot
        // and the side bubble without resizing the window or changing any hit targets.
        var scale = Math.Clamp(.39 + (height - DotHeight) * .025, .32, 1.32);
        scale = Math.Min(scale * (1 - .39 * split), (5 + rise) / (ChristmasHatView.AnchorY + split));
        var transform = Matrix.Identity;
        transform.Translate(-ChristmasHatView.AnchorX, -ChristmasHatView.AnchorY);
        transform.Scale(scale, scale);
        transform.Rotate(-12 * split);
        transform.Translate(x, y);
        return transform;
    }

    internal void PlayChristmasGreeting()
    {
        if (_isClosed) return;
        if (_activity?.Priority == Contracts.ActivityPriority.Critical || _welcomeActive || _updateBannerActive)
        {
            _christmasGreetingPending = true;
            return;
        }
        _christmasGreetingPending = false;
        StartUpdateBanner(UpdateBannerMode.Christmas, string.Empty, TryDrainPendingUpdateAnimation);
    }

    internal void SnapChristmasForTest(double elapsed, bool light) =>
        SnapUpdateBannerForTest(elapsed, light, UiLanguage.Zh, "", UpdateBannerMode.Christmas);
}
