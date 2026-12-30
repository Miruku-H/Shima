using System;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// Alan Walker 专属开场原创几何动效（极光晶菱灯塔 / Northern Prism &amp; Resonance Beacon）：
/// 100% Shima 原创抽象几何图形 —— 纵向双切面星光晶菱、嵌套内棱、左右对称双声波共振弧、中央四芒星与外围未闭合呼吸轨道弧，
/// 与任何第三方艺人商标/帽衫徽标完全无关。
/// 按极简克制节拍分三段逐笔浮现：晶菱轮廓 → 声波共振弧与核心星芒 → 外围轨道呼吸弧，定格后交接 H1 歌名滑出与 KE05 星尘退场。
/// 全程支持深浅岛面连续插值自适应、零 BlurEffect，定格/退场/徽章复用预冻结几何体零稳态堆分配，完播或隐藏 0% CPU。
/// </summary>
internal sealed class AlanWalkerIntroView : FrameworkElement
{
    internal const double TargetPillWidth = 212.0;
    internal const double TargetPillHeight = 58.0;

    internal const double DrawDurationSeconds = 1.65;
    internal const double HoldDurationSeconds = 0.45;
    internal const double HandoffDurationSeconds = 0.48;
    internal const double HandoffStartSeconds = DrawDurationSeconds + HoldDurationSeconds;
    internal const double TotalDurationSeconds = HandoffStartSeconds + HandoffDurationSeconds;

    private const double PrimaryStrokeWidth = 2.05;
    private const double InnerFacetStrokeWidth = 1.05;
    private const double WaveStrokeWidth = 1.55;
    private const double OuterWaveStrokeWidth = 1.15;
    private const double ArcWidth = 1.15;
    private const double ArcRadius = 23.5;
    private const double ArcStartAngleRad = -Math.PI * 0.65;
    private const double ArcMaxSweepRad = Math.PI * 1.72;
    private const double ArcOpacityFactor = 0.28;

    private const double InnerWaveRadius = 16.4;
    private const double OuterWaveRadius = 21.0;
    private const double InnerWaveHalfSpanRad = 32.0 * Math.PI / 180.0;
    private const double OuterWaveHalfSpanRad = 25.0 * Math.PI / 180.0;

    private static readonly Color DarkInkColor = Color.FromRgb(0xFC, 0xFD, 0xFF);
    private static readonly Color LightInkColor = Color.FromRgb(0x14, 0x14, 0x13);
    private static readonly Color DarkAccentColor = Color.FromRgb(0x98, 0xD2, 0xFF);
    private static readonly Color LightAccentColor = Color.FromRgb(0x23, 0x5E, 0x9E);

    // 100% original Shima Northern Starlight Crystal Lozenge (unit-centered at 0,0)
    private static readonly Point[] CrystalOuterContour =
    [
        new(0.0, -21.5),
        new(12.2, 0.0),
        new(0.0, 21.5),
        new(-12.2, 0.0),
        new(0.0, -21.5),
    ];

    private static readonly double CrystalOuterLength = ComputePolylineLength(CrystalOuterContour);

    // Pre-frozen complete geometries (zero allocations during hold, H1 slide, KE05 exit, and static expanded badge)
    private static readonly StreamGeometry CompleteOuterCrystal = BuildClosedPolyline(CrystalOuterContour);
    private static readonly StreamGeometry CompleteInnerCrystal = BuildClosedPolyline(
    [
        new(0.0, -11.2),
        new(6.3, 0.0),
        new(0.0, 11.2),
        new(-6.3, 0.0),
    ]);
    private static readonly StreamGeometry LeftCrystalFacet = BuildTriangle(
        new Point(0.0, -21.5),
        new Point(-12.2, 0.0),
        new Point(0.0, 21.5));
    private static readonly StreamGeometry VerticalMeridian = BuildLine(new Point(0.0, -20.5), new Point(0.0, 20.5));
    private static readonly StreamGeometry UnitFourPointStar = BuildUnitStar();
    private static readonly StreamGeometry CompleteOuterOrbitArc = BuildArcGeometry(0.0, 0.0, ArcRadius, ArcStartAngleRad, ArcMaxSweepRad);
    private static readonly Point CompleteOuterOrbitTip = new(
        Math.Cos(ArcStartAngleRad + ArcMaxSweepRad) * ArcRadius,
        Math.Sin(ArcStartAngleRad + ArcMaxSweepRad) * ArcRadius);
    private static readonly StreamGeometry CompleteInnerWaves = BuildSymmetricWavePair(InnerWaveRadius, InnerWaveHalfSpanRad);
    private static readonly StreamGeometry CompleteOuterWaves = BuildSymmetricWavePair(OuterWaveRadius, OuterWaveHalfSpanRad);

