using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>Shared arc-length sampling and pen lifts for boot and version greetings.</summary>
internal static class Calligraphy
{
    internal readonly record struct SampledStroke(
        Point[] Points,
        double[] CumLengths,
        double Length,
        double StartDist,
        double EndDist);

    internal sealed record CalligraphySet(
        PathGeometry FullGeometry,
        Geometry WidenedClip,
        Rect ClipBounds,
        SampledStroke[] Strokes,
        double TotalVirtualLength,
        Rect BoundsInTargetPill);

    internal static CalligraphySet CompileCalligraphySet(
        List<(PathFigure Figure, double PauseAfter)> rawStrokes,
        double scale,
        Pen measureRenderPen,
        double centerX, double centerY)
    {
        var rawFigures = new PathFigureCollection(rawStrokes.Count);
        foreach (var (fig, _) in rawStrokes) rawFigures.Add(fig);
        var rawGeo = new PathGeometry(rawFigures);
        var tinyPen = new Pen(Brushes.Black, 0.01);
        tinyPen.Freeze();
        var rawBounds = rawGeo.GetRenderBounds(tinyPen);

        var matrix = Matrix.Identity;
        matrix.Translate(-rawBounds.Left - (rawBounds.Width * 0.5), -rawBounds.Top - (rawBounds.Height * 0.5));
        matrix.Scale(scale, scale);
        matrix.Translate(centerX, centerY);

        var fullFigures = new PathFigureCollection(rawStrokes.Count);
        var sampled = new SampledStroke[rawStrokes.Count];
        var virtualCursor = 0.0;
        const int stepsPerCubic = 32;

        for (var sIdx = 0; sIdx < rawStrokes.Count; sIdx++)
        {
            var (rawFig, pauseAfter) = rawStrokes[sIdx];
            var fullFig = new PathFigure
            {
                StartPoint = matrix.Transform(rawFig.StartPoint),
                IsClosed = false,
                IsFilled = false,
            };

            var pts = new List<Point>(128);
            var cur = fullFig.StartPoint;
            pts.Add(cur);

            foreach (var seg in rawFig.Segments)
            {
                if (seg is BezierSegment bz)
                {
                    var p0 = cur;
                    var p1 = matrix.Transform(bz.Point1);
                    var p2 = matrix.Transform(bz.Point2);
                    var p3 = matrix.Transform(bz.Point3);
                    fullFig.Segments.Add(new BezierSegment(p1, p2, p3, isStroked: true));

                    for (var step = 1; step <= stepsPerCubic; step++)
                    {
                        var u = step / (double)stepsPerCubic;
                        var inv = 1.0 - u;
                        var inv2 = inv * inv;
                        var u2 = u * u;
                        var x = (inv2 * inv * p0.X)
                            + (3.0 * inv2 * u * p1.X)
                            + (3.0 * inv * u2 * p2.X)
                            + (u2 * u * p3.X);
                        var y = (inv2 * inv * p0.Y)
                            + (3.0 * inv2 * u * p1.Y)
                            + (3.0 * inv * u2 * p2.Y)
                            + (u2 * u * p3.Y);
                        AppendDistinctPoint(pts, new Point(x, y));
                    }

                    cur = p3;
                }
            }

            fullFigures.Add(fullFig);

            var ptArr = pts.ToArray();
            var cum = new double[ptArr.Length];
            var acc = 0.0;
            for (var i = 1; i < ptArr.Length; i++)
            {
                var dx = ptArr[i].X - ptArr[i - 1].X;
                var dy = ptArr[i].Y - ptArr[i - 1].Y;
                acc += Math.Sqrt((dx * dx) + (dy * dy));
                cum[i] = acc;
            }

            var startDist = virtualCursor;
            var endDist = startDist + acc;
            sampled[sIdx] = new SampledStroke(ptArr, cum, acc, startDist, endDist);
            virtualCursor = endDist + pauseAfter;
        }

        var fullGeo = new PathGeometry(fullFigures);
        fullGeo.Freeze();
        var renderedBounds = fullGeo.GetRenderBounds(measureRenderPen);

        Geometry widenedClip;
        try
        {
            widenedClip = fullGeo.GetWidenedPathGeometry(measureRenderPen, 0.25, ToleranceType.Absolute);
            if (widenedClip.CanFreeze) widenedClip.Freeze();
        }
        catch (Exception ex)
        {
            Shima.Core.Diag.RecordSwallowed("Calligraphy", ex);
            widenedClip = new RectangleGeometry(renderedBounds);
            widenedClip.Freeze();
        }

        var clipBounds = widenedClip.Bounds;
        if (clipBounds.IsEmpty) clipBounds = renderedBounds;

        return new CalligraphySet(fullGeo, widenedClip, clipBounds, sampled, virtualCursor, renderedBounds);
    }

    private static void AppendDistinctPoint(List<Point> pts, Point candidate)
    {
        if (pts.Count == 0)
        {
            pts.Add(candidate);
            return;
        }

        var last = pts[^1];
        var dx = candidate.X - last.X;
        var dy = candidate.Y - last.Y;
        if ((dx * dx) + (dy * dy) > 1e-8)
            pts.Add(candidate);
    }

    internal static StreamGeometry? BuildPartialGeometry(
        CalligraphySet set,
        double revealedVirtualDist,
        out Point tipPoint,
        out bool tipActive)
    {
        tipPoint = default;
        tipActive = false;

        if (revealedVirtualDist <= 0.001 || set.Strokes.Length == 0)
            return null;

        var sg = new StreamGeometry();
        var anyDrawn = false;
        using (var ctx = sg.Open())
        {
            for (var s = 0; s < set.Strokes.Length; s++)
            {
                var stroke = set.Strokes[s];
                if (revealedVirtualDist <= stroke.StartDist || stroke.Points.Length < 2)
                    break;

                anyDrawn = true;
                var rawLocal = revealedVirtualDist - stroke.StartDist;
                var isDrawingThisStroke = rawLocal < stroke.Length;
                var localDist = Math.Min(stroke.Length, rawLocal);
                var endPt = EmitPartialStroke(ctx, stroke.Points, stroke.CumLengths, localDist);
                if (isDrawingThisStroke)
                {
                    tipPoint = endPt;
                    tipActive = true;
                }
            }
        }

        if (!anyDrawn) return null;
        sg.Freeze();
        return sg;
    }

    private static Point EmitPartialStroke(
        StreamGeometryContext ctx,
        Point[] points,
        double[] cumLengths,
        double revealedLen)
    {
        var lo = 0;
        var hi = cumLengths.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (cumLengths[mid] <= revealedLen)
                lo = mid;
            else
                hi = mid - 1;
        }

        ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
        for (var i = 1; i <= lo; i++)
            ctx.LineTo(points[i], isStroked: true, isSmoothJoin: true);

        var tip = points[lo];
        if (lo < points.Length - 1)
        {
            var segStartLen = cumLengths[lo];
            var segEndLen = cumLengths[lo + 1];
            var segLen = segEndLen - segStartLen;
            if (segLen > 1e-6 && revealedLen > segStartLen)
            {
                var frac = Math.Clamp((revealedLen - segStartLen) / segLen, 0.0, 1.0);
                var a = points[lo];
                var b = points[lo + 1];
                tip = new Point(a.X + ((b.X - a.X) * frac), a.Y + ((b.Y - a.Y) * frac));
                ctx.LineTo(tip, isStroked: true, isSmoothJoin: true);
            }
        }

        return tip;
    }
}
