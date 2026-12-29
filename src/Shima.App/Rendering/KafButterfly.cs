using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static System.Math;

namespace Shima.Rendering;

/// <summary>蝶渡星海. Native 212 × 58 artwork. H1 owns scale and translation, KE05 owns the exit.</summary>
internal static partial class KafButterfly
{
    internal static (double Left, double Right) Bounds => (-79, 83);

    private static readonly Geometry[] Letters =
    [
        NameGlyph("花"), NameGlyph("譜"),
        Path("M0 -4.96H4.5V-4.56Q2.99 -4.49 2.99 -3.73V-.05L6.69 -3.67Q7.7 -4.58 5.98 -4.56V-4.96H9.8V-4.56Q8.7 -4.63 7.4 -3.48L4.4 -.65L8.12 3.71Q8.88 4.59 10.04 4.67V5.04Q7.78 5.3 6.8 4.19L3.23 .05 2.99 .27V3.81Q2.99 4.6 4.45 4.6V5H0V4.6Q1.48 4.6 1.48 3.84V-3.75Q1.48 -4.56 0 -4.56Z"),
        Path("M.1 5V4.6Q1.21 4.64 1.85 3.19L5.38 -5.26H5.88L9.82 3.67Q10.29 4.57 11.33 4.6V5H6.75V4.6Q8.48 4.6 8.03 3.61L7.14 1.49H3.21L2.36 3.55Q1.96 4.58 3.66 4.6V5ZM3.49 .83H6.86L5.16 -3.26Z"),
        Path("M.15 -4.96H8.66L8.8 -2.21H8.32Q8.04 -4.32 6.42 -4.32H3.11V-.42H5.38Q6.68 -.42 6.75 -1.95H7.17V1.88H6.75Q6.7 .21 5.32 .21H3.11V3.71Q3.12 4.6 4.98 4.6V5H.15V4.6Q1.57 4.6 1.57 3.71V-3.67Q1.57 -4.56 .15 -4.56Z"),
    ];

    private static Geometry NameGlyph(string text)
    {
        var face = new Typeface(new FontFamily("Noto Serif JP, Yu Mincho, MS PMincho, SimSun"),
            FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        var glyph = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            face, 21.4, Brushes.White, 1).BuildGeometry(new Point());
        var b = glyph.Bounds;
        glyph.Transform = new TranslateTransform(-b.X - b.Width / 2, -b.Y - b.Height / 2);
        return Freeze(glyph);
    }

    private static double Ramp(double start, double end, double t)
    {
        var u = Clamp((t - start) / (end - start), 0, 1);
        return u * u * (3 - 2 * u);
    }

    private static double Peak(double t, double center, double width)
    {
        var u = (t - center) / width;
        return Exp(-u * u);
    }

    private static void Dot(DrawingContext dc, Brush b, double x, double y, double radius) =>
        dc.DrawEllipse(b, null, new Point(x, y), radius, radius);

    private static void Glow(DrawingContext dc, Brush b, double x, double y, double rx, double ry, double alpha)
    {
        if (alpha < .005) return;
        dc.PushOpacity(alpha);
        dc.DrawEllipse(b, null, new Point(x, y), rx, ry);
        dc.Pop();
    }

    private static void Star(DrawingContext dc, Brush b, double x, double y, double r, double stretch = 1.28)
    {
        dc.PushTransform(new MatrixTransform(r, 0, 0, r * stretch, x, y));
        dc.DrawGeometry(b, null, StarShape);
        dc.Pop();
    }

    internal static void DrawBadge(DrawingContext dc, double x, double y, double light)
    {
        dc.PushTransform(new MatrixTransform(.5, 0, 0, .5, x, y));
        Wings(dc, 2.18, 0, Palette(light), true);
        dc.Pop();
    }

