using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Shima.Contracts;
using Shima.Core;
using Shima.Interop;

namespace Shima.Providers;

/// <summary>
/// 剪贴板：复制文本或截图后浮出一条确认，几秒后退场。
///
/// 截图之所以走这条路而不是去钩 PrintScreen —— Win+Shift+S、PrtSc、各家截图工具
/// 最终都会把图片放进剪贴板，盯剪贴板一处就能全覆盖，而钩键只认得一种。
///
/// 用 <c>AddClipboardFormatListener</c> 而不是老的剪贴板查看器链
/// （SetClipboardViewer）：后者要求每个监听者转发消息给下一个，
/// 链上任何一个程序崩了或没转发，后面的全部收不到。
/// </summary>
public sealed partial class ClipboardProvider : IIslandProvider, IDisposable
{
    private readonly ShelfStore _store;

    public ClipboardProvider(ShelfStore store) => _store = store;
    private static readonly TimeSpan Dwell = TimeSpan.FromSeconds(2.5);

    private const uint CF_DIB = 8;
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_DIBV5 = 17;

    /// <summary>标题里最多显示这么多字符的文本预览。</summary>
    private const int PreviewLength = 28;

    private HwndSource? _source;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _imageGate = new(1, 1);
    private uint _lastSequenceNumber;

    [LibraryImport("user32.dll")]
    internal static partial uint GetClipboardSequenceNumber();

    // ===== 隐私：密码管理器等设置的"别监视我"标记格式 =====
    // KeePass / 1Password / Bitwarden / 浏览器复制密码时会附带这些注册格式。
    // 带标记的更新一律不入历史、不弹横幅预览。
    // https://learn.microsoft.com/windows/win32/dataxchg/clipboard-formats#cloud-clipboard-and-clipboard-history-formats

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint RegisterClipboardFormat(string lpszFormat);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(IntPtr hWndNewOwner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetClipboardData(uint uFormat);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GlobalLock(IntPtr hMem);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(IntPtr hMem);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(IntPtr hMem);

    /// <summary>只要出现就跳过：明确要求剪贴板监视器忽略。</summary>
    private static readonly uint CfExcludeFromMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");

    /// <summary>只要出现就跳过：老式"剪贴板查看器请忽略"约定。</summary>
    private static readonly uint CfViewerIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");

    /// <summary>DWORD == 0 时跳过：不允许进入剪贴板历史。</summary>
    private static readonly uint CfCanIncludeInHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    /// <summary>DWORD == 0 时跳过：不允许上传云剪贴板（密码管理器通常与上一项一起设置）。</summary>
    private static readonly uint CfCanUploadToCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");

    // 下面几个诊断量刻意**不加** #if DEBUG：一共三个 int 加一个字符串，
    // 开销可忽略，而"剪贴板读失败"恰恰是那种线上看不见、出问题又必须能解释的现象。
    // 之前包在 DEBUG 里，还让 Release 编译出"ex 声明了但未使用"的警告。

    /// <summary>收到 WM_CLIPBOARDUPDATE 的次数 —— 用来区分"消息没来"与"读取失败"。</summary>
    internal static int DebugMessageCount;

    /// <summary>读剪贴板抛异常的次数。刚被别的进程写完时经常打不开，属常态。</summary>
    internal static int DebugReadFailCount;

    /// <summary>发布出去的活动数。</summary>
    internal static int DebugPublishCount;

    internal static string DebugLastError = "-";

    public string Id => "clipboard";

    public event Action<IslandActivity?>? ActivityChanged;

    public Task StartAsync()
    {
        if (_source is not null) return Task.CompletedTask;

        // 需要一个窗口句柄来收 WM_CLIPBOARDUPDATE。用消息窗口而不是借岛体的 HWND：
        // 借用的话这个 Provider 就和渲染层绑死了，架构上 Provider 不该知道岛体存在。
        _source = new HwndSource(new HwndSourceParameters("Shima.ClipboardSink")
        {
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3),   // HWND_MESSAGE：纯消息窗口，不上屏
        });

        _source.AddHook(OnMessage);
        _lastSequenceNumber = 0;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ok = NativeMethods.AddClipboardFormatListener(_source.Handle);
        DebugLastError = ok
            ? $"listening:{_source.Handle.ToInt64():X}"
            : $"listen-failed:{Marshal.GetLastWin32Error()}";
        return Task.CompletedTask;
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (Exception ex) { Diag.RecordSwallowed("ClipboardProvider", ex); }
            cts.Dispose();
        }

