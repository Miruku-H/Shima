using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Shima.Core;

namespace Shima.Plugins;

internal enum CodexQuotaTone
{
    Unknown,
    Ok,
    Warning,
    Critical,
}

internal enum CodexQuotaStateKind
{
    Ready,
    Sample,
    Connecting,
    Missing,
    Stale,
    Expired,
    LoginRequired,
    MissingClient,
    Unsupported,
    Paused,
    Error,
}

/// <summary>
/// Validated structured quota window supplied by Codex companion snapshots or tests.
/// A null <see cref="RemainingPercent"/> represents missing data and is never coerced to 0%.
/// </summary>
internal sealed record CodexQuotaWindowData(
    string Key,
    int? DurationMinutes,
    string? CustomLabel,
    double? RemainingPercent,
    DateTimeOffset? ResetsAt,
    string? LegacyResetText = null,
    string? ExplicitTone = null,
    double? BurnRatePercentPerHour = null,
    TimeSpan? EstimatedDepletion = null,
    bool IsRecovered = false,
    bool IsReset = false);

/// <summary>
/// Structured Codex quota payload attached to a <see cref="PluginSnapshot"/> or provided via
/// <see cref="CodexQuotaModelBuilder.StructuredDataProvider"/> so the UI never reverse-parses
/// localized strings to infer reset timestamps or burn rates.
/// </summary>
internal sealed record CodexQuotaData(
    ImmutableArray<CodexQuotaWindowData> Windows,
    DateTimeOffset? ObservedAt = null,
    string? StatusCode = null,
    bool IsSample = false)
{
    private static readonly ConditionalWeakTable<PluginSnapshot, CodexQuotaData> Attached = new();

    internal static void Attach(PluginSnapshot snapshot, CodexQuotaData data)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(data);
        Attached.AddOrUpdate(snapshot, data);
    }

    internal static bool TryGet(PluginSnapshot? snapshot, out CodexQuotaData? data)
    {
        if (snapshot is null)
        {
            data = null;
            return false;
        }

        return Attached.TryGetValue(snapshot, out data);
    }
}

internal sealed record CodexQuotaWindowModel(
    string Key,
    string Title,
    string ShortTag,
    double? RemainingPercent,
    bool IsMissing,
    bool IsExhausted,
    bool IsRecovered,
    bool IsWaitingResetRefresh,
    CodexQuotaTone Tone,
    DateTimeOffset? ResetsAt,
    string PercentText,
    string CountdownText,
    string ResetClockText,
    string? DepletionText,
    bool IsReset = false);

internal sealed record CodexModelCapsule(
    string Label,
    bool IsRunning);

internal sealed record CodexTopModelItem(
    string DisplayName,
    string TokensText,
    string RequestsText,
    bool IsActive);

internal sealed record CodexAccountTabModel(
    string AccountKey,
    string Label,
    bool IsActive,
    bool IsSelected);

internal sealed record CodexQuotaCardModel(
    string PluginId,
    string Title,
    bool IsSample,
    CodexQuotaStateKind State,
    string? StatusMessage,
    string? WarningBanner,
    string SyncText,
    DateTimeOffset? ObservedAt,
    ImmutableArray<CodexQuotaWindowModel> Windows,
    bool CanRefresh,
    bool IsDimmed,
    CodexQuotaTone OverallTone,
    string FooterText,
    string? SampleNotice,
    string? PlanType = null,
    bool IsStandbyView = false,
    string? ViewedAccountKey = null,
    ImmutableArray<CodexModelCapsule> ModelCapsules = default,
    ImmutableArray<CodexTopModelItem> TopModels = default,
    ImmutableArray<CodexAccountTabModel> Accounts = default,
    string? StandbySummaryText = null);

internal sealed record PluginCompactPeekPresentation(
    string PluginId,
    string Title,
    string? BadgeText,
    string FullSubtitle,
    string MediumSubtitle,
    string ShortSubtitle,
    string Glyph,
    string? IconPath,
    string? PackageDirectory,
    CodexQuotaTone Tone,
    bool IsDimmed,
    bool IsCodexFamily);

internal static class CodexQuotaModelBuilder
{
    /// <summary>
    /// Optional structured quota extractor wired by integration code (e.g. mapping structured fields
    /// directly from <see cref="PluginSnapshot"/> without coupling UI code to transport internals).
    /// </summary>
    internal static Func<PluginView, CodexQuotaData?>? StructuredDataProvider { get; set; }

    internal static bool IsCodexPlugin(string? pluginId) =>
        string.Equals(pluginId, CodexPackage.Id, StringComparison.Ordinal)
        || string.Equals(pluginId, QuotaSample.Id, StringComparison.Ordinal);

