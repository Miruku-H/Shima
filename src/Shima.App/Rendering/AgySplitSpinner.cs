using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// Split 态右侧独立圆球内的纯白苹果风高清旋转指示器（24×24，居中于 32×32 FluidBridge 气泡）。
/// 采用 48 段极细平帽渐变弧 + 纯白圆头端帽消除半透明重叠噪点；几何、画笔与圆心矢量数字均冻结缓存，
/// 每帧仅更新一个复用 RotateTransform 的角度，零稳态堆分配，支持 120fps 满帧丝滑旋转；
/// 并发运行数 ≥ 2 时在旋转环圆心叠加静止光学居中矢量数字（2、3、…、99+）。
/// </summary>
public sealed class AgySplitSpinner : FrameworkElement
{
    public const double CanvasSize = 24.0;
    private const double Center = CanvasSize * 0.5;
    private const double RingRadius = 8.6;
    private const double StrokeThickness = 2.0;
    private const double DegreesPerSecond = 390.0;
    private const int ArcSegments = 48;
    private const double TotalSweepDegrees = 216.0;

    private sealed record SpinnerPalette(
        Pen TrackPen,
        Brush HeadCapBrush,
        Brush CountBrush,
        (StreamGeometry Geometry, Pen Pen)[] Arcs);

