namespace Shima.Core;

internal enum RightClickOutcome
{
    FirstClick,
    DoubleClick,
    SingleOnly,
    CooldownSuppressed,
}

/// <summary>
/// 纯状态机：识别灵动岛上的「右键双击」手势（零分配、零全局钩子，供岛体右键事件与离线单测共用）。
/// 规则：
/// - 短促且无明显位移的 Down → Up 为有效点击；超过 350ms 长按或拖拽返回 <see cref="RightClickOutcome.SingleOnly"/>（保留普通右键手势）；
/// - 两次有效点击的 Up 间隔落在 [15ms, clamp(systemDoubleClickMs, 250ms, 550ms)] 且位移在容差内即返回 <see cref="RightClickOutcome.DoubleClick"/>；
/// - 触发后清空历史并施加 250ms 防连击冷却，拦截三连击误触或误弹工具栏。
/// </summary>
internal sealed class MouseRightDoubleClickDetector
{
    internal const long MaxClickHoldMs = 350;
    internal const long MinDoubleClickIntervalMs = 15;
    internal const long MinDoubleClickWindowMs = 250;
    internal const long MaxDoubleClickWindowMs = 550;
    internal const long PostTriggerCooldownMs = 250;

    private bool _downActive;
    private long _downMs;
    private int _downX;
    private int _downY;

    private bool _hasFirstClick;
    private long _firstClickMs;
    private int _firstClickX;
    private int _firstClickY;

    private long _lastTriggerMs = long.MinValue;

    internal void Reset()
    {
        _downActive = false;
        _hasFirstClick = false;
    }

    internal void OnButtonDown(long nowMs, int x, int y)
    {
        _downActive = true;
        _downMs = nowMs;
        _downX = x;
        _downY = y;
    }

    internal RightClickOutcome OnButtonUp(long nowMs, int x, int y, uint systemDoubleClickMs, int maxDistX, int maxDistY)
    {
        var limitX = Math.Max(4, maxDistX);
        var limitY = Math.Max(4, maxDistY);

        if (_downActive)
        {
            _downActive = false;
            var holdMs = nowMs - _downMs;
            if (holdMs < 0
                || holdMs > MaxClickHoldMs
                || Math.Abs(x - _downX) > limitX
                || Math.Abs(y - _downY) > limitY)
            {
                _hasFirstClick = false;
                return RightClickOutcome.SingleOnly;
            }
        }

        if (_lastTriggerMs != long.MinValue)
        {
            var sinceTrigger = nowMs - _lastTriggerMs;
            if (sinceTrigger >= 0 && sinceTrigger < PostTriggerCooldownMs)
            {
                _hasFirstClick = false;
                return RightClickOutcome.CooldownSuppressed;
            }
        }

        var maxInterval = Math.Clamp((long)systemDoubleClickMs, MinDoubleClickWindowMs, MaxDoubleClickWindowMs);
        if (_hasFirstClick)
        {
            var interval = nowMs - _firstClickMs;
            if (interval >= MinDoubleClickIntervalMs
                && interval <= maxInterval
                && Math.Abs(x - _firstClickX) <= limitX
                && Math.Abs(y - _firstClickY) <= limitY)
            {
                _hasFirstClick = false;
                _lastTriggerMs = nowMs;
                return RightClickOutcome.DoubleClick;
            }
        }

        _hasFirstClick = true;
        _firstClickMs = nowMs;
        _firstClickX = x;
        _firstClickY = y;
        return RightClickOutcome.FirstClick;
    }
}
