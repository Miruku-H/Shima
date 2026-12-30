namespace Shima.Core;

internal enum AgyAgentConversationState
{
    Active,
    TerminalIdle,
    Aborted,
    Unknown,
}

internal readonly record struct AgyAgentConversationSignal(
    AgyAgentConversationState State,
    int StepMarker = 0);

internal readonly record struct AgyAgentObservation(
    IReadOnlyDictionary<string, AgyAgentConversationSignal> Signals,
    bool TransientBusy = false)
{
    internal static readonly AgyAgentObservation Empty =
        new(new Dictionary<string, AgyAgentConversationSignal>(0, StringComparer.Ordinal), false);
}

/// <summary>No session titles, paths, IDs or event bodies are sent to the UI.</summary>
internal static class AgentAlerts
{
    internal static AgyMilestoneEvent Event(AgyMilestoneKind kind, bool codex) =>
        new(kind, string.Empty, codex ? "Codex" : "AGY", 0, null);

    internal static bool IsAgent(AgyMilestoneKind kind) => kind is
        AgyMilestoneKind.AgentCompleted or AgyMilestoneKind.AgentStopped or
        AgyMilestoneKind.AgentError or AgyMilestoneKind.AgentNeedsInput or AgyMilestoneKind.AgentRunEnded;
}

/// <summary>
/// An AGY step completing or temporarily pausing (between tool calls, retries, subagents,
/// or background commands) is not proof of run completion. Only announce the end of an
/// observed top-level run after authoritative terminal-idle confirmation holds quiet with
/// no new step progression across <paramref name="holdMs"/>.
/// </summary>
internal sealed class AgyAgentAlertTracker(long holdMs)
{
    private readonly record struct TrackedRun(long? QuietSinceMs, int LastStepMarker);

    private readonly Dictionary<string, TrackedRun> _observed = new(StringComparer.Ordinal);
    private long _lastScan;

    internal bool HasTrackedRuns => _observed.Count > 0;

    internal void Reset()
    {
        _observed.Clear();
        _lastScan = 0;
    }

    internal bool Observe(bool? hostAlive, AgyAgentObservation observation, long nowMs, ref long? nextProbeMs)
    {
        if (hostAlive != true)
        {
            Reset();
            return false;
        }
        if (nowMs < _lastScan) return false;
        _lastScan = nowMs;

        if (observation.TransientBusy)
        {
            if (_observed.Count > 0)
            {
                // Transient SQLite lock must neither drop tracked runs nor advance their quiet timer.
                foreach (var key in _observed.Keys.ToArray())
                    _observed[key] = _observed[key] with { QuietSinceMs = null };
                var retryMs = Math.Min(holdMs, 1_500L);
                nextProbeMs = Math.Min(nextProbeMs ?? retryMs, retryMs);
            }
            return false;
        }

        var signals = observation.Signals;
        if (_observed.Count > 0)
        {
            // A missing database, aged-out WAL or evicted entry is not a completion.
            foreach (var key in _observed.Keys.ToArray())
                if (!signals.ContainsKey(key)) _observed.Remove(key);
        }

        var ended = false;
        foreach (var (key, signal) in signals)
        {
            switch (signal.State)
            {
                case AgyAgentConversationState.Active:
                    _observed[key] = new TrackedRun(null, signal.StepMarker);
                    break;

                case AgyAgentConversationState.Aborted:
                    _observed.Remove(key);
                    break;

                case AgyAgentConversationState.Unknown:
                    if (_observed.TryGetValue(key, out var held))
                    {
                        _observed[key] = held with { QuietSinceMs = null };
                        var retryMs = Math.Min(holdMs, 1_500L);
                        nextProbeMs = Math.Min(nextProbeMs ?? retryMs, retryMs);
                    }
                    break;

                case AgyAgentConversationState.TerminalIdle:
                    if (!_observed.TryGetValue(key, out var tracked)) break;

                    // Any step progression resets quiet confirmation so mid-task pauses never accumulate.
                    var since = tracked.QuietSinceMs is { } existingSince && tracked.LastStepMarker == signal.StepMarker
                        ? existingSince
                        : nowMs;
                    var wait = holdMs - (nowMs - since);
                    if (wait > 0)
                    {
                        _observed[key] = new TrackedRun(since, signal.StepMarker);
                        nextProbeMs = Math.Min(nextProbeMs ?? wait, wait);
                    }
                    else
                    {
                        _observed.Remove(key);
                        // Do not replay a delayed confirmation after an extended sleep.
                        if (nowMs - since <= holdMs + 15_000) ended = true;
                    }
                    break;
            }
        }
        return ended;
    }
}
