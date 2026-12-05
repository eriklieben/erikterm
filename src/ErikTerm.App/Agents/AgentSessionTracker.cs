using ErikTerm.App.Panes;

namespace ErikTerm.App.Agents;

/// <summary>
/// Keeps <see cref="AgentPane.FoundSessionId"/> current for a pane running Claude Code or GitHub Copilot CLI whose
/// status line hasn't reported a session id: the session save records it, so "Resume N agents" works without any setup.
/// Rarely: shortly after the agent shows up, when its state changes, and every <see cref="RecheckMs"/> while it runs
/// (a /clear or /resume inside the agent switches sessions; the newest answer wins). The lookup
/// (<see cref="AgentSessionLookup"/>) runs on the thread pool; its answer is picked up by a later poll, on the main thread.
/// An id from the status line always wins: no lookup runs while there is one. Only a pane whose foreground process is
/// the agent is looked up: one seen only through its OSC 7501 records (inside ssh or a container) gets no id.
/// </summary>
internal sealed class AgentSessionTracker(Func<string, int, string?, string?> find, Func<Func<string?>, Task<string?>>? run = null)
{
    /// <summary>The agent writes its record moments after it starts.</summary>
    public const int FirstCheckMs = 1500;
    /// <summary>Between checks while nothing was found yet.</summary>
    public const int SearchMs = 10_000;
    /// <summary>Between checks once the session is known.</summary>
    public const int RecheckMs = 30_000;
    /// <summary>The soonest a state change checks again after the last check.</summary>
    public const int StateCheckMs = 3_000;

    private readonly Func<Func<string?>, Task<string?>> _run = run ?? (work => Task.Run(work));

    /// <summary>Hook from the agent poll, after the pane's agent was identified; <paramref name="stateChanged"/> when its state just moved.</summary>
    public void Poll(AgentPane a, bool stateChanged, long now)
    {
        if (a.SessionLookup is { IsCompleted: true } done)
        {
            a.SessionLookup = null;
            if (done.IsCompletedSuccessfully && done.Result is { } id && a.SessionPid == a.Pgid) a.FoundSessionId = id;
        }
        if (a.SessionLookup is not null || a.Definition?.Id is not { } agent || !AgentSessionFiles.Supports(agent) || a.Pgid <= 0) return;
        if (!a.AgentInFront) return; // an agent reporting through ssh or a container isn't a local process: nothing on disk is its
        if (a.Usage?.SessionId is not null) return; // the status line knows better
        if (a.SessionPid != a.Pgid)
        {
            a.SessionPid = a.Pgid;
            a.FoundSessionId = null;
            a.SessionCheckAt = now + FirstCheckMs;
        }
        if (stateChanged) a.SessionCheckAt = Math.Min(a.SessionCheckAt, a.SessionCheckedAt + StateCheckMs);
        if (now < a.SessionCheckAt) return;
        a.SessionCheckedAt = now;
        a.SessionCheckAt = now + (a.FoundSessionId is null ? SearchMs : RecheckMs);
        int pid = a.Pgid;
        string? previous = a.FoundSessionId;
        a.SessionLookup = _run(() => find(agent, pid, previous));
    }

    /// <summary>The agent left the pane: what was found was about it.</summary>
    public static void Forget(AgentPane a)
    {
        a.FoundSessionId = null;
        a.SessionPid = 0;
        a.SessionLookup = null;
    }
}
