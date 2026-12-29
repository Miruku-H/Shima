using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>花譜 · 樱羽天球。只由间奏进度驱动，复用全岛的频谱刻度与退场时钟。</summary>
internal sealed partial class KafRoseGlass : IRoseDesign
{
    private const int Pearl = 0xfff8df, Gilt = 0xffdbab, Ink = 0x150e27;
    private const int Count = RoseTiming.Count;
    private static readonly Geometry Sparkle = Shape(
        "M0,-1 C.065,-.15 .12,-.066 1,0 C.12,.066 .065,.15 0,1 C-.065,.15 -.12,.066 -1,0 C-.12,-.066 -.065,-.15 0,-1Z");

    // Fixed palette only. Opacity animation is applied to the drawing, not the brush.
    private static readonly ConcurrentDictionary<int, Brush> ColorsByArgb = new();
    private static readonly ConcurrentDictionary<int, Brush> Halos = new();
    private static readonly RotateTransform[] Angles = Enumerable.Range(0, 2 * Count)
        .Select(i => Freeze(new RotateTransform(i * 15))).ToArray();
    private readonly Drawing _base;
    private readonly Drawing[] _rays, _gaps;
    private readonly Drawing _pinkBead = Picture(dc => BuildBead(dc, 0xff93b3));
    private readonly Drawing _blueBead = Picture(dc => BuildBead(dc, 0x99ecff));

    public RoseExitPalette ExitPalette { get; } =
        new(Rgb(0x9ba3ff), Rgb(0xff83b7), Rgb(0xffc48d), Rgb(0x31102d));

    public Brush WingBrush(bool light) => Solid(light ? 0xa0446c : 0xffbcd4);
    internal static Brush DotBrush(bool light) => Solid(light ? 0xb34472 : 0xffe4d5);
    internal static readonly Geometry Strand = Shape("M3,10H76 M184,10H257");
    private static readonly Geometry FallingPetal = Shape("M0,0 C-1,-1 -2,-4 -.7,-4 Q0,-4 0,-3.4 Q.9,-4.8 1.2,-3.6 Q2,-2 0,0Z");

