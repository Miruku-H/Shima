using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Shima.Settings;

/// <summary>12 项公开更新的可视化对比类型。</summary>
public enum WhatsNewVisualKind
{
    LiquidTide = 0,
    SystemPills = 1,
    AgyOrbAura = 2,
    PlayerBadge = 3,
    BootGreeting = 4,
    AppleLyrics = 5,
    CodexStandby = 6,
    Codex7dUsage = 7,
    Startup3Phase = 8,
    CodexLoggedOut = 9,
    UiHangShrink = 10,
    CodexMultiSeat = 11,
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
        // Page 1
        new("liquid-tide", WhatsNewVisualKind.LiquidTide, "长前奏水纹潮", "Intro Liquid Tide", 292, 46, true),
        new("system-pills", WhatsNewVisualKind.SystemPills, "报时 · U盘 · Wi-Fi", "Chime · USB · Wi-Fi", 292, 86, true),
        new("agy-orb-aura", WhatsNewVisualKind.AgyOrbAura, "运行球音乐律动", "Orb Music Aura", 236, 46, true),
        new("player-badge", WhatsNewVisualKind.PlayerBadge, "音乐卡平台图标", "Player Platform Icon", 292, 92, false),

        // Page 2
        new("boot-greeting", WhatsNewVisualKind.BootGreeting, "纯净手写问候", "Handwritten Greeting", 248, 48, true),
        new("apple-lyrics", WhatsNewVisualKind.AppleLyrics, "Apple Music 歌词", "Apple Music Lyrics", 292, 54, true),
        new("codex-standby", WhatsNewVisualKind.CodexStandby, "Codex 切号隔离", "Codex Pool Isolation", 292, 92, false),
        new("codex-7d-usage", WhatsNewVisualKind.Codex7dUsage, "Codex 7 天用量", "Codex 7d Usage", 292, 88, false),

        // Page 3
        new("startup-3phase", WhatsNewVisualKind.Startup3Phase, "丝滑启动避峰", "Smooth Boot Gate", 292, 88, false),
        new("codex-logged-out", WhatsNewVisualKind.CodexLoggedOut, "Codex 未登录稳态", "Codex Logged-Out", 292, 88, false),
        new("ui-hang-shrink", WhatsNewVisualKind.UiHangShrink, "UI 防卡与缩窗", "Tight Window Shrink", 292, 88, false),
        new("codex-multi-seat", WhatsNewVisualKind.CodexMultiSeat, "同 Team 多席位", "Multi-Seat Team", 292, 84, false),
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
        "Aimer — Sun Dance…",
        "无歌词",
        "No lyrics",
        "星屑の海を泳ぐように",
        "宛如遨游于星尘之海",
        "Across a sea of stardust",
        "Codex",
        "串写",
        "Mixed",
        "备用号",
        "Standby",
        "5h",
        "7d",
        "42%",
        "58%",
        "96%",
        "91%",
        "Main",
        "Backup",
        "模型消耗 (7天)",
        "Model Usage (7d)",
        "8MB",
        "1MB",
        "gpt-5.4",
        "o3-mini",
        "412.8M",
        "12.4M",
        "3.8M",
        "运行中",
        "Active",
        "48ms",
        "8.3ms",
        "20ms",
        "尚未登录 Codex",
        "Sign in to Codex",
        "登录后自动更新额度",
        "Updates after sign-in",
        "立即刷新",
        "Refresh",
        "420×176",
        "188×40",
        "覆盖",
        "Collision",
        "Team ×2",
        "Personal",
        "Team · (A ⇄ B)",
        "Team · A",
        "Team · B",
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
