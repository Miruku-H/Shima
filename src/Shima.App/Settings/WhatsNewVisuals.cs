using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Shima.Rendering;

namespace Shima.Settings;

/// <summary>
/// 「查看更新了什么」12 项真实 Shima 岛体纯 WPF 矢量渲染视图。
/// 全程使用 <see cref="DrawingContext"/> + <see cref="Squircle.Build"/> + 冻结画刷/画笔/几何，
/// 零 <c>BlurEffect</c>、零第三方依赖、深浅岛双主题自适应，且同一行左右两侧严格声明完全一致的宽高。
/// </summary>
internal sealed class WhatsNewVisualElement : FrameworkElement
{
    private const int TideSteps = 18;
    private const int OrbSilkSamples = 48;
    private const int SpinnerArcSegments = 28;
    private const double HalfWifiArcRad = 0.74;

    private static readonly double[] TideSinPhase = new double[TideSteps + 1];
    private static readonly double[] OrbUnitCos = new double[OrbSilkSamples];
    private static readonly double[] OrbUnitSin = new double[OrbSilkSamples];
    private static readonly double[] WifiArcRadii = [4.4, 7.4, 10.4];
    private static readonly double SinHalfWifi = Math.Sin(HalfWifiArcRad);
    private static readonly double CosHalfWifi = Math.Cos(HalfWifiArcRad);
    private static readonly double[] StaticSpectrumHeights = [6.0, 12.0, 15.0, 9.0, 13.0, 7.0];
    private static readonly double[] StartupSpikeBars = [7, 21, 10, 22, 8, 19, 12, 22, 9, 18, 8, 16, 11, 20, 9];
    private static readonly double[] StartupSmoothBars = [7, 8, 7, 8, 8, 7, 8, 8, 7, 8, 8, 7, 8, 7, 8];

