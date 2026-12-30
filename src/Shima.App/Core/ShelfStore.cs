using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Timer = System.Threading.Timer;

namespace Shima.Core;

/// <summary>岛内要显示哪个标签页。</summary>
public enum ShelfMode
{
    Clipboard,
    Files,
}

/// <summary>一条中转内容：剪贴板文字 / 剪贴板图片 / 文件路径。</summary>
public enum ShelfKind
{
    Text,
    Image,
    File,
}

/// <summary>
/// 剪贴板历史与文件中转站的条目。
///
/// 全部只存在本机：文字与文件路径落在 <c>%APPDATA%\Shima\shelf.json</c>（剪贴板文字以 DPAPI 加密），
/// 图片只在内存里（不落盘 —— 截图往往含敏感内容，用户没要求保存）。
/// </summary>
public sealed class ShelfEntry
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(5);

    public required ShelfKind Kind { get; init; }

    /// <summary>文字内容；文件条目为完整路径。</summary>
    public string Text { get; init; } = "";

    private BitmapSource? _rawImage;

    /// <summary>内存无损压缩 PNG 字节（64 KiB 分块，不进 LOH、不落盘），避免 4K 未压缩位图常驻数十 MB 内存。</summary>
    internal ShelfPng? ImagePngBytes { get; init; }

    /// <summary>直接注入的原始位图引用（只读访问，绝不触发 PNG 解码）。</summary>
    internal BitmapSource? RawImage => _rawImage;

    /// <summary>图片条目的原始像素尺寸（无需解码整图即可读取标题与指纹维度）。</summary>
    public int ImagePixelWidth { get; init; }

    public int ImagePixelHeight { get; init; }

    /// <summary>独立光栅化后的小尺寸冻结缩略图（不持有原始大图引用，供列表/横幅直接绘制）。</summary>
    public BitmapSource? Thumbnail { get; init; }

    /// <summary>是否持有可用图片负载（压缩 PNG 字节或直接注入的位图）。</summary>
    public bool HasImage => _rawImage is not null || ImagePngBytes is { Length: > 0 };

    /// <summary>
    /// 图片条目的完整分辨率位图（仅内存）。
    /// 压缩存储模式下按需从 <see cref="ImagePngBytes"/> 即时解码且不回写强引用字段，
    /// 复制或拖出结束后整图可立即被 GC 回收。
    /// </summary>
    public BitmapSource? Image
    {
        get => _rawImage ?? (ImagePngBytes is { Length: > 0 } ? ShelfStore.DecodePngBytes(ImagePngBytes) : null);
        init => _rawImage = value;
    }

    /// <summary>标准化 BGRA 像素指纹，忽略 DPI，保留透明度，用于历史去重。</summary>
    public string? ImageFingerprint { get; internal set; }

    /// <summary>懒生成的拖拽临时 PNG 文件路径（位于 Temp 目录，淘汰或移除时物理删除）。</summary>
    public string? DragTempPath { get; internal set; }

    /// <summary>
    /// 条目时间戳。新条目一律存 UTC（<see cref="DateTimeKind.Utc"/>）：本地时间在夏令时切换时会跳 1 小时，
    /// 过期判定会因此早/晚一小时。旧数据 / 测试注入的 Local 时间仍兼容，比较前统一折算成 UTC。
    /// 显示时用 <see cref="LocalAt"/>。
    /// </summary>
    public DateTime At { get; init; } = DateTime.UtcNow;

    /// <summary>用于界面显示的本地时间。</summary>
    public DateTime LocalAt => At.Kind == DateTimeKind.Utc ? At.ToLocalTime() : At;

    /// <summary>是否为暂存的临时物理文件（淘汰时需物理删除）。</summary>
    public bool IsTemporary { get; init; } = false;

    public bool IsExpired(DateTime? now = null) => IsExpired(now, Ttl);

    public bool IsExpired(DateTime? now, TimeSpan? ttl)
    {
        if (ttl is not { } limit) return false;
        var current = ToUtc(now ?? DateTime.UtcNow);
        return current - ToUtc(At) >= limit;
    }

    /// <summary>Utc 原样返回；Local / Unspecified 按本机时区折算为 UTC。</summary>
    internal static DateTime ToUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    internal const int MaxTitlePreviewChars = 160;

    public string Title => Kind switch
    {
        ShelfKind.File => Path.GetFileName(Text),
        ShelfKind.Image => ImagePixelWidth > 0 && ImagePixelHeight > 0
            ? $"{ImagePixelWidth} × {ImagePixelHeight}"
            : _rawImage is { } bmp
                ? $"{bmp.PixelWidth} × {bmp.PixelHeight}"
                : Loc.Island.ShelfImageTitleFallback,
        _ => ShelfStore.FormatSingleLinePreview(Text, MaxTitlePreviewChars, appendEllipsis: true),
    };

    public string Detail => Kind switch
    {
        ShelfKind.File => DescribeSize(),
        ShelfKind.Image => Loc.Island.ShelfImageDetail,
        _ => Loc.Island.ShelfTextDetail(Text.Length, LocalAt),
    };

    private string DescribeSize()
    {
        if (Text.StartsWith(@"\\", StringComparison.Ordinal))
            return LocalAt.ToString("HH:mm");
        try
        {
            if (Directory.Exists(Text)) return $"{Loc.Pick("Folder", "文件夹")} · {LocalAt:HH:mm}";
            var info = new FileInfo(Text);
            if (!info.Exists) return Loc.Island.ShelfFileMissing;
            var kb = info.Length / 1024.0;
            return kb >= 1024 ? $"{kb / 1024:0.#} MB · {LocalAt:HH:mm}" : $"{kb:0.#} KB · {LocalAt:HH:mm}";
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return LocalAt.ToString("HH:mm");
        }
    }
}

/// <summary>
/// 剪贴板历史 + 文件中转站的内存状态与落盘。
///
/// <para><b>UI 线程契约</b>：<see cref="Clipboard"/> 与 <see cref="Files"/> 是供 WPF 绑定/渲染使用的
/// <see cref="ObservableCollection{T}"/>，所有修改集合的公开方法（<see cref="AddText"/>、<see cref="AddImage"/>、
/// <see cref="AddClipboardFiles"/>、<see cref="AddFiles"/>、<see cref="Remove"/>、<see cref="ClearClipboard"/>、
/// <see cref="ClearFiles"/>、<see cref="EvictExpired"/>、<see cref="Load"/>）都应在 UI Dispatcher 线程
/// （或无 <see cref="Application.Current"/> 时的单线程测试宿主）上调用；<see cref="_gate"/> 负责同步内部状态与自复制标记，
/// 后台定时器则始终安全派发回 UI Dispatcher。</para>
///
/// 明确不做的事：**不联网**。这里没有任何 HttpClient，条目只在本机的
/// <c>shelf.json</c> 与内存之间流动 —— 用户要的就是"别传云端"。
/// </summary>
public sealed class ShelfStore : IDisposable
{
    public static readonly TimeSpan Ttl = ShelfEntry.Ttl;

    internal const int MaxClipboardText = 30;
    internal const int MaxClipboardImages = 10;
    internal const int MaxFiles = 100;
    /// <summary>单条剪贴板文本上限（512 KiB UTF-16 = 262,144 字符），超大文本跳过入库以防 UI 线程与 DPAPI/JSON 内存峰值。</summary>
    internal const int MaxClipboardTextBytes = 512 * 1024;
    internal const int MaxClipboardTextChars = MaxClipboardTextBytes / sizeof(char);
    /// <summary>单张剪贴板图片上限（最高 16 Mi 像素 / 4096×4096 像素面积，单边不超过 8192px）。</summary>
    internal const int MaxClipboardImageDimension = 8192;
    internal const long MaxClipboardImagePixels = 16L * 1024 * 1024;
    private const int MaxClipboardFileScan = 256;
    private const int ThumbnailMaxPixels = 96;
    private const int MaxTraversalDepth = 32;
    private const int MaxTraversalEntries = 10_000;
    private static readonly TimeSpan SelfCopyCooldown = TimeSpan.FromSeconds(2.5);

    internal static bool IsImageWithinLimits(int width, int height) =>
        width > 0
        && height > 0
        && width <= MaxClipboardImageDimension
        && height <= MaxClipboardImageDimension
        && (long)width * height <= MaxClipboardImagePixels;