    internal static CodexQuotaCardModel BuildCard(
        PluginView view,
        DateTimeOffset nowUtc,
        CodexMultiAccountSnapshot? parity = null,
        string? selectedAccountKey = null)
    {
        var isSample = string.Equals(view.Id, QuotaSample.Id, StringComparison.Ordinal);
        var observed = view.EffectiveObservedAt;
        var isExpired = view.Freshness == PluginFreshness.Expired;
        var isStale = view.Freshness == PluginFreshness.Stale;
        var activeSnapshot = isExpired ? null : view.Snapshot;

        var structured = activeSnapshot is not null ? ResolveStructured(view, activeSnapshot, isSample, nowUtc) : null;
        if (structured is { IsSample: true }) isSample = true;

        var effectiveParity = !isSample && string.Equals(view.Id, CodexPackage.Id, StringComparison.Ordinal)
            ? parity
            : null;

        var (activeAccount, viewedAccount, isStandby) = ResolveViewedAccount(effectiveParity, selectedAccountKey);
        var modelCapsules = BuildModelCapsules(effectiveParity?.Telemetry);
        var topModels = !isStandby ? BuildTopModels(effectiveParity?.Telemetry) : [];
        var accountTabs = BuildAccountTabs(effectiveParity, viewedAccount);
        var standbySummary = BuildStandbySummary(effectiveParity, activeAccount, isStandby, nowUtc);
        var planType = FormatPlanType(viewedAccount?.PlanType ?? (!isStandby ? activeSnapshot?.Quota?.PlanType : null));

        ImmutableArray<CodexQuotaWindowModel> windows;
        CodexQuotaStateKind state;
        string syncText;
        DateTimeOffset? effectiveObserved;
        string? statusMessage;
        string? warningBanner = null;
        bool isDimmed;

        if (isStandby && viewedAccount is not null)
        {
            var standbyBuilder = ImmutableArray.CreateBuilder<CodexQuotaWindowModel>(viewedAccount.Windows.Count);
            foreach (var rawWindow in viewedAccount.Windows)
            {
                var projectedReset = rawWindow.IsReset
                    || (rawWindow.ResetsAt is { } rt && rt <= nowUtc && viewedAccount.LastObservedAt < rt);
                var data = new CodexQuotaWindowData(
                    Key: rawWindow.Key,
                    DurationMinutes: rawWindow.DurationMinutes,
                    CustomLabel: null,
                    RemainingPercent: projectedReset ? 100.0 : rawWindow.RemainingPercent,
                    ResetsAt: rawWindow.ResetsAt,
                    BurnRatePercentPerHour: null,
                    EstimatedDepletion: null,
                    IsRecovered: false,
                    IsReset: projectedReset);
                standbyBuilder.Add(BuildWindowModel(data, nowUtc, isStale: false));
            }

            windows = standbyBuilder.ToImmutable();
            var hasStandbyData = windows.Any(w => !w.IsMissing);
            state = hasStandbyData ? CodexQuotaStateKind.Ready : CodexQuotaStateKind.Missing;
            statusMessage = hasStandbyData ? null : Loc.Island.AgyStandbyNoCache;
            effectiveObserved = viewedAccount.LastObservedAt;
            syncText = FormatStandbySyncText(viewedAccount.LastObservedAt, nowUtc);
            isDimmed = false;
        }
        else
        {
            var windowsBuilder = ImmutableArray.CreateBuilder<CodexQuotaWindowModel>();
            if (structured is { Windows.IsDefaultOrEmpty: false })
            {
                foreach (var raw in structured.Windows)
                {
                    windowsBuilder.Add(BuildWindowModel(raw, nowUtc, isStale));
                }
            }
            else if (viewedAccount is { Windows.Count: > 0 } && !isExpired)
            {
                foreach (var rawWindow in viewedAccount.Windows)
                {
                    var data = new CodexQuotaWindowData(
                        Key: rawWindow.Key,
                        DurationMinutes: rawWindow.DurationMinutes,
                        CustomLabel: null,
                        RemainingPercent: rawWindow.RemainingPercent,
                        ResetsAt: rawWindow.ResetsAt,
                        BurnRatePercentPerHour: rawWindow.BurnRatePercentPerHour,
                        EstimatedDepletion: rawWindow.EstimatedDepletion,
                        IsReset: rawWindow.IsReset);
                    windowsBuilder.Add(BuildWindowModel(data, nowUtc, isStale));
                }
            }

            windows = windowsBuilder.ToImmutable();
            var hasAnyDataWindow = windows.Any(w => !w.IsMissing);
            state = ClassifyState(view, structured, activeSnapshot, windows, hasAnyDataWindow, isSample, isStale, isExpired);
            effectiveObserved = observed ?? viewedAccount?.LastObservedAt;
            syncText = FormatSyncText(effectiveObserved, nowUtc, isStale || isExpired);
            statusMessage = ResolveStatusMessage(state, view.Status, isSample);
            if (windows.Length > 0 && hasAnyDataWindow && !string.IsNullOrWhiteSpace(view.Status) && !isExpired)
            {
                // Keep previously valid numbers visible while honestly surfacing a refresh failure / status note.
                if (!IsBenignStatus(view.Status))
                    warningBanner = view.Status;
            }
            isDimmed = isStale;
        }

        var hasRefreshAction = activeSnapshot?.Blocks.OfType<PluginActions>()
            .Any(a => a.Items.Any(item => item.Id == "refresh")) == true;
        var canRefresh = view.AllowRetry && (
            string.Equals(view.Id, CodexPackage.Id, StringComparison.Ordinal)
            || hasRefreshAction
            || isStale
            || isExpired);

        var overallTone = ComputeOverallTone(windows, state, isDimmed);
        var title = Loc.Pick("Codex Quota", "Codex 额度");
        var footer = string.Equals(view.Id, CodexPackage.Id, StringComparison.Ordinal)
            ? $"{CodexMonitor.Name} · {CodexMonitor.Attribution}"
            : string.Equals(view.Id, QuotaSample.Id, StringComparison.Ordinal)
                ? $"{QuotaSample.Name} · {QuotaSample.Attribution}"
                : $"{view.Name} · {view.Source}";
        var sampleNotice = isSample
            ? Loc.Pick("Sample data only · No account access", "仅展示虚构数据 · 未连接账户")
            : null;

        return new CodexQuotaCardModel(
            PluginId: view.Id,
            Title: title,
            IsSample: isSample,
            State: state,
            StatusMessage: statusMessage,
            WarningBanner: warningBanner,
            SyncText: syncText,
            ObservedAt: effectiveObserved,
            Windows: windows,
            CanRefresh: canRefresh,
            IsDimmed: isDimmed,
            OverallTone: overallTone,
            FooterText: footer,
            SampleNotice: sampleNotice,
            PlanType: planType,
            IsStandbyView: isStandby,
            ViewedAccountKey: viewedAccount?.AccountKey,
            ModelCapsules: modelCapsules,
            TopModels: topModels,
            Accounts: accountTabs,
            StandbySummaryText: standbySummary);
    }