    private static readonly Typeface UiRegular = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Normal);
    private static readonly Typeface UiMedium = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Medium);
    private static readonly Typeface UiSemiBold = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.SemiBold);
    private static readonly Typeface UiBold = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Bold);
    private static readonly Typeface MonoSemiBold = MakeTypeface("Cascadia Mono, Consolas, Segoe UI", FontWeights.SemiBold);
    private static readonly Typeface MonoBold = MakeTypeface("Cascadia Mono, Consolas, Segoe UI", FontWeights.Bold);

    private static readonly IslandPalette DarkPalette = BuildPalette(isLight: false);
    private static readonly IslandPalette LightPalette = BuildPalette(isLight: true);

    private static readonly Brush SeaArtBaseBrush = FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x1E, 0x33, 0x54), 0.0),
            new(Color.FromRgb(0x3A, 0x50, 0x76), 0.48),
            new(Color.FromRgb(0x1C, 0x27, 0x40), 1.0),
        },
        new Point(0.5, 0.0),
        new Point(0.5, 1.0)));

    private static readonly Brush SeaArtSunBrush = FreezeBrush(new RadialGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0xF9, 0xC9, 0x82), 0.0),
            new(Color.FromArgb(0xE0, 0xE7, 0x85, 0x76), 0.44),
            new(Color.FromArgb(0x00, 0xE7, 0x85, 0x76), 1.0),
        })
    {
        Center = new Point(0.68, 0.30),
        GradientOrigin = new Point(0.68, 0.30),
        RadiusX = 0.62,
        RadiusY = 0.62,
    });

    private static readonly Brush SeaArtWaterBrush = FreezeBrush(new LinearGradientBrush(
        Color.FromArgb(0x5A, 0xF9, 0xC9, 0x82),
        Color.FromArgb(0xDA, 0x10, 0x1A, 0x2E),
        new Point(0.5, 0.0),
        new Point(0.5, 1.0)));

    private static readonly Brush DuskArtBaseBrush = FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x1B, 0x1E, 0x3C), 0.0),
            new(Color.FromRgb(0x44, 0x31, 0x6B), 0.55),
            new(Color.FromRgb(0x8D, 0x4F, 0x72), 1.0),
        },
        new Point(0.0, 0.0),
        new Point(1.0, 1.0)));

    private static readonly Brush DuskArtGlowBrush = FreezeBrush(new RadialGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromRgb(0x9D, 0xD5, 0xFF), 0.0),
            new(Color.FromArgb(0xC8, 0x5B, 0x78, 0xC7), 0.52),
            new(Color.FromArgb(0x00, 0x5B, 0x78, 0xC7), 1.0),
        })
    {
        Center = new Point(0.35, 0.32),
        GradientOrigin = new Point(0.35, 0.32),
        RadiusX = 0.70,
        RadiusY = 0.70,
    });

    private static readonly Brush AppleBadgeBrush = FreezeBrush(new LinearGradientBrush(
        Color.FromRgb(0xFA, 0x58, 0x6A),
        Color.FromRgb(0xFC, 0x2E, 0x4D),
        new Point(0.2, 0.0),
        new Point(0.8, 1.0)));

    private static readonly Brush AppleBadgeShadowBrush = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x46, 0xFC, 0x2E, 0x4D)));
    private static readonly Brush SunGoldBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0xF6, 0xB8, 0x4C)));
    private static readonly Pen SunGoldPen = FreezePen(new Pen(SunGoldBrush, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Brush WhiteBrush = FreezeBrush(new SolidColorBrush(Colors.White));
    private static readonly Pen WhiteNotePen = FreezePen(new Pen(WhiteBrush, 1.45) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    private static readonly Brush SpikeRedBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0xD7, 0x43, 0x38)));
    private static readonly Brush SpikeAmberBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0xD2, 0x9B, 0x2B)));
    private static readonly Brush SmoothGreenBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x1F, 0x9D, 0x4D)));
    private static readonly Brush LabelRedBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0xC2, 0x3B, 0x2B)));
    private static readonly Brush LabelGreenBrush = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x1F, 0x9D, 0x4D)));
    private static readonly Brush BloatedFillBrush = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0E, 0xC2, 0x3B, 0x2B)));
    private static readonly Pen BloatedStrokePen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xB8, 0xC2, 0x3B, 0x2B))), 1.5)
    {
        DashStyle = new DashStyle([4.0, 3.0], 0.0),
    });
    private static readonly Brush TightFillBrush = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x13, 0x1F, 0x9D, 0x4D)));
    private static readonly Pen TightStrokePen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xC7, 0x1F, 0x9D, 0x4D))), 1.5));
    private static readonly Brush GlitchRedBrush = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0x45, 0x3A)));

    private static readonly Brush TideBaseDarkBrush = FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x57, 0x1E, 0x58, 0x9C), 0.0),
            new(Color.FromArgb(0x47, 0x6A, 0xBC, 0xFF), 0.55),
            new(Color.FromArgb(0x33, 0xFA, 0xD6, 0x88), 1.0),
        },
        new Point(0.0, 0.0),
        new Point(1.0, 1.0)));

    private static readonly Brush TideBaseLightBrush = FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x24, 0x28, 0x58, 0x9C), 0.0),
            new(Color.FromArgb(0x3D, 0x48, 0x8A, 0xD4), 0.50),
            new(Color.FromArgb(0x24, 0xB8, 0x7A, 0x1C), 1.0),
        },
        new Point(0.0, 0.0),
        new Point(1.0, 1.0)));

    private static readonly Brush[] TideWaveDarkFills =
    [
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x4D, 0x6A, 0xBC, 0xFF))),
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x42, 0x8A, 0xD1, 0xFF))),
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x38, 0xFA, 0xD6, 0x88))),
    ];

    private static readonly Brush[] TideWaveLightFills =
    [
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x38, 0x28, 0x58, 0x9C))),
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x2E, 0x3B, 0x7A, 0xD6))),
        FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0xB8, 0x7A, 0x1C))),
    ];

    private static readonly Pen[] TideWaveDarkPens =
    [
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x85, 0xFF, 0xFC, 0xF2))), 1.6)),
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x85, 0xFF, 0xFC, 0xF2))), 1.05)),
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x94, 0xFA, 0xD6, 0x88))), 1.05)),
    ];

    private static readonly Pen[] TideWaveLightPens =
    [
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x6B, 0x28, 0x58, 0x9C))), 1.6)),
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x6B, 0x28, 0x58, 0x9C))), 1.05)),
        FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x7A, 0xB8, 0x7A, 0x1C))), 1.05)),
    ];

    private static readonly Pen TideRimDarkPen = FreezePen(new Pen(FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
            new(Color.FromArgb(0xAD, 0xAA, 0xE0, 0xFF), 0.35),
            new(Color.FromArgb(0x94, 0xFA, 0xD6, 0x88), 0.65),
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0),
        },
        new Point(0.0, 0.5),
        new Point(1.0, 0.5))), 1.25));

    private static readonly Pen TideRimLightPen = FreezePen(new Pen(FreezeBrush(new LinearGradientBrush(
        new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
            new(Color.FromArgb(0x73, 0x28, 0x58, 0x9C), 0.35),
            new(Color.FromArgb(0x66, 0xB8, 0x7A, 0x1C), 0.65),
            new(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0),
        },
        new Point(0.0, 0.5),
        new Point(1.0, 0.5))), 1.25));

    private static readonly Brush OrbDomeDarkBrush = FreezeBrush(new LinearGradientBrush(
        Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF),
        Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
        new Point(0.5, 0.0),
        new Point(0.5, 1.0)));

    private static readonly Brush OrbDomeLightBrush = FreezeBrush(new LinearGradientBrush(
        Color.FromArgb(0x94, 0xFF, 0xFF, 0xFF),
        Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
        new Point(0.5, 0.0),
        new Point(0.5, 1.0)));

    private static readonly Pen OrbSilk1DarkPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xC7, 0xF6, 0xB2, 0x7A))), 1.05));
    private static readonly Pen OrbSilk2DarkPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xB8, 0xE8, 0x7C, 0xA8))), 0.95));
    private static readonly Pen OrbSilk1LightPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xC7, 0xC8, 0x5E, 0x24))), 1.05));
    private static readonly Pen OrbSilk2LightPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xB8, 0xB4, 0x38, 0x72))), 0.95));

    private static readonly (StreamGeometry Geo, Pen DarkPen, Pen LightPen)[] SpinnerArcs;
    private static readonly Pen SpinnerTrackDarkPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))), 2.0));
    private static readonly Pen SpinnerTrackLightPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x30, 0x1D, 0x1D, 0x1F))), 2.0));

    private static readonly StreamGeometry[] WifiLiquidArcGeos;
    private static readonly Pen WifiLiquidDarkPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59))), 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Pen WifiLiquidLightPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x3E))), 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    private static readonly Brush WifiLiquidDarkDot = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59)));
    private static readonly Brush WifiLiquidLightDot = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x3E)));
    private static readonly Brush WifiLiquidTintDark = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1C, 0x34, 0xC7, 0x59)));
    private static readonly Brush WifiLiquidTintLight = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0x1E, 0x8E, 0x3E)));

    private static readonly Geometry Pill292x46 = Squircle.Build(new Rect(0, 0, 292, 46), 23);
    private static readonly Geometry Pill292x54 = Squircle.Build(new Rect(0, 0, 292, 54), 27);
    private static readonly Geometry Pill248x48 = Squircle.Build(new Rect(0, 0, 248, 48), 24);
    private static readonly Geometry Pill178x46 = Squircle.Build(new Rect(0, 0, 178, 46), 23);
    private static readonly Geometry Pill126x34 = Squircle.Build(new Rect(0, 0, 126, 34), 17);
    private static readonly Geometry Pill144x34 = Squircle.Build(new Rect(0, 0, 144, 34), 17);
    private static readonly Geometry Pill118x34 = Squircle.Build(new Rect(0, 0, 118, 34), 17);
    private static readonly Geometry Pill88x32 = Squircle.Build(new Rect(0, 0, 88, 32), 16);
    private static readonly Geometry Pill82x32 = Squircle.Build(new Rect(0, 0, 82, 32), 16);
    private static readonly Geometry Pill74x32 = Squircle.Build(new Rect(0, 0, 74, 32), 16);
    private static readonly Geometry Orb46 = Squircle.Build(new Rect(0, 0, 46, 46), 23);
    private static readonly Geometry Orb32 = Squircle.Build(new Rect(0, 0, 32, 32), 16);
    private static readonly Geometry Card292x92R17 = Squircle.Build(new Rect(0, 0, 292, 92), 17);
    private static readonly Geometry Card292x92R15 = Squircle.Build(new Rect(0, 0, 292, 92), 15);
    private static readonly Geometry Card292x88R15 = Squircle.Build(new Rect(0, 0, 292, 88), 15);
    private static readonly Geometry Card292x88R14 = Squircle.Build(new Rect(0, 0, 292, 88), 14);
    private static readonly Geometry Card292x84R15 = Squircle.Build(new Rect(0, 0, 292, 84), 15);
    private static readonly Geometry Art30 = Squircle.Build(new Rect(0, 0, 30, 30), 8.5);
    private static readonly Geometry Art34 = Squircle.Build(new Rect(0, 0, 34, 34), 9.5);
    private static readonly Geometry Art44 = Squircle.Build(new Rect(0, 0, 44, 44), 9.0);
    private static readonly Geometry Badge20 = Squircle.Build(new Rect(0, 0, 20, 20), 5.0);

    private static readonly TranslateTransform TransformWifiLiquid = FreezeTransform(new TranslateTransform(144.0, 48.0));
    private static readonly TranslateTransform TransformOrbGroup = FreezeTransform(new TranslateTransform(190.0, 0.0));
    private static readonly ScaleTransform ScaleOrbTo46 = FreezeTransform(new ScaleTransform(46.0 / 32.0, 46.0 / 32.0));
    private static readonly TranslateTransform ShadowOuterShift = FreezeTransform(new TranslateTransform(0.0, 3.0));
    private static readonly TranslateTransform ShadowInnerShift = FreezeTransform(new TranslateTransform(0.0, 1.2));

    private static readonly StreamGeometry AppleNoteGeometry = BuildAppleNoteGeometry();
    private static readonly StreamGeometry TransportPrevTriangle = BuildTransportTriangle(isPrev: true);
    private static readonly StreamGeometry TransportNextTriangle = BuildTransportTriangle(isPrev: false);
    private static readonly StreamGeometry UsbArrowGeometry = BuildUsbArrowGeometry();

    private static readonly Lazy<Calligraphy.CalligraphySet> BootGreetingZh = new(
        () => CompileBootCalligraphy("早上好", latin: false),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Calligraphy.CalligraphySet> BootGreetingEn = new(
        () => CompileBootCalligraphy("Good morning", latin: true),
        LazyThreadSafetyMode.ExecutionAndPublication);

    static WhatsNewVisualElement()
    {
        for (var i = 0; i <= TideSteps; i++)
            TideSinPhase[i] = i / (double)TideSteps;

        for (var i = 0; i < OrbSilkSamples; i++)
        {
            var ang = (i * Math.Tau) / OrbSilkSamples;
            OrbUnitCos[i] = Math.Cos(ang);
            OrbUnitSin[i] = Math.Sin(ang);
        }

        SpinnerArcs = new (StreamGeometry, Pen, Pen)[SpinnerArcSegments];
        const double sweepDeg = 216.0;
        const double segSweep = sweepDeg / SpinnerArcSegments;
        for (var i = 0; i < SpinnerArcSegments; i++)
        {
            var f0 = i / (double)SpinnerArcSegments;
            var a0 = (i * segSweep) * (Math.PI / 180.0);
            var a1 = (((i + 1.15) * segSweep)) * (Math.PI / 180.0);
            var geo = BuildCircleArc(16.0, 16.0, 8.6, a0, a1);
            var alpha = (byte)Math.Clamp((int)Math.Round(255.0 * (0.12 + (0.86 * f0 * f0))), 8, 255);
            var darkPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF))), 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            });
            var lightPen = FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(alpha, 0x1D, 0x1D, 0x1F))), 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            });
            SpinnerArcs[i] = (geo, darkPen, lightPen);
        }

        WifiLiquidArcGeos = new StreamGeometry[WifiArcRadii.Length];
        for (var i = 0; i < WifiArcRadii.Length; i++)
        {
            var r = WifiArcRadii[i] * 0.84;
            WifiLiquidArcGeos[i] = BuildWifiArcGeometry(22.0, 20.4, r);
        }
    }

    private sealed record IslandPalette(
        bool IsLight,
        Brush Bg,
        Pen StrokePen,
        Pen DashedStrokePen,
        Brush ShadowOuter,
        Brush ShadowInner,
        Brush Title,
        Brush Sub,
        Brush Muted,
        Brush Tile,
        Brush Track,
        Pen BadgeRimPen,
        Brush Divider,
        Brush AccentBlue,
        Brush AccentGreen,
        Brush AccentEmerald,
        Brush AccentAmber,
        Brush AccentRed,
        Brush ProgTrack,
        Brush ProgFill,
        Brush TransBg,
        Brush CdxPlanBg,
        Brush CdxPlanFg,
        Brush CdxStandbyBg,
        Brush CdxStandbyFg,
        Brush CdxWarnBg,
        Brush CdxErrBg,
        Brush CdxOkBg,
        Brush CdxAcctTrack,
        Pen CdxAcctBorderPen,
        Brush CdxAcctSel,
        Pen CdxAcctSelBorderPen,
        Pen CdxAcctErrBorderPen,
        Brush CdxAcctUnsel,
        Brush GhostBg,
        Pen GhostBorderPen,
        Pen StrokeInkPen,
        Brush RefCanvasBg,
        Pen RefCanvasBorderPen,
        Brush SpectrumBrush,
        Brush SubIconBrush,
        Pen SubIconPen,
        Pen BlueIconPen);

    private readonly WhatsNewItem _item;
    private readonly bool _isAfter;

    // 复用可变画刷与变换（仅活跃动画视觉使用，避免每帧分配）
    private readonly ReusableWavePoly[]? _tidePolys;
    private readonly ReusableWaveLine[]? _tideLines;
    private readonly ReusableQuad[]? _tideCausticQuads;
    private readonly LinearGradientBrush[]? _tideCausticBrushes;
    private readonly SolidColorBrush? _tideSparkBrush;
    private readonly LinearGradientBrush? _wifiSheenBrush;
    private readonly RadialGradientBrush? _orbCloudA;
    private readonly RadialGradientBrush? _orbCloudB;
    private readonly ReusableClosedLoop? _orbSilk1;
    private readonly ReusableClosedLoop? _orbSilk2;
    private readonly RotateTransform? _spinnerRotate;

    private bool _isLightIsland;
    private bool _isZh;
    private double _phaseSec = 2.90;
    private bool _reducedMotion;

    internal WhatsNewItem Item => _item;

    internal WhatsNewVisualElement(WhatsNewItem item, bool isAfter, bool isLightIsland, bool isZh)
    {
        _item = item;
        _isAfter = isAfter;
        _isLightIsland = isLightIsland;
        _isZh = isZh;

        Width = item.StageWidth;
        Height = item.StageHeight;
        MinWidth = item.StageWidth;
        MaxWidth = item.StageWidth;
        MinHeight = item.StageHeight;
        MaxHeight = item.StageHeight;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);

        if (item.Kind == WhatsNewVisualKind.LiquidTide && isAfter)
        {
            _tidePolys = [new(TideSteps + 1), new(TideSteps + 1), new(TideSteps + 1)];
            _tideLines = [new(TideSteps + 1), new(TideSteps + 1), new(TideSteps + 1)];
            _tideCausticQuads = [new(), new(), new()];
            _tideCausticBrushes =
            [
                CreateThreeStopBrush(),
                CreateThreeStopBrush(),
                CreateThreeStopBrush(),
            ];
            _tideSparkBrush = new SolidColorBrush(Colors.White);
        }
        else if (item.Kind == WhatsNewVisualKind.SystemPills && isAfter)
        {
            _wifiSheenBrush = CreateThreeStopBrush();
        }
        else if (item.Kind == WhatsNewVisualKind.AgyOrbAura)
        {
            _spinnerRotate = new RotateTransform(0.0, 16.0, 16.0);
            if (isAfter)
            {
                _orbCloudA = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute };
                _orbCloudA.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
                _orbCloudA.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
                _orbCloudB = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute };
                _orbCloudB.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
                _orbCloudB.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
                _orbSilk1 = new ReusableClosedLoop(OrbSilkSamples);
                _orbSilk2 = new ReusableClosedLoop(OrbSilkSamples);
            }
        }
    }

    internal void UpdateState(bool isLightIsland, bool isZh, double phaseSec, bool reducedMotion)
    {
        var changed = _isLightIsland != isLightIsland
            || _isZh != isZh
            || _reducedMotion != reducedMotion
            || (_item.HasLiveAnimation && Math.Abs(_phaseSec - phaseSec) > 1e-4);
        _isLightIsland = isLightIsland;
        _isZh = isZh;
        _phaseSec = phaseSec;
        _reducedMotion = reducedMotion;
        if (changed) InvalidateVisual();
    }

    internal void UpdatePhase(double phaseSec, bool reducedMotion)
    {
        if (!_item.HasLiveAnimation) return;
        if (_reducedMotion == reducedMotion && Math.Abs(_phaseSec - phaseSec) < 1e-4) return;
        _phaseSec = phaseSec;
        _reducedMotion = reducedMotion;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(_item.StageWidth, _item.StageHeight);

    protected override Size ArrangeOverride(Size finalSize)
        => new(_item.StageWidth, _item.StageHeight);

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

    protected override void OnRender(DrawingContext dc)
    {
        var p = _isLightIsland ? LightPalette : DarkPalette;
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (!double.IsFinite(ppd) || ppd <= 0.0) ppd = 1.0;
        var t = _reducedMotion ? 2.90 : _phaseSec;

        switch (_item.Kind)
        {
            case WhatsNewVisualKind.LiquidTide:
                RenderLiquidTide(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.SystemPills:
                RenderSystemPills(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.AgyOrbAura:
                RenderAgyOrbAura(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.PlayerBadge:
                RenderPlayerBadge(dc, p, ppd);
                break;
            case WhatsNewVisualKind.BootGreeting:
                RenderBootGreeting(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.AppleLyrics:
                RenderAppleLyrics(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.CodexStandby:
                RenderCodexStandby(dc, p, ppd);
                break;
            case WhatsNewVisualKind.Codex7dUsage:
                RenderCodex7dUsage(dc, p, ppd);
                break;
            case WhatsNewVisualKind.Startup3Phase:
                RenderStartup3Phase(dc, p, ppd);
                break;
            case WhatsNewVisualKind.CodexLoggedOut:
                RenderCodexLoggedOut(dc, p, ppd);
                break;
            case WhatsNewVisualKind.UiHangShrink:
                RenderUiHangShrink(dc, p, ppd);
                break;
            case WhatsNewVisualKind.CodexMultiSeat:
                RenderCodexMultiSeat(dc, p, ppd);
                break;
        }
    }

    // ==================== P1 R1: 长前奏水纹潮 (292 × 46) ====================
    private void RenderLiquidTide(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        DrawIslandBody(dc, Pill292x46, p);

        if (_isAfter)
        {
            dc.PushClip(Pill292x46);
            DrawLiquidTideBackdrop(dc, 292.0, 46.0, t, p.IsLight);
            dc.Pop();
            // 重新勾勒一次细边框防止内腔画色盖住内缘高光
            dc.DrawGeometry(null, p.StrokePen, Pill292x46);
        }

        DrawAlbumArt(dc, 9.0, 8.0, 30.0, Art30, isSea: true, p);
        DrawTextLeft(dc, "Nighttide Prelude", UiMedium, 13.5, p.Title, 50.0, 8.0, 196.0, ppd);
        DrawTextLeft(dc, "0:18", UiRegular, 11.0, p.Sub, 50.0, 24.5, 100.0, ppd);
        DrawSpectrum(dc, 248.0, 15.0, seed: _isAfter ? 2.0 : 1.0, t, p);
    }

    private void DrawLiquidTideBackdrop(DrawingContext dc, double w, double h, double tSec, bool isLight)
    {
        dc.DrawRectangle(isLight ? TideBaseLightBrush : TideBaseDarkBrush, null, new Rect(0, 0, w, h));

        var sy = h / 40.0;
        ReadOnlySpan<(double YBase, double Amp, double Freq, double Speed)> layers =
        [
            (26.0 * sy, 4.5 * sy, 0.034, 1.35),
            (21.0 * sy, 3.6 * sy, 0.045, 1.85),
            (30.0 * sy, 3.0 * sy, 0.058, 2.25),
        ];

        var fills = isLight ? TideWaveLightFills : TideWaveDarkFills;
        var pens = isLight ? TideWaveLightPens : TideWaveDarkPens;

        for (var li = 0; li < layers.Length; li++)
        {
            var cfg = layers[li];
            var poly = _tidePolys![li];
            var line = _tideLines![li];
            for (var i = 0; i <= TideSteps; i++)
            {
                var frac = TideSinPhase[i];
                var px = frac * w;
                var slope = (frac * 4.2 * sy) - (2.1 * sy);
                var py = cfg.YBase + slope
                    + (Math.Sin((px * cfg.Freq) - (tSec * cfg.Speed) + (li * 1.4)) * cfg.Amp)
                    + (Math.Cos((px * cfg.Freq * 1.7) + (tSec * (cfg.Speed * 0.7))) * (cfg.Amp * 0.35));
                poly.SetPoint(i, px, py);
                line.SetPoint(i, px, py);
            }
            poly.FinalizeBottom(w, h);
            dc.DrawGeometry(fills[li], null, poly.Geometry);
            dc.DrawGeometry(null, pens[li], line.Geometry);
        }

        // 3 道斜向教堂焦散光带
        var midCaustic = isLight
            ? Color.FromArgb(0x38, 0x28, 0x58, 0x9C)
            : Color.FromArgb(0x47, 0xFF, 0xF3, 0xC4);
        var zeroCaustic = Color.FromArgb(0x00, 0xFF, 0xFC, 0xF2);

        for (var c = 0; c < 3; c++)
        {
            var cx = (((tSec * (28.0 + (c * 9.0))) + (c * 98.0)) % (w + 60.0)) - 30.0;
            var gb = _tideCausticBrushes![c];
            gb.StartPoint = new Point(cx - 26.0, 0.0);
            gb.EndPoint = new Point(cx + 26.0, h);
            gb.GradientStops[0].Color = zeroCaustic;
            gb.GradientStops[1].Color = midCaustic;
            gb.GradientStops[2].Color = zeroCaustic;

            var quad = _tideCausticQuads![c];
            quad.Update(
                new Point(cx - 14.0, 0.0),
                new Point(cx + 12.0, 0.0),
                new Point(cx - 6.0, h),
                new Point(cx - 28.0, h));
            dc.DrawGeometry(gb, null, quad.Geometry);
        }

        // 14 颗轻盈上浮微光星沫
        for (var s = 0; s < 14; s++)
        {
            var seed = s * 37.3;
            var sx = (((seed * 19.7) + (tSec * (11.0 + ((s % 5) * 4.0)))) % (w - 28.0)) + 14.0;
            var syPos = h - 4.0 - (((tSec * (9.0 + ((s % 4) * 3.0))) + seed) % (h - 10.0));
            var twinkle = 0.35 + (0.65 * Math.Abs(Math.Sin((tSec * 2.6) + seed)));
            var alpha = (byte)Math.Clamp((int)Math.Round(255.0 * (isLight ? 0.48 : 0.76) * twinkle), 0, 255);
            _tideSparkBrush!.Color = isLight
                ? Color.FromArgb(alpha, 0xC9, 0x7A, 0x10)
                : Color.FromArgb(alpha, 0xFF, 0xF8, 0xDC);
            var radius = (s % 3 == 0) ? 1.55 : 1.05;
            dc.DrawEllipse(_tideSparkBrush, null, new Point(sx, syPos), radius, radius);
        }

        var rimPen = isLight ? TideRimLightPen : TideRimDarkPen;
        dc.DrawLine(rimPen, new Point(16.0, 1.2), new Point(w - 16.0, 1.2));
        dc.DrawLine(rimPen, new Point(16.0, h - 1.2), new Point(w - 16.0, h - 1.2));
    }

    // ==================== P1 R2: 报时 · U盘 · Wi-Fi (292 × 86) ====================
    private void RenderSystemPills(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        // 第一排：126×34 主岛时钟 + 10px 间距 + 82×32 报时胶囊，总宽 218，水平居中于 292 (left = 37)
        const double t1Left = (292.0 - 218.0) * 0.5;
        DrawClockPill(dc, t1Left, 5.0, 126.0, 34.0, Pill126x34, "18:55", "22°", 13.5, 11.5, p, ppd);

        const double chimeX = t1Left + 136.0;
        const double chimeY = 6.0;
        DrawTranslatedIsland(dc, chimeX, chimeY, Pill82x32, p);
        if (!_isAfter)
        {
            DrawMiniClockIcon(dc, chimeX + 18.0, chimeY + 16.0, p.SubIconPen);
            DrawTextLeft(dc, "20:00", UiMedium, 11.5, p.SubIconBrush, chimeX + 29.0, chimeY + 8.5, 48.0, ppd);
        }
        else
        {
            DrawTextCentered(dc, "8:00 PM", UiSemiBold, 11.5, p.AccentBlue, new Rect(chimeX, chimeY, 82.0, 32.0), ppd);
        }

        // 第二排：Before = 32×32 U盘圆球 + 10 + 88×32 静态 Wi-Fi (总宽 130); After = 74×32 U盘胶囊 + 10 + 88×32 琉璃 Wi-Fi (总宽 172)
        const double tier2Y = 48.0;
        if (!_isAfter)
        {
            const double left = (292.0 - 130.0) * 0.5;
            DrawTranslatedIsland(dc, left, tier2Y, Orb32, p);
            DrawUsbIcon(dc, left + 16.0, tier2Y + 16.0, 13.0, p.SubIconPen, p.SubIconBrush);

            const double wifiX = left + 42.0;
            DrawTranslatedIsland(dc, wifiX, tier2Y, Pill88x32, p);
            DrawStaticWifiIcon(dc, wifiX + 20.5, tier2Y + 16.5, p.SubIconPen, p.SubIconBrush);
            DrawTextLeft(dc, "Wi-Fi", UiMedium, 11.5, p.SubIconBrush, wifiX + 34.0, tier2Y + 8.5, 48.0, ppd);
        }
        else
        {
            const double left = (292.0 - 172.0) * 0.5;
            DrawTranslatedIsland(dc, left, tier2Y, Pill74x32, p);
            DrawUsbIcon(dc, left + 17.5, tier2Y + 16.0, 12.0, p.BlueIconPen, p.AccentBlue);
            DrawTextLeft(dc, "E: in", UiSemiBold, 11.5, p.AccentBlue, left + 29.0, tier2Y + 8.5, 40.0, ppd);

            const double wifiX = left + 84.0;
            DrawTranslatedIsland(dc, wifiX, tier2Y, Pill88x32, p);
            DrawWifiLiquidPill(dc, t, p, ppd);
        }
    }

    private void DrawWifiLiquidPill(DrawingContext dc, double tSec, IslandPalette p, double ppd)
    {
        dc.PushTransform(TransformWifiLiquid);
        dc.PushClip(Pill88x32);

        dc.DrawRectangle(p.IsLight ? WifiLiquidTintLight : WifiLiquidTintDark, null, new Rect(0, 0, 88.0, 32.0));

        var cycle = (tSec % 2.4) / 1.12;
        if (cycle <= 1.0 && _wifiSheenBrush is not null)
        {
            var bandX = -24.0 + ((88.0 + 48.0) * cycle);
            _wifiSheenBrush.StartPoint = new Point(bandX - 20.0, 0.0);
            _wifiSheenBrush.EndPoint = new Point(bandX + 20.0, 32.0);
            var peak = p.IsLight
                ? Color.FromArgb(0x3D, 0x1E, 0x8E, 0x3E)
                : Color.FromArgb(0x57, 0x34, 0xC7, 0x59);
            var zero = Color.FromArgb(0x00, peak.R, peak.G, peak.B);
            _wifiSheenBrush.GradientStops[0].Color = zero;
            _wifiSheenBrush.GradientStops[1].Color = peak;
            _wifiSheenBrush.GradientStops[2].Color = zero;
            dc.DrawRectangle(_wifiSheenBrush, null, new Rect(0, 0, 88.0, 32.0));
        }

        var arcPen = p.IsLight ? WifiLiquidLightPen : WifiLiquidDarkPen;
        for (var i = 0; i < WifiLiquidArcGeos.Length; i++)
        {
            var alpha = _reducedMotion ? 0.96 : (0.55 + (0.45 * Math.Sin((tSec * 3.4) - (i * 0.75))));
            dc.PushOpacity(Math.Clamp(alpha, 0.0, 1.0));
            dc.DrawGeometry(null, arcPen, WifiLiquidArcGeos[i]);
            dc.Pop();
        }

        dc.DrawEllipse(p.IsLight ? WifiLiquidLightDot : WifiLiquidDarkDot, null, new Point(22.0, 20.4), 1.55, 1.55);
        DrawTextLeft(dc, "Wi-Fi", UiMedium, 11.5, p.Title, 35.0, 8.5, 48.0, ppd);

        dc.Pop();
        dc.DrawGeometry(null, p.StrokePen, Pill88x32);
        dc.Pop();
    }

    // ==================== P1 R3: 运行球音乐律动 (236 × 46) ====================
    private void RenderAgyOrbAura(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        DrawClockPill(dc, 0.0, 0.0, 178.0, 46.0, Pill178x46, "18:55", "22°", 16.5, 13.0, p, ppd);

        const double orbX = 190.0;
        DrawTranslatedIsland(dc, orbX, 0.0, Orb46, p);

        dc.PushTransform(TransformOrbGroup);
        dc.PushClip(Orb46);
        dc.PushTransform(ScaleOrbTo46);

        if (_isAfter && _orbCloudA is not null && _orbCloudB is not null && _orbSilk1 is not null && _orbSilk2 is not null)
        {
            var pCol = p.IsLight ? Color.FromRgb(0xC8, 0x5E, 0x24) : Color.FromRgb(0xF6, 0xB2, 0x7A);
            var sCol = p.IsLight ? Color.FromRgb(0xB4, 0x38, 0x72) : Color.FromRgb(0xE8, 0x7C, 0xA8);
            var aA = (byte)(p.IsLight ? 0x6E : 0x8F);
            var aB = (byte)(p.IsLight ? 0x64 : 0x80);

            var ax = 16.0 + (Math.Cos(t * 1.4) * 5.2);
            var ay = 16.0 + (Math.Sin(t * 1.1) * 4.8);
            _orbCloudA.Center = new Point(ax, ay);
            _orbCloudA.GradientOrigin = new Point(ax, ay);
            _orbCloudA.RadiusX = 13.5;
            _orbCloudA.RadiusY = 13.5;
            _orbCloudA.GradientStops[0].Color = Color.FromArgb(aA, pCol.R, pCol.G, pCol.B);
            _orbCloudA.GradientStops[1].Color = Color.FromArgb(0x00, pCol.R, pCol.G, pCol.B);
            dc.DrawRectangle(_orbCloudA, null, new Rect(0, 0, 32, 32));

            var bx = 16.0 + (Math.Cos((t * 1.15) + 2.8) * 5.4);
            var by = 16.0 + (Math.Sin((t * 1.45) + 2.1) * 4.8);
            _orbCloudB.Center = new Point(bx, by);
            _orbCloudB.GradientOrigin = new Point(bx, by);
            _orbCloudB.RadiusX = 13.0;
            _orbCloudB.RadiusY = 13.0;
            _orbCloudB.GradientStops[0].Color = Color.FromArgb(aB, sCol.R, sCol.G, sCol.B);
            _orbCloudB.GradientStops[1].Color = Color.FromArgb(0x00, sCol.R, sCol.G, sCol.B);
            dc.DrawRectangle(_orbCloudB, null, new Rect(0, 0, 32, 32));

            dc.DrawRectangle(p.IsLight ? OrbDomeLightBrush : OrbDomeDarkBrush, null, new Rect(0, 0, 32, 17.6));

            UpdateSilkLoop(_orbSilk1, t, phase: 0.0, amp1: 1.45, amp2: 0.75);
            UpdateSilkLoop(_orbSilk2, t, phase: 1.8, amp1: 1.25, amp2: 0.85);
            dc.DrawGeometry(null, p.IsLight ? OrbSilk1LightPen : OrbSilk1DarkPen, _orbSilk1.Geometry);
            dc.DrawGeometry(null, p.IsLight ? OrbSilk2LightPen : OrbSilk2DarkPen, _orbSilk2.Geometry);
        }

        // 旋转圆环 + 中心数字 2
        dc.DrawEllipse(null, p.IsLight ? SpinnerTrackLightPen : SpinnerTrackDarkPen, new Point(16.0, 16.0), 8.6, 8.6);

        var deg = (t * 390.0) % 360.0;
        _spinnerRotate!.Angle = deg;
        dc.PushTransform(_spinnerRotate);
        for (var i = 0; i < SpinnerArcs.Length; i++)
        {
            var (geo, darkPen, lightPen) = SpinnerArcs[i];
            dc.DrawGeometry(null, p.IsLight ? lightPen : darkPen, geo);
        }
        dc.Pop();

        DrawTextCentered(dc, "2", UiSemiBold, 10.2, p.Title, new Rect(0, 0.5, 32.0, 32.0), ppd);

        dc.Pop(); // scale
        dc.Pop(); // clip
        dc.DrawGeometry(null, p.StrokePen, Orb46);
        dc.Pop(); // translate
    }

    private static void UpdateSilkLoop(ReusableClosedLoop loop, double tSec, double phase, double amp1, double amp2)
    {
        for (var i = 0; i < OrbSilkSamples; i++)
        {
            var ang = (i * Math.Tau) / OrbSilkSamples;
            var rRaw = 9.1
                + (Math.Sin((ang * 2.0) + (tSec * 2.5) + phase) * amp1)
                + (Math.Cos((ang * 3.0) - (tSec * 1.9) + phase) * amp2);
            var r = Math.Clamp(rRaw, 5.6, 12.6);
            loop.SetPoint(i, 16.0 + (OrbUnitCos[i] * r), 16.0 + (OrbUnitSin[i] * r));
        }
    }

    // ==================== P1 R4: 音乐卡平台图标 (292 × 92) ====================
    private void RenderPlayerBadge(DrawingContext dc, IslandPalette p, double ppd)
    {
        DrawIslandBody(dc, Card292x92R17, p);

        // 44×44 封面
        DrawAlbumArt(dc, 14.0, 10.0, 44.0, Art44, isSea: true, p);

        var title = _isZh ? "夜潮前奏 · Nighttide" : "Nighttide Prelude";
        var titleMaxW = _isAfter ? 182.0 : 208.0;
        DrawTextLeft(dc, title, UiSemiBold, 12.0, p.Title, 69.0, 10.5, titleMaxW, ppd);

        if (_isAfter)
        {
            // 20×20 Apple Music 平台徽标（G3 Squircle）
            dc.PushTransform(new TranslateTransform(258.0, 10.0));
            dc.DrawRoundedRectangle(AppleBadgeShadowBrush, null, new Rect(0, 1.5, 20, 20), 5.5, 5.5);
            dc.DrawGeometry(AppleBadgeBrush, p.BadgeRimPen, Badge20);
            dc.DrawGeometry(null, WhiteNotePen, AppleNoteGeometry);
            dc.DrawEllipse(WhiteBrush, null, new Point(6.3, 13.9), 1.65, 1.45);
            dc.DrawEllipse(WhiteBrush, null, new Point(12.5, 12.4), 1.65, 1.45);
            dc.Pop();
        }

        DrawTextLeft(dc, "Lumen Ensemble", UiRegular, 9.5, p.Sub, 69.0, 28.0, 180.0, ppd);

        // 进度条行
        DrawTextLeft(dc, "1:24", UiRegular, 8.5, p.Sub, 69.0, 43.0, 28.0, ppd);
        const double barX = 95.0;
        const double barY = 47.5;
        const double barW = 156.0;
        dc.DrawRoundedRectangle(p.ProgTrack, null, new Rect(barX, barY, barW, 3.0), 1.5, 1.5);
        var fillW = barW * 0.42;
        dc.DrawRoundedRectangle(p.ProgFill, null, new Rect(barX, barY, fillW, 3.0), 1.5, 1.5);
        dc.DrawEllipse(p.ProgFill, null, new Point(barX + fillW, barY + 1.5), 3.5, 3.5);
        DrawTextRight(dc, "3:48", UiRegular, 8.5, p.Sub, 278.0, 43.0, ppd);

        // 底部播放控制三钮
        const double btnCenterY = 72.5;
        DrawTransportButton(dc, 111.0, btnCenterY, 10.0, kind: -1, p);
        DrawTransportButton(dc, 146.0, btnCenterY, 11.5, kind: 0, p);
        DrawTransportButton(dc, 181.0, btnCenterY, 10.0, kind: 1, p);
    }

    private static void DrawTransportButton(DrawingContext dc, double cx, double cy, double r, int kind, IslandPalette p)
    {
        dc.DrawEllipse(p.TransBg, null, new Point(cx, cy), r, r);
        if (kind == 0)
        {
            dc.DrawRoundedRectangle(p.Title, null, new Rect(cx - 3.2, cy - 3.8, 2.3, 7.6), 0.8, 0.8);
            dc.DrawRoundedRectangle(p.Title, null, new Rect(cx + 0.9, cy - 3.8, 2.3, 7.6), 0.8, 0.8);
            return;
        }

        dc.PushTransform(new TranslateTransform(cx, cy));
        if (kind < 0)
        {
            dc.DrawRectangle(p.Title, null, new Rect(-4.0, -3.5, 1.35, 7.0));
            dc.DrawGeometry(p.Title, null, TransportPrevTriangle);
        }
        else
        {
            dc.DrawRectangle(p.Title, null, new Rect(2.65, -3.5, 1.35, 7.0));
            dc.DrawGeometry(p.Title, null, TransportNextTriangle);
        }
        dc.Pop();
    }

    // ==================== P2 R1: 纯净手写问候 (248 × 48) ====================
    private void RenderBootGreeting(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        DrawIslandBody(dc, Pill248x48, p);

        if (!_isAfter)
        {
            var text = _isZh ? "早上好" : "Good morning";
            var ft = CreateText(text, UiMedium, 15.5, p.Title, ppd);
            var totalW = 15.0 + 9.0 + ft.Width;
            var startX = (248.0 - totalW) * 0.5;
            DrawSunGlyph(dc, startX + 7.5, 24.0);
            dc.DrawText(ft, new Point(startX + 24.0, (48.0 - ft.Height) * 0.5));
            return;
        }

        var set = _isZh ? BootGreetingZh.Value : BootGreetingEn.Value;
        double progress;
        if (_reducedMotion)
        {
            progress = 1.0;
        }
        else
        {
            var cycle = t % 4.0;
            var u = Math.Clamp((cycle - 0.15) / 2.25, 0.0, 1.0);
            progress = WhatsNewMotion.SolveCubicBezier(u, 0.27, 0.08, 0.68, 0.98);
        }

        Geometry? ink = progress >= 0.999
            ? set.FullGeometry
            : Calligraphy.BuildPartialGeometry(set, progress * set.TotalVirtualLength, out _, out _);

        if (ink is not null)
        {
            dc.PushClip(Pill248x48);
            dc.DrawGeometry(null, p.StrokeInkPen, ink);
            dc.Pop();
        }
    }

    private static void DrawSunGlyph(DrawingContext dc, double cx, double cy)
    {
        dc.DrawEllipse(SunGoldBrush, null, new Point(cx, cy), 3.1, 3.1);
        for (var i = 0; i < 8; i++)
        {
            var a = i * (Math.PI / 4.0);
            var cos = Math.Cos(a);
            var sin = Math.Sin(a);
            dc.DrawLine(
                SunGoldPen,
                new Point(cx + (cos * 4.8), cy + (sin * 4.8)),
                new Point(cx + (cos * 6.4), cy + (sin * 6.4)));
        }
    }

    // ==================== P2 R2: Apple Music 歌词 (292 × 54) ====================
    private void RenderAppleLyrics(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        DrawIslandBody(dc, Pill292x54, p);
        DrawAlbumArt(dc, 10.0, 10.0, 34.0, Art34, isSea: false, p);

        if (!_isAfter)
        {
            DrawTextLeft(dc, "Aimer — Sun Dance…", UiMedium, 12.5, p.Title, 55.0, 11.5, 184.0, ppd);
            DrawTextLeft(dc, _isZh ? "无歌词" : "No lyrics", UiRegular, 11.0, p.Sub, 55.0, 29.0, 160.0, ppd);
        }
        else
        {
            DrawTextLeft(dc, "星屑の海を泳ぐように", UiMedium, 13.0, p.Title, 55.0, 10.5, 184.0, ppd);
            DrawTextLeft(
                dc,
                _isZh ? "宛如遨游于星尘之海" : "Across a sea of stardust",
                UiRegular,
                10.6,
                p.Sub,
                55.0,
                29.0,
                184.0,
                ppd);
        }

        DrawSpectrum(dc, 249.0, 19.0, seed: _isAfter ? 4.0 : 3.0, t, p);
    }

    // ==================== P2 R3: Codex 切号隔离 (292 × 92) ====================
    private void RenderCodexStandby(DrawingContext dc, IslandPalette p, double ppd)
    {
        DrawIslandBody(dc, Card292x92R15, p);

        if (!_isAfter)
        {
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, "Codex", _isZh ? "串写" : "Mixed", p.CdxWarnBg, p.AccentAmber, showRefresh: true, refreshGlyph: "↻", p, ppd);
            DrawCodexPoolTile(dc, 11.0, 30.0, 132.0, 31.0, "5h", "42%", 0.42, p.AccentAmber, p, ppd);
            DrawCodexPoolTile(dc, 149.0, 30.0, 132.0, 31.0, "7d", "58%", 0.58, p.AccentAmber, p, ppd);

            dc.PushOpacity(0.78);
            DrawCodexAccountTrack(
                dc,
                15.0,
                65.0,
                266.0,
                21.0,
                [("Main", false, false, false), ("Backup", true, false, false)],
                p,
                ppd);
            dc.Pop();

            // 底部异常红色条纹
            dc.PushClip(Card292x92R15);
            for (var gx = 0.0; gx < 292.0; gx += 15.0)
                dc.DrawRectangle(GlitchRedBrush, null, new Rect(gx, 88.5, 8.0, 3.5));
            dc.Pop();
            dc.DrawGeometry(null, p.StrokePen, Card292x92R15);
        }
        else
        {
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, "Codex", _isZh ? "备用号" : "Standby", p.CdxStandbyBg, p.CdxStandbyFg, showRefresh: true, refreshGlyph: "↻", p, ppd);
            DrawCodexPoolTile(dc, 11.0, 30.0, 132.0, 31.0, "5h", "96%", 0.96, p.AccentGreen, p, ppd);
            DrawCodexPoolTile(dc, 149.0, 30.0, 132.0, 31.0, "7d", "91%", 0.91, p.AccentGreen, p, ppd);

            DrawCodexAccountTrack(
                dc,
                11.0,
                65.0,
                270.0,
                21.0,
                [("Main", false, true, false), ("Backup", true, false, false)],
                p,
                ppd);
        }
    }

    // ==================== P2 R4: Codex 7 天用量 (292 × 88) ====================
    private void RenderCodex7dUsage(DrawingContext dc, IslandPalette p, double ppd)
    {
        DrawIslandBody(dc, Card292x88R15, p);

        var title = _isZh ? "模型消耗 (7天)" : "Model Usage (7d)";
        if (!_isAfter)
        {
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, title, "8MB", p.CdxErrBg, p.AccentRed, showRefresh: false, refreshGlyph: "", p, ppd);
            DrawCodexModelRow(dc, 11.0, 32.0, 270.0, 22.0, p.AccentRed, "gpt-5.4", null, "412.8M", p.AccentRed, 1.0, p, ppd);
            DrawCodexModelRow(dc, 11.0, 58.0, 270.0, 22.0, p.Muted, "o3-mini", null, "--", p.Sub, 0.55, p, ppd);
        }
        else
        {
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, title, "1MB", p.CdxOkBg, p.AccentGreen, showRefresh: false, refreshGlyph: "", p, ppd);
            DrawCodexModelRow(dc, 11.0, 32.0, 270.0, 22.0, p.AccentEmerald, "gpt-5.4", _isZh ? "运行中" : "Active", "12.4M", p.Title, 1.0, p, ppd);
            DrawCodexModelRow(dc, 11.0, 58.0, 270.0, 22.0, p.AccentBlue, "o3-mini", null, "3.8M", p.Sub, 1.0, p, ppd);
        }
    }

    // ==================== P3 R1: 丝滑启动避峰 (292 × 88) ====================
    private void RenderStartup3Phase(DrawingContext dc, IslandPalette p, double ppd)
    {
        dc.DrawGeometry(p.RefCanvasBg, p.RefCanvasBorderPen, Card292x88R15);

        if (!_isAfter)
        {
            dc.PushOpacity(0.86);
            const double pillX = (292.0 - 144.0) * 0.5;
            dc.PushTransform(new TranslateTransform(pillX, 8.0));
            dc.DrawGeometry(p.Bg, p.DashedStrokePen, Pill144x34);
            DrawTextLeft(dc, "18:55", UiSemiBold, 13.5, p.Title, 18.0, 8.0, 54.0, ppd);
            dc.DrawRectangle(p.Divider, null, new Rect(64.0, 11.0, 1.0, 12.0));
            DrawBadgePill(dc, 74.0, 9.5, "48ms", p.CdxErrBg, p.AccentRed, ppd);
            dc.Pop();
            dc.Pop();
        }
        else
        {
            const double pillX = (292.0 - 126.0) * 0.5;
            DrawClockPill(dc, pillX, 8.0, 126.0, 34.0, Pill126x34, "18:55", "22°", 13.5, 11.5, p, ppd);
        }

        // 帧耗时柱状条
        var barBox = new Rect(14.0, 50.0, 264.0, 30.0);
        dc.DrawRoundedRectangle(p.RefCanvasBg, p.RefCanvasBorderPen, barBox, 8.0, 8.0);

        var bars = _isAfter ? StartupSmoothBars : StartupSpikeBars;
        var bx = 24.0;
        const double baseBottom = 76.0;
        for (var i = 0; i < bars.Length; i++)
        {
            var bh = bars[i];
            var fill = _isAfter
                ? SmoothGreenBrush
                : (bh > 15.0 ? SpikeRedBrush : SpikeAmberBrush);
            dc.DrawRoundedRectangle(fill, null, new Rect(bx, baseBottom - bh, 5.5, bh), 1.5, 1.5);
            bx += 9.5;
        }

        DrawTextRight(
            dc,
            _isAfter ? "8.3ms" : "48ms",
            UiBold,
            10.0,
            _isAfter ? LabelGreenBrush : LabelRedBrush,
            268.0,
            58.5,
            ppd);
    }

    // ==================== P3 R2: Codex 未登录稳态 (292 × 88) ====================
    private void RenderCodexLoggedOut(DrawingContext dc, IslandPalette p, double ppd)
    {
        if (!_isAfter)
        {
            dc.DrawGeometry(p.GhostBg, p.GhostBorderPen, Card292x88R15);
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, "Codex", "20ms", p.CdxErrBg, p.AccentRed, showRefresh: true, refreshGlyph: "×", p, ppd, dimTitle: true);

            dc.PushOpacity(0.42);
            dc.DrawRoundedRectangle(p.Tile, null, new Rect(11.0, 34.0, 270.0, 44.0), 9.0, 9.0);
            dc.DrawRoundedRectangle(p.Track, null, new Rect(21.0, 46.0, 118.0, 7.0), 3.5, 3.5);
            dc.PushOpacity(0.65);
            dc.DrawRoundedRectangle(p.Track, null, new Rect(21.0, 58.0, 84.0, 6.0), 3.0, 3.0);
            dc.Pop();
            DrawBadgePill(dc, 250.0, 48.0, "×", p.CdxErrBg, p.AccentRed, ppd);
            dc.Pop();
        }
        else
        {
            DrawIslandBody(dc, Card292x88R15, p);
            DrawCodexHeader(dc, 11.0, 8.0, 270.0, "Codex", null, null, null, showRefresh: true, refreshGlyph: "↻", p, ppd);

            dc.DrawRoundedRectangle(p.Tile, null, new Rect(11.0, 34.0, 270.0, 44.0), 9.0, 9.0);
            DrawTextLeft(dc, _isZh ? "尚未登录 Codex" : "Sign in to Codex", UiSemiBold, 10.5, p.Title, 21.0, 41.5, 174.0, ppd);
            DrawTextLeft(dc, _isZh ? "登录后自动更新额度" : "Updates after sign-in", UiRegular, 8.8, p.Sub, 21.0, 57.5, 174.0, ppd);

            var btnText = _isZh ? "立即刷新" : "Refresh";
            var btnFt = CreateText(btnText, UiSemiBold, 9.5, p.Title, ppd);
            var btnW = Math.Max(52.0, btnFt.Width + 18.0);
            var btnRect = new Rect(271.0 - btnW, 45.0, btnW, 22.0);
            dc.DrawRoundedRectangle(p.CdxAcctSel, p.CdxAcctSelBorderPen, btnRect, 11.0, 11.0);
            dc.DrawText(btnFt, new Point(btnRect.X + ((btnRect.Width - btnFt.Width) * 0.5), btnRect.Y + ((btnRect.Height - btnFt.Height) * 0.5)));
        }
    }

    // ==================== P3 R3: UI 防卡与缩窗 (292 × 88) ====================
    private void RenderUiHangShrink(DrawingContext dc, IslandPalette p, double ppd)
    {
        dc.DrawGeometry(p.RefCanvasBg, p.RefCanvasBorderPen, Card292x88R14);

        const double clusterX = (292.0 - 158.0) * 0.5;
        const double clusterY = 14.0;

        if (!_isAfter)
        {
            dc.DrawRoundedRectangle(BloatedFillBrush, BloatedStrokePen, new Rect(4.0, 4.0, 284.0, 80.0), 11.0, 11.0);
            DrawClockPill(dc, clusterX, clusterY, 118.0, 34.0, Pill118x34, "18:55", "22°", 13.5, 11.5, p, ppd);
            DrawTranslatedIsland(dc, clusterX + 126.0, clusterY + 1.0, Orb32, p);
            DrawTextCentered(dc, "2", UiBold, 10.0, p.AccentRed, new Rect(clusterX + 126.0, clusterY + 1.0, 32.0, 32.0), ppd);
            DrawTextRight(dc, "420×176", MonoSemiBold, 9.0, LabelRedBrush, 279.0, 69.0, ppd);
        }
        else
        {
            dc.DrawRoundedRectangle(TightFillBrush, TightStrokePen, new Rect(clusterX - 7.0, clusterY - 5.0, 172.0, 44.0), 22.0, 22.0);
            DrawClockPill(dc, clusterX, clusterY, 118.0, 34.0, Pill118x34, "18:55", "22°", 13.5, 11.5, p, ppd);
            DrawTranslatedIsland(dc, clusterX + 126.0, clusterY + 1.0, Orb32, p);
            DrawTextCentered(dc, "2", UiBold, 10.0, p.AccentGreen, new Rect(clusterX + 126.0, clusterY + 1.0, 32.0, 32.0), ppd);
            DrawTextRight(dc, "188×40", MonoSemiBold, 9.0, LabelGreenBrush, 279.0, 69.0, ppd);
        }
    }

    // ==================== P3 R4: 同 Team 多席位 (292 × 84) ====================
    private void RenderCodexMultiSeat(DrawingContext dc, IslandPalette p, double ppd)
    {
        DrawIslandBody(dc, Card292x84R15, p);

        if (!_isAfter)
        {
            DrawCodexHeader(dc, 12.0, 11.0, 268.0, "Codex", _isZh ? "覆盖" : "Collision", p.CdxErrBg, p.AccentRed, showRefresh: false, refreshGlyph: "", p, ppd);
            DrawCodexAccountTrack(
                dc,
                12.0,
                46.0,
                268.0,
                25.0,
                [("Personal", false, false, false), ("Team · (A ⇄ B)", true, false, true)],
                p,
                ppd);
        }
        else
        {
            DrawCodexHeader(dc, 12.0, 11.0, 268.0, "Codex", "Team ×2", p.CdxOkBg, p.AccentGreen, showRefresh: false, refreshGlyph: "", p, ppd);
            DrawCodexAccountTrack(
                dc,
                12.0,
                46.0,
                268.0,
                25.0,
                [("Personal", false, false, false), ("Team · A", true, true, false), ("Team · B", false, false, false)],
                p,
                ppd);
        }
    }

    // ==================== 共享底层矢量原语 ====================
    private static void DrawIslandBody(DrawingContext dc, Geometry geo, IslandPalette p)
    {
        dc.PushTransform(ShadowOuterShift);
        dc.DrawGeometry(p.ShadowOuter, null, geo);
        dc.Pop();

        dc.PushTransform(ShadowInnerShift);
        dc.DrawGeometry(p.ShadowInner, null, geo);
        dc.Pop();

        dc.DrawGeometry(p.Bg, p.StrokePen, geo);
    }

    private static void DrawTranslatedIsland(DrawingContext dc, double x, double y, Geometry geo, IslandPalette p)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        DrawIslandBody(dc, geo, p);
        dc.Pop();
    }

    private static void DrawClockPill(
        DrawingContext dc,
        double x,
        double y,
        double w,
        double h,
        Geometry geo,
        string timeText,
        string subText,
        double timeSize,
        double subSize,
        IslandPalette p,
        double ppd)
    {
        DrawTranslatedIsland(dc, x, y, geo, p);

        var tFt = CreateText(timeText, UiSemiBold, timeSize, p.Title, ppd);
        var sFt = CreateText(subText, UiMedium, subSize, p.Sub, ppd);
        const double gap = 8.0;
        var totalW = tFt.Width + gap + 1.0 + gap + sFt.Width;
        var startX = x + ((w - totalW) * 0.5);

        dc.DrawText(tFt, new Point(startX, y + ((h - tFt.Height) * 0.5)));
        dc.DrawRectangle(p.Divider, null, new Rect(startX + tFt.Width + gap, y + ((h - 12.0) * 0.5), 1.0, 12.0));
        dc.DrawText(sFt, new Point(startX + tFt.Width + gap + 1.0 + gap, y + ((h - sFt.Height) * 0.5)));
    }

    private static void DrawAlbumArt(DrawingContext dc, double x, double y, double size, Geometry clipGeo, bool isSea, IslandPalette p)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.PushClip(clipGeo);
        if (isSea)
        {
            dc.DrawRectangle(SeaArtBaseBrush, null, new Rect(0, 0, size, size));
            dc.DrawRectangle(SeaArtSunBrush, null, new Rect(0, 0, size, size));
            dc.DrawRectangle(SeaArtWaterBrush, null, new Rect(0, size * 0.58, size, size * 0.42));
        }
        else
        {
            dc.DrawRectangle(DuskArtBaseBrush, null, new Rect(0, 0, size, size));
            dc.DrawRectangle(DuskArtGlowBrush, null, new Rect(0, 0, size, size));
        }
        dc.Pop();
        dc.DrawGeometry(null, p.BadgeRimPen, clipGeo);
        dc.Pop();
    }

    private void DrawSpectrum(DrawingContext dc, double x, double y, double seed, double tSec, IslandPalette p)
    {
        const double boxH = 16.0;
        for (var i = 0; i < 6; i++)
        {
            double bh;
            if (_reducedMotion)
            {
                bh = StaticSpectrumHeights[i];
            }
            else
            {
                var v = 0.5 + (0.5 * Math.Sin((tSec * (4.2 + (i * 0.75))) + (seed * 1.9) + (i * 1.1)));
                bh = 3.5 + (v * 12.2);
            }
            var bx = x + (i * 5.0);
            var by = y + ((boxH - bh) * 0.5);
            dc.DrawRoundedRectangle(p.SpectrumBrush, null, new Rect(bx, by, 3.0, bh), 1.5, 1.5);
        }
    }

    private static void DrawMiniClockIcon(DrawingContext dc, double cx, double cy, Pen pen)
    {
        dc.DrawEllipse(null, pen, new Point(cx, cy), 4.8, 4.8);
        dc.DrawLine(pen, new Point(cx, cy - 2.6), new Point(cx, cy));
        dc.DrawLine(pen, new Point(cx, cy), new Point(cx + 2.0, cy + 1.2));
    }

    private static void DrawUsbIcon(DrawingContext dc, double cx, double cy, double size, Pen pen, Brush fill)
    {
        var s = size / 16.0;
        dc.PushTransform(new TranslateTransform(cx - (8.0 * s), cy - (8.0 * s)));
        dc.PushTransform(new ScaleTransform(s, s));

        dc.DrawLine(pen, new Point(8.0, 2.4), new Point(8.0, 12.2));
        dc.DrawGeometry(fill, null, UsbArrowGeometry);

        dc.DrawRectangle(fill, null, new Rect(4.4, 5.4, 2.2, 2.0));
        dc.DrawLine(pen, new Point(5.5, 7.2), new Point(8.0, 9.4));
        dc.DrawLine(pen, new Point(10.8, 8.6), new Point(8.0, 7.4));
        dc.DrawEllipse(fill, null, new Point(11.0, 8.6), 1.15, 1.15);
        dc.DrawEllipse(fill, null, new Point(8.0, 13.0), 1.45, 1.45);

        dc.Pop();
        dc.Pop();
    }

    private static void DrawStaticWifiIcon(DrawingContext dc, double cx, double baseY, Pen pen, Brush dotBrush)
    {
        for (var i = 0; i < WifiArcRadii.Length; i++)
        {
            var r = WifiArcRadii[i] * 0.72;
            dc.DrawGeometry(null, pen, BuildWifiArcGeometry(cx, baseY + 3.2, r));
        }
        dc.DrawEllipse(dotBrush, null, new Point(cx, baseY + 3.2), 1.2, 1.2);
    }

    private static void DrawCodexHeader(
        DrawingContext dc,
        double x,
        double y,
        double w,
        string title,
        string? badgeText,
        Brush? badgeBg,
        Brush? badgeFg,
        bool showRefresh,
        string refreshGlyph,
        IslandPalette p,
        double ppd,
        bool dimTitle = false)
    {
        dc.DrawRoundedRectangle(p.Tile, p.BadgeRimPen, new Rect(x, y, 18.0, 18.0), 5.0, 5.0);
        DrawTextCentered(dc, "{}", MonoBold, 8.5, p.Title, new Rect(x, y - 0.5, 18.0, 18.0), ppd);

        var titleFt = CreateText(title, UiSemiBold, 11.5, p.Title, ppd);
        var tx = x + 24.0;
        if (dimTitle) dc.PushOpacity(0.75);
        dc.DrawText(titleFt, new Point(tx, y + ((18.0 - titleFt.Height) * 0.5)));
        if (dimTitle) dc.Pop();

        if (!string.IsNullOrEmpty(badgeText) && badgeBg is not null && badgeFg is not null)
        {
            DrawBadgePill(dc, tx + titleFt.Width + 6.0, y + 1.5, badgeText, badgeBg, badgeFg, ppd);
        }

        if (showRefresh)
        {
            var rx = x + w - 17.0;
            dc.DrawEllipse(p.Tile, null, new Point(rx + 8.5, y + 9.0), 8.5, 8.5);
            if (dimTitle) dc.PushOpacity(0.45);
            DrawTextCentered(dc, refreshGlyph, UiMedium, 9.5, p.Sub, new Rect(rx, y + 0.5, 17.0, 17.0), ppd);
            if (dimTitle) dc.Pop();
        }
    }

    private static void DrawBadgePill(
        DrawingContext dc,
        double x,
        double y,
        string text,
        Brush bg,
        Brush fg,
        double ppd)
    {
        var ft = CreateText(text, UiSemiBold, 8.5, fg, ppd);
        var bw = Math.Max(18.0, ft.Width + 11.0);
        var rect = new Rect(x, y, bw, 15.0);
        dc.DrawRoundedRectangle(bg, null, rect, 4.5, 4.5);
        dc.DrawText(ft, new Point(x + ((bw - ft.Width) * 0.5), y + ((15.0 - ft.Height) * 0.5)));
    }

    private static void DrawCodexPoolTile(
        DrawingContext dc,
        double x,
        double y,
        double w,
        double h,
        string label,
        string pctText,
        double pct,
        Brush accent,
        IslandPalette p,
        double ppd)
    {
        dc.DrawRoundedRectangle(p.Tile, null, new Rect(x, y, w, h), 8.0, 8.0);
        dc.DrawEllipse(accent, null, new Point(x + 10.5, y + 11.5), 2.5, 2.5);
        DrawTextLeft(dc, label, UiMedium, 9.0, p.Sub, x + 16.5, y + 5.5, 36.0, ppd);
        DrawTextRight(dc, pctText, UiSemiBold, 12.0, p.Title, x + w - 8.0, y + 3.5, ppd);

        var trackRect = new Rect(x + 8.0, y + h - 7.5, w - 16.0, 3.0);
        dc.DrawRoundedRectangle(p.Track, null, trackRect, 1.5, 1.5);
        dc.DrawRoundedRectangle(accent, null, new Rect(trackRect.X, trackRect.Y, trackRect.Width * Math.Clamp(pct, 0.0, 1.0), 3.0), 1.5, 1.5);
    }

    private static void DrawCodexAccountTrack(
        DrawingContext dc,
        double x,
        double y,
        double w,
        double h,
        ReadOnlySpan<(string Label, bool Selected, bool LiveDot, bool ErrorTone)> chips,
        IslandPalette p,
        double ppd)
    {
        dc.DrawRoundedRectangle(p.CdxAcctTrack, p.CdxAcctBorderPen, new Rect(x, y, w, h), 8.0, 8.0);
        if (chips.Length == 0) return;

        const double pad = 2.0;
        const double gap = 2.0;
        var availW = w - (pad * 2.0) - (gap * (chips.Length - 1));
        var chipH = h - (pad * 2.0);
        var cx = x + pad;

        for (var i = 0; i < chips.Length; i++)
        {
            var chip = chips[i];
            var cw = chips.Length == 2 && chips[1].ErrorTone
                ? (i == 0 ? availW * 0.38 : availW * 0.62)
                : availW / chips.Length;
            var rect = new Rect(cx, y + pad, cw, chipH);

            if (chip.Selected)
            {
                dc.DrawRoundedRectangle(
                    p.CdxAcctSel,
                    chip.ErrorTone ? p.CdxAcctErrBorderPen : p.CdxAcctSelBorderPen,
                    rect,
                    6.0,
                    6.0);
            }

            var fg = chip.ErrorTone
                ? p.AccentRed
                : (chip.Selected ? p.Title : p.CdxAcctUnsel);
            var ft = CreateText(chip.Label, chip.Selected ? UiSemiBold : UiMedium, 9.5, fg, ppd);

            var contentW = ft.Width + (chip.LiveDot ? 8.5 : 0.0);
            var startX = rect.X + ((rect.Width - contentW) * 0.5);
            if (chip.LiveDot)
            {
                dc.DrawEllipse(p.AccentGreen, null, new Point(startX + 2.2, rect.Y + (rect.Height * 0.5)), 2.25, 2.25);
                startX += 8.5;
            }
            dc.DrawText(ft, new Point(startX, rect.Y + ((rect.Height - ft.Height) * 0.5)));

            cx += cw + gap;
        }
    }

    private static void DrawCodexModelRow(
        DrawingContext dc,
        double x,
        double y,
        double w,
        double h,
        Brush dotBrush,
        string modelName,
        string? inlineBadge,
        string statText,
        Brush statBrush,
        double opacity,
        IslandPalette p,
        double ppd)
    {
        if (opacity < 0.999) dc.PushOpacity(opacity);

        dc.DrawRoundedRectangle(p.Tile, null, new Rect(x, y, w, h), 6.0, 6.0);
        dc.DrawEllipse(dotBrush, null, new Point(x + 10.5, y + (h * 0.5)), 2.5, 2.5);

        var nameFt = CreateText(modelName, UiMedium, 10.5, p.Title, ppd);
        var nameX = x + 18.0;
        dc.DrawText(nameFt, new Point(nameX, y + ((h - nameFt.Height) * 0.5)));

        if (!string.IsNullOrEmpty(inlineBadge))
        {
            DrawBadgePill(dc, nameX + nameFt.Width + 6.0, y + 3.5, inlineBadge, p.CdxPlanBg, p.CdxPlanFg, ppd);
        }

        DrawTextRight(dc, statText, UiSemiBold, 10.5, statBrush, x + w - 8.0, y + 4.0, ppd);

        if (opacity < 0.999) dc.Pop();
    }

    private static FormattedText CreateText(string text, Typeface typeface, double fontSize, Brush brush, double ppd, double maxWidth = double.PositiveInfinity)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush,
            ppd);
        if (double.IsFinite(maxWidth) && maxWidth > 1.0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }

    private static void DrawTextLeft(DrawingContext dc, string text, Typeface tf, double size, Brush brush, double x, double y, double maxW, double ppd)
    {
        var ft = CreateText(text, tf, size, brush, ppd, maxW);
        dc.DrawText(ft, new Point(x, y));
    }

    private static void DrawTextRight(DrawingContext dc, string text, Typeface tf, double size, Brush brush, double rightX, double y, double ppd)
    {
        var ft = CreateText(text, tf, size, brush, ppd);
        dc.DrawText(ft, new Point(rightX - ft.Width, y));
    }

    private static void DrawTextCentered(DrawingContext dc, string text, Typeface tf, double size, Brush brush, Rect bounds, double ppd)
    {
        var ft = CreateText(text, tf, size, brush, ppd);
        dc.DrawText(ft, new Point(bounds.X + ((bounds.Width - ft.Width) * 0.5), bounds.Y + ((bounds.Height - ft.Height) * 0.5)));
    }

    // ==================== 手写问候路径编译（与 BootGreetingView 同源） ====================
    private static Calligraphy.CalligraphySet CompileBootCalligraphy(string greeting, bool latin)
    {
        var strokes = new List<(PathFigure Figure, double PauseAfter)>();
        var advance = 0.0;

        Point P(double x, double y) => new(advance + x + (latin ? (19.0 - y) * 0.17 : 0.0), y);

        void Stroke(double x, double y, params double[] pts)
        {
            var f = new PathFigure { StartPoint = P(x, y), IsFilled = false };
            for (var i = 0; i < pts.Length; i += 6)
            {
                f.Segments.Add(new BezierSegment(
                    P(pts[i], pts[i + 1]),
                    P(pts[i + 2], pts[i + 3]),
                    P(pts[i + 4], pts[i + 5]),
                    true));
            }
            strokes.Add((f, latin ? 0.0 : 4.0));
        }

        void Lift(double length) => strokes[^1] = (strokes[^1].Figure, length);

        foreach (var ch in greeting)
        {
            if (!latin)
            {
                switch (ch)
                {
                    case '早':
                        Stroke(5, 2, 5, 4, 5, 9, 5, 12);
                        Stroke(5, 2, 9, 2, 15, 1, 19, 1, 19, 5, 18, 9, 18, 12);
                        Stroke(5, 7, 9, 7, 12, 6, 17, 6);
                        Stroke(5, 12, 10, 11, 14, 11, 18, 11);
                        Stroke(1, 17, 8, 16, 17, 16, 23, 16);
                        Stroke(12, 12, 12, 15, 12, 20, 12, 24);
                        break;
                    case '上':
                        Stroke(11, 1, 11, 7, 11, 16, 11, 22);
                        Stroke(11, 10, 15, 9, 18, 9, 21, 9);
                        Stroke(1, 23, 7, 22, 16, 22, 23, 22);
                        break;
                    case '好':
                        Stroke(6, 1, 5, 6, 4, 10, 2, 14, 5, 16, 8, 18, 10, 21);
                        Stroke(10, 7, 9, 14, 6, 20, 1, 23);
                        Stroke(0, 10, 4, 9, 8, 8, 11, 7);
                        Stroke(13, 3, 16, 3, 20, 2, 22, 2, 21, 5, 19, 7, 17, 9);
                        Stroke(17, 9, 18, 13, 19, 20, 18, 23, 17, 24, 15, 23, 14, 22);
                        Stroke(11, 14, 15, 13, 20, 13, 24, 13);
                        break;
                }
                Lift(14.0);
                advance += 29.0;
            }
            else
            {
                switch (ch)
                {
                    case ' ': Lift(24.0); advance += 9.0; break;
                    case 'G':
                        Stroke(15, 7, 20, -2, 6, -1, 2, 10, -2, 22, 11, 22, 15, 11, 15, 15, 14, 24, 10, 25,
                            5, 26, 8, 20, 13, 18, 16, 17, 18, 16, 20, 14);
                        advance += 20.0; break;
                    case 'o':
                        Stroke(0, 14, 2, 7, 10, 7, 9, 14, 8, 21, 0, 21, 0, 15, 0, 10, 6, 7, 8, 10, 9, 12, 10, 14, 12, 14);
                        advance += 12.0; break;
                    case 'd':
                        Stroke(0, 14, 3, 7, 10, 8, 9, 12, 8, 17, 1, 23, 0, 16, 0, 13, 3, 8, 9, 10);
                        Stroke(9, 10, 13, 6, 14, -2, 11, 1, 9, 3, 8, 13, 9, 17, 10, 21, 12, 18, 14, 14);
                        advance += 14.0; break;
                    case 'g':
                        Stroke(0, 14, 3, 7, 10, 8, 9, 12, 8, 17, 1, 23, 0, 16, 0, 13, 3, 8, 9, 10);
                        Stroke(9, 10, 9, 19, 10, 28, 4, 27, -2, 25, 7, 19, 11, 17, 12, 16, 13, 15, 14, 14);
                        advance += 14.0; break;
                    case 'm':
                        Stroke(0, 14, 3, 7, 3, 8, 2, 19);
                        advance += 2.0;
                        Stroke(0, 19, 3, 6, 9, 6, 7, 19);
                        advance += 7.0;
                        Stroke(0, 19, 2, 10, 9, 5, 8, 14, 7, 21, 10, 20, 13, 14);
                        advance += 13.0; break;
                    case 'n':
                        Stroke(0, 14, 3, 7, 3, 8, 2, 19);
                        advance += 2.0;
                        Stroke(0, 19, 2, 10, 9, 5, 8, 14, 7, 21, 10, 20, 13, 14);
                        advance += 13.0; break;
                    case 'r':
                        Stroke(0, 14, 5, 4, 1, 9, 5, 10, 9, 10, 4, 15, 7, 18, 9, 20, 11, 17, 12, 14);
                        advance += 12.0; break;
                    case 'i':
                        Stroke(0, 14, 4, 6, 3, 10, 2, 15, 1, 21, 6, 20, 9, 14);
                        Lift(4.0);
                        Stroke(3, 5, 3, 5, 3.2, 4.6, 3.3, 4.4);
                        Lift(4.0);
                        advance += 9.0; break;
                }
            }
        }

        var measurePen = FreezePen(new Pen(Brushes.Black, 2.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        });
        return Calligraphy.CompileCalligraphySet(strokes, scale: 1.12, measurePen, centerX: 124.0, centerY: 24.0);
    }

    // ==================== 辅助几何与色板构造 ====================
    private sealed class ReusableWavePoly
    {
        public readonly PathGeometry Geometry;
        private readonly PathFigure _figure;
        private readonly PointCollection _points;
        private readonly int _waveCount;

        public ReusableWavePoly(int waveCount)
        {
            _waveCount = waveCount;
            var seg = new PolyLineSegment { IsStroked = false };
            _points = seg.Points;
            // StartPoint = wave[0]; Points = wave[1..N-1], (w, h), (0, h)
            for (var i = 0; i < waveCount + 1; i++)
                _points.Add(default);
            _figure = new PathFigure { IsClosed = true, IsFilled = true };
            _figure.Segments.Add(seg);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(_figure);
        }

        public void SetPoint(int index, double x, double y)
        {
            if (index == 0) _figure.StartPoint = new Point(x, y);
            else _points[index - 1] = new Point(x, y);
        }

        public void FinalizeBottom(double w, double h)
        {
            _points[_waveCount - 1] = new Point(w, h);
            _points[_waveCount] = new Point(0.0, h);
        }
    }

    private sealed class ReusableWaveLine
    {
        public readonly PathGeometry Geometry;
        private readonly PathFigure _figure;
        private readonly PointCollection _points;

        public ReusableWaveLine(int waveCount)
        {
            var seg = new PolyLineSegment { IsStroked = true };
            _points = seg.Points;
            for (var i = 0; i < waveCount - 1; i++)
                _points.Add(default);
            _figure = new PathFigure { IsClosed = false, IsFilled = false };
            _figure.Segments.Add(seg);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(_figure);
        }

        public void SetPoint(int index, double x, double y)
        {
            if (index == 0) _figure.StartPoint = new Point(x, y);
            else _points[index - 1] = new Point(x, y);
        }
    }

    private sealed class ReusableClosedLoop
    {
        public readonly PathGeometry Geometry;
        private readonly PathFigure _figure;
        private readonly PointCollection _points;

        public ReusableClosedLoop(int count)
        {
            var seg = new PolyLineSegment { IsStroked = true };
            _points = seg.Points;
            for (var i = 0; i < count - 1; i++)
                _points.Add(default);
            _figure = new PathFigure { IsClosed = true, IsFilled = false };
            _figure.Segments.Add(seg);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(_figure);
        }

        public void SetPoint(int index, double x, double y)
        {
            if (index == 0) _figure.StartPoint = new Point(x, y);
            else _points[index - 1] = new Point(x, y);
        }
    }

    private sealed class ReusableQuad
    {
        public readonly PathGeometry Geometry;
        private readonly PathFigure _figure;
        private readonly LineSegment _s1 = new(default, false);
        private readonly LineSegment _s2 = new(default, false);
        private readonly LineSegment _s3 = new(default, false);

        public ReusableQuad()
        {
            _figure = new PathFigure { IsClosed = true, IsFilled = true };
            _figure.Segments.Add(_s1);
            _figure.Segments.Add(_s2);
            _figure.Segments.Add(_s3);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(_figure);
        }

        public void Update(Point p0, Point p1, Point p2, Point p3)
        {
            _figure.StartPoint = p0;
            _s1.Point = p1;
            _s2.Point = p2;
            _s3.Point = p3;
        }
    }

    private static StreamGeometry BuildAppleNoteGeometry()
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(7.6, 13.7), false, false);
            ctx.LineTo(new Point(7.6, 6.7), true, true);
            ctx.LineTo(new Point(13.8, 5.3), true, true);
            ctx.LineTo(new Point(13.8, 12.0), true, true);
        }
        g.Freeze();
        return g;
    }

    private static StreamGeometry BuildTransportTriangle(bool isPrev)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (isPrev)
            {
                ctx.BeginFigure(new Point(-1.8, 0.0), true, true);
                ctx.LineTo(new Point(3.4, -3.4), false, false);
                ctx.LineTo(new Point(3.4, 3.4), false, false);
            }
            else
            {
                ctx.BeginFigure(new Point(1.8, 0.0), true, true);
                ctx.LineTo(new Point(-3.4, -3.4), false, false);
                ctx.LineTo(new Point(-3.4, 3.4), false, false);
            }
        }
        g.Freeze();
        return g;
    }

    private static StreamGeometry BuildUsbArrowGeometry()
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(8.0, 2.0), true, true);
            ctx.LineTo(new Point(6.2, 4.2), false, false);
            ctx.LineTo(new Point(9.8, 4.2), false, false);
        }
        g.Freeze();
        return g;
    }

    private static T FreezeTransform<T>(T t) where T : Transform
    {
        t.Freeze();
        return t;
    }

    private static StreamGeometry BuildCircleArc(double cx, double cy, double r, double a0, double a1)
    {
        var p0 = new Point(cx + (r * Math.Cos(a0)), cy + (r * Math.Sin(a0)));
        var p1 = new Point(cx + (r * Math.Cos(a1)), cy + (r * Math.Sin(a1)));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0.0, (a1 - a0) > Math.PI, SweepDirection.Clockwise, true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildWifiArcGeometry(double cx, double baseY, double radius)
    {
        var start = new Point(cx - (radius * SinHalfWifi), baseY - (radius * CosHalfWifi));
        var end = new Point(cx + (radius * SinHalfWifi), baseY - (radius * CosHalfWifi));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(radius, radius), 0.0, false, SweepDirection.Clockwise, true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static LinearGradientBrush CreateThreeStopBrush()
    {
        var b = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));
        b.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        return b;
    }

    private static IslandPalette BuildPalette(bool isLight)
    {
        if (!isLight)
        {
            var stroke = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
            var subIcon = FreezeBrush(new SolidColorBrush(Color.FromArgb(0xAD, 0xFF, 0xFF, 0xFF)));
            var blue = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)));
            return new IslandPalette(
                IsLight: false,
                Bg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xFA, 0x00, 0x00, 0x00))),
                StrokePen: FreezePen(new Pen(stroke, 1.0)),
                DashedStrokePen: FreezePen(new Pen(stroke, 1.0) { DashStyle = new DashStyle([3.5, 2.5], 0.0) }),
                ShadowOuter: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00))),
                ShadowInner: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x16, 0x00, 0x00, 0x00))),
                Title: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF))),
                Sub: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8F, 0xFF, 0xFF, 0xFF))),
                Muted: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF))),
                Tile: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))),
                Track: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))),
                BadgeRimPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))), 0.75)),
                Divider: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))),
                AccentBlue: blue,
                AccentGreen: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59))),
                AccentEmerald: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))),
                AccentAmber: FreezeBrush(new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A))),
                AccentRed: FreezeBrush(new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A))),
                ProgTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF))),
                ProgFill: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))),
                TransBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))),
                CdxPlanBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF))),
                CdxPlanFg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xBD, 0xFF, 0xFF, 0xFF))),
                CdxStandbyBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0x60, 0xA5, 0xFA))),
                CdxStandbyFg: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD))),
                CdxWarnBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0xFF, 0xD6, 0x0A))),
                CdxErrBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0xFF, 0x45, 0x3A))),
                CdxOkBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0x34, 0xC7, 0x59))),
                CdxAcctTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF))),
                CdxAcctBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF))), 1.0)),
                CdxAcctSel: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF))),
                CdxAcctSelBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF))), 1.0)),
                CdxAcctErrBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x73, 0xFF, 0x45, 0x3A))), 1.0)),
                CdxAcctUnsel: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8F, 0xFF, 0xFF, 0xFF))),
                GhostBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8F, 0x10, 0x10, 0x12))),
                GhostBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x9E, 0xFF, 0x45, 0x3A))), 1.5)
                {
                    DashStyle = new DashStyle([4.0, 3.0], 0.0),
                }),
                StrokeInkPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF))), 2.0)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                }),
                RefCanvasBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x09, 0x14, 0x14, 0x13))),
                RefCanvasBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x17, 0x14, 0x14, 0x13))), 1.0)),
                SpectrumBrush: FreezeBrush(new LinearGradientBrush(
                    Color.FromArgb(0xB0, 0xDC, 0xE0, 0xE8),
                    Color.FromRgb(0xDC, 0xE0, 0xE8),
                    new Point(0.5, 0.0),
                    new Point(0.5, 1.0))),
                SubIconBrush: subIcon,
                SubIconPen: FreezePen(new Pen(subIcon, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }),
                BlueIconPen: FreezePen(new Pen(blue, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }));
        }

        var lStroke = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00)));
        var lSubIcon = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x9E, 0x1D, 0x1D, 0x1F)));
        var lBlue = FreezeBrush(new SolidColorBrush(Color.FromRgb(0x00, 0x66, 0xCC)));
        return new IslandPalette(
            IsLight: true,
            Bg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF7, 0xF5, 0xF5, 0xF7))),
            StrokePen: FreezePen(new Pen(lStroke, 1.0)),
            DashedStrokePen: FreezePen(new Pen(lStroke, 1.0) { DashStyle = new DashStyle([3.5, 2.5], 0.0) }),
            ShadowOuter: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0x20, 0x1C, 0x14))),
            ShadowInner: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0F, 0x20, 0x1C, 0x14))),
            Title: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF7, 0x1D, 0x1D, 0x1F))),
            Sub: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x94, 0x1D, 0x1D, 0x1F))),
            Muted: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x7A, 0x1D, 0x1D, 0x1F))),
            Tile: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0C, 0x00, 0x00, 0x00))),
            Track: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x00, 0x00))),
            BadgeRimPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00))), 0.75)),
            Divider: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x17, 0x00, 0x00, 0x00))),
            AccentBlue: lBlue,
            AccentGreen: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x24, 0x8A, 0x3D))),
            AccentEmerald: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69))),
            AccentAmber: FreezeBrush(new SolidColorBrush(Color.FromRgb(0xB2, 0x50, 0x00))),
            AccentRed: FreezeBrush(new SolidColorBrush(Color.FromRgb(0xD7, 0x00, 0x15))),
            ProgTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0x00, 0x00, 0x00))),
            ProgFill: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xEB, 0x1D, 0x1D, 0x1F))),
            TransBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0F, 0x00, 0x00, 0x00))),
            CdxPlanBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x11, 0x00, 0x00, 0x00))),
            CdxPlanFg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xB3, 0x1D, 0x1D, 0x1F))),
            CdxStandbyBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1C, 0x00, 0x66, 0xCC))),
            CdxStandbyFg: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x00, 0x55, 0xAA))),
            CdxWarnBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x22, 0xB2, 0x50, 0x00))),
            CdxErrBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x22, 0xD7, 0x00, 0x15))),
            CdxOkBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x22, 0x24, 0x8A, 0x3D))),
            CdxAcctTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0B, 0x00, 0x00, 0x00))),
            CdxAcctBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00))), 1.0)),
            CdxAcctSel: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00))),
            CdxAcctSelBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00))), 1.0)),
            CdxAcctErrBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x66, 0xD7, 0x00, 0x15))), 1.0)),
            CdxAcctUnsel: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x94, 0x1D, 0x1D, 0x1F))),
            GhostBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8F, 0xF5, 0xF5, 0xF7))),
            GhostBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x80, 0xD7, 0x00, 0x15))), 1.5)
            {
                DashStyle = new DashStyle([4.0, 3.0], 0.0),
            }),
            StrokeInkPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xEB, 0x1D, 0x1D, 0x1F))), 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            }),
            RefCanvasBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0B, 0x14, 0x14, 0x13))),
            RefCanvasBorderPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1C, 0x14, 0x14, 0x13))), 1.0)),
            SpectrumBrush: FreezeBrush(new LinearGradientBrush(
                Color.FromArgb(0x8F, 0x1D, 0x1D, 0x1F),
                Color.FromArgb(0xE6, 0x1D, 0x1D, 0x1F),
                new Point(0.5, 0.0),
                new Point(0.5, 1.0))),
            SubIconBrush: lSubIcon,
            SubIconPen: FreezePen(new Pen(lSubIcon, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }),
            BlueIconPen: FreezePen(new Pen(lBlue, 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }));
    }

    private static Typeface MakeTypeface(string family, FontWeight weight)
        => new(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal);

    private static Brush FreezeBrush(Brush b)
    {
        b.Freeze();
        return b;
    }

    private static Pen FreezePen(Pen p)
    {
        p.Freeze();
        return p;
    }
}
