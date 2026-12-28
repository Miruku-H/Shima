using System.Globalization;
using System.Text;

namespace Shima.Core;

/// <summary>周期报时频率模式。</summary>
public enum ClockChimeIntervalMode
{
    /// <summary>每小时整点报时（:00，默认）。</summary>
    Hourly,

    /// <summary>每半小时报时（:00 / :30）。</summary>
    HalfHourly,

    /// <summary>每 15 分钟报时（:00 / :15 / :30 / :45）。</summary>
    QuarterHourly,

    /// <summary>仅在自定义时刻报时（关闭周期报时）。</summary>
    CustomOnly,
}

/// <summary>用户自定义的固定报时时刻条目。</summary>
public sealed record CustomChimeEntry
{
    public int Hour { get; init; }
    public int Minute { get; init; }
    public string? Label { get; init; }
    public bool Enabled { get; init; } = true;

    public CustomChimeEntry() { }

    public CustomChimeEntry(int hour, int minute, string? label = null, bool enabled = true)
    {
        Hour = hour;
        Minute = minute;
        Label = label;
        Enabled = enabled;
    }

    public int TotalMinutes => Hour * 60 + Minute;

    public string Time24 => $"{Hour:D2}:{Minute:D2}";
}

/// <summary>时钟报时策略的不可变快照（供后台时钟定时器无锁读取）。</summary>
public sealed record ClockChimeSchedule(
    bool Enabled,
    ClockChimeIntervalMode Interval,
    bool ActiveWindowEnabled,
    int StartMinutes,
    int EndMinutes,
    IReadOnlyList<CustomChimeEntry> CustomTimes)
{
    public static ClockChimeSchedule Default { get; } = new(
        Enabled: true,
        Interval: ClockChimeIntervalMode.Hourly,
        ActiveWindowEnabled: false,
        StartMinutes: ClockChimeHelper.DefaultStartMinutes,
        EndMinutes: ClockChimeHelper.DefaultEndMinutes,
        CustomTimes: []);
}

/// <summary>由时钟源触发的报时事件载荷。</summary>
public sealed record ClockChimeAlert(
    DateTime ScheduledTime,
    bool IsCustom,
    string? CustomLabel = null);

/// <summary>整点与自定义时刻报时的规范化、解析、时段判定与横幅格式化工具。</summary>
public static class ClockChimeHelper
{
    /// <summary>在 <see cref="AppConfig.Providers"/> 与「系统弹窗」开关列表中的统一标识。</summary>
    public const string ChimeProviderId = "clock-chime";

    /// <summary>自定义报时时刻最大条数上限。</summary>
    public const int MaxCustomChimes = 24;

    /// <summary>单条自定义时刻备注的最大字素簇数。</summary>
    public const int MaxCustomLabelLength = 16;

    /// <summary>默认生效时段起点（08:00）。</summary>
    public const int DefaultStartMinutes = 8 * 60;

    /// <summary>默认生效时段终点（23:00）。</summary>
    public const int DefaultEndMinutes = 23 * 60;

    public static int ClampMinutesOfDay(int minutes) => Math.Clamp(minutes, 0, 23 * 60 + 59);

    public static string FormatTime24(int minutesOfDay)
    {
        var clamped = ClampMinutesOfDay(minutesOfDay);
        return $"{clamped / 60:D2}:{clamped % 60:D2}";
    }

    public static string FormatTime24(int hour, int minute)
        => $"{Math.Clamp(hour, 0, 23):D2}:{Math.Clamp(minute, 0, 59):D2}";