    internal static void Draw(DrawingContext dc, double width, double height, double t, double light)
    {
        var p = Palette(light);
        var extend = Ramp(2.6, 3.4, t);
        ArtistMarks.DrawField(dc, width, height, t, light, sakura: true, 1 - .72 * extend);
        dc.PushTransform(new TranslateTransform(width / 2, height / 2));
        Glow(dc, BlueLight, 58, -12, 65, 30, .12 * (1 - extend));
        if (t < 1.08) Arrival(dc, t, p);
        if (t > .44 && t < 3.45) Petals(dc, t, p);
        if (t > 1.013 && t < 3.2) ThreadOfLight(dc, t, p);
        if (t > .412) Fly(dc, t, p);
        if (t > 1.31) Inscription(dc, t, p);
        dc.Pop();
    }

    private static void Arrival(DrawingContext dc, double t, Plate p)
    {
        double u = Min(1, (t + .075) / .56);
        dc.PushOpacity(1 - Ramp(.46, 1.08, t));
        for (int side = -1; side <= 1; side += 2)
        {
            var trail = new StreamGeometry();
            var end = new Point();
            using (var c = trail.Open())
            {
                for (int j = 0; j <= 32; j++)
                {
                    double v = u * j / 32;
                    end = new Point(side * 101 * (1 - v), side * (12 * Sin(v * 5.8 + .42) - 5 + 10.58 * v));
                    if (j == 0) c.BeginFigure(end, false, false);
                    else c.LineTo(end, true, true);
                    if (j % 3 == 1) Dot(dc, p.Star, end.X, end.Y + 3 * Sin(j * 22.4), .25);
                }
            }
            dc.DrawGeometry(null, side < 0 ? p.Orbit : p.IceTrail, Freeze(trail));
            Glow(dc, side < 0 ? RoseLight : BlueLight, end.X, end.Y, 14, 13, .88);
            Star(dc, p.Star, end.X, end.Y, 4 + 2 * u);
        }
        for (int i = 0; i < 10 && t < .49; i++)
        {
            double a = i * PI / 5 + 1.8 * t;
            double r = (1 - Ramp(-.042, .484, t)) * (14 + 55 * Noise(i + 19));
            var matrix = Matrix.Identity;
            matrix.Scale(1, 1.85);
            matrix.Rotate(a * 180 / PI + 92);
            matrix.Translate(r * Cos(a), .49 * r * Sin(a));
            dc.PushTransform(new MatrixTransform(matrix));
            dc.DrawGeometry(i % 3 == 0 ? p.Blue : Petal, null, Flake);
            dc.Pop();
        }
        dc.Pop();
        var burst = Peak(t, .488, .127);
        Glow(dc, RoseLight, 0, 0, 36, 30, burst);
        Glow(dc, GoldLight, 0, 0, 95, 6, .72 * burst);
        dc.PushOpacity(burst);
        Star(dc, Pearl, 0, 0, 45, .05);
        Star(dc, Pearl, 0, 0, 10, 1.9);
        dc.Pop();
        if (t < .46) return;
        var spread = 1 - Pow(1 - Clamp((t - .456) / .92, 0, 1), 3);
        dc.PushOpacity(.66 * Ramp(.45, .55, t) * (1 - Ramp(.54, 1.08, t)));
        for (int i = 0; i < 2; i++)
        {
            dc.PushTransform(new RotateTransform(i == 0 ? 8 : -10));
            dc.DrawEllipse(null, p.Orbit, new Point(), 6 + (45 + i * 12) * spread, 1 + (14 + i * 3) * spread);
            dc.Pop();
        }
        dc.Pop();
    }

    private static double Noise(double seed)
    {
        var n = Sin(seed * 381.3 + 219.3) * 45626.637;
        return n - Floor(n);
    }

