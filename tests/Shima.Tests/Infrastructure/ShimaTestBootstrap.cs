using System.Runtime.CompilerServices;
using System.Windows;
using Shima;
using Shima.Core;
using Shima.Rendering;
using Shima.Settings;
using Xunit;

// WPF Application.Current, Loc.Current, MotionPreferences, and AppConfig test hooks
// are process-global singletons. Run xUnit test collections sequentially to prevent
// cross-test state races and WPF Application double-instantiation.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Shima.Tests;

/// <summary>
/// Process-wide test bootstrap executed before any test runs:
/// 1. Locks AppConfig default-path write guard so %APPDATA%\Shima\config.json is never polluted.
/// 2. Pins MotionPreferences baseline to normal motion (reduced-motion tests override in try/finally).
/// 3. Suppresses native window visibility/activation for WPF UI regression tests while keeping visuals renderable.
/// </summary>
internal static class ShimaTestBootstrap
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        AppConfig.BlockDefaultPathWritesForTests = true;
        MotionPreferences.ReducedMotionOverrideForTest = false;

        Isolate(typeof(IslandWindow));
        Isolate(typeof(AgyContextPreviewWindow));
        Isolate(typeof(NetEaseSmtcGuideWindow));
        Isolate(typeof(WhatsNewWindow));
    }

    private static void Isolate(Type type)
    {
        UIElement.OpacityProperty.OverrideMetadata(type,
            new FrameworkPropertyMetadata(0d, null, (_, _) => 0d));
        Window.ShowActivatedProperty.OverrideMetadata(type,
            new FrameworkPropertyMetadata(false, null, (_, _) => false));
        Window.ShowInTaskbarProperty.OverrideMetadata(type,
            new FrameworkPropertyMetadata(false, null, (_, _) => false));
        Window.TopmostProperty.OverrideMetadata(type,
            new FrameworkPropertyMetadata(false, null, (_, _) => false));
    }
}
