using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Shima.Core;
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

    private static readonly Typeface UiRegular = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Normal);
    private static readonly Typeface UiMedium = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Medium);
    private static readonly Typeface UiSemiBold = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.SemiBold);
    private static readonly Typeface UiBold = MakeTypeface("Microsoft YaHei UI, Segoe UI", FontWeights.Bold);
    private static readonly Typeface MonoSemiBold = MakeTypeface("Cascadia Mono, Consolas, Segoe UI", FontWeights.SemiBold);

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
    private static readonly Geometry Pill248x48 = Squircle.Build(new Rect(0, 0, 248, 48), 24);
    private static readonly Geometry Pill178x46 = Squircle.Build(new Rect(0, 0, 178, 46), 23);
    private static readonly Geometry Pill126x34 = Squircle.Build(new Rect(0, 0, 126, 34), 17);
    private static readonly Geometry Pill118x34 = Squircle.Build(new Rect(0, 0, 118, 34), 17);
    private static readonly Geometry Pill88x32 = Squircle.Build(new Rect(0, 0, 88, 32), 16);
    private static readonly Geometry Pill82x32 = Squircle.Build(new Rect(0, 0, 82, 32), 16);
    private static readonly Geometry Pill74x32 = Squircle.Build(new Rect(0, 0, 74, 32), 16);
    private static readonly Geometry Orb46 = Squircle.Build(new Rect(0, 0, 46, 46), 23);
    private static readonly Geometry Orb32 = Squircle.Build(new Rect(0, 0, 32, 32), 16);
    private static readonly Geometry Card292x92R17 = Squircle.Build(new Rect(0, 0, 292, 92), 17);
    private static readonly Geometry Art30 = Squircle.Build(new Rect(0, 0, 30, 30), 8.5);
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
        Brush ShadowOuter,
        Brush ShadowInner,
        Brush Title,
        Brush Sub,
        Pen BadgeRimPen,
        Brush Divider,
        Brush AccentBlue,
        Brush AccentGreen,
        Brush ProgTrack,
        Brush ProgFill,
        Brush TransBg,
        Pen StrokeInkPen,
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
            case WhatsNewVisualKind.PlayerBadge:
                RenderPlayerBadge(dc, p, ppd);
                break;
            case WhatsNewVisualKind.LyricPreview:
                RenderPlayerBadge(dc, p, ppd, preview: true);
                break;
            case WhatsNewVisualKind.PlayerTiming:
                RenderPlayerTiming(dc, ppd);
                break;
            case WhatsNewVisualKind.BootGreeting:
                RenderBootGreeting(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.EdgeHide:
                RenderEdgeHide(dc, p, ppd);
                break;
            case WhatsNewVisualKind.SystemPills:
                RenderSystemPills(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.Bluetooth:
                RenderNotice(dc, p, ppd, agent: false);
                break;
            case WhatsNewVisualKind.AgyOrbAura:
                RenderAgyOrbAura(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.ModelTier:
                RenderModelTier(dc, p, ppd, t);
                break;
            case WhatsNewVisualKind.AgentAlert:
                RenderNotice(dc, p, ppd, agent: true);
                break;
            case WhatsNewVisualKind.Diagnostics:
                RenderDiagnostics(dc, ppd);
                break;
        }
    }

    // ==================== 长前奏水纹潮 (292 × 46) ====================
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

    // ==================== 报时 · U盘 · Wi-Fi (292 × 86) ====================
    private void RenderSystemPills(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        // 第一排：126×34 主岛时钟 + 10px 间距 + 82×32 报时胶囊，总宽 218，水平居中于 292 (left = 37)
        const double t1Left = (292.0 - 218.0) * 0.5;
        DrawClockPill(dc, t1Left, 5.0, 126.0, 34.0, Pill126x34, "20:00", "22°", 13.5, 11.5, p, ppd);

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

    // ==================== 运行球音乐律动 (236 × 46) ====================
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

    // ==================== 音乐卡平台图标 (292 × 92) ====================
    private void RenderPlayerBadge(DrawingContext dc, IslandPalette p, double ppd, bool preview = false)
    {
        DrawIslandBody(dc, Card292x92R17, p);

        // 44×44 封面
        DrawAlbumArt(dc, 14.0, 10.0, 44.0, Art44, isSea: true, p);

        var title = preview ? (_isZh ? "海边的信" : "Seaside letter")
            : (_isZh ? "夜潮前奏 · Nighttide" : "Nighttide Prelude");
        var titleMaxW = _isAfter && !preview ? 182.0 : 208.0;
        DrawTextLeft(dc, title, UiSemiBold, 12.0, p.Title, 69.0, 10.5, titleMaxW, ppd);

        if (_isAfter && !preview)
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

        if (!preview)
        {
            DrawTextLeft(dc, "Lumen Ensemble", UiRegular, 9.5, p.Sub, 69.0, 28.0, 180.0, ppd);
        }
        else
        {
            var tip = _isAfter ? (_isZh ? "00:16   海风吹过旧站台" : "00:16   Wind along the pier") : "00:16";
            var width = _isAfter ? (_isZh ? 132 : 156) : 48;
            var rect = new Rect(Math.Max(69, 137 - width / 2.0), 26, width, 17);
            dc.DrawRoundedRectangle(p.Title, null, rect, 6, 6);
            DrawTextCentered(dc, tip, UiMedium, 10.5, p.Bg, rect, ppd);
        }

        // 进度条行
        DrawTextLeft(dc, preview ? "0:10" : "1:24", UiRegular, 8.5, p.Sub, 69.0, 43.0, 28.0, ppd);
        const double barX = 95.0;
        const double barY = 47.5;
        const double barW = 156.0;
        dc.DrawRoundedRectangle(p.ProgTrack, null, new Rect(barX, barY, barW, 3.0), 1.5, 1.5);
        var fillW = barW * (preview ? 1.0 / 6 : 84.0 / 228);
        dc.DrawRoundedRectangle(p.ProgFill, null, new Rect(barX, barY, fillW, 3.0), 1.5, 1.5);
        dc.DrawEllipse(p.ProgFill, null, new Point(barX + fillW, barY + 1.5), 3.5, 3.5);
        DrawTextRight(dc, preview ? "1:00" : "3:48", UiRegular, 8.5, p.Sub, 278.0, 43.0, ppd);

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

    // ==================== 纯净手写问候 (248 × 48) ====================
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

    private static readonly Geometry NoticePill = Squircle.Build(new Rect(0, 0, 166, 34), 17);
    private static readonly Geometry DockHandle = Squircle.Build(new Rect(0, 0, 56, 4), 2);
    private static readonly Typeface IconFace = MakeTypeface("Segoe Fluent Icons, Segoe MDL2 Assets", FontWeights.Normal);
    private static readonly Brush Paper = FreezeBrush(new SolidColorBrush(Color.FromRgb(250, 249, 245)));
    private static readonly Brush Ink = FreezeBrush(new SolidColorBrush(Color.FromRgb(28, 28, 26)));
    private static readonly Brush WarmGray = FreezeBrush(new SolidColorBrush(Color.FromRgb(94, 93, 89)));
    private static readonly Brush Rule = FreezeBrush(new SolidColorBrush(Color.FromRgb(228, 225, 213)));
    private static readonly Pen PaperBorder = FreezePen(new Pen(Rule, 1));
    private LinearGradientBrush? _effortBrush;
    private TranslateTransform? _effortShift;
    private bool _effortLight;

    private void RenderPlayerTiming(DrawingContext dc, double ppd)
    {
        DrawSettingsSurface(dc);
        var speakers = _isZh ? "扬声器" : "Speakers";
        var track = _isZh ? "当前曲目" : "This track";
        var player = _isZh ? "播放器" : "Player";
        DrawRow(0, speakers, "0 ms");
        if (_isAfter) DrawRow(1, player, "+180 ms", "Apple Music");
        DrawRow(_isAfter ? 2 : 1, track, "0 ms");

        void DrawRow(int index, string label, string value, string? app = null)
        {
            var cy = (_isAfter ? 17 : 26) + index * (_isAfter ? 26 : 34);
            DrawTextLeft(dc, label, UiMedium, 11.5, Ink, 14, cy - 8, 84, ppd);
            if (app is null)
            {
                dc.DrawRoundedRectangle(Rule, null, new Rect(99, cy - 1.5, 108, 3), 1.5, 1.5);
                dc.DrawEllipse(Ink, null, new Point(153, cy), 4.5, 4.5);
            }
            else
            {
                dc.DrawRoundedRectangle(WhiteBrush, PaperBorder, new Rect(99, cy - 10, 108, 20), 6, 6);
                DrawTextLeft(dc, app, UiMedium, 10.5, Ink, 108, cy - 7.5, 82, ppd);
                DrawTextCentered(dc, "\uE70D", IconFace, 9, WarmGray, new Rect(184, cy - 9, 19, 18), ppd);
            }
            DrawTextCentered(dc, value, MonoSemiBold, 11, app is null ? WarmGray : Ink, new Rect(214, cy - 10, 66, 20), ppd);
        }
    }

    private static void DrawSettingsSurface(DrawingContext dc)
        => dc.DrawRoundedRectangle(Paper, PaperBorder, new Rect(0.5, 0.5, 291, 85), 14, 14);

    private void RenderEdgeHide(DrawingContext dc, IslandPalette p, double ppd)
    {
        // Provide the same physical screen edge in both columns, including in light mode.
        dc.DrawRoundedRectangle(Rule, null, new Rect(0, 5, 292, 1.5), 0.75, 0.75);
        if (_isAfter)
            DrawTranslatedIsland(dc, 118, 6.5, DockHandle, p);
        else
            DrawClockPill(dc, 57, 12.5, 178, 46, Pill178x46, "18:55", "22°", 16.5, 13, p, ppd);
    }

    private void RenderNotice(DrawingContext dc, IslandPalette p, double ppd, bool agent)
    {
        DrawClockPill(dc, _isAfter ? 0 : 87, 12, 118, 34, Pill118x34, "18:55", "22°", 13.5, 11.5, p, ppd);
        if (!_isAfter) return;
        DrawTranslatedIsland(dc, 126, 12, NoticePill, p);
        var accent = agent ? p.AccentGreen : p.AccentBlue;
        var label = agent
            ? (_isZh ? "Codex · 任务完成" : "Codex · Task complete")
            : (_isZh ? "已连接 · 键盘" : "Connected · Keyboard");
        var text = CreateText(label, UiSemiBold, 11.3, accent, ppd);
        var x = 209 - (text.Width + 19) / 2;
        DrawTextCentered(dc, agent ? "\uE73E" : "\uE702", IconFace, 13, accent, new Rect(x, 12, 14, 34), ppd);
        dc.DrawText(text, new Point(x + 19, 29 - text.Height / 2));
    }

    private void RenderModelTier(DrawingContext dc, IslandPalette p, double ppd, double t)
    {
        DrawIslandBody(dc, Pill292x46, p);
        var brush = p.Title;
        if (_isAfter)
        {
            if (_effortBrush is null || _effortLight != p.IsLight)
            {
                _effortLight = p.IsLight;
                var palette = ModelTierPalette.Get(ModelTierKind.GptUltra, p.IsLight)!;
                (_effortBrush, _effortShift) = ModelTierPalette.CreateFlowingTextBrush(palette.TextEffortStops, angleTiltY: 0);
            }
            _effortShift!.X = _reducedMotion ? -0.38 : -(t % ModelTierFxClock.PeriodSeconds) / ModelTierFxClock.PeriodSeconds;
            brush = _effortBrush;
        }
        dc.DrawEllipse(p.AccentGreen, null, new Point(21, 23), 3.5, 3.5);
        DrawTextLeft(dc, "Codex", UiSemiBold, 13, p.Title, 34, 14, 66, ppd);
        DrawTextRight(dc, "GPT-6.3 Astra ·", UiMedium, 12.5, p.Sub, 229, 14, ppd);
        DrawTextCentered(dc, "Ultra", UiBold, 13.5, brush, new Rect(230, 0, 48, 46), ppd);
    }

    private void RenderDiagnostics(DrawingContext dc, double ppd)
    {
        DrawSettingsSurface(dc);
        if (_isAfter)
        {
            DrawRow(22, _isZh ? "诊断日志" : "Diagnostics", _isZh ? "导出诊断信息" : "Export diagnostics", true);
            dc.DrawRectangle(Rule, null, new Rect(14, 42.5, 264, 1));
        }
        DrawRow(_isAfter ? 64 : 43, _isZh ? "本地数据与配置" : "Local Data & Config", _isZh ? "保存备份" : "Save backup", false);

        void DrawRow(double cy, string title, string label, bool primary)
        {
            DrawTextLeft(dc, title, UiSemiBold, 11.5, Ink, 14, cy - 8, 139, ppd);
            var box = new Rect(154, cy - 12, 124, 24);
            dc.DrawRoundedRectangle(primary ? Ink : WhiteBrush, primary ? null : PaperBorder, box, 12, 12);
            DrawTextCentered(dc, label, UiMedium, 10.6, primary ? Paper : Ink, box, ppd);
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
                ShadowOuter: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00))),
                ShadowInner: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x16, 0x00, 0x00, 0x00))),
                Title: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF))),
                Sub: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x8F, 0xFF, 0xFF, 0xFF))),
                BadgeRimPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))), 0.75)),
                Divider: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))),
                AccentBlue: blue,
                AccentGreen: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59))),
                ProgTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF))),
                ProgFill: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))),
                TransBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))),
                StrokeInkPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF))), 2.0)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                }),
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
            ShadowOuter: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x14, 0x20, 0x1C, 0x14))),
            ShadowInner: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0F, 0x20, 0x1C, 0x14))),
            Title: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xF7, 0x1D, 0x1D, 0x1F))),
            Sub: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x94, 0x1D, 0x1D, 0x1F))),
            BadgeRimPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00))), 0.75)),
            Divider: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x17, 0x00, 0x00, 0x00))),
            AccentBlue: lBlue,
            AccentGreen: FreezeBrush(new SolidColorBrush(Color.FromRgb(0x24, 0x8A, 0x3D))),
            ProgTrack: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x29, 0x00, 0x00, 0x00))),
            ProgFill: FreezeBrush(new SolidColorBrush(Color.FromArgb(0xEB, 0x1D, 0x1D, 0x1F))),
            TransBg: FreezeBrush(new SolidColorBrush(Color.FromArgb(0x0F, 0x00, 0x00, 0x00))),
            StrokeInkPen: FreezePen(new Pen(FreezeBrush(new SolidColorBrush(Color.FromArgb(0xEB, 0x1D, 0x1D, 0x1F))), 2.0)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            }),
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
