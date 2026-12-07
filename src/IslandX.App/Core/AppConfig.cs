using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IslandX.Core;

/// <summary>界面显示语言。</summary>
public enum UiLanguage
{
    /// <summary>English（默认）。</summary>
    En,

    /// <summary>简体中文。</summary>
    Zh,
}

/// <summary>外语歌词的翻译显示方式。</summary>
public enum LyricTranslationMode
{
    /// <summary>原文 + 译文双行。</summary>
    Both,

    /// <summary>只显示译文。没有译文时回落到原文 —— 否则中文歌会整个空掉。</summary>
    TranslationOnly,

    /// <summary>只显示原文，不显示译文。</summary>
    OriginalOnly,
}

/// <summary>岛体表面外观模式。</summary>
public enum SurfaceThemeMode
{
    /// <summary>自动：深色桌面背景下切换为浅色岛体。</summary>
    Auto,

    /// <summary>始终深色岛体。</summary>
    Dark,

    /// <summary>始终浅色岛体。</summary>
    Light,
}

/// <summary>剪贴板历史条目的保留时长。</summary>
public enum ClipboardRetentionMode
{
    OneHour,
    FiveHours,
    TwelveHours,
    OneDay,
    SevenDays,
    Never,
    Custom,
}

/// <summary>文件中转站条目的保留时长。</summary>
public enum FilesRetentionMode
{
    OneHour,
    FiveHours,
    TwelveHours,
    OneDay,
    ClearOnExit,
    Custom,
}

/// <summary>设置窗口可恢复默认的分页。</summary>
public enum SettingsSection
{
    General,
    Modules,
    Music,
    Weather,
    Hotkeys,
}

/// <summary>
/// 用户配置，存在 %APPDATA%\IslandX\config.json。
///
/// 读失败一律回落到默认值而不是报错退出 —— 配置文件损坏不该让岛体起不来。
/// 写失败也只是静默放弃：下次启动回到默认，比弹一个用户无从处理的错误框好。
/// </summary>
public sealed class AppConfig : IJsonOnDeserializing, IJsonOnDeserialized
{
    /// <summary>各 Provider 的开关。键是 Provider 的 Id，缺省视为启用。</summary>
    public Dictionary<string, bool> Providers { get; set; } = [];

    /// <summary>界面显示语言（全应用统一：设置页、托盘菜单、岛体卡片与提示）。默认英文。</summary>
    public UiLanguage Language { get; set; } = UiLanguage.En;

    /// <summary>音乐与媒体模块（播放控制、逐句歌词与频谱）。默认启用，不听歌的用户可关闭。</summary>
    public bool MediaEnabled { get; set; } = true;

    /// <summary>AirPods 蓝牙交互模块（开盖弹窗、电量联动与摘耳自动暂停）。默认启用。</summary>
    public bool AirPodsEnabled { get; set; } = true;

    /// <summary>剪贴板与文件中转站模块。默认启用，关闭后隐藏工具栏入口并停止剪贴板监听。</summary>
    public bool ShelfEnabled { get; set; } = true;

    public const int MinCustomRetentionMinutes = 1;
    public const int MaxCustomRetentionMinutes = 43_200; // 30 天
    public const int DefaultCustomRetentionMinutes = 180; // 3 小时

    /// <summary>剪贴板历史留存时长。默认 5 小时。</summary>
    public ClipboardRetentionMode ClipboardRetention { get; set; } = ClipboardRetentionMode.FiveHours;

    /// <summary>文件中转站留存时长。默认 5 小时。</summary>
    public FilesRetentionMode FilesRetention { get; set; } = FilesRetentionMode.FiveHours;

    /// <summary>剪贴板自定义留存时长（分钟，范围 1..43200）。当 <see cref="ClipboardRetention"/> 为 Custom 时生效。</summary>
    public int ClipboardCustomRetentionMinutes { get; set; } = DefaultCustomRetentionMinutes;

    /// <summary>文件中转站自定义留存时长（分钟，范围 1..43200）。当 <see cref="FilesRetention"/> 为 Custom 时生效。</summary>
    public int FilesCustomRetentionMinutes { get; set; } = DefaultCustomRetentionMinutes;

    /// <summary>规范化自定义留存分钟数至合法区间 [1, 43200]。</summary>
    public static int ClampCustomRetentionMinutes(int minutes) =>
        Math.Clamp(minutes, MinCustomRetentionMinutes, MaxCustomRetentionMinutes);

