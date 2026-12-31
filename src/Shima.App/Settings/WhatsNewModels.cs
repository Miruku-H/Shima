using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Shima.Settings;

/// <summary>12 项公开更新的可视化对比类型。</summary>
public enum WhatsNewVisualKind
{
    LiquidTide = 0,
    PlayerBadge = 1,
    LyricPreview = 2,
    PlayerTiming = 3,
    BootGreeting = 4,
    EdgeHide = 5,
    SystemPills = 6,
    Bluetooth = 7,
    AgyOrbAura = 8,
    ModelTier = 9,
    AgentAlert = 10,
    Diagnostics = 11,
}

/// <summary>2×4 对比矩阵中的单行条目元数据（严格左右等尺寸、超短单行标题）。</summary>
public sealed record WhatsNewItem(
    string Id,
    WhatsNewVisualKind Kind,
    string TitleZh,
    string TitleEn,
    double StageWidth,
    double StageHeight,
    bool HasLiveAnimation)
{
    public string GetTitle(bool isZh) => isZh ? TitleZh : TitleEn;
}

/// <summary>
/// 「查看更新了什么」3 页 × 4 行（共 12 项）公开更新目录与防剧透自检器。
/// </summary>
public static class WhatsNewCatalog
{
    public const int RowsPerPage = 4;
    public const int PageCount = 3;

    // 与 .github/workflows/release.yml 中的 $spoilerCheck 逐字符对齐，仅用于防剧透自检。
    private static readonly Regex SpoilerRegex = new(
        @"(?:Rrhar'?il|\bAT\s*17\b|02:10\.105|Phigros|Alan\s+Walker|\bAW-2\b|花[譜谱]|(?<![A-Za-z])KAF(?![A-Za-z])|初音|(?<![A-Za-z])Miku(?![A-Za-z])|圣殿光棱|琉璃圣光|绯樱星轨|青瓷折光|V7-A|字母磁吸|R1\s*(?:重复)?回声|隐藏彩蛋|单曲彩蛋)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>全部 12 项公开视觉对比条目（按页序排列）。</summary>
    public static IReadOnlyList<WhatsNewItem> Items { get; } =
    [
        // Music and lyrics
        new("liquid-tide", WhatsNewVisualKind.LiquidTide, "长前奏水纹", "Ripples during long intros", 292, 46, true),
        new("player-badge", WhatsNewVisualKind.PlayerBadge, "播放器图标", "Player icons", 292, 92, false),
        new("lyric-preview", WhatsNewVisualKind.LyricPreview, "进度条看歌词", "Lyrics as you scrub", 292, 92, false),
        new("player-timing", WhatsNewVisualKind.PlayerTiming, "播放器独立微调", "Timing by player", 292, 86, false),

        // Desktop and devices
        new("boot-greeting", WhatsNewVisualKind.BootGreeting, "开机手写问候", "Handwritten greetings", 248, 48, true),
        new("edge-hide", WhatsNewVisualKind.EdgeHide, "闲置自动贴边", "Auto-hide at the top edge", 292, 74, false),
        new("system-pills", WhatsNewVisualKind.SystemPills, "报时与设备提示", "Chimes, USB and Wi-Fi", 292, 86, true),
        new("bluetooth", WhatsNewVisualKind.Bluetooth, "蓝牙连接提醒", "Bluetooth alerts", 292, 58, false),

        // AI and diagnostics
        new("agy-orb-aura", WhatsNewVisualKind.AgyOrbAura, "任务球随音乐律动", "Music in the task orb", 236, 46, true),
        new("model-tier", WhatsNewVisualKind.ModelTier, "推理档位流光", "Reasoning effort highlights", 292, 46, true),
        new("agent-alert", WhatsNewVisualKind.AgentAlert, "AI 任务提醒", "AI task alerts", 292, 58, false),
        new("diagnostics", WhatsNewVisualKind.Diagnostics, "导出诊断信息", "Export diagnostics", 292, 86, false),
    ];

    /// <summary>12 项矢量可视化内部出现的所有双语文案快照，供防剧透校验覆盖全部可见文本。</summary>
    public static IReadOnlyList<string> AllVisualCopyStrings { get; } =
    [
        "Nighttide Prelude",
        "夜潮前奏 · Nighttide",
        "Lumen Ensemble",
        "0:18",
        "1:24",
        "3:48",
        "18:55",
        "22°",
        "20:00",
        "8:00 PM",
        "E: in",
        "Wi-Fi",
        "早上好",
        "Good morning",
        "海边的信",
        "Seaside letter",
        "0:10",
        "1:00",
        "00:16",
        "海风吹过旧站台",
        "Wind along the pier",
        "扬声器",
        "Speakers",
        "当前曲目",
        "This track",
        "播放器",
        "Player",
        "0 ms",
        "+180 ms",
        "Apple Music",
        "Codex · 任务完成",
        "Codex · Task complete",
        "已连接 · 键盘",
        "Connected · Keyboard",
        "Codex",
        "GPT-6.3 Astra ·",
        "Ultra",
        "诊断日志",
        "Diagnostics",
        "导出诊断信息",
        "Export diagnostics",
        "本地数据与配置",
        "Local Data & Config",
        "保存备份",
        "Save backup",
    ];

    /// <summary>
    /// 校验全部 12 项条目标题与可视化双语文案均零命中防剧透规则；通过时返回空字符串 <c>""</c>。
    /// </summary>
    public static string VerifySpoilerClean()
    {
        var hits = new List<string>();

        static void Scan(string text, List<string> bucket)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (Match m in SpoilerRegex.Matches(text))
            {
                if (!string.IsNullOrEmpty(m.Value))
                    bucket.Add(m.Value);
            }
        }

        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            Scan(item.Id, hits);
            Scan(item.TitleZh, hits);
            Scan(item.TitleEn, hits);
        }