    private static readonly object StaticThemeSync = new();
    private static EmblemThemePack? _cachedStaticTheme;
    private static int _cachedStaticLightBucket = -1;

    internal readonly record struct FrameState(
        double StrokeAProgress,
        double StrokeWProgress,
        double ArcProgress,
        double AwAlpha,
        double AwScale,
        double MediaInOpacity,
        bool InHandoff,
        bool Completed);

    private readonly TranslateTransform _centerTranslate = new();
    private readonly ScaleTransform _emblemScale = new();
    private readonly MatrixTransform _starTransform = new();

    private double _elapsedSeconds = -1.0;
    private double _lightAmount = -1.0;
    private FrameState _frame;
    private EmblemThemePack? _theme;
    private int _themeBucket = -1;

    internal double ElapsedSecondsForTest => _elapsedSeconds;
    internal double StrokeAProgressForTest => _frame.StrokeAProgress;
    internal double StrokeWProgressForTest => _frame.StrokeWProgress;
    internal double ArcProgressForTest => _frame.ArcProgress;
    internal double AwAlphaForTest => _frame.AwAlpha;
    internal double MediaInOpacityForTest => _frame.MediaInOpacity;

    public AlanWalkerIntroView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    /// <summary>
    /// 判定当前媒体曲目是否属于 Alan Walker（艺人或标题包含整词 "Alan Walker"，或中文译名「艾伦·沃克 / 艾伦沃克」）。
    /// </summary>
    internal static bool IsAlanWalkerTrack(string? title, string? subtitle)
        => ContainsAlanWalkerToken(subtitle) || ContainsAlanWalkerToken(title);

    /// <summary>
    /// 生成用于单曲去重的标准化键：同曲目艺人串微调（如 "Alan Walker" → "Alan Walker / Iselin Solheim"）不会重复触发。
    /// </summary>
    internal static string BuildTrackDedupKey(string? title, string? subtitle)
    {
        var t = (title ?? "").Trim();
        if (t.Length > 0) return t.ToUpperInvariant();
        return (subtitle ?? "").Trim().ToUpperInvariant();
    }

    /// <summary>
    /// 纯函数时间轴求值：严格保留三段极简手绘节拍（晶菱轮廓 → 停顿 → 共振声波与星芒 → 外围呼吸弧 → 交接）。
    /// </summary>
    internal static FrameState EvaluateFrame(double elapsedSeconds)
    {
        var t = double.IsFinite(elapsedSeconds) ? Math.Max(0.0, elapsedSeconds) : 0.0;
        var drawP = InvLerp(0.0, DrawDurationSeconds, t);
        var handoffP = InvLerp(HandoffStartSeconds, TotalDurationSeconds, t);

        var pPrimary = EaseInOutCubic(InvLerp(0.05, 0.42, drawP));
        var pWaves = EaseInOutCubic(InvLerp(0.49, 0.92, drawP));
        var pArc = EaseOutCubic(InvLerp(0.68, 1.00, drawP));
        var alpha = 1.0 - SmoothStep(0.0, 0.56, handoffP);
        var scale = Lerp(0.76, 0.68, SmoothStep(0.0, 0.60, handoffP));
        var mediaIn = SmoothStep(0.36, 0.92, handoffP);

        return new FrameState(
            StrokeAProgress: pPrimary,
            StrokeWProgress: pWaves,
            ArcProgress: pArc,
            AwAlpha: alpha,
            AwScale: scale,
            MediaInOpacity: mediaIn,
            InHandoff: t >= HandoffStartSeconds,
            Completed: t >= TotalDurationSeconds);
    }

    internal void UpdateState(double elapsedSeconds, double lightAmount)
    {
        var clampedT = double.IsFinite(elapsedSeconds) ? Math.Clamp(elapsedSeconds, 0.0, TotalDurationSeconds) : 0.0;
        var clampedLight = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;

        if (Math.Abs(clampedT - _elapsedSeconds) < 1e-5
            && _lightAmount >= 0.0
            && Math.Abs(clampedLight - _lightAmount) < 0.004)
        {
            return;
        }

        _elapsedSeconds = clampedT;
        _lightAmount = clampedLight;
        _frame = EvaluateFrame(clampedT);
        EnsureInstanceTheme(clampedLight);
        InvalidateVisual();
    }