    /// <summary>将剪贴板留存档位折算为 TTL；返回 <c>null</c> 表示永不过期。</summary>
    public static TimeSpan? GetClipboardRetentionTtl(
        ClipboardRetentionMode mode,
        int customMinutes = DefaultCustomRetentionMinutes) => mode switch
    {
        ClipboardRetentionMode.OneHour => TimeSpan.FromHours(1),
        ClipboardRetentionMode.FiveHours => TimeSpan.FromHours(5),
        ClipboardRetentionMode.TwelveHours => TimeSpan.FromHours(12),
        ClipboardRetentionMode.OneDay => TimeSpan.FromHours(24),
        ClipboardRetentionMode.SevenDays => TimeSpan.FromDays(7),
        ClipboardRetentionMode.Never => null,
        ClipboardRetentionMode.Custom => TimeSpan.FromMinutes(ClampCustomRetentionMinutes(customMinutes)),
        _ => TimeSpan.FromHours(5),
    };

    /// <summary>将文件中转站留存档位折算为 TTL；返回 <c>null</c> 表示不按定时器淘汰（退出时清空）。</summary>
    public static TimeSpan? GetFilesRetentionTtl(
        FilesRetentionMode mode,
        int customMinutes = DefaultCustomRetentionMinutes) => mode switch
    {
        FilesRetentionMode.OneHour => TimeSpan.FromHours(1),
        FilesRetentionMode.FiveHours => TimeSpan.FromHours(5),
        FilesRetentionMode.TwelveHours => TimeSpan.FromHours(12),
        FilesRetentionMode.OneDay => TimeSpan.FromHours(24),
        FilesRetentionMode.ClearOnExit => null,
        FilesRetentionMode.Custom => TimeSpan.FromMinutes(ClampCustomRetentionMinutes(customMinutes)),
        _ => TimeSpan.FromHours(5),
    };

    [JsonIgnore]
    public TimeSpan? EffectiveClipboardRetentionTtl =>
        GetClipboardRetentionTtl(ClipboardRetention, ClipboardCustomRetentionMinutes);

    [JsonIgnore]
    public TimeSpan? EffectiveFilesRetentionTtl =>
        GetFilesRetentionTtl(FilesRetention, FilesCustomRetentionMinutes);

    /// <summary>频谱随音乐律动。</summary>
    public bool PulseEnabled { get; set; } = true;

    /// <summary>摘下 AirPods 时自动暂停媒体播放，60 秒内重新佩戴自动恢复（全程本地蓝牙检测）。</summary>
    public bool AirPodsEarDetection { get; set; } = true;

    /// <summary>
    /// 收起态显示歌词。**默认关闭**：它需要联网，会把当前播放的曲目名
    /// 发到 music.163.com 去换歌词。这属于用户该主动同意的事，不该默认替他决定。
    /// </summary>
    public bool LyricsEnabled { get; set; }

    /// <summary>
    /// 降水提醒与气象预警。**默认关闭**：它要用系统定位，并把坐标发到天气服务商。
    /// 位置比曲目名敏感得多，更该由用户主动点头。
    /// </summary>
    public bool WeatherEnabled { get; set; }

    /// <summary>
    /// 手填的坐标，填了就**不再调用系统定位**。
    /// 用于两种情况：系统定位权限拿不到，或者不愿意让程序读真实位置而想给个大概的地点。
    /// </summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>
    /// 手填的行政区，形如「辽宁省沈阳市」。填了就**跳过反向地理编码**。
    ///
    /// 气象预警是按行政区组织的，而系统定位只给坐标（实测 CivicAddress 是空的），
    /// 中间要一次反查。填了这一项就不必让坐标经过第三方地理服务，
    /// 反查结果不准时也能手动纠正。
    /// </summary>
    public string? WeatherRegion { get; set; }

    /// <summary>
    /// 外语歌词的翻译显示方式。
    ///
    /// <c>Both</c>（默认）= 原文 + 译文双行，<c>TranslationOnly</c> = 只显示译文，
    /// <c>OriginalOnly</c> = 只显示原文（等于关掉翻译）。
    ///
    /// 中文歌不受影响 —— 数据源只对外语歌提供译文，中文歌的译文字段直接是空的，
    /// 所以"非简体中文才翻译"是自动的，不需要在这里配。
    /// </summary>
    public LyricTranslationMode LyricTranslation { get; set; } = LyricTranslationMode.Both;

    /// <summary>
    /// 歌词偏移（毫秒）。**正数 = 歌词延后**，负数 = 提前。
    /// 默认 0：保持内置的 170ms 换句前瞻（MediaSessionProvider.LyricLeadMs），
    /// 让换句过渡动画在人声发音前提前起跑，唱出的瞬间新句正好清晰就位。
    /// 觉得早可往右加（正数延后），觉得慢可往左拉（负数更提前）。
    /// </summary>
    public int LyricOffsetMs { get; set; } = 0;

