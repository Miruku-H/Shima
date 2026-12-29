using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>Phase is measured in 30° intervals. Each ray finishes as the dial reaches its tip.</summary>
internal readonly struct RoseTiming(double progress)
{
    internal const int Count = 12;
    private double Phase => progress * Count;
    internal int Completed => (int)(Phase + 1e-10);
    // Reflect 36 frequency bands over 72 marks. Only the inboard endpoint moves.
    // Unified across all 6 Rose Window variants to match Cathedral's vivid inward pulse.
    internal static double Extension(ReadOnlySpan<float> bands, int tick)
    {
        if (bands.Length != RoseSpectrum.Count) return 0;
        if ((uint)tick >= RoseDialTicks.TickCount) tick = ((tick % RoseDialTicks.TickCount) + RoseDialTicks.TickCount) % RoseDialTicks.TickCount;
        int i = tick < 36 ? tick : 71 - tick;
        double v = .75 * bands[i] + .125 * (bands[Math.Max(0, i - 1)] + bands[Math.Min(35, i + 1)]);
        double length = tick % 6 == 0 ? 3.4 : 5.5;
        return double.IsFinite(v) ? length * Math.Clamp(v, 0, 1) : 0;
    }

    internal int Ticks => (int)(progress * 72 + 1e-10);
    // Use the song clock so pausing and seeking preserve the exact intermediate frame.
    // A bead starts at contact. Each wing pair finishes at its original one-fifth mark.
    private const double FadeSpan = .32; // fraction of a 30° interval
    internal double SideBeadLight(int index) => Fade(Phase - (index + .5));
    internal double WingLight(int index) => Fade(Phase - Count * (index + 1) / 5d + FadeSpan);

    private static double Fade(double phase)
    {
        var t = Math.Clamp(phase / FadeSpan, 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Artwork index 0 is at twelve o'clock. It closes the circle, so the
    // first interval grows index 1 from the centre, and the last grows 0.
    internal double Main(int index) => Math.Clamp(Phase - (index == 0 ? Count : index) + 1, 0, 1);

    // Between two main rays is a smaller jewel, half a step earlier.
    internal double Accent(int index) => Math.Clamp((Phase - index) * 2, 0, 1);
}

/// <summary>
/// 六款玫瑰窗共用的 72 道表盘刻度渲染器：
/// - 统一 0..71 索引、外端固定 r=44、主/次基线内端 40/43、0.78 亮金画笔与统一向内律动行程；
/// - 预计算 72 组单位向量与静态累积几何，律动帧合批为单次 StreamGeometry 绘制，杜绝逐线重绘与三角函数开销。
/// </summary>
internal static class RoseDialTicks
{
    internal const int TickCount = 72;
    internal const double OuterRadius = 44.0;
    internal const double MajorInnerRadius = 40.0;
    internal const double MinorInnerRadius = 43.0;

    internal static readonly Pen LitPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xF2, 0xCB))), 0.78));
    internal static readonly Pen DimPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x96, 0x74, 0x50))), 0.52));

    private static readonly (double Sin, double NegCos)[] UnitDirs = BuildUnitDirs();
    private static readonly Point[] OuterPoints = BuildPoints(OuterRadius);
    private static readonly Point[] BaseInnerPoints = BuildBaseInnerPoints();
    private static readonly Geometry AllDimGeometry = BuildStaticGeometry(TickCount);
    private static readonly Geometry[] StaticLitGeometries = BuildStaticLitGeometries();

    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }

    private static (double Sin, double NegCos)[] BuildUnitDirs()
    {
        var dirs = new (double, double)[TickCount];
        for (var i = 0; i < TickCount; i++)
        {
            var a = i * Math.Tau / TickCount;
            dirs[i] = (Math.Sin(a), -Math.Cos(a));
        }
        return dirs;
    }

    private static Point[] BuildPoints(double radius)
    {
        var pts = new Point[TickCount];
        for (var i = 0; i < TickCount; i++)
        {
            var (s, nc) = UnitDirs[i];
            pts[i] = new Point(radius * s, radius * nc);
        }
        return pts;
    }

    private static Point[] BuildBaseInnerPoints()
    {
        var pts = new Point[TickCount];
        for (var i = 0; i < TickCount; i++)
        {
            var r = i % 6 == 0 ? MajorInnerRadius : MinorInnerRadius;
            var (s, nc) = UnitDirs[i];
            pts[i] = new Point(r * s, r * nc);
        }
        return pts;
    }

    private static Geometry BuildStaticGeometry(int count)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < count; i++)
            {
                ctx.BeginFigure(OuterPoints[i], isFilled: false, isClosed: false);
                ctx.LineTo(BaseInnerPoints[i], isStroked: true, isSmoothJoin: false);
            }
        }
        return Freeze(geo);
    }

    private static Geometry[] BuildStaticLitGeometries()
    {
        var arr = new Geometry[TickCount + 1];
        arr[0] = Freeze(new StreamGeometry());
        for (var i = 1; i <= TickCount; i++)
            arr[i] = BuildStaticGeometry(i);
        return arr;
    }

    internal static int LitTickCount(double progress)
        => progress <= 0 ? 0 : Math.Min(TickCount, (int)Math.Ceiling(progress * TickCount - 1e-10));

    internal static void DrawDimTicks(DrawingContext dc, Pen? pen = null)
        => dc.DrawGeometry(null, pen ?? DimPen, AllDimGeometry);

    internal static void DrawLitTicks(DrawingContext dc, double progress, ReadOnlySpan<float> bands)
    {
        var litCount = LitTickCount(progress);
        if (litCount <= 0) return;

        var hasActiveBands = false;
        if (bands.Length == RoseSpectrum.Count)
        {
            for (var b = 0; b < bands.Length; b++)
            {
                if (bands[b] > 0f && float.IsFinite(bands[b]))
                {
                    hasActiveBands = true;
                    break;
                }
            }
        }

        if (!hasActiveBands)
        {
            dc.DrawGeometry(null, LitPen, StaticLitGeometries[litCount]);
            return;
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < litCount; i++)
            {
                var ext = RoseTiming.Extension(bands, i);
                ctx.BeginFigure(OuterPoints[i], isFilled: false, isClosed: false);
                if (ext < 0.005)
                {
                    ctx.LineTo(BaseInnerPoints[i], isStroked: true, isSmoothJoin: false);
                }
                else
                {
                    var inner = (i % 6 == 0 ? MajorInnerRadius : MinorInnerRadius) - ext;
                    var (s, nc) = UnitDirs[i];
                    ctx.LineTo(new Point(inner * s, inner * nc), isStroked: true, isSmoothJoin: false);
                }
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, LitPen, geo);
    }
}