    /// <summary>
    /// 以有界前缀生成单行预览，绝不在 UI 线程对数百 KB 整串执行 <c>ReplaceLineEndings</c> 分配。
    /// 裁剪前后空白、将所有行结束符归一化为单个空格；若有效内容超出 <paramref name="maxChars"/>，按需追加省略号。
    /// </summary>
    internal static string FormatSingleLinePreview(string? text, int maxChars, bool appendEllipsis)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0) return "";

        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        if (start >= text.Length) return "";

        var end = text.Length - 1;
        while (end > start && char.IsWhiteSpace(text[end])) end--;

        var slice = text.AsSpan(start, end - start + 1);
        var buf = maxChars <= 256
            ? stackalloc char[maxChars + 1]
            : new char[maxChars + 1];

        var written = 0;
        var truncated = false;
        for (var i = 0; i < slice.Length; i++)
        {
            var ch = slice[i];
            if (ch is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                if (ch == '\r' && i + 1 < slice.Length && slice[i + 1] == '\n') i++;
                ch = ' ';
            }

            if (written >= maxChars)
            {
                truncated = true;
                break;
            }

            buf[written++] = ch;
        }

        if (truncated && appendEllipsis)
            buf[written++] = '…';

        return new string(buf[..written]);
    }

    private readonly string _dataDir;
    private readonly string _dataPath;
    private readonly string _tempDir;
    private readonly Func<DateTime> _clock;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _cleanupTimer;
    private DateTime? _nextExpiryUtc;
    internal DateTime? NextExpiryUtc { get { lock (_gate) return _nextExpiryUtc; } }
    private long _lastEncodePeakBytes;
    internal static int DebugDecodePngCount;
    private readonly Lock _gate = new();

    internal readonly record struct ShelfMemory(
        long TextBytes,
        long LargestTextBytes,
        long ImagePngBytes,
        long ThumbnailBytes,
        long RawImageBytes,
        long LastEncodePeakBytes)
    {
        public const long LargeTextThresholdBytes = 512 * 1024;
        public const long LargeImagesThresholdBytes = 20 * 1024 * 1024;

        public long TotalImageBytes => ImagePngBytes + ThumbnailBytes + RawImageBytes;
        public bool LargeText => TextBytes >= LargeTextThresholdBytes;
        public bool LargeSingleText => LargestTextBytes >= LargeTextThresholdBytes;
        public bool LargeImages => TotalImageBytes >= LargeImagesThresholdBytes;
    }

    /// <summary>只读计量剪贴板内存占用（文字/PNG/缩略图/原图回退/上次编码峰值），不截断、不压缩、不触发 PNG 解码。</summary>
    internal ShelfMemory MeasureClipboardMemory()
    {
        static long BitmapBytes(BitmapSource? bmp)
        {
            if (bmp is null || bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0) return 0;
            var bits = Math.Max(1, bmp.Format.BitsPerPixel);
            var stride = ((long)bmp.PixelWidth * bits + 7) / 8;
            return stride * bmp.PixelHeight;
        }

        lock (_gate)
        {
            long textBytes = 0;
            long largestText = 0;
            long pngBytes = 0;
            long thumbBytes = 0;
            long rawBytes = 0;

            foreach (var entry in Clipboard)
            {
                if (entry.Kind == ShelfKind.Text)
                {
                    var len = (long)entry.Text.Length * sizeof(char);
                    textBytes += len;
                    if (len > largestText) largestText = len;
                }
                else if (entry.Kind == ShelfKind.Image)
                {
                    pngBytes += entry.ImagePngBytes?.Length ?? 0;
                    thumbBytes += BitmapBytes(entry.Thumbnail);
                    rawBytes += BitmapBytes(entry.RawImage);
                }
            }

            return new ShelfMemory(textBytes, largestText, pngBytes, thumbBytes, rawBytes, _lastEncodePeakBytes);
        }
    }
    private volatile bool _isDisposed;
    private TimeSpan? _clipboardTtl = Ttl;
    private TimeSpan? _filesTtl = Ttl;

    /// <summary>当前剪贴板历史保留时长；<c>null</c> 表示永不过期。</summary>
    public TimeSpan? ClipboardTtl { get { lock (_gate) return _clipboardTtl; } }

    /// <summary>当前文件中转站保留时长；<c>null</c> 表示不按定时淘汰（退出时清空）。</summary>
    public TimeSpan? FilesTtl { get { lock (_gate) return _filesTtl; } }

    /// <summary>
    /// 实时更新剪贴板历史与文件中转站的保留时长，并立即按新时长淘汰已超期条目。须在 UI 线程调用。
    /// </summary>
    public int SetRetention(TimeSpan? clipboardTtl, TimeSpan? filesTtl)
    {
        int removed;
        lock (_gate)
        {
            _clipboardTtl = clipboardTtl is { } ct && ct > TimeSpan.Zero ? ct : null;
            _filesTtl = filesTtl is { } ft && ft > TimeSpan.Zero ? ft : null;
            removed = EvictExpiredLocked(Now());
            if (removed > 0) SaveLocked();
            else ScheduleCleanupLocked(force: true);
        }

        if (removed > 0) RaiseChanged();
        return removed;
    }

    // ===== 防抖后台落盘 =====
    // 每次复制都同步写 shelf.json 会把磁盘 I/O 塞进 WM_CLIPBOARDUPDATE 处理里（UI 线程）。
    // 改为：_gate 内只拍一份快照，300ms 防抖后由线程池写盘；_writeGate 串行化写入，
    // 退出前 Flush() 同步写掉最后一份。
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(300);
    private readonly Timer _saveTimer;
    private readonly Lock _writeGate = new();
    private Persisted? _pendingSave;   // 受 _gate 保护
    // 首次读取被占用或异步初始加载进行中时，实时集合只有本次启动后的增量。恢复并合并前禁止整份覆盖。
    private bool _hasLoaded;
    private volatile bool _needsInitialRead;
    private int _asyncLoadInFlight;
    internal Action? BeforeDiskReadHookForTest { get; set; }
    internal Func<string, string>? ProtectTextForTest { get; set; }
    internal bool NeedsInitialReadForTest => _needsInitialRead;
    internal bool HasPendingSaveForTest { get { lock (_gate) return _pendingSave is not null; } }
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    internal TimeSpan RetryDelayForTest { get; set; } = RetryDelay;

    public string DataDir => _dataDir;
    public string DataPath => _dataPath;
    public string TempDir => _tempDir;

    /// <summary>内容变化时触发，面板据此重画。</summary>
    public event Action? Changed;

    public ObservableCollection<ShelfEntry> Clipboard { get; } = [];

    public ObservableCollection<ShelfEntry> Files { get; } = [];

    /// <summary>当前剪贴板历史条目数量（线程安全）。</summary>
    public int ClipboardCount
    {
        get
        {
            lock (_gate) return Clipboard.Count;
        }
    }

    /// <summary>当前文件中转站条目数量（线程安全）。</summary>
    public int FilesCount
    {
        get
        {
            lock (_gate) return Files.Count;
        }
    }

    /// <summary>
    /// 统计中转站本机落盘数据（<c>shelf.json</c>、损坏备份及本应用专属 <c>Temp</c>/<c>Staging</c> 目录）占用的总字节数。
    /// 绝不统计用户真实原始文件大小，且跳过多重解析点（只读、不抛异常）。
    /// </summary>
    public long GetStorageSizeBytes()
    {
        long total = 0;
        total += SafeFileLength(_dataPath);
        total += GetCorruptBackupSizeBytes();
        total += SafeDirectoryLength(_tempDir);
        total += SafeDirectoryLength(Path.Combine(_dataDir, "Staging"));
        return total;
    }

    // 只匹配 AtomicFile.BackupCorrupt 写出的三种名称，绝不按通配符删除同目录其他文件。
    private IEnumerable<string> CorruptBackups()
    {
        foreach (var path in Directory.EnumerateFiles(_dataDir, "shelf.json*.corrupt", SearchOption.TopDirectoryOnly))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
                @"\Ashelf\.json(?:\.[0-9]{17}(?:\.[0-9a-f]{32})?)?\.corrupt\z",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                yield return path;
        }
    }

    public long GetCorruptBackupSizeBytes()
    {
        long bytes = 0;
        try
        {
            foreach (var backup in CorruptBackups()) bytes += SafeFileLength(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diag.RecordSwallowed("ShelfStore", ex); }
        return bytes;
    }

    /// <summary>最近一次清空时未能删除的受管路径或备份数量。</summary>
    public int LastClearFailureCount { get; private set; }

    public bool TryClearCorruptBackups()
    {
        lock (_writeGate)
        {
            LastClearFailureCount = DeleteCorruptBackups();
            return LastClearFailureCount == 0;
        }
    }

    private int DeleteCorruptBackups()
    {
        var failures = 0;
        try
        {
            foreach (var backup in CorruptBackups())
            {
                try
                {
                    if ((File.GetAttributes(backup) & FileAttributes.ReparsePoint) != 0)
                    {
                        failures++;
                        continue;
                    }
                    File.Delete(backup);
                }
                catch (FileNotFoundException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Diag.RecordSwallowed("ShelfStore", ex);
                    failures++;
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            failures++;
        }
        return failures;
    }

    private static long SafeFileLength(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;
            return Math.Max(0L, info.Length);
        }
        catch (Exception swallowedEx)
        {
            Diag.RecordSwallowed("ShelfStore", swallowedEx);
            return 0;
        }
    }

    private static long SafeDirectoryLength(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return 0;
        try
        {
            var rootDir = new DirectoryInfo(dirPath);
            if (!rootDir.Exists || (rootDir.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;

            long total = 0;
            var visitedEntries = 0;
            var stack = new Stack<(DirectoryInfo Dir, int Depth)>();
            stack.Push((rootDir, 0));

            var enumOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                RecurseSubdirectories = false,
            };

            // 绝不使用 SearchOption.AllDirectories：它会穿透子目录联接点把外部文件算进本地统计。
            // 改用受深度与条目数上限约束的显式栈遍历，进入子目录与累计文件前均检查 ReparsePoint。
            while (stack.Count > 0 && visitedEntries < MaxTraversalEntries)
            {
                var (current, depth) = stack.Pop();
                try
                {
                    current.Refresh();
                    if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    foreach (var entry in current.EnumerateFileSystemInfos("*", enumOptions))
                    {
                        if (++visitedEntries > MaxTraversalEntries)
                            break;

                        try
                        {
                            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                                continue;

                            if (entry is DirectoryInfo subDir)
                            {
                                if (depth + 1 <= MaxTraversalDepth)
                                    stack.Push((subDir, depth + 1));
                            }
                            else if (entry is FileInfo file)
                            {
                                total += Math.Max(0L, file.Length);
                            }
                        }
                        catch (Exception ex)
                        {
                            Diag.RecordSwallowed("ShelfStore", ex);
                            // 单个条目权限不足或并发被删时跳过，不影响其余统计
                        }
                    }
                }
                catch (Exception ex)
                {
                    Diag.RecordSwallowed("ShelfStore", ex);
                    // 单个目录权限不足或枚举失败时跳过
                }
            }

            return total;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return 0;
        }
    }

    // 岛内点一行"复制"时，自己写进剪贴板的那一份。ClipboardProvider 随后会收到
    // WM_CLIPBOARDUPDATE 并调 AddText/AddImage —— 不认出来的话会再记一条重复的，
    // 列表还会在指针底下重排。短冷却窗内同指纹/同内容的重复回声都会被吸收；
    // 一旦期间出现不同内容则立刻放行。全部读写受 _gate 保护。
    private ShelfKind? _selfCopyKind;
    private string? _selfCopyText;
    private bool _selfCopyImage;
    private string? _selfCopyImageFingerprint;
    private string[]? _selfCopyFiles;
    private DateTime _selfCopyAt;

    public ShelfStore(string? customDataDir = null, Func<DateTime>? clock = null)
    {
        _dataDir = customDataDir ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shima");
        _dataPath = Path.Combine(_dataDir, "shelf.json");
        _tempDir = Path.Combine(_dataDir, "Temp");
        _clock = clock ?? (static () => DateTime.Now);

        // DispatcherTimer 只排一个 UI 回调，重排或退出时 Stop 会撤销尚未执行的操作。
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _cleanupTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
        _cleanupTimer.Tick += OnCleanupTick;
        _saveTimer = new Timer(static s => ((ShelfStore)s!).WritePendingSave(fromTimer: true), this, Timeout.Infinite, Timeout.Infinite);
    }

    private DateTime Now() => _clock();

    private DateTime UtcNow() => ShelfEntry.ToUtc(_clock());

    private void ScheduleCleanupLocked(bool force = false)
    {
        if (_isDisposed) return;

        DateTime? next = null;
        void Consider(ObservableCollection<ShelfEntry> entries, TimeSpan? ttl)
        {
            if (ttl is not { } limit) return;
            foreach (var entry in entries)
            {
                var at = ShelfEntry.ToUtc(entry.At);
                // 超出 DateTime 表示范围的截止时间不可能满足 IsExpired。
                if (limit > DateTime.MaxValue - at) continue;
                var deadline = at + limit;
                if (next is null || deadline < next.Value) next = deadline;
            }
        }

        Consider(Clipboard, _clipboardTtl);
        Consider(Files, _filesTtl);
        if (!force && next == _nextExpiryUtc && _cleanupTimer.IsEnabled) return;
        _cleanupTimer.Stop();
        _nextExpiryUtc = next;
        if (next is null) return;

        // DispatcherTimer 仅支持 int 毫秒。长保留期分段重算，亚毫秒向上取整。
        var delay = Math.Clamp(Math.Ceiling((next.Value - UtcNow()).TotalMilliseconds), 1, int.MaxValue);
        _cleanupTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _cleanupTimer.Start();
    }

    private void OnCleanupTick(object? sender, EventArgs args)
    {
        // 先停表，再按当前时钟、当前 TTL 核对，旧截止时间不能触发提前删除。
        _cleanupTimer.Stop();
        EvictExpired();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _cleanupTimer.Stop();
            _cleanupTimer.Tick -= OnCleanupTick;
            _nextExpiryUtc = null;

            foreach (var entry in Clipboard)
            {
                TryDeleteDragTempFile(entry);
            }
            SweepStaleClipTempFilesLocked(Now());
        }

        // 把防抖中尚未写盘的最后一份同步落盘
        Flush();
        _saveTimer.Dispose();
    }

    private void RaiseChanged()
    {
        lock (_gate)
        {
            if (_isDisposed) return;
            // 图片新增、成功清空和加载也会经过这里，即使它们无需防抖保存。
            ScheduleCleanupLocked();
        }
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher is { } dispatcher
            && !dispatcher.HasShutdownStarted
            && !dispatcher.HasShutdownFinished
            && dispatcher.Thread.IsAlive
            && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(() =>
            {
                if (!_isDisposed) Changed?.Invoke();
            });
        }
        else
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// 以像素宽高与标准化 BGRA 计算历史指纹。仅在识别自身写回时忽略 CF_DIB 可能改写的透明通道。
    /// </summary>
    internal static string? ComputeImageFingerprint(BitmapSource? image, bool ignoreAlpha = false)
    {
        if (image is null) return null;
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        if (width <= 0 || height <= 0) return null;

        try
        {
            BitmapSource normalized = image;
            if (image.Format != PixelFormats.Bgra32 && image.Format != PixelFormats.Bgr32)
            {
                var converted = new FormatConvertedBitmap();
                converted.BeginInit();
                converted.Source = image;
                converted.DestinationFormat = PixelFormats.Bgra32;
                converted.EndInit();
                if (converted.CanFreeze) converted.Freeze();
                normalized = converted;
            }

            const int stripMaxRows = 64;
            var stride = checked(width * 4);
            var stripRows = Math.Min(stripMaxRows, height);
            var buffer = new byte[checked(stride * stripRows)];

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> dims = stackalloc byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(dims[..4], width);
            BinaryPrimitives.WriteInt32LittleEndian(dims[4..], height);
            hasher.AppendData(dims);

            for (var y = 0; y < height; y += stripMaxRows)
            {
                var rows = Math.Min(stripMaxRows, height - y);
                var byteCount = rows * stride;
                normalized.CopyPixels(new Int32Rect(0, y, width, rows), buffer, stride, 0);

                // Bgr32 最后一字节是填充，历史中按不透明处理。
                if (ignoreAlpha || normalized.Format == PixelFormats.Bgr32)
                {
                    var alpha = ignoreAlpha ? (byte)0 : byte.MaxValue;
                    for (var i = 3; i < byteCount; i += 4) buffer[i] = alpha;
                }

                hasher.AppendData(buffer.AsSpan(0, byteCount));
            }

            return Convert.ToHexString(hasher.GetHashAndReset());
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return null;
        }
    }

    /// <summary>
    /// 岛内即将把这条写回剪贴板：在冷却窗内吸收对应的回声变化而不重复入库。
    /// 线程安全（受 <see cref="_gate"/> 保护）。
    /// </summary>
    public void MarkSelfCopy(ShelfEntry entry) => MarkSelfCopy(entry, decodedImage: null);

    internal void MarkSelfCopy(ShelfEntry entry, BitmapSource? decodedImage)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string? imgFingerprint = null;
        if (entry.Kind == ShelfKind.Image && entry.HasImage)
        {
            imgFingerprint = ComputeImageFingerprint(decodedImage ?? entry.RawImage ?? entry.Image, ignoreAlpha: true);
        }

        lock (_gate)
        {
            _selfCopyKind = entry.Kind;
            _selfCopyText = entry.Kind == ShelfKind.Text ? entry.Text : null;
            _selfCopyImage = entry.Kind == ShelfKind.Image;
            _selfCopyImageFingerprint = entry.Kind == ShelfKind.Image ? imgFingerprint : null;
            // 文件条目：记下完整路径集合，剪贴板回读时按集合比对（顺序无关）
            _selfCopyFiles = entry.Kind == ShelfKind.File && !string.IsNullOrWhiteSpace(entry.Text)
                ? [entry.Text]
                : null;
            _selfCopyAt = UtcNow();
        }
    }

    private void ClearSelfCopyLocked()
    {
        _selfCopyKind = null;
        _selfCopyText = null;
        _selfCopyImage = false;
        _selfCopyImageFingerprint = null;
        _selfCopyFiles = null;
    }

    internal bool ConsumeSelfCopy(string? text, bool image, string[]? files = null, string? imageFingerprint = null)
    {
        lock (_gate)
        {
            return ConsumeSelfCopyLocked(text, image, files, imageFingerprint);
        }
    }

    private bool IsSelfCopyMatchPeekLocked(bool image, string? imageFingerprint, DateTime nowUtc)
    {
        if (_selfCopyKind is null) return false;
        if (nowUtc - _selfCopyAt > SelfCopyCooldown) return false;
        if (!image || _selfCopyKind != ShelfKind.Image || !_selfCopyImage) return false;
        if (_selfCopyImageFingerprint is not null && imageFingerprint is not null)
            return string.Equals(_selfCopyImageFingerprint, imageFingerprint, StringComparison.Ordinal);
        return true;
    }

    private bool ConsumeSelfCopyLocked(string? text, bool image, string[]? files = null, string? imageFingerprint = null, DateTime? nowUtcOverride = null)
    {
        if (_selfCopyKind is null) return false;
        var nowUtc = nowUtcOverride ?? UtcNow();
        if (nowUtc - _selfCopyAt > SelfCopyCooldown)
        {
            ClearSelfCopyLocked();
            return false;
        }

        // 文件优先：剪贴板里同时带 FileDrop 和文本时不能被当成文字那一条消费掉
        if (files is { Length: > 0 })
        {
            if (_selfCopyKind == ShelfKind.File
                && _selfCopyFiles is { Length: > 0 }
                && files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .SequenceEqual(_selfCopyFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)))
            {
                return true;
            }

            ClearSelfCopyLocked();
            return false;
        }

        if (image)
        {
            if (_selfCopyKind == ShelfKind.Image && _selfCopyImage)
            {
                if (_selfCopyImageFingerprint is not null && imageFingerprint is not null)
                {
                    if (string.Equals(_selfCopyImageFingerprint, imageFingerprint, StringComparison.Ordinal))
                    {
                        // 保持指纹标记至冷却窗过期或捕获到不同图片，吸收同一张图的多次 WM_CLIPBOARDUPDATE 回声
                        return true;
                    }

                    ClearSelfCopyLocked();
                    return false;
                }

                ClearSelfCopyLocked();
                return true;
            }

            ClearSelfCopyLocked();
            return false;
        }

        if (_selfCopyKind == ShelfKind.Text && _selfCopyText is not null && text is not null)
        {
            if (string.Equals(_selfCopyText, text, StringComparison.Ordinal))
            {
                return true;
            }
        }

        ClearSelfCopyLocked();
        return false;
    }

    // ===== 剪贴板 =====

    /// <summary>
    /// 记一条文字。和最新一条相同就忽略（连续复制同一段不该刷屏）；
    /// 与更早的某条相同，就把那条挪到最前面，而不是再存一份。
    /// 须在 UI 线程调用。
    /// </summary>
    public void AddText(string text) => _ = TryAddText(text);

    internal bool TryAddText(string text)
    {
        bool changed;
        var absorbedAsSelfCopy = false;

        lock (_gate)
        {
            var now = Now();
            changed = EvictExpiredLocked(now) > 0;

            if (string.IsNullOrEmpty(text) || text.Length > MaxClipboardTextChars || string.IsNullOrWhiteSpace(text))
            {
                if (text is { Length: > MaxClipboardTextChars }) ClearSelfCopyLocked();
                if (changed) SaveLocked();
                absorbedAsSelfCopy = true;
            }
            else if (ConsumeSelfCopyLocked(text, image: false))
            {
                if (changed) SaveLocked();
                absorbedAsSelfCopy = true;
            }
            else if (Clipboard.Count > 0 && Clipboard[0].Kind == ShelfKind.Text && Clipboard[0].Text == text)
            {
                if (changed) SaveLocked();
            }
            else
            {
                for (var i = Clipboard.Count - 1; i > 0; i--)
                {
                    if (Clipboard[i].Kind == ShelfKind.Text && Clipboard[i].Text == text) Clipboard.RemoveAt(i);
                }

                Clipboard.Insert(0, new ShelfEntry { Kind = ShelfKind.Text, Text = text, At = ShelfEntry.ToUtc(now) });
                TrimClipboardLocked();
                SaveLocked();
                changed = true;
            }
        }

        if (changed) RaiseChanged();
        return !absorbedAsSelfCopy;
    }

    /// <summary>将位图无损编码为 64 KiB 分块内存 PNG（避免 LOH 翻倍拷贝）；失败返回 <c>null</c>。</summary>
    internal static ShelfPng? EncodePngBytes(BitmapSource? image, out long peakBufferBytes)
    {
        return ShelfPng.Encode(image, out peakBufferBytes);
    }

    internal static ShelfPng? EncodePngBytes(BitmapSource? image) => EncodePngBytes(image, out _);

    /// <summary>从内存 PNG 分块解码为冻结的 <see cref="BitmapImage"/>；可指定缩略解码边长以省去整图光栅化。</summary>
    internal static BitmapSource? DecodePngBytes(
        ShelfPng? pngBytes,
        int? decodePixelWidth = null,
        int? decodePixelHeight = null)
    {
        if (pngBytes is null || pngBytes.Length == 0) return null;
        Interlocked.Increment(ref DebugDecodePngCount);
        try
        {
            using var stream = pngBytes.OpenRead();
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            if (decodePixelWidth is { } dw && dw > 0) bmp.DecodePixelWidth = dw;
            if (decodePixelHeight is { } dh && dh > 0) bmp.DecodePixelHeight = dh;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return null;
        }
    }

    /// <summary>直接从 PNG 分块按目标缩略像素解码，生成零原图引用的独立冻结缩略图。</summary>
    internal static BitmapSource? CreateThumbnailFromPng(
        ShelfPng pngBytes,
        int pixelWidth,
        int pixelHeight,
        int maxDimension = ThumbnailMaxPixels)
    {
        if (pixelWidth <= maxDimension && pixelHeight <= maxDimension)
            return DecodePngBytes(pngBytes);

        return pixelWidth >= pixelHeight
            ? DecodePngBytes(pngBytes, decodePixelWidth: maxDimension)
            : DecodePngBytes(pngBytes, decodePixelHeight: maxDimension);
    }

    /// <summary>
    /// 把任意位图缩放并拷贝为完全独立的新 <see cref="BitmapSource"/>（绝不经 <see cref="TransformedBitmap"/> 链住原大图）。
    /// </summary>
    internal static BitmapSource? CreateRasterizedThumbnail(BitmapSource? source, int maxDimension = ThumbnailMaxPixels)
    {
        if (source is null || source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;
        try
        {
            var maxSide = Math.Max(source.PixelWidth, source.PixelHeight);
            var scale = maxSide > maxDimension ? (double)maxDimension / maxSide : 1.0;
            BitmapSource rasterSource = scale < 1.0
                ? new TransformedBitmap(source, new ScaleTransform(scale, scale))
                : source;

            var targetW = Math.Max(1, rasterSource.PixelWidth);
            var targetH = Math.Max(1, rasterSource.PixelHeight);
            var format = rasterSource.Format;
            if (format.BitsPerPixel <= 0 || (format.BitsPerPixel % 8) != 0)
            {
                var converted = new FormatConvertedBitmap();
                converted.BeginInit();
                converted.Source = rasterSource;
                converted.DestinationFormat = PixelFormats.Pbgra32;
                converted.EndInit();
                rasterSource = converted;
                format = PixelFormats.Pbgra32;
                targetW = Math.Max(1, rasterSource.PixelWidth);
                targetH = Math.Max(1, rasterSource.PixelHeight);
            }

            var bpp = Math.Max(1, format.BitsPerPixel / 8);
            var stride = checked(targetW * bpp);
            var pixels = new byte[checked(stride * targetH)];
            rasterSource.CopyPixels(pixels, stride, 0);

            var independent = BitmapSource.Create(
                targetW, targetH, 96, 96, format, rasterSource.Palette, pixels, stride);
            independent.Freeze();
            return independent;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return null;
        }
    }

    /// <summary>
    /// 记一张图片（只在内存，不落盘）。按标准化像素指纹去重：
    /// 栈顶相同跳过；更早条目相同则刷新置顶；自复制冷却窗内同指纹回声全部吸收。
    /// 存入时自动转为无损内存 PNG 字节 + 96px 独立缩略图，释放 21MB 级原始像素缓冲。
    /// 须在 UI 线程调用。
    /// </summary>
    public void AddImage(BitmapSource image) => _ = TryAddImage(image, out _);

    internal bool TryAddImage(BitmapSource image) => TryAddImage(image, out _);

    internal bool TryAddImage(BitmapSource image, out BitmapSource? thumbnail)
    {
        ArgumentNullException.ThrowIfNull(image);

        var pixelWidth = image.PixelWidth;
        var pixelHeight = image.PixelHeight;
        if (!IsImageWithinLimits(pixelWidth, pixelHeight))
        {
            lock (_gate) ClearSelfCopyLocked();
            thumbnail = null;
            return false;
        }

        bool checkEcho;
        lock (_gate) checkEcho = _selfCopyImage;
        var echoFingerprint = checkEcho ? ComputeImageFingerprint(image, ignoreAlpha: true) : null;
        var fingerprint = ComputeImageFingerprint(image);
        bool evicted;
        ShelfPng? reusedPngBytes = null;
        BitmapSource? reusedThumb = null;
        var needEncode = false;

        lock (_gate)
        {
            var now = Now();
            evicted = EvictExpiredLocked(now) > 0;
            if (evicted) SaveLocked();

            if (ConsumeSelfCopyLocked(null, image: true, imageFingerprint: echoFingerprint))
            {
                thumbnail = null;
                goto DoneRejected;
            }

            if (fingerprint is not null
                && Clipboard.Count > 0
                && Clipboard[0].Kind == ShelfKind.Image
                && string.Equals(Clipboard[0].ImageFingerprint, fingerprint, StringComparison.Ordinal))
            {
                // 最新一条已是同一张图片，不重复插入
                thumbnail = Clipboard[0].Thumbnail ?? CreateRasterizedThumbnail(image);
                goto DoneTopMatch;
            }

            if (fingerprint is not null)
            {
                for (var i = Clipboard.Count - 1; i > 0; i--)
                {
                    var existing = Clipboard[i];
                    if (existing.Kind == ShelfKind.Image
                        && string.Equals(existing.ImageFingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        reusedPngBytes ??= existing.ImagePngBytes;
                        reusedThumb ??= existing.Thumbnail;
                        break;
                    }
                }
            }

            needEncode = reusedPngBytes is null;
        }

        // 在锁外完成 PNG 无损压缩与 96px 缩略图生成（优先直接从已有位图光栅化，省去二次 PNG 解码）
        long encodePeak = 0;
        var pngBytes = needEncode ? EncodePngBytes(image, out encodePeak) : reusedPngBytes;
        thumbnail = reusedThumb
            ?? CreateRasterizedThumbnail(image)
            ?? (pngBytes is { Length: > 0 }
                ? CreateThumbnailFromPng(pngBytes, pixelWidth, pixelHeight)
                : null);

        lock (_gate)
        {
            if (needEncode) _lastEncodePeakBytes = encodePeak;
            var now = Now();
            if (EvictExpiredLocked(now) > 0)
            {
                evicted = true;
                SaveLocked();
            }

            string? reusedTempPath = null;
            if (fingerprint is not null)
            {
                for (var i = Clipboard.Count - 1; i > 0; i--)
                {
                    var existing = Clipboard[i];
                    if (existing.Kind == ShelfKind.Image
                        && string.Equals(existing.ImageFingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        if (reusedTempPath is null
                            && !string.IsNullOrWhiteSpace(existing.DragTempPath)
                            && File.Exists(existing.DragTempPath))
                        {
                            reusedTempPath = existing.DragTempPath;
                        }
                        else
                        {
                            TryDeleteDragTempFile(existing);
                        }

                        Clipboard.RemoveAt(i);
                    }
                }
            }

            var entry = pngBytes is { Length: > 0 }
                ? new ShelfEntry
                {
                    Kind = ShelfKind.Image,
                    ImagePngBytes = pngBytes,
                    ImagePixelWidth = pixelWidth,
                    ImagePixelHeight = pixelHeight,
                    Thumbnail = thumbnail,
                    ImageFingerprint = fingerprint,
                    DragTempPath = reusedTempPath,
                    At = ShelfEntry.ToUtc(now),
                }
                : new ShelfEntry
                {
                    Kind = ShelfKind.Image,
                    Image = image,
                    ImagePixelWidth = pixelWidth,
                    ImagePixelHeight = pixelHeight,
                    Thumbnail = thumbnail,
                    ImageFingerprint = fingerprint,
                    DragTempPath = reusedTempPath,
                    At = ShelfEntry.ToUtc(now),
                };

            Clipboard.Insert(0, entry);
            TrimClipboardLocked();
        }

        RaiseChanged();
        return true;

    DoneRejected:
        if (evicted) RaiseChanged();
        return false;

    DoneTopMatch:
        if (evicted) RaiseChanged();
        return true;
    }

    /// <summary>
    /// 异步图片摄取：先在 UI 线程校验尺寸上限并冻结 <see cref="BitmapSource"/>，
    /// 将耗时的像素指纹计算、无损 PNG 编码与缩略图光栅化卸载到后台线程池，再切回 UI Dispatcher 安全提交。
    /// </summary>
    internal async Task<(bool Added, BitmapSource? Thumbnail)> TryAddImageAsync(
        BitmapSource image,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_isDisposed || ct.IsCancellationRequested) return (false, null);

        var pixelWidth = image.PixelWidth;
        var pixelHeight = image.PixelHeight;
        if (!IsImageWithinLimits(pixelWidth, pixelHeight))
        {
            lock (_gate) ClearSelfCopyLocked();
            return (false, null);
        }

        if (image.CanFreeze && !image.IsFrozen) image.Freeze();
        if (!image.IsFrozen)
        {
            var syncOk = TryAddImage(image, out var syncThumb);
            return (syncOk, syncThumb);
        }

        bool checkEcho;
        DateTime capturedNowUtc;
        lock (_gate)
        {
            if (_isDisposed) return (false, null);
            checkEcho = _selfCopyImage;
            capturedNowUtc = UtcNow();
        }

        var prepared = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var echoFp = checkEcho ? ComputeImageFingerprint(image, ignoreAlpha: true) : null;
            var fp = ComputeImageFingerprint(image);

            ShelfPng? reusedPng = null;
            BitmapSource? reusedThumb = null;
            var needEncode = true;

            lock (_gate)
            {
                if (_isDisposed)
                    return (Abort: true, EchoMatched: false, TopMatched: false, Fingerprint: fp, EchoFingerprint: echoFp, Png: (ShelfPng?)null, Thumb: (BitmapSource?)null, EncodePeak: 0L);

                if (IsSelfCopyMatchPeekLocked(image: true, imageFingerprint: echoFp, nowUtc: capturedNowUtc))
                    return (Abort: false, EchoMatched: true, TopMatched: false, Fingerprint: fp, EchoFingerprint: echoFp, Png: (ShelfPng?)null, Thumb: (BitmapSource?)null, EncodePeak: 0L);

                if (fp is not null
                    && Clipboard.Count > 0
                    && Clipboard[0].Kind == ShelfKind.Image
                    && string.Equals(Clipboard[0].ImageFingerprint, fp, StringComparison.Ordinal))
                {
                    return (Abort: false, EchoMatched: false, TopMatched: true, Fingerprint: fp, EchoFingerprint: echoFp, Png: (ShelfPng?)null, Thumb: Clipboard[0].Thumbnail, EncodePeak: 0L);
                }

                if (fp is not null)
                {
                    for (var i = Clipboard.Count - 1; i > 0; i--)
                    {
                        var existing = Clipboard[i];
                        if (existing.Kind == ShelfKind.Image
                            && string.Equals(existing.ImageFingerprint, fp, StringComparison.Ordinal))
                        {
                            reusedPng ??= existing.ImagePngBytes;
                            reusedThumb ??= existing.Thumbnail;
                            break;
                        }
                    }
                }

                needEncode = reusedPng is null;
            }

            ct.ThrowIfCancellationRequested();
            long encodePeak = 0;
            var png = needEncode ? EncodePngBytes(image, out encodePeak) : reusedPng;
            var thumb = reusedThumb
                ?? CreateRasterizedThumbnail(image)
                ?? (png is { Length: > 0 } ? CreateThumbnailFromPng(png, pixelWidth, pixelHeight) : null);

            return (Abort: false, EchoMatched: false, TopMatched: false, Fingerprint: fp, EchoFingerprint: echoFp, Png: png, Thumb: thumb, EncodePeak: encodePeak);
        }, ct).ConfigureAwait(false);

        if (prepared.Abort || _isDisposed || ct.IsCancellationRequested)
            return (false, null);

        (bool Added, BitmapSource? Thumbnail) CommitOnUi()
        {
            if (_isDisposed || ct.IsCancellationRequested) return (false, null);

            var evicted = false;
            var inserted = false;
            var rejected = false;
            var topMatched = false;
            BitmapSource? finalThumb = prepared.Thumb;
            ShelfPng? pngToStore = prepared.Png;
            var encodePeak = prepared.EncodePeak;

            lock (_gate)
            {
                if (_isDisposed) return (false, null);
                var now = Now();
                evicted = EvictExpiredLocked(now) > 0;
                if (evicted) SaveLocked();

                if (ConsumeSelfCopyLocked(null, image: true, imageFingerprint: prepared.EchoFingerprint, nowUtcOverride: capturedNowUtc))
                {
                    rejected = true;
                }
                else if (prepared.Fingerprint is not null
                    && Clipboard.Count > 0
                    && Clipboard[0].Kind == ShelfKind.Image
                    && string.Equals(Clipboard[0].ImageFingerprint, prepared.Fingerprint, StringComparison.Ordinal))
                {
                    finalThumb ??= Clipboard[0].Thumbnail ?? CreateRasterizedThumbnail(image);
                    topMatched = true;
                }
                else
                {
                    string? reusedTempPath = null;
                    if (prepared.Fingerprint is not null)
                    {
                        for (var i = Clipboard.Count - 1; i > 0; i--)
                        {
                            var existing = Clipboard[i];
                            if (existing.Kind == ShelfKind.Image
                                && string.Equals(existing.ImageFingerprint, prepared.Fingerprint, StringComparison.Ordinal))
                            {
                                pngToStore ??= existing.ImagePngBytes;
                                finalThumb ??= existing.Thumbnail;
                                if (reusedTempPath is null
                                    && !string.IsNullOrWhiteSpace(existing.DragTempPath)
                                    && File.Exists(existing.DragTempPath))
                                {
                                    reusedTempPath = existing.DragTempPath;
                                }
                                else
                                {
                                    TryDeleteDragTempFile(existing);
                                }

                                Clipboard.RemoveAt(i);
                            }
                        }
                    }

                    if (pngToStore is null && (prepared.TopMatched || prepared.EchoMatched))
                    {
                        pngToStore = EncodePngBytes(image, out encodePeak);
                        finalThumb ??= CreateRasterizedThumbnail(image)
                            ?? (pngToStore is { Length: > 0 } ? CreateThumbnailFromPng(pngToStore, pixelWidth, pixelHeight) : null);
                    }

                    if (pngToStore is not null && encodePeak > 0)
                        _lastEncodePeakBytes = encodePeak;

                    var entry = pngToStore is { Length: > 0 }
                        ? new ShelfEntry
                        {
                            Kind = ShelfKind.Image,
                            ImagePngBytes = pngToStore,
                            ImagePixelWidth = pixelWidth,
                            ImagePixelHeight = pixelHeight,
                            Thumbnail = finalThumb,
                            ImageFingerprint = prepared.Fingerprint,
                            DragTempPath = reusedTempPath,
                            At = ShelfEntry.ToUtc(now),
                        }
                        : new ShelfEntry
                        {
                            Kind = ShelfKind.Image,
                            Image = image,
                            ImagePixelWidth = pixelWidth,
                            ImagePixelHeight = pixelHeight,
                            Thumbnail = finalThumb,
                            ImageFingerprint = prepared.Fingerprint,
                            DragTempPath = reusedTempPath,
                            At = ShelfEntry.ToUtc(now),
                        };

                    Clipboard.Insert(0, entry);
                    TrimClipboardLocked();
                    inserted = true;
                }
            }

            if (inserted || evicted) RaiseChanged();
            if (rejected) return (false, null);
            return (inserted || topMatched, finalThumb);
        }

        if (_dispatcher.CheckAccess())
            return CommitOnUi();
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished || !_dispatcher.Thread.IsAlive)
            return (false, null);

        return await _dispatcher.InvokeAsync(CommitOnUi, DispatcherPriority.Normal, ct).Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 记一组从系统剪贴板复制的文件（剪贴板历史页也能拖出来用）。
    /// 与 Files 页相互独立：这里记的是"用户复制过什么"，Files 页记的是"用户拖进来什么"。
    /// 须在 UI 线程调用。
    /// </summary>
    public void AddClipboardFiles(IEnumerable<string> paths) => _ = TryAddClipboardFiles(paths);

    internal bool TryAddClipboardFiles(IEnumerable<string> paths)
    {
        bool evicted;
        var added = 0;
        var absorbedAsSelfCopy = false;

        var rawPaths = paths as IReadOnlyList<string> ?? paths.ToList();
        var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selected = new List<string>(Math.Min(rawPaths.Count, MaxClipboardText));
        var checkedLocal = 0;

        // 从尾部反向收集最多 MaxClipboardText 条去重有效路径（与旧版逐条 Insert(0) 后裁剪结果一致）：
        // UNC (\\) 路径跳过同步 File.Exists/Directory.Exists，避免卡死 UI 线程；HashSet O(N) 去重并提前截断。
        for (var i = rawPaths.Count - 1; i >= 0 && selected.Count < MaxClipboardText; i--)
        {
            var path = rawPaths[i];
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!selectedSet.Add(path)) continue;

            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                selected.Add(path);
            }
            else if (checkedLocal < MaxClipboardFileScan)
            {
                checkedLocal++;
                if (File.Exists(path) || Directory.Exists(path))
                    selected.Add(path);
            }
        }

        lock (_gate)
        {
            var now = Now();
            evicted = EvictExpiredLocked(now) > 0;

            if (selected.Count == 0)
            {
                if (evicted) SaveLocked();
                absorbedAsSelfCopy = true;
            }
            else if (ConsumeSelfCopyLocked(null, image: false, files: [.. selected]))
            {
                if (evicted) SaveLocked();
                absorbedAsSelfCopy = true;
            }
            else if (selected.Count == 1
                && Clipboard.Count > 0
                && Clipboard[0].Kind == ShelfKind.File
                && string.Equals(Clipboard[0].Text, selected[0], StringComparison.OrdinalIgnoreCase))
            {
                if (evicted) SaveLocked();
            }
            else
            {
                var keepSet = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
                for (var i = Clipboard.Count - 1; i >= 0; i--)
                {
                    if (Clipboard[i].Kind == ShelfKind.File && keepSet.Contains(Clipboard[i].Text))
                        Clipboard.RemoveAt(i);
                }

                for (var i = 0; i < selected.Count; i++)
                {
                    var path = selected[i];
                    Clipboard.Insert(i, new ShelfEntry
                    {
                        Kind = ShelfKind.File,
                        Text = path,
                        IsTemporary = IsTemporaryPath(path),
                        At = ShelfEntry.ToUtc(now),
                    });
                    added++;
                }

                if (added > 0)
                {
                    TrimClipboardLocked();
                    SaveLocked();
                }
                else if (evicted)
                {
                    SaveLocked();
                }
            }
        }

        if (evicted || added > 0) RaiseChanged();
        return !absorbedAsSelfCopy;
    }

    /// <summary>
    /// 清空剪贴板历史，先同步落盘确认成功后再清理内存与关联临时文件（绝不删除磁盘上的用户真实文件）。
    /// 须在 UI 线程调用；若落盘失败则返回 <c>false</c> 并保留内存状态以便重试。
    /// </summary>
    public bool TryClearClipboard() =>
        TryClearCore(clearClipboard: true, clearFiles: false, nameof(TryClearClipboard), out _);

    /// <summary>清空剪贴板历史并删除相关临时文件（绝不删除磁盘上的用户真实文件）。须在 UI 线程调用。</summary>
    public void ClearClipboard() => _ = TryClearClipboard();

    // ===== 文件 =====

    /// <summary>向文件中转页添加文件条目。须在 UI 线程调用。</summary>
    public void AddFiles(IEnumerable<string> paths, bool? isTemporary = null)
    {
        bool evicted;
        var added = 0;

        lock (_gate)
        {
            var now = Now();
            evicted = EvictExpiredLocked(now) > 0;

            var existing = new HashSet<string>(Files.Count, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Files.Count; i++)
                existing.Add(Files[i].Text);

            // O(N) HashSet 去重并只保留最后 MaxFiles 条新增项，避免海量拖入触发 O(N^2) 扫描与 UI 卡顿
            var pending = new Queue<string>(Math.Min(MaxFiles, 16));
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!existing.Add(path)) continue;
                if (pending.Count == MaxFiles) pending.Dequeue();
                pending.Enqueue(path);
            }

            if (pending.Count > 0)
            {
                var toInsert = pending.ToArray();
                var insertAt = 0;
                for (var i = toInsert.Length - 1; i >= 0; i--)
                {
                    var path = toInsert[i];
                    var temp = isTemporary ?? IsTemporaryPath(path);
                    Files.Insert(insertAt++, new ShelfEntry
                    {
                        Kind = ShelfKind.File,
                        Text = path,
                        IsTemporary = temp,
                        At = ShelfEntry.ToUtc(now)
                    });
                    added++;
                }

                TrimListLocked(Files, MaxFiles);
                SaveLocked();
            }
            else if (evicted)
            {
                SaveLocked();
            }
        }

        if (evicted || added > 0) RaiseChanged();
    }

    /// <summary>移除指定条目并清理关联临时文件（含图片拖拽 PNG）。须在 UI 线程调用。</summary>
    public void Remove(ShelfEntry entry)
    {
        bool evicted;
        bool removed;

        lock (_gate)
        {
            evicted = EvictExpiredLocked(Now()) > 0;
            removed = Clipboard.Remove(entry) | Files.Remove(entry);
            if (removed)
            {
                TryDeletePhysicalFile(entry);
                SaveLocked();
            }
            else if (evicted)
            {
                SaveLocked();
            }
        }

        if (evicted || removed) RaiseChanged();
    }

    /// <summary>
    /// 清空中转文件列表，先同步落盘确认成功后再清理内存与关联临时文件（绝不删除磁盘上的用户真实文件）。
    /// 须在 UI 线程调用；若落盘失败则返回 <c>false</c> 并保留内存状态以便重试。
    /// </summary>
    public bool TryClearFiles() =>
        TryClearCore(clearClipboard: false, clearFiles: true, nameof(TryClearFiles), out _);

    /// <summary>清空文件中转页并清理关联临时文件（绝不删除磁盘上的用户真实文件）。须在 UI 线程调用。</summary>
    public int ClearFiles() =>
        TryClearCore(clearClipboard: false, clearFiles: true, nameof(ClearFiles), out var clearedCount)
            ? clearedCount
            : 0;

    /// <summary>
    /// 同时清空剪贴板历史与文件中转站，先同步落盘确认成功后再清理内存与关联临时文件。
    /// 须在 UI 线程调用；若落盘失败则返回 <c>false</c> 并保留内存状态以便重试。
    /// </summary>
    public bool TryClearAll() =>
        TryClearCore(clearClipboard: true, clearFiles: true, nameof(TryClearAll), out _);

    /// <summary>同时清空剪贴板历史与文件中转站并清理关联临时文件。须在 UI 线程调用。</summary>
    public void ClearAll() => _ = TryClearAll();

    private bool TryClearCore(bool clearClipboard, bool clearFiles, string operationName, out int clearedCount)
    {
        clearedCount = 0;
        LastClearFailureCount = 0;
        // 冷启动读锁期间还不知道另一页的内容，不能用只有本次增量的快照清空。
        if (_needsInitialRead && !TryLoad(flushChanges: false))
        {
            LastClearFailureCount = 1;
            return false;
        }

        // 与防抖写盘使用同一锁顺序，先提交删除计划，索引不可写时绝不动副本。
        lock (_writeGate)
        lock (_gate)
        {
            var plan = SnapshotLocked();
            if (clearClipboard)
            {
                plan.Clipboard.Clear();
                plan.ClipboardFiles.RemoveAll(item => !IsTemporaryPath(item.Text));
            }
            if (clearFiles) plan.Files.RemoveAll(item => !IsTemporaryPath(item.Text));

            if ((File.Exists(_dataPath) || plan.Clipboard.Count + plan.ClipboardFiles.Count + plan.Files.Count > 0)
                && !TryWritePayload(plan, operationName))
            {
                LastClearFailureCount = 1;
                return false;
            }

            try { _saveTimer.Change(Timeout.Infinite, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
            _pendingSave = null;

            // 跨页引用同一副本时，保留仍有引用的实体。索引中暂留目标副本，删除成功后才摘除。
            var retained = clearClipboard && clearFiles ? null : clearClipboard ? Files : Clipboard;
            var failures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool updatePlan = false;
            int ClearEntries(ObservableCollection<ShelfEntry> entries)
            {
                var before = entries.Count;
                for (var i = before - 1; i >= 0; i--)
                {
                    var entry = entries[i];
                    var path = PhysicalPath(entry);
                    if (path is not null && IsTemporaryPath(path))
                    {
                        var shared = retained?.Any(other => PhysicalPath(other) is { } keep
                            && (string.Equals(path, keep, StringComparison.OrdinalIgnoreCase)
                                || IsSubPathOf(keep, path))) == true;
                        if (!shared && !DeleteManagedCopy(path, entry.Kind == ShelfKind.File))
                        {
                            failures.Add(path);
                            continue;
                        }
                        if (entry.Kind == ShelfKind.File) updatePlan = true;
                        else entry.DragTempPath = null;
                    }
                    entries.RemoveAt(i);
                }
                return before - entries.Count;
            }

            if (clearClipboard) clearedCount += ClearEntries(Clipboard);
            if (clearFiles) clearedCount += ClearEntries(Files);
            LastClearFailureCount = failures.Count;
            if (updatePlan && !TryWritePayload(SnapshotLocked(), operationName))
            {
                // 极少数情况下第二次写盘前索引又被占用，保留重试快照。
                SaveLocked();
                LastClearFailureCount++;
            }

            // 两页共用同一备份。保留另一页时不能单独擦除其备份；清成空后，空列表也可重试。
            if ((clearClipboard && clearFiles) || (Clipboard.Count == 0 && Files.Count == 0))
                LastClearFailureCount += DeleteCorruptBackups();
        }

        if (clearedCount > 0) RaiseChanged();
        return LastClearFailureCount == 0;
    }

    // ===== 拖出支持 =====

    /// <summary>
    /// 为内存图片条目懒生成位于 <see cref="TempDir"/> 的 PNG 文件（<c>clip-&lt;short-id&gt;.png</c>），
    /// 供外部拖拽（<c>DataFormats.FileDrop</c>）使用。若磁盘上已有缓存则直接复用；
    /// 淘汰、移除、清空或释放时均会物理删除。
    /// </summary>
    public string? PrepareImageForDrag(ShelfEntry item)
    {
        if (item is null || item.Kind != ShelfKind.Image || !item.HasImage) return null;

        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(item.DragTempPath) && File.Exists(item.DragTempPath))
            {
                return item.DragTempPath;
            }

            var shortId = !string.IsNullOrWhiteSpace(item.ImageFingerprint) && item.ImageFingerprint.Length >= 8
                ? item.ImageFingerprint[..8].ToLowerInvariant()
                : Guid.NewGuid().ToString("N")[..8];
            var targetPath = Path.Combine(_tempDir, $"clip-{shortId}-{Guid.NewGuid().ToString("N")[..4]}.png");
            var tmpPath = targetPath + ".tmp";

            try
            {
                Directory.CreateDirectory(_tempDir);

                if (item.ImagePngBytes is { Length: > 0 } pngBytes)
                {
                    using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    pngBytes.CopyTo(fs);
                }
                else if (item.RawImage is { } rawBmp)
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(rawBmp));
                    using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    encoder.Save(fs);
                }
                else
                {
                    return null;
                }

                File.Move(tmpPath, targetPath, overwrite: true);
                item.DragTempPath = targetPath;
                return targetPath;
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("ShelfStore", ex);
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch (Exception cleanupEx) { Diag.RecordSwallowed("ShelfStore", cleanupEx); }
                try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch (Exception cleanupEx) { Diag.RecordSwallowed("ShelfStore", cleanupEx); }
                return null;
            }
        }
    }

    /// <summary>获取条目用于拖拽的文本负载；非文本条目返回 <c>null</c>。</summary>
    public string? GetDragText(ShelfEntry item)
    {
        if (item is null || item.Kind != ShelfKind.Text || string.IsNullOrEmpty(item.Text))
            return null;
        return item.Text;
    }

    /// <summary>
    /// 获取条目用于 <c>DataFormats.FileDrop</c> 拖拽的文件路径数组：
    /// 文件条目返回原路径（若本地路径已失效则返回 <c>null</c>）；
    /// 图片条目通过 <see cref="PrepareImageForDrag"/> 懒生成临时 PNG 并返回单元素数组。
    /// </summary>
    public string[]? GetDragFiles(ShelfEntry item)
    {
        if (item is null) return null;

        switch (item.Kind)
        {
            case ShelfKind.File:
                if (string.IsNullOrWhiteSpace(item.Text)) return null;
                if (!item.Text.StartsWith(@"\\", StringComparison.Ordinal)
                    && !File.Exists(item.Text)
                    && !Directory.Exists(item.Text))
                {
                    return null;
                }
                return [item.Text];

            case ShelfKind.Image:
                var pngPath = PrepareImageForDrag(item);
                return string.IsNullOrEmpty(pngPath) ? null : [pngPath];

            default:
                return null;
        }
    }

    /// <summary>测试辅助：在受锁保护下注入精确时间戳条目，并补齐图片指纹。</summary>
    internal void AddTestEntry(ShelfMode tab, ShelfEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind == ShelfKind.Image && entry.HasImage && entry.ImageFingerprint is null)
        {
            entry.ImageFingerprint = ComputeImageFingerprint(entry.Image);
        }

        lock (_gate)
        {
            var list = tab == ShelfMode.Files ? Files : Clipboard;
            list.Insert(0, entry);
        }
    }

    // ===== 淘汰与暂存物理文件清理 =====

    /// <summary>
    /// 按当前保留时长淘汰条目并重算截止时间。唤醒后也应在 UI 线程调用。
    /// </summary>
    public int EvictExpired(DateTime? currentTime = null)
    {
        int removed;
        lock (_gate)
        {
            if (_isDisposed) return 0;
            removed = EvictExpiredLocked(currentTime ?? Now());
            if (removed == 0) ScheduleCleanupLocked(force: true);
            if (removed > 0)
            {
                SaveLocked();
            }
        }

        if (removed > 0)
        {
            RaiseChanged();
        }

        return removed;
    }

    private int EvictExpiredLocked(DateTime now)
    {
        var removed = 0;

        for (var i = Clipboard.Count - 1; i >= 0; i--)
        {
            var entry = Clipboard[i];
            if (entry.IsExpired(now, _clipboardTtl))
            {
                Clipboard.RemoveAt(i);
                TryDeletePhysicalFile(entry);
                removed++;
            }
        }

        for (var i = Files.Count - 1; i >= 0; i--)
        {
            var entry = Files[i];
            if (entry.IsExpired(now, _filesTtl))
            {
                Files.RemoveAt(i);
                TryDeletePhysicalFile(entry);
                removed++;
            }
        }

        SweepStaleClipTempFilesLocked(now);
        return removed;
    }

    private void SweepStaleClipTempFilesLocked(DateTime now)
    {
        try
        {
            if (!Directory.Exists(_tempDir)) return;

            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Clipboard)
            {
                if (!string.IsNullOrWhiteSpace(entry.DragTempPath))
                    active.Add(Path.GetFullPath(entry.DragTempPath));
            }

            var nowUtc = now.Kind == DateTimeKind.Utc ? now : now.ToUniversalTime();
            var tempSweepTtl = _clipboardTtl ?? Ttl;
            foreach (var file in Directory.EnumerateFiles(_tempDir, "clip-*.png"))
            {
                try
                {
                    var full = Path.GetFullPath(file);
                    if (active.Contains(full) || !IsSafeToDelete(full)) continue;
                    if (nowUtc - File.GetLastWriteTimeUtc(full) >= tempSweepTtl)
                    {
                        File.Delete(full);
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log($"ShelfStore 清理过期拖拽临时文件失败 ({file}): {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (Exception swallowedEx)
        {
            Diag.RecordSwallowed("ShelfStore", swallowedEx);
            // 忽略临时目录枚举异常
        }
    }

    private static string? PhysicalPath(ShelfEntry entry) => entry.Kind switch
    {
        ShelfKind.File => entry.Text,
        ShelfKind.Image => entry.DragTempPath,
        _ => null,
    };

    private void TryDeleteDragTempFile(ShelfEntry entry)
    {
        if (entry.DragTempPath is { } path && DeleteManagedCopy(path, allowDirectory: false))
            entry.DragTempPath = null;
    }

    public void TryDeletePhysicalFile(ShelfEntry entry)
    {
        if (entry is null) return;
        if (entry.Kind == ShelfKind.Image) TryDeleteDragTempFile(entry);
        else if (entry.Kind == ShelfKind.File && IsTemporaryPath(entry.Text))
            _ = DeleteManagedCopy(entry.Text, allowDirectory: true);
    }

    private bool DeleteManagedCopy(string path, bool allowDirectory)
    {
        // IsTemporary 来自磁盘，不能作为删除授权。只允许当前实例自己的暂存根目录。
        if (!IsSafeToDelete(path)) return false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (allowDirectory && Directory.Exists(fullPath))
                Directory.Delete(fullPath, recursive: true);
            else
                File.Delete(fullPath);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log($"ShelfStore 删除暂存物理文件失败: {ex.GetType().Name}");
            return false;
        }
    }

    public bool IsTemporaryPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && TemporaryRoots().Any(root => IsSubPathOf(path, root));

    private IEnumerable<string> TemporaryRoots()
    {
        yield return _tempDir;
        yield return Path.Combine(_dataDir, "Staging");
    }

    /// <summary>
    /// 物理删除前的唯一闸门：完整路径（GetFullPath 规整 ..）必须严格位于某个暂存根目录之内（不含根本身），
    /// 并且从目标到该根目录（含）的每一级都不是重解析点（联接点 / 符号链接）——
    /// 否则 Staging 被换成指向用户文档的 junction 时，字符串包含检查会被绕过。
    /// </summary>
    private bool IsSafeToDelete(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            foreach (var root in TemporaryRoots())
            {
                var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                if (!IsSubPathOf(fullPath, fullRoot)) continue;

                // 自目标向上逐级检查，直到暂存根目录（含）
                var current = fullPath;
                while (true)
                {
                    if (File.Exists(current) || Directory.Exists(current))
                    {
                        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
                    }

                    if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)) return true;

                    var parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || parent.Length >= current.Length) return false;
                    current = parent;
                }
            }
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            // 任何异常一律视为不安全，绝不删除
        }
        return false;
    }

    private static bool IsSubPathOf(string path, string parentDir)
    {
        try
        {
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var fullParent = Path.GetFullPath(parentDir);
            if (!fullParent.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fullParent += Path.DirectorySeparatorChar;
            }
            return fullPath.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return false;
        }
    }

    private int TrimListLocked(IList<ShelfEntry> list, int max)
    {
        var removed = 0;
        while (list.Count > max)
        {
            var entry = list[list.Count - 1];
            list.RemoveAt(list.Count - 1);
            TryDeletePhysicalFile(entry);
            removed++;
        }
        return removed;
    }

    /// <summary>
    /// 剪贴板历史按类型分别限额：文字 + 文件路径共用 <see cref="MaxClipboardText"/>，图片单独 <see cref="MaxClipboardImages"/>。
    /// 以前对整个混合列表套同一个上限：加一张图就把整段历史截到 10 条（文字永久丢失），
    /// 反过来文字上限又能让 30 张 4K 位图常驻内存。这里从尾部（最旧）开始逐类计数，只淘汰超额的那一类。
    /// 被淘汰的图片：引用随条目移出集合即释放（BitmapSource 无需 Dispose），拖拽临时 PNG 物理删除。
    /// </summary>
    private void TrimClipboardLocked() => _ = TrimClipboardListLocked(Clipboard);

    private int TrimClipboardListLocked(IList<ShelfEntry> list)
    {
        var texts = 0;
        var images = 0;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ShelfKind.Image) images++;
            else texts++;
        }
        if (texts <= MaxClipboardText && images <= MaxClipboardImages) return 0;

        var removed = 0;
        for (var i = list.Count - 1; i >= 0 && (texts > MaxClipboardText || images > MaxClipboardImages); i--)
        {
            var entry = list[i];
            if (entry.Kind == ShelfKind.Image)
            {
                if (images <= MaxClipboardImages) continue;
                images--;
            }
            else
            {
                if (texts <= MaxClipboardText) continue;
                texts--;
            }

            list.RemoveAt(i);
            TryDeletePhysicalFile(entry);
            removed++;
        }
        return removed;
    }

    // ===== 落盘 =====

    /// <summary>立即把当前内容同步写盘（不走防抖）。</summary>
    public void Save()
    {
        lock (_gate)
        {
            SaveLocked();
        }
        Flush();
    }

    /// <summary>
    /// 同步写掉防抖中尚未落盘的快照（退出 / Dispose 时调用）。没有待写内容时什么也不做。
    /// 不得在持有 <see cref="_gate"/> 时调用（锁顺序：_writeGate → _gate）。
    /// </summary>
    public void Flush()
    {
        try { _saveTimer.Change(Timeout.Infinite, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
        WritePendingSave();
    }

    /// <summary>在 <see cref="_gate"/> 内拍下当前内容快照，300ms 防抖后由后台线程写盘。</summary>
    private void SaveLocked()
    {
        try
        {
            _pendingSave = SnapshotLocked();
            _saveTimer.Change(SaveDebounce, Timeout.InfiniteTimeSpan);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            // 存不下来不该让面板崩掉：这一份历史丢了就丢了
        }
    }

    private void WritePendingSave(bool fromTimer = false)
    {
        if (_needsInitialRead)
        {
            // 异步初始加载正在后台读取/解密时，暂缓防抖定时落盘，等其回到 UI 线程合并后再统一落盘，
            // 绝不用只有启动增量的快照覆盖磁盘上尚未读入的历史。
            if (fromTimer && Volatile.Read(ref _asyncLoadInFlight) > 0)
            {
                return;
            }

            // 恢复读取会改动绑定集合，只在 UI 线程（或测试宿主显式 Flush）执行。
            if (fromTimer)
            {
                if (!_isDisposed && _dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false } dispatcher && dispatcher.Thread.IsAlive)
                    dispatcher.InvokeAsync(() => { if (!_isDisposed) Flush(); });
                return;
            }

            // 仅在释放路径且无待写盘增量时跳过初始重读；正常运行期间即便 _pendingSave 为 null，
            // 也必须执行 TryLoad 恢复启动瞬时文件锁，不得令中转站永久空白（SW-01）。
            lock (_gate)
            {
                if (_isDisposed && _pendingSave is null) return;
            }

            if (!TryLoad(flushChanges: false)) return;
        }

        lock (_writeGate)
        {
            Persisted? payload;
            lock (_gate)
            {
                if (_needsInitialRead) return;
                payload = _pendingSave;
                _pendingSave = null;
                if (!_isDisposed && payload is not null)
                {
                    try { _saveTimer.Change(Timeout.Infinite, Timeout.Infinite); }
                    catch (ObjectDisposedException) { }
                }
            }
            if (payload is null || TryWritePayload(payload, nameof(WritePendingSave))) return;

            // 重读成功后索引可能仍禁止替换。保留未加密的内存快照，优先使用期间采集到的新版。
            lock (_gate)
            {
                _pendingSave ??= payload;
                if (!_isDisposed) _saveTimer.Change(RetryDelayForTest, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private bool TryWritePayload(Persisted payload, string operationName)
    {
        try
        {
            // 剪贴板文字可能含密码等敏感内容：落盘前以 DPAPI（CurrentUser）加密。
            // 任一非空剪贴板条目加密失败时立即中止整次写盘并返回 false（保留 _pendingSave 待重试），
            // 绝不用空 Clipboard: [] 覆盖磁盘已有历史（SW-02）。
            var protect = ProtectTextForTest ?? SecureText.Protect;
            var encrypted = new List<PersistedItem>(payload.Clipboard.Count);
            foreach (var item in payload.Clipboard)
            {
                if (item is null || string.IsNullOrEmpty(item.Text)) continue;
                string cipher;
                try
                {
                    cipher = protect(item.Text);
                }
                catch (Exception ex)
                {
                    Diag.Log($"ShelfStore.{operationName} DPAPI 加密失败，中止写盘保留现有历史: {ex.GetType().Name}: {ex.Message}");
                    return false;
                }
                if (string.IsNullOrEmpty(cipher))
                {
                    Diag.Log($"ShelfStore.{operationName} DPAPI 加密返回空密文，中止写盘保留现有历史");
                    return false;
                }
                encrypted.Add(new PersistedItem
                {
                    Text = cipher,
                    At = item.At,
                    IsTemporary = item.IsTemporary,
                    Order = item.Order,
                });
            }
            AtomicFile.WriteJson(_dataPath, new Persisted
            {
                Clipboard = encrypted,
                ClipboardFiles = payload.ClipboardFiles,
                Files = payload.Files,
            }, JsonOptions);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log($"ShelfStore.{operationName} 写盘失败 ({_dataPath}): {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private Persisted SnapshotLocked() => BuildSnapshotLocked(includeClipboard: true, includeFiles: true);

    private Persisted BuildSnapshotLocked(bool includeClipboard, bool includeFiles)
    {
        var payload = new Persisted
        {
            // 文字与文件分开存：旧版本 shelf.json 没有 ClipboardFiles 字段，
            // 反序列化时会得到空列表，完全兼容
            // 文字与文件分两个数组存，重启后要靠 Order（在混合列表里的位置）还原原来的交错顺序；
            // 图片不落盘，Order 留空洞无妨，只用于相对排序。
            Clipboard = includeClipboard
                ? Clipboard
                    .Select((e, index) => (e, index))
                    .Where(x => x.e.Kind == ShelfKind.Text)
                    .Select(x => new PersistedItem
                    {
                        Text = x.e.Text,
                        At = ShelfEntry.ToUtc(x.e.At),
                        IsTemporary = x.e.IsTemporary,
                        Order = x.index,
                    })
                    .ToList()
                : [],
            ClipboardFiles = includeClipboard
                ? Clipboard
                    .Select((e, index) => (e, index))
                    .Where(x => x.e.Kind == ShelfKind.File)
                    .Select(x => new PersistedItem
                    {
                        Text = x.e.Text,
                        At = ShelfEntry.ToUtc(x.e.At),
                        IsTemporary = x.e.IsTemporary,
                        Order = x.index,
                    })
                    .ToList()
                : [],
            Files = includeFiles
                ? Files
                    .Select((e, index) => new PersistedItem
                    {
                        Text = e.Text,
                        At = ShelfEntry.ToUtc(e.At),
                        IsTemporary = e.IsTemporary,
                        Order = index,
                    })
                    .ToList()
                : [],
        };

        return payload;
    }

    private sealed record PreparedLoadData(
        List<ShelfEntry> Clipboard,
        List<ShelfEntry> Files,
        List<ShelfEntry> ExpiredEntries,
        bool Dirty,
        bool TransientError,
        bool PayloadMissing);

    /// <summary>从本地 <c>shelf.json</c> 同步加载历史条目并立即淘汰超期项。须在 UI 线程（或单线程测试宿主）调用。</summary>
    public void Load() => _ = TryLoad(flushChanges: true);

    /// <summary>
    /// 两阶段异步加载：先在后台线程无锁完成磁盘读取、JSON 反序列化、DPAPI 解密与路径探测，
    /// 再切回 UI <see cref="Dispatcher"/> 线程合并并提交到 <see cref="Clipboard"/> / <see cref="Files"/>，
    /// 完整保留并去重加载完成前已经复制/拖入的新增条目，且绝不跨线程修改 WPF 集合。
    /// </summary>
    public async Task<bool> LoadAsync(Dispatcher? dispatcher = null, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return false;

        var uiDispatcher = dispatcher ?? _dispatcher;
        TimeSpan? clipTtl;
        TimeSpan? filesTtl;
        lock (_gate)
        {
            if (_isDisposed) return false;
            if (!_hasLoaded) _needsInitialRead = true;
            clipTtl = _clipboardTtl;
            filesTtl = _filesTtl;
        }

        Interlocked.Increment(ref _asyncLoadInFlight);
        try
        {
            var prepared = await Task.Run(
                () => PrepareLoadFromDisk(clipTtl, filesTtl, Now()),
                ct).ConfigureAwait(false);

            if (ct.IsCancellationRequested || _isDisposed)
                return false;

            bool ok;
            bool needFlush;
            bool shouldRaiseChanged;

            if (uiDispatcher.CheckAccess())
            {
                ok = CommitPreparedLoad(prepared, onlyIfInitialLoad: true, out needFlush, out shouldRaiseChanged);
                if (shouldRaiseChanged && !_isDisposed) RaiseChanged();
            }
            else if (!uiDispatcher.HasShutdownStarted && !uiDispatcher.HasShutdownFinished && uiDispatcher.Thread.IsAlive)
            {
                var commitResult = await uiDispatcher.InvokeAsync(
                    () =>
                    {
                        var committed = CommitPreparedLoad(prepared, onlyIfInitialLoad: true, out var flush, out var raise);
                        if (raise && !_isDisposed) RaiseChanged();
                        return (Committed: committed, NeedFlush: flush);
                    },
                    DispatcherPriority.Normal,
                    ct).Task.ConfigureAwait(false);
                ok = commitResult.Committed;
                needFlush = commitResult.NeedFlush;
            }
            else
            {
                return false;
            }

            if (needFlush && !_isDisposed)
            {
                await Task.Run(Flush, CancellationToken.None).ConfigureAwait(false);
            }

            return ok;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _asyncLoadInFlight);
        }
    }

    private PreparedLoadData PrepareLoadFromDisk(TimeSpan? clipboardTtl, TimeSpan? filesTtl, DateTime now)
    {
        BeforeDiskReadHookForTest?.Invoke();

        Persisted? payload;
        bool isTransientError;
        bool readOk;
        lock (_writeGate)
        {
            readOk = TryReadPersistedPayload(out payload, out isTransientError);
        }

        if (!readOk && isTransientError)
        {
            return new PreparedLoadData([], [], [], Dirty: false, TransientError: true, PayloadMissing: false);
        }

        if (payload is null)
        {
            return new PreparedLoadData([], [], [], Dirty: false, TransientError: false, PayloadMissing: true);
        }

        var dirty = false;
        var expiredEntries = new List<ShelfEntry>();
        var loadedClip = new List<(ShelfEntry Entry, int? Order)>();

        foreach (var item in payload.Clipboard ?? [])
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Text))
            {
                dirty = true;
                continue;
            }

            string text;
            if (SecureText.IsProtected(item.Text))
            {
                // 换用户 / 换机器后解不开：丢弃该条
                if (!SecureText.TryUnprotect(item.Text, out text) || string.IsNullOrWhiteSpace(text))
                {
                    dirty = true;
                    continue;
                }
            }
            else
            {
                // 旧版明文条目：照常读入，并标脏以便立即以密文重写
                text = item.Text;
                dirty = true;
            }

            var entry = new ShelfEntry
            {
                Kind = ShelfKind.Text,
                Text = text,
                At = item.At,
                IsTemporary = item.IsTemporary,
            };

            if (entry.IsExpired(now, clipboardTtl))
            {
                dirty = true;
                continue;
            }

            loadedClip.Add((entry, item.Order));
        }

        // ClipboardFiles 存的是用户曾经复制过的系统文件路径，本质上是瞬时剪贴板历史：
        // 重启时若本地路径已失效则直接剪枝（UNC \\ 路径跳过探测避免启动阻塞网络）。
        foreach (var item in payload.ClipboardFiles ?? [])
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Text))
            {
                dirty = true;
                continue;
            }

            var entry = new ShelfEntry
            {
                Kind = ShelfKind.File,
                Text = item.Text,
                At = item.At,
                IsTemporary = item.IsTemporary,
            };

            if (entry.IsExpired(now, clipboardTtl))
            {
                dirty = true;
                expiredEntries.Add(entry);
                continue;
            }

            if (item.Text.StartsWith(@"\\", StringComparison.Ordinal)
                || File.Exists(item.Text)
                || Directory.Exists(item.Text))
            {
                loadedClip.Add((entry, item.Order));
            }
            else
            {
                dirty = true;
            }
        }

        var orderedClip = RestoreOrder(loadedClip);

        // Files 页是用户显式拖入的中转站：故意保留本地已缺失的文件条目，
        // 让列表继续显示 "missing / 文件已不在"，提醒用户文件已被移动或删除而非静默消失。
        var loadedFiles = new List<(ShelfEntry Entry, int? Order)>();
        foreach (var item in payload.Files ?? [])
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Text))
            {
                dirty = true;
                continue;
            }

            var entry = new ShelfEntry
            {
                Kind = ShelfKind.File,
                Text = item.Text,
                At = item.At,
                IsTemporary = item.IsTemporary,
            };

            if (entry.IsExpired(now, filesTtl))
            {
                dirty = true;
                expiredEntries.Add(entry);
                continue;
            }

            loadedFiles.Add((entry, item.Order));
        }

        var orderedFiles = RestoreOrder(loadedFiles);
        return new PreparedLoadData(orderedClip, orderedFiles, expiredEntries, dirty, TransientError: false, PayloadMissing: false);
    }

    private bool CommitPreparedLoad(
        PreparedLoadData prepared,
        bool onlyIfInitialLoad,
        out bool needFlush,
        out bool shouldRaiseChanged)
    {
        needFlush = false;
        shouldRaiseChanged = false;
        var evicted = 0;
        var changed = false;

        lock (_writeGate)
        lock (_gate)
        {
            if (onlyIfInitialLoad && (_isDisposed || (_hasLoaded && !_needsInitialRead)))
            {
                return !_isDisposed;
            }

            if (prepared.TransientError)
            {
                if (!_hasLoaded)
                {
                    _needsInitialRead = true;
                    if (!_isDisposed) _saveTimer.Change(RetryDelayForTest, Timeout.InfiniteTimeSpan);
                }
                return false;
            }

            var mergeLocal = _needsInitialRead || !_hasLoaded;
            _needsInitialRead = false;
            _hasLoaded = true;
            var now = Now();

            if (prepared.PayloadMissing && !mergeLocal)
            {
                if (Clipboard.Count > 0 || Files.Count > 0)
                {
                    Clipboard.Clear();
                    Files.Clear();
                    changed = true;
                }
            }
            else
            {
                var dirty = prepared.Dirty;
                var expiredToDelete = new List<ShelfEntry>(prepared.ExpiredEntries);

                var orderedClip = new List<ShelfEntry>(prepared.Clipboard.Count);
                foreach (var entry in prepared.Clipboard)
                {
                    if (entry.IsExpired(now, _clipboardTtl))
                    {
                        dirty = true;
                        if (entry.Kind == ShelfKind.File) expiredToDelete.Add(entry);
                        continue;
                    }
                    orderedClip.Add(entry);
                }

                var orderedFiles = new List<ShelfEntry>(prepared.Files.Count);
                foreach (var entry in prepared.Files)
                {
                    if (entry.IsExpired(now, _filesTtl))
                    {
                        dirty = true;
                        expiredToDelete.Add(entry);
                        continue;
                    }
                    orderedFiles.Add(entry);
                }

                var hasPersistableLocal = mergeLocal
                    && (_pendingSave is not null
                        || Clipboard.Any(static e => e.Kind != ShelfKind.Image)
                        || Files.Count > 0);
                dirty |= hasPersistableLocal;

                if (mergeLocal)
                {
                    MergeNewEntries(orderedClip, Clipboard);
                    MergeNewEntries(orderedFiles, Files);
                }

                if (TrimClipboardListLocked(orderedClip) > 0)
                {
                    dirty = true;
                }

                if (TrimListLocked(orderedFiles, MaxFiles) > 0)
                {
                    dirty = true;
                }

                foreach (var expired in expiredToDelete)
                {
                    if (PhysicalPath(expired) is not { } expPath) continue;
                    var stillReferenced = orderedClip.Any(e => PhysicalPath(e) is { } p && string.Equals(p, expPath, StringComparison.OrdinalIgnoreCase))
                        || orderedFiles.Any(e => PhysicalPath(e) is { } p && string.Equals(p, expPath, StringComparison.OrdinalIgnoreCase));
                    if (!stillReferenced)
                        TryDeletePhysicalFile(expired);
                }

                if (Clipboard.Count > 0 || orderedClip.Count > 0)
                {
                    Clipboard.Clear();
                    foreach (var entry in orderedClip)
                    {
                        Clipboard.Add(entry);
                    }
                    changed = true;
                }

                if (Files.Count > 0 || orderedFiles.Count > 0)
                {
                    Files.Clear();
                    foreach (var entry in orderedFiles)
                    {
                        Files.Add(entry);
                    }
                    changed = true;
                }

                // 先停掉旧防抖快照，避免比本次 Load 更早的待写盘数据在后续刷盘覆盖刚加载的磁盘状态
                try { _saveTimer.Change(Timeout.Infinite, Timeout.Infinite); }
                catch (ObjectDisposedException) { }
                _pendingSave = null;

                evicted = EvictExpiredLocked(now);
                if (dirty || evicted > 0)
                {
                    SaveLocked();
                    needFlush = true;
                }
            }
        }

        shouldRaiseChanged = changed || evicted > 0;
        return true;
    }

    private bool TryLoad(bool flushChanges)
    {
        TimeSpan? clipTtl;
        TimeSpan? filesTtl;
        lock (_gate)
        {
            clipTtl = _clipboardTtl;
            filesTtl = _filesTtl;
        }

        var prepared = PrepareLoadFromDisk(clipTtl, filesTtl, Now());
        if (!CommitPreparedLoad(prepared, onlyIfInitialLoad: false, out var needFlush, out var shouldRaiseChanged))
            return false;

        // 启动时的剪枝 / 超限裁剪 / 明文转密文重写直接同步落盘，不等防抖
        if (needFlush && flushChanges)
        {
            Flush();
        }

        if (shouldRaiseChanged)
        {
            RaiseChanged();
        }
        return true;
    }

    private static void MergeNewEntries(List<ShelfEntry> history, ObservableCollection<ShelfEntry> additions)
    {
        if (additions.Count == 0) return;
        // 保留新条目的顺序、时间戳和内存图片。只按同类型比较，文本区分大小写，Windows 路径不区分。
        history.RemoveAll(old => additions.Any(current =>
            old.Kind == current.Kind && string.Equals(old.Text, current.Text,
                old.Kind == ShelfKind.File ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)));
        history.InsertRange(0, additions);
    }

    private bool TryReadPersistedPayload(out Persisted? payload, out bool isTransientError)
    {
        payload = null;
        isTransientError = false;
        try
        {
            var json = File.ReadAllText(_dataPath);
            payload = JsonSerializer.Deserialize<Persisted>(json, JsonOptions);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diag.Log($"ShelfStore.Load 临时读取失败，保留当前内存状态 ({_dataPath}): {ex.GetType().Name}: {ex.Message}");
            isTransientError = true;
            return false;
        }
        catch (Exception ex)
        {
            // 文件损坏先备份为 .corrupt 再回落为空历史，不阻塞启动
            Diag.Log($"ShelfStore.Load 解析失败，备份损坏文件 ({_dataPath}): {ex.GetType().Name}: {ex.Message}");
            AtomicFile.BackupCorrupt(_dataPath);
            return false;
        }
    }

    /// <summary>
    /// 还原条目的原始顺序（新在前）。新版数据每条都带 Order（落盘时在列表中的下标），直接按它排；
    /// 旧版数据没有 Order：保持文件中的原有顺序（与旧版加载行为一致），
    /// 避免以前"先全部文字、再全部文件"把顺序打乱。
    /// </summary>
    private static List<ShelfEntry> RestoreOrder(List<(ShelfEntry Entry, int? Order)> loaded)
    {
        if (loaded.Count == 0) return [];
        if (loaded.TrueForAll(x => x.Order is not null))
        {
            return loaded.OrderBy(x => x.Order!.Value).Select(x => x.Entry).ToList();
        }
        // 旧版数据没有 Order：保持文件中的原有顺序（与旧版加载行为一致）。纯字符串条目的时间戳是读入时刻，
        // 按时间排序会把顺序颠倒；下次保存后即带上 Order。
        return loaded.Select(x => x.Entry).ToList();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new PersistedItemConverter() },
    };

    [JsonConverter(typeof(PersistedItemConverter))]
    public sealed class PersistedItem
    {
        public string Text { get; set; } = "";
        /// <summary>时间戳（UTC）。旧版数据里的本地时间在读入时折算成 UTC。</summary>
        public DateTime At { get; set; } = DateTime.UtcNow;
        public bool IsTemporary { get; set; }
        /// <summary>在所属列表（剪贴板为文字/文件/图片混合列表）中的位置；旧版数据没有此字段（null）。</summary>
        public int? Order { get; set; }
    }

    public sealed class PersistedItemConverter : JsonConverter<PersistedItem>
    {
        public override PersistedItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return null;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                // 向下兼容旧版数据：纯字符串数组，赋予当前时间
                return new PersistedItem
                {
                    Text = reader.GetString() ?? "",
                    At = DateTime.UtcNow,
                    IsTemporary = false,
                };
            }

            if (reader.TokenType == JsonTokenType.StartObject)
            {
                string text = "";
                DateTime at = DateTime.UtcNow;
                bool isTemporary = false;
                int? order = null;

                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject)
                    {
                        break;
                    }

                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var prop = reader.GetString();
                        if (!reader.Read()) break;

                        if (string.Equals(prop, "Text", StringComparison.OrdinalIgnoreCase))
                        {
                            text = reader.GetString() ?? "";
                        }
                        else if (string.Equals(prop, "At", StringComparison.OrdinalIgnoreCase))
                        {
                            if (reader.TokenType == JsonTokenType.String)
                            {
                                // 统一折算成 UTC：新版写的是 "...Z"；旧版写的是带偏移的本地时间（"o" 格式），
                                // 用 DateTimeOffset 解析可按当时写下的偏移精确换算，不受当前夏令时影响；
                                // 不带偏移的旧值按本机本地时间处理。
                                var raw = reader.GetString();
                                if (reader.TryGetDateTimeOffset(out var dto)
                                    && raw is not null
                                    && (raw.EndsWith('Z') || raw.EndsWith('z') || HasExplicitOffset(raw)))
                                {
                                    at = dto.UtcDateTime;
                                }
                                else if (reader.TryGetDateTime(out var dt))
                                {
                                    at = ShelfEntry.ToUtc(dt);
                                }
                                else if (DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                                             System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeLocal,
                                             out var parsedDt))
                                {
                                    at = DateTime.SpecifyKind(parsedDt, DateTimeKind.Utc);
                                }
                            }
                        }
                        else if (string.Equals(prop, "IsTemporary", StringComparison.OrdinalIgnoreCase))
                        {
                            if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                            {
                                isTemporary = reader.GetBoolean();
                            }
                        }
                        else if (string.Equals(prop, "Order", StringComparison.OrdinalIgnoreCase))
                        {
                            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var o) && o >= 0)
                            {
                                order = o;
                            }
                        }
                        else
                        {
                            reader.Skip();
                        }
                    }
                }

                return new PersistedItem
                {
                    Text = text,
                    At = at,
                    IsTemporary = isTemporary,
                    Order = order,
                };
            }

            return null;
        }

        public override void Write(Utf8JsonWriter writer, PersistedItem value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartObject();
            writer.WriteString("Text", value.Text ?? "");
            writer.WriteString("At", ShelfEntry.ToUtc(value.At).ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteBoolean("IsTemporary", value.IsTemporary);
            if (value.Order is { } order) writer.WriteNumber("Order", order);
            writer.WriteEndObject();
        }

        /// <summary>ISO-8601 时间串的时间部分是否带 ±hh:mm 偏移。</summary>
        private static bool HasExplicitOffset(string raw)
        {
            var t = raw.IndexOf('T');
            if (t < 0) return false;
            return raw.IndexOf('+', t) > 0 || raw.IndexOf('-', t) > 0;
        }
    }

    private sealed class Persisted
    {
        public List<PersistedItem> Clipboard { get; set; } = [];
        public List<PersistedItem> ClipboardFiles { get; set; } = [];
        public List<PersistedItem> Files { get; set; } = [];
    }
}

