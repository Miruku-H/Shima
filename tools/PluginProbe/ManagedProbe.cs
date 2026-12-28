using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima;
using Shima.Core;
using Shima.Plugins;
using static PluginProbe.Program;

namespace PluginProbe;

internal static partial class ManagedProbe
{
    private static readonly PluginManifest Allowed = new("codex-quota", "1.0.0",
        ["right_split", "expanded_card", "transient_notice"], ["invoke"]);
    // Hosted Windows runners can be elevated. Only the probe itself can be a
    // fixture worker. Production plugin launch still requires a standard user.
    private sealed class FixtureProcess(string mode)
        : JobBoundProcess(Environment.ProcessPath!, AppContext.BaseDirectory, "--worker " + mode);

    private static JobBoundProcess Child(string mode) => PluginProcessManager.Elevated
        ? new FixtureProcess(mode)
        : new PluginProcessManager(Environment.ProcessPath!, AppContext.BaseDirectory, "--worker " + mode);

    internal static int Victim()
    {
        using var child = Child("silent");
        Console.WriteLine(child.Process.Id);
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    private static void KillTest()
    {
        using var victim = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--victim")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            using var child = Process.GetProcessById(int.Parse(victim.StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult()!));
            var elapsed = Stopwatch.StartNew();
            victim.Kill(entireProcessTree: false);
            Check(child.WaitForExit(1000) && elapsed.ElapsedMilliseconds <= 1000,
                $"job close after host kill {elapsed.Elapsed.TotalMilliseconds:F2} ms");
        }
        finally { if (!victim.HasExited) victim.Kill(); }
    }