internal interface IRoseDesign
{
    RoseExitPalette ExitPalette { get; }
    Brush WingBrush(bool light);
    void DrawBody(DrawingContext dc, double progress, double exitBoost);
    void Draw(DrawingContext dc, double progress, double exitBoost, ReadOnlySpan<float> bands = default);
}

/// <summary>
/// 在第一次抽到一款时创建并冻结窗框、刻度、十二片玻璃及花心。
/// 每帧只更新当前窗格、进度和中央的月相 / 日轮 / 花瓣。
/// </summary>
internal sealed partial class RoseGlass : IRoseDesign
{
    private static readonly Lazy<IRoseDesign>[] Designs =
    [
        new(() => new RoseGlass(RoseVariant.Vesper, 0xffc67d, 0x21122a, 0xff476d, 0xff9260, 0x956fff, 0x60ccff)),
        new(() => new RoseGlass(RoseVariant.Polaris, 0xb2ddff, 0x081934, 0x66bdff, 0x91a7ff, 0x66ffe6, 0xcfaaff)),
        new(() => new RoseGlass(RoseVariant.Solstice, 0xffd389, 0x301420, 0xffae3a, 0xff6b46, 0xffca6a, 0xff9157)),
        new(() => new RoseGlass(RoseVariant.Wisteria, 0xf6d0fd, 0x21123b, 0xc390ff, 0xff90ce, 0x8c7bff, 0x92bcff)),
        new(() => new RoseGlass(RoseVariant.Lotus, 0xf7d48d, 0x09272e, 0x1cd7a2, 0x71e0f0, 0x33cbb1, 0xbce179)),
        new(() => new CathedralRoseGlass()),
        new(() => new KafRoseGlass())
    ];

