using System.Windows;
using System.Windows.Media;

namespace IslandX.Rendering;

/// <summary>
/// 收起态右侧的频谱竖条。
///
/// 自绘而不是摆 6 个 Rectangle：每帧都要改高度，走布局系统的话
/// 每次都会触发一轮 Measure/Arrange —— 那正是形变期最贵的开销。
/// 这里尺寸固定，只 InvalidateVisual 重画。
/// </summary>
internal sealed class SpectrumBars : FrameworkElement
{
    private const double DefaultBarWidth = 3;
    private const double DefaultBarGap = 2;
    private const double DefaultMinBarHeight = 3;

    private float[] _values = [];
    private Brush? _brush;

    /// <summary>单根频谱条宽度（DIP）。默认 3，右侧 32×32 分离小球可用更紧凑尺寸。</summary>
    internal double BarWidth { get; set; } = DefaultBarWidth;

    /// <summary>相邻频谱条间距（DIP）。</summary>
    internal double BarGap { get; set; } = DefaultBarGap;

    /// <summary>静止时的最小圆点高度（DIP）。</summary>
    internal double MinBarHeight { get; set; } = DefaultMinBarHeight;

    /// <summary>条数由数据决定；控件宽度据此算出。</summary>
    internal static double WidthFor(int bars, double barWidth = DefaultBarWidth, double barGap = DefaultBarGap)
        => bars <= 0 ? 0 : (bars * barWidth) + ((bars - 1) * barGap);

    /// <summary>竖条的最大高度。</summary>
    internal double MaxBarHeight { get; set; } = 16;

    /// <summary>用封面主色画条，null 时回落为半透明白。</summary>
    internal void SetAccent(Color? accent)
    {
        var color = accent ?? Color.FromRgb(220, 224, 232);
        var brush = new LinearGradientBrush(
            Color.FromArgb(0xFF, color.R, color.G, color.B),
            Color.FromArgb(0xB0, color.R, color.G, color.B),
            new Point(0, 1),
            new Point(0, 0));

        brush.Freeze();
        _brush = brush;
        InvalidateVisual();
    }

    internal void SetValues(float[] values)
    {
        // 采集线程每次产出新快照数组；同一引用说明没有新数据，跳过重绘
        if (ReferenceEquals(_values, values)) return;
        _values = values ?? [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_values.Length == 0 || _brush is null) return;

        var totalWidth = WidthFor(_values.Length, BarWidth, BarGap);
        var startX = (RenderSize.Width - totalWidth) / 2;
        var centerY = RenderSize.Height / 2;
        var radius = BarWidth / 2;

        for (var i = 0; i < _values.Length; i++)
        {
            // 静止时留一排小圆点，而不是整排消失 —— 位置感比"有没有"更重要
            var v = double.IsFinite(_values[i]) ? Math.Clamp(_values[i], 0.0, 1.0) : 0.0;
            var height = Math.Max(MinBarHeight, v * MaxBarHeight);
            var x = startX + (i * (BarWidth + BarGap));

            drawingContext.DrawRoundedRectangle(
                _brush,
                null,
                new Rect(x, centerY - (height / 2), BarWidth, height),
                radius,
                radius);
        }
    }

    /// <summary>纯装饰，不参与命中测试。</summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}
