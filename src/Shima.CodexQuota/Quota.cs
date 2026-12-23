#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace Shima.CodexQuota;

internal sealed class Quota
{
    private sealed class Window
    {
        public bool Armed;
        public long? Reset;
    }

    private readonly Dictionary<string, Window> _windows = new();
    private readonly Action<string, object> _notify;
    private bool _english;
    public void SetLanguage(bool english) => _english = english;
    private long _sequence;
    private long _notice;
    public long? NextReset { get; private set; }

    public Quota(bool english, Action<string, object> notify)
    {
        _english = english;
        _notify = notify;
    }

    public void Baseline()
    {
        _windows.Clear();
        NextReset = null;
    }

    private string T(string en, string zh) => _english ? en : zh;
    internal static bool Present(XElement? e) => e != null && (string?)e.Attribute("type") != "null";

    private static double? Number(XElement? e) =>
        (string?)e?.Attribute("type") == "number" &&
        double.TryParse(e?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
        !double.IsNaN(n) && !double.IsInfinity(n) ? n : null;

    private bool Crossed(string key, long? reset, double left)
    {
        if (!_windows.TryGetValue(key, out var cycle))
        {
            _windows[key] = new Window { Reset = reset, Armed = left > 15 };
            return false;
        }
        if (reset.HasValue && cycle.Reset.HasValue && reset > cycle.Reset + 60) cycle.Armed = true;
        cycle.Reset = reset ?? cycle.Reset;
        if (left >= 20) cycle.Armed = true;
        if (!cycle.Armed || left > 15) return false;
        cycle.Armed = false;
        return true;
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
        object? right = null;
        bool alert = false;
        NextReset = null;
        foreach (var name in new[] { "primary", "secondary" })
        {
            var item = bucket!.Element(name);
            if (name == "secondary" && !Present(item)) continue;
            var mins = Number(item?.Element("windowDurationMins"));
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
            string when = "";
            if (reset is > 0 and <= 253402300799)
            {
                var local = DateTimeOffset.FromUnixTimeSeconds(reset.Value).ToLocalTime().ToString("MM-dd HH:mm");
                when = T(" · Resets " + local, " · " + local + " 重置");
                if (reset > now.ToUnixTimeSeconds() && (NextReset == null || reset < NextReset)) NextReset = reset;
            }
            if (used is not (>= 0 and <= 100))
            {
                var missing = label + T(" · No data", " · 暂无数据");
                summaries.Add(missing);
                rows.Add(new { type = "text", content = missing });
                continue;
            }
            var left = 100 - used.Value;
            var percent = left.ToString("0.##", CultureInfo.InvariantCulture) + "%";
            var remaining = left == 0 ? T("0% · Used up", "0% · 已用完") : percent;
            var text = label + T(" remaining", "剩余");
            var tone = left == 0 ? "danger" : left <= 15 ? "warning" : "ok";
            summaries.Add(text + " " + remaining);
            rows.Add(new { type = "progress_bar", label = text, value = left / 100d, valueText = remaining + when, tone });
            if (name == "primary") right = new { text = percent, tone, ringValue = left / 100d };
            alert |= Crossed(name + "/" + mins, reset, left);
        }
        rows.Add(new { type = "actions", items = new[] { new { id = "refresh", kind = "invoke",
            label = T("Refresh", "立即刷新") } } });
        var sample = new Dictionary<string, object>
        {
            ["activityId"] = "codex-main", ["seq"] = ++_sequence, ["leaseSeconds"] = 900,
            ["observedAt"] = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["summary"] = string.Join(" · ", summaries), ["card"] = new { blocks = rows }
        };
        if (right != null) sample.Add("rightSplit", right);
        _notify("state.upsert", sample);
        if (alert) _notify("notice.show", new { noticeId = "low-" + ++_notice });
        return true;
    }
}
