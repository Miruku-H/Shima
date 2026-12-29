using System.Windows;
using System.Windows.Media;
using Shima.Contracts;
using Shima.Core;

namespace Shima.Rendering;

internal enum RoseVariant { Vesper, Polaris, Solstice, Wisteria, Lotus, Cathedral, Kaf }

/// <summary>
/// Selection follows a media cue, not an animation's lifetime. Returning from a
/// notification or expanded view must not re-roll the same interlude.
/// </summary>
internal sealed class RoseSelection
{
    private readonly record struct Segment(string Id, string Title, string? Artist, TimeSpan Start, TimeSpan End);
    // Artist designs must never enter the independent, uniformly random draw.
    private static readonly RoseVariant[] Choices =
    [
        RoseVariant.Vesper, RoseVariant.Polaris, RoseVariant.Solstice,
        RoseVariant.Wisteria, RoseVariant.Lotus, RoseVariant.Cathedral
    ];
    private Segment? _current;
    private readonly Random _random;

    internal RoseSelection(Random random) => _random = random;
    internal RoseVariant Selected { get; private set; }
    internal bool IsArtistCorrection { get; private set; }

    internal bool Observe(IslandActivity? activity)
    {
        IsArtistCorrection = false;
        if (activity is not null && activity.ProviderId != "media") return false;
        if (activity?.Cue is not { End: { } end } cue)
        {
            _current = null;
            return false;
        }

        var key = new Segment(activity.Id, activity.Title, activity.Subtitle, cue.Start, end);
        if (_current == key) return false;
        var isKaf = IslandWindow.ResolveArtistIntroKind(key.Title, key.Artist) == IslandWindow.ArtistIntroKind.Kaf;
        if (_current is { } prev && prev.Id == key.Id && prev.Title == key.Title
            && prev.Start == key.Start && prev.End == key.End)
        {
            // Keep the last known artist during a temporary metadata gap. A late
            // artist field can override title-based routing without rerolling
            // a generic window when the artist class hasn't changed.
            if (string.IsNullOrWhiteSpace(key.Artist)) return false;
            if (string.IsNullOrWhiteSpace(prev.Artist))
            {
                if (isKaf == (Selected == RoseVariant.Kaf))
                {
                    _current = key;
                    return false;
                }
                IsArtistCorrection = true;
            }
        }
        _current = key;
        Selected = isKaf ? RoseVariant.Kaf : Choices[_random.Next(Choices.Length)];
        return true;
    }
}

/// <summary>间奏彩窗共用歌曲进度、103 DIP 外框和原有退场时钟。</summary>
internal sealed class RoseWindow : FrameworkElement
{
    internal const double Diameter = 103;
    private const double BodyProgressEpsilon = 0.0015;
    private const double AttackTauSeconds = 0.020;
    private const double DecayTauSeconds = 0.115;
    private const float SettleEpsilon = 0.002f;
    private const float RedrawEpsilon = 0.001f;

    private readonly TranslateTransform _centerTransform = new();
    private readonly float[] _bands = new float[RoseSpectrum.Count];
    private DrawingGroup? _cachedBody;
    private RoseVariant _cachedVariant;
    private double _cachedBodyProgress = double.NaN;
    private double _cachedBodyExitBoost = double.NaN;
    private bool _bodyDirty = true;
    private int _lastLitTickCount = -1;
    private bool _hasSpectrum;
    private bool _isSpectrumSmoothing;
    private double _exitSparkBoost = 1.0;

    internal double Progress { get; private set; }
    internal RoseVariant Variant { get; private set; }
    internal bool IsSpectrumSmoothing => _isSpectrumSmoothing;
    internal double ExitSparkBoostForTest => _exitSparkBoost;
    internal ReadOnlySpan<float> BandsForTest => _bands;
    internal int BodyBuildCountForTest { get; private set; }

    internal void Select(RoseVariant variant)
    {
        if (Variant == variant) return;
        Variant = variant;
        _bodyDirty = true;
        InvalidateVisual();
    }

    internal void SetProgress(double value)
    {
        var p = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        if (p == Progress || (p is > 0 and < 1 && Math.Abs(p - Progress) < .00004)) return;
        Progress = p;

        var needsBody = NeedsBodyRebuild(p);
        var litCount = RoseDialTicks.LitTickCount(p);
        var ticksChanged = litCount != _lastLitTickCount;
        if (needsBody) _bodyDirty = true;
        if (needsBody || ticksChanged)
        {
            _lastLitTickCount = litCount;
            InvalidateVisual();
        }
    }