    internal static int Worker(string mode)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var init = JsonDocument.Parse(Console.ReadLine()!);
        if (mode == "timeout") Thread.Sleep(15000);
        if (mode == "overflow")
        {
            Console.Error.Write(new string('E', 512 * 1024));
            Console.Write(new string('x', 65537));
            Console.Out.Flush();
            Thread.Sleep(15000);
        }
        Console.WriteLine("""{"jsonrpc":"2.0","id":"h1","result":{"protocolMajor":1,"slots":["right_split","expanded_card","transient_notice"],"blocks":["header","text","progress_bar","actions"],"actions":["invoke"]}}""");
        if (mode == "invalid")
            for (int n = 0; n < 10; n++) Console.WriteLine("[]");
        if (mode == "malformed")
        {
            Console.WriteLine("[]");
            Console.WriteLine("""{"jsonrpc":"2.0","id":1,"method":"state.clear","params":{}}""");
            Console.WriteLine("""{"jsonrpc":"2.0","method":"state.clear","params":{"sessionId":"00000000-0000-0000-0000-000000000000"}}""");
            Console.WriteLine("""{"jsonrpc":"2.0","method":"state.clear","params":{},"params":{}}""");
        }
        var timer = Stopwatch.StartNew();
        long seq = 0;
        void Write(long number)
        {
            var percent = 73 + number % 2;
            Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "state.upsert",
                @params = new { activityId = "codex-main", seq = number, observedAt = DateTimeOffset.UtcNow,
                    leaseSeconds = 900, summary = "Remaining", rightSplit = new { text = percent + "%", ringValue = percent / 100d },
                    card = new { blocks = new[] { new { type = "progress_bar", value = percent / 100d, label = "Remaining" } } } } }));
        }
        if (mode == "flood")
            while (true)
            {
                Write(++seq);
                var wait = (int)(seq * 10 - timer.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
            }
        if (mode == "throttle")
        {
            for (int n = 0; n < 2000; n++)
                Console.WriteLine("""{"jsonrpc":"2.0","method":"state.clear","params":{}}""");
        }
        if (mode == "malformed")
        {
            Write(5);
            Write(5);
            Write(4);
            Write(6);
        }
        else Write(++seq);
        if (mode == "stall-stdin")
        {
            Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite);
        }
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            if (mode == "noAck") continue;
            if (doc.RootElement.TryGetProperty("id", out var id))
                Console.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result = new { } }));
            else if (doc.RootElement.GetProperty("method").GetString() == "lifecycle.suspend")
            {
                Write(++seq);
                Console.WriteLine("""{"jsonrpc":"2.0","method":"notice.show","params":{"noticeId":"old"}}""");
                Write(++seq);
            }
            else if (doc.RootElement.GetProperty("method").GetString() == "lifecycle.resume") Write(++seq);
            else if (doc.RootElement.GetProperty("method").GetString() == "lifecycle.cadence")
            {
                var active = doc.RootElement.GetProperty("params").GetProperty("active").GetBoolean();
                Write(++seq);
                if (active)
                    Console.WriteLine("""{"jsonrpc":"2.0","method":"notice.show","params":{"noticeId":"rec-1","kind":"recovered","windowMinutes":300,"remainingPercent":85,"message":"Codex 5h quota recovered to 85%"}}""");
            }
        }
        return 0;
    }

    internal static int Benchmark(int seconds)
    {
        KillTest();
        var success = true;
        foreach (var mode in new[] { "none", "silent", "flood" })
        {
            try { Measure(mode, seconds); }
            catch (InvalidOperationException error) { Console.Error.WriteLine("FAIL " + error); success = false; }
        }
        return success ? 0 : 1;
    }

    private static void Measure(string mode, int seconds)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var host = Process.GetCurrentProcess();
        var island = new IslandWindow { ShowActivated = false, Opacity = 0 };
        var store = new PluginStateStore();
        var sessions = new List<StdioJsonRpcTransport>();
        var children = new List<Process>();
        var frames = new List<double>();
        var clock = new Stopwatch();
        int allPeak = 0;
        var queued = new HashSet<DispatcherOperation>();
        void Enqueued(object? sender, DispatcherHookEventArgs args)
        {
            lock (queued)
            {
                queued.Add(args.Operation);
                allPeak = Math.Max(allPeak, queued.Count);
            }
        }
        void Dequeued(object? sender, DispatcherHookEventArgs args)
        {
            lock (queued) queued.Remove(args.Operation);
        }
        int peak = 0, idle = 0, attached = 0, renders = 0, cycles = 0, stillMoving = 0;
        long last = 0;
        bool listening = false, dot = false;
        void Frame(object? sender, EventArgs e)
        {
            if (!island.IsRenderHooked)
            {
                CompositionTarget.Rendering -= Frame;
                listening = false;
                return;
            }
            var now = Stopwatch.GetTimestamp();
            if (last != 0 && clock.IsRunning) frames.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
        }
        void Animate()
        {
            // Keep only this invisible benchmark window on the same synthetic active desktop.
            // Never wake the physical screen, change OS power settings or touch a running Shima.
            island.SetVisualPauseForTest(VisualPauseReason.Desktop | VisualPauseReason.Fullscreen, false);
            island.SetDotMode(dot = !dot);
            if (clock.IsRunning && island.IsRenderHooked) cycles++;
            if (!island.IsRenderHooked) Console.WriteLine($"Not animating: paused={island.IsVisualSuspended} visible={island.IsVisible}");
            last = 0;
            if (!listening) CompositionTarget.Rendering += Frame;
            listening = true;
        }
        try
        {
            island.SetFullscreenBehavior(FullscreenBehavior.AlwaysShow);
            island.SetLightSurfaceForTest(false);
            island.AttachPlugins(store);
            island.Show();
            island.SetActivityForTest(new Shima.Contracts.IslandActivity { Id = "time", ProviderId = "clock",
                Title = "10:00", MainSlotWeight = Shima.Contracts.IslandSlotWeights.ClockFallback }, false);
            island.SetDotMode(false);
            for (int i = 0; i < (mode == "none" ? 0 : mode == "silent" ? 3 : 1); i++)
            {
                string key = "probe" + i;
                var child = Child(mode);
                children.Add(child.Process);
                sessions.Add(new(child, dispatcher, Allowed, (_, message) =>
                {
                    if (message.Snapshot == null) return;
                    store.Upsert(new(key, key, "test", message.Snapshot, PluginFreshness.Fresh));
                    if (key == "probe0") store.SetRight(key);
                    renders++;
                }));
            }
            Until(() => store.Enabled.Count == sessions.Count, mode + " sources ready", 12000);
            Animate();
            Pump(6000, () => { });
            var cpu = host.TotalProcessorTime;
            var cpuChildren = children.Sum(c => c.TotalProcessorTime.TotalMilliseconds);
            var seq = sessions.Sum(s => s.Received);
            var ws = new List<long>();
            var childWs = new List<long>();
            int next = 0, sample = 0;
            renders = 0;
            dispatcher.Hooks.OperationPosted += Enqueued;
            dispatcher.Hooks.OperationStarted += Dequeued;
            dispatcher.Hooks.OperationAborted += Dequeued;
            clock.Start();
            Pump(seconds * 1000, () =>
            {
                peak = Math.Max(peak, sessions.Sum(s => s.Pending));
                if (clock.ElapsedMilliseconds >= next && next < seconds * 1000)
                {
                    next += 10000;
                    Animate();
                }
                if (clock.ElapsedMilliseconds >= sample)
                {
                    sample += 1000;
                    host.Refresh();
                    ws.Add(host.WorkingSet64);
                    childWs.Add(children.Sum(c => { c.Refresh(); return c.WorkingSet64; }));
                    if (next - clock.ElapsedMilliseconds < 5000)
                    {
                        // Measure detachment only after springs stop. Report late animation separately.
                        if (island.HasActiveAnimationForTest) { stillMoving++; return; }
                        idle++;
                        if (island.IsRenderHooked) attached++;
                    }
                }
            });
            clock.Stop();
            dispatcher.Hooks.OperationPosted -= Enqueued;
            dispatcher.Hooks.OperationStarted -= Dequeued;
            dispatcher.Hooks.OperationAborted -= Dequeued;
            frames.Sort();
            double childCpu = children.Sum(c => c.TotalProcessorTime.TotalMilliseconds) - cpuChildren;
            double hostCpu = (host.TotalProcessorTime - cpu).TotalMilliseconds;
            long inputs = sessions.Sum(s => s.Received) - seq;
            Console.WriteLine($"mode={mode} duration_s={clock.Elapsed.TotalSeconds:F3} warmup_s=6 host_cpu_ms={hostCpu:F2} child_cpu_ms={childCpu:F2} " +
                $"host_ws_avg_MiB={ws.Average()/1048576:F2} child_ws_avg_MiB={childWs.Average()/1048576:F2} " +
                $"peak_dispatcher_queue={allPeak} sampled_peak_pending_plugin_callbacks={peak} input_frames={inputs} delivered={renders} " +
                $"cycles={cycles} frames={frames.Count} p95_ms={frames.ElementAtOrDefault((int)(frames.Count * .95)):F3} idle_hooked={attached}/{idle} late_motion_samples={stillMoving}");
            Check(cycles >= Math.Max(1, seconds / 10) && frames.Count > 0 && peak <= sessions.Count && idle >= seconds * 0.30 && attached == 0 && sessions.All(s => s.Ready)
                && (mode != "flood" || inputs >= seconds * 98), mode + " bounded, animated and detached");
        }
        finally
        {
            CompositionTarget.Rendering -= Frame;
            foreach (var session in sessions) session.Dispose();
            island.Close();
        }
    }

    private static void Pump(int ms, Action tick)
    {
        var frame = new DispatcherFrame();
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { tick(); if (watch.ElapsedMilliseconds >= ms) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
