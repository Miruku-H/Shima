using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shima.Core;
using Shima.Rendering;

namespace Shima;

/// <summary>
/// Running tasks 浮层内部 120fps 流体动效引擎：
/// - 上下换位（FLIP）：保留原行实例与 <see cref="ModelTierFxLayer"/> 粒子池零重随，通过 GPU <see cref="TranslateTransform"/> 弹簧丝滑互换并按升降分层 <c>Panel.ZIndex</c>；
/// - 行增加 / 减少：入场渐显微缩滑入、退场原地/随底缘淡出退避，退场中途同 Key 回归无缝复活逆转；
/// - 浮层容器尺寸：外框高/宽与水平锚点同步临界阻尼弹簧平滑形变，展开前先足额撑高窗口零裁切，收敛后延迟回收窗高；
/// - 细节微交互：上下文液柱平滑涨落、阶段徽章（Thinking/Tool/Generating）与 Hover/Pinned 徽章微弹、超 6 项提示平滑显现；
/// - 严格遵循 <see cref="MotionPreferences.IsReducedMotion"/> 与静止 0% CPU（全部弹簧归稳即停帧摘钩）。
/// </summary>
public partial class IslandWindow
{
    private const double AgyTaskRowEnterStartScale = 0.94;
    private const double AgyTaskRowEnterSlideTopPx = -6.0;
    private const double AgyTaskRowEnterSlideBodyPx = -5.0;
    private const double AgyTaskRowExitSlideBottomPx = -5.0;
    private const double AgyTaskBadgePulseStartScale = 0.88;
    private const double AgyTaskMoreSlidePx = -4.0;
    private const double AgyTaskTubeSmoothingRate = 9.5;
    private const double AgyTaskWidthReconcileThresholdPx = 0.75;

    private readonly List<AgyTaskRowVisual> _agyExitingTaskRows = [];
    private readonly SpringValue _agyTaskListHeight = new(0.0, 360.0, 35.0) { RestScale = 0.20 };
    private readonly SpringValue _agyTaskPopoverWidth = new(248.0, 360.0, 35.0) { RestScale = 0.20 };
    private readonly SpringValue _agyTasksPopoverPinBadgePulse = new(1.0, 460.0, 31.0) { RestScale = 0.01 };
    private readonly SpringValue _agyTasksPopoverMoreProgress = new(0.0, 360.0, 34.0) { RestScale = 0.01 };

    private bool _agyTaskListHeightInitialized;
    private bool _agyTaskPopoverWidthInitialized;
    private bool _agyTasksPopoverNeedsWidthReconcile;
    private double _agyTasksPopoverWidthFrom = 248.0;
    private double _agyTasksPopoverMoreNaturalH = 16.0;
    private double _agyTasksPopoverLastCenterInWinX = double.NaN;
    private bool _agyTasksPopoverWasListAnimating;

