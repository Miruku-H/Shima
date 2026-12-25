using System;
using Shima.Contracts;
using Shima.Core;

namespace Shima.Providers;

/// <summary>
/// 间奏彩窗（Rose Window）识别与进度稳定器：
/// 1. 边界滞回防抖：进入间奏后对 &lt; 1.5s 的 SMTC 反向/正向抖动锁定当前间奏 Cue，杜绝在彩窗与旧歌词之间反复横跳与重抽窗型；
/// 2. 预展开锁存：进入 280ms 预展开窗口后锁存 OpeningAfterInterlude，防止退场光棱动画被回跳样本打断重播；
/// 3. 退场防回弹：自然跨过间奏结束点进入下一句歌词后 2.5s 内，屏蔽 &lt; 1.5s 的回跳抖动，防止瞬间弹回已结束的彩窗；
/// 4. 真实跳转直通：主动 seek、暂停态拖拽、偏移量调整、切歌或 &gt;= 1.5s 真实进度跳转立即解锁并精准对齐。
/// </summary>
internal sealed class RoseInterludeStabilizer
{
    /// <summary>视为用户真实跳转（而非 SMTC 抖动）的最小偏移阈值（毫秒）。</summary>
    internal const double SeekUnlockThresholdMs = 1500.0;

    /// <summary>自然退出间奏后屏蔽小幅回跳重入的保护窗口（毫秒）。</summary>
    internal const long ExitReentryGuardMs = 2500L;

    /// <summary>间奏内单调吸收小幅 SMTC 抖动的阻尼系数。</summary>
    internal const double JitterBlendFactor = 0.25;

    /// <summary>单次 tick 允许向前的最大阻尼追赶步长（毫秒），防止 +600~+800ms 正向尖峰瞬间前跳。</summary>
    internal const double MaxForwardNudgePerTickMs = 120.0;

    /// <summary>单次 tick 外推上限（毫秒），防止线程短暂阻塞导致预测过冲。</summary>
    internal const long MaxPredictStepMs = 450L;

    private readonly object _gate = new();
    private LyricLine[]? _lastLines;
    private LyricCue? _lockedCue;
    private TimeSpan _anchorPos;
    private long _anchorTickMs;
    private TimeSpan _highWaterPos;
    private bool _preOpenLatched;
    private LyricCue? _exitedCue;
    private long _exitedTickMs;
    private bool _wasPlaying;
    private int _lastOffsetMs;
    private bool _hasOffsetBaseline;

    internal void Reset()
    {
        lock (_gate)
        {
            ResetLocked();
        }
    }

    private void ResetLocked()
    {
        _lastLines = null;
        _lockedCue = null;
        _anchorPos = TimeSpan.Zero;
        _anchorTickMs = 0;
        _highWaterPos = TimeSpan.Zero;
        _preOpenLatched = false;
        _exitedCue = null;
        _exitedTickMs = 0;
        _wasPlaying = false;
    }

    private static bool IsPreOpen(LyricCue cue, TimeSpan pos)
        => cue.End is { } end
            && end - pos <= TimeSpan.FromMilliseconds(IslandActivity.RosePreOpenLeadMs);

    private static double NormalizeRate(double rate)
        => double.IsFinite(rate) && rate > 0.0 ? Math.Clamp(rate, 0.25, 4.0) : 1.0;

    internal (LyricLine? Line, LyricCue? Cue, TimeSpan Position) Resolve(
        LyricLine[] lines,
        TimeSpan rawQueryPos,
        bool isPlaying,
        double playbackRate,
        long nowTickMs,
        int effectiveOffsetMs,
        bool explicitSeek)
    {
        var rate = NormalizeRate(playbackRate);

        lock (_gate)
        {
            var linesChanged = !ReferenceEquals(_lastLines, lines);
            var offsetChanged = _hasOffsetBaseline && effectiveOffsetMs != _lastOffsetMs;
            _lastOffsetMs = effectiveOffsetMs;
            _hasOffsetBaseline = true;

            if (linesChanged || offsetChanged || explicitSeek)
            {
                ResetLocked();
                _lastLines = lines;
                var direct = Lyrics.ResolveDisplay(lines, rawQueryPos);
                if (direct.Cue is { End: not null } roseCue)
                {
                    LockCueLocked(roseCue, rawQueryPos, nowTickMs);
                }
                _wasPlaying = isPlaying;
                return (direct.Line, direct.Cue, rawQueryPos);
            }

            if (!isPlaying)
            {
                return ResolvePausedLocked(lines, rawQueryPos, nowTickMs);
            }

            if (_lockedCue is { End: { } lockedEnd } locked)
            {
                return ResolveLockedPlayingLocked(lines, locked, lockedEnd, rawQueryPos, rate, nowTickMs);
            }

            return ResolveUnlockedPlayingLocked(lines, rawQueryPos, nowTickMs);
        }
    }

