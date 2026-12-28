using System.Text.Json;

namespace ErikTerm.App.Agents;

/// <summary>
/// The pure part of finding a running coding agent's session id on disk (<see cref="AgentSessionLookup"/> does the
/// file system): the names and formats Claude Code and GitHub Copilot CLI use, checked against the CLIs themselves.
/// <list type="bullet">
/// <item>Claude Code (2.1.337): every interactive process writes <c>~/.claude/sessions/&lt;pid&gt;.json</c>
/// (<c>{"pid", "sessionId", "cwd", "startedAt", "procStart", …}</c>), rewrites <c>sessionId</c> when /clear or /resume
/// switches sessions and deletes the file when it exits. <c>procStart</c> is the process's start time (Linux: field 22
/// of /proc/&lt;pid&gt;/stat) and <c>pidDomain</c> names its pid namespace ("linux:&lt;machine&gt;:pid:[&lt;inode&gt;]"), so a
/// record from a reused pid or from a container sharing the folder can be told apart. <c>CLAUDE_CONFIG_DIR</c> moves
/// <c>~/.claude</c>. (Transcripts, <c>~/.claude/projects/&lt;cwd&gt;/&lt;id&gt;.jsonl</c>, are never used to find the
/// session: several agents in one folder can't be told apart by them. Once the id is known, AgentModelUsage.cs reads
/// its transcript's usage per model.)</item>
/// <item>GitHub Copilot CLI (1.0.121): <c>~/.copilot/session-state/&lt;id&gt;/</c> per session; while a process has
/// the session open it holds <c>inuse.&lt;pid&gt;.lock</c> there (gone when it exits or switches). <c>COPILOT_HOME</c>
/// moves <c>~/.copilot</c>.</item>
/// </list>
/// A session is only ever matched by the agent's pid, never by folder or by the newest file. Only names, times and a
/// record's id/pid/start fields are read; no conversation is opened.
/// </summary>
internal static class AgentSessionFiles
{
    public const string ClaudeAgent = "claude-code";
    public const string CopilotAgent = "copilot-cli";

    /// <summary>The largest sessions/&lt;pid&gt;.json read (real ones are about 1 KB).</summary>
    public const int MaxSessionFileBytes = 64 * 1024;

