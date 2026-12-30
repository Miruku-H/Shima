using System;

namespace Shima.Rendering;

/// <summary>
/// 100% original Shima procedural motion &amp; musical rhythm definitions for the 190 BPM chrono-prism choreography.
/// All light-horizon beams, clockwork dial orbits, escapement steps, and beat pulses are analytically computed
/// in real time — zero third-party chart keyframes, zero embedded bitmaps, zero extracted font outlines.
/// </summary>
internal static class RrharilChoreography
{
    internal const double TickUnitSeconds = 60.0 / (190.0 * 32.0); // 190 BPM, 32 ticks/beat
    internal const double ClockEndSeconds = 640.0 * TickUnitSeconds; // 6.315789s
    internal const double ExtendAtSeconds = ClockEndSeconds + 2.15; // 8.465789s
    internal const double ExtendDurationSeconds = 1.25;
    internal const double AccentAtSeconds = 1408.0 * TickUnitSeconds; // 13.894737s
    internal const double PhraseDurationSeconds = 10.0;
    internal const double PhiAtSeconds = 13184.0 * TickUnitSeconds; // 130.105263s (02:10.105)
    internal const double ReferenceDurationSeconds = 132.631604;

    internal const int MaxOpeningHorizonRays = 6;
    internal const string RadiantPhraseText = "老师，我的作业会发光！";

    // Original 32-beat musical pulse accent curve (strong downbeats & syncopated secondary lifts)
    internal static readonly double[] BeatPowers =
    [
        0.68, 0.38, 0.84, 0.44, 0.76, 0.40, 1.00, 0.52,
        0.82, 0.36, 0.90, 0.42, 0.74, 0.36, 1.00, 0.46,
        0.80, 0.42, 0.88, 0.58, 0.68, 0.40, 0.94, 0.48,
        0.86, 0.36, 0.96, 0.48, 0.66, 0.36, 0.82, 0.74,
    ];

    internal readonly record struct HorizonRayState(
        double X,
        double Y,
        double AngleDeg,
        double Opacity,
        bool AccentPink,
        double Thickness);

    internal readonly record struct ChronoDialState(
        bool Visible,
        double X,
        double Y,
        double Scale,
        double Opacity,
        double AnchorHandDeg,
        double SweepHandDeg);

    /// <summary>
    /// Evaluates up to 6 original full-span prismatic horizon rays during Act 1 (ticks 0..640).
    /// Zero allocations — writes directly into caller-provided stack span.
    /// </summary>
    internal static int EvaluateOpeningHorizons(double ticks, Span<HorizonRayState> rays)
    {
        if (ticks < 0.0 || ticks >= 640.0 || rays.Length < MaxOpeningHorizonRays)
            return 0;

        var count = 0;

        // Phase A (ticks 0..128): Three full-span horizontal prismatic filaments gliding smoothly upward across the pill
        if (ticks < 132.0)
        {
            var u = Math.Clamp(ticks / 128.0, 0.0, 1.0);
            var quart = u * u * u * u;
            var tailFade = 1.0 - SmoothStep(0.94, 1.0, ticks / 132.0);
            var opBase = (0.90 - (0.36 * quart)) * tailFade;

            if (opBase > 0.02)
            {
                // At tick=96 (u=0.75, quart=0.3164): Y = -10.1, -8.4, -6.8 (screen y ∈ [21.9..25.2] inside 310×64 pill)
                rays[count++] = new HorizonRayState(0.0, -32.0 * quart, 0.0, opBase, AccentPink: false, Thickness: 1.15);
                rays[count++] = new HorizonRayState(0.0, -26.5 * quart, 0.0, opBase * 0.94, AccentPink: true, Thickness: 1.35);
                rays[count++] = new HorizonRayState(0.0, -21.5 * quart, 0.0, opBase * 0.84, AccentPink: false, Thickness: 0.95);
            }
        }

        // Phase B (ticks 128..640): Twin counter-swaying geometric glass light planes framing the chrono dial
        if (ticks >= 120.0 && ticks < 640.0)
        {
            var phaseU = Math.Clamp((ticks - 128.0) / 512.0, 0.0, 1.0);
            var enter = SmoothStep(120.0, 168.0, ticks);
            var converge = SmoothStep(512.0, 640.0, ticks);
            var wave = Math.Sin(phaseU * Math.PI * 4.0);
            var offsetY = (16.5 * (1.0 - (0.72 * converge))) + (4.5 * wave * (1.0 - converge));
            var tiltDeg = (7.5 + (5.5 * Math.Cos(phaseU * Math.PI * 3.0))) * (1.0 - converge);
            var planeOp = enter * (0.36 + (0.32 * converge));

            if (planeOp > 0.02)
            {
                rays[count++] = new HorizonRayState(0.0, -offsetY, tiltDeg, planeOp, AccentPink: false, Thickness: 0.95);
                rays[count++] = new HorizonRayState(0.0, offsetY, -tiltDeg, planeOp * 0.92, AccentPink: true, Thickness: 1.25);
            }
        }

        // Phase C (ticks 512..640): Rhythmic staccato center-horizon pulse building to the 6.316s convergence star
        if (ticks >= 512.0 && ticks < 640.0)
        {
            var build = Math.Clamp((ticks - 512.0) / 128.0, 0.0, 1.0);
            var pulseFrac = ((ticks - 512.0) % 8.0) / 8.0;
            var pulseEnv = (1.0 - pulseFrac) * (1.0 - pulseFrac);
            var staccatoOp = (0.14 + (0.78 * build)) * (0.35 + (0.65 * pulseEnv));
            var yShift = Math.Sin(ticks * 0.35) * 2.4 * (1.0 - build);
            rays[count++] = new HorizonRayState(0.0, yShift, 0.0, staccatoOp, AccentPink: ((int)(ticks / 8.0) & 1) == 1, Thickness: 1.3);
        }

        return count;
    }

