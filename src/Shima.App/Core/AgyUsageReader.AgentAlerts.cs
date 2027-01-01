using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Shima.Core;

public sealed partial class AgyUsageReader
{
    private const int PlannerResponseStepType = 15;
    private const int ErrorMessageStepType = 17;
    private const int CompletedStepStatus = 3;
    private const int CanceledStepStatus = 6;
    private const int ErrorStepStatus = 7;
    private const int SummaryRowLimit = 32;
    private const long SummaryActiveMaxAgeMs = 15L * 60 * 1000;
    private const int MaxAgentTailCacheEntries = 64;

    private sealed record SummaryRow(
        string ConversationId,
        string OpaqueKey,
        string Status,
        bool NotFullyIdle,
        bool Killed,
        bool IsChild,
        int StepCount,
        long LastModifiedMs);

    private sealed record CachedSummaryRead(
        string Path,
        FileStamp Stamp,
        SummaryRow[] Rows,
        long ReadTick);

    internal readonly record struct AgentTailState(
        bool IsChild,
        AgyAgentConversationState State,
        int MaxStepIdx,
        bool TransientBusy = false);

    private sealed record CachedAgentTail(
        FileStamp Stamp,
        AgentTailState State,
        long ReadTick);

    private CachedSummaryRead? _cachedSummaryRead;
    private readonly HashSet<string> _trackedSummaryKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CachedAgentTail> _agentTailCache = new(StringComparer.OrdinalIgnoreCase);

    private void ClearAgentAlertCachesLocked()
    {
        _cachedSummaryRead = null;
        _trackedSummaryKeys.Clear();
        _agentTailCache.Clear();
    }

    internal void ClearTrackedAgentKeys()
    {
        lock (_cacheGate) _trackedSummaryKeys.Clear();
    }

