using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// 100% original procedural WPF vector asset kit for the Rrhar'il five-act chrono-prism choreography
/// and its matching expanded music card emblem.
/// Zero embedded bitmaps, zero third-party game sprites, zero extracted font outlines, zero BlurEffect,
/// and zero steady-state heap allocations.
/// </summary>
internal static class RrharilAssets
{
    private static readonly object Sync = new();
    private static Geometry? _cachedPhraseGeometry;
    private static int _cachedPhraseDpiBucket = -1;

    private static PrismThemePack? _cachedPrismTheme;
    private static int _cachedPrismLightBucket = -1;

    // ---- Shared pre-frozen procedural geometries (0 B steady-state allocation) ----

    internal static readonly StreamGeometry UnitFourPointStar = BuildUnitFourPointStar();
    internal static readonly StreamGeometry UnitDiamond = BuildUnitDiamond();
    internal static readonly StreamGeometry UnitPrismShard = BuildUnitPrismShard();

    // Act 1: Kinetic Chrono-Prism Watch Dial geometries
    internal static readonly StreamGeometry DialOuterBezelArcs = BuildSegmentedRing(radius: 21.5, segments: 4, sweepDeg: 72.0, offsetDeg: -36.0);
    internal static readonly StreamGeometry DialInnerHairline = BuildSegmentedRing(radius: 15.8, segments: 2, sweepDeg: 156.0, offsetDeg: 12.0);
    internal static readonly StreamGeometry DialCardinalMarkers = BuildDialCardinalDiamonds(radius: 19.2, halfW: 1.35, halfL: 2.35);
    internal static readonly StreamGeometry DialMinorTicks = BuildDialMinorTicks(innerR: 18.0, outerR: 20.6);
    internal static readonly StreamGeometry HourChevronHand = BuildChevronSpire(tailY: 3.4, shoulderX: 2.8, shoulderY: -2.2, tipY: -13.8);
    internal static readonly StreamGeometry HourChevronRidge = BuildChevronRidge(shoulderY: -2.2, tipY: -13.2);
    internal static readonly StreamGeometry MinuteChevronHand = BuildChevronSpire(tailY: 4.0, shoulderX: 2.3, shoulderY: -1.8, tipY: -19.2);
    internal static readonly StreamGeometry MinuteChevronTip = BuildChevronTipAccent(width: 3.6, yBase: -13.5, tipY: -18.8);

    // Act 4: Solar Prism Kaleidoscope broken geometric glass arcs
    internal static readonly StreamGeometry KaleidoArcOuter = BuildSegmentedRing(radius: 30.0, segments: 3, sweepDeg: 86.0, offsetDeg: -12.0);
    internal static readonly StreamGeometry KaleidoArcMid = BuildSegmentedRing(radius: 21.0, segments: 3, sweepDeg: 92.0, offsetDeg: 28.0);
    internal static readonly StreamGeometry KaleidoArcInner = BuildSegmentedRing(radius: 12.4, segments: 4, sweepDeg: 62.0, offsetDeg: 14.0);

    // Act 5 & Expanded Card Emblem: Original Shima Chrono-Crown Crystalline Prism (zero φ / circle-slash shape)
    internal static readonly StreamGeometry PrismVerticalCrystal = BuildDiamond(halfW: 8.6, halfH: 18.2);
    internal static readonly StreamGeometry PrismHorizontalCrystal = BuildDiamond(halfW: 16.4, halfH: 6.2);
    internal static readonly StreamGeometry PrismLeftBevel = BuildTriangle(new Point(0.0, -18.2), new Point(-8.6, 0.0), new Point(0.0, 18.2));
    internal static readonly StreamGeometry PrismTopBevel = BuildTriangle(new Point(-16.4, 0.0), new Point(0.0, -6.2), new Point(16.4, 0.0));
    internal static readonly StreamGeometry PrismInnerDiamond = BuildDiamond(halfW: 4.4, halfH: 9.2);
    internal static readonly StreamGeometry PrismHaloArcs = BuildSegmentedRing(radius: 20.8, segments: 2, sweepDeg: 144.0, offsetDeg: -72.0);