        if (_source is null) return;

        try
        {
            NativeMethods.RemoveClipboardFormatListener(_source.Handle);
            _source.RemoveHook(OnMessage);
            _source.Dispose();
        }
        catch (Exception ex) { Diag.RecordSwallowed("ClipboardProvider", ex); /* 退出路径不抛异常 */ }

        _source = null;
        _lastSequenceNumber = 0;
    }

    public void Dispose() => Stop();

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_CLIPBOARDUPDATE) return IntPtr.Zero;

        DebugMessageCount++;
        // OLE 获取数据时可能重入消息循环。旧的监听已停用、或内层已处理过这一版时，直接放弃。
        var source = _source;
        uint UnreadSequence()
        {
            if (source is null || source != _source) return 0;
            var seq = GetClipboardSequenceNumber();
            return seq == _lastSequenceNumber ? 0 : seq;
        }

        try
        {
            ClipboardSnapshot.ReadStable(UnreadSequence, IsExcludedFromMonitoring, ReadContent, Publish);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ClipboardProvider", ex);
            // 剪贴板被占用或格式异常，不记录正文，也不将读取失败的版本标为已处理。
            DebugReadFailCount++;
            DebugLastError = ex.GetType().Name;
        }
        return IntPtr.Zero;
    }

    private ClipboardSnapshot ReadContent()
    {
        if (Clipboard.ContainsImage())
        {
            if (IsClipboardImageOversized()) return default;
            var image = Clipboard.GetImage();
            if (image is null || !ShelfStore.IsImageWithinLimits(image.PixelWidth, image.PixelHeight))
                return default;
            if (image.CanFreeze && !image.IsFrozen) image.Freeze();
            return new(Image: image);
        }

        if (Clipboard.ContainsFileDropList())
        {
            var files = Clipboard.GetFileDropList();
            if (files.Count > 0) return new(Files: files.Cast<string>().ToArray());
        }

        if (Clipboard.ContainsText())
        {
            if (TryReadBoundedUnicodeText(out var text))
                return text is null ? default : new(Text: text);
            var fallback = Clipboard.GetText();
            return fallback.Length <= ShelfStore.MaxClipboardTextChars ? new(Text: fallback) : default;
        }

        return default;
    }

    /// <summary>
    /// 通过 <c>CF_UNICODETEXT</c> + <c>GlobalSize</c> 预检并有界扫描剪贴板文本：
    /// 超出 <see cref="ShelfStore.MaxClipboardTextChars"/> 时零托管字符串分配直接跳过。
    /// </summary>
    private bool TryReadBoundedUnicodeText(out string? text)
    {
        text = null;
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return false;
        if (!OpenClipboard(_source?.Handle ?? IntPtr.Zero))
            throw new ExternalException("OpenClipboard failed while checking text size.", Marshal.GetLastWin32Error());

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero) return false;
            var byteSize = GlobalSize(handle);
            if (byteSize < sizeof(char)) return true;

            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return false;
            try
            {
                var totalCharsInBuf = byteSize / sizeof(char);
                var scanLen = (int)Math.Min(totalCharsInBuf, (nuint)(ShelfStore.MaxClipboardTextChars + 1));
                unsafe
                {
                    var span = new ReadOnlySpan<char>((void*)ptr, scanLen);
                    var nulIndex = span.IndexOf('\0');
                    if (nulIndex < 0)
                    {
                        if (totalCharsInBuf > (nuint)ShelfStore.MaxClipboardTextChars)
                            return true; // 超过文本上限，零分配跳过
                        text = new string(span);
                        return true;
                    }

                    if (nulIndex > ShelfStore.MaxClipboardTextChars)
                        return true; // 超限跳过

                    text = nulIndex == 0 ? null : new string(span[..nulIndex]);
                    return true;
                }
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>在调用 <see cref="Clipboard.GetImage"/> 前预检 DIB 头尺寸，拒绝超大位图分配。</summary>
    private bool IsClipboardImageOversized()
    {
        var format = IsClipboardFormatAvailable(CF_DIBV5) ? CF_DIBV5
            : IsClipboardFormatAvailable(CF_DIB) ? CF_DIB
            : 0u;
        if (format == 0) return false;
        if (!OpenClipboard(_source?.Handle ?? IntPtr.Zero)) return false;

        try
        {
            var handle = GetClipboardData(format);
            if (handle == IntPtr.Zero) return false;
            var size = GlobalSize(handle);
            if (size < 12) return false;

            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return false;
            try
            {
                var headerSize = Marshal.ReadInt32(ptr, 0);
                int width, height;
                if (headerSize == 12)
                {
                    width = unchecked((ushort)Marshal.ReadInt16(ptr, 4));
                    height = unchecked((ushort)Marshal.ReadInt16(ptr, 6));
                }
                else if (headerSize >= 40 && size >= 40)
                {
                    width = Marshal.ReadInt32(ptr, 4);
                    var rawHeight = Marshal.ReadInt32(ptr, 8);
                    height = rawHeight == int.MinValue ? int.MaxValue : Math.Abs(rawHeight);
                }
                else
                {
                    return false;
                }

                return width > 0 && height > 0 && !ShelfStore.IsImageWithinLimits(width, height);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private void Publish(uint seq, ClipboardSnapshot snapshot)
    {
        _lastSequenceNumber = seq;
        if (snapshot.Excluded)
        {
            DebugLastError = "excluded";
            return;
        }

        if (snapshot.Image is { } image)
        {
            PublishImage(image);
        }
        else if (snapshot.Files is { Length: > 0 } files)
        {
            // 自复制回声静默吸收，不重排列表也不重复弹横幅
            if (!_store.TryAddClipboardFiles(files)) return;
            DebugPublishCount++;
            ActivityChanged?.Invoke(new IslandActivity
            {
                Id = "clip:files",
                ProviderId = Id,
                Priority = ActivityPriority.High,
                Glyph = "\uE8B7",   // Folder
                Title = Loc.Island.ClipboardFilesCopied(files.Length),
                Subtitle = System.IO.Path.GetFileName(files[0]),
                AutoDismissAfter = Dwell,
            });
        }
        else if (!string.IsNullOrWhiteSpace(snapshot.Text) && _store.TryAddText(snapshot.Text))
        {
            PublishText(snapshot.Text);
        }
    }

    /// <summary>
    /// 当前剪贴板内容是否声明了不希望被监视 / 记录。
    /// IsClipboardFormatAvailable 无需打开剪贴板；只有 DWORD 型标记才需要打开读取值。
    /// 读值失败（剪贴板被占用等）时按"排除"处理 —— 宁可漏记一条，也不把密码写进历史。
    /// </summary>
    private bool IsExcludedFromMonitoring()
    {
        if (CfExcludeFromMonitor != 0 && IsClipboardFormatAvailable(CfExcludeFromMonitor)) return true;
        if (CfViewerIgnore != 0 && IsClipboardFormatAvailable(CfViewerIgnore)) return true;

        var hasHistoryFlag = CfCanIncludeInHistory != 0 && IsClipboardFormatAvailable(CfCanIncludeInHistory);
        var hasCloudFlag = CfCanUploadToCloud != 0 && IsClipboardFormatAvailable(CfCanUploadToCloud);
        if (!hasHistoryFlag && !hasCloudFlag) return false;

        if (!OpenClipboard(_source?.Handle ?? IntPtr.Zero)) return true;
        try
        {
            // 读不到值（null）与值为 0 一样按排除处理
            if (hasHistoryFlag && ReadDword(CfCanIncludeInHistory) is null or 0) return true;
            if (hasCloudFlag && ReadDword(CfCanUploadToCloud) is null or 0) return true;
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>读取一个 DWORD 型剪贴板格式的值；须已 OpenClipboard。读不到返回 null。</summary>
    private static uint? ReadDword(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        if (GlobalSize(handle) < sizeof(uint)) return null;

        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return unchecked((uint)Marshal.ReadInt32(ptr));
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private void PublishImage(BitmapSource image)
    {
        if (!ShelfStore.IsImageWithinLimits(image.PixelWidth, image.PixelHeight)) return;
        if (image.CanFreeze && !image.IsFrozen) image.Freeze();
        _ = PublishImageAsync(image, _cts?.Token ?? CancellationToken.None);
    }

    private async Task PublishImageAsync(BitmapSource image, CancellationToken ct)
    {
        var acquired = false;
        try
        {
            await _imageGate.WaitAsync(ct);
            acquired = true;
            if (ct.IsCancellationRequested || _source is null) return;

            // 自己写回剪贴板的图片（含双次 WM_CLIPBOARDUPDATE 回声）：不重复入库也不重复弹横幅；
            // 像素指纹、PNG 编码与 96px 缩略图光栅化均在后台线程完成，避免卡死 UI 线程。
            var (added, thumb) = await _store.TryAddImageAsync(image, ct);
            if (!added || ct.IsCancellationRequested || _source is null) return;

            var size = $"{image.PixelWidth} × {image.PixelHeight}";
            DebugPublishCount++;

            var activity = new IslandActivity
            {
                Id = "clip:image",
                ProviderId = Id,
                Priority = ActivityPriority.High,
                Glyph = "\uEB9F",   // Photo
                Title = Loc.Island.ClipboardScreenshotTaken,
                Subtitle = size,
                Artwork = thumb,
                AutoDismissAfter = Dwell,
            };

            var dispatcher = _source?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
                await dispatcher.InvokeAsync(() => { if (!ct.IsCancellationRequested && _source is not null) ActivityChanged?.Invoke(activity); });
            else
                ActivityChanged?.Invoke(activity);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ClipboardProvider", ex);
            DebugReadFailCount++;
            DebugLastError = ex.GetType().Name;
        }
        finally
        {
            if (acquired) _imageGate.Release();
        }
    }

    private void PublishText(string text)
    {
        var preview = FormatTextPreview(text);
        DebugPublishCount++;

        ActivityChanged?.Invoke(new IslandActivity
        {
            Id = "clip:text",
            ProviderId = Id,
            Priority = ActivityPriority.High,
            Glyph = "\uE8C8",   // Copy
            Title = Loc.Island.ClipboardCopied,
            Subtitle = preview,
            AutoDismissAfter = Dwell,
        });
    }

    internal static string FormatTextPreview(string text) =>
        ShelfStore.FormatSingleLinePreview(text, PreviewLength, appendEllipsis: true);
}

/// <summary>每次读取都从隐私标记开始，只有同一非零序号下取得的内容才可写入历史和预览。</summary>
internal readonly record struct ClipboardSnapshot(
    string? Text = null, BitmapSource? Image = null, string[]? Files = null, bool Excluded = false)
{
    internal static void ReadStable(
        Func<uint> sequence, Func<bool> isExcluded, Func<ClipboardSnapshot> readContent,
        Action<uint, ClipboardSnapshot> publish)
    {
        // 延迟呈现也可能推进剪贴板序号。最多读三次，持续变化则等待下一条更新消息。
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var seq = sequence();
            if (seq == 0) return;
            var excluded = isExcluded();
            if (sequence() != seq) continue;

            var snapshot = excluded ? new ClipboardSnapshot(Excluded: true) : readContent();
            if (sequence() != seq) continue;
            publish(seq, snapshot);
            return;
        }
    }
}