    /// <summary>
    /// 宽松解析 24 小时制时刻：支持 <c>09:30</c>、<c>9:30</c>、<c>9：30</c>、<c>0930</c>、<c>930</c>、<c>8</c>、<c>23</c>。
    /// </summary>
    public static bool TryParseTimeOfDay(string? raw, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim()
            .Replace('：', ':')
            .Replace('.', ':')
            .Replace(' ', '\0');
        if (s.Contains('\0', StringComparison.Ordinal))
            s = s.Replace("\0", string.Empty, StringComparison.Ordinal);

        if (s.Length == 0) return false;

        var colon = s.IndexOf(':');
        if (colon >= 0)
        {
            // 不允许出现多个冒号
            if (s.IndexOf(':', colon + 1) >= 0) return false;
            var hPart = s[..colon];
            var mPart = s[(colon + 1)..];
            if (hPart.Length is < 1 or > 2 || mPart.Length is < 1 or > 2) return false;
            if (!int.TryParse(hPart, NumberStyles.None, CultureInfo.InvariantCulture, out var h)
                || !int.TryParse(mPart, NumberStyles.None, CultureInfo.InvariantCulture, out var m))
                return false;
            if (h is < 0 or > 23 || m is < 0 or > 59) return false;
            hour = h;
            minute = m;
            return true;
        }

        // 纯数字简写：1~2 位视为整点（如 "8" -> 08:00），3 位视为 H:mm（如 "930" -> 09:30），4 位视为 HH:mm（如 "0930"）
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is < '0' or > '9') return false;
        }

        if (s.Length is 1 or 2)
        {
            var h = int.Parse(s, CultureInfo.InvariantCulture);
            if (h is < 0 or > 23) return false;
            hour = h;
            minute = 0;
            return true;
        }

        if (s.Length is 3 or 4)
        {
            var split = s.Length - 2;
            var h = int.Parse(s[..split], CultureInfo.InvariantCulture);
            var m = int.Parse(s[split..], CultureInfo.InvariantCulture);
            if (h is < 0 or > 23 || m is < 0 or > 59) return false;
            hour = h;
            minute = m;
            return true;
        }

        return false;
    }

    /// <summary>清洗单条自定义时刻备注：移除控制字符、压缩空白并按字素簇截断至 16 字。</summary>
    public static string? SanitizeLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var sb = new StringBuilder(raw.Length);
        var prevSpace = false;
        foreach (var ch in raw.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            prevSpace = false;
        }

        var cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0) return null;

        var info = new StringInfo(cleaned);
        if (info.LengthInTextElements <= MaxCustomLabelLength)
            return cleaned;

        var truncated = info.SubstringByTextElements(0, MaxCustomLabelLength).TrimEnd();
        return truncated.Length == 0 ? null : truncated;
    }

    /// <summary>清洗、按时刻去重并升序排列自定义报时列表（最多保留 24 项）。</summary>
    public static List<CustomChimeEntry> SanitizeCustomEntries(IEnumerable<CustomChimeEntry>? source)
    {
        var list = new List<CustomChimeEntry>();
        if (source is null) return list;

        var seen = new HashSet<int>();
        foreach (var entry in source)
        {
            if (entry is null) continue;
            if (entry.Hour is < 0 or > 23 || entry.Minute is < 0 or > 59) continue;

            var key = entry.Hour * 60 + entry.Minute;
            if (!seen.Add(key)) continue;

            list.Add(new CustomChimeEntry(
                entry.Hour,
                entry.Minute,
                SanitizeLabel(entry.Label),
                entry.Enabled));

            if (list.Count >= MaxCustomChimes) break;
        }

        list.Sort(static (a, b) => a.TotalMinutes.CompareTo(b.TotalMinutes));
        return list;
    }

    /// <summary>判定某分钟是否落在生效时段内（首尾均含；支持跨午夜时段如 22:00–06:00）。</summary>
    public static bool IsWithinActiveWindow(int minutesOfDay, bool activeWindowEnabled, int startMinutes, int endMinutes)
    {
        if (!activeWindowEnabled) return true;

        var now = ClampMinutesOfDay(minutesOfDay);
        var start = ClampMinutesOfDay(startMinutes);
        var end = ClampMinutesOfDay(endMinutes);

        if (start == end) return true;
        if (start < end) return now >= start && now <= end;
        return now >= start || now <= end;
    }

    public static bool IsOvernightWindow(int startMinutes, int endMinutes)
    {
        var start = ClampMinutesOfDay(startMinutes);
        var end = ClampMinutesOfDay(endMinutes);
        return start > end;
    }

    public static bool MatchesPeriodicInterval(ClockChimeIntervalMode mode, int minute) => mode switch
    {
        ClockChimeIntervalMode.Hourly => minute == 0,
        ClockChimeIntervalMode.HalfHourly => minute is 0 or 30,
        ClockChimeIntervalMode.QuarterHourly => minute is 0 or 15 or 30 or 45,
        ClockChimeIntervalMode.CustomOnly => false,
        _ => minute == 0,
    };

    /// <summary>
    /// 评估指定本地时刻是否应触发报时：
    /// 已启用的自定义时刻优先于周期报时（同分钟合并为一条不重复弹出，且不受周期生效时段抑制）；
    /// 周期报时按设定频率并在生效时段内触发。
    /// </summary>
    public static ClockChimeAlert? EvaluateAlert(ClockChimeSchedule schedule, DateTime now)
    {
        if (!schedule.Enabled) return null;

        var scheduled = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Kind);

        if (schedule.CustomTimes is { Count: > 0 } custom)
        {
            for (var i = 0; i < custom.Count; i++)
            {
                var entry = custom[i];
                if (entry.Enabled && entry.Hour == now.Hour && entry.Minute == now.Minute)
                    return new ClockChimeAlert(scheduled, IsCustom: true, CustomLabel: SanitizeLabel(entry.Label));
            }
        }

        if (MatchesPeriodicInterval(schedule.Interval, now.Minute)
            && IsWithinActiveWindow(
                now.Hour * 60 + now.Minute,
                schedule.ActiveWindowEnabled,
                schedule.StartMinutes,
                schedule.EndMinutes))
        {
            return new ClockChimeAlert(scheduled, IsCustom: false, CustomLabel: null);
        }

        return null;
    }

    /// <summary>
    /// 右侧报时横幅统一采用英文 12 小时制（如 <c>8:00 PM</c>、<c>9:30 AM</c>）；
    /// 含自定义备注时拼接为 <c>9:30 AM · 喝水</c>。
    /// </summary>
    public static string FormatBannerText(ClockChimeAlert alert)
    {
        var t = new DateTime(
            alert.ScheduledTime.Year,
            alert.ScheduledTime.Month,
            alert.ScheduledTime.Day,
            alert.ScheduledTime.Hour,
            alert.ScheduledTime.Minute,
            0,
            alert.ScheduledTime.Kind);
        var timeText = t.ToString("h:mm tt", CultureInfo.InvariantCulture);
        if (alert.IsCustom && !string.IsNullOrWhiteSpace(alert.CustomLabel))
            return $"{timeText} · {alert.CustomLabel.Trim()}";
        return timeText;
    }

    /// <summary>构造一条用于设置页即时试弹预览的报时载荷。</summary>
    public static ClockChimeAlert BuildPreviewAlert(ClockChimeSchedule schedule, DateTime now)
    {
        if (schedule.CustomTimes is { Count: > 0 } custom)
        {
            for (var i = 0; i < custom.Count; i++)
            {
                var entry = custom[i];
                if (!entry.Enabled) continue;
                var dt = new DateTime(now.Year, now.Month, now.Day, entry.Hour, entry.Minute, 0, now.Kind);
                return new ClockChimeAlert(dt, IsCustom: true, CustomLabel: SanitizeLabel(entry.Label));
            }
        }

        var minute = schedule.Interval switch
        {
            ClockChimeIntervalMode.HalfHourly => now.Minute >= 30 ? 30 : 0,
            ClockChimeIntervalMode.QuarterHourly => (now.Minute / 15) * 15,
            _ => 0,
        };
        var periodic = new DateTime(now.Year, now.Month, now.Day, now.Hour, minute, 0, now.Kind);
        return new ClockChimeAlert(periodic, IsCustom: false, CustomLabel: null);
    }
}
