using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>
/// 右侧悬浮气泡内音乐融合层的呈现模式：
/// <list type="bullet">
///   <item><see cref="FullOrb"/>：完整「琉璃光球 + 内环共振丝弦（<c>r=8.6</c>）」，用于 Agent 运行旋转圆球与上下文预警微胶囊；</item>
///   <item><see cref="OrbHalo"/>：「琉璃光球 + 外圈环轨共振丝弦（<c>r≈12.4–13.0</c>）」，用于其他 32×32 圆形悬浮球
///   （AirPods/蓝牙摘戴提示、音量/静音、电源、剪贴板、受限网络、麦克风静音轻提示、单点隐私与 6 条频谱球），完整避让中心图标/圆点/频谱条；</item>
///   <item><see cref="CapsulePerimeter"/>：「双翼琉璃光潮 + 跑道周缘共振丝弦（<c>inset≈2.8px</c>）」，用于全部右侧宽悬浮胶囊
///   （Wi-Fi/No Wi-Fi、U 盘 <c>in/out</c>、整点/自定义报时、电量/大小写/麦克风/亮度/下载/省电/插件通知、后台切歌横幅、AGY/Codex 模型横幅、固定插件微胶囊与双/三点隐私胶囊），
///   沿 32px 跑道内周等弧长闭合律动且与居中文本保留 ≥4px 净空。</item>
/// </list>
/// </summary>
public enum AgyOrbMusicAuraMode
{
    FullOrb = 0,
    OrbHalo = 1,
    CapsulePerimeter = 2,
}

/// <summary>
/// 右侧全部悬浮气泡（32×32 圆球至 250×32 宽胶囊，覆盖 Pill / Expanded / Dot 三态）内的音乐律动融合层（方案 2 琉璃光球 + 方案 4 共振丝弦）：
/// <list type="bullet">
///   <item>底层（琉璃光球）：裁切于气泡内腔的深景双色液态光潮（双径向色云对旋呼吸 + 顶缘表镜微反光 + 琉璃内缘细光边），
///   宽胶囊平滑展开双云分置左右，Agent 预警胶囊保持色云聚焦左侧旋转球后方、绝不遮挡百分比；</item>
///   <item>中层（共振丝弦）：<see cref="AgyOrbMusicAuraMode.FullOrb"/> 紧贴 <see cref="AgySplitSpinner"/> <c>r=8.6</c> 轨道，
///   <see cref="AgyOrbMusicAuraMode.OrbHalo"/> 沿 32px 球体内壁外环律动，<see cref="AgyOrbMusicAuraMode.CapsulePerimeter"/> 沿 32px 跑道内周等弧长闭合律动；
///   三模式共享同一连续跑道参数方程（<c>W → 32</c> 自然退化为正圆），气泡接力切态时丝弦无缝伸缩、零跳变，且中心两弦夹带采用 <c>EvenOdd</c> 填充保持正中完全通透；</item>
///   <item>位于 <c>BodyShape</c> 上方、全部右侧前景控件下方，无论主岛体在歌词页、其他栏、展开卡片还是灵动点态，只要播歌且右侧有悬浮元素即始终在线。</item>
/// </list>
/// 全程零 <c>BlurEffect</c>、预计算 128 点单位谐波表与原地复用的径向画刷，支持 120fps 丝滑渲染与静音/减动效 0% 额外开销。
/// </summary>
public sealed class AgyOrbMusicAura : FrameworkElement
{
    public const double CanvasWidth = 260.0;
    public const double CanvasHeight = 32.0;
    public const double DefaultHaloRadius = 12.4;
    public const double SpectrumHaloRadius = 13.0;
    public const double PrivacyHaloRadius = 12.6;
    public const double CapsulePerimeterRadius = 13.2;

    private const double OrbSize = 32.0;
    private const double Center = OrbSize * 0.5;
    private const double BaseOrbitRadius = 8.6;
    private const double MinSilkRadius = 5.6;
    private const double MaxSilkRadius = 12.6;
    private const double MinHaloRadius = 11.2;
    private const double MaxHaloRadius = 13.8;
    private const double OuterWallSafeRadius = 14.88;
    private const int SilkSamples = 128;