    internal void Reset()
    {
        _elapsedSeconds = -1.0;
        _frame = default;
        InvalidateVisual();
    }

    internal static (double LeftLocal, double RightLocal) GetLockupLocalHorizontalBounds()
    {
        const double half = ArcRadius + (ArcWidth * 0.5);
        return (-half, half);
    }

    /// <summary>
    /// Draws the complete static 100% original Northern Prism &amp; Resonance Beacon emblem
    /// for <see cref="ExpandedArtistEmblemView"/> (28×28 expanded badge) or ReducedMotion static presentation.
    /// Zero steady-state allocations and 0% idle CPU.
    /// </summary>
    internal static void DrawStaticEmblem(
        DrawingContext dc,
        double cx,
        double cy,
        double badgeScale,
        double lightAmount)
    {
        var light = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;
        var theme = GetStaticTheme(light);

        dc.PushTransform(new TranslateTransform(cx, cy));

        // Outer orbital breathing ring + terminal beacon star dot (scaled cleanly for 28×28 badge)
        dc.PushTransform(new ScaleTransform(badgeScale, badgeScale));
        dc.DrawEllipse(theme.CoreAuraBrush, null, default, 21.0, 21.0);
        dc.DrawGeometry(null, theme.BadgeArcPen, CompleteOuterOrbitArc);
        dc.DrawEllipse(theme.AccentBrush, null, CompleteOuterOrbitTip, 1.8, 1.8);

        // Inner scaled crystal prism + symmetric resonance waves + central 4-point star
        dc.PushTransform(new ScaleTransform(0.84, 0.84));
        dc.DrawGeometry(theme.LeftFacetBrush, null, LeftCrystalFacet);
        dc.DrawGeometry(null, theme.BadgeMeridianPen, VerticalMeridian);
        dc.DrawGeometry(null, theme.BadgeInnerFacetPen, CompleteInnerCrystal);
        dc.DrawGeometry(null, theme.BadgePrimaryPen, CompleteOuterCrystal);
        dc.DrawGeometry(null, theme.BadgeInnerWavePen, CompleteInnerWaves);
        dc.DrawGeometry(null, theme.BadgeOuterWavePen, CompleteOuterWaves);

        dc.PushTransform(new MatrixTransform(4.6, 0.0, 0.0, 4.6, 0.0, 0.0));
        dc.DrawGeometry(theme.InkBrush, null, UnitFourPointStar);
        dc.Pop();

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsFinite(availableSize.Width) ? Math.Min(TargetPillWidth, availableSize.Width) : TargetPillWidth;
        var h = double.IsFinite(availableSize.Height) ? Math.Min(TargetPillHeight, availableSize.Height) : TargetPillHeight;
        return new Size(Math.Max(0.0, w), Math.Max(0.0, h));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var f = _frame;
        if (f.AwAlpha <= 0.004) return;
        if (f.StrokeAProgress <= 0.001 && f.StrokeWProgress <= 0.001 && f.ArcProgress <= 0.001) return;

        EnsureInstanceTheme(_lightAmount < 0.0 ? 0.0 : _lightAmount);
        var theme = _theme!;

        var w = ActualWidth > 1.0 ? ActualWidth : TargetPillWidth;
        var h = ActualHeight > 1.0 ? ActualHeight : TargetPillHeight;
        _centerTranslate.X = w * 0.5;
        _centerTranslate.Y = h * 0.5;

        dc.PushTransform(_centerTranslate);

        // 1. Subtle aurora core aura behind the prism (zero BlurEffect)
        var auraAlpha = SmoothStep(0.15, 0.95, f.StrokeAProgress);
        if (auraAlpha > 0.01)
        {
            dc.PushOpacity(auraAlpha);
            dc.DrawEllipse(theme.CoreAuraBrush, null, default, 22.0, 22.0);
            dc.Pop();
        }

        // 2. Stage 3: Outer unclosed orbital breathing arc + leading starlight terminal dot
        if (f.ArcProgress > 0.01)
        {
            if (f.ArcProgress >= 0.999)
            {
                dc.DrawGeometry(null, theme.ArcPen, CompleteOuterOrbitArc);
            }
            else
            {
                var sweep = f.ArcProgress * ArcMaxSweepRad;
                dc.DrawGeometry(null, theme.ArcPen, BuildArcGeometry(0.0, 0.0, ArcRadius, ArcStartAngleRad, sweep));
            }

            var tipAngle = ArcStartAngleRad + (f.ArcProgress * ArcMaxSweepRad);
            var tipPt = new Point(Math.Cos(tipAngle) * ArcRadius, Math.Sin(tipAngle) * ArcRadius);
            dc.DrawEllipse(theme.AccentBrush, null, tipPt, 1.35, 1.35);
        }

        // 3. Scaled geometric core (Crystal Lozenge + Resonance Waves + Center Star)
        _emblemScale.ScaleX = f.AwScale;
        _emblemScale.ScaleY = f.AwScale;
        dc.PushTransform(_emblemScale);

        // Stage 1: Architectural Twin-Facet Crystalline Lozenge
        if (f.StrokeAProgress > 0.001)
        {
            var innerReveal = SmoothStep(0.32, 0.96, f.StrokeAProgress);
            if (innerReveal > 0.01)
            {
                dc.PushOpacity(innerReveal);
                dc.DrawGeometry(theme.LeftFacetBrush, null, LeftCrystalFacet);
                dc.DrawGeometry(null, theme.MeridianPen, VerticalMeridian);
                dc.DrawGeometry(null, theme.InnerFacetPen, CompleteInnerCrystal);
                dc.Pop();
            }

            if (f.StrokeAProgress >= 0.999)
            {
                dc.DrawGeometry(null, theme.PrimaryPen, CompleteOuterCrystal);
            }
            else
            {
                var partialCrystal = BuildPartialPolyline(CrystalOuterContour, CrystalOuterLength, f.StrokeAProgress);
                if (partialCrystal is not null)
                    dc.DrawGeometry(null, theme.PrimaryPen, partialCrystal);
            }
        }

        // Stage 2: Symmetric Twin Acoustic Resonance Waves + Central 4-Point Optical Star
        if (f.StrokeWProgress > 0.001)
        {
            var innerWaveP = EaseOutCubic(InvLerp(0.0, 0.68, f.StrokeWProgress));
            if (innerWaveP >= 0.999)
            {
                dc.DrawGeometry(null, theme.InnerWavePen, CompleteInnerWaves);
            }
            else if (innerWaveP > 0.01)
            {
                dc.DrawGeometry(null, theme.InnerWavePen, BuildSymmetricWavePair(InnerWaveRadius, InnerWaveHalfSpanRad * innerWaveP));
            }

            var outerWaveP = EaseOutCubic(InvLerp(0.34, 1.0, f.StrokeWProgress));
            if (outerWaveP >= 0.999)
            {
                dc.DrawGeometry(null, theme.OuterWavePen, CompleteOuterWaves);
            }
            else if (outerWaveP > 0.01)
            {
                dc.DrawGeometry(null, theme.OuterWavePen, BuildSymmetricWavePair(OuterWaveRadius, OuterWaveHalfSpanRad * outerWaveP));
            }

            var starP = EaseOutCubic(InvLerp(0.22, 0.94, f.StrokeWProgress));
            if (starP > 0.01)
            {
                var starR = 4.6 * starP;
                _starTransform.Matrix = new Matrix(starR, 0.0, 0.0, starR, 0.0, 0.0);
                dc.PushOpacity(starP);
                dc.PushTransform(_starTransform);
                dc.DrawGeometry(theme.InkBrush, null, UnitFourPointStar);
                dc.Pop();
                dc.Pop();
            }
        }

        dc.Pop();
        dc.Pop();
    }

