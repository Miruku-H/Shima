using System;
using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>
/// 长前奏（≥12s）专属「I-02B · 潋滟水纹潮（Iridescent Caustic Lagoon）」原生 120/240fps 矢量渲染层：
/// <list type="bullet">
///   <item>直接复用 <see cref="AudioPulse.Spectrum"/> 6 对数频段（零新增采集开销）：低频驱动二阶弹簧阻尼潮涌前探，
///   中频驱动三重错速斜向叠浪间距与水下教堂彩玻焦散光网明暗呼吸，高频瞬态触发固定 24 槽浪尖四芒星沫实时发射；</item>
///   <item>与首句 <see cref="KineticTitleLyricView"/>（V7-A 0.92s）全链路协同：拍击右壁泛起回澜，首句起飞瞬间水体降透并化作由右向左的退潮光雾与水平焦散丝带，
///   托举金光飞字并随 40→54px 胶囊丝滑舒展，译文落地同步彻底归寂；</item>
///   <item>全程零 <c>BlurEffect</c>、预计算 19 点单位三角表、原地复用全部可变画刷/几何与零 GC 结构体粒子池；
///   深/浅双岛与花譜/初音/封面主色连续插值适配，全局减弱动态或暂停归稳后严格 0% 空闲 CPU。</item>
/// </list>
/// </summary>
internal sealed class IntroLiquidTideView : FrameworkElement
{
    private const int WaveSteps = 18;
    private const int WavePointCount = WaveSteps + 1;
    private const int ThreadSteps = 18;
    private const int ThreadPointCount = ThreadSteps + 1;
    private const int SparkPoolSize = 24;
    private const double SettleEpsilon = 0.002;

    private static readonly Color DefaultAccent = Color.FromRgb(0x6A, 0xBC, 0xFF);
    private static readonly Color LightGuardSlate = Color.FromRgb(0x28, 0x58, 0x9C);

    private static readonly Geometry UnitStar = FreezeGeometry(
        Geometry.Parse("M0,-1 Q0.18,-0.18 1,0 Q0.18,0.18 0,1 Q-0.18,0.18 -1,0 Q-0.18,-0.18 0,-1 Z"));

    // 预计算 19 点垂直波形查找表，彻底消除 OnRender 内部逐顶点三角与幂运算
    private static readonly double[] YNorm = new double[WavePointCount];
    private static readonly double[] WallMeniscus = new double[WavePointCount];
    private static readonly double[] SlantFactor = new double[WavePointCount];
    private static readonly double[] SinPi = new double[WavePointCount];
    private static readonly double[] Cos1 = new double[WavePointCount];
    private static readonly double[] Sin1 = new double[WavePointCount];
    private static readonly double[] Cos2 = new double[WavePointCount];
    private static readonly double[] Sin2 = new double[WavePointCount];
    private static readonly double[] Cos3 = new double[WavePointCount];
    private static readonly double[] Sin3 = new double[WavePointCount];
    private static readonly int[] BandIdx0 = new int[WavePointCount];
    private static readonly int[] BandIdx1 = new int[WavePointCount];
    private static readonly double[] BandFrac = new double[WavePointCount];

    private static readonly double[] ThreadU = new double[ThreadPointCount];
    private static readonly double[] ThreadCos0 = new double[ThreadPointCount];
    private static readonly double[] ThreadSin0 = new double[ThreadPointCount];
    private static readonly double[] ThreadCos1 = new double[ThreadPointCount];
    private static readonly double[] ThreadSin1 = new double[ThreadPointCount];
    private static readonly double[] ThreadCos2 = new double[ThreadPointCount];
    private static readonly double[] ThreadSin2 = new double[ThreadPointCount];

    static IntroLiquidTideView()
    {
        for (var i = 0; i < WavePointCount; i++)
        {
            var yn = i / (double)WaveSteps;
            YNorm[i] = yn;
            var wd = Math.Abs(yn - 0.5) * 2.0;
            WallMeniscus[i] = wd * wd;
            SlantFactor[i] = 0.5 - yn;
            SinPi[i] = Math.Sin(yn * Math.PI);

            var a1 = yn * Math.PI * 1.85;
            var a2 = yn * Math.PI * 3.30;
            var a3 = yn * Math.PI * 5.60;
            Cos1[i] = Math.Cos(a1);
            Sin1[i] = Math.Sin(a1);
            Cos2[i] = Math.Cos(a2);
            Sin2[i] = Math.Sin(a2);
            Cos3[i] = Math.Cos(a3);
            Sin3[i] = Math.Sin(a3);

            var fPos = yn * (AudioPulse.BandCount - 1);
            var i0 = Math.Clamp((int)fPos, 0, AudioPulse.BandCount - 1);
            var i1 = Math.Min(AudioPulse.BandCount - 1, i0 + 1);
            BandIdx0[i] = i0;
            BandIdx1[i] = i1;
            BandFrac[i] = fPos - i0;
        }

        for (var i = 0; i < ThreadPointCount; i++)
        {
            var u = i / (double)ThreadSteps;
            ThreadU[i] = u;
            var t0 = u * Math.PI * 5.0;
            var t1 = u * Math.PI * 4.0;
            var t2 = u * Math.PI * 3.2;
            ThreadCos0[i] = Math.Cos(t0);
            ThreadSin0[i] = Math.Sin(t0);
            ThreadCos1[i] = Math.Cos(t1);
            ThreadSin1[i] = Math.Sin(t1);
            ThreadCos2[i] = Math.Cos(t2);
            ThreadSin2[i] = Math.Sin(t2);
        }
    }

    internal readonly record struct LiquidPalette(
        Color Deep,
        Color Accent,
        Color Secondary,
        Color Gold,
        Color Foam,
        Color RimDark,
        Color KineticStar);

    private struct SparkParticle
    {
        public bool Active;
        public double YNorm;
        public double XOff;
        public double YOff;
        public double Vx;
        public double Vy;
        public double Age;
        public double Life;
        public double Size;
        public bool IsStar;
        public double ColorPick;
    }

    private sealed class ReusablePolygon
    {
        public readonly PathGeometry Geometry;
        public readonly PathFigure Figure;
        public readonly PolyLineSegment Segment;
        public readonly PointCollection Points;

        public ReusablePolygon(int waveCount)
        {
            // Points: [wavePoints (waveCount)] + [bottom-left] -> closed back to StartPoint (top-left)
            // 注意：必须直接使用 Segment.Points 同一引用（new PolyLineSegment(IEnumerable<Point>, bool) 会内部克隆新集合）
            Segment = new PolyLineSegment { IsStroked = false };
            Points = Segment.Points;
            for (var i = 0; i < waveCount + 1; i++)
                Points.Add(default);
            Figure = new PathFigure { IsClosed = true, IsFilled = true };
            Figure.Segments.Add(Segment);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(Figure);
        }

        public void Update(double leftEdgeX, double topY, double bottomY, ReadOnlySpan<Point> wavePts)
        {
            Figure.StartPoint = new Point(leftEdgeX, topY);
            for (var i = 0; i < wavePts.Length; i++)
                Points[i] = wavePts[i];
            Points[wavePts.Length] = new Point(leftEdgeX, bottomY);
        }
    }

    private sealed class ReusableCurve
    {
        public readonly PathGeometry Geometry;
        public readonly PathFigure Figure;
        public readonly PolyLineSegment Segment;
        public readonly PointCollection Points;

        public ReusableCurve(int pointCount)
        {
            Segment = new PolyLineSegment { IsStroked = true };
            Points = Segment.Points;
            for (var i = 0; i < pointCount - 1; i++)
                Points.Add(default);
            Figure = new PathFigure { IsClosed = false, IsFilled = false };
            Figure.Segments.Add(Segment);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(Figure);
        }

