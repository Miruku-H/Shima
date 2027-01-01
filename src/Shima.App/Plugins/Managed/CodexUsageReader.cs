using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shima.Core;
using Shima.Providers;

namespace Shima.Plugins;

/// <summary>
/// Strictly read-only, event-driven incremental JSONL telemetry reader for local Codex sessions
/// (<c>%USERPROFILE%\.codex\sessions\**\*.jsonl</c>).
///
/// Privacy &amp; CPU invariants:
/// - NEVER retains user prompts, assistant messages, tool outputs, conversation titles, emails, or <c>cwd</c> paths.
/// - Reads ONLY newly appended bytes via tracked byte offsets and pre-filters irrelevant lines with zero allocations.
/// - Fully event-driven via <see cref="FileSystemWatcher"/>; disarms all timers and detaches watchers when suspended (0% idle CPU).
/// - Excludes Shima's own companion <c>Shima.CodexQuota.exe</c> / child <c>codex.exe</c> PID tree from host-alive checks.
/// </summary>
internal sealed partial class CodexUsageReader : IDisposable
{
    private const long SevenDaysMs = 7L * 24 * 60 * 60 * 1000;
    private const long ActiveTurnMaxFileAgeMs = 2L * 60 * 60 * 1000;
    private const long ActiveTurnStaleAfterMs = 15L * 60 * 1000;
    private const long StopDebounceMs = AgyQuotaProvider.StopDebounceMs;
    private const int MaxTrackedFiles = 256;
    private const int MaxTopModels = 6;
    private const int MaxLineBytes = 512 * 1024;
    private const int ReadChunkBytes = 1024 * 1024;
    private const long MaxBytesPerFilePerPass = 256L * 1024 * 1024;
    private const int MaxUsageRecordsPerFile = 2048;

    private const int MaxContextSamplesPerSession = 16;
    private const long ContextSampleWindowMs = 15L * 60 * 1000;
    private const long ContextSampleMinIntervalMs = 30_000L;
    private const long ContextCompactionMinSavedTokens = 10_000L;
    private const double ContextCompactionMinDropRatio = 0.25;
    private const long ContextCompactionBadgeTtlMs = 10L * 60 * 1000;
    private const double ContextWarningThreshold = 0.80;
    private const double ContextWarningResetThreshold = 0.75;
    private const double ContextCriticalThreshold = 0.92;
    private const double ContextCriticalResetThreshold = 0.87;
    private const double ContextOverflowResetThreshold = 0.97;

    private static readonly TimeSpan IdleWatcherDebounce = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ActiveWatcherDebounce = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan ActiveHeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WatcherRetryInterval = TimeSpan.FromSeconds(60);

    private static readonly byte[] TagSessionMeta = "session_meta"u8.ToArray();
    private static readonly byte[] TagTurnContext = "turn_context"u8.ToArray();
    private static readonly byte[] TagEventMsg = "event_msg"u8.ToArray();
    private static readonly byte[] TagTokenUsageRecord = "token_usage_record"u8.ToArray();
    private static readonly byte[] TagTaskStarted = "task_started"u8.ToArray();
    private static readonly byte[] TagTaskComplete = "task_complete"u8.ToArray();
    private static readonly byte[] TagTurnAborted = "turn_aborted"u8.ToArray();
    private static readonly byte[] TagTokenCount = "token_count"u8.ToArray();

    private readonly record struct ModelUsageSample(string FullName, string ShortName, long Tokens, long TimestampMs);

    private sealed class ContextTrackState
    {
        public List<(long AtMs, long UsedTokens)> Samples { get; } = [];
        public long LastUsedTokens { get; set; }
        public long LastMaxTokens { get; set; }
        public int HighestAlertLevel { get; set; }
        public long? LastCompactedSavedTokens { get; set; }
        public long? LastCompactedAtMs { get; set; }
        public bool BaselineSeeded { get; set; }
    }

    private sealed class SessionFileState
    {
        public required string FullPath { get; init; }
        public required string OpaqueSessionKey { get; set; }
        public required string TaskKey { get; init; }
        public long ByteOffset { get; set; }
        public bool SkippingOversizedLine { get; set; }
        public long LastFileLength { get; set; }
        public long LastWriteUtcTicks { get; set; }
        public string? RawAccountKeyHash { get; set; }
        public string? LegacyWorkspaceKeyHash { get; set; }
        public bool IsSubagent { get; set; }
        public string? CurrentModelRaw { get; set; }
        public string? CurrentEffort { get; set; }
        public string? CurrentModelFull { get; set; }
        public string? CurrentModelShort { get; set; }
        public long LastModelEventMs { get; set; }
        public long? ModelContextWindow { get; set; }
        public bool TurnActive { get; set; }
        public string? TurnKey { get; set; }
        public long QuietThroughByte { get; set; }
        public long LiveSinceMs { get; set; }
        public bool SilentLine { get; set; }
        public bool TurnHadError { get; set; }
        public AgyMilestoneKind? PendingAgentAlert { get; set; }
        public long TurnStartedAtMs { get; set; }
        public long LastActivityMs { get; set; }
        public string ActivePhase { get; set; } = "Running";
        public AgyContextWindowSnapshot? LatestContext { get; set; }
        public ContextTrackState ContextTrack { get; } = new();
        public List<ModelUsageSample> UsageRecords { get; } = [];
        public long LastEmittedRateLimitsMs { get; set; } = long.MinValue;
        public long? LastValidPrimaryResetSec { get; set; }
        public long? LastValidSecondaryResetSec { get; set; }
        public bool RateLimitsContaminated { get; set; }
        public CodexPassiveRateLimitObservation? LastCleanPassiveObservation { get; set; }

        public void ResetParsedState()
        {
            ByteOffset = 0;
            SkippingOversizedLine = false;
            RawAccountKeyHash = null;
            LegacyWorkspaceKeyHash = null;
            IsSubagent = false;
            CurrentModelRaw = null;
            CurrentEffort = null;
            CurrentModelFull = null;
            CurrentModelShort = null;
            LastModelEventMs = 0;
            ModelContextWindow = null;
            TurnActive = false;
            TurnKey = null;
            TurnHadError = false;
            PendingAgentAlert = null;
            QuietThroughByte = 0;
            TurnStartedAtMs = 0;
            LastActivityMs = 0;
            ActivePhase = "Running";
            LatestContext = null;
            ContextTrack.Samples.Clear();
            ContextTrack.LastUsedTokens = 0;
            ContextTrack.LastMaxTokens = 0;
            ContextTrack.HighestAlertLevel = 0;
            ContextTrack.LastCompactedSavedTokens = null;
            ContextTrack.LastCompactedAtMs = null;
            ContextTrack.BaselineSeeded = false;
            UsageRecords.Clear();
            LastEmittedRateLimitsMs = long.MinValue;
            LastValidPrimaryResetSec = null;
            LastValidSecondaryResetSec = null;
            RateLimitsContaminated = false;
            LastCleanPassiveObservation = null;
        }
    }

    private readonly string _sessionsDir;
    private readonly TimeProvider _clock;
    private readonly Func<bool>? _isExternalCodexAlive;
    private readonly Func<int?>? _excludedCompanionPidProvider;

    private readonly Lock _gate = new();
    private readonly Lock _suspendGate = new();
    private readonly Dictionary<string, SessionFileState> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirtyPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly AgyQuotaProvider.RunningDebounceState _runningDebounce = new(StopDebounceMs);

    private readonly Timer _debounceTimer;
    private readonly Timer _stopDebounceTimer;
    private readonly Timer _activeHeartbeatTimer;
    private readonly Timer _watcherRetryTimer;

    private FileSystemWatcher? _watcher;
    private CodexTelemetrySnapshot _currentTelemetry = CodexTelemetrySnapshot.Empty;
    private bool _started;
    private bool _suspended;
    private bool _disposed;
    private bool _baselineEstablished;
    private bool _forceFullDiscovery = true;
    private bool _scanRunning;
    private long? _agentBaselineMs;
    private bool _scanPending;
    private int _suspendGeneration;
    private int _runGeneration;

    private bool _debounceArmed;
    private bool _stopDebounceArmed;
    private bool _heartbeatArmed;
    private bool _watcherRetryArmed;

    internal event Action<CodexTelemetrySnapshot>? TelemetryChanged;
    internal event Action<AgyMilestoneEvent>? MilestoneTriggered;
    internal event Action<CodexPassiveRateLimitObservation>? PassiveRateLimitsObserved;

