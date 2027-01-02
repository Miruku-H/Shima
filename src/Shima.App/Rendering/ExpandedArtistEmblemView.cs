using System;
using System.Windows;
using System.Windows.Media;

namespace Shima.Rendering;

/// <summary>
/// 展开音乐卡片右上角的艺人/曲目专属徽章：
/// 与专属动效共用图形与深浅双主题色板，
/// 静止零逐帧开销（0% CPU）；无专属徽章的普通曲目与非音乐卡片保持 <see cref="Visibility.Collapsed"/> 不占宽。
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
            case IslandWindow.ArtistIntroKind.TrackScene:
                RenderTrackSceneEmblem(dc, cx, cy);
                break;
        }
    }

    private void RenderTrackSceneEmblem(DrawingContext dc, double cx, double cy)
    {
        var clip = new EllipseGeometry(new Point(cx, cy), 13.0, 13.0);
        clip.Freeze();
        dc.PushClip(clip);
        dc.DrawEllipse(FrozenBrush(Color.FromRgb(0x3E, 0x3D, 0x36)), null, new Point(cx, cy), 13.0, 13.0);
        var emblem = TrackSceneAssets.GetEmblem();
        if (emblem is not null)
        {
            const double size = 24.0;
            dc.DrawImage(emblem, new Rect(cx - (size * 0.5), cy - (size * 0.5), size, size));
        }
        dc.Pop();
        var rimColor = LerpColor(Color.FromArgb(0x55, 0xFF, 0xEE, 0x99), Color.FromArgb(0x45, 0x6B, 0x5C, 0x24), _lightAmount);
        var rimPen = new Pen(FrozenBrush(rimColor), 0.9);
        rimPen.Freeze();
        dc.DrawEllipse(null, rimPen, new Point(cx, cy), 12.6, 12.6);
    }

    private static SolidColorBrush FrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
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
