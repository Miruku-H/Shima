using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;

namespace Shima.Tests;

public sealed class AgentAlertTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(AgentAlertTests), () => Run(), output);

    internal static bool Run()
    {
        try
        {
            TestCodex();
            TestAgyTracker();
            TestAgySqliteEndToEnd();
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { TestWindow(); }
                catch (Exception e) { error = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Check(thread.Join(TimeSpan.FromSeconds(30)), "STA timeout");
            if (error != null) throw error;
            Console.WriteLine("  ✓ agent alerts: Codex stream, AGY tracker & SQLite summary/step-type guards, filtering, click, queue, 2× dark/light");
            return true;
        }
        catch (Exception e)
        {
            Console.WriteLine($"  ✗ agent alerts: {e}");
            return false;
        }
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    private static void TestCodex()
    {
        var dir = Directory.CreateTempSubdirectory("shima-agent-test-");
        try
        {
            using var reader = new CodexUsageReader(dir.FullName, isExternalCodexAlive: () => true);
            var events = new List<AgyMilestoneEvent>();
            reader.MilestoneTriggered += ev => events.Add(ev);
            void Feed(string kind, string session = "main", string turn = "test", int age = 0) =>
                File.AppendAllText(Path.Combine(dir.FullName, session + ".jsonl"),
                    JsonSerializer.Serialize(new
                    {
                        type = kind == "session_meta" ? "session_meta" : "event_msg",
                        timestamp = DateTimeOffset.UtcNow.AddSeconds(-age),
                        payload = new { type = kind, turn_id = turn, source = session, body = "never display this" }
                    }) + Environment.NewLine);
            void Scan(params AgyMilestoneKind[] expected)
            {
                reader.RefreshNowForTest();
                Check(events.Select(x => x.Kind).SequenceEqual(expected), "Codex: " +
                    string.Join(',', events.Select(x => x.Kind)) + " expected " + string.Join(',', expected));
                Check(events.All(x => x.PoolLabel == "Codex" && x.AccountLabel == "" && x.ActiveModel == null), "privacy");
                events.Clear();
            }
            Feed("task_started");
            Feed("task_complete");
            Scan(); // startup history
            Feed("turn_started");
            Feed("exec_approval_request");
            Scan(AgyMilestoneKind.AgentNeedsInput);
            Feed("turn_complete", turn: "stale");
            Feed("stream_error");
            Scan();
            Feed("turn_complete");
            Feed("turn_complete");
            Scan(AgyMilestoneKind.AgentCompleted);
            Scan();
            Feed("task_started");
            Feed("error");
            Feed("task_complete");
            Scan(AgyMilestoneKind.AgentError);
            Feed("task_started");
            Feed("request_user_input");
            Feed("turn_aborted");
            Scan(AgyMilestoneKind.AgentStopped);
            Feed("session_meta", "subagent");
            Feed("task_started", "subagent");
            Feed("task_complete", "subagent");
            Feed("task_started", "backfill", age: 60);
            Feed("task_complete", "backfill", age: 50);
            Scan();
            Feed("task_started");
            Feed("task_started", "parallel");
            Scan();
            Feed("task_complete", "parallel");
            Scan(AgyMilestoneKind.AgentCompleted);
            reader.SetSuspended(true);
            Feed("task_complete");
            reader.SetSuspended(false);
            Scan();
            Feed("task_started");
            Feed("task_complete");
            Scan(AgyMilestoneKind.AgentCompleted);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void TestAgyTracker()
    {
        var tracker = new AgyAgentAlertTracker(10_000);
        bool Sample(
            long ms,
            AgyAgentConversationSignal? a,
            bool host = true,
            AgyAgentConversationSignal? b = null,
            bool busy = false,
            long? expectDelay = null)
        {
            long? delay = null;
            Dictionary<string, AgyAgentConversationSignal> map = [];
            if (a is { } sa) map.Add("a", sa);
            if (b is { } sb) map.Add("b", sb);
            var ended = tracker.Observe(host, new AgyAgentObservation(map, busy), ms, ref delay);
            if (expectDelay is { } ed) Check(delay == ed, $"AGY expected delay {ed}, got {delay} at {ms}");
            return ended;
        }

        // Initial idle must never trigger.
        Check(!Sample(0, new(AgyAgentConversationState.TerminalIdle, 10)), "AGY initial idle");

        // Active -> TerminalIdle -> resumes Active at 9s -> must restart full 10s quiet hold.
        Check(!Sample(100, new(AgyAgentConversationState.Active, 10), b: new(AgyAgentConversationState.Active, 5)), "AGY active");
        Check(!Sample(200, new(AgyAgentConversationState.TerminalIdle, 11), b: new(AgyAgentConversationState.Active, 5), expectDelay: 10_000), "AGY first terminal");
        Check(!Sample(9_500, new(AgyAgentConversationState.Active, 12), b: new(AgyAgentConversationState.Active, 5)), "AGY mid-task resume");
        Check(!Sample(10_000, new(AgyAgentConversationState.TerminalIdle, 13), b: new(AgyAgentConversationState.Active, 5), expectDelay: 10_000), "AGY second terminal");

        // StepMarker advancing during TerminalIdle resets quiet hold.
        Check(!Sample(18_000, new(AgyAgentConversationState.TerminalIdle, 14), b: new(AgyAgentConversationState.Active, 5), expectDelay: 10_000), "AGY step progression resets hold");
        Check(!Sample(27_900, new(AgyAgentConversationState.TerminalIdle, 14), b: new(AgyAgentConversationState.Active, 5), expectDelay: 100), "AGY before hold completes");
        Check(Sample(28_000, new(AgyAgentConversationState.TerminalIdle, 14), b: new(AgyAgentConversationState.Active, 5)), "AGY fires once after full quiet hold");
        Check(!Sample(28_500, new(AgyAgentConversationState.TerminalIdle, 14), b: new(AgyAgentConversationState.Active, 5)), "AGY does not repeat");

        // Transient summary busy holds tracked run without dropping or firing, and restarts quiet hold cleanly.
        Check(!Sample(30_000, new(AgyAgentConversationState.Active, 1)), "AGY track before busy");
        Check(!Sample(31_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY enter terminal before busy");
        Check(!Sample(38_000, null, busy: true), "AGY transient busy holds state");
        Check(!Sample(42_000, new(AgyAgentConversationState.TerminalIdle, 2), expectDelay: 10_000), "AGY fresh quiet hold after busy");
        Check(Sample(52_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY fires after fresh quiet hold");

        // Aborted (user canceled / killed) clears tracked state and never fires.
        Check(!Sample(60_000, new(AgyAgentConversationState.Active, 1)), "AGY track before abort");
        Check(!Sample(61_000, new(AgyAgentConversationState.Aborted, 2)), "AGY aborted");
        Check(!Sample(72_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY no alert after abort");

        // Missing evidence or host exit resets without firing.
        Check(!Sample(80_000, new(AgyAgentConversationState.Active, 1)), "AGY track before missing");
        Check(!Sample(81_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY terminal before missing");
        Check(!Sample(85_000, null), "AGY missing evidence drops");
        Check(!Sample(96_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY no fire after drop");

        Check(!Sample(100_000, new(AgyAgentConversationState.Active, 1)), "AGY track before host exit");
        Check(!Sample(101_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY terminal before host exit");
        Check(!Sample(105_000, new(AgyAgentConversationState.TerminalIdle, 2), host: false), "AGY host exit");
        Check(!Sample(116_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY no fire after host exit");

        // Extended sleep beyond holdMs + 15_000 does not replay stale alert.
        Check(!Sample(120_000, new(AgyAgentConversationState.Active, 1)), "AGY track before sleep");
        Check(!Sample(121_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY terminal before sleep");
        Check(!Sample(150_000, new(AgyAgentConversationState.TerminalIdle, 2)), "AGY sleep skips stale replay");
    }

    private static void TestAgySqliteEndToEnd()
    {
        var root = Directory.CreateTempSubdirectory("shima-agy-e2e-");
        try
        {
            var convDir = Path.Combine(root.FullName, "conversations");
            Directory.CreateDirectory(convDir);
            var sumDb = Path.Combine(root.FullName, "conversation_summaries.db");
            var mainDb = Path.Combine(convDir, "main-conv.db");
            var subDb = Path.Combine(convDir, "sub-conv.db");

            var baseNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd HH:mm:ss.fffffff+00:00");

            // Protobuf payloads for step_type=15:
            // Field 20 { Field 1 = "done" } (terminal) vs Field 20 { Field 7 = "run" } (tool calls).
            static byte[] EncodeVarint(uint v)
            {
                var list = new List<byte>(5);
                while (v >= 0x80)
                {
                    list.Add((byte)((v & 0x7F) | 0x80));
                    v >>= 7;
                }
                list.Add((byte)v);
                return list.ToArray();
            }
            static byte[] EncodeField(int fn, byte[] body) =>
                [.. EncodeVarint((uint)((fn << 3) | 2)), .. EncodeVarint((uint)body.Length), .. body];
            var terminalReplyPayload = EncodeField(20, EncodeField(1, Encoding.UTF8.GetBytes("done")));
            var toolCallPlannerPayload = EncodeField(20, EncodeField(7, Encoding.UTF8.GetBytes("run")));
            byte[] childMetaBlob = [.. EncodeVarint((uint)((17 << 3) | 0)), 1]; // field 17 = 1 (child/subagent)

            ExecSql(sumDb, """
                PRAGMA journal_mode=WAL;
                CREATE TABLE conversation_summaries (
                    conversation_id text PRIMARY KEY,
                    status text NOT NULL DEFAULT '',
                    not_fully_idle numeric NOT NULL DEFAULT 0,
                    killed numeric NOT NULL DEFAULT 0,
                    nesting_depth integer NOT NULL DEFAULT 0,
                    parent_conversation_id text NOT NULL DEFAULT '',
                    step_count integer NOT NULL DEFAULT 0,
                    last_modified_time datetime NOT NULL
                );
                CREATE INDEX idx_conversation_summaries_last_modified_time ON conversation_summaries(last_modified_time);
                """);

            ExecSql(mainDb, """
                PRAGMA journal_mode=WAL;
                CREATE TABLE steps (idx integer PRIMARY KEY, step_type integer NOT NULL DEFAULT 0, status integer NOT NULL DEFAULT 0, step_payload blob);
                CREATE INDEX idx_steps_status ON steps(status);
                """);
            ExecSql(subDb, """
                PRAGMA journal_mode=WAL;
                CREATE TABLE steps (idx integer PRIMARY KEY, step_type integer NOT NULL DEFAULT 0, status integer NOT NULL DEFAULT 0, step_payload blob);
                CREATE TABLE trajectory_metadata_blob (id text PRIMARY KEY, data blob);
                """);
            InsertBlobSql(subDb, "INSERT INTO trajectory_metadata_blob(id, data) VALUES('main', ?1)", childMetaBlob);

            var reader = new AgyUsageReader(() => true);
            var tracker = new AgyAgentAlertTracker(10_000);
            bool ProbeAt(long ms)
            {
                long? delay = null;
                var probe = reader.ProbeRunningConversations(convDir, ms);
                return tracker.Observe(probe.HostAlive, probe.AgentObservation, ms, ref delay);
            }

            // 1. Both main (depth=0) and subagent (depth=1) are RUNNING; then subagent finishes completely -> must NOT alert.
            ExecSql(sumDb, $"""
                INSERT INTO conversation_summaries VALUES('main-conv','CASCADE_RUN_STATUS_RUNNING',1,0,0,'',2,'{Iso(baseNowMs)}');
                INSERT INTO conversation_summaries VALUES('sub-conv','CASCADE_RUN_STATUS_RUNNING',1,0,1,'main-conv',2,'{Iso(baseNowMs)}');
                """);
            InsertStep(mainDb, 1, 15, 3, toolCallPlannerPayload);
            InsertStep(mainDb, 2, 132, 2, null);
            InsertStep(subDb, 1, 15, 3, terminalReplyPayload);
            Check(!ProbeAt(baseNowMs), "E2E initial running");

            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE', not_fully_idle=0, last_modified_time='{Iso(baseNowMs + 500)}' WHERE conversation_id='sub-conv';");
            Check(!ProbeAt(baseNowMs + 1_000), "E2E subagent idle start");
            Check(!ProbeAt(baseNowMs + 15_000), "E2E subagent idle must never fire alert");

            // 2. Main pauses for background command: status=IDLE, not_fully_idle=1, last step is terminal-looking step_type=15!
            //    Must stay Active and NEVER fire even after 30s!
            ExecSql(mainDb, "UPDATE steps SET status=3 WHERE idx=2;");
            InsertStep(mainDb, 3, 15, 3, terminalReplyPayload);
            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE', not_fully_idle=1, step_count=3, last_modified_time='{Iso(baseNowMs + 16_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 16_500), "E2E background pause 0s");
            Check(!ProbeAt(baseNowMs + 46_500), "E2E background pause 30s must NOT trigger run ended");

            // 3. Mid-turn tool finish (step_type=132, status=3) even if summary flickers to IDLE + not_fully_idle=0 -> must NOT trigger!
            InsertStep(mainDb, 4, 132, 3, null);
            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE', not_fully_idle=0, step_count=4, last_modified_time='{Iso(baseNowMs + 47_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 47_500), "E2E tool gap 0s");
            Check(!ProbeAt(baseNowMs + 60_000), "E2E tool gap 12.5s must NOT trigger run ended");

            // 4. Planner step WITH tool_calls (field 7) -> must NOT trigger!
            InsertStep(mainDb, 5, 15, 3, toolCallPlannerPayload);
            ExecSql(sumDb, $"UPDATE conversation_summaries SET step_count=5, last_modified_time='{Iso(baseNowMs + 61_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 61_500), "E2E planner with tool calls 0s");
            Check(!ProbeAt(baseNowMs + 75_000), "E2E planner with tool calls 13.5s must NOT trigger");

            // 5. True terminal completion: step_type=15, status=3, response text without tool calls, CASCADE_RUN_STATUS_IDLE & not_fully_idle=0.
            InsertStep(mainDb, 6, 15, 3, terminalReplyPayload);
            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE', not_fully_idle=0, killed=0, step_count=6, last_modified_time='{Iso(baseNowMs + 76_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 76_500), "E2E real completion starts quiet hold");
            Check(!ProbeAt(baseNowMs + 85_500), "E2E real completion at 9s not yet");
            Check(ProbeAt(baseNowMs + 86_600), "E2E real completion fires at 10s");
            Check(!ProbeAt(baseNowMs + 88_000), "E2E real completion fires once only");

            // 6. Canceled run (status=6) must NOT trigger run ended.
            InsertStep(mainDb, 7, 15, 8, null);
            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_RUNNING', not_fully_idle=1, step_count=7, last_modified_time='{Iso(baseNowMs + 90_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 90_500), "E2E second run active");
            ExecSql(mainDb, "UPDATE steps SET status=6 WHERE idx=7;");
            ExecSql(sumDb, $"UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE', not_fully_idle=0, step_count=7, last_modified_time='{Iso(baseNowMs + 91_000)}' WHERE conversation_id='main-conv';");
            Check(!ProbeAt(baseNowMs + 91_500), "E2E canceled observed");
            Check(!ProbeAt(baseNowMs + 105_000), "E2E canceled never fires");

            // A still-active WAL must not override authoritative child or killed flags.
            // Simulate a child whose own trajectory metadata has not been written yet.
            var lateChild = Path.Combine(convDir, "late-child.db");
            var killed = Path.Combine(convDir, "killed.db");
            using (var childConn = OpenSqlite(lateChild))
            using (var killedConn = OpenSqlite(killed))
            {
                const string init = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE steps (idx integer PRIMARY KEY, step_type integer, status integer, step_payload blob);";
                childConn.Exec(init);
                killedConn.Exec(init);
                childConn.InsertStep(1, 132, 2, null);
                killedConn.InsertStep(1, 132, 2, null);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                ExecSql(sumDb, $"""
                    INSERT INTO conversation_summaries VALUES('late-child','CASCADE_RUN_STATUS_RUNNING',1,0,1,'main-conv',1,'{Iso(now)}');
                    INSERT INTO conversation_summaries VALUES('killed','CASCADE_RUN_STATUS_IDLE',0,1,0,'',1,'{Iso(now)}');
                    """);
                var probe = new AgyUsageReader(() => true).ProbeRunningConversations(convDir, now);
                Check(probe.RunningConversations.Count >= 2, "E2E both stale WAL statuses observed");
                var signals = probe.AgentObservation.Signals;
                Check(!signals.ContainsKey(AgyUsageReader.HashOpaqueConversationKey(lateChild)),
                    "E2E missing child metadata cannot bypass the parent summary");
                Check(signals.TryGetValue(AgyUsageReader.HashOpaqueConversationKey(killed), out var stopped)
                    && stopped.State == AgyAgentConversationState.Aborted, "E2E killed summary beats stale tool status");
            }

            // 7. Fallback mode without conversation_summaries.db still filters child DBs and tool gaps.
            // Keep SQLite handles open in WAL mode so .db-wal stays non-empty during ProbeRunningConversations.
            var fbRoot = Path.Combine(root.FullName, "fallback");
            var fbConv = Path.Combine(fbRoot, "conversations");
            Directory.CreateDirectory(fbConv);
            var fbMain = Path.Combine(fbConv, "fb-main.db");
            var fbChild = Path.Combine(fbConv, "fb-child.db");
            using (var mainConn = OpenSqlite(fbMain))
            using (var childConn = OpenSqlite(fbChild))
            {
                mainConn.Exec("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE steps (idx integer PRIMARY KEY, step_type integer, status integer, step_payload blob);");
                childConn.Exec("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE steps (idx integer PRIMARY KEY, step_type integer, status integer, step_payload blob); CREATE TABLE trajectory_metadata_blob (id text PRIMARY KEY, data blob);");
                childConn.ExecBlob("INSERT INTO trajectory_metadata_blob(id, data) VALUES('main', ?1)", childMetaBlob);
                mainConn.InsertStep(1, 132, 2, null);
                childConn.InsertStep(1, 15, 8, null);

                var fbReader = new AgyUsageReader(() => true);
                var fbTracker = new AgyAgentAlertTracker(5_000);
                bool FbProbe(long ms)
                {
                    long? delay = null;
                    var p = fbReader.ProbeRunningConversations(fbConv, ms);
                    return fbTracker.Observe(p.HostAlive, p.AgentObservation, ms, ref delay);
                }

                var fbNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Check(!FbProbe(fbNow), "FB active");
                // Child finishes with terminal step 15, main finishes tool step 132 -> neither may trigger!
                childConn.InsertStep(2, 15, 3, terminalReplyPayload);
                childConn.Exec("UPDATE steps SET status=3 WHERE idx=1;");
                mainConn.Exec("UPDATE steps SET status=3 WHERE idx=1;");
                Check(!FbProbe(fbNow + 1_000), "FB child done + main tool gap 0s");
                Check(!FbProbe(fbNow + 8_000), "FB child done + main tool gap 7s must NOT fire");
                // Main writes terminal step 15 -> fires after hold!
                mainConn.InsertStep(2, 15, 3, terminalReplyPayload);
                Check(!FbProbe(fbNow + 9_000), "FB main terminal starts hold");
                Check(FbProbe(fbNow + 14_200), "FB main terminal fires after hold");
            }
        }
        finally
        {
            try { root.Delete(recursive: true); } catch { }
        }
    }

    private sealed class TestSqliteConn : IDisposable
    {
        private nint _db;
        public TestSqliteConn(string dbPath)
        {
            Check(SqliteOpen(Utf8Z(dbPath), out _db, 0x00000002 | 0x00000004, 0) == 0 && _db != 0, "sqlite open");
        }
        public void Exec(string sql)
        {
            var rc = SqliteExec(_db, Utf8Z(sql), 0, 0, out var err);
            if (err != 0) SqliteFree(err);
            Check(rc == 0, $"sqlite exec rc={rc}");
        }
        public void ExecBlob(string sql, byte[] blob)
        {
            nint stmt = 0;
            try
            {
                Check(SqlitePrepare(_db, Utf8Z(sql), -1, out stmt, out _) == 0 && stmt != 0, "sqlite prepare blob");
                Check(SqliteBindBlob(stmt, 1, blob, blob.Length, -1) == 0, "sqlite bind blob");
                Check(SqliteStep(stmt) == 101, "sqlite step blob");
            }
            finally { if (stmt != 0) _ = SqliteFinalize(stmt); }
        }
        public void InsertStep(int idx, int stepType, int status, byte[]? payload)
        {
            if (payload is null) Exec($"INSERT INTO steps(idx, step_type, status, step_payload) VALUES({idx}, {stepType}, {status}, NULL);");
            else ExecBlob($"INSERT INTO steps(idx, step_type, status, step_payload) VALUES({idx}, {stepType}, {status}, ?1);", payload);
        }
        public void Dispose()
        {
            if (_db != 0) { _ = SqliteClose(_db); _db = 0; }
        }
    }

    private static byte[] Utf8Z(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var buf = new byte[bytes.Length + 1];
        bytes.CopyTo(buf, 0);
        return buf;
    }

    private static TestSqliteConn OpenSqlite(string dbPath) => new(dbPath);

    private static void InsertStep(string dbPath, int idx, int stepType, int status, byte[]? payload)
    {
        using var conn = OpenSqlite(dbPath);
        conn.InsertStep(idx, stepType, status, payload);
    }

    private static void ExecSql(string dbPath, string sql)
    {
        using var conn = OpenSqlite(dbPath);
        conn.Exec(sql);
    }

    private static void InsertBlobSql(string dbPath, string sql, byte[] blob)
    {
        using var conn = OpenSqlite(dbPath);
        conn.ExecBlob(sql, blob);
    }

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteOpen(byte[] filenameUtf8, out nint db, int flags, nint zVfs);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteClose(nint db);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteExec(nint db, byte[] sqlUtf8, nint cb, nint arg, out nint err);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_free", CallingConvention = CallingConvention.Winapi)]
    private static extern void SqliteFree(nint ptr);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqlitePrepare(nint db, byte[] sqlUtf8, int nByte, out nint stmt, out nint tail);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_blob", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteBindBlob(nint stmt, int idx, byte[] data, int n, nint destructor);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteStep(nint stmt);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Winapi)]
    private static extern int SqliteFinalize(nint stmt);

    private static void TestWindow()
    {
        if (Application.Current is null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
        }
        var win = new IslandWindow();
        var old = Loc.Current;
        try
        {
            win.SetDotMode(false);
            win.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
            win.Show();
            Loc.SetLanguage(UiLanguage.Zh, notify: false);
            win.SetActivitySetForTest(new ActivitySet(new IslandActivity
            {
                ProviderId = "clock", Id = "clock:now", Glyph = "", Title = "10:28", Subtitle = "Monday",
                Priority = ActivityPriority.Low
            }, null));
            bool clicked = false;
            var done = AgentAlerts.Event(AgyMilestoneKind.AgentCompleted, true);
            var wait = AgentAlerts.Event(AgyMilestoneKind.AgentNeedsInput, true);
            var agy = AgentAlerts.Event(AgyMilestoneKind.AgentRunEnded, false);
            win.ShowAgentAlert(wait);
            Check(win.MilestoneBannerText == "Codex · 等你确认", "waiting");
            Render(win, "wait");
            win.ShowAgentAlert(done, () => clicked = true);
            win.ShowAgentAlert(done);
            Check(win.MilestoneBannerText == "Codex · 任务完成" && win.MilestoneBannerQueueCount == 0, "replace + dedup");
            Render(win, "done");
            win.SetLightSurfaceForTest(true, immediate: true);
            Loc.SetLanguage(UiLanguage.En, notify: false);
            win.ShowAgentAlert(agy);
            Check(win.ClickMilestoneBannerForTest() && clicked && win.MilestoneBannerText == "AGY · Run ended", "click + queue");
            Render(win, "ended");
            win.ExpireMilestoneBannerForTest();
            win.ShowAgentAlert(wait with { AgentScope = "A" });
            win.ShowAgentAlert(wait with { AgentScope = "B" });
            win.ShowAgentAlert(wait with { AgentScope = "B" });
            Check(win.MilestoneBannerQueueCount == 1, "independent prompts, same scope deduplicated");
            win.ShowAgentAlert(done with { AgentScope = "A" });
            Check(win.MilestoneBannerText == "Codex · Input needed" && win.MilestoneBannerQueueCount == 1, "B survives A completion");
            win.ExpireMilestoneBannerForTest();
            win.ExpireMilestoneBannerForTest();
            win.ShowAgentAlert(wait with { AgentScope = "A" });
            win.ShowAgentAlert(done with { AgentScope = "B" });
            Check(win.MilestoneBannerText == "Codex · Input needed" && win.MilestoneBannerQueueCount == 1, "parallel prompt survives");
            win.ShowAgentAlert(done);
            win.TriggerBatteryDropMilestoneForTest(40);
            win.SetAgentAlertsEnabled(false);
            win.ShowAgentAlert(wait);
            Check(win.MilestoneBannerText.Contains("40%") && win.MilestoneBannerQueueCount == 0, "toggle removes agent notices only");
        }
        finally
        {
            Loc.SetLanguage(old, notify: false);
            win.Close();
        }
    }

    private static void Render(IslandWindow win, string name)
    {
        var root = (FrameworkElement)win.Content;
        for (var i = 0; i < 180; i++) win.StepRenderFrameForTest(0.016);
        root.Measure(new Size(880, 168));
        root.Arrange(new Rect(0, 0, 880, 168));
        root.UpdateLayout();
        Check(win.IsMilestoneBannerDisplayed && win.MilestoneSplitBannerHost.Opacity > 0.9
            && win.MilestoneSplitBannerGlyph.Visibility == Visibility.Visible, "agent banner visibility " + name);
        var bmp = new RenderTargetBitmap(1760, 336, 192, 192, PixelFormats.Pbgra32);
        bmp.Render(root);
        if (Environment.GetEnvironmentVariable("SHIMA_AGENT_ALERT_SHOTS") is { Length: > 0 } path)
        {
            Directory.CreateDirectory(path);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(path, "agent-" + name + ".png"));
            png.Save(stream);
        }
    }
}
