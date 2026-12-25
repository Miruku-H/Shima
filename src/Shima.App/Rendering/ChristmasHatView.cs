using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>A tiny wool hat. Its immutable drawing is shared by every scale and shape of the island.</summary>
public sealed class ChristmasHatView : FrameworkElement
{
    // The middle of the fur band sits directly on the pill outline.
    internal const double AnchorX = 14, AnchorY = 10.6;
    private static readonly Lazy<DrawingGroup> Artwork = new(DrawHat);

    protected override void OnRender(DrawingContext dc) => dc.DrawDrawing(Artwork.Value);

    private static SolidColorBrush Solid(uint argb) => new(Color.FromArgb(
        (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    private static LinearGradientBrush Satin(Point start, Point end, params (double Offset, uint Argb)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (offset, argb) in stops)
            brush.GradientStops.Add(new GradientStop(Solid(argb).Color, offset));
        return brush;
    }

    private static DrawingGroup DrawHat()
    {
        var wool = new DrawingGroup();
        using (var dc = wool.Open())
        {
            // Hand-cut silhouette. The overhanging tip rolls back over the dark inner fold.
            var crown = Geometry.Parse("M4.1,5.8 C10.3,1.4 17.2,-.8 23.9,1.8 C30,4.1 31.5,9.4 32.7,16.6 L30.3,18 Q27.2,11 24.4,10 C24.5,13.8 23,17.9 20,21.1 Q14.8,11.2 4.1,5.8Z");
            dc.DrawGeometry(Satin(new(.27,0), new(.64,.85),
                (0,0xFFFF805B), (.2,0xFFFF4439), (.44,0xFFE41730), (.78,0xFFB20829), (1,0xFF790F29)),
                new Pen(Solid(0xB28E1622),.48), crown);
            dc.PushClip(crown);
            void Fold(uint color, string path) => dc.DrawGeometry(Solid(color), null, Geometry.Parse(path));
            Fold(0xA17D082B,"M13,15 C18,13 25,9 21.5,4.4 Q28,7 30,17 L24,23Z");
            Fold(0xFFE62C35,"M20.5,4 C25,5.6 29.6,10 32.4,18 L29.7,18 C28,12.3 23.3,10.2 20.5,4Z");
            Fold(0xB9FF9B73,"M6,5.9 Q13.7,-.2 22,1.8 Q14.8,1.7 9,6.6Z");
            Fold(0x52FFAD7F,"M10,8.2 Q14.4,3.9 18.7,3.4 Q15.1,5.2 13,10Z");
            Fold(0x68FF6054,"M16.6,12.6 Q20.5,9.2 21.7,6.1 Q21.3,11.4 19.4,15.7Z");
            Fold(0x93FFAF85,"M24,2.5 Q30,4.0 31.8,13.7 Q29,5.5 24,2.5Z");

            // Fine paired stitches follow each fold. Deterministic and drawn only once.
            var lightThread = new Pen(Solid(0x3BFFE5C8), .27);
            var darkThread = new Pen(Solid(0x321D0010), .26);
            for (var row = 0; row < 13; row++)
            for (var col = 0; col < 20; col++)
            {
                double y = 1.25 + row * 1.29;
                double x = 3.5 + col * 1.62 + Math.Sin(y * .26 + col * .28) * .85;
                double lean = Math.Clamp((x - 20) * .043, -.5, .48);
                var tip = new Point(x + lean, y + .79);
                dc.DrawLine(lightThread, new Point(x - .46, y), tip);
                dc.DrawLine(darkThread, tip, new Point(x + .46, y));
            }
            dc.Pop();

            // A 24-DIP reference arc spans 14°..66°. The pile overlaps both sides
            // of the island edge so no sliver of desktop shows through when the radius changes.
            var band = Geometry.Parse("M4.4,5.7 A24,24 0 0 1 20.5,19.2");
            void Trim(Brush brush, double width) => dc.DrawGeometry(null,
                new Pen(brush,width) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round }, band);
            dc.PushTransform(new TranslateTransform(-.33,.76));
            Trim(Solid(0x60231524), 6.35);
            dc.Pop();
            Trim(Solid(0x96513B46), 6.9);
            Trim(Solid(0xFFF1E9DD), 6.25);
            var tuft = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromRgb(255,255,252),0), new(Color.FromRgb(255,248,231),.54),
                new(Color.FromRgb(213,201,206),1)
            }) { GradientOrigin = new Point(.34,.2), Center = new Point(.35,.27), RadiusX=.76, RadiusY=.76 };
            var fiber = new Pen(Solid(0xBCFFF8E6),.43) { EndLineCap=PenLineCap.Round };
            for (int i = 0; i <= 16; i++)
            {
                var a = (14 + (52.0 * i / 16)) * Math.PI / 180;
                var n = new Vector(Math.Sin(a),-Math.Cos(a));
                var c = new Point(AnchorX - 15.427, AnchorY + 18.385) + n * 24;
                var size = 2.93 + .26 * Math.Cos(2.5*i);
                dc.DrawEllipse(tuft,null,c,size,size);
                dc.DrawLine(fiber,c + n*2.5, c + n*(size+.45) + new Vector(.22,-.12));
            }
            // Band highlights and loose fibers sit over the contiguous ivory undercoat.
            var fluff = new Pen(Solid(0xAEFFFFFC),1.12) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
            dc.DrawGeometry(null,fluff,Geometry.Parse("M3.6,4.4 C10.7,5.7 18.2,11.1 21.2,18.6"));
            var pom = new Point(32.1,17.9);
            dc.DrawEllipse(Solid(0x8C422036),null,pom+new Vector(0,.47),4.61,4.61);
            for (int i=0;i<17;i++)
            {
                var a = i * Math.Tau / 17;
                var normal = new Vector(Math.Cos(a),Math.Sin(a));
                dc.DrawEllipse(tuft,null,pom+normal*(3.36+.24*Math.Sin(i*2.4)),1.29,1.23);
            }
            dc.DrawEllipse(tuft,null,pom,4.02,4.02);
            dc.DrawEllipse(Solid(0xBFFFFFFF),null,pom+new Vector(-1.26,-1.47),1.63,1.24);
        }
        wool.Freeze();
        return wool;
    }
}
