using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

internal sealed partial class KafRoseGlass
{
    private readonly Drawing _dome = Picture(BuildDome);
    private readonly Drawing _outerPetal = Picture(dc => BuildPetal(dc, false));
    private readonly Drawing _innerPetal = Picture(dc => BuildPetal(dc, true));
    private readonly Drawing _heartWash = Picture(dc => Glow(dc, 0, 0, 19.8, 0xff337a, 1));
    private readonly Drawing _pollen = Picture(dc =>
    {
        Glow(dc, 0, 0, 8.2, 0xffad49, .82);
        Star(dc, 0, 0, 3.5, 0xfff4b2, Math.PI / 4);
    });
    private readonly Drawing _heartStar = Picture(dc => Radiant(dc, 0, 0, 1, 0xffdc92));
    private readonly Pen _filament = Stroke(Solid(0xfff4b9), .29);
    private readonly Brush _pollenTip = Solid(Pearl);
    private readonly Satellite[] _satellites =
    [
        new(-.4, 1, .36, 0xa2edff, 0xabe4ff, 0xb0),
        new(-.85, -1, 2.45, 0xffbb9d, 0xffbc90, 0x94)
    ];

    private static void BuildDome(DrawingContext dc)
    {
        dc.DrawEllipse(Solid(Ink), Stroke(Solid(0xffdcbf), .54), default, 22.48, 22.48);
        var sky = Linear(-6, -23, 6, 22, 0x330c41, 0x141441, 0x171134, 0x482052, 0xb04675);
        dc.DrawEllipse(sky, Stroke(Solid(0xe88da6), .36), default, 21.49, 21.49);
        Glow(dc, 0, 1, 21, 0xeb3778, .42);
        Stars(dc, 7, 123, 21);
        var crest = Shape("M-5.65 -21.36 Q-2 -21.92 0 -24.4 Q2 -21.92 5.65 -21.36 Q0 -22.4 -5.65 -21.36Z");
        var gold = Linear(0, -24.5, 0, -21, 0xfff4c9, 0xe49e8e, 0x643f66);
        var edge = Stroke(Solid(Pearl), .2);
        var ruby = Solid(0x742254);
        for (var i = 0; i < RoseTiming.Count; i++)
        {
            dc.PushTransform(Angles[i * 2]);
            dc.DrawGeometry(gold, edge, crest);
            dc.DrawEllipse(ruby, null, new(0, -22.42), .49, .49);
            dc.Pop();
        }
    }

    private static Brush HeartRamp(Point start, Point end, Color a, Color b, Color c) =>
        Freeze(new LinearGradientBrush(new GradientStopCollection
        {
            new(a, 0), new(b, .5), new(c, 1)
        }, start, end) { MappingMode = BrushMappingMode.Absolute });

    // Same notched silhouette as the K01 opening mark, cut into translucent facets.
    private static void BuildPetal(DrawingContext dc, bool inner)
    {
        var leaf = Shape("M0 .4 C-2.9 -2.1 -10.8 -12 -4 -17.4 Q-1.5 -19.3 0 -16 Q1.2 -19.5 4.5 -17.1 C10 -13 5 -3.5 0 .4Z");
        var tint = inner
            ? Linear(-1, 0, 2, -17.8, 0xdd4b5f, 0xff9a8c, 0xffdeb4, 0xfff7e8)
            : Linear(-1, 0, 2, -17.8, 0x870436, 0xf42767, 0xff819f, 0xffedef);
        dc.DrawGeometry(tint, Stroke(Solid(0x7a274e), .84), leaf);
        dc.PushClip(leaf);
        dc.DrawGeometry(HeartRamp(new(-5, -11), new(0, -10), Rgb(0xffffff, 0x89), Rgb(0xffb4cf, 0x66), Rgb(0xfff5ef, 0x37)),
            null, Shape("M0 -16 C-1 -13 -1 -9 0 -.4 L-9 -10 -5 -17.9Z"));
        dc.DrawGeometry(inner ? Solid(0xffdf9f, 0x8c) : Solid(0xff2473, 0x55),
            null, Shape("M0 -16 Q2.8 -10.2 0 .2 L8.5 -10 5 -18.4Z"));
        dc.DrawGeometry(HeartRamp(new(0, -14), new(0, -2), Rgb(0xfff9dc, 0x27), Rgb(0xff7a8e, 0x98), Rgb(0xae1748)),
            null, Shape("M-.2 -.1 L-4.98 -11.7 -1.55 -9.6 0 -16 2 -9.4 5 -12Z"));
        dc.DrawGeometry(null, Stroke(Solid(0xfff0df, 0xab), .24),
            Shape("M-4.6 -15.98 L-1.85 -10 0 -15.85 2.22 -10.78 4.63 -16"));
        dc.DrawGeometry(Solid(Pearl), null, Shape("M0 0 Q-.48 -9.9 0 -16 Q.28 -8.6 0 0"));
        dc.DrawGeometry(null, Stroke(Solid(0xffe6b3, 0xbb), .22),
            Shape("M-1.6 -9.7 L0 0 2.2 -10.7 M-5 -11 Q-3.5 -7 0 -6 Q3 -7 5 -12"));
        dc.DrawGeometry(Solid(Pearl), null, Shape("M-6.8 -11 Q-4 -18 -1.7 -18.55 Q-5.8 -19.1 -6.8 -11"));
        dc.Pop();
        dc.DrawGeometry(null, inner ? Stroke(Solid(0xfff0cb), .55) : Stroke(Solid(0xffdbce), .39), leaf);
        if (inner) return;
        dc.DrawEllipse(Solid(0xfff8ed), null, new(-4.02, -14.68), .47, .47);
        Star(dc, 3.37, -15.8, 1.04, 0xfff6e1);
    }

