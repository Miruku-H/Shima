using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shima.Core;
using Shima.Providers;

namespace Shima.Plugins;

/// <summary>
/// Privacy-safe local multi-account quota store for Codex.
/// Stores up to 16 tracked accounts in <c>accounts.json</c> keyed exclusively by a per-install
/// salted HMAC-SHA256 16-hex identifier (<c>account-salt.bin</c>). Never persists raw emails,
/// userIds, workspace names, prompts, or file paths.
/// </summary>
internal sealed class CodexAccountStore
{
    internal const int MaxAccounts = 16;
    private const int SaltBytesLength = 32;
    private const double ReadyThresholdPercent = 99.5;
    private const long StandbyResetHorizonMs = 6L * 60 * 60 * 1000;
    private const long StandbyResetGraceMs = 1_000L;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class PersistedState
    {
        public int SchemaVersion { get; set; } = 1;
        public string? ActiveAccountKey { get; set; }
        public int NextIndex { get; set; } = 1;
        public List<PersistedAccount> Accounts { get; set; } = [];
    }

    private sealed class PersistedAccount
    {
        public string AccountKey { get; set; } = string.Empty;
        public string? LegacyWorkspaceKey { get; set; }
        public int Index { get; set; }
        public string? Alias { get; set; }
        public string? PlanType { get; set; }
        public bool IsHidden { get; set; }
        public bool LastObservedLive { get; set; }
        public DateTimeOffset FirstObservedAtUtc { get; set; }
        public DateTimeOffset LastObservedAtUtc { get; set; }
        public List<PersistedWindow> Windows { get; set; } = [];
    }

    private sealed class PersistedWindow
    {
        public string Key { get; set; } = "primary";
        public int? DurationMinutes { get; set; }
        public double? RemainingPercent { get; set; }
        public DateTimeOffset? ResetsAtUtc { get; set; }
    }

    private sealed class StoredAccount
    {
        public required string AccountKey { get; init; }
        public string? LegacyWorkspaceKey { get; set; }
        public int Index { get; init; }
        public string? Alias { get; set; }
        public string? PlanType { get; set; }
        public bool IsHidden { get; set; }
        public bool LastObservedLive { get; set; }
        public DateTimeOffset FirstObservedAtUtc { get; init; }
        public DateTimeOffset LastObservedAtUtc { get; set; }
        public List<CodexAccountWindowSnapshot> Windows { get; set; } = [];
    }

    private sealed record ActiveDropState(double LastPct, int LowestBucket, DateTimeOffset? ResetsAt);

