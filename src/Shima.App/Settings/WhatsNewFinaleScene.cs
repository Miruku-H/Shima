using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Shima.Settings;

/// <summary>One immediate-mode drawing surface, with no per-particle controls or animation clocks.</summary>
internal sealed class WhatsNewFinaleScene : FrameworkElement
{
    internal const double DurationMs = 3150;
    private const int Columns = 36, Rows = 28;
    private readonly record struct Fragment(Point Start, Point End, double Delay, double Arc, double Size);
    private readonly record struct Mote(double X, double Y, double Radius, double Phase);

    private readonly BitmapSource _snapshot;
    private readonly Rect _page;
    private readonly double _scale;
    private readonly WhatsNewInscription _art;
    private readonly Fragment[] _fragments = new Fragment[Columns * Rows];
    private readonly Mote[] _motes = new Mote[96];
    private readonly Brush[] _dust = new Brush[32];
    private readonly Brush _shade;
    private readonly Brush _shadow;
    private readonly Brush _light = Halo(0xFFFFFCE3, 0x67FFC26B, 0x00FFA545);
    private readonly Brush _glow = Halo(0x68D77F3E, 0x26D07237, 0x00CB682B);
    private double _ms;

    internal string Caption { get; }
    internal Point Center { get; }

    internal WhatsNewFinaleScene(BitmapSource page, Rect source, Point center, double width, string version, bool light)
    {
        _snapshot = page;
        Center = center;
        Caption = $"Welcome to Shima v{version}";
        _art = new WhatsNewInscription(version, light);
        _shade = light ? Halo(0xFFFFFBEE, 0xF9FFF7E4, 0x00FFF8EB) : Halo(0xFF201723, 0xF019111D, 0x00150E18);
        _shadow = light ? Brushes.White : Brushes.Black;
        _scale = width / 948;
        _page = new Rect((source.X - center.X) / _scale, (source.Y - center.Y) / _scale,
            source.Width / _scale, source.Height / _scale);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);

