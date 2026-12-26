#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

namespace Shima.CodexQuota;

internal sealed class Quota
{
    private const int MaxSamples = 12;
    private const double MinSpanSeconds = 300.0;
    private const double MinDropPercent = 1.0;
    private const double MinBurnRatePctPerHour = 0.1;
    private const double MaxBurnRatePctPerHour = 300.0;
    private const double MaxEtaHours = 168.0;

    private readonly struct SamplePoint
    {
        public readonly DateTimeOffset ObservedAt;
        public readonly double RemainingPercent;

        public SamplePoint(DateTimeOffset observedAt, double remainingPercent)
        {
            ObservedAt = observedAt;
            RemainingPercent = remainingPercent;
        }
    }

    private sealed class Window
    {
        public bool LowArmed;
        public bool LowNotified;
        public long? Reset;
        public readonly List<SamplePoint> Samples = new List<SamplePoint>();
    }

    private readonly Dictionary<string, Window> _windows = new Dictionary<string, Window>();
    private readonly Action<string, object> _notify;
    private bool _english;
    private string? _accountKey;
    private string? _legacyAccountKey;
    private string? _planType;
    private long _sequence;
    private long _notice;

    public void SetLanguage(bool english) => _english = english;
    public long? NextReset { get; private set; }

    public Quota(bool english, Action<string, object> notify)
    {
        _english = english;
        _notify = notify;
    }

    // Opaque 16-hex SHA-256 scope key (or test scope key) + optional safe plan type
    // + optional legacy workspace-only key for seamless multi-seat store migration.
    // Raw email/userId/workspaceName must never be passed or emitted.
    public void SetAccount(string? accountKey, string? planType = null, string? legacyAccountKey = null)
    {
        if (_accountKey != null && !string.Equals(_accountKey, accountKey, StringComparison.Ordinal))
            Baseline();
        _accountKey = accountKey;
        _legacyAccountKey = legacyAccountKey;
        if (planType != null) _planType = Bridge.SanitizePlanType(planType);
    }

    public void SetPlanType(string? planType) => _planType = Bridge.SanitizePlanType(planType);

    public void Baseline()
    {
        _windows.Clear();
        _accountKey = null;
        _legacyAccountKey = null;
        _planType = null;
        NextReset = null;
    }

