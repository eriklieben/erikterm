using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Session;
using ErikTerm.App.Ui;
using ErikTerm.App.Worktrees;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Pty;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// Project layouts: Save Tab as Layout…, Open Layout… and Delete Layout… in the palette, and the tab that
/// <c>erikterm --layout NAME</c> opens. A layout is a file in <c>layouts/</c> next to erikterm.toml
/// (Session/ProjectLayouts.cs); its tab is built like a restored session's (<see cref="SessionLayout.Spawn{T}"/>), and a
/// pane's command runs as its own process with the shell after it, like a worktree launch's agent.
/// </summary>
internal sealed class WindowLayouts(IFeatureWindow window, IPaneLauncher launcher, Func<string> configPath, Action<string> editFile, Lock gate)
{
    private const string LayoutCategory = "Layout";

    private static readonly (string[] Keys, string Label)[] PickHints = [(["↵"], "open")];

    private string Directory => LayoutStore.DirectoryFor(configPath());

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>SaveLayout, OpenLayout (optionally a name: opens it at once) and DeleteLayout.</summary>
    public void Execute(string name, string arg)
    {
        switch (name)
        {
            case "SaveLayout": BeginSave(); break;
            case "OpenLayout" when arg.Length > 0: Open(arg, OpenedFrom()); break;
            case "OpenLayout": ShowPicker(delete: false); break;
            case "DeleteLayout": ShowPicker(delete: true); break;
        }
    }

    /// <summary>Palette entries (hook from BuildCommands).</summary>
    public void AddCommands(List<Command> list)
    {
        Add(list, "SaveLayout", "Save Tab as Layout…", Icons.Layout);
        Add(list, "OpenLayout", "Open Layout…", Icons.Layout);
        Add(list, "DeleteLayout", "Delete Layout…", Icons.Clear);
    }

    private void Add(List<Command> list, string action, string title, int icon)
    {
        if (!ActionSpec.TryParse(action, out var spec, out _)) return;
        list.Add(new Command { Id = action, Category = LayoutCategory, Title = title, Icon = icon, Action = spec, Shortcut = window.ShortcutFor(spec) });
    }

    /// <summary>Where relative folders of a layout opened here start from: the focused pane's folder.</summary>
    private string? OpenedFrom() => window.Focused.StartDirectory(window.Settings.DefaultCwd);

    // ---- Saving ---------------------------------------------------------------------------------------------

    private sealed record Captured(SessionNode Tree, Dictionary<SessionPane, LayoutCommand> Commands, string? Project, string? Title, string? Color, int Panes);

