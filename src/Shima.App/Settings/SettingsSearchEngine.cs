using System.Collections.Frozen;
using System.Numerics;
using System.Text;
using Shima.Core;
using Shima.Plugins;

namespace Shima.Settings;

internal sealed record SettingsSearchEntry(
    string Id,
    int TabIndex,
    string TargetName,
    string? DrawerName,
    bool IsPluginPanelTarget,
    Func<string> GetTitle,
    Func<string> GetDescription,
    Func<string> GetPathLabel,
    string[] Keywords,
    Func<DateTime, bool>? IsAvailable = null,
    string? DynamicPluginId = null);

internal sealed record SettingsSearchHit(
    SettingsSearchEntry Entry,
    string Title,
    string Description,
    string PathLabel,
    int Score,
    string MatchReason);

internal sealed record DynamicPluginSearchItem(
    string PluginId,
    string Name,
    string Description);

/// <summary>
/// 设置页零依赖纯 C# 四层模糊搜索引擎（&lt;1 ms 延迟，0% 静态 CPU）：
/// <list type="bullet">
///   <item>Layer 1：精编中英双语同义词与口语痛点词库</item>
///   <item>Layer 2：内置紧凑汉语拼音全拼与首字母查找表</item>
///   <item>Layer 3：多词乱序匹配、有序子序列、中文 2-gram 重叠与有界 Damerau-Levenshtein 拼写容错</item>
///   <item>Layer 4：确定性加权排序与零垃圾噪音拦截</item>
/// </list>
/// </summary>
internal static class SettingsSearchEngine
{
    private const int TabGeneral = 0;
    private const int TabModules = 1;
    private const int TabMusic = 2;
    private const int TabPlugins = 3;
    private const int TabAbout = 4;

    private static string Path(Func<string> tab, string enSub, string zhSub) =>
        $"{tab()} › {Loc.Pick(enSub, zhSub)}";

    private static string PathGeneral(string enSub, string zhSub) => Path(() => Loc.Settings.NavGeneral, enSub, zhSub);
    private static string PathModules(string enSub, string zhSub) => Path(() => Loc.Settings.NavModules, enSub, zhSub);
    private static string PathMusic(string enSub, string zhSub) => Path(() => Loc.Settings.NavMusic, enSub, zhSub);
    private static string PathPlugins(string enSub, string zhSub) => Path(() => Loc.Settings.NavPlugins, enSub, zhSub);
    private static string PathAbout(string enSub, string zhSub) => Path(() => Loc.Settings.NavAbout, enSub, zhSub);

