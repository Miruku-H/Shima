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
        Sampling();
        Storage(Path.Combine(root, "quota 子目录"));
        Transport();
        KillTest();
        Console.WriteLine("PASS Wave 2 · adapter / transport / grants / Job Object");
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
        int alerts = 0;
        PluginSnapshot? snapshot = null;
        var quota = new Quota(false, (method, data) =>
        {
            if (method == "notice.show") alerts++;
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
            snapshot.Blocks.OfType<PluginProgress>().First().ValueText?.Contains(
                DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime().ToString("MM-dd HH:mm")) == true,
            "multi-bucket selection, remaining fraction, durations and local reset");
        var fallback = new { rateLimitsByLimitId = (object?)null, rateLimits = new { limitId = "codex",
            primary = new { usedPercent = 26.5, windowDurationMins = 300.0 } } };
        Check(quota.Publish(Read(fallback), now) && snapshot?.RightSplit?.Text == "73.5%" &&
            snapshot.Summary.Contains("5 小时"), "null bucket fallback, fractional percentage");
        Check(!quota.Publish(Read(new { rateLimitsByLimitId = new { other = Bucket(90) }, rateLimits = Bucket(50) }), now)
            && !Send(Bucket(50, id: "other")), "no fallback across buckets");
        Check(Send(Bucket(100, 45)) && snapshot?.Summary.Contains("45 分钟剩余 0% · 已用完") == true &&
            snapshot.Blocks.OfType<PluginProgress>().Count() == 1, "single actual window, depleted");
        Check(Send(Bucket(null)) && snapshot?.Summary.Contains("暂无数据") == true && snapshot.RightSplit == null,
            "missing is not zero");
        quota.Baseline();
        alerts = 0;
        foreach (int left in new[] { 16, 14, 13, 12, 19, 14 }) Send(Bucket(100 - left, reset: reset));
        Check(alerts == 1, "16 to 14 alerts once, no alert through 13, 12 and a rebound below 20");
        Send(Bucket(79, reset: reset));
        Send(Bucket(86, reset: reset));
        Check(alerts == 2, "21 to 14 re-arms");
        Send(Bucket(88, reset: reset + 1));
        Check(alerts == 2, "reset jitter does not re-arm");
        Send(Bucket(88, reset: reset + 300));
        Check(alerts == 3, "new cycle re-arms");
        quota.Baseline();
        Send(Bucket(88));
        Check(alerts == 3, "first low observation is silent");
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
        store.Changed += _ => visuals++;
        PluginSnapshot? sample = null;
        void Notify(string method, object data)
        {
            events.Add(method);
            if (method == "state.clear") { store.Remove("quota"); tracker = new(clock); }
            if (method == "state.status") statuses.Add(JsonSerializer.SerializeToElement(data).GetProperty("code").GetString()!);
            if (method != "state.upsert") return;
            sample = SepPayloadValidator.ParseSnapshot(JsonSerializer.SerializeToUtf8Bytes(data), Allowed);
            if (!tracker.TryAccept(sample)) throw new InvalidOperationException("lease rejected");
            store.Upsert(new("quota", "quota", "fixture", sample, tracker.Freshness));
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
        Check(visuals == 1 && sample?.Seq == 2 && tracker.TimeToNextTransition == TimeSpan.FromSeconds(900),
            "unchanged real action blocks silently renew");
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
        Account("fixture-b");
        Check(store.Enabled.Count == 0 && events.Last() == "state.clear", "account comparison clears before new balance");
        Limits(90);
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
        Check(store.Enabled.Count == 0, "account event invalidates in-flight read");
        Reply(new { account = (object?)null });
        Check(statuses.Last() == "login", "not signed in");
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
        host.SetEnabled(true);
        Until(() => host.Store.Enabled.Count == 2, "live and sample coexist");
        host.ChooseRight(QuotaSample.Id);
        Check(host.Store.RightId == QuotaSample.Id, "sample can replace the live slot");
        host.ChooseRight(CodexPackage.Id);
        host.SetEnabled(false);
        Check(host.Store.RightId == CodexPackage.Id && monitor.Enabled, "sample toggle preserves live selection");
        File.Delete(Path.Combine(root, "plugin-grants.json"));
        host.Store.Retry(CodexPackage.Id);
        Check(!monitor.Enabled && View() == null && host.Store.RightId == null, "old action checks revoked grant");
        monitor.Disable(uninstall: true);
        Until(() => !monitor.Installed, "clean temporary live install");
    }
}
