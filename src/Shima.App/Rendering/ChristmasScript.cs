using System.Windows;
using System.Windows.Media;
using static Shima.Rendering.Calligraphy;

namespace Shima.Rendering;

public sealed partial class ShimaUpdateView
{
    private static readonly Lazy<Pen> CandleInk = new(() =>
        CreateFrozenRoundPen(CreateFrozenBrush(Color.FromRgb(255, 232, 181)), 2.24));
    private static readonly Lazy<Pen> HollyInk = new(() =>
        CreateFrozenRoundPen(CreateFrozenBrush(Color.FromRgb(151, 30, 48)), 2.24));
    private static readonly Lazy<CalligraphySet> ChristmasScript = new(BuildChristmasScript);

    // Original continuous pen paths. Explicit cubic segments keep the live tip and the final ink identical.
    private static CalligraphySet BuildChristmasScript()
    {
        var strokes = new List<(PathFigure Figure, double PauseAfter)>();
        void Ink(double x, double y, double pause, params double[] c)
        {
            var fig = new PathFigure { StartPoint = new Point(x,y), IsFilled = false };
            for (int i = 0; i < c.Length; i += 6)
                fig.Segments.Add(new BezierSegment(new Point(c[i],c[i+1]),
                    new Point(c[i+2],c[i+3]), new Point(c[i+4],c[i+5]), true));
            strokes.Add((fig,pause));
        }

        // Merry
        Ink(1,15,3, -1,8,9,1,15,3, 14,10,8,24,5,30, 11,20,19,7,26,3,
            24,12,19,22,18,29, 24,18,34,4,39,3, 37,10,26,37,41,26);
        Ink(40,26,2, 49,24,54,13,47,16, 40,19,37,35,51,27,
            55,24,57,19,58,15, 54,19,58,20,64,17, 60,24,59,35,68,26,
            71,23,73,18,74,15, 70,19,74,20,80,17, 76,25,75,35,85,25,
            87,22,89,17,89,16, 79,36,93,31,100,16, 97,28,92,44,84,42,
            76,40,97,30,104,24);
        // Christmas
        Ink(132,12,4, 144,-3,124,0,116,16, 107,35,128,36,139,19);
        Ink(136,29,2, 141,11,151,-3,151,5, 151,11,145,17,139,21,
            146,14,153,13,150,21, 145,34,155,30,162,15, 158,20,162,20,168,17,
            163,27,165,37,177,16, 170,32,177,34,190,15, 187,20,197,28,186,30,
            180,31,181,25,185,28, 192,32,199,20,205,7, 197,23,192,38,208,23);
        Ink(195,15,3, 200,14,206,14,211,13);
        Ink(179,10,3, 179,9,179.5,9,180,9);
        Ink(207,24,0, 211,15,216,12,211,29, 216,18,226,7,220,28,
            225,17,234,9,231,23, 228,32,234,30,239,23,
            245,10,255,17,249,18, 245,12,236,24,239,29, 244,33,250,21,252,16,
            246,33,254,34,266,15, 263,20,273,29,262,30, 256,30,257,25,261,28,
            265,31,272,27,276,22);
        return CompileCalligraphySet(strokes, .94, CandleInk.Value, TargetPillWidth / 2, 36);
    }

    private static readonly Lazy<Geometry> ChristmasStar = new(() =>
    {
        var star = Geometry.Parse("M0,-7 Q.5,-.7 5.5,0 Q.5,.7 0,7 Q-.5,.7 -5.5,0 Q-.5,-.7 0,-7Z");
        star.Freeze();
        return star;
    });

    private void RenderChristmasStars(DrawingContext dc, double t)
    {
        var ink = _isLightSurface ? HollyInk.Value.Brush : CandleInk.Value.Brush;
        void Spark(double x, double y, double size, double start)
        {
            var phase = Math.Clamp((t-start)/.48, 0, 1);
            if (phase <= 0) return;
            double k = size * (phase + .38 * Math.Sin(phase * Math.PI));
            dc.PushTransform(new MatrixTransform(k,0,0,k,x,y));
            dc.DrawGeometry(ink, null, ChristmasStar.Value);
            dc.Pop();
        }
        Spark(26,33,1, .35);
        Spark(32,24,.41,.52);
        Spark(310,34,1.04,1.77);
        Spark(316,24,.5,1.96);
    }
}
