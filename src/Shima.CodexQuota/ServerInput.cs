#nullable enable
using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace Shima.CodexQuota;

internal static class ServerInput
{
    // app-server may send unrelated large notifications. Keep the host's SEP cap independent.
    internal static XElement? Read(Stream input, bool server)
    {
        int limit = server ? 2 * 1024 * 1024 : 65536;
        using var buffer = new MemoryStream();
        while (true)
        {
            int b = input.ReadByte();
            if (b < 0) return null;
            if (b == 10) break;
            if (buffer.Length < limit) { buffer.WriteByte((byte)b); continue; }
            if (!server) throw new InvalidDataException();
            while ((b = input.ReadByte()) >= 0 && b != 10) { }
            if (b < 0) return null;
            buffer.SetLength(0);
        }
        using var reader = JsonReaderWriterFactory.CreateJsonReader(buffer.ToArray(),
            new XmlDictionaryReaderQuotas { MaxDepth = server ? 64 : 16, MaxStringContentLength = limit });
        return XElement.Load(reader);
    }
}

internal sealed class ReconnectSchedule
{
    private int _seconds = 30;
    private DateTimeOffset? _due;
    internal void Failed(DateTimeOffset now)
    {
        _due = now.AddSeconds(_seconds);
        _seconds = Math.Min(300, _seconds * 2);
    }
    internal void Cancel() => _due = null;
    internal void Connected() { Cancel(); _seconds = 30; }
    internal int Delay(DateTimeOffset now, bool paused) => paused || !_due.HasValue ? Timeout.Infinite :
        (int)Math.Min(300000, Math.Max(0, Math.Ceiling((_due.Value - now).TotalMilliseconds)));
}
