using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>
/// 右侧 Agent 运行圆球（32×32 或上下文预警微胶囊）内的音乐律动融合层（方案 2 琉璃光球 + 方案 4 环轨共振丝弦）：
/// <list type="bullet">
///   <item>底层（琉璃光球）：裁切于气泡内腔的深景双色液态光潮（双径向色云对旋呼吸 + 顶缘表镜微反光 + 琉璃内缘细光边）；</item>
///   <item>中层（共振丝弦）：紧贴 <see cref="AgySplitSpinner"/> <c>r=8.6</c> 轨道的两根极细声波丝弦与柔光丝带，
///   振幅严格钳位在 <c>[5.6, 12.6]</c>，永不遮挡圆心数字、永不撞边，音乐暂停时顺滑收束归零并完全隐去；</item>
///   <item>顶层留给原版 <see cref="AgySplitSpinner"/>，旋转白弧保持 100% 几何正圆与预警色主权。</item>
/// </list>
/// 全程零 <c>BlurEffect</c>、预计算 48 点单位三角表与原地复用的径向画刷，支持 120fps 丝滑渲染与静音/减动效 0% 额外开销。
/// </summary>
public sealed class AgyOrbMusicAura : FrameworkElement
{
    public const double CanvasWidth = 92.0;
    public const double CanvasHeight = 32.0;
    private const double OrbSize = 32.0;
    private const double Center = OrbSize * 0.5;
    private const double BaseOrbitRadius = 8.6;
    private const double MinSilkRadius = 5.6;
    private const double MaxSilkRadius = 12.6;
    private const int SilkSamples = 48;

    private const double BandAttackRate = 32.0;
    private const double BandDecayRate = 13.0;
    private const double PresenceAttackRate = 7.5;
    private const double PresenceReleaseRate = 5.5;
    private const double SettleEpsilon = 0.002;

    // 预计算 48 点极坐标与 2/4/6 倍谐波单位值，消除渲染热路径里的逐点三角函数调用
    private static readonly double[] UnitCos = new double[SilkSamples];
    private static readonly double[] UnitSin = new double[SilkSamples];
    private static readonly double[] Cos2 = new double[SilkSamples];
    private static readonly double[] Sin2 = new double[SilkSamples];
    private static readonly double[] Cos4 = new double[SilkSamples];
    private static readonly double[] Sin4 = new double[SilkSamples];
    private static readonly double[] Cos6 = new double[SilkSamples];
    private static readonly double[] Sin6 = new double[SilkSamples];

    private static readonly Color DefaultDarkPrimary = Color.FromRgb(0xF6, 0xB2, 0x7A);
    private static readonly Color DefaultDarkSecondary = Color.FromRgb(0xE8, 0x7C, 0xA8);
    private static readonly Color DefaultLightPrimary = Color.FromRgb(0xC8, 0x5E, 0x24);
    private static readonly Color DefaultLightSecondary = Color.FromRgb(0xB4, 0x38, 0x72);

    private static readonly Brush DarkDomeBrush = CreateDomeBrush(0x28);
    private static readonly Brush LightDomeBrush = CreateDomeBrush(0x96);

    static AgyOrbMusicAura()
    {
        for (var i = 0; i < SilkSamples; i++)
        {
            var a = (i * Math.Tau) / SilkSamples;
            UnitCos[i] = Math.Cos(a);
            UnitSin[i] = Math.Sin(a);
            Cos2[i] = Math.Cos(a * 2.0);
            Sin2[i] = Math.Sin(a * 2.0);
            Cos4[i] = Math.Cos(a * 4.0);
            Sin4[i] = Math.Sin(a * 4.0);
            Cos6[i] = Math.Cos(a * 6.0);
            Sin6[i] = Math.Sin(a * 6.0);
        }
    }