/// <summary>
/// 不可变 64 KiB 分块内存 PNG 容器（每块严格小于 85,000 字节 LOH 门槛）：
/// 编码期按块增长避免 MemoryStream 翻倍扩容与 ToArray 整块拷贝；Seal 后仅裁剪尾块并完全只读，
/// 支持并发独立 OpenRead() 与零中转缓冲 CopyTo(Stream)。
/// </summary>
internal sealed class ShelfPng
{
    internal const int BlockSize = 64 * 1024;
    private readonly byte[][] _blocks;

    private ShelfPng(byte[][] blocks, int length, long peakBufferBytes)
    {
        _blocks = blocks;
        Length = length;
        PeakBufferBytes = peakBufferBytes;
    }

    internal int Length { get; }
    internal long PeakBufferBytes { get; }
    internal int BlockCount => _blocks.Length;

    internal Stream OpenRead() => new ReadStream(_blocks, Length);

    internal void CopyTo(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        foreach (var block in _blocks)
            destination.Write(block, 0, block.Length);
    }

    internal byte[] ToArrayForTest()
    {
        var result = new byte[Length];
        var offset = 0;
        foreach (var block in _blocks)
        {
            Buffer.BlockCopy(block, 0, result, offset, block.Length);
            offset += block.Length;
        }
        return result;
    }

