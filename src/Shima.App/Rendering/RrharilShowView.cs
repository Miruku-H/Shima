using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// 《Rrhar'il》单曲专属五幕纯矢量程序化演出视图（位于 ContentHost 内，严格跟随岛体 G3 轮廓裁切）：
/// 1) 00:00–00:06.32：全宽棱镜光弧扫动 + 原创时空棱镜光轮与双晶棱指针（无第三方贴图、无谱面关键帧）；
/// 2) 00:06.32–00:08.47：Rrhar'il 逐字入场 + TEAM GRIMOIRE + 珠光扫光；
/// 3) 00:08.47–00:13.89：全程 54px 恒高水平平行右滑展开；
/// 4) 00:13.89–00:23.89：向下微展至 74px，左侧 120fps 原创程序化棱镜光轮万花筒（右缘柔边羽化）+ 右侧原生矢量发光台词与平滑退场；
/// 5) 02:10.105 敲钟起：居中呈现原创 Shima「星辉晶棱」终章星冕（深浅双主题自适应、零第三方 φ 图形）。
/// 全程零 BlurEffect、零内嵌位图、稳态逐帧零堆分配。
/// </summary>
internal sealed class RrharilShowView : FrameworkElement
{
    internal const double OpeningLineHalfLength = 600.0;

    private const int KaleidoShardCount = 12;
    private const int KaleidoMoteCount = 14;

    private static readonly Typeface TitleTypeface = new(new FontFamily("Georgia, Times New Roman"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface SubtitleTypeface = new(new FontFamily("Segoe UI, Arial"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface AtTypeface = new(new FontFamily("Segoe UI, Microsoft YaHei, Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly string[] TitleChars = ["R", "r", "h", "a", "r", "'", "i", "l"];

    private static readonly ShowThemePack DarkTheme = new(dark: true);
    private static readonly ShowThemePack LightTheme = new(dark: false);

    private static readonly LinearGradientBrush PearlTextBrush = BuildPearlTextBrush();
    private static readonly Pen PhraseOuterGlowPen = FrozenPen(Color.FromArgb(0x96, 0xFF, 0xB9, 0x45), 3.6);
    private static readonly Pen PhraseInnerGlowPen = FrozenPen(Color.FromArgb(0xB8, 0xFF, 0xDF, 0x8A), 1.6);

    private static readonly RadialGradientBrush PhraseDarkMist = MakeRadial(Color.FromArgb(0xB4, 0x23, 0x0F, 0x24));
    private static readonly RadialGradientBrush PhraseAmberGlow = MakeRadial(Color.FromArgb(0xC2, 0xF5, 0x96, 0x50));
    private static readonly RadialGradientBrush PhrasePinkGlow = MakeRadial(Color.FromArgb(0x8E, 0xD7, 0x58, 0x8F));
    private static readonly RadialGradientBrush PhraseCoralGlow = MakeRadial(Color.FromArgb(0x8C, 0xFF, 0x86, 0x59));
    private static readonly RadialGradientBrush KaleidoCoreFlash = MakeRadial(Color.FromArgb(0xEC, 0xFF, 0xF7, 0xDC));
    private static readonly RadialGradientBrush KaleidoGoldAura = MakeRadial(Color.FromArgb(0xC4, 0xFF, 0xBA, 0x5C));
    private static readonly RadialGradientBrush KaleidoRoseAura = MakeRadial(Color.FromArgb(0x8E, 0xF0, 0x62, 0xA8));
    private static readonly LinearGradientBrush KaleidoChamberBg = BuildKaleidoChamberBg();
    private static readonly Brush[] KaleidoShardBrushes = BuildKaleidoShardBrushes();
    private static readonly Pen KaleidoOuterRingPen = FrozenPen(Color.FromArgb(0xA4, 0xFF, 0xDE, 0x96), 1.15, roundCaps: true);
    private static readonly Pen KaleidoMidRingPen = FrozenPen(Color.FromArgb(0xB8, 0xFF, 0x9C, 0xC8), 1.0, roundCaps: true);
    private static readonly Pen KaleidoInnerRingPen = FrozenPen(Color.FromArgb(0xCC, 0xFF, 0xF2, 0xCC), 0.9, roundCaps: true);
    private static readonly SolidColorBrush KaleidoDiamondOuterBrush = FrozenBrush(Color.FromArgb(0x66, 0xFF, 0xD6, 0x84));
    private static readonly SolidColorBrush KaleidoDiamondInnerBrush = FrozenBrush(Color.FromArgb(0xB8, 0xFF, 0xFA, 0xE6));
    private static readonly Pen KaleidoDiamondRimPen = FrozenMiterPen(Color.FromArgb(0xEC, 0xFF, 0xF4, 0xD2), 0.11);
    private static readonly SolidColorBrush[] KaleidoMoteBrushes =
    [
        FrozenBrush(Color.FromRgb(0xFF, 0xF0, 0xBE)),
        FrozenBrush(Color.FromRgb(0xFF, 0xAE, 0xD2)),
        FrozenBrush(Color.FromRgb(0xFF, 0xCA, 0x82)),
    ];

    // ---- Pre-allocated per-slot transforms (retained-mode safe, zero per-frame allocations) ----
    private readonly TranslateTransform _rootCenter = new();
    private readonly MatrixTransform[] _rayTransforms = CreateMatrixArray(RrharilChoreography.MaxOpeningHorizonRays);
    private readonly TranslateTransform _dialTranslate = new();
    private readonly ScaleTransform _dialScale = new();
    private readonly RotateTransform _dialOuterSpin = new();
    private readonly RotateTransform _dialAnchorRot = new();
    private readonly RotateTransform _dialSweepRot = new();
    private readonly MatrixTransform _dialHubStarXform = new();
    private readonly MatrixTransform _handoffStarXform = new();

    private readonly TranslateTransform _titleGroupTranslate = new();
    private readonly ScaleTransform _titleGroupScale = new();
    private readonly MatrixTransform[] _titleCharTransforms = CreateMatrixArray(TitleChars.Length);
    private readonly MatrixTransform _subLeftStarXform = new();
    private readonly MatrixTransform _subRightStarXform = new();
    private readonly TranslateTransform _gleamTranslate = new();
    private readonly RotateTransform _gleamRotate = new(16.0);
    private readonly LinearGradientBrush _atRevealMask;

    private readonly RectangleGeometry _artClipGeo = new();
    private readonly TranslateTransform _kaleidoOrigin = new();
    private readonly MatrixTransform[] _shardTransforms = CreateMatrixArray(KaleidoShardCount);
    private readonly MatrixTransform _kaleidoRingOuterXform = new();
    private readonly MatrixTransform _kaleidoRingMidXform = new();
    private readonly MatrixTransform _kaleidoRingInnerXform = new();
    private readonly MatrixTransform _kaleidoDiamondOuterXform = new();
    private readonly MatrixTransform _kaleidoDiamondInnerXform = new();
    private readonly MatrixTransform _kaleidoCenterStarXform = new();
    private readonly MatrixTransform[] _moteTransforms = CreateMatrixArray(KaleidoMoteCount);
    private readonly SolidColorBrush _kaleidoShockBrush = new(Color.FromRgb(0xFF, 0xF0, 0xBE));
    private readonly Pen _kaleidoShockPen;
    private readonly TranslateTransform _phraseTextTranslate = new();
    private readonly ScaleTransform _phraseTextScale = new();
    private readonly MatrixTransform _phraseSparkLeftXform = new();
    private readonly MatrixTransform _phraseSparkRightXform = new();
    private readonly SolidColorBrush _phiRingBrushA = new(Color.FromRgb(0xFF, 0xDC, 0x96));
    private readonly SolidColorBrush _phiRingBrushB = new(Color.FromRgb(0xFF, 0x95, 0xCE));
    private readonly Pen _phiRingPenA;
    private readonly Pen _phiRingPenB;

    // ---- Cached FormattedText per (dark, dpiBucket) ----
    private FormattedText[]? _cachedTitleChars;
    private FormattedText[]? _cachedTitleGhosts;
    private double _cachedTitleTotalW;
    private FormattedText? _cachedSubtitle;
    private FormattedText? _cachedAtText;
    private bool _cachedTextDark;
    private int _cachedTextDpiBucket = -1;

    private RrharilFrameState _frame;
    private double _lightSurface;
    private double _pixelsPerDip = 1.0;
    private ImageSource? _fallbackArtwork;

    public RrharilShowView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        _atRevealMask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(16, 0),
        };
        _atRevealMask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.0));
        _atRevealMask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 1.0));

        _kaleidoShockPen = new Pen(_kaleidoShockBrush, 1.2);
        _phiRingPenA = new Pen(_phiRingBrushA, 1.1);
        _phiRingPenB = new Pen(_phiRingBrushB, 0.85);
    }