    /// <summary>立即设定频谱快照（用于减少动画、切歌清零及确定性回归测试）。</summary>
    internal void SetSpectrum(ReadOnlySpan<float> values)
    {
        _isSpectrumSmoothing = false;
        if (values.Length != _bands.Length)
        {
            if (!_hasSpectrum) return;
            _hasSpectrum = false;
            Array.Clear(_bands);
        }
        else
        {
            var anyNonZero = false;
            var changed = !_hasSpectrum;
            for (var i = 0; i < _bands.Length; i++)
            {
                var clamped = float.IsFinite(values[i]) ? Math.Clamp(values[i], 0f, 1f) : 0f;
                if (clamped > 0f) anyNonZero = true;
                if (_bands[i] != clamped)
                {
                    _bands[i] = clamped;
                    changed = true;
                }
            }
            _hasSpectrum = anyNonZero;
            if (!changed) return;
        }
        InvalidateVisual();
    }

    /// <summary>
    /// 120fps 逐帧指数平滑追随 FFT 频谱目标（快起 tau=20ms、柔落 tau=115ms）。
    /// 当目标为空（静音/暂停/短暂断档）时平滑衰减归零，杜绝单帧断崖归零与 33Hz 阶梯卡顿；零堆分配。
    /// </summary>
    internal void StepSpectrum(ReadOnlySpan<float> target, double dtSeconds)
    {
        if (MotionPreferences.IsReducedMotion)
        {
            SetSpectrum(default);
            return;
        }

        if (dtSeconds <= 0.0 || !double.IsFinite(dtSeconds)) return;

        var hasTarget = target.Length == _bands.Length;
        if (!hasTarget && !_hasSpectrum && !_isSpectrumSmoothing) return;

        var dt = Math.Clamp(dtSeconds, 0.0, 0.05);
        var riseAlpha = (float)(1.0 - Math.Exp(-dt / AttackTauSeconds));
        var fallAlpha = (float)(1.0 - Math.Exp(-dt / DecayTauSeconds));

        var anyMoved = false;
        var anyNonZero = false;
        var anyPending = false;

        for (var i = 0; i < _bands.Length; i++)
        {
            var goal = hasTarget && float.IsFinite(target[i]) ? Math.Clamp(target[i], 0f, 1f) : 0f;
            var cur = _bands[i];
            var diff = goal - cur;
            if (MathF.Abs(diff) <= SettleEpsilon)
            {
                if (cur != goal)
                {
                    if (MathF.Abs(goal - cur) > RedrawEpsilon) anyMoved = true;
                    _bands[i] = goal;
                }
                if (_bands[i] > 0f) anyNonZero = true;
                continue;
            }

            var alpha = diff > 0f ? riseAlpha : fallAlpha;
            var updated = cur + (diff * alpha);
            if (MathF.Abs(goal - updated) <= SettleEpsilon)
            {
                updated = goal;
            }
            else
            {
                anyPending = true;
            }

            if (MathF.Abs(updated - cur) > RedrawEpsilon) anyMoved = true;
            if (updated > 0f) anyNonZero = true;
            _bands[i] = updated;
        }

        var hadSpectrum = _hasSpectrum;
        _hasSpectrum = anyNonZero;
        _isSpectrumSmoothing = anyPending;
        if (anyMoved || (hadSpectrum && !anyNonZero))
            InvalidateVisual();
    }

    internal void SetExitSparkBoost(double boost)
    {
        var clamped = Math.Clamp(boost, 1.0, 2.2);
        if (clamped == _exitSparkBoost || (clamped > 1 && Math.Abs(clamped - _exitSparkBoost) < .005)) return;
        _exitSparkBoost = clamped;
        _bodyDirty = true;
        InvalidateVisual();
    }

    private bool NeedsBodyRebuild(double progress)
    {
        if (_cachedBody is null || _bodyDirty || _cachedVariant != Variant || _cachedBodyExitBoost != _exitSparkBoost)
            return true;
        if (progress == _cachedBodyProgress)
            return false;
        if (progress is 0 or 1 || _cachedBodyProgress is 0 or 1)
            return true;
        if (new RoseTiming(progress).Completed != new RoseTiming(_cachedBodyProgress).Completed)
            return true;
        return Math.Abs(progress - _cachedBodyProgress) >= BodyProgressEpsilon;
    }

    private void EnsureBodyCache()
    {
        if (!NeedsBodyRebuild(Progress)) return;
        var group = new DrawingGroup();
        using (var dc = group.Open())
            RoseGlass.For(Variant).DrawBody(dc, Progress, _exitSparkBoost);
        group.Freeze();
        _cachedBody = group;
        _cachedVariant = Variant;
        _cachedBodyProgress = Progress;
        _cachedBodyExitBoost = _exitSparkBoost;
        _bodyDirty = false;
        BodyBuildCountForTest++;
    }

    protected override void OnRender(DrawingContext dc)
    {
        EnsureBodyCache();
        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        if (_centerTransform.X != cx) _centerTransform.X = cx;
        if (_centerTransform.Y != cy) _centerTransform.Y = cy;
        dc.PushTransform(_centerTransform);
        dc.DrawDrawing(_cachedBody);
        RoseDialTicks.DrawLitTicks(dc, Progress, _hasSpectrum ? _bands : default);
        dc.Pop();
    }
}