    private static void Petals(DrawingContext dc, double t, Plate p)
    {
        for (int i = 0; i < 42; i++)
        {
            var age = t - .44 - .17 * Noise(i + 631);
            if (age <= 0) continue;
            var q = 1 - Exp(-age * (2.7 + Noise(i)));
            var x = (i % 2 == 0 ? -1 : 1) * (12 + 85 * Noise(i + 986)) * q + 6 * Sin(t * 2 + i);
            var y = (Noise(i + 225) - .5) * 50 * q + 5 * Sin(t * 2.6 + i) + age * age * 1.3;
            var alpha = Ramp(0, .11, age) * (1 - Ramp(.39, 1, age / (1.2 + 1.6 * Noise(i + 57))));
            alpha *= 1 - Ramp(1.05, 1.55, t) * Ramp(-44, -25, x) * Ramp(15, 6, Abs(y));
            if (alpha < .01) continue;
            dc.PushOpacity(alpha);
            if (i % 3 == 1)
            {
                var size = .72 + 1.68 * Noise(i + 68);
                var m = Matrix.Identity;
                m.Scale(size * .85 * Cos(i * .62 + t * 3.7), size);
                m.Rotate((i + t * (.46 + 1.99 * Noise(i + 812))) * 180 / PI);
                m.Translate(x, y);
                dc.PushTransform(new MatrixTransform(m));
                dc.DrawGeometry(i % 5 == 0 ? p.Blue : Petal, null, Flake);
                dc.Pop();
            }
            else if (i % 6 == 0) Star(dc, p.Gold, x, y, 1.46);
            else Dot(dc, p.Pink, x, y, .39);
            dc.Pop();
        }
    }

    private static void ThreadOfLight(DrawingContext dc, double t, Plate p)
    {
        var u = Min((t - 1.013) / .901, 1);
        dc.PushOpacity(1 - Ramp(2.18, 3.2, t));
        for (int i = 0; i < 2; i++)
        {
            var curve = new StreamGeometry();
            var head = new Point();
            using (var c = curve.Open())
            {
                for (int j = 0; j <= 36; j++)
                {
                    var v = u * j / 36;
                    head = new Point(-55 + 149 * v,
                        2 + 2 * v + (14.2 + 2 * i * Cos(5.6 * v)) * Sin(PI * v) + 1.5 * Sin(3 * PI * v));
                    if (j == 0) c.BeginFigure(head, false, false);
                    else c.LineTo(head, true, true);
                    if (j % 4 == 0 && i == 0) Dot(dc, p.Gold, head.X, head.Y + Sin(j * 7 + t) * 2, .33);
                }
            }
            dc.PushOpacity(i == 0 ? .78 : .38);
            dc.DrawGeometry(null, i == 0 ? p.Trail : p.Orbit, Freeze(curve));
            dc.Pop();
            if (i == 0 && u < 1)
            {
                var a = Ramp(0, .1, u) * (1 - Ramp(.85, 1, u));
                Glow(dc, RoseLight, head.X, head.Y, 10, 9, .67 * a);
                Star(dc, p.Star, head.X, head.Y, 3.81 * a);
            }
        }
        dc.Pop();
    }

    private static void Fly(DrawingContext dc, double t, Plate p)
    {
        var land = Ramp(.921, 1.734, t);
        var bank = Sin(land * PI);
        var x = -55 * land + 2.6 * Peak(t, .96, .12) + 1.82 * Peak(t, 1.48, .1);
        var y = .34 - 4.09 * bank + 1.53 * Peak(t, 1.55, .11) + .58 * Sin(t * 5 - .4) + .94 * Peak(t, .52, .097);
        var angle = -.427 * bank + .126 * Peak(t, 1.666, .16) + .045 * Sin(t * 4.43 + .21);
        var scale = Ramp(.412, .67, t) * (1.067 - .127 * land - .315 * bank + .024 * Sin(4.5 * t + 2));
        var transform = Matrix.Identity;
        transform.Scale(scale, scale);
        transform.Rotate(angle * 180 / PI);
        transform.Translate(x, y);
        dc.PushTransform(new MatrixTransform(transform));
        Wings(dc, t, bank, p, false);
        dc.Pop();
        Glow(dc, GoldLight, x, y, 16, 16, .95 * Peak(t, .544, .107));
    }