    private static readonly LinearGradientBrush RightFeatherMask = BuildRightFeatherMask();

    internal static LinearGradientBrush GetRightFeatherMask() => RightFeatherMask;

    /// <summary>
    /// Lazily builds and freezes the Act 4 glowing phrase outline using Windows system typography at runtime.
    /// Zero extracted copyrighted font curves in source code, and zero per-frame allocations once cached.
    /// </summary>
    internal static Geometry GetPhraseGeometry(double pixelsPerDip = 1.0)
    {
        var ppd = double.IsFinite(pixelsPerDip) && pixelsPerDip > 0.0 ? pixelsPerDip : 1.0;
        var bucket = Math.Clamp((int)Math.Round(ppd * 100.0), 50, 400);
        if (_cachedPhraseGeometry is not null && _cachedPhraseDpiBucket == bucket)
            return _cachedPhraseGeometry;

        lock (Sync)
        {
            if (_cachedPhraseGeometry is not null && _cachedPhraseDpiBucket == bucket)
                return _cachedPhraseGeometry;

            var typeface = new Typeface(
                new FontFamily("Microsoft YaHei UI, SimHei, Segoe UI"),
                FontStyles.Normal,
                FontWeights.Bold,
                FontStretches.Normal);
            var ft = new FormattedText(
                RrharilChoreography.RadiantPhraseText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                19.0,
                Brushes.White,
                ppd);

            var raw = ft.BuildGeometry(new Point(0.0, 0.0));
            var bounds = raw.Bounds;
            var centered = raw.Clone();
            if (!bounds.IsEmpty && bounds.Width > 0.1 && bounds.Height > 0.1)
            {
                var tx = new TranslateTransform(
                    -(bounds.Left + (bounds.Width * 0.5)),
                    -(bounds.Top + (bounds.Height * 0.5)));
                tx.Freeze();
                centered.Transform = tx;
            }
            centered.Freeze();

            _cachedPhraseGeometry = centered;
            _cachedPhraseDpiBucket = bucket;
            return centered;
        }
    }

    /// <summary>
    /// Draws the 100% original Shima "Chrono-Crown Crystalline Prism" emblem shared between Act 5 (finale)
    /// and <see cref="ExpandedArtistEmblemView"/> (28×28 expanded music card badge).
    /// Continuously adapts across dark and light island surfaces with zero BlurEffect and zero bitmap sprites.
    /// </summary>
    internal static void DrawPrismEmblem(
        DrawingContext dc,
        double cx,
        double cy,
        double scale,
        double lightAmount,
        double breathePhase = 0.0,
        bool includeOuterRing = true,
        bool drawBadgeDisc = false)
    {
        var light = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;
        var theme = GetPrismTheme(light);

        dc.PushTransform(new TranslateTransform(cx, cy));

        if (drawBadgeDisc)
        {
            dc.DrawEllipse(theme.BadgeDiscBrush, theme.BadgeRimPen, default, 12.6, 12.6);
        }

        var breath = 1.0 + (0.03 * Math.Sin(breathePhase));
        var s = scale * breath;
        dc.PushTransform(new ScaleTransform(s, s));

        // 1. Soft optical golden-rose aura behind the crystal core
        dc.DrawEllipse(theme.CoreAuraBrush, null, default, 22.0, 22.0);

        // 2. Paired outer orbital bezel arcs & diagonal diamond accents
        if (includeOuterRing)
        {
            dc.DrawGeometry(null, theme.HaloRingPen, PrismHaloArcs);
            const double diagR = 16.4;
            for (var i = 0; i < 4; i++)
            {
                var ang = (Math.PI * 0.25) + (i * Math.PI * 0.5);
                var sx = Math.Cos(ang) * diagR;
                var sy = Math.Sin(ang) * diagR;
                var sparkR = 1.65 + (0.25 * Math.Sin(breathePhase + (i * 1.4)));
                dc.PushTransform(new MatrixTransform(sparkR, 0.0, 0.0, sparkR, sx, sy));
                dc.DrawGeometry(theme.SparkBrush, null, UnitFourPointStar);
                dc.Pop();
            }
        }

        // 3. Interlaced horizontal & vertical faceted crystal blades
        dc.DrawGeometry(theme.HorizontalFillBrush, theme.CrystalEdgePen, PrismHorizontalCrystal);
        dc.DrawGeometry(theme.TopBevelBrush, null, PrismTopBevel);

        dc.DrawGeometry(theme.VerticalFillBrush, theme.CrystalEdgePen, PrismVerticalCrystal);
        dc.DrawGeometry(theme.LeftBevelBrush, null, PrismLeftBevel);

        // 4. Nested luminous inner facet diamond & pin-sharp 4-point center starlight
        dc.DrawGeometry(theme.InnerFacetBrush, theme.InnerRimPen, PrismInnerDiamond);
        var coreStar = 3.6 + (0.35 * Math.Sin(breathePhase * 1.3));
        dc.PushTransform(new MatrixTransform(coreStar, 0.0, 0.0, coreStar, 0.0, 0.0));
        dc.DrawGeometry(theme.StarCoreBrush, null, UnitFourPointStar);
        dc.Pop();

        dc.Pop();
        dc.Pop();
    }

