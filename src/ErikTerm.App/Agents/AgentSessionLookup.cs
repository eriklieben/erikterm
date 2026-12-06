using System.Diagnostics;
using ErikTerm.Pty;

namespace ErikTerm.App.Agents;

/// <summary>The processes <see cref="AgentSessionLookup"/> asks about: the machine's, or a test's fake.</summary>
internal interface IAgentProcesses
{
    bool IsRunning(int pid);
    /// <summary>The parent pid, or -1.</summary>
    int ParentOf(int pid);
    AgentSessionFiles.LiveProcess Describe(int pid);
}

/// <summary>
/// Finds the session a running Claude Code or GitHub Copilot CLI process has open, from the per-process files the CLI
/// keeps (formats in <see cref="AgentSessionFiles"/>), so "Resume N agents" works without the status line bridge. Runs off
/// the UI thread (<see cref="AgentSessionTracker"/>); each call stats a few files and reads one small record.
/// <para>
/// Only the agent's own pid decides: a record or lock counts when its pid is the pane's foreground process or runs
/// below it (a wrapper started the CLI), is alive, and was written by that process rather than an earlier one with the
/// same pid. Several agents in one folder each find their own; an agent erikterm can't see as a local process (inside ssh
/// or a container) finds nothing.
/// </para>
/// </summary>
internal sealed class AgentSessionLookup(string claudeDir, string copilotDir, IAgentProcesses processes)
{
    /// <summary>The lookup for this machine: the CLIs' folders under the home folder (or where their variables move them), real processes.</summary>
    public static AgentSessionLookup ForThisMachine()
    {
        return new AgentSessionLookup(AgentSessionFiles.ClaudeHome(), AgentSessionFiles.CopilotHome(), new MachineProcesses());
    }

    /// <summary>The session the agent in front of the pane (<paramref name="foreground"/>) has open, or null. <paramref name="previous"/> is the last answer for it.</summary>
    public string? Find(string agentId, int foreground, string? previous)
    {
        if (foreground <= 0) return null;
        try
        {
            return agentId switch
            {
                AgentSessionFiles.ClaudeAgent => Claude(foreground),
                AgentSessionFiles.CopilotAgent => Copilot(foreground, previous),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The process may be the pane's agent: alive, and the foreground process or below it.</summary>
    private bool IsPanesAgent(int pid, int foreground) =>
        processes.IsRunning(pid) && AgentSessionFiles.RunsIn(pid, foreground, processes.ParentOf);

    // ---- Claude Code ------------------------------------------------------------------------------

    private string? Claude(int foreground)
    {
        string sessions = Path.Combine(claudeDir, "sessions");
        if (!Directory.Exists(sessions)) return null; // Claude Code before the sessions folder: no exact answer
        if (ReadClaudeSession(Path.Combine(sessions, $"{foreground}.json"), foreground, foreground) is { } own) return own;
        // A wrapper in front: the CLI is a child. Records are one per running Claude Code, so this is a short list.
        foreach (string file in Directory.EnumerateFiles(sessions, "*.json"))
        {
            int pid = AgentSessionFiles.ClaudeSessionFilePid(Path.GetFileName(file));
            if (pid > 0 && pid != foreground && ReadClaudeSession(file, pid, foreground) is { } id) return id;
        }
        return null;
    }

    private string? ReadClaudeSession(string file, int pid, int foreground)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length > AgentSessionFiles.MaxSessionFileBytes || !IsPanesAgent(pid, foreground)) return null;
        byte[] json;
        try { json = File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return null; } // the process just exited
        return AgentSessionFiles.ParseClaudeSession(json) is { } s && s.Pid == pid && AgentSessionFiles.WrittenBy(s, processes.Describe(pid)) ? s.SessionId : null;
    }

    // ---- GitHub Copilot CLI -----------------------------------------------------------------------

    private string? Copilot(int foreground, string? previous)
    {
        string state = Path.Combine(copilotDir, "session-state");
        if (!Directory.Exists(state)) return null;
        // Still in the same session: one stat.
        if (previous is not null && AgentResume.IsSessionId(previous) && StillHeld(state, previous, foreground)) return previous;
        var held = new List<(string Id, DateTime LockedUtc)>();
        var owners = new Dictionary<int, bool>();
        foreach (var dir in new DirectoryInfo(state).EnumerateDirectories())
            foreach (var lockFile in dir.EnumerateFiles("inuse.*.lock"))
                if (HeldByPane(lockFile, foreground, owners)) held.Add((dir.Name, lockFile.LastWriteTimeUtc));
        return AgentSessionFiles.PickCopilotSession(held);
    }

    /// <summary>The pane's agent still holds the lock on <paramref name="previous"/>'s session.</summary>
    private bool StillHeld(string state, string previous, int foreground)
    {
        var same = new FileInfo(Path.Combine(state, previous, AgentSessionFiles.CopilotLockName(foreground)));
        return same.Exists && processes.IsRunning(foreground) && AgentSessionFiles.LockedBy(same.LastWriteTimeUtc, processes.Describe(foreground));
    }

    /// <summary>A session lock written by the pane's agent (whether each pid is, remembered in <paramref name="owners"/>).</summary>
    private bool HeldByPane(FileInfo lockFile, int foreground, Dictionary<int, bool> owners)
    {
        int pid = AgentSessionFiles.CopilotLockPid(lockFile.Name);
        if (pid <= 0) return false;
        if (!owners.TryGetValue(pid, out bool ours)) owners[pid] = ours = IsPanesAgent(pid, foreground);
        return ours && AgentSessionFiles.LockedBy(lockFile.LastWriteTimeUtc, processes.Describe(pid));
    }

    // ---- Processes --------------------------------------------------------------------------------

    /// <summary>The real processes (ProcessInfo; Linux adds /proc's start ticks and pid namespace).</summary>
    private sealed class MachineProcesses : IAgentProcesses
    {
        public bool IsRunning(int pid) => ProcessInfo.IsRunning(pid);

        public int ParentOf(int pid) => ProcessInfo.ParentOf(pid);

        public AgentSessionFiles.LiveProcess Describe(int pid)
        {
            string? ticks = null, ns = null;
            if (OperatingSystem.IsLinux())
            {
                try { ticks = ProcessInfo.StatField(File.ReadAllText($"/proc/{pid}/stat"), 22); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* gone */ }
                try { ns = new FileInfo($"/proc/{pid}/ns/pid").LinkTarget; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* not ours to read */ }
            }
            return new AgentSessionFiles.LiveProcess(StartTime(pid), ticks, ns);
        }

        private static DateTime? StartTime(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.StartTime.ToUniversalTime();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return null;
            }
        }
    }
}
