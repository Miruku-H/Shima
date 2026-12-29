using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

// The same vector plates are used at native pill scale and in the 28 DIP emblem.
internal static partial class KafButterfly
{
    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    private static Color ColorOf(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static Brush Ink(int rgb) => Freeze(new SolidColorBrush(ColorOf(rgb)));
    private static Geometry Path(string path) => Freeze(Geometry.Parse(path));

    private static Brush Wash(int rgb)
    {
        var color = ColorOf(rgb);
        var clear = color;
        clear.A = 0;
        var mid = color;
        mid.A = 60;
        return Freeze(new RadialGradientBrush(new GradientStopCollection
        {
            new(color, 0), new(mid, .47), new(clear, 1),
        }));
    }

    private static Brush Silk(double x, double y, double x2, double y2, params int[] colors)
    {
        var stops = new GradientStopCollection();
        for (int i = 0; i < colors.Length; i++)
            stops.Add(new GradientStop(ColorOf(colors[i]), (double)i / (colors.Length - 1)));
        return Freeze(new LinearGradientBrush(stops, new Point(x, y), new Point(x2, y2))
        {
            MappingMode = BrushMappingMode.Absolute,
        });
    }

    private static readonly Brush Pearl = Ink(0xfff7e3);
    private static readonly Brush Blush = Ink(0xffb6cc);
    private static readonly Brush Frost = Ink(0xbadfff);
    private static readonly Brush RoseLight = Wash(0xff4d93);
    private static readonly Brush BlueLight = Wash(0x7787ff);
    private static readonly Brush GoldLight = Wash(0xffd18b);
    private static readonly Brush StarLight = Wash(0xfff6cb);
    private static readonly Brush Petal = Silk(-1, -1, .4, 1, 0xfff1dc, 0xffadcf, 0xfa5799);
    private static readonly Geometry Flake = Path("M0 1 Q-1 .3 -.66 -.58 Q-.42 -1 0 -.65 Q.69 -1.14 .64 -.29 Q.62 .25 0 1Z");
    private static readonly Geometry StarShape = Path("M0 -1 C.077 -.19 .11 -.075 1 0 C.11 .075 .077 .19 0 1 C-.077 .19 -.11 .075 -1 0 C-.11 -.075 -.077 -.19 0 -1Z");

    private sealed class Plate(bool light)
    {
        internal readonly Brush Pink = light ? Ink(0xc33771) : Blush;
        internal readonly Brush Gold = light ? Ink(0xb44d60) : Ink(0xffe1ba);
        internal readonly Brush Star = light ? Ink(0x984867) : Pearl;
        internal readonly Brush Blue = light ? Ink(0x7863c7) : Frost;
        internal readonly Pen IceTrail = Freeze(new Pen(Ink(light ? 0x7754cc : 0x99c8ff), .44));
        internal readonly Pen Orbit = Freeze(new Pen(Ink(light ? 0xcc5287 : 0xffbfd7), .29));
        internal readonly Pen Trail = Freeze(new Pen(Ink(light ? 0xb44273 : 0xffe0b4), .32));
        internal readonly DrawingGroup Upper = MakeWing(true, light);
        internal readonly DrawingGroup Lower = MakeWing(false, light);
        internal readonly DrawingGroup Body = MakeBody(light);
        internal readonly Brush Letter = Ink(light ? 0x301a2d : 0xfff6f4);
        internal readonly Brush Latin = Silk(0, -5, 0, 5, light ? 0xcf386f : 0xffd5dc, light ? 0xb6225f : 0xff9bbf);
    }

    private static readonly Lazy<Plate> Night = new(() => new(false));
    private static readonly Lazy<Plate> Day = new(() => new(true));
    private static Plate Palette(double light) => (light >= .5 ? Day : Night).Value;

    private static DrawingGroup MakeWing(bool upper, bool day)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var rim = Silk(4, -15, 18, 9, 0xfff9dc, 0xffc882, 0xfffff4, 0xffc6df, 0xe1e7ff);
            var panel = upper
                ? Path("M.4 .4 C3 -10.8 12.7 -17 23.9 -19.1 Q25.3 -19.4 24.7 -18 C23.6 -14.9 24.6 -12 22 -10.2 Q22.8 -7.2 19 -5.56 C19.2 -1.5 11.6 .61 .4 .4Z")
                : Path("M.4 -.1 C5.9 -2.3 15.5 -3.5 18.2 .4 Q19.7 3.3 16.3 5.9 Q17.2 9.1 13.6 11.9 C11 14.2 9.1 17.2 12.9 20 Q8.7 19.4 8 14.9 Q4.7 15.5 3.7 11.8 Q.4 10.2 .4 -.1Z");
            var edge = Ink(day ? 0x963570 : 0x592055);
            var baseInk = upper
                ? Silk(10, -17, 15, 0, 0xffeaca, 0xff99b5, 0xf75d98, 0xac3285, 0x562666, 0x9283fa)
                : Silk(1, 0, 15, 11, 0x7b255d, 0xef4992, 0xff8cc7, 0x9965df, 0x5e56bb, 0x87bfff);
            dc.DrawGeometry(baseInk, new Pen(edge, .82), panel);
            dc.PushClip(panel);
            Geometry veins;
            if (upper)
            {
                dc.DrawGeometry(Silk(3, -2, 19, -18, 0xba0e6c, 0xff447a, 0xffacc5, 0xfff4c1), null,
                    Path("M.65 .2 Q7.2 -14.1 23.85 -18.5 C17.5 -14 20.8 -7.9 .65 .2Z"));
                dc.DrawGeometry(Silk(1, 1, 10, -15, 0xa51771, 0xff7795, 0xfff8f1), null,
                    Path("M.6 .5 C5 -7.5 12 -8.2 21.9 -16.6 Q16.2 -14.1 10.6 -11 Q3 -7 .6 .5Z"));
                dc.DrawGeometry(Silk(5, 0, 14, -5, 0xffab9e, 0xff7fa3, 0xffa2d3, 0xa556ad), null,
                    Path("M.6 .5 Q10.5 -6.2 16.45 -6.7 Q17.6 -3.8 12.4 -2.2 Q6.9 -.8 .6 .5Z"));
                dc.DrawGeometry(Silk(3, -3, 16, -9, 0xfff1c5, 0xff638c, 0xee2e84, 0xffa5c3), null,
                    Path("M1 -.3 Q10.1 -3 16.7 -11.4 C10.9 -10.4 5.6 -8.5 1 -.3Z"));
                dc.DrawGeometry(Pearl, null, Path("M23.8 -18 Q22.9 -14.6 22.2 -12.9 Q21.5 -11.4 20.5 -11.4 Q19.5 -12 20.6 -13.8Z M1 -.6 Q4.3 -10.1 11 -9.9 Q6.1 -7.6 1 -.6Z"));
                veins = Path("M.6 0 Q3.7 -8.6 14.6 -12.7 Q19.9 -14.7 24.4 -18.9 M.7 0 Q6.1 -2.1 10.8 -5.65 Q17.6 -10.82 20.4 -16.1 M.7 -.2 Q7 -2 11.8 -1.95 Q19.7 -3.3 19 -5.56 M10.8 -5.65 Q18.1 -5.6 22 -10.2 M14.6 -12.7 Q12.4 -13.2 10 -13.5 M17.3 -14.05 Q16.45 -15.5 16 -16.67");
                Dot(dc, Pearl, 21, -9.1, .58);
                Dot(dc, Pearl, 19.5, -8.2, .39);
                Dot(dc, Pearl, 17.61, -4.62, .54);
                Dot(dc, Pearl, 16.53, -3.73, .3);
                Star(dc, Pearl, 12, -9.28, 2);
                Star(dc, Pearl, 17.68, -13.05, 1);
            }
            else
            {
                Glow(dc, BlueLight, 16, 2, 13, 13, .84);
                dc.DrawGeometry(Silk(2, 1, 17, 4, 0xffdebc, 0xfa6eab, 0xb077f3, 0x80e3ff, 0xf3fdff), null,
                    Path("M.7 .22 Q11.4 -3.5 16.5 1 Q14.5 6.68 7.5 5 Q3.4 4.1 .7 .22Z"));
                dc.DrawGeometry(Silk(1, 0, 9, 10, 0xfffadb, 0xff96b8, 0xffb0e8, 0xab61c4), null,
                    Path("M1 1 C4.3 3.9 11.3 5.9 11.3 9.9 Q8.8 12.8 4.8 9.1 Q2.3 6.3 1 1Z"));
                dc.DrawGeometry(Frost, null, Path("M11.6 5.4 Q15.2 3.8 15.16 8.24 Q14.65 10 11.14 13 Q13.57 8.4 11.6 5.4Z"));
                veins = Path("M1 .31 Q5.64 7.3 16.3 5.9 M1 .31 Q3.3 3.4 6 8.2 Q9 11.6 8 14.9 M9.9 5.53 Q12 8.4 11 10.7 Q8.5 15 11.8 19 M.77 .77 Q12.3 .1 16.5 1.01 Q15.5 4.16 10.8 5.53 M15.5 .88 Q17.9 1.3 18.5 .8 M4.3 12 Q10 14 11 10.7");
                Star(dc, Pearl, 9.3, 3.11, 1.55);
                Star(dc, Pearl, 6, 9.4, .79);
                Dot(dc, Pearl, 14.36, 8.2, .58);
                Dot(dc, Pearl, 13.32, 9.47, .37);
                Dot(dc, Pearl, 17.26, 2.42, .51);
            }
            dc.DrawGeometry(null, new Pen(edge, .4), veins);
            dc.DrawGeometry(null, new Pen(rim, .24), veins);
            dc.Pop();
            dc.DrawGeometry(null, new Pen(rim, .36), panel);
            if (!upper)
            {
                dc.DrawGeometry(null, new Pen(day ? edge : rim, .24),
                    Path("M.9 2.2 C8 12.5 1.3 14.3 6.9 18.2 Q10.2 20.2 9 21.6"));
                Star(dc, day ? edge : Pearl, 9, 21.2, .88);
            }
        }
        return Freeze(drawing);
    }

    private static DrawingGroup MakeBody(bool day)
    {
        var body = new DrawingGroup();
        using (var dc = body.Open())
        {
            var gold = Ink(day ? 0xbd5f62 : 0xffe1b9);
            dc.DrawGeometry(null, new Pen(gold, .35),
                Path("M0 -2.8 C.12 -7.1 3.4 -12.4 7 -13.5 M0 -2.8 C-.12 -7.1 -3.4 -12.4 -7 -13.5"));
            Dot(dc, gold, 7, -13.5, .62);
            Dot(dc, gold, -7, -13.5, .62);
            dc.DrawGeometry(Silk(-1, 0, 1, 0, 0xc4774a, 0xfff9d8, 0xf69c58), null,
                Path("M0 -4 Q2.3 -2.7 1.3 1 Q1.15 6.5 0 10 Q-1.15 6.5 -1.3 1 Q-2.3 -2.7 0 -4Z"));
            Dot(dc, gold, 0, -3.9, 1.1);
            Glow(dc, StarLight, 0, 0, 7.3, 7.3, .84);
            Star(dc, Pearl, 0, 8.63, 1.11);
        }
        return Freeze(body);
    }
}
