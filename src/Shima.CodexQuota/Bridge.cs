#nullable enable
using System;
using System.Xml.Linq;

namespace Shima.CodexQuota;

// All server events, host controls and deadlines are serialized on the adapter's main thread.
internal sealed class Bridge
{
    private readonly Action<string, object> _notify;
    private readonly Action<object> _send;
    private readonly Quota _quota;
    private bool _initialized, _paused, _connected;
    private string? _account;
    private int _request;
    private string? _awaiting;
    private DateTimeOffset _until, _poll;
    private long? _reset;
    public bool Incompatible { get; private set; }

    public Bridge(bool english, Action<string, object> notify, Action<object> send, Quota? quota = null)
    {
        _send = send;
        _notify = notify;
        _quota = quota ?? new Quota(english, notify);
        _quota.Baseline();
        _quota.SetLanguage(english);
    }

    private void Request(string method, object parameters, DateTimeOffset now)
    {
        _until = now.AddSeconds(20);
        _awaiting = method;
        _send(new { id = ++_request, method, @params = parameters });
    }

    public void Initialize(DateTimeOffset now) => Request("initialize",
        new { clientInfo = new { name = "shima_quota", title = "Shima", version = "1.0.0" } }, now);

    public void Refresh(DateTimeOffset now)
    {
        if (!_initialized || _paused || _awaiting != null) return;
        _poll = now.AddSeconds(300);
        _reset = null;
        Request("account/read", new { refreshToken = false }, now);
    }

    public void SetLanguage(bool english, DateTimeOffset now)
    {
        _quota.SetLanguage(english);
        Refresh(now);
    }

    public void Suspend(bool value, DateTimeOffset now)
    {
        if (value == _paused) return;
        _paused = value;
        if (_initialized) _awaiting = null;
        _quota.Baseline();
        _connected = false;
        if (!value) Refresh(now);
    }

    public DateTimeOffset Deadline => _awaiting != null ? _until :
        _paused || !_initialized ? DateTimeOffset.MaxValue :
        _reset.HasValue && DateTimeOffset.FromUnixTimeSeconds(_reset.Value) < _poll ?
            DateTimeOffset.FromUnixTimeSeconds(_reset.Value) : _poll;

    public void Tick(DateTimeOffset now)
    {
        if (now < Deadline) return;
        if (_awaiting == null) Refresh(now);
        else
        {
            _awaiting = null;
            Status(_initialized ? "retry" : "missing");
        }
    }

    private void Status(string code)
    {
        Incompatible = code == "missing";
        if (code != "retry") { _quota.Baseline(); _connected = false; _reset = null; }
        _notify("state.status", new { code });
    }

    private void Clear()
    {
        _notify("state.clear", new { });
        _connected = false;
        _account = null;
        _reset = null;
        _quota.Baseline();
        if (_initialized) _awaiting = null;
    }

    private void Publish(XElement data, DateTimeOffset now, bool push)
    {
        if (_quota.Publish(data, now))
        {
            _reset = _quota.NextReset;
            _poll = now.AddSeconds(300);
        }
        else if (!push) Status("unsupported"); // Ignore push updates about unrelated metered buckets.
    }

    public void Receive(XElement frame, DateTimeOffset now)
    {
        var method = (string?)frame.Element("method");
        if (method == "account/updated")
        {
            Clear();
            Refresh(now);
            return;
        }
        if (_paused && _initialized) return;
        if (method == "account/rateLimits/updated" && _connected && frame.Element("params") is XElement update)
        {
            Publish(update, now, true);
            return;
        }
        if (method != null || _awaiting == null || (string?)frame.Element("id") != _request.ToString()) return;
        var kind = _awaiting;
        _awaiting = null;
        var result = frame.Element("result");
        if (result == null || !Quota.Present(result))
        {
            var code = (string?)frame.Element("error")?.Element("code");
            Status(!_initialized || code == "-32601" ? "missing" : code == "401" ? "login" : "retry");
            return;
        }
        switch (kind)
        {
            case "initialize":
                _initialized = true;
                _send(new { method = "initialized" });
                Refresh(now);
                break;
            case "account/read":
                var account = result.Element("account");
                if (account == null || !Quota.Present(account)) { Clear(); Status("login"); return; }
                if ((string?)account.Element("type") != "chatgpt") { Clear(); Status("unsupported"); return; }
                // Local comparison only. Never forward account data to Shima, diagnostics or disk.
                var key = (string?)account.Element("id") ?? (string?)account.Element("email") ?? "";
                if (_account != null && _account != key) Clear();
                _account = key;
                _connected = true;
                Request("account/rateLimits/read", new { }, now);
                break;
            case "account/rateLimits/read":
                Publish(result, now, false);
                break;
        }
    }
}
