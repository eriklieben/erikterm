using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Session;
using ErikTerm.Core;

namespace ErikTerm.App.Upgrade;

/// <summary>
/// The handoff file: what an erikterm that restarts into a new binary (<see cref="UpgradeRestart"/>) tells the process
/// it becomes. The windows are session.json's windows (<see cref="SessionWindow"/>), with every pane carrying
/// <see cref="SessionPane.Live"/>: the pty master descriptor the new process inherits, the shell's pid, and the
/// terminal's screen, scrollback and modes. It lives next to the control socket (private, 0600) and is deleted as soon
/// as it has been read.
/// </summary>
internal sealed class HandoffFile
{
    /// <summary>Bumped whenever an older erikterm couldn't read what this one writes (<c>erikterm --handoff-format</c>).</summary>
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    /// <summary>The process that wrote it: the same pid reads it (exec keeps the pid), anyone else ignores it.</summary>
    public int Pid { get; set; }
    public List<HandoffWindow> Windows { get; set; } = [];
    /// <summary>Where the windows were on the desktop; null where that can't be asked (only Hyprland answers).</summary>
    public HandoffDesktop? Desktop { get; set; }
}

internal sealed class HandoffWindow
{
    public SessionWindow Window { get; set; } = new();
    /// <summary>False for a window started with -e: it still isn't saved with the session.</summary>
    public bool SavesSession { get; set; } = true;
}

/// <summary>A running pane, handed over as it is.</summary>
internal sealed class HandoffPane
{
    /// <summary>The pane's id: its shell has it in ERIKTERM_PANE (and TMUX_PANE), so it must stay.</summary>
    public int Id { get; set; }
    /// <summary>The pty master, inherited across exec.</summary>
    public int Fd { get; set; }
    /// <summary>The pane's process (the shell), still a child of the same pid.</summary>
    public int Pid { get; set; }
    public List<string> LaunchArgv { get; set; } = [];
    public string? LaunchCwd { get; set; }
    public bool CloseOnExit { get; set; }
    public bool CreatedByTmux { get; set; }
    public string? TmuxTitle { get; set; }
    /// <summary>The program had exited (the pane was held with its exit bar).</summary>
    public int? ExitCode { get; set; }
    public HandoffTeammate? Teammate { get; set; }
    public List<string>? LaunchedAgent { get; set; }
    /// <summary>
    /// The key the pane's shell proves its reports with (Pane.MarkKey): the shell keeps sending it, so the new process
    /// has to know it. Only here, in the private file that is deleted once read; never in session.json.
    /// </summary>
    public string? MarkKey { get; set; }
    /// <summary>A command pane (`erikterm cli run`): what it is and since when its program runs. An older erikterm skips it, and keeps an ordinary pane.</summary>
    public HandoffRun? Run { get; set; }
    /// <summary>As a caller of command panes: the next ones start minimized (Pane.RunsMinimized).</summary>
    public bool RunsMinimized { get; set; }
    public TerminalSnapshot Terminal { get; set; } = new();
}

/// <summary>A command pane (Panes/RunPane.cs). The times are Environment.TickCount64, which goes on across the restart.</summary>
internal sealed class HandoffRun
{
    public int? Caller { get; set; }
    public string? SearchPath { get; set; }
    public bool Keep { get; set; }
    public bool Pinned { get; set; }

    private Panes.TodoView? TodoAgain() => Todo is null ? null
        : new Panes.TodoView(Panes.TodoList.Parse(Todo, out _) ?? Panes.TodoList.Empty, DateTime.Now, TodoPages, TodoReviewed) { ClosesLater = TodoClosesLater };

    /// <summary>A to-do pane: its list, as the Markdown it came from.</summary>
    public string? Todo { get; set; }
    /// <summary>What the user ticked off in it.</summary>
    public string[]? TodoReviewed { get; set; }
    /// <summary>Review pages that wait for the user.</summary>
    public List<Panes.TodoPage>? TodoPages { get; set; }
    /// <summary>The user closed it while a page waited (TodoView.ClosesLater).</summary>
    public bool TodoClosesLater { get; set; }
    /// <summary>A pill in its caller's strip.</summary>
    public bool Minimized { get; set; }
    public long StartedAt { get; set; }
    /// <summary>0 while the program runs.</summary>
    public long EndedAt { get; set; }