    private void LockCueLocked(LyricCue cue, TimeSpan pos, long nowTickMs)
    {
        var clamped = pos < cue.Start ? cue.Start : pos;
        if (cue.End is { } end && clamped > end) clamped = end;
        _lockedCue = cue;
        _anchorPos = clamped;
        _anchorTickMs = nowTickMs;
        _highWaterPos = clamped;
        _preOpenLatched = IsPreOpen(cue, clamped);
        _exitedCue = null;
        _exitedTickMs = 0;
    }

    private (LyricLine? Line, LyricCue? Cue, TimeSpan Position) ResolvePausedLocked(
        LyricLine[] lines,
        TimeSpan rawQueryPos,
        long nowTickMs)
    {
        if (_lockedCue is { End: { } lockedEnd } locked)
        {
            if (_wasPlaying)
            {
                // 播放 -> 暂停瞬间：若 SMTC 暂未追上最新外推位置（差值 < 1.5s），冻结在已展示位置避免回弹
                var diffMs = Math.Abs((rawQueryPos - _anchorPos).TotalMilliseconds);
                var frozen = diffMs < SeekUnlockThresholdMs ? _anchorPos : rawQueryPos;
                _wasPlaying = false;
                _anchorTickMs = nowTickMs;
                if (frozen >= locked.Start && frozen < lockedEnd)
                {
                    _anchorPos = frozen;
                    _highWaterPos = frozen;
                    _preOpenLatched = IsPreOpen(locked, frozen);
                    return (null, locked, frozen);
                }
                // 暂停瞬间刚好跨越边界（例如真实跳转后立刻暂停）
                _lockedCue = null;
                _preOpenLatched = false;
            }
            else
            {
                // 已处于暂停态：支持用户拖拽进度条实时预览彩窗帧或跳出间奏
                var pausedDisplay = Lyrics.ResolveDisplay(lines, rawQueryPos);
                if (pausedDisplay.Cue is { End: not null } pausedRose)
                {
                    LockCueLocked(pausedRose, rawQueryPos, nowTickMs);
                    return (null, pausedRose, rawQueryPos);
                }
                _lockedCue = null;
                _preOpenLatched = false;
                _exitedCue = null;
                _anchorTickMs = nowTickMs;
                return (pausedDisplay.Line, pausedDisplay.Cue, rawQueryPos);
            }
        }

        _wasPlaying = false;
        _anchorTickMs = nowTickMs;
        var display = Lyrics.ResolveDisplay(lines, rawQueryPos);
        if (display.Cue is { End: not null } roseCue)
        {
            LockCueLocked(roseCue, rawQueryPos, nowTickMs);
        }
        else
        {
            _exitedCue = null;
        }
        return (display.Line, display.Cue, rawQueryPos);
    }