    internal static PluginCompactPeekPresentation BuildCompactPeek(
        PluginView view,
        DateTimeOffset nowUtc,
        CodexMultiAccountSnapshot? parity = null)
    {
        if (IsCodexPlugin(view.Id))
        {
            var isLiveCodex = string.Equals(view.Id, CodexPackage.Id, StringComparison.Ordinal);
            var effectiveParity = isLiveCodex ? parity : null;
            var card = BuildCard(view, nowUtc, effectiveParity, selectedAccountKey: null);
            var badge = card.IsSample ? Loc.Pick("Sample", "样例") : null;
            var liveTitle = ResolveCompactCodexTitle(effectiveParity?.Telemetry);
            var hasLiveTelemetry = liveTitle is not null;
            var (full, medium, compact) = BuildCodexPeekSubtitles(card, effectiveParity?.Telemetry, preferTightest: hasLiveTelemetry);
            return new PluginCompactPeekPresentation(
                PluginId: view.Id,
                Title: liveTitle ?? "Codex",
                BadgeText: badge,
                FullSubtitle: full,
                MediumSubtitle: medium,
                ShortSubtitle: compact,
                Glyph: "\uE9D9",
                IconPath: null,
                PackageDirectory: view.PackageDirectory,
                Tone: card.OverallTone,
                IsDimmed: card.IsDimmed,
                IsCodexFamily: true);
        }

        var snapshot = view.Freshness == PluginFreshness.Expired ? null : view.Snapshot;
        var header = snapshot?.Blocks.OfType<PluginHeader>().FirstOrDefault();
        var icon = header?.Icon;
        var glyph = icon switch
        {
            "gauge" => "\uE9D9",
            "clock" => "\uE823",
            "book" => "\uE736",
            "info" => "\uE946",
            _ => "\uE74C",
        };
        var pngPath = icon is not null && PluginIconLoader.IsPngPath(icon) ? icon : null;
        var summary = view.Freshness == PluginFreshness.Expired
            ? (view.Status ?? Loc.Pick("Data expired", "数据已失效"))
            : (snapshot?.Summary ?? view.Status ?? Loc.Pick("No current data", "暂无有效数据"));
        if (view.Freshness == PluginFreshness.Stale)
            summary = Loc.Pick("Stale · ", "已过期 · ") + summary;

        var tone = ResolveSplitTone(snapshot?.RightSplit?.Tone, view.Freshness == PluginFreshness.Stale);
        return new PluginCompactPeekPresentation(
            PluginId: view.Id,
            Title: view.Name,
            BadgeText: null,
            FullSubtitle: summary,
            MediumSubtitle: summary,
            ShortSubtitle: summary,
            Glyph: glyph,
            IconPath: pngPath,
            PackageDirectory: view.PackageDirectory,
            Tone: tone,
            IsDimmed: view.Freshness == PluginFreshness.Stale,
            IsCodexFamily: false);
    }

    private static (string Full, string Medium, string Compact) BuildCodexPeekSubtitles(
        CodexQuotaCardModel card,
        CodexTelemetrySnapshot? telemetry,
        bool preferTightest)
    {
        if (card.Windows.Length == 0 || card.Windows.All(w => w.IsMissing))
        {
            if (telemetry is not null)
            {
                if (telemetry.Running.Count > 0)
                {
                    var runningText = Loc.Island.AgyRunningCount(telemetry.Running.Count);
                    return (runningText, runningText, runningText);
                }

                if (telemetry.TopModels.Count > 0)
                {
                    long totalTokens = 0;
                    for (var i = 0; i < telemetry.TopModels.Count; i++)
                        totalTokens += Math.Max(0L, telemetry.TopModels[i].TotalTokens);
                    if (totalTokens > 0)
                    {
                        var usageText = Loc.Island.AgyPillLocalUsage(AgyQuotaFormat.FormatTokens(totalTokens));
                        return (usageText, usageText, usageText);
                    }
                }
            }

            var text = card.StatusMessage ?? Loc.Pick("No quota data", "暂无额度数据");
            return (text, text, text);
        }

        var primary = preferTightest
            ? SelectTightestWindow(card.Windows)
            : (card.Windows.FirstOrDefault(w => !w.IsMissing) ?? card.Windows[0]);
        var secondary = card.Windows.FirstOrDefault(w => !ReferenceEquals(w, primary) && !w.IsMissing);
        var stalePrefix = card.IsDimmed ? Loc.Pick("Stale · ", "已过期 · ") : string.Empty;

        var primaryLead = primary.IsExhausted
            ? $"{primary.ShortTag} 0% · {Loc.Pick("Used up", "已用完")}"
            : $"{primary.ShortTag} {primary.PercentText}";

        var resetInline = BuildCompactResetSegment(primary, includeClock: true);
        var resetShort = BuildCompactResetSegment(primary, includeClock: false);
        var secondarySegment = secondary is null
            ? string.Empty
            : secondary.IsExhausted
                ? $"{secondary.ShortTag} 0%"
                : $"{secondary.ShortTag} {secondary.PercentText}";

        var medium = string.IsNullOrEmpty(resetInline)
            ? stalePrefix + primaryLead
            : $"{stalePrefix}{primaryLead} · {resetInline}";

        var full = string.IsNullOrEmpty(secondarySegment)
            ? medium
            : $"{medium} · {secondarySegment}";

        var compact = string.IsNullOrEmpty(resetShort)
            ? stalePrefix + primaryLead
            : $"{stalePrefix}{primaryLead} · {resetShort}";

        return (full, medium, compact);
    }

    private static CodexQuotaWindowModel SelectTightestWindow(ImmutableArray<CodexQuotaWindowModel> windows)
    {
        CodexQuotaWindowModel? tightest = null;
        foreach (var w in windows)
        {
            if (w.IsMissing) continue;
            if (tightest is null)
            {
                tightest = w;
                continue;
            }

            var curPct = w.RemainingPercent ?? 100.0;
            var bestPct = tightest.RemainingPercent ?? 100.0;
            if (curPct < bestPct - 0.05)
            {
                tightest = w;
            }
            else if (Math.Abs(curPct - bestPct) <= 0.05)
            {
                var curReset = w.ResetsAt ?? DateTimeOffset.MaxValue;
                var bestReset = tightest.ResetsAt ?? DateTimeOffset.MaxValue;
                if (curReset < bestReset)
                    tightest = w;
            }
        }

        return tightest ?? windows[0];
    }

    private static string? ResolveCompactCodexTitle(CodexTelemetrySnapshot? telemetry)
    {
        if (telemetry is null) return null;

        if (telemetry.Running.Count > 0)
        {
            var sanitizedRunning = new List<AgyRunningConversation>(telemetry.Running.Count);
            foreach (var conv in telemetry.Running)
            {
                var label = ResolveCodexModelLabel(conv.ShortName, conv.ModelName);
                if (string.IsNullOrWhiteSpace(label)) continue;
                sanitizedRunning.Add(conv with { ShortName = label });
            }

            if (sanitizedRunning.Count > 0)
                return Shima.Providers.AgyQuotaProvider.FormatRunningTitle(sanitizedRunning, telemetry.ActiveModelShortName);
        }

        var activeLabel = ResolveCodexModelLabel(telemetry.ActiveModelShortName, telemetry.ActiveModelName);
        return string.IsNullOrWhiteSpace(activeLabel) ? null : activeLabel;
    }

