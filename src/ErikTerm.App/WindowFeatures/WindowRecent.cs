using ErikTerm.App.Integrations;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Session;
using ErikTerm.App.Ui;
using ErikTerm.Pty;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>What <see cref="WindowRecent"/> needs beyond the feature window: the process's history (App.Recent.cs).</summary>
internal interface IRecentWindow : IFeatureWindow
{
    /// <summary>The history, or null with remember_commands off.</summary>
    RecentHistory? Recent { get; }
    /// <summary>Deletes the saved history; false when the file couldn't be deleted.</summary>
    bool ForgetRecent();
}

/// <summary>
/// Recent commands and directories in the palette (remember_commands): "Run again › cmd" types it into the focused pane
/// through the paste path (sanitized, bracketed) without pressing Enter — Shift+Enter runs it too, when the palette
/// showed all of it; "Go to › dir" sends a
/// <c>cd</c> quoted for the pane's shell and presses Enter, or opens a new tab there with Alt+Enter (also when something
/// else than a shell is running in the pane). What is remembered and how: Session/RecentHistory.cs. The walk over every
/// pane that feeds it also finds the long commands that finished out of sight (<see cref="CollectFinishedCommands"/>).
/// <para>
/// Only what the pane's own shell reported is remembered: a command line that came with the shell's key (Core's
/// ShellKey), and a directory that came with it or is where the pane really is (Pane.BelievedDirectory). Anything
/// printed in a pane can send the same sequences, and what is remembered here is offered to run again later.
/// </para>
/// </summary>
internal sealed class WindowRecent(IRecentWindow window, IPaneLauncher launcher, IPaneInput input, Lock gate)
{
    private const int InlineRecentCommands = 30, InlineRecentDirectories = 20;

    private readonly List<(string Text, bool Private, Pane Pane)> _recentCommands = [];
    private readonly List<Pane> _recentDirectories = [];

    /// <summary>
    /// Hook from WindowNotifications: every pane's commands that finished since the last look, long ones into
    /// <paramref name="into"/>; on the way, the directories and commands for the history.
    /// </summary>
    public void CollectFinishedCommands(List<FinishedCommandNotice> into, long now)
    {
        double threshold = window.Settings.NotifyCommandDuration;
        window.SyncActiveTab();
        var tabs = window.Tabs;
        lock (gate)
        {
            for (int t = 0; t < tabs.Count; t++)
            {
                var tab = tabs.Items[t];
                if (tab.Layout is null) continue;
                foreach (var pane in tab.Layout.LeafList)
                {
                    CollectRecentDirectory(pane);
                    long finished = pane.Term.CommandsFinished;
                    if (finished == pane.SeenCommandsFinished) continue;
                    CollectRecentCommands(pane, pane.SeenCommandsFinished, finished);
                    pane.SeenCommandsFinished = finished;
                    var command = pane.Term.LastFinishedCommand;
                    if (!CommandNotice.ShouldNotify(command.DurationMs, threshold)) continue;
                    into.Add(new FinishedCommandNotice(t, pane.Id, command, pane.Term.CommandText(command)));
                }
            }
        }
        FlushRecent(now);
    }

    /// <summary>With the terminal locked: what this pane has reported since the last look.</summary>
    private void CollectRecentDirectory(Pane pane)
    {
        string? uri = pane.Term.WorkingDirectoryUri;
        if (ReferenceEquals(uri, pane.SeenCwdUri)) return;
        pane.SeenCwdUri = uri;
        if (uri is not null && window.Recent is not null) _recentDirectories.Add(pane);
    }

    /// <summary>With the terminal locked: the commands that finished since the last look, oldest first.</summary>
    private void CollectRecentCommands(Pane pane, long seen, long finished)
    {
        if (window.Recent is null) return;
        for (long i = seen; i < finished; i++)
            if (pane.Term.TryGetFinishedCommand(i, out var command) && RememberedText(command) is { } text)
                _recentCommands.Add((text, command.Private || command.MultiLine, pane));
    }

    /// <summary>
    /// The text Recent Commands keeps for a finished command: the line its mark carried with the shell's key, or null.
    /// Never the text read off the screen: a command without the key may be something a program printed.
    /// </summary>
    internal static string? RememberedText(in Core.FinishedCommand command) => command.CommandLine;

    /// <summary>Outside the lock: into the history.</summary>
    private void FlushRecent(long now)
    {
        if (_recentCommands.Count == 0 && _recentDirectories.Count == 0) return;
        if (window.Recent is { } recent)
        {
            long unix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // The directory lookups (Pane.BelievedDirectory may read /proc) are made here, outside the terminals' lock.
            foreach (var (text, isPrivate, pane) in _recentCommands)
                recent.AddCommand(text, pane.BelievedDirectory, unix, isPrivate, now);
            foreach (var pane in _recentDirectories)
                if (pane.BelievedDirectory is { } path) recent.AddDirectory(path, unix, now);
        }
        _recentCommands.Clear();
        _recentDirectories.Clear();
    }

