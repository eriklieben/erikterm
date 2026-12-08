using System.Collections.Concurrent;
using ErikTerm.App.Agents;

namespace ErikTerm.App.Prompt;

/// <summary>
/// How many Claude Code and GitHub Copilot CLI sessions were started in a folder, and when the latest was last active,
/// from directory listings and file times. Claude Code keeps a folder's sessions in <c>projects/&lt;folder with every
/// character but letters and digits as -&gt;/*.jsonl</c>; Copilot CLI keeps each in <c>session-state/&lt;id&gt;/</c> with its
/// folder in <c>workspace.yaml</c>, read once per file change. An answer is kept for a few seconds.
/// </summary>
internal sealed class AgentSessionCount(string claudeHome, string copilotHome, Func<long>? clock = null)
{
    /// <summary>Sessions in a folder and the latest one's last activity (UTC).</summary>
    public readonly record struct Count(int Sessions, DateTime LatestUtc);

    private const long KeepMs = 5000;
    private static readonly ConcurrentDictionary<string, AgentSessionCount> s_byHomes = new(StringComparer.Ordinal);

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private readonly ConcurrentDictionary<string, (long At, Count Value)> _answers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTime Stamp, string? Cwd)> _copilotFolders = new(StringComparer.Ordinal);

    /// <summary>The counter for the agents' homes <paramref name="env"/> names (CLAUDE_CONFIG_DIR, COPILOT_HOME, else under HOME).</summary>
    public static AgentSessionCount For(Func<string, string?> env)
    {
        string home = env("HOME") is { Length: > 0 } h ? h : env("USERPROFILE") ?? "";
        string claude = env("CLAUDE_CONFIG_DIR") is { Length: > 0 } c ? c : Path.Combine(home, ".claude");
        string copilot = env("COPILOT_HOME") is { Length: > 0 } p ? p : Path.Combine(home, ".copilot");
        return s_byHomes.GetOrAdd(claude + "\n" + copilot, _ => new AgentSessionCount(claude, copilot));
    }

    /// <summary>The sessions started in <paramref name="folder"/>; zero sessions when there are none.</summary>
    public Count In(string folder)
    {
        string key = folder.TrimEnd('/', '\\');
        long now = _clock();
        if (_answers.TryGetValue(key, out var kept) && now - kept.At < KeepMs) return kept.Value;
        var claude = Claude(key);
        var copilot = Copilot(key);
        var value = new Count(claude.Sessions + copilot.Sessions, claude.LatestUtc > copilot.LatestUtc ? claude.LatestUtc : copilot.LatestUtc);
        if (_answers.Count > 256) _answers.Clear();
        _answers[key] = (now, value);
        return value;
    }

    /// <summary>Claude Code's folder name for a working folder: every character but ASCII letters and digits as '-'.</summary>
    internal static string ClaudeFolderName(string folder) =>
        string.Create(folder.Length, folder, static (span, f) =>
        {
            for (int i = 0; i < f.Length; i++) span[i] = char.IsAsciiLetterOrDigit(f[i]) ? f[i] : '-';
        });

    private Count Claude(string folder)
    {
        var dir = new DirectoryInfo(Path.Combine(claudeHome, "projects", ClaudeFolderName(folder)));
        int n = 0;
        DateTime latest = default;
        try
        {
            if (!dir.Exists) return default;
            foreach (var written in dir.EnumerateFiles("*.jsonl").Select(file => file.LastWriteTimeUtc))
            {
                n++;
                if (written > latest) latest = written;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a folder that went away: what was counted */ }
        return new Count(n, latest);
    }

    private Count Copilot(string folder)
    {
        var state = new DirectoryInfo(Path.Combine(copilotHome, "session-state"));
        int n = 0;
        DateTime latest = default;
        try
        {
            if (!state.Exists) return default;
            foreach (var session in state.EnumerateDirectories())
            {
                if (CopilotSession(session, folder) is not { } active) continue;
                n++;
                if (active > latest) latest = active;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* as for Claude Code */ }
        return new Count(n, latest);
    }

    /// <summary>When a Copilot CLI session in <paramref name="folder"/> was last active; null for one elsewhere.</summary>
    private DateTime? CopilotSession(DirectoryInfo session, string folder)
    {
        var workspace = new FileInfo(Path.Combine(session.FullName, "workspace.yaml"));
        if (!workspace.Exists || !PromptPaths.SamePath(CopilotFolder(workspace) ?? "", folder)) return null;
        var events = new FileInfo(Path.Combine(session.FullName, "events.jsonl"));
        return events.Exists && events.LastWriteTimeUtc > workspace.LastWriteTimeUtc ? events.LastWriteTimeUtc : workspace.LastWriteTimeUtc;
    }

    /// <summary>The folder a Copilot CLI session ran in, from its workspace.yaml (read again only when the file changed).</summary>
    private string? CopilotFolder(FileInfo workspace)
    {
        if (_copilotFolders.TryGetValue(workspace.FullName, out var known) && known.Stamp == workspace.LastWriteTimeUtc) return known.Cwd;
        string? cwd = null;
        if (workspace.Length <= PastSessionFiles.MaxWorkspaceBytes)
        {
            var fields = PastSessionFiles.TopLevelYaml(File.ReadAllText(workspace.FullName));
            cwd = fields.GetValueOrDefault("cwd") is { Length: > 0 } c ? c : fields.GetValueOrDefault("git_root");
        }
        _copilotFolders[workspace.FullName] = (workspace.LastWriteTimeUtc, cwd);
        return cwd;
    }

    /// <summary>"now", "5m ago", "3h ago", "2d ago".</summary>
    internal static string Ago(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "now",
        < 60 => ((int)span.TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture) + "m ago",
        < 60 * 24 => ((int)span.TotalHours).ToString(System.Globalization.CultureInfo.InvariantCulture) + "h ago",
        _ => ((int)span.TotalDays).ToString(System.Globalization.CultureInfo.InvariantCulture) + "d ago",
    };
}