    /// <summary>灵动点模式。</summary>
    public bool DotMode { get; set; }

    private SurfaceThemeMode _surfaceTheme = SurfaceThemeMode.Auto;
    private bool _isDeserializing;
    private SurfaceThemeMode? _deserializedSurfaceTheme;
    private bool? _deserializedAdaptiveLightSurface;

    /// <summary>岛体表面主题模式（Auto / Dark / Light）。默认 Auto。</summary>
    public SurfaceThemeMode SurfaceTheme
    {
        get => _surfaceTheme;
        set
        {
            if (_isDeserializing) _deserializedSurfaceTheme = value;
            _surfaceTheme = value;
        }
    }

    /// <summary>是否已看过首次启动欢迎引导。</summary>
    public bool HasSeenWelcome { get; set; } = false;

    /// <summary>启动时自动匿名检查更新（仅读取版本清单，零遥测）。默认开启，可在设置中关闭。</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>用户选择跳过的新版本号（如 "1.1.0"）。</summary>
    public string? SkippedVersion { get; set; }

    /// <summary>上次成功检查更新的 UTC 时间（用于 6 小时自动检查节流）。</summary>
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    /// <summary>上次启动时的应用版本号（用于升级后首启播发「Welcome to vX.Y.Z」动画）。</summary>
    public string? LastLaunchedVersion { get; set; }

    /// <summary>深色桌面背景下自动平滑切换为白色亮面岛体，保持清晰可见。默认开启，与 SurfaceTheme 保持同步。</summary>
    public bool AdaptiveLightSurface
    {
        get => _surfaceTheme == SurfaceThemeMode.Auto;
        set
        {
            if (_isDeserializing)
            {
                _deserializedAdaptiveLightSurface = value;
                return;
            }

            _surfaceTheme = value ? SurfaceThemeMode.Auto : SurfaceThemeMode.Dark;
        }
    }

    void IJsonOnDeserializing.OnDeserializing()
    {
        _isDeserializing = true;
        _deserializedSurfaceTheme = null;
        _deserializedAdaptiveLightSurface = null;
    }

    void IJsonOnDeserialized.OnDeserialized()
    {
        _isDeserializing = false;
        if (_deserializedSurfaceTheme is { } st)
        {
            _surfaceTheme = st;
        }
        else if (_deserializedAdaptiveLightSurface is { } adaptive)
        {
            _surfaceTheme = adaptive ? SurfaceThemeMode.Auto : SurfaceThemeMode.Dark;
        }
    }

    private Dictionary<string, string> _agyAccountAliases = new(StringComparer.Ordinal);
    private List<string> _hiddenAgyAccountKeys = [];

    /// <summary>
    /// 只读快照：AgyQuotaProvider 的后台线程通过 <see cref="TryGetAgyAccountAlias"/> 读它，
    /// UI 线程每次改动别名后整体替换，读写两侧永远不碰同一个可变字典。
    /// </summary>
    private volatile FrozenDictionary<string, string> _agyAliasSnapshot = FrozenDictionary<string, string>.Empty;

    /// <summary>只读快照：AgyQuotaProvider 后台线程据此过滤被用户移出的不透明账号键。</summary>
    private volatile FrozenSet<string> _hiddenAgyKeySnapshot = FrozenSet<string>.Empty;

    /// <summary>
    /// AGY 账号本地短别名映射，键为不透明账号键哈希（绝不存储邮箱）。
    /// 经过归一化清理：禁止含 '@'、裁剪并限制最多 6 个字符。
    /// 运行时改动请走 <see cref="SetAgyAccountAlias"/>，不要直接改这个字典 —— 否则后台快照不会刷新。
    /// </summary>
    public Dictionary<string, string> AgyAccountAliases
    {
        get => _agyAccountAliases;
        set
        {
            _agyAccountAliases = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            RefreshAgyAliasSnapshot();
        }
    }

    /// <summary>
    /// 被用户从设置页移出的 AGY 账号键（不透明哈希，绝不存储邮箱）。
    /// 运行时改动请走 <see cref="HideAgyAccount"/> / <see cref="RestoreAllHiddenAgyAccounts"/>。
    /// </summary>
    public List<string> HiddenAgyAccountKeys
    {
        get => _hiddenAgyAccountKeys;
        set
        {
            _hiddenAgyAccountKeys = SanitizeAccountKeyList(value);
            RefreshHiddenAgyKeySnapshot();
        }
    }

    /// <summary>当前被移出/隐藏的 AGY 账号数量。</summary>
    [JsonIgnore]
    public int HiddenAgyAccountCount => _hiddenAgyKeySnapshot.Count;

