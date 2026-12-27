using System;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// 艺人专属开场通用退场色板（黑岛 / 白岛双主题连续自适应）。
/// 每位已有艺人（花譜 / 初音未来 / Alan Walker）拥有呼应各自开场视觉的定制散景与薄雾色板；
/// 未来新增任何艺人开场若未显式注册色板，将自动基于当前曲目封面主色（或默认温润星尘白金）派生色板，开箱即享同款退场。
/// </summary>
internal readonly record struct ArtistExitPalette(
    Color[] DarkBokeh,
    Color[] LightBokeh,
    Color DarkMistCore,
    Color LightMistCore,
    Color DarkMistEdge,
    Color LightMistEdge,
    Color DarkRim,
    Color LightRim)
{
    private static readonly ArtistExitPalette KafPalette = new(
        DarkBokeh:
        [
            Color.FromRgb(0xFF, 0xAF, 0xD4), // 樱雪粉
            Color.FromRgb(0xFF, 0x8A, 0xC0), // 绯樱玫粉
            Color.FromRgb(0x8C, 0xDE, 0xFF), // 冰川青蓝
            Color.FromRgb(0xFF, 0xF0, 0xC8), // 暖象牙金
            Color.FromRgb(0xB8, 0x9E, 0xFF), // 暮光浅紫
        ],
        LightBokeh:
        [
            Color.FromRgb(0xE8, 0x58, 0x95), // 山茶玫粉
            Color.FromRgb(0xD0, 0x3A, 0x75), // 深樱红
            Color.FromRgb(0x34, 0x88, 0xC4), // 清澈苍蓝
            Color.FromRgb(0xE5, 0xA4, 0x42), // 暖琥珀金
            Color.FromRgb(0x7A, 0x6E, 0xE0), // 鸢尾紫
        ],
        DarkMistCore: Color.FromRgb(0xFF, 0xAB, 0xC9),
        LightMistCore: Color.FromRgb(0xED, 0x79, 0xAC),
        DarkMistEdge: Color.FromRgb(0x9F, 0x92, 0xFF),
        LightMistEdge: Color.FromRgb(0x67, 0x73, 0xDF),
        DarkRim: Color.FromRgb(0xFF, 0xAF, 0xD4),
        LightRim: Color.FromRgb(0xD9, 0x45, 0x80));

    private static readonly ArtistExitPalette MikuPalette = new(
        DarkBokeh:
        [
            Color.FromRgb(0x7A, 0xFF, 0xDC), // 青瓷薄荷
            Color.FromRgb(0x7A, 0xDA, 0xFF), // 清透冰蓝
            Color.FromRgb(0xA2, 0x8F, 0xFF), // 苍穹星紫
            Color.FromRgb(0xE6, 0xFF, 0xFF), // 极光银白
            Color.FromRgb(0xFF, 0x66, 0x9D), // 玫红微点（呼应 M04 玫红折线）
        ],
        LightBokeh:
        [
            Color.FromRgb(0x16, 0x8A, 0x8A), // 深青瓷
            Color.FromRgb(0x0E, 0x74, 0xB8), // 深苍穹蓝
            Color.FromRgb(0x57, 0x55, 0xBE), // 靛紫
            Color.FromRgb(0x2E, 0xA3, 0xC4), // 冰青
            Color.FromRgb(0xD9, 0x1E, 0x61), // 深玫红点缀
        ],
        DarkMistCore: Color.FromRgb(0x79, 0xDF, 0xFF),
        LightMistCore: Color.FromRgb(0x2E, 0x9E, 0xC8),
        DarkMistEdge: Color.FromRgb(0xA2, 0x8F, 0xFF),
        LightMistEdge: Color.FromRgb(0x57, 0x55, 0xBE),
        DarkRim: Color.FromRgb(0x7A, 0xDA, 0xFF),
        LightRim: Color.FromRgb(0x0E, 0x74, 0xB8));

    private static readonly ArtistExitPalette AlanWalkerPalette = new(
        DarkBokeh:
        [
            Color.FromRgb(0xFF, 0xFF, 0xFF), // 极简星白
            Color.FromRgb(0xCB, 0xE4, 0xFF), // 冰雾银蓝
            Color.FromRgb(0x8E, 0xC5, 0xFF), // 极光冷青
            Color.FromRgb(0xD8, 0xE1, 0xEC), // 霜白微灰
            Color.FromRgb(0xB8, 0xC7, 0xFF), // 暮光浅靛
        ],
        LightBokeh:
        [
            Color.FromRgb(0x1D, 0x1D, 0x1F), // 墨黑钢笔
            Color.FromRgb(0x4A, 0x5D, 0x7A), // 雾蓝灰
            Color.FromRgb(0x2B, 0x6C, 0xB0), // 深冷青
            Color.FromRgb(0x6E, 0x7B, 0x8B), // 银灰
            Color.FromRgb(0x5A, 0x67, 0xD8), // 暮蓝
        ],
        DarkMistCore: Color.FromRgb(0xDC, 0xEB, 0xFF),
        LightMistCore: Color.FromRgb(0x56, 0x6B, 0x8A),
        DarkMistEdge: Color.FromRgb(0x8B, 0xA8, 0xD6),
        LightMistEdge: Color.FromRgb(0x7A, 0x8E, 0xAD),
        DarkRim: Color.FromRgb(0xE6, 0xF0, 0xFF),
        LightRim: Color.FromRgb(0x3B, 0x4D, 0x66));

    private static readonly ArtistExitPalette DefaultPalette = new(
        DarkBokeh:
        [
            Color.FromRgb(0xFF, 0xF6, 0xE5), // 温润星白
            Color.FromRgb(0xFF, 0xDC, 0xA8), // 柔香槟金
            Color.FromRgb(0xB8, 0xDC, 0xFF), // 清霜淡蓝
            Color.FromRgb(0xF5, 0xD0, 0xFE), // 轻雾微紫
            Color.FromRgb(0xE2, 0xE8, 0xF0), // 银星尘
        ],
        LightBokeh:
        [
            Color.FromRgb(0x8C, 0x62, 0x26), // 古铜暖金
            Color.FromRgb(0xB8, 0x7A, 0x28), // 琥珀金
            Color.FromRgb(0x3A, 0x72, 0xA8), // 灰蓝
            Color.FromRgb(0x7C, 0x52, 0x95), // 淡梅紫
            Color.FromRgb(0x52, 0x58, 0x66), // 烟灰
        ],
        DarkMistCore: Color.FromRgb(0xFF, 0xE6, 0xC2),
        LightMistCore: Color.FromRgb(0xC8, 0x8F, 0x3A),
        DarkMistEdge: Color.FromRgb(0xB4, 0xC6, 0xF0),
        LightMistEdge: Color.FromRgb(0x6D, 0x7E, 0xA6),
        DarkRim: Color.FromRgb(0xFF, 0xE4, 0xB8),
        LightRim: Color.FromRgb(0xB0, 0x78, 0x24));

    internal static ArtistExitPalette For(IslandWindow.ArtistIntroKind kind, Color? fallbackAccent = null) => kind switch
    {
        IslandWindow.ArtistIntroKind.Kaf => KafPalette,
        IslandWindow.ArtistIntroKind.Miku => MikuPalette,
        IslandWindow.ArtistIntroKind.AlanWalker => AlanWalkerPalette,
        _ => fallbackAccent is { } accent ? BuildAccentDerived(accent) : DefaultPalette,
    };

    private static ArtistExitPalette BuildAccentDerived(Color accent)
    {
        var max = Math.Max(accent.R, Math.Max(accent.G, accent.B));
        var min = Math.Min(accent.R, Math.Min(accent.G, accent.B));
        if (max - min < 18)
            return DefaultPalette;

        var darkMain = Mix(accent, Colors.White, 0.36);
        var darkSoft = Mix(accent, Colors.White, 0.62);
        var darkComp = Color.FromRgb(
            (byte)Math.Clamp(Math.Round((accent.B * 0.55) + (accent.R * 0.45) + 48), 0, 255),
            (byte)Math.Clamp(Math.Round((accent.R * 0.45) + (accent.G * 0.55) + 42), 0, 255),
            (byte)Math.Clamp(Math.Round((accent.G * 0.45) + (accent.B * 0.55) + 56), 0, 255));
        var lightMain = Mix(accent, Color.FromRgb(0x1D, 0x1D, 0x1F), 0.32);
        var lightDeep = Mix(accent, Color.FromRgb(0x1D, 0x1D, 0x1F), 0.48);
        var lightComp = Mix(darkComp, Color.FromRgb(0x1D, 0x1D, 0x1F), 0.42);

        return new ArtistExitPalette(
            DarkBokeh: [darkMain, darkSoft, darkComp, Color.FromRgb(0xFF, 0xF4, 0xDC), Mix(darkComp, Colors.White, 0.42)],
            LightBokeh: [lightMain, lightDeep, lightComp, Color.FromRgb(0xB8, 0x7A, 0x28), Mix(lightComp, Color.FromRgb(0x28, 0x2C, 0x38), 0.25)],
            DarkMistCore: darkMain,
            LightMistCore: lightMain,
            DarkMistEdge: darkComp,
            LightMistEdge: lightComp,
            DarkRim: darkSoft,
            LightRim: lightMain);
    }

    private static Color Mix(Color a, Color b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * k)),
            (byte)Math.Round(a.G + ((b.G - a.G) * k)),
            (byte)Math.Round(a.B + ((b.B - a.B) * k)));
    }
}

