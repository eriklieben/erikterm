using ErikTerm.App.Panes;
using ErikTerm.App.Profiles;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// Shell profiles in a window (Profiles/ProfileCatalog.cs): "New Tab: name", "Split Right: name", "Split Down: name" and
/// "Switch Pane To: name" in the palette, NewTabWithProfile(name) / SplitHorizontalWithProfile(name) /
/// SplitVerticalWithProfile(name) / SwitchPaneProfile(name) for [keys] (no name: a picker), and the menu a right
/// click on the tab bar's + button opens.
/// </summary>
internal sealed class WindowProfiles(IFeatureWindow window, IPaneLauncher launcher, Action<List<ContextMenu.Item>, float, float> openMenu, WindowProfiles.PaneSwitching switching)
{
    /// <summary>
    /// What Switch Pane To needs from the window: <see cref="Confirm"/> runs the switch at once or after the close prompt
    /// asked (a program other than the shell runs: Windowing/CloseConfirmFlow.cs), <see cref="ApplyScheme"/> gives the
    /// pane its new profile's colors (under <see cref="Gate"/>).
    /// </summary>
    internal sealed record PaneSwitching(Action<Pane, Action> Confirm, Action<Pane> ApplyScheme, Lock Gate);

    private enum Place { Tab, Right, Down, Switch }

    private const string NewTabAction = "NewTabWithProfile", SplitRightAction = "SplitHorizontalWithProfile", SplitDownAction = "SplitVerticalWithProfile",
        SwitchAction = "SwitchPaneProfile";

    /// <summary>A default_profile that names nothing is said once per process, not in every window.</summary>
    private static int _missingDefaultReported;

    private static ProfileCatalog Catalog => ProfileCatalog.Shared;

    private List<ShellProfile> All => Catalog.All(window.Settings);

    /// <summary>NewTabWithProfile, SplitHorizontalWithProfile, SplitVerticalWithProfile: the named profile, or a picker without a name.</summary>
    public void Execute(string name, string arg)
    {
        var place = name switch { SplitRightAction => Place.Right, SplitDownAction => Place.Down, SwitchAction => Place.Switch, _ => Place.Tab };
        if (arg.Length == 0) { ShowPicker(place); return; }
        if (Catalog.Find(window.Settings, arg) is not { } profile)
        {
            window.Toast(ToastKind.Error, $"No profile named “{arg}”", Known());
            return;
        }
        Open(profile, place);
    }

    private string Known()
    {
        var names = All.Select(p => p.Name).ToList();
        return names.Count == 0 ? "No profiles found" : "Profiles: " + string.Join(", ", names);
    }

    private void Open(ShellProfile profile, Place place)
    {
        switch (place)
        {
            case Place.Right: launcher.Split(SplitAxis.Horizontal, profile: profile); break;
            case Place.Down: launcher.Split(SplitAxis.Vertical, profile: profile); break;
            case Place.Switch: SwitchPane(window.Focused, profile); break;
            default: NewTab(profile); break;
        }
    }

    /// <summary>A new tab running <paramref name="profile"/>: in its folder, else where the focused pane is.</summary>
    public void NewTab(ShellProfile profile) =>
        launcher.SpawnTabIn(profile.Cwd ?? window.Focused.StartDirectory(window.Settings.DefaultCwd), null, profile);

    /// <summary>Palette entries (hook from BuildCommands): each profile as a new tab and as a split each way.</summary>
    public void AddCommands(List<Command> list)
    {
        string? defaultName = Catalog.Default(window.Settings)?.Name;
        foreach (var profile in All)
        {
            string detail = profile.Name == defaultName ? "default · " + profile.Detail : profile.Detail;
            Add(list, "New Tab", Icons.Add, NewTabAction, profile, detail);
            Add(list, "Split Right", Icons.SplitRight, SplitRightAction, profile, detail);
            Add(list, "Split Down", Icons.SplitDown, SplitDownAction, profile, detail);
            if (!IsCurrent(window.Focused, profile)) Add(list, "Switch Pane To", Icons.Refresh, SwitchAction, profile, detail);
        }
    }