    /// <summary>浮层内部任意行换位、增删、尺寸弹簧、徽章微弹或上下文液柱是否正在运行 120fps 动效。</summary>
    internal bool IsAgyTaskPopoverListAnimating
    {
        get
        {
            if (_renderingSuspended || MotionPreferences.IsReducedMotion)
                return false;
            if (!_agyTasksPopoverOpen && AgyTasksPopover.Visibility != Visibility.Visible)
                return false;

            if (!_agyTaskListHeight.IsAtRest
                || !_agyTaskPopoverWidth.IsAtRest
                || !_agyTasksPopoverPinBadgePulse.IsAtRest
                || !_agyTasksPopoverMoreProgress.IsAtRest
                || _agyExitingTaskRows.Count > 0)
            {
                return true;
            }

            for (var i = 0; i < _agyTaskRows.Count; i++)
            {
                var row = _agyTaskRows[i];
                if (!row.YSpring.IsAtRest
                    || !row.PresenceSpring.IsAtRest
                    || !row.PhasePulseSpring.IsAtRest
                    || (row.HasContextTube && Math.Abs(row.ContextTubeFraction - row.TargetContextTubeFraction) > 0.002))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private bool HasExitingModelTierFxRow()
    {
        for (var i = 0; i < _agyExitingTaskRows.Count; i++)
        {
            if (_agyExitingTaskRows[i].Tier != ModelTierKind.None)
                return true;
        }
        return false;
    }

    private double GetRequiredAgyTasksPopoverHeight()
    {
        var desired = Math.Max(48.0, AgyTasksPopover.DesiredSize.Height);
        var extraShrinkHeadroom = Math.Max(0.0, _agyTaskListHeight.Current - _agyTaskListHeight.Target);
        return Math.Max(desired, Math.Max(48.0, _agyTasksPopoverCachedH + extraShrinkHeadroom));
    }

    private static double MeasureOrGetRowHeight(AgyTaskRowVisual row)
    {
        if (row.SlotHeight >= AgyTaskRowsPanel.DefaultRowHeight)
            return row.SlotHeight;

        if (row.Root.DesiredSize.Height >= AgyTaskRowsPanel.DefaultRowHeight)
        {
            row.SlotHeight = row.Root.DesiredSize.Height;
            return row.SlotHeight;
        }

        row.Root.Measure(new Size(282.0, double.PositiveInfinity));
        row.SlotHeight = Math.Max(AgyTaskRowsPanel.DefaultRowHeight, row.Root.DesiredSize.Height);
        return row.SlotHeight;
    }

    private static void ApplyAgyTaskRowMotionVisuals(AgyTaskRowVisual row)
    {
        var p = Math.Clamp(row.PresenceSpring.Current, 0.0, 1.0);
        var scale = Math.Clamp(AgyTaskRowEnterStartScale + ((1.0 - AgyTaskRowEnterStartScale) * p), 0.90, 1.0);
        var slideY = (1.0 - p) * row.EntrySlidePx;
        var renderY = row.YSpring.Current + slideY;
        var opacity = row.IsExiting
            ? Math.Clamp(p * p, 0.0, 1.0)
            : Math.Clamp(p * 1.35, 0.0, 1.0);

        if (Math.Abs(row.RowScale.ScaleX - scale) > 1e-4) row.RowScale.ScaleX = scale;
        if (Math.Abs(row.RowScale.ScaleY - scale) > 1e-4) row.RowScale.ScaleY = scale;
        if (Math.Abs(row.RowShift.Y - renderY) > 1e-4) row.RowShift.Y = renderY;
        if (Math.Abs(row.Root.Opacity - opacity) > 1e-4) row.Root.Opacity = opacity;

        var z = Panel.GetZIndex(row.Root);
        var swapBackdropOp = 0.0;
        if (!row.IsExiting && z >= 2)
        {
            var yRem = !row.YSpring.IsAtRest ? Math.Abs(row.YSpring.Target - row.YSpring.Current) : 0.0;
            var pRem = !row.PresenceSpring.IsAtRest ? (1.0 - p) : 0.0;
            swapBackdropOp = Math.Clamp(Math.Max(yRem / 8.0, pRem * 2.2), 0.0, 1.0);
        }
        if (Math.Abs(row.SwapBackdrop.Opacity - swapBackdropOp) > 1e-3)
            row.SwapBackdrop.Opacity = swapBackdropOp;

        var phaseP = Math.Clamp(row.PhasePulseSpring.Current, 0.0, 1.0);
        var phaseScale = Math.Clamp(AgyTaskBadgePulseStartScale + ((1.0 - AgyTaskBadgePulseStartScale) * phaseP), 0.85, 1.0);
        var phaseOp = Math.Clamp(0.55 + (0.45 * phaseP), 0.0, 1.0);
        if (Math.Abs(row.PhasePillScale.ScaleX - phaseScale) > 1e-4) row.PhasePillScale.ScaleX = phaseScale;
        if (Math.Abs(row.PhasePillScale.ScaleY - phaseScale) > 1e-4) row.PhasePillScale.ScaleY = phaseScale;
        if (Math.Abs(row.PhasePill.Opacity - phaseOp) > 1e-4) row.PhasePill.Opacity = phaseOp;
    }

    private void ApplyAgyTaskPinBadgeMotionVisuals()
    {
        var p = Math.Clamp(_agyTasksPopoverPinBadgePulse.Current, 0.0, 1.0);
        var scale = Math.Clamp(AgyTaskBadgePulseStartScale + ((1.0 - AgyTaskBadgePulseStartScale) * p), 0.85, 1.0);
        var opacity = Math.Clamp(0.55 + (0.45 * p), 0.0, 1.0);
        if (Math.Abs(AgyTasksPopoverPinBadgeScale.ScaleX - scale) > 1e-4) AgyTasksPopoverPinBadgeScale.ScaleX = scale;
        if (Math.Abs(AgyTasksPopoverPinBadgeScale.ScaleY - scale) > 1e-4) AgyTasksPopoverPinBadgeScale.ScaleY = scale;
        if (Math.Abs(AgyTasksPopoverPinBadge.Opacity - opacity) > 1e-4) AgyTasksPopoverPinBadge.Opacity = opacity;
    }

    private void ApplyAgyTaskMoreTextMotionVisuals()
    {
        var p = Math.Clamp(_agyTasksPopoverMoreProgress.Current, 0.0, 1.0);
        if (_agyTasksPopoverMoreProgress.Target <= 0.005 && _agyTasksPopoverMoreProgress.IsAtRest && p <= 0.005)
        {
            if (AgyTasksPopoverMoreText.Visibility != Visibility.Collapsed)
                AgyTasksPopoverMoreText.Visibility = Visibility.Collapsed;
            if (!double.IsPositiveInfinity(AgyTasksPopoverMoreText.MaxHeight))
                AgyTasksPopoverMoreText.MaxHeight = double.PositiveInfinity;
            if (Math.Abs(AgyTasksPopoverMoreText.Margin.Top - 3.0) > 1e-3)
                AgyTasksPopoverMoreText.Margin = new Thickness(0, 3, 0, 0);
            if (Math.Abs(AgyTasksPopoverMoreText.Opacity) > 1e-4) AgyTasksPopoverMoreText.Opacity = 0.0;
            if (Math.Abs(AgyTasksPopoverMoreShift.Y) > 1e-4) AgyTasksPopoverMoreShift.Y = 0.0;
            return;
        }

        if (AgyTasksPopoverMoreText.Visibility != Visibility.Visible)
            AgyTasksPopoverMoreText.Visibility = Visibility.Visible;

        if (_agyTasksPopoverMoreProgress.Target > 0.5 && _agyTasksPopoverMoreProgress.IsAtRest && p >= 0.995)
        {
            if (!double.IsPositiveInfinity(AgyTasksPopoverMoreText.MaxHeight))
                AgyTasksPopoverMoreText.MaxHeight = double.PositiveInfinity;
            if (Math.Abs(AgyTasksPopoverMoreText.Margin.Top - 3.0) > 1e-3)
                AgyTasksPopoverMoreText.Margin = new Thickness(0, 3, 0, 0);
            if (Math.Abs(AgyTasksPopoverMoreText.Opacity - 1.0) > 1e-4) AgyTasksPopoverMoreText.Opacity = 1.0;
            if (Math.Abs(AgyTasksPopoverMoreShift.Y) > 1e-4) AgyTasksPopoverMoreShift.Y = 0.0;
            return;
        }

        var naturalH = _agyTasksPopoverMoreNaturalH > 1.0 ? _agyTasksPopoverMoreNaturalH : 16.0;
        AgyTasksPopoverMoreText.MaxHeight = Math.Max(0.0, naturalH * p);
        AgyTasksPopoverMoreText.Margin = new Thickness(0, 3.0 * p, 0, 0);
        if (Math.Abs(AgyTasksPopoverMoreText.Opacity - p) > 1e-4) AgyTasksPopoverMoreText.Opacity = p;
        var shiftY = (1.0 - p) * AgyTaskMoreSlidePx;
        if (Math.Abs(AgyTasksPopoverMoreShift.Y - shiftY) > 1e-4) AgyTasksPopoverMoreShift.Y = shiftY;
    }

    private void ApplyAgyTaskPopoverHorizontalForWidth(double effectiveW)
    {
        if (!double.IsFinite(_agyTasksPopoverLastCenterInWinX)) return;
        var winW = CurrentWindowWidth;
        var clampedW = Math.Clamp(effectiveW, 248.0, 296.0);
        var targetX = Math.Clamp(_agyTasksPopoverLastCenterInWinX - (clampedW / 2.0), 8.0, Math.Max(8.0, winW - clampedW - 8.0));
        _agyTasksPopoverTargetX = targetX;
        _agyTasksPopoverAnchorX = Math.Clamp(_agyTasksPopoverLastCenterInWinX - targetX, clampedW * 0.15, clampedW * 0.85);
        ApplyAgyTasksPopoverAnimationVisuals();
    }

    private void StepAgyTaskPopoverListMotion(double dtSeconds)
    {
        if (dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            return;

        var clampedDt = Math.Min(dtSeconds, 0.05);
        _agyTasksPopoverWasListAnimating = true;

        var heightWasMoving = !_agyTaskListHeight.IsAtRest;
        if (heightWasMoving)
        {
            _agyTaskListHeight.Update(clampedDt);
            if (_agyTaskListHeight.IsAtRest)
                AgyTasksPopoverRows.AnimatedHeight = double.NaN;
            else
                AgyTasksPopoverRows.AnimatedHeight = Math.Max(0.0, _agyTaskListHeight.Current);
        }

        var widthWasMoving = !_agyTaskPopoverWidth.IsAtRest;
        if (widthWasMoving)
        {
            _agyTaskPopoverWidth.Update(clampedDt);
            if (_agyTaskPopoverWidth.IsAtRest)
            {
                if (!double.IsNaN(AgyTasksPopoverBorder.Width))
                    AgyTasksPopoverBorder.Width = double.NaN;
                ApplyAgyTaskPopoverHorizontalForWidth(_agyTasksPopoverCachedW);
            }
            else
            {
                var w = Math.Clamp(_agyTaskPopoverWidth.Current, 248.0, 296.0);
                AgyTasksPopoverBorder.Width = w;
                ApplyAgyTaskPopoverHorizontalForWidth(w);
            }
        }

        if (!_agyTasksPopoverPinBadgePulse.IsAtRest)
        {
            _agyTasksPopoverPinBadgePulse.Update(clampedDt);
            ApplyAgyTaskPinBadgeMotionVisuals();
        }

        if (!_agyTasksPopoverMoreProgress.IsAtRest)
        {
            _agyTasksPopoverMoreProgress.Update(clampedDt);
            ApplyAgyTaskMoreTextMotionVisuals();
        }

        var tubeEase = 1.0 - Math.Exp(-clampedDt * AgyTaskTubeSmoothingRate);
        for (var i = 0; i < _agyTaskRows.Count; i++)
        {
            var row = _agyTaskRows[i];
            var moved = false;
            if (!row.YSpring.IsAtRest)
            {
                row.YSpring.Update(clampedDt);
                moved = true;
            }
            if (!row.PresenceSpring.IsAtRest)
            {
                row.PresenceSpring.Update(clampedDt);
                moved = true;
            }
            if (!row.PhasePulseSpring.IsAtRest)
            {
                row.PhasePulseSpring.Update(clampedDt);
                moved = true;
            }
            if (moved)
                ApplyAgyTaskRowMotionVisuals(row);

            if (row.HasContextTube && Math.Abs(row.ContextTubeFraction - row.TargetContextTubeFraction) > 0.002)
            {
                row.ContextTubeFraction += (row.TargetContextTubeFraction - row.ContextTubeFraction) * tubeEase;
                if (Math.Abs(row.ContextTubeFraction - row.TargetContextTubeFraction) <= 0.002)
                    row.ContextTubeFraction = row.TargetContextTubeFraction;
                row.TubeFill.Height = Math.Max(
                    row.ContextTubeFraction > 0.0 ? 1.5 : 0.0,
                    AgyTaskTubeHeight * Math.Clamp(row.ContextTubeFraction, 0.0, 1.0));
            }
        }

        for (var i = _agyExitingTaskRows.Count - 1; i >= 0; i--)
        {
            var row = _agyExitingTaskRows[i];
            if (!row.YSpring.IsAtRest) row.YSpring.Update(clampedDt);
            if (!row.PresenceSpring.IsAtRest) row.PresenceSpring.Update(clampedDt);
            ApplyAgyTaskRowMotionVisuals(row);

            if (row.PresenceSpring.IsAtRest && row.PresenceSpring.Current <= 0.005)
            {
                AgyTasksPopoverRows.Children.Remove(row.Root);
                _agyExitingTaskRows.RemoveAt(i);
            }
        }

        if (_agyTasksPopoverWasListAnimating && !IsAgyTaskPopoverListAnimating)
        {
            _agyTasksPopoverWasListAnimating = false;
            OnAgyTaskPopoverListSettled();
        }
    }

    private void OnAgyTaskPopoverListSettled()
    {
        for (var i = 0; i < _agyTaskRows.Count; i++)
        {
            var row = _agyTaskRows[i];
            Panel.SetZIndex(row.Root, 1);
            row.EntrySlidePx = 0.0;
            ApplyAgyTaskRowMotionVisuals(row);
        }

        if (_agyTasksPopoverOpen)
        {
            RequestMinWindowHeight(
                AgyTasksPopoverHeightSource,
                Math.Ceiling(_agyTasksPopoverTargetY + GetRequiredAgyTasksPopoverHeight() + 12.0));
            ScheduleDeferredWindowHeightUpdate();
            RefreshOpenContextPreviewIfNeeded(_lightSurface.Current > 0.5);
        }
    }

    private void PurgeExitingAgyTaskRows()
    {
        if (_agyExitingTaskRows.Count == 0) return;
        for (var i = 0; i < _agyExitingTaskRows.Count; i++)
            AgyTasksPopoverRows.Children.Remove(_agyExitingTaskRows[i].Root);
        _agyExitingTaskRows.Clear();
    }

    private void SnapAgyTaskPopoverListMotion()
    {
        PurgeExitingAgyTaskRows();

        var y = AgyTaskRowsPanel.FirstRowTopMargin;
        for (var i = 0; i < _agyTaskRows.Count; i++)
        {
            var row = _agyTaskRows[i];
            row.RowIndex = i;
            row.IsExiting = false;
            row.EntrySlidePx = 0.0;
            AgyTaskRowsPanel.SetIsExiting(row.Root, false);
            row.Root.IsHitTestVisible = true;
            Panel.SetZIndex(row.Root, 1);

            row.YSpring.SnapTo(y);
            row.PresenceSpring.SnapTo(1.0);
            row.PhasePulseSpring.SnapTo(1.0);
            if (row.HasContextTube)
            {
                row.ContextTubeFraction = row.TargetContextTubeFraction;
                row.TubeFill.Height = Math.Max(
                    row.ContextTubeFraction > 0.0 ? 1.5 : 0.0,
                    AgyTaskTubeHeight * Math.Clamp(row.ContextTubeFraction, 0.0, 1.0));
            }
            ApplyAgyTaskRowMotionVisuals(row);
            y += MeasureOrGetRowHeight(row) + AgyTaskRowsPanel.RowGap;
        }

        var targetH = _agyTaskRows.Count == 0 ? 0.0 : y - AgyTaskRowsPanel.RowGap;
        _agyTaskListHeight.SnapTo(targetH);
        _agyTaskListHeightInitialized = _agyTaskRows.Count > 0;
        AgyTasksPopoverRows.AnimatedHeight = double.NaN;

        _agyTaskPopoverWidth.SnapTo(_agyTasksPopoverCachedW);
        if (!double.IsNaN(AgyTasksPopoverBorder.Width))
            AgyTasksPopoverBorder.Width = double.NaN;
        _agyTasksPopoverNeedsWidthReconcile = false;

        _agyTasksPopoverPinBadgePulse.SnapTo(1.0);
        ApplyAgyTaskPinBadgeMotionVisuals();

        var moreTarget = _agyTasksPopoverMoreProgress.Target > 0.5 ? 1.0 : 0.0;
        _agyTasksPopoverMoreProgress.SnapTo(moreTarget);
        ApplyAgyTaskMoreTextMotionVisuals();

        _agyTasksPopoverWasListAnimating = false;
    }

    private void ReconcileAgyTaskRows(
        IReadOnlyList<AgyRunningTaskInfo> tasks,
        int count,
        bool light,
        bool shouldAnimateList)
    {
        // 防御性按 TaskKey 去重（正常情况下皆唯一，上限 6 条）
        var uniqueTasks = new List<AgyRunningTaskInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var candidate = tasks[i];
            var dup = false;
            for (var j = 0; j < uniqueTasks.Count; j++)
            {
                if (string.Equals(uniqueTasks[j].TaskKey, candidate.TaskKey, StringComparison.Ordinal))
                {
                    dup = true;
                    break;
                }
            }
            if (!dup) uniqueTasks.Add(candidate);
        }

        var activeByKey = new Dictionary<string, (AgyTaskRowVisual Row, int OldIndex)>(_agyTaskRows.Count, StringComparer.Ordinal);
        for (var i = 0; i < _agyTaskRows.Count; i++)
            activeByKey[_agyTaskRows[i].TaskKey] = (_agyTaskRows[i], i);

        var exitingByKey = new Dictionary<string, AgyTaskRowVisual>(_agyExitingTaskRows.Count, StringComparer.Ordinal);
        for (var i = 0; i < _agyExitingTaskRows.Count; i++)
            exitingByKey[_agyExitingTaskRows[i].TaskKey] = _agyExitingTaskRows[i];

        var nextRows = new List<AgyTaskRowVisual>(uniqueTasks.Count);
        var isNewRow = new bool[uniqueTasks.Count];
        var uiFont = ResolveUiFont();
        var hasAnyProgress = false;
        var hasAnyModelFx = false;

        for (var i = 0; i < uniqueTasks.Count; i++)
        {
            var task = uniqueTasks[i];
            if (activeByKey.Remove(task.TaskKey, out var existingEntry))
            {
                var existing = existingEntry.Row;
                existing.RowIndex = i;
                existing.IsExiting = false;
                AgyTaskRowsPanel.SetIsExiting(existing.Root, false);
                existing.Root.IsHitTestVisible = true;
                Panel.SetZIndex(existing.Root, i < existingEntry.OldIndex ? 2 : 1);
                UpdateAgyTaskRowInPlace(existing, task, light, snapProgress: !shouldAnimateList, animatePhase: shouldAnimateList);
                nextRows.Add(existing);
            }
            else if (exitingByKey.Remove(task.TaskKey, out var resurrected))
            {
                _agyExitingTaskRows.Remove(resurrected);
                var currentRenderY = resurrected.RowShift.Y;
                resurrected.RowIndex = i;
                resurrected.IsExiting = false;
                resurrected.EntrySlidePx = 0.0;
                resurrected.YSpring.SnapTo(currentRenderY);
                AgyTaskRowsPanel.SetIsExiting(resurrected.Root, false);
                resurrected.Root.IsHitTestVisible = true;
                Panel.SetZIndex(resurrected.Root, 2);
                UpdateAgyTaskRowInPlace(resurrected, task, light, snapProgress: !shouldAnimateList, animatePhase: false);
                if (shouldAnimateList)
                {
                    resurrected.PresenceSpring.Configure(350.0, 32.0);
                    resurrected.PresenceSpring.SetTarget(1.0);
                }
                else
                {
                    resurrected.PresenceSpring.SnapTo(1.0);
                }
                nextRows.Add(resurrected);
            }
            else
            {
                var fresh = BuildAgyTaskRowVisual(task, i, light, uiFont);
                Panel.SetZIndex(fresh.Root, shouldAnimateList ? 2 : 1);
                AgyTasksPopoverRows.Children.Add(fresh.Root);
                nextRows.Add(fresh);
                isNewRow[i] = true;
            }

            var current = nextRows[i];
            if (current.HasProgress) hasAnyProgress = true;
            if (current.Tier != ModelTierKind.None) hasAnyModelFx = true;
        }

        // 计算目标槽位纵坐标与目标总高度
        var slotYs = new double[nextRows.Count];
        var cursorY = AgyTaskRowsPanel.FirstRowTopMargin;
        for (var i = 0; i < nextRows.Count; i++)
        {
            slotYs[i] = cursorY;
            cursorY += MeasureOrGetRowHeight(nextRows[i]) + AgyTaskRowsPanel.RowGap;
        }
        var targetListHeight = nextRows.Count == 0 ? 0.0 : cursorY - AgyTaskRowsPanel.RowGap;

        // 处置退场行（留在 activeByKey 中未复用的旧活跃行）
        if (shouldAnimateList)
        {
            foreach (var departingEntry in activeByKey.Values)
            {
                var departing = departingEntry.Row;
                departing.IsExiting = true;
                AgyTaskRowsPanel.SetIsExiting(departing.Root, true);
                departing.Root.IsHitTestVisible = false;
                Panel.SetZIndex(departing.Root, 0);

                var currentY = departing.YSpring.Current;
                var rowBottom = currentY + MeasureOrGetRowHeight(departing);
                departing.EntrySlidePx = rowBottom > targetListHeight + 0.5
                    ? AgyTaskRowExitSlideBottomPx
                    : 0.0;
                departing.YSpring.SnapTo(currentY);
                departing.PresenceSpring.Configure(440.0, 38.0);
                departing.PresenceSpring.SetTarget(0.0);
                ApplyAgyTaskRowMotionVisuals(departing);
                _agyExitingTaskRows.Add(departing);
            }
        }
        else
        {
            foreach (var departingEntry in activeByKey.Values)
                AgyTasksPopoverRows.Children.Remove(departingEntry.Row.Root);
            PurgeExitingAgyTaskRows();
        }

        // 为活跃行分配目标 Y 与入场动画
        for (var i = 0; i < nextRows.Count; i++)
        {
            var row = nextRows[i];
            var targetY = slotYs[i];
            if (shouldAnimateList)
            {
                if (isNewRow[i])
                {
                    row.YSpring.SnapTo(targetY);
                    row.EntrySlidePx = i == 0 ? AgyTaskRowEnterSlideTopPx : AgyTaskRowEnterSlideBodyPx;
                    row.PresenceSpring.Configure(350.0, 32.0);
                    row.PresenceSpring.SnapTo(0.0);
                    row.PresenceSpring.SetTarget(1.0);
                }
                else
                {
                    row.EntrySlidePx = 0.0;
                    row.YSpring.Configure(340.0, 32.5);
                    row.YSpring.SetTarget(targetY);
                }
            }
            else
            {
                row.EntrySlidePx = 0.0;
                row.YSpring.SnapTo(targetY);
                row.PresenceSpring.SnapTo(1.0);
            }
            ApplyAgyTaskRowMotionVisuals(row);
        }

        _agyTaskRows.Clear();
        _agyTaskRows.AddRange(nextRows);
        _agyHasTaskProgressFill = hasAnyProgress;
        _agyHasModelTierFxRow = hasAnyModelFx;

        if (shouldAnimateList && _agyTaskListHeightInitialized)
        {
            _agyTaskListHeight.SetTarget(targetListHeight);
            if (!_agyTaskListHeight.IsAtRest)
                AgyTasksPopoverRows.AnimatedHeight = Math.Max(0.0, _agyTaskListHeight.Current);
            else
                AgyTasksPopoverRows.AnimatedHeight = double.NaN;
        }
        else
        {
            _agyTaskListHeight.SnapTo(targetListHeight);
            _agyTaskListHeightInitialized = nextRows.Count > 0;
            AgyTasksPopoverRows.AnimatedHeight = double.NaN;
        }
    }

    // ---- STA 测试检查钩子 ----

    internal int AgyTaskExitingRowCountForTest => _agyExitingTaskRows.Count;

    internal double CurrentAgyTaskListHeightForTest => _agyTaskListHeight.Current;

    internal double TargetAgyTaskListHeightForTest => _agyTaskListHeight.Target;

    internal double CurrentAgyTaskPopoverWidthForTest =>
        !_agyTaskPopoverWidth.IsAtRest
            ? _agyTaskPopoverWidth.Current
            : (AgyTasksPopoverBorder.ActualWidth > 1.0 ? AgyTasksPopoverBorder.ActualWidth : _agyTasksPopoverCachedW);

    internal double CurrentAgyTasksPopoverPinBadgeScaleForTest => AgyTasksPopoverPinBadgeScale.ScaleX;

    internal double CurrentAgyTasksPopoverMoreOpacityForTest => AgyTasksPopoverMoreText.Opacity;

    private AgyTaskRowVisual? FindAgyTaskRowByKeyForTest(string taskKey)
    {
        for (var i = 0; i < _agyTaskRows.Count; i++)
            if (string.Equals(_agyTaskRows[i].TaskKey, taskKey, StringComparison.Ordinal))
                return _agyTaskRows[i];
        for (var i = 0; i < _agyExitingTaskRows.Count; i++)
            if (string.Equals(_agyExitingTaskRows[i].TaskKey, taskKey, StringComparison.Ordinal))
                return _agyExitingTaskRows[i];
        return null;
    }

    internal double GetAgyTaskRowRenderYForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.RowShift.Y ?? double.NaN;

    internal double GetAgyTaskRowTargetYForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.YSpring.Target ?? double.NaN;

    internal double GetAgyTaskRowOpacityForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.Root.Opacity ?? double.NaN;

    internal double GetAgyTaskRowScaleForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.RowScale.ScaleX ?? double.NaN;

    internal int GetAgyTaskRowZIndexForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey) is { } row ? Panel.GetZIndex(row.Root) : -1;

    internal double GetAgyTaskRowContextTubeHeightForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.TubeFill.Height ?? double.NaN;

    internal double GetAgyTaskRowPhaseScaleForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.PhasePillScale.ScaleX ?? double.NaN;

    internal ModelTierFxLayer? GetAgyTaskRowFxLayerByKeyForTest(string taskKey) =>
        FindAgyTaskRowByKeyForTest(taskKey)?.FxLayer;
}
