using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Shima.Core;
using Shima.Interop;

namespace Shima.Plugins;

/// <summary>
/// 内置可选「久坐提醒」插件（默认关闭、零联网、零键盘钩子、静止 0% CPU）：
/// - 复用 Win32 <c>GetLastInputInfo</c> 判断连续活跃使用时长（不记录任何按键内容）；
/// - 离开键鼠或锁屏/熄屏/休眠达到设定休息时长时自动清零计时；
/// - 全屏游戏/演示期间自动延后提醒，退出全屏后再温和提示；
/// - 运行许可独立落 <c>plugin-grants.json</c>，绝不写入 <c>AppConfig.Providers</c>。
/// </summary>
internal sealed class SedentaryReminderPlugin : IDisposable
{
    public const string Id = "sedentary-reminder";
    public const string Origin = "builtin:shima/sedentary-reminder";
    public const string Digest = "builtin-sedentary-v1";
    public const string ActivityId = "sedentary-main";
    public const string ResetActionId = "reset";
    public const string SnoozeActionId = "snooze10";

    public static readonly int[] IntervalChoices = [30, 45, 50, 60];
    public static readonly int[] BreakResetChoices = [3, 5];
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 240;
    public const int MinBreakResetMinutes = 1;
    public const int MaxBreakResetMinutes = 60;

    private const double BriefIdlePauseMinutes = 2.0;
    private const double MaxSingleTickMinutes = 2.0;
    internal const int DefaultIntervalMinutes = 50;
    private const int DefaultBreakResetMinutes = 5;
    private const int SnoozeStepMinutes = 10;

    public static string Name => Loc.Pick("Break reminder", "久坐提醒");
    public static string Attribution => Loc.Pick("Built-in · Local only", "内置 · 仅本机");

    private readonly Dispatcher _dispatcher;
    private readonly PluginStateStore _store;
    private readonly PluginGrantStore _grants;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan?> _readIdle;
    private readonly DispatcherTimer _timer;
    private readonly string _root;
    private readonly string _dataDir;
    private readonly string _prefsPath;

    private VisualPauseReason _powerReasons;
    private DateTimeOffset? _lastTickAt;
    private DateTimeOffset? _desktopPausedAt;
    private double _activeMinutes;
    private int _snoozeExtraMinutes;
    private int _alertCycle;
    private bool _alertFiredForTarget;
    private bool _pendingDeferredAlert;
    private bool _isBriefIdle;
    private bool _right;
    private long _seq;
    private bool _disposed;

    public int IntervalMinutes { get; private set; } = DefaultIntervalMinutes;
    public int BreakResetMinutes { get; private set; } = DefaultBreakResetMinutes;
    public bool Enabled { get; private set; }
    public bool StorageError { get; private set; }
    public double ActiveMinutes => _activeMinutes;
    public int TargetMinutes => IntervalMinutes + _snoozeExtraMinutes;
    public bool IsDue => _activeMinutes >= TargetMinutes;
    public bool HasPendingDeferredAlert => _pendingDeferredAlert;
    public bool IsTimerRunningForTest => _timer.IsEnabled;

    public event Action? Changed;

