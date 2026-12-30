using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core;
using Shima.Plugins;
using Shima.Providers;

namespace Shima;

public partial class IslandWindow
{
    private const string AgentPromptGlyph = "\uE7E7";
    private bool _agentAlertsEnabled = true;
    private bool _agentGlyphPulsing;

    public void SetAgentAlertsEnabled(bool enabled)
    {
        _agentAlertsEnabled = enabled;
        if (!enabled) ClearAgentAlerts();
    }

    private void ClearAgentAlerts(string? owner = null, bool promptsOnly = false)
    {
        bool Matches(SideBannerItem item) => item.Kind == SideBannerKind.AgentTask
            && (owner is null || item.OwnerProviderId == owner || item.OwnerProviderId.StartsWith(owner + ":", StringComparison.Ordinal))
            && (!promptsOnly || item.Glyph == AgentPromptGlyph);

        for (var i = _milestoneBannerQueue.Count; i > 0; i--)
        {
            var item = _milestoneBannerQueue.Dequeue();
            if (!Matches(item)) _milestoneBannerQueue.Enqueue(item);
        }
        if (_activeMilestoneBanner is { } active && Matches(active))
        {
            StopMilestoneBannerTimer();
            if (!_isClosed) AdvanceMilestoneBannerQueue();
        }
    }

    private void DispatchAgentOrQuotaMilestone(AgyMilestoneEvent ev)
    {
        if (AgentAlerts.IsAgent(ev.Kind)) ShowAgentAlert(ev);
        else OnAgyMilestoneTriggered(ev);
    }

    internal void ShowAgentAlert(AgyMilestoneEvent ev, Action? onClickForTest = null)
    {
        if (!_agentAlertsEnabled || _isClosed || _renderingSuspended || _manuallyHidden) return;
        var codex = IsCodexMilestone(ev);
        var owner = codex ? CodexPackage.Id : AgyQuotaProvider.ProviderKey;
        if (ev.AgentScope is { } scope) owner += ":" + scope;
        var (text, glyph, dark, light) = ev.Kind switch
        {
            AgyMilestoneKind.AgentNeedsInput => (Loc.Pick("Input needed", "等你确认"), AgentPromptGlyph,
                Color.FromRgb(255, 193, 71), Color.FromRgb(155, 92, 0)),
            AgyMilestoneKind.AgentError => (Loc.Pick("Task error", "任务异常"), "\uEA39",
                Color.FromRgb(255, 103, 99), Color.FromRgb(196, 35, 37)),
            AgyMilestoneKind.AgentStopped => (Loc.Pick("Stopped", "已中断"), "\uE71A",
                Color.FromRgb(192, 197, 209), Color.FromRgb(87, 95, 114)),
            AgyMilestoneKind.AgentRunEnded => (Loc.Pick("Run ended", "运行结束"), "\uE73E",
                Color.FromRgb(88, 217, 159), Color.FromRgb(3, 127, 84)),
            AgyMilestoneKind.AgentCompleted => (Loc.Pick("Task complete", "任务完成"), "\uE73E",
                Color.FromRgb(88, 217, 159), Color.FromRgb(3, 127, 84)),
            _ => throw new ArgumentOutOfRangeException(nameof(ev))
        };
        if (ev.Kind != AgyMilestoneKind.AgentNeedsInput)
            ClearAgentAlerts(owner, promptsOnly: true);

        var name = codex ? "Codex" : "AGY";
        TryEnqueueMilestoneBanner(new SideBannerItem(
            SideBannerKind.AgentTask, owner, $"{name} · {text}", glyph, false, dark, light,
            DwellMs: ev.Kind == AgyMilestoneKind.AgentNeedsInput ? 6_000 : 3_600,
            OnClick: onClickForTest ?? (() => FocusAgentHost(codex))));
    }

    private void ApplyAgentPulse(SideBannerItem item)
    {
        if (_agentGlyphPulsing)
        {
            MilestoneSplitBannerGlyph.BeginAnimation(OpacityProperty, null);
            _agentGlyphPulsing = false;
        }
        if (item.Kind != SideBannerKind.AgentTask || item.Glyph != AgentPromptGlyph || MotionPreferences.IsReducedMotion)
            return;
        // Bounded even when a higher-priority HUD temporarily covers the banner.
        _agentGlyphPulsing = true;
        MilestoneSplitBannerGlyph.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1.0, 0.42, TimeSpan.FromMilliseconds(620))
            {
                AutoReverse = true,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                RepeatBehavior = new RepeatBehavior(4),
                FillBehavior = FillBehavior.Stop
            });
    }

    [LibraryImport("user32.dll", EntryPoint = "IsIconic")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AgentWindowIsMinimized(nint handle);

    [LibraryImport("user32.dll", EntryPoint = "ShowWindowAsync")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RestoreAgentWindow(nint handle, int command);

    // User click only. Never launch a program, send input or open an untrusted path.
    private static void FocusAgentHost(bool codex)
    {
        string[] names = codex ? ["Codex"] : ["Antigravity", "agy"];
        foreach (var name in names)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var p in processes)
                {
                    try
                    {
                        var handle = p.MainWindowHandle;
                        if (handle == 0 || !IsWindow(handle)) continue;
                        if (AgentWindowIsMinimized(handle)) RestoreAgentWindow(handle, 9); // SW_RESTORE
                        if (SetForegroundWindow(handle)) return;
                    }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // A helper process may exit while we enumerate the application windows.
                    }
                }
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        }
    }
}
