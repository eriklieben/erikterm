using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// One pane's turn snapshots (<see cref="AgentTurnGit"/>), oldest first, at most <see cref="AgentTurnGit.Keep"/>. The
/// list is the main thread's; the git work for the pane runs on background threads one call at a time under
/// <see cref="Gate"/>, so a snapshot, an undo and the cleanup when the pane closes never overlap.
/// </summary>
internal sealed class AgentTurns
{
    private readonly List<TurnSnapshot> _snapshots = [];

    /// <summary>Held by the background thread doing this pane's git work.</summary>
    public readonly Lock Gate = new();

    /// <summary>The number of the next snapshot's ref.</summary>
    public int Counter;

    /// <summary>A snapshot is being taken (main thread): a turn start meanwhile is the same start, and is skipped.</summary>
    public bool Taking;

    private volatile bool _released;
    private readonly HashSet<string> _touchedRoots = new(StringComparer.Ordinal); // under Gate

    /// <summary>The pane is gone: no new snapshot is taken.</summary>
    public bool Released => _released;

    public IReadOnlyList<TurnSnapshot> Snapshots => _snapshots;

    /// <summary>The start of the last turn, or null before the first one.</summary>
    public TurnSnapshot? Last => _snapshots.Count > 0 ? _snapshots[^1] : null;

    /// <summary>The start of the turn before the last one, in the same repository; null when there is none.</summary>
    public TurnSnapshot? BeforeLast =>
        _snapshots.Count > 1 && _snapshots[^2].Root == _snapshots[^1].Root ? _snapshots[^2] : null;

    /// <summary>Adds a new snapshot (the same one again is ignored) and returns the refs to keep in its repository.</summary>
    public List<string> Add(TurnSnapshot snapshot)
    {
        if (!ReferenceEquals(Last, snapshot) && Last?.Ref != snapshot.Ref) _snapshots.Add(snapshot);
        while (_snapshots.Count > AgentTurnGit.Keep) _snapshots.RemoveAt(0);
        return [.. _snapshots.Where(s => s.Root == snapshot.Root).Select(s => s.Ref)];
    }

    /// <summary>
    /// Background thread: takes a snapshot under <see cref="Gate"/> and notes its repository for <see cref="Release"/>;
    /// null once the pane is gone or when git couldn't.
    /// </summary>
    public TurnSnapshot? TakeSnapshot(string cwd, string refDir, int number, TurnSnapshot? previous)
    {
        lock (Gate)
        {
            if (_released) return null;
            var snapshot = AgentTurnGit.Take(cwd, refDir, number, previous);
            if (snapshot is null) return null;
            if (_touchedRoots.Add(snapshot.Root)) AgentTurnGit.PruneOrphans(snapshot.Root, Environment.ProcessId);
            return snapshot;
        }
    }

    /// <summary>
    /// The pane closed: its refs are deleted in the background (pane closes don't wait for git). A process that exits
    /// first leaves them behind; the next snapshot in that repository removes them (<see cref="AgentTurnGit.PruneOrphans"/>).
    /// </summary>
    public void Release(string refDir)
    {
        if (_released) return;
        _released = true;
        if (_snapshots.Count == 0 && !Taking) return;
        Task.Run(() =>
        {
            // Under the gate: a snapshot still being taken finishes first, and its repository is in the set.
            lock (Gate)
                foreach (string root in _touchedRoots) AgentTurnGit.Prune(root, refDir, []);
        });
    }
}

/// <summary>When a turn starts, for the snapshot.</summary>
internal static class AgentTurnRules
{
    /// <summary>
    /// The agent went to work from rest (idle, an unseen done, or nothing known yet). Waiting to working is the same
    /// turn going on after a permission prompt or a question, so it doesn't count.
    /// </summary>
    public static bool StartsTurn(AgentTransition t) =>
        t.To == AgentState.Working && t.From is AgentState.Idle or AgentState.Done or AgentState.None;
}