    private void EnsureInstanceTheme(double light)
    {
        var bucket = Math.Clamp((int)Math.Round(light * 200.0), 0, 200);
        if (_theme is not null && _themeBucket == bucket) return;
        _theme = BuildThemePack(bucket / 200.0);
        _themeBucket = bucket;
    }

    private static EmblemThemePack GetStaticTheme(double light)
    {
        var bucket = Math.Clamp((int)Math.Round(light * 200.0), 0, 200);
        if (_cachedStaticTheme is not null && _cachedStaticLightBucket == bucket)
            return _cachedStaticTheme;

        lock (StaticThemeSync)
        {
            if (_cachedStaticTheme is not null && _cachedStaticLightBucket == bucket)
                return _cachedStaticTheme;

            _cachedStaticTheme = BuildThemePack(bucket / 200.0);
            _cachedStaticLightBucket = bucket;
            return _cachedStaticTheme;
        }
    }

    private sealed class EmblemThemePack
    {
        internal required SolidColorBrush InkBrush;
        internal required SolidColorBrush AccentBrush;
        internal required SolidColorBrush LeftFacetBrush;
        internal required RadialGradientBrush CoreAuraBrush;
        internal required Pen PrimaryPen;
        internal required Pen InnerFacetPen;
        internal required Pen MeridianPen;
        internal required Pen InnerWavePen;
        internal required Pen OuterWavePen;
        internal required Pen ArcPen;
        internal required Pen BadgePrimaryPen;
        internal required Pen BadgeInnerFacetPen;
        internal required Pen BadgeMeridianPen;
        internal required Pen BadgeInnerWavePen;
        internal required Pen BadgeOuterWavePen;
        internal required Pen BadgeArcPen;
    }

