#nullable enable
using System;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Shima.CodexQuota;

// All server events, host controls and deadlines are serialized on the adapter's main thread.
internal sealed class Bridge
{
    public const int ActivePollSeconds = 60;
    public const int BackgroundPollSeconds = 300;

    private readonly Action<string, object> _notify;
    private readonly Action<object> _send;
    private readonly Quota _quota;
    private bool _initialized, _paused, _connected, _foreground;
    private string? _account;
    private string? _legacyAccount;
    private string? _readAccountKey;
    private string? _readUserId;
    private string? _planType;
    private string? _lastStatus;
    private int _request;
    private int _consecutiveRetries;
    private string? _awaiting;
    private DateTimeOffset _until, _poll;
    private DateTimeOffset? _lastSuccess;
    private long? _reset;

    private int PollSeconds => _foreground ? ActivePollSeconds : BackgroundPollSeconds;
    public bool Incompatible { get; private set; }
    public bool NeedsReconnect { get; private set; }
    public bool ShouldRecycleOnRefresh => _lastStatus is "retry" or "login" or "unsupported" or "missing";
    public bool IsForeground => _foreground;

    public Bridge(bool english, Action<string, object> notify, Action<object> send, Quota? quota = null, bool foreground = false)
    {
        _send = send;
        _notify = notify;
        _foreground = foreground;
        _quota = quota ?? new Quota(english, notify);
        _quota.Baseline();
        _quota.SetLanguage(english);
    }

    internal static string? ComputeOpaqueAccountKey(string? rawIdentity)
    {
        if (string.IsNullOrWhiteSpace(rawIdentity)) return null;
        var normalized = rawIdentity!.Trim().ToLowerInvariant();
        var bytes = Encoding.UTF8.GetBytes(normalized);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(bytes);
        var chars = new char[16];
        const string Hex = "0123456789abcdef";
        for (int i = 0; i < 8; i++)
        {
            var b = hash[i];
            chars[i * 2] = Hex[b >> 4];
            chars[i * 2 + 1] = Hex[b & 0x0F];
        }
        return new string(chars);
    }

    internal static string? ComputeCompositeAccountKey(string? workspaceAccountId, string? userIdentity)
    {
        var ws = string.IsNullOrWhiteSpace(workspaceAccountId) ? null : workspaceAccountId!.Trim().ToLowerInvariant();
        var user = string.IsNullOrWhiteSpace(userIdentity) ? null : userIdentity!.Trim().ToLowerInvariant();
        if (ws != null && user != null)
            return ComputeOpaqueAccountKey(ws + ":" + user);
        return ComputeOpaqueAccountKey(ws ?? user);
    }