    internal void UpdateState(RrharilFrameState frame, double lightSurface, double pixelsPerDip, ImageSource? artwork)
    {
        var light = double.IsFinite(lightSurface) ? Math.Clamp(lightSurface, 0.0, 1.0) : 0.0;
        var ppd = double.IsFinite(pixelsPerDip) && pixelsPerDip > 0 ? pixelsPerDip : 1.0;
        _frame = frame;
        _lightSurface = light;
        _pixelsPerDip = ppd;
        _fallbackArtwork = artwork;
        InvalidateVisual();
    }

    internal void Reset()
    {
        _frame = default;
        _fallbackArtwork = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_frame.IsOverrideActive) return;

        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        var dark = _lightSurface < 0.5;
        var theme = dark ? DarkTheme : LightTheme;

        _rootCenter.X = cx;
        _rootCenter.Y = cy;
        dc.PushTransform(_rootCenter);

        switch (_frame.Phase)
        {
            case RrharilPhase.Clock:
                RenderOpeningHorizonsAndDial(dc, _frame.SongSeconds, theme);
                RenderClockToTitleFlash(dc, _frame.SongSeconds, theme);
                break;

            case RrharilPhase.Title:
            case RrharilPhase.At:
                RenderClockToTitleFlash(dc, _frame.SongSeconds, theme);
                RenderTitleAndAt(dc, _frame, dark, theme);
                break;

            case RrharilPhase.Phrase:
                RenderPhraseStage(dc, _frame, theme);
                break;

            case RrharilPhase.Phi:
                RenderPrismFinaleStage(dc, _frame, theme);
                break;
        }