    private static bool IsCurrent(Pane pane, ShellProfile profile) => pane.Profile?.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase) == true;

    private void Add(List<Command> list, string category, int icon, string action, ShellProfile profile, string detail)
    {
        var spec = new ActionSpec(action, profile.Name);
        list.Add(new Command
        {
            Id = $"{action}:{profile.Name}", Category = category, Title = profile.Name, Icon = icon, Detail = detail, Action = spec,
            Shortcut = window.ShortcutFor(spec),
        });
    }

    private void ShowPicker(Place place)
    {
        var focused = window.Focused;
        var profiles = place == Place.Switch ? All.Where(p => !IsCurrent(focused, p)).ToList() : All;
        if (profiles.Count == 0)
        {
            window.Toast(ToastKind.Info, "No profiles found", "Add one with [[profile]] in the config");
            return;
        }
        string? defaultName = Catalog.Default(window.Settings)?.Name;
        var list = profiles.Select(p => new Command
        {
            Id = "profile:" + p.Name, Category = "Profile", Title = p.Name, Icon = Icons.Terminal,
            Detail = p.Name == defaultName ? "default · " + p.Detail : p.Detail,
            Run = () => Open(p, place),
        }).ToList();
        window.OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = place switch
            {
                Place.Right => "Split right with…", Place.Down => "Split down with…", Place.Switch => "Switch this pane to…", _ => "New tab with…",
            },
            Noun = profiles.Count == 1 ? "profile" : "profiles",
        });
    }

    /// <summary>The + button's menu (a right click): New Tab with each profile, the default one marked.</summary>
    public void OpenMenu(float x, float y)
    {
        var profiles = All;
        string? defaultName = Catalog.Default(window.Settings)?.Name;
        var items = new List<ContextMenu.Item>();
        foreach (var profile in profiles)
        {
            var p = profile;
            string label = (p.Icon is { } icon ? icon + "  " : "") + p.Name + (p.Name == defaultName ? "  (default)" : "");
            string? shortcut = window.ShortcutFor(new ActionSpec(NewTabAction, p.Name)) is { Length: > 0 } caps ? string.Join("+", caps) : null;
            items.Add(new ContextMenu.Item(label, Icons.Terminal, shortcut, () => NewTab(p)));
        }
        if (items.Count == 0) items.Add(new ContextMenu.Item("No profiles found", Icons.Info, null, null, Enabled: false));
        items.Add(ContextMenu.Item.Separator);
        items.Add(new ContextMenu.Item("New Tab with Profile…", Icons.Search, window.ShortcutText(NewTabAction), () => ShowPicker(Place.Tab)));
        openMenu(items, x, y);
    }

    // ---- Switch Pane To ------------------------------------------------------------------------------------------

    /// <summary>
    /// <paramref name="profile"/>'s program replaces the pane's, in place (Profiles/ProfileSwitch.cs): at once when only
    /// its shell runs, else after the close prompt asks. The scrollback stays, with a line saying what it switched to.
    /// </summary>
    public void SwitchPane(Pane pane, ShellProfile profile)
    {
        if (IsCurrent(pane, profile)) { window.Toast(ToastKind.Info, $"This pane already runs “{profile.Name}”"); return; }
        if (pane.Teammate is not null) { window.Toast(ToastKind.Info, "Teammates restart through Claude Code", "This pane belongs to an agent team"); return; }
        switching.Confirm(pane, () => DoSwitch(pane, profile));
    }

    private void DoSwitch(Pane pane, ShellProfile profile)
    {
        if (window.FindPane(pane.Id) is null) return; // closed while the prompt was up
        var from = pane.Profile;
        string? fromDistro = from is null ? null : ProfileSwitch.WslDistribution(from.Argv);
        // A WSL shell's folder is a Linux path, which isn't a folder Windows can check: as reported.
        string? current = fromDistro is not null && OperatingSystem.IsWindows() ? pane.ReportedDirectory : pane.StartDirectory(null);
        var (cwd, argv) = ProfileSwitch.Plan(current, fromDistro, profile, OperatingSystem.IsWindows(), Directory.Exists);
        pane.Profile = profile; // its variables and shell integration (Windowing/ExitHoldFlow.cs)
        string banner = $"\e[2m— switched to {profile.Name} —\e[0m\r\n";
        if (!launcher.RespawnPane(pane, argv, cwd ?? window.Settings.DefaultCwd, banner))
        {
            pane.Profile = from;
            return;
        }
        pane.LaunchArgv = profile.Argv; // Restart Pane runs the profile again
        pane.LaunchedAgent = null;
        pane.WorktreeLaunch = null;
        lock (switching.Gate) switching.ApplyScheme(pane);
    }

    /// <summary>Hook from opening a window: default_profile names no profile there is (said once per process).</summary>
    public void WarnMissingDefault()
    {
        if (window.Settings.DefaultProfile is not { Length: > 0 } name || Catalog.Default(window.Settings) is not null) return;
        if (Interlocked.Exchange(ref _missingDefaultReported, 1) != 0) return;
        window.Toast(ToastKind.Error, $"default_profile: no profile named “{name}”", "New tabs run default_prog or the shell. " + Known());
    }
}
