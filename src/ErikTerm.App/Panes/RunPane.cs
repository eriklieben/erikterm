using ErikTerm.App.Integrations;
using ErikTerm.App.Session;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>
/// What makes a pane a command pane: `erikterm cli run` opened it (WindowFeatures/WindowRuns.cs) for the pane its
/// caller runs in. It is temporary. Once its program has ended it closes by itself after <see cref="CloseAfter"/>, which
/// is by default 5 seconds after status 0 and never after another one; until then it stays until the user closes it, the
/// next `run` of the same caller uses it again, or the caller's pane closes. Windowing/RunPaneFlow.cs acts on this. Main thread.
/// </summary>
internal sealed class RunPane
{
    /// <summary>The pane whose program asked for the run (known by its process); null: a program outside erikterm.</summary>
    public int? Caller { get; init; }
    /// <summary>The program and its arguments, as given.</summary>
    public string[] Argv { get; init; } = [];
    /// <summary>The caller's PATH: the program is looked up there, and gets it.</summary>
    public string? SearchPath { get; init; }
    /// <summary>Set: it isn't a command's pane but shows this list (WindowFeatures/WindowTodos.cs).</summary>
    public TodoView? Todo { get; init; }
    /// <summary>One of the panes a caller has on screen one at a time: a command's, that the user didn't keep.</summary>
    public bool TakesTurns => !Pinned && Todo is null;
    /// <summary>--keep: stays after success too.</summary>
    public bool Keep { get; init; }
    /// <summary>The user chose to keep it (K): an ordinary pane from then on, that nothing closes or uses again.</summary>
    public bool Pinned { get; set; }
    /// <summary>A shell in it got input: the user (or a program) ran something else here, so it isn't used again.</summary>
    public bool ShellUsed { get; private set; }
    /// <summary>The caller's pane closed while the program ran: the user still gets to see how it ends.</summary>
    public bool Orphaned { get; set; }
    /// <summary>When it closes (Environment.TickCount64); null while nothing counts down.</summary>
    public long? CloseAt { get; private set; }

    /// <summary>Where the frame drew the last line's keys (Rendering/RunFrame.cs), for clicks.</summary>
    public readonly List<(RectF Rect, Rendering.RunHint Hint)> Hints = [];

    /// <summary>How it shows while minimized; kept when the pane is used again.</summary>
    public RunPill Pill { get; init; } = new();

    private string? _command;

    /// <summary>The command line for the frame: one line, quoted as a shell would need it.</summary>
    public string Command => Todo?.List.Title ?? (_command ??= CommandLineText.Clean(string.Join(' ', Argv.Select(Shown))));

    /// <summary>ShellQuote also quotes a plain option, which is only noise to read.</summary>
    private static string Shown(string argument)
    {
        string quoted = ShellQuote.Quote(argument), name = argument.TrimStart('-');
        return name.Length > 0 && ShellQuote.Quote(name) == name ? argument : quoted;
    }

    /// <param name="pill">That of the pane it uses again; null: a new pane.</param>
    public static RunPane For(Ipc.IpcRequest r, RunPill? pill = null) =>
        new() { Caller = r.FromPaneId, Argv = r.Argv ?? [], SearchPath = r.SearchPath, Keep = r.Keep, Pill = pill ?? new RunPill() };

    /// <summary>The same command, started once more in its pane.</summary>
    public RunPane Again() => new() { Caller = Caller, Argv = Argv, SearchPath = SearchPath, Keep = Keep, Pinned = Pinned, Pill = Pill };

    /// <summary>Whether a next `run` from pane <paramref name="caller"/> may use this pane, once its program has ended.</summary>
    public bool IsFor(int? caller) => caller is not null && Caller == caller && TakesTurns && !ShellUsed;

    /// <summary>How long (ms) it stays after <paramref name="exitCode"/> before it closes by itself (run_close_after, run_close_failed_after); null: it stays.</summary>
    public long? CloseAfter(int? exitCode, Settings settings)
    {
        if (Keep || Pinned) return null;
        return (exitCode == 0 ? settings.RunCloseAfterSeconds : settings.RunCloseFailedAfterSeconds) * 1000L;
    }

    /// <summary>
    /// The countdown, asked on every pass of the event loop: true when the pane should close now.
    /// <paramref name="inUse"/> (it has the focus, the pointer is over it, its text is selected or scrolled back) stops
    /// it, and it starts again from the full time, <paramref name="after"/> ms, afterwards.
    /// </summary>
    public bool CountDown(long now, long after, bool inUse)
    {
        if (inUse)
        {
            CloseAt = null;
            return false;
        }
        CloseAt ??= now + after;
        return now >= CloseAt;
    }

    public void StopCountDown() => CloseAt = null;

    /// <summary>Hook from the window's input path, before input goes to the program <paramref name="foreground"/> names.</summary>
    public void NoteInput(Func<string?> foreground)
    {
        if (!ShellUsed && RestorePrograms.IsShell(foreground())) ShellUsed = true;
    }
}

/// <summary>Finding the program of a run the way the caller's shell would.</summary>
internal static class RunProgram
{
    /// <summary>
    /// The file to start for <paramref name="name"/>: looked up on the caller's PATH, which can differ from erikterm's
    /// own (nvm, a virtual environment). A name with a slash is used as it is. On Windows the system looks on the
    /// PATH of the new program's environment itself.
    /// </summary>
    public static string Find(string name, string? path)
    {
        if (path is null || OperatingSystem.IsWindows() || name.Contains('/')) return name;
        foreach (string dir in path.Split(Path.PathSeparator))
        {
            string candidate = Path.Join(dir.Length > 0 ? dir : ".", name);
            if (IsExecutable(candidate)) return candidate;
        }
        throw new IOException($"{name}: no such program on the PATH");
    }

    private static bool IsExecutable(string file)
    {
        try
        {
            const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return !OperatingSystem.IsWindows() && File.Exists(file) && (File.GetUnixFileMode(file) & Execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
