using Shima.Core;

namespace Shima.Plugins;

/// <summary>
/// Per-window quota snapshot for a tracked Codex account (active or cached standby).
/// <see cref="IsReset"/> is true when a standby account's reset boundary has elapsed offline
/// and effective remaining quota has been projected to 100%.
/// </summary>
internal sealed record CodexAccountWindowSnapshot(
    string Key,
    int? DurationMinutes,
    double? RemainingPercent,
    DateTimeOffset? ResetsAt,
    double? BurnRatePercentPerHour = null,
    TimeSpan? EstimatedDepletion = null,
    bool IsReset = false);

/// <summary>
/// Privacy-safe tracked Codex account entry exposed to Stage 2 UI (card switcher &amp; Settings).
/// Keyed exclusively by a per-install salted HMAC-SHA256 16-hex identifier; never carries emails or raw IDs.
/// </summary>
internal sealed record CodexAccountEntry(
    string AccountKey,
    int Index,
    string? Alias,
    string? PlanType,
    bool IsActive,
    bool IsHidden,
    bool IsCachedStandby,
    DateTimeOffset LastObservedAt,
    IReadOnlyList<CodexAccountWindowSnapshot> Windows)
{
    public IReadOnlyList<CodexAccountWindowSnapshot> Windows { get; init; } = Windows ?? [];

    internal string DisplayLabel =>
        !string.IsNullOrWhiteSpace(Alias) ? Alias : Loc.Island.AgyAccountShort(Index);
}

/// <summary>
/// Privacy-safe local Codex session telemetry snapshot mirroring AGY usage &amp; context models.
/// Never contains user prompts, conversation titles, or workspace paths.
/// </summary>
internal sealed record CodexTelemetrySnapshot(
    string? ActiveModelName,
    string? ActiveModelShortName,
    IReadOnlyList<AgyModelUsage> TopModels,
    IReadOnlyList<AgyRunningConversation> Running,
    IReadOnlyList<AgyRunningTaskInfo> RunningTasks,
    long ObservedAtMs)
{
    internal static readonly CodexTelemetrySnapshot Empty = new(
        ActiveModelName: null,
        ActiveModelShortName: null,
        TopModels: [],
        Running: [],
        RunningTasks: [],
        ObservedAtMs: 0L);

    public IReadOnlyList<AgyModelUsage> TopModels { get; init; } = TopModels ?? [];
    public IReadOnlyList<AgyRunningConversation> Running { get; init; } = Running ?? [];
    public IReadOnlyList<AgyRunningTaskInfo> RunningTasks { get; init; } = RunningTasks ?? [];
}

/// <summary>
/// Combined multi-account quota + local telemetry snapshot for Stage 2 UI parity.
/// </summary>
internal sealed record CodexMultiAccountSnapshot(
    string? ActiveAccountKey,
    IReadOnlyList<CodexAccountEntry> VisibleAccounts,
    IReadOnlyList<CodexAccountEntry> AllAccounts,
    CodexTelemetrySnapshot Telemetry)
{
    public IReadOnlyList<CodexAccountEntry> VisibleAccounts { get; init; } = VisibleAccounts ?? [];
    public IReadOnlyList<CodexAccountEntry> AllAccounts { get; init; } = AllAccounts ?? [];
    public CodexTelemetrySnapshot Telemetry { get; init; } = Telemetry ?? CodexTelemetrySnapshot.Empty;

    internal CodexAccountEntry? ActiveAccount
    {
        get
        {
            if (!string.IsNullOrEmpty(ActiveAccountKey))
            {
                for (var i = 0; i < VisibleAccounts.Count; i++)
                {
                    if (string.Equals(VisibleAccounts[i].AccountKey, ActiveAccountKey, StringComparison.Ordinal))
                        return VisibleAccounts[i];
                }
            }

            for (var i = 0; i < VisibleAccounts.Count; i++)
            {
                if (VisibleAccounts[i].IsActive)
                    return VisibleAccounts[i];
            }

            return VisibleAccounts.Count > 0 ? VisibleAccounts[0] : null;
        }
    }
}

/// <summary>
/// Privacy-safe account descriptor for Settings UI account management (inline alias, active badge,
/// quota summary, hide/restore). Never carries email addresses or file paths.
/// </summary>
internal sealed record CodexSettingsAccountItem(
    string Key,
    int Index,
    string Alias,
    bool IsActive,
    bool IsHidden,
    string QuotaSummary,
    DateTimeOffset? LastObservedAt);

/// <summary>
/// Internal passive rate-limit observation extracted read-only from Codex session JSONL logs
/// for multi-account standby seeding without exposing raw account IDs.
/// </summary>
internal sealed record CodexPassiveRateLimitObservation(
    string RawAccountKey,
    string? PlanType,
    IReadOnlyList<CodexAccountWindowSnapshot> Windows,
    DateTimeOffset ObservedAt,
    string? LegacyAccountKey = null,
    bool IsInitialBackfill = true);