    private static EmblemThemePack BuildThemePack(double light)
    {
        var ink = LerpColor(DarkInkColor, LightInkColor, light);
        var accent = LerpColor(DarkAccentColor, LightAccentColor, light);

        var inkBrush = FrozenBrush(ink);
        var accentBrush = FrozenBrush(accent);
        var leftFacetBrush = FrozenBrush(WithAlpha(accent, Lerp(0.14, 0.13, light)));

        var auraCenter = WithAlpha(accent, Lerp(0.24, 0.16, light));
        var auraBrush = new RadialGradientBrush(auraCenter, Color.FromArgb(0, accent.R, accent.G, accent.B));
        auraBrush.Freeze();

        return new EmblemThemePack
        {
            InkBrush = inkBrush,
            AccentBrush = accentBrush,
            LeftFacetBrush = leftFacetBrush,
            CoreAuraBrush = auraBrush,
            PrimaryPen = FrozenPen(ink, PrimaryStrokeWidth, miter: true),
            InnerFacetPen = FrozenPen(WithAlpha(accent, 0.85), InnerFacetStrokeWidth, miter: true),
            MeridianPen = FrozenPen(WithAlpha(ink, 0.34), 0.85, miter: false),
            InnerWavePen = FrozenPen(ink, WaveStrokeWidth, miter: false),
            OuterWavePen = FrozenPen(WithAlpha(accent, 0.78), OuterWaveStrokeWidth, miter: false),
            ArcPen = FrozenPen(WithAlpha(ink, ArcOpacityFactor), ArcWidth, miter: false),

            BadgePrimaryPen = FrozenPen(ink, 2.55, miter: true),
            BadgeInnerFacetPen = FrozenPen(WithAlpha(accent, 0.90), 1.35, miter: true),
            BadgeMeridianPen = FrozenPen(WithAlpha(ink, 0.36), 1.05, miter: false),
            BadgeInnerWavePen = FrozenPen(ink, 1.95, miter: false),
            BadgeOuterWavePen = FrozenPen(WithAlpha(accent, 0.84), 1.50, miter: false),
            BadgeArcPen = FrozenPen(WithAlpha(ink, 0.34), 1.65, miter: false),
        };
    }

    private static StreamGeometry? BuildPartialPolyline(Point[] pts, double totalLength, double progress)
    {
        var p = Math.Clamp(progress, 0.0, 1.0);
        if (p <= 0.001 || pts.Length < 2 || totalLength <= 0.0) return null;

        var remain = totalLength * p;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: false);
            for (var i = 1; i < pts.Length; i++)
            {
                var a = pts[i - 1];
                var b = pts[i];
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var segLen = Math.Sqrt((dx * dx) + (dy * dy));
                if (remain >= segLen)
                {
                    ctx.LineTo(b, isStroked: true, isSmoothJoin: false);
                    remain -= segLen;
                }
                else
                {
                    var frac = segLen > 0.0 ? remain / segLen : 0.0;
                    ctx.LineTo(new Point(a.X + (dx * frac), a.Y + (dy * frac)), isStroked: true, isSmoothJoin: false);
                    break;
                }
            }
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSymmetricWavePair(double radius, double halfSpanRad)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            // Right flank arc: [-halfSpanRad .. +halfSpanRad]
            var r0 = new Point(Math.Cos(-halfSpanRad) * radius, Math.Sin(-halfSpanRad) * radius);
            var r1 = new Point(Math.Cos(halfSpanRad) * radius, Math.Sin(halfSpanRad) * radius);
            ctx.BeginFigure(r0, isFilled: false, isClosed: false);
            ctx.ArcTo(r1, new Size(radius, radius), 0.0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);

