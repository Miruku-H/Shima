using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

internal sealed partial class KafRoseGlass
{
    private readonly record struct Glass(int Shadow, int Deep, int Live, int Sky, int Shine);
    private static readonly Glass Pink = new(0x461640, 0xb51d65, 0xff538d, 0xffb3bf, 0xfff1d8);
    private static readonly Glass Blue = new(0x0e2059, 0x1544ac, 0x348fff, 0x68ecff, 0xecffff);
    private static readonly Glass Iris = new(0x201959, 0x5337b2, 0x8b76ff, 0xc8baff, 0xfff1ff);
    private static readonly Glass Coral = new(0x601840, 0xc24860, 0xff887c, 0xffcb9f, 0xfff6dd);
    private static readonly Glass[] RayPalette = [Pink, Iris, Blue, Pink, Blue, Iris, Pink, Iris, Blue, Pink, Blue, Iris];
    private static readonly Glass[] GapPalette = [Blue, Coral, Pink, Iris, Pink, Blue, Blue, Pink, Iris, Pink, Coral, Blue];
    private static readonly Pen BeadRim = Stroke(Freeze(new SolidColorBrush(Rgb(0xffdfa8))), .34);

    private void BuildBase(DrawingContext dc)
    {
        var metal = Linear(-31, -40, 30, 43, 0x835069, 0xfddfbf, 0xbf7879, 0x835476, 0xffe0aa, 0xe9bcc7, 0x774869);
        // Leave the outer 3 DIP clear for the native dark/light island surface.
        dc.DrawEllipse(Linear(-30, -45, 32, 48, 0x502a46, 0x160e2e, 0x06112e, 0x361533),
            Stroke(metal, .46), default, 48.55, 48.55);
        dc.DrawEllipse(null, Stroke(Solid(0xac6c80), .2), default, 47.38, 47.38);
        dc.DrawEllipse(null, Stroke(metal, .46), default, 46.55, 46.55);
        dc.DrawEllipse(null, Stroke(Solid(0xecc1bd, 132), .18), default, 45.6, 45.6);
        RoseDialTicks.DrawDimTicks(dc, Stroke(Solid(0xc3aac1, 158), .46));
        var accent = Stroke(Solid(0xffc2db), .29);
        for (var i = 0; i < Angles.Length; i++)
        {
            dc.PushTransform(Angles[i]);
            var major = i % 2 == 0;
            var r = major ? .44 : .27;
            dc.DrawEllipse(Solid(major ? Pearl : 0xcf9182), null, new Point(0, -47.55), r, r);
            if (major)
            {
                dc.DrawLine(accent, new Point(-1.58, -47.54), new Point(-.75, -47.54));
                dc.DrawLine(accent, new Point(.75, -47.54), new Point(1.58, -47.54));
            }
            dc.Pop();
        }
        var night = Freeze(new RadialGradientBrush(new GradientStopCollection
        {
            new(Rgb(0x18214a), 0), new(Rgb(0x251338), .33), new(Rgb(0x100d2b), .67), new(Rgb(0x200f32), 1)
        }) { Center = new Point(.42, .49), GradientOrigin = new Point(.42, .49), RadiusX = .64, RadiusY = .64 });
        dc.DrawEllipse(night, Stroke(Solid(0xf9baca, 138), .32), default, 39.25, 39.25);
        dc.DrawEllipse(null, Stroke(Solid(0xffdaaf, 202), .23), default, 38.55, 38.55);
        Stars(dc, 95, 133, 38, 23.5);

        // Keep an unlit copy behind the partial pane so the rest of its outline survives.
        for (var i = 0; i < Count; i++)
        {
            dc.PushTransform(Angles[i * 2 + 1]);
            dc.PushOpacity(.36);
            dc.DrawDrawing(_gaps[i]);
            dc.Pop();
            dc.Pop();
            dc.PushTransform(Angles[i * 2]);
            dc.PushOpacity(.42);
            dc.DrawDrawing(_rays[i]);
            dc.Pop();
            dc.Pop();
        }
    }