    private (LyricLine? Line, LyricCue? Cue, TimeSpan Position) ResolveLockedPlayingLocked(
        LyricLine[] lines,
        LyricCue locked,
        TimeSpan lockedEnd,
        TimeSpan rawQueryPos,
        double rate,
        long nowTickMs)
    {
        if (!_wasPlaying)
        {
            // 暂停 -> 恢复瞬间：先校验是否发生 >= 1.5s 跳转，未跳转则从冻结位置平滑续跑，绝不补跳暂停时长
            _wasPlaying = true;
            _anchorTickMs = nowTickMs;
            var resumeDriftMs = (rawQueryPos - _anchorPos).TotalMilliseconds;
            if (Math.Abs(resumeDriftMs) < SeekUnlockThresholdMs)
            {
                return (null, locked, _anchorPos);
            }

            return UnlockAndReevaluateLocked(lines, rawQueryPos, nowTickMs);
        }

        var dtMs = nowTickMs >= _anchorTickMs ? Math.Min(nowTickMs - _anchorTickMs, MaxPredictStepMs) : 0L;
        var predicted = _anchorPos + TimeSpan.FromMilliseconds(dtMs * rate);
        var driftMs = (rawQueryPos - predicted).TotalMilliseconds;

        // 真实进度跳转（>= 1.5s 前跳或回拖）：立即解锁并精准重同步
        if (Math.Abs(driftMs) >= SeekUnlockThresholdMs)
        {
            return UnlockAndReevaluateLocked(lines, rawQueryPos, nowTickMs);
        }

        // 常规播放与 SMTC 抖动（< 1.5s）：单调阻尼收敛，既吸收正向尖峰又绝不倒走回退
        var stepMs = driftMs * JitterBlendFactor;
        if (stepMs > MaxForwardNudgePerTickMs) stepMs = MaxForwardNudgePerTickMs;
        var blended = predicted + TimeSpan.FromMilliseconds(stepMs);
        if (blended < _highWaterPos) blended = _highWaterPos;
        if (blended < locked.Start) blended = locked.Start;

        if (_preOpenLatched)
        {
            var preOpenFloor = lockedEnd - TimeSpan.FromMilliseconds(IslandActivity.RosePreOpenLeadMs);
            if (blended < preOpenFloor) blended = preOpenFloor;
        }

        _anchorPos = blended;
        _anchorTickMs = nowTickMs;
        if (blended > _highWaterPos) _highWaterPos = blended;

        if (blended >= lockedEnd)
        {
            // 自然播完本段间奏，登记防回弹保护并切入下一句歌词
            _exitedCue = locked;
            _exitedTickMs = nowTickMs;
            _lockedCue = null;
            _preOpenLatched = false;

            var after = Lyrics.ResolveDisplay(lines, blended);
            if (after.Cue is { End: not null } nextRose && nextRose != locked)
            {
                LockCueLocked(nextRose, blended, nowTickMs);
            }
            return (after.Line, after.Cue, blended);
        }

        if (IsPreOpen(locked, blended))
            _preOpenLatched = true;

        return (null, locked, blended);
    }

    private (LyricLine? Line, LyricCue? Cue, TimeSpan Position) ResolveUnlockedPlayingLocked(
        LyricLine[] lines,
        TimeSpan rawQueryPos,
        long nowTickMs)
    {
        _wasPlaying = true;
        var display = Lyrics.ResolveDisplay(lines, rawQueryPos);

        if (_exitedCue is { End: { } exitedEnd } exited)
        {
            if (nowTickMs < _exitedTickMs || nowTickMs - _exitedTickMs > ExitReentryGuardMs)
            {
                _exitedCue = null;
                _exitedTickMs = 0;
            }
            else if (display.Cue == exited)
            {
                var backIntoExitedMs = (exitedEnd - rawQueryPos).TotalMilliseconds;
                if (backIntoExitedMs < SeekUnlockThresholdMs)
                {
                    // 刚自然退出彩窗后收到 < 1.5s 的 SMTC 回跳抖动：保持在退场后的歌词上，绝不弹回旧彩窗
                    var clampedAfter = Lyrics.ResolveDisplay(lines, exitedEnd);
                    return (clampedAfter.Line, clampedAfter.Cue, exitedEnd);
                }

                // 用户真实回拖 >= 1.5s 回到间奏内：允许重新进入
                _exitedCue = null;
                _exitedTickMs = 0;
            }
        }

        if (display.Cue is { End: not null } enteringRose)
        {
            LockCueLocked(enteringRose, rawQueryPos, nowTickMs);
        }

        return (display.Line, display.Cue, rawQueryPos);
    }

    private (LyricLine? Line, LyricCue? Cue, TimeSpan Position) UnlockAndReevaluateLocked(
        LyricLine[] lines,
        TimeSpan rawQueryPos,
        long nowTickMs)
    {
        _lockedCue = null;
        _preOpenLatched = false;
        _exitedCue = null;
        _exitedTickMs = 0;

        var direct = Lyrics.ResolveDisplay(lines, rawQueryPos);
        if (direct.Cue is { End: not null } newRose)
        {
            LockCueLocked(newRose, rawQueryPos, nowTickMs);
        }
        return (direct.Line, direct.Cue, rawQueryPos);
    }
}
