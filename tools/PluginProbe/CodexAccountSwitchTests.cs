using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Shima;
using Shima.CodexQuota;
using Shima.Contracts;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static class CodexAccountSwitchTests
{
    private const string FakeAppServerEnvVar = "SHIMA_CODEX_FAKE_APPSERVER_STATE";
    private static readonly PluginManifest Allowed = new("codex-quota", "1.0.0",
        ["right_split", "expanded_card", "transient_notice"], ["invoke"]);

    private sealed class TestCompanionProcess(string args)
        : JobBoundProcess(Environment.ProcessPath!, AppContext.BaseDirectory, args);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-12-24T10:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now.ToUnixTimeSeconds();
        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }

    internal static void Run(string root)
    {
        var baseDir = Path.Combine(root, "codex-switch");
        Directory.CreateDirectory(baseDir);

        BridgeSchemaAndRecoveryTests();
        SingleAccountStandbyUxTests(Path.Combine(baseDir, "single-acct-ux"));
        if (!PluginProcessManager.Elevated)
        {
            BuiltinPackageUpgradeMigrationTests(Path.Combine(baseDir, "pkg-upgrade"));
            MonitorAuthSwitchAndSuspendTests(Path.Combine(baseDir, "monitor-auth"));
            MonitorRetryRecycleTests(Path.Combine(baseDir, "monitor-retry"));
            MonitorLogoutKeepsOpenCardAndToolbarClickTests(Path.Combine(baseDir, "monitor-logout-ui"));
            RealCompanionAppServerRecycleTests(Path.Combine(baseDir, "real-companion"));
        }

        Console.WriteLine("PASS Codex Account Switch · auth watcher / retry recycle / bridge recovery / builtin upgrade");
    }

    // Worker subprocess emulating Shima.CodexQuota.exe over SEP stdio JSON-RPC for CodexMonitor tests.
    internal static int Worker(string scenario, string stateFile)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var init = JsonDocument.Parse(Console.ReadLine()!);
        Console.WriteLine("""{"jsonrpc":"2.0","id":"h1","result":{"protocolMajor":1,"slots":["right_split","expanded_card","transient_notice"],"blocks":["header","text","progress_bar","actions"],"actions":["invoke"]}}""");

        int launchIndex;
        lock (typeof(CodexAccountSwitchTests))
        {
            launchIndex = IncrementCounterFile(stateFile);
        }

        long seq = 0;
        void EmitSnapshot(string rawAccountKey, string planType, double rem5h, double rem7d, long reset5hOffsetSec = 7200)
        {
            var now = DateTimeOffset.UtcNow;
            var reset5h = now.AddSeconds(reset5hOffsetSec).ToString("O");
            var reset7d = now.AddDays(5).ToString("O");
            var tone = rem5h <= 0 ? "danger" : rem5h <= 15 ? "warning" : "ok";
            var payload = new
            {
                jsonrpc = "2.0",
                method = "state.upsert",
                @params = new
                {
                    activityId = "codex-main",
                    seq = ++seq,
                    observedAt = now.ToString("O"),
                    leaseSeconds = 900,
                    summary = $"5h {rem5h}% · 7d {rem7d}%",
                    rightSplit = new { text = $"{rem5h}%", tone, ringValue = rem5h / 100.0 },
                    card = new
                    {
                        blocks = new object[]
                        {
                            new { type = "header", icon = "gauge", title = "Codex quota" },
                            new { type = "progress_bar", label = "5 hours remaining", value = rem5h / 100.0, valueText = $"{rem5h}%", tone },
                            new { type = "progress_bar", label = "7 days remaining", value = rem7d / 100.0, valueText = $"{rem7d}%", tone = "ok" },
                            new { type = "actions", items = new[] { new { id = "refresh", kind = "invoke", label = "Refresh" } } }
                        }
                    },
                    quota = new
                    {
                        status = rem5h <= 0 ? "exhausted" : "ok",
                        isSample = false,
                        syncedAt = now.ToString("O"),
                        accountKey = rawAccountKey,
                        planType,
                        windows = new object[]
                        {
                            new { key = "primary", label = "5 hours", windowMinutes = 300, remainingPercent = rem5h, resetsAt = reset5h },
                            new { key = "secondary", label = "7 days", windowMinutes = 10080, remainingPercent = rem7d, resetsAt = reset7d }
                        }
                    }
                }
            };
            Console.WriteLine(JsonSerializer.Serialize(payload));
            Console.Out.Flush();
        }

        void EmitStatus(string code)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method = "state.status",
                @params = new { code }
            }));
            Console.Out.Flush();
        }

        void EmitClear()
        {
            Console.WriteLine("""{"jsonrpc":"2.0","method":"state.clear","params":{}}""");
            Console.Out.Flush();
        }

        var loggedOut = false;

        if (scenario == "auth-switch")
        {
            switch (launchIndex)
            {
                case 1:
                    // Launch 1 emits seq=1 and seq=2 for Account A, then enters retry (simulating stale app-server)
                    EmitSnapshot("aaaa1111aaaa1111", "team", 0, 39, 9000);
                    EmitSnapshot("aaaa1111aaaa1111", "team", 0, 39, 9000);
                    EmitStatus("retry");
                    break;
                case 2:
                    // Launch 2 starts fresh at seq=1 with Account B
                    EmitSnapshot("bbbb2222bbbb2222", "team", 0, 36, 5400);
                    break;
                default:
                    // Launch 3 (after suspend auth change) starts fresh at seq=1 with Account C
                    EmitSnapshot("cccc3333cccc3333", "plus", 82, 91, 10800);
                    break;
            }
        }
        else if (scenario == "retry-recycle")
        {
            switch (launchIndex)
            {
                case 1:
                    EmitSnapshot("aaaa1111aaaa1111", "team", 25, 40);
                    EmitStatus("retry");
                    break;
                case 2:
                    EmitStatus("login");
                    break;
                case 3:
                    EmitStatus("unsupported");
                    break;
                default:
                    EmitSnapshot("dddd4444dddd4444", "pro", 77, 88);
                    break;
            }
        }
        else if (scenario == "logout-with-open-card")
        {
            if (launchIndex == 1)
            {
                EmitSnapshot("aaaa1111aaaa1111", "team", 42, 75, 7200);
            }
            else
            {
                EmitSnapshot("bbbb2222bbbb2222", "plus", 88, 92, 10800);
            }
        }
        else if (scenario == "logged-out-open-from-toolbar")
        {
            loggedOut = true;
            EmitClear();
            EmitStatus("login");
        }

        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("id", out var id))
            {
                Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = new { } }));
                if (scenario == "retry-recycle" && launchIndex >= 4)
                    EmitSnapshot("dddd4444dddd4444", "pro", 76, 87);
                else if (scenario == "logout-with-open-card" && launchIndex == 1)
                {
                    loggedOut = true;
                    EmitClear();
                    EmitStatus("login");
                }
                Console.Out.Flush();
            }
            else if (doc.RootElement.TryGetProperty("method", out var methodEl)
                && methodEl.ValueEquals("lifecycle.cadence")
                && doc.RootElement.TryGetProperty("params", out var p)
                && p.TryGetProperty("active", out var activeEl)
                && activeEl.GetBoolean()
                && loggedOut)
            {
                // Mirrors real Shima.CodexQuota Bridge.SetForeground(true) when _lastSuccess == null:
                // immediately polls account/read -> returns account:null -> emits state.clear + state.status("login").
                EmitClear();
                EmitStatus("login");
            }
        }
        return 0;
    }

    // Fake codex app-server subprocess spawned by the REAL embedded Shima.CodexQuota.exe.
    internal static int FakeAppServer()
    {
        var stateFile = Environment.GetEnvironmentVariable(FakeAppServerEnvVar);
        if (string.IsNullOrWhiteSpace(stateFile)) return 2;

        Console.OutputEncoding = new UTF8Encoding(false);
        var spawnCount = IncrementCounterFile(stateFile);
        var rateLimitReads = 0;

        while (Console.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("method", out var methodEl)) continue;
            var method = methodEl.GetString();
            if (!root.TryGetProperty("id", out var idEl)) continue;
            var id = idEl.GetInt32();

            switch (method)
            {
                case "initialize":
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { userAgent = "codex-fake/1.0" } }));
                    break;
                case "account/read":
                    if (spawnCount == 1)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            id,
                            result = new
                            {
                                account = new { type = "chatgpt", email = "acct1.fake@example.test", planType = "team", workspaceName = "SharedTeam" },
                                userId = "user-alpha",
                                workspaceRouting = new { chatgptAccountId = "11111111-aaaa-bbbb-cccc-000000000001" }
                            }
                        }));
                    }
                    else
                    {
                        // Different member seat inside the SAME ChatGPT Team workspace (identical chatgptAccountId).
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            id,
                            result = new
                            {
                                account = new { type = "chatgpt", email = "acct2.fake@example.test", planType = "team", workspaceName = "SharedTeam" },
                                userId = "user-beta",
                                workspaceRouting = new { chatgptAccountId = "11111111-aaaa-bbbb-cccc-000000000001" }
                            }
                        }));
                    }
                    break;
                case "account/rateLimits/read":
                    rateLimitReads++;
                    var reset5h = DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds();
                    var reset7d = DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds();
                    if (spawnCount == 1 && rateLimitReads == 1)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            id,
                            result = new
                            {
                                accountId = "11111111-aaaa-bbbb-cccc-000000000001",
                                rateLimits = new
                                {
                                    limitId = "codex",
                                    planType = "team",
                                    primary = new { usedPercent = 100, windowDurationMins = 300, resetsAt = reset5h },
                                    secondary = new { usedPercent = 61, windowDurationMins = 10080, resetsAt = reset7d }
                                }
                            }
                        }));
                    }
                    else if (spawnCount == 1)
                    {
                        // Simulate stale app-server rejecting rate-limit read after external account switch.
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            id,
                            error = new { code = -32000, message = "stale auth session" }
                        }));
                    }
                    else
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            id,
                            result = new
                            {
                                accountId = "11111111-aaaa-bbbb-cccc-000000000001",
                                rateLimits = new
                                {
                                    limitId = "codex",
                                    planType = "team",
                                    primary = new { usedPercent = 100, windowDurationMins = 300, resetsAt = reset5h - 1800 },
                                    secondary = new { usedPercent = 64, windowDurationMins = 10080, resetsAt = reset7d }
                                }
                            }
                        }));
                    }
                    break;
            }
            Console.Out.Flush();
        }
        return 0;
    }

    private static int IncrementCounterFile(string path)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                using var reader = new StreamReader(fs, Encoding.UTF8, leaveOpen: true);
                var text = reader.ReadToEnd().Trim();
                var next = int.TryParse(text, out var current) ? current + 1 : 1;
                fs.SetLength(0);
                fs.Position = 0;
                using var writer = new StreamWriter(fs, new UTF8Encoding(false), leaveOpen: true);
                writer.Write(next.ToString());
                writer.Flush();
                return next;
            }
            catch (IOException)
            {
                Thread.Sleep(15);
            }
        }
        throw new IOException("Failed to increment test counter file.");
    }

    private static XElement ToXml(object data)
    {
        using var reader = JsonReaderWriterFactory.CreateJsonReader(JsonSerializer.SerializeToUtf8Bytes(data),
            new XmlDictionaryReaderQuotas { MaxDepth = 16 });
        return XElement.Load(reader);
    }

    private static void BridgeSchemaAndRecoveryTests()
    {
        var clock = new ManualClock();
        var sent = new List<JsonElement>();
        var statuses = new List<string>();
        var rawPayloads = new List<string>();
        PluginSnapshot? lastSnapshot = null;

        void Notify(string method, object data)
        {
            var json = JsonSerializer.Serialize(data);
            rawPayloads.Add(json);
            if (method == "state.status")
                statuses.Add(JsonSerializer.SerializeToElement(data).GetProperty("code").GetString()!);
            if (method == "state.upsert")
                lastSnapshot = SepPayloadValidator.ParseSnapshot(Encoding.UTF8.GetBytes(json), Allowed);
        }

        var bridge = new Bridge(false, Notify, data => sent.Add(JsonSerializer.SerializeToElement(data)));
        int Id() => sent.Last(s => s.TryGetProperty("id", out _)).GetProperty("id").GetInt32();
        void Reply(object data) => bridge.Receive(ToXml(new { id = Id(), result = data }), clock.Now);
        void Error(int code) => bridge.Receive(ToXml(new { id = Id(), error = new { code } }), clock.Now);

        bridge.Initialize(clock.Now);
        Reply(new { });

        // 1. Real codex app-server schema: composite key (chatgptAccountId + userId) + legacyAccountKey
        var wsUuidA = "11111111-2222-3333-4444-555555555555";
        var wsUuidB = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        Reply(new
        {
            account = new { type = "chatgpt", email = "dev.private@example.test", planType = "team", workspaceName = "PrivateTeamA" },
            userId = "user-shared-001",
            requiresOpenaiAuth = true,
            workspaceRouting = new { chatgptAccountId = wsUuidA, backendOrigin = "https://chatgpt.com" }
        });
        var resetA = clock.GetTimestamp() + 7200;
        Reply(new
        {
            accountId = wsUuidA,
            rateLimitsByLimitId = new
            {
                codex = new
                {
                    limitId = "codex",
                    planType = "team",
                    primary = new { usedPercent = 20, windowDurationMins = 300, resetsAt = resetA },
                    secondary = new { usedPercent = 61, windowDurationMins = 10080, resetsAt = resetA + 500000 }
                }
            }
        });
        var expectedA = Bridge.ComputeCompositeAccountKey(wsUuidA, "user-shared-001");
        var expectedLegacyA = Bridge.ComputeOpaqueAccountKey(wsUuidA);
        Check(lastSnapshot?.Quota?.AccountKey == expectedA
            && lastSnapshot?.Quota?.LegacyAccountKey == expectedLegacyA
            && lastSnapshot?.Quota?.PlanType == "team"
            && !bridge.ShouldRecycleOnRefresh && !bridge.NeedsReconnect
            && rawPayloads.All(p =>
                !p.Contains("dev.private", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("PrivateTeamA", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("user-shared-001", StringComparison.OrdinalIgnoreCase)
                && !p.Contains(wsUuidA, StringComparison.OrdinalIgnoreCase)),
            "Bridge computes composite workspace+user key with legacyAccountKey and zero PII leakage");

        // Same workspace + same userId preserves burn rate across polls
        clock.Advance(600);
        bridge.Tick(clock.Now);
        Reply(new
        {
            account = new { type = "chatgpt", email = "dev.private@example.test", planType = "team", workspaceName = "PrivateTeamA" },
            userId = "user-shared-001",
            workspaceRouting = new { chatgptAccountId = wsUuidA }
        });
        Reply(new
        {
            accountId = wsUuidA,
            rateLimits = new { limitId = "codex", planType = "team", primary = new { usedPercent = 30, windowDurationMins = 300, resetsAt = resetA } }
        });
        Check(lastSnapshot?.Quota?.AccountKey == expectedA
            && lastSnapshot?.Quota?.Windows[0].BurnRatePctPerHour == 60.0,
            "Bridge preserves burn rate across polls for same workspace + userId");

        // Same Team workspace (wsUuidA), DIFFERENT member seat (user-shared-002): must NOT collide!
        clock.Advance(300);
        bridge.Tick(clock.Now);
        Reply(new
        {
            account = new { type = "chatgpt", email = "seat2.private@example.test", planType = "team", workspaceName = "PrivateTeamA" },
            userId = "user-shared-002",
            workspaceRouting = new { chatgptAccountId = wsUuidA }
        });
        Reply(new
        {
            accountId = wsUuidA,
            rateLimits = new { limitId = "codex", planType = "team", primary = new { usedPercent = 5, windowDurationMins = 300, resetsAt = resetA + 3600 } }
        });
        var expectedASeat2 = Bridge.ComputeCompositeAccountKey(wsUuidA, "user-shared-002");
        Check(lastSnapshot?.Quota?.AccountKey == expectedASeat2
            && expectedASeat2 != expectedA
            && lastSnapshot?.Quota?.LegacyAccountKey == expectedLegacyA
            && lastSnapshot?.Quota?.Windows[0].BurnRatePctPerHour is null
            && rawPayloads.All(p =>
                !p.Contains("seat2.private", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("user-shared-002", StringComparison.OrdinalIgnoreCase)),
            "Bridge distinguishes two member seats inside the SAME ChatGPT Team workspace without rateLimits.accountId overwrite");

        // Same userId switching to Team B (different chatgptAccountId) resets burn rate cleanly
        clock.Advance(300);
        bridge.Tick(clock.Now);
        Reply(new
        {
            account = new { type = "chatgpt", email = "dev.private@example.test", planType = "team", workspaceName = "PrivateTeamB" },
            userId = "user-shared-001",
            workspaceRouting = new { chatgptAccountId = wsUuidB }
        });
        Reply(new
        {
            accountId = wsUuidB,
            rateLimits = new { limitId = "codex", planType = "team", primary = new { usedPercent = 40, windowDurationMins = 300, resetsAt = resetA } }
        });
        Check(lastSnapshot?.Quota?.AccountKey == Bridge.ComputeCompositeAccountKey(wsUuidB, "user-shared-001")
            && lastSnapshot?.Quota?.LegacyAccountKey == Bridge.ComputeOpaqueAccountKey(wsUuidB)
            && lastSnapshot?.Quota?.Windows[0].BurnRatePctPerHour is null,
            "Bridge distinguishes two Team workspaces sharing the same userId via composite workspace+user key");

        // 2. First retry error marks ShouldRecycleOnRefresh=true; second consecutive retry error marks NeedsReconnect=true
        clock.Advance(300);
        bridge.Tick(clock.Now);
        Reply(new { account = new { type = "chatgpt", planType = "team" }, workspaceRouting = new { chatgptAccountId = wsUuidB } });
        Error(-32000);
        Check(statuses.Last() == "retry" && bridge.ShouldRecycleOnRefresh && !bridge.NeedsReconnect,
            "Bridge first rateLimits error arms ShouldRecycleOnRefresh without immediate background kill");

        clock.Advance(300);
        bridge.Tick(clock.Now);
        Error(-32000);
        Check(statuses.Last() == "retry" && bridge.ShouldRecycleOnRefresh && bridge.NeedsReconnect,
            "Bridge second consecutive retry error arms automatic NeedsReconnect");

        // Recovery Publish clears NeedsReconnect and ShouldRecycleOnRefresh
        bridge.Refresh(clock.Now);
        Reply(new { account = new { type = "chatgpt", planType = "team" }, workspaceRouting = new { chatgptAccountId = wsUuidB } });
        Reply(new { accountId = wsUuidB, rateLimits = new { limitId = "codex", planType = "team", primary = new { usedPercent = 10, windowDurationMins = 300, resetsAt = resetA } } });
        Check(!bridge.ShouldRecycleOnRefresh && !bridge.NeedsReconnect,
            "Bridge successful Publish clears ShouldRecycleOnRefresh and NeedsReconnect");

        // 3. 401 on account/rateLimits/read after account/read succeeded signals stale token -> immediate NeedsReconnect
        bridge.Refresh(clock.Now);
        Reply(new { account = new { type = "chatgpt", planType = "team" }, workspaceRouting = new { chatgptAccountId = wsUuidB } });
        Error(401);
        Check(statuses.Last() == "login" && bridge.ShouldRecycleOnRefresh && bridge.NeedsReconnect,
            "Bridge 401 on rateLimits/read after account/read arms NeedsReconnect for stale token");

        // 4. Genuine logout (account: null) arms ShouldRecycleOnRefresh but does NOT auto-loop NeedsReconnect
        bridge.Refresh(clock.Now);
        Reply(new { account = (object?)null });
        Check(statuses.Last() == "login" && bridge.ShouldRecycleOnRefresh && !bridge.NeedsReconnect,
            "Bridge genuine logout keeps NeedsReconnect=false while allowing manual refresh recycle");
    }

    private static void SingleAccountStandbyUxTests(string dataDir)
    {
        var t0 = DateTimeOffset.Parse("2026-12-24T09:00:00Z");
        var store = new CodexAccountStore(dataDir);
        var keyA = store.RecordLiveSnapshot(
            "aaaa1111aaaa1111",
            "team",
            [
                new("primary", 300, 0.0, t0.AddHours(2)),
                new("secondary", 10080, 39.0, t0.AddDays(4)),
            ],
            t0,
            out _);

        // Reload from disk simulating app restart before live sync arrives
        var reloaded = new CodexAccountStore(dataDir);
        var singleSnap = reloaded.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(5));
        Check(singleSnap.VisibleAccounts.Count == 1
            && singleSnap.ActiveAccountKey == keyA
            && singleSnap.ActiveAccount is { IsActive: true, IsCachedStandby: false }
            && reloaded.ComputeNextStandbyResetDelay(t0.AddMinutes(5)) is null,
            "Single persisted account after restart is not falsely flagged as IsCachedStandby");

        // Add second account -> first becomes Standby, second is Active
        var keyB = reloaded.RecordLiveSnapshot(
            "bbbb2222bbbb2222",
            "team",
            [
                new("primary", 300, 0.0, t0.AddHours(1)),
                new("secondary", 10080, 36.0, t0.AddDays(5)),
            ],
            t0.AddMinutes(6),
            out _);
        var twoSnap = reloaded.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(7));
        Check(twoSnap.VisibleAccounts.Count == 2
            && twoSnap.ActiveAccountKey == keyB
            && twoSnap.VisibleAccounts.Single(a => a.AccountKey == keyB) is { IsActive: true, IsCachedStandby: false }
            && twoSnap.VisibleAccounts.Single(a => a.AccountKey == keyA) is { IsActive: false, IsCachedStandby: true },
            "Two accounts cleanly distinguish active (IsCachedStandby=false) and standby (IsCachedStandby=true)");
    }

    private static void BuiltinPackageUpgradeMigrationTests(string root)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;

        // 1. Fresh user (no grant file) stays ungranted
        var freshRoot = Path.Combine(root, "fresh");
        Directory.CreateDirectory(freshRoot);
        var freshPkg = new CodexPackage(freshRoot);
        Check(!freshPkg.Granted && !freshPkg.HasPriorBuiltinGrant(), "Fresh install has no grant and no prior built-in grant");
        using (var mon = new CodexMonitor(dispatcher, new PluginStateStore(), freshRoot, () => { },
            codexSessionsDir: Path.Combine(freshRoot, "sessions"),
            codexAuthDir: Path.Combine(freshRoot, "missing-auth")))
        {
            mon.FindClientForTest = () => null;
            mon.Start(confirmed: false);
            Check(!mon.Enabled && !freshPkg.Granted, "Fresh ungranted user stays disabled on Start()");
        }

        // 2. Revoked user stays ungranted
        var revokedRoot = Path.Combine(root, "revoked");
        Directory.CreateDirectory(revokedRoot);
        var revokedPkg = new CodexPackage(revokedRoot);
        revokedPkg.Install();
        using (var mon = new CodexMonitor(dispatcher, new PluginStateStore(), revokedRoot, () => { },
            codexSessionsDir: Path.Combine(revokedRoot, "sessions"),
            codexAuthDir: Path.Combine(revokedRoot, "missing-auth")))
        {
            mon.FindClientForTest = () => null;
            mon.Disable(uninstall: false);
            Check(!revokedPkg.Granted && !revokedPkg.HasPriorBuiltinGrant(), "Revoked grant is not treated as upgradeable");
            mon.Start(confirmed: false);
            Check(!mon.Enabled && !revokedPkg.Granted, "Revoked user remains disabled on Start()");
        }

        // 3. Foreign-source grant or malformed digest is NOT upgraded
        var foreignRoot = Path.Combine(root, "foreign");
        Directory.CreateDirectory(foreignRoot);
        var oldDigest = new string('A', 64);
        var grantsStore = new PluginGrantStore(foreignRoot);
        grantsStore.SetGranted(CodexPackage.Id, "community:untrusted", oldDigest, true);
        var foreignPkg = new CodexPackage(foreignRoot);
        Check(!foreignPkg.Granted && !foreignPkg.HasPriorBuiltinGrant(), "Foreign-source grant rejected for built-in upgrade");

        grantsStore.SetGranted(CodexPackage.Id, CodexPackage.Origin, "short-not-sha256", true);
        Check(!foreignPkg.HasPriorBuiltinGrant(), "Non-SHA256 digest rejected for built-in upgrade");

        // 4. Prior built-in grant on old digest seamlessly upgrades to new embedded Shima.CodexQuota.exe
        var upgradeRoot = Path.Combine(root, "upgrade-ok");
        Directory.CreateDirectory(upgradeRoot);
        var upgradePkg = new CodexPackage(upgradeRoot);
        Directory.CreateDirectory(upgradePkg.Package);
        Directory.CreateDirectory(upgradePkg.Data);
        File.WriteAllBytes(upgradePkg.Executable, Encoding.UTF8.GetBytes("stale-previous-version-exe"));
        File.WriteAllText(Path.Combine(upgradePkg.Package, "shima-plugin.json"), "{}");
        new PluginGrantStore(upgradeRoot).SetGranted(CodexPackage.Id, CodexPackage.Origin, oldDigest, true);
        upgradePkg.SetRight(true);
        Check(!upgradePkg.Granted && upgradePkg.HasPriorBuiltinGrant(),
            "Prior built-in grant on old digest detected as upgradeable");

        using (var mon = new CodexMonitor(dispatcher, new PluginStateStore(), upgradeRoot, () => { },
            codexSessionsDir: Path.Combine(upgradeRoot, "sessions"),
            codexAuthDir: Path.Combine(upgradeRoot, "missing-auth")))
        {
            mon.FindClientForTest = () => null;
            mon.Start(confirmed: false);
            Check(mon.Enabled && upgradePkg.Granted && mon.IsRightForTest,
                "Built-in companion upgrade reinstalls embedded exe, migrates grant digest, and preserves right pin");
            using (upgradePkg.Pin())
                Check(true, "Upgraded on-disk Shima.CodexQuota.exe passes Pin() SHA-256 verification");
        }

        // 5. Injected side file inside Package blocks upgrade and refuses to migrate grant
        var tamperRoot = Path.Combine(root, "upgrade-tamper");
        Directory.CreateDirectory(tamperRoot);
        var tamperPkg = new CodexPackage(tamperRoot);
        Directory.CreateDirectory(tamperPkg.Package);
        Directory.CreateDirectory(tamperPkg.Data);
        File.WriteAllBytes(tamperPkg.Executable, Encoding.UTF8.GetBytes("stale-exe"));
        File.WriteAllText(Path.Combine(tamperPkg.Package, "shima-plugin.json"), "{}");
        File.WriteAllText(Path.Combine(tamperPkg.Package, "Shima.CodexQuota.exe.config"), "<configuration/>");
        new PluginGrantStore(tamperRoot).SetGranted(CodexPackage.Id, CodexPackage.Origin, oldDigest, true);

        using (var mon = new CodexMonitor(dispatcher, new PluginStateStore(), tamperRoot, () => { },
            codexSessionsDir: Path.Combine(tamperRoot, "sessions"),
            codexAuthDir: Path.Combine(tamperRoot, "missing-auth")))
        {
            mon.FindClientForTest = () => null;
            mon.Start(confirmed: false);
            Check(!mon.Enabled && !tamperPkg.Granted && mon.DerivedStatus == QuotaStatus.Failed,
                "Injected side file inside Package blocks built-in upgrade without migrating grant");
        }
    }

    private static void MonitorAuthSwitchAndSuspendTests(string root)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var authDir = Path.Combine(root, "dot-codex");
        var sessionsDir = Path.Combine(root, "sessions");
        var stateFile = Path.Combine(root, "worker-count.txt");
        Directory.CreateDirectory(authDir);
        Directory.CreateDirectory(sessionsDir);

        var authPath = Path.Combine(authDir, "auth.json");
        File.WriteAllText(authPath, """{"synthetic":1}""");
        File.SetLastWriteTimeUtc(authPath, DateTime.UtcNow.AddMinutes(-5));

        var store = new PluginStateStore();
        var telemetryChanges = 0;
        var removedDuringReconnect = false;

        using var monitor = new CodexMonitor(
            dispatcher,
            store,
            root,
            updated: () => { },
            codexSessionsDir: sessionsDir,
            isExternalCodexAlive: () => false,
            codexAuthDir: authDir,
            authDebounceInterval: TimeSpan.FromMilliseconds(180));

        monitor.CodexTelemetryChanged += () => telemetryChanges++;
        monitor.FindClientForTest = () => "synthetic-codex";
        monitor.SpawnCompanionForTest = _ => new TestCompanionProcess($"--codex-switch-worker auth-switch \"{stateFile}\"");

        monitor.Start(confirmed: true);
        Check(monitor.Enabled && monitor.IsAuthWatcherActiveForTest,
            "CodexMonitor Start arms metadata-only auth.json watcher");

        // Wait for Launch #1: Account A (seq=2) + status="retry"
        Until(() => monitor.AccountStoreForTest.TotalCount == 1
            && monitor.DerivedStatus == QuotaStatus.Failed
            && store.Find(CodexPackage.Id)?.Snapshot?.Seq == 2,
            "Launch #1 records Account A (seq=2) and surfaces retry error");

        var snapBefore = monitor.GetCodexParitySnapshot();
        var acctAKey = snapBefore.ActiveAccountKey!;
        var genAfterLaunch1 = monitor.LaunchGenerationForTest;

        monitor.HideCodexAccount(acctAKey);
        var hidden = store.Find(CodexPackage.Id)!;
        var hiddenCard = CodexQuotaModelBuilder.BuildCard(hidden, DateTimeOffset.UtcNow, monitor.GetCodexParitySnapshot());
        Check(hidden.Snapshot is null && hidden.EffectiveObservedAt is null
            && hiddenCard.Windows.IsEmpty && string.IsNullOrEmpty(hiddenCard.PlanType),
            "Hiding the only account removes its quota, plan, and split from the plugin view");
        monitor.LanguageChanged();
        Check(store.Find(CodexPackage.Id) is { Snapshot: null },
            "Republishing the hidden account keeps the plugin enabled without exposing quota");
        monitor.UnhideCodexAccount(acctAKey);
        Check(store.Find(CodexPackage.Id)?.Snapshot?.Seq == 2 && monitor.LaunchGenerationForTest == genAfterLaunch1,
            "Unhiding the live account restores the snapshot without reconnecting");

        // Track whether CodexPackage.Id is ever destructively removed during auth.json reconnect
        store.Changed += id =>
        {
            if (id == CodexPackage.Id && store.Find(CodexPackage.Id) is null)
                removedDuringReconnect = true;
        };

        // Simulate Codex Desktop atomic account switch (burst write + atomic temp rename)
        var tmpAuth = Path.Combine(authDir, "auth.json.tmp");
        File.WriteAllText(tmpAuth, """{"synthetic":2}""");
        File.Move(tmpAuth, authPath, overwrite: true);
        File.SetLastWriteTimeUtc(authPath, DateTime.UtcNow.AddMinutes(-2));

        // Wait for debounced reconnect & Launch #2 emitting Account B with seq=1!
        Until(() => monitor.AccountStoreForTest.TotalCount == 2
            && store.Find(CodexPackage.Id)?.Snapshot?.Seq == 1
            && monitor.DerivedStatus == QuotaStatus.Exhausted,
            "auth.json atomic switch triggers debounced reconnect and accepts fresh seq=1 Account B");

        var snapAfterSwitch = monitor.GetCodexParitySnapshot();
        var acctBKey = snapAfterSwitch.ActiveAccountKey!;
        Check(!removedDuringReconnect
            && monitor.LaunchGenerationForTest > genAfterLaunch1
            && snapAfterSwitch.VisibleAccounts.Count == 2
            && acctBKey != acctAKey
            && snapAfterSwitch.ActiveAccount is { AccountKey: var ak, IsActive: true, IsCachedStandby: false } && ak == acctBKey
            && snapAfterSwitch.VisibleAccounts.Single(a => a.AccountKey == acctAKey) is { IsActive: false, IsCachedStandby: true }
            && snapAfterSwitch.ActiveAccount.Windows[1].RemainingPercent == 36.0
            && snapAfterSwitch.VisibleAccounts.Single(a => a.AccountKey == acctAKey).Windows[1].RemainingPercent == 39.0
            && telemetryChanges >= 2,
            "Account switch preserves Account A as Standby (39%), promotes Account B as Active (36%), and avoids destructive store clear");

        monitor.HideCodexAccount(acctBKey);
        var standbyView = store.Find(CodexPackage.Id)!;
        var promoted = CodexQuotaModelBuilder.BuildCard(standbyView, DateTimeOffset.UtcNow, monitor.GetCodexParitySnapshot());
        Check(standbyView.Snapshot is null && promoted.IsStandbyView && promoted.ViewedAccountKey == acctAKey
            && promoted.Windows[1].RemainingPercent == 39.0,
            "Hiding a live account clears its split and promotes only the visible standby quota");
        monitor.RestoreAllHiddenCodexAccounts();
        Check(store.Find(CodexPackage.Id)?.Snapshot?.Quota?.Windows[1].RemainingPercent == 36.0,
            "Restoring all accounts publishes the current quota again");

        // Suspend(true) disarms auth watcher and debounce timer (0% idle CPU)
        var genBeforeSuspend = monitor.LaunchGenerationForTest;
        monitor.Suspend(true);
        Check(!monitor.IsAuthWatcherActiveForTest && !monitor.IsAuthDebounceRunningForTest,
            "Suspend(true) disarms auth.json watcher and debounce timer");

        // Modify auth.json while suspended -> must NOT trigger launch while suspended
        File.WriteAllText(authPath, """{"synthetic":3}""");
        File.SetLastWriteTimeUtc(authPath, DateTime.UtcNow);
        var waitSuspended = Stopwatch.StartNew();
        while (waitSuspended.ElapsedMilliseconds < 320)
        {
            Drain();
            Thread.Sleep(15);
        }
        Check(monitor.LaunchGenerationForTest == genBeforeSuspend && !monitor.IsAuthDebounceRunningForTest,
            "auth.json change while suspended causes zero timer or launch activity");

        // Suspend(false) re-arms watcher AND detects auth.json changed while suspended -> launches Account C!
        monitor.Suspend(false);
        Check(monitor.IsAuthWatcherActiveForTest, "Suspend(false) re-arms auth.json watcher");
        Until(() => monitor.AccountStoreForTest.TotalCount == 3
            && monitor.LaunchGenerationForTest > genBeforeSuspend
            && monitor.DerivedStatus == QuotaStatus.Ok,
            "Suspend(false) detects auth.json update made while suspended and picks up Account C");

        monitor.Disable(uninstall: true);
        Check(!monitor.IsAuthWatcherActiveForTest && !monitor.IsAuthDebounceRunningForTest,
            "Disable/Stop cleanly disarms auth.json watcher and debounce timer");
    }

    private static void MonitorRetryRecycleTests(string root)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var authDir = Path.Combine(root, "missing-dot-codex"); // intentionally missing to verify graceful handling
        var sessionsDir = Path.Combine(root, "sessions");
        var stateFile = Path.Combine(root, "retry-count.txt");
        Directory.CreateDirectory(sessionsDir);

        var store = new PluginStateStore();
        using var monitor = new CodexMonitor(
            dispatcher,
            store,
            root,
            updated: () => { },
            codexSessionsDir: sessionsDir,
            isExternalCodexAlive: () => false,
            codexAuthDir: authDir,
            authDebounceInterval: TimeSpan.FromMilliseconds(150));

        monitor.FindClientForTest = () => "synthetic-codex";
        monitor.SpawnCompanionForTest = _ => new TestCompanionProcess($"--codex-switch-worker retry-recycle \"{stateFile}\"");

        monitor.Start(confirmed: true);
        Check(monitor.Enabled && !monitor.IsAuthWatcherActiveForTest,
            "Missing .codex directory handled gracefully without throwing on Start()");

        // Launch #1 emits Account A then enters "retry"
        Until(() => monitor.DerivedStatus == QuotaStatus.Failed && store.Find(CodexPackage.Id)?.Snapshot != null,
            "Retry test Launch #1 enters retry status");
        var gen1 = monitor.LaunchGenerationForTest;

        // Retry() on "retry" recycles transport -> Launch #2 emits "login"
        monitor.Retry();
        Until(() => monitor.LaunchGenerationForTest > gen1 && monitor.Status == Loc.Pick("Sign in to the Codex client", "尚未登录，请回到 Codex 客户端登录"),
            "Retry() when status==retry recycles transport to fresh session (Launch #2 -> login)");
        var gen2 = monitor.LaunchGenerationForTest;

        // Retry() on "login" recycles transport -> Launch #3 emits "unsupported"
        monitor.Retry();
        Until(() => monitor.LaunchGenerationForTest > gen2 && monitor.Status == Loc.Pick("Quota unavailable for this account", "当前账户不提供限额"),
            "Retry() when status==login recycles transport to fresh session (Launch #3 -> unsupported)");
        var gen3 = monitor.LaunchGenerationForTest;

        // Retry() on "unsupported" recycles transport -> Launch #4 emits healthy Account D (77%)
        monitor.Retry();
        Until(() => monitor.LaunchGenerationForTest > gen3
            && monitor.DerivedStatus == QuotaStatus.Ok
            && store.Find(CodexPackage.Id)?.Snapshot?.Quota?.Windows[0].RemainingPercent == 77.0,
            "Retry() when status==unsupported recycles transport and recovers to healthy Account D (77%)");
        var gen4 = monitor.LaunchGenerationForTest;

        // Retry() when healthy and auth unchanged uses in-place Refresh() without killing transport
        monitor.Retry();
        Until(() => store.Find(CodexPackage.Id)?.Snapshot?.Quota?.Windows[0].RemainingPercent == 76.0,
            "Retry() when healthy resamples in-place via action.invoke(refresh)");
        Check(monitor.LaunchGenerationForTest == gen4,
            "Healthy in-place Retry() preserves launch generation without unnecessary restart");

        monitor.Disable(uninstall: true);
    }

    private sealed class ClockStubProvider : IIslandProvider
    {
        public string Id => "clock";
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        public void Emit(IslandActivity? activity) => ActivityChanged?.Invoke(activity);
    }

    private static void MonitorLogoutKeepsOpenCardAndToolbarClickTests(string root)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;

        // Part A: Logging out of Codex while Codex card is open must NOT remove codex-quota from PluginStateStore,
        // must NOT rebuild the toolbar, must NOT close the open Codex card, and must NOT redundantly recycle the
        // healthy companion when auth.json is deleted after status=="login" is already reported.
        var partARoot = Path.Combine(root, "logout-open-card");
        var authDirA = Path.Combine(partARoot, "dot-codex");
        var sessionsDirA = Path.Combine(partARoot, "sessions");
        var stateFileA = Path.Combine(partARoot, "worker-count.txt");
        Directory.CreateDirectory(authDirA);
        Directory.CreateDirectory(sessionsDirA);
        var authPathA = Path.Combine(authDirA, "auth.json");
        File.WriteAllText(authPathA, """{"synthetic":"acctA"}""");
        File.SetLastWriteTimeUtc(authPathA, DateTime.UtcNow.AddMinutes(-5));

        using (var scheduler = new ActivityScheduler())
        using (var host = new PluginHost(
            dispatcher,
            partARoot,
            codexSessionsDir: sessionsDirA,
            codexAuthDir: authDirA,
            codexAuthDebounceInterval: TimeSpan.FromMilliseconds(160)))
        {
            var clock = new ClockStubProvider();
            scheduler.Register(clock);
            var cfg = new AppConfig { PersistencePathOverride = Path.Combine(partARoot, "config.json") };
            var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

            try
            {
                island.BindScheduler(scheduler);
                island.BindPluginGroupingPredicate(cfg.IsPluginGroupedInToolbar);
                island.AttachPlugins(host);
                island.Show();
                island.SetAgyRunningForTest(false);
                island.SetDotMode(false);
                clock.Emit(new IslandActivity { Id = "clock:now", ProviderId = "clock", Title = "12:00", MainSlotWeight = IslandSlotWeights.ClockFallback });

                string ComputeSig()
                {
                    var dedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
                    var hasGrouped = host.Store.Enabled.Any(v => cfg.IsPluginGroupedInToolbar(v.Id));
                    return (hasGrouped ? "G1" : "G0") + "|" + string.Join(",", dedicated.Select(d => d.PluginId));
                }

                var toolbarRebuilds = 0;
                var lastSig = string.Empty;
                void RebindToolbar()
                {
                    var dedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
                    var hasGrouped = host.Store.Enabled.Any(v => cfg.IsPluginGroupedInToolbar(v.Id));
                    lastSig = ComputeSig();
                    var ids = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: false, hasActiveStandalonePlugins: hasGrouped, dedicatedPlugins: dedicated);
                    var views = new List<IslandView>();
                    foreach (var id in ids)
                    {
                        if (App.ToolbarCatalog.TryExtractPluginId(id, out var pid))
                            views.Add(App.ToolbarCatalog.CreateDedicatedView(dedicated.Single(d => d.PluginId == pid)));
                        else
                            views.Add(new IslandView("\uE823", id, id, () => null));
                    }
                    island.BindViews(views);
                    toolbarRebuilds++;
                }

                host.Monitor.FindClientForTest = () => "synthetic-codex";
                host.Monitor.SpawnCompanionForTest = _ => new TestCompanionProcess($"--codex-switch-worker logout-with-open-card \"{stateFileA}\"");
                host.Monitor.Start(confirmed: true);

                Until(() => host.Store.Find(CodexPackage.Id)?.Snapshot?.Quota?.Windows[0].RemainingPercent == 42.0,
                    "Logout UI test: Launch #1 published live Account A (42%)");

                RebindToolbar();
                toolbarRebuilds = 0;

                var storeRemovals = 0;
                host.Store.Changed += id =>
                {
                    if (id == CodexPackage.Id && host.Store.Find(CodexPackage.Id) is null)
                        storeRemovals++;
                    var nextSig = ComputeSig();
                    if (!string.Equals(nextSig, lastSig, StringComparison.Ordinal))
                        RebindToolbar();
                };

                // Open Codex compact peek from dedicated toolbar tile, then expand full Codex card
                Check(island.ClickToolbarViewForTest("plugin:codex-quota") && island.PluginPeekActive,
                    "Logout UI test: dedicated toolbar tile opens Codex peek");
                island.ToggleExpanded();
                Drain();
                Check(island.PluginCardOpen && island.SelectedPluginIdForTest == CodexPackage.Id,
                    "Logout UI test: Codex expanded card is open before logout");

                var genBeforeLogout = host.Monitor.LaunchGenerationForTest;

                // Simulate real Codex logout: companion emits state.clear + state.status("login") AND auth.json is deleted
                host.Monitor.Retry();
                File.Delete(authPathA);

                Until(() => host.Monitor.Status == Loc.Pick("Sign in to the Codex client", "尚未登录，请回到 Codex 客户端登录")
                    && host.Store.Find(CodexPackage.Id)?.Snapshot is null,
                    "Logout UI test: monitor transitioned to LoginRequired status");

                // Wait well past authDebounceInterval (160ms) to ensure auth.json deletion does not tear down card or respawn companion
                var settle = Stopwatch.StartNew();
                while (settle.ElapsedMilliseconds < 420)
                {
                    Drain();
                    Thread.Sleep(15);
                }

                Check(storeRemovals == 0
                    && toolbarRebuilds == 0
                    && island.PluginCardOpen
                    && island.SelectedPluginIdForTest == CodexPackage.Id
                    && island.ActiveCodexCardForTest?.CurrentModel?.State == CodexQuotaStateKind.LoginRequired
                    && host.Monitor.LaunchGenerationForTest == genBeforeLogout,
                    $"Logout UI test: open Codex card stays open in LoginRequired with 0 store removals ({storeRemovals}), 0 toolbar rebuilds ({toolbarRebuilds}), and no redundant companion recycle");

                // Now simulate signing back into Codex (recreating auth.json) -> automatic reconnect restores live Account B (88%)
                File.WriteAllText(authPathA, """{"synthetic":"acctB"}""");
                File.SetLastWriteTimeUtc(authPathA, DateTime.UtcNow);

                Until(() => host.Monitor.LaunchGenerationForTest > genBeforeLogout
                    && host.Store.Find(CodexPackage.Id)?.Snapshot?.Quota?.Windows[0].RemainingPercent == 88.0,
                    "Logout UI test: re-login creating auth.json recycles companion and restores Account B (88%)");
                Drain();
                Check(storeRemovals == 0
                    && toolbarRebuilds == 0
                    && island.PluginCardOpen
                    && island.SelectedPluginIdForTest == CodexPackage.Id
                    && host.Monitor.AccountStoreForTest.TotalCount == 2,
                    "Logout UI test: re-login keeps Codex card open smoothly with 0 store removals and 0 toolbar rebuilds");

                // Part C: Transient transport failure while enabled keeps codex-quota in store with retry status
                host.Monitor.SimulateFailureForTest(RpcFault.Exit);
                Drain();
                Check(storeRemovals == 0
                    && toolbarRebuilds == 0
                    && host.Store.Find(CodexPackage.Id) is not null
                    && host.Monitor.DerivedStatus == QuotaStatus.Failed
                    && island.PluginCardOpen,
                    "Logout UI test: transient RpcFault.Exit preserves store entry and open Codex card in retry state");

                // Explicit Disable() MUST remove codex-quota from store and close the card cleanly
                host.Monitor.Disable(uninstall: true);
                Drain();
                Check(host.Store.Find(CodexPackage.Id) is null && !island.PluginCardOpen,
                    "Logout UI test: explicit Disable() removes codex-quota from store and closes card");
            }
            finally
            {
                island.Close();
            }
        }

        // Part B: Clicking the dedicated Codex toolbar button while logged out must stay open even when
        // NotifyCodexVisibility(true) -> lifecycle.cadence(active:true) causes the companion to re-emit
        // state.clear + state.status("login") (fixes "codex额度点不开了").
        var partBRoot = Path.Combine(root, "logged-out-toolbar-click");
        var authDirB = Path.Combine(partBRoot, "dot-codex");
        var sessionsDirB = Path.Combine(partBRoot, "sessions");
        var stateFileB = Path.Combine(partBRoot, "worker-count.txt");
        Directory.CreateDirectory(authDirB);
        Directory.CreateDirectory(sessionsDirB);

        using (var scheduler = new ActivityScheduler())
        using (var host = new PluginHost(
            dispatcher,
            partBRoot,
            codexSessionsDir: sessionsDirB,
            codexAuthDir: authDirB,
            codexAuthDebounceInterval: TimeSpan.FromMilliseconds(160)))
        {
            var clock = new ClockStubProvider();
            scheduler.Register(clock);
            var cfg = new AppConfig { PersistencePathOverride = Path.Combine(partBRoot, "config.json") };
            var island = new IslandWindow { ShowActivated = false, Opacity = 0 };

            try
            {
                island.BindScheduler(scheduler);
                island.BindPluginGroupingPredicate(cfg.IsPluginGroupedInToolbar);
                island.AttachPlugins(host);
                island.Show();
                island.SetAgyRunningForTest(false);
                island.SetDotMode(false);
                clock.Emit(new IslandActivity { Id = "clock:now", ProviderId = "clock", Title = "12:00", MainSlotWeight = IslandSlotWeights.ClockFallback });

                host.Monitor.FindClientForTest = () => "synthetic-codex";
                host.Monitor.SpawnCompanionForTest = _ => new TestCompanionProcess($"--codex-switch-worker logged-out-open-from-toolbar \"{stateFileB}\"");
                host.Monitor.Start(confirmed: true);

                Until(() => host.Monitor.Status == Loc.Pick("Sign in to the Codex client", "尚未登录，请回到 Codex 客户端登录")
                    && host.Store.Find(CodexPackage.Id) is not null,
                    "Logged-out click test: companion booted in LoginRequired state");

                var dedicated = App.ToolbarCatalog.BuildDedicatedDescriptors(cfg, host.Store);
                var ids = App.ResolveToolbarViewIds(cfg, hasLocalAgyInstall: false, hasActiveStandalonePlugins: false, dedicatedPlugins: dedicated);
                var views = ids.Select(id => App.ToolbarCatalog.TryExtractPluginId(id, out var pid)
                    ? App.ToolbarCatalog.CreateDedicatedView(dedicated.Single(d => d.PluginId == pid))
                    : new IslandView("\uE823", id, id, () => null)).ToList();
                island.BindViews(views);

                var storeRemovals = 0;
                host.Store.Changed += id =>
                {
                    if (id == CodexPackage.Id && host.Store.Find(CodexPackage.Id) is null)
                        storeRemovals++;
                };

                // Click dedicated Codex toolbar tile while logged out
                Check(island.ClickToolbarViewForTest("plugin:codex-quota"),
                    "Logged-out click test: clicking plugin:codex-quota succeeds");

                // Pump dispatcher while companion handles lifecycle.cadence(active:true) and replies state.clear + state.status("login")
                var settle = Stopwatch.StartNew();
                while (settle.ElapsedMilliseconds < 400)
                {
                    Drain();
                    Thread.Sleep(15);
                }

                Check(storeRemovals == 0
                    && island.PluginPeekActive
                    && island.PluginPeekIdForTest == CodexPackage.Id
                    && island.LockedViewIdForTest == "plugin:codex-quota",
                    $"Logged-out click test: Codex peek stays open after cadence login reply (removals={storeRemovals}, peek={island.PluginPeekActive})");

                // Click peek pill -> full Codex card opens and stays open in LoginRequired state
                island.ToggleExpanded();
                Drain();
                Check(island.PluginCardOpen
                    && island.SelectedPluginIdForTest == CodexPackage.Id
                    && island.ActiveCodexCardForTest?.CurrentModel?.State == CodexQuotaStateKind.LoginRequired,
                    "Logged-out click test: clicking Codex peek expands card cleanly in LoginRequired state");

                host.Monitor.Disable(uninstall: true);
            }
            finally
            {
                island.Close();
            }
        }
    }

    private static void RealCompanionAppServerRecycleTests(string root)
    {
        Directory.CreateDirectory(root);
        var pkg = new CodexPackage(root);
        pkg.Install();

        var stateFile = Path.Combine(root, "fake-app-server-spawns.txt");
        var startInfo = new ProcessStartInfo(pkg.Executable, "\"" + Environment.ProcessPath! + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        startInfo.Environment[FakeAppServerEnvVar] = stateFile;

        using var proc = Process.Start(startInfo)!;
        try
        {
            _ = Task.Run(() => { try { proc.StandardError.BaseStream.CopyTo(Stream.Null); } catch { } });

            var lines = new System.Collections.Concurrent.BlockingCollection<string>();
            _ = Task.Run(() =>
            {
                try
                {
                    while (proc.StandardOutput.ReadLine() is { } l) lines.Add(l);
                }
                catch { }
                finally { lines.CompleteAdding(); }
            });

            void Send(object msg)
            {
                proc.StandardInput.WriteLine(JsonSerializer.Serialize(msg));
                proc.StandardInput.Flush();
            }

            JsonDocument WaitFor(Func<JsonElement, bool> predicate, string label, int timeoutMs = 15000)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    var rem = Math.Max(10, timeoutMs - (int)sw.ElapsedMilliseconds);
                    if (!lines.TryTake(out var raw, Math.Min(250, rem))) continue;
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var doc = JsonDocument.Parse(raw);
                    if (predicate(doc.RootElement))
                    {
                        Check(true, label);
                        return doc;
                    }
                    doc.Dispose();
                }
                throw new TimeoutException(label);
            }

            // 1. SEP initialize handshake with REAL Shima.CodexQuota.exe
            Send(new
            {
                jsonrpc = "2.0",
                id = "h1",
                method = "initialize",
                @params = new
                {
                    protocolMajors = new[] { 1 },
                    slots = new[] { "right_split", "expanded_card", "transient_notice" },
                    blocks = new[] { "header", "progress_bar", "text", "actions" },
                    actions = new[] { "invoke" },
                    suspended = false,
                    active = true,
                    language = "en"
                }
            });
            using (var _ = WaitFor(el => el.TryGetProperty("id", out var id) && id.ValueEquals("h1"),
                "Real Shima.CodexQuota.exe completed SEP initialize")) { }

            // 2. First poll succeeds with Account 1 (Seat Alpha in SharedTeam, 7d 39%)
            string key1;
            string? legacy1;
            using (var upsert1 = WaitFor(el => el.TryGetProperty("method", out var m) && m.ValueEquals("state.upsert"),
                "Real Shima.CodexQuota.exe published Account 1 from fake app-server #1"))
            {
                var snap1 = SepPayloadValidator.ParseSnapshot(
                    Encoding.UTF8.GetBytes(upsert1.RootElement.GetProperty("params").GetRawText()), Allowed);
                key1 = snap1.Quota?.AccountKey ?? "";
                legacy1 = snap1.Quota?.LegacyAccountKey;
                Check(snap1.Seq == 1 && snap1.Quota?.Windows[1].RemainingPercent == 39.0
                    && key1 == Bridge.ComputeCompositeAccountKey("11111111-aaaa-bbbb-cccc-000000000001", "user-alpha")
                    && legacy1 == Bridge.ComputeOpaqueAccountKey("11111111-aaaa-bbbb-cccc-000000000001"),
                    "Real companion Account 1 snapshot parsed with composite workspace+user key, legacyAccountKey, seq=1 and 7d=39%");
            }

            // 3. Trigger refresh on fake app-server #1 -> returns -32000 error -> companion emits state.status(retry)
            Send(new { jsonrpc = "2.0", id = "a1", method = "action.invoke", @params = new { actionId = "refresh" } });
            using (var _ = WaitFor(el => el.TryGetProperty("method", out var m) && m.ValueEquals("state.status")
                && el.GetProperty("params").GetProperty("code").ValueEquals("retry"),
                "Real Shima.CodexQuota.exe emitted retry when stale app-server #1 errored")) { }

            // 4. Next refresh sees ShouldRecycleOnRefresh==true -> recycles fake app-server (#2) -> publishes Seat Beta in SAME SharedTeam (7d 36%) with seq=2!
            Send(new { jsonrpc = "2.0", id = "a2", method = "action.invoke", @params = new { actionId = "refresh" } });
            using (var upsert2 = WaitFor(el => el.TryGetProperty("method", out var m) && m.ValueEquals("state.upsert"),
                "Real Shima.CodexQuota.exe recycled app-server on refresh after retry and published Account 2"))
            {
                var snap2 = SepPayloadValidator.ParseSnapshot(
                    Encoding.UTF8.GetBytes(upsert2.RootElement.GetProperty("params").GetRawText()), Allowed);
                var key2 = snap2.Quota?.AccountKey ?? "";
                var legacy2 = snap2.Quota?.LegacyAccountKey;
                var spawns = int.Parse(File.ReadAllText(stateFile).Trim());
                Check(spawns == 2 && snap2.Seq == 2
                    && key2 == Bridge.ComputeCompositeAccountKey("11111111-aaaa-bbbb-cccc-000000000001", "user-beta")
                    && key2 != key1
                    && legacy2 == legacy1
                    && snap2.Quota?.Windows[1].RemainingPercent == 36.0,
                    $"Real companion spawned fresh app-server #{spawns}, preserved monotonic seq={snap2.Seq}, and distinguished same-Team Seat Beta (7d=36%)");
            }
        }
        finally
        {
            try { proc.StandardInput.Close(); } catch { }
            try { if (!proc.WaitForExit(1000)) proc.Kill(entireProcessTree: true); } catch { }
        }
    }
}