    private static MatrixTransform HeartTransform(double angle, double sx, double sy, double x = 0, double y = 0)
    {
        var (s, c) = Math.SinCos(angle);
        return new MatrixTransform(sx * c, sx * s, -sy * s, sy * c, x, y);
    }

    private void DrawHeart(DrawingContext dc, double p)
    {
        // Normalize the preview's 15 s cue to song progress. Pausing and seeking
        // reconstruct the whole orbit, including its trailing points.
        var t = .45 + 14 * p;
        dc.DrawDrawing(_dome);
        foreach (var satellite in _satellites) dc.DrawDrawing(satellite.Back);
        dc.PushOpacity(.23 + .25 * p);
        dc.DrawDrawing(_heartWash);
        dc.Pop();

        var roll = (p - .93) * .84 + .06 * Math.Sin(2.3 * p);
        for (var layer = 0; layer < 2; layer++)
        {
            var inner = layer == 1;
            for (var i = 0; i < 5; i++)
            {
                var f = Smooth((p - .14 * i) / .23);
                var size = inner ? .37 + .205 * f : .665 + .3 * f;
                var tilt = (i + .5 * layer) * Math.Tau / 5 + roll + .19 * (1 - f);
                dc.PushTransform(HeartTransform(tilt, size * (inner ? .83 : 1.02), size));
                dc.DrawDrawing(inner ? _innerPetal : _outerPetal);
                dc.Pop();
            }
        }
        for (var i = 0; i < 10; i++)
        {
            var (s, c) = Math.SinCos(roll + (i + .5) * Math.PI / 5);
            var r = (i % 2 == 1 ? 5.1 : 6.5) * (.8 + .2 * p);
            var tip = new Point(s * r, -c * r);
            dc.DrawLine(_filament, default, tip);
            dc.DrawEllipse(_pollenTip, null, tip, .51, .51);
        }
        var angle = .26 * t + .13 * Math.Sin(t * .57);
        var radius = 4.5 + .45 * Math.Sin(t * 2);
        dc.PushTransform(HeartTransform(angle, 1, 1));
        dc.DrawDrawing(_pollen);
        dc.PushTransform(new ScaleTransform(radius, radius));
        dc.DrawDrawing(_heartStar);
        dc.Pop();
        dc.Pop();
        foreach (var satellite in _satellites) satellite.DrawFront(dc, t);
    }

    // The far half of the orbit sits behind the petals. The near arc and
    // moving light share the same local axes so the two curves meet exactly.
    private sealed class Satellite(double tilt, int direction, double offset, int tint, int rim, byte alpha)
    {
        private const double Rx = 20.45, Ry = 8.27;
        private readonly double _inclination = tilt;
        private readonly Transform _turn = Freeze(HeartTransform(tilt, 1, 1));
        internal readonly Drawing Back = Picture(dc =>
        {
            dc.PushTransform(HeartTransform(tilt, 1, 1));
            dc.DrawEllipse(null, Stroke(Solid(rim, alpha), .24), default, Rx, Ry);
            dc.Pop();
        });
        private readonly Drawing _arc = Picture(dc =>
        {
            var fade = HeartRamp(new(-20, 0), new(20, 0), Rgb(tint, 0xe6), Rgb(tint, 0x50), Rgb(tint, 0xe8));
            dc.DrawGeometry(null, Stroke(fade, .27), Shape("M20.4408 .24806 A20.45 8.27 0 0 1 -20.4408 .24806"));
        });
        private readonly Drawing _star = Picture(dc => Radiant(dc, 0, 0, 2.45, tint));
        private readonly Brush[] _trail =
        [
            Solid(tint, 0xc8), Solid(tint, 0xab), Solid(tint, 0x97),
            Solid(tint, 0x89), Solid(tint, 0x66), Solid(tint, 0x45)
        ];

        internal void DrawFront(DrawingContext dc, double t)
        {
            var phase = direction * t * .83 + offset;
            dc.PushTransform(_turn);
            dc.DrawDrawing(_arc);
            for (var j = _trail.Length; j > 0; j--)
            {
                var (s, c) = Math.SinCos(phase - j * direction * .071);
                var r = (7 - j) * .062;
                dc.DrawEllipse(_trail[j - 1], null, new(Rx * c, Ry * s), r, r);
            }
            var x = Rx * Math.Cos(phase);
            var y = Ry * Math.Sin(phase);
            var light = (Math.Sqrt(x * x + y * y) - 9) / 5 + .225 * (1 + y / Ry);
            dc.PushOpacity(Math.Clamp(light, 0, 1));
            dc.PushTransform(HeartTransform(t * .5 - _inclination, 1, 1, x, y));
            dc.DrawDrawing(_star);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }
}
