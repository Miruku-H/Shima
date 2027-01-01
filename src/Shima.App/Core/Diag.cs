using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace Shima.Core;

/// <summary>
/// 诊断日志。为「右键岛体大概率卡死」这个现象加的。
///
/// 卡死不是崩溃 —— 进程还活着，只是 UI 线程不动了。这决定了两件事：
///
/// 1. **每写一行就落盘**（<c>AutoFlush</c>）。带缓冲的话卡住那一刻缓冲区里的内容
///    永远看不到，而那几行恰恰是最关键的。为此付的代价是每行一次系统调用，
///    所以只在右键这条路径上记，不在每帧的渲染回调里记。
/// 2. **另起一个线程当看门狗**。UI 线程卡住时它自己没法报告这件事，
///    只有别的线程能。见 <see cref="StartWatchdog"/>。
///
/// 日志的最后一行就是"卡在哪之前"。配合看门狗那几行"UI 线程无响应 Ns"，
/// 能把范围收到某一次调用上。
///
/// 默认不开，靠 <c>SHIMA_DIAG=1</c> 打开（<c>tools/diag.ps1</c> 会设好）——
/// 常开的话每次右键都要写十几次磁盘，而这只是为查一个 bug 用的。
/// </summary>
public static partial class Diag
{
    private static readonly Lock Gate = new();
    private static StreamWriter? _writer;
    private static Stopwatch? _clock;

    /// <summary>日志上限。卡死可能反复发生，不能让它涨到几百兆。</summary>
    private const long MaxBytes = 8L * 1024 * 1024;
    private const long MaxCrashLogBytes = 256L * 1024;

    private static readonly Lock CrashGate = new();
    private static long _written;

    public static bool Enabled { get; private set; }

    public static string Path { get; private set; } = "";

    public static string DefaultCrashLogPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shima", "crash.log");

