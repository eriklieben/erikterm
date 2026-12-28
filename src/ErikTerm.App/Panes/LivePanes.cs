using System.Collections.Concurrent;

namespace ErikTerm.App.Panes;

/// <summary>
/// This process's panes, for a question that is asked off the main thread: which pane a process runs in. The windows'
/// own lists belong to the main thread; a shell's prompt is answered on the socket's thread (Ipc/ControlSocket.cs) and
/// can't wait for a frame. Each pane is here from its creation to its disposal.
/// </summary>
internal static class LivePanes
{
    private static readonly ConcurrentDictionary<int, Pane> s_panes = new();

    public static void Add(Pane pane) => s_panes[pane.Id] = pane;

    public static void Remove(Pane pane) => s_panes.TryRemove(new KeyValuePair<int, Pane>(pane.Id, pane));

    /// <summary>Whether pane <paramref name="id"/> is open, in any window.</summary>
    public static bool IsOpen(int id) => s_panes.ContainsKey(id);

    /// <summary>
    /// The pane process <paramref name="pid"/> runs in, among the panes whose program still runs; null: in none. Safe on
    /// any thread.
    /// </summary>
    public static Pane? OfProcess(int pid) => OfProcess(pid, static match =>
    {
        foreach (var (_, pane) in s_panes)
            if (!pane.Exited && match(pane)) return pane;
        return null;
    });

    /// <summary>
    /// The one rule for "the pane a process runs in", over the panes <paramref name="find"/> looks through: the pane
    /// it shares a session with (Unix: the session the pane's shell leads; Windows: the pane's console host), else on
    /// Unix the first pane shell among its parents (a program that started a session of its own). Null: outside
    /// erikterm. Windows doesn't walk parents: pids are reused there, and a process detached from the pane's console
    /// counts as outside, which is the safe way to be wrong.
    /// </summary>
    public static Pane? OfProcess(int pid, Func<Func<Pane, bool>, Pane?> find)
    {
        if (pid <= 0) return null;
        if (ErikTerm.Pty.ProcessInfo.SessionOf(pid) is > 0 and var session && find(p => p.Pty.SessionId == session) is { } pane) return pane;
        if (OperatingSystem.IsWindows()) return null;
        int cur = pid;
        for (int i = 0; i < 64 && cur > 1; i++, cur = ErikTerm.Pty.ProcessInfo.ParentOf(cur))
        {
            int shell = cur;
            if (find(p => p.Pty.ProcessId == shell) is { } found) return found;
        }
        return null;
    }
}