    internal static IRoseDesign For(RoseVariant variant) => Designs[(int)variant].Value;
    private const int Count = RoseTiming.Count;
    private const double Step = Math.Tau / Count;
    private static readonly Brush Cream = Solid(0xfff4cd);
    private static readonly Brush Amber = Solid(0x9c6742);
    private static readonly Brush Ink = Solid(0x100d20);
    private static readonly Brush IvoryGlow = Glow(0xfff4cd, 192);
    private static readonly Geometry Star = Shape("M0,-1.2 Q.09,-.09 1,0 Q.09,.09 0,1.2 Q-.09,.09 -1,0 Q-.09,-.09 0,-1.2Z");
    private static readonly Pen Lace = Stroke(Cream, .43);
    private static readonly Pen HeartTick = Stroke(Cream, .66);
    private static readonly RotateTransform HalfStep = Freeze(new RotateTransform(15));
    private static readonly RotateTransform[] Turns = Enumerable.Range(0, Count)
        .Select(i => Freeze(new RotateTransform(i * 30))).ToArray();

    private readonly RoseVariant _variant;
    private readonly Brush _bronze, _base, _halo, _wash;
    private readonly Brush _exitHalo, _exitSpark;
    public RoseExitPalette ExitPalette { get; }
    private readonly Pen _rim, _fine, _dimTick;
    private readonly Brush[] _colors;
    private readonly Drawing _plate, _heart;
    private readonly Transform _open, _closed;
    private readonly Drawing[] _accents = new Drawing[Count];
    private readonly Drawing[] _panes = new Drawing[Count];

    public Brush WingBrush(bool light) => light ? Amber : _bronze;