    public SedentaryReminderPlugin(
        Dispatcher dispatcher,
        PluginStateStore store,
        string root,
        Func<DateTimeOffset>? now = null,
        Func<TimeSpan?>? readIdle = null)
    {
        _dispatcher = dispatcher;
        _store = store;
        _root = Path.GetFullPath(root);
        _grants = new PluginGrantStore(_root);
        _dataDir = Path.Combine(_root, "plugin-data", Id);
        _prefsPath = Path.Combine(_dataDir, "prefs.json");
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _readIdle = readIdle ?? ReadSystemIdle;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(60),
        };
        _timer.Tick += (_, _) => OnTimerTick();
    }

    private static TimeSpan? ReadSystemIdle()
        => WindowInterop.TryGetUserInputIdleTime(out var idle) ? idle : null;

    public void Start() => Run(() =>
    {
        LoadPreferences();
        if (!_grants.IsGranted(Id, Origin, Digest)) return;
        ActivateCore();
    });

    public void SetEnabled(bool enabled) => Run(() =>
    {
        if (enabled == Enabled) return;
        if (enabled)
        {
            LoadPreferences();
            _grants.SetGranted(Id, Origin, Digest, true);
            ActivateCore();
        }
        else
        {
            DeactivateCore();
            _grants.SetGranted(Id, Origin, Digest, false);
        }
    });

    public void SetIntervalMinutes(int minutes) => Run(() =>
    {
        var normalized = NormalizeInterval(minutes);
        if (normalized == IntervalMinutes) return;
        IntervalMinutes = normalized;
        _snoozeExtraMinutes = 0;
        if (_activeMinutes < TargetMinutes)
        {
            _alertFiredForTarget = false;
            _pendingDeferredAlert = false;
        }
        SavePreferences();
        if (Enabled) Publish();
    });

    public void SetBreakResetMinutes(int minutes) => Run(() =>
    {
        var normalized = NormalizeBreakReset(minutes);
        if (normalized == BreakResetMinutes) return;
        BreakResetMinutes = normalized;
        SavePreferences();
        if (Enabled) Publish();
    });

    public void SetRight(bool selected) => Run(() =>
    {
        if (_right == selected) return;
        _right = selected;
        if (Enabled) SavePreferences();
    });

    public void HandleAction(string actionId) => Run(() =>
    {
        if (!Enabled) return;
        switch (actionId)
        {
            case ResetActionId:
                ResetSessionCore(_now());
                Publish();
                break;
            case SnoozeActionId:
                var currentFloor = (int)Math.Ceiling(_activeMinutes);
                _snoozeExtraMinutes = Math.Max(_snoozeExtraMinutes, Math.Max(0, currentFloor - IntervalMinutes)) + SnoozeStepMinutes;
                _alertFiredForTarget = false;
                _pendingDeferredAlert = false;
                _alertCycle++;
                Publish();
                break;
        }
    });

    public void ResetNow() => HandleAction(ResetActionId);

    public void LanguageChanged()
    {
        if (_disposed) return;
        if (Enabled) Publish();
        Changed?.Invoke();
    }

    public void UpdatePowerReasons(VisualPauseReason reasons)
    {
        if (_disposed) return;
        var previous = _powerReasons;
        _powerReasons = reasons;
        if (!Enabled) return;

        var wasDesktopPaused = (previous & VisualPauseReason.Desktop) != 0;
        var nowDesktopPaused = (reasons & VisualPauseReason.Desktop) != 0;
        var now = _now();

        if (!wasDesktopPaused && nowDesktopPaused)
        {
            _desktopPausedAt = now;
            _timer.Stop();
            return;
        }

        if (wasDesktopPaused && !nowDesktopPaused)
        {
            var away = _desktopPausedAt is { } pausedAt ? now - pausedAt : TimeSpan.Zero;
            _desktopPausedAt = null;
            if (away >= TimeSpan.FromMinutes(BreakResetMinutes))
                ResetSessionCore(now);
            else
                _lastTickAt = now;

            _timer.Start();
            Publish();
        }

        var wasQuiet = IsQuietSuppression(previous);
        var nowQuiet = IsQuietSuppression(reasons);
        if (wasQuiet && !nowQuiet && _pendingDeferredAlert && !_alertFiredForTarget)
        {
            if (_readIdle() is { } idle && idle >= TimeSpan.FromMinutes(BreakResetMinutes))
            {
                ResetSessionCore(now);
            }
            else if (_activeMinutes >= TargetMinutes)
            {
                EmitBreakNotice();
            }
            Publish();
        }
    }

    /// <summary>推进一次时钟评估（由 60s 定时器或确定性单元测试调用）。</summary>
    internal void EvaluateTick()
    {
        if (_disposed || !Enabled || DesktopPaused) return;
        var now = _now();
        Advance(now);
        Publish();
    }

    private void OnTimerTick() => Run(EvaluateTick);

    private bool DesktopPaused => (_powerReasons & VisualPauseReason.Desktop) != 0;

    private static bool IsQuietSuppression(VisualPauseReason reasons)
        => (reasons & (VisualPauseReason.Fullscreen | VisualPauseReason.Hidden | VisualPauseReason.ManualHide)) != 0;

    private void ActivateCore()
    {
        Enabled = true;
        ResetSessionCore(_now());
        if (DesktopPaused)
        {
            _desktopPausedAt = _now();
            _timer.Stop();
        }
        else
        {
            _timer.Start();
        }
        Publish();
        if (_right && _store.RightId is null) _store.SetRight(Id);
    }

    private void DeactivateCore()
    {
        Enabled = false;
        _timer.Stop();
        _lastTickAt = null;
        _desktopPausedAt = null;
        _activeMinutes = 0;
        _snoozeExtraMinutes = 0;
        _alertFiredForTarget = false;
        _pendingDeferredAlert = false;
        _isBriefIdle = false;
        _store.Remove(Id);
    }

    private void ResetSessionCore(DateTimeOffset now)
    {
        _activeMinutes = 0;
        _snoozeExtraMinutes = 0;
        _lastTickAt = now;
        _alertFiredForTarget = false;
        _pendingDeferredAlert = false;
        _isBriefIdle = false;
        _alertCycle++;
    }

    private void Advance(DateTimeOffset now)
    {
        if (_lastTickAt is not { } previous)
        {
            _lastTickAt = now;
            return;
        }

        var elapsed = now - previous;
        _lastTickAt = now;
        if (elapsed <= TimeSpan.Zero) return;

        // 长时间挂起/跨时段跳跃超过休息阈值时直接视作已离开休息
        if (elapsed >= TimeSpan.FromMinutes(BreakResetMinutes))
        {
            ResetSessionCore(now);
            return;
        }

        var idle = _readIdle();
        if (idle is { } idleSpan)
        {
            if (idleSpan >= TimeSpan.FromMinutes(BreakResetMinutes))
            {
                ResetSessionCore(now);
                return;
            }

            if (idleSpan >= TimeSpan.FromMinutes(BriefIdlePauseMinutes))
            {
                _isBriefIdle = true;
                return;
            }
        }

        _isBriefIdle = false;
        _activeMinutes += Math.Min(elapsed.TotalMinutes, MaxSingleTickMinutes);

        if (_activeMinutes >= TargetMinutes && !_alertFiredForTarget)
        {
            if (IsQuietSuppression(_powerReasons))
                _pendingDeferredAlert = true;
            else
                EmitBreakNotice();
        }
    }

    private void EmitBreakNotice()
    {
        _alertFiredForTarget = true;
        _pendingDeferredAlert = false;
        var mins = Math.Max(IntervalMinutes, (int)Math.Round(_activeMinutes));
        var message = Loc.Pick(
            $"Active {mins} min · Time to stretch",
            $"已连续使用 {mins} 分钟，起身活动一下吧");
        _store.Offer(Id, $"break-{_alertCycle}", message);
    }

    private void Publish()
    {
        if (!Enabled) return;

        var now = _now();
        var shownMinutes = Math.Max(0, (int)Math.Floor(_activeMinutes));
        var target = TargetMinutes;
        var ratio = Math.Clamp(_activeMinutes / Math.Max(1.0, target), 0.0, 1.0);
        var due = _activeMinutes >= target;
        var soon = !due && ratio >= 0.85;
        var tone = due ? "danger" : soon ? "warning" : "ok";

        var badge = due
            ? new PluginBadge(Loc.Pick("Break due", "该休息了"), "danger")
            : _isBriefIdle
                ? new PluginBadge(Loc.Pick("Paused", "短暂离开"), "neutral")
                : soon
                    ? new PluginBadge(Loc.Pick("Soon", "即将提醒"), "warning")
                    : new PluginBadge(Loc.Pick("Active", "计时中"), "ok");

        var remaining = Math.Max(0, target - shownMinutes);
        var progressValueText = due
            ? Loc.Pick($"{shownMinutes} min · Stretch", $"已连续 {shownMinutes} 分钟 · 建议起身")
            : Loc.Pick($"{shownMinutes} / {target} min", $"{shownMinutes} / {target} 分钟");

        string detailText;
        if (_pendingDeferredAlert)
        {
            detailText = Loc.Pick(
                "Reminder paused during fullscreen and will appear once you exit.",
                "全屏期间暂不打扰，退出全屏后将温和提醒。");
        }
        else if (due)
        {
            detailText = Loc.Pick(
                $"Step away for {BreakResetMinutes} min to auto-reset, or tap below.",
                $"起身离开 {BreakResetMinutes} 分钟会自动清零，也可点击下方按钮。");
        }
        else if (_isBriefIdle)
        {
            detailText = Loc.Pick(
                $"No input recently. Auto-resets after {BreakResetMinutes} min away.",
                $"检测到短暂离开，满 {BreakResetMinutes} 分钟未操作将自动清零。");
        }
        else if (_snoozeExtraMinutes > 0)
        {
            detailText = Loc.Pick(
                $"Snoozed (+{_snoozeExtraMinutes} min) · {remaining} min until reminder.",
                $"已推迟提醒 · 距离下次提醒还有 {remaining} 分钟。");
        }
        else
        {
            detailText = Loc.Pick(
                $"{remaining} min until break · Auto-resets after {BreakResetMinutes} min away or lock.",
                $"距离提醒还有 {remaining} 分钟 · 离开或锁屏 {BreakResetMinutes} 分钟自动清零。");
        }

        var rightText = due
            ? Loc.Pick("Break", "该休息")
            : Loc.Pick($"{shownMinutes}m", $"{shownMinutes}分");

        var blocks = ImmutableArray.Create<PluginBlock>(
            new PluginHeader(
                Name,
                Loc.Pick(
                    $"Every {IntervalMinutes} min · Auto-reset {BreakResetMinutes} min",
                    $"每 {IntervalMinutes} 分钟提醒 · 离开 {BreakResetMinutes} 分钟重置"),
                "clock",
                badge),
            new PluginProgress(
                Loc.Pick("Continuous activity", "本次连续使用"),
                ratio,
                progressValueText,
                tone),
            new PluginText(detailText, Muted: true),
            new PluginActions(ImmutableArray.Create(
                new PluginAction(ResetActionId, Loc.Pick("Took a break", "已休息")),
                new PluginAction(SnoozeActionId, Loc.Pick("+10 min", "推迟 10 分钟")))));

        var summary = due
            ? Loc.Pick($"Active {shownMinutes} min · Break due", $"已连续使用 {shownMinutes} 分钟 · 该休息了")
            : Loc.Pick($"Active {shownMinutes} / {target} min", $"已连续使用 {shownMinutes} / {target} 分钟");

        var snapshot = new PluginSnapshot(
            ActivityId,
            ++_seq,
            now,
            LeaseSeconds: 3600,
            summary,
            new PluginRightSplit(rightText, tone, ratio),
            blocks);

        _store.Upsert(new PluginView(
            Id,
            Name,
            Attribution,
            snapshot,
            PluginFreshness.Fresh,
            PackageDirectory: null,
            LastObservedAt: now,
            Status: null,
            AllowRetry: false));
        Changed?.Invoke();
    }

    public string FormatSettingsStatus()
    {
        if (!Enabled) return Loc.Pick("Disabled", "已停用");
        var mins = Math.Max(0, (int)Math.Floor(_activeMinutes));
        if (IsDue)
            return Loc.Pick($"Active {mins} min · Break recommended", $"已连续使用 {mins} 分钟 · 建议起身休息");
        if (_isBriefIdle)
            return Loc.Pick($"Paused at {mins} min · Waiting for break reset", $"已暂停在 {mins} 分钟 · 离开满 {BreakResetMinutes} 分钟自动清零");
        return Loc.Pick($"Active {mins} / {TargetMinutes} min", $"已连续使用 {mins} / {TargetMinutes} 分钟");
    }

    private sealed record Prefs(int IntervalMinutes, int BreakResetMinutes, bool Right);

    private void LoadPreferences()
    {
        PluginLocalPath.Check(_prefsPath);
        if (!File.Exists(_prefsPath)) return;
        try
        {
            var info = new FileInfo(_prefsPath);
            if (info.Length is <= 0 or > 1024) return;
            var prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllBytes(_prefsPath));
            if (prefs is null) return;
            IntervalMinutes = NormalizeInterval(prefs.IntervalMinutes);
            BreakResetMinutes = NormalizeBreakReset(prefs.BreakResetMinutes);
            _right = prefs.Right;
        }
        catch (JsonException ex) { Diag.RecordSwallowed("SedentaryReminderPlugin", ex); }
    }

    private void SavePreferences()
    {
        PluginLocalPath.Check(_prefsPath);
        AtomicFile.WriteText(_prefsPath, JsonSerializer.Serialize(new Prefs(IntervalMinutes, BreakResetMinutes, _right)));
    }

    public static bool TryParseCustomInterval(string? raw, out int minutes)
    {
        minutes = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return false;
        if (parsed is < MinIntervalMinutes or > MaxIntervalMinutes) return false;
        minutes = parsed;
        return true;
    }

    private static int NormalizeInterval(int minutes)
        => minutes <= 0 ? DefaultIntervalMinutes : Math.Clamp(minutes, MinIntervalMinutes, MaxIntervalMinutes);

    private static int NormalizeBreakReset(int minutes)
        => minutes <= 0 ? DefaultBreakResetMinutes : Math.Clamp(minutes, MinBreakResetMinutes, MaxBreakResetMinutes);

    private void Run(Action action)
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        StorageError = false;
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            StorageError = true;
            Diag.Log($"[sedentary] Storage error: {ex.GetType().Name}: {ex.Message}");
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _store.Remove(Id);
        Changed = null;
    }
}
