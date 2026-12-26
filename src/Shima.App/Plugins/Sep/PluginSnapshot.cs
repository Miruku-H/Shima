using System.Collections.Immutable;

namespace Shima.Plugins;

internal enum QuotaStatus
{
    Ok,
    Low,
    Exhausted,
    Recovered,
    Connecting,
    Disconnected,
    Failed,
    Missing,
    Stale,
    Expired
}

internal sealed record QuotaWindowData(
    string Key,
    string Label,
    int? WindowMinutes,
    double? RemainingPercent,
    DateTimeOffset? ResetsAtUtc,
    double? BurnRatePctPerHour = null,
    DateTimeOffset? EstimatedDepletionUtc = null);

internal sealed record QuotaCardData(
    QuotaStatus Status,
    bool IsSample,
    DateTimeOffset SyncedAtUtc,
    ImmutableArray<QuotaWindowData> Windows,
    string? AccountKey = null,
    string? PlanType = null,
    string? LegacyAccountKey = null)
{
    public bool Equals(QuotaCardData? other) =>
        other is not null &&
        Status == other.Status &&
        IsSample == other.IsSample &&
        SyncedAtUtc == other.SyncedAtUtc &&
        string.Equals(AccountKey, other.AccountKey, StringComparison.Ordinal) &&
        string.Equals(PlanType, other.PlanType, StringComparison.Ordinal) &&
        string.Equals(LegacyAccountKey, other.LegacyAccountKey, StringComparison.Ordinal) &&
        Windows.SequenceEqual(other.Windows);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Status);
        hash.Add(IsSample);
        hash.Add(SyncedAtUtc);
        hash.Add(AccountKey, StringComparer.Ordinal);
        hash.Add(PlanType, StringComparer.Ordinal);
        hash.Add(LegacyAccountKey, StringComparer.Ordinal);
        foreach (var window in Windows) hash.Add(window);
        return hash.ToHashCode();
    }

    internal bool SameContent(QuotaCardData? other) =>
        other is not null &&
        Status == other.Status &&
        IsSample == other.IsSample &&
        string.Equals(AccountKey, other.AccountKey, StringComparison.Ordinal) &&
        string.Equals(PlanType, other.PlanType, StringComparison.Ordinal) &&
        string.Equals(LegacyAccountKey, other.LegacyAccountKey, StringComparison.Ordinal) &&
        Windows.SequenceEqual(other.Windows);
}

internal sealed record PluginManifest(string Id, string Version, ImmutableArray<string> Slots, ImmutableArray<string> Actions);
internal sealed record PluginSnapshot(string ActivityId, long Seq, DateTimeOffset ObservedAt, int LeaseSeconds,
    string Summary, PluginRightSplit? RightSplit, ImmutableArray<PluginBlock> Blocks, QuotaCardData? Quota = null);
internal sealed record PluginRightSplit(string Text, string Tone, double? RingValue);
internal abstract record PluginBlock;
internal sealed record PluginHeader(string Title, string? Subtitle, string? Icon, PluginBadge? Badge) : PluginBlock;
internal sealed record PluginBadge(string Text, string Tone);
internal sealed record PluginProgress(string Label, double Value, string? ValueText, string Tone) : PluginBlock;
internal sealed record PluginText(string Content, bool Muted) : PluginBlock;
internal sealed record PluginActions(ImmutableArray<PluginAction> Items) : PluginBlock;
internal sealed record PluginAction(string Id, string Label);
internal enum PluginFreshness { Fresh, Stale, Expired }