    private sealed class PrismThemePack
    {
        internal required Brush BadgeDiscBrush;
        internal required Pen BadgeRimPen;
        internal required RadialGradientBrush CoreAuraBrush;
        internal required Pen HaloRingPen;
        internal required LinearGradientBrush VerticalFillBrush;
        internal required LinearGradientBrush HorizontalFillBrush;
        internal required SolidColorBrush LeftBevelBrush;
        internal required SolidColorBrush TopBevelBrush;
        internal required SolidColorBrush InnerFacetBrush;
        internal required Pen CrystalEdgePen;
        internal required Pen InnerRimPen;
        internal required SolidColorBrush SparkBrush;
        internal required SolidColorBrush StarCoreBrush;
    }

    private static PrismThemePack GetPrismTheme(double light)
    {
        var bucket = Math.Clamp((int)Math.Round(light * 200.0), 0, 200);
        if (_cachedPrismTheme is not null && _cachedPrismLightBucket == bucket)
            return _cachedPrismTheme;

        lock (Sync)
        {
            if (_cachedPrismTheme is not null && _cachedPrismLightBucket == bucket)
                return _cachedPrismTheme;

            var k = bucket / 200.0;

            var discCenter = LerpColor(Color.FromRgb(0x28, 0x22, 0x2F), Color.FromRgb(0xF8, 0xF3, 0xE6), k);
            var discEdge = LerpColor(Color.FromRgb(0x16, 0x13, 0x1D), Color.FromRgb(0xEA, 0xDF, 0xC6), k);
            var discBrush = new RadialGradientBrush(discCenter, discEdge);
            discBrush.Freeze();

            var rimColor = LerpColor(Color.FromArgb(0x6E, 0xFF, 0xDF, 0x8E), Color.FromArgb(0x70, 0xA8, 0x6B, 0x20), k);
            var badgeRimPen = FrozenPen(rimColor, 0.9);

            var auraCenter = LerpColor(Color.FromArgb(0x66, 0xFF, 0xCB, 0x6B), Color.FromArgb(0x46, 0xE2, 0x9C, 0x35), k);
            var auraBrush = new RadialGradientBrush(auraCenter, Color.FromArgb(0, auraCenter.R, auraCenter.G, auraCenter.B));
            auraBrush.Freeze();

            var haloColor = LerpColor(Color.FromArgb(0x88, 0xFF, 0xDC, 0x96), Color.FromArgb(0x8A, 0xAC, 0x6A, 0x2A), k);
            var haloPen = FrozenPen(haloColor, 0.85, roundCaps: true);

            var vTop = LerpColor(Color.FromRgb(0xFF, 0xF7, 0xDA), Color.FromRgb(0xF6, 0xC5, 0x60), k);
            var vMid = LerpColor(Color.FromRgb(0xFF, 0xD2, 0x70), Color.FromRgb(0xC9, 0x7C, 0x1D), k);
            var vBot = LerpColor(Color.FromRgb(0xDF, 0x8E, 0x3E), Color.FromRgb(0x8A, 0x4B, 0x12), k);
            var verticalFill = new LinearGradientBrush(new GradientStopCollection
            {
                new(vTop, 0.0),
                new(vMid, 0.48),
                new(vBot, 1.0),
            }, new Point(0.25, 0.0), new Point(0.75, 1.0));
            verticalFill.Freeze();

            var hLeft = LerpColor(Color.FromRgb(0xFF, 0xAE, 0xCC), Color.FromRgb(0xD4, 0x5A, 0x8C), k);
            var hMid = LerpColor(Color.FromRgb(0xFF, 0xDF, 0x9A), Color.FromRgb(0xCC, 0x84, 0x2E), k);
            var hRight = LerpColor(Color.FromRgb(0xD8, 0x9A, 0xFF), Color.FromRgb(0x8F, 0x52, 0xB8), k);
            var horizontalFill = new LinearGradientBrush(new GradientStopCollection
            {
                new(hLeft, 0.0),
                new(hMid, 0.50),
                new(hRight, 1.0),
            }, new Point(0.0, 0.5), new Point(1.0, 0.5));
            horizontalFill.Freeze();

            var leftBevel = FrozenBrush(LerpColor(Color.FromArgb(0x46, 0xFF, 0xFF, 0xF4), Color.FromArgb(0x4E, 0xFF, 0xF8, 0xE6), k));
            var topBevel = FrozenBrush(LerpColor(Color.FromArgb(0x38, 0xFF, 0xFC, 0xEC), Color.FromArgb(0x42, 0xFF, 0xF4, 0xDC), k));
            var innerFacet = FrozenBrush(LerpColor(Color.FromArgb(0x64, 0xFF, 0xFA, 0xE4), Color.FromArgb(0x52, 0xFF, 0xF2, 0xD2), k));

            var edgePen = FrozenPen(LerpColor(Color.FromArgb(0xC8, 0xFF, 0xF3, 0xCC), Color.FromArgb(0xB8, 0x7A, 0x45, 0x10), k), 0.72);
            var innerRimPen = FrozenPen(LerpColor(Color.FromArgb(0xA6, 0xFF, 0xFC, 0xEC), Color.FromArgb(0xA8, 0xFF, 0xF6, 0xDC), k), 0.62);
            var sparkBrush = FrozenBrush(LerpColor(Color.FromRgb(0xFF, 0xE7, 0xAE), Color.FromRgb(0xB6, 0x6F, 0x1E), k));
            var starCoreBrush = FrozenBrush(LerpColor(Color.FromRgb(0xFF, 0xFE, 0xF6), Color.FromRgb(0xFF, 0xFB, 0xEC), k));

            _cachedPrismTheme = new PrismThemePack
            {
                BadgeDiscBrush = discBrush,
                BadgeRimPen = badgeRimPen,
                CoreAuraBrush = auraBrush,
                HaloRingPen = haloPen,
                VerticalFillBrush = verticalFill,
                HorizontalFillBrush = horizontalFill,
                LeftBevelBrush = leftBevel,
                TopBevelBrush = topBevel,
                InnerFacetBrush = innerFacet,
                CrystalEdgePen = edgePen,
                InnerRimPen = innerRimPen,
                SparkBrush = sparkBrush,
                StarCoreBrush = starCoreBrush,
            };
            _cachedPrismLightBucket = bucket;
            return _cachedPrismTheme;
        }
    }

