using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Shima.Settings;

/// <summary>Original Roman capitals, engraved foliate crown and a live, typeset version line.</summary>
internal sealed class WhatsNewInscription
{
    // Draw the five letters as a single custom inscription. Keep the fine strokes and the
    // flared feet independent of optional fonts installed by Office or by the user.
    private const string Capitals = """
        F0
        M 63,3 L 65,29 L 63,29 C 59,12 48,3 33,3 C 20,3 12,10 12,20
        C 12,42 68,40 68,70 C 68,88 53,99 33,99 C 20,99 12,94 8,94
        Q 5,94 4,99 L 2,99 L 0,68 L 2,68 C 7,86 18,96 34,96
        C 48,96 58,88 58,77 C 58,55 3,57 3,26 C 3,10 16,0 34,0
        C 47,0 53,5 57,5 Q 60,5 61,1 L 63,1 Z

        M 89,2 H 129 V 4 Q 115,4 115,13 V 46 H 166 V 13 Q 166,4 152,4 V 2 H 192
        V 4 Q 179,4 179,13 V 86 Q 179,95 192,95 V 97 H 152 V 95 Q 166,95 166,86
        V 50 H 115 V 86 Q 115,95 129,95 V 97 H 89 V 95 Q 102,95 102,86
        V 13 Q 102,4 89,4 Z

        M 211,2 H 253 V 4 Q 238.5,4 238.5,13 V 86 Q 238.5,95 253,95 V 97 H 211
        V 95 Q 225.5,95 225.5,86 V 13 Q 225.5,4 211,4 Z

        M 270,2 H 297 L 333,78 L 366,2 H 392 V 4 Q 379,4 379,14 L 382,85
        Q 382,95 395,95 V 97 H 354 V 95 Q 369,95 369,85 L 366,13 L 329,99
        H 327 L 287,15 L 284,80 Q 283,95 299,95 V 97 H 264 V 95 Q 279,95 280,80
        L 283,13 Q 283,4 270,4 Z

        M 403,97 V 95 Q 414,95 419,83 L 454,0 H 457 L 492,84 Q 496,95 507,95 V 97
        H 465 V 95 Q 483,95 478,84 L 469,62 H 433 L 425,82 Q 420,95 437,95 V 97 Z
        M 435,58 H 467 L 451,19 Z
        """;

    // One half of each flourish. The opposite half shares the same curves.
    private const string Crown = """
        M 0,-159 C 3,-151 10,-149 5,-138 Q 0,-129 0,-123
        Q 0,-129 -5,-138 C -10,-149 -3,-151 0,-159 Z
        M 3,-125 C 4,-146 25,-149 25,-136 C 25,-128 16,-130 17,-135
        C 20,-132 23,-137 18,-138 Q 10,-139 3,-125 Z
        M 5,-123 C 15,-124 15,-111 31,-119 C 24,-111 12,-113 5,-123 Z
        M 21,-125 Q 30,-134 42,-127 Q 31,-131 21,-125 Z
        """;
    private const string Scrolls = """
        M 7,-124 C 27,-121 26,-143 56,-138 C 71,-136 64,-125 57,-130
        C 54,-133 58,-135 59,-133
        M 23,-117 C 52,-132 70,-114 112,-120 C 138,-124 150,-128 182,-126
        M 49,-125 C 96,-109 126,-140 205,-126
        M 125,-81 Q 179,-80 254,-81
        M 95,86 C 124,86 125,73 114,73 C 104,73 109,83 114,78
        M 100,86 C 141,86 155,113 193,88 C 202,82 215,84 221,86
        M 129,86 C 163,73 173,98 214,86 L 259,86
        M 153,90 C 177,70 178,100 167,92
        M 8,127 C 28,109 49,132 69,118 C 79,109 68,107 66,112 Q 65,116 70,115
        M 24,121 Q 65,107 107,120
        """;
    private const string Leaves = """
        M 35,-121 Q 48,-132 74,-121 Q 48,-126 35,-121 Z
        M 82,-119 Q 118,-129 158,-129 Q 121,-127 82,-119 Z
        M 128,86 C 144,68 150,86 173,86 C 146,87 148,78 128,86 Z
        M 168,97 Q 189,93 200,78 Q 193,93 168,97 Z
        M 8,127 Q 28,99 49,114 Q 27,108 8,127 Z
        M 6,125 Q 7,114 23,111 Q 16,114 6,125 Z
        """;

    internal Geometry Letters { get; }
    internal DrawingGroup Ornament { get; }
    internal Brush Gold { get; }
    internal Pen Keyline { get; }
    internal Point[] Destinations { get; }

