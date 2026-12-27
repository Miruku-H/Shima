using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>
/// Wi-Fi 连接 / 断开右侧琉璃波纹胶囊（W2 · Liquid Signal Pill）的状态。
/// </summary>
public enum WifiLiquidMode
{
    None = 0,
    Connected = 1,
    Disconnected = 2,
}

/// <summary>
/// Split 态右侧 Wi-Fi 连接 / 断开琉璃波纹胶囊（W2 · Liquid Signal Pill）纯矢量 120fps 渲染器：
/// <list type="bullet">
///   <item><b>连接（Connected）</b>：翠绿光学琉璃光带左向右扫过胶囊内腔，内缘亮起翠绿细边并回落至静置微痕，
///   三段 Wi-Fi 信号弧由圆心向外级联弹起，英文 <c>Wi-Fi</c> 轻滑入位；</item>
///   <item><b>断开（Disconnected）</b>：赤红余波右向左回撤（与连接反向直观呼应断联），三段信号弧褪为柔和灰，
///   带底色镂空保护层的红色斜杠斜切落锁，英文 <c>No Wi-Fi</c> 稳态展示。</item>
/// </list>
/// 全程零 <c>BlurEffect</c>、预计算三弧单位几何点并原地复用画刷；主动画（1.12s）结束或开启「减少动态效果」后
/// <see cref="IsAnimating"/> 立即归 <c>false</c>，主窗口摘除渲染钩子实现严格 0% 空闲 CPU。
/// </summary>
public sealed class WifiLiquidSignalView : FrameworkElement
{
    public const double PillHeight = 32.0;
    public const double MinBubbleWidth = 76.0;
    public const double MaxBubbleWidth = 160.0;
    public const double AnimationDurationSeconds = 1.12;

    private const double HorizontalPadding = 12.0;
    private const double IconSlotWidth = 15.0;
    private const double IconTextGap = 6.0;
    private const double LabelFontSize = 11.5;
    private const double IconScale = 0.84;
    private const double WifiBaseOffsetY = 4.4;
    private const double HalfArcAngleRad = 0.74; // ~42.4° 每侧

    private static readonly double[] ArcRadii = [4.4, 7.4, 10.4];
    private static readonly double SinHalfAngle = Math.Sin(HalfArcAngleRad);
    private static readonly double CosHalfAngle = Math.Cos(HalfArcAngleRad);

