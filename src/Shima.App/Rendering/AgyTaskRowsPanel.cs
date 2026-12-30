using System;
using System.Windows;
using System.Windows.Controls;

namespace Shima.Rendering;

/// <summary>
/// 轻量任务浮层行容器：所有子行统一按全宽独立排布于 (0, 0)，实际纵坐标、入场/退场缩放与透明度
/// 均由各行自身的 GPU 合成 <see cref="UIElement.RenderTransform"/> 与 <see cref="UIElement.Opacity"/> 驱动，
/// 彻底消除上下换位（FLIP）与行增减时的布局抖动与圆角裁剪重建；
/// 同时通过 <see cref="AnimatedHeight"/> 平滑驱动外框高度弹簧，并通过 <see cref="IsExitingProperty"/>
/// 让退场中的行在不撑大目标宽高的前提下继续平滑淡出。
/// </summary>
public sealed class AgyTaskRowsPanel : Panel
{
    public const double FirstRowTopMargin = 1.0;
    public const double RowGap = 4.0;
    public const double DefaultRowHeight = 25.0;

    public static readonly DependencyProperty IsExitingProperty = DependencyProperty.RegisterAttached(
        "IsExiting",
        typeof(bool),
        typeof(AgyTaskRowsPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetIsExiting(DependencyObject element) => (bool)element.GetValue(IsExitingProperty);

    public static void SetIsExiting(DependencyObject element, bool value) => element.SetValue(IsExitingProperty, value);

    private double _animatedHeight = double.NaN;

    /// <summary>
    /// 动画期间覆盖容器期望高度；设为 <see cref="double.NaN"/> 恢复为按活跃子行自然累加高度。
    /// </summary>
    public double AnimatedHeight
    {
        get => _animatedHeight;
        set
        {
            var normalized = double.IsFinite(value) ? Math.Max(0.0, value) : double.NaN;
            if (double.IsNaN(_animatedHeight) && double.IsNaN(normalized)) return;
            if (!double.IsNaN(_animatedHeight) && !double.IsNaN(normalized)
                && Math.Abs(_animatedHeight - normalized) <= 0.05)
            {
                return;
            }
            _animatedHeight = normalized;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var childConstraint = new Size(availableSize.Width, double.PositiveInfinity);
        var maxActiveW = 0.0;
        var maxAllW = 0.0;
        var naturalH = 0.0;
        var activeCount = 0;

        foreach (UIElement? child in InternalChildren)
        {
            if (child is null) continue;
            child.Measure(childConstraint);
            var w = child.DesiredSize.Width;
            var h = Math.Max(DefaultRowHeight, child.DesiredSize.Height);
            if (w > maxAllW) maxAllW = w;
            if (!GetIsExiting(child))
            {
                if (w > maxActiveW) maxActiveW = w;
                naturalH += activeCount == 0 ? FirstRowTopMargin + h : RowGap + h;
                activeCount++;
            }
        }

        var desiredW = activeCount > 0 ? maxActiveW : maxAllW;
        if (!double.IsInfinity(availableSize.Width))
            desiredW = Math.Min(availableSize.Width, desiredW);

        var desiredH = double.IsFinite(_animatedHeight)
            ? Math.Max(0.0, _animatedHeight)
            : naturalH;

        return new Size(desiredW, desiredH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement? child in InternalChildren)
        {
            if (child is null) continue;
            var h = Math.Max(DefaultRowHeight, child.DesiredSize.Height);
            child.Arrange(new Rect(0.0, 0.0, finalSize.Width, h));
        }

        return finalSize;
    }
}