    /// <summary>
    /// AGY 账号键 HMAC 的本机随机盐（Base64，32 字节）。缺失时自动生成。
    /// 有了它，配置文件里的账号键就无法通过对常见邮箱做 SHA-256 字典比对反推出来。
    /// </summary>
    public string? AgyAccountKeySalt { get; set; }

    /// <summary>
    /// 本次会话是否以只读方式加载（config.json 存在但被占用 / 无权限读取）。
    /// 只读时 <see cref="Save"/> 不落盘，避免用默认值覆盖用户真实配置。
    /// </summary>
    [JsonIgnore]
    public bool IsReadOnly { get; internal set; }

    /// <summary>
    /// 展开/收起热键，形如 "Ctrl+Alt+I"。为空表示用内置候选列表自动挑一个。
    /// 之所以可配：本机 Ctrl+Alt+D 与备选 Ctrl+Alt+J 都被别的程序用低级键盘钩子截了，
    /// RegisterHotKey 报成功但按下去没反应，只能让用户自己换。
    /// </summary>
    public string? ExpandHotkey { get; set; }

    /// <summary>灵动点模式热键。</summary>
    public string? DotHotkey { get; set; }

    /// <summary>
    /// 节电模式（旧版 powrprof 阈值路径）开启前用户原本的自动开启阈值（%）。
    /// 开启时阈值被改成 100，原值只在内存里的话，重启后再关闭就只能写回默认 20%。
    /// 为 null 表示尚未记录。
    /// </summary>
    public uint? PowerSaverRestoreThreshold { get; set; }

    private readonly Lock _gate = new();

    /// <summary>串行化"序列化 + 写盘"：后序列化的一定后落盘，磁盘上永远是最新状态。</summary>
    private readonly Lock _writeGate = new();

    // ===== 防抖保存 =====
    private const int SaveDebounceMs = 400;
    private readonly Lock _saveTimerGate = new();
    private Timer? _saveTimer;
    private int _saveDirty;
    private bool _flushed;
    private bool _readOnlyLogged;

    public bool IsProviderEnabled(string id) => IsProviderEnabled(id, defaultEnabled: true);

    public bool IsProviderEnabled(string id, bool defaultEnabled)
    {
        if (string.IsNullOrEmpty(id)) return defaultEnabled;
        lock (_gate)
        {
            return Providers is null || !Providers.TryGetValue(id, out var on) ? defaultEnabled : on;
        }
    }

