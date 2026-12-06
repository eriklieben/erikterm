using System.Globalization;

namespace ErikTerm.App.Upgrade;

/// <summary>
/// The command line an erikterm restarting into a new binary execs (<c>--handoff FILE --handoff-panes FD:PID,…</c>
/// plus its own window arguments), and reading it back. The pane list repeats what the file holds, so the new process
/// can still hang the shells up when the file is unreadable: never a shell left without a terminal.
/// </summary>
internal static class HandoffArguments
{
    public const string FileArgument = "--handoff";
    public const string PanesArgument = "--handoff-panes";

    /// <summary>Environment variables the new process mustn't inherit: a debug script runs once per launch, not again after the restart.</summary>
    public static readonly string[] DroppedVariables = ["ERIKTERM_DEBUG_SCRIPT", "ERIKTERM_DEBUG_SCRIPT_FILE"];

    /// <summary>
    /// argv for the new process: <paramref name="binary"/>, the handoff arguments, then <paramref name="original"/>'s
    /// window arguments (config file, overrides, class, --new-process) without -e and what follows it (the panes
    /// are handed over instead) and without an earlier handoff's arguments.
    /// </summary>
    public static List<string> ExecArgv(string binary, IReadOnlyList<string> original, string file, IReadOnlyList<(int Fd, int Pid)> panes)
    {
        var argv = new List<string> { binary, FileArgument, file, PanesArgument, FormatPanes(panes) };
        int i = 0;
        while (i < original.Count)
        {
            string a = original[i];
            if (a == "-e") break;
            if (a is FileArgument or PanesArgument)
            {
                i += 2; // the argument and its value
                continue;
            }
            argv.Add(a);
            i++;
        }
        return argv;
    }

    public static string FormatPanes(IReadOnlyList<(int Fd, int Pid)> panes) =>
        string.Join(',', panes.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Fd}:{p.Pid}")));

    /// <summary>The FD:PID pairs of <see cref="PanesArgument"/>; malformed entries (and descriptors 0–2, pids ≤ 1) are skipped.</summary>
    public static List<(int Fd, int Pid)> ParsePanes(string? text)
    {
        var list = new List<(int, int)>();
        foreach (string item in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = item.IndexOf(':');
            if (colon <= 0) continue;
            if (int.TryParse(item.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out int fd)
                && int.TryParse(item.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
                && fd > 2 && pid > 1)
                list.Add((fd, pid));
        }
        return list;
    }

    /// <summary>This process's environment for the new one, without <see cref="DroppedVariables"/>.</summary>
    public static Dictionary<string, string> ExecEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            env[(string)e.Key] = (string?)e.Value ?? "";
        foreach (string name in DroppedVariables) env.Remove(name);
        return env;
    }
}