    private const double BandAttackRate = 32.0;
    private const double BandDecayRate = 13.0;
    private const double PresenceAttackRate = 7.5;
    private const double PresenceReleaseRate = 5.5;
    private const double SilkAttackRate = 7.5;
    private const double SilkReleaseRate = 8.5;
    private const double IntensityFollowRate = 9.0;
    private const double MorphFollowRate = 11.0;
    private const double SettleEpsilon = 0.002;
    private const double RadiusSettleEpsilon = 0.01;

    // 预计算 128 点极坐标与 2/4/6 倍谐波单位值：
    // - 圆形路径（FullOrb / OrbHalo）完全零循环内三角函数；
    // - 跑道周缘路径（CapsulePerimeter）沿等弧长共用同一 2/4/6 谐波表且起点对齐 3 点钟方向，W→32 无缝退化无相位扭转。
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
    private AgyOrbMusicAuraMode _mode = AgyOrbMusicAuraMode.FullOrb;
    private double _haloRadius = DefaultHaloRadius;
    private double _bubbleWidth = OrbSize;
    private double _lastClipWidth = -1.0;

    private bool _active;
    private double _presence;
    private double _silkPresence;
    private double _perimeterBlend;
    private double _orbitRadius = BaseOrbitRadius;
    private double _intensityScale = 1.0;
    private double _targetIntensityScale = 1.0;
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

    /// <summary>当前是否存在尚未收敛到稳态的淡入/淡出、形态形变、亮度过渡或频谱回落（静止无声时为 false 以确保 0% 空闲 CPU）。</summary>
    public bool IsTransitioning
    {
        get
        {
            if (MotionPreferences.IsReducedMotion) return false;
            var targetPresence = _active ? 1.0 : 0.0;
            if (Math.Abs(targetPresence - _presence) > SettleEpsilon) return true;
            var targetSilk = _active ? 1.0 : 0.0;
            if (Math.Abs(targetSilk - _silkPresence) > SettleEpsilon) return true;
            if (_presence > SettleEpsilon)
            {
                if (Math.Abs(_targetIntensityScale - _intensityScale) > SettleEpsilon) return true;
                if (Math.Abs(ResolveTargetPerimeterBlend() - _perimeterBlend) > SettleEpsilon) return true;
                if (Math.Abs(ResolveTargetOrbitRadius() - _orbitRadius) > RadiusSettleEpsilon) return true;
            }
            for (var i = 0; i < _bands.Length; i++)
            {
                if (_bands[i] > SettleEpsilon) return true;
            }
            return false;
        }
    }

    /// <summary>当前平滑存在度（0–1），供单元测试验证淡入/淡出与归零。</summary>
    public double Presence => _presence;

    /// <summary>当前共振丝弦存在度（0–1，三模式均随播歌激活，暂停或减动效平滑归 0）。</summary>
    public double SilkPresence => _silkPresence;

    /// <summary>当前周缘展开混合度（0 = FullOrb 内环聚焦，1 = OrbHalo / CapsulePerimeter 周缘贴壁展开）。</summary>
    public double PerimeterBlend => _perimeterBlend;

    /// <summary>当前丝弦基准半径（FullOrb 8.6，OrbHalo 12.4–13.0，CapsulePerimeter 13.2）。</summary>
    public double OrbitRadius => _orbitRadius;

    /// <summary>当前呈现模式（FullOrb / OrbHalo / CapsulePerimeter）。</summary>
    public AgyOrbMusicAuraMode Mode => _mode;

    /// <summary>当前 OrbHalo 目标外环半径。</summary>
    public double HaloRadius => _haloRadius;

    /// <summary>当前目标亮度系数（0.15–1.0）。</summary>
    public double IntensityScale => _targetIntensityScale;

    /// <summary>当前融合层平滑总能量（0–1），供单元测试验证频谱响应与衰减。</summary>
    public double Energy => _energy;

    /// <summary>当前主色与伴生色，供单元测试验证艺人主题色与封面派生双色。</summary>
    public (Color Primary, Color Secondary) ActiveColors => (_primaryColor, _secondaryColor);

    /// <summary>当前内部气泡裁切宽度（DIP，32 为正圆，横幅态最高支持 260）。</summary>
    public double BubbleWidth => _bubbleWidth;