        var rng = new Random(734);
        var ink = _art.Destinations;
        for (var i = 0; i < _fragments.Length; i++)
        {
            var col = i % Columns;
            var row = i / Columns;
            double u = (col + rng.NextDouble()) / Columns, v = (row + rng.NextDouble()) / Rows;
            // Each mote leaves the moving sheet at the moment the gold rim reaches it.
            var distance = Math.Sqrt((u - 0.5) * (u - 0.5) + (v - 0.5) * (v - 0.5));
            var delay = (0.735 - distance) * 680;
            var sheet = SheetAt(delay);
            var start = new Point(sheet.X + u * sheet.Width, sheet.Y + v * sheet.Height);
            var rank = (col * Rows + rng.Next(Rows)) / (double)_fragments.Length;
            var end = ink[(int)(rank * ink.Length)];
            var arc = (rng.NextDouble() - 0.5) * 90 + (0.5 - v) * 216;
            _fragments[i] = new Fragment(start, end, delay, arc, 0.63 + rng.NextDouble() * 1.36);
        }
        for (var i = 0; i < _dust.Length; i++)
        {
            var alpha = (byte)(255 * i / (_dust.Length - 1));
            _dust[i] = new SolidColorBrush(light
                ? Color.FromArgb(alpha, 169, 98, 25) : Color.FromArgb(alpha, 255, 218, 145));
            _dust[i].Freeze();
        }
        for (var i = 0; i < _motes.Length; i++)
        {
            var angle = rng.NextDouble() * Math.Tau;
            var radius = 0.66 + rng.NextDouble() * 0.55;
            _motes[i] = new Mote(320 * Math.Cos(angle) * radius, 161 * Math.Sin(angle) * radius,
                0.48 + rng.NextDouble() * 0.94, rng.NextDouble() * Math.Tau);
        }
    }

    internal void Seek(double ms)
    {
        _ms = Math.Clamp(ms, 0, DurationMs);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var ms = _ms;
        dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, Center.X, Center.Y));
        if (ms <= 0)
        {
            dc.DrawImage(_snapshot, _page);
            dc.Pop();
            return;
        }

        var arrival = Smooth(ms, 100, 950);
        var exit = Smooth(ms, 2520, DurationMs);
        dc.PushOpacity(arrival * (1 - exit));
        dc.DrawEllipse(_shade, null, default, 470, 284);
        dc.DrawEllipse(_glow, null, default, 350, 109);
        dc.Pop();

        if (ms < 545) DrawPage(dc, ms);
        if (ms < 1450) DrawFragments(dc, ms);
        if (ms > 500)
        {
            DrawMotes(dc, ms, arrival * (1 - exit));
            DrawInscription(dc, ms, exit);
        }
        dc.Pop();
    }

    private Rect SheetAt(double ms)
    {
        var pull = Smooth(ms, 0, 730);
        var w = _page.Width * (1 - 0.37 * pull);
        var h = _page.Height * (1 - 0.88 * pull);
        return new Rect((_page.X + _page.Width / 2) * (1 - pull) - w / 2,
            (_page.Y + _page.Height / 2) * (1 - pull) - h / 2, w, h);
    }

    private void DrawPage(DrawingContext dc, double ms)
    {
        var sheet = SheetAt(ms);
        var radius = 0.735 - ms / 680;
        // Feather only the frozen bitmap for the first half-second. The live row viewports
        // keep their solid edge veils and never acquire a mask or a render target.
        var veil = new RadialGradientBrush
        {
            RadiusX = 1, RadiusY = 1,
            GradientStops =
            {
                new(Colors.White, radius - 0.06),
                new(Colors.Transparent, radius + 0.05)
            }
        };
        var rim = new RadialGradientBrush
        {
            RadiusX = 1, RadiusY = 1,
            GradientStops =
            {
                new(Colors.Transparent, radius - 0.092),
                new(Color.FromArgb(180, 255, 196, 96), radius - 0.014),
                new(Color.FromArgb(255, 255, 249, 217), radius),
                new(Color.FromArgb(100, 255, 159, 59), radius + 0.015),
                new(Colors.Transparent, radius + 0.09)
            }
        };
        veil.Freeze();
        rim.Freeze();
        dc.PushOpacityMask(veil);
        dc.DrawImage(_snapshot, sheet);
        dc.Pop();
        dc.PushOpacity(Smooth(ms, 0, 105) * (1 - Smooth(ms, 290, 545)));
        dc.DrawRoundedRectangle(rim, null, sheet, 19, 19);
        dc.Pop();
    }

    private void DrawFragments(DrawingContext dc, double ms)
    {
        foreach (ref readonly var piece in _fragments.AsSpan())
        {
            var local = ms - piece.Delay;
            if (local < -30 || local > 950) continue;
            var t = Smooth(local, 0, 745);
            var curve = 4 * t * (1 - t);
            var start = piece.Start;
            var end = piece.End;
            var arc = piece.Arc;
            var x = start.X + (end.X - start.X) * t + arc * curve;
            var y = start.Y + (end.Y - start.Y) * t + (start.X - _page.X - _page.Width * 0.5) * curve * 0.16;
            var shine = Smooth(local, -30, 45) * (1 - Smooth(local, 715, 950));
            if (shine < 0.035) continue;
            var r = piece.Size * (1 + 0.35 * curve);
            dc.DrawEllipse(Dust(shine), null, new Point(x, y), r, r);
            if (piece.Size > 1.925)
                dc.DrawEllipse(_light, null, new Point(x, y), 6 * shine, 6 * shine);
            if (curve > 0.05)
            {
                // A taper follows the tangent of the same trajectory.
                var dx = ((end.X - start.X) + 4 * arc * (1 - 2 * t)) * 0.028 * curve;
                var dy = ((end.Y - start.Y) + (start.X - _page.X - _page.Width * 0.5) * 0.64 * (1 - 2 * t)) * 0.028 * curve;
                dc.DrawEllipse(Dust(0.48 * shine), null, new Point(x - dx, y - dy), r * 0.72, r * 0.72);
                dc.DrawEllipse(Dust(0.24 * shine), null, new Point(x - dx * 2, y - dy * 2), r * 0.43, r * 0.43);
            }
        }
    }

    private void DrawInscription(DrawingContext dc, double ms, double exit)
    {
        var solid = Smooth(ms, 840, 1330);
        if (solid <= 0) return;
        var zoom = 1 + 0.012 * Smooth(ms, 1350, 2540) - 0.05 * exit;
        dc.PushTransform(new ScaleTransform(zoom, zoom));
        dc.PushOpacity(solid * (1 - exit));
        dc.PushTransform(new TranslateTransform(0, 2));
        dc.DrawGeometry(_shadow, null, _art.Letters);
        dc.Pop();
        dc.DrawGeometry(_art.Gold, _art.Keyline, _art.Letters);

        var flourish = Smooth(ms, 1020, 1710);
        if (flourish > 0)
        {
            dc.PushOpacity(flourish);
            dc.PushTransform(new ScaleTransform(0.75 + flourish * 0.25, 0.93 + flourish * 0.07));
            dc.DrawDrawing(_art.Ornament);
            dc.Pop();
            dc.Pop();
        }

        var sweep = Smooth(ms, 1250, 2170);
        if (sweep > 0 && sweep < 1)
        {
            var x = -340 + 680 * sweep;
            var wash = new LinearGradientBrush(Colors.Transparent, Colors.Transparent, 0)
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(x - 77, -16),
                EndPoint = new Point(x + 77, 16)
            };
            wash.GradientStops.Add(new GradientStop(Color.FromArgb(224, 255, 254, 231), 0.5));
            wash.Freeze();
            dc.DrawGeometry(wash, null, _art.Letters);
        }
        Star(dc, new Point(-208, -46), Smooth(ms, 1350, 1500) * (1 - Smooth(ms, 1500, 1810)));
        Star(dc, new Point(200, 10), Smooth(ms, 1800, 1960) * (1 - Smooth(ms, 1960, 2310)));
        Star(dc, new Point(0, -122), Smooth(ms, 1950, 2200) * (1 - Smooth(ms, 2200, 2510)) * 0.65);
        dc.Pop();
        dc.Pop();
    }

    private void DrawMotes(DrawingContext dc, double ms, double opacity)
    {
        var drift = (ms - 1000) * 0.001;
        foreach (ref readonly var mote in _motes.AsSpan())
        {
            var shimmer = 0.45 + 0.34 * Math.Sin(mote.Phase + 4 * drift);
            var y = mote.Y - drift * (6 + mote.Radius * 6);
            var x = mote.X + Math.Cos(mote.Phase + drift) * 8;
            dc.DrawEllipse(Dust(shimmer * opacity), null, new Point(x, y), mote.Radius, mote.Radius);
        }
    }

    private void Star(DrawingContext dc, Point center, double power)
    {
        if (power <= 0) return;
        dc.PushOpacity(power);
        dc.DrawEllipse(_light, null, center, 36 * power, 36 * power);
        dc.DrawEllipse(_light, null, center, 73 * power, 2);
        dc.DrawEllipse(_light, null, center, 1.6, 26 * power);
        dc.Pop();
    }

    private Brush Dust(double opacity) => _dust[(int)Math.Round(opacity * (_dust.Length - 1))];

    private static double Smooth(double value, double from, double to)
    {
        var t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Brush Halo(uint inner, uint mid, uint outer)
    {
        static Color Argb(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var brush = new RadialGradientBrush(Argb(inner), Argb(outer));
        brush.GradientStops.Add(new GradientStop(Argb(mid), 0.52));
        var tail = Argb(mid);
        tail.A /= 16;
        brush.GradientStops.Add(new GradientStop(tail, 0.92));
        brush.Freeze();
        return brush;
    }
}
