using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Xunit;
using Xunit.Abstractions;

namespace Shima.Tests;

/// <summary>
/// Shared execution harness for Shima xUnit suites:
/// - Enforces AppConfig.BlockDefaultPathWritesForTests and verifies real user config files
///   (%APPDATA%\Shima\config.json and %APPDATA%\IslandX\config.json) are byte-for-byte untouched.
/// - Restores process-global test state (Loc, MotionPreferences, PersistencePathOverride) on exit.
/// - Captures suite stdout into xUnit diagnostics and surfaces failing lines on assertion failure.
/// </summary>
internal static class ShimaTestHarness
{
    internal readonly record struct FileSnapshot(bool Exists, byte[]? Bytes, DateTime? LastWriteUtc);

    internal static string LegacyIslandXConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "IslandX",
        "config.json");

    internal static FileSnapshot SnapshotFile(string path)
    {
        if (!File.Exists(path))
            return new FileSnapshot(false, null, null);
        return new FileSnapshot(true, File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
    }

    internal static bool Matches(FileSnapshot before, FileSnapshot after)
    {
        if (before.Exists != after.Exists)
            return false;
        if (!before.Exists)
            return true;
        return before.LastWriteUtc == after.LastWriteUtc
            && before.Bytes is not null
            && after.Bytes is not null
            && before.Bytes.AsSpan().SequenceEqual(after.Bytes);
    }

    internal sealed class ConfigGuardScope : IDisposable
    {
        private readonly string _testName;
        private readonly FileSnapshot _shimaBefore;
        private readonly FileSnapshot _legacyBefore;
        private readonly UiLanguage _prevLang;

        public ConfigGuardScope(string testName)
        {
            _testName = testName;
            AppConfig.BlockDefaultPathWritesForTests = true;
            MotionPreferences.ReducedMotionOverrideForTest = false;
            _prevLang = Loc.Current;
            _shimaBefore = SnapshotFile(AppConfig.DefaultFilePath);
            _legacyBefore = SnapshotFile(LegacyIslandXConfigPath);
        }

        public void Dispose()
        {
            AppConfig.BlockDefaultPathWritesForTests = true;
            MotionPreferences.ReducedMotionOverrideForTest = false;
            if (Loc.Current != _prevLang)
                Loc.SetLanguage(_prevLang, notify: false);

            var shimaAfter = SnapshotFile(AppConfig.DefaultFilePath);
            var legacyAfter = SnapshotFile(LegacyIslandXConfigPath);

            Assert.True(
                Matches(_shimaBefore, shimaAfter),
                $"Isolation guard violation in {_testName}: user config '{AppConfig.DefaultFilePath}' was modified.");
            Assert.True(
                Matches(_legacyBefore, legacyAfter),
                $"Isolation guard violation in {_testName}: legacy config '{LegacyIslandXConfigPath}' was modified.");
        }
    }

    internal static void RunSuite(string suiteName, Func<bool> run, ITestOutputHelper? output = null)
    {
        RunCore(suiteName, () =>
        {
            var ok = run();
            return (ok, ok ? null : $"{suiteName} reported one or more failed checks.");
        }, output);
    }

    internal static void RunTupleSuite(string suiteName, Func<(int Passed, int Failed)> run, ITestOutputHelper? output = null)
    {
        RunCore(suiteName, () =>
        {
            var (passed, failed) = run();
            var ok = failed == 0 && passed > 0;
            return (ok, ok ? null : $"{suiteName} finished with {passed} passed, {failed} failed.");
        }, output);
    }

    private static void RunCore(
        string suiteName,
        Func<(bool Ok, string? FailureReason)> body,
        ITestOutputHelper? output)
    {
        Assert.True(
            AppConfig.BlockDefaultPathWritesForTests,
            $"AppConfig.BlockDefaultPathWritesForTests must be enabled before running {suiteName}.");

        var shimaBefore = SnapshotFile(AppConfig.DefaultFilePath);
        var legacyBefore = SnapshotFile(LegacyIslandXConfigPath);
        var prevLang = Loc.Current;
        var prevOut = Console.Out;

        using var capture = new StringWriter();
        (bool Ok, string? FailureReason) result;
        try
        {
            Console.SetOut(capture);
            result = body();
        }
        finally
        {
            Console.SetOut(prevOut);
            AppConfig.BlockDefaultPathWritesForTests = true;
            MotionPreferences.ReducedMotionOverrideForTest = false;
            if (Loc.Current != prevLang)
                Loc.SetLanguage(prevLang, notify: false);
        }

        var capturedText = capture.ToString();
        if (output is not null && !string.IsNullOrWhiteSpace(capturedText))
        {
            foreach (var line in capturedText.Split('\n'))
            {
                var trimmed = line.TrimEnd('\r');
                if (trimmed.Length > 0)
                    output.WriteLine(trimmed);
            }
        }

        var shimaAfter = SnapshotFile(AppConfig.DefaultFilePath);
        var legacyAfter = SnapshotFile(LegacyIslandXConfigPath);
        Assert.True(
            Matches(shimaBefore, shimaAfter),
            $"Isolation guard violation in {suiteName}: user config '{AppConfig.DefaultFilePath}' was modified.");
        Assert.True(
            Matches(legacyBefore, legacyAfter),
            $"Isolation guard violation in {suiteName}: legacy config '{LegacyIslandXConfigPath}' was modified.");

        if (!result.Ok)
        {
            var failureLines = capturedText
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Contains('✗') || l.Contains("[FAIL]", StringComparison.OrdinalIgnoreCase) || l.Contains("FAIL ", StringComparison.Ordinal))
                .Take(20)
                .ToArray();

            var detail = failureLines.Length > 0
                ? string.Join(Environment.NewLine, failureLines)
                : capturedText.Length > 2000 ? capturedText[^2000..] : capturedText;

            Assert.Fail($"{result.FailureReason}{Environment.NewLine}{detail}");
        }
    }

    internal static void RunSta(Action action, int timeoutMs = 30_000)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(timeoutMs), $"STA test thread did not complete within {timeoutMs} ms.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal static void EnsureWpfApplication()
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

    internal static void FlushUi(DispatcherPriority priority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