    internal CodexUsageReader(
        string? sessionsDir = null,
        TimeProvider? clock = null,
        Func<bool>? isExternalCodexAlive = null,
        Func<int?>? excludedCompanionPidProvider = null)
    {
        _sessionsDir = string.IsNullOrWhiteSpace(sessionsDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions")
            : Path.GetFullPath(sessionsDir);
        _clock = clock ?? TimeProvider.System;
        _isExternalCodexAlive = isExternalCodexAlive;
        _excludedCompanionPidProvider = excludedCompanionPidProvider;

        _debounceTimer = new Timer(_ => OnDebounceTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _stopDebounceTimer = new Timer(_ => OnStopDebounceTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _activeHeartbeatTimer = new Timer(_ => OnActiveHeartbeatTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _watcherRetryTimer = new Timer(_ => OnWatcherRetryTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal CodexTelemetrySnapshot CurrentTelemetry
    {
        get
        {
            lock (_gate) return _currentTelemetry;
        }
    }

    internal bool IsRunning
    {
        get
        {
            lock (_gate) return _runningDebounce.IsRunning;
        }
    }

    internal bool IsSuspended
    {
        get
        {
            lock (_gate) return _suspended;
        }
    }

    internal bool IsWatcherActiveForTest
    {
        get
        {
            lock (_gate) return _watcher is not null;
        }
    }

    internal bool IsAnyTimerRunningForTest
    {
        get
        {
            lock (_gate) return _debounceArmed || _stopDebounceArmed || _heartbeatArmed || _watcherRetryArmed;
        }
    }

    internal long GetFileByteOffsetForTest(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        lock (_gate) return _files.TryGetValue(full, out var state) ? state.ByteOffset : -1L;
    }

    internal CodexTelemetrySnapshot GetCurrentTelemetryWithLiveElapsed()
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            var snapshot = _currentTelemetry;
            if (snapshot.RunningTasks.Count == 0)
                return snapshot;

            var updated = new AgyRunningTaskInfo[snapshot.RunningTasks.Count];
            for (var i = 0; i < snapshot.RunningTasks.Count; i++)
            {
                var task = snapshot.RunningTasks[i];
                SessionFileState? matched = null;
                foreach (var state in _files.Values)
                {
                    if (state.TurnActive && string.Equals(state.TaskKey, task.TaskKey, StringComparison.Ordinal))
                    {
                        matched = state;
                        break;
                    }
                }

                updated[i] = matched is not null
                    ? task with { Elapsed = TimeSpan.FromMilliseconds(Math.Max(0L, nowMs - matched.TurnStartedAtMs)) }
                    : task;
            }

            return snapshot with { RunningTasks = updated };
        }
    }

    internal void Start()
    {
        bool startSuspended;
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
            _runGeneration++;
            _forceFullDiscovery = true;
            startSuspended = _suspended;
        }

        if (startSuspended)
            return;

        TryAttachWatcher();
        RequestRefresh();
    }

    internal void SetSuspended(bool suspended)
    {
        lock (_suspendGate)
        {
            var shouldResumeWork = false;
            lock (_gate)
            {
                if (_disposed || _suspended == suspended) return;
                _suspended = suspended;
                _suspendGeneration++;
                _agentBaselineMs = null;

                if (suspended)
                {
                    _scanPending = false;
                    DisarmAllTimersLocked();
                }
                else
                {
                    shouldResumeWork = _started;
                    if (shouldResumeWork) _forceFullDiscovery = true;
                }
            }

            if (suspended)
            {
                DetachWatcher();
                return;
            }

            if (!shouldResumeWork)
                return;

            TryAttachWatcher();
            RequestRefresh();
        }
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _started = false;
            _runGeneration++;
            _scanPending = false;
            _dirtyPaths.Clear();
            _files.Clear();
            _runningDebounce.Reset();
            _baselineEstablished = false;
            _agentBaselineMs = null;
            _forceFullDiscovery = true;
            _currentTelemetry = CodexTelemetrySnapshot.Empty;
            DisarmAllTimersLocked();
        }

        DetachWatcher();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();
        _debounceTimer.Dispose();
        _stopDebounceTimer.Dispose();
        _activeHeartbeatTimer.Dispose();
        _watcherRetryTimer.Dispose();
    }

    internal CodexTelemetrySnapshot RefreshNowForTest()
    {
        lock (_gate)
        {
            _forceFullDiscovery = true;
        }
        return ExecuteScanPass(requireStarted: false);
    }

    internal IReadOnlyList<CodexPassiveRateLimitObservation> GetCleanPassiveObservations()
    {
        lock (_gate)
        {
            if (_files.Count == 0) return [];
            var list = new List<CodexPassiveRateLimitObservation>();
            foreach (var state in _files.Values)
            {
                if (state.LastCleanPassiveObservation is { } obs)
                    list.Add(obs with { IsInitialBackfill = true });
            }
            list.Sort(static (a, b) => a.ObservedAt.CompareTo(b.ObservedAt));
            return list;
        }
    }

    internal bool EvaluateStopDebounceNowForTest()
    {
        _ = ExecuteScanPass(requireStarted: false);
        lock (_gate) return _runningDebounce.IsRunning;
    }

    private void RequestRefresh()
    {
        var shouldStart = false;
        lock (_gate)
        {
            if (_disposed || !_started || _suspended) return;
            if (_scanRunning)
            {
                _scanPending = true;
                return;
            }
            _scanRunning = true;
            _scanPending = false;
            shouldStart = true;
        }

        if (shouldStart)
            _ = Task.Run(RunScanLoop);
    }

    private void RunScanLoop()
    {
        while (true)
        {
            bool canRun;
            lock (_gate)
            {
                canRun = !_disposed && _started && !_suspended;
            }

            if (canRun)
            {
                try
                {
                    _ = ExecuteScanPass(requireStarted: true);
                }
                catch (Exception ex)
                {
                    Diag.Log($"[codex-usage] scan failed: {ex.GetType().Name}");
                }
            }

            lock (_gate)
            {
                if (_disposed || !_started || _suspended || !_scanPending)
                {
                    _scanRunning = false;
                    _scanPending = false;
                    return;
                }
                _scanPending = false;
            }
        }
    }

    private CodexTelemetrySnapshot ExecuteScanPass(bool requireStarted)
    {
        int runGen;
        int suspendGen;
        long? agentBaseline;
        bool fullDiscovery;
        List<string>? dirtySnapshot = null;

        lock (_gate)
        {
            if (_disposed || (requireStarted && (!_started || _suspended)))
                return _currentTelemetry;
            runGen = _runGeneration;
            suspendGen = _suspendGeneration;
            agentBaseline = _agentBaselineMs;
            fullDiscovery = _forceFullDiscovery;
            _forceFullDiscovery = false;
            if (_dirtyPaths.Count > 0)
            {
                dirtySnapshot = [.. _dirtyPaths];
                _dirtyPaths.Clear();
            }
        }

        var nowUtc = _clock.GetUtcNow();
        var nowMs = nowUtc.ToUnixTimeMilliseconds();
        var sevenDayCutoffUtc = nowUtc.AddMilliseconds(-SevenDaysMs - 60_000L).UtcDateTime;

        var candidateFiles = new List<(string FullPath, long Length, long WriteTicks)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (fullDiscovery)
        {
            DiscoverRecentJsonlFiles(_sessionsDir, sevenDayCutoffUtc, candidateFiles, seenPaths);
        }

        if (dirtySnapshot is not null)
        {
            foreach (var dirty in dirtySnapshot)
            {
                if (!seenPaths.Add(dirty)) continue;
                try
                {
                    var fi = new FileInfo(dirty);
                    if (fi.Exists && fi.Length > 0 && fi.LastWriteTimeUtc >= sevenDayCutoffUtc)
                        candidateFiles.Add((fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks));
                }
                catch (Exception ex)
                {
                    Diag.RecordSwallowed("CodexUsageReader", ex);
                    // Ignore transient delete/rename race.
                }
            }
        }

        // Also re-check any currently tracked active-turn files so stale/completed writes are never missed.
        // Snapshot paths under _gate first so FileInfo syscalls never stall UI-thread IsRunning/telemetry reads.
        List<string>? activeTurnPaths = null;
        lock (_gate)
        {
            foreach (var state in _files.Values)
            {
                if (!state.TurnActive || !seenPaths.Add(state.FullPath)) continue;
                activeTurnPaths ??= [];
                activeTurnPaths.Add(state.FullPath);
            }
        }

        if (activeTurnPaths is not null)
        {
            for (var i = 0; i < activeTurnPaths.Count; i++)
            {
                try
                {
                    var fi = new FileInfo(activeTurnPaths[i]);
                    if (fi.Exists && fi.Length > 0)
                        candidateFiles.Add((fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks));
                }
                catch (Exception ex) { Diag.RecordSwallowed("CodexUsageReader", ex); }
            }
        }

        var passiveObservations = new List<CodexPassiveRateLimitObservation>();
        var milestones = new List<AgyMilestoneEvent>();

        bool suppressMilestones;
        lock (_gate)
        {
            suppressMilestones = !_baselineEstablished;
        }

        foreach (var (fullPath, length, writeTicks) in candidateFiles)
        {
            SessionFileState state;
            lock (_gate)
            {
                if (_disposed || runGen != _runGeneration || (requireStarted && (!_started || _suspended || suspendGen != _suspendGeneration)))
                    return _currentTelemetry;

                if (!_files.TryGetValue(fullPath, out state!))
                {
                    var opaque = HashOpaqueKey(Path.GetFileNameWithoutExtension(fullPath));
                    state = new SessionFileState
                    {
                        FullPath = fullPath,
                        OpaqueSessionKey = opaque,
                        // Forked agents may inherit the parent session_meta. Each tracked file
                        // owns its own turn, elapsed clock and context, even after a metadata replay.
                        TaskKey = $"#{HashOpaqueKey(fullPath)}",
                    };
                    _files[fullPath] = state;
                }
            }

            if (length < state.ByteOffset)
            {
                state.ResetParsedState();
                state.QuietThroughByte = length;
            }

            if (agentBaseline is null) state.QuietThroughByte = length;
            state.LiveSinceMs = agentBaseline ?? nowMs;
            state.PendingAgentAlert = null;
            if (length > state.ByteOffset || writeTicks != state.LastWriteUtcTicks)
            {
                var fallbackEventMs = new DateTimeOffset(writeTicks, TimeSpan.Zero).ToUnixTimeMilliseconds();
                ReadIncrementalJsonl(state, length, fallbackEventMs, nowMs, suppressMilestones, milestones, passiveObservations);
                // Only the latest live transition of a turn matters. A same-pass terminal
                // event supersedes an earlier prompt; historical backfill stays silent.
                if (agentBaseline is not null && !state.IsSubagent && state.PendingAgentAlert is { } kind)
                    milestones.Add(AgentAlerts.Event(kind, codex: true) with { AgentScope = state.OpaqueSessionKey });
                state.LastFileLength = length;
                state.LastWriteUtcTicks = writeTicks;
            }
        }

        // Check external host liveness ONLY if at least one session currently has an unfinished turn.
        bool anyUnfinishedTurn;
        lock (_gate)
        {
            anyUnfinishedTurn = false;
            foreach (var s in _files.Values)
            {
                if (s.TurnActive)
                {
                    anyUnfinishedTurn = true;
                    break;
                }
            }
        }

        var hostAlive = !anyUnfinishedTurn || CheckExternalCodexAlive();

        CodexTelemetrySnapshot nextTelemetry;
        bool telemetryChanged;
        long? stopDelayMs;
        bool isDebouncedRunning;

        lock (_gate)
        {
            if (_disposed || runGen != _runGeneration || (requireStarted && (!_started || _suspended || suspendGen != _suspendGeneration)))
                return _currentTelemetry;

            PruneTrackedFilesLocked(nowUtc.UtcDateTime);

            var (snapshot, rawRunning) = BuildTelemetrySnapshotLocked(nowMs, hostAlive);
            bool debouncedChanged;
            if (!hostAlive && anyUnfinishedTurn)
            {
                var wasRunning = _runningDebounce.IsRunning;
                _runningDebounce.Reset();
                isDebouncedRunning = false;
                debouncedChanged = wasRunning;
                stopDelayMs = null;
            }
            else
            {
                (isDebouncedRunning, debouncedChanged, stopDelayMs) = _runningDebounce.Update(rawRunning, nowMs);
            }

            telemetryChanged = debouncedChanged || !TelemetryEquivalent(_currentTelemetry, snapshot);
            _currentTelemetry = snapshot;
            nextTelemetry = snapshot;
            _baselineEstablished = true;
            _agentBaselineMs ??= nowMs;

            if (_started && !_suspended)
            {
                ArmStopDebounceTimerLocked(stopDelayMs);
                ArmActiveHeartbeatLocked(isDebouncedRunning);
            }
            else
            {
                ArmStopDebounceTimerLocked(null);
                ArmActiveHeartbeatLocked(false);
            }
        }

        foreach (var obs in passiveObservations)
        {
            try { PassiveRateLimitsObserved?.Invoke(obs); }
            catch (Exception ex) { Diag.Log($"[codex-usage] passive callback failed: {ex.GetType().Name}"); }
        }

        if (telemetryChanged)
        {
            try { TelemetryChanged?.Invoke(nextTelemetry); }
            catch (Exception ex) { Diag.Log($"[codex-usage] telemetry callback failed: {ex.GetType().Name}"); }
        }

        foreach (var ev in milestones)
        {
            if (AgentAlerts.IsAgent(ev.Kind))
            {
                lock (_gate)
                {
                    if (_disposed || _suspended || runGen != _runGeneration || suspendGen != _suspendGeneration)
                        continue;
                }
            }
            try { MilestoneTriggered?.Invoke(ev); }
            catch (Exception ex) { Diag.Log($"[codex-usage] milestone callback failed: {ex.GetType().Name}"); }
        }

        return nextTelemetry;
    }

    private static void DiscoverRecentJsonlFiles(
        string sessionsDir,
        DateTime sevenDayCutoffUtc,
        List<(string FullPath, long Length, long WriteTicks)> output,
        HashSet<string> seenPaths)
    {
        if (string.IsNullOrWhiteSpace(sessionsDir) || !Directory.Exists(sessionsDir))
            return;

        try
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive,
            };

            foreach (var path in Directory.EnumerateFiles(sessionsDir, "*.jsonl", opts))
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (!fi.Exists || fi.Length <= 0) continue;
                    if (fi.LastWriteTimeUtc < sevenDayCutoffUtc) continue;
                    if (seenPaths.Add(fi.FullName))
                        output.Add((fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks));
                }
                catch (Exception ex) { Diag.RecordSwallowed("CodexUsageReader", ex); }
            }
        }
        catch (Exception ex)
        {
            Diag.Log($"[codex-usage] discovery failed: {ex.GetType().Name}");
        }
    }

    private static void ReadIncrementalJsonl(
        SessionFileState state,
        long knownLength,
        long fallbackEventMs,
        long nowMs,
        bool suppressMilestones,
        List<AgyMilestoneEvent> milestones,
        List<CodexPassiveRateLimitObservation> passiveObservations)
    {
        try
        {
            using var fs = new FileStream(
                state.FullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 16384,
                FileOptions.SequentialScan);

            var fileLen = fs.Length;
            if (fileLen < state.ByteOffset)
            {
                state.ResetParsedState();
                state.QuietThroughByte = fileLen;
            }

            var remaining = fileLen - state.ByteOffset;
            if (remaining <= 0) return;

            fs.Seek(state.ByteOffset, SeekOrigin.Begin);

            var bufSize = (int)Math.Clamp(remaining, 16 * 1024, ReadChunkBytes);
            var rented = ArrayPool<byte>.Shared.Rent(bufSize);
            try
            {
                var committedOffset = state.ByteOffset;
                var buffered = 0;
                long totalBytesRead = 0;

                while (true)
                {
                    // Grow to ReadChunkBytes (> MaxLineBytes) if a normal under-limit line exceeds the initial small buffer.
                    if (buffered == rented.Length && rented.Length < ReadChunkBytes)
                    {
                        var grown = ArrayPool<byte>.Shared.Rent(ReadChunkBytes);
                        Buffer.BlockCopy(rented, 0, grown, 0, buffered);
                        ArrayPool<byte>.Shared.Return(rented);
                        rented = grown;
                    }

                    var budget = MaxBytesPerFilePerPass - totalBytesRead;
                    var hitPassCap = budget <= 0;
                    var readNow = 0;
                    if (!hitPassCap)
                    {
                        var space = rented.Length - buffered;
                        var toRead = (int)Math.Min(space, budget);
                        if (toRead > 0)
                        {
                            readNow = fs.Read(rented, buffered, toRead);
                            if (readNow > 0)
                            {
                                buffered += readNow;
                                totalBytesRead += readNow;
                            }
                        }
                    }

                    if (buffered == 0 || hitPassCap)
                        break;

                    var reachedEof = readNow == 0;
                    var span = rented.AsSpan(0, buffered);
                    var pos = 0;

                    while (pos < buffered)
                    {
                        if (state.SkippingOversizedLine)
                        {
                            var nlSkip = span[pos..].IndexOf((byte)'\n');
                            if (nlSkip >= 0)
                            {
                                var advance = nlSkip + 1;
                                pos += advance;
                                committedOffset += advance;
                                state.SkippingOversizedLine = false;
                                continue;
                            }

                            committedOffset += buffered - pos;
                            pos = buffered;
                            break;
                        }

                        var lineStartOffset = committedOffset;
                        var nl = span[pos..].IndexOf((byte)'\n');
                        if (nl >= 0)
                        {
                            state.SilentLine = lineStartOffset < state.QuietThroughByte;
                            var line = TrimLineBytes(span.Slice(pos, nl));
                            var advance = nl + 1;
                            pos += advance;
                            committedOffset += advance;
                            if (line.Length > 0 && line.Length <= MaxLineBytes)
                            {
                                ParseJsonlLine(state, line, fallbackEventMs, nowMs, suppressMilestones, milestones, passiveObservations);
                            }
                        }
                        else
                        {
                            var rem = buffered - pos;
                            if (rem > MaxLineBytes)
                            {
                                committedOffset += rem;
                                pos = buffered;
                                state.SkippingOversizedLine = true;
                                break;
                            }

                            if (!reachedEof)
                                break;

                            // Trailing line without '\n' at EOF: could be complete (no trailing newline) or mid-write.
                            state.SilentLine = lineStartOffset < state.QuietThroughByte;
                            var tail = TrimLineBytes(span[pos..]);
                            if (tail.Length == 0)
                            {
                                committedOffset += rem;
                                pos = buffered;
                            }
                            else if (ParseJsonlLine(state, tail, fallbackEventMs, nowMs, suppressMilestones, milestones, passiveObservations))
                            {
                                committedOffset += rem;
                                pos = buffered;
                            }
                            // Else leave committedOffset at start of incomplete line so next event finishes it.
                            break;
                        }
                    }

                    if (pos < buffered)
                    {
                        var carry = buffered - pos;
                        if (pos > 0)
                            Buffer.BlockCopy(rented, pos, rented, 0, carry);
                        buffered = carry;
                    }
                    else
                    {
                        buffered = 0;
                    }

                    if (reachedEof)
                        break;
                }

                state.ByteOffset = committedOffset;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diag.RecordSwallowed("CodexUsageReader", ex);
            // Transient lock or delete; next event retries cleanly.
        }
    }

    private static ReadOnlySpan<byte> TrimLineBytes(ReadOnlySpan<byte> line)
    {
        var start = 0;
        var end = line.Length;
        while (start < end && line[start] is (byte)' ' or (byte)'\t' or (byte)'\r')
            start++;
        while (end > start && line[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r')
            end--;
        return line[start..end];
    }

    private static bool ContainsAnyRelevantTag(ReadOnlySpan<byte> line) =>
        line.IndexOf(TagSessionMeta) >= 0
        || line.IndexOf(TagTurnContext) >= 0
        || line.IndexOf(TagEventMsg) >= 0
        || line.IndexOf(TagTokenUsageRecord) >= 0
        || line.IndexOf(TagTaskStarted) >= 0
        || line.IndexOf(TagTaskComplete) >= 0
        || line.IndexOf("turn_complete"u8) >= 0
        || line.IndexOf("turn_started"u8) >= 0
        || line.IndexOf(TagTurnAborted) >= 0
        || line.IndexOf(TagTokenCount) >= 0;

    private static bool ParseJsonlLine(
        SessionFileState state,
        ReadOnlySpan<byte> line,
        long fallbackEventMs,
        long nowMs,
        bool suppressMilestones,
        List<AgyMilestoneEvent> milestones,
        List<CodexPassiveRateLimitObservation> passiveObservations)
    {
        if (line.Length < 2 || line[0] != (byte)'{')
            return false;

        // Skip response_item / prompt / tool output lines with zero allocations.
        if (!ContainsAnyRelevantTag(line))
            return line[^1] == (byte)'}';

        JsonDocument doc;
        try
        {
            var reader = new Utf8JsonReader(line, new JsonReaderOptions { MaxDepth = 16 });
            if (!JsonDocument.TryParseValue(ref reader, out doc!))
                return false;
        }
        catch (JsonException ex)
        {
            Diag.RecordSwallowed("CodexUsageReader", ex);
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return true;
            if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
                return true;

            var topType = typeProp.GetString();
            if (string.IsNullOrEmpty(topType)) return true;

            var timestamp = TryReadTimestampMs(root, "timestamp");
            // A corrupt numeric timestamp (e.g. microseconds sent as milliseconds) must
            // not abort the scan and cause the records before this line to be counted again.
            if (timestamp is null && root.TryGetProperty("timestamp", out var rawTimestamp)
                && rawTimestamp.ValueKind == JsonValueKind.Number)
                return true;
            var eventMs = timestamp ?? fallbackEventMs;
            var payload = root.TryGetProperty("payload", out var payloadProp) && payloadProp.ValueKind == JsonValueKind.Object
                ? payloadProp
                : root;

            switch (topType)
            {
                case "session_meta":
                    ParseSessionMeta(state, payload);
                    break;
                case "turn_context":
                    ParseTurnContext(state, payload, eventMs);
                    break;
                case "event_msg":
                    ParseEventMessage(state, payload, eventMs, nowMs, suppressMilestones, milestones, passiveObservations);
                    break;
                case "token_usage_record":
                    ParseTokenUsageRecord(state, payload, eventMs, nowMs);
                    break;
                // Flat event fallbacks (without outer event_msg wrapper)
                case "task_started":
                case "turn_started":
                case "task_complete":
                case "turn_complete":
                case "turn_aborted":
                case "token_count":
                    ParseEventMessage(state, payload, eventMs, nowMs, suppressMilestones, milestones, passiveObservations, explicitKind: topType);
                    break;
            }

            return true;
        }
    }

    private static void ParseSessionMeta(SessionFileState state, JsonElement payload)
    {
        var rawSessionId = TryReadSafeString(payload, "id", 128) ?? TryReadSafeString(payload, "session_id", 128);
        if (!string.IsNullOrEmpty(rawSessionId))
        {
            var opaque = HashOpaqueKey(rawSessionId);
            state.OpaqueSessionKey = opaque;
        }

        var rawCreatorAccountId = TryReadRawNonBlank(payload, "creator_account_id", 128)
            ?? TryReadRawNonBlank(payload, "account_id", 128);
        var rawCreatorUserId = TryReadRawNonBlank(payload, "creator_user_id", 128)
            ?? TryReadRawNonBlank(payload, "user_id", 128);
        // Immediately hash into 16-hex lowercase SHA-256 matching Bridge.ComputeCompositeAccountKey.
        state.RawAccountKeyHash = ComputeCompositeAccountKeyHash(rawCreatorAccountId, rawCreatorUserId);
        state.LegacyWorkspaceKeyHash = !string.IsNullOrEmpty(rawCreatorAccountId) && !string.IsNullOrEmpty(rawCreatorUserId)
            ? HashOpaqueKeyLower(rawCreatorAccountId)
            : null;

        if (payload.TryGetProperty("source", out var sourceProp))
        {
            if (sourceProp.ValueKind == JsonValueKind.String)
            {
                var s = sourceProp.GetString();
                if (!string.IsNullOrEmpty(s) && s.Contains("subagent", StringComparison.OrdinalIgnoreCase))
                    state.IsSubagent = true;
            }
            else if (sourceProp.ValueKind == JsonValueKind.Object)
            {
                if (sourceProp.TryGetProperty("subagent", out _))
                    state.IsSubagent = true;
            }
        }
    }

    private static string? TryExtractEffort(JsonElement payload)
    {
        var effort = TryReadSafeEffort(payload, "effort")
            ?? TryReadSafeEffort(payload, "reasoning_effort")
            ?? TryReadSafeEffort(payload, "model_reasoning_effort");

        if (effort is null
            && payload.TryGetProperty("reasoning", out var reasoning) && reasoning.ValueKind == JsonValueKind.Object)
        {
            effort = TryReadSafeEffort(reasoning, "effort") ?? TryReadSafeEffort(reasoning, "reasoning_effort");
        }

        if (effort is null
            && payload.TryGetProperty("collaboration_mode", out var cm) && cm.ValueKind == JsonValueKind.Object
            && cm.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
        {
            effort = TryReadSafeEffort(settings, "reasoning_effort")
                ?? TryReadSafeEffort(settings, "effort")
                ?? TryReadSafeEffort(settings, "model_reasoning_effort");
        }

        return effort;
    }

    private static void ParseTurnContext(SessionFileState state, JsonElement payload, long eventMs)
    {
        var model = TryReadSafeModelSlug(payload, "model");
        var effort = TryExtractEffort(payload);

        if (!string.IsNullOrEmpty(model))
        {
            state.CurrentModelRaw = model;
            state.CurrentEffort = effort ?? state.CurrentEffort;
            var (full, shortName) = FormatCodexModelDisplay(model, state.CurrentEffort);
            state.CurrentModelFull = full;
            state.CurrentModelShort = shortName;
            if (eventMs > state.LastModelEventMs) state.LastModelEventMs = eventMs;
            if (eventMs > state.LastActivityMs) state.LastActivityMs = eventMs;
        }
        else if (effort is not null && !string.IsNullOrEmpty(state.CurrentModelRaw))
        {
            state.CurrentEffort = effort;
            var (full, shortName) = FormatCodexModelDisplay(state.CurrentModelRaw, effort);
            state.CurrentModelFull = full;
            state.CurrentModelShort = shortName;
            if (eventMs > state.LastModelEventMs) state.LastModelEventMs = eventMs;
            if (eventMs > state.LastActivityMs) state.LastActivityMs = eventMs;
        }
    }

    private static void ParseEventMessage(
        SessionFileState state,
        JsonElement payload,
        long eventMs,
        long nowMs,
        bool suppressMilestones,
        List<AgyMilestoneEvent> milestones,
        List<CodexPassiveRateLimitObservation> passiveObservations,
        string? explicitKind = null)
    {
        var kind = explicitKind;
        if (string.IsNullOrEmpty(kind)
            && payload.TryGetProperty("type", out var kindProp)
            && kindProp.ValueKind == JsonValueKind.String)
        {
            kind = kindProp.GetString();
        }

        if (string.IsNullOrEmpty(kind)) return;

        var isLive = !suppressMilestones && !state.SilentLine && !state.IsSubagent &&
            eventMs >= state.LiveSinceMs && eventMs >= nowMs - 15_000 && eventMs <= nowMs + 2_000;
        if (kind is "task_complete" or "turn_complete" or "turn_aborted" or "error"
            or "exec_approval_request" or "apply_patch_approval_request" or "request_permissions"
            or "request_user_input" or "elicitation_request")
        {
            if (!state.TurnActive || eventMs + 1_000 < state.TurnStartedAtMs) return;
            if (state.TurnKey is not null && TryReadSafeString(payload, "turn_id", 128) is { } id
                && state.TurnKey != HashOpaqueKey(id)) return;
        }

        switch (kind)
        {
            case "turn_started":
            case "task_started":
            {
                var startedAtMs = TryReadTimestampMs(payload, "started_at") ?? eventMs;
                state.TurnKey = TryReadSafeString(payload, "turn_id", 128) is { } id ? HashOpaqueKey(id) : null;
                state.PendingAgentAlert = null;
                state.TurnHadError = false;
                if (TryReadPositiveInt64(payload, "model_context_window", out var ctxWin))
                    state.ModelContextWindow = ctxWin;

                state.TurnActive = true;
                state.TurnStartedAtMs = startedAtMs;
                state.ActivePhase = "Running";
                if (eventMs > state.LastActivityMs) state.LastActivityMs = eventMs;
                break;
            }
            case "exec_approval_request":
            case "apply_patch_approval_request":
            case "request_permissions":
            case "request_user_input":
            case "elicitation_request":
                if (isLive) state.PendingAgentAlert = AgyMilestoneKind.AgentNeedsInput;
                break;
            case "error":
                // Do not treat a retryable stream_error or ordinary tool output as failure.
                state.TurnHadError = true;
                if (isLive) state.PendingAgentAlert = AgyMilestoneKind.AgentError;
                break;
            case "turn_complete":
            case "task_complete":
            case "turn_aborted":
            {
                if (isLive && !state.TurnHadError)
                    state.PendingAgentAlert = kind == "turn_aborted" ? AgyMilestoneKind.AgentStopped : AgyMilestoneKind.AgentCompleted;
                state.TurnActive = false;
                if (eventMs > state.LastActivityMs) state.LastActivityMs = eventMs;
                break;
            }
            case "token_count":
            {
                if (eventMs > state.LastActivityMs) state.LastActivityMs = eventMs;
                ParseTokenCountPayload(state, payload, eventMs, nowMs, suppressMilestones, milestones, passiveObservations);
                break;
            }
        }
    }

    private static void ParseTokenCountPayload(
        SessionFileState state,
        JsonElement payload,
        long eventMs,
        long nowMs,
        bool suppressMilestones,
        List<AgyMilestoneEvent> milestones,
        List<CodexPassiveRateLimitObservation> passiveObservations)
    {
        if (payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            long maxContext = 0;
            if (TryReadPositiveInt64(info, "model_context_window", out var ctxWin))
            {
                state.ModelContextWindow = ctxWin;
                maxContext = ctxWin;
            }
            else if (state.ModelContextWindow is { } prevWin && prevWin > 0)
            {
                maxContext = prevWin;
            }

            if (info.TryGetProperty("last_token_usage", out var lastUsage) && lastUsage.ValueKind == JsonValueKind.Object)
            {
                TryReadNonNegativeInt64(lastUsage, "input_tokens", out var inputTokens);
                TryReadNonNegativeInt64(lastUsage, "cached_input_tokens", out var cachedInputTokens);
                TryReadNonNegativeInt64(lastUsage, "cache_write_input_tokens", out var cacheWriteTokens);
                TryReadNonNegativeInt64(lastUsage, "output_tokens", out var outputTokens);
                TryReadNonNegativeInt64(lastUsage, "reasoning_output_tokens", out var reasoningTokens);
                TryReadNonNegativeInt64(lastUsage, "total_tokens", out var totalTokens);

                var effectiveOutput = outputTokens > 0 ? outputTokens : reasoningTokens;

                // OpenAI Responses API includes cached_input_tokens inside input_tokens,
                // whereas disjoint fixtures set total_tokens >= input + cached + output (or cached > input).
                long cachedSlice;
                long freshInputSlice;
                long usedTokens;
                var disjointCached = cachedInputTokens > 0
                    && (cachedInputTokens > inputTokens
                        || (totalTokens > 0 && totalTokens >= SaturatingAdd(SaturatingAdd(inputTokens, cachedInputTokens), effectiveOutput)));

                if (disjointCached)
                {
                    cachedSlice = cachedInputTokens;
                    freshInputSlice = SaturatingAdd(inputTokens, cacheWriteTokens);
                    usedTokens = totalTokens > 0
                        ? totalTokens
                        : SaturatingAdd(SaturatingAdd(freshInputSlice, cachedSlice), effectiveOutput);
                }
                else
                {
                    cachedSlice = Math.Min(cachedInputTokens, inputTokens);
                    freshInputSlice = SaturatingAdd(Math.Max(0L, inputTokens - cachedSlice), cacheWriteTokens);
                    usedTokens = totalTokens > 0
                        ? totalTokens
                        : SaturatingAdd(SaturatingAdd(inputTokens, cacheWriteTokens), effectiveOutput);
                }

                if (state.TurnActive)
                    state.ActivePhase = effectiveOutput > 0 ? "Generating" : "Thinking";

                if (maxContext > 0 && usedTokens >= 0)
                {
                    var categories = BuildContextSlices(freshInputSlice, cachedSlice, effectiveOutput);
                    var rawCtx = new AgyContextWindowSnapshot(
                        UsedTokens: usedTokens,
                        MaxContextTokens: maxContext,
                        Categories: categories,
                        SampledAtMs: eventMs)
                    {
                        IsProviderReported = true,
                    };

                    state.LatestContext = UpdateContextTrack(
                        state.ContextTrack,
                        rawCtx,
                        eventMs,
                        nowMs,
                        state.CurrentModelShort,
                        suppressMilestones,
                        milestones);
                }
            }
        }

        // Passive rate_limits extraction for multi-account standby seeding
        if (!string.IsNullOrEmpty(state.RawAccountKeyHash)
            && payload.TryGetProperty("rate_limits", out var rl)
            && rl.ValueKind == JsonValueKind.Object)
        {
            TryExtractPassiveRateLimits(state, rl, eventMs, isInitialBackfill: suppressMilestones, passiveObservations);
        }
    }

    private static void TryExtractPassiveRateLimits(
        SessionFileState state,
        JsonElement rl,
        long eventMs,
        bool isInitialBackfill,
        List<CodexPassiveRateLimitObservation> passiveObservations)
    {
        if (state.RateLimitsContaminated || eventMs <= state.LastEmittedRateLimitsMs)
            return;

        // Only accept the primary codex bucket (ignore unrelated metered buckets like "premium").
        var limitId = TryReadSafeString(rl, "limit_id", 32) ?? TryReadSafeString(rl, "limitId", 32);
        if (!string.IsNullOrEmpty(limitId) && !string.Equals(limitId, "codex", StringComparison.OrdinalIgnoreCase))
            return;

        var planType = TryReadSafeString(rl, "plan_type", 24) ?? TryReadSafeString(rl, "planType", 24);
        var windows = new List<CodexAccountWindowSnapshot>(2);

        long? primaryResetSec = null;
        long? secondaryResetSec = null;
        if (TryParsePassiveWindow(rl, "primary", out var primary))
        {
            windows.Add(primary);
            primaryResetSec = primary.ResetsAt?.ToUnixTimeSeconds();
        }
        if (TryParsePassiveWindow(rl, "secondary", out var secondary))
        {
            windows.Add(secondary);
            secondaryResetSec = secondary.ResetsAt?.ToUnixTimeSeconds();
        }

        if (windows.Count == 0)
            return;

        // Detect mid-session cross-account takeover (continuing an existing thread after switching
        // accounts writes the new account's rate_limits under the original creator_user_id).
        // Within a single account, an unexpired window's resets_at is fixed (only +/-1-2s jitter)
        // and a 5h reset never moves backwards by >60s.
        var eventSec = eventMs / 1000L;
        if (IsCrossAccountResetTakeover(state.LastValidPrimaryResetSec, primaryResetSec, eventSec)
            || IsCrossAccountResetTakeover(state.LastValidSecondaryResetSec, secondaryResetSec, eventSec))
        {
            state.RateLimitsContaminated = true;
            return;
        }

        if (primaryResetSec.HasValue) state.LastValidPrimaryResetSec = primaryResetSec;
        if (secondaryResetSec.HasValue) state.LastValidSecondaryResetSec = secondaryResetSec;

        state.LastEmittedRateLimitsMs = eventMs;
        var obs = new CodexPassiveRateLimitObservation(
            RawAccountKey: state.RawAccountKeyHash!,
            PlanType: planType,
            Windows: windows,
            ObservedAt: DateTimeOffset.FromUnixTimeMilliseconds(eventMs),
            LegacyAccountKey: state.LegacyWorkspaceKeyHash,
            IsInitialBackfill: isInitialBackfill);
        // Keep validating every reset anchor, but do not dispatch a UI update and
        // account-cache write for every historical token count in a long session.
        if (isInitialBackfill && passiveObservations.Count > 0
            && ReferenceEquals(passiveObservations[^1], state.LastCleanPassiveObservation)
            && passiveObservations[^1].RawAccountKey == obs.RawAccountKey)
        {
            // Some later token counts omit the plan. Preserve the same last-known
            // value that sequential account-store updates would have kept.
            if (obs.PlanType is null) obs = obs with { PlanType = passiveObservations[^1].PlanType };
            passiveObservations[^1] = obs;
        }
        else
        {
            passiveObservations.Add(obs);
        }
        state.LastCleanPassiveObservation = obs;
    }

    private static bool IsCrossAccountResetTakeover(long? prevResetSec, long? currResetSec, long eventSec)
    {
        if (prevResetSec is not { } prev || currResetSec is not { } curr)
            return false;

        // A single account's rolling reset timestamp never jumps backward by >60s.
        if (curr < prev - 60L)
            return true;

        // While the previous window has not yet expired, its reset anchor stays within +/-10s.
        if (prev > eventSec + 60L && Math.Abs(curr - prev) > 10L)
            return true;

        return false;
    }

    private static bool TryParsePassiveWindow(JsonElement rl, string key, out CodexAccountWindowSnapshot window)
    {
        window = default!;
        if (!rl.TryGetProperty(key, out var node) || node.ValueKind != JsonValueKind.Object)
            return false;

        double? used = null;
        if (TryReadFiniteDouble(node, "used_percent", out var u1) || TryReadFiniteDouble(node, "usedPercent", out u1))
        {
            if (u1 >= 0.0 && u1 <= 100.0) used = u1;
        }

        int? duration = null;
        if (TryReadPositiveInt64(node, "window_minutes", out var wm)
            || TryReadPositiveInt64(node, "window_duration_mins", out wm)
            || TryReadPositiveInt64(node, "windowDurationMins", out wm))
        {
            if (wm <= 525600) duration = (int)wm;
        }

        DateTimeOffset? resetsAt = null;
        var rtMs = TryReadTimestampMs(node, "resets_at") ?? TryReadTimestampMs(node, "resetsAt");
        if (rtMs is > 0 and <= 253_402_300_799_000L)
            resetsAt = DateTimeOffset.FromUnixTimeMilliseconds(rtMs.Value);

        if (used is null && resetsAt is null)
            return false;

        var remaining = used.HasValue
            ? Math.Clamp(Math.Round(100.0 - used.Value, 4), 0.0, 100.0)
            : (double?)null;

        window = new CodexAccountWindowSnapshot(
            Key: key,
            DurationMinutes: duration,
            RemainingPercent: remaining,
            ResetsAt: resetsAt);
        return true;
    }

    private static void ParseTokenUsageRecord(SessionFileState state, JsonElement payload, long eventMs, long nowMs)
    {
        if (eventMs < nowMs - SevenDaysMs)
            return;

        var rawModel = TryReadSafeModelSlug(payload, "model") ?? state.CurrentModelRaw;
        if (string.IsNullOrEmpty(rawModel))
            return;

        var effort = TryExtractEffort(payload) ?? state.CurrentEffort;

        var tokens = ExtractUsageRecordTokens(payload);
        if (tokens < 0) tokens = 0;

        var (full, shortName) = FormatCodexModelDisplay(rawModel, effort);
        if (eventMs > state.LastModelEventMs)
        {
            state.CurrentModelRaw = rawModel;
            state.CurrentEffort = effort;
            state.CurrentModelFull = full;
            state.CurrentModelShort = shortName;
            state.LastModelEventMs = eventMs;
        }

        if (eventMs > state.LastActivityMs)
            state.LastActivityMs = eventMs;

        state.UsageRecords.Add(new ModelUsageSample(full, shortName, tokens, eventMs));
        if (state.UsageRecords.Count > MaxUsageRecordsPerFile)
        {
            state.UsageRecords.RemoveRange(0, state.UsageRecords.Count - MaxUsageRecordsPerFile);
        }
    }

    private static long ExtractUsageRecordTokens(JsonElement payload)
    {
        // Each token_usage_record corresponds to a single model response:
        // - payload.usage is the per-request token count (authoritative for summing).
        // - payload.turn_token_usage / thread_token_usage are running cumulative totals across
        //   all steps in the turn/thread; summing turn_token_usage on every step causes O(N^2) inflation.
        if (payload.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            return ExtractUsageObjectTotal(usage);

        if (payload.TryGetProperty("turn_token_usage", out var turnUsage) && turnUsage.ValueKind == JsonValueKind.Object)
            return ExtractUsageObjectTotal(turnUsage);

        return ExtractUsageObjectTotal(payload);
    }

    private static long ExtractUsageObjectTotal(JsonElement obj)
    {
        if (TryReadNonNegativeInt64(obj, "total_tokens", out var total) && total > 0)
            return total;

        TryReadNonNegativeInt64(obj, "input_tokens", out var input);
        TryReadNonNegativeInt64(obj, "output_tokens", out var output);
        TryReadNonNegativeInt64(obj, "cache_write_input_tokens", out var cacheWrite);
        return SaturatingAdd(SaturatingAdd(input, cacheWrite), output);
    }

    private static AgyContextCategorySlice[] BuildContextSlices(long freshInput, long cachedInput, long outputTotal)
    {
        var list = new List<AgyContextCategorySlice>(3);
        if (freshInput > 0)
            list.Add(new AgyContextCategorySlice(AgyContextCategoryKind.ChatMessages, IsInstructionsAndTools: false, Tokens: freshInput));
        if (cachedInput > 0)
            list.Add(new AgyContextCategorySlice(AgyContextCategoryKind.SystemPrompt, IsInstructionsAndTools: true, Tokens: cachedInput));
        if (outputTotal > 0)
            list.Add(new AgyContextCategorySlice(AgyContextCategoryKind.Other, IsInstructionsAndTools: false, Tokens: outputTotal));

        if (list.Count > 1)
        {
            list.Sort(static (a, b) =>
            {
                var cmp = b.Tokens.CompareTo(a.Tokens);
                return cmp != 0 ? cmp : ((int)a.Kind).CompareTo((int)b.Kind);
            });
        }

        return list.Count == 0 ? [] : [.. list];
    }

    private static AgyContextWindowSnapshot UpdateContextTrack(
        ContextTrackState track,
        AgyContextWindowSnapshot ctx,
        long sampleMs,
        long nowMs,
        string? modelShort,
        bool suppressMilestones,
        List<AgyMilestoneEvent> milestones)
    {
        var currFrac = ctx.UsageFraction;
        var currLevel = ClassifyContextAlertLevel(ctx);

        if (!track.BaselineSeeded)
        {
            track.BaselineSeeded = true;
            track.LastUsedTokens = ctx.UsedTokens;
            track.LastMaxTokens = ctx.MaxContextTokens;
            track.HighestAlertLevel = currLevel;
            track.Samples.Add((sampleMs, ctx.UsedTokens));
        }
        else
        {
            var prevUsed = track.LastUsedTokens;
            var prevMax = track.LastMaxTokens;
            var saved = prevUsed - ctx.UsedTokens;
            var compacted = prevUsed > 0
                && ctx.MaxContextTokens >= prevMax
                && saved >= ContextCompactionMinSavedTokens
                && saved >= (long)(prevUsed * ContextCompactionMinDropRatio);

            if (compacted)
            {
                track.Samples.Clear();
                track.Samples.Add((sampleMs, ctx.UsedTokens));
                track.HighestAlertLevel = currLevel;
                track.LastCompactedSavedTokens = saved;
                track.LastCompactedAtMs = sampleMs;

                if (!suppressMilestones)
                {
                    var postPct = Math.Clamp((int)Math.Round(currFrac * 100.0, MidpointRounding.AwayFromZero), 0, 100);
                    milestones.Add(new AgyMilestoneEvent(
                        Kind: AgyMilestoneKind.ContextCompacted,
                        AccountLabel: string.Empty,
                        PoolLabel: "Codex",
                        Percent: postPct,
                        ActiveModel: modelShort,
                        SavedTokens: saved));
                }
            }
            else
            {
                if (currLevel > track.HighestAlertLevel)
                {
                    if (!suppressMilestones)
                    {
                        var dispPct = (int)Math.Round(currFrac * 100.0, MidpointRounding.AwayFromZero);
                        var kind = currLevel switch
                        {
                            >= 3 => AgyMilestoneKind.ContextOverflow,
                            2 => AgyMilestoneKind.ContextCritical92,
                            _ => AgyMilestoneKind.ContextWarning80,
                        };
                        milestones.Add(new AgyMilestoneEvent(
                            Kind: kind,
                            AccountLabel: string.Empty,
                            PoolLabel: "Codex",
                            Percent: dispPct,
                            ActiveModel: modelShort));
                    }
                    track.HighestAlertLevel = currLevel;
                }
                else
                {
                    if (track.HighestAlertLevel >= 3 && currFrac < ContextOverflowResetThreshold)
                    {
                        track.HighestAlertLevel = currLevel >= 2
                            ? 2
                            : currFrac < ContextCriticalResetThreshold
                                ? (currFrac < ContextWarningResetThreshold ? 0 : 1)
                                : 2;
                    }
                    else if (track.HighestAlertLevel == 2 && currFrac < ContextCriticalResetThreshold)
                    {
                        track.HighestAlertLevel = currFrac < ContextWarningResetThreshold ? 0 : 1;
                    }
                    else if (track.HighestAlertLevel == 1 && currFrac < ContextWarningResetThreshold)
                    {
                        track.HighestAlertLevel = 0;
                    }
                }

                RecordContextSample(track, sampleMs, ctx.UsedTokens);
            }

            track.LastUsedTokens = ctx.UsedTokens;
            track.LastMaxTokens = ctx.MaxContextTokens;
        }

        var (ratePerMin, eta) = AgyQuotaProvider.ComputeContextGrowthEstimate(track.Samples, ctx.MaxContextTokens);

        long? activeCompactSaved = null;
        long? activeCompactAt = null;
        if (track.LastCompactedSavedTokens is { } compactSaved
            && track.LastCompactedAtMs is { } compactAt
            && currLevel == 0
            && (nowMs - compactAt) >= 0
            && (nowMs - compactAt) <= ContextCompactionBadgeTtlMs)
        {
            activeCompactSaved = compactSaved;
            activeCompactAt = compactAt;
        }

        return ctx with
        {
            TokensPerMinute = ratePerMin,
            EstimatedTimeToFull = eta,
            LastCompactedSavedTokens = activeCompactSaved,
            LastCompactedAtMs = activeCompactAt,
        };
    }

    private static void RecordContextSample(ContextTrackState track, long sampleMs, long usedTokens)
    {
        if (track.Samples.Count == 0)
        {
            track.Samples.Add((sampleMs, usedTokens));
            return;
        }

        var prev = track.Samples[^1];
        if (sampleMs < prev.AtMs)
        {
            track.Samples.Clear();
            track.Samples.Add((sampleMs, usedTokens));
            return;
        }

        if (sampleMs == prev.AtMs)
        {
            track.Samples[^1] = (sampleMs, usedTokens);
        }
        else if (usedTokens != prev.UsedTokens || (sampleMs - prev.AtMs) >= ContextSampleMinIntervalMs)
        {
            track.Samples.Add((sampleMs, usedTokens));
        }

        var cutoff = sampleMs - ContextSampleWindowMs;
        while (track.Samples.Count > 2 && (track.Samples[0].AtMs < cutoff || track.Samples.Count > MaxContextSamplesPerSession))
            track.Samples.RemoveAt(0);
    }

    private static int ClassifyContextAlertLevel(AgyContextWindowSnapshot ctx)
    {
        if (ctx.IsOverflow) return 3;
        if (ctx.UsageFraction >= ContextCriticalThreshold) return 2;
        if (ctx.UsageFraction >= ContextWarningThreshold) return 1;
        return 0;
    }

    private (CodexTelemetrySnapshot Snapshot, bool RawRunning) BuildTelemetrySnapshotLocked(long nowMs, bool hostAlive)
    {
        var cutoff7dMs = nowMs - SevenDaysMs;
        var activeFileCutoffMs = nowMs - ActiveTurnMaxFileAgeMs;
        var activeStaleCutoffMs = nowMs - ActiveTurnStaleAfterMs;

        string? activeModelName = null;
        string? activeModelShort = null;
        long activeModelMs = long.MinValue;

        var runningCandidates = new List<(long ActivityMs, AgyRunningConversation Conv)>();
        var taskCandidates = new List<(long ActivityMs, AgyRunningTaskInfo Task)>();
        var modelBuckets = new Dictionary<string, (string FullName, string ShortName, int Requests, long Tokens, long LastUsedMs)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var state in _files.Values)
        {
            // Aggregate 7-day TopModels from token_usage_record
            foreach (var rec in state.UsageRecords)
            {
                if (rec.TimestampMs < cutoff7dMs) continue;
                if (modelBuckets.TryGetValue(rec.FullName, out var existing))
                {
                    modelBuckets[rec.FullName] = (
                        existing.FullName,
                        existing.ShortName,
                        existing.Requests + 1,
                        SaturatingAdd(existing.Tokens, rec.Tokens),
                        Math.Max(existing.LastUsedMs, rec.TimestampMs));
                }
                else
                {
                    modelBuckets[rec.FullName] = (rec.FullName, rec.ShortName, 1, rec.Tokens, rec.TimestampMs);
                }
            }

            if (!string.IsNullOrEmpty(state.CurrentModelFull) && state.LastModelEventMs >= activeModelMs)
            {
                activeModelMs = state.LastModelEventMs;
                activeModelName = state.CurrentModelFull;
                activeModelShort = state.CurrentModelShort;
            }

            var writeMs = state.LastWriteUtcTicks > 0
                ? new DateTimeOffset(state.LastWriteUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds()
                : state.LastActivityMs;
            var latestTouchMs = Math.Max(writeMs, state.LastActivityMs);

            if (hostAlive
                && state.TurnActive
                && latestTouchMs >= activeFileCutoffMs
                && latestTouchMs >= activeStaleCutoffMs)
            {
                var modelFull = state.CurrentModelFull ?? "Codex";
                var modelShort = state.CurrentModelShort ?? "Codex";
                var phase = state.ActivePhase;
                var elapsed = TimeSpan.FromMilliseconds(Math.Max(0L, nowMs - state.TurnStartedAtMs));

                runningCandidates.Add((
                    latestTouchMs,
                    new AgyRunningConversation(
                        ConversationId: state.OpaqueSessionKey,
                        ModelName: modelFull,
                        ShortName: modelShort,
                        PoolKey: "codex",
                        Phase: phase.ToLowerInvariant())));

                taskCandidates.Add((
                    latestTouchMs,
                    new AgyRunningTaskInfo(
                        TaskKey: state.TaskKey,
                        Phase: phase,
                        Elapsed: elapsed,
                        ModelName: state.CurrentModelShort,
                        Context: state.LatestContext,
                        Checklist: null)));
            }
        }

        runningCandidates.Sort(static (a, b) =>
        {
            var cmp = b.ActivityMs.CompareTo(a.ActivityMs);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Conv.ConversationId, b.Conv.ConversationId);
        });
        taskCandidates.Sort(static (a, b) =>
        {
            var cmp = b.ActivityMs.CompareTo(a.ActivityMs);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Task.TaskKey, b.Task.TaskKey);
        });

        var running = runningCandidates.Select(x => x.Conv).ToArray();
        var runningTasks = taskCandidates.Select(x => x.Task).ToArray();

        if (running.Length > 0 && !string.Equals(running[0].ModelName, "Codex", StringComparison.OrdinalIgnoreCase))
        {
            activeModelName = running[0].ModelName;
            activeModelShort = running[0].ShortName;
        }

        var runningModelNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in running) runningModelNames.Add(r.ModelName);

        var topModels = modelBuckets.Values
            .OrderByDescending(b => b.Tokens)
            .ThenByDescending(b => b.Requests)
            .ThenByDescending(b => b.LastUsedMs)
            .Take(MaxTopModels)
            .Select(b => new AgyModelUsage(
                ModelName: b.FullName,
                ShortName: b.ShortName,
                PoolKey: "codex",
                Requests: b.Requests,
                TotalTokens: b.Tokens,
                LastUsedMs: b.LastUsedMs,
                IsActive: runningModelNames.Contains(b.FullName)
                    || (!string.IsNullOrEmpty(activeModelName)
                        && string.Equals(b.FullName, activeModelName, StringComparison.OrdinalIgnoreCase))))
            .ToArray();

        var snapshot = new CodexTelemetrySnapshot(
            ActiveModelName: activeModelName,
            ActiveModelShortName: activeModelShort,
            TopModels: topModels,
            Running: running,
            RunningTasks: runningTasks,
            ObservedAtMs: nowMs);

        return (snapshot, running.Length > 0 || runningTasks.Length > 0);
    }

    private void PruneTrackedFilesLocked(DateTime nowUtc)
    {
        var cutoffTicks = nowUtc.AddMilliseconds(-SevenDaysMs - 3_600_000L).Ticks;
        List<string>? toRemove = null;
        foreach (var kv in _files)
        {
            if (kv.Value.LastWriteUtcTicks > 0 && kv.Value.LastWriteUtcTicks < cutoffTicks && !kv.Value.TurnActive)
            {
                toRemove ??= [];
                toRemove.Add(kv.Key);
            }
        }
        if (toRemove is not null)
        {
            foreach (var k in toRemove) _files.Remove(k);
        }

        while (_files.Count > MaxTrackedFiles)
        {
            string? oldestKey = null;
            var oldestTicks = long.MaxValue;
            foreach (var kv in _files)
            {
                if (kv.Value.TurnActive) continue;
                if (kv.Value.LastWriteUtcTicks < oldestTicks)
                {
                    oldestTicks = kv.Value.LastWriteUtcTicks;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey is null) break;
            _files.Remove(oldestKey);
        }
    }

    internal static (string FullName, string ShortName) FormatCodexModelDisplay(string rawModel, string? effort)
    {
        var baseDisplay = FormatCodexModelBase(rawModel);
        var (fullEffort, shortEffort) = FormatEffortTag(effort);
        if (string.IsNullOrEmpty(fullEffort))
            return (baseDisplay, baseDisplay);

        return ($"{baseDisplay} ({fullEffort})", $"{baseDisplay} · {shortEffort}");
    }

    private static string FormatCodexModelBase(string rawModel)
    {
        var slug = rawModel.Trim();
        if (slug.Equals("codex-mini-latest", StringComparison.OrdinalIgnoreCase))
            return "Codex Mini";

        // Preserve OpenAI reasoning family lowercase 'o' prefix (o1, o3, o3-mini, o3-pro, o4-mini).
        if (slug.Length >= 2 && (slug[0] == 'o' || slug[0] == 'O') && char.IsDigit(slug[1]))
            return "o" + slug[1..].ToLowerInvariant();

        if (slug.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
        {
            var rest = slug[4..];
            var parts = rest.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "GPT";
            if (parts.Length == 1) return "GPT-" + parts[0];

            var sb = new StringBuilder("GPT-");
            sb.Append(parts[0]);
            for (var i = 1; i < parts.Length; i++)
            {
                var p = parts[i];
                if (p.Equals("latest", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(' ');
                sb.Append(char.ToUpperInvariant(p[0]));
                if (p.Length > 1) sb.Append(p[1..].ToLowerInvariant());
            }
            return sb.ToString();
        }

        if (slug.StartsWith("codex-", StringComparison.OrdinalIgnoreCase))
        {
            var parts = slug.Split('-', StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Equals("latest", StringComparison.OrdinalIgnoreCase)) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(char.ToUpperInvariant(parts[i][0]));
                if (parts[i].Length > 1) sb.Append(parts[i][1..].ToLowerInvariant());
            }
            return sb.Length > 0 ? sb.ToString() : "Codex";
        }

        return slug;
    }

    private static (string Full, string Short) FormatEffortTag(string? effort)
    {
        if (string.IsNullOrWhiteSpace(effort)) return (string.Empty, string.Empty);
        var normalized = effort.Trim().ToLowerInvariant();
        return normalized switch
        {
            "ultra" => ("Ultra", "Ultra"),
            "xhigh" or "extra_high" or "extra-high" or "extra high" => ("XHigh", "XHigh"),
            "high" => ("High", "High"),
            "medium" or "med" => ("Medium", "Med"),
            "low" => ("Low", "Low"),
            "minimal" or "min" => ("Minimal", "Min"),
            "persistent" or "persist" or "continuous" => ("Persistent", "Persist"),
            "max" => ("Max", "Max"),
            "none" or "off" or "disabled" or "default" => (string.Empty, string.Empty),
            _ => FormatFallbackEffortTag(normalized),
        };
    }

    private static (string Full, string Short) FormatFallbackEffortTag(string normalized)
    {
        if (normalized.Length is 0 or > 24)
            return (string.Empty, string.Empty);

        for (var i = 0; i < normalized.Length; i++)
        {
            var c = normalized[i];
            var ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '-' or '_' or ' ';
            if (!ok) return (string.Empty, string.Empty);
        }

        var parts = normalized.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 3)
            return (string.Empty, string.Empty);

        var sb = new StringBuilder(normalized.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            var p = parts[i];
            sb.Append(char.ToUpperInvariant(p[0]));
            if (p.Length > 1) sb.Append(p[1..]);
        }

        var label = sb.ToString();
        return (label, label);
    }

    private void TryAttachWatcher()
    {
        if (_disposed || string.IsNullOrWhiteSpace(_sessionsDir))
            return;

        if (!Directory.Exists(_sessionsDir))
        {
            lock (_gate)
            {
                if (_started && !_suspended && !_disposed)
                    ArmWatcherRetryLocked();
            }
            return;
        }

        lock (_gate)
        {
            if (_disposed || !_started || _suspended || _watcher is not null)
                return;
        }

        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(_sessionsDir, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                InternalBufferSize = 32768,
                EnableRaisingEvents = true,
            };

            watcher.Changed += OnSessionFileEvent;
            watcher.Created += OnSessionFileEvent;
            watcher.Renamed += OnSessionFileRenamed;
            watcher.Error += OnWatcherError;

            lock (_gate)
            {
                if (_disposed || !_started || _suspended || _watcher is not null)
                {
                    DisposeWatcher(watcher);
                    return;
                }

                _watcher = watcher;
                watcher = null;
                DisarmWatcherRetryLocked();
            }
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("CodexUsageReader", ex);
            if (watcher is not null) DisposeWatcher(watcher);
            lock (_gate)
            {
                if (_started && !_suspended && !_disposed)
                    ArmWatcherRetryLocked();
            }
        }
    }

    private void DetachWatcher()
    {
        FileSystemWatcher? watcher;
        lock (_gate)
        {
            watcher = _watcher;
            _watcher = null;
        }

        if (watcher is not null)
            DisposeWatcher(watcher);
    }

    private void DisposeWatcher(FileSystemWatcher watcher)
    {
        try
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnSessionFileEvent;
            watcher.Created -= OnSessionFileEvent;
            watcher.Renamed -= OnSessionFileRenamed;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }
        catch (Exception ex) { Diag.RecordSwallowed("CodexUsageReader", ex); }
    }

    private void OnSessionFileEvent(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath) || !e.FullPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            return;

        lock (_gate)
        {
            if (_disposed || !_started || _suspended) return;
            _dirtyPaths.Add(e.FullPath);
            ArmDebounceTimerLocked();
        }
    }

    private void OnSessionFileRenamed(object sender, RenamedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath) || !e.FullPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            return;

        lock (_gate)
        {
            if (_disposed || !_started || _suspended) return;
            _dirtyPaths.Add(e.FullPath);
            ArmDebounceTimerLocked();
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        DetachWatcher();
        lock (_gate)
        {
            if (_disposed || !_started || _suspended) return;
            _forceFullDiscovery = true;
            ArmDebounceTimerLocked();
            ArmWatcherRetryLocked();
        }
    }

    private void OnDebounceTimer()
    {
        lock (_gate)
        {
            _debounceArmed = false;
            if (_disposed || !_started || _suspended) return;
        }
        RequestRefresh();
    }

    private void OnStopDebounceTimer()
    {
        lock (_gate)
        {
            _stopDebounceArmed = false;
            if (_disposed || !_started || _suspended) return;
        }
        RequestRefresh();
    }

    private void OnActiveHeartbeatTimer()
    {
        lock (_gate)
        {
            if (_disposed || !_started || _suspended || !_runningDebounce.IsRunning)
            {
                _heartbeatArmed = false;
                try { _activeHeartbeatTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
                return;
            }
        }
        RequestRefresh();
    }

    private void OnWatcherRetryTimer()
    {
        lock (_gate)
        {
            _watcherRetryArmed = false;
            if (_disposed || !_started || _suspended) return;
        }
        TryAttachWatcher();
        RequestRefresh();
    }

    private void ArmDebounceTimerLocked()
    {
        var delay = _runningDebounce.IsRunning ? ActiveWatcherDebounce : IdleWatcherDebounce;
        _debounceArmed = true;
        try { _debounceTimer.Change(delay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { _debounceArmed = false; }
    }

    private void ArmStopDebounceTimerLocked(long? delayMs)
    {
        if (delayMs is { } ms)
        {
            _stopDebounceArmed = true;
            try { _stopDebounceTimer.Change(TimeSpan.FromMilliseconds(Math.Max(20L, ms)), Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { _stopDebounceArmed = false; }
        }
        else if (_stopDebounceArmed)
        {
            _stopDebounceArmed = false;
            try { _stopDebounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }
    }

    private void ArmActiveHeartbeatLocked(bool active)
    {
        if (active && !_heartbeatArmed)
        {
            _heartbeatArmed = true;
            try { _activeHeartbeatTimer.Change(ActiveHeartbeatInterval, ActiveHeartbeatInterval); }
            catch (ObjectDisposedException) { _heartbeatArmed = false; }
        }
        else if (!active && _heartbeatArmed)
        {
            _heartbeatArmed = false;
            try { _activeHeartbeatTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }
    }

    private void ArmWatcherRetryLocked()
    {
        if (_watcherRetryArmed) return;
        _watcherRetryArmed = true;
        try { _watcherRetryTimer.Change(WatcherRetryInterval, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { _watcherRetryArmed = false; }
    }

    private void DisarmWatcherRetryLocked()
    {
        if (!_watcherRetryArmed) return;
        _watcherRetryArmed = false;
        try { _watcherRetryTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void DisarmAllTimersLocked()
    {
        _debounceArmed = false;
        _stopDebounceArmed = false;
        _heartbeatArmed = false;
        _watcherRetryArmed = false;
        try { _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
        try { _stopDebounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
        try { _activeHeartbeatTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
        try { _watcherRetryTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private bool CheckExternalCodexAlive()
    {
        if (_isExternalCodexAlive is not null)
            return _isExternalCodexAlive();

        var excludedCompanionPid = _excludedCompanionPidProvider?.Invoke();
        return IsExternalCodexProcessAlive(excludedCompanionPid);
    }

    /// <summary>
    /// Detects whether any external Codex host process (<c>codex.exe</c> / Codex Desktop / CLI) is alive,
    /// strictly excluding Shima's own process, Shima's companion <c>Shima.CodexQuota.exe</c> PID, and any
    /// descendant child <c>codex.exe</c> spawned under that companion PID.
    /// </summary>
    internal static unsafe bool IsExternalCodexProcessAlive(int? excludedCompanionPid, int? currentProcessPid = null)
    {
        var ownPid = currentProcessPid ?? Environment.ProcessId;
        nint snapshot;
        try
        {
            snapshot = NativeToolhelp.CreateToolhelp32Snapshot(NativeToolhelp.TH32CS_SNAPPROCESS, 0);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("CodexUsageReader", ex);
            return false;
        }

        if (snapshot == 0 || snapshot == NativeToolhelp.INVALID_HANDLE_VALUE)
            return false;

        try
        {
            var entries = new List<(int Pid, int ParentPid, string ExeName)>(256);
            NativeToolhelp.PROCESSENTRY32W entry = default;
            entry.dwSize = (uint)sizeof(NativeToolhelp.PROCESSENTRY32W);
            if (NativeToolhelp.Process32FirstW(snapshot, &entry) == 0)
                return false;

            do
            {
                var span = new ReadOnlySpan<char>(entry.szExeFile, NativeToolhelp.MAX_PATH);
                var nul = span.IndexOf('\0');
                if (nul >= 0) span = span[..nul];
                entries.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, new string(span)));
            }
            while (NativeToolhelp.Process32NextW(snapshot, &entry) != 0);

            return HasExternalCodexProcess(entries, ownPid, excludedCompanionPid);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("CodexUsageReader", ex);
            return false;
        }
        finally
        {
            NativeToolhelp.CloseHandle(snapshot);
        }
    }

    internal static bool HasExternalCodexProcess(
        IReadOnlyList<(int Pid, int ParentPid, string ExeName)> processes,
        int ownPid,
        int? excludedCompanionPid)
    {
        var excluded = new HashSet<int> { ownPid };
        if (excludedCompanionPid is { } compPid && compPid > 0)
            excluded.Add(compPid);

        // Expand exclusion transitively to all children/grandchildren of Shima and its companion adapter.
        bool added;
        do
        {
            added = false;
            for (var i = 0; i < processes.Count; i++)
            {
                var p = processes[i];
                if (p.Pid > 0 && excluded.Contains(p.ParentPid) && excluded.Add(p.Pid))
                    added = true;
            }
        }
        while (added);

        for (var i = 0; i < processes.Count; i++)
        {
            var p = processes[i];
            if (excluded.Contains(p.Pid)) continue;
            if (IsCodexExecutableName(p.ExeName))
                return true;
        }

        return false;
    }

    internal static bool IsCodexExecutableName(ReadOnlySpan<char> exe)
    {
        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            exe = exe[..^4];
        return exe.Equals("codex", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TelemetryEquivalent(CodexTelemetrySnapshot a, CodexTelemetrySnapshot b)
    {
        if (!string.Equals(a.ActiveModelName, b.ActiveModelName, StringComparison.Ordinal)
            || !string.Equals(a.ActiveModelShortName, b.ActiveModelShortName, StringComparison.Ordinal)
            || a.TopModels.Count != b.TopModels.Count
            || a.Running.Count != b.Running.Count
            || a.RunningTasks.Count != b.RunningTasks.Count)
        {
            return false;
        }

        for (var i = 0; i < a.TopModels.Count; i++)
        {
            if (a.TopModels[i] != b.TopModels[i]) return false;
        }

        for (var i = 0; i < a.Running.Count; i++)
        {
            if (a.Running[i] != b.Running[i]) return false;
        }

        for (var i = 0; i < a.RunningTasks.Count; i++)
        {
            var ta = a.RunningTasks[i];
            var tb = b.RunningTasks[i];
            if (!string.Equals(ta.TaskKey, tb.TaskKey, StringComparison.Ordinal)
                || !string.Equals(ta.Phase, tb.Phase, StringComparison.Ordinal)
                || !string.Equals(ta.ModelName, tb.ModelName, StringComparison.Ordinal)
                || !AgyQuotaProvider.ContextSnapshotsEquivalent(ta.Context, tb.Context))
            {
                return false;
            }
        }

        return true;
    }

    private static string HashOpaqueKey(string raw)
    {
        var norm = string.IsNullOrWhiteSpace(raw) ? "unknown" : raw.Trim().ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)), 0, 8);
    }

    private static string HashOpaqueKeyLower(string raw) => HashOpaqueKey(raw).ToLowerInvariant();

    internal static string? ComputeCompositeAccountKeyHash(string? rawAccountId, string? rawUserId)
    {
        var ws = string.IsNullOrWhiteSpace(rawAccountId) ? null : rawAccountId.Trim().ToLowerInvariant();
        var user = string.IsNullOrWhiteSpace(rawUserId) ? null : rawUserId.Trim().ToLowerInvariant();
        if (ws is not null && user is not null)
            return HashOpaqueKeyLower($"{ws}:{user}");
        var single = ws ?? user;
        return single is null ? null : HashOpaqueKeyLower(single);
    }

    private static long SaturatingAdd(long a, long b) =>
        a <= long.MaxValue - b ? a + b : long.MaxValue;

    private static string? TryReadRawNonBlank(JsonElement obj, string name, int maxLen)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
            return null;
        var val = prop.GetString();
        if (string.IsNullOrWhiteSpace(val)) return null;
        val = val.Trim();
        return val.Length <= maxLen ? val : null;
    }

    private static string? TryReadSafeString(JsonElement obj, string name, int maxLen)
    {
        var val = TryReadRawNonBlank(obj, name, maxLen);
        if (val is null) return null;
        if (val.Contains('@') || val.Contains('/') || val.Contains('\\')) return null;
        for (var i = 0; i < val.Length; i++)
        {
            if (char.IsControl(val[i])) return null;
        }
        return val;
    }

    private static string? TryReadSafeModelSlug(JsonElement obj, string name)
    {
        var val = TryReadSafeString(obj, name, 64);
        if (val is null) return null;
        for (var i = 0; i < val.Length; i++)
        {
            var c = val[i];
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                || c is '-' or '_' or '.' or ' ';
            if (!ok) return null;
        }
        return val;
    }

    private static string? TryReadSafeEffort(JsonElement obj, string name)
    {
        var val = TryReadSafeString(obj, name, 24);
        return val is null ? null : val.ToLowerInvariant();
    }

    private static long? TryReadTimestampMs(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;

        if (prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString();
            if (!string.IsNullOrWhiteSpace(str)
                && DateTimeOffset.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            {
                return dto.ToUnixTimeMilliseconds();
            }
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number)
        {
            const long maxUnixMs = 253_402_300_799_999L;
            if (prop.TryGetInt64(out var v) && v is > 0 and <= maxUnixMs)
            {
                return v < 100_000_000_000L ? v * 1000L : v;
            }
            if (prop.TryGetDouble(out var d) && d is > 0 and <= maxUnixMs)
            {
                var iv = (long)Math.Round(d, MidpointRounding.AwayFromZero);
                return iv < 100_000_000_000L ? iv * 1000L : iv;
            }
        }

        return null;
    }

    private static bool TryReadPositiveInt64(JsonElement obj, string name, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        if (prop.TryGetInt64(out var v) && v > 0)
        {
            value = v;
            return true;
        }
        if (prop.TryGetDouble(out var d) && double.IsFinite(d) && d >= 1.0 && d <= long.MaxValue)
        {
            value = (long)Math.Round(d, MidpointRounding.AwayFromZero);
            return value > 0;
        }
        return false;
    }

    private static bool TryReadNonNegativeInt64(JsonElement obj, string name, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        if (prop.TryGetInt64(out var v) && v >= 0)
        {
            value = v;
            return true;
        }
        if (prop.TryGetDouble(out var d) && double.IsFinite(d) && d >= 0.0 && d <= long.MaxValue)
        {
            value = (long)Math.Round(d, MidpointRounding.AwayFromZero);
            return value >= 0;
        }
        return false;
    }

    private static bool TryReadFiniteDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        if (prop.TryGetDouble(out var d) && double.IsFinite(d))
        {
            value = d;
            return true;
        }
        return false;
    }

    private static unsafe partial class NativeToolhelp
    {
        internal const uint TH32CS_SNAPPROCESS = 0x00000002;
        internal const int MAX_PATH = 260;
        internal static readonly nint INVALID_HANDLE_VALUE = -1;

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public nuint th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            public fixed char szExeFile[MAX_PATH];
        }

        [LibraryImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [LibraryImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Process32FirstW(nint hSnapshot, PROCESSENTRY32W* lppe);

        [LibraryImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int Process32NextW(nint hSnapshot, PROCESSENTRY32W* lppe);

        [LibraryImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static partial int CloseHandle(nint hObject);
    }
}