/// <summary>
/// 艺人专属开场统一谢幕退场层（KE05 · 星尘浮华 / Stardust Dissolve &amp; Breath）：
/// 适用于花譜（K01）、初音未来（M04）、Alan Walker（AW-2）及未来所有新增的艺人专属开场。
/// - 0.00–0.42 进度段：开场字标与 H1 歌名微幅呼吸外扩轻升，在艺人主题薄雾光晕中温润溶入星尘；
/// - 0.42–0.90 进度段：严守零重影隔离，专辑封面（附一瞬主题色自适应微框）、歌词/标题文本槽（微缩上浮凝结）与频谱
///   按呼吸节拍依次清透显影；
/// - 全程 24 颗预冻结径向渐变光学散景圆点与四芒星芒缓缓升腾消隐，零 BlurEffect、稳态零堆分配，
///   支持黑/白双岛连续插值自适应，完播或被打断即刻摘除渲染保持空闲 0% CPU。
/// </summary>
internal sealed class ArtistIntroExitView : FrameworkElement
{
    internal const double TotalDurationSeconds = 0.88;
    internal const double OldFadeEndFraction = 0.42;
    internal const double ArtRevealStartFraction = 0.42;
    internal const double TextRevealStartFraction = 0.45;
    internal const double SpectrumRevealStartFraction = 0.56;
    internal const int ParticleCount = 24;
    private const int PaletteColorCount = 5;

