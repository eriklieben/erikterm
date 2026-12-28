using ErikTerm.App.Native;
using ErikTerm.Config;

namespace ErikTerm.App.Host;

/// <summary>An agent as <see cref="StayAwake"/> sees it: working or not, since when, and when its pane last printed something (Environment.TickCount64).</summary>
internal readonly record struct AgentAtWork(bool Working, long Since, long LastOutputAt);

/// <summary>
/// stay_awake: the computer doesn't go to sleep by itself during an agent's turn (Native/SleepBlock.cs). The screen still
/// turns off and locks. An agent that seems to work but has printed nothing for <see cref="SilentMs"/>, or has been at one
/// turn for <see cref="LongestTurnMs"/>, doesn't count: something stuck mustn't empty the battery. Main thread only.
/// </summary>
internal sealed class StayAwake(ISleepBlock block)
{
    /// <summary>How often the agents are looked at, and how long the block stays after the last turn (the next often follows at once).</summary>
    public const long CheckMs = 5000, LingerMs = 60_000;
    public const long SilentMs = 30 * 60_000, LongestTurnMs = 8 * 60 * 60_000;
    /// <summary>After the system refused, this long until it is asked again.</summary>
    public const long RetryMs = 10 * 60_000;

    private long _checkAt = long.MinValue, _workedAt, _retryAt = long.MinValue;

    /// <summary>It is time to look again; asked on every pass of the event loop.</summary>
    public bool Due(long now) => now >= _checkAt;

    public void Tick(long now, StayAwakeMode mode, Func<IEnumerable<AgentAtWork>> agents, Func<bool> onBattery)
    {
        if (!Due(now)) return;
        _checkAt = now + CheckMs;
        bool allowed = mode == StayAwakeMode.Always || (mode == StayAwakeMode.PluggedIn && !onBattery());
        bool working = allowed && agents().Any(a => Counts(a, now));
        if (working) _workedAt = now;
        if (working && !block.Held && now >= _retryAt && !block.Take()) _retryAt = now + RetryMs;
        else if (block.Held && !working && (!allowed || now - _workedAt >= LingerMs)) block.Release();
    }

    internal static bool Counts(AgentAtWork a, long now) =>
        a.Working && now - a.Since < LongestTurnMs && now - Math.Max(a.LastOutputAt, a.Since) < SilentMs;
}