        public void Update(ReadOnlySpan<Point> pts, double dx = 0.0)
        {
            Figure.StartPoint = new Point(pts[0].X + dx, pts[0].Y);
            for (var i = 1; i < pts.Length; i++)
                Points[i - 1] = new Point(pts[i].X + dx, pts[i].Y);
        }
    }

    // 原地复用几何与顶点缓冲（严守 0 每帧堆分配）
    private readonly Point[] _leadPts = new Point[WavePointCount];
    private readonly Point[] _mainPts = new Point[WavePointCount];
    private readonly Point[] _trailPts = new Point[WavePointCount];
    private readonly Point[] _ebbPts = new Point[WavePointCount];
    private readonly Point[] _threadPts = new Point[ThreadPointCount];

    private readonly ReusablePolygon _leadPoly = new(WavePointCount);
    private readonly ReusablePolygon _mainPoly = new(WavePointCount);
    private readonly ReusablePolygon _trailPoly = new(WavePointCount);
    private readonly ReusableCurve _leadCurve = new(WavePointCount);
    private readonly ReusableCurve _mainCurve = new(WavePointCount);
    private readonly ReusableCurve _mainCoreCurve = new(WavePointCount);
    private readonly ReusableCurve _trailCurve = new(WavePointCount);
    private readonly ReusableCurve _ebbCurve = new(WavePointCount);
    private readonly ReusableCurve[] _threadCurves =
    [
        new(ThreadPointCount),
        new(ThreadPointCount),
        new(ThreadPointCount),
    ];

    // 原地复用全部可变画刷与画笔（仅在 UI 线程 OnRender 内原地更新颜色与起止点）
    private readonly LinearGradientBrush _leadVeilBrush = CreateLinearBrush(4, absolute: true);
    private readonly LinearGradientBrush _leadCrestBrush = CreateLinearBrush(3, absolute: true);
    private readonly Pen _leadCrestPen;
    private readonly LinearGradientBrush _bodyBrush = CreateLinearBrush(5, absolute: true);
    private readonly LinearGradientBrush _trailWashBrush = CreateLinearBrush(2, absolute: true);
    private readonly SolidColorBrush _trailCrestBrush = new();
    private readonly Pen _trailCrestPen;
    private readonly SolidColorBrush _glowBandBrush = new();
    private readonly Pen _glowBandPen;
    private readonly LinearGradientBrush _crestBrush = CreateLinearBrush(5, absolute: true);
    private readonly Pen _crestPen;
    private readonly SolidColorBrush _crestCoreBrush = new();
    private readonly Pen _crestCorePen;
    private readonly LinearGradientBrush _rimTopBrush = CreateLinearBrush(3, absolute: true);
    private readonly Pen _rimTopPen;
    private readonly LinearGradientBrush _rimBotBrush = CreateLinearBrush(3, absolute: true);
    private readonly Pen _rimBotPen;
    private readonly LinearGradientBrush[] _causticBrushes =
    [
        CreateLinearBrush(4, absolute: true),
        CreateLinearBrush(4, absolute: true),
        CreateLinearBrush(4, absolute: true),
    ];
    private readonly RadialGradientBrush[] _causticOrbs =
    [
        CreateRadialBrush(3),
        CreateRadialBrush(3),
        CreateRadialBrush(3),
    ];
    private readonly LinearGradientBrush[] _threadBrushes =
    [
        CreateLinearBrush(4, absolute: true),
        CreateLinearBrush(4, absolute: true),
        CreateLinearBrush(4, absolute: true),
    ];
    private readonly Pen[] _threadPens;
    private readonly RadialGradientBrush _impactOrbBrush = CreateRadialBrush(4);
    private readonly LinearGradientBrush _ebbBandBrush = CreateLinearBrush(4, absolute: true);
    private readonly SolidColorBrush _ebbCrestBrush = new();
    private readonly Pen _ebbCrestPen;
    private readonly LinearGradientBrush _ebbHorizonBrush = CreateLinearBrush(4, absolute: true);
    private readonly SolidColorBrush _sparkBrush = new();
    private readonly MatrixTransform _starTransform = new();

    // 音频律动状态与零 GC 24 槽瞬态星沫池
    private readonly float[] _bands = new float[AudioPulse.BandCount];
    private readonly SparkParticle[] _sparks = new SparkParticle[SparkPoolSize];
    private int _sparkCursor;
    private double _sparkCooldown;
    private double _wallAge;
    private double _flowPhase;
    private double _causticTravel;
    private double _bassAvg = 0.24;
    private double _midAvg = 0.24;
    private double _highAvg = 0.20;
    private double _bass;
    private double _mid;
    private double _high;
    private double _totalEnergy;
    private double _surgeOffset;
    private double _surgeVel;
    private double _veilSpread = 6.0;
    private double _causticEnergy = 0.34;
    private bool _hasActiveSparks;

    // 渲染输入状态
    private double _pillWidth = 320.0;
    private double _pillHeight = 40.0;
    private double _lightAmount;
    private IslandWindow.ArtistIntroKind _artistKind;
    private Color? _accent;
    private double _progressLinear;
    private double _introAlpha;
    private double _impactFlash;
    private double _ebbProgress;
    private double _ebbMistAlpha;
    private bool _isPlaying;
    private bool _inEbbHandoff;
    private double _lastMainCenterX;

