namespace Shima.Core;

internal enum StartupLaunchProfile
{
    Manual,
    BootAutoStart,
    Recovered,
}

internal enum StartupPhase
{
    Idle,
    BootQuietWait,
    SilentWarmup,
    EntranceAnimating,
    DeferredMounting,
    Ready,
}

/// <summary>
/// 启动三阶段时序预算：
/// Phase 0（开机静默避峰 + 不可见 JIT/MIL 预热与流畅帧率门禁）→
/// Phase 1（100% 独占 UI 线程的丝滑展开入场，零后台争抢）→
/// Phase 2（入场落定后错峰轻载挂载托盘、服务与插件，完成后解锁交互）。
/// </summary>
internal readonly record struct StartupTimingBudget(
    int BootQuietDelayMs,
    int WarmupMaxMs,
    int RequiredSmoothFrames,
    double SmoothFrameThresholdSeconds,
    int EntranceSettleTimeoutMs,
    int DeferredWaveGapMs,
    int CodexCompanionDelayMs)
{
    internal const double DefaultSmoothFrameThresholdSeconds = 0.022;
    internal const double MinValidFrameIntervalSeconds = 0.002;
    internal const int ContentRenderedFallbackMs = 220;
    internal const int WelcomeBannerSafetyTimeoutMs = 15_000;
    internal const int ShortBannerSafetyTimeoutMs = 6_000;
    internal const int MorphYieldMaxWaitMs = 450;

    internal static readonly StartupTimingBudget Manual = new(
        BootQuietDelayMs: 0,
        WarmupMaxMs: 900,
        RequiredSmoothFrames: 5,
        SmoothFrameThresholdSeconds: DefaultSmoothFrameThresholdSeconds,
        EntranceSettleTimeoutMs: 1_400,
        DeferredWaveGapMs: 160,
        CodexCompanionDelayMs: 500);

    internal static readonly StartupTimingBudget BootAutoStart = new(
        BootQuietDelayMs: 3_500,
        WarmupMaxMs: 3_500,
        RequiredSmoothFrames: 6,
        SmoothFrameThresholdSeconds: DefaultSmoothFrameThresholdSeconds,
        EntranceSettleTimeoutMs: 1_500,
        DeferredWaveGapMs: 220,
        CodexCompanionDelayMs: 700);

    internal static readonly StartupTimingBudget Recovered = new(
        BootQuietDelayMs: 0,
        WarmupMaxMs: 350,
        RequiredSmoothFrames: 3,
        SmoothFrameThresholdSeconds: DefaultSmoothFrameThresholdSeconds,
        EntranceSettleTimeoutMs: 900,
        DeferredWaveGapMs: 100,
        CodexCompanionDelayMs: 350);

    internal static StartupLaunchProfile ResolveProfile(bool isAutoStart, bool isRecovered)
    {
        if (isRecovered) return StartupLaunchProfile.Recovered;
        return isAutoStart ? StartupLaunchProfile.BootAutoStart : StartupLaunchProfile.Manual;
    }

    internal static StartupTimingBudget For(StartupLaunchProfile profile) => profile switch
    {
        StartupLaunchProfile.BootAutoStart => BootAutoStart,
        StartupLaunchProfile.Recovered => Recovered,
        _ => Manual,
    };

    internal static int ResolveEffectiveBootQuietDelayMs(
        StartupLaunchProfile profile,
        bool hasAutomationOrPreviewOverride)
    {
        if (hasAutomationOrPreviewOverride || profile != StartupLaunchProfile.BootAutoStart)
            return 0;
        return BootAutoStart.BootQuietDelayMs;
    }
}

/// <summary>
/// 不可见预热期的流畅帧节奏门禁（纯逻辑，零 UI/Win32 依赖）：
/// 仅在连续观测到 <see cref="RequiredSmoothFrames"/> 帧间隔均位于
/// [<see cref="StartupTimingBudget.MinValidFrameIntervalSeconds"/>, <see cref="SmoothFrameThresholdSeconds"/>] 内、
/// 或达到 <see cref="MaxWaitMs"/> 保底超时后才放行可见展开动画。
/// 挂接后的 0ms 立即回调不计入连续帧；一旦出现卡顿帧（> 阈值）立即重置计数，避开开机风暴与冷启 JIT/GC 抖动。
/// </summary>
internal sealed class SmoothCadenceGate
{
    private readonly int _requiredSmoothFrames;
    private readonly double _smoothThresholdSeconds;
    private readonly double _maxWaitMs;

    public SmoothCadenceGate(int requiredSmoothFrames, double smoothThresholdSeconds, int maxWaitMs)
    {
        _requiredSmoothFrames = Math.Max(1, requiredSmoothFrames);
        _smoothThresholdSeconds = double.IsFinite(smoothThresholdSeconds) && smoothThresholdSeconds > StartupTimingBudget.MinValidFrameIntervalSeconds
            ? smoothThresholdSeconds
            : StartupTimingBudget.DefaultSmoothFrameThresholdSeconds;
        _maxWaitMs = Math.Max(0, maxWaitMs);
        if (_maxWaitMs == 0)
            IsOpen = true;
    }

    public int RequiredSmoothFrames => _requiredSmoothFrames;
    public double SmoothFrameThresholdSeconds => _smoothThresholdSeconds;
    public double MaxWaitMs => _maxWaitMs;
    public int ConsecutiveSmoothFrames { get; private set; }
    public int TotalValidFrames { get; private set; }
    public int HitchCount { get; private set; }
    public bool TimedOut { get; private set; }
    public bool IsOpen { get; private set; }

    public bool RecordFrame(double dtSeconds, double elapsedMs)
    {
        if (IsOpen) return true;

        if (double.IsFinite(dtSeconds) && dtSeconds >= StartupTimingBudget.MinValidFrameIntervalSeconds)
        {
            TotalValidFrames++;
            if (dtSeconds <= _smoothThresholdSeconds)
            {
                ConsecutiveSmoothFrames++;
                if (ConsecutiveSmoothFrames >= _requiredSmoothFrames)
                {
                    IsOpen = true;
                    return true;
                }
            }
            else
            {
                HitchCount++;
                ConsecutiveSmoothFrames = 0;
            }
        }

        if (double.IsFinite(elapsedMs) && elapsedMs >= _maxWaitMs)
        {
            TimedOut = true;
            IsOpen = true;
            return true;
        }

        return false;
    }

    public void ForceOpen(bool timedOut = false)
    {
        if (IsOpen) return;
        TimedOut = timedOut;
        IsOpen = true;
    }
}