    public KafRoseGlass()
    {
        // Cache one immutable picture per colour, shared by all matching panes.
        var rays = RayPalette.Distinct().ToDictionary(c => c, c => Picture(dc => BuildRay(dc, c)));
        var gaps = GapPalette.Distinct().ToDictionary(c => c, c => Picture(dc => BuildGap(dc, c)));
        _rays = RayPalette.Select(c => rays[c]).ToArray();
        _gaps = GapPalette.Select(c => gaps[c]).ToArray();
        _base = Picture(BuildBase);
    }

    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }
    private static Geometry Shape(string data) => Freeze(Geometry.Parse(data));
    private static Pen Stroke(Brush brush, double width) => Freeze(new Pen(brush, width)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    private static Color Rgb(int rgb, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static Brush Solid(int rgb, byte alpha = 255) =>
        ColorsByArgb.GetOrAdd((alpha << 24) | rgb, static argb =>
            Freeze(new SolidColorBrush(Rgb(argb, (byte)(argb >> 24)))));
    private static Brush Linear(double x0, double y0, double x1, double y1, params int[] colors)
    {
        var gradient = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(x0, y0),
            EndPoint = new Point(x1, y1)
        };
        for (var i = 0; i < colors.Length; i++)
            gradient.GradientStops.Add(new GradientStop(Rgb(colors[i]), (double)i / (colors.Length - 1)));
        return Freeze(gradient);
    }

    private static Drawing Picture(Action<DrawingContext> paint)
    {
        var picture = new DrawingGroup();
        using (var dc = picture.Open()) paint(dc);
        return Freeze(picture);
    }

    private static double Smooth(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static void Glow(DrawingContext dc, double x, double y, double radius, int rgb, double opacity)
    {
        if (opacity < .001 || radius <= 0) return;
        var brush = Halos.GetOrAdd(rgb, static c => Freeze(new RadialGradientBrush(new GradientStopCollection
        {
            new(Rgb(c), 0), new(Rgb(c, 149), .25), new(Rgb(c, 52), .56), new(Rgb(c, 0), 1)
        })));
        dc.PushOpacity(Math.Min(opacity, 1));
        dc.DrawEllipse(brush, null, new Point(x, y), radius, radius);
        dc.Pop();
    }

    private static void Star(DrawingContext dc, double x, double y, double radius, int rgb, double angle = 0)
    {
        if (radius <= .001) return;
        var c = radius * Math.Cos(angle);
        var s = radius * Math.Sin(angle);
        dc.PushTransform(new MatrixTransform(c, s, -s, c, x, y));
        dc.DrawGeometry(Solid(rgb), null, Sparkle);
        dc.Pop();
    }

    private static void Radiant(DrawingContext dc, double x, double y, double radius, int rgb, double angle = 0)
    {
        Glow(dc, x, y, radius * 2.6, rgb, .63);
        Star(dc, x, y, radius * .53, rgb, angle + Math.PI / 4);
        Star(dc, x, y, radius, Pearl, angle);
        dc.DrawEllipse(Brushes.White, null, new Point(x, y), radius * .155, radius * .155);
    }

    private static double Noise(double seed)
    {
        var v = Math.Sin(seed * 115.61 + 23.19) * 8612.632;
        return v - Math.Floor(v);
    }

    private static void Stars(DrawingContext dc, int seed, int count, double radius, double minRadius = 0)
    {
        for (var i = 0; i < count; i++)
        {
            var a = Noise(i + seed) * Math.Tau;
            var d = minRadius + (radius - minRadius) * Math.Sqrt(Noise(i * 2.71 + seed));
            var x = Math.Sin(a) * d;
            var y = -Math.Cos(a) * d;
            var brightness = Noise(i * .38 + seed);
            var r = .075 + brightness * .18;
            dc.PushOpacity(.28 + .68 * brightness);
            dc.DrawEllipse(Solid(i % 3 == 0 ? 0x99ecff : Pearl), null, new Point(x, y), r, r);
            if (i % 12 == 0) Star(dc, x, y, .58 + brightness * .5, Pearl);
            dc.Pop();
        }
    }

    public void Draw(DrawingContext dc, double progress, double exitBoost, ReadOnlySpan<float> bands = default)
    {
        DrawBody(dc, progress, exitBoost);
        RoseDialTicks.DrawLitTicks(dc, progress, bands);
    }

    public void DrawBody(DrawingContext dc, double progress, double exitBoost)
    {
        dc.DrawDrawing(_base);
        var timing = new RoseTiming(progress);
        for (var i = 0; i < Count; i++)
        {
            dc.PushTransform(Angles[2 * i + 1]);
            Reveal(dc, _gaps[i], timing.Accent(i), 22, 37, false);
            var bead = timing.SideBeadLight(i);
            dc.DrawEllipse(Solid(0x59284e), BeadRim, new Point(0, -36.6), 1.53, 1.53);
            if (bead > 0)
            {
                dc.PushOpacity(bead);
                dc.DrawDrawing(i % 3 == 1 ? _blueBead : _pinkBead);
                dc.Pop();
            }
            dc.Pop();
        }

        var t = .45 + progress * 14;
        for (var i = 0; i < Count; i++)
        {
            var fraction = timing.Main(i);
            if (fraction <= 0) continue;
            dc.PushTransform(Angles[2 * i]);
            Reveal(dc, _rays[i], fraction, 20, 38.1, true);
            if (fraction >= 1)
            {
                var flash = Math.Pow(Math.Max(0, Math.Cos(t * 2.73 + 1.6 + Noise(9 + i) * 45)), 11);
                Glow(dc, 0, -30, 7, RayPalette[i].Sky, .28 * flash + .21 * Smooth((progress - .91) / .09));
                if (flash > .004)
                {
                    dc.PushOpacity(flash * .86);
                    Star(dc, 2.8, -32.2, 2, Pearl, .27 - i * Math.PI / 6);
                    dc.Pop();
                }
            }
            dc.Pop();
        }
        DrawHeart(dc, progress);
        if (progress is > 0 and < 1)
        {
            var x = 44 * Math.Sin(progress * Math.Tau);
            var y = -44 * Math.Cos(progress * Math.Tau);
            Glow(dc, x, y, 6, 0xff5995, .76);
            Radiant(dc, x, y, 3.5, 0xffcd8a);
        }
        if (progress > .832) DrawConvergence(dc, progress);
        if (exitBoost > 1.005) Radiant(dc, 0, 0, 5 + 8 * (exitBoost - 1), 0xffcc97);
    }

    private static void Reveal(DrawingContext dc, Drawing pane, double fraction, double start, double end, bool main)
    {
        if (fraction <= 0) return;
        if (fraction >= 1) { dc.DrawDrawing(pane); return; }
        var r = start + (end - start) * fraction;
        dc.PushClip(new RectangleGeometry(new Rect(-11, -r, 22, r)));
        dc.DrawDrawing(pane);
        dc.Pop();
        if (!main) return;
        dc.PushOpacity(Math.Pow(Math.Sin(fraction * Math.PI), .64));
        Radiant(dc, 0, -r, 3.68, 0xffd1a2, .1);
        dc.Pop();
    }

    // Four petals and eight pinpricks ride the existing 740 ms prism transition.
    internal static void DrawDeparture(DrawingContext dc, double cx, double cy, double time, double light)
    {
        if (time is <= .03 or >= .74) return;
        for (var i = 0; i < 12; i++)
        {
            var start = .035 + Noise(i * 1.4) * .12;
            var u = (time - start) / (.54 + Noise(i + .54) * .20 - start);
            if (u is <= 0 or >= 1) continue;
            var r = Noise(43 * i + 6);
            var a = i * 2.4;
            var fly = 1 - Math.Pow(1 - u, 3);
            var x = cx + Math.Cos(a) * (17 + fly * (20 + r * 27));
            var y = cy + Math.Sin(a) * (17 + fly * (13 + r * 15)) * (1 - .53 * u) + 10 * u * u;
            dc.PushOpacity(.72 * Math.Sin(Math.PI * u) * (1 - .75 * Smooth((time - .26) / .24)));
            if (i % 3 == 0)
            {
                var tilt = a + 4.23 * u;
                var w = .3 + Math.Abs(Math.Cos(6 * u + a));
                var c = Math.Cos(tilt);
                var s = Math.Sin(tilt);
                dc.PushTransform(new MatrixTransform(c * w, s * w, -s, c, x, y));
                dc.DrawGeometry(Solid(light > .5 ? 0xc83771 : 0xff94ba), null, FallingPetal);
                dc.Pop();
            }
            else Star(dc, x, y, 2.6 * (1.33 - r), light > .5 ? 0xab4b74 : Pearl, a + u * 1.5);
            dc.Pop();
        }
    }

    private static void DrawConvergence(DrawingContext dc, double progress)
    {
        var f = Smooth((progress - .832) / .168);
        var a = f * Math.PI / 2;
        dc.PushOpacity(f);
        for (var side = -1; side <= 1; side += 2)
        {
            for (var i = 1; i <= 8; i++)
            {
                var phase = a - i * .074;
                var r = .52 - i * .049;
                dc.DrawEllipse(Solid(Gilt), null,
                    new Point(side * 49.43 * Math.Cos(phase), -49.43 * Math.Sin(phase)), r, r);
            }
            Radiant(dc, side * 49.43 * Math.Cos(a), -49.43 * Math.Sin(a), 2.6, 0xffda96);
        }
        dc.Pop();
        var finish = Smooth((progress - .87) / .13);
        Glow(dc, 0, 0, 51, 0xff769a, .12 * finish);
        if (finish <= 0) return;
        dc.PushOpacity(finish * .74);
        for (var i = 0; i < 5; i++)
        {
            var angle = i * Math.Tau / 5 - .45;
            Star(dc, 16.47 * Math.Sin(angle), -16.47 * Math.Cos(angle), 2.4, Pearl, .43);
        }
        dc.Pop();
    }
}