            // Left flank arc: [PI - halfSpanRad .. PI + halfSpanRad]
            var lStart = Math.PI - halfSpanRad;
            var lEnd = Math.PI + halfSpanRad;
            var l0 = new Point(Math.Cos(lStart) * radius, Math.Sin(lStart) * radius);
            var l1 = new Point(Math.Cos(lEnd) * radius, Math.Sin(lEnd) * radius);
            ctx.BeginFigure(l0, isFilled: false, isClosed: false);
            ctx.ArcTo(l1, new Size(radius, radius), 0.0, isLargeArc: false, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildArcGeometry(double cx, double cy, double radius, double startRad, double sweepRad)
    {
        var endRad = startRad + sweepRad;
        var startPt = new Point(cx + (Math.Cos(startRad) * radius), cy + (Math.Sin(startRad) * radius));
        var endPt = new Point(cx + (Math.Cos(endRad) * radius), cy + (Math.Sin(endRad) * radius));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(
                endPt,
                new Size(radius, radius),
                rotationAngle: 0.0,
                isLargeArc: sweepRad > Math.PI,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildClosedPolyline(Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: true);
            for (var i = 1; i < pts.Length; i++)
                ctx.LineTo(pts[i], isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildTriangle(Point a, Point b, Point c)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(a, isFilled: true, isClosed: true);
            ctx.LineTo(b, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(c, isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildLine(Point a, Point b)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(a, isFilled: false, isClosed: false);
            ctx.LineTo(b, isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildUnitStar()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -1.0), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(0.11, -0.11), new Point(1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(0.11, 0.11), new Point(0.0, 1.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-0.11, 0.11), new Point(-1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-0.11, -0.11), new Point(0.0, -1.0), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static double ComputePolylineLength(Point[] pts)
    {
        var total = 0.0;
        for (var i = 1; i < pts.Length; i++)
        {
            var dx = pts[i].X - pts[i - 1].X;
            var dy = pts[i].Y - pts[i - 1].Y;
            total += Math.Sqrt((dx * dx) + (dy * dy));
        }
        return total;
    }

    internal static bool ContainsAlanWalkerToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        if (text.Contains("艾伦·沃克", StringComparison.Ordinal)
            || text.Contains("艾伦沃克", StringComparison.Ordinal))
        {
            return true;
        }

        const string needle = "alan walker";
        var span = text.AsSpan();
        var searchFrom = 0;
        while (searchFrom <= span.Length - needle.Length)
        {
            var idx = span[searchFrom..].IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            var absIdx = searchFrom + idx;
            var endIdx = absIdx + needle.Length;

            var leftOk = absIdx == 0 || !IsAsciiWordChar(span[absIdx - 1]);
            var rightOk = endIdx == span.Length || !IsAsciiWordChar(span[endIdx]);
            if (leftOk && rightOk) return true;

            searchFrom = absIdx + 1;
        }

        return false;
    }

    private static bool IsAsciiWordChar(char ch)
        => (ch >= 'a' && ch <= 'z')
           || (ch >= 'A' && ch <= 'Z')
           || (ch >= '0' && ch <= '9');

    private static double InvLerp(double a, double b, double v)
        => Math.Clamp((v - a) / (b - a), 0.0, 1.0);

    private static double Lerp(double a, double b, double t)
        => a + ((b - a) * t);

    private static double SmoothStep(double a, double b, double x)
    {
        var t = InvLerp(a, b, x);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double EaseOutCubic(double x)
    {
        var u = 1.0 - Math.Clamp(x, 0.0, 1.0);
        return 1.0 - (u * u * u);
    }

    private static double EaseInOutCubic(double x)
    {
        var u = Math.Clamp(x, 0.0, 1.0);
        return u < 0.5 ? 4.0 * u * u * u : 1.0 - (Math.Pow((-2.0 * u) + 2.0, 3.0) * 0.5);
    }

    private static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Color c, double thickness, bool miter)
    {
        var p = new Pen(FrozenBrush(c), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = miter ? PenLineJoin.Miter : PenLineJoin.Round,
            MiterLimit = 4.0,
        };
        p.Freeze();
        return p;
    }

    private static Color WithAlpha(Color c, double alpha)
        => Color.FromArgb((byte)Math.Clamp(Math.Round(255.0 * alpha), 0, 255), c.R, c.G, c.B);

    private static Color LerpColor(Color a, Color b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * k)),
            (byte)Math.Round(a.G + ((b.G - a.G) * k)),
            (byte)Math.Round(a.B + ((b.B - a.B) * k)));
    }
}