        for (var i = 0; i < AllVisualCopyStrings.Count; i++)
        {
            Scan(AllVisualCopyStrings[i], hits);
        }

        return hits.Count == 0 ? string.Empty : string.Join(", ", hits);
    }
}

/// <summary>单侧内容面板在当前帧的光学门户姿态。</summary>
internal readonly record struct SideMotionFrame(
    double TranslateX,
    double Scale,
    double Opacity,
    double GlintOpacity,
    bool UseMask,
    bool IsExitMask);

/// <summary>行标题在当前帧的协同平移动效姿态。</summary>
internal readonly record struct TitleMotionFrame(
    double TranslateX,
    double Opacity);

/// <summary>
/// 丝滑序幕（silk）门户入场与逐行错峰交接（Per-Row Cross-Relay）纯数学动效引擎。
/// 参数与 <c>shima-whats-new-template.html</c> 定稿规范逐项对齐。
/// </summary>
internal static class WhatsNewMotion
{
    internal const double RowStaggerMs = 500.0;
    internal const double LeftDurMs = 880.0;
    internal const double RightDelayMs = 180.0;
    internal const double RightDurMs = 980.0;

    internal const double EnterX1 = 0.22;
    internal const double EnterY1 = 1.00;
    internal const double EnterX2 = 0.36;
    internal const double EnterY2 = 1.00;

    internal const double ExitRowStaggerMs = 220.0;
    internal const double ExitColDelayMs = 110.0;
    internal const double ExitRightDurMs = 620.0;
    internal const double ExitLeftDurMs = 660.0;
    internal const double HandoffOverlapAtMs = 1020.0;

    internal const double ExitX1 = 0.42;
    internal const double ExitY1 = 0.00;
    internal const double ExitX2 = 0.72;
    internal const double ExitY2 = 0.18;

    internal const double PortalFeatherPx = 36.0;
    internal const double TitleShiftPx = 14.0;
    internal const double HiddenScale = 0.968;

    internal static readonly double TotalCascadeMs = Math.Max(
        (3.0 * RowStaggerMs) + LeftDurMs,
        (3.0 * RowStaggerMs) + RightDelayMs + RightDurMs);

    internal static readonly double TotalExitMs = Math.Max(
        (3.0 * ExitRowStaggerMs) + ExitRightDurMs,
        (3.0 * ExitRowStaggerMs) + ExitColDelayMs + ExitLeftDurMs);

    internal static readonly double TotalRelayMs = HandoffOverlapAtMs + TotalCascadeMs;

    internal static double GetRowExitEndMs(int rowIdx)
        => (rowIdx * ExitRowStaggerMs) + Math.Max(ExitRightDurMs, ExitColDelayMs + ExitLeftDurMs);

    internal static double GetRowEnterStartMs(int rowIdx)
        => HandoffOverlapAtMs + (rowIdx * RowStaggerMs);

    internal static double EnterEase(double u)
        => SolveCubicBezier(u, EnterX1, EnterY1, EnterX2, EnterY2);

    internal static double ExitEase(double u)
        => SolveCubicBezier(u, ExitX1, ExitY1, ExitX2, ExitY2);

