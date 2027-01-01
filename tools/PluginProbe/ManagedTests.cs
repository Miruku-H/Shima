using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text.Json;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Shima.CodexQuota;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static partial class ManagedProbe
{
    internal static void Tests(string root)
    {
        Loc.SetLanguage(UiLanguage.Zh);
        Reconnection();
        Mapping();
        BurnRateAndRecovery();
        Sampling();
        AdaptiveCadenceAndCoalescing();
        SepAccountKeyAndPlanTypeValidation();
        BridgeAccountKeyAndPlanTypePrivacy();
        CodexAccountStoreTests(Path.Combine(root, "codex-accounts"));
        CodexUsageReaderTests(Path.Combine(root, "codex-usage"));
        HostCodexParityWiringTests(Path.Combine(root, "codex-wiring"));
        HostSuspendAndCodexForeground(Path.Combine(root, "seam1-codex"));
        Storage(Path.Combine(root, "quota 子目录"));
        Transport();
        KillTest();
        Console.WriteLine("PASS Wave 2 · adapter / transport / grants / Job Object / codex-parity");
    }

    private static void Reconnection()
    {
        var retry = new ReconnectSchedule();
        var now = DateTimeOffset.UtcNow;
        Check(retry.Delay(now, false) == Timeout.Infinite, "missing client waits for intervention");
        foreach (int seconds in new[] { 30, 60, 120, 240, 300, 300 })
        {
            retry.Failed(now);
            Check(retry.Delay(now, false) == seconds * 1000 && retry.Delay(now.AddSeconds(seconds), false) == 0 &&
                retry.Delay(now.AddSeconds(seconds), true) == Timeout.Infinite, "reconnect deadline " + seconds);
        }
        retry.Connected();
        retry.Failed(now);
        Check(retry.Delay(now, false) == 30000, "successful recovery resets backoff");
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            new string('x', 2 * 1024 * 1024 + 1) + "\n{\"value\":\"" + new string('a', 100000) + "\"}\n"));
        Check(ServerInput.Read(stream, true)?.Element("value")?.Value.Length == 100000, "oversize discarded, next large frame read");
        stream.Position = 0;
        bool rejected = false;
        try { ServerInput.Read(stream, false); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "host frame cap preserved");
        var hits = new StdioJsonRpcTransport.ViolationWindow();
        Check(Enumerable.Range(0, 9).All(i => !hits.Hit(i)) && hits.Hit(1000) && !hits.Hit(61000),
            "violations accumulate across seconds and expire");
        Check(new PluginCircuit(TimeProvider.System).Record(RpcFault.Invalid), "invalid frame circuit opens");
    }

    private static XElement Read(object data)
    {
        using var reader = JsonReaderWriterFactory.CreateJsonReader(JsonSerializer.SerializeToUtf8Bytes(data),
            new XmlDictionaryReaderQuotas { MaxDepth = 16 });
        return XElement.Load(reader);
    }

    private static object Bucket(int? used, int mins = 300, long? reset = null, object? secondary = null,
        string id = "codex") => new { limitId = id, primary = new { usedPercent = used,
            windowDurationMins = mins, resetsAt = reset }, secondary };

    internal static PluginSnapshot CardFixture()
    {
        PluginSnapshot? sample = null;
        var quota = new Quota(false, (method, data) =>
        {
            if (method == "state.upsert")
                sample = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
        });
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var secondary = new { usedPercent = 39, windowDurationMins = 10080, resetsAt = now.ToUnixTimeSeconds() + 604800 };
        quota.Publish(Read(new { rateLimits = Bucket(26, 300, now.ToUnixTimeSeconds() + 1800, secondary) }), now);
        return sample ?? throw new InvalidDataException();
    }

    private static void Mapping()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var reset = now.ToUnixTimeSeconds() + 500;
        int lowAlerts = 0, recoveryAlerts = 0;
        PluginSnapshot? snapshot = null;
        var quota = new Quota(false, (method, data) =>
        {
            if (method == "notice.show")
            {
                var el = JsonSerializer.SerializeToElement(data);
                var kind = el.TryGetProperty("kind", out var k) ? k.GetString() : "low";
                if (kind == "recovered") recoveryAlerts++;
                else lowAlerts++;
            }
            if (method == "state.upsert")
                snapshot = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
        });
        bool Send(object bucket) => quota.Publish(Read(new { rateLimits = bucket }), now);
        var secondary = new { usedPercent = 39, windowDurationMins = 10080, resetsAt = reset + 600 };
        var multi = new { rateLimitsByLimitId = new { codex = Bucket(26, 300, reset, secondary), other = Bucket(99) },
            rateLimits = Bucket(80) };
        Check(quota.Publish(Read(multi), now) && snapshot?.RightSplit?.RingValue == .74 &&
            snapshot.Blocks.OfType<PluginProgress>().Last().Value == .61 &&
            snapshot.Summary == "5 小时剩余 74% · 7 天剩余 61%" && quota.NextReset == reset &&
            snapshot.Quota is { Status: QuotaStatus.Ok, IsSample: false, Windows.Length: 2 } &&
            snapshot.Quota.Windows[0].RemainingPercent == 74 &&
            snapshot.Quota.Windows[0].WindowMinutes == 300 &&
            snapshot.Quota.Windows[0].ResetsAtUtc == DateTimeOffset.FromUnixTimeSeconds(reset) &&
            snapshot.Quota.Windows[1].RemainingPercent == 61 &&
            snapshot.Quota.Windows[1].WindowMinutes == 10080 &&
            snapshot.Blocks.OfType<PluginProgress>().First().ValueText?.Contains(
                DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime().ToString("MM-dd HH:mm")) == true,
            "multi-bucket selection, structured quota, remaining fraction, durations and local reset");
        var fallback = new { rateLimitsByLimitId = (object?)null, rateLimits = new { limitId = "codex",
            primary = new { usedPercent = 26.5, windowDurationMins = 300.0 } } };
        Check(quota.Publish(Read(fallback), now) && snapshot?.RightSplit?.Text == "73.5%" &&
            snapshot.Summary.Contains("5 小时") && snapshot.Quota?.Windows.Single().RemainingPercent == 73.5,
            "null bucket fallback, fractional percentage");
        Check(!quota.Publish(Read(new { rateLimitsByLimitId = new { other = Bucket(90) }, rateLimits = Bucket(50) }), now)
            && !Send(Bucket(50, id: "other")), "no fallback across buckets");
        Check(Send(Bucket(100, 45)) && snapshot?.Summary.Contains("45 分钟剩余 0% · 已用完") == true &&
            snapshot.Blocks.OfType<PluginProgress>().Count() == 1 &&
            snapshot.Quota is { Status: QuotaStatus.Exhausted } &&
            snapshot.Quota.Windows.Single().RemainingPercent == 0d, "single actual window, depleted 0% exhausted");
        Check(Send(Bucket(null)) && snapshot?.Summary.Contains("暂无数据") == true && snapshot.RightSplit == null &&
            snapshot.Quota is { Status: QuotaStatus.Missing } &&
            snapshot.Quota.Windows.Single().RemainingPercent is null,
            "missing is null, not zero");
        quota.Baseline();
        lowAlerts = 0;
        recoveryAlerts = 0;
        foreach (int left in new[] { 16, 14, 13, 12, 19, 14 }) Send(Bucket(100 - left, reset: reset));
        Check(lowAlerts == 1 && recoveryAlerts == 0, "16 to 14 alerts once, no alert or recovery through 13, 12 and a rebound below 20");
        Send(Bucket(79, reset: reset));
        Check(recoveryAlerts == 1 && snapshot?.Quota?.Status == QuotaStatus.Recovered, "rebound to 21% triggers one-shot recovery");
        Send(Bucket(75, reset: reset));
        Check(recoveryAlerts == 1 && snapshot?.Quota?.Status == QuotaStatus.Ok, "staying >= 20% does not repeat recovery");
        Send(Bucket(86, reset: reset));
        Check(lowAlerts == 2, "21 to 14 re-arms");
        Send(Bucket(88, reset: reset + 1));
        Check(lowAlerts == 2 && recoveryAlerts == 1, "reset jitter does not re-arm or recover");
        Send(Bucket(88, reset: reset + 300));
        Check(lowAlerts == 3 && recoveryAlerts == 1, "new cycle still <= 15% re-arms low without false recovery");
        Send(Bucket(0, reset: reset + 600));
        Check(recoveryAlerts == 2 && snapshot?.Quota?.Status == QuotaStatus.Recovered, "new cycle recovery to 100% emits recovery");
        quota.Baseline();
        Send(Bucket(88));
        Send(Bucket(70));
        Check(lowAlerts == 3 && recoveryAlerts == 2, "first low observation is silent and does not emit false recovery later");
    }

    private static void BurnRateAndRecovery()
    {
        var clock = new Clock();
        var notices = new List<(string Kind, string? Message)>();
        PluginSnapshot? snapshot = null;
        var quota = new Quota(false, (method, data) =>
        {
            if (method == "notice.show")
            {
                var el = JsonSerializer.SerializeToElement(data);
                notices.Add((el.GetProperty("kind").GetString()!,
                    el.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString() : null));
            }
            if (method == "state.upsert")
                snapshot = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
        });
        void Push(double used, long? reset = null) =>
            Check(quota.Publish(Read(new { rateLimits = new { limitId = "codex",
                primary = new { usedPercent = used, windowDurationMins = 300, resetsAt = reset } } }), clock.Now),
                $"burn-rate sample used={used}");

        var reset = clock.GetTimestamp() + 3 * 3600;
        quota.SetAccount("acct-a");
        Push(20, reset); // 80% remaining
        Check(snapshot?.Quota?.Windows[0].BurnRatePctPerHour is null &&
            snapshot?.Quota?.Windows[0].EstimatedDepletionUtc is null, "single sample suppresses burn-rate & ETA");

        clock.Advance(299); // < 5 min
        Push(30, reset); // 70% remaining
        Check(snapshot?.Quota?.Windows[0].BurnRatePctPerHour is null &&
            snapshot?.Quota?.Windows[0].EstimatedDepletionUtc is null, "span < 5 min suppresses burn-rate & ETA");

        // Flat / tiny drop < 1.0% suppressed
        quota.Baseline();
        quota.SetAccount("acct-a");
        Push(20, reset);
        clock.Advance(600);
        Push(20.5, reset); // 0.5% drop
        Check(snapshot?.Quota?.Windows[0].BurnRatePctPerHour is null &&
            snapshot?.Quota?.Windows[0].EstimatedDepletionUtc is null, "drop < 1% suppresses burn-rate & ETA");

        // Valid burn-rate & ETA before reset: 80% -> 70% in 10 min = 60%/h, 70% left => +70 min (< 3h reset)
        quota.Baseline();
        quota.SetAccount("acct-a");
        reset = clock.GetTimestamp() + 3 * 3600;
        Push(20, reset);
        clock.Advance(600);
        Push(30, reset);
        var w = snapshot!.Quota!.Windows[0];
        Check(w.BurnRatePctPerHour == 60.0 && w.EstimatedDepletionUtc == clock.Now.AddMinutes(70),
            "valid same-account same-cycle burn-rate (60%/h) & ETA (+70m)");

        // ETA after resetsAt is hidden while burn-rate stays real
        quota.Baseline();
        quota.SetAccount("acct-a");
        var soonReset = clock.GetTimestamp() + 30 * 60;
        Push(20, soonReset);
        clock.Advance(600);
        Push(30, soonReset); // ETA +70m > +20m remaining until reset
        w = snapshot!.Quota!.Windows[0];
        Check(w.BurnRatePctPerHour == 60.0 && w.EstimatedDepletionUtc is null,
            "ETA after resetsAt is suppressed");

        // Extreme outlier burn rate clamped to 300%/h (90% -> 10% in 5 min = 960%/h raw)
        quota.Baseline();
        quota.SetAccount("acct-a");
        reset = clock.GetTimestamp() + 3 * 3600;
        Push(10, reset);
        clock.Advance(300);
        Push(90, reset);
        w = snapshot!.Quota!.Windows[0];
        Check(w.BurnRatePctPerHour == 300.0 && w.EstimatedDepletionUtc == clock.Now.AddMinutes(2),
            "extreme outlier burn-rate clamped to 300%/h");

        // Rising usage clears samples & suppresses burn-rate/ETA
        clock.Advance(300);
        Push(80, reset); // 10% -> 20% rebound
        w = snapshot!.Quota!.Windows[0];
        Check(w.BurnRatePctPerHour is null && w.EstimatedDepletionUtc is null,
            "rising usage clears stale burn-rate samples");

        // Account switch immediately wipes samples
        quota.Baseline();
        quota.SetAccount("acct-a");
        Push(20, reset);
        clock.Advance(600);
        Push(30, reset);
        Check(snapshot!.Quota!.Windows[0].BurnRatePctPerHour == 60.0, "acct-a has burn rate");
        quota.SetAccount("acct-b");
        clock.Advance(60);
        Push(40, reset);
        Check(snapshot!.Quota!.Windows[0].BurnRatePctPerHour is null &&
            snapshot.Quota.Windows[0].EstimatedDepletionUtc is null, "account switch clears burn-rate samples");

        // New reset cycle immediately wipes samples
        clock.Advance(600);
        Push(50, reset);
        Check(snapshot!.Quota!.Windows[0].BurnRatePctPerHour is > 0, "same cycle builds burn rate");
        clock.Advance(600);
        Push(60, reset + 18000); // new cycle
        Check(snapshot!.Quota!.Windows[0].BurnRatePctPerHour is null &&
            snapshot.Quota.Windows[0].EstimatedDepletionUtc is null, "new reset cycle clears burn-rate samples");

        // Exhausted 0% suppresses burn-rate & ETA
        clock.Advance(600);
        Push(100, reset + 18000);
        Check(snapshot!.Quota!.Status == QuotaStatus.Exhausted &&
            snapshot.Quota.Windows[0].BurnRatePctPerHour is null &&
            snapshot.Quota.Windows[0].EstimatedDepletionUtc is null, "exhausted 0% suppresses burn-rate & ETA");

        // Recovery notice localization ZH & EN
        notices.Clear();
        quota.Baseline();
        quota.SetLanguage(false);
        Push(80, reset);
        clock.Advance(60);
        Push(88, reset); // 12% low
        clock.Advance(60);
        Push(15, reset + 18000); // 85% recovered
        Check(notices.Last() == ("recovered", "Codex 5 小时额度已恢复至 85%"), "ZH recovery notice message");

        notices.Clear();
        quota.Baseline();
        quota.SetLanguage(true);
        Push(80, reset);
        clock.Advance(60);
        Push(88, reset); // 12% low
        clock.Advance(60);
        Push(15, reset + 18000); // 85% recovered
        Check(notices.Last() == ("recovered", "Codex 5h quota recovered to 85%"), "EN recovery notice message");

        // Host recovery formatter ZH/EN
        Loc.SetLanguage(UiLanguage.Zh);
        Check(CodexMonitor.FormatRecoveryNotice(300, 85) == "Codex 5 小时额度已恢复至 85%" &&
            CodexMonitor.FormatRecoveryNotice(10080, 100) == "Codex 7 天额度已恢复至 100%", "host ZH recovery formatter");
        Loc.SetLanguage(UiLanguage.En);
        Check(CodexMonitor.FormatRecoveryNotice(300, 85) == "Codex 5h quota recovered to 85%" &&
            CodexMonitor.FormatRecoveryNotice(10080, 100) == "Codex 7d quota recovered to 100%", "host EN recovery formatter");
        Loc.SetLanguage(UiLanguage.Zh);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        public override DateTimeOffset GetUtcNow() => Now;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now.ToUnixTimeSeconds();
        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }

    private static void Sampling()
    {
        var clock = new Clock();
        var tracker = new PluginFreshnessTracker(clock);
        var store = new PluginStateStore();
        var sent = new List<JsonElement>();
        var events = new List<string>();
        var statuses = new List<string>();
        var visuals = 0;
        var synced = 0;
        store.Changed += _ => visuals++;
        store.Synced += _ => synced++;
        PluginSnapshot? sample = null;
        void Notify(string method, object data)
        {
            events.Add(method);
            if (method == "state.clear") { store.Remove("quota"); tracker = new(clock); }
            if (method == "state.status") statuses.Add(JsonSerializer.SerializeToElement(data).GetProperty("code").GetString()!);
            if (method != "state.upsert") return;
            sample = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
            if (!tracker.TryAccept(sample)) throw new InvalidOperationException("lease rejected");
            store.Upsert(new("quota", "quota", "fixture", sample, tracker.Freshness, LastObservedAt: sample.ObservedAt));
        }
        var bridge = new Bridge(false, Notify, data => sent.Add(JsonSerializer.SerializeToElement(data)));
        int Id() => sent.Last(s => s.TryGetProperty("id", out _)).GetProperty("id").GetInt32();
        void Receive(object data) => bridge.Receive(Read(data), clock.Now);
        void Reply(object data) => Receive(new { id = Id(), result = data });
        void Account(string name) => Reply(new { account = new { type = "chatgpt", id = name } });
        void Limits(int used, long? reset = null) => Reply(new { rateLimits = Bucket(used, reset: reset) });
        bridge.Initialize(clock.Now);
        Reply(new { });
        Account("fixture-a");
        Limits(26);
        Check(sent.Select(s => s.GetProperty("method").GetString()).SequenceEqual(
            new[] { "initialize", "initialized", "account/read", "account/rateLimits/read" }) &&
            sent.All(s => !s.TryGetProperty("jsonrpc", out _)), "native Codex handshake");
        var count = sent.Count;
        clock.Advance(299);
        bridge.Tick(clock.Now);
        Check(count == sent.Count, "no early poll");
        clock.Advance(1);
        bridge.Tick(clock.Now);
        Check(count + 1 == sent.Count, "300s poll");
        Account("fixture-a");
        Limits(26);
        Check(visuals == 1 && synced == 1 && sample?.Seq == 2 &&
            store.Find("quota")?.EffectiveObservedAt == clock.Now &&
            store.Find("quota")?.Snapshot?.Quota?.SyncedAtUtc == clock.Now &&
            tracker.TimeToNextTransition == TimeSpan.FromSeconds(900),
            "unchanged real action blocks silently renew sync timestamp without visual animation replay");
        clock.Advance(300);
        bridge.Tick(clock.Now);
        Account("fixture-a");
        Receive(new { id = Id(), error = new { code = -32000 } });
        Check(statuses.Last() == "retry" && tracker.TimeToNextTransition == TimeSpan.FromSeconds(600),
            "failed read cannot renew");
        clock.Advance(600);
        Check(tracker.Freshness == PluginFreshness.Stale, "900s stale");
        clock.Advance(900);
        Check(tracker.Freshness == PluginFreshness.Expired, "1800s expired");
        bridge.Refresh(clock.Now);
        Account("fixture-a");
        Limits(90, clock.GetTimestamp() + 60);
        int before = sent.Count;
        clock.Advance(60);
        bridge.Tick(clock.Now);
        bridge.Tick(clock.Now);
        Check(sent.Count == before + 1 && sample?.RightSplit?.Text == "10%", "one reset request without invented recovery");
        var prevKey = sample?.Quota?.AccountKey;
        Account("fixture-b");
        Check(events.Last() != "state.clear", "account switch does not emit destructive state.clear");
        Limits(90);
        Check(sample?.Quota?.AccountKey != null && sample.Quota.AccountKey != prevKey,
            "account switch emits new opaque accountKey on state.upsert");
        int notices = events.Count(e => e == "notice.show");
        Receive(new { method = "account/rateLimits/updated", @params = new { rateLimits = Bucket(70) } });
        Check(sample?.RightSplit?.Text == "30%", "updated notification");
        bridge.Suspend(true, clock.Now);
        Receive(new { method = "account/rateLimits/updated", @params = new { rateLimits = Bucket(97) } });
        bridge.Suspend(false, clock.Now);
        Account("fixture-b");
        Limits(97);
        Check(events.Count(e => e == "notice.show") == notices, "resume takes one baseline, no replay");
        bridge.Refresh(clock.Now);
        Account("fixture-b");
        int staleId = Id();
        Receive(new { method = "account/updated", @params = new { } });
        Receive(new { id = staleId, result = new { rateLimits = Bucket(12) } });
        Check(sample?.RightSplit?.Text == "3%" && events.Last() != "state.clear",
            "account/updated invalidates in-flight read without destructive state.clear");
        Reply(new { account = (object?)null });
        Check(store.Enabled.Count == 0 && statuses.Last() == "login" && events.Contains("state.clear"),
            "logout emits state.clear and login status");
        bridge.Refresh(clock.Now);
        Reply(new { account = new { type = "apiKey" } });
        Check(statuses.Last() == "unsupported", "unsupported account is not quota");
        bridge.Refresh(clock.Now);
        Receive(new { id = Id(), error = new { code = -32601 } });
        Check(statuses.Last() == "missing", "incompatible client");
        var circuit = new PluginCircuit(clock);
        bool first = circuit.Record(RpcFault.Exit);
        clock.Advance(61);
        Check(!first && !circuit.Record(RpcFault.Exit) && !circuit.Record(RpcFault.Timeout)
            && circuit.Record(RpcFault.Overflow), "sliding 60s circuit opens after three failures");
    }

    private static void AdaptiveCadenceAndCoalescing()
    {
        var clock = new Clock();
        var sent = new List<JsonElement>();
        PluginSnapshot? sample = null;
        void Notify(string method, object data)
        {
            if (method == "state.upsert")
                sample = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
        }
        var bridge = new Bridge(false, Notify, data => sent.Add(JsonSerializer.SerializeToElement(data)));
        int Id() => sent.Last(s => s.TryGetProperty("id", out _)).GetProperty("id").GetInt32();
        void Receive(object data) => bridge.Receive(Read(data), clock.Now);
        void Reply(object data) => Receive(new { id = Id(), result = data });
        void Account(string name) => Reply(new { account = new { type = "chatgpt", id = name } });
        void Limits(int used, long? reset = null) => Reply(new { rateLimits = Bucket(used, reset: reset) });

        bridge.Initialize(clock.Now);
        Reply(new { });
        Account("acct-1");
        Limits(25);

        // Background mode -> switching foreground while fresh (< 60s) tightens deadline without immediate request
        int before = sent.Count;
        clock.Advance(20);
        bridge.SetForeground(true, clock.Now);
        Check(sent.Count == before && bridge.IsForeground, "opening < 60s after sample does not stampede");
        clock.Advance(39);
        bridge.Tick(clock.Now);
        Check(sent.Count == before, "active cadence waits full 60s");
        clock.Advance(1);
        bridge.Tick(clock.Now);
        Check(sent.Count == before + 1, "active 60s poll fires");

        // Coalescing while in-flight: manual Refresh + SetForeground + Tick do not stack duplicate RPCs
        int inFlightCount = sent.Count;
        bridge.Refresh(clock.Now);
        bridge.SetForeground(true, clock.Now);
        bridge.Tick(clock.Now);
        Check(sent.Count == inFlightCount, "in-flight request coalesces manual/visibility/tick triggers");
        Account("acct-1");
        Limits(25);

        // Push notification coalesces next 60s active poll
        before = sent.Count;
        clock.Advance(45);
        Receive(new { method = "account/rateLimits/updated", @params = new { rateLimits = Bucket(30) } });
        clock.Advance(59);
        bridge.Tick(clock.Now);
        Check(sent.Count == before && sample?.Quota?.Windows[0].RemainingPercent == 70,
            "server push resets 60s active poll window without duplicate poll");
        clock.Advance(1);
        bridge.Tick(clock.Now);
        Check(sent.Count == before + 1, "active poll resumes 60s after server push");
        Account("acct-1");
        Limits(30);

        // Background transition relaxes cadence to 300s
        before = sent.Count;
        bridge.SetForeground(false, clock.Now);
        clock.Advance(75);
        bridge.Tick(clock.Now);
        Check(sent.Count == before && !bridge.IsForeground, "background mode does not poll at 60s");

        // Opening foreground when sample is >= 60s old triggers immediate coalesced refresh
        bridge.SetForeground(true, clock.Now);
        Check(sent.Count == before + 1, "opening foreground when sample >= 60s old refreshes immediately");
        Account("acct-1");
        Limits(35);

        // Suspend pauses active polling; wake issues one coalesced refresh
        before = sent.Count;
        bridge.Suspend(true, clock.Now);
        clock.Advance(600);
        bridge.Tick(clock.Now);
        Check(sent.Count == before && bridge.Deadline == DateTimeOffset.MaxValue, "suspend pauses active polling");
        bridge.Suspend(false, clock.Now);
        bridge.Suspend(false, clock.Now);
        Check(sent.Count == before + 1, "wake triggers single coalesced refresh");
        Account("acct-1");
        Limits(35);

        // Reset time triggers re-query without fabricating 100%
        before = sent.Count;
        var resetAt = clock.GetTimestamp() + 30;
        Receive(new { method = "account/rateLimits/updated", @params = new { rateLimits = Bucket(90, reset: resetAt) } });
        clock.Advance(30);
        bridge.Tick(clock.Now);
        Check(sent.Count == before + 1 && sample?.Quota?.Windows[0].RemainingPercent == 10,
            "reset time re-queries without fabricating 100%");
    }

    private static void SepAccountKeyAndPlanTypeValidation()
    {
        static PluginSnapshot ParseQuotaPayload(string quotaFields)
        {
            var json = $$$"""
                {"activityId":"codex-main","seq":1,"observedAt":"2026-12-24T07:00:00Z","leaseSeconds":900,"summary":"ok",
                 "quota":{"status":"ok","isSample":false,"syncedAt":"2026-12-24T07:00:00Z",{{{quotaFields}}},"windows":[
                    {"key":"primary","label":"5 小时","windowMinutes":300,"remainingPercent":75,"resetsAt":"2026-12-24T12:00:00Z"}
                 ]}}
                """;
            return SepPayloadValidator.ParseSnapshot(System.Text.Encoding.UTF8.GetBytes(json), Allowed);
        }

        static void ExpectReject(string quotaFields, string label)
        {
            try { _ = ParseQuotaPayload(quotaFields); }
            catch (JsonException) { Check(true, label); return; }
            throw new InvalidOperationException("Expected SEP rejection: " + label);
        }

        var valid = ParseQuotaPayload(""" "accountKey":"0123456789abcdef","legacyAccountKey":"1122334455667788","planType":"plus" """);
        Check(valid.Quota is { AccountKey: "0123456789abcdef", LegacyAccountKey: "1122334455667788", PlanType: "plus" },
            "SEP validates 16-hex accountKey, legacyAccountKey, and safe planType");

        var nullFields = ParseQuotaPayload(""" "accountKey":null,"legacyAccountKey":null,"planType":null """);
        Check(nullFields.Quota is { AccountKey: null, LegacyAccountKey: null, PlanType: null },
            "SEP accepts null optional accountKey/legacyAccountKey/planType");

        var acctB = ParseQuotaPayload(""" "accountKey":"fedcba9876543210","planType":"pro" """);
        Check(!valid.Quota!.SameContent(acctB.Quota) && valid.Quota != acctB.Quota,
            "QuotaCardData.SameContent distinguishes different AccountKey/PlanType");

        ExpectReject(""" "accountKey":"short77" """, "SEP rejects accountKey < 8 hex chars");
        ExpectReject(""" "accountKey":"user@example.com" """, "SEP rejects email in accountKey");
        ExpectReject(""" "accountKey":"zzzzzzzzzzzzzzzz" """, "SEP rejects non-hex accountKey");
        ExpectReject(""" "legacyAccountKey":"user@example.com" """, "SEP rejects email in legacyAccountKey");
        ExpectReject(""" "legacyAccountKey":"zzzzzzzzzzzzzzzz" """, "SEP rejects non-hex legacyAccountKey");
        ExpectReject(""" "accountKey":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0" """,
            "SEP rejects accountKey > 64 hex chars");
        ExpectReject(""" "planType":"team/secret" """, "SEP rejects slash in planType");
        ExpectReject(""" "planType":"user@domain.com" """, "SEP rejects email in planType");
        ExpectReject(""" "planType":"1234567890123456789012345" """, "SEP rejects planType > 24 chars");
    }

    private static void BridgeAccountKeyAndPlanTypePrivacy()
    {
        var clock = new Clock();
        var sent = new List<JsonElement>();
        var rawPayloads = new List<string>();
        var methods = new List<string>();
        PluginSnapshot? lastSnapshot = null;

        void Notify(string method, object data)
        {
            methods.Add(method);
            var json = JsonSerializer.Serialize(data);
            rawPayloads.Add(json);
            if (method == "state.upsert")
                lastSnapshot = SepPayloadValidator.ParseSnapshot(System.Text.Encoding.UTF8.GetBytes(json), Allowed);
        }

        var bridge = new Bridge(false, Notify, data => sent.Add(JsonSerializer.SerializeToElement(data)));
        int Id() => sent.Last(s => s.TryGetProperty("id", out _)).GetProperty("id").GetInt32();
        void Reply(object data) => bridge.Receive(Read(new { id = Id(), result = data }), clock.Now);

        bridge.Initialize(clock.Now);
        Reply(new { });

        // Account A: v2 account/read with email + userId + planType + workspaceName; rateLimits/read with accountId
        Reply(new
        {
            account = new
            {
                type = "chatgpt",
                email = "alice.private@example.com",
                planType = "plus",
                workspaceName = "TopSecretCorp"
            },
            userId = "user-alice-999"
        });
        var resetA = clock.GetTimestamp() + 3 * 3600;
        Reply(new
        {
            accountId = "11111111-2222-3333-4444-555555555555",
            rateLimits = Bucket(20, 300, resetA)
        });

        var expectedKeyA = Bridge.ComputeCompositeAccountKey("11111111-2222-3333-4444-555555555555", "user-alice-999");
        var expectedLegacyA = Bridge.ComputeOpaqueAccountKey("11111111-2222-3333-4444-555555555555");
        Check(lastSnapshot?.Quota?.AccountKey == expectedKeyA
            && lastSnapshot?.Quota?.LegacyAccountKey == expectedLegacyA
            && lastSnapshot?.Quota?.PlanType == "plus"
            && rawPayloads.All(p =>
                !p.Contains("alice.private", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("TopSecretCorp", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("user-alice-999", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("11111111-2222", StringComparison.OrdinalIgnoreCase)),
            "Bridge hashes composite accountId+userId to 16-hex key with legacyAccountKey and never forwards PII");

        // Second poll for same account preserves burn-rate samples (no false switch between userId and accountId)
        clock.Advance(600);
        bridge.Tick(clock.Now);
        Reply(new
        {
            account = new { type = "chatgpt", email = "alice.private@example.com", planType = "plus" },
            userId = "user-alice-999"
        });
        Reply(new
        {
            accountId = "11111111-2222-3333-4444-555555555555",
            rateLimits = Bucket(30, 300, resetA)
        });
        Check(lastSnapshot?.Quota?.AccountKey == expectedKeyA
            && lastSnapshot?.Quota?.Windows[0].BurnRatePctPerHour == 60.0,
            "Same account across polls preserves burn-rate samples without false switch");

        // Switch to Account B: resets burn-rate cleanly WITHOUT emitting state.clear
        clock.Advance(300);
        bridge.Tick(clock.Now);
        Reply(new
        {
            account = new { type = "chatgpt", email = "bob.work@example.com", planType = "pro" },
            userId = "user-bob-777"
        });
        Reply(new
        {
            accountId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            rateLimits = Bucket(40, 300, resetA)
        });
        var expectedKeyB = Bridge.ComputeCompositeAccountKey("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "user-bob-777");
        Check(lastSnapshot?.Quota?.AccountKey == expectedKeyB
            && lastSnapshot?.Quota?.LegacyAccountKey == Bridge.ComputeOpaqueAccountKey("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")
            && lastSnapshot?.Quota?.PlanType == "pro"
            && lastSnapshot?.Quota?.Windows[0].BurnRatePctPerHour is null
            && !methods.Contains("state.clear"),
            "Account switch resets burn rate, emits new accountKey/planType, and avoids destructive state.clear");
    }

    private static void CodexAccountStoreTests(string dataDir)
    {
        Loc.SetLanguage(UiLanguage.Zh);
        var store = new CodexAccountStore(dataDir);
        Check(!Directory.Exists(dataDir) && !File.Exists(store.AccountsFilePath),
            "CodexAccountStore is lazy on disk before first observation");

        var t0 = DateTimeOffset.Parse("2026-12-24T06:00:00Z");
        var resetA = t0.AddHours(2);
        var resetB = t0.AddHours(4);
        var rawKeyA = "1111222233334444";
        var rawKeyB = "5555666677778888";

        // Record Account A (91% remaining, resets at t0+2h)
        var keyA = store.RecordLiveSnapshot(rawKeyA, "plus",
            [
                new("primary", 300, 91.0, resetA),
                new("secondary", 10080, 62.0, t0.AddDays(5)),
            ], t0, out var m0, "GPT-5.4 · High");
        Check(!string.IsNullOrEmpty(keyA) && keyA.Length == 16 && keyA != rawKeyA && m0.Count == 0,
            "Store re-hashes upstream key with per-install HMAC salt and suppresses baseline milestone");

        var onDiskJson = File.ReadAllText(store.AccountsFilePath);
        Check(!onDiskJson.Contains(rawKeyA, StringComparison.OrdinalIgnoreCase) && onDiskJson.Contains(keyA),
            "accounts.json stores only salted HMAC key, never raw upstream key");

        // Active account drops across 90% boundary (91% -> 88%) -> QuotaDrop10 milestone
        store.RecordLiveSnapshot(rawKeyA, "plus",
            [new("primary", 300, 88.0, resetA)], t0.AddMinutes(5), out var mDrop1, "GPT-5.4 · High");
        Check(mDrop1.Count == 1
            && mDrop1[0] is { Kind: AgyMilestoneKind.QuotaDrop10, AccountLabel: "账号 1", PoolLabel: "Codex 5h", Percent: 88, ActiveModel: "GPT-5.4 · High" },
            "QuotaDrop10 fires on active account 10% bucket crossing with localized label");

        // Rebound and minor jitter inside same bucket do not repeat QuotaDrop10
        store.RecordLiveSnapshot(rawKeyA, "plus",
            [new("primary", 300, 89.0, resetA)], t0.AddMinutes(6), out var mRebound);
        store.RecordLiveSnapshot(rawKeyA, "plus",
            [new("primary", 300, 85.0, resetA)], t0.AddMinutes(7), out var mSameBucket);
        Check(mRebound.Count == 0 && mSameBucket.Count == 0,
            "QuotaDrop10 suppresses rebound and same-bucket jitter");

        // Set custom alias with sanitization (rejects @ and /, caps at 6 chars)
        Check(!store.SetAlias(keyA, "user@evil.com") && !store.SetAlias(keyA, "path/bad"),
            "SetAlias rejects email and path separators");
        Check(store.SetAlias(keyA, "  主号工作台超长名称  "), "SetAlias accepts valid alias");
        var snapAlias = store.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(7));
        Check(snapAlias.AllAccounts.Single().Alias == "主号工作台超", "SetAlias trims and caps at 6 graphemes");
        Check(store.SetAlias(keyA, "主号"), "SetAlias updates alias cleanly");

        // Switch to Account B -> Account A becomes cached standby (40% -> resets at t0+2h)
        store.RecordLiveSnapshot(rawKeyA, "plus",
            [new("primary", 300, 40.0, resetA)], t0.AddMinutes(10), out _);
        var keyB = store.RecordLiveSnapshot(rawKeyB, "pro",
            [new("primary", 300, 75.0, resetB)], t0.AddMinutes(11), out var mSwitch);
        Check(keyB != keyA && mSwitch.Count == 0,
            "Switching to Account B keeps Account A as standby without spurious switch milestone");

        // Reload from disk verifies persistence of accounts, indexes, and aliases
        var reloaded = new CodexAccountStore(dataDir);
        var snapReloaded = reloaded.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(12));
        Check(snapReloaded.VisibleAccounts.Count == 2
            && snapReloaded.ActiveAccountKey == keyB
            && snapReloaded.VisibleAccounts[0].AccountKey == keyA
            && snapReloaded.VisibleAccounts[0].Alias == "主号"
            && snapReloaded.VisibleAccounts[0].IsCachedStandby
            && snapReloaded.VisibleAccounts[0].Windows[0].RemainingPercent == 40.0
            && !snapReloaded.VisibleAccounts[0].Windows[0].IsReset,
            "Multi-account persistence restores aliases, order, and standby status");

        // Offline past-reset projection + one-shot AltFiveHourReady milestone when clock crosses resetA
        var afterResetA = resetA.AddSeconds(5);
        var snapAfterReset = store.GetSnapshot(CodexTelemetrySnapshot.Empty, afterResetA);
        var acctAAfter = snapAfterReset.VisibleAccounts.Single(a => a.AccountKey == keyA);
        var acctBAfter = snapAfterReset.VisibleAccounts.Single(a => a.AccountKey == keyB);
        Check(acctAAfter.Windows[0].RemainingPercent == 100.0
            && acctAAfter.Windows[0].IsReset
            && acctBAfter.Windows[0].RemainingPercent == 75.0
            && !acctBAfter.Windows[0].IsReset,
            "Past-reset projection lifts standby account to 100% IsReset=true while active stays exact");

        var clockMilestones1 = store.EvaluateClockMilestones(afterResetA);
        var clockMilestones2 = store.EvaluateClockMilestones(afterResetA.AddMinutes(1));
        Check(clockMilestones1.Count == 1
            && clockMilestones1[0] is { Kind: AgyMilestoneKind.AltFiveHourReady, AccountLabel: "主号", PoolLabel: "Codex", Percent: 100 }
            && clockMilestones2.Count == 0,
            "AltFiveHourReady fires one-shot with custom alias when standby 5h crosses ResetsAt");

        // Passive seeding: older observation ignored, newer observation accepted for standby Account C
        var rawKeyC = "9999aaaabbbbcccc";
        Check(!store.RecordPassiveSnapshot(rawKeyB, "pro", [new("primary", 300, 10.0, resetB)], t0.AddMinutes(5), out _),
            "Passive seeding ignores observation older than live snapshot");
        Check(store.RecordPassiveSnapshot(rawKeyC, "team", [new("primary", 300, 55.0, t0.AddHours(3))], t0.AddMinutes(15), out _),
            "Passive seeding adds unseen standby account");
        Check(store.TotalCount == 3 && store.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(15)).ActiveAccountKey == keyB,
            "Passive seeding does not hijack live active account");

        // Hide / promote standby / unhide / restore all + settings items
        Check(store.HideAccount(keyB) && store.HiddenCount == 1, "HideAccount hides active account");
        var snapHiddenActive = store.GetSnapshot(CodexTelemetrySnapshot.Empty, afterResetA);
        Check(snapHiddenActive.VisibleAccounts.Count == 2
            && snapHiddenActive.ActiveAccount?.IsCachedStandby == true,
            "Hiding active account promotes cached standby cleanly");
        var settingsItems = store.GetSettingsAccountItems(afterResetA);
        Check(settingsItems.Count == 3
            && settingsItems.Single(i => i.Key == keyB).IsHidden
            && settingsItems.Single(i => i.Key == keyA).QuotaSummary == "5h 100%",
            "GetSettingsAccountItems reports hidden state and projected summary");
        Check(store.UnhideAccount(keyB) && store.HiddenCount == 0, "UnhideAccount restores single account");
        Check(store.HideAccount(keyA) && store.HideAccount(keyB) && store.HiddenCount == 2, "Multiple hidden accounts tracked");
        Check(store.RestoreAllHidden() && store.HiddenCount == 0, "RestoreAllHidden restores all hidden accounts");

        // Max 16 accounts cap
        for (int i = 0; i < 20; i++)
        {
            store.RecordLiveSnapshot($"aaaa00000000{i:x4}", "plus",
                [new("primary", 300, 50.0, afterResetA.AddHours(2))], afterResetA.AddSeconds(i + 1), out _);
        }
        Check(store.TotalCount == CodexAccountStore.MaxAccounts, "CodexAccountStore caps accounts at 16");

        // DeletePersistedFiles removes only accounts.json & account-salt.bin, preserves foreign files
        var foreign = Path.Combine(dataDir, "foreign.txt");
        File.WriteAllText(foreign, "keep");
        store.DeletePersistedFiles();
        Check(!File.Exists(store.AccountsFilePath) && !File.Exists(store.SaltFilePath) && File.Exists(foreign),
            "DeletePersistedFiles removes only store-owned files and preserves foreign files");

        var blockedDir = Path.Combine(dataDir, "salt-write-retry");
        var blockedStore = new CodexAccountStore(blockedDir);
        Directory.CreateDirectory(blockedStore.SaltFilePath);
        var firstKey = blockedStore.RecordLiveSnapshot(rawKeyA, "plus", [new("primary", 300, 90, resetA)], t0, out _);
        Check(!File.Exists(blockedStore.AccountsFilePath),
            "A failed first salt write cannot commit account keys that would be lost on restart");
        Directory.Delete(blockedStore.SaltFilePath);
        blockedStore.RecordLiveSnapshot(rawKeyA, "plus", [new("primary", 300, 89, resetA)], t0.AddMinutes(1), out _);
        var recoveredStore = new CodexAccountStore(blockedDir);
        var recoveredKey = recoveredStore.RecordLiveSnapshot(rawKeyA, "plus", [new("primary", 300, 88, resetA)], t0.AddMinutes(2), out _);
        Check(recoveredKey == firstKey && recoveredStore.TotalCount == 1,
            "Recovery retries the original salt and retains a single account after restart");

        // Legacy workspace-only migration: collided Team slot upgrades cleanly to two distinct seats with zero zombie entry
        var migDir = Path.Combine(dataDir, "legacy-team-migration");
        var migStore = new CodexAccountStore(migDir);
        var legacyWsKey = Bridge.ComputeOpaqueAccountKey("team-ws-shared-uuid")!;
        var seat1Key = Bridge.ComputeCompositeAccountKey("team-ws-shared-uuid", "user-seat-one")!;
        var seat2Key = Bridge.ComputeCompositeAccountKey("team-ws-shared-uuid", "user-seat-two")!;
        var resetSeat1 = t0.AddHours(1);
        var resetSeat2 = t0.AddHours(3);

        // Pre-upgrade state: single collided legacy slot with alias "kaf" holding Seat 2's reset window
        var legacyStored = migStore.RecordLiveSnapshot(
            legacyWsKey,
            "team",
            [new("primary", 300, 11.0, resetSeat2)],
            t0,
            out _);
        Check(migStore.SetAlias(legacyStored, "kaf"), "Pre-upgrade legacy slot alias set to kaf");

        // Reload as upgraded app: passive scan sees Seat 1 (non-matching reset) then Seat 2 (matching reset)
        var migReloaded = new CodexAccountStore(migDir);
        Check(migReloaded.RecordPassiveSnapshot(
            seat1Key,
            "team",
            [new("primary", 300, 100.0, resetSeat1)],
            t0.AddMinutes(-10),
            out _,
            legacyWsKey),
            "Passive scan adds same-Team Seat 1 as separate standby account");
        Check(migReloaded.RecordPassiveSnapshot(
            seat2Key,
            "team",
            [new("primary", 300, 10.0, resetSeat2)],
            t0.AddMinutes(1),
            out _,
            legacyWsKey),
            "Passive scan migrates matching legacy slot in-place to Seat 2");

        // Live poll for Seat 2 confirms active status; old session lacking creator_user_id must NOT resurrect legacy slot
        var seat2Stored = migReloaded.RecordLiveSnapshot(
            seat2Key,
            "team",
            [new("primary", 300, 9.0, resetSeat2)],
            t0.AddMinutes(2),
            out var migLiveMilestones,
            activeModelShortName: null,
            legacyRawAccountKey: legacyWsKey);
        Check(!migReloaded.RecordPassiveSnapshot(
            legacyWsKey,
            "team",
            [new("primary", 300, 50.0, resetSeat1)],
            t0.AddMinutes(5),
            out _),
            "Legacy workspace-only passive session cannot resurrect removed legacy key once composite seats exist");

        var migSnap = migReloaded.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(3));
        Check(migSnap.VisibleAccounts.Count == 2
            && migSnap.ActiveAccountKey == seat2Stored
            && migSnap.VisibleAccounts.Single(a => a.AccountKey == seat2Stored) is { Index: 1, Alias: "kaf", IsActive: true, IsCachedStandby: false }
            && migSnap.VisibleAccounts.Single(a => a.AccountKey != seat2Stored) is { Index: 2, IsActive: false, IsCachedStandby: true }
            && migLiveMilestones.Count == 0,
            "Same-Team legacy migration yields exactly 2 seats, preserves alias/index, and eliminates phantom legacy entry");

        // Reload again to confirm LegacyWorkspaceKey persistence prevents resurrection across restarts
        var migReloaded2 = new CodexAccountStore(migDir);
        Check(!migReloaded2.RecordPassiveSnapshot(
            legacyWsKey,
            "team",
            [new("primary", 300, 42.0, resetSeat1)],
            t0.AddMinutes(10),
            out _)
            && migReloaded2.TotalCount == 2,
            "Persisted LegacyWorkspaceKey continues blocking workspace-only passive resurrection after restart");

        // Standby isolation: live incremental JSONL tail from a resumed thread must NEVER overwrite standby;
        // dual-reset collision guard rejects resumed-thread backfill; pre-fix poisoned standby auto-heals!
        var isoDir = Path.Combine(dataDir, "standby-isolation");
        var isoStore = new CodexAccountStore(isoDir);
        var seatActive = Bridge.ComputeCompositeAccountKey("team-ws-iso", "user-seat-active")!;
        var seatStandby = Bridge.ComputeCompositeAccountKey("team-ws-iso", "user-seat-standby")!;
        var activeReset5h = t0.AddHours(2).AddMinutes(44);
        var activeReset7d = t0.AddDays(6).AddSeconds(15);
        var standbyReset5h = t0.AddHours(4).AddMinutes(24);
        var standbyReset7d = t0.AddDays(5).AddHours(23).AddMinutes(59).AddSeconds(53);

        // Simulate pre-fix accounts.json where standby was passively poisoned with active seat's dual reset cycle
        _ = isoStore.RecordPassiveSnapshot(
            seatStandby,
            "team",
            [
                new("primary", 300, 20.0, activeReset5h.AddSeconds(1)),
                new("secondary", 10080, 69.0, activeReset7d),
            ],
            t0.AddMinutes(30),
            out _);

        // Live snapshot arrives for active seat -> auto-heals poisoned standby (clears poisoned windows, preserves alias)
        var standbyStoredKey = isoStore.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(31)).VisibleAccounts.Single().AccountKey;
        Check(isoStore.SetAlias(standbyStoredKey, "SeatB"), "Standby isolation: alias set");
        _ = isoStore.RecordLiveSnapshot(
            seatActive,
            "team",
            [
                new("primary", 300, 24.0, activeReset5h),
                new("secondary", 10080, 70.0, activeReset7d),
            ],
            t0.AddMinutes(31),
            out _,
            activeModelShortName: null,
            legacyRawAccountKey: null,
            out var healedPoisonedStandby);
        Check(healedPoisonedStandby, "RecordLiveSnapshot auto-heals pre-existing passively poisoned standby sharing dual reset cycle");

        // Clean backfill restores standby's true 1% snapshot (accepted because auto-heal cleared poisoned windows)
        Check(isoStore.RecordPassiveSnapshot(
            seatStandby,
            "team",
            [
                new("primary", 300, 1.0, standbyReset5h),
                new("secondary", 10080, 67.0, standbyReset7d),
            ],
            t0.AddMinutes(10),
            out _,
            legacyRawAccountKey: null,
            isLiveFileTail: false),
            "Clean historical backfill restores standby's true 1% quota after auto-heal");

        // Live file tail update for standby while active seat is live must be rejected
        Check(!isoStore.RecordPassiveSnapshot(
            seatStandby,
            "team",
            [
                new("primary", 300, 18.0, activeReset5h.AddSeconds(1)),
                new("secondary", 10080, 68.0, activeReset7d),
            ],
            t0.AddMinutes(32),
            out _,
            legacyRawAccountKey: null,
            isLiveFileTail: true),
            "Live incremental JSONL tail while another account is active cannot overwrite standby");

        // Startup backfill carrying active seat's dual reset cycle must also be rejected for standby
        Check(!isoStore.RecordPassiveSnapshot(
            seatStandby,
            "team",
            [
                new("primary", 300, 18.0, activeReset5h.AddSeconds(1)),
                new("secondary", 10080, 68.0, activeReset7d),
            ],
            t0.AddMinutes(35),
            out _,
            legacyRawAccountKey: null,
            isLiveFileTail: false),
            "Backfill carrying active account's dual reset cycle cannot overwrite standby");

        var isoSnap = isoStore.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddMinutes(36));
        var standbyAfter = isoSnap.VisibleAccounts.Single(a => a.AccountKey == standbyStoredKey);
        Check(standbyAfter.Alias == "SeatB"
            && standbyAfter.IsCachedStandby
            && standbyAfter.Windows.Count == 2
            && standbyAfter.Windows[0].RemainingPercent == 1.0
            && standbyAfter.Windows[0].ResetsAt == standbyReset5h,
            "Standby preserves alias and true 1% quota immune to active seat's resumed-thread turns");

        // Non-blocking async persistence: UI writes return immediately, reads never block on disk I/O,
        // rapid bursts coalesce, and DeletePersistedFiles leaves zero zombie files behind.
        var asyncDir = Path.Combine(dataDir, "async-persist");
        var asyncStore = new CodexAccountStore(asyncDir);
        using var writeEntered = new ManualResetEventSlim(false);
        using var writeRelease = new ManualResetEventSlim(false);
        asyncStore.BeforeDiskWriteHookForTest = () =>
        {
            writeEntered.Set();
            writeRelease.Wait(5000);
        };
        try
        {
            var asyncSw = Stopwatch.StartNew();
            var asyncKey = asyncStore.RecordLiveSnapshot(
                "1010101010101010",
                "plus",
                [new("primary", 300, 90.0, t0.AddHours(3))],
                t0,
                out _,
                activeModelShortName: null,
                legacyRawAccountKey: null,
                out _,
                persistAsync: true);
            asyncSw.Stop();
            Check(asyncSw.ElapsedMilliseconds < 250 && writeEntered.Wait(2000),
                "persistAsync returns immediately without waiting for WriteThrough disk I/O");

            // Reads must not block on _ioGate while disk write is stalled
            var readSw = Stopwatch.StartNew();
            var inFlightSnap = asyncStore.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddSeconds(1));
            var inFlightSettings = asyncStore.GetSettingsAccountItems(t0.AddSeconds(1));
            var hiddenCount = asyncStore.HiddenCount;
            readSw.Stop();
            Check(readSw.ElapsedMilliseconds < 250
                && hiddenCount == 0
                && inFlightSnap.VisibleAccounts.Single().AccountKey == asyncKey
                && inFlightSettings.Count == 1,
                "In-memory reads stay responsive while background disk write is blocked");

            // Enqueue 5 rapid updates while blocked -> coalesces so disk writes < 6 and latest value persists
            for (var step = 1; step <= 5; step++)
            {
                asyncStore.RecordLiveSnapshot(
                    "1010101010101010",
                    "plus",
                    [new("primary", 300, 90.0 - (step * 5.0), t0.AddHours(3))],
                    t0.AddSeconds(step + 1),
                    out _,
                    activeModelShortName: null,
                    legacyRawAccountKey: null,
                    out _,
                    persistAsync: true);
            }
            writeRelease.Set();
            asyncStore.FlushPendingWrites();
            var coalescedReload = new CodexAccountStore(asyncDir);
            Check(asyncStore.DiskWriteCountForTest is >= 1 and < 6
                && coalescedReload.GetSnapshot(CodexTelemetrySnapshot.Empty, t0.AddSeconds(10))
                    .VisibleAccounts.Single().Windows[0].RemainingPercent == 65.0,
                "Background writer coalesces burst updates and persists the latest snapshot accurately");

            // DeletePersistedFiles racing an in-flight background write leaves zero files behind
            writeEntered.Reset();
            writeRelease.Reset();
            asyncStore.RecordLiveSnapshot(
                "1010101010101010",
                "plus",
                [new("primary", 300, 50.0, t0.AddHours(3))],
                t0.AddSeconds(20),
                out _,
                activeModelShortName: null,
                legacyRawAccountKey: null,
                out _,
                persistAsync: true);
            Check(writeEntered.Wait(2000), "in-flight write entered before DeletePersistedFiles");
            var deleteTask = Task.Run(() => asyncStore.DeletePersistedFiles());
            writeRelease.Set();
            Check(deleteTask.Wait(3000), "DeletePersistedFiles completes cleanly after in-flight write releases");
            asyncStore.FlushPendingWrites();
            Check(!File.Exists(asyncStore.AccountsFilePath) && !File.Exists(asyncStore.SaltFilePath),
                "DeletePersistedFiles prevents stale async write from leaving zombie accounts.json or salt");
        }
        finally
        {
            writeRelease.Set();
        }
    }

    private static void CodexUsageReaderTests(string sessionsDir)
    {
        var dayDir = Path.Combine(sessionsDir, "2026", "12", "24");
        Directory.CreateDirectory(dayDir);
        var clock = new Clock { Now = DateTimeOffset.Parse("2026-12-24T07:00:00Z") };
        var externalAlive = true;

        var milestones = new List<AgyMilestoneEvent>();
        var passiveLimits = new List<CodexPassiveRateLimitObservation>();

        using var reader = new CodexUsageReader(
            sessionsDir: sessionsDir,
            clock: clock,
            isExternalCodexAlive: () => externalAlive);
        reader.MilestoneTriggered += ev => milestones.Add(ev);
        reader.PassiveRateLimitsObserved += obs => passiveLimits.Add(obs);

        var sessionFile = Path.Combine(dayDir, "rollout-2026-12-24-001.jsonl");
        var t0 = clock.Now;
        var resetAt = t0.AddHours(3).ToUnixTimeSeconds();

        // Startup consumes every historical reset marker but sends only the latest
        // clean observation to the UI. A malformed timestamp cannot block later records.
        var archiveDir = Path.Combine(sessionsDir, "startup-backfill");
        Directory.CreateDirectory(archiveDir);
        var archiveFile = Path.Combine(archiveDir, "session.jsonl");
        using (var archive = new CodexUsageReader(archiveDir, clock, () => false))
        {
            var observations = new List<CodexPassiveRateLimitObservation>();
            archive.PassiveRateLimitsObserved += observations.Add;
            string QuotaLine(long timestamp, int used, long reset, string? plan = null) => JsonSerializer.Serialize(new
            {
                timestamp,
                type = "token_count",
                payload = new { rate_limits = new { plan_type = plan, primary = new { used_percent = used, window_minutes = 300, resets_at = reset } } }
            });
            var baseMs = t0.ToUnixTimeMilliseconds();
            File.WriteAllLines(archiveFile,
            [
                """{"type":"session_meta","payload":{"creator_account_id":"test-workspace"}}""",
                QuotaLine(baseMs - 4000, 10, resetAt, "plus"),
                QuotaLine(baseMs * 1000, 45, resetAt),
                QuotaLine(baseMs - 2000, 33, resetAt),
                QuotaLine(baseMs - 1000, 80, resetAt + 1200),
            ]);
            File.SetLastWriteTimeUtc(archiveFile, t0.UtcDateTime);
            _ = archive.RefreshNowForTest();
            _ = archive.RefreshNowForTest();
            Check(observations.Count == 1 && observations[0].IsInitialBackfill
                && observations[0].PlanType == "plus"
                && observations[0].Windows[0].RemainingPercent == 67
                && archive.GetFileByteOffsetForTest(archiveFile) == new FileInfo(archiveFile).Length,
                "Startup backfill publishes only the latest clean quota, skips invalid timestamps, and rejects reset takeover");
        }
        File.Delete(archiveFile);

        // Pass 1: session_meta + turn_context + response_item (PII trap!) + task_started + token_count (50% + rate_limits) + token_usage_record
        var lines1 = string.Join("\n",
        [
            JsonSerializer.Serialize(new
            {
                timestamp = t0.ToString("O"),
                type = "session_meta",
                payload = new
                {
                    id = "sess-uuid-1234",
                    creator_account_id = "acct-uuid-passive-1",
                    source = "cli",
                    cwd = @"C:\Users\SecretName\PrivateRepo",
                    title = "Super Secret Prompt Title"
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(1).ToString("O"),
                type = "response_item",
                payload = new
                {
                    role = "user",
                    content = "My secret password is hunter2 and email secret@example.com"
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(2).ToString("O"),
                type = "turn_context",
                payload = new { model = "gpt-5.4", effort = "high" }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(3).ToString("O"),
                type = "event_msg",
                payload = new { type = "task_started", turn_id = "turn-1", started_at = t0.AddSeconds(3).ToString("O"), model_context_window = 200_000L }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(10).ToString("O"),
                type = "event_msg",
                payload = new
                {
                    type = "token_count",
                    info = new
                    {
                        model_context_window = 200_000L,
                        last_token_usage = new
                        {
                            input_tokens = 96_000L,
                            cached_input_tokens = 80_000L,
                            cache_write_input_tokens = 0L,
                            output_tokens = 4_000L,
                            reasoning_output_tokens = 1_500L,
                            total_tokens = 100_000L
                        }
                    },
                    rate_limits = new
                    {
                        limit_id = "codex",
                        plan_type = "plus",
                        primary = new { used_percent = 28.0, window_minutes = 300, resets_at = resetAt },
                        secondary = new { used_percent = 45.0, window_minutes = 10080, resets_at = resetAt + 500000 }
                    }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(12).ToString("O"),
                type = "token_usage_record",
                payload = new { model = "gpt-5.4", effort = "high", turn_token_usage = new { total_tokens = 100_000L } }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddDays(-8).ToString("O"),
                type = "token_usage_record",
                payload = new { model = "o3", turn_token_usage = new { total_tokens = 999_999L } }
            }),
        ]) + "\n";
        File.WriteAllText(sessionFile, lines1, new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(sessionFile, t0.AddSeconds(12).UtcDateTime);
        clock.Now = t0.AddSeconds(15);

        var snap1 = reader.RefreshNowForTest();
        var offset1 = reader.GetFileByteOffsetForTest(sessionFile);
        var serializedSnap1 = JsonSerializer.Serialize(snap1);

        Check(snap1.ActiveModelName == "GPT-5.4 (High)"
            && snap1.ActiveModelShortName == "GPT-5.4 · High"
            && reader.IsRunning
            && snap1.Running.Count == 1
            && snap1.Running[0].PoolKey == "codex"
            && snap1.RunningTasks.Count == 1
            && snap1.RunningTasks[0].Elapsed == TimeSpan.FromSeconds(12)
            && snap1.RunningTasks[0].Context is { UsedTokens: 100_000, MaxContextTokens: 200_000 } ctx1
            && ctx1.Categories.Any(c => c.Kind == AgyContextCategoryKind.ChatMessages && c.Tokens == 16_000)
            && ctx1.Categories.Any(c => c.Kind == AgyContextCategoryKind.SystemPrompt && c.Tokens == 80_000)
            && ctx1.Categories.Any(c => c.Kind == AgyContextCategoryKind.Other && c.Tokens == 4_000),
            "CodexUsageReader parses session_meta, turn_context, task_started, and token_count slices");

        Check(snap1.TopModels.Count == 1
            && snap1.TopModels[0] is { ModelName: "GPT-5.4 (High)", PoolKey: "codex", Requests: 1, TotalTokens: 100_000, IsActive: true },
            "CodexUsageReader aggregates 7d TopModels and skips records older than 7 days");

        Check(passiveLimits.Count == 1
            && passiveLimits[0].RawAccountKey == Bridge.ComputeOpaqueAccountKey("acct-uuid-passive-1")
            && passiveLimits[0].LegacyAccountKey is null
            && passiveLimits[0].PlanType == "plus"
            && passiveLimits[0].Windows.Count == 2
            && passiveLimits[0].Windows[0].RemainingPercent == 72.0,
            "CodexUsageReader extracts passive rate_limits with hashed account key");

        // Same-Team two-seat passive sessions sharing creator_account_id with different creator_user_id
        var seatFileA = Path.Combine(dayDir, "rollout-2026-12-24-seatA.jsonl");
        var seatFileB = Path.Combine(dayDir, "rollout-2026-12-24-seatB.jsonl");
        File.WriteAllText(seatFileA, string.Join("\n",
        [
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(20).ToString("O"), type = "session_meta", payload = new { id = "sess-team-a", creator_account_id = "shared-team-ws", creator_user_id = "user-seat-a" } }),
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(21).ToString("O"), type = "event_msg", payload = new { type = "token_count", rate_limits = new { limit_id = "codex", plan_type = "team", primary = new { used_percent = 20.0, window_minutes = 300, resets_at = resetAt } } } }),
        ]) + "\n", new System.Text.UTF8Encoding(false));
        File.WriteAllText(seatFileB, string.Join("\n",
        [
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(22).ToString("O"), type = "session_meta", payload = new { id = "sess-team-b", creator_account_id = "shared-team-ws", creator_user_id = "user-seat-b" } }),
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(23).ToString("O"), type = "event_msg", payload = new { type = "token_count", rate_limits = new { limit_id = "codex", plan_type = "team", primary = new { used_percent = 80.0, window_minutes = 300, resets_at = resetAt + 3600 } } } }),
        ]) + "\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(seatFileA, t0.AddSeconds(21).UtcDateTime);
        File.SetLastWriteTimeUtc(seatFileB, t0.AddSeconds(23).UtcDateTime);
        _ = reader.RefreshNowForTest();
        var seatObsA = passiveLimits.FirstOrDefault(x => x.RawAccountKey == Bridge.ComputeCompositeAccountKey("shared-team-ws", "user-seat-a"));
        var seatObsB = passiveLimits.FirstOrDefault(x => x.RawAccountKey == Bridge.ComputeCompositeAccountKey("shared-team-ws", "user-seat-b"));
        var sharedLegacy = Bridge.ComputeOpaqueAccountKey("shared-team-ws");
        Check(seatObsA is not null && seatObsB is not null
            && seatObsA.RawAccountKey != seatObsB.RawAccountKey
            && seatObsA.LegacyAccountKey == sharedLegacy
            && seatObsB.LegacyAccountKey == sharedLegacy
            && seatObsA.Windows[0].RemainingPercent == 80.0
            && seatObsB.Windows[0].RemainingPercent == 20.0,
            "CodexUsageReader distinguishes two Team seats sharing creator_account_id via creator_user_id");

        // Mid-session cross-account takeover detection: thread created by Seat A, then continued under Seat B
        // (unexpired 5h reset jumps backward / 7d reset shifts by >10s) must stop emitting passive rate_limits
        // before Seat B's contaminated entries!
        var resumedFile = Path.Combine(dayDir, "rollout-2026-12-24-resumed-takeover.jsonl");
        var seatAReset5h = t0.AddHours(4).ToUnixTimeSeconds();
        var seatAReset7d = t0.AddDays(6).ToUnixTimeSeconds();
        var seatBReset5h = t0.AddHours(2).ToUnixTimeSeconds();
        var seatBReset7d = seatAReset7d + 23;
        File.WriteAllText(resumedFile, string.Join("\n",
        [
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(30).ToString("O"), type = "session_meta", payload = new { id = "sess-resumed-1", creator_account_id = "shared-team-ws", creator_user_id = "user-seat-resumed" } }),
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(31).ToString("O"), type = "event_msg", payload = new { type = "token_count", rate_limits = new { limit_id = "codex", plan_type = "team", primary = new { used_percent = 99.0, window_minutes = 300, resets_at = seatAReset5h }, secondary = new { used_percent = 33.0, window_minutes = 10080, resets_at = seatAReset7d } } } }),
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(32).ToString("O"), type = "event_msg", payload = new { type = "token_count", rate_limits = new { limit_id = "codex", plan_type = "team", primary = new { used_percent = 5.0, window_minutes = 300, resets_at = seatBReset5h }, secondary = new { used_percent = 19.0, window_minutes = 10080, resets_at = seatBReset7d } } } }),
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(33).ToString("O"), type = "event_msg", payload = new { type = "token_count", rate_limits = new { limit_id = "codex", plan_type = "team", primary = new { used_percent = 80.0, window_minutes = 300, resets_at = seatBReset5h }, secondary = new { used_percent = 30.0, window_minutes = 10080, resets_at = seatBReset7d } } } }),
        ]) + "\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(resumedFile, t0.AddSeconds(33).UtcDateTime);
        _ = reader.RefreshNowForTest();
        var resumedKey = Bridge.ComputeCompositeAccountKey("shared-team-ws", "user-seat-resumed");
        var resumedObs = passiveLimits.Where(x => x.RawAccountKey == resumedKey).ToList();
        var cleanReplay = reader.GetCleanPassiveObservations().Where(x => x.RawAccountKey == resumedKey).ToList();
        Check(resumedObs.Count == 1
            && resumedObs[0].Windows[0].RemainingPercent == 1.0
            && !resumedObs[0].IsInitialBackfill
            && cleanReplay.Count == 1
            && cleanReplay[0].IsInitialBackfill
            && cleanReplay[0].Windows[0].RemainingPercent == 1.0,
            "CodexUsageReader detects mid-session cross-account takeover and keeps only pre-takeover clean observation");

        Check(!serializedSnap1.Contains("SecretName", StringComparison.OrdinalIgnoreCase)
            && !serializedSnap1.Contains("hunter2", StringComparison.OrdinalIgnoreCase)
            && !serializedSnap1.Contains("secret@example.com", StringComparison.OrdinalIgnoreCase)
            && !serializedSnap1.Contains("Super Secret Prompt Title", StringComparison.OrdinalIgnoreCase)
            && !serializedSnap1.Contains("acct-uuid-passive-1", StringComparison.OrdinalIgnoreCase),
            "CodexUsageReader retains ZERO PII, prompts, titles, or cwd paths");

        // Pass 2: incremental append — incomplete trailing line does NOT advance past partial bytes;
        // once completed, advances offset and triggers 80% warning + growth rate/ETA!
        clock.Now = t0.AddSeconds(130); // +120s since 100K sample -> 64K growth = 32K tok/min
        var warnLine = JsonSerializer.Serialize(new
        {
            timestamp = clock.Now.ToString("O"),
            type = "event_msg",
            payload = new
            {
                type = "token_count",
                info = new
                {
                    model_context_window = 200_000L,
                    last_token_usage = new { input_tokens = 160_000L, cached_input_tokens = 120_000L, output_tokens = 4_000L, total_tokens = 164_000L }
                }
            }
        });
        // Write only first half (simulating mid-write)
        File.AppendAllText(sessionFile, warnLine[..40], new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(sessionFile, clock.Now.UtcDateTime);
        _ = reader.RefreshNowForTest();
        Check(reader.GetFileByteOffsetForTest(sessionFile) == offset1,
            "Incremental tailer holds byte offset on partial mid-write JSONL line");

        // Complete the line
        File.AppendAllText(sessionFile, warnLine[40..] + "\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(sessionFile, clock.Now.UtcDateTime);
        var snap2 = reader.RefreshNowForTest();
        var offset2 = reader.GetFileByteOffsetForTest(sessionFile);
        Check(offset2 > offset1
            && snap2.RunningTasks[0].Context is { UsedTokens: 164_000, Tone: AgyContextTone.Warning, TokensPerMinute: > 30_000, EstimatedTimeToFull: not null }
            && milestones.Any(m => m.Kind == AgyMilestoneKind.ContextWarning80 && m.Percent == 82),
            "Incremental append computes growth ETA and fires ContextWarning80");

        // Pass 3: 92% critical -> >100% overflow -> compaction drop (>=10K & >=25%)
        clock.Now = t0.AddSeconds(190);
        var critAndCompaction = string.Join("\n",
        [
            JsonSerializer.Serialize(new
            {
                timestamp = clock.Now.ToString("O"),
                type = "event_msg",
                payload = new
                {
                    type = "token_count",
                    info = new { model_context_window = 200_000L, last_token_usage = new { input_tokens = 186_000L, output_tokens = 2_000L, total_tokens = 188_000L } }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = clock.Now.AddSeconds(5).ToString("O"),
                type = "event_msg",
                payload = new
                {
                    type = "token_count",
                    info = new { model_context_window = 200_000L, last_token_usage = new { input_tokens = 204_000L, output_tokens = 1_000L, total_tokens = 205_000L } }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = clock.Now.AddSeconds(10).ToString("O"),
                type = "event_msg",
                payload = new
                {
                    type = "token_count",
                    info = new { model_context_window = 200_000L, last_token_usage = new { input_tokens = 85_000L, cached_input_tokens = 70_000L, output_tokens = 5_000L, total_tokens = 90_000L } }
                }
            }),
        ]) + "\n";
        File.AppendAllText(sessionFile, critAndCompaction, new System.Text.UTF8Encoding(false));
        clock.Now = clock.Now.AddSeconds(12);
        File.SetLastWriteTimeUtc(sessionFile, clock.Now.UtcDateTime);
        var snap3 = reader.RefreshNowForTest();
        Check(milestones.Any(m => m.Kind == AgyMilestoneKind.ContextCritical92)
            && milestones.Any(m => m.Kind == AgyMilestoneKind.ContextOverflow)
            && milestones.Any(m => m.Kind == AgyMilestoneKind.ContextCompacted && m.SavedTokens == 115_000L)
            && snap3.RunningTasks[0].Context?.LastCompactedSavedTokens == 115_000L,
            "CodexUsageReader detects 92% critical, overflow, and compaction (>=10K & >=25% drop)");

        // Pass 4: task_complete -> 4-second stop debounce prevents flicker
        clock.Now = clock.Now.AddSeconds(5);
        File.AppendAllText(sessionFile, JsonSerializer.Serialize(new
        {
            timestamp = clock.Now.ToString("O"),
            type = "event_msg",
            payload = new { type = "task_complete", duration_ms = 180_000 }
        }) + "\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(sessionFile, clock.Now.UtcDateTime);
        _ = reader.RefreshNowForTest();
        Check(reader.IsRunning, "Stop debounce holds IsRunning=true immediately on task_complete");
        clock.Advance(2);
        Check(reader.EvaluateStopDebounceNowForTest(), "Stop debounce still holds IsRunning=true at +2s");
        clock.Advance(3);
        Check(!reader.EvaluateStopDebounceNowForTest(), "Stop debounce clears IsRunning=false after 4s");

        // Multi-step turn usage regression: token_usage_record carries BOTH per-request `usage` and
        // running cumulative `turn_token_usage` / `thread_token_usage`. Summing `turn_token_usage`
        // causes O(N^2) inflation; reader must sum per-request `usage` (including zero-token steps).
        var multiStepFile = Path.Combine(dayDir, "rollout-2026-12-24-multistep.jsonl");
        File.WriteAllText(multiStepFile, string.Join("\n",
        [
            JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(40).ToString("O"), type = "turn_context", payload = new { model = "gpt-6.3-astra", effort = "xhigh" } }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(41).ToString("O"),
                type = "token_usage_record",
                payload = new
                {
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 20_831L, cached_input_tokens = 0L, output_tokens = 170L, total_tokens = 21_001L },
                    turn_token_usage = new { total_tokens = 21_001L },
                    thread_token_usage = new { total_tokens = 21_001L }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(42).ToString("O"),
                type = "token_usage_record",
                payload = new
                {
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 23_605L, cached_input_tokens = 20_828L, output_tokens = 185L, total_tokens = 23_790L },
                    turn_token_usage = new { total_tokens = 44_791L },
                    thread_token_usage = new { total_tokens = 44_791L }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(43).ToString("O"),
                type = "token_usage_record",
                payload = new
                {
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 25_603L, cached_input_tokens = 23_602L, output_tokens = 169L, total_tokens = 25_772L },
                    turn_token_usage = new { total_tokens = 70_563L },
                    thread_token_usage = new { total_tokens = 70_563L }
                }
            }),
            JsonSerializer.Serialize(new
            {
                timestamp = t0.AddSeconds(44).ToString("O"),
                type = "token_usage_record",
                payload = new
                {
                    model = "gpt-6.3-astra",
                    usage = new { input_tokens = 0L, output_tokens = 0L, total_tokens = 0L },
                    turn_token_usage = new { total_tokens = 70_563L },
                    thread_token_usage = new { total_tokens = 70_563L }
                }
            }),
        ]) + "\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTimeUtc(multiStepFile, t0.AddSeconds(44).UtcDateTime);
        var snapMulti = reader.RefreshNowForTest();
        var astraModel = snapMulti.TopModels.FirstOrDefault(m => m.ModelName == "GPT-6.3 Astra (XHigh)");
        Check(astraModel is { Requests: 4, TotalTokens: 70_563L },
            $"CodexUsageReader sums per-request usage instead of cumulative turn_token_usage (got reqs={astraModel?.Requests}, tokens={astraModel?.TotalTokens})");

        // Large >8 MB session file + >1 MB oversized line skip + mid-write oversized line resume regression
        var largeFile = Path.Combine(dayDir, "rollout-2026-12-24-large.jsonl");
        try
        {
            using (var sw = new StreamWriter(largeFile, append: false, new System.Text.UTF8Encoding(false)))
            {
                sw.WriteLine(JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(50).ToString("O"), type = "turn_context", payload = new { model = "gpt-6.3-astra", effort = "low" } }));
                var fillerLine = JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(51).ToString("O"), type = "response_item", payload = new { content = new string('a', 4000) } });
                for (var i = 0; i < 1150; i++) sw.WriteLine(fillerLine); // ~4.6 MB
                // Single oversized >1.2 MB line (exceeds both 512 KB MaxLineBytes and 1 MB ReadChunkBytes)
                sw.Write("{\"type\":\"response_item\",\"payload\":{\"blob\":\"");
                sw.Write(new string('b', 1_250_000));
                sw.WriteLine("\"}}");
                for (var i = 0; i < 1050; i++) sw.WriteLine(fillerLine); // another ~4.2 MB -> total > 10 MB
                sw.WriteLine(JsonSerializer.Serialize(new
                {
                    timestamp = t0.AddSeconds(55).ToString("O"),
                    type = "token_usage_record",
                    payload = new
                    {
                        model = "gpt-6.3-astra",
                        usage = new { input_tokens = 12_000L, output_tokens = 345L, total_tokens = 12_345L },
                        turn_token_usage = new { total_tokens = 999_999L }
                    }
                }));
            }
            File.SetLastWriteTimeUtc(largeFile, t0.AddSeconds(55).UtcDateTime);
            var largeLen1 = new FileInfo(largeFile).Length;
            var snapLarge1 = reader.RefreshNowForTest();
            var lowModel1 = snapLarge1.TopModels.FirstOrDefault(m => m.ModelName == "GPT-6.3 Astra (Low)");
            Check(largeLen1 > 9 * 1024 * 1024
                && reader.GetFileByteOffsetForTest(largeFile) == largeLen1
                && lowModel1 is { Requests: 1, TotalTokens: 12_345L },
                $"CodexUsageReader streams past 8 MB and >1 MB oversized lines without truncation (len={largeLen1}, offset={reader.GetFileByteOffsetForTest(largeFile)}, tokens={lowModel1?.TotalTokens})");

            // Mid-write oversized line (>512 KB without trailing '\n'), then completed + valid record appended
            File.AppendAllText(largeFile, "{\"type\":\"response_item\",\"payload\":{\"blob\":\"" + new string('c', 600_000), new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(largeFile, t0.AddSeconds(56).UtcDateTime);
            _ = reader.RefreshNowForTest();
            var midOversizedOffset = reader.GetFileByteOffsetForTest(largeFile);
            File.AppendAllText(largeFile,
                new string('c', 100_000) + "\"}}\n"
                + JsonSerializer.Serialize(new
                {
                    timestamp = t0.AddSeconds(57).ToString("O"),
                    type = "token_usage_record",
                    payload = new
                    {
                        model = "gpt-6.3-astra",
                        usage = new { input_tokens = 2_000L, output_tokens = 100L, total_tokens = 2_100L },
                        turn_token_usage = new { total_tokens = 888_888L }
                    }
                }) + "\n",
                new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(largeFile, t0.AddSeconds(57).UtcDateTime);
            var snapLarge2 = reader.RefreshNowForTest();
            var lowModel2 = snapLarge2.TopModels.FirstOrDefault(m => m.ModelName == "GPT-6.3 Astra (Low)");
            Check(midOversizedOffset > largeLen1
                && lowModel2 is { Requests: 2, TotalTokens: 14_445L },
                $"CodexUsageReader cleanly resumes after a mid-write oversized line (reqs={lowModel2?.Requests}, tokens={lowModel2?.TotalTokens})");
        }
        finally
        {
            try { File.Delete(largeFile); } catch { }
        }

        // Model formatting checks (o3, gpt-5.3-codex, gpt-5.4, gpt-6.3-astra + all Codex reasoning efforts & fallback)
        Check(CodexUsageReader.FormatCodexModelDisplay("o3", null) == ("o3", "o3")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-5.4", "xhigh") == ("GPT-5.4 (XHigh)", "GPT-5.4 · XHigh")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-5.4", "extra high") == ("GPT-5.4 (XHigh)", "GPT-5.4 · XHigh")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-5.3-codex", "medium") == ("GPT-5.3 Codex (Medium)", "GPT-5.3 Codex · Med")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "ultra") == ("GPT-6.3 Astra (Ultra)", "GPT-6.3 Astra · Ultra")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "persistent") == ("GPT-6.3 Astra (Persistent)", "GPT-6.3 Astra · Persist")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "max") == ("GPT-6.3 Astra (Max)", "GPT-6.3 Astra · Max")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "ultra_high") == ("GPT-6.3 Astra (Ultra High)", "GPT-6.3 Astra · Ultra High")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "turbo") == ("GPT-6.3 Astra (Turbo)", "GPT-6.3 Astra · Turbo")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "none") == ("GPT-6.3 Astra", "GPT-6.3 Astra")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "off") == ("GPT-6.3 Astra", "GPT-6.3 Astra")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "default") == ("GPT-6.3 Astra", "GPT-6.3 Astra")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "user@host") == ("GPT-6.3 Astra", "GPT-6.3 Astra")
            && CodexUsageReader.FormatCodexModelDisplay("gpt-6.3-astra", "../etc") == ("GPT-6.3 Astra", "GPT-6.3 Astra"),
            "Codex model short-name formatter handles GPT/o3/Codex + ultra/persistent/max/future effort tags safely");

        // Live JSONL turn_context effort extraction: ultra + nested reasoning.effort + model_reasoning_effort
        var ultraFile = Path.Combine(sessionsDir, "rollout-ultra.jsonl");
        try
        {
            File.WriteAllText(ultraFile,
                JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(60).ToString("O"), type = "session_meta", payload = new { id = "sess-ultra" } }) + "\n"
                + JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(60).ToString("O"), type = "event_msg", payload = new { type = "task_started", started_at = t0.AddSeconds(60).ToString("O"), model_context_window = 872_000L } }) + "\n"
                + JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(61).ToString("O"), type = "turn_context", payload = new { model = "gpt-6.3-astra", effort = "ultra" } }) + "\n"
                + JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(62).ToString("O"), type = "token_usage_record", payload = new { model = "gpt-6.3-astra", usage = new { input_tokens = 3_000L, output_tokens = 500L, total_tokens = 3_500L } } }) + "\n",
                new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(ultraFile, t0.AddSeconds(62).UtcDateTime);

            var snapUltra = reader.RefreshNowForTest();
            var ultraRun = snapUltra.Running.FirstOrDefault(r => r.ModelName == "GPT-6.3 Astra (Ultra)");
            var ultraTask = snapUltra.RunningTasks.FirstOrDefault(t => t.ModelName == "GPT-6.3 Astra · Ultra");
            var ultraTop = snapUltra.TopModels.FirstOrDefault(m => m.ModelName == "GPT-6.3 Astra (Ultra)");
            Check(ultraRun is { ShortName: "GPT-6.3 Astra · Ultra" }
                && ultraTask is not null
                && ultraTop is { ShortName: "GPT-6.3 Astra · Ultra", TotalTokens: 3_500L },
                $"CodexUsageReader preserves ultra thinking effort across running banner, task row, and 7d top models (run={ultraRun?.ModelName}, task={ultraTask?.ModelName})");

            // Nested reasoning.effort fallback when top-level effort is omitted
            File.AppendAllText(ultraFile,
                JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(65).ToString("O"), type = "turn_context", payload = new { model = "gpt-6.3-astra", reasoning = new { effort = "max" } } }) + "\n",
                new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(ultraFile, t0.AddSeconds(65).UtcDateTime);
            var snapNested = reader.RefreshNowForTest();
            Check(snapNested.Running.Any(r => r.ModelName == "GPT-6.3 Astra (Max)" && r.ShortName == "GPT-6.3 Astra · Max"),
                "CodexUsageReader falls back to nested reasoning.effort when top-level effort is omitted");

            // model_reasoning_effort fallback
            File.AppendAllText(ultraFile,
                JsonSerializer.Serialize(new { timestamp = t0.AddSeconds(68).ToString("O"), type = "turn_context", payload = new { model = "gpt-6.3-astra", model_reasoning_effort = "persistent" } }) + "\n",
                new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(ultraFile, t0.AddSeconds(68).UtcDateTime);
            var snapMre = reader.RefreshNowForTest();
            Check(snapMre.Running.Any(r => r.ModelName == "GPT-6.3 Astra (Persistent)" && r.ShortName == "GPT-6.3 Astra · Persist"),
                "CodexUsageReader falls back to model_reasoning_effort when effort is omitted");
        }
        finally
        {
            try { File.Delete(ultraFile); } catch { }
        }

        // Companion PID tree exclusion in external Codex host-alive check
        var onlyCompanionTree = new (int Pid, int ParentPid, string ExeName)[]
        {
            (100, 1, "Shima.exe"),
            (200, 100, "Shima.CodexQuota.exe"),
            (300, 200, "codex.exe"),
        };
        var withExternalCodex = new (int Pid, int ParentPid, string ExeName)[]
        {
            (100, 1, "Shima.exe"),
            (200, 100, "Shima.CodexQuota.exe"),
            (300, 200, "codex.exe"),
            (400, 50, "codex.exe"),
        };
        Check(!CodexUsageReader.HasExternalCodexProcess(onlyCompanionTree, ownPid: 100, excludedCompanionPid: 200)
            && CodexUsageReader.HasExternalCodexProcess(withExternalCodex, ownPid: 100, excludedCompanionPid: 200),
            "Host-alive check excludes Shima companion and its child codex.exe while detecting external codex.exe");

        // Suspend/Resume 0% idle CPU invariant
        reader.Start();
        Check(reader.IsWatcherActiveForTest, "Started CodexUsageReader attaches FileSystemWatcher");
        reader.SetSuspended(true);
        Check(!reader.IsWatcherActiveForTest && !reader.IsAnyTimerRunningForTest,
            "SetSuspended(true) detaches watcher and disarms all timers (0% idle CPU)");
        reader.SetSuspended(false);
        Check(reader.IsWatcherActiveForTest, "SetSuspended(false) re-attaches watcher on resume");
        reader.Stop();
        Check(!reader.IsWatcherActiveForTest && !reader.IsAnyTimerRunningForTest,
            "Stop() cleanly detaches watcher and disarms all timers");
    }

    private static void HostCodexParityWiringTests(string root)
    {
        Directory.CreateDirectory(root);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        var telemetryTicks = 0;
        host.CodexTelemetryChanged += () => telemetryTicks++;

        var t0 = DateTimeOffset.Parse("2026-12-24T08:00:00Z");
        var key1 = host.Monitor.AccountStoreForTest.RecordLiveSnapshot(
            "abcd1234abcd1234",
            "plus",
            [new("primary", 300, 82.0, t0.AddHours(3))],
            t0,
            out _);

        host.SetCodexAccountAlias(key1, "主号");
        Check(telemetryTicks == 1
            && host.GetCodexParitySnapshot().VisibleAccounts.Single().Alias == "主号"
            && host.GetCodexSettingsAccounts().Single().Alias == "主号",
            "PluginHost forwards Codex alias & parity snapshot APIs");

        host.HideCodexAccount(key1);
        Check(host.HiddenCodexAccountCount == 1
            && host.GetCodexParitySnapshot().VisibleAccounts.Count == 0,
            "PluginHost forwards HideCodexAccount & HiddenCodexAccountCount");

        host.RestoreAllHiddenCodexAccounts();
        Check(host.HiddenCodexAccountCount == 0
            && host.GetCodexParitySnapshot().VisibleAccounts.Count == 1,
            "PluginHost forwards RestoreAllHiddenCodexAccounts");

        // Disable(uninstall: false) preserves accounts.json & aliases; Disable(uninstall: true) cleans them up
        var accountsFile = host.Monitor.AccountStoreForTest.AccountsFilePath;
        Check(File.Exists(accountsFile), "accounts.json created in plugin-data");
        host.Monitor.Disable(uninstall: false);
        Check(File.Exists(accountsFile), "Disable(uninstall: false) preserves accounts.json and aliases");
        host.Monitor.Disable(uninstall: true);
        Check(!File.Exists(accountsFile) && !host.Monitor.Installed,
            "Disable(uninstall: true) cleanly removes accounts.json, salt, and package data");
    }

    private static void HostSuspendAndCodexForeground(string root)
    {
        Directory.CreateDirectory(root);
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Start();
        host.RamCleaner.SetEnabled(true);
        host.RamCleaner.SetShowStandaloneCard(true);
        host.ChooseRight(RamCleanerPlugin.Id);
        host.Sedentary.SetEnabled(true);

        Check(host.RamCleaner.IsPollTimerRunningForTest && host.Sedentary.IsTimerRunningForTest && !host.IsSuspendedForTest,
            "Seam-1: host active baseline before power transitions");

        using var power = new SystemPowerStateService(Dispatcher.CurrentDispatcher);
        host.BindPower(power);

        // Fullscreen suspends Community, Monitor, RamCleaner, while keeping Sedentary timer running
        power.Set(VisualPauseReason.Fullscreen, true);
        Check(host.IsSuspendedForTest
            && host.Community.IsSuspendedForTest
            && host.Monitor.IsSuspendedForTest
            && host.RamCleaner.IsSuspendedForTest
            && !host.RamCleaner.IsPollTimerRunningForTest
            && host.Sedentary.IsTimerRunningForTest,
            "Seam-1: Fullscreen suspends host/Community/Monitor/RamCleaner while Sedentary keeps counting");

        // ManualHide combined with Fullscreen stays suspended when Fullscreen clears
        power.Set(VisualPauseReason.ManualHide, true);
        power.Set(VisualPauseReason.Fullscreen, false);
        Check(host.IsSuspendedForTest
            && host.Community.IsSuspendedForTest
            && host.Monitor.IsSuspendedForTest
            && host.RamCleaner.IsSuspendedForTest
            && !host.RamCleaner.IsPollTimerRunningForTest
            && host.Sedentary.IsTimerRunningForTest,
            "Seam-1: ManualHide keeps host/Community/Monitor/RamCleaner suspended while Sedentary keeps counting");

        // Clearing ManualHide resumes host, RamCleaner polling,
        power.Set(VisualPauseReason.ManualHide, false);
        Check(!host.IsSuspendedForTest
            && !host.Community.IsSuspendedForTest
            && !host.Monitor.IsSuspendedForTest
            && !host.RamCleaner.IsSuspendedForTest
            && host.RamCleaner.IsPollTimerRunningForTest
            && host.Sedentary.IsTimerRunningForTest,
            "Seam-1: clearing ManualHide resumes host, RamCleaner polling");

        // Desktop pause (Locked) suspends host AND stops Sedentary timer
        power.Set(VisualPauseReason.Locked, true);
        Check(host.IsSuspendedForTest && !host.Sedentary.IsTimerRunningForTest && !host.RamCleaner.IsPollTimerRunningForTest,
            "Seam-1: Desktop pause suspends host and stops Sedentary timer");
        power.Set(VisualPauseReason.Locked, false);
        Check(!host.IsSuspendedForTest && host.Sedentary.IsTimerRunningForTest && host.RamCleaner.IsPollTimerRunningForTest,
            "Seam-1: Desktop unlock resumes host and Sedentary timer");

        // CodexMonitor IsForeground accuracy & Disable() clearing _right
        var codexRoot = Path.Combine(root, "codex-fg");
        Directory.CreateDirectory(codexRoot);
        using var codexHost = new PluginHost(Dispatcher.CurrentDispatcher, codexRoot);
        using var codexPower = new SystemPowerStateService(Dispatcher.CurrentDispatcher);
        codexHost.BindPower(codexPower);

        Check(!codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground starts false");
        codexHost.NotifyCodexVisibility(true);
        Check(codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground tracks _activeVisible=true");

        codexPower.Set(VisualPauseReason.Fullscreen, true);
        Check(!codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground becomes false while suspended (Fullscreen)");
        codexPower.Set(VisualPauseReason.Fullscreen, false);
        Check(codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground restores when resumed while visible");

        codexPower.Set(VisualPauseReason.ManualHide, true);
        Check(!codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground becomes false while suspended (ManualHide)");
        codexPower.Set(VisualPauseReason.ManualHide, false);

        codexHost.NotifyCodexVisibility(false);
        Check(!codexHost.Monitor.IsForeground, "P2-5: CodexMonitor IsForeground becomes false when visibility clears");

        // Verify _right does NOT force IsForeground=true and Disable() clears _right so re-enabling does not resurrect pin
        if (!PluginProcessManager.Elevated)
        {
            var pkg = new CodexPackage(codexRoot);
            pkg.Install();
            pkg.SetRight(true);
            codexHost.Monitor.Start();
            Check(codexHost.Monitor.Enabled && codexHost.Monitor.IsRightForTest && !codexHost.Monitor.IsForeground,
                "P2-5: pinned _right=true does NOT keep IsForeground=true when not actively visible");

            codexHost.NotifyCodexVisibility(true);
            Check(codexHost.Monitor.IsForeground, "P2-5: pinned Codex becomes foreground only when actively visible");
            codexHost.SetDesktopSuspended(true);
            Check(!codexHost.Monitor.IsForeground, "P2-5: pinned Codex is NOT foreground while suspended");
            codexHost.SetDesktopSuspended(false);
            codexHost.NotifyCodexVisibility(false);
            Check(!codexHost.Monitor.IsForeground, "P2-5: pinned Codex drops foreground when island hides right split");

            // PL-04: Suspend(true) stops _restart timer and guards Launch() so sidecar cannot launch while suspended
            codexHost.Monitor.SimulateFailureForTest(RpcFault.Exit);
            Check(codexHost.Monitor.IsRestartTimerRunningForTest,
                "PL-04: failure arms _restart timer while active");
            codexHost.SetDesktopSuspended(true);
            var genWhileSuspended = codexHost.Monitor.LaunchGenerationForTest;
            Check(!codexHost.Monitor.IsRestartTimerRunningForTest,
                "PL-04: Suspend(true) stops _restart timer immediately");
            codexHost.Monitor.InvokeLaunchForTest();
            Check(codexHost.Monitor.LaunchGenerationForTest == genWhileSuspended
                && !codexHost.Monitor.IsRestartTimerRunningForTest,
                "PL-04: Launch() is blocked while suspended");
            codexHost.Monitor.SimulateFailureForTest(RpcFault.Exit);
            Check(!codexHost.Monitor.IsRestartTimerRunningForTest,
                "PL-04: Failed() while suspended does not re-arm _restart timer");
            codexHost.SetDesktopSuspended(false);
            Check(codexHost.Monitor.LaunchGenerationForTest > genWhileSuspended,
                "PL-04: Suspend(false) resumes pending retry cleanly");

            codexHost.Monitor.Disable(uninstall: false);
            Check(!codexHost.Monitor.Enabled && !codexHost.Monitor.IsRightForTest && !pkg.Right,
                "P2-5: Disable() clears in-memory _right and on-disk right pin");

            codexHost.Monitor.Start(confirmed: true);
            Check(codexHost.Monitor.Enabled && !codexHost.Monitor.IsRightForTest && !pkg.Right,
                "P2-5: re-enabling after Disable() does not resurrect old right-split pin");
            codexHost.Monitor.Disable(uninstall: true);
        }
    }

    private static void Storage(string root)
    {
        var package = new CodexPackage(root);
        Check(!package.Granted, "fresh install cannot execute");
        package.Install();
        using (package.Pin()) Check(package.Granted, "verified package and grant");
        var grants = new PluginGrantStore(root);
        Check(!grants.IsGranted(CodexPackage.Id, "other", package.Digest) &&
            !grants.IsGranted(CodexPackage.Id, CodexPackage.Origin, "other"), "source and digest binding");
        File.AppendAllText(package.Executable, "modified");
        bool rejected = false;
        try { using var pin = package.Pin(); }
        catch (IOException) { rejected = true; }
        Check(rejected, "modified executable denied");
        package.Revoke();
        var unrelated = Path.Combine(root, "outside");
        File.WriteAllText(unrelated, "fixture");
        var extra = Path.Combine(package.Data, "unexpected");
        File.WriteAllText(extra, "fixture");
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Monitor.Disable(uninstall: true);
        Check(host.Monitor.Status == "等待清理" && File.Exists(extra), "deferred cleanup preserves foreign file");
        File.Delete(extra);
        package.Uninstall();
        Check(File.Exists(unrelated) && !package.Granted && !Directory.Exists(package.Package) &&
            !Directory.Exists(package.Data), "only managed files removed");
    }

    private static void Transport()
    {
        if (PluginProcessManager.Elevated)
        {
            bool refused = false;
            try { using var process = new PluginProcessManager(Environment.ProcessPath!, AppContext.BaseDirectory, "--worker silent"); }
            catch (UnauthorizedAccessException) { refused = true; }
            Check(refused, "elevated host rejects plugin launch");
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        var updates = new List<RpcUpdate>();
        void Deliver(Guid _, RpcUpdate update) => updates.Add(update);
        foreach (var (mode, expected) in new[] { ("overflow", RpcFault.Overflow), ("timeout", RpcFault.Timeout),
            ("invalid", RpcFault.Invalid), ("throttle", RpcFault.Throttled) })
        {
            updates.Clear();
            var child = Child(mode);
            using var handle = Process.GetProcessById(child.Process.Id);
            using var session = new StdioJsonRpcTransport(child, dispatcher, Allowed, Deliver);
            var watch = Stopwatch.StartNew();
            int ticks = 0;
            Until(() => { ticks++; return updates.Any(u => u.Fault == expected); }, mode + " stopped", 7000);
            Check(handle.WaitForExit(1000) && ticks > 1 && (mode != "overflow" || watch.ElapsedMilliseconds < 3000) &&
                (mode != "timeout" || watch.ElapsedMilliseconds >= 4900), mode + " responsive and child gone");
        }
        updates.Clear();
        using (var session = new StdioJsonRpcTransport(Child("malformed"), dispatcher, Allowed, Deliver))
        {
            Until(() => updates.LastOrDefault()?.Snapshot?.Seq == 6 && session.Invalid >= 6,
                "arrays, ids, foreign sessions, duplicate keys and old seq rejected");
            int count = updates.Count;
            Check(session.Refresh() && !session.Refresh(), "one refresh in flight");
            Until(() => !session.InFlight, "accepted action unlocks");
            Check(updates.Count == count, "ack is not a sample");
        }
        updates.Clear();
        using (var session = new StdioJsonRpcTransport(Child("silent"), dispatcher, Allowed with { Actions = [] }, Deliver))
        {
            Until(() => session.Ready && updates.Count == 1, "restricted session connected");
            Check(!session.Refresh(), "grant removes invoke");
            session.Suspend(true);
            session.Suspend(true);
            Until(() => session.Received == 3, "single suspend edge");
            Check(updates.Count == 1, "suspended buffer held");
            session.Suspend(false);
            session.Suspend(false);
            Until(() => session.Received == 4 && updates.Last().Snapshot?.Seq == 4, "single resume edge");
            Check(updates.All(u => u.Notice == null), "paused notices discarded");
            session.SetActiveVisibility(true);
            session.SetActiveVisibility(true);
            Until(() => session.Received == 5 && updates.Any(u => u.NoticeDetail?.Kind == "recovered"),
                "lifecycle.cadence active + structured recovery notice");
            var rec = updates.Last(u => u.NoticeDetail?.Kind == "recovered").NoticeDetail!;
            Check(rec.WindowMinutes == 300 && rec.RemainingPercent == 85 && rec.Id == "rec-1",
                "structured recovery notice metadata validated");
            session.SetActiveVisibility(false);
            Until(() => session.Received == 6, "lifecycle.cadence background");
        }
        updates.Clear();
        using (var session = new StdioJsonRpcTransport(Child("noAck"), dispatcher, Allowed, Deliver))
        {
            Until(() => session.Ready, "nonresponsive button fixture");
            Check(session.Refresh(), "invoke sent");
            Until(() => !session.InFlight, "action timeout unlocks without retry", 6500);
        }
        updates.Clear();
        Guid old;
        using (var session = new StdioJsonRpcTransport(Child("flood"), dispatcher, Allowed, Deliver))
        {
            old = session.SessionId;
            Check(SpinWait.SpinUntil(() => session.Received >= 40, 4000) && session.Pending == 1,
                "UI deliberately blocked: 40+ frames, one pending callback");
        }
        using var next = new StdioJsonRpcTransport(Child("silent"), dispatcher, Allowed, Deliver);
        Until(() => updates.Count != 0, "fresh session");
        Check(next.SessionId != old && updates.Count == 1 && updates[0].Snapshot?.Seq == 1,
            "queued old callback cannot revive snapshot");

        // Fast non-blocking UI-thread Dispose terminates job immediately without waiting on pipe teardown
        var fastChild = Child("silent");
        using var fastHandle = Process.GetProcessById(fastChild.Process.Id);
        var fastSession = new StdioJsonRpcTransport(fastChild, dispatcher, Allowed, Deliver);
        Until(() => fastSession.Ready, "fast-dispose session ready");
        var disposeWatch = Stopwatch.StartNew();
        fastSession.Dispose();
        disposeWatch.Stop();
        Check(disposeWatch.ElapsedMilliseconds < 500 && fastHandle.WaitForExit(1000),
            "UI-thread Dispose returns immediately and kills sidecar job cleanly");

        // UI-thread control channel overflow (e.g. SetLanguage while child stdin stalls) must never deadlock or block UI thread
        updates.Clear();
        var stallChild = Child("stall-stdin");
        using var stallHandle = Process.GetProcessById(stallChild.Process.Id);
        using (var stallSession = new StdioJsonRpcTransport(stallChild, dispatcher, Allowed, Deliver))
        {
            Until(() => stallSession.Ready && updates.Count >= 1, "stall-stdin session ready");
            var overflowWatch = Stopwatch.StartNew();
            for (var i = 0; i < 4000 && !stallSession.Failed; i++)
            {
                stallSession.SetLanguage((i & 1) == 0);
            }
            overflowWatch.Stop();
            Until(() => updates.Any(u => u.Fault == RpcFault.Overflow), "UI-thread control overflow delivered RpcFault.Overflow", 3000);
            Check(stallSession.Failed && overflowWatch.ElapsedMilliseconds < 500 && stallHandle.WaitForExit(1000),
                $"UI-thread control overflow non-blocking ({overflowWatch.ElapsedMilliseconds}ms) and sidecar killed cleanly");
        }
    }

    internal static void Live(string root)
    {
        Check(CodexClient.Find() != null, "compatible local Codex executable found");
        using var host = new PluginHost(Dispatcher.CurrentDispatcher, root);
        host.Start();
        var monitor = host.Monitor;
        Check(!monitor.Enabled, "no implicit live grant");
        monitor.Start(confirmed: true);
        PluginView? View() => host.Store.Find(CodexPackage.Id);
        Until(() => View()?.Snapshot != null || monitor.Status is not "正在连接 Codex…", "local app-server returned", 40000);
        Check(View()?.Snapshot?.Blocks.OfType<PluginProgress>().Any() == true && monitor.LastSuccess != null,
            "local quota parsed · " + monitor.Status);
        host.ChooseRight(CodexPackage.Id);
        Check(host.Store.RightId == CodexPackage.Id, "live right selection");
        var previous = monitor.LastSuccess;
        host.Store.Retry(CodexPackage.Id);
        Until(() => monitor.LastSuccess > previous, "manual refresh resampled", 40000);
        using var power = new SystemPowerStateService(Dispatcher.CurrentDispatcher);
        host.BindPower(power);
        power.Set(VisualPauseReason.Locked, true);
        power.Set(VisualPauseReason.DisplayOff, true);
        power.Set(VisualPauseReason.Locked, false);
        previous = monitor.LastSuccess;
        host.Store.Retry(CodexPackage.Id);
        Pump(300, () => { });
        Check(monitor.LastSuccess == previous, "still suspended until last desktop bit clears");
        power.Set(VisualPauseReason.DisplayOff, false);
        Until(() => monitor.LastSuccess > previous, "resume obtains one current sample", 40000);
        host.Notes.SetEnabled(true);
        host.ChooseRight(QuickNotesPlugin.Id);
        Check(host.Store.RightId == QuickNotesPlugin.Id, "notes can replace the live slot");
        host.ChooseRight(CodexPackage.Id);
        host.Notes.SetEnabled(false);
        Check(host.Store.RightId == CodexPackage.Id && monitor.Enabled, "notes toggle preserves live selection");
        File.Delete(Path.Combine(root, "plugin-grants.json"));
        host.Store.Retry(CodexPackage.Id);
        Check(!monitor.Enabled && View() == null && host.Store.RightId == null, "old action checks revoked grant");
        monitor.Disable(uninstall: true);
        Until(() => !monitor.Installed, "clean temporary live install");
    }
}