    private static void BuildRay(DrawingContext dc, Glass c)
    {
        var arch = Shape("M0,-19 C-1.8,-22.2 -6.1,-24.9 -5.75,-29.4 Q-5.53,-33 0,-38.1 Q5.53,-33 5.75,-29.4 C6.1,-24.9 1.8,-22.2 0,-19Z");
        var spire = Shape("M0,-20.7 Q-3.4,-26 -3.45,-29.2 Q-3.2,-32.2 0,-36.3 Q3.2,-32.2 3.45,-29.2 Q3.4,-26 0,-20.7Z");
        var metal = Linear(-5, -24, 4, -37, 0xd0766c, 0xfff5bb, 0xffd6c2, 0xfdf4d9);
        Glow(dc, 0, -31.5, 10, c.Live, .43);
        Glow(dc, 0, -35, 6, c.Sky, .27);
        dc.DrawGeometry(Linear(0, -22, 0, -39, c.Shadow, c.Live, c.Deep, c.Sky), Stroke(Solid(Ink), 1.26), arch);
        dc.DrawGeometry(null, Stroke(metal, .47), arch);
        for (var k = -1; k <= 1; k += 2)
        {
            dc.PushTransform(new ScaleTransform(k, 1));
            dc.DrawGeometry(Solid(k > 0 ? c.Deep : c.Sky), null, Shape("M0,-37.9 Q5.65,-32.6 5.61,-29.25 L3.2,-30.25Z"));
            dc.DrawGeometry(Solid(k > 0 ? c.Live : c.Deep), null, Shape("M5.61,-29.25 Q5.5,-26 1,-21 L3.2,-30.25Z"));
            dc.DrawGeometry(Solid(k > 0 ? c.Sky : c.Live), null, Shape("M.9,-21.7 Q4.95,-26 5.61,-29.25 L3.4,-27.8Z"));
            dc.DrawGeometry(null, Stroke(Solid(0xffedd1, 170), .23), Shape("M0,-37.8 L3.8,-31.2 5.55,-29.4"));
            dc.Pop();
        }
        dc.DrawGeometry(Linear(0, -21, 0, -36, c.Deep, c.Sky, c.Live, c.Shadow), Stroke(Solid(Ink), 1.02), spire);
        dc.DrawGeometry(null, Stroke(Solid(Gilt), .34), spire);
        dc.DrawGeometry(Solid(c.Shine), null, Shape("M0,-35.9 L-2.95,-30 .08,-32.6 Z M3.16,-29.3 L0,-21.8 .55,-27Z"));
        dc.DrawGeometry(Solid(c.Live), null, Shape("M0,-35.9 L3.07,-29.6 .08,-32.6Z"));
        dc.DrawGeometry(Solid(c.Deep), null, Shape("M-3.16,-29.3 L0,-21.8 -.55,-27Z"));
        dc.DrawGeometry(Linear(0, -33, 0, -24, c.Shadow, c.Deep, c.Live), Stroke(Solid(c.Shine), .32),
            Shape("M0,-33.1 L1.72,-29.1 0,-24.3 -1.72,-29.1Z"));
        dc.PushTransform(new ScaleTransform(.5, 1));
        Star(dc, 0, -29.05, 2.5, c.Shine);
        dc.Pop();
        Glow(dc, 0, -29, 3.2, c.Sky, .42);
    }

    private static void BuildGap(DrawingContext dc, Glass c)
    {
        var leaf = Shape("M0,-22 C-1,-24.6 -3.85,-27.45 -2.4,-30.4 Q-1.45,-32.6 0,-36.9 Q1.45,-32.6 2.4,-30.4 C3.85,-27.45 1,-24.6 0,-22Z");
        dc.DrawGeometry(Linear(0, -22, 0, -36, c.Deep, c.Live, c.Shadow, c.Live), Stroke(Solid(Ink), 1.05), leaf);
        dc.DrawGeometry(null, Stroke(Solid(0xffdeb5), .34), leaf);
        dc.DrawGeometry(Solid(c.Sky), null, Shape("M0,-23 L-2.35,-29.9 0,-28.6Z"));
        dc.DrawGeometry(Solid(c.Shadow), null, Shape("M0,-23 L2.35,-29.9 0,-28.6Z"));
        dc.DrawGeometry(Solid(c.Shine), null, Shape("M0,-36 L-2.35,-29.9 0,-30.8Z"));
        dc.DrawGeometry(Solid(c.Live), null, Shape("M0,-36 L2.35,-29.9 0,-30.8Z"));
        dc.PushTransform(new MatrixTransform(1.67, 0, 0, 2.55, 0, -29.9));
        dc.DrawGeometry(Solid(c.Live), Stroke(Solid(Gilt), .115), Shape("M0,-1 L.74,0 0,1 -.74,0Z"));
        dc.DrawGeometry(Solid(c.Shine), null, Shape("M0,-1 L-.74,0 -.14,-.1Z"));
        dc.DrawGeometry(Solid(c.Sky), null, Shape("M0,-1 L-.14,-.1 .74,0Z"));
        dc.DrawGeometry(Solid(c.Deep), null, Shape("M0,1 L.74,0 -.14,-.1Z"));
        dc.DrawGeometry(Solid(c.Shadow), null, Shape("M0,1 L-.14,-.1 -.74,0Z"));
        dc.Pop();
    }

    private static void BuildBead(DrawingContext dc, int color)
    {
        var center = new Point(0, -36.6);
        var glass = Freeze(new RadialGradientBrush(new GradientStopCollection
        {
            new(Colors.White, 0), new(Rgb(color), .5), new(Rgb(0x591c56), 1)
        }) { GradientOrigin = new Point(.38, .31), RadiusX = .67, RadiusY = .67 });
        dc.DrawEllipse(Solid(Ink), Stroke(Solid(0xffce9f), .25), center, 1.48, 1.48);
        dc.DrawEllipse(glass, null, center, 1.26, 1.26);
        Glow(dc, 0, -36.6, 3.28, color, .35);
    }
}