    private static readonly Geometry UnitStar = Freeze(
        Geometry.Parse("M0,-1.2 Q0.09,-0.09 1,0 Q0.09,0.09 0,1.2 Q-0.09,0.09 -1,0 Q-0.09,-0.09 0,-1.2 Z"));

    private readonly record struct ParticleSpec(
        double Delay,
        double Duration,
        double NormX,
        double NormStartY,
        double DriftFractionY,
        double Size,
        bool IsStar,
        int ColorIndex);

    private static readonly ParticleSpec[] Particles = BuildParticles();

    internal readonly record struct FrameState(
        double Progress,
        double OldOverlayAlpha,
        double OldLockupExtraScale,
        double OldLockupShiftY,
        double OldTitleShiftY,
        double OldFlowerExtraRotDeg,
        double OldFieldAlpha,
        double MistAlpha,
        double ArtOpacity,
        double ArtScale,
        double ArtRimOpacity,
        double TextOpacity,
        double TextScale,
        double TextOffsetY,
        double SpectrumOpacity,
        double SpectrumScaleY,
        bool Completed);

    private readonly MatrixTransform[] _starTransforms;
    private readonly SolidColorBrush[] _starBrushes = new SolidColorBrush[PaletteColorCount];
    private readonly RadialGradientBrush[] _bokehBrushes = new RadialGradientBrush[PaletteColorCount];
    private RadialGradientBrush? _mistBrush;

    private double _elapsedSeconds = -1.0;
    private double _pillWidth = 320.0;
    private double _pillHeight = 54.0;
    private double _lightAmount = -1.0;
    private IslandWindow.ArtistIntroKind _paletteKind = IslandWindow.ArtistIntroKind.None;
    private Color? _fallbackAccent;
    private bool _paletteBuilt;
    private FrameState _frame;

    internal SolidColorBrush RimBrush { get; private set; } = Brushes.Transparent;
    internal IslandWindow.ArtistIntroKind ActiveKindForTest => _paletteKind;
    internal double ElapsedSecondsForTest => _elapsedSeconds;
    internal FrameState CurrentFrameForTest => _frame;

