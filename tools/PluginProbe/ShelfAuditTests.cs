using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Core;
using Shima.Providers;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class ShelfAuditTests
{
    public static void Run(string root)
    {
        var dir = Path.Combine(root, "shelf-audit");
        Directory.CreateDirectory(dir);

        TestSw01StartupLockTimerRecovery(Path.Combine(dir, "sw01"));
        TestSw02DpapiFailureAbortsWrite(Path.Combine(dir, "sw02"));
        TestSw03BoundsAndPerformance(Path.Combine(dir, "sw03"));
        TestSw04StaleDragStateCleared(Path.Combine(dir, "sw04"));
        Console.WriteLine("PASS Shelf Audit · SW-01 / SW-02 / SW-03 / SW-04");
    }

    private static void TestSw01StartupLockTimerRecovery(string dir)
    {
        Directory.CreateDirectory(dir);
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var seedFile = Path.Combine(dir, "seed.txt");
        File.WriteAllText(seedFile, "hello");

        using (var seed = new ShelfStore(dir, () => now))
        {
            seed.AddText("persisted-clip-a");
            seed.AddText("persisted-clip-b");
            seed.AddFiles([seedFile]);
            seed.Flush();
        }

        using var store = new ShelfStore(dir, () => now)
        {
            RetryDelayForTest = TimeSpan.FromMilliseconds(60),
        };

        // 模拟启动时 shelf.json 遇到瞬时独占文件锁
        using (File.Open(store.DataPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store.Load();
            Check(store.ClipboardCount == 0
                && store.FilesCount == 0
                && store.NeedsInitialReadForTest
                && !store.HasPendingSaveForTest,
                "SW-01: locked startup load enters _needsInitialRead retry mode with null _pendingSave");
        }

        // 解锁后用户无任何新复制/拖入，仅等待 _saveTimer 自动重试即可恢复全部历史
        Until(() => !store.NeedsInitialReadForTest && store.ClipboardCount == 2 && store.FilesCount == 1,
            "SW-01: _saveTimer retry recovers initial history without new writes");

        Check(store.Clipboard[0].Text == "persisted-clip-b"
            && store.Clipboard[1].Text == "persisted-clip-a"
            && store.Files[0].Text == seedFile,
            "SW-01: recovered clipboard and files match disk order");
    }

    private static void TestSw02DpapiFailureAbortsWrite(string dir)
    {
        Directory.CreateDirectory(dir);
        var now = new DateTime(2026, 12, 24, 12, 30, 0, DateTimeKind.Utc);

        using var store = new ShelfStore(dir, () => now)
        {
            RetryDelayForTest = TimeSpan.FromMinutes(10),
        };
        store.AddText("existing-secret-1");
        store.Flush();

        var baselineBytes = File.ReadAllBytes(store.DataPath);

        // 模拟 DPAPI 临时不可用：写盘必须中止并返回 false，绝不能写入 Clipboard: []
        store.ProtectTextForTest = _ => throw new CryptographicException("Simulated DPAPI transient failure");
        store.AddText("new-secret-2");
        store.Flush();

        var bytesAfterFail = File.ReadAllBytes(store.DataPath);
        Check(bytesAfterFail.SequenceEqual(baselineBytes) && store.HasPendingSaveForTest,
            "SW-02: DPAPI failure aborts TryWritePayload, leaves shelf.json untouched and keeps _pendingSave for retry");

        // 恢复 DPAPI 后再次 Flush 应成功落盘并包含全部两条密文
        store.ProtectTextForTest = null;
        store.Flush();
        Check(!store.HasPendingSaveForTest, "SW-02: pending save cleared after DPAPI recovery flush");

        using var reopened = new ShelfStore(dir, () => now);
        reopened.Load();
        Check(reopened.ClipboardCount == 2
            && reopened.Clipboard[0].Text == "new-secret-2"
            && reopened.Clipboard[1].Text == "existing-secret-1",
            "SW-02: recovered shelf.json reloads both original and new clipboard items intact");
    }

    private static void TestSw03BoundsAndPerformance(string dir)
    {
        Directory.CreateDirectory(dir);
        using var store = new ShelfStore(dir);

        // 1. Text cap: exact 512 KiB (262,144 chars) accepted; 512 KiB + 1 char rejected cleanly
        var exactMax = new string('A', ShelfStore.MaxClipboardTextChars);
        var oversized = new string('B', ShelfStore.MaxClipboardTextChars + 1);
        Check(store.TryAddText(exactMax) && store.ClipboardCount == 1 && store.Clipboard[0].Text.Length == ShelfStore.MaxClipboardTextChars,
            "SW-03: exact 512 KiB text accepted");
        Check(!store.TryAddText(oversized) && store.ClipboardCount == 1 && store.Clipboard[0].Text.Length == ShelfStore.MaxClipboardTextChars,
            "SW-03: >512 KiB text rejected before storage");

        // 2. Bounded single-line preview (ShelfEntry.Title & ClipboardProvider.FormatTextPreview)
        var swPreview = Stopwatch.StartNew();
        var title = store.Clipboard[0].Title;
        var toastPreview = ClipboardProvider.FormatTextPreview("   \r\n" + exactMax + "\r\n   ");
        swPreview.Stop();
        Check(title.Length == ShelfEntry.MaxTitlePreviewChars + 1
            && title.EndsWith('…')
            && toastPreview.Length == 29
            && toastPreview.EndsWith('…')
            && swPreview.ElapsedMilliseconds < 200,
            $"SW-03: bounded single-line previews ({title.Length} / {toastPreview.Length} chars in {swPreview.ElapsedMilliseconds}ms)");

        Check(ClipboardProvider.FormatTextPreview("  hello\r\nworld  ") == "hello world",
            "SW-03: FormatTextPreview preserves exact trimming and newline collapse for short text");

        // 3. Image pixel/dimension cap + async offloaded ingestion
        Check(ShelfStore.IsImageWithinLimits(4096, 4096)
            && ShelfStore.IsImageWithinLimits(5120, 1440)
            && !ShelfStore.IsImageWithinLimits(4097, 4097)
            && !ShelfStore.IsImageWithinLimits(8193, 2)
            && !ShelfStore.IsImageWithinLimits(0, 100),
            "SW-03: image limit predicates enforce 16 Mi pixels and 8192px side cap");

        var widePixels = new byte[8193 * 2 * 4];
        var tooWide = BitmapSource.Create(8193, 2, 96, 96, PixelFormats.Bgra32, null, widePixels, 8193 * 4);
        tooWide.Freeze();
        Check(!store.TryAddImage(tooWide, out _), "SW-03: TryAddImage rejects oversized dimension bitmap");

        var smallPixels = new byte[32 * 32 * 4];
        for (var i = 0; i < smallPixels.Length; i += 4) { smallPixels[i] = 40; smallPixels[i + 1] = 120; smallPixels[i + 2] = 220; smallPixels[i + 3] = 255; }
        var validImg = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, smallPixels, 32 * 4);
        validImg.Freeze();

        var asyncTask = store.TryAddImageAsync(validImg);
        Until(() => asyncTask.IsCompleted, "SW-03: TryAddImageAsync completes via background offload + UI commit");
        var (imgAdded, imgThumb) = asyncTask.GetAwaiter().GetResult();
        Check(imgAdded
            && imgThumb is { IsFrozen: true }
            && store.Clipboard[0].Kind == ShelfKind.Image
            && store.Clipboard[0].ImagePngBytes is { Length: > 0 },
            "SW-03: TryAddImageAsync encodes PNG off-thread and commits frozen thumbnail on UI thread");

        // Self-copy echo absorbed on async path too
        store.MarkSelfCopy(store.Clipboard[0]);
        var echoTask = store.TryAddImageAsync(validImg);
        Until(() => echoTask.IsCompleted, "SW-03: TryAddImageAsync echo check completes");
        Check(!echoTask.GetAwaiter().GetResult().Added, "SW-03: TryAddImageAsync absorbs self-copy echo");

        // 4. TryAddClipboardFiles UNC non-blocking + O(N) dedup + early cap to MaxClipboardText
        const string uncPath = @"\\nonexistent-shima-unc-test.invalid\share\doc.txt";
        var swUnc = Stopwatch.StartNew();
        var uncOk = store.TryAddClipboardFiles([uncPath]);
        swUnc.Stop();
        var uncDetail = store.Clipboard[0].Detail; // DescribeSize must also skip UNC probing
        Check(uncOk
            && store.Clipboard[0].Kind == ShelfKind.File
            && store.Clipboard[0].Text == uncPath
            && !string.IsNullOrEmpty(uncDetail)
            && swUnc.ElapsedMilliseconds < 250,
            $"SW-03: UNC clipboard file skipped File.Exists without blocking ({swUnc.ElapsedMilliseconds}ms)");

        var manyUnc = Enumerable.Range(0, 5_000)
            .Select(i => $@"\\nonexistent-shima-unc-test.invalid\share\f-{i}.txt")
            .ToArray();
        var swClipBatch = Stopwatch.StartNew();
        Check(store.TryAddClipboardFiles(manyUnc), "SW-03: 5,000 clipboard file paths processed cleanly");
        swClipBatch.Stop();
        var clipFiles = store.Clipboard.Where(e => e.Kind == ShelfKind.File).ToArray();
        Check(clipFiles.Length == ShelfStore.MaxClipboardText
            && clipFiles[0].Text == manyUnc[^1]
            && clipFiles[^1].Text == manyUnc[^ShelfStore.MaxClipboardText]
            && swClipBatch.ElapsedMilliseconds < 500,
            $"SW-03: TryAddClipboardFiles O(N) early cap keeps last {ShelfStore.MaxClipboardText} ({swClipBatch.ElapsedMilliseconds}ms)");

        // 5. AddFiles O(N) HashSet dedup + early cap to MaxFiles
        var manyFiles = Enumerable.Range(0, 5_000)
            .Select(i => Path.Combine(dir, $"drop-{i % 2500}.bin"))
            .ToArray();
        var swFilesBatch = Stopwatch.StartNew();
        store.AddFiles(manyFiles, isTemporary: false);
        swFilesBatch.Stop();
        Check(store.FilesCount == ShelfStore.MaxFiles
            && store.Files[0].Text == Path.Combine(dir, "drop-2499.bin")
            && store.Files[^1].Text == Path.Combine(dir, "drop-2400.bin")
            && swFilesBatch.ElapsedMilliseconds < 500,
            $"SW-03: AddFiles O(N) HashSet dedup + cap keeps last {ShelfStore.MaxFiles} in order ({swFilesBatch.ElapsedMilliseconds}ms)");
    }

    private static void TestSw04StaleDragStateCleared(string dir)
    {
        Directory.CreateDirectory(dir);
        using var store = new ShelfStore(dir);
        store.AddText("row-alpha");
        store.AddText("row-beta");

        var copiedCount = 0;
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        try
        {
            island.BindShelf(store);
            island.ShelfCopyOverrideForTest = _ => copiedCount++;
            // Never let synthetic presses start a system drag on the real desktop.
            var dragCount = 0;
            island.ShelfDragOutOverrideForTest = (_, _) => { dragCount++; return false; };
            island.Show();
            island.SetDotMode(false);
            island.OpenShelf(ShelfMode.Clipboard);
            island.UpdateLayout();
            Drain();

            Border FirstRow() => (Border)island.ShelfRows.Children[0];

            // 1. Press row, then MouseMove with LMB released clears stale drag state
            FirstRow().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check(island.HasPendingShelfDragStateForTest, "SW-04: row MouseLeftButtonDown arms drag state");

            FirstRow().RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            { RoutedEvent = UIElement.PreviewMouseMoveEvent });
            Check(!island.HasPendingShelfDragStateForTest && copiedCount == 0,
                "SW-04: PreviewMouseMove with LMB released clears stale drag state without ghost paste");

            // 2. Press row, then MouseEnter with LMB released clears stale drag state
            FirstRow().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check(island.HasPendingShelfDragStateForTest, "SW-04: re-armed before MouseEnter");
            FirstRow().RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            { RoutedEvent = Mouse.MouseEnterEvent });
            Check(!island.HasPendingShelfDragStateForTest && copiedCount == 0,
                "SW-04: MouseEnter with LMB released clears stale drag state");

            // 3. Press row, then CloseShelf clears stale drag state
            FirstRow().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check(island.HasPendingShelfDragStateForTest, "SW-04: re-armed before CloseShelf");
            island.CloseShelf();
            Check(!island.HasPendingShelfDragStateForTest && copiedCount == 0,
                "SW-04: CloseShelf clears pending drag state");

            // 4. Press row, then manual hide / visual suspend clears stale drag state
            island.OpenShelf(ShelfMode.Clipboard);
            island.UpdateLayout();
            Drain();
            FirstRow().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check(island.HasPendingShelfDragStateForTest, "SW-04: re-armed before visual suspend");
            island.SetManuallyHidden(true);
            Check(!island.HasPendingShelfDragStateForTest && copiedCount == 0,
                "SW-04: visual suspension + hide clears pending drag state");
            island.SetManuallyHidden(false);
            island.OpenShelf(ShelfMode.Clipboard);
            island.UpdateLayout();
            Drain();

            // 5. Press row, then MouseLeftButtonUp on IslandBody outside row clears drag state without ghost paste
            FirstRow().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Check(island.HasPendingShelfDragStateForTest, "SW-04: re-armed before outside release");
            island.IslandBody.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Check(!island.HasPendingShelfDragStateForTest && copiedCount == 0,
                "SW-04: releasing LMB outside shelf row clears drag state with zero ghost paste");
            Check(dragCount == 0, "SW-04: synchronous capture moves never start a system drag");
        }
        finally
        {
            island.Close();
        }
    }
}
