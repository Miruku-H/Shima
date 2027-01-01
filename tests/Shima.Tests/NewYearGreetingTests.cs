using Shima.Core;
using Xunit;

namespace Shima.Tests;

public sealed class NewYearGreetingTests
{
    [Fact]
    public void FirstUpgradeOnlyAndGreetingPrecedesVersionWelcome()
    {
        using var guard = new ShimaTestHarness.ConfigGuardScope(nameof(NewYearGreetingTests));
        Assert.True(App.ShouldShowNewYearGreeting(true, "2.1.0", false, false));
        Assert.False(App.ShouldShowNewYearGreeting(false, "2.1.0", false, false));
        Assert.False(App.ShouldShowNewYearGreeting(true, "2.1.0", true, false));
        Assert.False(App.ShouldShowNewYearGreeting(true, "2.1.1", false, false));
        Assert.False(App.ShouldShowNewYearGreeting(true, "2.1.0", false, true));
        ShimaTestHarness.RunSta(() =>
        {
            ShimaTestHarness.EnsureWpfApplication();
            foreach (var lang in new[] { UiLanguage.Zh, UiLanguage.En })
            {
                Loc.SetLanguage(lang, notify: false);
                foreach (var reduced in new[] { false, true })
                {
                    MotionPreferences.ReducedMotionOverrideForTest = reduced;
                    var win = new IslandWindow();
                    try
                    {
                        win.QueueNewYearGreeting("2.1.0");
                        win.PlayBootGreeting(new DateTime(2027, 1, 8));
                        Assert.True(win.IsBootGreetingActiveForTest);
                        Assert.Equal(lang == UiLanguage.Zh ? "你好2027" : "Hello 2027", win.BootGreetingTextForTest);
                        Assert.True(win.BootInk.InkBounds.Width > 80);
                        Assert.True(win.BootInk.InkBounds.Left > 0 && win.BootInk.InkBounds.Right < win.BootInk.Width);
                        Assert.False(win.IsUpdateBannerActiveForTest || win.IsWhatsNewPromptActiveForTest);
                        win.DismissBootGreetingForTest();
                        Assert.False(win.IsBootGreetingActiveForTest);
                        Assert.True(win.IsUpdateBannerActiveForTest);
                        Assert.False(win.IsWhatsNewPromptActiveForTest);
                    }
                    finally { win.Close(); }
                }
            }
        });
    }
}