    // 暗/亮双岛精确色板（与 IslandWindow 语义色逐项对齐）
    private static readonly Color DarkGreen = Color.FromRgb(0x34, 0xC7, 0x59);
    private static readonly Color LightGreen = Color.FromRgb(0x1E, 0x8E, 0x3E);
    private static readonly Color DarkRed = Color.FromRgb(0xFF, 0x45, 0x3A);
    private static readonly Color LightRed = Color.FromRgb(0xD7, 0x00, 0x15);
    private static readonly Color DarkText = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF);
    private static readonly Color LightText = Color.FromArgb(0xF2, 0x1D, 0x1D, 0x1F);
    private static readonly Color DarkKnockout = Color.FromRgb(0x06, 0x06, 0x08);
    private static readonly Color LightKnockout = Color.FromRgb(0xF6, 0xF5, 0xF7);

    private static readonly Lazy<Typeface> LabelTypeface = new(
        () => new Typeface(
            new FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontStyles.Normal,
            FontWeights.Medium,
            FontStretches.Normal),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly RectangleGeometry _cavityClip = new();
    private readonly LinearGradientBrush _sheenBrush = new()
    {
        MappingMode = BrushMappingMode.Absolute,
    };

    private WifiLiquidMode _mode = WifiLiquidMode.None;
    private double _elapsed;
    private double _lightMix;
    private double _bubbleWidth = MinBubbleWidth;
    private double _lastClipWidth = -1.0;

    public WifiLiquidSignalView()
    {
        Width = MinBubbleWidth;
        Height = PillHeight;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);

        _sheenBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0));
        _sheenBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.5));
        _sheenBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
        EnsureClipGeometry();
    }

    public WifiLiquidMode Mode => _mode;

    public double ElapsedSeconds => _elapsed;

    public double BubbleWidth => _bubbleWidth;

    public bool IsLightSurface => _lightMix > 0.5;

    public string LabelText => ResolveLabel(_mode);

    /// <summary>主动画阶段（0..1.12s）内需要 120fps 渲染；收尾后归 false 释放主渲染循环。</summary>
    public bool IsAnimating =>
        _mode != WifiLiquidMode.None
        && !MotionPreferences.IsReducedMotion
        && _elapsed < AnimationDurationSeconds;

    public static string ResolveLabel(WifiLiquidMode mode) => mode switch
    {
        WifiLiquidMode.Connected => "Wi-Fi",
        WifiLiquidMode.Disconnected => "No Wi-Fi",
        _ => string.Empty,
    };

    /// <summary>按当前 DPI 计算 W2 胶囊的目标宽度（DIP）。</summary>
    public static double MeasureBubbleWidth(WifiLiquidMode mode, double pixelsPerDip)
    {
        var label = ResolveLabel(mode);
        if (string.IsNullOrEmpty(label)) return MinBubbleWidth;

        var ppd = double.IsFinite(pixelsPerDip) && pixelsPerDip > 0 ? pixelsPerDip : 1.0;
        var ft = CreateLabelFormattedText(label, Brushes.White, ppd);
        var total = Math.Ceiling(HorizontalPadding + IconSlotWidth + IconTextGap + ft.Width + HorizontalPadding);
        return Math.Clamp(total, MinBubbleWidth, MaxBubbleWidth);
    }

    /// <summary>触发或重播一次 W2 连接 / 断开动效。</summary>
    public void Trigger(WifiLiquidMode mode)
    {
        _mode = mode;
        _elapsed = (mode == WifiLiquidMode.None || MotionPreferences.IsReducedMotion)
            ? AnimationDurationSeconds
            : 0.0;
        InvalidateVisual();
    }

    /// <summary>推进一帧动效时钟；返回 true 表示仍在动态阶段。</summary>
    public bool Step(double dt)
    {
        if (_mode == WifiLiquidMode.None) return false;
        if (MotionPreferences.IsReducedMotion)
        {
            if (_elapsed < AnimationDurationSeconds)
            {
                _elapsed = AnimationDurationSeconds;
                InvalidateVisual();
            }
            return false;
        }

        if (_elapsed >= AnimationDurationSeconds) return false;
        if (!double.IsFinite(dt) || dt <= 0) return true;

        _elapsed = Math.Min(AnimationDurationSeconds, _elapsed + Math.Min(dt, 0.05));
        InvalidateVisual();
        return _elapsed < AnimationDurationSeconds;
    }

    public void SetBubbleWidth(double width)
    {
        var clamped = double.IsFinite(width)
            ? Math.Clamp(width, PillHeight, MaxBubbleWidth)
            : MinBubbleWidth;
        if (Math.Abs(_bubbleWidth - clamped) < 0.05 && Math.Abs(Width - clamped) < 0.05)
            return;

        _bubbleWidth = clamped;
        Width = clamped;
        EnsureClipGeometry();
        if (_mode != WifiLiquidMode.None) InvalidateVisual();
    }

    public void SetLightSurface(bool light) => SetLightMix(light ? 1.0 : 0.0);

    public void SetLightMix(double lightMix)
    {
        var clamped = double.IsFinite(lightMix) ? Math.Clamp(lightMix, 0.0, 1.0) : 0.0;
        if (Math.Abs(_lightMix - clamped) < 0.005) return;
        _lightMix = clamped;
        if (_mode != WifiLiquidMode.None) InvalidateVisual();
    }

    /// <summary>立即归零并停画（隐藏、挂起或退场完成时调用）。</summary>
    public void Reset()
    {
        if (_mode == WifiLiquidMode.None && _elapsed == 0.0) return;
        _mode = WifiLiquidMode.None;
        _elapsed = 0.0;
        InvalidateVisual();
    }

    /// <summary>确定性快照注入（用于 2× 视觉验收与单元测试）。</summary>
    internal void SnapForTest(WifiLiquidMode mode, double elapsedSeconds, double bubbleWidth)
    {
        _mode = mode;
        _elapsed = double.IsFinite(elapsedSeconds)
            ? Math.Clamp(elapsedSeconds, 0.0, AnimationDurationSeconds)
            : AnimationDurationSeconds;
        SetBubbleWidth(bubbleWidth);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_mode == WifiLiquidMode.None) return;

        var w = _bubbleWidth;
        const double h = PillHeight;
        if (w < 4.0) return;

        var isConn = _mode == WifiLiquidMode.Connected;
        var t = MotionPreferences.IsReducedMotion ? AnimationDurationSeconds : _elapsed;
        var lm = _lightMix;

        var accent = isConn
            ? LerpColor(DarkGreen, LightGreen, lm)
            : LerpColor(DarkRed, LightRed, lm);
        var textColor = LerpColor(DarkText, LightText, lm);
        var knockoutColor = LerpColor(DarkKnockout, LightKnockout, lm);

        EnsureClipGeometry();
        dc.PushClip(_cavityClip);
        try
        {
            // 1. 内部琉璃光学扫光带（连接左→右，断开右→左）
            var sheenP = PhaseWindow(t, 0.14, 1.08);
            if (sheenP > 0.0 && sheenP < 1.0)
            {
                var eased = EaseInOutCubic(sheenP);
                var bandX = isConn
                    ? Lerp(-28.0, w + 28.0, eased)
                    : Lerp(w + 28.0, -28.0, eased);
                var peakOpacity = Lerp(0.30, 0.20, lm);
                var sheenAlpha = (byte)Math.Clamp(
                    (int)Math.Round(255.0 * Math.Sin(sheenP * Math.PI) * peakOpacity),
                    0,
                    255);
                if (sheenAlpha > 0)
                {
                    _sheenBrush.StartPoint = new Point(bandX - 26.0, 2.0);
                    _sheenBrush.EndPoint = new Point(bandX + 26.0, h - 2.0);
                    _sheenBrush.GradientStops[0].Color = Color.FromArgb(0, accent.R, accent.G, accent.B);
                    _sheenBrush.GradientStops[1].Color = Color.FromArgb(sheenAlpha, accent.R, accent.G, accent.B);
                    _sheenBrush.GradientStops[2].Color = Color.FromArgb(0, accent.R, accent.G, accent.B);
                    dc.DrawRectangle(_sheenBrush, null, new Rect(0, 0, w, h));
                }
            }

            // 2. 语义色细内缘光边（动效阶段脉动，静置保留微妙 14%/16% 轮廓质感）
            var rimBase = isConn ? 0.14 : 0.16;
            var rimPeak = isConn ? 0.55 : 0.58;
            var rimP = isConn ? PhaseWindow(t, 0.12, 1.00) : PhaseWindow(t, 0.16, 1.05);
            var rimOpacity = Math.Max(rimBase, Math.Sin(rimP * Math.PI) * rimPeak);
            var rimAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * rimOpacity), 0, 255);
            if (rimAlpha > 0 && w > 2.0)
            {
                var rimBrush = new SolidColorBrush(Color.FromArgb(rimAlpha, accent.R, accent.G, accent.B));
                rimBrush.Freeze();
                var rimPen = new Pen(rimBrush, 1.0);
                rimPen.Freeze();
                var inset = 0.6;
                var rimR = Math.Max(0.0, (h * 0.5) - inset);
                dc.DrawRoundedRectangle(
                    null,
                    rimPen,
                    new Rect(inset, inset, Math.Max(0.0, w - (inset * 2.0)), h - (inset * 2.0)),
                    rimR,
                    rimR);
            }

            // 3. 排版坐标：图标 + 间距 + 英文标签居中于胶囊
            var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (!double.IsFinite(ppd) || ppd <= 0) ppd = 1.0;

            var label = ResolveLabel(_mode);
            var txtP = EaseOutCubic(PhaseWindow(t, 0.20, 0.54));
            var txtAlpha = (byte)Math.Clamp((int)Math.Round(textColor.A * txtP), 0, 255);
            var labelBrush = new SolidColorBrush(Color.FromArgb(txtAlpha, textColor.R, textColor.G, textColor.B));
            labelBrush.Freeze();
            var formattedText = CreateLabelFormattedText(label, labelBrush, ppd);

            var contentWidth = IconSlotWidth + IconTextGap + formattedText.Width;
            var leftX = (w - contentWidth) * 0.5;
            var iconCenterX = leftX + (IconSlotWidth * 0.5);
            const double centerY = h * 0.5;

            // 4. 矢量 Wi-Fi 图标（连接逐弧级联 / 断开褪色 + 镂空红斜杠）
            if (isConn)
            {
                DrawConnectedWifiIcon(dc, iconCenterX, centerY, t, accent);
            }
            else
            {
                DrawDisconnectedWifiIcon(dc, iconCenterX, centerY, t, textColor, accent, knockoutColor);
            }

            // 5. 英文状态文本滑入（+5px -> 0）
            if (txtAlpha > 0)
            {
                var slideX = (1.0 - txtP) * 5.0;
                var textX = leftX + IconSlotWidth + IconTextGap + slideX;
                var textY = (h - formattedText.Height) * 0.5;
                dc.DrawText(formattedText, new Point(textX, textY));
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawConnectedWifiIcon(
        DrawingContext dc,
        double cx,
        double cy,
        double t,
        Color accent)
    {
        var baseY = cy + (WifiBaseOffsetY * IconScale);

        // 三段弧：内 -> 中 -> 外 依次弹入
        ReadOnlySpan<(double Start, double End, double MinScale)> arcPhases =
        [
            (0.16, 0.40, 0.80),
            (0.24, 0.48, 0.82),
            (0.32, 0.56, 0.84),
        ];

        for (var i = 0; i < 3; i++)
        {
            var p = EaseOutCubic(PhaseWindow(t, arcPhases[i].Start, arcPhases[i].End));
            if (p <= 0.004) continue;
            var alpha = (byte)Math.Clamp((int)Math.Round(255.0 * p), 0, 255);
            var radius = ArcRadii[i] * IconScale * Lerp(arcPhases[i].MinScale, 1.0, p);
            DrawWifiArc(dc, cx, baseY, radius, 1.65 * IconScale, Color.FromArgb(alpha, accent.R, accent.G, accent.B));
        }

        // 圆心点
        var dotP = EaseOutCubic(PhaseWindow(t, 0.10, 0.30));
        if (dotP > 0.004)
        {
            var dotAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * dotP), 0, 255);
            var dotBrush = new SolidColorBrush(Color.FromArgb(dotAlpha, accent.R, accent.G, accent.B));
            dotBrush.Freeze();
            var dotR = 1.75 * IconScale * Lerp(0.55, 1.0, dotP);
            dc.DrawEllipse(dotBrush, null, new Point(cx, baseY), dotR, dotR);
        }
    }

    private static void DrawDisconnectedWifiIcon(
        DrawingContext dc,
        double cx,
        double cy,
        double t,
        Color textColor,
        Color accent,
        Color knockoutColor)
    {
        var baseY = cy + (WifiBaseOffsetY * IconScale);

        // 柔和灰底三段弧
        ReadOnlySpan<double> arcAlphas = [0.30, 0.26, 0.22];
        for (var i = 0; i < 3; i++)
        {
            var a = (byte)Math.Clamp((int)Math.Round(255.0 * arcAlphas[i]), 0, 255);
            var radius = ArcRadii[i] * IconScale;
            DrawWifiArc(dc, cx, baseY, radius, 1.65 * IconScale, Color.FromArgb(a, textColor.R, textColor.G, textColor.B));
        }

        var dotBrush = new SolidColorBrush(Color.FromArgb(0x59, textColor.R, textColor.G, textColor.B));
        dotBrush.Freeze();
        var dotR = 1.75 * IconScale;
        dc.DrawEllipse(dotBrush, null, new Point(cx, baseY), dotR, dotR);

        // 红色斜杠（底色镂空描边 + 鲜红主体，干脆切开信号弧）
        var slashP = EaseOutCubic(PhaseWindow(t, 0.28, 0.62));
        if (slashP > 0.005)
        {
            var x1 = cx - (6.8 * IconScale);
            var y1 = cy - (6.2 * IconScale);
            var x2 = cx + (6.8 * IconScale);
            var y2 = cy + (6.2 * IconScale);
            var ex = Lerp(x1, x2, slashP);
            var ey = Lerp(y1, y2, slashP);

            var koBrush = new SolidColorBrush(knockoutColor);
            koBrush.Freeze();
            var koPen = new Pen(koBrush, 3.4 * IconScale)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            koPen.Freeze();
            dc.DrawLine(koPen, new Point(x1, y1), new Point(ex, ey));

            var slashBrush = new SolidColorBrush(accent);
            slashBrush.Freeze();
            var slashPen = new Pen(slashBrush, 1.75 * IconScale)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            slashPen.Freeze();
            dc.DrawLine(slashPen, new Point(x1, y1), new Point(ex, ey));
        }
    }

    private static void DrawWifiArc(
        DrawingContext dc,
        double cx,
        double baseY,
        double radius,
        double thickness,
        Color color)
    {
        if (radius <= 0.2 || color.A == 0) return;

        var startPt = new Point(cx - (radius * SinHalfAngle), baseY - (radius * CosHalfAngle));
        var endPt = new Point(cx + (radius * SinHalfAngle), baseY - (radius * CosHalfAngle));

        var geo = new StreamGeometry();
        using (var gctx = geo.Open())
        {
            gctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            gctx.ArcTo(
                endPt,
                new Size(radius, radius),
                rotationAngle: 0,
                isLargeArc: false,
                SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: true);
        }
        geo.Freeze();

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static FormattedText CreateLabelFormattedText(string text, Brush brush, double pixelsPerDip) =>
        new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface.Value,
            LabelFontSize,
            brush,
            pixelsPerDip);

    private void EnsureClipGeometry()
    {
        if (Math.Abs(_bubbleWidth - _lastClipWidth) < 0.05) return;
        _lastClipWidth = _bubbleWidth;
        var r = Math.Min(PillHeight * 0.5, _bubbleWidth * 0.5);
        _cavityClip.Rect = new Rect(0, 0, _bubbleWidth, PillHeight);
        _cavityClip.RadiusX = r;
        _cavityClip.RadiusY = r;
    }

    private static double PhaseWindow(double t, double start, double end)
    {
        if (end <= start) return t >= start ? 1.0 : 0.0;
        return Math.Clamp((t - start) / (end - start), 0.0, 1.0);
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static double EaseOutCubic(double t)
    {
        var x = Math.Clamp(t, 0.0, 1.0);
        var inv = 1.0 - x;
        return 1.0 - (inv * inv * inv);
    }

    private static double EaseInOutCubic(double t)
    {
        var x = Math.Clamp(t, 0.0, 1.0);
        return x < 0.5
            ? 4.0 * x * x * x
            : 1.0 - (Math.Pow((-2.0 * x) + 2.0, 3.0) * 0.5);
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