    private readonly Lock _gate = new();
    private readonly Lock _ioGate = new();
    private readonly string _dataDir;
    private readonly string _accountsPath;
    private readonly string _saltPath;
    private readonly Dictionary<string, StoredAccount> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _altFiveHourReadyState = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string AccountKey, long ResetUnixSeconds)> _alertedAltResetCycles = [];
    private readonly Dictionary<(string AccountKey, string WindowKey), ActiveDropState> _activeDropState = [];
    private byte[]? _salt;
    private int _saltPersisted;
    private string? _activeAccountKey;
    private bool _hasLiveActive;
    private int _nextIndex = 1;
    private long _persistVersion;
    private PersistedState? _pendingState;
    private long _pendingVersion;
    private bool _persistWorkerRunning;
    private readonly ManualResetEventSlim _persistIdle = new(initialState: true);
    internal Action? BeforeDiskWriteHookForTest { get; set; }
    internal int DiskWriteCountForTest => Volatile.Read(ref _diskWriteCount);
    private int _diskWriteCount;

    internal string AccountsFilePath => _accountsPath;
    internal string SaltFilePath => _saltPath;

    internal CodexAccountStore(string dataDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        _dataDir = Path.GetFullPath(dataDir);
        _accountsPath = Path.Combine(_dataDir, "accounts.json");
        _saltPath = Path.Combine(_dataDir, "account-salt.bin");
        LoadExistingReadOnly();
    }

    internal bool IsActiveAccountHidden
    {
        get
        {
            lock (_gate)
                return _activeAccountKey is { } key && _accounts.TryGetValue(key, out var account) && account.IsHidden;
        }
    }

    internal int HiddenCount
    {
        get
        {
            lock (_gate)
            {
                var count = 0;
                foreach (var acct in _accounts.Values)
                {
                    if (acct.IsHidden) count++;
                }
                return count;
            }
        }
    }

    internal int TotalCount
    {
        get
        {
            lock (_gate) return _accounts.Count;
        }
    }

    internal string RecordLiveSnapshot(
        string rawAccountKey,
        string? planType,
        IReadOnlyList<CodexAccountWindowSnapshot> windows,
        DateTimeOffset observedAt,
        out List<AgyMilestoneEvent> milestones) =>
        RecordLiveSnapshot(rawAccountKey, planType, windows, observedAt, out milestones, activeModelShortName: null, legacyRawAccountKey: null, out _);

    internal string RecordLiveSnapshot(
        string rawAccountKey,
        string? planType,
        IReadOnlyList<CodexAccountWindowSnapshot> windows,
        DateTimeOffset observedAt,
        out List<AgyMilestoneEvent> milestones,
        string? activeModelShortName,
        string? legacyRawAccountKey = null) =>
        RecordLiveSnapshot(rawAccountKey, planType, windows, observedAt, out milestones, activeModelShortName, legacyRawAccountKey, out _);

    internal string RecordLiveSnapshot(
        string rawAccountKey,
        string? planType,
        IReadOnlyList<CodexAccountWindowSnapshot> windows,
        DateTimeOffset observedAt,
        out List<AgyMilestoneEvent> milestones,
        string? activeModelShortName,
        string? legacyRawAccountKey,
        out bool healedPoisonedStandby,
        bool persistAsync = false)
    {
        milestones = [];
        healedPoisonedStandby = false;
        if (string.IsNullOrWhiteSpace(rawAccountKey))
            return string.Empty;

        var utcObserved = observedAt.ToUniversalTime();
        var cleanPlan = SanitizePlanType(planType);
        var cleanWindows = SanitizeWindows(windows);

        string storedKey;
        PersistedState stateToWrite;
        long versionToWrite;
        byte[]? saltToWrite;

        lock (_gate)
        {
            storedKey = ComputeStoredKeyLocked(rawAccountKey);
            var legacyStoredKey = ComputeDistinctLegacyStoredKeyLocked(rawAccountKey, legacyRawAccountKey);
            var migratedActiveSlot = false;

            if (legacyStoredKey is null)
            {
                // Older Codex clients without userId: if uniquely one migrated seat belongs to this
                // workspace, keep updating it rather than creating a duplicate workspace-only entry.
                if (!_accounts.ContainsKey(storedKey) && TryFindUniqueByLegacyWorkspaceLocked(storedKey) is { } uniqueSeat)
                    storedKey = uniqueSeat.AccountKey;
            }
            else
            {
                _ = TryMigrateLegacyWorkspaceAccountLocked(
                    storedKey,
                    legacyStoredKey,
                    cleanWindows,
                    isLive: true,
                    out migratedActiveSlot);
            }

            var switched = !migratedActiveSlot
                && _hasLiveActive
                && !string.IsNullOrEmpty(_activeAccountKey)
                && !string.Equals(_activeAccountKey, storedKey, StringComparison.OrdinalIgnoreCase);

            if (!_accounts.TryGetValue(storedKey, out var acct))
            {
                EvictIfNeededLocked(protectedKey: storedKey);
                acct = new StoredAccount
                {
                    AccountKey = storedKey,
                    LegacyWorkspaceKey = legacyStoredKey,
                    Index = _nextIndex++,
                    PlanType = cleanPlan,
                    LastObservedLive = true,
                    FirstObservedAtUtc = utcObserved,
                    LastObservedAtUtc = utcObserved,
                    Windows = cleanWindows,
                };
                _accounts[storedKey] = acct;
            }
            else
            {
                if (legacyStoredKey is not null) acct.LegacyWorkspaceKey = legacyStoredKey;
                if (cleanPlan is not null) acct.PlanType = cleanPlan;
                if (utcObserved >= acct.LastObservedAtUtc || !acct.LastObservedLive)
                {
                    acct.LastObservedAtUtc = utcObserved;
                    acct.Windows = cleanWindows;
                    acct.LastObservedLive = true;
                }
            }

            _activeAccountKey = storedKey;
            _hasLiveActive = true;
            _altFiveHourReadyState.Remove(storedKey);

            // Auto-heal any passive-only standby entry previously poisoned by continuing a thread
            // created under that standby seat while this active account was logged in.
            foreach (var other in _accounts.Values)
            {
                if (string.Equals(other.AccountKey, storedKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (other.LastObservedLive || other.Windows.Count == 0)
                    continue;
                if (WindowsMatchDualResetCycle(other.Windows, cleanWindows))
                {
                    other.Windows = [];
                    other.LastObservedAtUtc = other.FirstObservedAtUtc;
                    _altFiveHourReadyState.Remove(other.AccountKey);
                    healedPoisonedStandby = true;
                }
            }

            EvaluateMilestonesLocked(utcObserved, switched, activeModelShortName, milestones);
            (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
        }

        if (!persistAsync)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);

        return storedKey;
    }

    internal bool RecordPassiveSnapshot(
        string rawAccountKey,
        string? planType,
        IReadOnlyList<CodexAccountWindowSnapshot> windows,
        DateTimeOffset observedAt,
        out List<AgyMilestoneEvent> milestones,
        string? legacyRawAccountKey = null,
        bool isLiveFileTail = false,
        bool persistAsync = false)
    {
        milestones = [];
        if (string.IsNullOrWhiteSpace(rawAccountKey) || windows is null || windows.Count == 0)
            return false;

        var utcObserved = observedAt.ToUniversalTime();
        var cleanPlan = SanitizePlanType(planType);
        var cleanWindows = SanitizeWindows(windows);
        if (cleanWindows.Count == 0)
            return false;

        PersistedState stateToWrite;
        long versionToWrite;
        byte[]? saltToWrite;

        lock (_gate)
        {
            var storedKey = ComputeStoredKeyLocked(rawAccountKey);
            var legacyStoredKey = ComputeDistinctLegacyStoredKeyLocked(rawAccountKey, legacyRawAccountKey);

            if (legacyStoredKey is null)
            {
                // Never let legacy sessions lacking creator_user_id resurrect a collided workspace-only
                // slot once any composite seat has already been tracked for that workspace.
                if (HasAnyAccountWithLegacyWorkspaceLocked(storedKey))
                    return false;
            }

            var isMigratingActiveLegacy = legacyStoredKey is not null
                && !string.IsNullOrEmpty(_activeAccountKey)
                && string.Equals(_activeAccountKey, legacyStoredKey, StringComparison.OrdinalIgnoreCase);

            // While an authoritative live account is active on this machine, live incremental JSONL
            // appends can only come from the active account (resuming a thread created by a standby
            // seat still carries the old creator_user_id in session_meta).
            var isDifferentFromLiveActive = _hasLiveActive
                && !isMigratingActiveLegacy
                && !string.IsNullOrEmpty(_activeAccountKey)
                && !string.Equals(storedKey, _activeAccountKey, StringComparison.OrdinalIgnoreCase);
            if (isLiveFileTail && isDifferentFromLiveActive)
                return false;

            // Even during initial startup backfill, reject passive windows whose dual reset cycle
            // duplicates a different active account's windows (resumed-thread contamination).
            if (!isMigratingActiveLegacy
                && !string.IsNullOrEmpty(_activeAccountKey)
                && !string.Equals(storedKey, _activeAccountKey, StringComparison.OrdinalIgnoreCase)
                && _accounts.TryGetValue(_activeAccountKey, out var activeAcct)
                && WindowsMatchDuplicateAccountCycle(cleanWindows, activeAcct.Windows))
            {
                return false;
            }

            var migrated = legacyStoredKey is not null
                && TryMigrateLegacyWorkspaceAccountLocked(
                    storedKey,
                    legacyStoredKey,
                    cleanWindows,
                    isLive: false,
                    out _);

            if (_accounts.TryGetValue(storedKey, out var existing))
            {
                if (legacyStoredKey is not null) existing.LegacyWorkspaceKey ??= legacyStoredKey;
                if (existing.Windows.Count > 0 && utcObserved <= existing.LastObservedAtUtc)
                {
                    if (!migrated)
                        return false;
                    (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
                }
                else
                {
                    if (cleanPlan is not null) existing.PlanType = cleanPlan;
                    existing.LastObservedAtUtc = utcObserved;
                    existing.Windows = cleanWindows;
                    existing.LastObservedLive = false;
                    EvaluateStandbyReadyMilestonesLocked(utcObserved, milestones);
                    (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
                }
            }
            else
            {
                EvictIfNeededLocked(protectedKey: storedKey);
                var acct = new StoredAccount
                {
                    AccountKey = storedKey,
                    LegacyWorkspaceKey = legacyStoredKey,
                    Index = _nextIndex++,
                    PlanType = cleanPlan,
                    LastObservedLive = false,
                    FirstObservedAtUtc = utcObserved,
                    LastObservedAtUtc = utcObserved,
                    Windows = cleanWindows,
                };
                _accounts[storedKey] = acct;
                if (string.IsNullOrEmpty(_activeAccountKey))
                    _activeAccountKey = storedKey;
                EvaluateStandbyReadyMilestonesLocked(utcObserved, milestones);
                (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
            }
        }

        if (!persistAsync)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);

        return true;
    }

    internal List<AgyMilestoneEvent> EvaluateClockMilestones(DateTimeOffset nowUtc)
    {
        var milestones = new List<AgyMilestoneEvent>();
        lock (_gate)
        {
            EvaluateStandbyReadyMilestonesLocked(nowUtc.ToUniversalTime(), milestones);
        }
        return milestones;
    }

    internal TimeSpan? ComputeNextStandbyResetDelay(DateTimeOffset nowUtc)
    {
        var utcNow = nowUtc.ToUniversalTime();
        lock (_gate)
        {
            var effectiveActiveKey = ResolveEffectiveActiveKeyLocked(out var promotedStandby);
            DateTimeOffset? nearest = null;
            foreach (var acct in _accounts.Values)
            {
                if (acct.IsHidden) continue;
                var isPrimaryActive = !promotedStandby
                    && string.Equals(acct.AccountKey, effectiveActiveKey, StringComparison.OrdinalIgnoreCase);
                if (isPrimaryActive) continue;

                var w5 = FindFiveHourWindow(acct.Windows);
                if (w5 is null || w5.ResetsAt is not { } rt) continue;
                if (IsFiveHourWindowReady(w5, acct.LastObservedAtUtc, utcNow)) continue;

                var remainingMs = (rt - utcNow).TotalMilliseconds;
                if (remainingMs <= 0 || remainingMs > StandbyResetHorizonMs) continue;

                var target = rt.AddMilliseconds(StandbyResetGraceMs);
                if (nearest is null || target < nearest.Value)
                    nearest = target;
            }

            if (nearest is not { } wakeAt) return null;
            var delayMs = Math.Max(250.0, (wakeAt - utcNow).TotalMilliseconds);
            return TimeSpan.FromMilliseconds(delayMs);
        }
    }

    internal bool SetAlias(string key, string? alias, bool persistAsync = false)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var clean = AgyQuotaProvider.SanitizeAlias(alias);
        var normalizedAlias = string.IsNullOrEmpty(clean) ? null : clean;

        PersistedState stateToWrite;
        long versionToWrite;
        byte[]? saltToWrite;

        lock (_gate)
        {
            if (!_accounts.TryGetValue(key.Trim(), out var acct))
                return false;

            if (string.Equals(acct.Alias, normalizedAlias, StringComparison.Ordinal))
                return false;

            acct.Alias = normalizedAlias;
            (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
        }

        if (!persistAsync)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);
        return true;
    }

    internal bool HideAccount(string key, bool persistAsync = false)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;

        PersistedState stateToWrite;
        long versionToWrite;
        byte[]? saltToWrite;

        lock (_gate)
        {
            if (!_accounts.TryGetValue(key.Trim(), out var acct) || acct.IsHidden)
                return false;

            acct.IsHidden = true;
            _altFiveHourReadyState.Remove(acct.AccountKey);
            (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
        }

        if (!persistAsync)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);
        return true;
    }

    internal bool UnhideAccount(string key, bool persistAsync = false)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;

        PersistedState stateToWrite;
        long versionToWrite;
        byte[]? saltToWrite;

        lock (_gate)
        {
            if (!_accounts.TryGetValue(key.Trim(), out var acct) || !acct.IsHidden)
                return false;

            acct.IsHidden = false;
            (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
        }

        if (!persistAsync)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);
        return true;
    }

    internal bool RestoreAllHidden(bool persistAsync = false)
    {
        PersistedState? stateToWrite = null;
        long versionToWrite = 0;
        byte[]? saltToWrite = null;

        lock (_gate)
        {
            var changed = false;
            foreach (var acct in _accounts.Values)
            {
                if (acct.IsHidden)
                {
                    acct.IsHidden = false;
                    changed = true;
                }
            }

            if (!changed) return false;
            (stateToWrite, versionToWrite, saltToWrite) = PreparePersistLocked(persistAsync);
        }

        if (!persistAsync && stateToWrite is not null)
            WritePersistedStateToDisk(stateToWrite, versionToWrite, saltToWrite);
        return true;
    }

    internal CodexMultiAccountSnapshot GetSnapshot(CodexTelemetrySnapshot telemetry, DateTimeOffset nowUtc)
    {
        var utcNow = nowUtc.ToUniversalTime();
        var safeTelemetry = telemetry ?? CodexTelemetrySnapshot.Empty;

        lock (_gate)
        {
            var effectiveActiveKey = ResolveEffectiveActiveKeyLocked(out var promotedStandby);
            var ordered = _accounts.Values
                .OrderBy(a => a.Index)
                .ThenBy(a => a.AccountKey, StringComparer.Ordinal)
                .ToArray();

            var allList = new List<CodexAccountEntry>(ordered.Length);
            var visibleList = new List<CodexAccountEntry>(ordered.Length);

            foreach (var acct in ordered)
            {
                var isEffectiveActive = !acct.IsHidden
                    && !string.IsNullOrEmpty(effectiveActiveKey)
                    && string.Equals(acct.AccountKey, effectiveActiveKey, StringComparison.OrdinalIgnoreCase);
                var isCachedStandby = !isEffectiveActive || promotedStandby;

                var projectedWindows = ProjectWindows(acct.Windows, acct.LastObservedAtUtc, utcNow, isCachedStandby);
                var entry = new CodexAccountEntry(
                    AccountKey: acct.AccountKey,
                    Index: acct.Index,
                    Alias: string.IsNullOrEmpty(acct.Alias) ? null : acct.Alias,
                    PlanType: acct.PlanType,
                    IsActive: isEffectiveActive,
                    IsHidden: acct.IsHidden,
                    IsCachedStandby: isCachedStandby,
                    LastObservedAt: acct.LastObservedAtUtc,
                    Windows: projectedWindows);

                allList.Add(entry);
                if (!acct.IsHidden)
                    visibleList.Add(entry);
            }

            return new CodexMultiAccountSnapshot(
                ActiveAccountKey: visibleList.Count > 0 ? effectiveActiveKey : null,
                VisibleAccounts: visibleList,
                AllAccounts: allList,
                Telemetry: safeTelemetry);
        }
    }

    internal IReadOnlyList<CodexSettingsAccountItem> GetSettingsAccountItems(DateTimeOffset nowUtc)
    {
        var utcNow = nowUtc.ToUniversalTime();

        lock (_gate)
        {
            if (_accounts.Count == 0)
                return [];

            var effectiveActiveKey = ResolveEffectiveActiveKeyLocked(out var promotedStandby);
            var ordered = _accounts.Values
                .OrderBy(a => a.Index)
                .ThenBy(a => a.AccountKey, StringComparer.Ordinal)
                .ToArray();

            var items = new List<CodexSettingsAccountItem>(ordered.Length);
            foreach (var acct in ordered)
            {
                var isActive = !acct.IsHidden
                    && !string.IsNullOrEmpty(effectiveActiveKey)
                    && string.Equals(acct.AccountKey, effectiveActiveKey, StringComparison.OrdinalIgnoreCase);
                var isCachedStandby = !isActive || promotedStandby;
                var windows = ProjectWindows(acct.Windows, acct.LastObservedAtUtc, utcNow, isCachedStandby);
                var alias = AgyQuotaProvider.SanitizeAlias(acct.Alias);

                items.Add(new CodexSettingsAccountItem(
                    Key: acct.AccountKey,
                    Index: acct.Index,
                    Alias: alias,
                    IsActive: isActive,
                    IsHidden: acct.IsHidden,
                    QuotaSummary: FormatQuotaSummary(windows),
                    LastObservedAt: acct.LastObservedAtUtc));
            }
            return items;
        }
    }

    internal void FlushPendingWrites(int timeoutMs = 5000)
    {
        _persistIdle.Wait(timeoutMs);
        lock (_ioGate) { }
    }

    /// <summary>
    /// Removes only <c>accounts.json</c> and <c>account-salt.bin</c> managed by this store so
    /// <see cref="CodexPackage.Uninstall"/> can cleanly remove the data directory without touching
    /// any unrelated foreign files.
    /// </summary>
    internal void DeletePersistedFiles()
    {
        long deleteVersion;
        lock (_gate)
        {
            _accounts.Clear();
            _altFiveHourReadyState.Clear();
            _alertedAltResetCycles.Clear();
            _activeDropState.Clear();
            _activeAccountKey = null;
            _hasLiveActive = false;
            _nextIndex = 1;
            _salt = null;
            Volatile.Write(ref _saltPersisted, 0);
            _pendingState = null;
            deleteVersion = Interlocked.Increment(ref _persistVersion);
        }

        lock (_ioGate)
        {
            if (Volatile.Read(ref _persistVersion) != deleteVersion)
                return;

            foreach (var path in new[] { _accountsPath, _saltPath })
            {
                if (!File.Exists(path)) continue;
                PluginLocalPath.Check(path);
                File.Delete(path);
            }
        }
    }

    private string? ResolveEffectiveActiveKeyLocked(out bool promotedStandby)
    {
        promotedStandby = false;
        if (!string.IsNullOrEmpty(_activeAccountKey)
            && _accounts.TryGetValue(_activeAccountKey, out var live)
            && !live.IsHidden)
        {
            return live.AccountKey;
        }

        StoredAccount? best = null;
        foreach (var acct in _accounts.Values)
        {
            if (acct.IsHidden) continue;
            if (best is null
                || acct.LastObservedAtUtc > best.LastObservedAtUtc
                || (acct.LastObservedAtUtc == best.LastObservedAtUtc && acct.Index < best.Index))
            {
                best = acct;
            }
        }

        if (best is not null)
        {
            promotedStandby = true;
            return best.AccountKey;
        }

        return null;
    }

    private void EvaluateMilestonesLocked(
        DateTimeOffset nowUtc,
        bool switchedAccount,
        string? activeModelShortName,
        List<AgyMilestoneEvent> milestones)
    {
        if (switchedAccount)
            _activeDropState.Clear();

        EvaluateStandbyReadyMilestonesLocked(nowUtc, milestones);

        if (string.IsNullOrEmpty(_activeAccountKey)
            || !_accounts.TryGetValue(_activeAccountKey, out var active)
            || active.IsHidden)
        {
            return;
        }

        var w = FindFiveHourWindow(active.Windows)
            ?? active.Windows.FirstOrDefault(x => x.RemainingPercent.HasValue);
        if (w is null || w.RemainingPercent is not { } rawPct || !double.IsFinite(rawPct))
            return;

        var currPct = Math.Clamp(rawPct, 0.0, 100.0);
        var currBucket = BucketForPercent(currPct);
        var dropKey = (active.AccountKey, w.Key);

        if (switchedAccount || !_activeDropState.TryGetValue(dropKey, out var prev))
        {
            _activeDropState[dropKey] = new ActiveDropState(currPct, currBucket, w.ResetsAt);
            return;
        }

        var resetOccurred = (w.ResetsAt is { } crt && prev.ResetsAt is { } prt && (crt - prt).TotalSeconds > 60.0)
            || (currPct >= ReadyThresholdPercent && prev.LastPct < 95.0)
            || (currPct - prev.LastPct >= 15.0);

        if (resetOccurred)
        {
            _activeDropState[dropKey] = new ActiveDropState(currPct, currBucket, w.ResetsAt);
            return;
        }

        var prevFloor = BucketForPercent(prev.LastPct);
        var crossedDown = prevFloor > currBucket && currBucket < prev.LowestBucket;
        var nextLowest = Math.Min(prev.LowestBucket, currBucket);
        _activeDropState[dropKey] = new ActiveDropState(currPct, nextLowest, w.ResetsAt ?? prev.ResetsAt);

        if (crossedDown)
        {
            var displayPct = Math.Clamp((int)Math.Round(currPct, MidpointRounding.AwayFromZero), 0, 100);
            var poolLabel = w.DurationMinutes == 10080 ? "Codex 7d" : "Codex 5h";
            milestones.Add(new AgyMilestoneEvent(
                Kind: AgyMilestoneKind.QuotaDrop10,
                AccountLabel: ResolveAccountLabel(active),
                PoolLabel: poolLabel,
                Percent: displayPct,
                ActiveModel: string.IsNullOrWhiteSpace(activeModelShortName) ? null : activeModelShortName.Trim()));
        }
    }

    private void EvaluateStandbyReadyMilestonesLocked(DateTimeOffset nowUtc, List<AgyMilestoneEvent> milestones)
    {
        var effectiveActiveKey = ResolveEffectiveActiveKeyLocked(out var promotedStandby);
        var expiredBefore = nowUtc.AddDays(-7).ToUnixTimeSeconds();
        _alertedAltResetCycles.RemoveWhere(x => x.ResetUnixSeconds > 0 && x.ResetUnixSeconds < expiredBefore);

        foreach (var acct in _accounts.Values)
        {
            if (acct.IsHidden) continue;

            var isPrimaryActive = !promotedStandby
                && string.Equals(acct.AccountKey, effectiveActiveKey, StringComparison.OrdinalIgnoreCase);
            if (isPrimaryActive)
            {
                _altFiveHourReadyState.Remove(acct.AccountKey);
                continue;
            }

            var w5 = FindFiveHourWindow(acct.Windows);
            if (w5 is null) continue;

            var currReady = IsFiveHourWindowReady(w5, acct.LastObservedAtUtc, nowUtc);
            if (!_altFiveHourReadyState.TryGetValue(acct.AccountKey, out var prevReady))
            {
                _altFiveHourReadyState[acct.AccountKey] = currReady;
                continue;
            }

            _altFiveHourReadyState[acct.AccountKey] = currReady;
            if (!prevReady && currReady)
            {
                var resetCycle = w5.ResetsAt?.ToUnixTimeSeconds() ?? 0L;
                if (_alertedAltResetCycles.Add((acct.AccountKey, resetCycle)))
                {
                    milestones.Add(new AgyMilestoneEvent(
                        Kind: AgyMilestoneKind.AltFiveHourReady,
                        AccountLabel: ResolveAccountLabel(acct),
                        PoolLabel: "Codex",
                        Percent: 100,
                        ActiveModel: null));
                }
            }
        }
    }

    private static IReadOnlyList<CodexAccountWindowSnapshot> ProjectWindows(
        List<CodexAccountWindowSnapshot> rawWindows,
        DateTimeOffset lastObservedAtUtc,
        DateTimeOffset nowUtc,
        bool isCachedStandby)
    {
        if (rawWindows.Count == 0) return [];

        var result = new CodexAccountWindowSnapshot[rawWindows.Count];
        for (var i = 0; i < rawWindows.Count; i++)
        {
            var w = rawWindows[i];
            if (isCachedStandby && IsWindowPastReset(w, lastObservedAtUtc, nowUtc))
            {
                result[i] = w with
                {
                    RemainingPercent = 100.0,
                    BurnRatePercentPerHour = null,
                    EstimatedDepletion = null,
                    IsReset = true,
                };
            }
            else if (isCachedStandby)
            {
                result[i] = w with
                {
                    BurnRatePercentPerHour = null,
                    EstimatedDepletion = null,
                    IsReset = false,
                };
            }
            else
            {
                result[i] = w with { IsReset = false };
            }
        }
        return result;
    }

    private static bool IsWindowPastReset(CodexAccountWindowSnapshot w, DateTimeOffset lastObservedAtUtc, DateTimeOffset nowUtc) =>
        w.ResetsAt is { } resetsAt
        && nowUtc >= resetsAt
        && lastObservedAtUtc < resetsAt;

    private static bool IsFiveHourWindowReady(CodexAccountWindowSnapshot w5, DateTimeOffset lastObservedAtUtc, DateTimeOffset nowUtc) =>
        IsWindowPastReset(w5, lastObservedAtUtc, nowUtc)
        || (w5.RemainingPercent is { } pct && pct >= ReadyThresholdPercent);

    private static CodexAccountWindowSnapshot? FindFiveHourWindow(IReadOnlyList<CodexAccountWindowSnapshot> windows)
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

        return null;
    }

    private static int BucketForPercent(double pct) =>
        Math.Clamp((int)Math.Ceiling(pct / 10.0), 0, 10);

    private static string ResolveAccountLabel(StoredAccount acct)
    {
        var alias = AgyQuotaProvider.SanitizeAlias(acct.Alias);
        return !string.IsNullOrEmpty(alias) ? alias : Loc.Island.AgyAccountShort(acct.Index);
    }

    private static string FormatQuotaSummary(IReadOnlyList<CodexAccountWindowSnapshot> windows)
    {
        if (windows.Count == 0) return string.Empty;

        var parts = new List<string>(2);
        for (var i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (w.RemainingPercent is not { } pct || !double.IsFinite(pct)) continue;

            var tag = w.DurationMinutes switch
            {
                300 => "5h",
                10080 => "7d",
                > 0 and var m when m % 1440 == 0 => $"{m / 1440}d",
                > 0 and var m when m % 60 == 0 => $"{m / 60}h",
                > 0 and var m => $"{m}m",
                _ => string.Equals(w.Key, "secondary", StringComparison.OrdinalIgnoreCase) ? "7d" : "5h",
            };

            var rounded = Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 100);
            parts.Add($"{tag} {rounded}%");
            if (parts.Count >= 2) break;
        }

        return string.Join(" · ", parts);
    }

    private void EvictIfNeededLocked(string protectedKey)
    {
        while (_accounts.Count >= MaxAccounts)
        {
            StoredAccount? victim = null;
            foreach (var candidate in _accounts.Values)
            {
                if (string.Equals(candidate.AccountKey, protectedKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(candidate.AccountKey, _activeAccountKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (victim is null
                    || (candidate.IsHidden && !victim.IsHidden)
                    || (candidate.IsHidden == victim.IsHidden && candidate.LastObservedAtUtc < victim.LastObservedAtUtc)
                    || (candidate.IsHidden == victim.IsHidden
                        && candidate.LastObservedAtUtc == victim.LastObservedAtUtc
                        && candidate.Index < victim.Index))
                {
                    victim = candidate;
                }
            }

            if (victim is null) break;
            _accounts.Remove(victim.AccountKey);
            _altFiveHourReadyState.Remove(victim.AccountKey);
        }
    }

    private string? ComputeDistinctLegacyStoredKeyLocked(string rawAccountKey, string? legacyRawAccountKey)
    {
        if (string.IsNullOrWhiteSpace(legacyRawAccountKey))
            return null;
        if (string.Equals(rawAccountKey.Trim(), legacyRawAccountKey.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        var legacyStored = ComputeStoredKeyLocked(legacyRawAccountKey);
        return string.Equals(legacyStored, ComputeStoredKeyLocked(rawAccountKey), StringComparison.OrdinalIgnoreCase)
            ? null
            : legacyStored;
    }

    private StoredAccount? TryFindUniqueByLegacyWorkspaceLocked(string workspaceStoredKey)
    {
        StoredAccount? match = null;
        foreach (var acct in _accounts.Values)
        {
            if (!string.Equals(acct.LegacyWorkspaceKey, workspaceStoredKey, StringComparison.OrdinalIgnoreCase))
                continue;
            if (match is not null)
                return null;
            match = acct;
        }
        return match;
    }

    private bool HasAnyAccountWithLegacyWorkspaceLocked(string workspaceStoredKey)
    {
        foreach (var acct in _accounts.Values)
        {
            if (string.Equals(acct.LegacyWorkspaceKey, workspaceStoredKey, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool TryMigrateLegacyWorkspaceAccountLocked(
        string storedKey,
        string legacyStoredKey,
        List<CodexAccountWindowSnapshot> incomingWindows,
        bool isLive,
        out bool migratedActiveSlot)
    {
        migratedActiveSlot = false;
        if (!_accounts.TryGetValue(legacyStoredKey, out var legacyAcct) || legacyAcct.LegacyWorkspaceKey is not null)
            return false;

        if (!isLive)
        {
            // During passive session scans, only claim the legacy slot when reset timestamps match
            // so the live active seat (or matching reset cycle) inherits the existing slot/alias cleanly.
            if (_accounts.ContainsKey(storedKey) || !WindowsMatchLegacyReset(legacyAcct.Windows, incomingWindows))
                return false;
        }

        var wasActive = string.Equals(_activeAccountKey, legacyStoredKey, StringComparison.OrdinalIgnoreCase);
        _accounts.Remove(legacyStoredKey);
        _altFiveHourReadyState.Remove(legacyStoredKey);
        RemoveDropStateForAccountLocked(legacyStoredKey);

        if (_accounts.TryGetValue(storedKey, out var existingTarget))
        {
            if (string.IsNullOrEmpty(existingTarget.Alias) && !string.IsNullOrEmpty(legacyAcct.Alias))
                existingTarget.Alias = legacyAcct.Alias;
            existingTarget.LegacyWorkspaceKey ??= legacyStoredKey;
        }
        else
        {
            _accounts[storedKey] = new StoredAccount
            {
                AccountKey = storedKey,
                LegacyWorkspaceKey = legacyStoredKey,
                Index = legacyAcct.Index,
                Alias = legacyAcct.Alias,
                PlanType = legacyAcct.PlanType,
                IsHidden = legacyAcct.IsHidden,
                FirstObservedAtUtc = legacyAcct.FirstObservedAtUtc,
                // For live migration, always allow the fresh live snapshot to overwrite previously
                // collided workspace windows; for passive migration, preserve newer cached windows.
                LastObservedAtUtc = isLive ? DateTimeOffset.MinValue : legacyAcct.LastObservedAtUtc,
                Windows = isLive ? [] : legacyAcct.Windows,
            };
        }

        if (wasActive)
        {
            _activeAccountKey = storedKey;
            migratedActiveSlot = true;
        }

        return true;
    }

    private void RemoveDropStateForAccountLocked(string accountKey)
    {
        List<(string AccountKey, string WindowKey)>? staleKeys = null;
        foreach (var k in _activeDropState.Keys)
        {
            if (string.Equals(k.AccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
            {
                staleKeys ??= [];
                staleKeys.Add(k);
            }
        }
        if (staleKeys is not null)
        {
            foreach (var k in staleKeys)
                _activeDropState.Remove(k);
        }
    }

    private static bool WindowsMatchDualResetCycle(
        IReadOnlyList<CodexAccountWindowSnapshot> a,
        IReadOnlyList<CodexAccountWindowSnapshot> b)
    {
        DateTimeOffset? aPri = null, aSec = null, bPri = null, bSec = null;
        for (var i = 0; i < a.Count; i++)
        {
            if (string.Equals(a[i].Key, "primary", StringComparison.OrdinalIgnoreCase)) aPri = a[i].ResetsAt;
            else if (string.Equals(a[i].Key, "secondary", StringComparison.OrdinalIgnoreCase)) aSec = a[i].ResetsAt;
        }
        for (var i = 0; i < b.Count; i++)
        {
            if (string.Equals(b[i].Key, "primary", StringComparison.OrdinalIgnoreCase)) bPri = b[i].ResetsAt;
            else if (string.Equals(b[i].Key, "secondary", StringComparison.OrdinalIgnoreCase)) bSec = b[i].ResetsAt;
        }

        return aPri is { } ap && bPri is { } bp && Math.Abs((ap - bp).TotalSeconds) <= 15.0
            && aSec is { } aS && bSec is { } bS && Math.Abs((aS - bS).TotalSeconds) <= 15.0;
    }

    private static bool WindowsMatchDuplicateAccountCycle(
        IReadOnlyList<CodexAccountWindowSnapshot> candidate,
        IReadOnlyList<CodexAccountWindowSnapshot> active)
    {
        if (WindowsMatchDualResetCycle(candidate, active))
            return true;

        // Single-window fallback: only reject if both reset anchor (+/-10s) AND remaining % (+/-3%) align.
        if (candidate.Count == 1 && active.Count >= 1)
        {
            var cw = candidate[0];
            if (cw.ResetsAt is { } crt && cw.RemainingPercent is { } cp)
            {
                for (var i = 0; i < active.Count; i++)
                {
                    var aw = active[i];
                    if (!string.Equals(cw.Key, aw.Key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (aw.ResetsAt is { } art && aw.RemainingPercent is { } ap
                        && Math.Abs((crt - art).TotalSeconds) <= 10.0
                        && Math.Abs(cp - ap) <= 3.0)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool WindowsMatchLegacyReset(
        IReadOnlyList<CodexAccountWindowSnapshot> legacyWindows,
        IReadOnlyList<CodexAccountWindowSnapshot> incomingWindows)
    {
        for (var i = 0; i < legacyWindows.Count; i++)
        {
            var lw = legacyWindows[i];
            if (lw.ResetsAt is not { } lrt) continue;
            for (var j = 0; j < incomingWindows.Count; j++)
            {
                var iw = incomingWindows[j];
                if (!string.Equals(lw.Key, iw.Key, StringComparison.OrdinalIgnoreCase)) continue;
                if (iw.ResetsAt is not { } irt) continue;
                if (Math.Abs((lrt - irt).TotalSeconds) <= 120.0)
                    return true;
            }
        }
        return false;
    }

    private string ComputeStoredKeyLocked(string rawAccountKey)
    {
        var salt = EnsureSaltLocked();
        var normalized = rawAccountKey.Trim().ToLowerInvariant();
        var mac = HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(mac, 0, 8).ToLowerInvariant();
    }

    private byte[] EnsureSaltLocked()
    {
        if (_salt is { Length: SaltBytesLength })
            return _salt;

        // 绝不在持 _gate 期间做 WriteThrough 写盘；salt 落盘随 WritePersistedStateToDisk 在 _ioGate 内完成。
        _salt = RandomNumberGenerator.GetBytes(SaltBytesLength);
        Volatile.Write(ref _saltPersisted, 0);
        return _salt;
    }

    private void LoadExistingReadOnly()
    {
        try
        {
            if (File.Exists(_saltPath))
            {
                PluginLocalPath.Check(_saltPath);
                var saltBytes = File.ReadAllBytes(_saltPath);
                if (saltBytes.Length == SaltBytesLength)
                {
                    _salt = saltBytes;
                    Volatile.Write(ref _saltPersisted, 1);
                }
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[codex-accounts] salt load skipped: {ex.GetType().Name}");
        }

        if (!File.Exists(_accountsPath))
            return;

        try
        {
            PluginLocalPath.Check(_accountsPath);
            var info = new FileInfo(_accountsPath);
            if (!info.Exists || info.Length == 0 || info.Length > 256 * 1024)
                return;

            var json = File.ReadAllText(_accountsPath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize<PersistedState>(json, JsonOptions);
            if (state?.Accounts is null)
                return;

            var maxIndex = 0;
            foreach (var raw in state.Accounts.Take(MaxAccounts))
            {
                if (!IsValidStoredKey(raw.AccountKey)) continue;
                var key = raw.AccountKey.ToLowerInvariant();
                if (_accounts.ContainsKey(key)) continue;

                var index = raw.Index > 0 ? raw.Index : maxIndex + 1;
                if (index > maxIndex) maxIndex = index;

                var alias = AgyQuotaProvider.SanitizeAlias(raw.Alias);
                var windows = new List<CodexAccountWindowSnapshot>();
                if (raw.Windows is not null)
                {
                    foreach (var w in raw.Windows.Take(6))
                    {
                        if (string.IsNullOrWhiteSpace(w.Key)) continue;
                        var remaining = w.RemainingPercent is { } p && double.IsFinite(p)
                            ? Math.Clamp(p, 0.0, 100.0)
                            : (double?)null;
                        var duration = w.DurationMinutes is >= 1 and <= 525600 ? w.DurationMinutes : null;
                        windows.Add(new CodexAccountWindowSnapshot(
                            Key: w.Key.Trim(),
                            DurationMinutes: duration,
                            RemainingPercent: remaining,
                            ResetsAt: w.ResetsAtUtc?.ToUniversalTime()));
                    }
                }

                var legacyWorkspaceKey = IsValidStoredKey(raw.LegacyWorkspaceKey)
                    ? raw.LegacyWorkspaceKey!.Trim().ToLowerInvariant()
                    : null;

                _accounts[key] = new StoredAccount
                {
                    AccountKey = key,
                    LegacyWorkspaceKey = legacyWorkspaceKey,
                    Index = index,
                    Alias = string.IsNullOrEmpty(alias) ? null : alias,
                    PlanType = SanitizePlanType(raw.PlanType),
                    IsHidden = raw.IsHidden,
                    LastObservedLive = raw.LastObservedLive,
                    FirstObservedAtUtc = raw.FirstObservedAtUtc == default ? raw.LastObservedAtUtc.ToUniversalTime() : raw.FirstObservedAtUtc.ToUniversalTime(),
                    LastObservedAtUtc = raw.LastObservedAtUtc.ToUniversalTime(),
                    Windows = windows,
                };
            }

            _nextIndex = Math.Max(state.NextIndex, maxIndex + 1);
            if (!string.IsNullOrWhiteSpace(state.ActiveAccountKey)
                && _accounts.ContainsKey(state.ActiveAccountKey.Trim()))
            {
                _activeAccountKey = state.ActiveAccountKey.Trim().ToLowerInvariant();
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[codex-accounts] accounts.json load failed: {ex.GetType().Name}");
            _accounts.Clear();
            _activeAccountKey = null;
            _nextIndex = 1;
        }
    }

    private (PersistedState State, long Version, byte[]? SaltToPersist) PreparePersistLocked(bool enqueueBackground)
    {
        var version = Interlocked.Increment(ref _persistVersion);
        var state = new PersistedState
        {
            SchemaVersion = 1,
            ActiveAccountKey = _activeAccountKey,
            NextIndex = _nextIndex,
            Accounts = _accounts.Values
                .OrderBy(a => a.Index)
                .ThenBy(a => a.AccountKey, StringComparer.Ordinal)
                .Select(a => new PersistedAccount
                {
                    AccountKey = a.AccountKey,
                    LegacyWorkspaceKey = a.LegacyWorkspaceKey,
                    Index = a.Index,
                    Alias = string.IsNullOrEmpty(a.Alias) ? null : a.Alias,
                    PlanType = a.PlanType,
                    IsHidden = a.IsHidden,
                    LastObservedLive = a.LastObservedLive,
                    FirstObservedAtUtc = a.FirstObservedAtUtc,
                    LastObservedAtUtc = a.LastObservedAtUtc,
                    Windows = a.Windows.Select(w => new PersistedWindow
                    {
                        Key = w.Key,
                        DurationMinutes = w.DurationMinutes,
                        RemainingPercent = w.RemainingPercent,
                        ResetsAtUtc = w.ResetsAt?.ToUniversalTime(),
                    }).ToList(),
                })
                .ToList(),
        };

        var saltToPersist = Volatile.Read(ref _saltPersisted) == 0 && _salt is { Length: SaltBytesLength }
            ? _salt
            : null;

        if (enqueueBackground)
        {
            _pendingState = state;
            _pendingVersion = version;
            if (!_persistWorkerRunning)
            {
                _persistWorkerRunning = true;
                _persistIdle.Reset();
                _ = Task.Run(RunPersistBackgroundLoop);
            }
        }
        else
        {
            // 同步写盘前清掉更早的待落盘队列，由当前最新快照直接覆写
            _pendingState = null;
        }

        return (state, version, saltToPersist);
    }

    private void RunPersistBackgroundLoop()
    {
        try
        {
            while (true)
            {
                PersistedState? state;
                long version;
                byte[]? salt;
                lock (_gate)
                {
                    if (_pendingState is null)
                    {
                        _persistWorkerRunning = false;
                        _persistIdle.Set();
                        return;
                    }
                    state = _pendingState;
                    version = _pendingVersion;
                    salt = Volatile.Read(ref _saltPersisted) == 0 ? _salt : null;
                    _pendingState = null;
                }

                WritePersistedStateToDisk(state, version, salt);
            }
        }
        catch
        {
            lock (_gate)
            {
                _persistWorkerRunning = false;
                _persistIdle.Set();
            }
            throw;
        }
    }

    private void WritePersistedStateToDisk(PersistedState persisted, long version, byte[]? saltToPersist)
    {
        lock (_ioGate)
        {
            if (version < Volatile.Read(ref _persistVersion))
                return;

            try
            {
                BeforeDiskWriteHookForTest?.Invoke();
                if (version < Volatile.Read(ref _persistVersion))
                    return;

                PluginLocalPath.Check(_dataDir);
                PluginLocalPath.Check(_accountsPath);
                Directory.CreateDirectory(_dataDir);

                if (saltToPersist is { Length: SaltBytesLength } && Volatile.Read(ref _saltPersisted) == 0)
                {
                    PersistSaltToDiskLocked(saltToPersist);
                }

                // Never commit keys that cannot be matched on the next launch. A later
                // observation will retry the same in-memory salt and account snapshot.
                if (Volatile.Read(ref _saltPersisted) == 0)
                    return;

                AtomicFile.WriteJson(_accountsPath, persisted, JsonOptions);
                Interlocked.Increment(ref _diskWriteCount);
            }
            catch (Exception ex)
            {
                Diag.Log($"[codex-accounts] accounts.json write failed: {ex.GetType().Name}");
            }
        }
    }

    private void PersistSaltToDiskLocked(byte[] salt)
    {
        try
        {
            PluginLocalPath.Check(_saltPath);
            var tmp = $"{_saltPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256, FileOptions.WriteThrough))
                {
                    fs.Write(salt, 0, salt.Length);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(tmp, _saltPath, overwrite: true);
                Volatile.Write(ref _saltPersisted, 1);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[codex-accounts] salt persist failed: {ex.GetType().Name}");
        }
    }

    private static List<CodexAccountWindowSnapshot> SanitizeWindows(IReadOnlyList<CodexAccountWindowSnapshot>? windows)
    {
        if (windows is null || windows.Count == 0) return [];
        var list = new List<CodexAccountWindowSnapshot>(Math.Min(windows.Count, 6));
        for (var i = 0; i < windows.Count && list.Count < 6; i++)
        {
            var w = windows[i];
            if (string.IsNullOrWhiteSpace(w.Key)) continue;
            var remaining = w.RemainingPercent is { } p && double.IsFinite(p)
                ? Math.Clamp(p, 0.0, 100.0)
                : (double?)null;
            var duration = w.DurationMinutes is >= 1 and <= 525600 ? w.DurationMinutes : null;
            var burn = w.BurnRatePercentPerHour is { } br && double.IsFinite(br) && br > 0 ? br : (double?)null;
            var eta = w.EstimatedDepletion is { } d && d > TimeSpan.Zero ? d : (TimeSpan?)null;
            list.Add(new CodexAccountWindowSnapshot(
                Key: w.Key.Trim(),
                DurationMinutes: duration,
                RemainingPercent: remaining,
                ResetsAt: w.ResetsAt?.ToUniversalTime(),
                BurnRatePercentPerHour: burn,
                EstimatedDepletion: eta,
                IsReset: false));
        }
        return list;
    }

    private static string? SanitizePlanType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 24) return null;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                  || c == '-' || c == '_' || c == ' '))
                return null;
        }
        return trimmed;
    }

    private static bool IsValidStoredKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 8 || value.Length > 64) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }
}