    internal static string? ResolveSummaryDbPath(string conversationsDir)
    {
        if (string.IsNullOrWhiteSpace(conversationsDir)) return null;
        var trimmed = conversationsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrWhiteSpace(parent)) return null;
        var path = Path.Combine(parent, "conversation_summaries.db");
        return File.Exists(path) ? path : null;
    }

    private AgyAgentObservation CollectAgentObservation(
        string conversationsDir,
        long nowMs,
        bool hostAlive,
        IReadOnlyDictionary<string, string> perDbActivePaths,
        IReadOnlyCollection<string> fallbackCandidateDbPaths)
    {
        if (!hostAlive)
        {
            lock (_cacheGate) _trackedSummaryKeys.Clear();
            return AgyAgentObservation.Empty;
        }

        var summaryPath = ResolveSummaryDbPath(conversationsDir);
        if (summaryPath is not null)
        {
            var (hasTable, transientBusy, rows) = ResolveSummaryRows(summaryPath);
            if (transientBusy)
                return new AgyAgentObservation(new Dictionary<string, AgyAgentConversationSignal>(0, StringComparer.Ordinal), TransientBusy: true);

            if (hasTable)
                return BuildSummaryBackedObservation(conversationsDir, nowMs, rows, perDbActivePaths);
        }

        return BuildFallbackObservation(fallbackCandidateDbPaths);
    }

    private AgyAgentObservation BuildSummaryBackedObservation(
        string conversationsDir,
        long nowMs,
        SummaryRow[] rows,
        IReadOnlyDictionary<string, string> perDbActivePaths)
    {
        var signals = new Dictionary<string, AgyAgentConversationSignal>(Math.Max(rows.Length, perDbActivePaths.Count), StringComparer.Ordinal);
        var lastHostExit = Volatile.Read(ref _lastHostExitMs);
        var seenSummaryKeys = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            // The summary can identify a child before its own metadata exists.
            // Do not re-admit it via the new-conversation WAL fallback below.
            seenSummaryKeys.Add(row.OpaqueKey);
            if (row.IsChild) continue;

            if (row.LastModifiedMs > 0 && row.LastModifiedMs <= lastHostExit)
                continue;

            // A killed run can leave its last tool step marked as running.
            if (row.Killed)
            {
                lock (_cacheGate) _trackedSummaryKeys.Remove(row.OpaqueKey);
                signals[row.OpaqueKey] = new AgyAgentConversationSignal(AgyAgentConversationState.Aborted, row.StepCount);
                continue;
            }

            if (perDbActivePaths.ContainsKey(row.OpaqueKey))
            {
                lock (_cacheGate) _trackedSummaryKeys.Add(row.OpaqueKey);
                signals[row.OpaqueKey] = new AgyAgentConversationSignal(AgyAgentConversationState.Active, row.StepCount);
                continue;
            }

            var summaryBusy = row.NotFullyIdle
                || !string.Equals(row.Status, "CASCADE_RUN_STATUS_IDLE", StringComparison.Ordinal);

            if (summaryBusy)
            {
                bool alreadyTracked;
                lock (_cacheGate) alreadyTracked = _trackedSummaryKeys.Contains(row.OpaqueKey);

                var fresh = row.LastModifiedMs <= 0
                    || (nowMs - row.LastModifiedMs >= -WalFutureSkewAllowanceMs
                        && nowMs - row.LastModifiedMs <= SummaryActiveMaxAgeMs);

                if (alreadyTracked || fresh)
                {
                    lock (_cacheGate) _trackedSummaryKeys.Add(row.OpaqueKey);
                    signals[row.OpaqueKey] = new AgyAgentConversationSignal(AgyAgentConversationState.Active, row.StepCount);
                }
                continue;
            }

            // Summary says CASCADE_RUN_STATUS_IDLE and not_fully_idle == 0.
            // Skip historical idle conversations we never observed running so idle polling opens 0 per-conversation DBs.
            bool wasTracked;
            lock (_cacheGate) wasTracked = _trackedSummaryKeys.Contains(row.OpaqueKey);
            if (!wasTracked) continue;

            var dbPath = TryBuildConversationDbPath(conversationsDir, row.ConversationId);
            if (dbPath is null || !File.Exists(dbPath))
            {
                lock (_cacheGate) _trackedSummaryKeys.Remove(row.OpaqueKey);
                continue;
            }

            var tail = ResolveAgentTailState(dbPath, allowAbortedErrorMessage: true);
            if (tail.TransientBusy)
            {
                signals[row.OpaqueKey] = new AgyAgentConversationSignal(AgyAgentConversationState.Unknown, row.StepCount);
                continue;
            }

            if (tail.IsChild)
            {
                lock (_cacheGate) _trackedSummaryKeys.Remove(row.OpaqueKey);
                continue;
            }

            var marker = CombineStepMarker(row.StepCount, tail.MaxStepIdx);
            if (tail.State == AgyAgentConversationState.Aborted)
            {
                lock (_cacheGate) _trackedSummaryKeys.Remove(row.OpaqueKey);
            }
            signals[row.OpaqueKey] = new AgyAgentConversationSignal(tail.State, marker);
        }

        // Brand-new top-level conversation whose WAL is active before conversation_summaries.db inserts its row.
        foreach (var (opaqueKey, dbPath) in perDbActivePaths)
        {
            if (seenSummaryKeys.Contains(opaqueKey) || signals.ContainsKey(opaqueKey))
                continue;

            var tail = ResolveAgentTailState(dbPath, allowAbortedErrorMessage: false);
            if (tail.TransientBusy || tail.IsChild) continue;

            lock (_cacheGate) _trackedSummaryKeys.Add(opaqueKey);
            signals[opaqueKey] = new AgyAgentConversationSignal(AgyAgentConversationState.Active, tail.MaxStepIdx);
        }

        lock (_cacheGate)
        {
            if (_trackedSummaryKeys.Count > 0)
            {
                List<string>? stale = null;
                foreach (var key in _trackedSummaryKeys)
                {
                    if (!signals.ContainsKey(key))
                    {
                        stale ??= [];
                        stale.Add(key);
                    }
                }
                if (stale is not null)
                {
                    foreach (var key in stale) _trackedSummaryKeys.Remove(key);
                }
            }
        }

        return new AgyAgentObservation(signals, TransientBusy: false);
    }

    private AgyAgentObservation BuildFallbackObservation(IReadOnlyCollection<string> candidateDbPaths)
    {
        if (candidateDbPaths.Count == 0)
            return AgyAgentObservation.Empty;

        var signals = new Dictionary<string, AgyAgentConversationSignal>(candidateDbPaths.Count, StringComparer.Ordinal);
        foreach (var dbPath in candidateDbPaths)
        {
            var key = HashOpaqueConversationKey(dbPath);
            var tail = ResolveAgentTailState(dbPath, allowAbortedErrorMessage: false);
            if (tail.TransientBusy)
            {
                signals[key] = new AgyAgentConversationSignal(AgyAgentConversationState.Unknown, tail.MaxStepIdx);
                continue;
            }
            if (tail.IsChild) continue;
            signals[key] = new AgyAgentConversationSignal(tail.State, tail.MaxStepIdx);
        }
        return new AgyAgentObservation(signals, TransientBusy: false);
    }

    private static string? TryBuildConversationDbPath(string conversationsDir, string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId)
            || conversationId.Length > 128
            || conversationId.IndexOfAny(['/', '\\', ':', '\0']) >= 0
            || conversationId.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }
        return Path.Combine(conversationsDir, conversationId + ".db");
    }

    private static int CombineStepMarker(int stepCount, int maxStepIdx) =>
        unchecked((stepCount * 397) ^ maxStepIdx);

    private static FileStamp BuildFileStamp(string dbPath)
    {
        long dbTicks = 0, dbLen = 0, walTicks = 0, walLen = -1;
        try
        {
            var dbInfo = new FileInfo(dbPath);
            if (dbInfo.Exists)
            {
                dbTicks = dbInfo.LastWriteTimeUtc.Ticks;
                dbLen = dbInfo.Length;
            }
        }
        catch { }

        try
        {
            var walInfo = new FileInfo(dbPath + "-wal");
            if (walInfo.Exists)
            {
                walTicks = walInfo.LastWriteTimeUtc.Ticks;
                walLen = walInfo.Length;
            }
        }
        catch { }

        var shm = walLen > 0 ? ReadShmStamp(dbPath) : ReadDbHeaderStamp(dbPath);
        return new FileStamp(dbTicks, dbLen, walTicks, walLen, shm);
    }

    private static ShmStamp ReadDbHeaderStamp(string dbPath)
    {
        try
        {
            using var handle = File.OpenHandle(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[32];
            var read = RandomAccess.Read(handle, header, 0);
            if (read < 28) return ShmStamp.Empty;
            var changeCounter = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[24..28]);
            return new ShmStamp(Present: false, Version: 0, ChangeCounter: changeCounter, MaxFrame: 0, PageCount: 0, FrameCksum: 0, Salt: 0, HeaderCksum: 0);
        }
        catch
        {
            return ShmStamp.Empty;
        }
    }

    private (bool HasTable, bool TransientBusy, SummaryRow[] Rows) ResolveSummaryRows(string summaryDbPath)
    {
        var stamp = BuildFileStamp(summaryDbPath);
        if (stamp.DbLength <= 0)
            return (false, false, []);

        var nowTick = Environment.TickCount64;
        lock (_cacheGate)
        {
            if (_cachedSummaryRead is { } cached
                && string.Equals(cached.Path, summaryDbPath, StringComparison.OrdinalIgnoreCase)
                && cached.Stamp == stamp
                && nowTick - cached.ReadTick < RevalidateTailMs)
            {
                return (true, false, cached.Rows);
            }
        }

        var (hasTable, transientBusy, rows) = ReadSummaryRowsFromSqlite(summaryDbPath);
        if (!transientBusy && hasTable)
        {
            lock (_cacheGate)
            {
                _cachedSummaryRead = new CachedSummaryRead(summaryDbPath, stamp, rows, nowTick);
            }
        }
        return (hasTable, transientBusy, rows);
    }

    private static unsafe (bool HasTable, bool TransientBusy, SummaryRow[] Rows) ReadSummaryRowsFromSqlite(string summaryDbPath)
    {
        nint db = 0;
        nint stmt = 0;
        try
        {
            var openRc = NativeSqlite.OpenV2(summaryDbPath, out db, NativeSqlite.SQLITE_OPEN_READONLY, null);
            if (openRc == NativeSqlite.SQLITE_BUSY || openRc == NativeSqlite.SQLITE_LOCKED)
                return (false, true, []);
            if (openRc != NativeSqlite.SQLITE_OK || db == 0)
                return (false, false, []);

            if (NativeSqlite.Exec(db, "PRAGMA query_only=ON; PRAGMA busy_timeout=150; PRAGMA cache_size=-256;", 0, 0, out var errPtr) != NativeSqlite.SQLITE_OK
                && errPtr != 0)
            {
                NativeSqlite.Free(errPtr);
            }
            else if (errPtr != 0)
            {
                NativeSqlite.Free(errPtr);
            }

            // Strictly read-only, privacy-safe columns only: never select title, preview, workspace_uris or raw_summary.
            var prepRc = NativeSqlite.PrepareV2(
                db,
                "SELECT conversation_id, status, not_fully_idle, killed, nesting_depth, parent_conversation_id, step_count, last_modified_time " +
                "FROM conversation_summaries ORDER BY last_modified_time DESC LIMIT ?1",
                -1,
                out stmt,
                out _);

            if (prepRc == NativeSqlite.SQLITE_BUSY || prepRc == NativeSqlite.SQLITE_LOCKED)
                return (false, true, []);
            if (prepRc != NativeSqlite.SQLITE_OK || stmt == 0)
                return (false, false, []);

            _ = NativeSqlite.BindInt(stmt, 1, SummaryRowLimit);

            var rows = new List<SummaryRow>(SummaryRowLimit);
            int stepRc;
            while ((stepRc = NativeSqlite.Step(stmt)) == NativeSqlite.SQLITE_ROW)
            {
                var id = ReadUtf8Column(stmt, 0);
                if (string.IsNullOrWhiteSpace(id)) continue;

                var status = ReadUtf8Column(stmt, 1);
                var notFullyIdle = NativeSqlite.ColumnType(stmt, 2) != NativeSqlite.SQLITE_NULL
                    && NativeSqlite.ColumnInt(stmt, 2) != 0;
                var killed = NativeSqlite.ColumnType(stmt, 3) != NativeSqlite.SQLITE_NULL
                    && NativeSqlite.ColumnInt(stmt, 3) != 0;
                var depth = NativeSqlite.ColumnType(stmt, 4) == NativeSqlite.SQLITE_NULL
                    ? 0
                    : NativeSqlite.ColumnInt(stmt, 4);
                var parentId = ReadUtf8Column(stmt, 5);
                var stepCount = NativeSqlite.ColumnType(stmt, 6) == NativeSqlite.SQLITE_NULL
                    ? 0
                    : NativeSqlite.ColumnInt(stmt, 6);
                var mtimeStr = ReadUtf8Column(stmt, 7);
                var lastModifiedMs = ParseSummaryTimestampMs(mtimeStr);

                var isChild = depth > 0 || !string.IsNullOrWhiteSpace(parentId);
                rows.Add(new SummaryRow(
                    ConversationId: id,
                    OpaqueKey: HashOpaqueConversationKey(id),
                    Status: status,
                    NotFullyIdle: notFullyIdle,
                    Killed: killed,
                    IsChild: isChild,
                    StepCount: stepCount,
                    LastModifiedMs: lastModifiedMs));
            }

            if (stepRc == NativeSqlite.SQLITE_BUSY || stepRc == NativeSqlite.SQLITE_LOCKED)
                return (false, true, []);
            if (stepRc != NativeSqlite.SQLITE_DONE)
                return (false, true, []);

            return (true, false, rows.ToArray());
        }
        catch
        {
            return (false, true, []);
        }
        finally
        {
            if (stmt != 0) _ = NativeSqlite.Finalize(stmt);
            if (db != 0) _ = NativeSqlite.CloseV2(db);
        }
    }

    private AgentTailState ResolveAgentTailState(string dbPath, bool allowAbortedErrorMessage)
    {
        var stamp = BuildFileStamp(dbPath);
        if (stamp.DbLength <= 0)
            return new AgentTailState(IsChild: false, AgyAgentConversationState.Unknown, MaxStepIdx: -1);

        var nowTick = Environment.TickCount64;
        lock (_cacheGate)
        {
            if (_agentTailCache.TryGetValue(dbPath, out var cached)
                && cached.Stamp == stamp
                && nowTick - cached.ReadTick < RevalidateTailMs)
            {
                return cached.State;
            }
        }

        var fresh = ReadAgentTailStateFromSqlite(dbPath, allowAbortedErrorMessage);
        if (!fresh.TransientBusy)
        {
            lock (_cacheGate)
            {
                if (_agentTailCache.Count >= MaxAgentTailCacheEntries)
                    _agentTailCache.Clear();
                _agentTailCache[dbPath] = new CachedAgentTail(stamp, fresh, nowTick);
            }
        }
        return fresh;
    }

    internal static unsafe AgentTailState ReadAgentTailStateFromSqlite(string dbPath, bool allowAbortedErrorMessage)
    {
        nint db = 0;
        try
        {
            var openRc = NativeSqlite.OpenV2(dbPath, out db, NativeSqlite.SQLITE_OPEN_READONLY, null);
            if (openRc == NativeSqlite.SQLITE_BUSY || openRc == NativeSqlite.SQLITE_LOCKED)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, -1, TransientBusy: true);
            if (openRc != NativeSqlite.SQLITE_OK || db == 0)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, -1);

            if (NativeSqlite.Exec(db, "PRAGMA query_only=ON; PRAGMA busy_timeout=150; PRAGMA cache_size=-256;", 0, 0, out var errPtr) != NativeSqlite.SQLITE_OK
                && errPtr != 0)
            {
                NativeSqlite.Free(errPtr);
            }
            else if (errPtr != 0)
            {
                NativeSqlite.Free(errPtr);
            }

            var isChild = QueryIsChildConversation(db, out var childBusy);
            if (childBusy)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, -1, TransientBusy: true);
            if (isChild)
                return new AgentTailState(true, AgyAgentConversationState.Unknown, -1);

            var maxIdxVal = QueryMaxStepIdx(db, out var maxBusy, out var hasRows);
            if (maxBusy)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, -1, TransientBusy: true);
            if (!hasRows || maxIdxVal is not { } maxIdx)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, -1);

            // Check if any step in the tail window is still actively running (status 1, 2, 8).
            var tailStatus = QueryLastStepStatus(db, out var statusBusy);
            if (statusBusy)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, maxIdx, TransientBusy: true);
            if (TryMapRunningPhase(tailStatus, out _))
                return new AgentTailState(false, AgyAgentConversationState.Active, maxIdx);

            // Inspect the newest step itself to distinguish a terminal final response from mid-turn pauses.
            var (hasStepType, lastStepType, lastStatus, hasToolCalls, hasResponseText, hasField20, hasPayload, detailBusy) =
                QueryLastStepDetail(db, maxIdx);
            if (detailBusy)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, maxIdx, TransientBusy: true);

            if (lastStatus is null)
                return new AgentTailState(false, AgyAgentConversationState.Unknown, maxIdx);

            if (TryMapRunningPhase(lastStatus, out _))
                return new AgentTailState(false, AgyAgentConversationState.Active, maxIdx);

            if (lastStatus == CanceledStepStatus)
                return new AgentTailState(false, AgyAgentConversationState.Aborted, maxIdx);

            if (!hasStepType)
            {
                var minimalState = lastStatus == CompletedStepStatus
                    ? AgyAgentConversationState.TerminalIdle
                    : lastStatus == ErrorStepStatus
                        ? AgyAgentConversationState.Aborted
                        : AgyAgentConversationState.Active;
                return new AgentTailState(false, minimalState, maxIdx);
            }

            if (lastStepType == PlannerResponseStepType)
            {
                if (lastStatus == ErrorStepStatus)
                    return new AgentTailState(false, AgyAgentConversationState.Aborted, maxIdx);
                if (lastStatus != CompletedStepStatus)
                    return new AgentTailState(false, AgyAgentConversationState.Active, maxIdx);

                // A planner step that requested tool calls (field 20 -> field 7) is mid-turn, never terminal.
                if (hasToolCalls)
                    return new AgentTailState(false, AgyAgentConversationState.Active, maxIdx);

                // Real Antigravity planner responses include field 20 with response text (field 1 or 8);
                // fail closed if a non-empty payload lacks field 20 or response text.
                var isTerminalResponse = !hasPayload || (hasField20 && hasResponseText);
                return new AgentTailState(
                    false,
                    isTerminalResponse ? AgyAgentConversationState.TerminalIdle : AgyAgentConversationState.Active,
                    maxIdx);
            }

            if (lastStepType == ErrorMessageStepType)
            {
                return new AgentTailState(
                    false,
                    allowAbortedErrorMessage ? AgyAgentConversationState.Aborted : AgyAgentConversationState.Active,
                    maxIdx);
            }

            // Tool completion (132), user input (14), wakeup message (101), compaction (23), etc.
            // are mid-turn pauses awaiting the next planner step, never a completed run.
            return new AgentTailState(false, AgyAgentConversationState.Active, maxIdx);
        }
        catch
        {
            return new AgentTailState(false, AgyAgentConversationState.Unknown, -1, TransientBusy: true);
        }
        finally
        {
            if (db != 0) _ = NativeSqlite.CloseV2(db);
        }
    }

    private static unsafe bool QueryIsChildConversation(nint db, out bool transientError)
    {
        transientError = false;
        nint stmt = 0;
        try
        {
            var prepRc = NativeSqlite.PrepareV2(db, "SELECT data FROM trajectory_metadata_blob LIMIT 1", -1, out stmt, out _);
            if (prepRc == NativeSqlite.SQLITE_BUSY || prepRc == NativeSqlite.SQLITE_LOCKED)
            {
                transientError = true;
                return false;
            }
            if (prepRc != NativeSqlite.SQLITE_OK || stmt == 0)
                return false;

            var stepRc = NativeSqlite.Step(stmt);
            if (stepRc == NativeSqlite.SQLITE_BUSY || stepRc == NativeSqlite.SQLITE_LOCKED)
            {
                transientError = true;
                return false;
            }
            if (stepRc != NativeSqlite.SQLITE_ROW)
                return false;

            var ptr = NativeSqlite.ColumnBlob(stmt, 0);
            var len = NativeSqlite.ColumnBytes(stmt, 0);
            if (ptr == 0 || len <= 0)
                return false;

            return IsChildTrajectoryMetadata(new ReadOnlySpan<byte>((void*)ptr, len));
        }
        finally
        {
            if (stmt != 0) _ = NativeSqlite.Finalize(stmt);
        }
    }

    internal static bool IsChildTrajectoryMetadata(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            if (!TryReadVarint(data, ref offset, out var tag)) return false;
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            if (fieldNumber <= 0) return false;

            if (fieldNumber == 17 && wireType == 0)
            {
                if (!TryReadVarint(data, ref offset, out var val)) return false;
                if (val != 0) return true;
            }
            else if (fieldNumber == 5 && wireType == 2)
            {
                if (!TryReadBytes(data, ref offset, out var parentIdBytes)) return false;
                if (parentIdBytes.Length > 0) return true;
            }
            else
            {
                if (!SkipField(data, ref offset, wireType)) return false;
            }
        }
        return false;
    }

    private static unsafe (
        bool HasStepType,
        int StepType,
        int? Status,
        bool HasToolCalls,
        bool HasResponseText,
        bool HasField20,
        bool HasPayload,
        bool TransientBusy)
        QueryLastStepDetail(nint db, int maxIdx)
    {
        nint stmt = 0;
        try
        {
            var hasStepType = true;
            var hasPayloadCol = true;
            var prepRc = NativeSqlite.PrepareV2(
                db,
                "SELECT status, step_type, step_payload FROM steps WHERE idx = ?1 LIMIT 1",
                -1,
                out stmt,
                out _);

            if (prepRc == NativeSqlite.SQLITE_BUSY || prepRc == NativeSqlite.SQLITE_LOCKED)
                return (false, 0, null, false, false, false, false, true);

            if (prepRc != NativeSqlite.SQLITE_OK || stmt == 0)
            {
                hasPayloadCol = false;
                if (stmt != 0) { _ = NativeSqlite.Finalize(stmt); stmt = 0; }
                prepRc = NativeSqlite.PrepareV2(
                    db,
                    "SELECT status, step_type FROM steps WHERE idx = ?1 LIMIT 1",
                    -1,
                    out stmt,
                    out _);
                if (prepRc == NativeSqlite.SQLITE_BUSY || prepRc == NativeSqlite.SQLITE_LOCKED)
                    return (false, 0, null, false, false, false, false, true);

                if (prepRc != NativeSqlite.SQLITE_OK || stmt == 0)
                {
                    hasStepType = false;
                    if (stmt != 0) { _ = NativeSqlite.Finalize(stmt); stmt = 0; }
                    prepRc = NativeSqlite.PrepareV2(
                        db,
                        "SELECT status FROM steps WHERE idx = ?1 LIMIT 1",
                        -1,
                        out stmt,
                        out _);
                    if (prepRc == NativeSqlite.SQLITE_BUSY || prepRc == NativeSqlite.SQLITE_LOCKED)
                        return (false, 0, null, false, false, false, false, true);
                    if (prepRc != NativeSqlite.SQLITE_OK || stmt == 0)
                        return (false, 0, null, false, false, false, false, false);
                }
            }

            _ = NativeSqlite.BindInt(stmt, 1, maxIdx);
            var stepRc = NativeSqlite.Step(stmt);
            if (stepRc == NativeSqlite.SQLITE_BUSY || stepRc == NativeSqlite.SQLITE_LOCKED)
                return (false, 0, null, false, false, false, false, true);
            if (stepRc != NativeSqlite.SQLITE_ROW)
                return (hasStepType, 0, null, false, false, false, false, false);

            int? status = NativeSqlite.ColumnType(stmt, 0) == NativeSqlite.SQLITE_NULL
                ? null
                : NativeSqlite.ColumnInt(stmt, 0);
            var stepType = hasStepType && NativeSqlite.ColumnType(stmt, 1) != NativeSqlite.SQLITE_NULL
                ? NativeSqlite.ColumnInt(stmt, 1)
                : 0;

            var hasToolCalls = false;
            var hasResponseText = false;
            var hasField20 = false;
            var hasPayload = false;

            if (hasPayloadCol && stepType == PlannerResponseStepType && status == CompletedStepStatus)
            {
                var ptr = NativeSqlite.ColumnBlob(stmt, 2);
                var len = NativeSqlite.ColumnBytes(stmt, 2);
                if (ptr != 0 && len > 0)
                {
                    hasPayload = true;
                    InspectPlannerResponsePayload(
                        new ReadOnlySpan<byte>((void*)ptr, len),
                        out hasField20,
                        out hasToolCalls,
                        out hasResponseText);
                }
            }

            return (hasStepType, stepType, status, hasToolCalls, hasResponseText, hasField20, hasPayload, false);
        }
        finally
        {
            if (stmt != 0) _ = NativeSqlite.Finalize(stmt);
        }
    }

    internal static void InspectPlannerResponsePayload(
        ReadOnlySpan<byte> payload,
        out bool hasField20,
        out bool hasToolCalls,
        out bool hasResponseText)
    {
        hasField20 = false;
        hasToolCalls = false;
        hasResponseText = false;
        var offset = 0;
        while (offset < payload.Length)
        {
            if (!TryReadVarint(payload, ref offset, out var tag)) return;
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            if (fieldNumber <= 0) return;

            if (fieldNumber == 20 && wireType == 2)
            {
                if (!TryReadBytes(payload, ref offset, out var plannerBytes)) return;
                hasField20 = true;
                var pOff = 0;
                while (pOff < plannerBytes.Length)
                {
                    if (!TryReadVarint(plannerBytes, ref pOff, out var pTag)) return;
                    var pFn = (int)(pTag >> 3);
                    var pWt = (int)(pTag & 7);
                    if (pFn <= 0) return;

                    if (pFn == 7 && pWt == 2)
                    {
                        if (!TryReadBytes(plannerBytes, ref pOff, out _)) return;
                        hasToolCalls = true;
                    }
                    else if ((pFn == 1 || pFn == 8) && pWt == 2)
                    {
                        if (!TryReadBytes(plannerBytes, ref pOff, out var textBytes)) return;
                        if (textBytes.Length > 0) hasResponseText = true;
                    }
                    else
                    {
                        if (!SkipField(plannerBytes, ref pOff, pWt)) return;
                    }
                }
            }
            else
            {
                if (!SkipField(payload, ref offset, wireType)) return;
            }
        }
    }

    private static unsafe string ReadUtf8Column(nint stmt, int col)
    {
        if (NativeSqlite.ColumnType(stmt, col) == NativeSqlite.SQLITE_NULL)
            return string.Empty;
        var ptr = NativeSqlite.ColumnText(stmt, col);
        var len = NativeSqlite.ColumnBytes(stmt, col);
        if (ptr == 0 || len <= 0)
            return string.Empty;
        return Encoding.UTF8.GetString((byte*)ptr, len);
    }

    internal static long ParseSummaryTimestampMs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0L;
        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var dto)
            ? dto.ToUnixTimeMilliseconds()
            : 0L;
    }
}
