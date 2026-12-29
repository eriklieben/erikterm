using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Automations;
using ErikTerm.App.Integrations;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>The automations of the process, for the tab that shows them.</summary>
internal interface IAutomationSource
{
    List<AutomationCard> AutomationCards();
    /// <summary>The first mistake in the config file that has to do with them, or that kept it from being read; null: none.</summary>
    string? AutomationProblem { get; }
    string ConfigPath { get; }
    /// <summary>Shows the pane, in whichever window it is; false when it is gone.</summary>
    bool JumpToRun(int paneId);
}

/// <summary>
/// The Automations tab: the user's editor with the config file on the left, and on the right a pane erikterm draws
/// (<see cref="AutomationsView"/>) with every automation and the chosen one's diagram, which follows each save. Choosing
/// one puts the editor's cursor on it, in a Neovim that can be told so. There is one such tab, whichever window it is in.
/// </summary>
internal sealed partial class WindowAutomations(IFeatureWindow window, IPaneLauncher launcher, WindowLaunches launches, WindowEditor editor, BackgroundJobs jobs, IAutomationSource source)
{
    private const int RefreshMs = 500;
    private long _refreshAt;

    // ---- Opening ----------------------------------------------------------------------------------------------

    /// <summary>A new tab with automation <paramref name="name"/> chosen (null: the first).</summary>
    public void Open(string? name)
    {
        string path = source.ConfigPath;
        if (Ensure(path) is { } error) { window.Toast(ToastKind.Error, "Couldn't open the configuration file", error); return; }
        var view = new AutomationsView { Wanted = name };
        view.Update(source.AutomationCards(), source.AutomationProblem);
        string folder = Path.GetDirectoryName(path)!;
        string[] own = [Environment.ProcessPath ?? "erikterm", "cli", AutomationsView.PaneCommand];
        var argv = EditorFor(view, path);
        if (launches.SpawnToolTab(argv ?? own, folder, "Couldn't open the automations") is not { } tab) return;
        (tab.CustomTitle, tab.TransientTitle) = (AutomationsView.Title, true);
        if (argv is null)
        {
            Show(tab.Focused, view);
            if (ToolRunner.Launch([LinkOpener.SystemOpener(), path]) is { } problem) window.Toast(ToastKind.Error, "Couldn't open the configuration file", problem);
            return;
        }
        view.EditorPane = tab.Focused.Id;
        if (launcher.Split(SplitAxis.Horizontal, own, folder) is { } pane) Show(pane, view);
    }

    private void Show(Pane pane, AutomationsView view)
    {
        pane.Automations = view;
        pane.CloseOnExit = true;
        window.Redraw();
    }

    /// <summary>The editor's command line at the chosen automation; null: there is none that runs in a terminal.</summary>
    private string[]? EditorFor(AutomationsView view, string path)
    {
        int line = view.Card is { } card ? LineOf(Read(path), card.Settings.Name) : 0;
        string? preferred = editor.PreferredEditor();
        static bool Found(string name) => ToolRunner.Find(name) is not null || File.Exists(name);
        var argv = EditorCommands.EditorArgv(preferred, path, line, 1);
        if (!Found(argv[0]))
        {
            if (!OperatingSystem.IsWindows()) return ["vi", path];
            if (!Found("edit")) return null;
            return ["edit", line > 0 ? string.Create(CultureInfo.InvariantCulture, $"{path}:{line}") : path];
        }
        if (OperatingSystem.IsWindows() || Path.GetFileName(argv[0]) != "nvim") return argv;
        // Its own address, so it can be told to go to another automation without the user having set anything up.
        view.EditorServer = Path.Combine(Ipc.IpcPaths.Directory(), string.Create(CultureInfo.InvariantCulture, $"nvim-{Environment.ProcessId}-{Environment.TickCount64}.sock"));
        return [argv[0], "--listen", view.EditorServer, .. argv[1..]];
    }