    public IntroLiquidTideView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        _leadCrestPen = CreateRoundPen(_leadCrestBrush, 1.15);
        _trailCrestPen = CreateRoundPen(_trailCrestBrush, 1.35);
        _glowBandPen = CreateRoundPen(_glowBandBrush, 7.2);
        _crestPen = CreateRoundPen(_crestBrush, 1.95);
        _crestCorePen = CreateRoundPen(_crestCoreBrush, 0.85);
        _rimTopPen = CreateRoundPen(_rimTopBrush, 1.25);
        _rimBotPen = CreateRoundPen(_rimBotBrush, 1.25);
        _ebbCrestPen = CreateRoundPen(_ebbCrestBrush, 1.15);
        _threadPens =
        [
            CreateRoundPen(_threadBrushes[0], 0.90),
            CreateRoundPen(_threadBrushes[1], 0.90),
            CreateRoundPen(_threadBrushes[2], 0.90),
        ];
    }

    internal double ProgressLinearForTest => _progressLinear;
    internal double IntroAlphaForTest => _introAlpha;
    internal double EbbMistAlphaForTest => _ebbMistAlpha;
    internal double SurgeOffsetForTest => _surgeOffset;
    internal double TotalEnergyForTest => _totalEnergy;
    internal double MainWaveCenterX => _lastMainCenterX;

    /// <summary>当前前奏水波或其阻尼涌浪/星沫/退潮余晖是否仍需高刷动画帧。</summary>
    internal bool IsAnimating => !MotionPreferences.IsReducedMotion
        && ((_introAlpha > SettleEpsilon && (_isPlaying || Math.Abs(_surgeOffset) > 0.08 || Math.Abs(_surgeVel) > 0.25 || _hasActiveSparks))
            || _impactFlash > SettleEpsilon
            || _ebbMistAlpha > SettleEpsilon);

    internal bool HasVisibleContent => !MotionPreferences.IsReducedMotion
        && (_introAlpha > SettleEpsilon || _impactFlash > SettleEpsilon || _ebbMistAlpha > SettleEpsilon);

    /// <summary>纯函数：解析 I-02B 潋滟水纹潮调色板（支持花譜樱粉、初音冰蓝、普通封面主色派生与深浅岛面连续插值）。</summary>
    internal static LiquidPalette ResolvePalette(
        IslandWindow.ArtistIntroKind artistKind,
        Color? accentColor,
        double lightSurface)
    {
        var t = double.IsFinite(lightSurface) ? Math.Clamp(lightSurface, 0.0, 1.0) : 0.0;
        switch (artistKind)
        {
            case IslandWindow.ArtistIntroKind.Kaf:
                return new LiquidPalette(
                    Deep: LerpColor(Color.FromRgb(0xB0, 0x36, 0x7A), Color.FromRgb(0xBA, 0x2C, 0x6A), t),
                    Accent: LerpColor(Color.FromRgb(0xFF, 0x92, 0xCC), Color.FromRgb(0xD4, 0x3C, 0x7C), t),
                    Secondary: LerpColor(Color.FromRgb(0xCC, 0x7E, 0xFF), Color.FromRgb(0x94, 0x3E, 0xBA), t),
                    Gold: LerpColor(Color.FromRgb(0xFF, 0xDE, 0xB8), Color.FromRgb(0xBA, 0x6C, 0x38), t),
                    Foam: LerpColor(Color.FromRgb(0xFF, 0xF6, 0xFB), Color.FromRgb(0xFF, 0xF5, 0xFA), t),
                    RimDark: Color.FromRgb(0xB8, 0x26, 0x64),
                    KineticStar: LerpColor(Color.FromRgb(0xFF, 0xF3, 0xC4), Color.FromRgb(0xC9, 0x7A, 0x10), t));

            case IslandWindow.ArtistIntroKind.Miku:
                return new LiquidPalette(
                    Deep: LerpColor(Color.FromRgb(0x12, 0x94, 0xB6), Color.FromRgb(0x0C, 0x7A, 0xB2), t),
                    Accent: LerpColor(Color.FromRgb(0x5E, 0xDE, 0xFF), Color.FromRgb(0x12, 0x8E, 0xCC), t),
                    Secondary: LerpColor(Color.FromRgb(0x48, 0xEE, 0xD4), Color.FromRgb(0x10, 0xA2, 0x9C), t),
                    Gold: LerpColor(Color.FromRgb(0xD8, 0xF9, 0xFF), Color.FromRgb(0x38, 0x92, 0xC6), t),
                    Foam: LerpColor(Color.FromRgb(0xF5, 0xFE, 0xFF), Color.FromRgb(0xF2, 0xFD, 0xFF), t),
                    RimDark: Color.FromRgb(0x0A, 0x6E, 0xAE),
                    KineticStar: LerpColor(Color.FromRgb(0xFF, 0xF3, 0xC4), Color.FromRgb(0xC9, 0x7A, 0x10), t));

            default:
            {
                var raw = accentColor ?? DefaultAccent;
                var lum = RelativeLuminance(raw);
                var darkAccent = raw;
                if (lum < 0.18)
                {
                    var lift = Math.Clamp((0.18 - lum) / 0.18, 0.0, 1.0) * 0.65;
                    darkAccent = LerpColor(raw, DefaultAccent, lift);
                }
                var lightAccent = raw;
                if (lum > 0.68)
                {
                    var deepen = Math.Clamp((lum - 0.68) / 0.32, 0.0, 1.0) * 0.65;
                    lightAccent = LerpColor(raw, LightGuardSlate, deepen);
                }

                var darkDeep = ScaleRgb(darkAccent, 0.56);
                var lightDeep = ScaleRgb(lightAccent, 0.78);
                var darkSec = ShiftHue(darkAccent, +42.0, minSat: 0.45, minVal: 0.72);
                var lightSec = ShiftHue(lightAccent, +38.0, minSat: 0.48, minVal: 0.54);

                return new LiquidPalette(
                    Deep: LerpColor(darkDeep, lightDeep, t),
                    Accent: LerpColor(darkAccent, lightAccent, t),
                    Secondary: LerpColor(darkSec, lightSec, t),
                    Gold: LerpColor(Color.FromRgb(0xFA, 0xD6, 0x88), Color.FromRgb(0xB8, 0x7A, 0x1C), t),
                    Foam: LerpColor(Color.FromRgb(0xFF, 0xFC, 0xF2), Color.FromRgb(0xFF, 0xFA, 0xEE), t),
                    RimDark: ScaleRgb(lightAccent, 0.76),
                    KineticStar: LerpColor(Color.FromRgb(0xFF, 0xF3, 0xC4), Color.FromRgb(0xC9, 0x7A, 0x10), t));
            }
        }
    }

    /// <summary>原地更新波前掠过歌名时的液态高光画刷（0 每帧分配，贴合文字实际宽度）。</summary>
    internal static LinearGradientBrush UpdateTitleGleamBrush(
        ref LinearGradientBrush? cached,
        Color baseTextColor,
        IslandWindow.ArtistIntroKind artistKind,
        Color? accentColor,
        double lightSurface,
        double waveLocalX,
        double titleSpanWidth,
        double introAlpha,
        double impactFlash,
        double highEnergy)
    {
        var t = double.IsFinite(lightSurface) ? Math.Clamp(lightSurface, 0.0, 1.0) : 0.0;
        var span = double.IsFinite(titleSpanWidth) && titleSpanWidth > 4.0 ? titleSpanWidth : 160.0;
        var pal = ResolvePalette(artistKind, accentColor, t);
        var a = Math.Clamp(introAlpha, 0.0, 1.0);
        var preCharge = Math.Clamp((impactFlash * 0.42) + (highEnergy * 0.14), 0.0, 0.55);

        var washed = LerpColor(baseTextColor, pal.Gold, Math.Clamp(((0.28 + preCharge) * a), 0.0, 0.72));
        var peakTarget = t > 0.5 ? pal.Accent : pal.Foam;
        var peak = LerpColor(baseTextColor, peakTarget, Math.Clamp((t > 0.5 ? 0.70 : 0.86) * a, 0.0, 0.92));

        var startPt = new Point(waveLocalX - 38.0, 0.0);
        var endPt = new Point(waveLocalX + 26.0, 0.0);
        if (!double.IsFinite(startPt.X) || !double.IsFinite(endPt.X))
        {
            startPt = new Point(0.0, 0.0);
            endPt = new Point(span, 0.0);
        }

        if (cached is null)
        {
            cached = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                SpreadMethod = GradientSpreadMethod.Pad,
                StartPoint = startPt,
                EndPoint = endPt,
            };
            cached.GradientStops.Add(new GradientStop(washed, 0.0));
            cached.GradientStops.Add(new GradientStop(peak, 0.55));
            cached.GradientStops.Add(new GradientStop(baseTextColor, 0.80));
            cached.GradientStops.Add(new GradientStop(baseTextColor, 1.0));
            return cached;
        }

        cached.StartPoint = startPt;
        cached.EndPoint = endPt;
        var stops = cached.GradientStops;
        stops[0].Color = washed;
        stops[1].Color = peak;
        stops[2].Color = baseTextColor;
        stops[3].Color = baseTextColor;
        return cached;
    }

    internal void Reset()
    {
        Array.Clear(_bands);
        for (var i = 0; i < _sparks.Length; i++)
            _sparks[i].Active = false;
        _sparkCursor = 0;
        _sparkCooldown = 0;
        _hasActiveSparks = false;
        _bassAvg = 0.24;
        _midAvg = 0.24;
        _highAvg = 0.20;
        _bass = 0;
        _mid = 0;
        _high = 0;
        _totalEnergy = 0;
        _surgeOffset = 0;
        _surgeVel = 0;
        _veilSpread = 6.0;
        _causticEnergy = 0.34;
        _progressLinear = 0;
        _introAlpha = 0;
        _impactFlash = 0;
        _ebbProgress = 0;
        _ebbMistAlpha = 0;
        _isPlaying = false;
        _inEbbHandoff = false;
        _lastMainCenterX = 0;
        InvalidateVisual();
    }

    /// <summary>推进 6 频段音律物理与渲染状态（每帧调用，严格零堆分配）。</summary>
    internal void StepAndUpdate(
        double dt,
        ReadOnlySpan<float> spectrum6,
        double pillWidth,
        double pillHeight,
        double lightAmount,
        IslandWindow.ArtistIntroKind artistKind,
        Color? accentColor,
        double progressLinear,
        double introAlpha,
        double impactFlash,
        double ebbProgress,
        double ebbMistAlpha,
        bool isPlaying,
        bool inEbbHandoff)
    {
        if (MotionPreferences.IsReducedMotion)
        {
            if (HasVisibleContent || _hasActiveSparks || Math.Abs(_surgeOffset) > 0.001)
                Reset();
            return;
        }

        var safeDt = double.IsFinite(dt) ? Math.Clamp(dt, 0.0, 0.05) : 0.0;
        var validW = double.IsFinite(pillWidth) && pillWidth > 40.0 ? pillWidth : 320.0;
        var validH = double.IsFinite(pillHeight) && pillHeight > 20.0 ? pillHeight : 40.0;
        var clampedLight = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;
        var clampedProg = double.IsFinite(progressLinear) ? Math.Clamp(progressLinear, 0.0, 1.0) : 0.0;
        var clampedIntro = double.IsFinite(introAlpha) ? Math.Clamp(introAlpha, 0.0, 1.0) : 0.0;
        var clampedImpact = double.IsFinite(impactFlash) ? Math.Clamp(impactFlash, 0.0, 1.0) : 0.0;
        var clampedEbbP = double.IsFinite(ebbProgress) ? Math.Clamp(ebbProgress, 0.0, 1.0) : 0.0;
        var clampedEbbA = double.IsFinite(ebbMistAlpha) ? Math.Clamp(ebbMistAlpha, 0.0, 1.0) : 0.0;

        _pillWidth = validW;
        _pillHeight = validH;
        _lightAmount = clampedLight;
        _artistKind = artistKind;
        _accent = accentColor;
        _progressLinear = clampedProg;
        _introAlpha = clampedIntro;
        _impactFlash = clampedImpact;
        _ebbProgress = clampedEbbP;
        _ebbMistAlpha = clampedEbbA;
        _isPlaying = isPlaying;
        _inEbbHandoff = inEbbHandoff;

        // 1. 6 频段快起柔落平滑（与 Shima AudioPulse 保持同一手感）
        if (safeDt > 0.0)
        {
            var atk = 1.0 - Math.Exp(-safeDt * 24.0);
            var rel = 1.0 - Math.Exp(-safeDt * 6.8);
            var hasSpec = isPlaying && spectrum6.Length >= AudioPulse.BandCount;
            for (var i = 0; i < AudioPulse.BandCount; i++)
            {
                var raw = hasSpec && float.IsFinite(spectrum6[i]) ? Math.Clamp(spectrum6[i], 0.0f, 1.0f) : 0.0f;
                var cur = _bands[i];
                var next = cur + ((raw - cur) * (raw > cur ? atk : rel));
                _bands[i] = next < 0.0005 ? 0.0f : (float)next;
            }

            var bass = (_bands[0] * 0.62) + (_bands[1] * 0.38);
            var mid = (_bands[2] * 0.50) + (_bands[3] * 0.50);
            var high = (_bands[4] * 0.52) + (_bands[5] * 0.48);
            var totalEnergy = (bass * 0.38) + (mid * 0.36) + (high * 0.26);

            _bass = bass;
            _mid = mid;
            _high = high;
            _totalEnergy = totalEnergy;

            var avgK = 1.0 - Math.Exp(-safeDt * 2.4);
            _bassAvg += (bass - _bassAvg) * avgK;
            _midAvg += (mid - _midAvg) * avgK;
            _highAvg += (high - _highAvg) * avgK;

            var bassTransient = Math.Max(0.0, bass - (_bassAvg * 0.90));
            var midTransient = Math.Max(0.0, mid - (_midAvg * 0.90));
            var highTransient = Math.Max(0.0, high - (_highAvg * 0.88));

            if (isPlaying || inEbbHandoff)
            {
                _wallAge += safeDt;
                _flowPhase += safeDt * (1.25 + (totalEnergy * 3.6));
                _causticTravel += safeDt * (0.28 + (mid * 0.85) + (bass * 0.45));
            }

            // 二阶阻尼弹簧潮涌前探（鼓点顺势推进，暂停/静默自然归零）
            var targetSurge = isPlaying && !inEbbHandoff
                ? (bassTransient * 12.5) + (Math.Max(0.0, bass - 0.18) * 3.8)
                : 0.0;
            var accel = ((targetSurge - _surgeOffset) * 78.0) - (_surgeVel * 13.5);
            _surgeVel += accel * safeDt;
            _surgeOffset = Math.Clamp(_surgeOffset + (_surgeVel * safeDt), -3.5, 13.5);
            if (!isPlaying && Math.Abs(_surgeOffset) < 0.05 && Math.Abs(_surgeVel) < 0.15)
            {
                _surgeOffset = 0.0;
                _surgeVel = 0.0;
            }

            var targetVeil = 4.2 + (mid * 9.5) + (midTransient * 7.0);
            _veilSpread += (targetVeil - _veilSpread) * (1.0 - Math.Exp(-safeDt * 9.0));
            _causticEnergy += ((0.24 + (mid * 0.72) + (bass * 0.26)) - _causticEnergy) * (1.0 - Math.Exp(-safeDt * 7.5));

            // 瞬态浪尖星沫发射（24 槽固定环，零 GC）
            _sparkCooldown = Math.Max(0.0, _sparkCooldown - safeDt);
            var onsetDrive = (highTransient * 1.35) + (midTransient * 0.65) + (bassTransient * 0.55);
            if (isPlaying && clampedIntro > 0.08 && !inEbbHandoff && onsetDrive > 0.055 && _sparkCooldown <= 0.0)
            {
                var count = onsetDrive > 0.125 ? 3 : (onsetDrive > 0.08 ? 2 : 1);
                for (var c = 0; c < count; c++)
                {
                    ref var sp = ref _sparks[_sparkCursor];
                    _sparkCursor = (_sparkCursor + 1) % SparkPoolSize;
                    var seed = (_sparkCursor * 13.7) + (_wallAge * 19.3);
                    var ahead = c == 0 && highTransient > 0.08 ? 1.0 : -1.0;
                    sp.Active = true;
                    sp.YNorm = Math.Clamp(0.14 + (Hash01(seed) * 0.72), 0.10, 0.90);
                    sp.XOff = 0.0;
                    sp.YOff = 0.0;
                    sp.Vx = ahead * (10.0 + (onsetDrive * 34.0) + (Hash01(seed + 2.0) * 14.0));
                    sp.Vy = (Hash01(seed + 5.0) - 0.56) * (14.0 + (high * 18.0));
                    sp.Age = 0.0;
                    sp.Life = 0.65 + (Hash01(seed + 9.0) * 0.75);
                    sp.Size = 1.0 + Math.Clamp(onsetDrive * 1.8, 0.0, 1.2) + (Hash01(seed + 11.0) * 0.75);
                    sp.IsStar = high > 0.25 || Hash01(seed + 13.0) < 0.65;
                    sp.ColorPick = Hash01(seed + 17.0);
                }
                _sparkCooldown = 0.055;
            }

            var drag = Math.Exp(-safeDt * 2.2);
            var anySpark = false;
            for (var i = 0; i < SparkPoolSize; i++)
            {
                ref var sp = ref _sparks[i];
                if (!sp.Active) continue;
                sp.Age += safeDt;
                if (sp.Age >= sp.Life)
                {
                    sp.Active = false;
                    continue;
                }
                sp.Vx *= drag;
                sp.XOff += sp.Vx * safeDt;
                sp.YOff += sp.Vy * safeDt;
                anySpark = true;
            }
            _hasActiveSparks = anySpark;
        }

        // 实时预估主浪中腹横坐标，供歌名掠光画刷同帧对齐
        var env = Math.Sin(clampedProg * Math.PI);
        var surgePx = _surgeOffset * (0.25 + (0.75 * env));
        _lastMainCenterX = Math.Clamp(Lerp(6.0, validW + 2.0, clampedProg) + surgePx, 4.0, validW + 6.0);

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!HasVisibleContent) return;

        var hostW = ActualWidth > 1.0 ? ActualWidth : _pillWidth;
        var hostH = ActualHeight > 1.0 ? ActualHeight : _pillHeight;
        var pw = _pillWidth;
        var ph = _pillHeight;
        var px = (hostW - pw) * 0.5;
        var py = (hostH - ph) * 0.5;

        var pal = ResolvePalette(_artistKind, _accent, _lightAmount);
        var isLight = _lightAmount > 0.5;
        var alpha = _introAlpha;

        if (alpha > SettleEpsilon)
        {
            var env = Math.Sin(_progressLinear * Math.PI);
            var surgePx = _surgeOffset * (0.25 + (0.75 * env));
            var baseX = Math.Clamp(Lerp(px + 6.0, px + pw + 2.0, _progressLinear) + surgePx, px + 4.0, px + pw + 6.0);
            var veilAdvance = _veilSpread * (0.25 + (0.75 * env));
            var energyLift = 0.35 + (_totalEnergy * 1.15);
            var ampScale = 8.2 * energyLift * (0.35 + (0.65 * env));
            var tiltPx = 13.0 + (_mid * 7.5);
            const double meniscusPx = 3.4;

            FillWavePoints(_leadPts, px, py, pw, ph, baseX + veilAdvance, _flowPhase * 1.12, ampScale * 1.16, meniscusPx * 1.22, tiltPx * 1.12, 0.9);
            FillWavePoints(_mainPts, px, py, pw, ph, baseX, _flowPhase, ampScale, meniscusPx, tiltPx, 0.0);
            FillWavePoints(_trailPts, px, py, pw, ph, baseX - (veilAdvance * 0.85), _flowPhase * 0.88, ampScale * 0.90, meniscusPx * 0.82, tiltPx * 0.82, -1.1);

            _lastMainCenterX = _mainPts[WaveSteps / 2].X - px;

            var leftEdge = px - 2.0;
            var topEdge = py - 1.0;
            var botEdge = py + ph + 1.0;
            _leadPoly.Update(leftEdge, topEdge, botEdge, _leadPts);
            _mainPoly.Update(leftEdge, topEdge, botEdge, _mainPts);
            _trailPoly.Update(leftEdge, topEdge, botEdge, _trailPts);
            _leadCurve.Update(_leadPts);
            _mainCurve.Update(_mainPts);
            _mainCoreCurve.Update(_mainPts, dx: -1.0);
            _trailCurve.Update(_trailPts);

            // 1. 浅潮先驱浪（半透明前行水雾 + 细微前缘浪线）
            _leadVeilBrush.StartPoint = new Point(baseX - 28.0, py);
            _leadVeilBrush.EndPoint = new Point(baseX + 26.0, py);
            SetStop(_leadVeilBrush, 0, pal.Accent, 0.0, 0.0);
            SetStop(_leadVeilBrush, 1, pal.Accent, Lerp(0.15, 0.11, _lightAmount) * alpha, 0.55);
            SetStop(_leadVeilBrush, 2, pal.Gold, Lerp(0.21, 0.14, _lightAmount) * alpha, 0.88);
            SetStop(_leadVeilBrush, 3, pal.Foam, Lerp(0.25, 0.18, _lightAmount) * alpha, 1.0);
            dc.DrawGeometry(_leadVeilBrush, null, _leadPoly.Geometry);

            _leadCrestBrush.StartPoint = new Point(baseX, py);
            _leadCrestBrush.EndPoint = new Point(baseX, py + ph);
            SetStop(_leadCrestBrush, 0, pal.Accent, 0.12 * alpha, 0.0);
            SetStop(_leadCrestBrush, 1, isLight ? pal.Accent : pal.Foam, Lerp(0.42, 0.32, _lightAmount) * (0.6 + (0.55 * _mid)) * alpha, 0.50);
            SetStop(_leadCrestBrush, 2, pal.Secondary, 0.14 * alpha, 1.0);
            _leadCrestPen.Thickness = 1.05 + (_mid * 0.45);
            dc.DrawGeometry(null, _leadCrestPen, _leadCurve.Geometry);

            // 2. 主琉璃水体（裁切在主浪曲线内：深浅双色渐变 + 第三重斜向水波 + 水下焦散光网 + 水平水纹）
            dc.PushClip(_mainPoly.Geometry);
            try
            {
                var bodyA = Lerp(0.26, 0.17, _lightAmount) * (0.85 + (0.25 * _totalEnergy)) * alpha;
                _bodyBrush.StartPoint = new Point(px, py);
                _bodyBrush.EndPoint = new Point(Math.Max(px + 20.0, baseX + 12.0), py + (ph * 0.25));
                SetStop(_bodyBrush, 0, pal.Deep, bodyA * 0.68, 0.0);
                SetStop(_bodyBrush, 1, pal.Accent, bodyA * 0.92, 0.45);
                SetStop(_bodyBrush, 2, pal.Secondary, bodyA * 1.05, 0.78);
                SetStop(_bodyBrush, 3, pal.Gold, bodyA * (1.20 + (0.25 * _bass)), 0.94);
                SetStop(_bodyBrush, 4, isLight ? pal.Gold : pal.Foam, bodyA * 1.48, 1.0);
                dc.DrawRectangle(_bodyBrush, null, new Rect(px, py, pw, ph));

                // I-02B 标志性第三重浅池叠浪（内层折射波面与柔光棱）
                _trailWashBrush.StartPoint = new Point(px, py);
                _trailWashBrush.EndPoint = new Point(Math.Max(px + 18.0, baseX), py + ph);
                SetStop(_trailWashBrush, 0, pal.Secondary, Lerp(0.12, 0.08, _lightAmount) * alpha, 0.0);
                SetStop(_trailWashBrush, 1, pal.Accent, Lerp(0.18, 0.13, _lightAmount) * alpha, 1.0);
                dc.DrawGeometry(_trailWashBrush, null, _trailPoly.Geometry);

                _trailCrestBrush.Color = WithAlpha(isLight ? pal.Secondary : pal.Gold, Lerp(0.42, 0.32, _lightAmount) * (0.6 + (0.6 * _mid)) * alpha);
                _trailCrestPen.Thickness = 1.2 + (_mid * 0.5);
                dc.DrawGeometry(null, _trailCrestPen, _trailCurve.Geometry);

                // 水下教堂彩玻焦散光网 + 3 道频段水平水纹细丝
                DrawUnderwaterCaustics(dc, px, py, pw, ph, baseX + 10.0, pal, isLight, alpha);

                // 贴合主浪内侧的柔和光晕带
                _glowBandBrush.Color = WithAlpha(pal.goldOrAccent(isLight), Lerp(0.32, 0.22, _lightAmount) * (0.7 + (0.55 * _bass)) * alpha);
                _glowBandPen.Thickness = 6.8 + (_bass * 3.0);
                dc.DrawGeometry(null, _glowBandPen, _mainCurve.Geometry);
            }
            finally
            {
                dc.Pop();
            }

            // 3. 主水浪锐利棱镜高光脊 + 弯月面上下双星闪
            var crestAlpha = alpha * (1.0 - SmoothStep(0.95, 1.0, _progressLinear));
            if (crestAlpha > 0.01)
            {
                _crestBrush.StartPoint = new Point(baseX, py);
                _crestBrush.EndPoint = new Point(baseX, py + ph);
                if (isLight)
                {
                    SetStop(_crestBrush, 0, pal.RimDark, 0.32 * crestAlpha, 0.0);
                    SetStop(_crestBrush, 1, pal.Accent, 0.88 * crestAlpha, 0.28);
                    SetStop(_crestBrush, 2, pal.Gold, 0.95 * crestAlpha, 0.55);
                    SetStop(_crestBrush, 3, pal.Secondary, 0.82 * crestAlpha, 0.82);
                    SetStop(_crestBrush, 4, pal.RimDark, 0.32 * crestAlpha, 1.0);
                }
                else
                {
                    SetStop(_crestBrush, 0, pal.Accent, 0.38 * crestAlpha, 0.0);
                    SetStop(_crestBrush, 1, pal.Foam, 0.96 * crestAlpha, 0.26);
                    SetStop(_crestBrush, 2, pal.Gold, 0.96 * crestAlpha, 0.54);
                    SetStop(_crestBrush, 3, pal.Foam, 0.90 * crestAlpha, 0.80);
                    SetStop(_crestBrush, 4, pal.Secondary, 0.38 * crestAlpha, 1.0);
                }
                _crestPen.Thickness = 1.9 + (_bass * 0.55);
                dc.DrawGeometry(null, _crestPen, _mainCurve.Geometry);

                _crestCoreBrush.Color = WithAlpha(pal.Foam, Lerp(0.70, 0.78, _lightAmount) * crestAlpha);
                dc.DrawGeometry(null, _crestCorePen, _mainCoreCurve.Geometry);

                var glintR = 2.2 * (0.75 + (0.65 * _high));
                DrawStar(dc, _mainPts[2].X, _mainPts[2].Y + 1.0, glintR, _flowPhase * 0.6, isLight ? pal.Gold : pal.Foam, 0.92 * crestAlpha);
                DrawStar(dc, _mainPts[WaveSteps - 2].X, _mainPts[WaveSteps - 2].Y - 1.0, glintR * 0.88, -_flowPhase * 0.6, isLight ? pal.Accent : pal.Gold, 0.88 * crestAlpha);
            }

            // 4. 高频瞬态崩出的浪尖星沫 + 8 粒浮金微尘
            DrawAudioSparks(dc, px, py, pw, ph, pal, isLight, alpha);

            // 5. 已漫过区域的上下 G3 湿润玻璃亮边
            DrawWetBevelGleam(dc, px, py, pw, ph, _mainPts[0].X, _mainPts[WaveSteps].X, pal, isLight, alpha);
        }

        // 6. 拍岸回澜 + V7-A 首句退潮托字光雾（与 40→54px 弹簧同步舒展）
        if (_impactFlash > SettleEpsilon || _ebbMistAlpha > SettleEpsilon)
        {
            DrawKineticEbbHandoff(dc, px, py, pw, ph, pal, isLight);
        }
    }

    private void FillWavePoints(
        Point[] dest,
        double px,
        double py,
        double pw,
        double ph,
        double baseX,
        double phase,
        double ampScale,
        double meniscusPx,
        double tiltPx,
        double layerShift)
    {
        var c1 = (0.28 + (_bass * 0.85)) * 0.46;
        var c2 = (0.14 + (_mid * 0.62)) * 0.30;
        var c3 = (0.04 + (_high * 0.38)) * 0.16;

        var p1 = (phase * 1.10) + layerShift;
        var p2 = (-phase * 1.65) + (layerShift * 1.7);
        var p3 = (phase * 2.40) + (layerShift * 2.3);
        var cosP1 = Math.Cos(p1);
        var sinP1 = Math.Sin(p1);
        var cosP2 = Math.Cos(p2);
        var sinP2 = Math.Sin(p2);
        var cosP3 = Math.Cos(p3);
        var sinP3 = Math.Sin(p3);

        var minX = px - 6.0;
        var maxX = px + pw + 10.0;

        for (var i = 0; i < WavePointCount; i++)
        {
            var localBand = _bands[BandIdx0[i]] + ((_bands[BandIdx1[i]] - _bands[BandIdx0[i]]) * BandFrac[i]);
            var w1 = ((Sin1[i] * cosP1) + (Cos1[i] * sinP1)) * c1;
            var w2 = ((Sin2[i] * cosP2) + (Cos2[i] * sinP2)) * c2;
            var w3 = ((Sin3[i] * cosP3) + (Cos3[i] * sinP3)) * c3;
            var bulge = (localBand - 0.30) * 0.232 * SinPi[i];

            var x = Math.Clamp(
                baseX + (meniscusPx * WallMeniscus[i]) + (SlantFactor[i] * tiltPx) + ((w1 + w2 + w3 + bulge) * ampScale),
                minX,
                maxX);
            dest[i] = new Point(x, py + (YNorm[i] * ph));
        }
    }

    private void DrawUnderwaterCaustics(
        DrawingContext dc,
        double px,
        double py,
        double pw,
        double ph,
        double maxFrontX,
        LiquidPalette pal,
        bool isLight,
        double alpha)
    {
        var span = Math.Max(40.0, maxFrontX - px + 36.0);
        var bodyRect = new Rect(px, py, pw, ph);

        // 3 道随中低频游走的教堂彩玻焦散光带与光斑
        for (var i = 0; i < 3; i++)
        {
            var off = i * 0.3333;
            var u = ((_causticTravel * 0.32) + off) % 1.0;
            var env = SmoothStep(0.0, 0.22, u) * (1.0 - SmoothStep(0.78, 1.0, u));
            if (env <= 0.01) continue;

            var dir = i == 2 ? -1.0 : 1.0;
            var posU = dir > 0 ? u : (1.0 - u);
            var cx = px - 18.0 + (posU * span);
            var yF = i == 0 ? 0.34 : (i == 1 ? 0.66 : 0.48);
            var cy = py + (ph * yF);
            var baseW = i == 0 ? 54.0 : (i == 1 ? 46.0 : 58.0);
            var tilt = i == 0 ? 14.0 : (i == 1 ? -8.0 : 18.0);
            var bv = i == 0 ? _bands[2] : (i == 1 ? _bands[1] : _bands[3]);
            var rw = baseW * (0.85 + (0.32 * bv));
            var col = i == 0 ? pal.Gold : (i == 1 ? pal.Accent : pal.Secondary);
            var peakA = Lerp(0.20, 0.16, _lightAmount) * env * _causticEnergy * (0.55 + (0.95 * bv)) * alpha;

            var cg = _causticBrushes[i];
            cg.StartPoint = new Point(cx - rw + tilt, py);
            cg.EndPoint = new Point(cx + rw - tilt, py + ph);
            SetStop(cg, 0, col, 0.0, 0.0);
            SetStop(cg, 1, col, peakA * 0.85, 0.45);
            SetStop(cg, 2, isLight ? col : pal.Foam, peakA * 1.15, 0.56);
            SetStop(cg, 3, col, 0.0, 1.0);
            dc.DrawRectangle(cg, null, bodyRect);

            var orb = _causticOrbs[i];
            var orbR = rw * 0.65;
            orb.Center = new Point(cx, cy);
            orb.GradientOrigin = new Point(cx, cy);
            orb.RadiusX = orbR;
            orb.RadiusY = orbR * 0.72;
            SetStop(orb, 0, isLight ? pal.Gold : pal.Foam, peakA * 0.92, 0.0);
            SetStop(orb, 1, col, peakA * 0.34, 0.55);
            SetStop(orb, 2, col, 0.0, 1.0);
            dc.DrawRectangle(orb, null, bodyRect);
        }

        // 3 根按高/中/低频独立起伏的水平水纹细丝
        for (var ti = 0; ti < 3; ti++)
        {
            var tb = ti == 0 ? _high : (ti == 1 ? _mid : _bass);
            var y0 = py + (ph * (ti == 0 ? 0.25 : (ti == 1 ? 0.52 : 0.77)));
            var amp = 0.7 + (tb * 3.0);
            var col = ti == 0 ? pal.Accent : (ti == 1 ? pal.Gold : pal.Secondary);
            var phT = _flowPhase * (ti == 0 ? 1.5 : (ti == 1 ? -1.1 : 0.9));
            var cosPh = Math.Cos(phT);
            var sinPh = Math.Sin(phT);
            var cArr = ti == 0 ? ThreadCos0 : (ti == 1 ? ThreadCos1 : ThreadCos2);
            var sArr = ti == 0 ? ThreadSin0 : (ti == 1 ? ThreadSin1 : ThreadSin2);

            for (var s = 0; s < ThreadPointCount; s++)
            {
                var x = Lerp(px + 8.0, maxFrontX, ThreadU[s]);
                var waveY = ((sArr[s] * cosPh) + (cArr[s] * sinPh)) * amp;
                _threadPts[s] = new Point(x, y0 + waveY);
            }

            _threadCurves[ti].Update(_threadPts);
            var tg = _threadBrushes[ti];
            tg.StartPoint = new Point(px, y0);
            tg.EndPoint = new Point(Math.Max(px + 12.0, maxFrontX), y0);
            SetStop(tg, 0, col, 0.0, 0.0);
            SetStop(tg, 1, col, Lerp(0.14, 0.12, _lightAmount) * (0.4 + (0.9 * tb)) * alpha, 0.35);
            SetStop(tg, 2, isLight ? pal.Gold : pal.Foam, Lerp(0.28, 0.20, _lightAmount) * (0.4 + (0.9 * tb)) * alpha, 0.86);
            SetStop(tg, 3, pal.Foam, 0.0, 1.0);
            _threadPens[ti].Thickness = 0.8 + (tb * 0.45);
            dc.DrawGeometry(null, _threadPens[ti], _threadCurves[ti].Geometry);
        }
    }

    private void DrawAudioSparks(
        DrawingContext dc,
        double px,
        double py,
        double pw,
        double ph,
        LiquidPalette pal,
        bool isLight,
        double alpha)
    {
        for (var i = 0; i < SparkPoolSize; i++)
        {
            ref readonly var sp = ref _sparks[i];
            if (!sp.Active) continue;
            var u = sp.Age / sp.Life;
            var env = SmoothStep(0.0, 0.14, u) * (1.0 - SmoothStep(0.45, 1.0, u));
            if (env <= 0.01) continue;

            var idx = Math.Clamp((int)Math.Round(sp.YNorm * WaveSteps), 0, WaveSteps);
            var anchor = _mainPts[idx];
            var mx = anchor.X + (sp.XOff * 1.12);
            var my = anchor.Y + sp.YOff;
            if (mx < px + 4.0 || mx > px + pw - 3.0 || my < py + 2.0 || my > py + ph - 2.0) continue;

            var col = sp.ColorPick < 0.45
                ? pal.Gold
                : (sp.ColorPick < 0.80 ? (isLight ? pal.Accent : pal.Foam) : pal.Accent);
            var ma = env * Lerp(0.92, 0.78, _lightAmount) * alpha;
            var r = sp.Size * 1.12 * (1.0 - (0.3 * u));
            if (sp.IsStar)
            {
                DrawStar(dc, mx, my, r * 1.18, (_flowPhase * 0.8) + i, col, ma);
            }
            else
            {
                _sparkBrush.Color = WithAlpha(col, ma);
                dc.DrawEllipse(_sparkBrush, null, new Point(mx, my), r * 0.55, r * 0.55);
            }
        }

        // 8 粒随高频呼吸的水下上浮微尘
        var highGlow = 0.35 + (0.65 * _high);
        var midCrestX = _mainPts[WaveSteps / 2].X;
        for (var i = 0; i < 8; i++)
        {
            var mx = px + 14.0 + ((0.08 + ((i / 7.8) * 0.82)) * (pw - 26.0));
            if (mx > midCrestX - 6.0) continue;
            var u = ((_causticTravel * 0.42) + (i * 0.19)) % 1.0;
            var my = py + ph - 4.0 - (u * (ph - 8.0));
            var ma = Math.Sin(u * Math.PI) * highGlow * Lerp(0.62, 0.44, _lightAmount) * alpha;
            if (ma <= 0.01) continue;
            var col = (i & 1) == 0 ? pal.Gold : (isLight ? pal.Accent : pal.Foam);
            _sparkBrush.Color = WithAlpha(col, ma);
            var r = 0.9 + ((i & 1) * 0.45);
            dc.DrawEllipse(_sparkBrush, null, new Point(mx, my), r, r);
        }
    }

    private void DrawWetBevelGleam(
        DrawingContext dc,
        double px,
        double py,
        double pw,
        double ph,
        double topX,
        double botX,
        LiquidPalette pal,
        bool isLight,
        double alpha)
    {
        var thickness = 1.2 + (_high * 0.35);
        DrawOneRim(_rimTopBrush, _rimTopPen, px + 16.0, Math.Min(px + pw - 16.0, topX), py + 1.0, thickness, pal, isLight, alpha, dc);
        DrawOneRim(_rimBotBrush, _rimBotPen, px + 16.0, Math.Min(px + pw - 16.0, botX), py + ph - 1.0, thickness, pal, isLight, alpha, dc);
    }

    private void DrawOneRim(
        LinearGradientBrush brush,
        Pen pen,
        double x0,
        double x1,
        double y,
        double thickness,
        LiquidPalette pal,
        bool isLight,
        double alpha,
        DrawingContext dc)
    {
        if (x1 <= x0 + 2.0) return;
        brush.StartPoint = new Point(x0 - 2.0, y);
        brush.EndPoint = new Point(x1, y);
        SetStop(brush, 0, pal.Accent, 0.12 * alpha, 0.0);
        SetStop(brush, 1, pal.Gold, Lerp(0.58, 0.48, _lightAmount) * alpha, 0.74);
        SetStop(brush, 2, isLight ? pal.Accent : pal.Foam, Lerp(0.92, 0.82, _lightAmount) * alpha, 1.0);
        pen.Thickness = thickness;
        dc.DrawLine(pen, new Point(x0, y), new Point(x1, y));
    }

    private void DrawKineticEbbHandoff(
        DrawingContext dc,
        double px,
        double py,
        double pw,
        double ph,
        LiquidPalette pal,
        bool isLight)
    {
        var bodyRect = new Rect(px, py, pw, ph);

        // A. 拍岸回澜：波峰抵右壁瞬间柔和扩散的回澜光环
        if (_impactFlash > 0.01)
        {
            var boost = 0.82 + (0.42 * _bass);
            var impR = 26.0 + ((1.0 - _impactFlash) * 68.0);
            var cx = px + pw - 8.0;
            var cy = py + (ph * 0.5);
            _impactOrbBrush.Center = new Point(cx, cy);
            _impactOrbBrush.GradientOrigin = new Point(cx, cy);
            _impactOrbBrush.RadiusX = impR;
            _impactOrbBrush.RadiusY = impR * 0.72;
            SetStop(_impactOrbBrush, 0, pal.Accent, 0.0, 0.0);
            SetStop(_impactOrbBrush, 1, pal.Gold, Lerp(0.32, 0.22, _lightAmount) * _impactFlash * boost, 0.55);
            SetStop(_impactOrbBrush, 2, isLight ? pal.Accent : pal.Foam, Lerp(0.42, 0.26, _lightAmount) * _impactFlash * boost, 0.84);
            SetStop(_impactOrbBrush, 3, pal.Foam, 0.0, 1.0);
            dc.DrawRectangle(_impactOrbBrush, null, bodyRect);
        }

        // B. 退潮托字：首句 V7-A 飞字期右→左柔和退潮光雾 + 水平焦散丝带 + 余烬星芒
        if (_ebbMistAlpha > 0.008)
        {
            var ebbX = Lerp(px + pw - 10.0, px + 14.0, _ebbProgress);
            var ebbEnv = Math.Sin(Math.Clamp(_ebbProgress, 0.0, 1.0) * Math.PI);
            var ea = _ebbMistAlpha * (0.35 + (0.65 * ebbEnv));

            FillWavePoints(_ebbPts, px, py, pw, ph, ebbX, _flowPhase * 1.15, 4.2 + (_mid * 3.5), -4.2, -11.0, 1.9);
            _ebbCurve.Update(_ebbPts);

            const double bandW = 54.0;
            _ebbBandBrush.StartPoint = new Point(ebbX - bandW, py);
            _ebbBandBrush.EndPoint = new Point(ebbX + (bandW * 0.65), py);
            SetStop(_ebbBandBrush, 0, pal.Accent, 0.0, 0.0);
            SetStop(_ebbBandBrush, 1, pal.Secondary, Lerp(0.13, 0.09, _lightAmount) * ea, 0.45);
            SetStop(_ebbBandBrush, 2, pal.Gold, Lerp(0.20, 0.14, _lightAmount) * ea, 0.70);
            SetStop(_ebbBandBrush, 3, pal.Foam, 0.0, 1.0);
            dc.DrawRectangle(_ebbBandBrush, null, bodyRect);

            _ebbCrestBrush.Color = WithAlpha(isLight ? pal.Gold : pal.Foam, Lerp(0.44, 0.34, _lightAmount) * ea);
            dc.DrawGeometry(null, _ebbCrestPen, _ebbCurve.Geometry);

            // 5 颗伴随退潮逸散的余烬四芒星，呼应 V7-A 弧顶翻面星闪
            for (var i = 0; i < 5; i++)
            {
                var idx = Math.Clamp((int)Math.Round((0.14 + ((i / 4.0) * 0.72)) * WaveSteps), 0, WaveSteps);
                var pt = _ebbPts[idx];
                var dx = (Hash01((i * 17.3) + 2.0) - 0.3) * 28.0 * _ebbProgress;
                var dy = (Hash01((i * 9.1) + 5.0) - 0.5) * 14.0 * _ebbProgress;
                var sr = (1.6 + (Hash01(i * 5.7) * 2.0)) * ebbEnv;
                DrawStar(dc, pt.X + dx, pt.Y + dy, sr, _flowPhase + i, (i & 1) == 0 ? pal.KineticStar : pal.Gold, 0.85 * ea);
            }

            // 水平教堂焦散丝带：柔和衔接 40px → 54px 双语胶囊展开
            var cy = py + (ph * 0.5);
            _ebbHorizonBrush.StartPoint = new Point(px + 20.0, cy);
            _ebbHorizonBrush.EndPoint = new Point(px + pw - 20.0, cy);
            SetStop(_ebbHorizonBrush, 0, pal.Accent, 0.0, 0.0);
            SetStop(_ebbHorizonBrush, 1, pal.Gold, Lerp(0.16, 0.10, _lightAmount) * ea, 0.35);
            SetStop(_ebbHorizonBrush, 2, pal.Accent, Lerp(0.14, 0.09, _lightAmount) * ea, 0.65);
            SetStop(_ebbHorizonBrush, 3, pal.Secondary, 0.0, 1.0);
            dc.DrawRectangle(_ebbHorizonBrush, null, new Rect(px + 20.0, cy - 1.2, Math.Max(0.0, pw - 40.0), 2.4));

            // 退潮期渐收的上下湿润亮边
            var rimEnd = Lerp(px + pw - 16.0, px + 16.0, _ebbProgress);
            DrawWetBevelGleam(dc, px, py, pw, ph, rimEnd, rimEnd, pal, isLight, ea * 0.55);
        }
    }

    private void DrawStar(DrawingContext dc, double cx, double cy, double radius, double rotRad, Color color, double alpha)
    {
        if (radius <= 0.3 || alpha <= 0.008) return;
        var cos = Math.Cos(rotRad) * radius;
        var sin = Math.Sin(rotRad) * radius;
        _starTransform.Matrix = new Matrix(cos, sin, -sin, cos, cx, cy);
        _sparkBrush.Color = WithAlpha(color, alpha);
        dc.PushTransform(_starTransform);
        dc.DrawGeometry(_sparkBrush, null, UnitStar);
        dc.Pop();
    }

    private static LinearGradientBrush CreateLinearBrush(int stopCount, bool absolute)
    {
        var b = new LinearGradientBrush
        {
            MappingMode = absolute ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox,
            SpreadMethod = GradientSpreadMethod.Pad,
        };
        for (var i = 0; i < stopCount; i++)
            b.GradientStops.Add(new GradientStop(Colors.Transparent, i / (double)Math.Max(1, stopCount - 1)));
        return b;
    }

    private static RadialGradientBrush CreateRadialBrush(int stopCount)
    {
        var b = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            SpreadMethod = GradientSpreadMethod.Pad,
        };
        for (var i = 0; i < stopCount; i++)
            b.GradientStops.Add(new GradientStop(Colors.Transparent, i / (double)Math.Max(1, stopCount - 1)));
        return b;
    }

    private static Pen CreateRoundPen(Brush brush, double thickness) => new(brush, thickness)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round,
    };

    private static void SetStop(GradientBrush brush, int index, Color color, double alpha, double offset)
    {
        var stop = brush.GradientStops[index];
        stop.Color = WithAlpha(color, alpha);
        stop.Offset = offset;
    }

    private static Color WithAlpha(Color color, double alpha)
    {
        var a = (byte)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
        return Color.FromArgb(a, color.R, color.G, color.B);
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * k)),
            (byte)Math.Round(a.G + ((b.G - a.G) * k)),
            (byte)Math.Round(a.B + ((b.B - a.B) * k)));
    }

    private static Color ScaleRgb(Color c, double scale) => Color.FromRgb(
        (byte)Math.Clamp((int)Math.Round(c.R * scale), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.G * scale), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.B * scale), 0, 255));

    private static double RelativeLuminance(Color c)
        => ((0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B)) / 255.0;

    private static Color ShiftHue(Color c, double deltaDeg, double minSat, double minVal)
    {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        double h = 0.0;
        if (delta > 1e-5)
        {
            if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
            else h = 60.0 * (((r - g) / delta) + 4.0);
            if (h < 0.0) h += 360.0;
        }
        var s = max > 1e-5 ? delta / max : 0.0;
        var v = max;

        h = (h + deltaDeg + 360.0) % 360.0;
        s = Math.Clamp(Math.Max(s, minSat), 0.0, 0.92);
        v = Math.Clamp(Math.Max(v, minVal), 0.0, 0.98);

        var cVal = v * s;
        var xVal = cVal * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        var mVal = v - cVal;
        var (rr, gg, bb) = h switch
        {
            < 60.0 => (cVal, xVal, 0.0),
            < 120.0 => (xVal, cVal, 0.0),
            < 180.0 => (0.0, cVal, xVal),
            < 240.0 => (0.0, xVal, cVal),
            < 300.0 => (xVal, 0.0, cVal),
            _ => (cVal, 0.0, xVal),
        };
        return Color.FromRgb(
            (byte)Math.Clamp((int)Math.Round((rr + mVal) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((gg + mVal) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((bb + mVal) * 255.0), 0, 255));
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);
    private static double InvLerp(double a, double b, double v) => b == a ? 0.0 : Math.Clamp((v - a) / (b - a), 0.0, 1.0);
    private static double SmoothStep(double a, double b, double x)
    {
        var t = InvLerp(a, b, x);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double Hash01(double n)
    {
        var x = Math.Sin((n * 127.1) + 311.7) * 43758.5453123;
        return x - Math.Floor(x);
    }

    private static Geometry FreezeGeometry(Geometry g)
    {
        g.Freeze();
        return g;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}

internal static class IntroLiquidPaletteExtensions
{
    internal static Color goldOrAccent(this IntroLiquidTideView.LiquidPalette pal, bool isLight)
        => isLight ? pal.Accent : pal.Gold;
}