    /// <summary>Captures the tab now (what runs at this moment), then asks for the name.</summary>
    private void BeginSave()
    {
        window.SyncActiveTab();
        if (window.Tabs.Active is not { Layout: { } tree } tab) return;
        var commands = new Dictionary<SessionPane, LayoutCommand>(ReferenceEqualityComparer.Instance);
        var captured = SessionLayout.Capture(tree, p => CapturePane(p, commands), p => p.Teammate is not null || p.Run is { Pinned: false });
        var folders = SessionLayout.Leaves(captured).Select(p => p.Cwd).ToList();
        string? project = LayoutFolders.ProjectRoot(folders, WorktreePorts.WorktreeRoot);
        var state = new Captured(captured, commands, project, tab.CustomTitle, tab.Color, folders.Count);
        string? folder = project ?? folders.FirstOrDefault(f => f is not null) ?? OpenedFrom();
        string suggestion = LayoutStore.SuggestName(folder is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));
        window.OpenPalette([], new CommandPalette.Options
        {
            Placeholder = "Layout name…",
            Initial = suggestion,
            Prompt = (text, _) => ChooseName(text.Trim(), state),
            PromptHint = SaveHint(state.Panes, ProjectLayouts.DescribeCommands(commands.Values)),
        });
    }

    /// <summary>The line under the name field: what Enter saves, with the commands the layout will start when it opens.</summary>
    internal static string SaveHint(int panes, string commands) => commands.Length > 0
        ? $"Enter saves {Plural(panes, "pane")}, running: {commands}"
        : $"Enter saves {Plural(panes, "pane")} to {LayoutStore.FolderName}/<name>{LayoutStore.Extension}";

    /// <summary>The saved layout's toast: the panes, the commands it starts and the file.</summary>
    internal static string SavedDetail(int panes, string commands, string path) =>
        $"{Plural(panes, "pane")}{(commands.Length > 0 ? " · runs " + commands : "")} · {path}";

    private SessionPane CapturePane(Pane pane, Dictionary<SessionPane, LayoutCommand> commands)
    {
        var saved = new SessionPane { Cwd = pane.SessionDirectory, Profile = pane.Profile?.Name };
        if (pane.Container is not null || pane.Exited) return saved; // a container's shell isn't something a layout starts
        string? foreground = pane.Pty.ForegroundProcessName;
        if (foreground is null || RestorePrograms.IsShell(foreground) || Windowing.WindowSession.IsProfileProgram(pane, foreground)) return saved;
        var argv = pane.Pty.ForegroundArguments();
        string? typed;
        lock (gate) typed = pane.Term.RunningCommandLine; // only what the pane's own shell reported (with its key)
        var agent = pane.Agent.Definition ?? AgentCatalog.Identify(foreground, argv);
        if (ProjectLayouts.CaptureCommand(foreground, argv, agent, typed) is { } command) commands[saved] = command;
        return saved;
    }

    private void ChooseName(string name, Captured state)
    {
        if (!LayoutStore.IsValidName(name))
        {
            window.Toast(ToastKind.Error, "Not a layout name", $"'{name}': letters, digits, spaces, - _ and . (up to {LayoutStore.MaxNameLength})");
            return;
        }
        if (LayoutStore.Find(Directory, name) is { } existing)
        {
            string shown = Path.GetFileNameWithoutExtension(existing);
            window.OpenPalette(
            [
                new Command { Id = "layout-replace", Category = LayoutCategory, Title = $"Replace “{shown}”", Icon = Icons.Check, Detail = SessionKeeper.ShortPath(existing), Run = () => ChooseFolders(shown, state) },
                new Command { Id = "layout-keep", Category = LayoutCategory, Title = "Cancel", Icon = Icons.Close, Run = () => { } },
            ], new CommandPalette.Options { Placeholder = $"A layout named “{shown}” exists…", Noun = "choices" });
            return;
        }
        ChooseFolders(name, state);
    }

    /// <summary>All panes in one repository: relative folders (any clone) or the folders as they are.</summary>
    private void ChooseFolders(string name, Captured state)
    {
        if (state.Project is not { } project) { Save(name, state, relative: false); return; }
        string shown = LayoutFolders.Shorten(project, Home);
        window.OpenPalette(
        [
            new Command
            {
                Id = "layout-relative", Category = "Folders", Title = "Relative to the project", Icon = Icons.Check,
                Detail = $"opens in the repository you open it from (else {shown})", Run = () => Save(name, state, relative: true),
            },
            new Command
            {
                Id = "layout-absolute", Category = "Folders", Title = "These folders", Icon = Icons.Terminal,
                Detail = $"always opens in {shown}", Run = () => Save(name, state, relative: false),
            },
        ], new CommandPalette.Options { Placeholder = "Save the folders…", Noun = "choices" });
    }

    private void Save(string name, Captured state, bool relative)
    {
        var layout = ProjectLayouts.FromTab(name, state.Tree, state.Commands, relative ? state.Project : null, state.Title ?? name, state.Color, Home);
        try
        {
            string path = LayoutStore.Save(Directory, layout);
            string detail = SavedDetail(state.Panes, ProjectLayouts.DescribeCommands(layout.Commands.Values), SessionKeeper.ShortPath(path));
            window.ToastWithAction(ToastKind.Success, $"Saved layout “{name}”", detail, "Edit", () => editFile(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            window.Toast(ToastKind.Error, $"Couldn't save layout “{name}”", ex.Message);
        }
    }

    // ---- Opening and deleting ---------------------------------------------------------------------------------

    private void ShowPicker(bool delete)
    {
        string dir = Directory;
        var names = LayoutStore.Names(dir);
        if (names.Count == 0)
        {
            window.Toast(ToastKind.Info, "No layouts yet", $"Save Tab as Layout… saves one to {SessionKeeper.ShortPath(dir)}");
            return;
        }
        string? from = OpenedFrom();
        var list = new List<Command>();
        foreach (string name in names)
        {
            var load = LayoutStore.Load(dir, name);
            string n = name;
            list.Add(new Command
            {
                Id = "layout:" + name, Category = delete ? "Delete layout" : LayoutCategory, Title = name, Icon = delete ? Icons.Clear : Icons.Layout,
                Detail = Describe(load),
                Run = delete ? () => ConfirmDelete(n) : () => Open(n, from),
            });
        }
        window.OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = delete ? "Delete which layout…" : "Open layout…", Noun = names.Count == 1 ? "layout" : "layouts",
            Hints = delete ? [(["↵"], "delete")] : PickHints,
        });
    }

    private static string Describe(LayoutLoad load)
    {
        if (load.Layout is not { } layout) return "can't be opened: " + (load.Problems.Count > 0 ? load.Problems[0] : "unknown problem");
        string where = layout.Relative ? "relative to the project" : layout.Root ?? FirstFolder(layout) ?? "";
        return $"{Plural(layout.PaneCount, "pane")}{(where.Length > 0 ? " · " + where : "")}";
    }

    private static string? FirstFolder(ProjectLayout layout) => SessionLayout.Leaves(layout.Tree).Select(p => p.Cwd).FirstOrDefault(c => c is { Length: > 0 });

    private void ConfirmDelete(string name)
    {
        window.OpenPalette(
        [
            new Command { Id = "layout-delete", Category = LayoutCategory, Title = $"Delete “{name}”", Icon = Icons.Clear, Detail = "removes its file", Run = () => Delete(name) },
            new Command { Id = "layout-keep", Category = LayoutCategory, Title = "Cancel", Icon = Icons.Close, Run = () => { } },
        ], new CommandPalette.Options { Placeholder = $"Delete layout “{name}”?", Noun = "choices" });
    }

    private void Delete(string name)
    {
        try
        {
            if (LayoutStore.Delete(Directory, name)) window.Toast(ToastKind.Info, $"Deleted layout “{name}”");
            else window.Toast(ToastKind.Error, $"No layout named “{name}”");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            window.Toast(ToastKind.Error, $"Couldn't delete layout “{name}”", ex.Message);
        }
    }

    /// <summary>
    /// Loads and plans a layout (<c>erikterm --layout</c> before any window, the palette, a forwarded launch). Error:
    /// why it can't open (the file's problems, one per line).
    /// </summary>
    public static LayoutPlan? Plan(string configPath, Settings settings, string name, string? openedFrom, out string? error)
    {
        var load = LayoutStore.Load(LayoutStore.DirectoryFor(configPath), name);
        if (load.Layout is not { } layout)
        {
            error = $"{SessionKeeper.ShortPath(load.Path)}: " + string.Join("\n  ", load.Problems);
            return null;
        }
        error = null;
        bool windows = OperatingSystem.IsWindows();
        return ProjectLayouts.Plan(layout, openedFrom, WorktreePorts.WorktreeRoot, p => ProgramFound(p, windows), Home, windows,
            name => Profiles.ProfileCatalog.Shared.Find(settings, name) is not null);
    }

    // Windows: only an .exe can be the pane's process (a command line goes through cmd /c, which finds .cmd shims too).
    private static bool ProgramFound(string program, bool windows) =>
        ToolRunner.Search(program, Environment.GetEnvironmentVariable("PATH")) is { } path && (!windows || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>Opens a layout in a new tab of this window. Returns the tab's focused pane, or null (and a toast) when it couldn't.</summary>
    public Pane? Open(string name, string? openedFrom)
    {
        if (Plan(configPath(), window.Settings, name, openedFrom, out string? error) is not { } plan)
        {
            window.Toast(ToastKind.Error, $"Couldn't open layout “{name}”", error);
            return null;
        }
        return OpenTab(plan);
    }

    /// <summary>A new tab with the planned panes, switched to; null (and a toast) when its panes couldn't start.</summary>
    public Pane? OpenTab(LayoutPlan plan)
    {
        window.SyncActiveTab();
        var tabs = window.Tabs;
        var from = tabs.Active;
        var tab = NewTab(plan);
        tabs.Add(tab); // before sizing the panes: the tab bar may appear and take room
        if (!Fill(tab, plan))
        {
            tabs.Remove(tab);
            if (from is not null) tabs.Activate(from);
            return null;
        }
        if (from is not null) launcher.SwitchTo(from, tab, +1);
        ReportWarnings(plan);
        return tab.Focused;
    }

    public static Tab NewTab(LayoutPlan plan) => new()
    {
        CustomTitle = plan.Title is { Length: > 0 } title ? title : null,
        Color = TabColors.TryNormalize(plan.Color, out var color) ? color : null,
    };

    /// <summary>Spawns the plan's panes into <paramref name="tab"/> (already in the tab list); false (and a toast) when they couldn't start.</summary>
    public bool Fill(Tab tab, LayoutPlan plan)
    {
        var spawned = new List<Pane>();
        try
        {
            tab.Layout = SessionLayout.Spawn(plan.Root, window.ContentBounds(), window.Gap, (i, _, rect) => SpawnPane(plan.Panes[i], rect), spawned);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            foreach (var p in spawned) p.Dispose();
            window.Toast(ToastKind.Error, $"Couldn't open layout “{plan.Name}”", ex.Message);
            return false;
        }
        tab.Focused = tab.Layout.LeafList[0];
        foreach (var p in tab.Layout.LeafList) if (p != tab.Focused) p.Focus.Snap(0);
        return true;
    }

    public void ReportWarnings(LayoutPlan plan)
    {
        if (plan.Warnings.Count > 0) window.Toast(ToastKind.Info, $"Opened layout “{plan.Name}”", string.Join(" · ", plan.Warnings));
    }

    /// <summary>
    /// A pane of the layout: its command as the pane's own process, then the shell when it exits (the worktree launch
    /// sequence: nothing typed into a shell), or just the shell. A command that can't start leaves a shell.
    /// </summary>
    private Pane SpawnPane(LayoutPanePlan p, RectI rect)
    {
        var profile = p.Profile is { } name ? Profiles.ProfileCatalog.Shared.Find(window.Settings, name) : null;
        string[] shell = profile?.Argv ?? launcher.DefaultShell();
        if (p.Argv is { } argv)
        {
            try
            {
                Action<Terminal>? echo = p.Display is { } display ? t => t.Feed(System.Text.Encoding.UTF8.GetBytes($"\e[2m$ {display}\e[0m\r\n")) : null;
                var pane = launcher.SpawnPane(argv, p.Cwd, rect, echo);
                pane.LaunchArgv = shell; // Restart Pane: a shell here, not the command again
                pane.LaunchCwd = p.Cwd;
                pane.LaunchedAgent = argv; // one launch: the session doesn't record it as a program to re-run
                pane.WorktreeLaunch = new WorktreeLaunchPlan(null, argv, shell, place: "this folder", program: "command");
                return pane;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                Console.Error.WriteLine($"erikterm: layout: {p.Display} couldn't start: {ex.Message}");
            }
        }
        try
        {
            return launcher.SpawnPane(null, p.Cwd, rect, profile: profile);
        }
        catch (Exception ex) when (p.Cwd is not null && ex is IOException or InvalidOperationException)
        {
            return launcher.SpawnPane(null, null, rect, profile: profile);
        }
    }

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