    private static Brush CreateDomeBrush(byte topAlpha)
    {
        var brush = new LinearGradientBrush(
            Color.FromArgb(topAlpha, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            new Point(0.5, 0.0),
            new Point(0.5, 1.0));
        brush.Freeze();
        return brush;
    }

    // 原地复用径向画刷（仅更新 Center / GradientOrigin / RadiusX / RadiusY，零每帧堆分配）
    private readonly RadialGradientBrush _cloudABrush = new()
    {
        MappingMode = BrushMappingMode.Absolute,
    };

    private readonly RadialGradientBrush _cloudBBrush = new()
    {
        MappingMode = BrushMappingMode.Absolute,
    };

    private readonly RectangleGeometry _cavityClip = new();
    private readonly RectangleGeometry _rimOutline = new();
    private readonly float[] _bands = new float[AudioPulse.BandCount];
    private readonly Point[] _silk1Points = new Point[SilkSamples];
    private readonly Point[] _silk2Points = new Point[SilkSamples];

    private Brush? _ribbonFillBrush;
    private Pen? _silk1Pen;
    private Pen? _silk2Pen;
    private Pen? _rimPen;

    private Color _primaryColor = DefaultDarkPrimary;
    private Color _secondaryColor = DefaultDarkSecondary;
    private bool _paletteDirty = true;
    private bool _lightSurface;
    private AgyContextTone _alertTone = AgyContextTone.Unknown;
    private double _bubbleWidth = OrbSize;
    private double _lastClipWidth = -1.0;

    private bool _active;
    private double _presence;
    private double _phaseTime;
    private double _bass;
    private double _mid;
    private double _high;
    private double _energy;
    private bool _isSettled = true;

    public AgyOrbMusicAura()
    {
        Width = CanvasWidth;
        Height = CanvasHeight;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        EnsureClipGeometry();
        EnsurePaletteResources();
    }

    /// <summary>当前音乐融合层是否仍在活跃显示或平滑淡出收敛中。</summary>
    public bool IsVisualActive => _active || _presence > SettleEpsilon || !_isSettled;

    /// <summary>当前平滑存在度（0–1），供单元测试验证淡入/淡出与归零。</summary>
    public double Presence => _presence;

    /// <summary>当前融合层平滑总能量（0–1），供单元测试验证频谱响应与衰减。</summary>
    public double Energy => _energy;

    /// <summary>当前主色与伴生色，供单元测试验证艺人主题色与封面派生双色。</summary>
    public (Color Primary, Color Secondary) ActiveColors => (_primaryColor, _secondaryColor);

    /// <summary>当前内部气泡裁切宽度（DIP，32 为正圆，预警态可展宽至 86）。</summary>
    public double BubbleWidth => _bubbleWidth;

    public void SetActive(bool active)
    {
        var effective = active && !MotionPreferences.IsReducedMotion;
        if (_active == effective) return;
        _active = effective;
        if (effective) _isSettled = false;
        InvalidateVisual();
    }

    public void SetLightSurface(bool light)
    {
        if (_lightSurface == light) return;
        _lightSurface = light;
        _paletteDirty = true;
        InvalidateVisual();
    }

    public void SetAlertTone(AgyContextTone tone)
    {
        var normalized = tone is AgyContextTone.Warning or AgyContextTone.Critical
            ? tone
            : AgyContextTone.Unknown;
        if (_alertTone == normalized) return;
        _alertTone = normalized;
        InvalidateVisual();
    }

    public void SetBubbleWidth(double width)
    {
        var clamped = double.IsFinite(width)
            ? Math.Clamp(width, OrbSize, CanvasWidth)
            : OrbSize;
        if (Math.Abs(_bubbleWidth - clamped) < 0.05) return;
        _bubbleWidth = clamped;
        EnsureClipGeometry();
        if (_presence > SettleEpsilon) InvalidateVisual();
    }

    public void SetPalette(Color? primary, Color? secondary = null)
    {
        var fallbackPrimary = _lightSurface ? DefaultLightPrimary : DefaultDarkPrimary;
        var resolvedPrimary = primary is { } p && !IsNearNeutralGray(p)
            ? p
            : fallbackPrimary;
        var resolvedSecondary = secondary ?? DeriveCompanionColor(resolvedPrimary, _lightSurface);

        if (_primaryColor == resolvedPrimary && _secondaryColor == resolvedSecondary && !_paletteDirty)
            return;

        _primaryColor = resolvedPrimary;
        _secondaryColor = resolvedSecondary;
        _paletteDirty = true;
        if (_presence > SettleEpsilon || _active) InvalidateVisual();
    }

    /// <summary>确定性快照注入（用于 2× 视觉测试与单元测试验证）。</summary>
    internal void SnapForTest(
        bool active,
        ReadOnlySpan<float> spectrum,
        double presence = 1.0,
        double phaseTime = 1.25)
    {
        _active = active && !MotionPreferences.IsReducedMotion;
        _presence = _active ? Math.Clamp(presence, 0.0, 1.0) : 0.0;
        _phaseTime = double.IsFinite(phaseTime) ? phaseTime : 0.0;
        for (var i = 0; i < _bands.Length; i++)
        {
            var raw = _active && i < spectrum.Length && float.IsFinite(spectrum[i])
                ? Math.Clamp(spectrum[i], 0.0f, 1.0f)
                : 0.0f;
            _bands[i] = raw;
        }
        RecomputeEnergyMetrics();
        _isSettled = !_active && _presence <= SettleEpsilon && _energy <= SettleEpsilon;
        InvalidateVisual();
    }

    /// <summary>立即归零并释放动态渲染需求（暂停、隐藏或开启减少动画时调用）。</summary>
    public void Reset()
    {
        _active = false;
        _presence = 0.0;
        _phaseTime = 0.0;
        _bass = 0.0;
        _mid = 0.0;
        _high = 0.0;
        _energy = 0.0;
        Array.Clear(_bands);
        _isSettled = true;
        InvalidateVisual();
    }

    /// <summary>120fps 逐帧推进：更新频谱包络、存在度平滑淡入/淡出与轨道相位。</summary>
    public void Step(ReadOnlySpan<float> spectrumTargets, double dtSeconds)
    {
        if (MotionPreferences.IsReducedMotion)
        {
            if (!_isSettled || _active || _presence > 0.0) Reset();
            return;
        }

        if (dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            return;

        if (!_active && _presence <= SettleEpsilon && _energy <= SettleEpsilon)
        {
            if (!_isSettled) Reset();
            return;
        }

        var dt = Math.Clamp(dtSeconds, 0.0, 0.05);
        var targetPresence = _active ? 1.0 : 0.0;
        var presenceRate = targetPresence > _presence ? PresenceAttackRate : PresenceReleaseRate;
        var pAlpha = 1.0 - Math.Exp(-presenceRate * dt);
        _presence += (targetPresence - _presence) * pAlpha;
        if (Math.Abs(targetPresence - _presence) <= SettleEpsilon)
            _presence = targetPresence;

        var riseAlpha = (float)(1.0 - Math.Exp(-BandAttackRate * dt));
        var fallAlpha = (float)(1.0 - Math.Exp(-BandDecayRate * dt));

        var anyBandAboveFloor = false;
        for (var i = 0; i < _bands.Length; i++)
        {
            var target = _active && i < spectrumTargets.Length && float.IsFinite(spectrumTargets[i])
                ? Math.Clamp(spectrumTargets[i], 0.0f, 1.0f)
                : 0.0f;
            var cur = _bands[i];
            var diff = target - cur;
            if (MathF.Abs(diff) <= SettleEpsilon)
            {
                _bands[i] = target;
            }
            else
            {
                var updated = cur + (diff * (diff > 0.0f ? riseAlpha : fallAlpha));
                _bands[i] = MathF.Abs(target - updated) <= SettleEpsilon ? target : updated;
            }
            if (_bands[i] > SettleEpsilon) anyBandAboveFloor = true;
        }

        RecomputeEnergyMetrics();

        if (_presence > SettleEpsilon)
        {
            _phaseTime = (_phaseTime + dt) % (Math.Tau * 100.0);
        }

        if (!_active && _presence <= SettleEpsilon && !anyBandAboveFloor)
        {
            Reset();
            return;
        }

        _isSettled = false;
        InvalidateVisual();
    }

    /// <summary>
    /// 从主色确定性派生温润和谐的伴生双色（色相轻移 +28°，保证双色琉璃与双丝弦层次自然不发灰）。
    /// </summary>
    internal static Color DeriveCompanionColor(Color primary, bool lightSurface)
    {
        RgbToHsl(primary, out var h, out var s, out var l);
        var nextH = (h + (28.0 / 360.0)) % 1.0;
        var nextS = Math.Clamp(Math.Max(s, 0.56), 0.45, 0.90);
        var nextL = lightSurface
            ? Math.Clamp(l * 0.96, 0.34, 0.50)
            : Math.Clamp(l, 0.60, 0.78);
        return HslToRgb(nextH, nextS, nextL);
    }

    private static bool IsNearNeutralGray(Color c)
    {
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        var min = Math.Min(c.R, Math.Min(c.G, c.B));
        return (max - min) < 18;
    }

    private void RecomputeEnergyMetrics()
    {
        _bass = (_bands[0] * 0.65) + (_bands[1] * 0.35);
        _mid = (_bands[2] * 0.55) + (_bands[3] * 0.45);
        _high = (_bands[4] * 0.55) + (_bands[5] * 0.45);
        _energy = Math.Clamp((_bass * 0.45) + (_mid * 0.35) + (_high * 0.20), 0.0, 1.0);
    }

    private void EnsureClipGeometry()
    {
        if (Math.Abs(_lastClipWidth - _bubbleWidth) < 0.05) return;
        _lastClipWidth = _bubbleWidth;

        var innerW = Math.Max(1.0, _bubbleWidth - 1.0);
        var innerH = CanvasHeight - 1.0;
        var innerR = Math.Min(innerH * 0.5, innerW * 0.5);
        _cavityClip.Rect = new Rect(0.5, 0.5, innerW, innerH);
        _cavityClip.RadiusX = innerR;
        _cavityClip.RadiusY = innerR;

        var rimW = Math.Max(1.0, _bubbleWidth - 1.2);
        var rimH = CanvasHeight - 1.2;
        var rimR = Math.Min(rimH * 0.5, rimW * 0.5);
        _rimOutline.Rect = new Rect(0.6, 0.6, rimW, rimH);
        _rimOutline.RadiusX = rimR;
        _rimOutline.RadiusY = rimR;
    }

    private void EnsurePaletteResources()
    {
        if (!_paletteDirty) return;
        _paletteDirty = false;

        var cA = _primaryColor;
        var cB = _secondaryColor;

        // Cloud A / B 渐变色标按亮/暗岛一次性定好，帧内仅调透明度与坐标/半径
        byte cloudAPeak = _lightSurface ? (byte)0x6E : (byte)0x8E;
        byte cloudAMid = _lightSurface ? (byte)0x2E : (byte)0x38;
        byte cloudBPeak = _lightSurface ? (byte)0x64 : (byte)0x80;
        byte cloudBMid = _lightSurface ? (byte)0x28 : (byte)0x30;

        _cloudABrush.GradientStops = new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(cloudAPeak, cA.R, cA.G, cA.B), 0.0),
            new GradientStop(Color.FromArgb(cloudAMid, cA.R, cA.G, cA.B), 0.55),
            new GradientStop(Color.FromArgb(0x00, cA.R, cA.G, cA.B), 1.0),
        };
        _cloudBBrush.GradientStops = new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(cloudBPeak, cB.R, cB.G, cB.B), 0.0),
            new GradientStop(Color.FromArgb(cloudBMid, cB.R, cB.G, cB.B), 0.58),
            new GradientStop(Color.FromArgb(0x00, cB.R, cB.G, cB.B), 1.0),
        };

        var fill = new SolidColorBrush(Color.FromArgb(0xFF, cA.R, cA.G, cA.B));
        fill.Freeze();
        _ribbonFillBrush = fill;

        var silk1Brush = new SolidColorBrush(Color.FromArgb(0xFF, cA.R, cA.G, cA.B));
        silk1Brush.Freeze();
        var silk1Pen = new Pen(silk1Brush, 1.05) { LineJoin = PenLineJoin.Round };
        silk1Pen.Freeze();
        _silk1Pen = silk1Pen;

        var silk2Brush = new SolidColorBrush(Color.FromArgb(0xFF, cB.R, cB.G, cB.B));
        silk2Brush.Freeze();
        var silk2Pen = new Pen(silk2Brush, 0.95) { LineJoin = PenLineJoin.Round };
        silk2Pen.Freeze();
        _silk2Pen = silk2Pen;

        var rimBrush = new SolidColorBrush(Color.FromArgb(0xFF, cA.R, cA.G, cA.B));
        rimBrush.Freeze();
        var rimPen = new Pen(rimBrush, 1.0);
        rimPen.Freeze();
        _rimPen = rimPen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_presence <= SettleEpsilon || MotionPreferences.IsReducedMotion)
            return;

        EnsureClipGeometry();
        EnsurePaletteResources();

        var alertDamp = _alertTone switch
        {
            AgyContextTone.Critical => 0.40,
            AgyContextTone.Warning => 0.52,
            _ => 1.0,
        };
        var baseVis = _presence * alertDamp;

        // ===== 1. 方案 2 · HomePod 式琉璃光球（严格裁切在气泡内腔） =====
        dc.PushClip(_cavityClip);

        var cavityRect = _cavityClip.Rect;

        // 1a. 低频主色云：顺时针缓旋，聚焦左侧球心，绝不淹没预警态右侧百分比文字
        var driftA = _phaseTime * 1.45;
        var radiusLimit = _bubbleWidth > OrbSize + 1.0 ? 14.5 : 19.5;
        var g1x = Center + (Math.Cos(driftA) * (3.6 + (_bass * 3.1)));
        var g1y = Center + (Math.Sin(driftA) * (3.4 + (_bass * 2.8)));
        var g1r = Math.Min(radiusLimit, 11.5 + (_bass * 6.2));
        var g1Center = new Point(g1x, g1y);
        _cloudABrush.Center = g1Center;
        _cloudABrush.GradientOrigin = g1Center;
        _cloudABrush.RadiusX = g1r;
        _cloudABrush.RadiusY = g1r;

        var cloudAOpacity = Math.Clamp((0.34 + (_bass * 0.66)) * baseVis, 0.0, 1.0);
        if (cloudAOpacity > 0.005)
        {
            dc.PushOpacity(cloudAOpacity);
            dc.DrawRectangle(_cloudABrush, null, cavityRect);
            dc.Pop();
        }

        // 1b. 中频伴生色云：逆向错峰缓旋，营造双色琉璃液态纵深
        var driftB = (-_phaseTime * 1.15) + 1.8;
        var g2x = Center + (Math.Cos(driftB) * (4.4 + (_mid * 2.6)));
        var g2y = Center + (Math.Sin(driftB) * (4.0 + (_mid * 2.3)));
        var g2r = Math.Min(radiusLimit, 10.8 + (_mid * 5.8));
        var g2Center = new Point(g2x, g2y);
        _cloudBBrush.Center = g2Center;
        _cloudBBrush.GradientOrigin = g2Center;
        _cloudBBrush.RadiusX = g2r;
        _cloudBBrush.RadiusY = g2r;

        var cloudBOpacity = Math.Clamp((0.28 + (_mid * 0.72)) * baseVis, 0.0, 1.0);
        if (cloudBOpacity > 0.005)
        {
            dc.PushOpacity(cloudBOpacity);
            dc.DrawRectangle(_cloudBBrush, null, cavityRect);
            dc.Pop();
        }

        // 1c. 表镜顶缘微弧高光（让黑/白球体显出通透玻璃穹顶感）
        var domeOpacity = Math.Clamp(_presence * (_alertTone == AgyContextTone.Unknown ? 1.0 : 0.75), 0.0, 1.0);
        if (domeOpacity > 0.005)
        {
            dc.PushOpacity(domeOpacity);
            dc.DrawRectangle(_lightSurface ? LightDomeBrush : DarkDomeBrush, null, new Rect(0.5, 0.5, cavityRect.Width, 12.5));
            dc.Pop();
        }

        // ===== 2. 方案 4 · 环轨共振丝弦（沿 r=8.6 轨道轻颤，振幅收敛于 [5.6, 12.6]） =====
        var silkVis = Math.Clamp((0.28 + (_energy * 0.72)) * baseVis, 0.0, 1.0);
        if (silkVis > 0.01 && (_energy > 0.004 || _presence > 0.02))
        {
            // 丝弦振幅按 presence × 频谱共同调制：暂停/静音时优雅归回 r=8.6 正圆后隐去
            var env = _presence * (_alertTone == AgyContextTone.Unknown ? 1.0 : 0.72);
            BuildSilkPoints(_silk1Points, phaseOffset: 0.0, freqScale: 1.0, ampScale: 1.06 * env);
            BuildSilkPoints(_silk2Points, phaseOffset: 1.85, freqScale: 1.14, ampScale: 0.94 * env);

            // 2a. 两弦之间的柔光丝带（EvenOdd 填充，极低透明提升层次）
            var ribbonAlpha = Math.Clamp((0.06 + (_energy * 0.14)) * baseVis, 0.0, 0.24);
            if (ribbonAlpha > 0.005 && _ribbonFillBrush is not null)
            {
                var ribbonGeo = BuildClosedPairGeometry(_silk1Points, _silk2Points);
                dc.PushOpacity(ribbonAlpha);
                dc.DrawGeometry(_ribbonFillBrush, null, ribbonGeo);
                dc.Pop();
            }

            // 2b. 主/副共振声波细丝
            if (_silk1Pen is not null)
            {
                var s1Alpha = Math.Clamp((0.34 + (_energy * 0.54)) * baseVis, 0.0, 0.92);
                dc.PushOpacity(s1Alpha);
                dc.DrawGeometry(null, _silk1Pen, BuildClosedCurveGeometry(_silk1Points));
                dc.Pop();
            }

            if (_silk2Pen is not null)
            {
                var s2Alpha = Math.Clamp((0.28 + (_energy * 0.48)) * baseVis, 0.0, 0.84);
                dc.PushOpacity(s2Alpha);
                dc.DrawGeometry(null, _silk2Pen, BuildClosedCurveGeometry(_silk2Points));
                dc.Pop();
            }
        }

        dc.Pop(); // 结束气泡内腔裁切

        // 3. 极微琉璃内缘捕光边（无外溢光晕，仅给黑/白球体添一圈贴壁色彩光泽）
        if (_rimPen is not null)
        {
            var rimAlpha = Math.Clamp((0.14 + (_energy * 0.22)) * baseVis, 0.0, 0.40);
            if (rimAlpha > 0.005)
            {
                dc.PushOpacity(rimAlpha);
                dc.DrawGeometry(null, _rimPen, _rimOutline);
                dc.Pop();
            }
        }
    }

    private void BuildSilkPoints(Point[] dst, double phaseOffset, double freqScale, double ampScale)
    {
        // 利用和角公式把每帧每曲线的三角函数压缩至 6 次
        var p2 = (_phaseTime * 4.2) + phaseOffset;
        var p4 = (-_phaseTime * 5.8) + (phaseOffset * 1.4);
        var p6 = _phaseTime * 7.6 * freqScale;

        var c2 = Math.Cos(p2);
        var s2 = Math.Sin(p2);
        var c4 = Math.Cos(p4);
        var s4 = Math.Sin(p4);
        var c6 = Math.Cos(p6);
        var s6 = Math.Sin(p6);

        var wBass = _bass * 1.65;
        var wMid = _mid * 1.05;
        var wHigh = _high * 0.58;

        for (var i = 0; i < SilkSamples; i++)
        {
            var term2 = ((Sin2[i] * c2) + (Cos2[i] * s2)) * wBass;
            var term4 = ((Sin4[i] * c4) + (Cos4[i] * s4)) * wMid;
            var term6 = ((Cos6[i] * c6) - (Sin6[i] * s6)) * wHigh;
            var r = Math.Clamp(BaseOrbitRadius + ((term2 + term4 + term6) * ampScale), MinSilkRadius, MaxSilkRadius);
            dst[i] = new Point(Center + (UnitCos[i] * r), Center + (UnitSin[i] * r));
        }
    }

    private static StreamGeometry BuildClosedCurveGeometry(Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: false, isClosed: true);
            for (var i = 1; i < pts.Length; i++)
                ctx.LineTo(pts[i], isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildClosedPairGeometry(Point[] ptsA, Point[] ptsB)
    {
        var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(ptsA[0], isFilled: true, isClosed: true);
            for (var i = 1; i < ptsA.Length; i++)
                ctx.LineTo(ptsA[i], isStroked: false, isSmoothJoin: false);

            ctx.BeginFigure(ptsB[0], isFilled: true, isClosed: true);
            for (var i = 1; i < ptsB.Length; i++)
                ctx.LineTo(ptsB[i], isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    private static void RgbToHsl(Color c, out double h, out double s, out double l)
    {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;
        var d = max - min;
        if (d < 1e-6)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d) + (g < b ? 6.0 : 0.0);
        else if (max == g) h = ((b - r) / d) + 2.0;
        else h = ((r - g) / d) + 4.0;
        h /= 6.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s <= 1e-6)
        {
            var v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(v, v, v);
        }

        var q = l < 0.5 ? l * (1.0 + s) : (l + s) - (l * s);
        var p = (2.0 * l) - q;
        var r = HueToChannel(p, q, h + (1.0 / 3.0));
        var g = HueToChannel(p, q, h);
        var b = HueToChannel(p, q, h - (1.0 / 3.0));
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0.0) t += 1.0;
        if (t > 1.0) t -= 1.0;
        if (t < 1.0 / 6.0) return p + ((q - p) * 6.0 * t);
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + ((q - p) * ((2.0 / 3.0) - t) * 6.0);
        return p;
    }
}