    internal static ShelfPng? Encode(BitmapSource? image, out long peakBufferBytes)
    {
        peakBufferBytes = 0;
        if (image is null || image.PixelWidth <= 0 || image.PixelHeight <= 0) return null;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var ws = new WriteStream();
            encoder.Save(ws);
            var sealedPng = ws.Seal();
            peakBufferBytes = sealedPng.PeakBufferBytes;
            return sealedPng.Length > 0 ? sealedPng : null;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("ShelfStore", ex);
            return null;
        }
    }

    internal static WriteStream CreateWriterForTest() => new();

    internal sealed class WriteStream : Stream
    {
        private readonly List<byte[]> _blocks = [];
        private int _length;
        private int _position;
        private long _allocatedBytes;
        private long _peakBytes;
        private bool _sealed;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => !_sealed;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > int.MaxValue)
                    throw new IOException("ShelfPng stream position out of range.");
                _position = (int)value;
            }
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _position >= _length) return 0;
            var toRead = Math.Min(buffer.Length, _length - _position);
            var remaining = toRead;
            var destOffset = 0;
            while (remaining > 0)
            {
                var blockIdx = _position / BlockSize;
                var blockOff = _position % BlockSize;
                var chunk = Math.Min(remaining, BlockSize - blockOff);
                _blocks[blockIdx].AsSpan(blockOff, chunk).CopyTo(buffer.Slice(destOffset, chunk));
                _position += chunk;
                destOffset += chunk;
                remaining -= chunk;
            }
            return toRead;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(WriteStream));
            if (buffer.IsEmpty) return;

            var endPos = (long)_position + buffer.Length;
            if (endPos > int.MaxValue)
                throw new IOException("ShelfPng stream exceeded maximum length.");

            EnsureCapacityFor((int)endPos);
            var srcOffset = 0;
            while (srcOffset < buffer.Length)
            {
                var blockIdx = _position / BlockSize;
                var blockOff = _position % BlockSize;
                var chunk = Math.Min(buffer.Length - srcOffset, BlockSize - blockOff);
                buffer.Slice(srcOffset, chunk).CopyTo(_blocks[blockIdx].AsSpan(blockOff, chunk));
                _position += chunk;
                srcOffset += chunk;
            }
            if (_position > _length) _length = _position;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var basePos = origin switch
            {
                SeekOrigin.Begin => 0L,
                SeekOrigin.Current => _position,
                SeekOrigin.End => _length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            var target = basePos + offset;
            if (target < 0 || target > int.MaxValue)
                throw new IOException("ShelfPng seek target out of range.");
            _position = (int)target;
            return _position;
        }

        public override void SetLength(long value)
        {
            if (_sealed) throw new ObjectDisposedException(nameof(WriteStream));
            if (value < 0 || value > int.MaxValue)
                throw new IOException("ShelfPng length out of range.");

            var nextLen = (int)value;
            if (nextLen < _length)
            {
                var neededBlocks = nextLen == 0 ? 0 : ((nextLen - 1) / BlockSize) + 1;
                if (neededBlocks > 0)
                {
                    var tailUsed = nextLen % BlockSize;
                    if (tailUsed > 0)
                        Array.Clear(_blocks[neededBlocks - 1], tailUsed, BlockSize - tailUsed);
                }
                while (_blocks.Count > neededBlocks)
                {
                    var removed = _blocks[^1];
                    _blocks.RemoveAt(_blocks.Count - 1);
                    _allocatedBytes -= removed.Length;
                }
            }
            else if (nextLen > _length)
            {
                EnsureCapacityFor(nextLen);
            }

            _length = nextLen;
            if (_position > _length) _position = _length;
        }

        internal ShelfPng Seal()
        {
            if (_sealed) throw new InvalidOperationException("ShelfPng WriteStream already sealed.");
            _sealed = true;

            if (_length == 0)
                return new ShelfPng([], 0, _peakBytes);

            var blockCount = ((_length - 1) / BlockSize) + 1;
            var result = new byte[blockCount][];
            for (var i = 0; i < blockCount; i++)
                result[i] = _blocks[i];

            var tail = _length % BlockSize;
            if (tail > 0)
            {
                var trimmed = new byte[tail];
                Buffer.BlockCopy(result[blockCount - 1], 0, trimmed, 0, tail);
                result[blockCount - 1] = trimmed;
            }

            return new ShelfPng(result, _length, _peakBytes);
        }

        private void EnsureCapacityFor(int requiredLength)
        {
            if (requiredLength <= 0) return;
            var neededBlocks = ((requiredLength - 1) / BlockSize) + 1;
            while (_blocks.Count < neededBlocks)
            {
                var block = new byte[BlockSize];
                _blocks.Add(block);
                _allocatedBytes += block.Length;
                if (_allocatedBytes > _peakBytes) _peakBytes = _allocatedBytes;
            }
        }
    }

    private sealed class ReadStream(byte[][] blocks, int length) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > int.MaxValue)
                    throw new IOException("ShelfPng read position out of range.");
                _position = (int)value;
            }
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || _position >= length) return 0;
            var toRead = Math.Min(buffer.Length, length - _position);
            var remaining = toRead;
            var destOffset = 0;
            while (remaining > 0)
            {
                var blockIdx = _position / BlockSize;
                var blockOff = _position % BlockSize;
                var block = blocks[blockIdx];
                var chunk = Math.Min(remaining, block.Length - blockOff);
                block.AsSpan(blockOff, chunk).CopyTo(buffer.Slice(destOffset, chunk));
                _position += chunk;
                destOffset += chunk;
                remaining -= chunk;
            }
            return toRead;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var basePos = origin switch
            {
                SeekOrigin.Begin => 0L,
                SeekOrigin.Current => _position,
                SeekOrigin.End => length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            var target = basePos + offset;
            if (target < 0 || target > int.MaxValue)
                throw new IOException("ShelfPng seek target out of range.");
            _position = (int)target;
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