    public void SetProviderEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            Providers ??= [];
            Providers[id] = enabled;
        }
        Save();
    }

    // ===== 持久化 =====

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // 枚举存成字符串。存数字的话配置文件里是个 0/1/2，用户没法手改，
        // 而这个项目的配置本来就指望人直接编辑。
        // 读取是宽松的：新版本写入的未知枚举值只把那一项回落默认，不会让整份配置被判损坏
        Converters = { new LenientEnumConverterFactory() },
    };

    private static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IslandX");

    internal static string DefaultFilePath => Path.Combine(Directory, "config.json");

    /// <summary>
    /// 测试进程保护开关：开启后，任何尝试写入用户真实 <see cref="DefaultFilePath"/>
    /// （%APPDATA%\IslandX\config.json）的保存调用都会在落盘前立即抛出
    /// <see cref="InvalidOperationException"/>，杜绝自检或探针覆盖真实用户配置。
    /// </summary>
    internal static bool BlockDefaultPathWritesForTests { get; set; }

    /// <summary>
    /// 单实例持久化路径覆写（仅测试用）。非空时 <see cref="Save"/> / <see cref="RequestSave"/>
    /// / <see cref="Flush"/> 均写往该隔离文件而非 <see cref="DefaultFilePath"/>。
    /// </summary>
    [JsonIgnore]
    internal string? PersistencePathOverride { get; set; }

    private static string FilePath => DefaultFilePath;

    private string ResolvePersistencePath()
        => string.IsNullOrWhiteSpace(PersistencePathOverride) ? FilePath : PersistencePathOverride;

    public static AppConfig Load()
    {
        var cfg = LoadFromFile(FilePath);
        Loc.SetLanguage(cfg.Language, notify: false);
        return cfg;
    }

    private const int LoadIoAttempts = 3;
    private const int LoadIoRetryDelayMs = 50;

    internal static AppConfig LoadFromFile(string path)
    {
        if (!File.Exists(path))
            return CreateDefault(readOnly: false);

        // 杀毒软件 / OneDrive 同步可能短暂锁住文件：重试几次。
        // 仍然读不到时**不能**当成损坏 —— 回落默认值并标记只读，否则下一次 Save 会把真实配置覆盖掉
        string? json = null;
        for (var attempt = 1; attempt <= LoadIoAttempts; attempt++)
        {
            try
            {
                json = File.ReadAllText(path);
                break;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // 检查与读取之间文件被删掉了：等同于首次启动
                return CreateDefault(readOnly: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Diag.Log($"[config] 读取 config.json 失败（第 {attempt}/{LoadIoAttempts} 次）: {ex.GetType().Name}: {ex.Message}");
                if (attempt < LoadIoAttempts) Thread.Sleep(LoadIoRetryDelayMs);
            }
        }

        if (json is null)
        {
            Diag.Log("[config] config.json 持续无法读取，本次会话使用默认值且不写回（只读）");
            return CreateDefault(readOnly: true);
        }

        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
            cfg.Normalize();
            return cfg;
        }
        catch (JsonException ex)
        {
            // 只有 JSON 本身坏了才算损坏：备份后回落默认值，允许写回
            Diag.Log($"[config] config.json 解析失败，已备份为 .corrupt 并回落默认: {ex.Message}");
            _ = AtomicFile.BackupCorrupt(path);
            return CreateDefault(readOnly: false);
        }
        catch (Exception ex)
        {
            // 意料之外的异常不能断定文件损坏：保守起见只读，绝不覆盖
            Diag.Log($"[config] 加载 config.json 异常，本次会话只读: {ex}");
            return CreateDefault(readOnly: true);
        }
    }

    private static AppConfig CreateDefault(bool readOnly)
    {
        var cfg = new AppConfig { IsReadOnly = readOnly };
        cfg.Normalize();
        return cfg;
    }

    /// <summary>立即同步保存。用于一次性的关键路径（开关、重置等）；高频改动请用 <see cref="RequestSave"/>。</summary>
    public void Save()
    {
        // 这次写入覆盖了所有待写改动，挂起的防抖保存可以作废
        Interlocked.Exchange(ref _saveDirty, 0);
        SaveToFile(ResolvePersistencePath());
    }

    /// <summary>
    /// 请求一次防抖保存：约 400ms 内没有新的改动才在线程池上真正落盘。
    /// 给滑块拖动这类高频改动用，避免每一帧都在 UI 线程上写盘。
    /// </summary>
    public void RequestSave()
    {
        if (IsReadOnly)
        {
            LogReadOnlySkip();
            return;
        }

        EnsureNotWritingBlockedDefaultPath(ResolvePersistencePath());

        lock (_saveTimerGate)
        {
            if (_flushed)
            {
                // 已经进入退出流程：不再挂定时器，直接同步写，保证不会在单实例锁释放后才落盘
                Save();
                return;
            }

            Volatile.Write(ref _saveDirty, 1);
            _saveTimer ??= new Timer(_ => OnSaveTimer(), null, Timeout.Infinite, Timeout.Infinite);
            _saveTimer.Change(SaveDebounceMs, Timeout.Infinite);
        }
    }

    /// <summary>退出时调用：取消防抖定时器，若有未落盘的改动立即同步写入。</summary>
    public void Flush()
    {
        lock (_saveTimerGate)
        {
            _flushed = true;
            _saveTimer?.Dispose();
            _saveTimer = null;
        }

        if (Interlocked.Exchange(ref _saveDirty, 0) != 0)
            SaveToFile(ResolvePersistencePath());
    }

    private void OnSaveTimer()
    {
        if (Interlocked.Exchange(ref _saveDirty, 0) == 0) return;

        // 后台线程不做 Normalize：它会改写字段，可能和 UI 线程正在进行的多字段赋值交错
        // （比如经纬度刚写了一半就被判成"不成对"清空）。加载时总会再规范化一次
        SaveToFile(ResolvePersistencePath(), normalize: false);
    }

    internal void SaveToFile(string path) => SaveToFile(path, normalize: true);

    private void SaveToFile(string path, bool normalize)
    {
        if (IsReadOnly)
        {
            LogReadOnlySkip();
            return;
        }

        EnsureNotWritingBlockedDefaultPath(path);

        try
        {
            lock (_writeGate)
            {
                string json;
                lock (_gate)
                {
                    if (normalize) Normalize();
                    json = JsonSerializer.Serialize(this, Options);
                }

                // 写盘（WriteThrough）放在 _gate 外：UI 线程查询开关时不必等磁盘
                AtomicFile.WriteText(path, json);
            }
        }
        catch (Exception ex)
        {
            // 磁盘满 / 权限不足 —— 配置丢了不影响本次运行
            Diag.Log($"[config] 保存 config.json 失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void EnsureNotWritingBlockedDefaultPath(string path)
    {
        if (!BlockDefaultPathWritesForTests) return;

        string normalizedTarget;
        string normalizedDefault;
        try
        {
            normalizedTarget = Path.GetFullPath(path);
            normalizedDefault = Path.GetFullPath(DefaultFilePath);
        }
        catch
        {
            normalizedTarget = path;
            normalizedDefault = DefaultFilePath;
        }

        if (string.Equals(normalizedTarget, normalizedDefault, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Blocked write to real user config '{DefaultFilePath}' in test mode. " +
                "Set AppConfig.PersistencePathOverride to an isolated temp path or set IsReadOnly = true.");
        }
    }

    private void LogReadOnlySkip()
    {
        if (_readOnlyLogged) return;
        _readOnlyLogged = true;
        Diag.Log("[config] 配置处于只读会话，跳过保存");
    }

    internal void Normalize()
    {
        Providers ??= [];
        AgyAccountAliases = SanitizeAliases(AgyAccountAliases);
        HiddenAgyAccountKeys = SanitizeAccountKeyList(HiddenAgyAccountKeys);
        if (!IsValidSalt(AgyAccountKeySalt))
            AgyAccountKeySalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        LyricOffsetMs = Math.Clamp(LyricOffsetMs, -1000, 1000);

        if (!Enum.IsDefined(ClipboardRetention))
            ClipboardRetention = ClipboardRetentionMode.FiveHours;
        if (!Enum.IsDefined(FilesRetention))
            FilesRetention = FilesRetentionMode.FiveHours;
        ClipboardCustomRetentionMinutes = ClampCustomRetentionMinutes(ClipboardCustomRetentionMinutes);
        FilesCustomRetentionMinutes = ClampCustomRetentionMinutes(FilesCustomRetentionMinutes);

        var latValid = Latitude is { } lat && double.IsFinite(lat) && lat is >= -90 and <= 90;
        var lonValid = Longitude is { } lon && double.IsFinite(lon) && lon is >= -180 and <= 180;
        if (!latValid || !lonValid)
        {
            Latitude = null;
            Longitude = null;
        }

        WeatherRegion = NormalizeString(WeatherRegion);
        ExpandHotkey = NormalizeString(ExpandHotkey);
        DotHotkey = NormalizeString(DotHotkey);
        SkippedVersion = NormalizeString(SkippedVersion);
        LastLaunchedVersion = NormalizeString(LastLaunchedVersion);
        if (PowerSaverRestoreThreshold is >= 100) PowerSaverRestoreThreshold = null;

        if (!Enum.IsDefined(LyricTranslation))
        {
            LyricTranslation = LyricTranslationMode.Both;
        }

        if (!Enum.IsDefined(Language))
        {
            Language = UiLanguage.En;
        }

        if (!Enum.IsDefined(_surfaceTheme))
        {
            _surfaceTheme = SurfaceThemeMode.Auto;
        }
    }

    /// <summary>按页面分组恢复默认设置（保留 HasSeenWelcome）。</summary>
    public void ResetSection(SettingsSection section)
    {
        switch (section)
        {
            case SettingsSection.General:
                Language = UiLanguage.En;
                SurfaceTheme = SurfaceThemeMode.Auto;
                DotMode = false;
                AutoCheckUpdates = true;
                SkippedVersion = null;
                break;

            case SettingsSection.Modules:
                MediaEnabled = true;
                AirPodsEnabled = true;
                ShelfEnabled = true;
                ClipboardRetention = ClipboardRetentionMode.FiveHours;
                FilesRetention = FilesRetentionMode.FiveHours;
                ClipboardCustomRetentionMinutes = DefaultCustomRetentionMinutes;
                FilesCustomRetentionMinutes = DefaultCustomRetentionMinutes;
                WeatherEnabled = false;
                lock (_gate)
                {
                    Providers ??= [];
                    Providers.Clear();
                    AgyAccountAliases.Clear();
                    RefreshAgyAliasSnapshot();
                    _hiddenAgyAccountKeys.Clear();
                    RefreshHiddenAgyKeySnapshot();
                }
                break;

            case SettingsSection.Music:
                PulseEnabled = true;
                AirPodsEarDetection = true;
                LyricsEnabled = false;
                LyricTranslation = LyricTranslationMode.Both;
                LyricOffsetMs = 0;
                break;

            case SettingsSection.Weather:
                WeatherEnabled = false;
                Latitude = null;
                Longitude = null;
                WeatherRegion = null;
                break;

            case SettingsSection.Hotkeys:
                ExpandHotkey = null;
                DotHotkey = null;
                break;
        }
    }

    /// <summary>恢复全部设置页为默认值（保留 HasSeenWelcome）。</summary>
    public void ResetAll()
    {
        ResetSection(SettingsSection.General);
        ResetSection(SettingsSection.Modules);
        ResetSection(SettingsSection.Music);
        ResetSection(SettingsSection.Weather);
        ResetSection(SettingsSection.Hotkeys);
    }

    // ===== AGY 账号别名（线程安全访问） =====

    /// <summary>后台线程安全：从不可变快照里查别名。</summary>
    public bool TryGetAgyAccountAlias(string? accountKey, [NotNullWhen(true)] out string? alias)
    {
        alias = null;
        if (string.IsNullOrEmpty(accountKey)) return false;
        return _agyAliasSnapshot.TryGetValue(accountKey, out alias);
    }

    /// <summary>
    /// 设置或清除（别名为空）某个账号键的短别名，并刷新快照。
    /// <paramref name="legacyAccountKey"/> 是同一账号的旧版无盐哈希键，一并移除以完成迁移。
    /// </summary>
    public void SetAgyAccountAlias(string accountKey, string? rawAlias, string? legacyAccountKey = null)
    {
        if (string.IsNullOrWhiteSpace(accountKey)) return;

        var clean = SanitizeAgyAlias(rawAlias);
        lock (_gate)
        {
            if (string.IsNullOrEmpty(clean))
                AgyAccountAliases.Remove(accountKey);
            else
                AgyAccountAliases[accountKey] = clean;

            if (!string.IsNullOrEmpty(legacyAccountKey)
                && !string.Equals(legacyAccountKey, accountKey, StringComparison.Ordinal))
            {
                AgyAccountAliases.Remove(legacyAccountKey);
            }

            RefreshAgyAliasSnapshot();
        }
    }

    /// <summary>把旧版无盐哈希键下的别名迁移到新的 HMAC 键下。返回是否发生了迁移。</summary>
    public bool MigrateAgyAccountAlias(string legacyAccountKey, string accountKey)
    {
        if (string.IsNullOrEmpty(legacyAccountKey) || string.IsNullOrEmpty(accountKey)
            || string.Equals(legacyAccountKey, accountKey, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_gate)
        {
            if (!AgyAccountAliases.Remove(legacyAccountKey, out var alias)) return false;
            AgyAccountAliases.TryAdd(accountKey, alias);
            RefreshAgyAliasSnapshot();
            return true;
        }
    }

    /// <summary>账号键 HMAC 盐（已保证存在：Normalize 会补生成）。</summary>
    public byte[] GetAgyAccountKeySaltBytes()
    {
        lock (_gate)
        {
            if (!IsValidSalt(AgyAccountKeySalt))
                AgyAccountKeySalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            return Convert.FromBase64String(AgyAccountKeySalt!);
        }
    }

    private static bool IsValidSalt(string? salt)
    {
        if (string.IsNullOrWhiteSpace(salt)) return false;
        Span<byte> buffer = stackalloc byte[64];
        return Convert.TryFromBase64String(salt, buffer, out var written) && written >= 16;
    }

    private void RefreshAgyAliasSnapshot()
        => _agyAliasSnapshot = _agyAccountAliases.ToFrozenDictionary(StringComparer.Ordinal);

    private void RefreshHiddenAgyKeySnapshot()
        => _hiddenAgyKeySnapshot = _hiddenAgyAccountKeys.ToFrozenSet(StringComparer.Ordinal);

    // ===== AGY 账号移出/恢复（线程安全访问，仅存不透明键） =====

    /// <summary>后台线程安全：判断该不透明账号键是否已被用户移出。</summary>
    public bool IsAgyAccountHidden(string? accountKey)
        => !string.IsNullOrEmpty(accountKey) && _hiddenAgyKeySnapshot.Contains(accountKey);

    /// <summary>移出一个 AGY 账号（同时清理其旧版无盐哈希键），并刷新只读快照。</summary>
    public bool HideAgyAccount(string accountKey, string? legacyAccountKey = null)
    {
        var clean = SanitizeAccountKey(accountKey);
        if (string.IsNullOrEmpty(clean)) return false;

        lock (_gate)
        {
            var changed = false;
            if (!string.IsNullOrEmpty(legacyAccountKey)
                && !string.Equals(legacyAccountKey, clean, StringComparison.Ordinal))
            {
                changed |= _hiddenAgyAccountKeys.Remove(legacyAccountKey);
            }

            if (!_hiddenAgyAccountKeys.Contains(clean, StringComparer.Ordinal))
            {
                _hiddenAgyAccountKeys.Add(clean);
                changed = true;
            }

            if (changed) RefreshHiddenAgyKeySnapshot();
            return changed;
        }
    }

    /// <summary>恢复单个被移出的 AGY 账号。</summary>
    public bool UnhideAgyAccount(string accountKey, string? legacyAccountKey = null)
    {
        if (string.IsNullOrWhiteSpace(accountKey)) return false;

        lock (_gate)
        {
            var removed = _hiddenAgyAccountKeys.Remove(accountKey.Trim());
            if (!string.IsNullOrEmpty(legacyAccountKey))
                removed |= _hiddenAgyAccountKeys.Remove(legacyAccountKey);
            if (removed) RefreshHiddenAgyKeySnapshot();
            return removed;
        }
    }

    /// <summary>恢复全部被移出的 AGY 账号，返回恢复个数。</summary>
    public int RestoreAllHiddenAgyAccounts()
    {
        lock (_gate)
        {
            var count = _hiddenAgyAccountKeys.Count;
            if (count == 0) return 0;
            _hiddenAgyAccountKeys.Clear();
            RefreshHiddenAgyKeySnapshot();
            return count;
        }
    }

    /// <summary>将旧版无盐隐藏账号键迁移到新的 HMAC 键下。</summary>
    public bool MigrateHiddenAgyAccountKey(string legacyAccountKey, string accountKey)
    {
        if (string.IsNullOrEmpty(legacyAccountKey) || string.IsNullOrEmpty(accountKey)
            || string.Equals(legacyAccountKey, accountKey, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_gate)
        {
            if (!_hiddenAgyAccountKeys.Remove(legacyAccountKey)) return false;
            if (!_hiddenAgyAccountKeys.Contains(accountKey, StringComparer.Ordinal))
                _hiddenAgyAccountKeys.Add(accountKey);
            RefreshHiddenAgyKeySnapshot();
            return true;
        }
    }

    private static string SanitizeAccountKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey)) return string.Empty;
        var key = rawKey.Trim();
        if (key.Length > 64
            || key.Contains('@', StringComparison.Ordinal)
            || key.Contains('/', StringComparison.Ordinal)
            || key.Contains('\\', StringComparison.Ordinal))
        {
            return string.Empty;
        }
        return key;
    }

    private static List<string> SanitizeAccountKeyList(IEnumerable<string>? source)
    {
        var list = new List<string>();
        if (source is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in source)
        {
            var clean = SanitizeAccountKey(raw);
            if (!string.IsNullOrEmpty(clean) && seen.Add(clean))
                list.Add(clean);
        }
        return list;
    }

    /// <summary>
    /// 清理 AGY 账号短别名：去除首尾空白、拒绝任何含 '@' 的输入、按字素簇截断至最多 6 个字符。
    /// </summary>
    public static string SanitizeAgyAlias(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        var trimmed = raw.Trim();
        if (trimmed.Contains('@', StringComparison.Ordinal))
            return string.Empty;

        var info = new StringInfo(trimmed);
        if (info.LengthInTextElements <= 6)
            return trimmed;

        return info.SubstringByTextElements(0, 6).TrimEnd();
    }

    private static Dictionary<string, string> SanitizeAliases(Dictionary<string, string>? source)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is null || source.Count == 0) return clean;

        foreach (var (rawKey, rawValue) in source)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) continue;
            var key = rawKey.Trim();
            if (key.Contains('@', StringComparison.Ordinal)) continue;

            var alias = SanitizeAgyAlias(rawValue);
            if (string.IsNullOrEmpty(alias)) continue;

            clean[key] = alias;
        }

        return clean;
    }

    private static string? NormalizeString(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// 宽松的字符串枚举转换器：写出成员名；读取时认不出的值（新版本新增的枚举成员、手改写错）
/// 回落到该枚举的默认值（第一个成员），而不是抛异常让整份配置被判为损坏。
/// </summary>
internal sealed class LenientEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        => (JsonConverter?)Activator.CreateInstance(typeof(LenientEnumConverter<>).MakeGenericType(typeToConvert));

    private sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                    {
                        var text = reader.GetString();
                        if (!string.IsNullOrWhiteSpace(text)
                            && Enum.TryParse<T>(text.Trim(), ignoreCase: true, out var parsed)
                            && Enum.IsDefined(parsed))
                        {
                            return parsed;
                        }
                        return default;
                    }

                case JsonTokenType.Number:
                    {
                        if (reader.TryGetInt64(out var number))
                        {
                            var value = (T)Enum.ToObject(typeof(T), number);
                            if (Enum.IsDefined(value)) return value;
                        }
                        return default;
                    }

                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    reader.Skip();
                    return default;

                default:
                    return default;
            }
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }
}