    /// <summary>Makes an empty config file when there is none; why it couldn't, or null.</summary>
    internal static string? Ensure(string path)
    {
        if (File.Exists(path)) return null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); // never through a planted symlink
            file.Write("# erikterm configuration — changes apply when you save.\n"u8);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return File.Exists(path) ? null : ex.Message; }
    }

    // ---- A new one --------------------------------------------------------------------------------------------

    /// <summary>Automation: New…: adds an example to the end of the config file, switched off; its name, or null when it couldn't.</summary>
    public string? Add(string? repo)
    {
        string path = source.ConfigPath, text = Read(path);
        string name = FreeName(text);
        string? error = Ensure(path);
        try { if (error is null) File.AppendAllText(path, (text.Length == 0 || text.EndsWith('\n') ? "" : "\n") + Example(name, repo ?? "~")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
        if (error is null) return name;
        window.Toast(ToastKind.Error, "Couldn't add an automation", error);
        return null;
    }

    internal static string FreeName(string toml)
    {
        string name = "my-automation";
        int next = 2;
        while (LineOf(toml, name) > 0) name = string.Create(CultureInfo.InvariantCulture, $"my-automation-{next++}");
        return name;
    }

    /// <summary>Off until the user turns it on: an example must not start an agent.</summary>
    internal static string Example(string name, string repo) => $"""

        [[automation]]
        name = "{name}"
        enabled = false                 # true: it runs by its schedule
        schedule = "weekdays 08:30"
        repo = {TomlText(repo)}
        agent = "claude"                # or copilot, codex, a [worktree_agents.NAME]
        prompt = "Look at the open issues. Fix one that is small and clear."
        skip_above = 80                 # not while a usage limit is at 80% or more
        max_cost = 2                    # stop a run that costs $2

        """;

    private static string TomlText(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            if (c is '"' or '\\') sb.Append('\\').Append(c);
            else if (char.IsControl(c)) sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    // ---- The file ---------------------------------------------------------------------------------------------

    private static string Read(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The line of the <c>[[automation]]</c> that has this name, from 1; 0: not found.</summary>
    internal static int LineOf(string toml, string name)
    {
        int line = 0, header = 0;
        foreach (string text in toml.Split('\n'))
        {
            line++;
            if (Header().Match(text) is { Success: true } h) header = h.Groups[1].Value == "automation" ? line : 0;
            else if (header > 0 && Name().Match(text) is { Success: true } n && n.Groups[1].Value == name) return header;
        }
        return 0;
    }

    [GeneratedRegex(@"^\s*\[+\s*([^\]]*?)\s*\]", RegexOptions.None, 1000)]
    private static partial Regex Header();

    [GeneratedRegex("""^\s*name\s*=\s*["']([^"']*)["']""", RegexOptions.None, 1000)]
    private static partial Regex Name();

    // ---- While it is open -------------------------------------------------------------------------------------

    private IEnumerable<Pane> Panes() => window.Tabs.Items.SelectMany(t => t.Layout?.LeafList ?? []).Where(p => p.Automations is not null);

    /// <summary>The pane that shows the automations, in whichever tab of this window.</summary>
    public Pane? Shown => Panes().FirstOrDefault(p => !p.Exited);

    /// <summary>Hook from the window's tick.</summary>
    public void Tick(long now)
    {
        if (now < _refreshAt) return;
        _refreshAt = now + RefreshMs;
        bool changed = false;
        foreach (var view in Panes().Select(p => p.Automations!))
        {
            bool wanted = view.Wanted is not null;
            changed |= view.Update(source.AutomationCards(), source.AutomationProblem) || view.Breathes; // its time goes on
            if (wanted && view.Wanted is null) Follow(view, focus: false); // one that was just added is there now
        }
        if (changed) window.Redraw();
    }

    /// <summary>Chooses <paramref name="name"/> in the tab that is there already.</summary>
    public void Choose(AutomationsView view, string? name)
    {
        view.Wanted = name;
        view.Update(source.AutomationCards(), source.AutomationProblem);
        if (view.Wanted is null) Follow(view, focus: false);
        window.Redraw();
    }

    /// <summary>Hook from OnKeyDown, plain keys on the focused pane.</summary>
    public bool KeyDown(Pane pane, uint key, ushort mod)
    {
        if (pane.Automations is not { } view || (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) != 0) return false;
        switch (key)
        {
            case Sdl.K_UP or 'k': Move(view, view.Selected - 1); break;
            case Sdl.K_DOWN or 'j': Move(view, view.Selected + 1); break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Act(view); break;
            case Sdl.K_ESCAPE: launcher.ClosePane(pane); break;
            default: return false;
        }
        return true;
    }

    private void Move(AutomationsView view, int to)
    {
        if (!view.Select(to)) return;
        Follow(view, focus: false);
        window.Redraw();
    }

    /// <summary>To the run that goes on, else to the automation in the editor.</summary>
    private void Act(AutomationsView view)
    {
        if (view.Card?.Run?.PaneId is not { } id || !source.JumpToRun(id)) Follow(view, focus: true);
    }

    /// <summary>A click in the pane under the pointer: a row chooses it, the step that runs goes to its tab.</summary>
    public bool MouseDown(Pane? pane, float x, float y)
    {
        if (pane?.Automations is not { } view) return false;
        window.Focus(pane);
        int row = view.Rows.FindIndex(r => r.Rect.Contains(x, y));
        if (row >= 0) Move(view, view.Rows[row].Card);
        else if (view.RunAt.Contains(x, y)) Act(view);
        return true;
    }

    /// <summary>Whether a click there does something, for the pointer.</summary>
    public static bool Clickable(Pane? pane, float x, float y) =>
        pane?.Automations is { } view && (view.Rows.Exists(r => r.Rect.Contains(x, y)) || (view.Card?.Run?.PaneId is not null && view.RunAt.Contains(x, y)));

    public bool Wheel(Pane pane, float notches)
    {
        if (pane.Automations is not { } view) return false;
        if (view.ScrollBy(-notches * 3 * window.CellHeight)) window.Redraw();
        return true;
    }

    // ---- The editor -------------------------------------------------------------------------------------------

    /// <summary>
    /// Puts the editor's cursor on the chosen automation: a Neovim is told so, another editor only gets the focus.
    /// With <paramref name="focus"/> the editor gets the focus, and opens again when it was closed.
    /// </summary>
    private void Follow(AutomationsView view, bool focus)
    {
        if (view.Card is not { } card) return;
        string path = source.ConfigPath;
        var open = view.EditorPane is { } id && window.FindPane(id) is { Exited: false } own ? own : null;
        if (open is not null && view.EditorServer is { } server && ToolRunner.Find("nvim") is { } nvim && LineOf(Read(path), card.Settings.Name) is > 0 and var line
            && EditorCommands.RemoteSendArgv(nvim, server, path, line, 1) is { } argv)
            jobs.Run(() => ToolRunner.Run(argv, null, 3000) is { Ok: true } ? "ok" : "failed", _ => { /* it is busy, or was closed: the diagram is right anyway */ }, wakeLoop: true);
        if (!focus) return;
        if (open is not null) window.Focus(open);
        else Reopen(view, path);
    }

    /// <summary>The editor next to it again: it was closed, or erikterm was updated since.</summary>
    private void Reopen(AutomationsView view, string path)
    {
        if (window.Layout.LeafList.Find(p => p.Automations is null && !p.Exited && !p.LayoutHidden) is { } other && view.EditorPane is null)
        {
            window.Focus(other);
            return;
        }
        if (EditorFor(view, path) is not { } argv)
        {
            if (ToolRunner.Launch([LinkOpener.SystemOpener(), path]) is { } error) window.Toast(ToastKind.Error, "Couldn't open the configuration file", error);
            return;
        }
        if (launcher.Split(SplitAxis.Horizontal, argv, Path.GetDirectoryName(path)) is not { } opened) return;
        opened.CloseOnExit = true;
        view.EditorPane = opened.Id;
    }
}