    /// <summary>
    /// Evaluates the kinetic Chrono-Prism Watch Dial position, scale, and twin diamond-chevron hands
    /// across bars 2..5 (ticks 128..640) using pure smooth analytical curves &amp; 16-beat mechanical escapement steps.
    /// </summary>
    internal static ChronoDialState EvaluateChronoDial(double ticks)
    {
        if (ticks < 128.0 || ticks >= 640.0)
            return default;

        double x, y, scale, opacity;
        if (ticks < 256.0)
        {
            var u = (ticks - 128.0) / 128.0;
            var e = EaseOutQuart(u);
            x = 0.0;
            y = -34.0 * (1.0 - e);
            scale = 0.72 + (0.28 * e);
            opacity = SmoothStep(0.0, 0.22, u);
        }
        else if (ticks < 384.0)
        {
            var u = (ticks - 256.0) / 128.0;
            var e = u * u * u * u;
            x = 0.0;
            y = 34.0 * e;
            scale = 1.0 - (0.14 * e);
            opacity = 1.0 - SmoothStep(0.76, 1.0, u);
        }
        else if (ticks < 512.0)
        {
            var u = (ticks - 384.0) / 128.0;
            var e = EaseOutQuart(u);
            x = -118.0 * (1.0 - e);
            y = 0.0;
            scale = 0.84 + (0.16 * e);
            opacity = SmoothStep(0.0, 0.18, u);
        }
        else
        {
            var u = (ticks - 512.0) / 128.0;
            var e = u * u * u * u;
            x = 118.0 * e;
            y = 0.0;
            scale = 1.0 - (0.12 * e);
            opacity = 1.0 - SmoothStep(0.80, 1.0, u);
        }

        // Slow hour/anchor spire sweeps steadily; longer escapement sweep chevron ticks 15 deg per beat with crisp quartic snap
        var anchorDeg = ticks < 384.0
            ? Lerp(-145.0, -165.0, (ticks - 128.0) / 256.0)
            : Lerp(22.0, 0.0, (ticks - 384.0) / 256.0);

        var relTicks = ticks - 128.0;
        var beatIdx = Math.Floor(relTicks / 32.0);
        var beatFrac = (relTicks - (beatIdx * 32.0)) / 32.0;
        var sweepDeg = (beatIdx + EaseOutQuart(beatFrac)) * 15.0;

        return new ChronoDialState(
            Visible: opacity > 0.005,
            X: x,
            Y: y,
            Scale: scale,
            Opacity: opacity,
            AnchorHandDeg: anchorDeg,
            SweepHandDeg: sweepDeg);
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * Math.Clamp(t, 0.0, 1.0));

    private static double SmoothStep(double a, double b, double x)
    {
        var t = b <= a ? 0.0 : Math.Clamp((x - a) / (b - a), 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double EaseOutQuart(double x)
    {
        var n = 1.0 - Math.Clamp(x, 0.0, 1.0);
        return 1.0 - (n * n * n * n);
    }
}