    private static string ResolveCodexModelLabel(string? shortName, string? modelName)
    {
        if (!string.IsNullOrWhiteSpace(shortName))
            return shortName.Trim();
        if (!string.IsNullOrWhiteSpace(modelName))
        {
            var shortened = AgyQuotaFormat.ShortenModelName(modelName);
            return !string.IsNullOrWhiteSpace(shortened) ? shortened.Trim() : modelName.Trim();
        }
        return string.Empty;
    }

    private static (CodexAccountEntry? Active, CodexAccountEntry? Viewed, bool IsStandby) ResolveViewedAccount(
        CodexMultiAccountSnapshot? parity,
        string? selectedAccountKey)
    {
        if (parity is null || parity.VisibleAccounts.Count == 0)
            return (null, null, false);

        var active = parity.ActiveAccount;
        CodexAccountEntry? viewed = null;

        if (!string.IsNullOrWhiteSpace(selectedAccountKey))
        {
            for (var i = 0; i < parity.VisibleAccounts.Count; i++)
            {
                if (string.Equals(parity.VisibleAccounts[i].AccountKey, selectedAccountKey, StringComparison.Ordinal))
                {
                    viewed = parity.VisibleAccounts[i];
                    break;
                }
            }
        }

        viewed ??= active;
        var isStandby = viewed is not null && (!viewed.IsActive || viewed.IsCachedStandby);
        return (active, viewed, isStandby);
    }

    private static ImmutableArray<CodexModelCapsule> BuildModelCapsules(CodexTelemetrySnapshot? telemetry)
    {
        if (telemetry is null) return [];

        if (telemetry.Running.Count > 0)
        {
            var groups = new List<(string Label, int Count)>();
            var indexByLabel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var conv in telemetry.Running)
            {
                var label = ResolveCodexModelLabel(conv.ShortName, conv.ModelName);
                if (string.IsNullOrWhiteSpace(label)) continue;

                if (indexByLabel.TryGetValue(label, out var existingIdx))
                {
                    var prev = groups[existingIdx];
                    groups[existingIdx] = (prev.Label, prev.Count + 1);
                }
                else
                {
                    indexByLabel[label] = groups.Count;
                    groups.Add((label, 1));
                }
            }

            if (groups.Count > 0)
            {
                var builder = ImmutableArray.CreateBuilder<CodexModelCapsule>(groups.Count);
                foreach (var (label, count) in groups)
                {
                    var text = count > 1 ? $"{label} ×{count}" : label;
                    builder.Add(new CodexModelCapsule(text, IsRunning: true));
                }
                return builder.ToImmutable();
            }
        }

        var activeLabel = ResolveCodexModelLabel(telemetry.ActiveModelShortName, telemetry.ActiveModelName);
        if (!string.IsNullOrWhiteSpace(activeLabel))
            return [new CodexModelCapsule(activeLabel, IsRunning: false)];