    internal static double Smoothstep(double edge0, double edge1, double x)
    {
        if (edge1 <= edge0) return x >= edge1 ? 1.0 : 0.0;
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    internal static double ComputeHiddenTxPx(double colWidth, double visualWidth)
    {
        var col = colWidth > 1.0 ? colWidth : 451.0;
        var box = visualWidth > 1.0 ? visualWidth : 292.0;
        return -Math.Round(((col + box) * 0.5) + 8.0);
    }

    internal static SideMotionFrame EvaluateSideFrame(
        double eRaw,
        double colWidth,
        double visualWidth,
        bool isExit,
        bool reducedMotion)
    {
        var hiddenEnterTx = ComputeHiddenTxPx(colWidth, visualWidth);
        var targetHiddenTx = isExit ? -hiddenEnterTx : hiddenEnterTx;
        var e = Math.Clamp(eRaw, 0.0, 1.0);

        if (reducedMotion || e >= 0.9995)
        {
            return new SideMotionFrame(
                TranslateX: 0.0,
                Scale: 1.0,
                Opacity: 1.0,
                GlintOpacity: 0.0,
                UseMask: false,
                IsExitMask: isExit);
        }

        if (e <= 0.0005)
        {
            return new SideMotionFrame(
                TranslateX: targetHiddenTx,
                Scale: HiddenScale,
                Opacity: 0.0,
                GlintOpacity: 0.0,
                UseMask: true,
                IsExitMask: isExit);
        }

        var tx = targetHiddenTx * (1.0 - e);
        var scale = HiddenScale + ((1.0 - HiddenScale) * Smoothstep(0.0, 0.85, e));
        var opacity = Smoothstep(0.0, 0.16, e);
        var glint = (e > 0.02 && e < 0.85)
            ? Math.Sin(Math.PI * Math.Clamp(e / 0.85, 0.0, 1.0)) * 0.75
            : 0.0;

        return new SideMotionFrame(
            TranslateX: tx,
            Scale: scale,
            Opacity: opacity,
            GlintOpacity: glint,
            UseMask: true,
            IsExitMask: isExit);
    }

    internal static TitleMotionFrame EvaluateTitleFrame(
        double titleE,
        bool isExit,
        double exitPEased,
        double startTitleOp,
        bool reducedMotion)
    {
        if (reducedMotion)
            return new TitleMotionFrame(0.0, 1.0);

        if (isExit)
        {
            var p = Math.Clamp(exitPEased, 0.0, 1.0);
            var tx = TitleShiftPx * p;
            var op = Math.Clamp(startTitleOp, 0.0, 1.0) * Smoothstep(0.0, 0.55, 1.0 - p);
            return new TitleMotionFrame(tx, op);
        }

        var te = Math.Clamp(titleE, 0.0, 1.0);
        if (te >= 0.9995)
            return new TitleMotionFrame(0.0, 1.0);

        return new TitleMotionFrame(-TitleShiftPx * (1.0 - te), te);
    }

    internal static double SolveCubicBezier(double u, double x1, double y1, double x2, double y2)
    {
        if (u <= 0.0) return 0.0;
        if (u >= 1.0) return 1.0;

        var t = u;
        for (var i = 0; i < 8; i++)
        {
            var err = SampleCurve(t, x1, x2) - u;
            if (Math.Abs(err) < 1e-6) break;
            var deriv = SampleCurveDeriv(t, x1, x2);
            if (Math.Abs(deriv) < 1e-6) break;
            t = Math.Clamp(t - (err / deriv), 0.0, 1.0);
        }

        if (Math.Abs(SampleCurve(t, x1, x2) - u) > 1e-4)
        {
            var lo = 0.0;
            var hi = 1.0;
            t = u;
            for (var i = 0; i < 16; i++)
            {
                var xm = SampleCurve(t, x1, x2);
                if (xm < u) lo = t;
                else hi = t;
                t = 0.5 * (lo + hi);
            }
        }

        return SampleCurve(t, y1, y2);
    }

    private static double SampleCurve(double t, double p1, double p2)
    {
        var c = 3.0 * p1;
        var b = (3.0 * (p2 - p1)) - c;
        var a = 1.0 - c - b;
        return ((((a * t) + b) * t) + c) * t;
    }

    private static double SampleCurveDeriv(double t, double p1, double p2)
    {
        var c = 3.0 * p1;
        var b = (3.0 * (p2 - p1)) - c;
        var a = 1.0 - c - b;
        return (((3.0 * a * t) + (2.0 * b)) * t) + c;
    }
}