    /// <summary>A path for display: ~ for the home directory, shortened in the middle when long.</summary>
    public static string ShortPath(string path) =>
        FileRefResolver.ShortDisplay(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static readonly (string[] Keys, string Label)[] RecentCommandHints = [(["↵"], "type it"), (["⇧", "↵"], "run it")];
    private static readonly (string[] Keys, string Label)[] RecentDirectoryHints = [(["↵"], "cd"), (["alt", "↵"], "new tab")];

    private Command RecentCommandEntry(RecentEntry e) => new()
    {
        // White space collapsed: padding can't push the end of the line out of the row.
        Id = "recent-command:" + e.Text, Category = "Run again", Title = Core.CommandLineText.Collapse(e.Text), Icon = Icons.Rerun,
        TitleIsPayload = true,
        Detail = e.Cwd is { } cwd ? ShortPath(cwd) : null,
        RunWith = mods => RunAgain(e.Text, mods),
    };

    private Command RecentDirectoryEntry(RecentEntry e) => new()
    {
        Id = "recent-directory:" + e.Text, Category = "Go to", Title = ShortPath(e.Text), Icon = Icons.Folder,
        RunWith = mods => GoToDirectory(e.Text, newTab: (mods & RunModifiers.Alt) != 0),
    };

    /// <summary>Palette entries (hook from BuildCommands): the latest few inline, and a picker for each whole list.</summary>
    public void AddCommands(List<Command> list)
    {
        if (window.Recent is not { } recent) return;
        if (recent.Commands.Count > 0)
            list.Add(new Command { Id = "recent-commands", Category = "Terminal", Title = "Recent Commands…", Icon = Icons.History, Run = OpenRecentCommands });
        if (recent.Directories.Count > 0)
            list.Add(new Command { Id = "recent-directories", Category = "Terminal", Title = "Recent Directories…", Icon = Icons.History, Run = OpenRecentDirectories });
        for (int i = 0; i < recent.Commands.Count && i < InlineRecentCommands; i++) list.Add(RecentCommandEntry(recent.Commands[i]));
        for (int i = 0; i < recent.Directories.Count && i < InlineRecentDirectories; i++) list.Add(RecentDirectoryEntry(recent.Directories[i]));
        if (recent.Commands.Count + recent.Directories.Count > 0)
            list.Add(new Command
            {
                Id = "recent-clear", Category = "Terminal", Title = "Clear Recent Commands and Directories", Icon = Icons.Clear,
                Run = () =>
                {
                    if (window.ForgetRecent()) window.Toast(ToastKind.Success, "Recent commands and directories cleared");
                    else window.Toast(ToastKind.Error, "Couldn't delete the saved history", "It is still on disk and will come back next time");
                },
            });
    }

    private void OpenRecentCommands()
    {
        if (window.Recent is not { } recent) return;
        var list = new List<Command>(recent.Commands.Count);
        for (int i = 0; i < recent.Commands.Count; i++) list.Add(RecentCommandEntry(recent.Commands[i]));
        window.OpenPalette(list, new CommandPalette.Options { Placeholder = "Search recent commands…", Noun = "commands", Hints = RecentCommandHints });
    }

    private void OpenRecentDirectories()
    {
        if (window.Recent is not { } recent) return;
        var list = new List<Command>(recent.Directories.Count);
        for (int i = 0; i < recent.Directories.Count; i++) list.Add(RecentDirectoryEntry(recent.Directories[i]));
        window.OpenPalette(list, new CommandPalette.Options { Placeholder = "Search recent directories…", Noun = "directories", Hints = RecentDirectoryHints });
    }

    /// <summary>
    /// Types a command line into the focused pane as a paste; with Shift it presses Enter after it, unless the palette
    /// had cut the line (RunModifiers.Cut): what wasn't shown in full is only typed, to be read at the prompt first.
    /// </summary>
    private void RunAgain(string text, RunModifiers mods)
    {
        input.PasteText(window.Focused, text, broadcast: true);
        if (!ShouldRun(mods))
        {
            if ((mods & RunModifiers.Shift) != 0)
                window.Toast(ToastKind.Info, "Typed, not run", "The command was too long to show in full: check it, then press Enter");
            return;
        }
        PressEnter();
    }

    /// <summary>Shift runs the line, when all of it was on screen.</summary>
    internal static bool ShouldRun(RunModifiers mods) => (mods & (RunModifiers.Shift | RunModifiers.Cut)) == RunModifiers.Shift;

    /// <summary>Enter in the focused pane (and, with broadcast input, in the others).</summary>
    public void PressEnter()
    {
        input.SendInput(window.Focused, "\r");
        input.BroadcastText("\r");
    }

    private void GoToDirectory(string directory, bool newTab)
    {
        if (!Directory.Exists(directory)) { window.Toast(ToastKind.Error, "That directory is gone", ShortPath(directory)); return; }
        var pane = window.Focused;
        if (newTab || !AtShellPrompt(pane)) { launcher.SpawnTabIn(directory); return; }
        string? shell = pane.Pty.ForegroundProcessName ?? (pane.LaunchArgv.Length > 0 ? pane.LaunchArgv[0] : null);
        if (ShellCd.Command(directory, ShellCd.Detect(shell)) is not { } line)
        {
            window.Toast(ToastKind.Error, "Can't type that path into a shell", ShortPath(directory));
            return;
        }
        input.PasteText(pane, line, broadcast: true);
        PressEnter();
    }

    /// <summary>Whether what's in the foreground is a shell waiting at its prompt, as far as can be told.</summary>
    private bool AtShellPrompt(Pane pane)
    {
        bool running, alt;
        lock (gate) (running, alt) = (pane.Term.CommandRunning, pane.Term.IsAlternateScreen);
        if (running || alt) return false;
        if (pane.Pty.ForegroundProcessName is { } name) return ShellCd.IsShell(name);
        int group = pane.Pty.ForegroundProcessGroup();
        return group <= 0 || group == pane.Pty.ProcessId; // not known here (Windows): assume the pane's own program
    }
}