    public ArtistIntroExitView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        var starCount = 0;
        for (var i = 0; i < Particles.Length; i++)
        {
            if (Particles[i].IsStar) starCount++;
        }
        _starTransforms = new MatrixTransform[starCount];
        for (var i = 0; i < _starTransforms.Length; i++)
            _starTransforms[i] = new MatrixTransform();
    }

    /// <summary>
    /// 纯函数求值 KE05「星尘浮华」完整 0.88s 退场时间轴：
    /// 严守 <c>OldOverlayAlpha == 0</c> 先于任何新层显影（<c>p = 0.42</c> 精确分界），杜绝旧新叠字重影。
    /// </summary>
    internal static FrameState EvaluateFrame(double elapsedSeconds)
    {
        var t = double.IsFinite(elapsedSeconds) ? Math.Max(0.0, elapsedSeconds) : 0.0;
        var p = Math.Clamp(t / TotalDurationSeconds, 0.0, 1.0);

        // 1. 旧层呼吸外扩微升并温润溶入星尘（p >= 0.42 严格归零）
        var breathOut = EaseOutCubic(InvLerp(0.0, 0.44, p));
        var oldOverlayAlpha = p >= OldFadeEndFraction ? 0.0 : 1.0 - SmoothStep(0.04, OldFadeEndFraction, p);
        var oldLockupExtraScale = Lerp(1.0, 1.05, breathOut);
        var oldLockupShiftY = -3.5 * breathOut;
        var oldTitleShiftY = -4.5 * breathOut;
        var oldFlowerExtraRotDeg = 16.0 * breathOut;
        var oldFieldAlpha = p >= 0.55 ? 0.0 : 1.0 - SmoothStep(0.05, 0.55, p);

        // 2. 柔光薄雾桥接旧层消隐与新层显影（杜绝空黑闪断）
        var mistU = InvLerp(0.08, 0.78, p);
        var mistAlpha = p >= 0.78 || mistU <= 0.0 ? 0.0 : Math.Sin(mistU * Math.PI);

        // 3. 新层按呼吸节拍依次清透凝结（严格在 p >= 0.42 后起笔，保证全程零重影）
        var artP = p <= ArtRevealStartFraction ? 0.0 : EaseOutCubic(InvLerp(ArtRevealStartFraction, 0.78, p));
        var artOpacity = artP;
        var artScale = Lerp(0.91, 1.0, artP);
        var artRimOpacity = p <= ArtRevealStartFraction || p >= 0.80
            ? 0.0
            : Math.Sin(InvLerp(ArtRevealStartFraction, 0.80, p) * Math.PI) * 0.55;

        var textOpacity = p <= TextRevealStartFraction ? 0.0 : SmoothStep(TextRevealStartFraction, 0.80, p);
        var textMotion = p <= TextRevealStartFraction ? 0.0 : EaseOutCubic(InvLerp(TextRevealStartFraction, 0.82, p));
        var textScale = Lerp(0.97, 1.0, textMotion);
        var textOffsetY = (1.0 - textMotion) * 4.0;

        var specOpacity = p <= SpectrumRevealStartFraction ? 0.0 : SmoothStep(SpectrumRevealStartFraction, 0.88, p);
        var specMotion = p <= SpectrumRevealStartFraction ? 0.0 : EaseOutCubic(InvLerp(SpectrumRevealStartFraction, 0.90, p));
        var specScaleY = Lerp(0.45, 1.0, specMotion);

        return new FrameState(
            Progress: p,
            OldOverlayAlpha: oldOverlayAlpha,
            OldLockupExtraScale: oldLockupExtraScale,
            OldLockupShiftY: oldLockupShiftY,
            OldTitleShiftY: oldTitleShiftY,
            OldFlowerExtraRotDeg: oldFlowerExtraRotDeg,
            OldFieldAlpha: oldFieldAlpha,
            MistAlpha: mistAlpha,
            ArtOpacity: artOpacity,
            ArtScale: artScale,
            ArtRimOpacity: Math.Max(0.0, artRimOpacity),
            TextOpacity: textOpacity,
            TextScale: textScale,
            TextOffsetY: textOffsetY,
            SpectrumOpacity: specOpacity,
            SpectrumScaleY: specScaleY,
            Completed: t >= TotalDurationSeconds);
    }

    internal void UpdateState(
        double elapsedSeconds,
        double pillWidth,
        double pillHeight,
        double lightAmount,
        IslandWindow.ArtistIntroKind artistKind,
        Color? fallbackAccent = null)
    {
        var clampedT = double.IsFinite(elapsedSeconds) ? Math.Clamp(elapsedSeconds, 0.0, TotalDurationSeconds) : 0.0;
        var validW = double.IsFinite(pillWidth) && pillWidth > 60.0 ? pillWidth : 320.0;
        var validH = double.IsFinite(pillHeight) && pillHeight > 24.0 ? pillHeight : 54.0;
        var clampedLight = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;

        var usesFallback = artistKind is not (IslandWindow.ArtistIntroKind.Kaf
            or IslandWindow.ArtistIntroKind.Miku
            or IslandWindow.ArtistIntroKind.AlanWalker);
        var normalizedAccent = usesFallback ? fallbackAccent : null;

        var paletteChanged = !_paletteBuilt
            || artistKind != _paletteKind
            || normalizedAccent != _fallbackAccent
            || _lightAmount < 0.0
            || Math.Abs(clampedLight - _lightAmount) >= 0.004;
        var timeChanged = Math.Abs(clampedT - _elapsedSeconds) >= 1e-5;
        var geomChanged = Math.Abs(validW - _pillWidth) >= 0.5 || Math.Abs(validH - _pillHeight) >= 0.5;

        if (!timeChanged && !paletteChanged && !geomChanged)
            return;

        _elapsedSeconds = clampedT;
        _pillWidth = validW;
        _pillHeight = validH;
        if (paletteChanged)
        {
            _lightAmount = clampedLight;
            _paletteKind = artistKind;
            _fallbackAccent = normalizedAccent;
            _paletteBuilt = true;
            RebuildPaletteBrushes(ArtistExitPalette.For(artistKind, normalizedAccent), clampedLight);
        }

        _frame = EvaluateFrame(clampedT);
        InvalidateVisual();
    }

    internal void Reset()
    {
        _elapsedSeconds = -1.0;
        _frame = default;
        InvalidateVisual();
    }

    private void RebuildPaletteBrushes(ArtistExitPalette palette, double light)
    {
        var mistCore = LerpColor(palette.DarkMistCore, palette.LightMistCore, light);
        var mistEdge = LerpColor(palette.DarkMistEdge, palette.LightMistEdge, light);
        var peakMist = Lerp(0.18, 0.14, light);

        var mist = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.58,
            RadiusY = 0.85,
        };
        mist.GradientStops.Add(new GradientStop(WithAlpha(mistCore, peakMist), 0.0));
        mist.GradientStops.Add(new GradientStop(WithAlpha(mistEdge, peakMist * 0.45), 0.60));
        mist.GradientStops.Add(new GradientStop(WithAlpha(mistEdge, 0.0), 1.0));
        mist.Freeze();
        _mistBrush = mist;

        var rimCol = LerpColor(palette.DarkRim, palette.LightRim, light);
        RimBrush = Freeze(new SolidColorBrush(WithAlpha(rimCol, Lerp(0.84, 0.78, light))));

        for (var i = 0; i < PaletteColorCount; i++)
        {
            var c = LerpColor(palette.DarkBokeh[i], palette.LightBokeh[i], light);
            _starBrushes[i] = Freeze(new SolidColorBrush(c));

            var orb = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
            };
            orb.GradientStops.Add(new GradientStop(WithAlpha(c, 0.95), 0.0));
            orb.GradientStops.Add(new GradientStop(WithAlpha(c, 0.36), 0.55));
            orb.GradientStops.Add(new GradientStop(WithAlpha(c, 0.0), 1.0));
            orb.Freeze();
            _bokehBrushes[i] = orb;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_elapsedSeconds < 0.0 || _frame.Completed || _mistBrush is null)
            return;

        var w = ActualWidth > 1.0 ? ActualWidth : _pillWidth;
        var h = ActualHeight > 1.0 ? ActualHeight : _pillHeight;
        var cx = w * 0.5;
        var cy = h * 0.5;
        var p = _frame.Progress;

        // 1. 柔和主题薄雾底光（严格贴合当前胶囊实时宽高，外层由 ContentHost G3 轮廓裁切）
        if (_frame.MistAlpha > 0.004)
        {
            dc.PushOpacity(_frame.MistAlpha);
            dc.DrawRectangle(
                _mistBrush,
                null,
                new Rect(cx - (_pillWidth * 0.5), cy - (_pillHeight * 0.5), _pillWidth, _pillHeight));
            dc.Pop();
        }

        // 2. 24 颗升腾光学散景光点与四芒星芒（按实时胶囊高度自适应纵移，带内缘柔化防贴边硬裁，零 BlurEffect）
        var halfW = _pillWidth * 0.5;
        var halfH = _pillHeight * 0.5;
        var spanX = Math.Max(48.0, _pillWidth - 36.0);
        var bokehPeakAlpha = Lerp(0.54, 0.42, Math.Clamp(_lightAmount, 0.0, 1.0));
        var starSlot = 0;

        for (var i = 0; i < Particles.Length; i++)
        {
            ref readonly var pt = ref Particles[i];
            var bp = InvLerp(pt.Delay, pt.Delay + pt.Duration, p);
            if (pt.IsStar)
            {
                var idx = starSlot++;
                if (bp <= 0.001 || bp >= 0.999) continue;

                var bx = cx + (pt.NormX * spanX);
                var by = cy + (pt.NormStartY * _pillHeight) + (EaseOutCubic(bp) * pt.DriftFractionY * _pillHeight);
                var edgeY = SmoothStep(1.5, 7.5, halfH - Math.Abs(by - cy));
                var edgeX = SmoothStep(2.0, 12.0, halfW - Math.Abs(bx - cx));
                var env = Math.Sin(bp * Math.PI);
                var alpha = env * 0.94 * edgeY * edgeX;
                if (alpha <= 0.004) continue;

                var starR = pt.Size * (0.62 + (0.38 * env));

                var xform = _starTransforms[idx];
                xform.Matrix = new Matrix(starR, 0.0, 0.0, starR, bx, by);
                dc.PushTransform(xform);
                dc.PushOpacity(alpha);
                dc.DrawGeometry(_starBrushes[pt.ColorIndex], null, UnitStar);
                dc.Pop();
                dc.Pop();
            }
            else
            {
                if (bp <= 0.001 || bp >= 0.999) continue;

                var bx = cx + (pt.NormX * spanX);
                var by = cy + (pt.NormStartY * _pillHeight) + (EaseOutCubic(bp) * pt.DriftFractionY * _pillHeight);
                var edgeY = SmoothStep(0.5, 6.5, halfH - Math.Abs(by - cy));
                var edgeX = SmoothStep(2.0, 10.0, halfW - Math.Abs(bx - cx));
                var env = Math.Sin(bp * Math.PI);
                var alpha = env * bokehPeakAlpha * edgeY * edgeX;
                if (alpha <= 0.004) continue;

                var rad = pt.Size;

                dc.PushOpacity(alpha);
                dc.DrawEllipse(_bokehBrushes[pt.ColorIndex], null, new Point(bx, by), rad, rad);
                dc.Pop();
            }
        }
    }

    private static ParticleSpec[] BuildParticles()
    {
        var specs = new ParticleSpec[ParticleCount];
        for (var i = 0; i < ParticleCount; i++)
        {
            var delay = Hash01(i * 2.9) * 0.44;
            var normX = Hash01(i * 7.3) - 0.5;
            // 在胶囊中下部至中部均匀诞生（[-0.08, +0.44]），升腾 [0.24, 0.46] 高度后仍优雅悬停于胶囊内腔
            var normStartY = -0.08 + (Hash01(i * 4.1) * 0.52);
            var driftFractionY = -(0.24 + (Hash01(i * 5.9) * 0.22));
            var isStar = (i % 3) == 0;
            var size = isStar
                ? 1.7 + (Hash01(i * 1.7) * 1.6)
                : 2.6 + (Hash01(i * 8.3) * 5.2);
            specs[i] = new ParticleSpec(
                Delay: delay,
                Duration: 0.56,
                NormX: normX,
                NormStartY: normStartY,
                DriftFractionY: driftFractionY,
                Size: size,
                IsStar: isStar,
                ColorIndex: i % PaletteColorCount);
        }

        return specs;
    }

    private static double Hash01(double n)
    {
        var s = Math.Sin((n * 127.1) + 311.7) * 43758.5453123;
        return s - Math.Floor(s);
    }

    private static T Freeze<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * k)),
            (byte)Math.Round(a.G + ((b.G - a.G) * k)),
            (byte)Math.Round(a.B + ((b.B - a.B) * k)));
    }

    private static Color WithAlpha(Color c, double alpha)
        => Color.FromArgb((byte)Math.Clamp(Math.Round(255.0 * alpha), 0, 255), c.R, c.G, c.B);

    private static double InvLerp(double a, double b, double v)
        => b <= a ? 0.0 : Math.Clamp((v - a) / (b - a), 0.0, 1.0);

    private static double Lerp(double a, double b, double t)
        => a + ((b - a) * t);

    private static double SmoothStep(double a, double b, double x)
    {
        var t = InvLerp(a, b, x);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double EaseOutCubic(double x)
    {
        var u = 1.0 - Math.Clamp(x, 0.0, 1.0);
        return 1.0 - (u * u * u);
    }
}
