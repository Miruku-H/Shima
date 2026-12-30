using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;
using static Shima.Plugins.SepPayloadValidator;

namespace Shima.Plugins;

internal enum RpcFault { Invalid, Overflow, Throttled, Timeout, Exit, Startup }
internal sealed record RpcNotice(string Id, string Kind = "low", int? WindowMinutes = null,
    double? RemainingPercent = null, string? Message = null);
internal sealed record RpcUpdate(PluginSnapshot? Snapshot = null, string? Status = null,
    bool Clear = false, string? Notice = null, RpcFault? Fault = null, RpcNotice? NoticeDetail = null);

internal sealed class StdioJsonRpcTransport : IDisposable
{
    private readonly JobBoundProcess _child;
    private readonly Dispatcher _dispatcher;
    private readonly Action<Guid, RpcUpdate> _deliver;
    private readonly object _gate = new();
    private readonly Channel<object> _controls = Channel.CreateBounded<object>(16);
    private readonly Timer _handshake, _action;
    private readonly PluginManifest _allowed;
    private PluginManifest? _negotiated;
    private static readonly string[] Blocks = ["header", "progress_bar", "text", "actions"];
    private string[] _blocks = [];
    private string? _pendingId;
    private int _request;
    private long _actionDeadline;
    private long _seq = -1;
    private DateTimeOffset _observed;
    private bool _disposed, _suspended, _foreground, _initialForeground, _posted, _ended;
    private int _childDisposed;
    private RpcUpdate? _latest;
    private long _second = Environment.TickCount64;
    private int _frames, _invalid;
    private readonly ViolationWindow _limits = new(), _malformed = new();

    // Only the reader mutates each window. At most ten timestamps are needed.
    internal sealed class ViolationWindow
    {
        private readonly Queue<long> _hits = new();
        internal bool Hit(long now)
        {
            while (_hits.TryPeek(out var first) && now - first >= 60_000) _hits.Dequeue();
            _hits.Enqueue(now);
            return _hits.Count >= 10;
        }
    }
    internal Guid SessionId { get; } = Guid.NewGuid();
    internal int Pending { get { lock (_gate) return _posted ? 1 : 0; } }
    internal bool Ready { get { lock (_gate) return _negotiated != null && !_ended; } }
    internal bool Failed { get { lock (_gate) return _ended || _disposed; } }
    internal long Received => Interlocked.Read(ref _seq);
    internal int Invalid => Volatile.Read(ref _invalid);
    internal bool InFlight { get { lock (_gate) return _pendingId != null; } }