    private static readonly SettingsSearchEntry[] StaticCatalog =
    [
        // ==================== Tab 0: 通用 (General) ====================
        new(
            Id: "general.language",
            TabIndex: TabGeneral,
            TargetName: "LangSegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LanguageLabel,
            GetDescription: () => Loc.Settings.LanguageHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "界面语言", "语言", "中文", "英文", "简体中文", "英语", "切换语言", "中英文", "双语", "翻译界面",
                "language", "english", "chinese", "zh", "en", "i18n", "locale", "ui language",
            ]),
        new(
            Id: "general.theme",
            TabIndex: TabGeneral,
            TargetName: "ThemeSegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.SurfaceThemeLabel,
            GetDescription: () => Loc.Settings.SurfaceThemeHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "外观", "主题", "深色", "浅色", "自动", "夜间模式", "深色模式", "浅色模式", "白色", "黑色",
                "暗黑", "变白", "深色背景自动变白", "太黑看不清", "换颜色", "颜色",
                "appearance", "theme", "dark", "light", "auto", "surface", "adaptive", "color", "night",
            ]),
        new(
            Id: "general.dot_mode",
            TabIndex: TabGeneral,
            TargetName: "DotModeBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.DotModeLabel,
            GetDescription: () => Loc.Settings.DotModeCardHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "灵动点模式", "灵动点", "细横条", "顶部横条", "小横条", "极简模式", "缩小", "收起成条",
                "不占地方", "挡视线", "太宽", "横杠",
                "dot", "dot mode", "slim", "bar", "pill", "minimal", "compact", "tiny", "shrink",
            ]),
        new(
            Id: "general.dot_click_only",
            TabIndex: TabGeneral,
            TargetName: "DotClickOnlyBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.DotClickOnlyLabel,
            GetDescription: () => Loc.Settings.DotClickOnlyCardHint,
            GetPathLabel: () => PathGeneral("Dot mode", "灵动点模式"),
            Keywords:
            [
                "仅点击灵动点展开", "点击展开", "点击灵动点", "灵动点", "挡浏览器", "遮挡", "标签页",
                "关闭按钮", "误触", "移上去", "划过不展开", "关闭悬停", "鼠标穿透", "浏览器标签",
                "点不到标签页", "关不掉网页", "感应区", "穿透",
                "browser", "tab", "tabs", "close button", "hover", "click", "click only", "dot",
                "obstruct", "block", "pass through", "accidental", "unobstructed",
            ]),
        new(
            Id: "general.edge_hide",
            TabIndex: TabGeneral,
            TargetName: "EdgeHideBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.EdgeHideLabel,
            GetDescription: () => Loc.Settings.EdgeHideHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords: ["贴边", "自动隐藏", "闲置", "延迟", "edge", "auto-hide", "idle"]),
        new(
            Id: "general.hover_auto_expand",
            TabIndex: TabGeneral,
            TargetName: "HoverAutoExpandBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.HoverAutoExpandLabel,
            GetDescription: () => Loc.Settings.HoverAutoExpandCardHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "悬停自动展开", "悬停展开", "鼠标移入", "鼠标滑过", "自动展开", "自动收起", "移开收起", "悬停",
                "hover", "auto expand", "mouseover", "expand on hover", "collapse", "detail card",
            ]),
        new(
            Id: "general.reduced_motion",
            TabIndex: TabGeneral,
            TargetName: "ReducedMotionBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ReducedMotionLabel,
            GetDescription: () => Loc.Settings.ReducedMotionCardHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "减弱动态效果", "减弱动态", "减少动画", "关闭动画", "关闭动效", "关闭特效", "彩窗", "玫瑰彩窗",
                "水波", "前奏", "省电", "静止", "无动画", "直切",
                "reduce motion", "reduced motion", "animation", "animations", "disable effects", "rose window", "intro wave", "calm",
            ]),
        new(
            Id: "general.christmas_hat",
            TabIndex: TabGeneral,
            TargetName: "ChristmasHatBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ChristmasHatLabel,
            GetDescription: () => Loc.Settings.ChristmasHatCardHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "圣诞帽装饰", "圣诞帽", "圣诞", "帽子", "圣诞节", "节日", "装饰", "羊毛帽", "红帽子", "平安夜",
                "christmas", "christmas hat", "santa", "hat", "xmas", "festive", "holiday", "december",
            ],
            IsAvailable: IslandWindow.HasChristmasHat),
        new(
            Id: "general.reset_position",
            TabIndex: TabGeneral,
            TargetName: "ResetPositionButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ResetPositionLabel,
            GetDescription: () => Loc.Settings.ResetPositionHint,
            GetPathLabel: () => PathGeneral("Appearance & Position", "岛体外观与位置"),
            Keywords:
            [
                "窗口位置复位", "居中召回岛体", "重置位置", "复位", "找不到了", "跑偏了", "拖丢了",
                "回到中间", "主屏顶部", "居中", "位置",
                "reset position", "recenter", "re-center", "center", "lost island", "offscreen", "position",
            ]),
        new(
            Id: "general.monitor_target",
            TabIndex: TabGeneral,
            TargetName: "MonitorTargetSegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.MonitorTargetLabel,
            GetDescription: () => Loc.Settings.MonitorTargetHint,
            GetPathLabel: () => PathGeneral("Display & Behavior", "显示与行为"),
            Keywords:
            [
                "显示位置", "显示器", "多屏", "双屏", "副屏", "主显示器", "主屏", "跟随鼠标",
                "指定屏幕", "跨屏", "换屏幕", "停靠",
                "display", "monitor", "screen", "multi-monitor", "primary", "follow cursor", "specific",
            ]),
        new(
            Id: "general.monitor_select",
            TabIndex: TabGeneral,
            TargetName: "MonitorSelectCombo",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.MonitorSelectLabel,
            GetDescription: () => Loc.Settings.MonitorSelectHint,
            GetPathLabel: () => PathGeneral("Display & Behavior", "显示与行为"),
            Keywords:
            [
                "目标显示器", "选择屏幕", "指定显示器", "哪块屏", "外接显示器", "副屏", "扩展屏",
                "target display", "select monitor", "specific screen", "external monitor",
            ]),
        new(
            Id: "general.island_scale",
            TabIndex: TabGeneral,
            TargetName: "IslandScaleSegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.IslandScaleLabel,
            GetDescription: () => Loc.Settings.IslandScaleHint,
            GetPathLabel: () => PathGeneral("Display & Behavior", "显示与行为"),
            Keywords:
            [
                "岛体缩放", "缩放", "大小", "尺寸", "太大", "太小", "放大", "缩小", "紧凑", "标准", "宽大",
                "90%", "100%", "115%", "比例",
                "dpi", "scale", "size", "compact", "standard", "large", "zoom", "bigger", "smaller",
            ]),
        new(
            Id: "general.fullscreen_behavior",
            TabIndex: TabGeneral,
            TargetName: "FullscreenBehaviorSegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.FullscreenBehaviorLabel,
            GetDescription: () => Loc.Settings.FullscreenBehaviorHint,
            GetPathLabel: () => PathGeneral("Display & Behavior", "显示与行为"),
            Keywords:
            [
                "全屏避让", "全屏", "全屏时自动隐藏", "全屏自动隐藏", "全屏隐藏", "自动隐藏", "自动避让",
                "仅游戏避让", "始终显示", "打游戏遮挡", "看视频遮挡", "浏览器f11", "全屏不隐藏", "游戏",
                "fullscreen", "full screen", "auto-hide", "autohide", "hide", "games only", "always show",
                "video", "game", "f11",
            ]),
        new(
            Id: "general.auto_start",
            TabIndex: TabGeneral,
            TargetName: "AutoStartBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AutoStartLabel,
            GetDescription: () => Loc.Settings.AutoStartCardHint,
            GetPathLabel: () => PathGeneral("System Integration", "系统集成"),
            Keywords:
            [
                "开机自动启动", "开机自启", "自启动", "启动", "随系统启动", "登录启动", "自动运行", "开机",
                "startup", "auto start", "autostart", "boot", "launch at startup", "login", "windows startup",
            ]),
        new(
            Id: "general.start_menu",
            TabIndex: TabGeneral,
            TargetName: "StartMenuBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.StartMenuLabel,
            GetDescription: () => Loc.Settings.StartMenuCardHint,
            GetPathLabel: () => PathGeneral("System Integration", "系统集成"),
            Keywords:
            [
                "加进开始菜单", "开始菜单", "快捷方式", "系统搜索", "固定开始菜单", "桌面快捷方式",
                "start menu", "shortcut", "windows search", "pin",
            ]),

        // ==================== Tab 1: 功能 (Modules) ====================
        new(
            Id: "modules.media",
            TabIndex: TabModules,
            TargetName: "MediaEnabledBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ModuleMediaLabel,
            GetDescription: () => Loc.Settings.ModuleMediaHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords:
            [
                "音乐与媒体", "音乐模块", "媒体", "播放控制", "听歌", "切歌", "关闭音乐", "音乐开关",
                "music", "media", "player", "playback", "audio", "song", "spotify",
            ]),
        new(
            Id: "modules.weather",
            TabIndex: TabModules,
            TargetName: "WeatherBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ModuleWeatherLabel,
            GetDescription: () => Loc.Settings.ModuleWeatherHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords:
            [
                "天气与降水提醒", "天气", "下雨", "降水", "预报", "气象预警", "暴雨", "雷雨", "气温", "温度", "体感",
                "weather", "rain", "forecast", "alert", "warning", "temperature", "storm",
            ]),
        new(
            Id: "modules.weather_detect",
            TabIndex: TabModules,
            TargetName: "DetectButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.DetectCurrentButton,
            GetDescription: () => Loc.Settings.WeatherCardHint,
            GetPathLabel: () => PathModules("Weather", "天气与降水提醒"),
            Keywords:
            [
                "检测当前位置", "检测一次", "定位", "自动定位", "获取位置", "查位置", "位置不准", "定位失败", "天气定位",
                "detect location", "geolocation", "gps", "auto locate", "location", "weather location",
            ]),
        new(
            Id: "modules.weather_coords",
            TabIndex: TabModules,
            TargetName: "LatBox",
            DrawerName: "WeatherDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LocationLabel,
            GetDescription: () => Loc.Settings.ManualLocationHint,
            GetPathLabel: () => PathModules("Weather › Location", "天气 › 位置"),
            Keywords:
            [
                "手动位置", "经纬度", "纬度", "经度", "坐标", "手填坐标", "天气坐标", "位置",
                "latitude", "longitude", "lat", "lon", "coordinates", "manual location",
            ]),
        new(
            Id: "modules.weather_region",
            TabIndex: TabModules,
            TargetName: "RegionBox",
            DrawerName: "WeatherDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.RegionLabel,
            GetDescription: () => Loc.Settings.RegionCardHint,
            GetPathLabel: () => PathModules("Weather › Location", "天气 › 位置"),
            Keywords:
            [
                "行政区", "城市", "省份", "地区", "手填城市", "天气城市", "修改城市", "预警地区",
                "region", "city", "province", "area", "district", "weather alert",
            ]),
        new(
            Id: "modules.bluetooth",
            TabIndex: TabModules,
            TargetName: "BluetoothBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.BluetoothAlertsLabel,
            GetDescription: () => Loc.Settings.BluetoothAlertsHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords: ["蓝牙", "连接提醒", "低电量", "手柄", "鼠标", "bluetooth", "alert", "device"]),
        new(
            Id: "modules.agent_alerts",
            TabIndex: TabModules,
            TargetName: "AgentAlertsBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AgentAlertsLabel,
            GetDescription: () => Loc.Settings.AgentAlertsHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords: ["agent", "完成提醒", "任务提醒", "codex", "antigravity"]),
        new(
            Id: "modules.airpods",
            TabIndex: TabModules,
            TargetName: "AirPodsModuleBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ModuleAirPodsLabel,
            GetDescription: () => Loc.Settings.ModuleAirPodsHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords:
            [
                "airpods蓝牙交互", "airpods", "蓝牙", "耳机", "开盖弹窗", "耳机电量", "苹果耳机", "连接动画", "蓝牙耳机",
                "bluetooth", "earbuds", "headphones", "popup", "battery", "lid", "apple",
            ]),
        new(
            Id: "modules.shelf",
            TabIndex: TabModules,
            TargetName: "ShelfModuleBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ModuleShelfLabel,
            GetDescription: () => Loc.Settings.ModuleShelfHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords:
            [
                "剪贴板与文件中转站", "剪贴板", "复制历史", "剪切板", "文件中转站", "文件暂存", "文件板",
                "拖放文件", "暂存", "粘贴板",
                "clipboard", "copy history", "file shelf", "files", "stash", "drop", "drag", "paste", "shelf",
            ]),
        new(
            Id: "modules.clip_retention",
            TabIndex: TabModules,
            TargetName: "ClipRetentionSegRoot",
            DrawerName: "RetentionDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ClipboardRetentionLabel,
            GetDescription: () => Loc.Settings.CustomRetentionHint,
            GetPathLabel: () => PathModules("Shelf › Retention", "中转站 › 留存时长"),
            Keywords:
            [
                "剪贴板留存", "剪贴板保存时长", "复制记录过期", "保留多久", "留存时间", "剪贴板过期", "永久保留",
                "clipboard retention", "history duration", "expire", "keep", "retention",
            ]),
        new(
            Id: "modules.files_retention",
            TabIndex: TabModules,
            TargetName: "FilesRetentionSegRoot",
            DrawerName: "RetentionDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.FilesRetentionLabel,
            GetDescription: () => Loc.Settings.CustomRetentionHint,
            GetPathLabel: () => PathModules("Shelf › Retention", "中转站 › 留存时长"),
            Keywords:
            [
                "文件板留存", "文件暂存时长", "文件过期", "退出清空", "文件保留多久", "暂存留存",
                "file shelf retention", "files retention", "clear on exit", "expire", "duration",
            ]),
        new(
            Id: "modules.agy_quota",
            TabIndex: TabModules,
            TargetName: "AgyQuotaBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ModuleAgyQuotaLabel,
            GetDescription: () => Loc.Settings.ModuleAgyQuotaHint,
            GetPathLabel: () => PathModules("Core Modules", "核心模块"),
            Keywords:
            [
                "agy额度监控", "agy", "antigravity", "额度", "配额", "用量", "上下文", "任务清单",
                "tokens", "context", "quota", "monitor", "usage", "ai",
            ]),
        new(
            Id: "modules.agy_aliases",
            TabIndex: TabModules,
            TargetName: "AgyAliasesPanel",
            DrawerName: "AgyDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AgyAliasesTitle,
            GetDescription: () => Loc.Settings.AgyAliasesHint,
            GetPathLabel: () => PathModules("AGY › Manage", "AGY 额度 › 管理"),
            Keywords:
            [
                "已识别账号", "agy账号", "短别名", "账号别名", "多账号", "重命名账号", "删除账号", "恢复账号",
                "隐藏账号", "主号", "备号",
                "agy", "account", "accounts", "alias", "aliases", "rename", "hide", "restore",
            ]),
        new(
            Id: "modules.agy_sync",
            TabIndex: TabModules,
            TargetName: "AgySyncToolButton",
            DrawerName: "AgyDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AgySyncToolButton,
            GetDescription: () => Loc.Settings.ModuleAgyQuotaHint,
            GetPathLabel: () => PathModules("AGY › Manage", "AGY 额度 › 管理"),
            Keywords:
            [
                "独立额度同步组件", "agy同步", "实时额度", "同步工具", "配额同步",
                "quota sync", "standalone", "sync", "agy",
            ]),
        new(
            Id: "modules.system_events",
            TabIndex: TabModules,
            TargetName: "ProviderList",
            DrawerName: "SystemDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.SectionSystemEvents,
            GetDescription: () => Loc.Settings.EventsHint,
            GetPathLabel: () => PathModules("System alerts", "系统弹窗"),
            Keywords:
            [
                "系统状态提醒", "系统弹窗", "系统事件", "电源", "电量", "充电", "音量", "静音", "u盘",
                "插拔", "网络状态", "断网", "大写锁定", "麦克风", "亮度", "下载完成", "省电模式", "轻提示",
                "整点报时", "报时",
                "system notifications", "alerts", "events", "power", "battery", "volume", "usb",
                "network", "wifi", "caps lock", "mic", "brightness", "toast", "popups", "hourly chime",
            ]),
        new(
            Id: "modules.clock_chime",
            TabIndex: TabModules,
            TargetName: "ClockChimeSection",
            DrawerName: "SystemDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ClockChimeTitle,
            GetDescription: () => Loc.Settings.ClockChimeHint,
            GetPathLabel: () => PathModules("System alerts › Hourly Chime", "系统弹窗 › 整点报时"),
            Keywords:
            [
                "整点报时", "报时", "半点报时", "自定义报时", "自定义时间", "自定义时刻", "定时提醒",
                "报时频率", "生效时段", "免打扰", "夜间静音", "固定时刻", "试弹", "闹钟",
                "hourly chime", "time chime", "chime", "custom time", "custom times", "schedule",
                "frequency", "active hours", "quiet hours", "reminder", "half hour", "quarter hour",
            ]),
        new(
            Id: "modules.toolbar",
            TabIndex: TabModules,
            TargetName: "ToolbarRowsPanel",
            DrawerName: "ToolbarDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.SectionToolbarLayout,
            GetDescription: () => Loc.Settings.ToolbarLayoutHint,
            GetPathLabel: () => PathModules("Right-click toolbar layout", "右键工具栏布局"),
            Keywords:
            [
                "右键工具栏", "工具栏布局", "工具栏排序", "排序", "隐藏图标", "显示图标", "重置工具栏",
                "右键菜单", "图标顺序", "调整顺序",
                "toolbar", "right click", "right-click", "order", "reorder", "layout", "icons", "visibility",
            ]),
        new(
            Id: "modules.hotkeys",
            TabIndex: TabModules,
            TargetName: "HotkeysDrawer",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.NavHotkeys,
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "快捷键", "热键", "全局热键", "组合键", "按键绑定", "重置快捷键", "改键",
                "shortcuts", "hotkeys", "keybindings", "keyboard", "keys", "ctrl", "alt", "win",
            ]),
        new(
            Id: "modules.hotkey_right_dbl",
            TabIndex: TabModules,
            TargetName: "HotkeyRightDoubleClickButton",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.HotkeyIslandRightDoubleClick,
            GetDescription: () => Loc.Settings.HotkeyRightDoubleClickTooltip,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "右键双击灵动岛", "右键双击", "鼠标快捷键", "特殊键", "双击右键", "右键",
                "double right click", "right double click", "mouse", "special trigger", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_expand",
            TabIndex: TabModules,
            TargetName: "ExpandHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Expand),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "展开收起", "展开快捷键", "呼出灵动岛", "打开岛", "快捷键", "热键",
                "expand", "collapse", "toggle", "hotkey", "shortcut",
            ]),
        new(
            Id: "modules.hotkey_dot",
            TabIndex: TabModules,
            TargetName: "DotHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Dot),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "灵动点模式快捷键", "灵动点热键", "切换灵动点", "快捷键", "热键",
                "dot mode hotkey", "dot shortcut", "toggle dot", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_clipboard",
            TabIndex: TabModules,
            TargetName: "ClipboardHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Clipboard),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "打开剪贴板", "剪贴板快捷键", "粘贴板热键", "呼出剪贴板", "快捷键",
                "clipboard hotkey", "clipboard shortcut", "paste", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_files",
            TabIndex: TabModules,
            TargetName: "FilesHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Files),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "打开文件中转", "文件板快捷键", "文件暂存热键", "快捷键",
                "file shelf hotkey", "files shortcut", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_plugins",
            TabIndex: TabModules,
            TargetName: "PluginsHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Plugins),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "打开插件", "插件快捷键", "插件热键", "快捷键",
                "plugins hotkey", "plugins shortcut", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_settings",
            TabIndex: TabModules,
            TargetName: "SettingsHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Settings),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "打开设置", "设置快捷键", "偏好设置热键", "快捷键",
                "settings hotkey", "preferences shortcut", "hotkey",
            ]),
        new(
            Id: "modules.hotkey_hide",
            TabIndex: TabModules,
            TargetName: "HideHotkeyBox",
            DrawerName: "HotkeysDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Hotkey.DisplayName(HotkeyKind.Hide),
            GetDescription: () => Loc.Settings.HotkeysCardHint,
            GetPathLabel: () => PathModules("Shortcuts", "快捷键"),
            Keywords:
            [
                "暂隐显示灵动岛", "隐藏", "暂隐", "老板键", "一键隐藏", "隐藏灵动岛", "隐藏快捷键", "快捷键",
                "boss", "boss key", "hide", "show", "panic", "stealth", "hide island", "shortcut", "hotkey",
            ]),

        // ==================== Tab 2: 音乐与歌词 (Music & Lyrics) ====================
        new(
            Id: "music.pulse",
            TabIndex: TabMusic,
            TargetName: "PulseBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.PulseLabel,
            GetDescription: () => Loc.Settings.PulseCardHint,
            GetPathLabel: () => PathMusic("Playback and lyrics", "播放与歌词"),
            Keywords:
            [
                "频谱随音乐律动", "音频频谱", "频谱", "律动", "波形", "柱状图", "跳动", "可视化",
                "spectrum", "pulse", "visualizer", "bars", "audio", "beat", "waveform",
            ]),
        new(
            Id: "music.ear_detection",
            TabIndex: TabMusic,
            TargetName: "EarDetectionBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.EarDetectionShortLabel,
            GetDescription: () => Loc.Settings.EarDetectionCardHint,
            GetPathLabel: () => PathMusic("Playback and lyrics", "播放与歌词"),
            Keywords:
            [
                "摘下airpods自动暂停", "摘耳暂停", "入耳检测", "佩戴检测", "摘下暂停", "戴上恢复", "耳机暂停", "自动暂停",
                "ear detection", "auto pause", "airpods", "remove", "in-ear", "resume", "headphones",
            ]),
        new(
            Id: "music.lyrics",
            TabIndex: TabMusic,
            TargetName: "LyricsBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricsLabel,
            GetDescription: () => Loc.Settings.LyricsCardHint,
            GetPathLabel: () => PathMusic("Playback and lyrics", "播放与歌词"),
            Keywords:
            [
                "显示逐句歌词", "歌词", "桌面歌词", "滚动歌词", "逐字歌词", "实时歌词", "听歌看词", "关闭歌词",
                "lyrics", "lyric", "live lyrics", "synced lyrics", "lrc", "yrc", "ttml", "karaoke",
            ]),
        new(
            Id: "music.lyric_translation",
            TabIndex: TabMusic,
            TargetName: "SegRoot",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricTranslationLabel,
            GetDescription: () => Loc.Settings.LyricTranslationCardHint,
            GetPathLabel: () => PathMusic("Playback and lyrics", "播放与歌词"),
            Keywords:
            [
                "外语歌的翻译", "外语歌翻译", "歌词翻译", "译文", "双语歌词", "原文", "只显示译文", "只显示原文",
                "日语翻译", "英语翻译", "韩语翻译", "翻译",
                "translation", "translate", "bilingual", "foreign lyrics", "original", "subtitle",
            ]),
        new(
            Id: "music.netease_guide",
            TabIndex: TabMusic,
            TargetName: "OpenNetEaseGuideButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.NetEaseGuideCardTitle,
            GetDescription: () => Loc.Settings.NetEaseGuideCardHint,
            GetPathLabel: () => PathMusic("Player Setup Guide", "播放器接入指南"),
            Keywords:
            [
                "网易云不显示歌", "网易云不显示歌词", "网易云不显示", "网易云", "网易云音乐", "不显示歌词",
                "不显示歌名", "不显示封面", "抓不到歌", "没反应", "开启smtc", "smtc", "3步开启", "接入指南",
                "netease", "cloud music", "ncm", "missing tracks", "not showing", "guide", "setup",
            ]),
        new(
            Id: "music.lyric_auto_latency",
            TabIndex: TabMusic,
            TargetName: "LyricAutoLatencyBox",
            DrawerName: "TimingDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricAutoLatencyLabel,
            GetDescription: () => Loc.Settings.LyricAutoLatencyHint,
            GetPathLabel: () => PathMusic("Timing · Fine-tune", "歌词同步 · 微调"),
            Keywords:
            [
                "自动对齐耳机歌词", "蓝牙延迟", "蓝牙歌词同步", "歌词抢拍", "自动延迟校准", "耳机延迟",
                "无线耳机", "自适应延迟", "对齐", "蓝牙",
                "auto latency", "bluetooth", "bluetooth delay", "headphone sync", "adaptive", "calibration", "sync",
            ]),
        new(
            Id: "music.lyric_offset_speaker",
            TabIndex: TabMusic,
            TargetName: "LyricOffsetSlider",
            DrawerName: "TimingDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricOffsetShortLabel,
            GetDescription: () => Loc.Settings.LyricOffsetHint,
            GetPathLabel: () => PathMusic("Timing · Fine-tune", "歌词同步 · 微调"),
            Keywords:
            [
                "歌词偏移", "扬声器歌词偏移", "歌词慢了", "歌词快了", "对不上", "不同步", "延迟", "提前",
                "滞后", "微调", "时间轴", "外放", "喇叭", "同步",
                "lyric offset", "lyrics offset", "timing", "sync", "delay", "early", "late",
                "out of sync", "speaker", "ms", "fine-tune",
            ]),
        new(
            Id: "music.lyric_offset_headphone",
            TabIndex: TabMusic,
            TargetName: "LyricOffsetHeadphoneSlider",
            DrawerName: "TimingDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricOffsetHeadphoneLabel,
            GetDescription: () => Loc.Settings.LyricOffsetHint,
            GetPathLabel: () => PathMusic("Timing · Fine-tune", "歌词同步 · 微调"),
            Keywords:
            [
                "耳机歌词偏移", "airpods歌词偏移", "耳机延迟", "耳机歌词慢了", "耳机歌词快了", "耳机对不上",
                "蓝牙歌词慢了", "蓝牙耳机微调", "歌词偏移", "耳机",
                "headphone offset", "airpods offset", "bluetooth offset", "earphone", "delay", "sync", "offset",
            ]),
        new(
            Id: "music.lyric_offset_player",
            TabIndex: TabMusic,
            TargetName: "LyricPlayerCombo",
            DrawerName: "TimingDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricOffsetPlayerLabel,
            GetDescription: () => Loc.Settings.LyricOffsetPlayerHint,
            GetPathLabel: () => PathMusic("Timing · Fine-tune", "歌词同步 · 微调"),
            Keywords: ["应用延迟", "播放器偏移", "按应用", "播放器独立微调", "移除播放器", "Apple Music", "网易云", "per-app", "player offset"]),
        new(
            Id: "music.lyric_offset_track",
            TabIndex: TabMusic,
            TargetName: "LyricOffsetTrackSlider",
            DrawerName: "TimingDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricOffsetTrackLabel,
            GetDescription: () => Loc.Settings.LyricOffsetTrackHint,
            GetPathLabel: () => PathMusic("Timing · Fine-tune", "歌词同步 · 微调"),
            Keywords:
            [
                "当前曲目微调", "单曲偏移", "这首歌歌词慢了", "这首歌歌词快了", "单曲歌词偏移", "记住偏移",
                "单独微调", "单曲",
                "per-track offset", "this track", "single song", "track offset", "custom timing", "offset",
            ]),
        new(
            Id: "music.lyric_versions",
            TabIndex: TabMusic,
            TargetName: "SourcesDrawer",
            DrawerName: "SourcesDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Pick("Find another version", "换个歌词版本"),
            GetDescription: () => Loc.Pick("During playback, choose lyrics for this track only.", "播放时选择其他版本，仅本次播放生效"),
            GetPathLabel: () => PathMusic("Lyric sources & playback", "词库与播放选项"),
            Keywords: ["换歌词", "歌词版本", "歌词匹配", "歌词不对", "lyric match", "wrong lyrics", "lyric version"]),
        new(
            Id: "music.lyrics_amll",
            TabIndex: TabMusic,
            TargetName: "LyricsAmllBox",
            DrawerName: "SourcesDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricsAmllLabel,
            GetDescription: () => Loc.Settings.LyricsAmllHint,
            GetPathLabel: () => PathMusic("Lyric sources & playback", "词库与播放选项"),
            Keywords:
            [
                "更准的逐字歌词", "amll", "ttml", "逐字", "社区精校", "精校词库", "词库", "逐字歌词",
                "word timing", "syllable", "karaoke", "lyric source", "precision",
            ]),
        new(
            Id: "music.lyrics_lrclib",
            TabIndex: TabMusic,
            TargetName: "LyricsLrclibBox",
            DrawerName: "SourcesDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LyricsLrclibLabel,
            GetDescription: () => Loc.Settings.LyricsLrclibHint,
            GetPathLabel: () => PathMusic("Lyric sources & playback", "词库与播放选项"),
            Keywords:
            [
                "外语歌与兜底词库", "lrclib", "spotify", "欧美歌", "外语歌词", "兜底词库", "网易云没歌词", "国际词库",
                "fallback", "international", "western", "lyric source",
            ]),
        new(
            Id: "music.ignore_browser",
            TabIndex: TabMusic,
            TargetName: "IgnoreBrowserMediaBox",
            DrawerName: "SourcesDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.IgnoreBrowserMediaLabel,
            GetDescription: () => Loc.Settings.IgnoreBrowserMediaHint,
            GetPathLabel: () => PathMusic("Lyric sources & playback", "词库与播放选项"),
            Keywords:
            [
                "忽略浏览器播放", "忽略网页", "屏蔽浏览器", "网页视频", "看视频不切歌", "浏览器",
                "youtube", "chrome", "edge", "firefox", "browser", "web video", "ignore browser",
            ]),
        new(
            Id: "music.background_orb",
            TabIndex: TabMusic,
            TargetName: "BackgroundMusicOrbBox",
            DrawerName: "SourcesDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.BackgroundMusicOrbLabel,
            GetDescription: () => Loc.Settings.BackgroundMusicOrbHint,
            GetPathLabel: () => PathMusic("Lyric sources & playback", "词库与播放选项"),
            Keywords:
            [
                "后台音乐频谱圆球", "音乐圆球", "频谱球", "小圆球", "右侧圆球", "后台音乐", "圆球",
                "music orb", "orb", "bubble", "background music", "spectrum orb",
            ]),

        // ==================== Tab 3: 插件 (Plugins) ====================
        new(
            Id: "plugins.right_capsule",
            TabIndex: TabPlugins,
            TargetName: "RightChoice",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Right capsule", "右侧微胶囊"),
            GetDescription: () => Loc.Pick(
                "Choose one plugin. Alerts and lyrics take priority.",
                "可常驻一个插件。系统提醒和歌词出现时会暂时让位。"),
            GetPathLabel: () => PathPlugins("Right capsule", "右侧常驻"),
            Keywords:
            [
                "右侧微胶囊", "右侧常驻", "右侧插件", "常驻显示", "胶囊右侧", "微胶囊",
                "right capsule", "right side", "pinned plugin", "slot",
            ]),
        new(
            Id: "plugins.jp_furigana",
            TabIndex: TabPlugins,
            TargetName: "JpCard",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => JapaneseStudyPlugin.Name,
            GetDescription: () => Loc.Pick(
                "Annotate Japanese lyrics with furigana or romaji on the island and in a study card.",
                "为日语歌曲歌词标注假名括号或罗马音，支持收起态微胶囊与展开态伴学卡。"),
            GetPathLabel: () => PathPlugins("Installed", "已安装插件"),
            Keywords:
            [
                "日语初学者注音", "日语注音", "假名", "平假名", "振假名", "罗马音", "日语歌词", "日文歌",
                "汉字注音", "学日语", "伴学", "日语",
                "japanese", "furigana", "ruby", "kana", "romaji", "kanji", "study", "jp",
            ]),
        new(
            Id: "plugins.jp_modes",
            TabIndex: TabPlugins,
            TargetName: "JpModes",
            DrawerName: "JpManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Japanese Furigana display mode", "日语注音显示模式"),
            GetDescription: () => Loc.Pick(
                "Switch between furigana and romaji annotations.",
                "在假名括号与罗马音显示模式之间切换。"),
            GetPathLabel: () => PathPlugins("Japanese Furigana › Manage", "日语初学者注音 › 管理"),
            Keywords:
            [
                "日语注音显示模式", "假名括号", "罗马音", "注音模式", "切换假名", "日语模式",
                "furigana mode", "romaji", "kana", "japanese mode", "display mode",
            ]),
        new(
            Id: "plugins.ram_cleaner",
            TabIndex: TabPlugins,
            TargetName: "RamCard",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => RamCleanerPlugin.Name,
            GetDescription: () => Loc.Pick(
                "One-click background memory trim inside the expanded Clock capsule, with zero UAC.",
                "展开时钟胶囊后即可一键整理后台内存，无需管理员权限。"),
            GetPathLabel: () => PathPlugins("Installed", "已安装插件"),
            Keywords:
            [
                "内存清理", "清内存", "释放内存", "卡顿", "占内存", "内存高", "优化内存", "清理后台",
                "工作集", "c盘", "内存", "时钟内嵌",
                "ram", "memory", "cleaner", "clean ram", "free memory", "lag", "slow", "trim",
            ]),
        new(
            Id: "plugins.ram_standalone",
            TabIndex: TabPlugins,
            TargetName: "RamStandaloneSwitch",
            DrawerName: "RamManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Also show as standalone plugin card", "同时作为独立插件卡片显示"),
            GetDescription: () => Loc.Pick(
                "Show Memory cleaner as its own plugin card outside the Clock capsule.",
                "将内存清理作为独立插件卡片显示，不再仅内嵌在时钟胶囊中。"),
            GetPathLabel: () => PathPlugins("Memory cleaner › Manage", "内存清理 › 管理"),
            Keywords:
            [
                "独立插件卡片", "内存清理卡片", "单独显示内存", "内存卡片",
                "standalone card", "ram standalone", "memory card", "clock card",
            ]),
        new(
            Id: "plugins.ram_clean_now",
            TabIndex: TabPlugins,
            TargetName: "CleanRamNow",
            DrawerName: "RamManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Clean memory now", "立即清理内存"),
            GetDescription: () => Loc.Pick(
                "Trim inactive background app working sets immediately without UAC.",
                "立即整理后台应用内存工作集，无需管理员权限。"),
            GetPathLabel: () => PathPlugins("Memory cleaner › Manage", "内存清理 › 管理"),
            Keywords:
            [
                "立即清理内存", "一键清理", "马上清内存", "清内存", "释放内存", "卡顿", "占内存", "内存",
                "clean memory now", "trim now", "free ram", "boost", "ram", "memory",
            ]),
        new(
            Id: "plugins.codex_monitor",
            TabIndex: TabPlugins,
            TargetName: "MonitorCard",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => CodexMonitor.Name,
            GetDescription: () => Loc.Pick(
                "Show ChatGPT Codex quota and reset times from the local Codex client.",
                "通过本机 Codex 客户端查看 ChatGPT Codex 剩余额度和重置时间。"),
            GetPathLabel: () => PathPlugins("Installed", "已安装插件"),
            Keywords:
            [
                "codex额度监控", "codex", "chatgpt", "openai", "额度", "配额", "重置时间", "用量",
                "codex quota", "monitor", "usage", "reset",
            ]),
        new(
            Id: "plugins.codex_accounts",
            TabIndex: TabPlugins,
            TargetName: "CodexAccountsPanel",
            DrawerName: "MonitorManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Codex accounts & aliases", "Codex 多账号与短别名"),
            GetDescription: () => Loc.Pick(
                "Manage local short aliases and visibility for tracked Codex accounts.",
                "自定义已识别 Codex 账号的本地短别名、隐藏与恢复显示。"),
            GetPathLabel: () => PathPlugins("Codex quota monitor › Manage", "Codex 额度监控 › 管理"),
            Keywords:
            [
                "codex账号", "codex多账号", "codex别名", "短别名", "隐藏账号", "恢复账号", "切换账号", "多账号",
                "codex accounts", "aliases", "multi-account", "rename", "hide", "restore",
            ]),
        new(
            Id: "plugins.sedentary",
            TabIndex: TabPlugins,
            TargetName: "SedentaryCard",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => SedentaryReminderPlugin.Name,
            GetDescription: () => Loc.Pick(
                "Gentle reminder after continuous desktop use. Resets automatically when you step away or lock.",
                "连续使用电脑满设定时长后温和提醒休息，离开键鼠或锁屏几分钟会自动清零。"),
            GetPathLabel: () => PathPlugins("Installed", "已安装插件"),
            Keywords:
            [
                "久坐提醒", "起身", "喝水", "护眼", "休息提醒", "站起来", "健康", "久坐", "提醒休息", "护颈",
                "break reminder", "sedentary", "stand up", "rest", "health", "posture", "timer", "stretch",
            ]),
        new(
            Id: "plugins.sedentary_interval",
            TabIndex: TabPlugins,
            TargetName: "SedentaryCustomMinutesBox",
            DrawerName: "SedentaryManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Break reminder interval", "久坐提醒间隔"),
            GetDescription: () => Loc.Pick(
                "Choose a preset or enter custom continuous desk time in minutes.",
                "选择预设或自定义连续使用电脑的提醒分钟数与自动清零时间。"),
            GetPathLabel: () => PathPlugins("Break reminder › Manage", "久坐提醒 › 管理"),
            Keywords:
            [
                "久坐提醒间隔", "提醒间隔", "自定义分钟", "多久提醒", "自动清零", "离开清零", "间隔时间",
                "reminder interval", "custom minutes", "break reset", "sedentary interval", "timer",
            ]),
        new(
            Id: "plugins.notes",
            TabIndex: TabPlugins,
            TargetName: "NotesCard",
            DrawerName: null,
            IsPluginPanelTarget: true,
            GetTitle: () => QuickNotesPlugin.Name,
            GetDescription: () => Loc.Pick(
                "Keep quick todos and sticky notes on the island. Encrypted locally on this PC.",
                "在灵动岛上随手记待办和便签，正文仅加密保存在本机。"),
            GetPathLabel: () => PathPlugins("Installed", "已安装插件"),
            Keywords:
            [
                "待办与速记", "待办", "待办事项", "便签", "速记", "备忘录", "记事本", "清单", "加密笔记", "笔记",
                "todo", "todos", "quick notes", "notes", "sticky note", "checklist", "memo", "dpapi",
            ]),
        new(
            Id: "plugins.notes_quick_add",
            TabIndex: TabPlugins,
            TargetName: "NotesQuickInput",
            DrawerName: "NotesManage",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Quick add todo / note", "快速记一条待办 / 便签"),
            GetDescription: () => Loc.Pick(
                "Add a todo item or sticky note directly from Settings.",
                "直接在设置页随手添加待办事项或便签速记。"),
            GetPathLabel: () => PathPlugins("Todos & Quick Notes › Manage", "待办与速记 › 管理"),
            Keywords:
            [
                "快速记一条", "添加待办", "添加便签", "新增待办", "随手记", "清理已完成", "待办", "便签",
                "quick add", "add todo", "add note", "new task", "memo",
            ]),
        new(
            Id: "plugins.explore",
            TabIndex: TabPlugins,
            TargetName: "Explore",
            DrawerName: "Explore",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Explore community and developer options", "探索社区与开发者选项"),
            GetDescription: () => Loc.Pick(
                "Browse community plugins, refresh catalog, or open developer docs.",
                "浏览社区插件目录、刷新列表或查看开发者文档。"),
            GetPathLabel: () => PathPlugins("Community", "社区插件"),
            Keywords:
            [
                "探索社区与开发者选项", "插件商店", "社区插件", "更多插件", "扩展", "插件目录", "刷新插件", "开发者文档",
                "explore", "community", "store", "catalog", "extensions", "addons", "plugins",
            ]),
        new(
            Id: "plugins.developer",
            TabIndex: TabPlugins,
            TargetName: "DeveloperOptions",
            DrawerName: "DeveloperOptions",
            IsPluginPanelTarget: true,
            GetTitle: () => Loc.Pick("Downloads and offline import", "下载与离线导入"),
            GetDescription: () => Loc.Pick(
                "Configure download mirror prefix or import offline plugin packages.",
                "配置下载镜像前缀或离线导入本地插件包。"),
            GetPathLabel: () => PathPlugins("Explore › Developer", "探索 › 开发者选项"),
            Keywords:
            [
                "下载与离线导入", "开发者选项", "离线导入", "本地插件", "镜像前缀", "自定义镜像", "安装本地包",
                "developer", "offline import", "local package", "mirror", "prefix", "sideload",
            ]),

        // ==================== Tab 4: 关于与数据 (About & data) ====================
        new(
            Id: "about.update_check",
            TabIndex: TabAbout,
            TargetName: "UpdateCheckButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AboutUpdateSectionTitle,
            GetDescription: () => Loc.Settings.AboutUpdateIdleHint,
            GetPathLabel: () => PathAbout("Software Update", "软件更新"),
            Keywords:
            [
                "检查更新", "软件更新", "升级", "新版本", "版本号", "下载更新", "最新版本", "更新",
                "update", "check for updates", "upgrade", "version", "release", "new version",
            ]),
        new(
            Id: "about.whats_new",
            TabIndex: TabAbout,
            TargetName: "AboutWhatsNewButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AboutWhatsNewButton,
            GetDescription: () => Loc.Settings.AboutWhatsNewHint,
            GetPathLabel: () => PathAbout("Software Update", "软件更新"),
            Keywords:
            [
                "查看更新了什么", "查看更新", "更新了什么", "更新亮点", "更新日志", "新功能", "版本亮点",
                "whats new", "what's new", "changelog", "release notes", "highlights",
            ]),
        new(
            Id: "about.auto_update",
            TabIndex: TabAbout,
            TargetName: "AutoCheckUpdatesBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.AboutAutoCheckLabel,
            GetDescription: () => Loc.Settings.AboutAutoCheckHint,
            GetPathLabel: () => PathAbout("Software Update", "软件更新"),
            Keywords:
            [
                "启动时自动检查更新", "自动检查更新", "自动更新", "关闭更新提示",
                "auto update", "auto-check", "startup update", "manifest",
            ]),
        new(
            Id: "about.update_preview",
            TabIndex: TabAbout,
            TargetName: "UpdatePreviewButton",
            DrawerName: "UpdateDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Pick("Preview update animation", "预览更新动画"),
            GetDescription: () => Loc.Settings.AboutUpdatePreviewNote,
            GetPathLabel: () => PathAbout("Software Update › Fine-tune", "软件更新 › 微调"),
            Keywords:
            [
                "预览更新动画", "更新动画", "预览动画", "预览",
                "preview", "update animation", "replay",
            ]),
        new(
            Id: "about.feedback",
            TabIndex: TabAbout,
            TargetName: "FeedbackMessageBox",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.FeedbackSectionTitle,
            GetDescription: () => Loc.Settings.FeedbackHint,
            GetPathLabel: () => PathAbout("Send Feedback", "意见反馈"),
            Keywords:
            [
                "意见反馈", "反馈", "提建议", "问题反馈", "功能建议", "联系开发者", "发邮件", "吐槽", "报错",
                "feedback", "bug", "bug report", "suggestion", "contact", "issue", "developer",
            ]),
        new(
            Id: "about.star",
            TabIndex: TabAbout,
            TargetName: "AboutStarButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Pick("Star Shima on GitHub", "在 GitHub 点个 Star"),
            GetDescription: () => $"{Loc.Settings.AboutStarTitle} {Loc.Settings.AboutStarSubtitle}",
            GetPathLabel: () => PathAbout("Support & Credits", "支持与致谢"),
            Keywords:
            [
                "点个star", "给个star", "喜欢", "支持", "动力", "点赞", "点星", "星星", "鼓励",
                "github star", "star", "support", "like", "motivation",
            ]),
        new(
            Id: "about.links",
            TabIndex: TabAbout,
            TargetName: "AboutMyRepoButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Pick("GitHub Repo, Website & License", "GitHub 仓库、官网与许可证"),
            GetDescription: () => Loc.Settings.AboutPrivacyPromise,
            GetPathLabel: () => PathAbout("Links & Privacy", "链接与隐私"),
            Keywords:
            [
                "github仓库", "开源", "源码", "官网", "官方网站", "许可证", "隐私承诺", "作者", "关于", "零遥测",
                "github", "repo", "repository", "website", "license", "mit", "open source", "privacy", "about", "miruku",
            ]),
        new(
            Id: "about.export_diagnostics",
            TabIndex: TabAbout,
            TargetName: "ExportDiagnosticsButton",
            DrawerName: null,
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ExportDiagnosticsButton,
            GetDescription: () => Loc.Settings.DiagnosticsCardHint,
            GetPathLabel: () => PathAbout("Diagnostics", "诊断日志"),
            Keywords:
            [
                "导出诊断信息", "导出诊断", "诊断信息", "诊断日志", "诊断报告", "诊断", "日志", "错误日志", "崩溃日志", "排查问题", "排障",
                "export diagnostics", "diagnostics", "diagnostic", "diagnostic report", "log", "logs", "crash log", "export", "troubleshoot", "debug",
            ]),
        new(
            Id: "about.local_data",
            TabIndex: TabAbout,
            TargetName: "LocalDataSummaryText",
            DrawerName: "DataDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.LocalDataSizeLabel,
            GetDescription: () => Loc.Settings.DataPrivacyHint,
            GetPathLabel: () => PathAbout("Local Data & Config", "本地数据与配置"),
            Keywords:
            [
                "本地数据占用", "磁盘占用", "缓存大小", "存储空间", "占空间", "本地数据",
                "local data", "storage", "footprint", "disk", "cache size", "space",
            ]),
        new(
            Id: "about.clear_data",
            TabIndex: TabAbout,
            TargetName: "ClearClipboardButton",
            DrawerName: "DataDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ClearClipboardButton,
            GetDescription: () => Loc.Settings.DataPrivacyHint,
            GetPathLabel: () => PathAbout("Local Data & Config", "本地数据与配置"),
            Keywords:
            [
                "清空剪贴板", "清空文件板", "清空最近播放", "清除缓存", "删记录", "隐私清理", "清理数据", "清空历史",
                "clear clipboard", "clear files", "clear recent", "clear cache", "delete history", "privacy",
            ]),
        new(
            Id: "about.export_config",
            TabIndex: TabAbout,
            TargetName: "ExportConfigButton",
            DrawerName: "DataDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ConfigTransferLabel,
            GetDescription: () => Loc.Settings.ConfigTransferHint,
            GetPathLabel: () => PathAbout("Local Data & Config", "本地数据与配置"),
            Keywords:
            [
                "保存备份", "备份与分享设置", "导出配置", "分享配置", "去隐私导出", "配置目录", "打开配置目录",
                "config.json", "backup", "export", "share", "config", "json", "settings folder",
            ]),
        new(
            Id: "about.import_config",
            TabIndex: TabAbout,
            TargetName: "ImportConfigButton",
            DrawerName: "DataDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ImportConfigButton,
            GetDescription: () => Loc.Settings.ConfigTransferHint,
            GetPathLabel: () => PathAbout("Local Data & Config", "本地数据与配置"),
            Keywords:
            [
                "恢复备份", "导入配置", "导入json", "还原配置", "迁移配置", "换电脑",
                "import", "restore", "load config", "json", "migrate",
            ]),
        new(
            Id: "about.reset_all",
            TabIndex: TabAbout,
            TargetName: "ResetAllButton",
            DrawerName: "DataDrawer",
            IsPluginPanelTarget: false,
            GetTitle: () => Loc.Settings.ResetAllButton,
            GetDescription: () => Loc.Pick(
                "Restore every Shima setting to factory defaults.",
                "将全部 Shima 设置恢复为出厂默认值。"),
            GetPathLabel: () => PathAbout("Local Data & Config", "本地数据与配置"),
            Keywords:
            [
                "恢复全部默认", "重置全部设置", "出厂设置", "全部重置", "一键还原", "恢复默认", "初始化",
                "reset all", "factory reset", "defaults", "restore defaults", "wipe",
            ]),
    ];

    public static IReadOnlyList<SettingsSearchEntry> Catalog => StaticCatalog;

    // ==================== 预索引缓存（按静态词库与双语标题缓存，<1ms 检索） ====================

    // ASCII 字母和数字各占一位，汉字复用其余位。冲突只会多做一次原始字符串比较。
    private static ulong CharacterMask(string value)
    {
        ulong mask = 0;
        foreach (var c in value)
        {
            var bit = c switch
            {
                >= 'a' and <= 'z' => c - 'a',
                >= '0' and <= '9' => 26 + c - '0',
                _ => 36 + c % 28
            };
            mask |= 1UL << bit;
        }
        return mask;
    }

    private readonly record struct QueryToken(string Text)
    {
        public readonly bool IsAscii = IsPureAsciiAlphaNum(Text);
        public readonly ulong Mask = CharacterMask(Text);
        public readonly HashSet<int> Bigrams = ExtractCjkBigrams(Text);
        public readonly int CjkCount = CountCjk(Text);
    }

    private readonly record struct IndexedWord(string Text)
    {
        public readonly ulong Mask = CharacterMask(Text);
    }

    private sealed record IndexedPhrase(
        string Compact,
        string PinyinFull,
        string PinyinInitials,
        IndexedWord[] AsciiWords,
        HashSet<int> CjkBigrams)
    {
        public readonly ulong Mask = CharacterMask(Compact);
        public readonly ulong PinyinMask = PinyinFull == Compact ? 0 :
            CharacterMask(PinyinFull) | CharacterMask(PinyinInitials);
    }

    private sealed record StaticIndexedEntry(
        SettingsSearchEntry Entry,
        int CatalogOrder,
        IndexedPhrase[] Keywords);

    private sealed record DynamicTextCache(
        IndexedPhrase Title,
        IndexedPhrase Description,
        IndexedPhrase PathLabel,
        string RawTitle,
        string RawDescription,
        string RawPathLabel);

    private static readonly FrozenDictionary<char, string> PinyinMap = BuildPinyinMap();
    private static readonly StaticIndexedEntry[] IndexedStaticCatalog = BuildStaticIndex();
    private static DynamicTextCache[]? _cachedEnTexts;
    private static DynamicTextCache[]? _cachedZhTexts;

    private static StaticIndexedEntry[] BuildStaticIndex()
    {
        var arr = new StaticIndexedEntry[StaticCatalog.Length];
        for (var i = 0; i < StaticCatalog.Length; i++)
        {
            var entry = StaticCatalog[i];
            var kws = new IndexedPhrase[entry.Keywords.Length];
            for (var j = 0; j < entry.Keywords.Length; j++)
                kws[j] = IndexPhrase(entry.Keywords[j]);
            arr[i] = new StaticIndexedEntry(entry, i, kws);
        }
        return arr;
    }

    private static DynamicTextCache[] GetDynamicTextsForCurrentLanguage()
    {
        var isZh = Loc.IsZh;
        var existing = isZh ? Volatile.Read(ref _cachedZhTexts) : Volatile.Read(ref _cachedEnTexts);
        if (existing is not null) return existing;

        var built = new DynamicTextCache[StaticCatalog.Length];
        for (var i = 0; i < StaticCatalog.Length; i++)
        {
            var entry = StaticCatalog[i];
            var title = entry.GetTitle() ?? string.Empty;
            var desc = entry.GetDescription() ?? string.Empty;
            var path = entry.GetPathLabel() ?? string.Empty;
            built[i] = new DynamicTextCache(
                Title: IndexPhrase(title),
                Description: IndexPhrase(desc),
                PathLabel: IndexPhrase(path),
                RawTitle: title,
                RawDescription: desc,
                RawPathLabel: path);
        }

        if (isZh) Volatile.Write(ref _cachedZhTexts, built);
        else Volatile.Write(ref _cachedEnTexts, built);
        return built;
    }

    // ==================== 核心搜索入口 ====================

    public static IReadOnlyList<SettingsSearchHit> Search(
        string? query,
        DateTime now,
        IReadOnlyList<DynamicPluginSearchItem>? dynamicPlugins = null,
        int maxResults = 24)
    {
        if (maxResults <= 0 || string.IsNullOrWhiteSpace(query))
            return [];

        var trimmed = query.Trim();
        var compactQuery = NormalizeCompact(trimmed);
        if (compactQuery.Length == 0)
            return [];

        // 每次输入只分词和构建一次中文二元组，内置项和动态插件共享同一查询。
        var whole = new QueryToken(compactQuery);
        var parts = Tokenize(trimmed);
        QueryToken[] tokens = parts.Length < 2 ? [] : Array.ConvertAll(parts, static part => new QueryToken(part));

        var texts = GetDynamicTextsForCurrentLanguage();
        var scored = new List<(SettingsSearchHit Hit, int Order)>(32);

        for (var i = 0; i < IndexedStaticCatalog.Length; i++)
        {
            var item = IndexedStaticCatalog[i];
            var entry = item.Entry;
            if (entry.IsAvailable is not null && !entry.IsAvailable(now))
                continue;

            var text = texts[i];
            var (score, reason) = EvaluateEntry(
                whole,
                tokens,
                text.Title,
                text.Description,
                text.PathLabel,
                item.Keywords);

            if (score > 0)
            {
                scored.Add((
                    new SettingsSearchHit(entry, text.RawTitle, text.RawDescription, text.RawPathLabel, score, reason),
                    item.CatalogOrder));
            }
        }

        if (dynamicPlugins is { Count: > 0 })
        {
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderBase = StaticCatalog.Length + 1;

            for (var i = 0; i < dynamicPlugins.Count; i++)
            {
                var dp = dynamicPlugins[i];
                if (dp is null || string.IsNullOrWhiteSpace(dp.PluginId) || !seenIds.Add(dp.PluginId))
                    continue;

                var dpName = string.IsNullOrWhiteSpace(dp.Name) ? dp.PluginId : dp.Name.Trim();
                var dpDesc = (dp.Description ?? string.Empty).Trim();
                var dpPath = PathPlugins("Community", "社区插件");
                var dpKeywords = new[] { dp.PluginId, dpName, "community plugin", "社区插件" };

                var entry = new SettingsSearchEntry(
                    Id: $"plugin.dynamic.{dp.PluginId}",
                    TabIndex: TabPlugins,
                    TargetName: "ExtraInstalled",
                    DrawerName: null,
                    IsPluginPanelTarget: true,
                    GetTitle: () => dpName,
                    GetDescription: () => dpDesc,
                    GetPathLabel: () => PathPlugins("Community", "社区插件"),
                    Keywords: dpKeywords,
                    IsAvailable: null,
                    DynamicPluginId: dp.PluginId);

                var indexedKws = new IndexedPhrase[dpKeywords.Length];
                for (var k = 0; k < dpKeywords.Length; k++)
                    indexedKws[k] = IndexPhrase(dpKeywords[k]);

                var (score, reason) = EvaluateEntry(
                    whole,
                    tokens,
                    IndexPhrase(dpName),
                    IndexPhrase(dpDesc),
                    IndexPhrase(dpPath),
                    indexedKws);

                if (score > 0)
                {
                    scored.Add((
                        new SettingsSearchHit(entry, dpName, dpDesc, dpPath, score, reason),
                        orderBase + i));
                }
            }
        }

        if (scored.Count == 0)
            return [];

        scored.Sort(static (a, b) =>
        {
            var cmp = b.Hit.Score.CompareTo(a.Hit.Score);
            if (cmp != 0) return cmp;
            cmp = a.Hit.Entry.TabIndex.CompareTo(b.Hit.Entry.TabIndex);
            if (cmp != 0) return cmp;
            cmp = a.Order.CompareTo(b.Order);
            if (cmp != 0) return cmp;
            return StringComparer.Ordinal.Compare(a.Hit.Entry.Id, b.Hit.Entry.Id);
        });

        var take = Math.Min(maxResults, scored.Count);
        var result = new SettingsSearchHit[take];
        for (var i = 0; i < take; i++)
            result[i] = scored[i].Hit;
        return result;
    }

    // ==================== 四层评分逻辑 ====================

    private static (int Score, string Reason) EvaluateEntry(
        in QueryToken whole,
        QueryToken[] tokens,
        IndexedPhrase title,
        IndexedPhrase description,
        IndexedPhrase pathLabel,
        IndexedPhrase[] keywords)
    {
        // ---- Single whole-query matching (Layers 1, 2, 3) ----
        var (bestScore, bestReason) = ScoreSingleToken(whole, title, description, pathLabel, keywords);

        // ---- Layer 3: Multi-token out-of-order matching ----
        if (tokens.Length >= 2 && bestScore < 900)
        {
            var totalScore = 0;
            var titleOrKwHits = 0;
            var allMatched = true;

            for (var t = 0; t < tokens.Length; t++)
            {
                var (ts, tr) = ScoreSingleToken(
                    tokens[t],
                    title,
                    description,
                    pathLabel,
                    keywords);

                if (ts <= 0)
                {
                    allMatched = false;
                    break;
                }

                totalScore += ts;
                if (tr is "title-exact" or "title-prefix" or "title" or "keyword-exact" or "keyword-prefix" or "keyword" or "pinyin" or "pinyin-initials")
                    titleOrKwHits++;
            }

            if (allMatched)
            {
                var avg = totalScore / tokens.Length;
                // All tokens matched: strong boost when all hit title/keywords so out-of-order queries rank top
                var multiScore = titleOrKwHits == tokens.Length
                    ? Math.Min(900, 620 + (avg / 4))
                    : Math.Min(760, 520 + (avg / 5));
                if (multiScore > bestScore) return (multiScore, "multi-token");
            }
        }

        return (bestScore, bestReason);
    }

    private static (int Score, string Reason) ScoreSingleToken(
        in QueryToken token,
        IndexedPhrase title,
        IndexedPhrase description,
        IndexedPhrase pathLabel,
        IndexedPhrase[] keywords)
    {
        var bestScore = 0;
        var bestReason = string.Empty;

        void Consider(int score, string reason)
        {
            if (score > bestScore)
            {
                bestScore = score;
                bestReason = reason;
            }
        }

        var q = token.Text;
        var qIsAscii = token.IsAscii;
        var mask = token.Mask;
        var qCjkBigrams = token.Bigrams;
        var qCjkCount = token.CjkCount;

        // ---- 1) Title direct match ----
        if (title.Compact.Length > 0)
        {
            if (title.Compact.Equals(q, StringComparison.Ordinal))
                Consider(1000, "title-exact");
            else if (title.Compact.StartsWith(q, StringComparison.Ordinal))
                Consider(920 + CoverageBonus(q.Length, title.Compact.Length, 25), "title-prefix");
            else if (title.Compact.Contains(q, StringComparison.Ordinal))
                Consider(860 + CoverageBonus(q.Length, title.Compact.Length, 25), "title");
        }

        // ---- 2) Curated bilingual keywords & synonyms (Layer 1) ----
        if (bestScore >= 860) return (bestScore, bestReason);
        for (var i = 0; i < keywords.Length; i++)
        {
            var kw = keywords[i];
            if (kw.Compact.Length == 0) continue;
            var common = mask & kw.Mask;
            if (common != mask && common != kw.Mask) continue;

            if (kw.Compact.Equals(q, StringComparison.Ordinal))
            {
                Consider(825, "keyword-exact");
            }
            else if (kw.Compact.StartsWith(q, StringComparison.Ordinal))
            {
                // Guard against 1-char ASCII hitting random prefixes
                if (!qIsAscii || q.Length >= 2)
                    Consider(775 + CoverageBonus(q.Length, kw.Compact.Length, 20), "keyword-prefix");
            }
            else if (kw.Compact.Contains(q, StringComparison.Ordinal))
            {
                if (!qIsAscii || q.Length >= 2)
                    Consider(730 + CoverageBonus(q.Length, kw.Compact.Length, 20), "keyword");
            }
            else if (q.Length >= 3 && kw.Compact.Length >= 2 && q.Contains(kw.Compact, StringComparison.Ordinal))
            {
                // User typed a longer phrase containing a curated keyword (e.g. "网易云不显示" contains "网易云")
                Consider(660 + CoverageBonus(kw.Compact.Length, q.Length, 40), "keyword");
            }
        }

        // None of the remaining rules can outscore a forward keyword hit.
        if (bestScore >= 730) return (bestScore, bestReason);
        Action<int, string> recordScore = Consider;

        // ---- 3) Pinyin full & initials match (Layer 2) ----
        if (qIsAscii && q.Length >= 2)
        {
            if ((title.PinyinMask & mask) == mask)
                ScorePinyinPhrase(q, title, isTitle: true, recordScore);
            for (var i = 0; i < keywords.Length; i++)
                if ((keywords[i].PinyinMask & mask) == mask)
                    ScorePinyinPhrase(q, keywords[i], isTitle: false, recordScore);
        }

        // ---- 4) Description & path substring match ----
        if ((!qIsAscii || q.Length >= 2) && description.Compact.Length > 0 && description.Compact.Contains(q, StringComparison.Ordinal))
            Consider(555 + CoverageBonus(q.Length, description.Compact.Length, 15), "description");

        if ((!qIsAscii || q.Length >= 2) && pathLabel.Compact.Length > 0 && pathLabel.Compact.Contains(q, StringComparison.Ordinal))
            Consider(525 + CoverageBonus(q.Length, pathLabel.Compact.Length, 15), "path");

        // ---- 5) Ordered subsequence match (Layer 3) ----
        if (bestScore < 500)
        {
            if (TrySubsequenceMatch(q, title.Compact, qIsAscii, out var spanRatio))
                Consider(460 + (int)(spanRatio * 35), "subsequence");

            for (var i = 0; i < keywords.Length; i++)
            {
                if ((keywords[i].Mask & mask) == mask
                    && TrySubsequenceMatch(q, keywords[i].Compact, qIsAscii, out var kwRatio))
                    Consider(440 + (int)(kwRatio * 35), "subsequence");
            }
        }

        // ---- 6) CJK 2-gram overlap (Layer 3) ----
        if (qCjkCount >= 3 && qCjkBigrams.Count >= 2 && bestScore < 520)
        {
            ScoreBigramOverlap(qCjkBigrams, title.CjkBigrams, baseScore: 445, recordScore);
            for (var i = 0; i < keywords.Length; i++)
                if ((keywords[i].Mask & mask) != 0)
                    ScoreBigramOverlap(qCjkBigrams, keywords[i].CjkBigrams, baseScore: 430, recordScore);
            ScoreBigramOverlap(qCjkBigrams, description.CjkBigrams, baseScore: 390, recordScore);
        }

        // ---- 7) Bounded Damerau-Levenshtein typo tolerance (Layer 3) ----
        if (qIsAscii && q.Length >= 3 && bestScore < 500)
        {
            var maxDist = q.Length >= 6 ? 2 : 1;
            ScoreTypoWords(token, title.AsciiWords, maxDist, baseDist1: 480, baseDist2: 400, recordScore);
            for (var i = 0; i < keywords.Length; i++)
                if ((keywords[i].Mask & mask) != 0)
                    ScoreTypoWords(token, keywords[i].AsciiWords, maxDist, baseDist1: 460, baseDist2: 380, recordScore);
            ScoreTypoWords(token, description.AsciiWords, maxDist, baseDist1: 350, baseDist2: 300, recordScore);
        }

        return (bestScore, bestReason);
    }

    private static void ScorePinyinPhrase(
        string q,
        IndexedPhrase phrase,
        bool isTitle,
        Action<int, string> consider)
    {
        if (phrase.PinyinFull.Length == 0)
            return;

        // Only apply pinyin scoring when the phrase actually contains CJK characters
        // (pure ASCII phrases are already scored by direct matching above).
        if (phrase.PinyinFull.Equals(phrase.Compact, StringComparison.Ordinal))
            return;

        if (phrase.PinyinFull.Equals(q, StringComparison.Ordinal))
            consider(isTitle ? 715 : 680, "pinyin");
        else if (phrase.PinyinInitials.Equals(q, StringComparison.Ordinal))
            consider(isTitle ? 695 : 665, "pinyin-initials");
        else if (phrase.PinyinFull.StartsWith(q, StringComparison.Ordinal))
            consider((isTitle ? 635 : 610) + CoverageBonus(q.Length, phrase.PinyinFull.Length, 20), "pinyin");
        else if (phrase.PinyinInitials.StartsWith(q, StringComparison.Ordinal))
            consider((isTitle ? 625 : 600) + CoverageBonus(q.Length, phrase.PinyinInitials.Length, 20), "pinyin-initials");
        else if (q.Length >= 3 && phrase.PinyinFull.Contains(q, StringComparison.Ordinal))
            consider((isTitle ? 515 : 495) + CoverageBonus(q.Length, phrase.PinyinFull.Length, 15), "pinyin");
        else if (q.Length >= 3 && phrase.PinyinInitials.Contains(q, StringComparison.Ordinal))
            consider((isTitle ? 505 : 485) + CoverageBonus(q.Length, phrase.PinyinInitials.Length, 15), "pinyin-initials");
    }

    private static void ScoreBigramOverlap(
        HashSet<int> queryBigrams,
        HashSet<int> targetBigrams,
        int baseScore,
        Action<int, string> consider)
    {
        if (targetBigrams.Count < 2)
            return;

        var hits = 0;
        foreach (var bg in queryBigrams)
        {
            if (targetBigrams.Contains(bg))
                hits++;
        }

        // Require at least 2 matching CJK bigrams (or 100% of a 2-bigram query) to prevent single-word noise
        if (hits < 2)
            return;

        var ratio = (double)hits / queryBigrams.Count;
        if (ratio < 0.40)
            return;

        consider(baseScore + (int)(ratio * 65), "bigram");
    }

    private static void ScoreTypoWords(
        in QueryToken token,
        IndexedWord[] candidateWords,
        int maxDist,
        int baseDist1,
        int baseDist2,
        Action<int, string> consider)
    {
        var q = token.Text;
        for (var i = 0; i < candidateWords.Length; i++)
        {
            var word = candidateWords[i].Text;
            if (word.Length < 3) continue;
            if (Math.Abs(q.Length - word.Length) > maxDist) continue;

            // For short 3-4 letter words, require first char match or leading transposition to avoid noise (e.g. ram vs run)
            if (q.Length <= 4)
            {
                var firstMatch = q[0] == word[0]
                    || (q.Length >= 2 && word.Length >= 2 && q[0] == word[1] && q[1] == word[0]);
                if (!firstMatch) continue;
            }

            // Each edit can introduce at most one distinct missing character in either
            // direction. A transposition introduces none. Keep the exact distance for ties.
            var letters = candidateWords[i].Mask;
            if (BitOperations.PopCount(token.Mask & ~letters) > maxDist
                || BitOperations.PopCount(letters & ~token.Mask) > maxDist) continue;
            var dist = BoundedDamerauLevenshtein(q, word, maxDist);
            if (dist == 1)
                consider(baseDist1 + CoverageBonus(q.Length, Math.Max(q.Length, word.Length), 15), "typo");
            else if (dist == 2 && maxDist >= 2)
                consider(baseDist2 + CoverageBonus(q.Length, Math.Max(q.Length, word.Length), 15), "typo");
        }
    }

    private static bool TrySubsequenceMatch(string q, string target, bool qIsAscii, out double density)
    {
        density = 0;
        var minLen = qIsAscii ? 3 : 2;
        if (q.Length < minLen || target.Length <= q.Length || (qIsAscii && q[0] != target[0]))
            return false;

        // For ASCII subsequence, require first char match at index 0 to keep precision high
        var qi = 0;
        var firstIdx = -1;
        var lastIdx = -1;
        for (var ti = 0; ti < target.Length && qi < q.Length; ti++)
        {
            if (target[ti] == q[qi])
            {
                if (qi == 0)
                {
                    if (qIsAscii && ti != 0)
                        return false;
                    firstIdx = ti;
                }
                lastIdx = ti;
                qi++;
            }
        }

        if (qi != q.Length || firstIdx < 0)
            return false;

        var span = lastIdx - firstIdx + 1;
        density = (double)q.Length / span;
        var minDensity = qIsAscii ? 0.45 : 0.35;
        return density >= minDensity;
    }

    /// <summary>有界 Optimal String Alignment (Damerau-Levenshtein) 编辑距离，支持相邻字符换位（代价 1）。</summary>
    internal static int BoundedDamerauLevenshtein(string a, string b, int maxDist)
    {
        var n = a.Length;
        var m = b.Length;
        if (Math.Abs(n - m) > maxDist)
            return maxDist + 1;
        if (n == 0) return m;
        if (m == 0) return n;

        var cols = m + 1;
        Span<int> d = (n + 1) * cols <= 512
            ? stackalloc int[(n + 1) * cols]
            : new int[(n + 1) * cols];

        for (var i = 0; i <= n; i++) d[i * cols] = i;
        for (var j = 0; j <= m; j++) d[j] = j;

        for (var i = 1; i <= n; i++)
        {
            var rowMin = maxDist + 1;
            var ai = a[i - 1];
            for (var j = 1; j <= m; j++)
            {
                var cost = ai == b[j - 1] ? 0 : 1;
                var del = d[(i - 1) * cols + j] + 1;
                var ins = d[i * cols + (j - 1)] + 1;
                var sub = d[(i - 1) * cols + (j - 1)] + cost;
                var val = Math.Min(Math.Min(del, ins), sub);

                if (i > 1 && j > 1 && ai == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    var trans = d[(i - 2) * cols + (j - 2)] + 1;
                    if (trans < val) val = trans;
                }

                d[i * cols + j] = val;
                if (val < rowMin) rowMin = val;
            }

            if (rowMin > maxDist)
                return maxDist + 1;
        }

        return d[n * cols + m];
    }

    private static int CoverageBonus(int matchedLen, int totalLen, int maxBonus)
    {
        if (totalLen <= 0) return 0;
        var ratio = Math.Clamp((double)matchedLen / totalLen, 0.0, 1.0);
        return (int)Math.Round(ratio * maxBonus);
    }

    // ==================== 规范化、分词与索引构建 ====================

    private static IndexedPhrase IndexPhrase(string text)
    {
        var compact = NormalizeCompact(text);
        var full = ToPinyinFull(text);
        var initials = ToPinyinInitials(text);
        var asciiWords = Array.ConvertAll(ExtractAsciiWords(text), static word => new IndexedWord(word));
        var bigrams = ExtractCjkBigrams(compact);
        return new IndexedPhrase(compact, full, initials, asciiWords, bigrams);
    }

    private static string NormalizeCompact(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            var c = FoldChar(raw);
            if (IsAsciiAlphaNum(c) || IsCjk(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string[] Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<string>(4);
        var sb = new StringBuilder(16);
        var prevKind = 0; // 0=none, 1=ascii, 2=cjk

        void Flush()
        {
            if (sb.Length > 0)
            {
                list.Add(sb.ToString());
                sb.Clear();
            }
            prevKind = 0;
        }

        foreach (var raw in text)
        {
            var c = FoldChar(raw);
            if (IsAsciiAlphaNum(c))
            {
                if (prevKind == 2) Flush();
                sb.Append(c);
                prevKind = 1;
            }
            else if (IsCjk(c))
            {
                if (prevKind == 1) Flush();
                sb.Append(c);
                prevKind = 2;
            }
            else
            {
                Flush();
            }
        }
        Flush();
        return list.ToArray();
    }

    private static string[] ExtractAsciiWords(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var set = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder(16);

        void Flush()
        {
            if (sb.Length >= 3)
                set.Add(sb.ToString());
            sb.Clear();
        }

        foreach (var raw in text)
        {
            var c = FoldChar(raw);
            if (IsAsciiAlphaNum(c))
                sb.Append(c);
            else
                Flush();
        }
        Flush();
        if (set.Count == 0) return [];
        var arr = new string[set.Count];
        set.CopyTo(arr);
        return arr;
    }

    private static HashSet<int> ExtractCjkBigrams(string compact)
    {
        var set = new HashSet<int>();
        if (compact.Length < 2) return set;

        char prev = '\0';
        var hasPrev = false;
        for (var i = 0; i < compact.Length; i++)
        {
            var c = compact[i];
            if (IsCjk(c))
            {
                if (hasPrev)
                    set.Add((prev << 16) | c);
                prev = c;
                hasPrev = true;
            }
            else
            {
                hasPrev = false;
            }
        }
        return set;
    }

    private static char FoldChar(char c)
    {
        if (c is >= '\uFF01' and <= '\uFF5E')
            c = (char)(c - 0xFEE0);
        if (c is >= 'A' and <= 'Z')
            return (char)(c + ('a' - 'A'));
        return c;
    }

    private static bool IsAsciiAlphaNum(char c) =>
        (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9');

    private static bool IsPureAsciiAlphaNum(string s)
    {
        if (s.Length == 0) return false;
        for (var i = 0; i < s.Length; i++)
        {
            if (!IsAsciiAlphaNum(s[i]))
                return false;
        }
        return true;
    }

    private static bool IsCjk(char c) =>
        (c is >= '\u4E00' and <= '\u9FFF') || (c is >= '\u3400' and <= '\u4DBF');

    private static int CountCjk(string s)
    {
        var count = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (IsCjk(s[i])) count++;
        }
        return count;
    }

    // ==================== Layer 2: 零依赖紧凑拼音查找表 ====================

    internal static string ToPinyinFull(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length * 3);
        foreach (var raw in text)
        {
            var c = FoldChar(raw);
            if (IsAsciiAlphaNum(c))
            {
                sb.Append(c);
            }
            else if (PinyinMap.TryGetValue(c, out var py))
            {
                sb.Append(py);
            }
        }
        return sb.ToString();
    }

    internal static string ToPinyinInitials(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            var c = FoldChar(raw);
            if (IsAsciiAlphaNum(c))
            {
                sb.Append(c);
            }
            else if (PinyinMap.TryGetValue(c, out var py) && py.Length > 0)
            {
                sb.Append(py[0]);
            }
        }
        return sb.ToString();
    }

    private static FrozenDictionary<char, string> BuildPinyinMap()
    {
        (string Py, string Chars)[] groups =
        [
            ("a", "啊阿"),
            ("ai", "爱艾碍挨矮"),
            ("an", "安按暗案岸"),
            ("ba", "把八吧拔罢巴叭"),
            ("bai", "白百败摆拜"),
            ("ban", "版板办半伴班搬般"),
            ("bang", "帮绑棒"),
            ("bao", "保报包暴宝抱薄"),
            ("bei", "备背北倍杯贝"),
            ("ben", "本笨"),
            ("beng", "崩"),
            ("bi", "避比笔闭必蔽壁币"),
            ("bian", "便变编边遍辨"),
            ("biao", "标表"),
            ("bie", "别"),
            ("bing", "并病冰柄"),
            ("bo", "播波博泊"),
            ("bu", "不步部补布捕"),
            ("ca", "擦"),
            ("cai", "菜彩采才材"),
            ("can", "参残餐"),
            ("cang", "藏仓"),
            ("cao", "槽操草"),
            ("ce", "测侧策册"),
            ("ceng", "层曾"),
            ("cha", "查差插茶察叉"),
            ("chai", "拆"),
            ("chan", "产缠"),
            ("chang", "常长场厂唱畅"),
            ("chao", "超朝抄潮"),
            ("che", "撤彻车"),
            ("chen", "沉陈尘"),
            ("cheng", "成程城称承撑"),
            ("chi", "持迟尺吃池"),
            ("chong", "重充冲宠"),
            ("chou", "抽"),
            ("chu", "出初处触除储厨"),
            ("chuan", "穿传串川船"),
            ("chuang", "窗创床"),
            ("chui", "吹垂"),
            ("chun", "纯春"),
            ("ci", "词次此磁辞"),
            ("cong", "从聪"),
            ("cou", "凑"),
            ("cu", "粗促"),
            ("cuan", "窜"),
            ("cui", "脆催"),
            ("cun", "存村寸"),
            ("cuo", "错措"),
            ("da", "大打达答搭"),
            ("dai", "待代带戴呆袋贷"),
            ("dan", "单但淡担诞"),
            ("dang", "当挡档党荡"),
            ("dao", "岛到导道倒盗"),
            ("de", "的得德"),
            ("deng", "等登灯"),
            ("di", "低底地第递滴抵"),
            ("dian", "点电垫典店"),
            ("diao", "掉吊雕"),
            ("die", "叠跌"),
            ("ding", "定顶订钉"),
            ("diu", "丢"),
            ("dong", "动冬东懂冻"),
            ("dou", "都兜斗抖豆"),
            ("du", "度读独堵毒杜"),
            ("duan", "短断端段"),
            ("dui", "对堆队"),
            ("dun", "顿盾蹲"),
            ("duo", "多躲朵"),
            ("e", "额恶俄鹅"),
            ("en", "恩"),
            ("er", "耳二而尔"),
            ("fa", "发法罚乏"),
            ("fan", "翻反返烦范繁泛番"),
            ("fang", "方放防访仿房"),
            ("fei", "非飞费废肥"),
            ("fen", "分份粉纷"),
            ("feng", "风封丰峰缝"),
            ("fou", "否"),
            ("fu", "复副附覆符服扶浮幅福负付"),
            ("gai", "改盖该概"),
            ("gan", "感干甘赶敢"),
            ("gang", "刚杠港钢纲"),
            ("gao", "高告稿搞"),
            ("ge", "歌个格各隔割"),
            ("gei", "给"),
            ("gen", "跟根"),
            ("geng", "更耕"),
            ("gong", "功公工共供"),
            ("gou", "勾购构够狗"),
            ("gu", "固古估故顾鼓"),
            ("gua", "挂刮瓜"),
            ("guai", "怪乖"),
            ("guan", "关管观惯馆官"),
            ("guang", "光广逛"),
            ("gui", "归规轨贵瑰"),
            ("gun", "滚"),
            ("guo", "过国果锅"),
            ("hai", "海害孩"),
            ("han", "汉韩含寒喊汗"),
            ("hang", "航"),
            ("hao", "号好耗毫豪"),
            ("he", "和合核盒河喝荷贺何"),
            ("hei", "黑"),
            ("hen", "很痕"),
            ("heng", "横恒衡"),
            ("hong", "红宏洪虹"),
            ("hou", "后候厚"),
            ("hu", "呼护互户忽胡糊湖"),
            ("hua", "划滑画化话花华"),
            ("huai", "坏怀"),
            ("huan", "换还缓环欢幻唤"),
            ("huang", "黄慌晃皇簧"),
            ("hui", "回会恢绘灰汇辉毁"),
            ("hun", "混婚"),
            ("huo", "或活火获货"),
            ("ji", "记机级集即基激及积计极击寄季纪既济挤际技继迹几"),
            ("jia", "假加家夹佳架价驾"),
            ("jian", "键简剪间减检见件建渐兼尖监健肩"),
            ("jiang", "降将讲奖"),
            ("jiao", "交校角焦教较脚叫胶"),
            ("jie", "接节界解结借截阶戒捷"),
            ("jin", "仅进近禁紧今金尽劲"),
            ("jing", "精经静景镜净警竞颈境径"),
            ("jiu", "久就旧救九纠"),
            ("ju", "句居聚局具据拒举距"),
            ("juan", "卷"),
            ("jue", "绝决觉掘"),
            ("jun", "均军"),
            ("ka", "卡咖"),
            ("kai", "开凯"),
            ("kan", "看砍刊"),
            ("kang", "抗康"),
            ("kao", "靠考烤"),
            ("ke", "可客刻科壳颗课克"),
            ("ken", "肯"),
            ("kong", "控空孔恐"),
            ("kou", "口扣"),
            ("ku", "库酷苦哭"),
            ("kua", "跨夸"),
            ("kuai", "快块"),
            ("kuan", "宽款"),
            ("kuang", "框况矿"),
            ("kui", "亏窥馈溃"),
            ("kun", "困"),
            ("kuo", "扩括阔"),
            ("la", "拉喇辣啦"),
            ("lai", "来赖"),
            ("lan", "栏蓝览懒拦"),
            ("lang", "浪朗"),
            ("lao", "老劳牢"),
            ("le", "了"),
            ("lei", "类雷累"),
            ("leng", "冷"),
            ("li", "立历离里理力例粒利礼丽励"),
            ("lian", "连联链脸练"),
            ("liang", "亮量两凉良"),
            ("liao", "聊料疗辽"),
            ("lie", "列裂烈"),
            ("lin", "临林邻淋"),
            ("ling", "灵零令另领铃"),
            ("liu", "留流浏六"),
            ("long", "龙隆拢"),
            ("lou", "漏楼"),
            ("lu", "录路露陆鹿炉"),
            ("luan", "乱"),
            ("lun", "轮论"),
            ("luo", "罗落逻络"),
            ("lv", "律率绿滤旅履"),
            ("lve", "略掠"),
            ("ma", "马码吗嘛"),
            ("mai", "麦卖买迈脉"),
            ("man", "慢满漫"),
            ("mang", "忙盲"),
            ("mao", "帽毛冒貌猫"),
            ("me", "么"),
            ("mei", "媒每没美眉梅玫"),
            ("men", "门们闷"),
            ("meng", "萌梦猛"),
            ("mi", "密米迷秘蜜谧"),
            ("mian", "面免眠棉"),
            ("miao", "秒描妙苗"),
            ("mie", "灭"),
            ("min", "敏民"),
            ("ming", "名明命鸣"),
            ("mo", "模默磨摸末莫膜魔"),
            ("mou", "某"),
            ("mu", "目幕木母"),
            ("na", "哪那拿纳"),
            ("nai", "耐奶"),
            ("nan", "难南男"),
            ("nang", "囊"),
            ("nao", "脑闹"),
            ("ne", "呢"),
            ("nei", "内"),
            ("neng", "能"),
            ("ni", "你拟逆泥匿"),
            ("nian", "年粘念"),
            ("niao", "鸟"),
            ("nie", "捏"),
            ("nin", "您"),
            ("ning", "宁凝"),
            ("niu", "钮牛扭"),
            ("nong", "浓弄农"),
            ("nu", "努怒"),
            ("nuan", "暖"),
            ("nuo", "诺挪"),
            ("nv", "女"),
            ("ou", "欧偶"),
            ("pa", "怕爬"),
            ("pai", "排拍牌派"),
            ("pan", "盘判盼"),
            ("pang", "旁胖"),
            ("pao", "跑泡抛"),
            ("pei", "配佩培陪"),
            ("pen", "喷"),
            ("peng", "碰朋棚"),
            ("pi", "批匹皮疲"),
            ("pian", "偏片篇骗"),
            ("piao", "漂票飘"),
            ("pie", "撇"),
            ("pin", "频品拼贫"),
            ("ping", "屏平评凭苹"),
            ("po", "破迫坡"),
            ("pu", "谱普铺扑朴"),
            ("qi", "启器气其期起齐奇企弃汽"),
            ("qia", "恰"),
            ("qian", "前浅签千欠牵嵌迁"),
            ("qiang", "抢强墙腔"),
            ("qiao", "悄敲巧桥"),
            ("qie", "切且茄"),
            ("qin", "亲勤"),
            ("qing", "清轻晴情请庆倾"),
            ("qiong", "穷"),
            ("qiu", "球求秋"),
            ("qu", "区取曲去趣驱趋"),
            ("quan", "全权圈劝泉"),
            ("que", "确缺却"),
            ("qun", "群"),
            ("ran", "然燃染"),
            ("rang", "让"),
            ("rao", "扰绕"),
            ("re", "热惹"),
            ("ren", "任人认忍"),
            ("reng", "仍扔"),
            ("ri", "日"),
            ("rong", "容融荣"),
            ("rou", "柔肉"),
            ("ru", "入如乳"),
            ("ruan", "软"),
            ("rui", "锐瑞"),
            ("run", "润"),
            ("ruo", "若弱"),
            ("sa", "洒撒"),
            ("sai", "赛塞"),
            ("san", "三散伞"),
            ("sao", "扫骚"),
            ("se", "色涩"),
            ("sen", "森"),
            ("sha", "杀沙傻"),
            ("shai", "筛晒"),
            ("shan", "删闪山善扇"),
            ("shang", "上商伤赏尚"),
            ("shao", "少稍烧哨"),
            ("she", "设社射涉舍"),
            ("shen", "深身申伸甚神审沈什"),
            ("sheng", "省升声生胜圣剩"),
            ("shi", "时实使示式视事是市适始识试释失师石十世室饰史"),
            ("shou", "收手首受授售瘦守"),
            ("shu", "数输书属竖熟疏树束舒鼠殊"),
            ("shua", "刷"),
            ("shuai", "甩帅衰"),
            ("shuan", "栓"),
            ("shuang", "双爽"),
            ("shui", "水谁睡税"),
            ("shun", "顺瞬"),
            ("shuo", "说硕"),
            ("si", "私四思丝似死司"),
            ("song", "送松宋"),
            ("sou", "搜"),
            ("su", "速素诉宿俗塑"),
            ("suan", "算酸"),
            ("sui", "随岁碎遂"),
            ("sun", "损"),
            ("suo", "缩锁所索"),
            ("ta", "他它她踏塔"),
            ("tai", "态台太抬"),
            ("tan", "弹谈探叹碳"),
            ("tang", "躺糖汤堂"),
            ("tao", "套逃讨陶"),
            ("te", "特"),
            ("teng", "腾疼"),
            ("ti", "提体替题梯踢"),
            ("tian", "天添填田甜"),
            ("tiao", "调条跳挑"),
            ("tie", "贴铁"),
            ("ting", "停听挺厅庭"),
            ("tong", "同通统痛童"),
            ("tou", "头透投偷"),
            ("tu", "图突涂吐土途徒"),
            ("tuan", "团"),
            ("tui", "退推腿"),
            ("tun", "吞"),
            ("tuo", "拖脱托妥"),
            ("wa", "挖瓦娃"),
            ("wai", "外歪"),
            ("wan", "完晚玩万弯碗"),
            ("wang", "网往忘望王旺"),
            ("wei", "位微为未尾维伟围卫纬委危味"),
            ("wen", "文温问稳闻纹"),
            ("wo", "我握卧窝"),
            ("wu", "无误务物五午舞雾污"),
            ("xi", "系细息吸希习喜洗席稀夕晰戏"),
            ("xia", "下夏吓"),
            ("xian", "显先线现限险闲鲜"),
            ("xiang", "项向相想详响像享箱香象"),
            ("xiao", "小效消笑晓销"),
            ("xie", "写些协斜谢鞋卸"),
            ("xin", "新心信芯辛欣"),
            ("xing", "行醒星形性兴幸"),
            ("xiong", "兄胸雄"),
            ("xiu", "修休秀袖"),
            ("xu", "需许续序虚须"),
            ("xuan", "选悬旋宣"),
            ("xue", "学雪血削"),
            ("xun", "寻迅询循训"),
            ("ya", "压亚呀牙雅"),
            ("yan", "延严演眼颜研验盐言沿"),
            ("yang", "样扬阳养央羊氧"),
            ("yao", "遥要腰摇药邀"),
            ("ye", "页夜业也野叶液"),
            ("yi", "一以已移义异译易依遗仪疑艺议益亿意医忆"),
            ("yin", "音隐引印因银饮阴"),
            ("ying", "应映影英硬营迎盈"),
            ("yong", "用永拥泳勇"),
            ("you", "右优有游由友邮又幼"),
            ("yu", "语预雨与余域于遇愉育愈"),
            ("yuan", "原圆源远元院愿员"),
            ("yue", "乐月越约阅"),
            ("yun", "云运允匀晕"),
            ("za", "杂砸"),
            ("zai", "在再载灾"),
            ("zan", "暂赞咱"),
            ("zang", "脏"),
            ("zao", "早造遭噪"),
            ("ze", "则责择"),
            ("zen", "怎"),
            ("zeng", "增赠"),
            ("zha", "扎炸"),
            ("zhai", "摘窄债"),
            ("zhan", "展站占粘战斩"),
            ("zhang", "账张掌障涨章"),
            ("zhao", "找照召着兆"),
            ("zhe", "这者折遮哲"),
            ("zhen", "真针震振帧阵诊镇"),
            ("zheng", "正整证政争挣"),
            ("zhi", "置只制指知直支值止质执纸志致治滞之至"),
            ("zhong", "中终种钟众忠"),
            ("zhou", "周轴洲舟"),
            ("zhu", "注主逐驻住助柱祝筑"),
            ("zhua", "抓"),
            ("zhuan", "转专赚"),
            ("zhuang", "装状撞壮"),
            ("zhui", "追坠缀"),
            ("zhun", "准"),
            ("zhuo", "桌捉卓"),
            ("zi", "自字资子紫仔"),
            ("zong", "总纵宗棕"),
            ("zou", "走奏"),
            ("zu", "组足阻租祖"),
            ("zuan", "钻"),
            ("zui", "最嘴罪"),
            ("zun", "尊遵"),
            ("zuo", "坐左作做座昨"),
        ];

        var dict = new Dictionary<char, string>(1400);
        foreach (var (py, chars) in groups)
        {
            foreach (var c in chars)
            {
                dict.TryAdd(c, py);
            }
        }
        return dict.ToFrozenDictionary();
    }
}