        return [];
    }

    private static ImmutableArray<CodexTopModelItem> BuildTopModels(CodexTelemetrySnapshot? telemetry)
    {
        if (telemetry is null || telemetry.TopModels.Count == 0)
            return [];

        var count = Math.Min(3, telemetry.TopModels.Count);
        var builder = ImmutableArray.CreateBuilder<CodexTopModelItem>(count);
        for (var i = 0; i < count; i++)
        {
            var m = telemetry.TopModels[i];
            var display = ResolveCodexModelLabel(m.ShortName, m.ModelName);
            if (string.IsNullOrWhiteSpace(display)) display = "Codex";
            var tokensText = AgyQuotaFormat.FormatTokens(m.TotalTokens);
            var reqText = m.Requests > 0 ? Loc.Island.AgyRequestsText(m.Requests) : string.Empty;
            builder.Add(new CodexTopModelItem(display, tokensText, reqText, m.IsActive));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<CodexAccountTabModel> BuildAccountTabs(
        CodexMultiAccountSnapshot? parity,
        CodexAccountEntry? viewed)
    {
        if (parity is null || parity.VisibleAccounts.Count < 2)
            return [];

        var builder = ImmutableArray.CreateBuilder<CodexAccountTabModel>(parity.VisibleAccounts.Count);
        for (var i = 0; i < parity.VisibleAccounts.Count; i++)
        {
            var acct = parity.VisibleAccounts[i];
            var isSelected = viewed is not null
                && string.Equals(acct.AccountKey, viewed.AccountKey, StringComparison.Ordinal);
            builder.Add(new CodexAccountTabModel(
                AccountKey: acct.AccountKey,
                Label: acct.DisplayLabel,
                IsActive: acct.IsActive,
                IsSelected: isSelected));
        }
        return builder.ToImmutable();
    }

    private static string? BuildStandbySummary(
        CodexMultiAccountSnapshot? parity,
        CodexAccountEntry? activeAccount,
        bool isStandby,
        DateTimeOffset nowUtc)
    {
        if (parity is null || parity.VisibleAccounts.Count < 2)
            return null;

        if (isStandby)
            return Loc.Pick("Cached standby snapshot", "备用账号缓存数据");

        CodexAccountEntry? primaryStandby = null;
        for (var i = 0; i < parity.VisibleAccounts.Count; i++)
        {
            var candidate = parity.VisibleAccounts[i];
            if (candidate.IsActive) continue;
            if (activeAccount is not null
                && string.Equals(candidate.AccountKey, activeAccount.AccountKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (primaryStandby is null
                || candidate.LastObservedAt > primaryStandby.LastObservedAt
                || (candidate.LastObservedAt == primaryStandby.LastObservedAt && candidate.Index < primaryStandby.Index))
            {
                primaryStandby = candidate;
            }
        }

        if (primaryStandby is null)
            return null;

        var label = primaryStandby.DisplayLabel;
        var w5 = FindPrimaryFiveHourWindow(primaryStandby.Windows);
        if (w5 is null)
            return Loc.Pick($"Standby {label} · No cache", $"备用 {label} · 暂无缓存");

        var tag = w5.DurationMinutes == 10080 ? "7d" : "5h";
        var isReset = w5.IsReset
            || (w5.ResetsAt is { } rt && rt <= nowUtc && primaryStandby.LastObservedAt < rt);
        if (isReset)
            return Loc.Pick($"Standby {label} · {tag} Ready", $"备用 {label} · {tag} 已恢复");

        if (w5.RemainingPercent is not { } pct || !double.IsFinite(pct))
            return Loc.Pick($"Standby {label} · No cache", $"备用 {label} · 暂无缓存");

        var pctText = FormatPercent(pct);
        if (w5.ResetsAt is { } resetAt && resetAt > nowUtc)
        {
            var cd = FormatCompactStandbyDuration(resetAt - nowUtc);
            if (!string.IsNullOrEmpty(cd))
                return Loc.Pick($"Standby {label} · {tag} {pctText} · {cd}", $"备用 {label} · {tag} {pctText} · {cd}");
        }

        return Loc.Pick($"Standby {label} · {tag} {pctText}", $"备用 {label} · {tag} {pctText}");
    }

    private static CodexAccountWindowSnapshot? FindPrimaryFiveHourWindow(IReadOnlyList<CodexAccountWindowSnapshot> windows)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i].DurationMinutes == 300)
                return windows[i];
        }

        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (string.Equals(w.Key, "primary", StringComparison.OrdinalIgnoreCase)
                && (w.DurationMinutes is null or <= 360))
            {
                return w;
            }
        }

        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i].RemainingPercent.HasValue || windows[i].IsReset)
                return windows[i];
        }

        return null;
    }

    private static string FormatCompactStandbyDuration(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return string.Empty;
        var totalMin = Math.Max(1L, (long)Math.Ceiling(remaining.TotalMinutes));
        var days = totalMin / 1440;
        var hours = (totalMin % 1440) / 60;
        var mins = totalMin % 60;

        if (days > 0)
            return hours > 0 ? $"{days}d{hours}h" : $"{days}d";
        if (hours > 0)
            return mins > 0 ? $"{hours}h{mins}m" : $"{hours}h";
        return $"{mins}m";
    }

    private static string? FormatPlanType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "plus" or "chatgpt_plus" => "Plus",
            "pro" or "chatgpt_pro" => "Pro",
            "team" or "chatgpt_team" => "Team",
            "enterprise" or "chatgpt_enterprise" => "Enterprise",
            "business" => "Business",
            "free" => "Free",
            "edu" => "Edu",
            _ => trimmed.Length <= 16
                ? (char.IsAsciiLetterLower(trimmed[0]) ? char.ToUpperInvariant(trimmed[0]) + trimmed[1..] : trimmed)
                : trimmed[..16],
        };
    }

    private static string FormatStandbySyncText(DateTimeOffset observedUtc, DateTimeOffset nowUtc)
    {
        if (observedUtc == default || observedUtc == DateTimeOffset.MinValue)
            return Loc.Island.AgyCached;

        var diff = nowUtc - observedUtc;
        if (diff >= TimeSpan.FromSeconds(-5) && diff < TimeSpan.FromSeconds(60))
            return Loc.Pick("Cached · Just now", "已缓存 · 刚刚");

        var local = observedUtc.ToLocalTime();
        var nowLocal = nowUtc.ToLocalTime();
        var clock = local.Date == nowLocal.Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        return Loc.Pick($"Cached · {clock}", $"已缓存 · {clock}");
    }

    private static string BuildCompactResetSegment(CodexQuotaWindowModel window, bool includeClock)
    {
        if (window.IsWaitingResetRefresh)
            return Loc.Pick("Resetting…", "即将重置");

        if (!string.IsNullOrEmpty(window.CountdownText))
        {
            if (includeClock && !string.IsNullOrEmpty(window.ResetClockText))
                return $"{window.CountdownText} ({window.ResetClockText})";
            return window.CountdownText;
        }

        if (includeClock && !string.IsNullOrEmpty(window.ResetClockText))
            return window.ResetClockText;

        return string.Empty;
    }

    private static CodexQuotaData? ResolveStructured(PluginView view, PluginSnapshot snapshot, bool isSample, DateTimeOffset nowUtc)
    {
        if (StructuredDataProvider?.Invoke(view) is { } provided)
            return provided;

        if (CodexQuotaData.TryGet(snapshot, out var attached) && attached is not null)
            return attached;

        if (snapshot.Quota is { } quota)
            return FromQuotaCardData(quota, nowUtc);

        if (isSample)
            return BuildSampleStructuredData(snapshot);

        return BuildFallbackFromBlocks(snapshot);
    }

    private static CodexQuotaData FromQuotaCardData(QuotaCardData quota, DateTimeOffset nowUtc)
    {
        var builder = ImmutableArray.CreateBuilder<CodexQuotaWindowData>(quota.Windows.Length);
        foreach (var window in quota.Windows)
        {
            TimeSpan? eta = window.EstimatedDepletionUtc is { } depUtc && depUtc > nowUtc
                ? depUtc - nowUtc
                : null;
            builder.Add(new CodexQuotaWindowData(
                Key: window.Key,
                DurationMinutes: window.WindowMinutes,
                CustomLabel: window.WindowMinutes is 300 or 10080 ? null : window.Label,
                RemainingPercent: window.RemainingPercent,
                ResetsAt: window.ResetsAtUtc,
                BurnRatePercentPerHour: window.BurnRatePctPerHour,
                EstimatedDepletion: eta,
                IsRecovered: quota.Status == QuotaStatus.Recovered && window.RemainingPercent is > 0));
        }

        var statusCode = quota.Status switch
        {
            QuotaStatus.Connecting => "starting",
            QuotaStatus.Failed => "retry",
            _ => null
        };

        return new CodexQuotaData(
            Windows: builder.ToImmutable(),
            ObservedAt: quota.SyncedAtUtc,
            StatusCode: statusCode,
            IsSample: quota.IsSample);
    }

    private static CodexQuotaData BuildSampleStructuredData(PluginSnapshot snapshot)
    {
        var progressBlocks = snapshot.Blocks.OfType<PluginProgress>().ToArray();
        if (progressBlocks.Length == 0)
            return new CodexQuotaData([], snapshot.ObservedAt, IsSample: true);

        var builder = ImmutableArray.CreateBuilder<CodexQuotaWindowData>(progressBlocks.Length);
        var first = progressBlocks[0];
        builder.Add(new CodexQuotaWindowData(
            Key: "primary",
            DurationMinutes: 300,
            CustomLabel: null,
            RemainingPercent: ClampPercent(first.Value * 100.0),
            ResetsAt: snapshot.ObservedAt.AddMinutes(138),
            ExplicitTone: first.Tone));

        if (progressBlocks.Length > 1)
        {
            var second = progressBlocks[1];
            builder.Add(new CodexQuotaWindowData(
                Key: "secondary",
                DurationMinutes: 10080,
                CustomLabel: null,
                RemainingPercent: ClampPercent(second.Value * 100.0),
                ResetsAt: ComputeNextMondayMorningLocal(snapshot.ObservedAt),
                ExplicitTone: second.Tone));
        }

        return new CodexQuotaData(builder.ToImmutable(), snapshot.ObservedAt, IsSample: true);
    }

    private static DateTimeOffset ComputeNextMondayMorningLocal(DateTimeOffset observedUtc)
    {
        var local = observedUtc.ToLocalTime();
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)local.DayOfWeek + 7) % 7;
        if (daysUntilMonday == 0 && local.Hour >= 8)
            daysUntilMonday = 7;

        var targetDate = local.Date.AddDays(daysUntilMonday).AddHours(8);
        var offset = TimeZoneInfo.Local.GetUtcOffset(targetDate);
        return new DateTimeOffset(targetDate, offset).ToUniversalTime();
    }

    private static CodexQuotaData BuildFallbackFromBlocks(PluginSnapshot snapshot)
    {
        var builder = ImmutableArray.CreateBuilder<CodexQuotaWindowData>();
        var idx = 0;
        foreach (var block in snapshot.Blocks)
        {
            if (block is PluginProgress progress)
            {
                var mins = InferDurationMinutesFromLabel(progress.Label, idx);
                var legacyReset = ExtractLegacyResetCaption(progress.ValueText);
                builder.Add(new CodexQuotaWindowData(
                    Key: idx == 0 ? "primary" : idx == 1 ? "secondary" : $"window-{idx}",
                    DurationMinutes: mins,
                    CustomLabel: mins is null ? CleanWindowLabel(progress.Label) : null,
                    RemainingPercent: ClampPercent(progress.Value * 100.0),
                    ResetsAt: null,
                    LegacyResetText: legacyReset,
                    ExplicitTone: progress.Tone));
                idx++;
            }
        }

        return new CodexQuotaData(builder.ToImmutable(), snapshot.ObservedAt, IsSample: false);
    }

    private static int? InferDurationMinutesFromLabel(string label, int index)
    {
        if (label.Contains("5 小时", StringComparison.OrdinalIgnoreCase)
            || label.Contains("5 hours", StringComparison.OrdinalIgnoreCase)
            || label.Contains("5h", StringComparison.OrdinalIgnoreCase))
        {
            return 300;
        }

        if (label.Contains("7 天", StringComparison.OrdinalIgnoreCase)
            || label.Contains("7 days", StringComparison.OrdinalIgnoreCase)
            || label.Contains("7d", StringComparison.OrdinalIgnoreCase))
        {
            return 10080;
        }

        // Preserve non-standard durations (e.g. "45 分钟剩余" / "45 min remaining") via CustomLabel.
        if (label.Contains("分钟", StringComparison.OrdinalIgnoreCase)
            || label.Contains("min", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return index == 0 ? 300 : index == 1 ? 10080 : null;
    }

    private static string CleanWindowLabel(string raw)
    {
        var text = raw.Trim();
        if (text.EndsWith(" remaining", StringComparison.OrdinalIgnoreCase))
            text = text[..^" remaining".Length].Trim();
        else if (text.EndsWith("剩余", StringComparison.Ordinal))
            text = text[..^"剩余".Length].Trim();
        return string.IsNullOrWhiteSpace(text) ? Loc.Pick("Quota", "额度") : text;
    }

    private static string? ExtractLegacyResetCaption(string? valueText)
    {
        if (string.IsNullOrWhiteSpace(valueText)) return null;
        var sep = valueText.IndexOf('·');
        if (sep < 0 || sep + 1 >= valueText.Length) return null;
        var tail = valueText[(sep + 1)..].Trim();
        // Skip "Used up" / "已用完" segment if another '·' follows.
        if (tail.StartsWith("Used up", StringComparison.OrdinalIgnoreCase)
            || tail.StartsWith("已用完", StringComparison.Ordinal))
        {
            var second = tail.IndexOf('·');
            if (second < 0 || second + 1 >= tail.Length) return null;
            tail = tail[(second + 1)..].Trim();
        }
        if (tail.StartsWith("Resets ", StringComparison.OrdinalIgnoreCase))
            tail = tail["Resets ".Length..].Trim();
        if (tail.EndsWith(" 重置", StringComparison.Ordinal))
            tail = tail[..^" 重置".Length].Trim();
        return string.IsNullOrWhiteSpace(tail) ? null : tail;
    }

    private static CodexQuotaWindowModel BuildWindowModel(CodexQuotaWindowData raw, DateTimeOffset nowUtc, bool isStale)
    {
        var (title, shortTag) = ResolveWindowLabels(raw.DurationMinutes, raw.CustomLabel, raw.Key);

        if (raw.IsReset)
        {
            return new CodexQuotaWindowModel(
                Key: raw.Key,
                Title: title,
                ShortTag: shortTag,
                RemainingPercent: 100.0,
                IsMissing: false,
                IsExhausted: false,
                IsRecovered: false,
                IsWaitingResetRefresh: false,
                Tone: CodexQuotaTone.Ok,
                ResetsAt: raw.ResetsAt,
                PercentText: "100%",
                CountdownText: Loc.Pick("Ready", "已恢复"),
                ResetClockText: string.Empty,
                DepletionText: null,
                IsReset: true);
        }

        if (raw.RemainingPercent is not { } pct || !double.IsFinite(pct))
        {
            var missingReset = raw.ResetsAt is { } mr && mr > nowUtc
                ? FormatLocalResetClock(mr, nowUtc)
                : (raw.LegacyResetText ?? string.Empty);
            var missingCountdown = raw.ResetsAt is { } mc && mc > nowUtc
                ? FormatCountdown(mc - nowUtc)
                : string.Empty;
            return new CodexQuotaWindowModel(
                Key: raw.Key,
                Title: title,
                ShortTag: shortTag,
                RemainingPercent: null,
                IsMissing: true,
                IsExhausted: false,
                IsRecovered: false,
                IsWaitingResetRefresh: false,
                Tone: CodexQuotaTone.Unknown,
                ResetsAt: raw.ResetsAt,
                PercentText: Loc.Pick("No data", "暂无数据"),
                CountdownText: missingCountdown,
                ResetClockText: missingReset,
                DepletionText: null);
        }

        var clamped = ClampPercent(pct);
        var isExhausted = clamped <= 0.001;
        var tone = ClassifyWindowTone(clamped, raw.ExplicitTone, isExhausted, isStale);
        var percentText = FormatPercent(clamped);

        var waitingResetRefresh = false;
        var countdownText = string.Empty;
        var resetClockText = string.Empty;

        if (raw.ResetsAt is { } resetAt)
        {
            var diff = resetAt - nowUtc;
            if (diff > TimeSpan.Zero)
            {
                countdownText = FormatCountdown(diff);
                resetClockText = FormatLocalResetClock(resetAt, nowUtc);
            }
            else
            {
                // Never fabricate 100% locally before the refreshed server payload arrives.
                waitingResetRefresh = true;
                countdownText = Loc.Pick("Resetting…", "即将重置");
            }
        }
        else if (!string.IsNullOrWhiteSpace(raw.LegacyResetText))
        {
            resetClockText = raw.LegacyResetText.Trim();
        }

        string? depletionText = null;
        if (!isStale && !isExhausted && !waitingResetRefresh)
        {
            depletionText = FormatDepletionLine(raw.EstimatedDepletion, raw.BurnRatePercentPerHour, raw.ResetsAt, nowUtc);
        }

        return new CodexQuotaWindowModel(
            Key: raw.Key,
            Title: title,
            ShortTag: shortTag,
            RemainingPercent: clamped,
            IsMissing: false,
            IsExhausted: isExhausted,
            IsRecovered: raw.IsRecovered && !isExhausted,
            IsWaitingResetRefresh: waitingResetRefresh,
            Tone: tone,
            ResetsAt: raw.ResetsAt,
            PercentText: percentText,
            CountdownText: countdownText,
            ResetClockText: resetClockText,
            DepletionText: depletionText);
    }

    private static (string Title, string ShortTag) ResolveWindowLabels(int? durationMinutes, string? customLabel, string key)
    {
        if (durationMinutes == 300)
            return (Loc.Pick("5 hours", "5 小时"), "5h");
        if (durationMinutes == 10080)
            return (Loc.Pick("7 days", "7 天"), "7d");
        if (durationMinutes is > 0 and var mins)
        {
            if (mins % 1440 == 0)
            {
                var d = mins / 1440;
                return (Loc.Pick($"{d}d window", $"{d} 天"), $"{d}d");
            }
            if (mins % 60 == 0)
            {
                var h = mins / 60;
                return (Loc.Pick($"{h}h window", $"{h} 小时"), $"{h}h");
            }
            return (Loc.Pick($"{mins} min", $"{mins} 分钟"), $"{mins}m");
        }

        if (!string.IsNullOrWhiteSpace(customLabel))
        {
            var trimmed = customLabel.Trim();
            return (trimmed, trimmed.Length <= 6 ? trimmed : trimmed[..6]);
        }

        return string.Equals(key, "secondary", StringComparison.OrdinalIgnoreCase)
            ? (Loc.Pick("7 days", "7 天"), "7d")
            : (Loc.Pick("5 hours", "5 小时"), "5h");
    }

    private static CodexQuotaStateKind ClassifyState(
        PluginView view,
        CodexQuotaData? structured,
        PluginSnapshot? activeSnapshot,
        ImmutableArray<CodexQuotaWindowModel> windows,
        bool hasAnyDataWindow,
        bool isSample,
        bool isStale,
        bool isExpired)
    {
        var code = structured?.StatusCode;
        var status = view.Status ?? string.Empty;

        if (activeSnapshot is null || !hasAnyDataWindow)
        {
            if (code == "starting" || status.Contains("Connecting", StringComparison.OrdinalIgnoreCase) || status.Contains("正在连接", StringComparison.Ordinal))
                return CodexQuotaStateKind.Connecting;
            if (code == "login" || status.Contains("Sign in", StringComparison.OrdinalIgnoreCase) || status.Contains("尚未登录", StringComparison.Ordinal))
                return CodexQuotaStateKind.LoginRequired;
            if (code == "missing" || status.Contains("No compatible", StringComparison.OrdinalIgnoreCase) || status.Contains("未找到", StringComparison.Ordinal))
                return CodexQuotaStateKind.MissingClient;
            if (code == "unsupported" || status.Contains("unavailable", StringComparison.OrdinalIgnoreCase) || status.Contains("不提供限额", StringComparison.Ordinal))
                return CodexQuotaStateKind.Unsupported;
            if (code == "paused" || status.Contains("paused", StringComparison.OrdinalIgnoreCase) || status.Contains("已自动暂停", StringComparison.Ordinal))
                return CodexQuotaStateKind.Paused;
            if (code is "retry" or "elevated" or "framework" or "storage" or "cleanup"
                || status.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || status.Contains("失败", StringComparison.Ordinal)
                || status.Contains("管理员", StringComparison.Ordinal)
                || status.Contains("权限", StringComparison.Ordinal))
            {
                return CodexQuotaStateKind.Error;
            }
            if (isExpired)
                return CodexQuotaStateKind.Expired;
            if (windows.Length == 0 || !hasAnyDataWindow)
                return CodexQuotaStateKind.Missing;
        }

        if (isStale) return CodexQuotaStateKind.Stale;
        return isSample ? CodexQuotaStateKind.Sample : CodexQuotaStateKind.Ready;
    }

    private static string? ResolveStatusMessage(CodexQuotaStateKind state, string? rawStatus, bool isSample)
    {
        if (!string.IsNullOrWhiteSpace(rawStatus) && !IsBenignStatus(rawStatus))
            return rawStatus;

        return state switch
        {
            CodexQuotaStateKind.Connecting => Loc.Pick("Connecting to local Codex client…", "正在连接本机 Codex 客户端…"),
            CodexQuotaStateKind.LoginRequired => Loc.Pick("Sign in to the Codex client", "尚未登录，请回到 Codex 客户端登录"),
            CodexQuotaStateKind.MissingClient => Loc.Pick("No compatible Codex client found", "未找到兼容的 Codex 客户端"),
            CodexQuotaStateKind.Unsupported => Loc.Pick("Quota unavailable for this account", "当前账户不提供限额"),
            CodexQuotaStateKind.Paused => Loc.Pick("Automatically paused after repeated errors", "连续出错后已自动暂停，可手动重连"),
            CodexQuotaStateKind.Expired => Loc.Pick("Data expired · Previous values cleared", "数据已失效，已清除旧数值"),
            CodexQuotaStateKind.Missing => isSample
                ? Loc.Pick("No quota data in this sample", "当前样例无可用额度数值")
                : Loc.Pick("No quota data available", "暂无额度数据"),
            CodexQuotaStateKind.Error => Loc.Pick("Refresh failed. Try again later.", "暂时刷新失败，请稍后重试"),
            _ => null,
        };
    }

    private static bool IsBenignStatus(string status) =>
        status.Equals("Connected", StringComparison.OrdinalIgnoreCase)
        || status.Equals("已连接", StringComparison.Ordinal);

    private static CodexQuotaTone ClassifyWindowTone(double remainingPct, string? explicitTone, bool isExhausted, bool isStale)
    {
        if (isStale) return CodexQuotaTone.Unknown;
        if (isExhausted) return CodexQuotaTone.Critical;
        if (string.Equals(explicitTone, "danger", StringComparison.OrdinalIgnoreCase)
            || string.Equals(explicitTone, "critical", StringComparison.OrdinalIgnoreCase)
            || string.Equals(explicitTone, "error", StringComparison.OrdinalIgnoreCase))
        {
            return CodexQuotaTone.Critical;
        }

        if (string.Equals(explicitTone, "warning", StringComparison.OrdinalIgnoreCase)
            || string.Equals(explicitTone, "warn", StringComparison.OrdinalIgnoreCase))
        {
            return CodexQuotaTone.Warning;
        }

        if (remainingPct < 10.0) return CodexQuotaTone.Critical;
        if (remainingPct < 25.0) return CodexQuotaTone.Warning;
        return CodexQuotaTone.Ok;
    }

    private static CodexQuotaTone ComputeOverallTone(
        ImmutableArray<CodexQuotaWindowModel> windows,
        CodexQuotaStateKind state,
        bool isStale)
    {
        if (isStale || state is CodexQuotaStateKind.Expired or CodexQuotaStateKind.Missing or CodexQuotaStateKind.Connecting or CodexQuotaStateKind.Unsupported)
            return CodexQuotaTone.Unknown;
        if (state is CodexQuotaStateKind.Paused or CodexQuotaStateKind.Error)
            return CodexQuotaTone.Critical;
        if (state is CodexQuotaStateKind.LoginRequired or CodexQuotaStateKind.MissingClient)
            return CodexQuotaTone.Warning;

        var worst = CodexQuotaTone.Unknown;
        foreach (var w in windows)
        {
            if (w.IsMissing) continue;
            if (w.Tone == CodexQuotaTone.Critical) return CodexQuotaTone.Critical;
            if (w.Tone == CodexQuotaTone.Warning) worst = CodexQuotaTone.Warning;
            else if (worst == CodexQuotaTone.Unknown && w.Tone == CodexQuotaTone.Ok) worst = CodexQuotaTone.Ok;
        }
        return worst;
    }

    private static CodexQuotaTone ResolveSplitTone(string? tone, bool isStale)
    {
        if (isStale) return CodexQuotaTone.Unknown;
        return tone switch
        {
            "ok" => CodexQuotaTone.Ok,
            "warning" or "warn" => CodexQuotaTone.Warning,
            "danger" or "critical" or "error" => CodexQuotaTone.Critical,
            _ => CodexQuotaTone.Unknown,
        };
    }

    private static double ClampPercent(double value) => Math.Clamp(value, 0.0, 100.0);

    internal static string FormatPercent(double percent)
    {
        if (!double.IsFinite(percent)) return "—";
        var clamped = ClampPercent(percent);
        var rounded1 = Math.Round(clamped, 1, MidpointRounding.AwayFromZero);
        if (rounded1 <= 0.0) return "0%";
        if (rounded1 >= 100.0) return "100%";

        var nearestInt = Math.Round(rounded1, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded1 - nearestInt) < 0.05)
            return $"{(int)nearestInt}%";

        return rounded1.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    internal static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return string.Empty;

        var totalMin = Math.Max(1L, (long)Math.Ceiling(remaining.TotalMinutes));
        var days = totalMin / 1440;
        var hours = (totalMin % 1440) / 60;
        var mins = totalMin % 60;

        if (Loc.IsZh)
        {
            if (days > 0)
                return hours > 0 ? $"{days}天{hours}时" : $"{days}天";
            if (hours > 0)
                return mins > 0 ? $"{hours}时{mins}分" : $"{hours}时";
            return $"{mins}分";
        }

        if (days > 0)
            return hours > 0 ? $"{days}d {hours}h" : $"{days}d";
        if (hours > 0)
            return mins > 0 ? $"{hours}h {mins}m" : $"{hours}h";
        return $"{mins}m";
    }

    internal static string FormatLocalResetClock(DateTimeOffset resetUtc, DateTimeOffset nowUtc)
    {
        var resetLocal = resetUtc.ToLocalTime();
        var nowLocal = nowUtc.ToLocalTime();
        return resetLocal.Date == nowLocal.Date
            ? resetLocal.ToString("HH:mm", CultureInfo.InvariantCulture)
            : resetLocal.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    internal static string FormatSyncText(DateTimeOffset? observedUtc, DateTimeOffset nowUtc, bool stale)
    {
        if (observedUtc is not { } ts)
            return Loc.Pick("Not synced", "未同步");

        var diff = nowUtc - ts;
        if (!stale && diff >= TimeSpan.FromSeconds(-5) && diff < TimeSpan.FromSeconds(60))
            return Loc.Pick("Just now", "刚刚");

        var local = ts.ToLocalTime();
        var nowLocal = nowUtc.ToLocalTime();
        var clock = local.Date == nowLocal.Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

        if (stale)
            return Loc.Pick($"Last updated {clock}", $"上次更新 {clock}");

        return Loc.Pick($"Updated {clock}", $"更新于 {clock}");
    }

    private static string? FormatDepletionLine(
        TimeSpan? estimatedDepletion,
        double? burnRatePerHour,
        DateTimeOffset? resetsAt,
        DateTimeOffset nowUtc)
    {
        if (estimatedDepletion is not { } eta || eta <= TimeSpan.Zero)
            return null;

        // Only display depletion estimate when it would actually occur before the window resets.
        if (resetsAt is { } resetAt && resetAt > nowUtc && eta >= (resetAt - nowUtc))
            return null;

        var etaText = Loc.Island.AgyDrainEta(AgyQuotaFormat.FormatShortDuration(eta));
        if (burnRatePerHour is { } rate && double.IsFinite(rate) && rate >= 1.0)
        {
            var rateInt = (int)Math.Round(rate, MidpointRounding.AwayFromZero);
            var rateSuffix = Loc.Pick($"{rateInt}%/h", $"{rateInt}%/时");
            return $"{etaText} · {rateSuffix}";
        }

        return etaText;
    }
}
