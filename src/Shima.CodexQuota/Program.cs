using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization.Json;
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
    private static bool _english, _paused;
    private static int _generation;

    // Deliberately avoid object deserialization / type resolvers on both inputs.
    private static XElement Read(Stream input)
    {
        using var buffer = new MemoryStream();
        int b;
        while ((b = input.ReadByte()) >= 0 && b != 10)
        {
            if (buffer.Length >= 65536) throw new InvalidDataException();
            buffer.WriteByte((byte)b);
        }
        if (b < 0) return null;
        using var reader = JsonReaderWriterFactory.CreateJsonReader(buffer.ToArray(),
            new XmlDictionaryReaderQuotas { MaxDepth = 16, MaxStringContentLength = 65536 });
        return XElement.Load(reader);
    }

    private static void Drain(Stream input, int source)
    {
        new Thread(() =>
        {
            try
            {
                using var stream = new BufferedStream(input);
                while (Read(stream) is XElement data) Messages.Add(Tuple.Create(source, data));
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
        _bridge = new Bridge(_english, Notify, data => _server.StandardInput.WriteLine(Writer.Serialize(data)));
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
                if (_bridge == null) Connect();
                else _bridge.Suspend(false, now);
                break;
            case "action.invoke":
                if ((string)message.Element("params")?.Element("actionId") != "refresh" ||
                    message.Element("id") == null) return;
                Output(new { jsonrpc = "2.0", id = message.Element("id").Value, result = new { } });
                if (_bridge == null) Connect();
                else _bridge.Refresh(now);
                break;
        }
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var host = new BufferedStream(Console.OpenStandardInput());
        var init = Read(host);
        if ((string)init?.Element("method") != "initialize") return 1;
        _path = args.Length == 1 ? args[0] : null;
        _english = (string)init.Element("params")?.Element("language") == "en";
        _paused = (string)init.Element("params")?.Element("suspended") == "true";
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
                var delay = _bridge == null ? Timeout.Infinite :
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
            }
            catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException)
            {
                Stop();
                Notify("state.status", new { code = e is Win32Exception ? "missing" : "retry" });
            }
        }
    }
}
