using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Shima.Core;

/// <summary>
/// High-tier AI model flowing-light optical classification for Shima native WPF FX.
/// Non-qualifying tiers (<c>High</c>, <c>Medium</c>, <c>Low</c>, un-tiered) and all non-AI
/// island activities map strictly to <see cref="None"/>.
/// </summary>
public enum ModelTierKind
{
    None = 0,
    GeminiXHigh = 1,
    GptPersist = 2,
    GptUltra = 3,
    GptMax = 4,
}

/// <summary>
/// Target host role for <see cref="Rendering.ModelTierFxLayer"/>.
/// </summary>
public enum ModelTierFxRole
{
    Pill = 0,
    Orb = 1,
    Row = 2,
    Banner = 3,
}

/// <summary>
/// Unified 4.4s master-clock epoch shared by the compact pill, detached (N) expand orb,
/// and every qualifying task row inside <c>AgyTasksPopover</c>.
/// Guarantees 0.00ms phase jump across surfaces when opening the popover or switching active tiers.
/// </summary>
public static class ModelTierFxClock
{
    /// <summary>Master illumination sweep period matching Rev 4 <c>--fx-sync-period: 4.4s</c>.</summary>
    public const double PeriodSeconds = 4.4;

    /// <summary>Static reduced-motion phase matching Rev 4/5 preview snapshot (<c>0.42</c>).</summary>
    public const double ReducedMotionStaticPhase = 0.42;

    private static readonly Stopwatch MasterWatch = Stopwatch.StartNew();

    /// <summary>Optional deterministic elapsed-seconds override for unit tests and 2x visual captures.</summary>
    internal static double? OverrideElapsedSecondsForTest { get; set; }

    public static double ElapsedSeconds => OverrideElapsedSecondsForTest ?? MasterWatch.Elapsed.TotalSeconds;

    /// <summary>Normalized phase in <c>[0, 1)</c> locked to the shared master epoch.</summary>
    public static double NormalizedPhase
    {
        get
        {
            var elapsed = ElapsedSeconds;
            if (!double.IsFinite(elapsed)) return 0.0;
            var mod = elapsed % PeriodSeconds;
            if (mod < 0.0) mod += PeriodSeconds;
            return mod / PeriodSeconds;
        }
    }

    public static double EffectivePhase(bool isStatic) =>
        isStatic ? ReducedMotionStaticPhase : NormalizedPhase;
}

/// <summary>
/// Span of model base, separator, and effort tag within a display title such as
/// <c>"G4 Neon · XHigh"</c> or <c>"GPT-6.3 Astra · Ultra ×2"</c>.
/// </summary>
internal readonly record struct ModelEffortSegment(
    int SepStart,
    int SepLength,
    int EffortStart,
    int EffortLength)
{
    public bool HasEffort => EffortStart >= 0 && EffortLength > 0;
}

/// <summary>
/// Zero-regex, allocation-lean classifier mapping Shima AGY and Codex model titles/names
/// to <see cref="ModelTierKind"/>.
/// </summary>
public static class ModelTierClassifier
{
    public static ModelTierKind ClassifyModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return ModelTierKind.None;

        var raw = UnwrapOrchestrator(modelName.Trim());
        raw = StripTrailingMultiplicity(raw);
        if (raw.Length == 0)
            return ModelTierKind.None;

        var isGptFamily = IsGptOrCodexFamily(raw);
        var isGeminiFamily = !isGptFamily && IsGeminiFamily(raw);
        if (!isGptFamily && !isGeminiFamily)
            return ModelTierKind.None;

        var effort = ExtractEffortToken(raw);
        if (effort.Length == 0)
            return ModelTierKind.None;

        if (isGeminiFamily)
        {
            if (IsXHighEffort(effort))
                return ModelTierKind.GeminiXHigh;
            return ModelTierKind.None;
        }

        // GPT / Codex family
        if (IsMaxEffort(effort)) return ModelTierKind.GptMax;
        if (IsUltraEffort(effort)) return ModelTierKind.GptUltra;
        if (IsPersistEffort(effort)) return ModelTierKind.GptPersist;