    public void SetActive(bool active)
    {
        var effective = active && !MotionPreferences.IsReducedMotion;
        if (_active == effective) return;
        _active = effective;
        if (effective)
        {
            if (_presence <= SettleEpsilon)
            {
                _perimeterBlend = ResolveTargetPerimeterBlend();
                _orbitRadius = ResolveTargetOrbitRadius();
                _intensityScale = _targetIntensityScale;
            }
            _isSettled = false;
        }
        InvalidateVisual();
    }

    public void SetMode(AgyOrbMusicAuraMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        if (_presence <= SettleEpsilon)
        {
            _perimeterBlend = ResolveTargetPerimeterBlend();
            _orbitRadius = ResolveTargetOrbitRadius();
        }
        if (_presence > SettleEpsilon || _active)
        {
            _isSettled = false;
            InvalidateVisual();
        }
    }

    public void SetHaloRadius(double radius)
    {
        var clamped = double.IsFinite(radius) ? Math.Clamp(radius, MinHaloRadius, MaxHaloRadius) : DefaultHaloRadius;
        if (Math.Abs(_haloRadius - clamped) < 0.01) return;
        _haloRadius = clamped;
        if (_presence <= SettleEpsilon)
        {
            _orbitRadius = ResolveTargetOrbitRadius();
        }
        else if (_mode == AgyOrbMusicAuraMode.OrbHalo)
        {
            _isSettled = false;
            InvalidateVisual();
        }
    }