    internal static string? SanitizePlanType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw!.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 24) return null;
        for (int i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                || c == '-' || c == '_' || c == ' ';
            if (!ok) return null;
        }
        return trimmed;
    }

    private static string? NonBlank(XElement? element)
    {
        if (!Quota.Present(element)) return null;
        var value = (string?)element;
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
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
        _poll = now.AddSeconds(PollSeconds);
        _reset = null;
        Request("account/read", new { refreshToken = false }, now);
    }

    public void SetForeground(bool active, DateTimeOffset now)
    {
        if (_foreground == active) return;
        _foreground = active;
        if (!_initialized || _paused) return;
        if (active)
        {
            if (!_lastSuccess.HasValue || (now - _lastSuccess.Value).TotalSeconds >= ActivePollSeconds)
            {
                Refresh(now);
            }
            else
            {
                var next = _lastSuccess.Value.AddSeconds(ActivePollSeconds);
                if (next < _poll) _poll = next;
            }
        }
        else
        {
            var anchor = _lastSuccess ?? now;
            var next = anchor.AddSeconds(BackgroundPollSeconds);
            if (next > _poll) _poll = next;
        }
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

    private void Status(string code, bool forceReconnect = false)
    {
        _lastStatus = code;
        Incompatible = code == "missing";
        if (code == "retry")
        {
            _consecutiveRetries++;
            if (forceReconnect || _consecutiveRetries >= 2)
                NeedsReconnect = true;
        }
        else
        {
            _consecutiveRetries = 0;
            NeedsReconnect = forceReconnect && code != "missing";
            _quota.Baseline();
            _connected = false;
            _reset = null;
        }
        _notify("state.status", new { code });
    }

    // Emitted ONLY on logout/login/unsupported, never as a destructive wipe during account switch.
    private void Clear()
    {
        _notify("state.clear", new { });
        _connected = false;
        _account = null;
        _legacyAccount = null;
        _readAccountKey = null;
        _readUserId = null;
        _planType = null;
        _reset = null;
        _lastSuccess = null;
        _quota.Baseline();
        if (_initialized) _awaiting = null;
    }

    private void Publish(XElement data, DateTimeOffset now, bool push)
    {
        var limitsAccountId = NonBlank(data.Element("accountId"))
            ?? NonBlank(data.Element("rateLimits")?.Element("accountId"))
            ?? NonBlank(data.Element("rateLimitsByLimitId")?.Element("codex")?.Element("accountId"));
        string? limitsKey;
        string? limitsLegacyKey;
        if (limitsAccountId != null && _readUserId != null)
        {
            // Combine workspace accountId with the per-seat userId from account/read so multiple
            // seats sharing a ChatGPT Team workspace never collide on the same accountKey.
            limitsKey = ComputeCompositeAccountKey(limitsAccountId, _readUserId);
            limitsLegacyKey = ComputeOpaqueAccountKey(limitsAccountId);
        }
        else
        {
            limitsKey = ComputeOpaqueAccountKey(limitsAccountId);
            limitsLegacyKey = null;
        }
        var limitsPlanType = SanitizePlanType(
            NonBlank(data.Element("planType"))
            ?? NonBlank(data.Element("rateLimits")?.Element("planType"))
            ?? NonBlank(data.Element("rateLimitsByLimitId")?.Element("codex")?.Element("planType")));
        var effectivePlan = limitsPlanType ?? _planType;
        if (limitsKey != null && (!string.Equals(_account, limitsKey, StringComparison.Ordinal)
            || !string.Equals(_legacyAccount, limitsLegacyKey, StringComparison.Ordinal)))
        {
            _account = limitsKey;
            _legacyAccount = limitsLegacyKey;
            _quota.SetAccount(_account, effectivePlan, _legacyAccount);
        }
        else if (effectivePlan != null)
        {
            _quota.SetPlanType(effectivePlan);
        }

        if (_quota.Publish(data, now))
        {
            _lastStatus = null;
            _consecutiveRetries = 0;
            NeedsReconnect = false;
            _lastSuccess = now;
            _reset = _quota.NextReset;
            _poll = now.AddSeconds(PollSeconds);
        }
        else if (!push) Status("unsupported"); // Ignore push updates about unrelated metered buckets.
    }

    public void Receive(XElement frame, DateTimeOffset now)
    {
        var method = (string?)frame.Element("method");
        if (method == "account/updated")
        {
            // Invalidate any in-flight rate-limit read and reset burn-rate baseline without wiping host cache.
            _connected = false;
            _account = null;
            _legacyAccount = null;
            _readAccountKey = null;
            _readUserId = null;
            _planType = null;
            _reset = null;
            _lastSuccess = null;
            _quota.Baseline();
            if (_initialized) _awaiting = null;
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
            var statusCode = !_initialized || code == "-32601" ? "missing" : code == "401" ? "login" : "retry";
            // A 401 on account/rateLimits/read after account/read succeeded signals a stale cached token.
            var staleTokenAuthError = statusCode == "login" && kind == "account/rateLimits/read";
            Status(statusCode, forceReconnect: staleTokenAuthError);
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
                // Hash locally to an opaque 16-hex composite key (workspace + seat userId).
                // Never forward raw email, userId, accountId, or workspaceName.
                var workspaceId =
                    NonBlank(result.Element("accountId"))
                    ?? NonBlank(result.Element("workspaceRouting")?.Element("chatgptAccountId"))
                    ?? NonBlank(account.Element("accountId"))
                    ?? NonBlank(account.Element("id"));
                var userIdentity =
                    NonBlank(result.Element("userId"))
                    ?? NonBlank(account.Element("userId"))
                    ?? NonBlank(account.Element("email"));
                var readKey = ComputeCompositeAccountKey(workspaceId, userIdentity);
                var readLegacyKey = workspaceId != null && userIdentity != null
                    ? ComputeOpaqueAccountKey(workspaceId)
                    : null;
                var planType = SanitizePlanType(NonBlank(account.Element("planType")) ?? NonBlank(result.Element("planType")));
                var switched = _readAccountKey != null && !string.Equals(_readAccountKey, readKey, StringComparison.Ordinal);
                if (switched)
                {
                    _account = readKey;
                    _legacyAccount = readLegacyKey;
                    _reset = null;
                    _lastSuccess = null;
                }
                else if (_account == null)
                {
                    _account = readKey;
                    _legacyAccount = readLegacyKey;
                }
                else if (readLegacyKey != null)
                {
                    _legacyAccount = readLegacyKey;
                }
                _readAccountKey = readKey;
                _readUserId = userIdentity == null ? null : userIdentity.Trim().ToLowerInvariant();
                _planType = planType;
                _quota.SetAccount(_account, planType, _legacyAccount);
                _connected = true;
                Request("account/rateLimits/read", new { }, now);
                break;
            case "account/rateLimits/read":
                Publish(result, now, false);
                break;
        }
    }
}