    private static bool IsValidHexKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value!.Length < 8 || value.Length > 64) return false;
        for (int i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    private string T(string en, string zh) => _english ? en : zh;
    internal static bool Present(XElement? e) => e != null && (string?)e.Attribute("type") != "null";

    private static double? Number(XElement? e) =>
        (string?)e?.Attribute("type") == "number" &&
        double.TryParse(e?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
        !double.IsNaN(n) && !double.IsInfinity(n) ? n : null;

    private static string IsoUtc(DateTimeOffset value) =>
        value.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private string RecoveryMessage(int? windowMinutes, double left)
    {
        var pct = left.ToString("0.##", CultureInfo.InvariantCulture) + "%";
        if (_english)
        {
            var tag = windowMinutes switch
            {
                300 => " 5h",
                10080 => " 7d",
                > 0 => " " + windowMinutes.Value + "m",
                _ => ""
            };
            return "Codex" + tag + " quota recovered to " + pct;
        }
        var zhTag = windowMinutes switch
        {
            300 => " 5 小时",
            10080 => " 7 天",
            > 0 => " " + windowMinutes.Value + " 分钟",
            _ => " "
        };
        return "Codex" + zhTag + "额度已恢复至 " + pct;
    }

    private Window GetOrCreateWindow(string key, long? reset, double left, out bool newCycle, out bool lowAlert, out bool recoveredAlert)
    {
        newCycle = false;
        lowAlert = false;
        recoveredAlert = false;
        if (!_windows.TryGetValue(key, out var cycle))
        {
            cycle = new Window { Reset = reset, LowArmed = left > 15, LowNotified = false };
            _windows[key] = cycle;
            return cycle;
        }

        bool advancedCycle = reset.HasValue && cycle.Reset.HasValue && reset.Value > cycle.Reset.Value + 60;
        bool shiftedCycle = reset.HasValue && cycle.Reset.HasValue && Math.Abs(reset.Value - cycle.Reset.Value) > 60;
        newCycle = shiftedCycle;
        cycle.Reset = reset ?? cycle.Reset;

        if (cycle.LowNotified && (left >= 20 || (advancedCycle && left > 15)))
        {
            cycle.LowNotified = false;
            cycle.LowArmed = true;
            recoveredAlert = true;
        }
        else if (advancedCycle)
        {
            cycle.LowArmed = true;
            cycle.LowNotified = false;
        }
        else if (left >= 20)
        {
            cycle.LowArmed = true;
        }

        if (cycle.LowArmed && left <= 15)
        {
            cycle.LowArmed = false;
            cycle.LowNotified = true;
            lowAlert = true;
        }
        return cycle;
    }

    private static void RecordSampleAndEstimate(Window cycle, DateTimeOffset now, double left,
        bool newCycle, int? windowMinutes, long? reset, out double? burnRatePctPerHour, out DateTimeOffset? estimatedDepletionUtc)
    {
        burnRatePctPerHour = null;
        estimatedDepletionUtc = null;

        if (newCycle) cycle.Samples.Clear();

        var maxAge = windowMinutes.HasValue && windowMinutes.Value >= 1440
            ? TimeSpan.FromHours(12)
            : TimeSpan.FromHours(2);
        while (cycle.Samples.Count > 0 && now - cycle.Samples[0].ObservedAt > maxAge)
            cycle.Samples.RemoveAt(0);

        if (cycle.Samples.Count > 0)
        {
            var last = cycle.Samples[cycle.Samples.Count - 1];
            if (now < last.ObservedAt)
            {
                cycle.Samples.Clear();
                cycle.Samples.Add(new SamplePoint(now, left));
            }
            else if (left > last.RemainingPercent + 0.01)
            {
                // Rebound or implicit reset within same cycle: discard stale pre-rebound samples.
                cycle.Samples.Clear();
                cycle.Samples.Add(new SamplePoint(now, left));
            }
            else if (now == last.ObservedAt)
            {
                cycle.Samples[cycle.Samples.Count - 1] = new SamplePoint(now, left);
            }
            else
            {
                cycle.Samples.Add(new SamplePoint(now, left));
            }
        }
        else
        {
            cycle.Samples.Add(new SamplePoint(now, left));
        }

        while (cycle.Samples.Count > MaxSamples)
            cycle.Samples.RemoveAt(0);

        if (left <= 0 || cycle.Samples.Count < 2) return;

        var first = cycle.Samples[0];
        var latest = cycle.Samples[cycle.Samples.Count - 1];
        var elapsedSeconds = (latest.ObservedAt - first.ObservedAt).TotalSeconds;
        if (elapsedSeconds < MinSpanSeconds) return;

        var drop = first.RemainingPercent - latest.RemainingPercent;
        if (drop < MinDropPercent) return;

        var rawRate = drop / (elapsedSeconds / 3600.0);
        if (double.IsNaN(rawRate) || double.IsInfinity(rawRate) || rawRate < MinBurnRatePctPerHour) return;

        var clampedRate = rawRate > MaxBurnRatePctPerHour ? MaxBurnRatePctPerHour : rawRate;
        var roundedRate = Math.Round(clampedRate, 1);
        burnRatePctPerHour = roundedRate;

        var hoursRemaining = left / roundedRate;
        if (hoursRemaining <= 0 || hoursRemaining > MaxEtaHours) return;

        var candidate = now.ToUniversalTime().AddSeconds(Math.Round(hoursRemaining * 3600.0));
        DateTimeOffset? resetUtc = reset.HasValue ? DateTimeOffset.FromUnixTimeSeconds(reset.Value) : null;
        if (candidate > now && (!resetUtc.HasValue || candidate < resetUtc.Value))
            estimatedDepletionUtc = candidate;
    }

    public bool Publish(XElement response, DateTimeOffset now)
    {
        var buckets = response.Element("rateLimitsByLimitId");
        var hasBuckets = Present(buckets);
        var bucket = hasBuckets ? buckets!.Element("codex") : response.Element("rateLimits");
        var id = (string?)bucket?.Element("limitId");
        if (!Present(bucket) || (!hasBuckets ? id != "codex" : !string.IsNullOrEmpty(id) && id != "codex"))
            return false;
        var rows = new List<object> { new { type = "header", icon = "gauge", title = T("Codex quota", "Codex 额度") } };
        var summaries = new List<string>();
        var quotaWindows = new List<object>();
        object? right = null;
        bool anyNumeric = false, anyExhausted = false, anyLow = false, anyRecovered = false;
        bool lowAlert = false;
        int? lowWindowMins = null;
        double? lowLeft = null;
        var recoveries = new List<(int? WindowMins, double Left)>();
        NextReset = null;
        foreach (var name in new[] { "primary", "secondary" })
        {
            var item = bucket!.Element(name);
            if (name == "secondary" && !Present(item)) continue;
            var mins = Number(item?.Element("windowDurationMins"));
            int? windowMinutes = mins is > 0 and <= 525600 ? (int)Math.Round(mins.Value) : null;
            var label = mins switch
            {
                300 => T("5 hours", "5 小时"),
                10080 => T("7 days", "7 天"),
                > 0 => T(mins + " min", mins + " 分钟"),
                _ => T("Quota", "额度")
            };
            var used = Number(item?.Element("usedPercent"));
            var seconds = Number(item?.Element("resetsAt"));
            long? reset = seconds is > 0 and <= 253402300799 ? (long)seconds.Value : null;
            string? resetsAtIso = null;
            string when = "";
            if (reset is > 0 and <= 253402300799)
            {
                var resetUtc = DateTimeOffset.FromUnixTimeSeconds(reset.Value);
                resetsAtIso = IsoUtc(resetUtc);
                var local = resetUtc.ToLocalTime().ToString("MM-dd HH:mm");
                when = T(" · Resets " + local, " · " + local + " 重置");
                if (reset > now.ToUnixTimeSeconds() && (NextReset == null || reset < NextReset)) NextReset = reset;
            }
            if (used is not (>= 0 and <= 100))
            {
                var missing = label + T(" · No data", " · 暂无数据");
                summaries.Add(missing);
                rows.Add(new { type = "text", content = missing });
                quotaWindows.Add(new Dictionary<string, object?>
                {
                    ["key"] = name,
                    ["label"] = label,
                    ["windowMinutes"] = windowMinutes,
                    ["remainingPercent"] = null,
                    ["resetsAt"] = resetsAtIso,
                    ["burnRatePctPerHour"] = null,
                    ["estimatedDepletionAt"] = null
                });
                continue;
            }
            anyNumeric = true;
            var left = Math.Round(100.0 - used.Value, 4);
            if (left < 0) left = 0;
            if (left > 100) left = 100;
            if (left == 0) anyExhausted = true;
            else if (left <= 15) anyLow = true;

            var percent = left.ToString("0.##", CultureInfo.InvariantCulture) + "%";
            var remaining = left == 0 ? T("0% · Used up", "0% · 已用完") : percent;
            var text = label + T(" remaining", "剩余");
            var tone = left == 0 ? "danger" : left <= 15 ? "warning" : "ok";
            summaries.Add(text + " " + remaining);
            rows.Add(new { type = "progress_bar", label = text, value = left / 100d, valueText = remaining + when, tone });
            if (name == "primary") right = new { text = percent, tone, ringValue = left / 100d };

            var cycle = GetOrCreateWindow(name + "/" + mins, reset, left, out var newCycle, out var winLow, out var winRecovered);
            RecordSampleAndEstimate(cycle, now, left, newCycle, windowMinutes, reset, out var burnRate, out var etaUtc);

            if (winLow)
            {
                lowAlert = true;
                lowWindowMins ??= windowMinutes;
                lowLeft ??= left;
            }
            if (winRecovered)
            {
                anyRecovered = true;
                recoveries.Add((windowMinutes, left));
            }

            quotaWindows.Add(new Dictionary<string, object?>
            {
                ["key"] = name,
                ["label"] = label,
                ["windowMinutes"] = windowMinutes,
                ["remainingPercent"] = left,
                ["resetsAt"] = resetsAtIso,
                ["burnRatePctPerHour"] = burnRate,
                ["estimatedDepletionAt"] = etaUtc.HasValue ? IsoUtc(etaUtc.Value) : null
            });
        }
        rows.Add(new { type = "actions", items = new[] { new { id = "refresh", kind = "invoke",
            label = T("Refresh", "立即刷新") } } });
        var observedIso = IsoUtc(now);
        var status = !anyNumeric ? "missing"
            : anyExhausted ? "exhausted"
            : anyLow ? "low"
            : anyRecovered ? "recovered"
            : "ok";
        var quotaPayload = new Dictionary<string, object?>
        {
            ["status"] = status,
            ["isSample"] = false,
            ["syncedAt"] = observedIso,
            ["windows"] = quotaWindows
        };
        if (IsValidHexKey(_accountKey))
            quotaPayload["accountKey"] = _accountKey;
        if (IsValidHexKey(_legacyAccountKey) && !string.Equals(_legacyAccountKey, _accountKey, StringComparison.Ordinal))
            quotaPayload["legacyAccountKey"] = _legacyAccountKey;
        var effectivePlanType = _planType ?? Bridge.SanitizePlanType((string?)bucket?.Element("planType"));
        if (effectivePlanType != null)
            quotaPayload["planType"] = effectivePlanType;
        var sample = new Dictionary<string, object>
        {
            ["activityId"] = "codex-main",
            ["seq"] = ++_sequence,
            ["leaseSeconds"] = 900,
            ["observedAt"] = observedIso,
            ["summary"] = string.Join(" · ", summaries),
            ["card"] = new { blocks = rows },
            ["quota"] = quotaPayload
        };
        if (right != null) sample.Add("rightSplit", right);
        _notify("state.upsert", sample);
        if (lowAlert)
        {
            _notify("notice.show", new Dictionary<string, object?>
            {
                ["noticeId"] = "low-" + ++_notice,
                ["kind"] = "low",
                ["windowMinutes"] = lowWindowMins,
                ["remainingPercent"] = lowLeft
            });
        }
        foreach (var rec in recoveries)
        {
            _notify("notice.show", new Dictionary<string, object?>
            {
                ["noticeId"] = "recovered-" + ++_notice,
                ["kind"] = "recovered",
                ["windowMinutes"] = rec.WindowMins,
                ["remainingPercent"] = rec.Left,
                ["message"] = RecoveryMessage(rec.WindowMins, rec.Left)
            });
        }
        return true;
    }
}