    private RoseGlass(RoseVariant variant, int rim, int ground, params int[] palette)
    {
        _variant = variant;
        _bronze = Solid(rim);
        _base = Solid(ground);
        _halo = Glow(rim, 160);
        _wash = Glow(palette[0], 110);
        _colors = palette.Select(Solid).ToArray();
        // Pick the flanking panes from this design's own glass, not the metal rim.
        var (left, right) = variant switch
        {
            RoseVariant.Polaris => (0, 2),
            RoseVariant.Lotus => (0, 1),
            _ => (2, 1)
        };
        ExitPalette = new(Rgb(palette[left]), Rgb(palette[0]), Rgb(palette[right]), Rgb(ground));
        _exitHalo = Glow(palette[0], 160);
        _exitSpark = Freeze(new SolidColorBrush(ExitPalette.Highlight));
        _rim = Stroke(_bronze, .57);
        _fine = Stroke(_bronze, .4);
        _dimTick = Stroke(_bronze, .52);
        _closed = MovingTransform(0);
        _open = MovingTransform(1);
        _plate = Picture(BuildPlate);
        for (var i = 0; i < Count; i++)
        {
            var index = i;
            _panes[i] = Picture(dc => BuildPane(dc, index));
        }
        _heart = Picture(BuildHeart);
    }

    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }
    private static Color Rgb(int rgb, byte a = 255) =>
        Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static SolidColorBrush Solid(int rgb) => Freeze(new SolidColorBrush(Rgb(rgb)));
    private static Pen Stroke(Brush brush, double w) => Freeze(new Pen(brush, w));
    private static Geometry Shape(string data) => Freeze(Geometry.Parse(data));
    private static Brush Glow(int color, byte alpha) => Freeze(new RadialGradientBrush(Rgb(color, alpha), Rgb(color, 0)));

    private static Brush Glass(Brush top, Brush middle, Brush bottom) =>
        Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new(((SolidColorBrush)top).Color, 0),
            new(((SolidColorBrush)middle).Color, .49),
            new(((SolidColorBrush)bottom).Color, 1)
        }, new Point(.5, 0), new Point(.5, 1)));

    private static Drawing Picture(Action<DrawingContext> paint)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) paint(dc);
        return Freeze(group);
    }

    private static Point Polar(double angle, double r) => new(r * Math.Sin(angle), -r * Math.Cos(angle));
    private static double Smooth(double p) => p * p * (3 - 2 * p);
    private static void Ring(DrawingContext dc, double r, Pen stroke, Brush? fill = null) =>
        dc.DrawEllipse(fill, stroke, default, r, r);

    private static void Spark(DrawingContext dc, Point center, double size, Brush brush)
    {
        if (size <= .001) return;
        dc.PushTransform(new MatrixTransform(size, 0, 0, size, center.X, center.Y));
        dc.DrawGeometry(brush, null, Star);
        dc.Pop();
    }

    private void BuildPlate(DrawingContext dc)
    {
        Ring(dc, 46, _rim, _base);
        Ring(dc, 44.99, _fine);
        dc.PushOpacity(.48);
        RoseDialTicks.DrawDimTicks(dc, _dimTick);
        dc.Pop();
    }

    // Keep the unlit half of a growing pane intact. Only the current pane
    // and its smaller neighbour need a moving clip.
    private void DrawRay(DrawingContext dc, int index, double f, bool accent)
    {
        var drawing = accent ? _accents[index] : _panes[index];
        var hasInset = accent == (_variant == RoseVariant.Wisteria);
        var tip = accent
            ? _variant switch { RoseVariant.Solstice or RoseVariant.Lotus => 40, _ => 38 }
            : _variant switch { RoseVariant.Lotus => 38, RoseVariant.Vesper => 39, _ => 40 };
        var r = 14 + (tip - 14) * f;
        if (f < 1)
        {
            if (f > 0) dc.PushClip(new RectangleGeometry(new Rect(-12, -44, 24, 44 - r)));
            dc.PushOpacity(.21);
            dc.DrawDrawing(drawing);
            if (hasInset) DrawMovingGlass(dc, index, 0);
            dc.Pop();
            if (f > 0) dc.Pop();
        }
        if (f <= 0) return;

        if (f < 1) dc.PushClip(new RectangleGeometry(new Rect(-12, -r, 24, r + 1)));
        dc.DrawDrawing(drawing);
        if (hasInset) DrawMovingGlass(dc, index, Smooth(f));
        if (f < 1) dc.Pop();

        if (!accent && f < 1)
        {
            // The glint travels along the destination ray, ahead of the hand.
            var head = new Point(0, -r);
            dc.PushOpacity(Math.Sin(Math.PI * f));
            dc.DrawEllipse(IvoryGlow, null, head, 6, 6);
            Spark(dc, head, 3.45, Cream);
            dc.Pop();
        }
    }

    public void DrawBody(DrawingContext dc, double p, double exitBoost)
    {
        dc.DrawDrawing(_plate);
        dc.PushOpacity(.35 + .35 * p);
        dc.DrawEllipse(_wash, null, default, 42, 42);
        dc.Pop();
        var timing = new RoseTiming(p);
        for (var j = 0; j < Count; j++)
        {
            dc.PushTransform(Turns[j]);
            DrawRay(dc, j, timing.Main(j), accent: false);
            dc.PushTransform(HalfStep);
            DrawRay(dc, j, timing.Accent(j), accent: true);
            DrawBead(dc, _sideBeads[j], timing.SideBeadLight(j));
            dc.Pop();
            dc.Pop();
        }

        if (p is > 0 and < 1)
        {
            var edge = Polar(p * Math.Tau, 44.5);
            dc.DrawEllipse(_halo, null, edge, 4.5, 4.5);
            Spark(dc, edge, 2.05, Cream);
        }

        DrawHeart(dc, p, timing);
        if (exitBoost > 1.005)
        {
            dc.DrawEllipse(_exitHalo, null, default, 21 * exitBoost, 21 * exitBoost);
            Spark(dc, default, 6.65 * exitBoost, _exitSpark);
        }
    }

    public void Draw(DrawingContext dc, double p, double exitBoost, ReadOnlySpan<float> bands = default)
    {
        DrawBody(dc, p, exitBoost);
        RoseDialTicks.DrawLitTicks(dc, p, bands);
    }
}