        dc.Pop();
    }

    private void RenderClockToTitleFlash(DrawingContext dc, double t, ShowThemePack theme)
    {
        var delta = t - RrharilChoreography.ClockEndSeconds;
        if (delta <= -0.22 || delta >= 0.33) return;
        var flash = RrharilTrackMatcher.Rise(delta, -0.22, -0.018) * (1.0 - RrharilTrackMatcher.Rise(delta, 0.015, 0.33));
        if (flash <= 0.005) return;

        dc.PushOpacity(flash);
        dc.DrawRectangle(theme.StreakGoldBrush, null, new Rect(-161.0, -0.7, 322.0, 1.4));
        dc.DrawRectangle(theme.StreakPinkBrush, null, new Rect(-99.0, -0.4, 198.0, 0.8));
        dc.DrawEllipse(theme.HandOffGlow, null, default, 26.0, 26.0);

        var starR = 7.2 * flash;
        SetStarMatrix(_handoffStarXform, 0.0, 0.0, starR, delta * 115.0);
        dc.PushTransform(_handoffStarXform);
        dc.DrawGeometry(theme.GoldBrush, null, RrharilAssets.UnitFourPointStar);
        dc.Pop();
        dc.Pop();
    }

    private void RenderOpeningHorizonsAndDial(DrawingContext dc, double t, ShowThemePack theme)
    {
        var ticks = t / RrharilChoreography.TickUnitSeconds;
        var linesAlpha = 1.0 - RrharilTrackMatcher.Rise(ticks, 608.0, 640.0);

        // 1. Original full-span prismatic horizon rays (guaranteed zero horizontal truncation)
        if (linesAlpha > 0.005)
        {
            Span<RrharilChoreography.HorizonRayState> rays = stackalloc RrharilChoreography.HorizonRayState[RrharilChoreography.MaxOpeningHorizonRays];
            var rayCount = RrharilChoreography.EvaluateOpeningHorizons(ticks, rays);
            if (rayCount > 0)
            {
                dc.PushOpacity(linesAlpha);
                for (var i = 0; i < rayCount; i++)
                {
                    var ray = rays[i];
                    if (ray.Opacity <= 0.02) continue;

                    var m = Matrix.Identity;
                    if (Math.Abs(ray.AngleDeg) > 0.01) m.Rotate(ray.AngleDeg);
                    m.Translate(ray.X, ray.Y);
                    _rayTransforms[i].Matrix = m;

                    dc.PushOpacity(ray.Opacity * 0.84);
                    dc.PushTransform(_rayTransforms[i]);
                    // Subtle optical glow halo + crisp core filament (zero BlurEffect)
                    dc.DrawLine(ray.AccentPink ? theme.PinkGlowPen : theme.GoldGlowPen,
                        new Point(-OpeningLineHalfLength, 0.0), new Point(OpeningLineHalfLength, 0.0));
                    dc.DrawLine(ray.AccentPink ? theme.PinkRayPen : theme.GoldRayPen,
                        new Point(-OpeningLineHalfLength, 0.0), new Point(OpeningLineHalfLength, 0.0));
                    dc.Pop();
                    dc.Pop();
                }
                dc.Pop();
            }
        }

        // 2. Original Shima Kinetic Chrono-Prism Watch Dial with twin faceted diamond-chevron hands
        var dial = RrharilChoreography.EvaluateChronoDial(ticks);
        if (!dial.Visible) return;

        _dialTranslate.X = dial.X;
        _dialTranslate.Y = dial.Y;
        var dialSc = dial.Scale * 1.12;
        _dialScale.ScaleX = dialSc;
        _dialScale.ScaleY = dialSc;
        _dialOuterSpin.Angle = (ticks - 128.0) * 0.14;
        _dialAnchorRot.Angle = dial.AnchorHandDeg;
        _dialSweepRot.Angle = dial.SweepHandDeg;

        dc.PushOpacity(dial.Opacity);
        dc.PushTransform(_dialTranslate);
        dc.PushTransform(_dialScale);

        // Soft rose-champagne optical aura & precision dial bezel
        dc.DrawEllipse(theme.DialAuraBrush, null, default, 28.0, 28.0);
        dc.DrawEllipse(theme.DialFaceFill, null, default, 21.5, 21.5);

        dc.PushTransform(_dialOuterSpin);
        dc.DrawGeometry(null, theme.DialOuterBezelPen, RrharilAssets.DialOuterBezelArcs);
        dc.Pop();

        dc.DrawGeometry(null, theme.DialInnerHairlinePen, RrharilAssets.DialInnerHairline);
        dc.DrawGeometry(null, theme.DialMinorTickPen, RrharilAssets.DialMinorTicks);
        dc.DrawGeometry(theme.GoldBrush, null, RrharilAssets.DialCardinalMarkers);

        // Anchor (hour) faceted champagne-gold chevron spire
        dc.PushTransform(_dialAnchorRot);
        dc.DrawGeometry(theme.HourHandFill, theme.HourHandPen, RrharilAssets.HourChevronHand);
        dc.DrawGeometry(null, theme.HandSpecularPen, RrharilAssets.HourChevronRidge);
        dc.Pop();

        // Escapement (sweep) faceted rose-prism chevron spire
        dc.PushTransform(_dialSweepRot);
        dc.DrawGeometry(theme.MinuteHandFill, theme.MinuteHandPen, RrharilAssets.MinuteChevronHand);
        dc.DrawGeometry(null, theme.MinuteTipPen, RrharilAssets.MinuteChevronTip);
        dc.Pop();

        // Luminous pearl-gold 4-point center pivot star
        SetStarMatrix(_dialHubStarXform, 0.0, 0.0, 3.1, (ticks - 128.0) * 0.45);
        dc.PushTransform(_dialHubStarXform);
        dc.DrawGeometry(theme.HubStarBrush, null, RrharilAssets.UnitFourPointStar);
        dc.Pop();

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private void RenderTitleAndAt(DrawingContext dc, RrharilFrameState frame, bool dark, ShowThemePack theme)
    {
        var t = frame.SongSeconds;
        var u = t - RrharilChoreography.ClockEndSeconds;
        var fade = 1.0 - (0.36 * RrharilTrackMatcher.Rise(t, RrharilChoreography.AccentAtSeconds - 0.10, RrharilChoreography.AccentAtSeconds));
        if (fade <= 0.005) return;

        EnsureTitleTextCache(dark, theme);

        dc.PushOpacity(fade);

        // 1. Left kinetic title lockup + TEAM GRIMOIRE
        _titleGroupTranslate.X = frame.TitleCenterX;
        _titleGroupTranslate.Y = 0.0;
        _titleGroupScale.ScaleX = frame.TitleScale;
        _titleGroupScale.ScaleY = frame.TitleScale;

        dc.PushTransform(_titleGroupTranslate);
        dc.PushTransform(_titleGroupScale);

        var chars = _cachedTitleChars!;
        var ghosts = _cachedTitleGhosts!;
        var xx = -_cachedTitleTotalW * 0.5;
        for (var i = 0; i < chars.Length; i++)
        {
            var ft = chars[i];
            var w = ft.WidthIncludingTrailingWhitespace;
            var p = RrharilTrackMatcher.Out(u, 0.034 * i, 0.51 + (0.034 * i));
            if (p > 0.005)
            {
                var cxChar = xx + (w * 0.5) + (14.0 * (1.0 - p));
                var cyChar = -5.0 + ((i % 2 == 1 ? -1.0 : 1.0) * 20.0 * (1.0 - p));
                var sc = 0.82 + (0.18 * p);
                var rotDeg = (1.0 - p) * 19.0;

                var m = Matrix.Identity;
                m.Scale(sc, sc);
                if (Math.Abs(rotDeg) > 0.01) m.Rotate(rotDeg);
                m.Translate(cxChar, cyChar);
                _titleCharTransforms[i].Matrix = m;

                dc.PushOpacity(p);
                dc.PushTransform(_titleCharTransforms[i]);
                if (p < 0.98)
                    dc.DrawText(ghosts[i], new Point((-w * 0.5) - 3.0, (-ft.Height * 0.5) + 1.0));
                dc.DrawText(ft, new Point(-w * 0.5, -ft.Height * 0.5));
                dc.Pop();
                dc.Pop();
            }
            xx += w;
        }

        // Subtitle: TEAM GRIMOIRE with flanking gold hairlines & miniature stars
        var subAlpha = RrharilTrackMatcher.Rise(u, 0.32, 0.83);
        if (subAlpha > 0.005 && _cachedSubtitle is not null)
        {
            dc.PushOpacity(subAlpha);
            dc.DrawText(_cachedSubtitle, new Point(-_cachedSubtitle.Width * 0.5, 13.5 - (_cachedSubtitle.Height * 0.5)));
            dc.DrawLine(theme.SubtitleLinePen, new Point(-46.0, 13.5), new Point(-60.0, 13.5));
            dc.DrawLine(theme.SubtitleLinePen, new Point(46.0, 13.5), new Point(60.0, 13.5));

            SetStarMatrix(_subLeftStarXform, -62.0, 13.5, 2.0, 0.0);
            dc.PushTransform(_subLeftStarXform);
            dc.DrawGeometry(theme.GoldBrush, null, RrharilAssets.UnitFourPointStar);
            dc.Pop();

            SetStarMatrix(_subRightStarXform, 62.0, 13.5, 2.0, 0.0);
            dc.PushTransform(_subRightStarXform);
            dc.DrawGeometry(theme.GoldBrush, null, RrharilAssets.UnitFourPointStar);
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();
        dc.Pop();

        // 2. Pearl gleam sweep (u < 0.95s)
        if (u is >= 0.0 and < 0.95)
        {
            var gate = RrharilTrackMatcher.Mix(-103.0, 112.0, RrharilTrackMatcher.Out(u, 0.0, 0.95));
            var gleamAlpha = 0.52 * (1.0 - RrharilTrackMatcher.Rise(u, 0.4, 0.95));
            if (gleamAlpha > 0.005)
            {
                _gleamTranslate.X = gate;
                _gleamTranslate.Y = 0.0;
                dc.PushOpacity(gleamAlpha);
                dc.PushTransform(_gleamTranslate);
                dc.PushTransform(_gleamRotate);
                dc.DrawRectangle(theme.StreakWhiteBrush, null, new Rect(-20.0, -48.0, 40.0, 96.0));
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
        }

        // 3. Right parallel-glide reveal through moving 16px soft-feather mask
        if (frame.ExtendCurve > 0.005 && _cachedAtText is not null)
        {
            var atAlpha = RrharilTrackMatcher.Rise(frame.ExtendCurve, 0.0, 0.55);
            var atX = frame.AtLeftX + 36.0;
            _atRevealMask.StartPoint = new Point(frame.RevealEdgeX, 0.0);
            _atRevealMask.EndPoint = new Point(frame.RevealEdgeX + 16.0, 0.0);

            dc.PushOpacity(atAlpha);
            dc.PushOpacityMask(_atRevealMask);
            dc.DrawText(_cachedAtText, new Point(atX - (_cachedAtText.Width * 0.5), 0.5 - (_cachedAtText.Height * 0.5)));
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();
    }

    private void RenderPhraseStage(DrawingContext dc, RrharilFrameState frame, ShowThemePack theme)
    {
        var u = frame.PhraseAge;
        if (u < 0.0 || u >= RrharilChoreography.PhraseDurationSeconds) return;

        var w = frame.PillWidth;
        var h = frame.PillHeight;
        var impact = Math.Exp(-6.0 * u);
        var p = RrharilTrackMatcher.EvaluateBeatEnvelope(u);
        var enter = RrharilTrackMatcher.Out(u, 0.0, 0.18);
        var exit = RrharilTrackMatcher.Rise(u, 9.2, 10.0);
        var bgFade = 1.0 - RrharilTrackMatcher.Rise(u, 9.25, 10.0);
        var textFade = 1.0 - RrharilTrackMatcher.Rise(u, 9.12, 9.86);

        // 1. Deep violet-amber optical backdrop (fades softly back to normal pill at exit)
        if (bgFade > 0.005)
        {
            dc.PushOpacity(bgFade);
            dc.DrawRectangle(theme.PhraseBackdropBrush, null, new Rect((-w * 0.5) - 10.0, (-h * 0.5) - 10.0, w + 20.0, h + 20.0));
            dc.Pop();
        }

        // 2. Left frameless stage: 100% original 120fps Solar Prism Kaleidoscope (right-edge feathered, zero bitmap frames!)
        var artW = (RrharilTrackMatcher.Mix(28.0, h * 1.52, enter) * (1.0 - exit)) + (28.0 * exit);
        var artH = (RrharilTrackMatcher.Mix(28.0, h, enter) * (1.0 - exit)) + (28.0 * exit);
        var artR = (RrharilTrackMatcher.Mix(8.0, 0.0, enter) * (1.0 - exit)) + (8.0 * exit);
        var artX = (RrharilTrackMatcher.Mix((-w * 0.5) + 6.0, -w * 0.5, enter) * (1.0 - exit)) + (-149.0 * exit);
        var artY = -artH * 0.5;
        var artRect = new Rect(artX, artY, artW, artH);
        var blend = (0.55 + (0.45 * enter)) * (1.0 - exit);

        _artClipGeo.Rect = artRect;
        _artClipGeo.RadiusX = artR;
        _artClipGeo.RadiusY = artR;
        dc.PushClip(_artClipGeo);

        if (_fallbackArtwork is not null && blend < 0.98)
        {
            dc.PushOpacity(1.0 - blend);
            dc.DrawImage(_fallbackArtwork, artRect);
            dc.Pop();
        }

        if (blend > 0.02)
        {
            dc.PushOpacity(blend);
            dc.PushOpacityMask(RrharilAssets.GetRightFeatherMask());
            RenderSolarPrismKaleidoscope(dc, artRect, u, p, impact);
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();

        // 3. Inner pill warm luminance halo & text contrast vignette
        if (bgFade > 0.005)
        {
            var glowAlpha = Math.Clamp((0.24 + (0.14 * p) + (0.30 * impact)) * bgFade, 0.0, 1.0);
            dc.PushOpacity(glowAlpha);
            dc.DrawEllipse(PhraseAmberGlow, null, new Point(38.0, 0.0), 170.0, 44.0);
            dc.DrawEllipse(PhrasePinkGlow, null, new Point(-42.0, 0.0), 102.0, 42.0);
            dc.DrawEllipse(PhraseCoralGlow, null, new Point(104.0, 0.0), 96.0, 40.0);
            dc.Pop();

            dc.PushOpacity(0.70 * bgFade);
            dc.DrawEllipse(PhraseDarkMist, null, new Point(40.0, 0.0), 134.0, 21.0);
            dc.Pop();
        }

        // 4. Right native vector luminous typography (runtime-built frozen outline, zero extracted font data, zero BlurEffect)
        if (textFade > 0.005)
        {
            var textX = (artX + (artW * 0.86) + (w * 0.5) - 12.0) * 0.5;
            var textScale = 0.88 * (1.0 + (0.065 * impact)) * (0.95 + (0.05 * textFade));
            var phraseGeo = RrharilAssets.GetPhraseGeometry(_pixelsPerDip);

            _phraseTextTranslate.X = textX;
            _phraseTextTranslate.Y = 0.0;
            _phraseTextScale.ScaleX = textScale;
            _phraseTextScale.ScaleY = textScale;

            dc.PushOpacity(textFade);
            dc.PushTransform(_phraseTextTranslate);
            dc.PushTransform(_phraseTextScale);

            var hazeAlpha = Math.Clamp(0.42 + (0.24 * p) + (0.20 * impact), 0.0, 1.0);
            dc.PushOpacity(hazeAlpha);
            dc.DrawGeometry(null, PhraseOuterGlowPen, phraseGeo);
            dc.DrawGeometry(null, PhraseInnerGlowPen, phraseGeo);
            dc.Pop();

            dc.DrawGeometry(PearlTextBrush, null, phraseGeo);

            // Twin miniature starlight accents breathing softly near the phrase edges
            var sparkAlpha = Math.Clamp(0.55 + (0.35 * p), 0.0, 1.0);
            dc.PushOpacity(sparkAlpha);
            SetStarMatrix(_phraseSparkLeftXform, -109.0, -9.5, 2.3 + (0.8 * p), u * 42.0);
            dc.PushTransform(_phraseSparkLeftXform);
            dc.DrawGeometry(KaleidoMoteBrushes[0], null, RrharilAssets.UnitFourPointStar);
            dc.Pop();

            SetStarMatrix(_phraseSparkRightXform, 108.0, 8.5, 2.0 + (0.7 * p), -u * 36.0);
            dc.PushTransform(_phraseSparkRightXform);
            dc.DrawGeometry(KaleidoMoteBrushes[1], null, RrharilAssets.UnitFourPointStar);
            dc.Pop();
            dc.Pop();

            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private void RenderSolarPrismKaleidoscope(DrawingContext dc, Rect artRect, double u, double beatPulse, double impact)
    {
        // Fill exact artRect first so RelativeToBoundingBox right-feather mask aligns cleanly to artRect
        dc.DrawRectangle(KaleidoChamberBg, null, artRect);

        var ox = artRect.X + (artRect.Width * 0.45);
        var oy = artRect.Y + (artRect.Height * 0.5);
        _kaleidoOrigin.X = ox;
        _kaleidoOrigin.Y = oy;
        dc.PushTransform(_kaleidoOrigin);

        var stageScale = Math.Clamp(artRect.Height / 74.0, 0.35, 1.25);

        // 1. Ambient solar-rose radial resonance inside the chamber
        dc.PushOpacity(Math.Clamp(0.58 + (0.24 * beatPulse) + (0.18 * impact), 0.0, 1.0));
        dc.DrawEllipse(KaleidoGoldAura, null, default, 46.0 * stageScale, 36.0 * stageScale);
        dc.DrawEllipse(KaleidoRoseAura, null, new Point(-10.0 * stageScale, 4.0 * stageScale), 34.0 * stageScale, 28.0 * stageScale);
        dc.Pop();

        // 2. Twelve radiating geometric crystal light shards rotating gently & flaring with beat
        var shardBaseAngle = u * 18.0;
        dc.PushOpacity(Math.Clamp(0.46 + (0.28 * beatPulse) + (0.26 * impact), 0.0, 1.0));
        for (var i = 0; i < KaleidoShardCount; i++)
        {
            var angleDeg = shardBaseAngle + (i * (360.0 / KaleidoShardCount));
            var harmonic = 0.78 + (0.22 * Math.Sin((u * 4.2) + (i * 1.15)));
            var len = ((i % 2 == 0 ? 54.0 : 40.0) * harmonic * (1.0 + (0.18 * beatPulse) + (0.28 * impact))) * stageScale;
            var widthScale = (i % 3 == 0 ? 24.0 : 14.0) * stageScale;

            var m = Matrix.Identity;
            m.Scale(len, widthScale);
            m.Rotate(angleDeg);
            _shardTransforms[i].Matrix = m;

            dc.PushTransform(_shardTransforms[i]);
            dc.DrawGeometry(KaleidoShardBrushes[i % KaleidoShardBrushes.Length], null, RrharilAssets.UnitPrismShard);
            dc.Pop();
        }
        dc.Pop();

        // 3. Three counter-rotating segmented geometric glass arcs
        var ringPulse = (1.0 + (0.06 * beatPulse) + (0.12 * impact)) * stageScale;
        SetRotateScaleMatrix(_kaleidoRingOuterXform, u * 26.0, ringPulse);
        dc.PushTransform(_kaleidoRingOuterXform);
        dc.DrawGeometry(null, KaleidoOuterRingPen, RrharilAssets.KaleidoArcOuter);
        dc.Pop();

        SetRotateScaleMatrix(_kaleidoRingMidXform, -u * 38.0, ringPulse * (1.0 + (0.04 * beatPulse)));
        dc.PushTransform(_kaleidoRingMidXform);
        dc.DrawGeometry(null, KaleidoMidRingPen, RrharilAssets.KaleidoArcMid);
        dc.Pop();

        SetRotateScaleMatrix(_kaleidoRingInnerXform, u * 54.0, ringPulse);
        dc.PushTransform(_kaleidoRingInnerXform);
        dc.DrawGeometry(null, KaleidoInnerRingPen, RrharilAssets.KaleidoArcInner);
        dc.Pop();

        // 4. Twin counter-rotating nested crystalline diamonds at the prism core
        var coreR = (10.5 + (2.4 * beatPulse) + (3.0 * impact)) * stageScale;
        SetRotateScaleMatrix(_kaleidoDiamondOuterXform, (u * 32.0) + 45.0, coreR);
        dc.PushTransform(_kaleidoDiamondOuterXform);
        dc.DrawGeometry(KaleidoDiamondOuterBrush, KaleidoDiamondRimPen, RrharilAssets.UnitDiamond);
        dc.Pop();

        var innerR = (6.0 + (1.4 * beatPulse) + (1.6 * impact)) * stageScale;
        SetRotateScaleMatrix(_kaleidoDiamondInnerXform, -u * 44.0, innerR);
        dc.PushTransform(_kaleidoDiamondInnerXform);
        dc.DrawGeometry(KaleidoDiamondInnerBrush, null, RrharilAssets.UnitDiamond);
        dc.Pop();

        // Central luminous flare & 4-point star
        dc.PushOpacity(Math.Clamp(0.55 + (0.35 * impact), 0.0, 1.0));
        dc.DrawEllipse(KaleidoCoreFlash, null, default, (11.5 + (10.0 * impact)) * stageScale, (11.5 + (10.0 * impact)) * stageScale);
        dc.Pop();
        dc.PushOpacity(Math.Clamp(0.86 + (0.14 * beatPulse), 0.0, 1.0));
        SetStarMatrix(_kaleidoCenterStarXform, 0.0, 0.0, (5.4 + (2.2 * beatPulse) + (3.2 * impact)) * stageScale, u * 24.0);
        dc.PushTransform(_kaleidoCenterStarXform);
        dc.DrawGeometry(KaleidoMoteBrushes[0], null, RrharilAssets.UnitFourPointStar);
        dc.Pop();
        dc.Pop();

        // 5. Initial downbeat shockwave ring inside the kaleidoscope chamber
        if (u < 0.72)
        {
            var k = RrharilTrackMatcher.Out(u, 0.0, 0.72);
            var alpha = (byte)Math.Clamp(Math.Round(220.0 * (1.0 - k)), 0, 255);
            _kaleidoShockBrush.Color = Color.FromArgb(alpha, 0xFF, 0xF3, 0xC6);
            _kaleidoShockPen.Thickness = 0.6 + (1.8 * (1.0 - k));
            var rr = (10.0 + (46.0 * k)) * stageScale;
            dc.DrawEllipse(null, _kaleidoShockPen, default, rr, rr * 0.78);
        }

        // 6. Fourteen orbiting golden/rose micro-starlight sparks
        for (var i = 0; i < KaleidoMoteCount; i++)
        {
            var cycle = ((u * (0.34 + ((i % 4) * 0.09))) + (i * 0.213)) % 1.0;
            var moteAlpha = Math.Sin(cycle * Math.PI) * (0.48 + (0.32 * beatPulse));
            if (moteAlpha <= 0.03) continue;

            var ang = (i * 2.399963) + (u * (i % 2 == 0 ? 0.65 : -0.52));
            var dist = (9.0 + (34.0 * cycle)) * stageScale;
            var mx = Math.Cos(ang) * dist * 1.18;
            var my = Math.Sin(ang) * dist * 0.76;
            var sz = (1.2 + ((i % 3) * 0.45)) * Math.Sin(cycle * Math.PI) * stageScale;

            SetStarMatrix(_moteTransforms[i], mx, my, sz, ang * 57.3);
            dc.PushOpacity(moteAlpha);
            dc.PushTransform(_moteTransforms[i]);
            dc.DrawGeometry(KaleidoMoteBrushes[i % KaleidoMoteBrushes.Length], null, RrharilAssets.UnitFourPointStar);
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();
    }

    private void RenderPrismFinaleStage(DrawingContext dc, RrharilFrameState frame, ShowThemePack theme)
    {
        var u = Math.Max(0.0, frame.PhiAge);
        dc.DrawRectangle(
            theme.FinaleBackdropBrush,
            null,
            new Rect(-frame.PillWidth * 0.55, -frame.PillHeight * 0.55, frame.PillWidth * 1.1, frame.PillHeight * 1.1));

        // Expanding bell-toll harmonic resonance rings (0..1.15s)
        if (u < 1.15)
        {
            var k1 = RrharilTrackMatcher.Out(u, 0.0, 0.95);
            var a1 = (byte)Math.Clamp(Math.Round(180.0 * (1.0 - k1)), 0, 255);
            _phiRingBrushA.Color = Color.FromArgb(a1, theme.Gold.R, theme.Gold.G, theme.Gold.B);
            _phiRingPenA.Thickness = 0.5 + (1.2 * (1.0 - k1));
            dc.DrawEllipse(null, _phiRingPenA, default, 14.0 + (k1 * 32.0), 14.0 + (k1 * 22.0));

            if (u > 0.08)
            {
                var k2 = RrharilTrackMatcher.Out(u, 0.08, 1.15);
                var a2 = (byte)Math.Clamp(Math.Round(145.0 * (1.0 - k2)), 0, 255);
                _phiRingBrushB.Color = Color.FromArgb(a2, theme.Pink.R, theme.Pink.G, theme.Pink.B);
                _phiRingPenB.Thickness = 0.4 + (0.9 * (1.0 - k2));
                dc.DrawEllipse(null, _phiRingPenB, default, 12.0 + (k2 * 38.0), 12.0 + (k2 * 25.0));
            }
        }

        // 100% original Shima Chrono-Crown Crystalline Prism (zero Phigros φ sprite/shape)
        var introBloom = 0.74 + (0.34 * RrharilTrackMatcher.Out(u, 0.0, 0.34));
        RrharilAssets.DrawPrismEmblem(
            dc,
            cx: 0.0,
            cy: 0.0,
            scale: introBloom,
            lightAmount: _lightSurface,
            breathePhase: u * 3.7,
            includeOuterRing: true,
            drawBadgeDisc: false);
    }

    private void EnsureTitleTextCache(bool dark, ShowThemePack theme)
    {
        var bucket = Math.Clamp((int)Math.Round(_pixelsPerDip * 100.0), 50, 400);
        if (_cachedTitleChars is not null && _cachedTextDark == dark && _cachedTextDpiBucket == bucket)
            return;

        var chars = new FormattedText[TitleChars.Length];
        var ghosts = new FormattedText[TitleChars.Length];
        var totalW = 0.0;
        for (var i = 0; i < TitleChars.Length; i++)
        {
            chars[i] = new FormattedText(
                TitleChars[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                TitleTypeface, 31.0, theme.InkBrush, _pixelsPerDip);
            ghosts[i] = new FormattedText(
                TitleChars[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                TitleTypeface, 31.0, theme.PinkGhostBrush, _pixelsPerDip);
            totalW += chars[i].WidthIncludingTrailingWhitespace;
        }

        _cachedTitleChars = chars;
        _cachedTitleGhosts = ghosts;
        _cachedTitleTotalW = totalW;
        _cachedSubtitle = new FormattedText(
            "T E A M  G R I M O I R E", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            SubtitleTypeface, 6.8, theme.GoldBrush, _pixelsPerDip);
        _cachedAtText = new FormattedText(
            "AT 17", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            AtTypeface, 18.5, theme.InkBrush, _pixelsPerDip);
        _cachedTextDark = dark;
        _cachedTextDpiBucket = bucket;
    }

    private static void SetStarMatrix(MatrixTransform target, double x, double y, double radius, double angleDeg)
    {
        var m = Matrix.Identity;
        m.Scale(radius, radius);
        if (Math.Abs(angleDeg) > 0.01) m.Rotate(angleDeg);
        m.Translate(x, y);
        target.Matrix = m;
    }

    private static void SetRotateScaleMatrix(MatrixTransform target, double angleDeg, double scale)
    {
        var m = Matrix.Identity;
        m.Scale(scale, scale);
        if (Math.Abs(angleDeg) > 0.01) m.Rotate(angleDeg);
        target.Matrix = m;
    }

    private static MatrixTransform[] CreateMatrixArray(int count)
    {
        var arr = new MatrixTransform[count];
        for (var i = 0; i < count; i++) arr[i] = new MatrixTransform();
        return arr;
    }

    private sealed class ShowThemePack
    {
        internal readonly Color Gold;
        internal readonly Color Ink;
        internal readonly Color Pink;
        internal readonly SolidColorBrush GoldBrush;
        internal readonly SolidColorBrush InkBrush;
        internal readonly SolidColorBrush PinkGhostBrush;
        internal readonly Pen GoldRayPen;
        internal readonly Pen GoldGlowPen;
        internal readonly Pen PinkRayPen;
        internal readonly Pen PinkGlowPen;
        internal readonly Pen SubtitleLinePen;
        internal readonly LinearGradientBrush StreakGoldBrush;
        internal readonly LinearGradientBrush StreakPinkBrush;
        internal readonly LinearGradientBrush StreakWhiteBrush;
        internal readonly RadialGradientBrush HandOffGlow;
        internal readonly RadialGradientBrush DialAuraBrush;
        internal readonly RadialGradientBrush DialFaceFill;
        internal readonly Pen DialOuterBezelPen;
        internal readonly Pen DialInnerHairlinePen;
        internal readonly Pen DialMinorTickPen;
        internal readonly LinearGradientBrush HourHandFill;
        internal readonly Pen HourHandPen;
        internal readonly LinearGradientBrush MinuteHandFill;
        internal readonly Pen MinuteHandPen;
        internal readonly Pen HandSpecularPen;
        internal readonly Pen MinuteTipPen;
        internal readonly SolidColorBrush HubStarBrush;
        internal readonly LinearGradientBrush PhraseBackdropBrush;
        internal readonly RadialGradientBrush FinaleBackdropBrush;

        internal ShowThemePack(bool dark)
        {
            Gold = dark ? Color.FromRgb(0xFF, 0xDC, 0x96) : Color.FromRgb(0xAC, 0x6A, 0x2A);
            Ink = dark ? Color.FromRgb(0xFF, 0xF4, 0xE0) : Color.FromRgb(0x22, 0x16, 0x2E);
            Pink = dark ? Color.FromRgb(0xFF, 0x95, 0xCE) : Color.FromRgb(0xAC, 0x29, 0x6D);

            GoldBrush = FrozenBrush(Gold);
            InkBrush = FrozenBrush(Ink);
            PinkGhostBrush = FrozenBrush(Color.FromArgb(0x8C, Pink.R, Pink.G, Pink.B));

            GoldRayPen = FrozenPen(Gold, 1.0);
            GoldGlowPen = FrozenPen(Color.FromArgb(dark ? (byte)0x38 : (byte)0x28, Gold.R, Gold.G, Gold.B), 3.4);
            PinkRayPen = FrozenPen(Pink, 1.3);
            PinkGlowPen = FrozenPen(Color.FromArgb(dark ? (byte)0x42 : (byte)0x2E, Pink.R, Pink.G, Pink.B), 3.8);
            SubtitleLinePen = FrozenPen(Gold, 0.55);

            StreakGoldBrush = MakeHorizontalStreakBrush(Gold);
            StreakPinkBrush = MakeHorizontalStreakBrush(Pink);
            StreakWhiteBrush = MakeHorizontalStreakBrush(Colors.White);
            HandOffGlow = MakeRadial(dark ? Color.FromArgb(0x8E, 0xFF, 0xBD, 0x75) : Color.FromArgb(0x88, 0xFF, 0xC1, 0x70));

            DialAuraBrush = MakeRadial(dark ? Color.FromArgb(0x46, 0xFF, 0x82, 0xAD) : Color.FromArgb(0x36, 0xC9, 0x5B, 0x8E));
            DialFaceFill = new RadialGradientBrush(
                dark ? Color.FromArgb(0x52, 0x24, 0x18, 0x30) : Color.FromArgb(0x4C, 0xFF, 0xFA, 0xEE),
                dark ? Color.FromArgb(0x18, 0x10, 0x0C, 0x18) : Color.FromArgb(0x16, 0xE8, 0xD7, 0xBE));
            DialFaceFill.Freeze();

            DialOuterBezelPen = FrozenPen(Color.FromArgb(dark ? (byte)0xB8 : (byte)0xC4, Gold.R, Gold.G, Gold.B), 1.15, roundCaps: true);
            DialInnerHairlinePen = FrozenPen(Color.FromArgb(dark ? (byte)0x6C : (byte)0x78, Pink.R, Pink.G, Pink.B), 0.72, roundCaps: true);
            DialMinorTickPen = FrozenPen(Color.FromArgb(dark ? (byte)0x7E : (byte)0x8A, Gold.R, Gold.G, Gold.B), 0.75, roundCaps: true);

            HourHandFill = new LinearGradientBrush(
                dark ? Color.FromRgb(0xFF, 0xF5, 0xD2) : Color.FromRgb(0xE8, 0xA8, 0x4A),
                dark ? Color.FromRgb(0xDF, 0x9B, 0x46) : Color.FromRgb(0x8A, 0x4C, 0x14),
                90.0);
            HourHandFill.Freeze();
            HourHandPen = FrozenPen(dark ? Color.FromArgb(0xC8, 0xFF, 0xFA, 0xE4) : Color.FromArgb(0xC0, 0x6B, 0x3B, 0x10), 0.65);

            MinuteHandFill = new LinearGradientBrush(
                dark ? Color.FromRgb(0xFF, 0xD0, 0xE8) : Color.FromRgb(0xDF, 0x52, 0x96),
                dark ? Color.FromRgb(0xE2, 0x56, 0x9A) : Color.FromRgb(0x8C, 0x1E, 0x56),
                90.0);
            MinuteHandFill.Freeze();
            MinuteHandPen = FrozenPen(dark ? Color.FromArgb(0xD2, 0xFF, 0xEC, 0xF5) : Color.FromArgb(0xCC, 0x68, 0x16, 0x40), 0.65);

            HandSpecularPen = FrozenPen(dark ? Color.FromArgb(0xC8, 0xFF, 0xFF, 0xF4) : Color.FromArgb(0xBA, 0xFF, 0xF8, 0xE8), 0.65, roundCaps: true);
            MinuteTipPen = FrozenPen(dark ? Color.FromRgb(0xFF, 0xFC, 0xF4) : Color.FromRgb(0xFF, 0xEA, 0xF4), 0.85, roundCaps: true);
            HubStarBrush = FrozenBrush(dark ? Color.FromRgb(0xFF, 0xFA, 0xE8) : Color.FromRgb(0x52, 0x2C, 0x18));

            PhraseBackdropBrush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            PhraseBackdropBrush.GradientStops.Add(new GradientStop(dark ? Color.FromRgb(0x15, 0x0E, 0x24) : Color.FromRgb(0x34, 0x1E, 0x49), 0.0));
            PhraseBackdropBrush.GradientStops.Add(new GradientStop(dark ? Color.FromRgb(0x25, 0x14, 0x2B) : Color.FromRgb(0x40, 0x24, 0x39), 0.48));
            PhraseBackdropBrush.GradientStops.Add(new GradientStop(dark ? Color.FromRgb(0x13, 0x0E, 0x25) : Color.FromRgb(0x32, 0x1F, 0x46), 1.0));
            PhraseBackdropBrush.Freeze();

            FinaleBackdropBrush = new RadialGradientBrush(
                dark ? Color.FromRgb(0x2C, 0x24, 0x32) : Color.FromRgb(0xFA, 0xF5, 0xE8),
                dark ? Color.FromRgb(0x16, 0x13, 0x1D) : Color.FromRgb(0xED, 0xE3, 0xCE));
            FinaleBackdropBrush.Freeze();
        }
    }

    private static LinearGradientBrush MakeHorizontalStreakBrush(Color color)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0.0));
        g.GradientStops.Add(new GradientStop(color, 0.5));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0));
        g.Freeze();
        return g;
    }

    private static LinearGradientBrush BuildKaleidoChamberBg()
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0.0, 0.1), EndPoint = new Point(1.0, 0.9) };
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0x1E, 0x10, 0x2F), 0.0));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0x39, 0x1A, 0x3B), 0.52));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0x25, 0x14, 0x2B), 1.0));
        b.Freeze();
        return b;
    }

    private static Brush[] BuildKaleidoShardBrushes()
    {
        Color[] palette =
        [
            Color.FromRgb(0xFF, 0xE4, 0x9E),
            Color.FromRgb(0xFF, 0x9C, 0xC8),
            Color.FromRgb(0xFF, 0xB2, 0x6E),
            Color.FromRgb(0xC8, 0xA2, 0xFF),
        ];
        var arr = new Brush[palette.Length];
        for (var i = 0; i < palette.Length; i++)
        {
            var c = palette[i];
            var b = new LinearGradientBrush { StartPoint = new Point(0.0, 0.5), EndPoint = new Point(1.0, 0.5) };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, c.R, c.G, c.B), 0.0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, c.R, c.G, c.B), 0.55));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0));
            b.Freeze();
            arr[i] = b;
        }
        return arr;
    }

    private static LinearGradientBrush BuildPearlTextBrush()
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0.5, 0.0), EndPoint = new Point(0.5, 1.0) };
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xF7, 0xDD), 0.0));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xFE, 0xFA), 0.42));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xE6, 0xAE), 1.0));
        b.Freeze();
        return b;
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

    private static Pen FrozenMiterPen(Color c, double thickness)
    {
        var p = new Pen(FrozenBrush(c), thickness)
        {
            LineJoin = PenLineJoin.Miter,
            MiterLimit = 4.0,
        };
        p.Freeze();
        return p;
    }

    private static RadialGradientBrush MakeRadial(Color center)
    {
        var b = new RadialGradientBrush(center, Color.FromArgb(0, center.R, center.G, center.B));
        b.Freeze();
        return b;
    }
}
