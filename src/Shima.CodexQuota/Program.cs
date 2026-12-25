using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace Shima.CodexQuota;

internal static class Program
{
    private static readonly JavaScriptSerializer Writer = new();
    private static readonly BlockingCollection<Tuple<int, XElement>> Messages = new(32);
    private static Process _server;
    private static Bridge _bridge;
    private static string _path;
    private static bool _english, _paused, _foreground;
    private static int _generation;

    private static readonly ReconnectSchedule Retry = new();
    private static readonly Quota SessionQuota = new(false, (method, data) =>
    {
        if (method == "state.upsert") Retry.Connected();
        Notify(method, data);
    });

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int kind);
    [DllImport("kernel32.dll")]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    private static void Drain(Stream input, int source)
    {
        new Thread(() =>
        {
            try
            {
                using var stream = new BufferedStream(input);
                while (ServerInput.Read(stream, source != 0) is XElement data) Messages.Add(Tuple.Create(source, data));
            }
            catch (Exception e) when (e is IOException or XmlException or InvalidDataException or ObjectDisposedException)
            { /* Only signal disconnection. No input is logged. */ }
            finally { Messages.Add(Tuple.Create(source, (XElement)null)); }
        }) { IsBackground = true }.Start();
    }

    private static void Output(object data) => Console.WriteLine(Writer.Serialize(data));
    private static void Notify(string method, object data) => Output(new { jsonrpc = "2.0", method, @params = data });

    private static void Stop()
    {
        _generation++;
        _bridge = null;
        if (_server == null) return;
        try { if (!_server.HasExited) _server.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        _server.Dispose();
        _server = null;
    }

    private static void Connect()
    {
        if (_paused || _bridge != null) return;
        Retry.Cancel();
        if (string.IsNullOrEmpty(_path) || !File.Exists(_path))
        {
            Notify("state.status", new { code = "missing" });
            return;
        }
        var start = new ProcessStartInfo(_path, "app-server")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        _server = Process.Start(start);
        var errors = _server.StandardError.BaseStream;
        new Thread(() =>
        {
            try { errors.CopyTo(Stream.Null, 4096); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }) { IsBackground = true }.Start();
        Drain(_server.StandardOutput.BaseStream, ++_generation);
        _bridge = new Bridge(_english, Notify, data => _server.StandardInput.WriteLine(Writer.Serialize(data)), SessionQuota, _foreground);
        _bridge.Initialize(DateTimeOffset.UtcNow);
    }

    private static void Control(XElement message)
    {
        var now = DateTimeOffset.UtcNow;
        switch ((string)message.Element("method"))
        {
            case "lifecycle.language":
                _english = (string)message.Element("params")?.Element("language") == "en";
                _bridge?.SetLanguage(_english, now);
                break;
            case "lifecycle.suspend":
                _paused = true;
                _bridge?.Suspend(true, now);
                break;
            case "lifecycle.resume":
                _paused = false;
                if (_bridge == null || _bridge.ShouldRecycleOnRefresh) { Stop(); Connect(); }
                else _bridge.Suspend(false, now);
                break;
            case "lifecycle.cadence":
                _foreground = (string)message.Element("params")?.Element("active") == "true";
                _bridge?.SetForeground(_foreground, now);
                break;
            case "action.invoke":
                if ((string)message.Element("params")?.Element("actionId") != "refresh" ||
                    message.Element("id") == null) return;
                Output(new { jsonrpc = "2.0", id = message.Element("id").Value, result = new { } });
                if (_paused) return;
                if (_bridge == null || _bridge.ShouldRecycleOnRefresh) { Stop(); Connect(); }
                else _bridge.Refresh(now);
                break;
        }
    }

    private static int Main(string[] args)
    {
        // A grandchild must never keep the host's control pipes alive.
        foreach (var kind in new[] { -10, -11, -12 })
            if (!SetHandleInformation(GetStdHandle(kind), 1, 0)) return 1;
        Console.OutputEncoding = new UTF8Encoding(false);
        var host = new BufferedStream(Console.OpenStandardInput());
        var init = ServerInput.Read(host, false);
        if ((string)init?.Element("method") != "initialize") return 1;
        _path = args.Length == 1 ? args[0] : null;
        _english = (string)init.Element("params")?.Element("language") == "en";
        _paused = (string)init.Element("params")?.Element("suspended") == "true";
        _foreground = (string)init.Element("params")?.Element("active") == "true";
        Output(new { jsonrpc = "2.0", id = init.Element("id").Value, result = new
        {
            protocolMajor = 1, slots = new[] { "right_split", "expanded_card", "transient_notice" },
            blocks = new[] { "header", "progress_bar", "text", "actions" }, actions = new[] { "invoke" }
        } });
        Drain(host, 0);
        var connect = true;
        while (true)
        {
            try
            {
                if (connect) { connect = false; Connect(); }
                var now = DateTimeOffset.UtcNow;
                if (_bridge == null && Retry.Delay(now, _paused) == 0)
                {
                    // A desktop update can move the executable. Let the host rediscover and verify it.
                    if (!File.Exists(_path)) return 1;
                    Connect();
                }
                var delay = _bridge == null ? Retry.Delay(now, _paused) :
                    (int)Math.Min(300000, Math.Max(0, Math.Ceiling((_bridge.Deadline - DateTimeOffset.UtcNow).TotalMilliseconds)));
                if (Messages.TryTake(out var item, delay))
                {
                    if (item.Item1 == 0)
                    {
                        if (item.Item2 == null) { Stop(); return 0; }
                        Control(item.Item2);
                    }
                    else if (item.Item1 == _generation)
                    {
                        if (item.Item2 == null) throw new IOException();
                        _bridge.Receive(item.Item2, DateTimeOffset.UtcNow);
                    }
                }
                _bridge?.Tick(DateTimeOffset.UtcNow);
                if (_bridge?.Incompatible == true) Stop();
                else if (_bridge?.NeedsReconnect == true)
                {
                    Stop();
                    Retry.Failed(DateTimeOffset.UtcNow);
                }
            }
            catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException)
            {
                Stop();
                var missing = e is Win32Exception { NativeErrorCode: 2 or 3 or 193 };
                if (!missing) Retry.Failed(DateTimeOffset.UtcNow);
                Notify("state.status", new { code = missing ? "missing" : "retry" });
            }
        }
    }
}