    public void SetIntensityScale(double scale)
    {
        var clamped = double.IsFinite(scale) ? Math.Clamp(scale, 0.15, 1.0) : 1.0;
        if (Math.Abs(_targetIntensityScale - clamped) < 0.005) return;
        _targetIntensityScale = clamped;
        if (_presence <= SettleEpsilon)
            _intensityScale = clamped;
        else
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
        double phaseTime = 1.25,
        AgyOrbMusicAuraMode? mode = null,
        double? intensityScale = null,
        double? haloRadius = null)
    {
        if (mode is { } m) _mode = m;
        if (haloRadius is { } hr && double.IsFinite(hr))
            _haloRadius = Math.Clamp(hr, MinHaloRadius, MaxHaloRadius);
        if (intensityScale is { } s && double.IsFinite(s))
        {
            _targetIntensityScale = Math.Clamp(s, 0.15, 1.0);
            _intensityScale = _targetIntensityScale;
        }
        else
        {
            _intensityScale = _targetIntensityScale;
        }

        _active = active && !MotionPreferences.IsReducedMotion;
        _presence = _active ? Math.Clamp(presence, 0.0, 1.0) : 0.0;
        _silkPresence = _presence;
        _perimeterBlend = ResolveTargetPerimeterBlend();
        _orbitRadius = ResolveTargetOrbitRadius();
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

    /// <summary>纯几何测试辅助：按当前状态计算双丝弦点列并返回边界与中部文字区净空信息。</summary>
    internal (double MinX, double MaxX, double MinY, double MaxY, double MinCenterTextBandDist) MeasureSilkGeometryForTest()
    {
        var env = _presence * _silkPresence * (_alertTone == AgyContextTone.Unknown ? 1.0 : 0.72);
        BuildSilkPoints(_silk1Points, phaseOffset: 0.0, freqScale: 1.0, ampScale: 1.06 * env);
        BuildSilkPoints(_silk2Points, phaseOffset: 1.85, freqScale: 1.14, ampScale: 0.94 * env);

        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;
        var minTextClearance = double.PositiveInfinity;

        // 跑道胶囊居中 11.5px 文本区域大致占据 x ∈ [12, W-12], y ∈ [9.0, 23.0]（与全部右侧胶囊 12px 左右内边距对齐）
        var textLeft = 12.0;
        var textRight = Math.Max(textLeft, _bubbleWidth - 12.0);

        void Inspect(Point[] pts)
        {
            for (var i = 0; i < pts.Length; i++)
            {
                var p = pts[i];
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;

                if (_bubbleWidth > OrbSize + 4.0 && p.X >= textLeft && p.X <= textRight)
                {
                    var d = p.Y < Center ? (9.0 - p.Y) : (p.Y - 23.0);
                    if (d < minTextClearance) minTextClearance = d;
                }
            }
        }

        Inspect(_silk1Points);
        Inspect(_silk2Points);
        if (double.IsPositiveInfinity(minTextClearance)) minTextClearance = 0.0;
        return (minX, maxX, minY, maxY, minTextClearance);
    }

    /// <summary>立即归零并释放动态渲染需求（暂停、隐藏或开启减少动画时调用）。</summary>
    public void Reset()
    {
        _active = false;
        _presence = 0.0;
        _silkPresence = 0.0;
        _perimeterBlend = ResolveTargetPerimeterBlend();
        _orbitRadius = ResolveTargetOrbitRadius();
        _intensityScale = _targetIntensityScale;
        _phaseTime = 0.0;
        _bass = 0.0;
        _mid = 0.0;
        _high = 0.0;
        _energy = 0.0;
        Array.Clear(_bands);
        _isSettled = true;
        InvalidateVisual();
    }

    /// <summary>120fps 逐帧推进：更新频谱包络、存在度、丝弦形态形变与轨道相位。</summary>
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
        var anyStateMoved = false;

        var targetPresence = _active ? 1.0 : 0.0;
        if (Math.Abs(targetPresence - _presence) > SettleEpsilon)
        {
            var presenceRate = targetPresence > _presence ? PresenceAttackRate : PresenceReleaseRate;
            var pAlpha = 1.0 - Math.Exp(-presenceRate * dt);
            _presence += (targetPresence - _presence) * pAlpha;
            if (Math.Abs(targetPresence - _presence) <= SettleEpsilon)
                _presence = targetPresence;
            anyStateMoved = true;
        }
        else if (_presence != targetPresence)
        {
            _presence = targetPresence;
            anyStateMoved = true;
        }

        var targetSilk = _active ? 1.0 : 0.0;
        if (Math.Abs(targetSilk - _silkPresence) > SettleEpsilon)
        {
            var silkRate = targetSilk > _silkPresence ? SilkAttackRate : SilkReleaseRate;
            var sAlpha = 1.0 - Math.Exp(-silkRate * dt);
            _silkPresence += (targetSilk - _silkPresence) * sAlpha;
            if (Math.Abs(targetSilk - _silkPresence) <= SettleEpsilon)
                _silkPresence = targetSilk;
            anyStateMoved = true;
        }
        else if (_silkPresence != targetSilk)
        {
            _silkPresence = targetSilk;
            anyStateMoved = true;
        }

        var targetPerimeter = ResolveTargetPerimeterBlend();
        if (Math.Abs(targetPerimeter - _perimeterBlend) > SettleEpsilon)
        {
            var mAlpha = 1.0 - Math.Exp(-MorphFollowRate * dt);
            _perimeterBlend += (targetPerimeter - _perimeterBlend) * mAlpha;
            if (Math.Abs(targetPerimeter - _perimeterBlend) <= SettleEpsilon)
                _perimeterBlend = targetPerimeter;
            anyStateMoved = true;
        }
        else if (_perimeterBlend != targetPerimeter)
        {
            _perimeterBlend = targetPerimeter;
            anyStateMoved = true;
        }

        var targetRadius = ResolveTargetOrbitRadius();
        if (Math.Abs(targetRadius - _orbitRadius) > RadiusSettleEpsilon)
        {
            var rAlpha = 1.0 - Math.Exp(-MorphFollowRate * dt);
            _orbitRadius += (targetRadius - _orbitRadius) * rAlpha;
            if (Math.Abs(targetRadius - _orbitRadius) <= RadiusSettleEpsilon)
                _orbitRadius = targetRadius;
            anyStateMoved = true;
        }
        else if (_orbitRadius != targetRadius)
        {
            _orbitRadius = targetRadius;
            anyStateMoved = true;
        }

        if (Math.Abs(_targetIntensityScale - _intensityScale) > SettleEpsilon)
        {
            var iAlpha = 1.0 - Math.Exp(-IntensityFollowRate * dt);
            _intensityScale += (_targetIntensityScale - _intensityScale) * iAlpha;
            if (Math.Abs(_targetIntensityScale - _intensityScale) <= SettleEpsilon)
                _intensityScale = _targetIntensityScale;
            anyStateMoved = true;
        }
        else if (_intensityScale != _targetIntensityScale)
        {
            _intensityScale = _targetIntensityScale;
            anyStateMoved = true;
        }

        var riseAlpha = (float)(1.0 - Math.Exp(-BandAttackRate * dt));
        var fallAlpha = (float)(1.0 - Math.Exp(-BandDecayRate * dt));

        var hasLiveTargets = _active && !spectrumTargets.IsEmpty;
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
                if (cur != target)
                {
                    _bands[i] = target;
                    anyStateMoved = true;
                }
            }
            else
            {
                var updated = cur + (diff * (diff > 0.0f ? riseAlpha : fallAlpha));
                _bands[i] = MathF.Abs(target - updated) <= SettleEpsilon ? target : updated;
                anyStateMoved = true;
            }
            if (_bands[i] > SettleEpsilon) anyBandAboveFloor = true;
        }

        RecomputeEnergyMetrics();

        if (_presence > SettleEpsilon && (hasLiveTargets || anyBandAboveFloor || anyStateMoved))
        {
            _phaseTime = (_phaseTime + dt) % (Math.Tau * 100.0);
        }

        if (!_active && _presence <= SettleEpsilon && !anyBandAboveFloor)
        {
            Reset();
            return;
        }

        _isSettled = !_active && _presence <= SettleEpsilon && !anyBandAboveFloor;
        if (hasLiveTargets || anyBandAboveFloor || anyStateMoved)
            InvalidateVisual();
    }

    private double ResolveTargetPerimeterBlend() => _mode == AgyOrbMusicAuraMode.FullOrb ? 0.0 : 1.0;

    private double ResolveTargetOrbitRadius() => _mode switch
    {
        AgyOrbMusicAuraMode.FullOrb => BaseOrbitRadius,
        AgyOrbMusicAuraMode.OrbHalo => _haloRadius,
        _ => CapsulePerimeterRadius,
    };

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
        var baseVis = _presence * alertDamp * _intensityScale;

        // ===== 1. 方案 2 · HomePod 式琉璃光球 / 内腔光潮（严格裁切在气泡内腔） =====
        dc.PushClip(_cavityClip);

        var cavityRect = _cavityClip.Rect;
        var extraW = Math.Max(0.0, _bubbleWidth - OrbSize);
        var wideFactor = _perimeterBlend * Math.Clamp(extraW / 24.0, 0.0, 1.0);

        // 1a. 低频主色云：圆球态居中 (16,16)；宽胶囊态随 wideFactor 平滑展翼至左中段，Agent 预警态保持聚焦左侧不挡百分比
        var driftA = _phaseTime * 1.45;
        var orbRadiusLimit = extraW > 1.0 && _perimeterBlend < 0.5 ? 14.5 : 19.5;
        var orbG1X = Center + (Math.Cos(driftA) * (3.6 + (_bass * 3.1)));
        var orbG1Y = Center + (Math.Sin(driftA) * (3.4 + (_bass * 2.8)));
        var orbR1 = Math.Min(orbRadiusLimit, 11.5 + (_bass * 6.2));

        var wideSpreadX = Math.Clamp(_bubbleWidth * 0.36, 16.0, 76.0);
        var wideG1X = (_bubbleWidth * 0.30) + (Math.Cos(driftA) * (4.0 + (_bass * 4.5)));
        var wideG1Y = Center + (Math.Sin(driftA) * (3.2 + (_bass * 2.5)));
        var wideR1X = wideSpreadX + (_bass * 9.0);
        var wideR1Y = 17.0 + (_bass * 5.0);

        var g1Center = new Point(Lerp(orbG1X, wideG1X, wideFactor), Lerp(orbG1Y, wideG1Y, wideFactor));
        _cloudABrush.Center = g1Center;
        _cloudABrush.GradientOrigin = g1Center;
        _cloudABrush.RadiusX = Lerp(orbR1, wideR1X, wideFactor);
        _cloudABrush.RadiusY = Lerp(orbR1, wideR1Y, wideFactor);

        var cloudAOpacity = Math.Clamp((0.34 + (_bass * 0.66)) * baseVis, 0.0, 1.0);
        if (cloudAOpacity > 0.005)
        {
            dc.PushOpacity(cloudAOpacity);
            dc.DrawRectangle(_cloudABrush, null, cavityRect);
            dc.Pop();
        }

        // 1b. 中频伴生色云：逆向错峰缓旋，宽胶囊态分布在右中段平衡双色流光
        var driftB = (-_phaseTime * 1.15) + 1.8;
        var orbG2X = Center + (Math.Cos(driftB) * (4.4 + (_mid * 2.6)));
        var orbG2Y = Center + (Math.Sin(driftB) * (4.0 + (_mid * 2.3)));
        var orbR2 = Math.Min(orbRadiusLimit, 10.8 + (_mid * 5.8));

        var wideG2X = (_bubbleWidth * 0.70) + (Math.Cos(driftB) * (4.5 + (_mid * 4.0)));
        var wideG2Y = Center + (Math.Sin(driftB) * (3.6 + (_mid * 2.2)));
        var wideR2X = wideSpreadX + (_mid * 8.0);
        var wideR2Y = 16.0 + (_mid * 4.5);

        var g2Center = new Point(Lerp(orbG2X, wideG2X, wideFactor), Lerp(orbG2Y, wideG2Y, wideFactor));
        _cloudBBrush.Center = g2Center;
        _cloudBBrush.GradientOrigin = g2Center;
        _cloudBBrush.RadiusX = Lerp(orbR2, wideR2X, wideFactor);
        _cloudBBrush.RadiusY = Lerp(orbR2, wideR2Y, wideFactor);

        var cloudBOpacity = Math.Clamp((0.28 + (_mid * 0.72)) * baseVis, 0.0, 1.0);
        if (cloudBOpacity > 0.005)
        {
            dc.PushOpacity(cloudBOpacity);
            dc.DrawRectangle(_cloudBBrush, null, cavityRect);
            dc.Pop();
        }

        // 1c. 表镜顶缘微弧高光（让黑/白球体与微胶囊显出通透玻璃穹顶感）
        var domeOpacity = Math.Clamp(_presence * _intensityScale * (_alertTone == AgyContextTone.Unknown ? 1.0 : 0.75), 0.0, 1.0);
        if (domeOpacity > 0.005)
        {
            dc.PushOpacity(domeOpacity);
            dc.DrawRectangle(_lightSurface ? LightDomeBrush : DarkDomeBrush, null, new Rect(0.5, 0.5, cavityRect.Width, 12.5));
            dc.Pop();
        }

        // ===== 2. 方案 4 · 共振丝弦（FullOrb 内环 / OrbHalo 外环 / CapsulePerimeter 跑道内周连续形态） =====
        var silkBase = baseVis * _silkPresence;
        var silkVis = Math.Clamp((0.28 + (_energy * 0.72)) * silkBase, 0.0, 1.0);
        if (_silkPresence > SettleEpsilon && silkVis > 0.01 && (_energy > 0.004 || _presence > 0.02))
        {
            var env = _presence * _silkPresence * (_alertTone == AgyContextTone.Unknown ? 1.0 : 0.72);
            BuildSilkPoints(_silk1Points, phaseOffset: 0.0, freqScale: 1.0, ampScale: 1.06 * env);
            BuildSilkPoints(_silk2Points, phaseOffset: 1.85, freqScale: 1.14, ampScale: 0.94 * env);

            // 2a. 两弦之间的柔光丝带（EvenOdd 填充：仅填两弦夹缝，气泡正中保持 100% 透明不遮挡文字与图标）
            var ribbonAlpha = Math.Clamp((0.06 + (_energy * 0.14)) * silkBase, 0.0, 0.24);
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
                var s1Alpha = Math.Clamp((0.34 + (_energy * 0.54)) * silkBase, 0.0, 0.92);
                dc.PushOpacity(s1Alpha);
                dc.DrawGeometry(null, _silk1Pen, BuildClosedCurveGeometry(_silk1Points));
                dc.Pop();
            }

            if (_silk2Pen is not null)
            {
                var s2Alpha = Math.Clamp((0.28 + (_energy * 0.48)) * silkBase, 0.0, 0.84);
                dc.PushOpacity(s2Alpha);
                dc.DrawGeometry(null, _silk2Pen, BuildClosedCurveGeometry(_silk2Points));
                dc.Pop();
            }
        }

        dc.Pop(); // 结束气泡内腔裁切

        // 3. 极微琉璃内缘捕光边（无外溢光晕，仅给黑/白气泡添一圈贴壁色彩光泽）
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
        // 利用和角公式把每帧每曲线的谐波三角函数压缩至 6 次
        var p2 = (_phaseTime * 4.2) + phaseOffset;
        var p4 = (-_phaseTime * 5.8) + (phaseOffset * 1.4);
        var p6 = _phaseTime * 7.6 * freqScale;

        var c2 = Math.Cos(p2);
        var s2 = Math.Sin(p2);
        var c4 = Math.Cos(p4);
        var s4 = Math.Sin(p4);
        var c6 = Math.Cos(p6);
        var s6 = Math.Sin(p6);

        var r0 = _orbitRadius;
        var ampMult = Lerp(1.0, 0.72, _perimeterBlend) * ampScale;
        var wBass = _bass * 1.65;
        var wMid = _mid * 1.05;
        var wHigh = _high * 0.58;

        var minDelta = Lerp(MinSilkRadius - BaseOrbitRadius, -1.80, _perimeterBlend);
        var maxDelta = Math.Min(Lerp(MaxSilkRadius - BaseOrbitRadius, 1.85, _perimeterBlend), OuterWallSafeRadius - r0);

        var straightLen = Math.Max(0.0, _bubbleWidth - OrbSize) * _perimeterBlend;
        if (straightLen <= 0.01)
        {
            // 纯圆形快速路径（FullOrb 与 32px OrbHalo）：零循环内三角函数
            for (var i = 0; i < SilkSamples; i++)
            {
                var term2 = ((Sin2[i] * c2) + (Cos2[i] * s2)) * wBass;
                var term4 = ((Sin4[i] * c4) + (Cos4[i] * s4)) * wMid;
                var term6 = ((Cos6[i] * c6) - (Sin6[i] * s6)) * wHigh;
                var delta = Math.Clamp((term2 + term4 + term6) * ampMult, minDelta, maxDelta);
                var r = r0 + delta;
                dst[i] = new Point(Center + (UnitCos[i] * r), Center + (UnitSin[i] * r));
            }
            return;
        }

        // 跑道胶囊等弧长闭合路径：起点位于右侧 3 点钟方向，顺时针绕行，L→0 时与圆形路径逐点连续重合
        var leftCx = Center;
        var rightCx = Center + straightLen;
        var arcQuarter = (Math.PI * 0.5) * r0;
        var arcHalf = Math.PI * r0;
        var totalPerimeter = (2.0 * straightLen) + (Math.Tau * r0);
        var invR0 = 1.0 / r0;

        var seg1End = arcQuarter;
        var seg2End = seg1End + straightLen;
        var seg3End = seg2End + arcHalf;
        var seg4End = seg3End + straightLen;

        for (var i = 0; i < SilkSamples; i++)
        {
            var term2 = ((Sin2[i] * c2) + (Cos2[i] * s2)) * wBass;
            var term4 = ((Sin4[i] * c4) + (Cos4[i] * s4)) * wMid;
            var term6 = ((Cos6[i] * c6) - (Sin6[i] * s6)) * wHigh;
            var delta = Math.Clamp((term2 + term4 + term6) * ampMult, minDelta, maxDelta);

            var s = (i * totalPerimeter) / SilkSamples;
            double bx, by, nx, ny;
            if (s < seg1End)
            {
                var theta = s * invR0;
                (ny, nx) = Math.SinCos(theta);
                bx = rightCx + (r0 * nx);
                by = Center + (r0 * ny);
            }
            else if (s < seg2End)
            {
                bx = rightCx - (s - seg1End);
                by = Center + r0;
                nx = 0.0;
                ny = 1.0;
            }
            else if (s < seg3End)
            {
                var theta = (Math.PI * 0.5) + ((s - seg2End) * invR0);
                (ny, nx) = Math.SinCos(theta);
                bx = leftCx + (r0 * nx);
                by = Center + (r0 * ny);
            }
            else if (s < seg4End)
            {
                bx = leftCx + (s - seg3End);
                by = Center - r0;
                nx = 0.0;
                ny = -1.0;
            }
            else
            {
                var theta = (Math.PI * 1.5) + ((s - seg4End) * invR0);
                (ny, nx) = Math.SinCos(theta);
                bx = rightCx + (r0 * nx);
                by = Center + (r0 * ny);
            }

            dst[i] = new Point(bx + (nx * delta), by + (ny * delta));
        }
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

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