    private static double Flutter(double t) =>
        1.17 * Peak(t, .415, .123) + .86 * Peak(t, .988, .083) + .60 * Peak(t, 1.37, .093)
        + .33 * Peak(t, 1.7, .108) + .65 * Peak(t, 2.59, .175) + .50 * Peak(t, 3.36, .175)
        + .63 * Peak(t, 4.7, .192) + .73 * Peak(t, 5.48, .153) + .089 * (1 + Cos(5 * t + .49));

    private static void Wings(DrawingContext dc, double t, double bank, Plate p, bool badge)
    {
        if (!badge)
        {
            Glow(dc, RoseLight, 0, -2, 40, 31, .36);
            Glow(dc, BlueLight, 0, 7, 29, 19, .47);
        }

        // Each wing hinges about the body. The trailing lobes follow 46 ms later.
        var lead = Flutter(t);
        var lag = .82 * Flutter(t - .046);
        for (int side = -1; side <= 1; side += 2)
        {
            for (int j = 0; j < 2; j++)
            {
                var upper = j == 1;
                var arc = (upper ? lead : lag) + side * bank * .38 + .035;
                var depth = Sin(arc);
                var planeX = Max(.13, Cos(arc)) * (1 + .035 * side * bank);
                var m = new Matrix(planeX, -depth * (upper ? .13 : .16), 0, 1 + depth * .07, 0, 0);
                m.Rotate(((upper ? -.076 : .115) * depth + side * .05 * bank) * 180 / PI);
                m.Scale(side, 1);
                dc.PushTransform(new MatrixTransform(m));
                dc.DrawDrawing(upper ? p.Upper : p.Lower);
                if (upper && !badge)
                {
                    var shine = Peak(t, .9 + side * .18, .14) + Peak(t, 2.02 + side * .19, .186)
                        + .59 * Peak(t, 3.96 + side * .28, .19);
                    Glow(dc, GoldLight, 24, -18.75, 7, 7, .47 * shine);
                    Star(dc, Pearl, 24, -18.75, 1 + 2.75 * shine);
                }
                dc.Pop();
            }
        }
        dc.DrawDrawing(p.Body);
        Star(dc, Pearl, 0, 0, 4.42 + 1.5 * Peak(t, .67, .18), 1.52);
    }

    private static void Inscription(DrawingContext dc, double t, Plate p)
    {
        ReadOnlySpan<double> start = [1.311, 1.375, 1.48, 1.559, 1.636];
        ReadOnlySpan<double> position = [-8.95, 16.23, 43.12, 57.8, 74.11];
        for (int i = 0; i < Letters.Length; i++)
        {
            if (t <= start[i]) continue;
            var offset = Pow(1 - Min(1, (t - start[i]) / (i < 2 ? .62 : .49)), 3);
            dc.PushOpacity(Ramp(start[i], start[i] + .405, t));
            dc.PushTransform(new TranslateTransform(position[i] - 9 * offset, .25 + 1.8 * offset));
            dc.DrawGeometry(i < 2 ? p.Letter : p.Latin, null, Letters[i]);
            dc.Pop();
            dc.Pop();
        }
        var shine = Peak(t, 2.03, .137) + .72 * Peak(t, 4.32, .23);
        dc.PushOpacity(Ramp(1.43, 1.84, t));
        Glow(dc, RoseLight, 35, 0, 5, 5, .21 + shine * .41);
        Star(dc, p.Gold, 35.1, 0, 1.7 + shine, 1.69);
        dc.Pop();
        var glint = Ramp(1.8, 2, t) * (1 - Ramp(2.16, 2.55, t));
        if (glint > .01) Star(dc, p.Star, 82.71, -4.79, 2.38 * glint);
    }
}
