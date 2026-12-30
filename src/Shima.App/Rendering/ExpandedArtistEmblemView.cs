using System;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// 展开音乐卡片右上角的艺人/曲目专属原生矢量徽章：
/// 与开场专属动效共用 100% Shima 原创程序化矢量几何与深浅双主题色板，
/// 静止零逐帧开销（0% CPU）、零内嵌第三方位图；无专属徽章的普通曲目与非音乐卡片保持 <see cref="Visibility.Collapsed"/> 不占宽。
/// </summary>
internal sealed class ExpandedArtistEmblemView : FrameworkElement
{
    internal const double EmblemSize = 28.0;
    internal const double ReservedHeaderWidth = EmblemSize + 10.0;

    private IslandWindow.ArtistIntroKind _kind;
    internal KafIntroVariant KafVariant { get; private set; }
    private double _lightAmount;
    private double _pixelsPerDip = 1.0;

    internal IslandWindow.ArtistIntroKind CurrentKindForTest => _kind;

    public ExpandedArtistEmblemView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    internal void SetState(IslandWindow.ArtistIntroKind kind, double lightAmount, double pixelsPerDip,
        KafIntroVariant variant = KafIntroVariant.Sakura)
    {
        var t = double.IsFinite(lightAmount) ? Math.Clamp(lightAmount, 0.0, 1.0) : 0.0;
        var ppd = double.IsFinite(pixelsPerDip) && pixelsPerDip > 0 ? pixelsPerDip : 1.0;
        if (kind == _kind && KafVariant == variant
            && Math.Abs(t - _lightAmount) <= 0.005
            && Math.Abs(ppd - _pixelsPerDip) <= 0.01)
        {
            return;
        }

        _kind = kind;
        KafVariant = variant;
        _lightAmount = t;
        _pixelsPerDip = ppd;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_kind == IslandWindow.ArtistIntroKind.None) return;

        var w = ActualWidth > 1.0 ? ActualWidth : EmblemSize;
        var h = ActualHeight > 1.0 ? ActualHeight : EmblemSize;
        var cx = w * 0.5;
        var cy = h * 0.5;

        switch (_kind)
        {
            case IslandWindow.ArtistIntroKind.Kaf:
                if (KafVariant == KafIntroVariant.Butterfly)
                    KafButterfly.DrawBadge(dc, cx, cy, _lightAmount);
                else
                    ArtistMarks.DrawKaf(dc, cx, cy, 2.18, _lightAmount, KafIntroView.EvaluateFrame(2.18), badge: true);
                break;
            case IslandWindow.ArtistIntroKind.Miku:
                ArtistMarks.DrawMiku(dc, cx, cy, _lightAmount, MikuIntroView.EvaluateFrame(2), badge: true);
                break;
            case IslandWindow.ArtistIntroKind.AlanWalker:
                AlanWalkerIntroView.DrawStaticEmblem(dc, cx, cy, badgeScale: 0.51, _lightAmount);
                break;
            case IslandWindow.ArtistIntroKind.Rrharil:
                RrharilAssets.DrawPrismEmblem(
                    dc,
                    cx,
                    cy,
                    scale: 0.52,
                    lightAmount: _lightSurfaceClamp(_lightAmount),
                    breathePhase: 0.0,
                    includeOuterRing: true,
                    drawBadgeDisc: true);
                break;
        }
    }

    private static double _lightSurfaceClamp(double value)
        => double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
}