    /// <summary>
    /// 常开崩溃日志：不依赖 SHIMA_DIAG，确保启动失败或未处理异常总能留下可排查线索。
    /// 超过 256 KB 自动轮转到 crash.log.1，任何 I/O 故障静默吞掉绝不二次抛错。
    /// </summary>
    internal static string WriteCrash(string stage, object? error, string? customCrashLogPath = null)
    {
        var path = string.IsNullOrWhiteSpace(customCrashLogPath) ? DefaultCrashLogPath : customCrashLogPath;

        try
        {
            lock (CrashGate)
            {
                var dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(path) && new FileInfo(path).Length >= MaxCrashLogBytes)
                {
                    var backup = path + ".1";
                    File.Move(path, backup, overwrite: true);
                }

                var sb = new StringBuilder();
                sb.AppendLine($"=== [{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {stage} ===");
                sb.AppendLine($"PID={Environment.ProcessId} .NET={Environment.Version}");
                sb.AppendLine($"Exe={Environment.ProcessPath ?? "(unknown)"}");
                sb.AppendLine($"BaseDir={AppContext.BaseDirectory}");
                sb.AppendLine(error?.ToString() ?? "(null error)");
                sb.AppendLine();

                File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch
        {
            // 写崩溃日志失败不能再引发二次崩溃
        }

        return path;
    }

    /// <summary>
    /// 开始记录。每次启动**截断重写** —— 手动复现时只关心这一次的日志，
    /// 混着上几次的会让"最后一行"这个判据失效。
    /// </summary>
    public static void Start()
    {
        if (Environment.GetEnvironmentVariable("SHIMA_DIAG") != "1") return;

        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shima");
            Directory.CreateDirectory(dir);

            Path = System.IO.Path.Combine(dir, "diag.log");

            // FileShare.Read：记录期间要能用别的程序读它，否则得先退出应用才能看
            var stream = new FileStream(
                Path, FileMode.Create, FileAccess.Write, FileShare.Read);

            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            _clock = Stopwatch.StartNew();
            Enabled = true;

            Log($"=== Shima 诊断日志 {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
            Log($"进程 {Environment.ProcessId} / .NET {Environment.Version}");
        }
        catch
        {
            // 日志开不起来不该拖垮应用
            Enabled = false;
        }
    }

    /// <summary>
    /// 记一行。带毫秒时间戳与线程号 —— 卡死的诱因常常是"两个线程凑一起"，
    /// 只看内容分不出是哪个线程在说话。
    /// </summary>
    public static void Log(string message)
    {
        if (!Enabled) return;

        lock (Gate)
        {
            if (_writer is null) return;
            if (_written > MaxBytes) return;

            var t = _clock?.Elapsed ?? TimeSpan.Zero;
            var line = $"[{t.TotalSeconds,9:F3}s T{Environment.CurrentManagedThreadId:D2}] {message}";

            try
            {
                _writer.WriteLine(line);
                _written += Encoding.UTF8.GetByteCount(line) + 2;

                if (_written > MaxBytes)
                {
                    _writer.WriteLine("=== 超出上限，停止记录 ===");
                    _writer.Flush();
                }
            }
            catch { /* 写不进去就算了 */ }
        }
    }

    /// <summary>
    /// 计时器：记录一段代码耗了多久。只在超过阈值时写 ——
    /// 正常路径每步都记会把日志刷成噪音，而卡死时超时那一行自然会跳出来。
    /// </summary>
    public static void Timed(string what, Action action, int warnMs = 40)
    {
        if (!Enabled) { action(); return; }

        var sw = Stopwatch.StartNew();

        try
        {
            action();
        }
        finally
        {
            if (sw.ElapsedMilliseconds >= warnMs)
                Log($"⏱ {what} 耗时 {sw.ElapsedMilliseconds}ms");
        }
    }

    /// <summary>
    /// 看门狗：另一个线程每 500ms 向 UI 线程投一个空活儿，
    /// 2 秒内没回话就认定卡住了，并**持续每秒记一行**直到它恢复。
    ///
    /// 这是唯一能把"卡死"这件事本身记下来的办法 ——
    /// UI 线程卡住时它自己写不了日志，只有别的线程能。
    /// 恢复时也记一条，于是能读出"卡了多久"，区分"真死"与"卡了三秒"。
    /// </summary>
    public static void StartWatchdog(Dispatcher dispatcher)
    {
        if (!Enabled) return;

        var thread = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);

                // 不 using / 不 Dispose：UI 线程恢复后这个回调还会跑，
                // 那时对象已经释放就会抛。让 GC 收比自己管更安全
                var done = new ManualResetEventSlim();

                // Send 优先级：插到队列最前面。UI 线程只是"忙"的话它照样跑得到，
                // 只有真的卡在某个调用里才会超时 —— 这正是要区分的两件事
                dispatcher.InvokeAsync(() => done.Set(), DispatcherPriority.Send);

                if (done.Wait(2000)) continue;

                var stuck = Stopwatch.StartNew();
                Log($"!!! UI 线程无响应 已 2s");

                while (!done.Wait(1000))
                    Log($"!!! UI 线程无响应 已 {stuck.Elapsed.TotalSeconds + 2:F0}s");

                Log($"UI 线程恢复，本次共卡 {(stuck.Elapsed.TotalSeconds + 2):F1}s");
            }
        })
        {
            IsBackground = true,
            Name = "Shima-Watchdog",
        };

        thread.Start();
        Log("看门狗已启动（每 500ms 探一次，2s 无响应即报）");
    }

    // ================= 常驻零磁盘 I/O 内存环形诊断缓冲区 =================

    /// <summary>内存环形缓冲区容量（固定上限，覆盖最旧条目，零内存增长）。</summary>
    public const int RingCapacity = 512;

    /// <summary>同源异常突发折叠窗口（毫秒）：热循环内相同 (Area, Member, ExceptionType) 合并计数，不刷屏不占 CPU。</summary>
    public const int BurstCollapseWindowMs = 5_000;

    /// <summary>导出报告时附带的 crash.log 尾部最大字节数（16 KB）。</summary>
    public const int MaxCrashLogTailBytes = 16 * 1024;

    private const int MaxRingMessageLength = 240;

    /// <summary>单条被捕获/吞掉的诊断事件快照。</summary>
    public readonly record struct SwallowedEntry(
        DateTimeOffset FirstUtc,
        DateTimeOffset LastUtc,
        string Area,
        string Member,
        string ExceptionType,
        string Message,
        int RepeatCount);

    private readonly record struct BurstKey(string Area, string Member, string ExceptionType);

    private struct RingSlot
    {
        public bool Occupied;
        public BurstKey Key;
        public DateTimeOffset FirstUtc;
        public DateTimeOffset LastUtc;
        public long LastMonoMs;
        public string Message;
        public int RepeatCount;
    }

    private static readonly Stopwatch ProcessUptime = Stopwatch.StartNew();
    private static readonly Lock RingGate = new();
    private static readonly RingSlot[] Ring = new RingSlot[RingCapacity];
    private static readonly Dictionary<BurstKey, int> RecentSlotByKey = new(64);
    private static int _ringWriteIndex;
    private static int _ringCount;
    private static long _totalRecordedEvents;

    private static readonly string? CachedUserProfileBackslash = ResolveUserProfilePrefix('\\');
    private static readonly string? CachedUserProfileSlash = ResolveUserProfilePrefix('/');

    /// <summary>测试专用单调时钟钩子（毫秒）；为 null 时使用进程内单调 Stopwatch。</summary>
    internal static Func<long>? MonotonicMsProviderForTest { get; set; }

    /// <summary>记录被静默吞掉的异常到常驻内存环形缓冲区（零磁盘 I/O、线程安全、突发去重折叠、严格脱敏）。</summary>
    public static void RecordSwallowed(string area, Exception ex, [CallerMemberName] string? member = null)
    {
        if (ex is null) return;
        try
        {
            var cleanArea = NormalizeToken(area, fallback: "Unknown", maxLen: 64);
            var cleanMember = NormalizeToken(member, fallback: "-", maxLen: 64);
            var exType = NormalizeToken(ex.GetType().Name, fallback: "Exception", maxLen: 80);
            RecordIntoRing(cleanArea, cleanMember, exType, ex.Message);
        }
        catch
        {
            // 诊断采集绝不能向业务 catch 路径二次抛错
        }
    }

    /// <summary>记录轻量级非异常诊断告警到常驻内存环形缓冲区（零磁盘 I/O、突发折叠、严格脱敏）。</summary>
    public static void RecordWarning(string area, string message, [CallerMemberName] string? member = null)
    {
        try
        {
            var cleanArea = NormalizeToken(area, fallback: "Unknown", maxLen: 64);
            var cleanMember = NormalizeToken(member, fallback: "-", maxLen: 64);
            RecordIntoRing(cleanArea, cleanMember, "Warning", message);
        }
        catch
        {
            // 诊断采集绝不能向业务路径抛错
        }
    }

    private static void RecordIntoRing(string area, string member, string exType, string? rawMessage)
    {
        var nowMs = MonotonicMsProviderForTest?.Invoke() ?? ProcessUptime.ElapsedMilliseconds;
        var nowUtc = DateTimeOffset.UtcNow;
        var key = new BurstKey(area, member, exType);

        lock (RingGate)
        {
            _totalRecordedEvents++;

            if (RecentSlotByKey.TryGetValue(key, out var existingIdx)
                && Ring[existingIdx].Occupied
                && Ring[existingIdx].Key.Equals(key))
            {
                var elapsed = nowMs - Ring[existingIdx].LastMonoMs;
                if (elapsed >= 0 && elapsed <= BurstCollapseWindowMs)
                {
                    if (Ring[existingIdx].RepeatCount < int.MaxValue)
                        Ring[existingIdx].RepeatCount++;
                    Ring[existingIdx].LastMonoMs = nowMs;
                    Ring[existingIdx].LastUtc = nowUtc;
                    return;
                }
            }

            // 仅在真正写入新槽位时执行脱敏与截断，热循环突发折叠零字符串分配
            var sanitizedMsg = SanitizeSingleLine(rawMessage, MaxRingMessageLength);

            var slotIdx = _ringWriteIndex;
            if (Ring[slotIdx].Occupied)
            {
                var evictedKey = Ring[slotIdx].Key;
                if (RecentSlotByKey.TryGetValue(evictedKey, out var mappedIdx) && mappedIdx == slotIdx)
                    RecentSlotByKey.Remove(evictedKey);
            }

            Ring[slotIdx] = new RingSlot
            {
                Occupied = true,
                Key = key,
                FirstUtc = nowUtc,
                LastUtc = nowUtc,
                LastMonoMs = nowMs,
                Message = sanitizedMsg,
                RepeatCount = 1,
            };
            RecentSlotByKey[key] = slotIdx;

            _ringWriteIndex = (slotIdx + 1) % RingCapacity;
            if (_ringCount < RingCapacity)
                _ringCount++;
        }
    }

    /// <summary>获取按时间升序排列的内存环形缓冲区只读快照。</summary>
    internal static IReadOnlyList<SwallowedEntry> GetRingSnapshot()
    {
        lock (RingGate)
        {
            if (_ringCount == 0) return [];

            var result = new SwallowedEntry[_ringCount];
            var oldest = _ringCount == RingCapacity ? _ringWriteIndex : 0;
            for (var i = 0; i < _ringCount; i++)
            {
                ref readonly var s = ref Ring[(oldest + i) % RingCapacity];
                result[i] = new SwallowedEntry(
                    s.FirstUtc,
                    s.LastUtc,
                    s.Key.Area,
                    s.Key.Member,
                    s.Key.ExceptionType,
                    s.Message,
                    s.RepeatCount);
            }
            return result;
        }
    }

    /// <summary>测试专用：清空内存环形缓冲区。</summary>
    internal static void ClearRingForTest()
    {
        lock (RingGate)
        {
            Array.Clear(Ring);
            RecentSlotByKey.Clear();
            _ringWriteIndex = 0;
            _ringCount = 0;
            _totalRecordedEvents = 0;
        }
    }

    /// <summary>
    /// 严格隐私脱敏：剥离用户主目录（%USERPROFILE% / X:\Users\name → ~）、邮箱地址、
    /// Bearer/Basic/JWT/常见密钥令牌与认证请求头。
    /// </summary>
    public static string SanitizeForDiagnostics(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var s = text;

        if (!string.IsNullOrEmpty(CachedUserProfileBackslash))
            s = s.Replace(CachedUserProfileBackslash, "~", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(CachedUserProfileSlash))
            s = s.Replace(CachedUserProfileSlash, "~", StringComparison.OrdinalIgnoreCase);

        s = WindowsUserPathRegex().Replace(s, "~");
        s = AuthHeaderRegex().Replace(s, "$1[redacted]");
        s = BearerTokenRegex().Replace(s, "$1 [redacted]");
        s = JwtTokenRegex().Replace(s, "[redacted-jwt]");
        s = PrefixedSecretTokenRegex().Replace(s, "[redacted-token]");
        s = SecretKeyValueRegex().Replace(s, "$1[redacted]");
        s = EmailRegex().Replace(s, "[redacted-email]");

        return s;
    }

    /// <summary>生成已严格脱敏的 UTF-8 诊断报告正文。</summary>
    public static string BuildDiagnosticReport(AppConfig? config)
        => BuildDiagnosticReport(config, crashLogPath: null);

    internal static string BuildDiagnosticReport(AppConfig? config, string? crashLogPath)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine("=== Shima Diagnostic Report ===");
        sb.AppendLine($"GeneratedUtc: {DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}");
        sb.AppendLine();

        // [Environment]
        sb.AppendLine("[Environment]");
        sb.AppendLine($"ShimaVersion: {FeedbackService.ResolveAppVersion()}");
        sb.AppendLine($"OS: {FeedbackService.BuildSafeEnvironmentSummary()}");
        sb.AppendLine($"ProcessArch: {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"DotNetRuntime: {RuntimeInformation.FrameworkDescription} ({Environment.Version})");
        var uptime = ProcessUptime.Elapsed;
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "Uptime: {0:D2}:{1:D2}:{2:D2}.{3:D3}",
            (int)uptime.TotalHours,
            uptime.Minutes,
            uptime.Seconds,
            uptime.Milliseconds));
        sb.AppendLine($"ReducedMotion: {MotionPreferences.IsReducedMotion} (UserPref={MotionPreferences.UserReducedMotion})");
        sb.AppendLine($"Displays: {BuildDisplaySummary()}");
        sb.AppendLine();

        // [Config] 仅白名单非敏感布尔/枚举/数值/计数标志，绝不输出个人报时时刻/备注、坐标/城市、账号别名、剪贴板/便签或凭据
        sb.AppendLine("[Config]");
        if (config is null)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            var chime = config.GetClockChimeScheduleSnapshot();
            var disabledProviders = 0;
            if (config.Providers is not null)
            {
                foreach (var kv in config.Providers)
                {
                    if (!kv.Value) disabledProviders++;
                }
            }

            sb.AppendLine($"Language: {config.Language}");
            sb.AppendLine($"SurfaceTheme: {config.SurfaceTheme}");
            sb.AppendLine($"DotMode: {config.DotMode} (ClickOnly={config.DotClickOnly})");
            sb.AppendLine($"HoverAutoExpand: {config.HoverAutoExpand}");
            sb.AppendLine($"ReducedMotionConfig: {config.ReducedMotion}");
            sb.AppendLine($"MonitorTarget: {config.MonitorTarget}");
            sb.AppendLine($"IslandScale: {config.IslandScale}");
            sb.AppendLine($"FullscreenBehavior: {config.FullscreenBehavior}");
            sb.AppendLine($"MediaEnabled: {config.MediaEnabled} (Pulse={config.PulseEnabled}, IgnoreBrowser={config.IgnoreBrowserMedia}, BgOrb={config.BackgroundMusicOrbEnabled})");
            sb.AppendLine($"AirPodsEnabled: {config.AirPodsEnabled} (EarDetection={config.AirPodsEarDetection})");
            sb.AppendLine($"ShelfEnabled: {config.ShelfEnabled} (ClipRetention={config.ClipboardRetention}, FilesRetention={config.FilesRetention})");
            sb.AppendLine($"LyricsEnabled: {config.LyricsEnabled} (AMLL={config.LyricsUseAmllTtml}, LRCLIB={config.LyricsUseLrclib}, Translation={config.LyricTranslation}, AutoLatency={config.LyricAutoLatencyEnabled}, SpeakerOffsetMs={config.LyricOffsetMs}, HeadphoneOffsetMs={config.LyricOffsetHeadphoneMs}, PerTrackOffsetsCount={config.TrackLyricOffsetCount})");
            sb.AppendLine($"WeatherEnabled: {config.WeatherEnabled} (HasManualCoordinates={config.Latitude.HasValue && config.Longitude.HasValue}, HasManualRegion={!string.IsNullOrWhiteSpace(config.WeatherRegion)})");
            sb.AppendLine($"ClockChime: Enabled={chime.Enabled}, Interval={chime.Interval}, ActiveWindowEnabled={chime.ActiveWindowEnabled}, CustomChimeCount={chime.CustomTimes.Count}");
            sb.AppendLine($"AutoCheckUpdates: {config.AutoCheckUpdates}");
            sb.AppendLine($"HasSeenWelcome: {config.HasSeenWelcome}");
            sb.AppendLine($"ConfigReadOnly: {config.IsReadOnly}");
            sb.AppendLine($"DisabledProvidersCount: {disabledProviders}");
        }
        sb.AppendLine();

        // [SwallowedExceptions]
        var entries = GetRingSnapshot();
        long totalEvents;
        lock (RingGate) totalEvents = _totalRecordedEvents;

        sb.AppendLine($"[SwallowedExceptions] (Entries={entries.Count}/{RingCapacity}, TotalEvents={totalEvents})");
        if (entries.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (var e in entries)
            {
                sb.Append('[');
                sb.Append(e.LastUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
                sb.Append("] [");
                sb.Append(e.Area);
                sb.Append('/');
                sb.Append(e.Member);
                sb.Append("] ");
                sb.Append(e.ExceptionType);
                if (!string.IsNullOrEmpty(e.Message))
                {
                    sb.Append(": ");
                    sb.Append(e.Message);
                }
                if (e.RepeatCount > 1)
                {
                    sb.Append(" (×");
                    sb.Append(e.RepeatCount.ToString(CultureInfo.InvariantCulture));
                    sb.Append(')');
                }
                sb.AppendLine();
            }
        }
        sb.AppendLine();

        // [CrashLogTail]
        sb.AppendLine($"[CrashLogTail] (MaxBytes={MaxCrashLogTailBytes})");
        AppendSanitizedCrashLogTail(sb, string.IsNullOrWhiteSpace(crashLogPath) ? DefaultCrashLogPath : crashLogPath);

        return sb.ToString();
    }

    private static string BuildDisplaySummary()
    {
        try
        {
            var monitors = WindowCentering.EnumerateMonitors();
            if (monitors.Count == 0) return "Count=0";

            var sb = new StringBuilder();
            sb.Append("Count=").Append(monitors.Count);
            for (var i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                var dpiPct = 100;
                if (WindowCentering.TryResolveTargetMonitorWorkAreaPx(
                        MonitorTargetMode.Specific, m.DeviceName, IntPtr.Zero, out var resolved)
                    && double.IsFinite(resolved.DpiScaleX) && resolved.DpiScaleX > 0)
                {
                    dpiPct = (int)Math.Round(resolved.DpiScaleX * 100.0);
                }

                sb.Append(" | #").Append(i + 1);
                if (m.IsPrimary) sb.Append("(Primary)");
                sb.Append(' ')
                  .Append(m.WidthPx).Append('x').Append(m.HeightPx)
                  .Append('@').Append(dpiPct).Append('%');
            }
            return sb.ToString();
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static void AppendSanitizedCrashLogTail(StringBuilder sb, string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                sb.AppendLine("(no crash.log present)");
                return;
            }

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = fs.Length;
            if (len == 0)
            {
                sb.AppendLine("(crash.log is empty)");
                return;
            }

            var truncated = len > MaxCrashLogTailBytes;
            var toRead = (int)Math.Min(len, MaxCrashLogTailBytes);
            if (truncated)
                fs.Seek(len - toRead, SeekOrigin.Begin);

            var buffer = new byte[toRead];
            var totalRead = 0;
            while (totalRead < toRead)
            {
                var n = fs.Read(buffer, totalRead, toRead - totalRead);
                if (n <= 0) break;
                totalRead += n;
            }

            // 截断处可能已丢失凭据名或请求头前缀，整段残行都不能导出。
            var offset = 0;
            if (truncated)
            {
                var newline = buffer.AsSpan(0, totalRead).IndexOf((byte)'\n');
                offset = newline < 0 ? totalRead : newline + 1;
                sb.AppendLine($"...(truncated to last {MaxCrashLogTailBytes} bytes)...");
            }

            var rawTail = Encoding.UTF8.GetString(buffer, offset, totalRead - offset);
            var sanitized = SanitizeForDiagnostics(rawTail).TrimEnd();
            sb.AppendLine(string.IsNullOrEmpty(sanitized) ? "(empty)" : sanitized);
        }
        catch (Exception ex)
        {
            sb.AppendLine($"(unable to read crash.log: {ex.GetType().Name})");
        }
    }

    private static string? ResolveUserProfilePrefix(char separator)
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(profile))
                profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (string.IsNullOrWhiteSpace(profile))
                return null;

            var trimmed = profile.TrimEnd('\\', '/');
            return separator == '/' ? trimmed.Replace('\\', '/') : trimmed.Replace('/', '\\');
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeToken(string? raw, string fallback, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var trimmed = raw.Trim();
        var sb = new StringBuilder(Math.Min(trimmed.Length, maxLen));
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch)) continue;
            if (sb.Length >= maxLen) break;
            sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : fallback;
    }

    private static string SanitizeSingleLine(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sanitized = SanitizeForDiagnostics(raw);
        var sb = new StringBuilder(Math.Min(sanitized.Length, maxLen));
        var prevSpace = false;
        foreach (var ch in sanitized)
        {
            if (ch is '\r' or '\n' or '\t')
            {
                if (sb.Length > 0 && !prevSpace)
                {
                    if (sb.Length >= maxLen) break;
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }
            if (char.IsControl(ch)) continue;
            if (sb.Length >= maxLen) break;
            sb.Append(ch);
            prevSpace = ch == ' ';
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"[A-Za-z]:[\\/]Users[\\/][^\\/:\s""'<>|]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"\b((?:Authorization|Proxy-Authorization|X-Api-Key|Api-Key|Cookie|Set-Cookie)\s*[:=]\s*)[^\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthHeaderRegex();

    [GeneratedRegex(@"\b(Bearer|Basic)\s+[A-Za-z0-9._\-~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex JwtTokenRegex();

    [GeneratedRegex(@"\b(?:(?:ghp|gho|ghu|ghs|ghr|sk|pk|github_pat)_|sk-)[A-Za-z0-9_\-]{16,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex PrefixedSecretTokenRegex();

    [GeneratedRegex(@"\b((?:access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|client[_-]?secret|password|passwd|pwd|secret|token|authorization|cookie)[""']?\s*[:=]\s*)(?:""(?:\\[^\r\n]|[^""\\\r\n])*""?|'(?:\\[^\r\n]|[^'\\\r\n])*'?|[^\s""'&,;}\]]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretKeyValueRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();
}
