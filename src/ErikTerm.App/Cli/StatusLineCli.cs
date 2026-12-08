using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;

namespace ErikTerm.App.Cli;

/// <summary>
/// <c>erikterm cli install-statusline</c>: sets up (or takes out) erikterm's status line in the agents' settings files,
/// with no running erikterm needed. Prints a line per agent; exits 1 when any file couldn't be changed.
/// </summary>
internal static class StatusLineCli
{
    public static int Run(CliInvocation inv, TextWriter stdout, Func<string, string?> env, string? processPath, bool? windows = null)
    {
        bool win = windows ?? OperatingSystem.IsWindows();
        string home = Home(env, win);
        string erikterm = StatusLineSetup.ErikTermCommand(env, processPath, win);
        bool failed = false;
        foreach (var agent in Agents(inv.Agent))
        {
            var result = StatusLineSetup.Apply(agent, agent.SettingsPath(env, home), erikterm, win, inv.Uninstall, inv.DryRun);
            stdout.WriteLine(Line(result, home));
            failed |= result.Failed;
        }
        return failed ? CliExit.Failed : CliExit.Ok;
    }

    /// <summary>The home folder the agents keep their settings under: $HOME, on Windows %USERPROFILE%.</summary>
    public static string Home(Func<string, string?> env, bool windows)
    {
        string? home = env(windows ? "USERPROFILE" : "HOME");
        return home is { Length: > 0 } ? home : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// <summary>The agents --agent names: claude, copilot, or both (all, or none given).</summary>
    public static IEnumerable<StatusLineAgent> Agents(string? which) => which switch
    {
        "claude" => [StatusLineAgent.Claude],
        "copilot" => [StatusLineAgent.Copilot],
        _ => StatusLineAgent.All,
    };

    /// <summary>"Claude Code (~/.claude/settings.json): added erikterm's status line: erikterm cli statusline".</summary>
    public static string Line(StatusLineResult r, string home) => $"{r.Check.Agent.Name} ({Tilde(r.Check.Path, home)}): {r.Message}";

    /// <summary>The path with the home folder as ~.</summary>
    public static string Tilde(string path, string home) =>
        home.Length > 1 && path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
}