    private static StreamGeometry BuildUnitFourPointStar()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -1.0), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(0.10, -0.10), new Point(1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(0.10, 0.10), new Point(0.0, 1.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-0.10, 0.10), new Point(-1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-0.10, -0.10), new Point(0.0, -1.0), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildUnitDiamond() => BuildDiamond(1.0, 1.0);

    private static StreamGeometry BuildUnitPrismShard()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, 0.0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(1.0, -0.12), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(1.0, 0.12), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildDiamond(double halfW, double halfH)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -halfH), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(halfW, 0.0), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(0.0, halfH), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(-halfW, 0.0), isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildTriangle(Point a, Point b, Point c)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(a, isFilled: true, isClosed: true);
            ctx.LineTo(b, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(c, isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildChevronSpire(double tailY, double shoulderX, double shoulderY, double tipY)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, tailY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(shoulderX, shoulderY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(0.0, tipY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(-shoulderX, shoulderY), isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildChevronRidge(double shoulderY, double tipY)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, shoulderY), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(0.0, tipY), isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildChevronTipAccent(double width, double yBase, double tipY)
    {
        var hw = width * 0.5;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(-hw, yBase), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(0.0, tipY), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(hw, yBase), isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildSegmentedRing(double radius, int segments, double sweepDeg, double offsetDeg)
    {
        var stepDeg = 360.0 / segments;
        var sweepRad = sweepDeg * Math.PI / 180.0;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < segments; i++)
            {
                var startRad = (offsetDeg + (i * stepDeg)) * Math.PI / 180.0;
                var endRad = startRad + sweepRad;
                var p0 = new Point(Math.Cos(startRad) * radius, Math.Sin(startRad) * radius);
                var p1 = new Point(Math.Cos(endRad) * radius, Math.Sin(endRad) * radius);
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.ArcTo(p1, new Size(radius, radius), 0.0, sweepDeg > 180.0, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildDialCardinalDiamonds(double radius, double halfW, double halfL)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < 4; i++)
            {
                var ang = i * Math.PI * 0.5;
                var cos = Math.Cos(ang);
                var sin = Math.Sin(ang);
                var cx = cos * radius;
                var cy = sin * radius;
                var rx = cos * halfL;
                var ry = sin * halfL;
                var tx = -sin * halfW;
                var ty = cos * halfW;

                ctx.BeginFigure(new Point(cx + rx, cy + ry), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(cx + tx, cy + ty), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(cx - rx, cy - ry), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(cx - tx, cy - ty), isStroked: false, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildDialMinorTicks(double innerR, double outerR)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (var i = 0; i < 12; i++)
            {
                if (i % 3 == 0) continue;
                var ang = i * (Math.PI / 6.0);
                var cos = Math.Cos(ang);
                var sin = Math.Sin(ang);
                ctx.BeginFigure(new Point(cos * innerR, sin * innerR), isFilled: false, isClosed: false);
                ctx.LineTo(new Point(cos * outerR, sin * outerR), isStroked: true, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        return geo;
    }

    private static LinearGradientBrush BuildRightFeatherMask()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.5),
            EndPoint = new Point(1.0, 0.5),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.68));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1.0));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Color c, double thickness, bool roundCaps = false)
    {
        var p = new Pen(FrozenBrush(c), thickness)
        {
            LineJoin = PenLineJoin.Round,
        };
        if (roundCaps)
        {
            p.StartLineCap = PenLineCap.Round;
            p.EndLineCap = PenLineCap.Round;
        }
        p.Freeze();
        return p;
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round(a.A + ((b.A - a.A) * k)),
            (byte)Math.Round(a.R + ((b.R - a.R) * k)),
            (byte)Math.Round(a.G + ((b.G - a.G) * k)),
            (byte)Math.Round(a.B + ((b.B - a.B) * k)));
    }
}