    /// <summary>Claude Code's folder: <c>CLAUDE_CONFIG_DIR</c>, else <c>~/.claude</c>.</summary>
    public static string ClaudeHome() => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } c ? c : Path.Combine(UserHome(), ".claude");

    /// <summary>GitHub Copilot CLI's folder: <c>COPILOT_HOME</c>, else <c>~/.copilot</c>.</summary>
    public static string CopilotHome() => Environment.GetEnvironmentVariable("COPILOT_HOME") is { Length: > 0 } h ? h : Path.Combine(UserHome(), ".copilot");

    /// <summary>Claude Code's folders: <see cref="ClaudeHome"/> first, then the other profiles' (<c>~/.claude-*</c> with a <c>projects</c> folder).</summary>
    public static IReadOnlyList<string> ClaudeHomes() => Homes(ClaudeHome(), UserHome(), ".claude", "projects");

    /// <summary>GitHub Copilot CLI's folders: <see cref="CopilotHome"/> first, then the other profiles' (<c>~/.copilot-*</c> with a <c>session-state</c> folder).</summary>
    public static IReadOnlyList<string> CopilotHomes() => Homes(CopilotHome(), UserHome(), ".copilot", "session-state");

    /// <summary>
    /// <paramref name="primary"/>, then the folders in <paramref name="home"/> named <paramref name="name"/> plus a suffix
    /// (<c>.claude-work</c>, <c>.claude2</c>) that hold <paramref name="marker"/>, by name; the default folder too when the
    /// primary is elsewhere.
    /// </summary>
    internal static IReadOnlyList<string> Homes(string primary, string home, string name, string marker)
    {
        var homes = new List<string> { primary };
        static string Trim(string d) => d.TrimEnd('/', '\\');
        try
        {
            var found = new DirectoryInfo(home).EnumerateDirectories(name + "*")
                .Where(d => Directory.Exists(Path.Combine(d.FullName, marker)))
                .Select(d => d.FullName).Order(StringComparer.Ordinal);
            homes.AddRange(found.Where(dir => !string.Equals(Trim(primary), Trim(dir), StringComparison.Ordinal)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the home folder can't be listed: the primary folder only
        }
        return homes;
    }

    /// <summary>
    /// The folders in <paramref name="root"/> (<c>projects</c>, <c>session-state</c>), each once: a link to another one of
    /// them, as is left for a project that was renamed, goes to <paramref name="aliases"/>, and a link to nothing is left out.
    /// Throws what listing the folder throws; empty when there is none.
    /// </summary>
    internal static List<DirectoryInfo> SessionFolders(string root, out List<DirectoryInfo> aliases)
    {
        aliases = [];
        var folders = new List<DirectoryInfo>();
        var parent = new DirectoryInfo(root);
        if (!parent.Exists) return folders;
        var links = new List<DirectoryInfo>();
        foreach (var d in parent.EnumerateDirectories()) (d.LinkTarget is null ? folders : links).Add(d);
        var seen = folders.Select(d => d.FullName).ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var link in links.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            if (Target(link) is not { } target) continue;
            (seen.Add(target) ? folders : aliases).Add(link);
        }
        return folders;
    }

    /// <summary>Where a link leads in the end; null when nothing is there.</summary>
    private static string? Target(DirectoryInfo link)
    {
        try { return link.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo { Exists: true } t ? Path.TrimEndingDirectorySeparator(t.FullName) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // links in a circle
    }

    private static string UserHome() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The agents whose session ids can be found on disk.</summary>
    public static bool Supports(string? agentId) => agentId is ClaudeAgent or CopilotAgent;

    /// <summary>What a Claude Code sessions/&lt;pid&gt;.json says.</summary>
    public readonly record struct ClaudeSession(int Pid, string SessionId, long StartedAtMs, string? ProcStart, string? PidDomain);

    /// <summary>A sessions/&lt;pid&gt;.json, or null when it isn't one (malformed, no pid, no usable id).</summary>
    public static ClaudeSession? ParseClaudeSession(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty || json.Length > MaxSessionFileBytes) return null;
        try
        {
            var reader = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("pid", out var pidEl) || pidEl.ValueKind != JsonValueKind.Number || !pidEl.TryGetInt32(out int pid) || pid <= 0) return null;
            if (!root.TryGetProperty("sessionId", out var idEl) || idEl.ValueKind != JsonValueKind.String) return null;
            string? id = idEl.GetString();
            if (!AgentResume.IsSessionId(id)) return null;
            long started = root.TryGetProperty("startedAt", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out long ms) ? ms : 0;
            return new ClaudeSession(pid, id!, started, Text(root, "procStart"), Text(root, "pidDomain"));
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>The pid a sessions folder's file name stands for ("1234.json" → 1234), else -1.</summary>
    public static int ClaudeSessionFilePid(string fileName)
    {
        if (!fileName.EndsWith(".json", StringComparison.Ordinal)) return -1;
        var digits = fileName.AsSpan(0, fileName.Length - ".json".Length);
        return digits.Length is > 0 and <= 10 && IsDigits(digits) && int.TryParse(digits, out int pid) && pid > 0 ? pid : -1;
    }

    /// <summary>What erikterm knows about the live process a record or lock names.</summary>
    /// <param name="StartUtc">When it started, or null.</param>
    /// <param name="StartTicks">Linux: field 22 of its /proc stat (what Claude Code records as procStart), else null.</param>
    /// <param name="PidNamespace">Linux: its pid namespace ("pid:[4026531836]"), else null.</param>
    public readonly record struct LiveProcess(DateTime? StartUtc, string? StartTicks, string? PidNamespace);

    /// <summary>
    /// The record was written by this very process, not by an earlier one that had the same pid (a crash leaves the file
    /// behind) or by one in a container sharing the folder: same start ticks and pid namespace where both are known, and
    /// written no earlier than the process started. What can't be compared can't disprove it.
    /// </summary>
    public static bool WrittenBy(ClaudeSession session, LiveProcess process)
    {
        if (session.ProcStart is { Length: > 0 } recorded && process.StartTicks is { Length: > 0 } ticks && recorded != ticks) return false;
        if (session.PidDomain is { Length: > 0 } domain && process.PidNamespace is { Length: > 0 } ns && !domain.EndsWith(":" + ns, StringComparison.Ordinal)) return false;
        return session.StartedAtMs <= 0 || !NotBefore(DateTimeOffset.FromUnixTimeMilliseconds(session.StartedAtMs).UtcDateTime, process.StartUtc);
    }

    /// <summary>A Copilot CLI lock was taken by this process: not before it started (an older lock is a dead process's whose pid came back).</summary>
    public static bool LockedBy(DateTime lockedUtc, LiveProcess process) => !NotBefore(lockedUtc, process.StartUtc);

    /// <summary>The file time is clearly earlier than the process start (allowing for clock and file system granularity).</summary>
    private static bool NotBefore(DateTime writtenUtc, DateTime? startUtc) => startUtc is { } start && writtenUtc < start - TimeSpan.FromSeconds(2);

    /// <summary>The pid in a Copilot CLI lock name ("inuse.1234.lock" → 1234), else -1.</summary>
    public static int CopilotLockPid(string fileName)
    {
        if (!fileName.StartsWith("inuse.", StringComparison.Ordinal) || !fileName.EndsWith(".lock", StringComparison.Ordinal)) return -1;
        var digits = fileName.AsSpan("inuse.".Length, Math.Max(0, fileName.Length - "inuse.".Length - ".lock".Length));
        return digits.Length is > 0 and <= 10 && IsDigits(digits) && int.TryParse(digits, out int pid) && pid > 0 ? pid : -1;
    }

    /// <summary>The Copilot CLI lock file a process holds in a session's folder.</summary>
    public static string CopilotLockName(int pid) => $"inuse.{pid}.lock";

    /// <summary>Of the sessions the process holds a lock in, the one it locked last (a stale lock is older).</summary>
    public static string? PickCopilotSession(IEnumerable<(string Id, DateTime LockedUtc)> held) =>
        held.Where(h => AgentResume.IsSessionId(h.Id)).OrderByDescending(h => h.LockedUtc).Select(h => h.Id).FirstOrDefault();

    /// <summary>How far down the pane's foreground process the agent may run (npx → node → claude is two).</summary>
    public const int MaxWrapperDepth = 8;

    /// <summary>
    /// <paramref name="candidate"/> is the pane's foreground process or runs below it (a node wrapper, npx, a shell
    /// script that starts the CLI): walks up its parents. A process elsewhere (another pane, a container, ssh's far
    /// side, which isn't a local process at all) never is.
    /// </summary>
    public static bool RunsIn(int candidate, int foreground, Func<int, int> parentOf)
    {
        int pid = candidate;
        for (int depth = 0; depth <= MaxWrapperDepth && pid > 1; depth++)
        {
            if (pid == foreground) return true;
            pid = parentOf(pid);
        }
        return false;
    }

    private static bool IsDigits(ReadOnlySpan<char> s)
    {
        foreach (char c in s) if (!char.IsAsciiDigit(c)) return false;
        return true;
    }
}