    // Allowed already intersects the reviewed manifest with the instance grant.
    internal StdioJsonRpcTransport(JobBoundProcess child, Dispatcher dispatcher, PluginManifest allowed,
        Action<Guid, RpcUpdate> deliver, bool suspended = false, bool english = false, bool foreground = false)
    {
        _child = child;
        _dispatcher = dispatcher;
        _allowed = allowed;
        _deliver = deliver;
        _suspended = suspended;
        _foreground = foreground;
        _initialForeground = foreground;
        _handshake = new Timer(_ =>
        {
            bool timedOut;
            lock (_gate) timedOut = !_disposed && !_ended && _negotiated == null;
            if (timedOut) End(RpcFault.Timeout);
        }, null, 5000, Timeout.Infinite);
        _action = new Timer(ExpireAction);
        if (!TryEnqueueControl("initialize", new { protocolMajors = new[] { 1 }, slots = allowed.Slots, blocks = Blocks,
            actions = allowed.Actions, sessionId = SessionId, suspended, active = foreground, language = english ? "en" : "zh" }, "h1"))
        {
            End(RpcFault.Overflow);
        }
        // Anonymous Windows pipe handles are synchronous. Keep both readers off the UI and thread pool.
        Worker(() => _child.Error.CopyTo(Stream.Null, 4096));
        Worker(Read);
        _ = Task.Run(WriteAsync);
        // Do not rely solely on EOF: an adapter may exit while its descendant still owns a pipe.
        try
        {
            child.Process.Exited += (_, _) => End(RpcFault.Exit);
            child.Process.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { Shima.Core.Diag.RecordSwallowed("StdioJsonRpcTransport", e); End(RpcFault.Exit); }
    }

    private void Worker(Action work) => Task.Factory.StartNew(() =>
    {
        try { work(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or OperationCanceledException)
        {
            if (ex is not OperationCanceledException) Shima.Core.Diag.RecordSwallowed("StdioJsonRpcTransport", ex);
            End(RpcFault.Exit);
        }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var command in _controls.Reader.ReadAllAsync())
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(command);
                _child.Input.Write(bytes);
                _child.Input.WriteByte(10);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or OperationCanceledException)
        {
            if (ex is not OperationCanceledException) Shima.Core.Diag.RecordSwallowed("StdioJsonRpcTransport", ex);
            End(RpcFault.Exit);
        }
    }

    private bool TryEnqueueControl(string method, object parameters, string? id = null)
    {
        object message = id == null ? new { jsonrpc = "2.0", method, @params = parameters } :
            new { jsonrpc = "2.0", method, @params = parameters, id };
        return _controls.Writer.TryWrite(message);
    }

    internal void Suspend(bool value)
    {
        var overflowed = false;
        lock (_gate)
        {
            if (_suspended == value || _disposed || _ended) return;
            _suspended = value;
            if (_latest != null) _latest = _latest with { Notice = null, NoticeDetail = null };
            if (_negotiated != null && !TryEnqueueControl(value ? "lifecycle.suspend" : "lifecycle.resume", new { }))
                overflowed = true;
            if (!overflowed && !value && _latest != null) Post();
        }
        if (overflowed) End(RpcFault.Overflow);
    }

    internal void SetActiveVisibility(bool active)
    {
        var overflowed = false;
        lock (_gate)
        {
            if (_foreground == active || _disposed || _ended) return;
            _foreground = active;
            if (_negotiated != null && !TryEnqueueControl("lifecycle.cadence", new { active }))
                overflowed = true;
        }
        if (overflowed) End(RpcFault.Overflow);
    }

    internal void SetLanguage(bool english)
    {
        var overflowed = false;
        lock (_gate)
        {
            if (!_disposed && !_ended && _negotiated != null
                && !TryEnqueueControl("lifecycle.language", new { language = english ? "en" : "zh" }))
            {
                overflowed = true;
            }
        }
        if (overflowed) End(RpcFault.Overflow);
    }

    private void ExpireAction(object? state)
    {
        lock (_gate)
        {
            if (_disposed || _pendingId == null) return;
            var delay = _actionDeadline - Environment.TickCount64;
            if (delay <= 0) _pendingId = null;
            else _action.Change(delay, Timeout.Infinite);
        }
    }

    internal bool Refresh()
    {
        var overflowed = false;
        lock (_gate)
        {
            if (_suspended || _disposed || _ended || _pendingId != null ||
                _negotiated?.Actions.Contains("invoke") != true || !_blocks.Contains("actions")) return false;
            _pendingId = "a" + ++_request;
            _actionDeadline = Environment.TickCount64 + 5000;
            _action.Change(5000, Timeout.Infinite);
            overflowed = !TryEnqueueControl("action.invoke", new { actionId = "refresh" }, _pendingId);
        }
        if (overflowed)
        {
            End(RpcFault.Overflow);
            return false;
        }
        return true;
    }

    private void Read()
    {
        byte[] buffer = new byte[4096], frame = new byte[MaxBytes];
        int used = 0, count;
        while ((count = _child.Output.Read(buffer)) > 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != 10)
                {
                    if (used >= frame.Length) { End(RpcFault.Overflow); return; }
                    frame[used++] = buffer[i];
                    continue;
                }
                long now = Environment.TickCount64;
                if (now - _second >= 1000) { _second = now; _frames = 0; }
                if (++_frames > 256)
                {
                    if (_limits.Hit(now)) { End(RpcFault.Throttled); return; }
                }
                else
                {
                    try { Parse(frame[..used], Handle); }
                    catch (JsonException ex)
                    {
                        Shima.Core.Diag.RecordSwallowed("StdioJsonRpcTransport", ex);
                        Interlocked.Increment(ref _invalid);
                        if (_malformed.Hit(now)) { End(RpcFault.Invalid); return; }
                    }
                }
                used = 0;
            }
        }
        End(RpcFault.Exit);
    }

    private bool Handle(JsonElement root)
    {
        Require(Text(root, "jsonrpc") == "2.0");
        if (root.TryGetProperty("sessionId", out var session)) Require(session.GetGuid() == SessionId);
        if (root.TryGetProperty("id", out var id))
        {
            Require(!root.TryGetProperty("method", out _) && !root.TryGetProperty("params", out _));
            var success = root.TryGetProperty("result", out var result);
            Require(success != root.TryGetProperty("error", out var error));
            if (!success) { _ = error.GetProperty("code").GetInt32(); Text(error, "message"); }
            var overflowed = false;
            lock (_gate)
            {
                if (_ended || _disposed) return false;
                if (_negotiated == null)
                {
                    Require(id.ValueEquals("h1") && success && result.GetProperty("protocolMajor").GetInt32() == 1);
                    string[] Intersect(string field, IEnumerable<string> offered) =>
                        offered.Intersect(result.GetProperty(field).EnumerateArray()
                            .Select(item => item.GetString() ?? throw new JsonException())).ToArray();
                    _blocks = Intersect("blocks", Blocks);
                    var slots = Intersect("slots", _allowed.Slots);
                    Require(slots.Contains("expanded_card"));
                    _negotiated = _allowed with
                    {
                        Slots = [.. slots],
                        Actions = [.. Intersect("actions", _allowed.Actions)]
                    };
                    if (_suspended && !TryEnqueueControl("lifecycle.suspend", new { }))
                        overflowed = true;
                    if (!overflowed && _foreground != _initialForeground
                        && !TryEnqueueControl("lifecycle.cadence", new { active = _foreground }))
                    {
                        overflowed = true;
                    }
                    _handshake.Change(Timeout.Infinite, Timeout.Infinite);
                }
                else
                {
                    Require(_pendingId != null && id.ValueEquals(_pendingId));
                    _pendingId = null;
                    _action.Change(Timeout.Infinite, Timeout.Infinite);
                }
            }
            if (overflowed)
            {
                End(RpcFault.Overflow);
                return false;
            }
            return true;
        }
        Require(!root.TryGetProperty("result", out _) && !root.TryGetProperty("error", out _));
        var permission = _negotiated ?? throw new JsonException();
        var p = root.GetProperty("params");
        if (p.TryGetProperty("sessionId", out var token)) Require(token.GetGuid() == SessionId);
        switch (Text(root, "method"))
        {
            case "state.upsert":
                var s = ParseSnapshot(Encoding.UTF8.GetBytes(p.GetRawText()), permission);
                Require((_allowed.Id != CodexPackage.Id || s.ActivityId == "codex-main") && s.Seq > _seq && s.ObservedAt >= _observed &&
                    s.ObservedAt <= DateTimeOffset.UtcNow.AddSeconds(5));
                s = s with { Blocks = s.Blocks.Where(b => _blocks.Contains(b switch
                {
                    PluginHeader => "header", PluginProgress => "progress_bar", PluginText => "text",
                    PluginActions => "actions", _ => ""
                })).ToImmutableArray() };
                _observed = s.ObservedAt;
                Interlocked.Exchange(ref _seq, s.Seq);
                Queue(new(s));
                break;
            case "state.clear":
                _observed = default;
                Queue(new(Clear: true));
                break;
            case "state.status":
                var status = Text(p, "code");
                Require(status is "missing" or "login" or "unsupported" or "retry");
                Queue(new(Status: status, Clear: status != "retry"));
                break;
            case "notice.show":
                Require(permission.Slots.Contains("transient_notice"));
                var noticeId = Text(p, "noticeId", 64);
                var kind = p.TryGetProperty("kind", out _) ? Text(p, "kind", 24) : "low";
                Require(kind is "low" or "recovered");
                var windowMinutes = OptionalPositiveInt(p, "windowMinutes", 525600);
                var remainingPercent = OptionalRangeDouble(p, "remainingPercent", 0, 100);
                var message = p.TryGetProperty("message", out var msgNode) && msgNode.ValueKind != JsonValueKind.Null
                    ? Text(p, "message", 128) : null;
                var detail = new RpcNotice(noticeId, kind, windowMinutes, remainingPercent, message);
                Queue(new(Notice: noticeId, NoticeDetail: detail));
                break;
            default: throw new JsonException();
        }
        return true;
    }

    private void Queue(RpcUpdate update)
    {
        lock (_gate)
        {
            if (_disposed || _ended || (_suspended && update.Notice != null)) return;
            if (!update.Clear && _latest != null)
            {
                var notice = update.Notice ?? _latest.Notice;
                var detail = update.Notice != null ? update.NoticeDetail : _latest.NoticeDetail;
                update = new(update.Snapshot ?? _latest.Snapshot,
                    update.Snapshot != null ? null : update.Status ?? _latest.Status, _latest.Clear,
                    notice, null, detail);
            }
            _latest = update;
            if (!_suspended || update.Clear) Post();
        }
    }

    private void Post()
    {
        if (_posted) return;
        _posted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            RpcUpdate? update;
            lock (_gate)
            {
                _posted = false;
                if (_disposed || (_suspended && !_ended && _latest?.Clear != true)) return;
                update = _latest;
                _latest = null;
            }
            if (update != null) _deliver(SessionId, update);
        });
    }

    private void DisposeChild()
    {
        // 先立刻关闭 Job Object 并 CancelIoEx（瞬时终止子进程树），确保不残留孤儿进程；
        // 无论来自 Dispose 还是 End，只要落在 UI 线程就把同步匿名管道 CloseHandle / Process.Dispose
        // 转交线程池收尾，绝不阻塞消息泵或持锁等待管道。
        _child.TerminateJob();
        if (Interlocked.Exchange(ref _childDisposed, 1) != 0) return;

        if (_dispatcher.CheckAccess())
        {
            ThreadPool.QueueUserWorkItem(static state => ((JobBoundProcess)state!).Dispose(), _child);
            return;
        }

        _child.Dispose();
    }

    private void End(RpcFault fault)
    {
        lock (_gate)
        {
            if (_ended || _disposed) return;
            _ended = true;
            _latest = new(Fault: fault);
            Post();
        }
        DisposeChild();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _latest = null;
            _pendingId = null;
            _handshake.Dispose();
            _action.Dispose();
            _controls.Writer.TryComplete();
        }
        DisposeChild();
    }
}