    public static HandoffRun? Of(Panes.Pane pane)
    {
        if (pane.Run is not { } run) return null;
        return new HandoffRun
        {
            Caller = run.Caller, SearchPath = run.SearchPath, Keep = run.Keep, Pinned = run.Pinned, Minimized = run.Pill.Parked,
            StartedAt = pane.ProgramStartedAt, EndedAt = pane.ProgramEndedAt,
            Todo = run.Todo?.Base.Source,
            TodoPages = run.Todo is { Pages: { Count: > 0 } pages } ? pages : null,
            TodoClosesLater = run.Todo is { ClosesLater: true },
            TodoReviewed = run.Todo is { Reviewed: { Count: > 0 } done } ? [.. done] : null,
        };
    }

    /// <summary>Makes the handed-over <paramref name="pane"/> the command pane it was.</summary>
    public void ApplyTo(Panes.Pane pane)
    {
        pane.Run = new Panes.RunPane { Caller = Caller, Argv = pane.LaunchArgv, SearchPath = SearchPath, Keep = Keep, Pinned = Pinned, Todo = TodoAgain(), Pill = new Panes.RunPill { Parked = Minimized } };
        (pane.ProgramStartedAt, pane.ProgramEndedAt) = (StartedAt, EndedAt);
    }
}

/// <summary>An agent-team teammate pane (Panes/Teammate.cs).</summary>
internal sealed class HandoffTeammate
{
    public int LeadId { get; set; }
    public string Name { get; set; } = "teammate";
    public string? Team { get; set; }
    public string? AgentId { get; set; }
    public string? Color { get; set; }
    public bool Parked { get; set; }
    public bool Confirmed { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(HandoffFile))]
internal sealed partial class HandoffJsonContext : JsonSerializerContext;

/// <summary>Reading and writing the handoff file.</summary>
internal static class HandoffJson
{
    public static string Serialize(HandoffFile file) => JsonSerializer.Serialize(file, HandoffJsonContext.Default.HandoffFile);

    /// <summary>The file's content, or null with the reason: malformed, another version, or another process's.</summary>
    public static HandoffFile? Deserialize(string json, int pid, out string? problem)
    {
        problem = null;
        try
        {
            var file = JsonSerializer.Deserialize(json, HandoffJsonContext.Default.HandoffFile);
            if (file is null) problem = "empty";
            else if (file.Version != HandoffFile.CurrentVersion) problem = $"version {file.Version} (this build reads {HandoffFile.CurrentVersion})";
            else if (file.Pid != pid) problem = $"written by process {file.Pid}, not this one";
            else
            {
                file.Windows ??= [];
                return file;
            }
        }
        catch (JsonException ex) { problem = ex.Message; }
        return null;
    }

    /// <summary>Every pane in the file that carries a live process.</summary>
    public static List<HandoffPane> LivePanes(HandoffFile file)
    {
        var list = new List<HandoffPane>();
        foreach (var w in file.Windows)
            foreach (var tab in w.Window?.Tabs ?? [])
                if (tab?.Layout is { } layout) Collect(layout, list);
        return list;

        static void Collect(SessionNode n, List<HandoffPane> list)
        {
            if (n.Pane?.Live is { } live) list.Add(live);
            if (n.First is { } a) Collect(a, list);
            if (n.Second is { } b) Collect(b, list);
        }
    }
}

/// <summary>Where the handoff file goes, and writing it so only the user can read it.</summary>
internal static class HandoffStore
{
    /// <summary>erikterm-PID.handoff.json in the control socket's directory (private to the user).</summary>
    public static string PathFor(string dir, int pid) => System.IO.Path.Combine(dir, $"erikterm-{pid}.handoff.json");

    /// <summary>
    /// <paramref name="path"/> (from --handoff) is where this process's predecessor writes, the only file it reads and
    /// deletes: a path given by hand on the command line is never touched.
    /// </summary>
    public static bool IsExpected(string path, string dir, int pid) =>
        path.Length > 0 && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(PathFor(dir, pid)), StringComparison.Ordinal);

    /// <summary>
    /// Writes the file readable by the user only (0600). It holds every pane's scrollback, so it is always created new:
    /// a file left at the path (another process's, a stale one) is removed first, never written through.
    /// </summary>
    public static void Write(string path, HandoffFile file)
    {
        string json = HandoffJson.Serialize(file);
        Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream);
        writer.Write(json);
    }

    /// <summary>Reads and deletes the file; null with the reason when it can't be used.</summary>
    public static HandoffFile? Take(string path, out string? problem)
    {
        try
        {
            string json = File.ReadAllText(path);
            return HandoffJson.Deserialize(json, Environment.ProcessId, out problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return null;
        }
        finally
        {
            Delete(path); // read or not: the scrollback mustn't stay on disk
        }
    }

    public static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the runtime directory goes at logout */ }
    }
}