    private static readonly Lazy<StreamGeometry[]> ArcGeometries = new(
        BuildArcGeometries,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Brush> DarkCountBrush = new(
        () => CreateFrozenBrush(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Brush> LightCountBrush = new(
        () => CreateFrozenBrush(Color.FromArgb(0xFA, 0x1D, 0x1D, 0x1F)),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Dictionary<(bool Light, Core.AgyContextTone Tone, Core.ModelTierKind Tier), SpinnerPalette> Palettes = new();
    private static readonly Lock PaletteLock = new();

    private static readonly Point HeadCapCenter = new(Center, Center - RingRadius);
    private const double HeadCapRadius = StrokeThickness * 0.5;
    private const double CountRollTravelPx = 7.0;
    private static readonly Lazy<EllipseGeometry> CountInnerClip = new(
        () =>
        {
            var clip = new EllipseGeometry(new Point(Center, Center), RingRadius - 1.4, RingRadius - 1.4);
            clip.Freeze();
            return clip;
        },
        LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<Typeface> CountTypeface = new(
        () => new Typeface(
            new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal),
        LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Dictionary<(bool Light, Core.AgyContextTone Tone, Core.ModelTierKind Tier, int DpiKey), ImageSource> CachedRingBitmaps = new();

    internal static int BuiltPaletteCountForTest
    {
        get
        {
            lock (PaletteLock) return Palettes.Count;
        }
    }

    internal static void ClearPaletteCacheForTest()
    {
        lock (PaletteLock) Palettes.Clear();
    }

    internal static Color GetCountBrushColorForTest(bool light)
        => ((SolidColorBrush)(light ? LightCountBrush.Value : DarkCountBrush.Value)).Color;

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static StreamGeometry[] BuildArcGeometries()
    {
        // 48 段极细平帽渐变拖尾（总弧长 216°，单段仅 4.5°），配极微 0.2° 接缝封口，
        // 彻底避免粗段圆帽半透明叠色噪点；头部 -90° 叠一颗纯白实心圆帽，呈现 GPU 级顺滑光弧。
        const double segSweep = TotalSweepDegrees / ArcSegments;
        var arcGeometries = new StreamGeometry[ArcSegments];
        for (var i = 0; i < ArcSegments; i++)
        {
            var startDeg = -90.0 - TotalSweepDegrees + (i * segSweep);
            var endDeg = startDeg + segSweep + (i < ArcSegments - 1 ? 0.22 : 0.0);
            arcGeometries[i] = BuildArcGeometry(startDeg, endDeg);
        }
        return arcGeometries;
    }

    private static SpinnerPalette BuildPalette(
        byte r, byte g, byte b, Brush countBrush, StreamGeometry[] arcGeometries)
    {
        var headBrush = CreateFrozenBrush(Color.FromArgb(0xFF, r, g, b));

        var trackBrush = CreateFrozenBrush(Color.FromArgb(0x30, r, g, b));
        var trackPen = new Pen(trackBrush, StrokeThickness);
        trackPen.Freeze();

        var arcs = new (StreamGeometry, Pen)[ArcSegments];
        for (var i = 0; i < ArcSegments; i++)
        {
            var t = (i + 1.0) / ArcSegments;
            var alpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Pow(t, 2.15)), 4, 255);

            var brush = CreateFrozenBrush(Color.FromArgb(alpha, r, g, b));

            var pen = new Pen(brush, StrokeThickness)
            {
                StartLineCap = PenLineCap.Flat,
                EndLineCap = PenLineCap.Flat,
            };
            pen.Freeze();

            arcs[i] = (arcGeometries[i], pen);
        }

        return new SpinnerPalette(trackPen, headBrush, countBrush, arcs);
    }

    private static SpinnerPalette BuildTierPalette(
        Core.ModelTierPalette tierPalette, StreamGeometry[] arcGeometries)
    {
        var head = tierPalette.SpinnerHead;
        var mid = tierPalette.SpinnerMid;
        var tail = tierPalette.SpinnerTail;

        var headBrush = CreateFrozenBrush(Color.FromArgb(0xFF, head.R, head.G, head.B));
        var trackPen = new Pen(CreateFrozenBrush(tierPalette.SpinnerTrack), StrokeThickness);
        trackPen.Freeze();
        var countBrush = CreateFrozenBrush(Color.FromArgb(0xFA, tierPalette.SpinnerCount.R, tierPalette.SpinnerCount.G, tierPalette.SpinnerCount.B));

        var arcs = new (StreamGeometry, Pen)[ArcSegments];
        for (var i = 0; i < ArcSegments; i++)
        {
            var t = (i + 1.0) / ArcSegments;
            var alpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Pow(t, 1.85)), 10, 255);
            var segColor = t < 0.5
                ? LerpRgb(tail, mid, t * 2.0)
                : LerpRgb(mid, head, (t - 0.5) * 2.0);
            var brush = CreateFrozenBrush(Color.FromArgb(alpha, segColor.R, segColor.G, segColor.B));

            var pen = new Pen(brush, StrokeThickness)
            {
                StartLineCap = PenLineCap.Flat,
                EndLineCap = PenLineCap.Flat,
            };
            pen.Freeze();

            arcs[i] = (arcGeometries[i], pen);
        }

        return new SpinnerPalette(trackPen, headBrush, countBrush, arcs);
    }

    private static Color LerpRgb(Color a, Color b, double t)
    {
        var f = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * f)),
            (byte)Math.Round(a.G + ((b.G - a.G) * f)),
            (byte)Math.Round(a.B + ((b.B - a.B) * f)));
    }

    private readonly RotateTransform _rotate = new(0, Center, Center);
    private readonly Core.SpringValue _countRollProgress = new(1.0, 420.0, 34.0) { RestScale = 0.01 };
    private readonly TranslateTransform _prevCountShift = new();
    private readonly TranslateTransform _currCountShift = new();
    private double _angleDeg;
    private bool _isSpinning;
    private bool _lightSurface;
    private Core.AgyContextTone _alertTone = Core.AgyContextTone.Unknown;
    private Core.ModelTierKind _modelTier = Core.ModelTierKind.None;
    private int _runningCount;
    private int _countRollDirection = 1;
    private string _countText = string.Empty;
    private string _prevCountText = string.Empty;
    private Geometry? _cachedCountGeometry;
    private string _cachedCountTextKey = string.Empty;
    private Geometry? _cachedPrevCountGeometry;
    private string _cachedPrevCountTextKey = string.Empty;
    private double _cachedPixelsPerDip;

    public AgySplitSpinner()
    {
        Width = CanvasSize;
        Height = CanvasSize;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    /// <summary>当前是否处于旋转动画状态。</summary>
    public bool IsAnimating => _isSpinning;

    /// <summary>当前顺时针旋转角度（0–360°），供单元测试验证持续旋转。</summary>
    public double AngleDegrees => _angleDeg;

    /// <summary>当前记录的并发运行会话数（0 或正整数）。</summary>
    public int RunningCount => _runningCount;

    /// <summary>当前旋转环的上下文告警色调（<see cref="Core.AgyContextTone.Warning"/> / <see cref="Core.AgyContextTone.Critical"/>，其余为常规常态）。</summary>
    public Core.AgyContextTone AlertTone => _alertTone;

    /// <summary>当前高阶模型主题色档位（仅在无 Warning/Critical 上下文告警时生效）。</summary>
    public Core.ModelTierKind ModelTier => _modelTier;

    /// <summary>当前实际生效的调色板档位（上下文告警存在时自动让位为 None）。</summary>
    internal Core.ModelTierKind EffectiveModelTier =>
        _alertTone is Core.AgyContextTone.Warning or Core.AgyContextTone.Critical
            ? Core.ModelTierKind.None
            : _modelTier;

    /// <summary>圆心当前显示的数字文本（运行数 ≤ 1 为空串，2..99 显示原数字，≥ 100 显示 99+）。</summary>
    public string CountDisplayText => _countText;

    /// <summary>圆心数字增减滚动过渡是否正在运行。</summary>
    internal bool IsCountTransitionAnimating => !_countRollProgress.IsAtRest;

    internal double CountTransitionProgressForTest => _countRollProgress.Current;

    public static string FormatCountText(int runningCount) => runningCount switch
    {
        <= 1 => string.Empty,
        <= 99 => runningCount.ToString(CultureInfo.InvariantCulture),
        _ => "99+",
    };

    public void SetRunningCount(int runningCount)
    {
        var normalized = Math.Max(0, runningCount);
        if (_runningCount == normalized) return;

        var oldCount = _runningCount;
        _runningCount = normalized;
        var nextText = FormatCountText(normalized);
        if (!string.Equals(_countText, nextText, StringComparison.Ordinal))
        {
            var canAnimate = _isSpinning
                && !Core.MotionPreferences.IsReducedMotion
                && (!string.IsNullOrEmpty(_countText) || !string.IsNullOrEmpty(nextText));

            if (canAnimate)
            {
                _prevCountText = _countText;
                _cachedPrevCountGeometry = _cachedCountGeometry;
                _cachedPrevCountTextKey = _cachedCountTextKey;
                _countRollDirection = normalized >= oldCount ? 1 : -1;
                _countRollProgress.SnapTo(0.0);
                _countRollProgress.SetTarget(1.0);
            }
            else
            {
                _prevCountText = string.Empty;
                _cachedPrevCountGeometry = null;
                _cachedPrevCountTextKey = string.Empty;
                _countRollProgress.SnapTo(1.0);
            }

            _countText = nextText;
            _cachedCountGeometry = null;
            _cachedCountTextKey = string.Empty;
            InvalidateVisual();
        }
    }

    /// <summary>立即收束圆心数字滚动过渡（用于减弱动态模式切换或重置）。</summary>
    public void SnapCountTransition()
    {
        var wasAnimating = !_countRollProgress.IsAtRest || !string.IsNullOrEmpty(_prevCountText);
        _prevCountText = string.Empty;
        _cachedPrevCountGeometry = null;
        _cachedPrevCountTextKey = string.Empty;
        _countRollProgress.SnapTo(1.0);
        if (wasAnimating)
            InvalidateVisual();
    }

    /// <summary>切换浅色/深色岛体表面配色（预缓存冻结深墨色 #1D1D1F 画刷与画笔，零帧分配）。</summary>
    public void SetLightSurface(bool light)
    {
        if (_lightSurface == light) return;
        _lightSurface = light;
        InvalidateVisual();
    }

    /// <summary>切换旋转环上下文告警色调（Normal / Warning 琥珀 / Critical 红，预缓存冻结画刷，零帧分配）。</summary>
    public void SetAlertTone(Core.AgyContextTone tone)
    {
        var normalized = tone is Core.AgyContextTone.Warning or Core.AgyContextTone.Critical
            ? tone
            : Core.AgyContextTone.Unknown;
        if (_alertTone == normalized) return;
        _alertTone = normalized;
        InvalidateVisual();
    }

    /// <summary>切换高阶模型主题色档位（无 Warning/Critical 告警时采用主题渐变光弧与柔和主题轨道；None 回落纯白）。</summary>
    public void SetModelTier(Core.ModelTierKind tier)
    {
        if (_modelTier == tier) return;
        _modelTier = tier;
        InvalidateVisual();
    }

    public void SetSpinning(bool spinning)
    {
        if (_isSpinning == spinning) return;
        _isSpinning = spinning;
        InvalidateVisual();
    }

    public void Step(double dtSeconds)
    {
        if (!_isSpinning || dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            return;

        var clampedDt = Math.Min(dtSeconds, 0.1);
        _angleDeg = (_angleDeg + (DegreesPerSecond * clampedDt)) % 360.0;
        // _rotate 为未冻结且在 OnRender 中被 PushTransform 的同一实例：直接改角度即由合成层更新，无需整控件重绘
        _rotate.Angle = _angleDeg;

        if (!_countRollProgress.IsAtRest)
        {
            _countRollProgress.Update(Math.Min(clampedDt, 0.05));
            if (_countRollProgress.IsAtRest)
            {
                _prevCountText = string.Empty;
                _cachedPrevCountGeometry = null;
                _cachedPrevCountTextKey = string.Empty;
            }
            InvalidateVisual();
        }
    }

    public void Reset()
    {
        _isSpinning = false;
        _angleDeg = 0.0;
        _alertTone = Core.AgyContextTone.Unknown;
        _modelTier = Core.ModelTierKind.None;
        _runningCount = 0;
        _countText = string.Empty;
        _prevCountText = string.Empty;
        _cachedCountGeometry = null;
        _cachedCountTextKey = string.Empty;
        _cachedPrevCountGeometry = null;
        _cachedPrevCountTextKey = string.Empty;
        _countRollProgress.SnapTo(1.0);
        _rotate.Angle = 0.0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var palette = ResolveActivePalette();
        var countBrush = palette.CountBrush;

        dc.DrawEllipse(null, palette.TrackPen, new Point(Center, Center), RingRadius, RingRadius);

        var ringBitmap = EnsureRingBitmap(palette.HeadCapBrush, palette.Arcs);
        _rotate.Angle = _angleDeg;
        dc.PushTransform(_rotate);
        if (ringBitmap is not null)
        {
            dc.DrawImage(ringBitmap, new Rect(0, 0, CanvasSize, CanvasSize));
        }
        else
        {
            foreach (var (geometry, pen) in palette.Arcs)
            {
                dc.DrawGeometry(null, pen, geometry);
            }
            dc.DrawEllipse(palette.HeadCapBrush, null, HeadCapCenter, HeadCapRadius, HeadCapRadius);
        }
        dc.Pop();

        if (!_countRollProgress.IsAtRest)
        {
            var p = Math.Clamp(_countRollProgress.Current, 0.0, 1.0);
            dc.PushClip(CountInnerClip.Value);

            if (!string.IsNullOrEmpty(_prevCountText))
            {
                var prevGeo = EnsureCountGeometryFor(_prevCountText, ref _cachedPrevCountGeometry, ref _cachedPrevCountTextKey);
                var prevOp = Math.Clamp(1.0 - (p * 1.45), 0.0, 1.0);
                if (prevGeo is not null && prevOp > 0.01)
                {
                    _prevCountShift.Y = -_countRollDirection * CountRollTravelPx * p;
                    dc.PushTransform(_prevCountShift);
                    dc.PushOpacity(prevOp);
                    dc.DrawGeometry(countBrush, null, prevGeo);
                    dc.Pop();
                    dc.Pop();
                }
            }

            if (!string.IsNullOrEmpty(_countText))
            {
                var currGeo = EnsureCountGeometryFor(_countText, ref _cachedCountGeometry, ref _cachedCountTextKey);
                var currOp = Math.Clamp(p * 1.35, 0.0, 1.0);
                if (currGeo is not null && currOp > 0.01)
                {
                    _currCountShift.Y = _countRollDirection * CountRollTravelPx * (1.0 - p);
                    dc.PushTransform(_currCountShift);
                    dc.PushOpacity(currOp);
                    dc.DrawGeometry(countBrush, null, currGeo);
                    dc.Pop();
                    dc.Pop();
                }
            }

            dc.Pop();
            return;
        }

        if (!string.IsNullOrEmpty(_countText))
        {
            var geo = EnsureCountGeometryFor(_countText, ref _cachedCountGeometry, ref _cachedCountTextKey);
            if (geo is not null)
            {
                dc.DrawGeometry(countBrush, null, geo);
            }
        }
    }

    private SpinnerPalette ResolveActivePalette()
    {
        var normalizedTone = _alertTone is Core.AgyContextTone.Warning or Core.AgyContextTone.Critical
            ? _alertTone
            : Core.AgyContextTone.Unknown;
        var effectiveTier = normalizedTone == Core.AgyContextTone.Unknown
            ? _modelTier
            : Core.ModelTierKind.None;
        var key = (_lightSurface, normalizedTone, effectiveTier);

        lock (PaletteLock)
        {
            if (Palettes.TryGetValue(key, out var existing))
                return existing;
        }

        SpinnerPalette built;
        if (effectiveTier != Core.ModelTierKind.None
            && Core.ModelTierPalette.Get(effectiveTier, _lightSurface) is { } tierPalette)
        {
            built = BuildTierPalette(tierPalette, ArcGeometries.Value);
        }
        else
        {
            var (r, g, b) = (key.Item1, key.Item2) switch
            {
                (false, Core.AgyContextTone.Critical) => ((byte)0xFF, (byte)0x45, (byte)0x3A),
                (true, Core.AgyContextTone.Critical) => ((byte)0xD7, (byte)0x00, (byte)0x15),
                (false, Core.AgyContextTone.Warning) => ((byte)0xFF, (byte)0xD6, (byte)0x0A),
                (true, Core.AgyContextTone.Warning) => ((byte)0xB2, (byte)0x50, (byte)0x00),
                (true, _) => ((byte)0x1D, (byte)0x1D, (byte)0x1F),
                _ => ((byte)0xFF, (byte)0xFF, (byte)0xFF),
            };
            var defaultCount = _lightSurface ? LightCountBrush.Value : DarkCountBrush.Value;
            built = BuildPalette(r, g, b, defaultCount, ArcGeometries.Value);
        }

        lock (PaletteLock)
        {
            if (Palettes.TryGetValue(key, out var existing))
                return existing;
            Palettes[key] = built;
            return built;
        }
    }

    private ImageSource? EnsureRingBitmap(Brush headBrush, (StreamGeometry Geometry, Pen Pen)[] arcs)
    {
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (ppd <= 0.0 || !double.IsFinite(ppd)) ppd = 1.0;

        var dpiKey = Math.Clamp((int)Math.Round(ppd * 100.0), 50, 400);
        var cacheKey = (_lightSurface, _alertTone, EffectiveModelTier, dpiKey);
        lock (CachedRingBitmaps)
        {
            if (CachedRingBitmaps.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        try
        {
            var effScale = dpiKey / 100.0;
            var pxSize = Math.Max(24, (int)Math.Ceiling(CanvasSize * effScale));
            var visual = new DrawingVisual();
            using (var ctx = visual.RenderOpen())
            {
                foreach (var (geometry, pen) in arcs)
                {
                    ctx.DrawGeometry(null, pen, geometry);
                }
                ctx.DrawEllipse(headBrush, null, HeadCapCenter, HeadCapRadius, HeadCapRadius);
            }

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                pxSize,
                pxSize,
                96.0 * effScale,
                96.0 * effScale,
                PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();

            lock (CachedRingBitmaps)
            {
                if (CachedRingBitmaps.Count >= 48) CachedRingBitmaps.Clear();
                CachedRingBitmaps[cacheKey] = rtb;
            }
            return rtb;
        }
        catch (Exception ex)
        {
            Shima.Core.Diag.RecordSwallowed("AgySplitSpinner", ex);
            return null;
        }
    }

    private Geometry? EnsureCountGeometryFor(string text, ref Geometry? cache, ref string cacheKey)
    {
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (ppd <= 0.0 || !double.IsFinite(ppd)) ppd = 1.0;

        if (cache is not null
            && string.Equals(cacheKey, text, StringComparison.Ordinal)
            && Math.Abs(_cachedPixelsPerDip - ppd) < 0.001)
        {
            return cache;
        }

        var fontSize = text.Length <= 1
            ? 10.2
            : text.Length == 2
                ? 8.6
                : 7.2;

        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            CountTypeface.Value,
            fontSize,
            DarkCountBrush.Value,
            ppd);

        // 在透明分层窗口上改用冻结矢量字形：彻底消除 ClearType 边缘发虚与缩放糊边，同时按真实墨迹外框绝对光学居中
        var rawBounds = ft.BuildGeometry(default).Bounds;
        var origin = !rawBounds.IsEmpty
            ? new Point(
                Center - (rawBounds.Left + (rawBounds.Width * 0.5)),
                Center - (rawBounds.Top + (rawBounds.Height * 0.5)))
            : new Point(
                Center - (ft.Width * 0.5),
                Center - (ft.Height * 0.5));

        var centeredGeo = ft.BuildGeometry(origin);
        centeredGeo.Freeze();

        cache = centeredGeo;
        cacheKey = text;
        _cachedPixelsPerDip = ppd;
        return centeredGeo;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    private static StreamGeometry BuildArcGeometry(double startDeg, double endDeg)
    {
        var startRad = startDeg * (Math.PI / 180.0);
        var endRad = endDeg * (Math.PI / 180.0);
        var p0 = new Point(Center + (RingRadius * Math.Cos(startRad)), Center + (RingRadius * Math.Sin(startRad)));
        var p1 = new Point(Center + (RingRadius * Math.Cos(endRad)), Center + (RingRadius * Math.Sin(endRad)));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, isFilled: false, isClosed: false);
            ctx.ArcTo(
                p1,
                new Size(RingRadius, RingRadius),
                rotationAngle: 0.0,
                isLargeArc: (endDeg - startDeg) > 180.0,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }
}