    internal WhatsNewInscription(string version, bool light)
    {
        var caps = Geometry.Parse(Capitals).Clone();
        caps.Transform = new TranslateTransform(-253.5, -50);
        var letters = new GeometryGroup { FillRule = FillRule.Nonzero };
        letters.Children.Add(caps);
        letters.Children.Add(Typeset("WELCOME TO", -81, 18, 6.8, 228));
        // The inner diamonds sit at ±89. Reserve a clear gutter even for long version strings.
        letters.Children.Add(Typeset($"v{version}", 87, 39, 2.5, 144, italic: true));
        letters.Freeze();
        Letters = letters;

        Gold = light
            ? Gradient((0, 0x57331E), (0.24, 0x623611), (0.52, 0xAC6A22), (0.59, 0x754721),
                (0.81, 0x472320), (1, 0x8C591C))
            : Gradient((0, 0xF5C784), (0.19, 0xFFF8DD), (0.37, 0xFFF4CE), (0.52, 0xF4CF91),
                (0.58, 0xDB9E55), (0.65, 0xF9D799), (0.84, 0xFFEFBC), (1, 0xCD9143));
        Keyline = new Pen(new SolidColorBrush(light ? Color.FromArgb(138, 107, 67, 28)
            : Color.FromArgb(148, 255, 233, 183)), 0.65);
        Keyline.Freeze();
        Ornament = new DrawingGroup();
        using (var dc = Ornament.Open())
        {
            var metal = light ? Gradient((0, 0xC28D3C), (0.5, 0x744015), (1, 0x986222))
                : Gradient((0, 0xFFEDBE), (0.45, 0xCB8B41), (1, 0xFFE59A));
            var hairline = new Pen(new SolidColorBrush(light ? Color.FromRgb(154, 95, 40)
                : Color.FromRgb(223, 177, 104)), 0.85);
            var crown = Geometry.Parse(Crown);
            var line = Geometry.Parse(Scrolls);
            var leaf = Geometry.Parse(Leaves);
            for (var i = 0; i < 2; i++)
            {
                dc.PushTransform(new ScaleTransform(i == 0 ? 1 : -1, 1));
                dc.DrawGeometry(metal, null, crown);
                dc.DrawGeometry(null, hairline, line);
                dc.DrawGeometry(metal, null, leaf);
                foreach (var (x, y, r) in new[] { (119, -81, 3), (183, -81, 2), (264, -81, 5),
                    (89, 86, 4), (246, 86, 2), (268, 86, 5), (83, -129, 2), (117, 120, 2) })
                    Diamond(dc, metal, x, y, r);
                dc.Pop();
            }
            Diamond(dc, metal, 0, -122, 8);
            Diamond(dc, Gradient((0, 0xFFDC9B), (0.45, 0xC04A29), (1, 0x5A1721)), 0, -122, 5.4);
            Diamond(dc, metal, 0, 127, 5);
            dc.DrawEllipse(metal, null, new Point(0, -165), 1.9, 1.9);
        }
        Ornament.Freeze();
        Destinations = SampleInk(letters);
    }

    private static Geometry Typeset(string text, double y, double size, double tracking, double maxWidth, bool italic = false)
    {
        var face = new Typeface(new FontFamily("Times New Roman, Georgia"), italic ? FontStyles.Italic : FontStyles.Normal,
            FontWeights.Normal, FontStretches.Normal);
        var run = new GeometryGroup();
        double x = 0;
        foreach (var c in text)
        {
            var glyph = new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                face, size, Brushes.White, 1);
            if (c != ' ') run.Children.Add(glyph.BuildGeometry(new Point(x, 0)));
            x += glyph.WidthIncludingTrailingWhitespace + tracking;
        }
        var rect = run.Bounds;
        var scale = Math.Min(1, maxWidth / rect.Width);
        run.Transform = new MatrixTransform(scale, 0, 0, scale,
            -(rect.Left + rect.Width / 2) * scale, y - (rect.Top + rect.Height / 2) * scale);
        return run;
    }

    private static void Diamond(DrawingContext dc, Brush brush, double x, double y, double r)
    {
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            ctx.BeginFigure(new Point(x, y - r), true, true);
            ctx.LineTo(new Point(x + r * 0.68, y), true, false);
            ctx.LineTo(new Point(x, y + r), true, false);
            ctx.LineTo(new Point(x - r * 0.68, y), true, false);
        }
        dc.DrawGeometry(brush, null, path);
    }

    private static LinearGradientBrush Gradient(params (double Stop, int Rgb)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (offset, rgb) in stops)
            brush.GradientStops.Add(new GradientStop(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), offset));
        brush.Freeze();
        return brush;
    }

    // One small alpha raster of the actual outlines, so even a new version number attracts
    // particles to its strokes rather than to a fixed, rectangular title area.
    private static Point[] SampleInk(Geometry letters)
    {
        const int width = 520, height = 220;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(width / 2, height / 2));
            dc.DrawGeometry(Brushes.White, null, letters);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        var targets = new List<Point>();
        for (var x = 0; x < width; x++)
        for (var y = 0; y < height; y++)
            if (pixels[4 * (y * width + x) + 3] > 80)
                targets.Add(new Point(x - width / 2, y - height / 2));
        return targets.ToArray();
    }
}