        return ModelTierKind.None;
    }

    /// <summary>
    /// Classifies a compact pill title that may contain multiple models joined by <c>" + "</c>
    /// (e.g. <c>"GNeon · XHigh + GNeon · High"</c> or <c>"GPT-6.3 Astra · Ultra +2"</c>).
    /// Picks the highest-priority qualifying special tier (<c>GptMax &gt; GptUltra &gt; GptPersist &gt; GeminiXHigh</c>).
    /// </summary>
    public static ModelTierKind ClassifyTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return ModelTierKind.None;

        var best = ModelTierKind.None;
        var span = title.AsSpan();
        while (!span.IsEmpty)
        {
            var plusIdx = span.IndexOf('+');
            ReadOnlySpan<char> part;
            if (plusIdx >= 0)
            {
                part = span[..plusIdx].Trim();
                span = span[(plusIdx + 1)..];
            }
            else
            {
                part = span.Trim();
                span = ReadOnlySpan<char>.Empty;
            }

            if (part.IsEmpty || IsPureCountToken(part))
                continue;

            var tier = ClassifyModel(part.ToString());
            if ((int)tier > (int)best)
                best = tier;
        }

        return best;
    }

    public static ModelTierKind ClassifyTasks(IReadOnlyList<AgyRunningTaskInfo>? tasks)
    {
        if (tasks is null || tasks.Count == 0)
            return ModelTierKind.None;

        var best = ModelTierKind.None;
        for (var i = 0; i < tasks.Count; i++)
        {
            var tier = ClassifyModel(tasks[i].ModelName);
            if ((int)tier > (int)best)
                best = tier;
        }
        return best;
    }

    public static ModelTierKind ClassifyConversations(IReadOnlyList<AgyRunningConversation>? running)
    {
        if (running is null || running.Count == 0)
            return ModelTierKind.None;

        var best = ModelTierKind.None;
        for (var i = 0; i < running.Count; i++)
        {
            var conv = running[i];
            var tier = ClassifyModel(!string.IsNullOrWhiteSpace(conv.ModelName) ? conv.ModelName : conv.ShortName);
            if (tier == ModelTierKind.None && !string.IsNullOrWhiteSpace(conv.ShortName))
                tier = ClassifyModel(conv.ShortName);
            if ((int)tier > (int)best)
                best = tier;
        }
        return best;
    }

    /// <summary>
    /// Locates the first qualifying effort suffix in a compact title or task row label
    /// so typography can apply a crisp accent dot and SemiBold iridescent effort gradient.
    /// </summary>
    internal static ModelEffortSegment FindEffortSegment(string? displayTitle, ModelTierKind targetTier)
    {
        if (string.IsNullOrWhiteSpace(displayTitle) || targetTier == ModelTierKind.None)
            return new ModelEffortSegment(-1, 0, -1, 0);

        // Scan segments separated by '+' so combined titles like "GNeon · XHigh + GNeon · High"
        // highlight the qualifying effort tag without tinting "High".
        var offset = 0;
        var len = displayTitle.Length;
        while (offset < len)
        {
            var plusIdx = displayTitle.IndexOf('+', offset);
            var end = plusIdx >= 0 ? plusIdx : len;
            var segText = displayTitle[offset..end];
            var segTier = ClassifyModel(segText);
            if (segTier == targetTier)
            {
                var dotIdx = segText.LastIndexOf('·');
                if (dotIdx >= 0)
                {
                    var sepStart = dotIdx;
                    while (sepStart > 0 && segText[sepStart - 1] == ' ') sepStart--;
                    var sepEnd = dotIdx + 1;
                    while (sepEnd < segText.Length && segText[sepEnd] == ' ') sepEnd++;

                    var effStart = sepEnd;
                    var effEnd = segText.Length;
                    while (effEnd > effStart && segText[effEnd - 1] == ' ') effEnd--;
                    // Trim trailing multiplicity " ×2"
                    var mulIdx = segText.IndexOf('×', effStart, effEnd - effStart);
                    if (mulIdx > effStart)
                    {
                        effEnd = mulIdx;
                        while (effEnd > effStart && segText[effEnd - 1] == ' ') effEnd--;
                    }

                    if (effEnd > effStart)
                    {
                        return new ModelEffortSegment(
                            offset + sepStart,
                            sepEnd - sepStart,
                            offset + effStart,
                            effEnd - effStart);
                    }
                }

                // Parenthesized form "(XHigh)" / "(Ultra)" / "(Persistent)" / "(Max)"
                var closeParen = segText.LastIndexOf(')');
                var openParen = closeParen > 0 ? segText.LastIndexOf('(', closeParen) : -1;
                if (openParen >= 0 && closeParen > openParen + 1)
                {
                    return new ModelEffortSegment(
                        -1,
                        0,
                        offset + openParen + 1,
                        closeParen - openParen - 1);
                }
            }

            if (plusIdx < 0) break;
            offset = plusIdx + 1;
        }

        return new ModelEffortSegment(-1, 0, -1, 0);
    }

    private static string UnwrapOrchestrator(string raw)
    {
        if (raw.StartsWith("Orchestrator", StringComparison.OrdinalIgnoreCase))
        {
            var open = raw.IndexOf('(');
            var close = raw.LastIndexOf(')');
            if (open >= 0 && close > open)
                return raw[(open + 1)..close].Trim();
        }
        return raw;
    }

    private static string StripTrailingMultiplicity(string raw)
    {
        var s = raw.Trim();
        var mulIdx = s.LastIndexOf('×');
        if (mulIdx > 0 && IsDigitsOnly(s.AsSpan(mulIdx + 1).Trim()))
            s = s[..mulIdx].TrimEnd();
        return s;
    }

    private static bool IsPureCountToken(ReadOnlySpan<char> token)
    {
        var t = token.Trim();
        if (t.IsEmpty) return true;
        if (t[0] == '×' || t[0] == 'x' || t[0] == 'X')
            t = t[1..].Trim();
        return !t.IsEmpty && IsDigitsOnly(t);
    }

    private static bool IsDigitsOnly(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return false;
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] < '0' || span[i] > '9') return false;
        }
        return true;
    }

    private static bool IsGptOrCodexFamily(string raw)
    {
        if (raw.Contains("gpt", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("codex", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("astra", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // OpenAI o-series reasoning models (o1, o3, o4-mini, o3-pro, etc.)
        if (raw.Length >= 2 && (raw[0] == 'o' || raw[0] == 'O') && char.IsDigit(raw[1]))
        {
            if (raw.Length == 2 || raw[2] is '-' or ' ' or '·' or '(' or '.')
                return true;
        }

        return false;
    }

    private static bool IsGeminiFamily(string raw)
    {
        if (raw.Contains("gemini", StringComparison.OrdinalIgnoreCase))
            return true;

        if (raw.Contains("claude", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("sonnet", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("opus", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("haiku", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("argon", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Shima shortened Gemini forms: "GNeon · XHigh", "G4 Neon · XHigh", "GHelium · XHigh",
        // "GCarbon · XHigh", "GHydrogen · XHigh", "G3 Pro · XHigh", "G Flash · XHigh"
        if (raw.Length >= 2 && (raw[0] == 'G' || raw[0] == 'g'))
        {
            var c1 = raw[1];
            if (char.IsDigit(c1) || c1 == ' ')
                return true;

            if (raw.StartsWith("GNeon", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("GHelium", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("GCarbon", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("GHydrogen", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("GPro", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("GFlash", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractEffortToken(string raw)
    {
        // 1. Display middot separator: "G4 Neon · XHigh", "GPT-6.3 Astra · Persist"
        var dotIdx = raw.LastIndexOf('·');
        if (dotIdx >= 0 && dotIdx + 1 < raw.Length)
        {
            var afterDot = raw[(dotIdx + 1)..].Trim();
            if (afterDot.Length > 0)
                return afterDot;
        }

        // 2. Parenthesized effort: "Gemini 4 Neon (XHigh)", "GPT-6.3 Astra (Persistent)"
        if (raw.EndsWith(')'))
        {
            var openIdx = raw.LastIndexOf('(');
            if (openIdx > 0)
            {
                var inside = raw[(openIdx + 1)..^1].Trim();
                if (inside.Length > 0)
                    return inside;
            }
        }

        // 3. Hyphenated slug suffix: "gemini-4-neon-xhigh", "gemini-4-neon-extra-high",
        //    "gpt-6.3-astra-ultra", "gpt-6.3-astra-persistent", "gpt-6.3-astra-max"
        if (!raw.Contains(' ') && raw.Contains('-'))
        {
            if (raw.EndsWith("-extra-high", StringComparison.OrdinalIgnoreCase)
                || raw.EndsWith("_extra_high", StringComparison.OrdinalIgnoreCase))
            {
                return "extra high";
            }

            var lastDash = raw.LastIndexOf('-');
            if (lastDash > 0 && lastDash + 1 < raw.Length)
                return raw[(lastDash + 1)..].Trim();
        }

        return string.Empty;
    }

    private static bool IsXHighEffort(string effort) =>
        effort.Equals("xhigh", StringComparison.OrdinalIgnoreCase)
        || effort.Equals("extra high", StringComparison.OrdinalIgnoreCase)
        || effort.Equals("extra-high", StringComparison.OrdinalIgnoreCase)
        || effort.Equals("extra_high", StringComparison.OrdinalIgnoreCase);

    private static bool IsPersistEffort(string effort) =>
        effort.Equals("persist", StringComparison.OrdinalIgnoreCase)
        || effort.Equals("persistent", StringComparison.OrdinalIgnoreCase)
        || effort.Equals("continuous", StringComparison.OrdinalIgnoreCase);

    private static bool IsUltraEffort(string effort) =>
        effort.Equals("ultra", StringComparison.OrdinalIgnoreCase);

    private static bool IsMaxEffort(string effort) =>
        effort.Equals("max", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Pre-frozen optical palette for a <see cref="ModelTierKind"/> on either Dark (<c>#FA000000</c>)
/// or Adaptive Light (<c>#F7F5F5F7</c>) island surfaces. All brushes and pens are frozen for zero
/// steady-state heap allocation during 120fps rendering.
/// </summary>
internal sealed class ModelTierPalette
{
    private static readonly Dictionary<(ModelTierKind Tier, bool Light), ModelTierPalette> Cache = new();
    private static readonly Lock CacheLock = new();

    public required ModelTierKind Tier { get; init; }
    public required bool IsLight { get; init; }

    // 5-stop particle palette (mirroring Rev 5 PALETTES)
    public required Color[] ParticleColors { get; init; }
    public required SolidColorBrush[] ParticleBrushes { get; init; }
    public required RadialGradientBrush[] ParticleHaloBrushes { get; init; }
    public required Pen[] ParticleThinPens { get; init; }
    public required SolidColorBrush CoreWhiteBrush { get; init; }
    public required Pen SpecularEdgePen { get; init; }
    public required Pen SoftLinkPen { get; init; }

    // Pre-frozen linear gradient brushes for directional particle variants
    public required LinearGradientBrush PrismNeedleBrush { get; init; }
    public required LinearGradientBrush PersistWakeBrush { get; init; }
    public required LinearGradientBrush PersistCrescentBrush { get; init; }
    public required LinearGradientBrush MaxStreakBrush { get; init; }
    public required RadialGradientBrush MaxSolarHaloBrush { get; init; }
    public required RadialGradientBrush MaxRoseHaloBrush { get; init; }

    // Interior surface wash & synchronized sweep brushes
    public required Brush PillWashPrimary { get; init; }
    public required Brush? PillWashSecondary { get; init; }
    public required Brush? PillWashTertiary { get; init; }
    public required Brush OrbWashPrimary { get; init; }
    public required Brush? OrbWashSecondary { get; init; }
    public required Brush RowWashPrimary { get; init; }
    public required Brush? RowWashSecondary { get; init; }
    public required Brush SweepPrimary { get; init; }
    public required Brush? SweepSecondary { get; init; }

    // Typography & UI accents (borderless badges, context bar, dot flare, spinner)
    public required Color[] TextBaseStops { get; init; }
    public required Color[] TextEffortStops { get; init; }
    public required SolidColorBrush SeparatorBrush { get; init; }
    public required SolidColorBrush SubtitleBrush { get; init; }
    public required Brush PhasePillBackground { get; init; }
    public required SolidColorBrush PhasePillForeground { get; init; }
    public required Brush HeaderBadgeBackground { get; init; }
    public required SolidColorBrush HeaderBadgeForeground { get; init; }
    public required Brush ContextTubeBrush { get; init; }
    public required Brush PhaseGlintBrush { get; init; }
    public required SolidColorBrush IconWellBackground { get; init; }

    // Dot flare colors
    public required Color DotFlareCore { get; init; }
    public required Color DotFlareHalo { get; init; }
    public required Color DotFlareSecondary { get; init; }
    public required RadialGradientBrush DotHaloBrush { get; init; }
    public required Pen DotRingPen { get; init; }
    public required Pen DotFlareCrossPen { get; init; }

    // Detached (N) orb spinner gradient stops
    public required Color SpinnerTail { get; init; }
    public required Color SpinnerMid { get; init; }
    public required Color SpinnerHead { get; init; }
    public required Color SpinnerTrack { get; init; }
    public required Color SpinnerCount { get; init; }

    public static ModelTierPalette? Get(ModelTierKind tier, bool light)
    {
        if (tier == ModelTierKind.None) return null;
        var key = (tier, light);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var existing))
                return existing;
        }

        var built = Build(tier, light);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var existing))
                return existing;
            Cache[key] = built;
            return built;
        }
    }

    /// <summary>
    /// Creates an unfrozen reusable horizontal flowing <see cref="LinearGradientBrush"/> with an
    /// attached <see cref="TranslateTransform"/> so 120fps phase updates allocate zero heap objects
    /// and wrap across <c>phase = 1.0 -> 0.0</c> with 0.00 visual seam.
    /// </summary>
    public static (LinearGradientBrush Brush, TranslateTransform Transform) CreateFlowingTextBrush(
        Color[] stops,
        double angleTiltY = 0.0)
    {
        var transform = new TranslateTransform(0.0, 0.0);
        var gradStops = new GradientStopCollection(stops.Length);
        // Pure horizontal unit vector (0,0.5) -> (1,0.5) with SpreadMethod.Repeat guarantees
        // TranslateTransform.X = -phase shifts gradient coordinate by exact delta = phase
        // (zero seam at phase = 1.0 -> 0.0 when stops[0] == stops[^1]).
        _ = angleTiltY;
        var count = stops.Length;
        for (var i = 0; i < count; i++)
        {
            var offset = count > 1 ? i / (double)(count - 1) : 0.0;
            gradStops.Add(new GradientStop(stops[i], offset));
        }

        var brush = new LinearGradientBrush(gradStops, new Point(0.0, 0.5), new Point(1.0, 0.5))
        {
            SpreadMethod = GradientSpreadMethod.Repeat,
            RelativeTransform = transform,
        };
        return (brush, transform);
    }

    private static ModelTierPalette Build(ModelTierKind tier, bool light) => tier switch
    {
        ModelTierKind.GeminiXHigh => BuildGeminiXHigh(light),
        ModelTierKind.GptPersist => BuildGptPersist(light),
        ModelTierKind.GptUltra => BuildGptUltra(light),
        ModelTierKind.GptMax => BuildGptMax(light),
        _ => throw new ArgumentOutOfRangeException(nameof(tier)),
    };

    private static ModelTierPalette BuildGeminiXHigh(bool light)
    {
        Color[] particles = light
            ? [Rgb(0x03, 0x69, 0xA1), Rgb(0x02, 0x84, 0xC7), Rgb(0x25, 0x63, 0xEB), Rgb(0x6D, 0x28, 0xD9), Rgb(0x0E, 0x74, 0x90)]
            : [Rgb(0xF8, 0xFA, 0xFC), Rgb(0xE0, 0xF2, 0xFE), Rgb(0x7D, 0xD3, 0xFC), Rgb(0x38, 0xBD, 0xF8), Rgb(0xC4, 0xB5, 0xFD)];

        var coreColor = light ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0xFF, 0xFF, 0xFF);
        var fadeTint = light ? Rgb(0x02, 0x84, 0xC7) : Rgb(0x38, 0xBD, 0xF8);

        var pillWash1 = light
            ? FreezeLinear(new Point(0, 0), new Point(1, 0.45),
                (Argb(0x2B, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x22, 0x02, 0x84, 0xC7), 0.30),
                (Argb(0x14, 0x38, 0xBD, 0xF8), 0.50),
                (Argb(0x22, 0x7C, 0x3A, 0xED), 0.76),
                (Argb(0x26, 0x02, 0x84, 0xC7), 1.0))
            : FreezeLinear(new Point(0, 0), new Point(1, 0.45),
                (Argb(0x5E, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x46, 0x38, 0xBD, 0xF8), 0.26),
                (Argb(0x26, 0xA5, 0xF3, 0xFC), 0.44),
                (Argb(0x40, 0xA7, 0x8B, 0xFA), 0.72),
                (Argb(0x4A, 0x38, 0xBD, 0xF8), 1.0));

        var pillWash2 = light
            ? FreezeLinear(new Point(0.1, 1), new Point(0.9, 0),
                (Argb(0x00, 0x38, 0xBD, 0xF8), 0.14),
                (Argb(0x18, 0x02, 0x84, 0xC7), 0.42),
                (Argb(0x1F, 0x25, 0x63, 0xEB), 0.52),
                (Argb(0x00, 0x38, 0xBD, 0xF8), 0.66))
            : FreezeLinear(new Point(0.1, 1), new Point(0.9, 0),
                (Argb(0x00, 0xBA, 0xE6, 0xFD), 0.14),
                (Argb(0x2B, 0xBA, 0xE6, 0xFD), 0.38),
                (Argb(0x3A, 0x38, 0xBD, 0xF8), 0.49),
                (Argb(0x00, 0x38, 0xBD, 0xF8), 0.62));

        var pillWash3 = light
            ? FreezeLinear(new Point(0.5, 0), new Point(0.5, 1),
                (Argb(0x26, 0xFF, 0xFF, 0xFF), 0.0),
                (Argb(0x08, 0x02, 0x84, 0xC7), 0.48),
                (Argb(0x1A, 0x25, 0x63, 0xEB), 1.0))
            : FreezeLinear(new Point(0.5, 0), new Point(0.5, 1),
                (Argb(0x24, 0xE0, 0xF2, 0xFE), 0.0),
                (Argb(0x0A, 0x38, 0xBD, 0xF8), 0.46),
                (Argb(0x24, 0x25, 0x63, 0xEB), 1.0));

        var orbWash1 = light
            ? FreezeLinear(new Point(0, 0), new Point(1, 1),
                (Argb(0x42, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x34, 0x02, 0x84, 0xC7), 0.50),
                (Argb(0x2E, 0x7C, 0x3A, 0xED), 1.0))
            : FreezeLinear(new Point(0, 0), new Point(1, 1),
                (Argb(0x8F, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x6C, 0x38, 0xBD, 0xF8), 0.48),
                (Argb(0x5C, 0xA7, 0x8B, 0xFA), 1.0));

        var orbWash2 = FreezeRadial(new Point(0.30, 0.24), 0.65, 0.65,
            (light ? Argb(0x45, 0xFF, 0xFF, 0xFF) : Argb(0x54, 0xA5, 0xF3, 0xFC), 0.0),
            (Argb(0x00, 0xA5, 0xF3, 0xFC), 1.0));

        var rowWash1 = light
            ? FreezeLinear(new Point(0, 0), new Point(1, 0.35),
                (Argb(0x26, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x20, 0x02, 0x84, 0xC7), 0.30),
                (Argb(0x14, 0x7C, 0x3A, 0xED), 0.72),
                (Argb(0x05, 0x25, 0x63, 0xEB), 1.0))
            : FreezeLinear(new Point(0, 0), new Point(1, 0.35),
                (Argb(0x48, 0x25, 0x63, 0xEB), 0.0),
                (Argb(0x3E, 0x38, 0xBD, 0xF8), 0.28),
                (Argb(0x24, 0xA5, 0xF3, 0xFC), 0.48),
                (Argb(0x34, 0xA7, 0x8B, 0xFA), 0.72),
                (Argb(0x0A, 0x25, 0x63, 0xEB), 1.0));

        var sweep1 = light
            ? FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x00, 0x02, 0x84, 0xC7), 0.0),
                (Argb(0x34, 0x02, 0x84, 0xC7), 0.24),
                (Argb(0x6E, 0xFF, 0xFF, 0xFF), 0.48),
                (Argb(0x38, 0x7C, 0x3A, 0xED), 0.68),
                (Argb(0x00, 0x7C, 0x3A, 0xED), 1.0))
            : FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x00, 0x38, 0xBD, 0xF8), 0.0),
                (Argb(0x48, 0x38, 0xBD, 0xF8), 0.24),
                (Argb(0x9E, 0xF8, 0xFC, 0xFF), 0.48),
                (Argb(0x62, 0xA7, 0x8B, 0xFA), 0.66),
                (Argb(0x00, 0xA7, 0x8B, 0xFA), 1.0));

        var sweep2 = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, 0xA5, 0xF3, 0xFC), 0.0),
            (light ? Argb(0x38, 0x02, 0x84, 0xC7) : Argb(0x5C, 0xA5, 0xF3, 0xFC), 0.50),
            (Argb(0x00, 0xA5, 0xF3, 0xFC), 1.0));

        return FinishPalette(
            tier: ModelTierKind.GeminiXHigh,
            light: light,
            particles: particles,
            coreColor: coreColor,
            haloFadeRgb: fadeTint,
            pillWash1: pillWash1,
            pillWash2: pillWash2,
            pillWash3: pillWash3,
            orbWash1: orbWash1,
            orbWash2: orbWash2,
            rowWash1: rowWash1,
            rowWash2: pillWash2,
            sweep1: sweep1,
            sweep2: sweep2,
            textBaseStops: light
                ? [Rgb(0x1D, 0x1D, 0x1F), Rgb(0x0C, 0x4A, 0x6E), Rgb(0x1D, 0x1D, 0x1F), Rgb(0x1E, 0x3A, 0x8A), Rgb(0x1D, 0x1D, 0x1F)]
                : [Rgb(0xF8, 0xFA, 0xFC), Rgb(0xE0, 0xF2, 0xFE), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xDB, 0xEA, 0xFE), Rgb(0xF8, 0xFA, 0xFC)],
            textEffortStops: light
                ? [Rgb(0x03, 0x69, 0xA1), Rgb(0x02, 0x84, 0xC7), Rgb(0x1D, 0x4E, 0xD8), Rgb(0x6D, 0x28, 0xD9), Rgb(0x03, 0x69, 0xA1)]
                : [Rgb(0xE0, 0xF2, 0xFE), Rgb(0x7D, 0xD3, 0xFC), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xC4, 0xB5, 0xFD), Rgb(0x38, 0xBD, 0xF8), Rgb(0xE0, 0xF2, 0xFE)],
            sepColor: light ? Rgb(0x02, 0x84, 0xC7) : Rgb(0x7D, 0xD3, 0xFC),
            subColor: light ? Argb(0xB8, 0x0C, 0x4A, 0x6E) : Argb(0xD6, 0xE0, 0xF2, 0xFE),
            phaseBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x36, 0x25, 0x63, 0xEB), 0.0), (Argb(0x28, 0x02, 0x84, 0xC7), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x90, 0x25, 0x63, 0xEB), 0.0), (Argb(0x6B, 0x38, 0xBD, 0xF8), 1.0)),
            phaseFg: light ? Rgb(0x07, 0x59, 0x85) : Rgb(0xF0, 0xF9, 0xFF),
            headerBadgeBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x2C, 0x25, 0x63, 0xEB), 0.0), (Argb(0x22, 0x02, 0x84, 0xC7), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x70, 0x25, 0x63, 0xEB), 0.0), (Argb(0x57, 0x38, 0xBD, 0xF8), 1.0)),
            headerBadgeFg: light ? Rgb(0x0C, 0x4A, 0x6E) : Rgb(0xE0, 0xF2, 0xFE),
            contextTube: light
                ? FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0x38, 0xBD, 0xF8), 0.0), (Rgb(0x02, 0x84, 0xC7), 1.0))
                : FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xE0, 0xF2, 0xFE), 0.0), (Rgb(0x38, 0xBD, 0xF8), 1.0)),
            dotCore: light ? Rgb(0x02, 0x84, 0xC7) : Rgb(0xE0, 0xF2, 0xFE),
            dotHalo: light ? Rgb(0x25, 0x63, 0xEB) : Rgb(0x60, 0xA5, 0xFA),
            dotSecondary: light ? Rgb(0x7C, 0x3A, 0xED) : Rgb(0xA5, 0xF3, 0xFC),
            spinnerTail: light ? Rgb(0x1D, 0x4E, 0xD8) : Rgb(0x25, 0x63, 0xEB),
            spinnerMid: light ? Rgb(0x02, 0x84, 0xC7) : Rgb(0x38, 0xBD, 0xF8),
            spinnerHead: light ? Rgb(0x03, 0x69, 0xA1) : Rgb(0x7D, 0xD3, 0xFC),
            spinnerTrack: light ? Argb(0x3D, 0x02, 0x84, 0xC7) : Argb(0x4D, 0x38, 0xBD, 0xF8),
            spinnerCount: light ? Rgb(0x0C, 0x4A, 0x6E) : Rgb(0xF0, 0xF9, 0xFF));
    }

    private static ModelTierPalette BuildGptPersist(bool light)
    {
        Color[] particles = light
            ? [Rgb(0x04, 0x78, 0x57), Rgb(0x0D, 0x94, 0x88), Rgb(0x05, 0x96, 0x69), Rgb(0x0F, 0x76, 0x6E), Rgb(0x08, 0x91, 0xB2)]
            : [Rgb(0xF0, 0xFD, 0xFA), Rgb(0xCC, 0xFB, 0xF1), Rgb(0x5E, 0xEA, 0xD4), Rgb(0x34, 0xD3, 0x99), Rgb(0xA5, 0xF3, 0xFC)];

        var coreColor = Rgb(0xFF, 0xFF, 0xFF);
        var fadeTint = light ? Rgb(0x05, 0x96, 0x69) : Rgb(0x10, 0xB9, 0x81);

        var pillWash1 = light
            ? FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x28, 0x05, 0x96, 0x69), 0.0),
                (Argb(0x1E, 0x10, 0xB9, 0x81), 0.46),
                (Argb(0x26, 0x0D, 0x94, 0x88), 1.0))
            : FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x54, 0x05, 0x96, 0x69), 0.0),
                (Argb(0x42, 0x10, 0xB9, 0x81), 0.45),
                (Argb(0x52, 0x2D, 0xD4, 0xBF), 1.0));

        var pillWash2 = FreezeRadial(new Point(0.22, 0.52), 0.62, 1.28,
            (light ? Argb(0x2C, 0x05, 0x96, 0x69) : Argb(0x6C, 0x05, 0x96, 0x69), 0.0),
            (Argb(0x00, 0x05, 0x96, 0x69), 0.78));

        var pillWash3 = FreezeRadial(new Point(0.78, 0.48), 0.64, 1.22,
            (light ? Argb(0x2A, 0x0D, 0x94, 0x88) : Argb(0x62, 0x2D, 0xD4, 0xBF), 0.0),
            (Argb(0x00, 0x2D, 0xD4, 0xBF), 0.78));

        var orbWash1 = FreezeRadial(new Point(0.30, 0.28), 0.88, 0.88,
            (light ? Argb(0x36, 0x2D, 0xD4, 0xBF) : Argb(0x66, 0x5E, 0xEA, 0xD4), 0.0),
            (light ? Argb(0x38, 0x05, 0x96, 0x69) : Argb(0x6C, 0x10, 0xB9, 0x81), 0.52),
            (light ? Argb(0x42, 0x04, 0x78, 0x57) : Argb(0x85, 0x05, 0x96, 0x69), 1.0));

        var rowWash1 = light
            ? FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x24, 0x05, 0x96, 0x69), 0.0),
                (Argb(0x28, 0x10, 0xB9, 0x81), 0.36),
                (Argb(0x20, 0x0D, 0x94, 0x88), 0.70),
                (Argb(0x05, 0x0D, 0x94, 0x88), 1.0))
            : FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x40, 0x05, 0x96, 0x69), 0.0),
                (Argb(0x46, 0x10, 0xB9, 0x81), 0.34),
                (Argb(0x38, 0x2D, 0xD4, 0xBF), 0.68),
                (Argb(0x06, 0x2D, 0xD4, 0xBF), 1.0));

        var sweep1 = FreezeRadial(new Point(0.5, 0.5), 0.50, 0.50,
            (light ? Argb(0x44, 0x0D, 0x94, 0x88) : Argb(0x66, 0x99, 0xF6, 0xE4), 0.0),
            (light ? Argb(0x20, 0x10, 0xB9, 0x81) : Argb(0x2A, 0x2D, 0xD4, 0xBF), 0.48),
            (Argb(0x00, 0x2D, 0xD4, 0xBF), 1.0));

        var sweep2 = FreezeRadial(new Point(0.5, 0.5), 0.50, 0.50,
            (light ? Argb(0x3A, 0x05, 0x96, 0x69) : Argb(0x5C, 0x34, 0xD3, 0x99), 0.0),
            (light ? Argb(0x1C, 0x04, 0x78, 0x57) : Argb(0x24, 0x10, 0xB9, 0x81), 0.52),
            (Argb(0x00, 0x10, 0xB9, 0x81), 1.0));

        return FinishPalette(
            tier: ModelTierKind.GptPersist,
            light: light,
            particles: particles,
            coreColor: coreColor,
            haloFadeRgb: fadeTint,
            pillWash1: pillWash1,
            pillWash2: pillWash2,
            pillWash3: pillWash3,
            orbWash1: orbWash1,
            orbWash2: null,
            rowWash1: rowWash1,
            rowWash2: pillWash2,
            sweep1: sweep1,
            sweep2: sweep2,
            textBaseStops: light
                ? [Rgb(0x1D, 0x1D, 0x1F), Rgb(0x11, 0x5E, 0x59), Rgb(0x1D, 0x1D, 0x1F), Rgb(0x06, 0x5F, 0x46), Rgb(0x1D, 0x1D, 0x1F)]
                : [Rgb(0xF4, 0xFF, 0xFD), Rgb(0xCC, 0xFB, 0xF1), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xD1, 0xFA, 0xE5), Rgb(0xF4, 0xFF, 0xFD)],
            textEffortStops: light
                ? [Rgb(0x04, 0x78, 0x57), Rgb(0x0D, 0x94, 0x88), Rgb(0x06, 0x5F, 0x46), Rgb(0x0F, 0x76, 0x6E), Rgb(0x04, 0x78, 0x57)]
                : [Rgb(0xF0, 0xFD, 0xFA), Rgb(0x5E, 0xEA, 0xD4), Rgb(0xFF, 0xFF, 0xFF), Rgb(0x6E, 0xE7, 0xB7), Rgb(0x2D, 0xD4, 0xBF), Rgb(0xF0, 0xFD, 0xFA)],
            sepColor: light ? Rgb(0x0D, 0x94, 0x88) : Rgb(0x5E, 0xEA, 0xD4),
            subColor: light ? Argb(0xB8, 0x11, 0x5E, 0x59) : Argb(0xD6, 0xCC, 0xFB, 0xF1),
            phaseBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x34, 0x05, 0x96, 0x69), 0.0), (Argb(0x28, 0x0D, 0x94, 0x88), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x90, 0x05, 0x96, 0x69), 0.0), (Argb(0x66, 0x2D, 0xD4, 0xBF), 1.0)),
            phaseFg: light ? Rgb(0x11, 0x5E, 0x59) : Rgb(0xEC, 0xFE, 0xFF),
            headerBadgeBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x2A, 0x05, 0x96, 0x69), 0.0), (Argb(0x22, 0x0D, 0x94, 0x88), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x70, 0x05, 0x96, 0x69), 0.0), (Argb(0x57, 0x2D, 0xD4, 0xBF), 1.0)),
            headerBadgeFg: light ? Rgb(0x11, 0x5E, 0x59) : Rgb(0xEC, 0xFE, 0xFF),
            contextTube: light
                ? FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0x2D, 0xD4, 0xBF), 0.0), (Rgb(0x05, 0x96, 0x69), 1.0))
                : FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xEC, 0xFE, 0xFF), 0.0), (Rgb(0x2D, 0xD4, 0xBF), 1.0)),
            dotCore: light ? Rgb(0x0D, 0x94, 0x88) : Rgb(0xCC, 0xFB, 0xF1),
            dotHalo: light ? Rgb(0x05, 0x96, 0x69) : Rgb(0x2D, 0xD4, 0xBF),
            dotSecondary: light ? Rgb(0x0F, 0x76, 0x6E) : Rgb(0x5E, 0xEA, 0xD4),
            spinnerTail: light ? Rgb(0x04, 0x78, 0x57) : Rgb(0x05, 0x96, 0x69),
            spinnerMid: light ? Rgb(0x0D, 0x94, 0x88) : Rgb(0x2D, 0xD4, 0xBF),
            spinnerHead: light ? Rgb(0x0F, 0x76, 0x6E) : Rgb(0x99, 0xF6, 0xE4),
            spinnerTrack: light ? Argb(0x3D, 0x0D, 0x94, 0x88) : Argb(0x4D, 0x2D, 0xD4, 0xBF),
            spinnerCount: light ? Rgb(0x11, 0x5E, 0x59) : Rgb(0xEC, 0xFE, 0xFF));
    }

    private static ModelTierPalette BuildGptUltra(bool light)
    {
        Color[] particles = light
            ? [Rgb(0x43, 0x38, 0xCA), Rgb(0x6D, 0x28, 0xD9), Rgb(0x7C, 0x3A, 0xED), Rgb(0x4F, 0x46, 0xE5), Rgb(0x25, 0x63, 0xEB)]
            : [Rgb(0xFF, 0xFF, 0xFF), Rgb(0xF5, 0xF3, 0xFF), Rgb(0xDD, 0xD6, 0xFE), Rgb(0xA7, 0x8B, 0xFA), Rgb(0x93, 0xC5, 0xFD)];

        var coreColor = Rgb(0xFF, 0xFF, 0xFF);
        var fadeTint = light ? Rgb(0x7C, 0x3A, 0xED) : Rgb(0x8B, 0x5C, 0xF6);

        var pillWash1 = light
            ? FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x2A, 0x31, 0x46, 0xFF), 0.0),
                (Argb(0x28, 0x7C, 0x3A, 0xED), 0.42),
                (Argb(0x24, 0xA8, 0x55, 0xF7), 0.72),
                (Argb(0x1C, 0x25, 0x63, 0xEB), 1.0))
            : FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x52, 0x31, 0x46, 0xFF), 0.0),
                (Argb(0x4E, 0x7C, 0x5C, 0xFF), 0.38),
                (Argb(0x4A, 0xC0, 0x84, 0xFC), 0.68),
                (Argb(0x36, 0x67, 0xB7, 0xFF), 1.0));

        var pillWash2 = FreezeRadial(new Point(0.18, 0.56), 0.66, 1.35,
            (light ? Argb(0x2C, 0x43, 0x38, 0xCA) : Argb(0x76, 0x31, 0x46, 0xFF), 0.0),
            (Argb(0x00, 0x31, 0x46, 0xFF), 0.76));

        var pillWash3 = FreezeRadial(new Point(0.62, 0.44), 0.68, 1.32,
            (light ? Argb(0x2A, 0x7C, 0x3A, 0xED) : Argb(0x70, 0x8B, 0x5C, 0xF6), 0.0),
            (light ? Argb(0x16, 0xA8, 0x55, 0xF7) : Argb(0x44, 0xC0, 0x84, 0xFC), 0.52),
            (Argb(0x00, 0xC0, 0x84, 0xFC), 0.82));

        var orbWash1 = FreezeRadial(new Point(0.28, 0.26), 0.88, 0.88,
            (light ? Argb(0x38, 0xA8, 0x55, 0xF7) : Argb(0x75, 0xC0, 0x84, 0xFC), 0.0),
            (light ? Argb(0x38, 0x7C, 0x3A, 0xED) : Argb(0x70, 0x7C, 0x5C, 0xFF), 0.45),
            (light ? Argb(0x44, 0x43, 0x38, 0xCA) : Argb(0x80, 0x31, 0x46, 0xFF), 1.0));

        var rowWash1 = light
            ? FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x28, 0x43, 0x38, 0xCA), 0.0),
                (Argb(0x22, 0x7C, 0x3A, 0xED), 0.52),
                (Argb(0x05, 0xA8, 0x55, 0xF7), 1.0))
            : FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x52, 0x31, 0x46, 0xFF), 0.0),
                (Argb(0x42, 0x7C, 0x5C, 0xFF), 0.48),
                (Argb(0x28, 0xC0, 0x84, 0xFC), 0.76),
                (Argb(0x06, 0xC0, 0x84, 0xFC), 1.0));

        var sweep1 = light
            ? FreezeLinear(new Point(0, 0.45), new Point(1, 0.55),
                (Argb(0x00, 0x7C, 0x3A, 0xED), 0.0),
                (Argb(0x24, 0x7C, 0x3A, 0xED), 0.24),
                (Argb(0x52, 0xFF, 0xFF, 0xFF), 0.48),
                (Argb(0x2A, 0x25, 0x63, 0xEB), 0.68),
                (Argb(0x00, 0x25, 0x63, 0xEB), 1.0))
            : FreezeLinear(new Point(0, 0.45), new Point(1, 0.55),
                (Argb(0x00, 0x8B, 0x5C, 0xF6), 0.0),
                (Argb(0x30, 0x8B, 0x5C, 0xF6), 0.24),
                (Argb(0x68, 0xF3, 0xE8, 0xFF), 0.48),
                (Argb(0x44, 0x93, 0xC5, 0xFD), 0.68),
                (Argb(0x00, 0x93, 0xC5, 0xFD), 1.0));

        return FinishPalette(
            tier: ModelTierKind.GptUltra,
            light: light,
            particles: particles,
            coreColor: coreColor,
            haloFadeRgb: fadeTint,
            pillWash1: pillWash1,
            pillWash2: pillWash2,
            pillWash3: pillWash3,
            orbWash1: orbWash1,
            orbWash2: null,
            rowWash1: rowWash1,
            rowWash2: pillWash2,
            sweep1: sweep1,
            sweep2: null,
            textBaseStops: light
                ? [Rgb(0x1D, 0x1D, 0x1F), Rgb(0x3B, 0x07, 0x64), Rgb(0x1D, 0x1D, 0x1F), Rgb(0x31, 0x2E, 0x81), Rgb(0x1D, 0x1D, 0x1F)]
                : [Rgb(0xFA, 0xF8, 0xFF), Rgb(0xED, 0xE9, 0xFE), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xE0, 0xE7, 0xFF), Rgb(0xFA, 0xF8, 0xFF)],
            textEffortStops: light
                ? [Rgb(0x43, 0x38, 0xCA), Rgb(0x7C, 0x3A, 0xED), Rgb(0x5B, 0x21, 0xB6), Rgb(0x25, 0x63, 0xEB), Rgb(0x43, 0x38, 0xCA)]
                : [Rgb(0xF3, 0xE8, 0xFF), Rgb(0xC4, 0xB5, 0xFD), Rgb(0xFF, 0xFF, 0xFF), Rgb(0x93, 0xC5, 0xFD), Rgb(0xC0, 0x84, 0xFC), Rgb(0xF3, 0xE8, 0xFF)],
            sepColor: light ? Rgb(0x7C, 0x3A, 0xED) : Rgb(0xC4, 0xB5, 0xFD),
            subColor: light ? Argb(0xB8, 0x3B, 0x07, 0x64) : Argb(0xD6, 0xED, 0xE9, 0xFE),
            phaseBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x36, 0x4F, 0x46, 0xE5), 0.0), (Argb(0x2C, 0x93, 0x33, 0xEA), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x94, 0x4F, 0x46, 0xE5), 0.0), (Argb(0x70, 0xA8, 0x55, 0xF7), 1.0)),
            phaseFg: light ? Rgb(0x4C, 0x1D, 0x95) : Rgb(0xF5, 0xF3, 0xFF),
            headerBadgeBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x2C, 0x4F, 0x46, 0xE5), 0.0), (Argb(0x24, 0x93, 0x33, 0xEA), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x75, 0x4F, 0x46, 0xE5), 0.0), (Argb(0x5C, 0xA8, 0x55, 0xF7), 1.0)),
            headerBadgeFg: light ? Rgb(0x3B, 0x07, 0x64) : Rgb(0xF3, 0xE8, 0xFF),
            contextTube: light
                ? FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xA7, 0x8B, 0xFA), 0.0), (Rgb(0x6D, 0x28, 0xD9), 1.0))
                : FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xF3, 0xE8, 0xFF), 0.0), (Rgb(0xA7, 0x8B, 0xFA), 1.0)),
            dotCore: light ? Rgb(0x7C, 0x3A, 0xED) : Rgb(0xE9, 0xD5, 0xFF),
            dotHalo: light ? Rgb(0x6D, 0x28, 0xD9) : Rgb(0xC0, 0x84, 0xFC),
            dotSecondary: light ? Rgb(0x43, 0x38, 0xCA) : Rgb(0x63, 0x66, 0xF1),
            spinnerTail: light ? Rgb(0x43, 0x38, 0xCA) : Rgb(0x4F, 0x46, 0xE5),
            spinnerMid: light ? Rgb(0x7C, 0x3A, 0xED) : Rgb(0xA8, 0x55, 0xF7),
            spinnerHead: light ? Rgb(0x6D, 0x28, 0xD9) : Rgb(0xE9, 0xD5, 0xFF),
            spinnerTrack: light ? Argb(0x3D, 0x7C, 0x3A, 0xED) : Argb(0x52, 0xA7, 0x8B, 0xFA),
            spinnerCount: light ? Rgb(0x3B, 0x07, 0x64) : Rgb(0xF5, 0xF3, 0xFF));
    }

    private static ModelTierPalette BuildGptMax(bool light)
    {
        Color[] particles = light
            ? [Rgb(0xB4, 0x53, 0x09), Rgb(0xD9, 0x77, 0x06), Rgb(0xEA, 0x58, 0x0C), Rgb(0xE1, 0x1D, 0x48), Rgb(0xCA, 0x8A, 0x04)]
            : [Rgb(0xFF, 0xFB, 0xEB), Rgb(0xFE, 0xF3, 0xC7), Rgb(0xFD, 0xE6, 0x8A), Rgb(0xFB, 0xBF, 0x24), Rgb(0xFD, 0xA4, 0xAF)];

        var coreColor = light ? Rgb(0xFF, 0xFB, 0xEB) : Rgb(0xFF, 0xFB, 0xEB);
        var fadeTint = light ? Rgb(0xD9, 0x77, 0x06) : Rgb(0xF5, 0x9E, 0x0B);

        var pillWash1 = light
            ? FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x2A, 0xD9, 0x77, 0x06), 0.0),
                (Argb(0x22, 0xF5, 0x9E, 0x0B), 0.44),
                (Argb(0x24, 0xE1, 0x1D, 0x48), 0.78),
                (Argb(0x26, 0xD9, 0x77, 0x06), 1.0))
            : FreezeLinear(new Point(0, 0.2), new Point(1, 0.8),
                (Argb(0x4C, 0xD9, 0x77, 0x06), 0.0),
                (Argb(0x36, 0xFD, 0xE6, 0x8A), 0.44),
                (Argb(0x46, 0xFB, 0x71, 0x85), 0.78),
                (Argb(0x4A, 0xF5, 0x9E, 0x0B), 1.0));

        var pillWash2 = FreezeRadial(new Point(0.22, 0.48), 0.58, 1.30,
            (light ? Argb(0x2C, 0xD9, 0x77, 0x06) : Argb(0x66, 0xF5, 0x9E, 0x0B), 0.0),
            (Argb(0x00, 0xF5, 0x9E, 0x0B), 0.76));

        var pillWash3 = FreezeRadial(new Point(0.78, 0.54), 0.60, 1.26,
            (light ? Argb(0x24, 0xE1, 0x1D, 0x48) : Argb(0x57, 0xFB, 0x71, 0x85), 0.0),
            (Argb(0x00, 0xFB, 0x71, 0x85), 0.74));

        var orbWash1 = FreezeRadial(new Point(0.28, 0.24), 0.88, 0.88,
            (light ? Argb(0x36, 0xFB, 0xBF, 0x24) : Argb(0x6C, 0xFD, 0xE6, 0x8A), 0.0),
            (light ? Argb(0x3C, 0xD9, 0x77, 0x06) : Argb(0x76, 0xF5, 0x9E, 0x0B), 0.48),
            (light ? Argb(0x36, 0xE1, 0x1D, 0x48) : Argb(0x6C, 0xF4, 0x3F, 0x5E), 1.0));

        var rowWash1 = light
            ? FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x26, 0xD9, 0x77, 0x06), 0.0),
                (Argb(0x1E, 0xF5, 0x9E, 0x0B), 0.44),
                (Argb(0x20, 0xE1, 0x1D, 0x48), 0.76),
                (Argb(0x05, 0xE1, 0x1D, 0x48), 1.0))
            : FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x46, 0xD9, 0x77, 0x06), 0.0),
                (Argb(0x32, 0xFD, 0xE6, 0x8A), 0.44),
                (Argb(0x3A, 0xFB, 0x71, 0x85), 0.76),
                (Argb(0x06, 0xFB, 0x71, 0x85), 1.0));

        var sweep1 = light
            ? FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x00, 0xD9, 0x77, 0x06), 0.0),
                (Argb(0x34, 0xD9, 0x77, 0x06), 0.24),
                (Argb(0x6A, 0xFF, 0xFB, 0xEB), 0.48),
                (Argb(0x34, 0xE1, 0x1D, 0x48), 0.68),
                (Argb(0x00, 0xE1, 0x1D, 0x48), 1.0))
            : FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
                (Argb(0x00, 0xF5, 0x9E, 0x0B), 0.0),
                (Argb(0x4E, 0xF5, 0x9E, 0x0B), 0.24),
                (Argb(0x9E, 0xFF, 0xFB, 0xEB), 0.48),
                (Argb(0x62, 0xFB, 0x71, 0x85), 0.68),
                (Argb(0x00, 0xFB, 0x71, 0x85), 1.0));

        return FinishPalette(
            tier: ModelTierKind.GptMax,
            light: light,
            particles: particles,
            coreColor: coreColor,
            haloFadeRgb: fadeTint,
            pillWash1: pillWash1,
            pillWash2: pillWash2,
            pillWash3: pillWash3,
            orbWash1: orbWash1,
            orbWash2: null,
            rowWash1: rowWash1,
            rowWash2: pillWash2,
            sweep1: sweep1,
            sweep2: null,
            textBaseStops: light
                ? [Rgb(0x1D, 0x1D, 0x1F), Rgb(0x78, 0x35, 0x0F), Rgb(0x1D, 0x1D, 0x1F), Rgb(0x88, 0x13, 0x37), Rgb(0x1D, 0x1D, 0x1F)]
                : [Rgb(0xFF, 0xFD, 0xF7), Rgb(0xFE, 0xF3, 0xC7), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xFF, 0xE4, 0xE6), Rgb(0xFF, 0xFD, 0xF7)],
            textEffortStops: light
                ? [Rgb(0xB4, 0x53, 0x09), Rgb(0xD9, 0x77, 0x06), Rgb(0x92, 0x40, 0x0E), Rgb(0xBE, 0x12, 0x3C), Rgb(0xB4, 0x53, 0x09)]
                : [Rgb(0xFF, 0xFB, 0xEB), Rgb(0xFD, 0xE6, 0x8A), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xFD, 0xA4, 0xAF), Rgb(0xFB, 0xBF, 0x24), Rgb(0xFF, 0xFB, 0xEB)],
            sepColor: light ? Rgb(0xD9, 0x77, 0x06) : Rgb(0xFC, 0xD3, 0x4D),
            subColor: light ? Argb(0xB8, 0x78, 0x35, 0x0F) : Argb(0xD8, 0xFE, 0xF3, 0xC7),
            phaseBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x36, 0xD9, 0x77, 0x06), 0.0), (Argb(0x28, 0xE1, 0x1D, 0x48), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x94, 0xD9, 0x77, 0x06), 0.0), (Argb(0x66, 0xF4, 0x3F, 0x5E), 1.0)),
            phaseFg: light ? Rgb(0x92, 0x40, 0x0E) : Rgb(0xFF, 0xFB, 0xEB),
            headerBadgeBg: light
                ? FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x2C, 0xD9, 0x77, 0x06), 0.0), (Argb(0x22, 0xE1, 0x1D, 0x48), 1.0))
                : FreezeLinear(new Point(0, 0), new Point(1, 1), (Argb(0x75, 0xD9, 0x77, 0x06), 0.0), (Argb(0x57, 0xF4, 0x3F, 0x5E), 1.0)),
            headerBadgeFg: light ? Rgb(0x78, 0x35, 0x0F) : Rgb(0xFF, 0xFB, 0xEB),
            contextTube: light
                ? FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xFB, 0xBF, 0x24), 0.0), (Rgb(0xD9, 0x77, 0x06), 1.0))
                : FreezeLinear(new Point(0.5, 0), new Point(0.5, 1), (Rgb(0xFF, 0xFB, 0xEB), 0.0), (Rgb(0xFB, 0xBF, 0x24), 1.0)),
            dotCore: light ? Rgb(0xD9, 0x77, 0x06) : Rgb(0xFE, 0xF3, 0xC7),
            dotHalo: light ? Rgb(0xF5, 0x9E, 0x0B) : Rgb(0xFD, 0xE6, 0x8A),
            dotSecondary: light ? Rgb(0xE1, 0x1D, 0x48) : Rgb(0xFB, 0x71, 0x85),
            spinnerTail: light ? Rgb(0xE1, 0x1D, 0x48) : Rgb(0xFB, 0x71, 0x85),
            spinnerMid: light ? Rgb(0xD9, 0x77, 0x06) : Rgb(0xF5, 0x9E, 0x0B),
            spinnerHead: light ? Rgb(0xB4, 0x53, 0x09) : Rgb(0xFD, 0xE6, 0x8A),
            spinnerTrack: light ? Argb(0x3D, 0xD9, 0x77, 0x06) : Argb(0x52, 0xFB, 0xBF, 0x24),
            spinnerCount: light ? Rgb(0x78, 0x35, 0x0F) : Rgb(0xFF, 0xFB, 0xEB));
    }

    private static ModelTierPalette FinishPalette(
        ModelTierKind tier,
        bool light,
        Color[] particles,
        Color coreColor,
        Color haloFadeRgb,
        Brush pillWash1,
        Brush? pillWash2,
        Brush? pillWash3,
        Brush orbWash1,
        Brush? orbWash2,
        Brush rowWash1,
        Brush? rowWash2,
        Brush sweep1,
        Brush? sweep2,
        Color[] textBaseStops,
        Color[] textEffortStops,
        Color sepColor,
        Color subColor,
        Brush phaseBg,
        Color phaseFg,
        Brush headerBadgeBg,
        Color headerBadgeFg,
        Brush contextTube,
        Color dotCore,
        Color dotHalo,
        Color dotSecondary,
        Color spinnerTail,
        Color spinnerMid,
        Color spinnerHead,
        Color spinnerTrack,
        Color spinnerCount)
    {
        var brushes = new SolidColorBrush[particles.Length];
        var halos = new RadialGradientBrush[particles.Length];
        var pens = new Pen[particles.Length];
        for (var i = 0; i < particles.Length; i++)
        {
            var c = particles[i];
            brushes[i] = FreezeSolid(c);
            halos[i] = FreezeRadial(new Point(0.5, 0.5), 0.5, 0.5,
                (light ? Argb(0xEA, c.R, c.G, c.B) : Argb(0xF5, coreColor.R, coreColor.G, coreColor.B), 0.0),
                (Argb(light ? (byte)0xB0 : (byte)0xDC, c.R, c.G, c.B), 0.36),
                (Argb(0x00, haloFadeRgb.R, haloFadeRgb.G, haloFadeRgb.B), 1.0));
            var p = new Pen(brushes[i], 0.85) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            pens[i] = p;
        }

        var specPen = new Pen(FreezeSolid(light ? Argb(0xA6, 0xFF, 0xFF, 0xFF) : Argb(0xC8, 0xFF, 0xFF, 0xFF)), 0.65);
        specPen.Freeze();

        var linkPen = new Pen(FreezeSolid(light ? Argb(0x6E, particles[1].R, particles[1].G, particles[1].B) : Argb(0x68, particles[2].R, particles[2].G, particles[2].B)), 0.72)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        linkPen.Freeze();

        var prismNeedle = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, particles[3].R, particles[3].G, particles[3].B), 0.0),
            (particles[2], 0.32),
            (coreColor, 0.50),
            (particles[4], 0.68),
            (Argb(0x00, particles[4].R, particles[4].G, particles[4].B), 1.0));

        var persistWake = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, particles[2].R, particles[2].G, particles[2].B), 0.0),
            (particles[2], 0.72),
            (coreColor, 1.0));

        var persistCrescent = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, particles[3].R, particles[3].G, particles[3].B), 0.0),
            (particles[2], 0.44),
            (coreColor, 0.74),
            (Argb(0x00, particles[2].R, particles[2].G, particles[2].B), 1.0));

        var maxStreak = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, 0xFB, 0x71, 0x85), 0.0),
            (particles[3], 0.55),
            (coreColor, 1.0));

        var maxSolarHalo = FreezeRadial(new Point(0.5, 0.5), 0.5, 0.5,
            (Rgb(0xFF, 0xFF, 0xFF), 0.0),
            (light ? Rgb(0xFB, 0xBF, 0x24) : Rgb(0xFD, 0xE6, 0x8A), 0.30),
            (particles[3], 0.62),
            (Argb(0x00, 0xF5, 0x9E, 0x0B), 1.0));

        var maxRoseHalo = FreezeRadial(new Point(0.5, 0.5), 0.5, 0.5,
            (light ? Rgb(0xFF, 0xE4, 0xE6) : Rgb(0xFF, 0xF1, 0xF2), 0.0),
            (light ? Rgb(0xE1, 0x1D, 0x48) : Rgb(0xFD, 0xA4, 0xAF), 0.38),
            (Argb(0x59, 0xF5, 0x9E, 0x0B), 0.70),
            (Argb(0x00, 0xFB, 0x71, 0x85), 1.0));

        var phaseGlint = FreezeLinear(new Point(0, 0.5), new Point(1, 0.5),
            (Argb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
            (light ? Argb(0x66, 0xFF, 0xFF, 0xFF) : Argb(0x54, 0xFF, 0xFF, 0xFF), 0.50),
            (Argb(0x00, 0xFF, 0xFF, 0xFF), 1.0));

        var dotHaloBrush = FreezeRadial(new Point(0.5, 0.5), 0.5, 0.5,
            (Argb(light ? (byte)0x88 : (byte)0xA4, dotHalo.R, dotHalo.G, dotHalo.B), 0.0),
            (Argb(light ? (byte)0x38 : (byte)0x42, dotSecondary.R, dotSecondary.G, dotSecondary.B), 0.55),
            (Argb(0x00, dotSecondary.R, dotSecondary.G, dotSecondary.B), 1.0));

        var dotRingPen = new Pen(FreezeSolid(Argb(0xE6, dotSecondary.R, dotSecondary.G, dotSecondary.B)), 1.1);
        dotRingPen.Freeze();

        var dotCrossPen = new Pen(FreezeSolid(Argb(0xF0, dotCore.R, dotCore.G, dotCore.B)), 0.90)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dotCrossPen.Freeze();

        return new ModelTierPalette
        {
            Tier = tier,
            IsLight = light,
            ParticleColors = particles,
            ParticleBrushes = brushes,
            ParticleHaloBrushes = halos,
            ParticleThinPens = pens,
            CoreWhiteBrush = FreezeSolid(coreColor),
            SpecularEdgePen = specPen,
            SoftLinkPen = linkPen,
            PrismNeedleBrush = prismNeedle,
            PersistWakeBrush = persistWake,
            PersistCrescentBrush = persistCrescent,
            MaxStreakBrush = maxStreak,
            MaxSolarHaloBrush = maxSolarHalo,
            MaxRoseHaloBrush = maxRoseHalo,
            PillWashPrimary = pillWash1,
            PillWashSecondary = pillWash2,
            PillWashTertiary = pillWash3,
            OrbWashPrimary = orbWash1,
            OrbWashSecondary = orbWash2,
            RowWashPrimary = rowWash1,
            RowWashSecondary = rowWash2,
            SweepPrimary = sweep1,
            SweepSecondary = sweep2,
            TextBaseStops = textBaseStops,
            TextEffortStops = textEffortStops,
            SeparatorBrush = FreezeSolid(sepColor),
            SubtitleBrush = FreezeSolid(subColor),
            PhasePillBackground = phaseBg,
            PhasePillForeground = FreezeSolid(phaseFg),
            HeaderBadgeBackground = headerBadgeBg,
            HeaderBadgeForeground = FreezeSolid(headerBadgeFg),
            ContextTubeBrush = contextTube,
            PhaseGlintBrush = phaseGlint,
            IconWellBackground = FreezeSolid(light ? Argb(0xCC, 0xFF, 0xFF, 0xFF) : Argb(0xD6, 0x06, 0x08, 0x0D)),
            DotFlareCore = dotCore,
            DotFlareHalo = dotHalo,
            DotFlareSecondary = dotSecondary,
            DotHaloBrush = dotHaloBrush,
            DotRingPen = dotRingPen,
            DotFlareCrossPen = dotCrossPen,
            SpinnerTail = spinnerTail,
            SpinnerMid = spinnerMid,
            SpinnerHead = spinnerHead,
            SpinnerTrack = spinnerTrack,
            SpinnerCount = spinnerCount,
        };
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    private static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);

    private static SolidColorBrush FreezeSolid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeLinear(Point start, Point end, params (Color Color, double Offset)[] stops)
    {
        var col = new GradientStopCollection(stops.Length);
        for (var i = 0; i < stops.Length; i++)
            col.Add(new GradientStop(stops[i].Color, stops[i].Offset));
        var b = new LinearGradientBrush(col, start, end);
        b.Freeze();
        return b;
    }

    private static RadialGradientBrush FreezeRadial(Point center, double rx, double ry, params (Color Color, double Offset)[] stops)
    {
        var col = new GradientStopCollection(stops.Length);
        for (var i = 0; i < stops.Length; i++)
            col.Add(new GradientStop(stops[i].Color, stops[i].Offset));
        var b = new RadialGradientBrush(col)
        {
            Center = center,
            GradientOrigin = center,
            RadiusX = rx,
            RadiusY = ry,
        };
        b.Freeze();
        return b;
    }
}
