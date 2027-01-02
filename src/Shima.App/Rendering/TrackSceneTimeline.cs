using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Shima.Rendering;

internal enum TrackScenePhase
{
    None,
    Clock,
    Title,
    Label,
    Phrase,
    Normal,
    End,
}

internal readonly record struct TrackSceneFrameState(
    TrackScenePhase Phase,
    double SongSeconds,
    double PillWidth,
    double PillHeight,
    double PillRadius,
    double BeatScale,
    double ExtendCurve,
    double TitleCenterX,
    double TitleScale,
    double RevealEdgeX,
    double LabelLeftX,
    double PhraseAge,
    double EndAge,
    double NormalFadeIn,
    bool IsOverrideActive);

/// <summary>Timeline for an optional local scene. Ordinary playback never evaluates a scene.</summary>
internal static partial class TrackSceneTimeline
{
    [GeneratedRegex(@"['’‘ʼ`´′ʻ＇\u0301\u200B\u200C\u200D\uFEFF]+", RegexOptions.Compiled)]
    private static partial Regex ApostropheRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"原曲|原版|完整版|混音|加长|翻奏|翻唱|\boriginal\b|\blong\b|\bextended\b|\bfull\b|\bremix\b|\brework\b|\barrange\b|\bcover\b|\blive\b|\bsped\b|\bslowed\b|\bnightcore\b|\bedit\b", RegexOptions.Compiled)]
    private static partial Regex ExcludedTagRegex();

    [GeneratedRegex(@"game\s*(?:ver(?:sion)?\b|size)|游戏版|遊戲版|ゲーム版", RegexOptions.Compiled)]
    private static partial Regex ExplicitEditionTagRegex();

    [GeneratedRegex(@"game\s*(?:ver(?:sion)?\.?|size)|游戏版|遊戲版|ゲーム版|\[?\bofficial\b\]?", RegexOptions.Compiled)]
    private static partial Regex StripEditionTagRegex();

    [GeneratedRegex(@"[\s()\[\]【】「」<>《》.·:–—_\-/]+", RegexOptions.Compiled)]
    private static partial Regex PunctuationRegex();

    internal static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        normalized = ApostropheRegex().Replace(normalized, "");
        return WhitespaceRegex().Replace(normalized, " ").Trim();
    }

    internal static bool Matches(string? title, string? subtitle, string? album, TimeSpan? duration)
    {
        var scene = TrackScenePack.Current;
        if (scene is null || string.IsNullOrWhiteSpace(title)) return false;
        if (duration is { } span && span > TimeSpan.Zero &&
            (span.TotalSeconds < scene.MinDuration || span.TotalSeconds > scene.MaxDuration)) return false;

        var normTitle = NormalizeText(title);
        var normArtist = NormalizeText(subtitle);
        var tags = $"{normTitle} {NormalizeText(album)}";
        if (ExcludedTagRegex().IsMatch(tags)) return false;
        var artist = NormalizeText(scene.Artist);
        var edition = NormalizeText(scene.Edition);
        var explicitEdition = tags.Contains(edition, StringComparison.Ordinal) || ExplicitEditionTagRegex().IsMatch(tags);
        if (!(duration > TimeSpan.Zero) && !explicitEdition) return false;
        if (!normArtist.Contains(artist, StringComparison.Ordinal) && !normTitle.Contains(artist, StringComparison.Ordinal)
            && !(explicitEdition && (normArtist.Length == 0 || normArtist.Contains(edition, StringComparison.Ordinal)))) return false;

        var stripped = normTitle.Replace(artist, " ", StringComparison.Ordinal)
            .Replace("from " + edition, " ", StringComparison.Ordinal).Replace(edition, " ", StringComparison.Ordinal);
        var bareTitle = PunctuationRegex().Replace(StripEditionTagRegex().Replace(stripped, " "), "");
        return bareTitle.Length > 0 && bareTitle == PunctuationRegex().Replace(NormalizeText(scene.Title), "");
    }

    internal static double Clamp01(double x) => x <= 0.0 ? 0.0 : x >= 1.0 ? 1.0 : x;
    internal static double Mix(double a, double b, double t) => a + ((b - a) * t);
    internal static double Ramp(double t, double a, double b) => Clamp01((t - a) / (b - a));
    internal static double SmoothStep(double x) { var c = Clamp01(x); return c * c * (3.0 - (2.0 * c)); }
    internal static double Rise(double t, double a, double b) => SmoothStep(Ramp(t, a, b));
    internal static double EaseOut4(double x) { var c = Clamp01(x); var n = 1.0 - c; return 1.0 - (n * n * n * n); }
    internal static double Out(double t, double a, double b) => EaseOut4(Ramp(t, a, b));

    internal static double SlideEase(double x)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;
        var lo = 0.0;
        var hi = 1.0;
        for (var i = 0; i < 18; i++)
        {
            var m = (lo + hi) * 0.5;
            var n = 1.0 - m;
            // cubic-bezier(0.32, 0.72, 0, 1): x(m) = 3*(1-m)^2*m*0.32 + m^3 = 0.96*n*n*m + m^3
            if ((0.96 * n * n * m) + (m * m * m) < x) lo = m;
            else hi = m;
        }
        var mid = (lo + hi) * 0.5;
        var inv = 1.0 - mid;
        return (2.16 * inv * inv * mid) + (3.0 * inv * mid * mid) + (mid * mid * mid);
    }

    internal static double EvaluateBeatEnvelope(double phraseAge)
    {
        if (phraseAge < 0.0 || phraseAge >= TrackScenePack.Active.PhraseDurationSeconds) return 0.0;
        var beats = phraseAge / (TrackScenePack.Active.TicksPerBeat * TrackScenePack.Active.TickUnitSeconds);
        var idx = (int)Math.Floor(beats);
        var frac = beats - idx;
        var amp = (uint)idx < (uint)TrackScenePack.Active.BeatPowers.Length
            ? TrackScenePack.Active.BeatPowers[idx]
            : 0.0;
        var attack = Rise(frac, 0.0, 0.14);
        var fall = 1.0 - Rise(frac, 0.14, 0.91);
        return amp * attack * fall * (1.0 - Rise(phraseAge, TrackScenePack.Active.PhraseDurationSeconds - 0.35, TrackScenePack.Active.PhraseDurationSeconds));
    }

    internal static double EvaluateBeatScale(double phraseAge)
    {
        if (phraseAge < 0.0 || phraseAge >= TrackScenePack.Active.PhraseDurationSeconds) return 1.0;
        var thump = 0.066 * EvaluateBeatEnvelope(phraseAge);
        var raw = 1.0 + (0.10 * Math.Exp(-8.0 * phraseAge)) + (thump * (0.38 + (0.62 * Rise(phraseAge, 0.0, 0.31))));
        return Mix(raw, 1.0, Rise(phraseAge, TrackScenePack.Active.PhraseDurationSeconds - 0.8, TrackScenePack.Active.PhraseDurationSeconds));
    }

    internal static TrackScenePhase ResolvePhase(double songSeconds, double? trackDurationSeconds = null)
    {
        if (TrackScenePack.Current is null || !double.IsFinite(songSeconds) || songSeconds < 0.0) return TrackScenePhase.None;
        var dur = trackDurationSeconds is > 1.0 ? trackDurationSeconds.Value : TrackScenePack.Active.ReferenceDurationSeconds;
        if (songSeconds >= dur + 0.25) return TrackScenePhase.Normal;
        if (songSeconds >= TrackScenePack.Active.EndAtSeconds) return TrackScenePhase.End;
        if (songSeconds >= TrackScenePack.Active.AccentAtSeconds
            && songSeconds < TrackScenePack.Active.AccentAtSeconds + TrackScenePack.Active.PhraseDurationSeconds)
            return TrackScenePhase.Phrase;
        if (songSeconds < TrackScenePack.Active.ClockEndSeconds) return TrackScenePhase.Clock;
        if (songSeconds < TrackScenePack.Active.ExtendAtSeconds) return TrackScenePhase.Title;
        if (songSeconds < TrackScenePack.Active.AccentAtSeconds) return TrackScenePhase.Label;
        return TrackScenePhase.Normal;
    }

    internal static TrackSceneFrameState EvaluateFrame(double songSeconds, double? trackDurationSeconds = null)
    {
        if (TrackScenePack.Current is null) return default;
        var t = double.IsFinite(songSeconds) ? Math.Max(0.0, songSeconds) : 0.0;
        var phase = ResolvePhase(t, trackDurationSeconds);
        var e = SlideEase((t - TrackScenePack.Active.ExtendAtSeconds) / TrackScenePack.Active.ExtendDurationSeconds);
        var targetOpeningW = 218.0 + (62.0 * e);
        var titleScale = 1.0 - (0.14 * e);
        var titleCenter = ((-targetOpeningW * 0.5) + 24.0 + (76.0 * 0.86)) * e;
        var revealEdge = titleCenter + (76.0 * titleScale) + 2.0;
        var labelLeft = revealEdge + Mix(-86.0, 18.0, e);

        var phraseAge = t - TrackScenePack.Active.AccentAtSeconds;
        var endAge = t - TrackScenePack.Active.EndAtSeconds;
        double w = 310.0, h = 40.0, radius = 20.0, beatScale = 1.0, normalFadeIn = 0.0;

        switch (phase)
        {
            case TrackScenePhase.Clock:
                w = 310.0;
                h = 64.0;
                radius = 32.0;
                break;

            case TrackScenePhase.Title:
            case TrackScenePhase.Label:
            {
                // 全程水平平行：高度在 ClockEnd 后 0.49s 收稳至 54px，右滑展开 标签 期间保持恒定 54px 零上下波动
                var settle = Out(t, TrackScenePack.Active.ClockEndSeconds, TrackScenePack.Active.ClockEndSeconds + 0.49);
                w = Mix(310.0, targetOpeningW, settle);
                h = Mix(64.0, 54.0, settle);
                radius = h * 0.5;
                break;
            }

            case TrackScenePhase.Phrase:
            {
                var enter = Out(phraseAge, 0.0, 0.38);
                var exit = Rise(phraseAge, TrackScenePack.Active.PhraseDurationSeconds - 0.8, TrackScenePack.Active.PhraseDurationSeconds);
                w = (Mix(280.0, 346.0, enter) * (1.0 - exit)) + (310.0 * exit);
                h = (Mix(54.0, 74.0, enter) * (1.0 - exit)) + (40.0 * exit);
                radius = (Mix(27.0, 24.0, enter) * (1.0 - exit)) + (20.0 * exit);
                beatScale = EvaluateBeatScale(phraseAge);
                normalFadeIn = Rise(phraseAge, TrackScenePack.Active.PhraseDurationSeconds - 0.55, TrackScenePack.Active.PhraseDurationSeconds);
                break;
            }

            case TrackScenePhase.End:
                w = 310.0 - (211.0 * Out(endAge, 0.0, 0.42));
                h = 59.0;
                radius = h * 0.5;
                break;

            default:
                normalFadeIn = 1.0;
                break;
        }

        var isOverride = phase is TrackScenePhase.Clock or TrackScenePhase.Title or TrackScenePhase.Label or TrackScenePhase.Phrase or TrackScenePhase.End;
        return new TrackSceneFrameState(
            phase, t, w, h, radius, beatScale, e,
            titleCenter, titleScale, revealEdge, labelLeft,
            phraseAge, endAge, normalFadeIn, isOverride);
    }

    internal static (double X, double Y) SampleMove(TrackScenePack.MoveEvent[] list, double tick)
    {
        var l = 0;
        var r = list.Length;
        while (l < r)
        {
            var m = (l + r) >> 1;
            if (list[m].StartTick <= tick) l = m + 1;
            else r = m;
        }
        if (l <= 0) return (0.0, 0.0);
        var ev = list[l - 1];
        var p = Ramp(tick, ev.StartTick, ev.EndTick);
        return (Mix(ev.X0, ev.X1, p), Mix(ev.Y0, ev.Y1, p));
    }

    internal static double SampleScalar(TrackScenePack.ScalarEvent[] list, double tick)
    {
        var l = 0;
        var r = list.Length;
        while (l < r)
        {
            var m = (l + r) >> 1;
            if (list[m].StartTick <= tick) l = m + 1;
            else r = m;
        }
        if (l <= 0) return 0.0;
        var ev = list[l - 1];
        return Mix(ev.V0, ev.V1, Ramp(tick, ev.StartTick, ev.EndTick));
    }
}
