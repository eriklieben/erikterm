using ErikTerm.App.Chrome;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Profiles;
using ErikTerm.App.Session;
using ErikTerm.App.Ui;
using ErikTerm.App.Upgrade;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Core;
using ErikTerm.Pty;
using ErikTerm.Ui;

namespace ErikTerm.App.Windowing;

/// <summary>
/// Session restore, the window's half: rebuilding one saved window (tabs, splits, directories, size / position / full
/// screen, font zoom) and capturing it. Loading, saving and the debounce are App.Session.cs.
/// </summary>
#pragma warning disable S6640 // Native interop: SDL returns the window position through pointers.
internal sealed unsafe class WindowSession(IWindowHost window, Lock gate, TabList<Tab> tabs, FloatingChrome chrome, BackgroundTabs background)
#pragma warning restore S6640
{
    private SessionWindow? _restoreWindow;
    private bool _handoff; // the saved window is a handoff: its panes are running (Upgrade/)
    private long _sessionCheckAt;
    private (int W, int H) _windowedSize;

    /// <summary>The user exited the last shell (App forgets the session if this was the last window).</summary>
    public bool ClosedLastPane { get; set; }

    // ---- Startup hooks (called from Open) ------------------------------------------------------

    /// <summary>
    /// Hook at the start of Open: the saved window to rebuild, applying its font zoom before the fonts load.
    /// <paramref name="handoff"/>: it comes from the erikterm this process replaced, with its panes still running.
    /// </summary>
    public void PrepareRestore(SessionWindow? saved, bool handoff = false)
    {
        if (saved?.Tabs is not { Count: > 0 }) return;
        _restoreWindow = saved;
        _handoff = handoff;
        if (double.IsFinite(saved.FontZoom) && saved.FontZoom > 0) window.FontZoom = (float)Math.Clamp(saved.FontZoom, 0.4, 4);
    }

    /// <summary>Hook after the initial window size is set: the saved size, position and full-screen state.</summary>
    public void ApplySessionWindow()
    {
        nint sdlWindow = window.SdlWindow;
        if (_restoreWindow is { } w && w.Width >= 100 && w.Height >= 60)
            Sdl.SetWindowSize(sdlWindow, Math.Min(w.Width, 16384), Math.Min(w.Height, 16384));
        if (_restoreWindow is { X: int x, Y: int y }) Sdl.SetWindowPosition(sdlWindow, x, y); // ignored where the compositor places windows
        _windowedSize = WindowPoints();
        if (_restoreWindow is { Fullscreen: true }) Sdl.SetWindowFullscreen(sdlWindow, true);
    }

    private List<(Tab Tab, SessionTab Saved)> AddRestoredTabs(List<SessionTab> saved)
    {
        var added = new List<(Tab Tab, SessionTab Saved)>();
        foreach (var s in saved)
        {
            var tab = _handoff && s.Id is int id and > 0 ? new Tab(id) : new Tab();
            tab.CustomTitle = s.Title is { Length: > 0 } title ? title : null;
            tab.Color = Config.TabColors.TryNormalize(s.Color, out var color) ? color : null; // a hand-edited file may hold anything
            tabs.Add(tab);
            added.Add((tab, s));
        }
        return added;
    }

    private void RestoreTabPanes(Tab tab, SessionTab s, RectI bounds, List<Pane> spawned)
    {
        // A handoff keeps every running pane: the limit is for files that would spawn shells.
        var root = SessionLayout.Sanitize(s.Layout, _handoff ? HandoffMaxPanes : SessionLayout.MaxPanesPerTab);
        tab.Layout = SessionLayout.Spawn(root, bounds, window.Gap, (_, saved, rect) => SpawnSavedPane(saved, rect, Replay(saved.Scrollback)), spawned);
        var panes = tab.Layout.LeafList;
        tab.Focused = panes[Math.Clamp(s.Focused, 0, panes.Count - 1)];
        tab.Zoomed = s.Zoomed is int z && z >= 0 && z < panes.Count && panes.Count > 1 ? panes[z] : null;
        foreach (var p in panes) if (p != tab.Focused) p.Focus.Snap(0);
    }

    /// <summary>Hook instead of spawning the first pane: rebuilds the saved tabs. False when there is nothing to restore.</summary>
    public bool RestoreSession()
    {
        var saved = _restoreWindow;
        _restoreWindow = null;
        if (saved?.Tabs is null) return false;
        var savedTabs = saved.Tabs.Where(t => t is not null).Take(_handoff ? HandoffMaxPanes : SessionLayout.MaxTabs).ToList();
        if (savedTabs.Count == 0) return false;

        // Tabs first: the tab bar's height depends on how many there are, and panes are spawned at their final size.
        var restored = AddRestoredTabs(savedTabs);
        tabs.Activate(Math.Clamp(saved.ActiveTab, 0, restored.Count - 1));
        tabs.ResetRecency(); // Add made an order nobody chose (Ctrl+Tab)

        var bounds = window.ContentBounds();
        var spawned = new List<Pane>();
        try
        {
            foreach (var (tab, s) in restored) RestoreTabPanes(tab, s, bounds, spawned);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"erikterm: couldn't restore the session: {ex.Message}");
            foreach (var p in spawned) p.Dispose();
            while (tabs.Count > 0) tabs.Remove(tabs.Items[0]);
            return false;
        }

        window.LoadTab(tabs.Active!);
        if (!_handoff) window.Toast(ToastKind.Info, $"Restored {Plural(restored.Count, "tab")}, {Plural(spawned.Count, "pane")}");
        return true;
    }

    /// <summary>More panes than a handoff could hold: Sanitize's limit for a window whose panes are all running.</summary>
    private const int HandoffMaxPanes = 4096;

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    /// <summary>
    /// A pane from its saved form: its profile, folder, container or restore_programs program, with
    /// <paramref name="replay"/> printing its old text first. Session restore and Reopen Closed Pane both come here.
    /// </summary>
    public Pane SpawnSavedPane(SessionPane saved, RectI rect, Action<Terminal>? replay)
    {
        var settings = window.Settings;
        var profile = saved.Profile is { Length: > 0 } name ? ProfileCatalog.Shared.Find(settings, name) : null; // gone from the config: the default
        if (saved.Live is { } live && window.AdoptPane(live, rect) is { } adopted) // the running pane itself (Upgrade/)
            return Adopted(adopted, saved, profile);
        string? cwd = saved.Cwd is { Length: > 0 } c && Directory.Exists(c) ? c : settings.DefaultCwd;
        // A restored program is the pane's process (its saved argv, then the shell), never typed in (Session/RestoreLaunch.cs).
        string[] shell = profile?.Argv ?? ProfileCatalog.Shared.DefaultShell(settings);
        // A shell in a container opens there again (WindowFeatures/WindowContainers.cs); else a restored program, else the shell.
        string[]? command = window.RestoreContainerCommand(saved.Container) ?? RestoreLaunch.CommandFor(saved.Program, settings.RestorePrograms, shell);
        if (command is not null)
        {
            try { return window.SpawnPane(command, cwd, rect, replay); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { /* e.g. no /bin/sh: a plain shell */ }
        }
        Pane pane;
        try
        {
            pane = window.SpawnPane(null, cwd, rect, replay, profile);
        }
        catch (Exception ex) when (cwd is not null && ex is IOException or InvalidOperationException)
        {
            pane = window.SpawnPane(null, null, rect, replay, profile);
        }
        window.ConsiderAgentResume(pane, saved); // only a plain shell: a restored program already runs (Agents/WindowAgentResume.cs)
        return pane;
    }

    /// <summary>A pane handed over by the previous erikterm, with what the session knows about it.</summary>
    private Pane Adopted(Pane adopted, SessionPane saved, ShellProfile? profile)
    {
        if (saved.Agent is { } agent) adopted.Agent.SavedAgent = agent; // still recorded with the session until it reports again
        if (profile is not null)
        {
            adopted.Profile = profile;
            lock (gate) window.ApplySchemeTo(adopted);
        }
        return adopted;
    }

    /// <summary>A restored session's replay: the last restore_scrollback_lines lines of the saved scrollback.</summary>
    private Action<Terminal>? Replay(List<string>? scrollback) =>
        ScrollbackReplay(scrollback, window.Settings.RestoreScrollbackLines, SessionScrollback.Separator);

    /// <summary>Feeds a new pane the last <paramref name="keep"/> lines of its saved scrollback, then <paramref name="separator"/>; null when there's none to keep.</summary>
    public static Action<Terminal>? ScrollbackReplay(List<string>? scrollback, int keep, string separator)
    {
        if (keep <= 0 || scrollback is not { Count: > 0 } lines) return null;
        return t => t.Feed(SessionScrollback.Replay(lines.Skip(Math.Max(0, lines.Count - keep)).ToList(), separator));
    }

    // ---- Running ---------------------------------------------------------------------------------

    /// <summary>Hook from Tick, about once a second: the windowed size (saved while full screen) and activity bookkeeping.</summary>
    public void Tick(long now)
    {
        if (now < _sessionCheckAt) return;
        _sessionCheckAt = now + 1000;
        if ((Sdl.GetWindowFlags(window.SdlWindow) & Sdl.WINDOW_FULLSCREEN) == 0) _windowedSize = WindowPoints();
        background.PruneActivity();
    }

    /// <summary>The window's size in points (a torn-off tab's window starts at its source window's size).</summary>
    public (int W, int H) WindowPoints()
    {
        var (w, h) = window.WindowPixels();
        float density = window.Density;
        float scale = density > 0 ? density : 1;
        // Not the strip the window is lent while the floating chrome is out (FloatingChrome), or a
        // reading taken mid-hover would be saved and the window would come back taller every session.
        return ((int)MathF.Round(w / scale), (int)MathF.Round(h / scale) - chrome.RoomPoints);
    }

    /// <summary>Desktop position in points, where the platform tells (not Wayland: null).</summary>
    public (int X, int Y)? Position
    {
        get
        {
            if (window.IsWayland) return null;
            int x, y;
            return Sdl.GetWindowPosition(window.SdlWindow, &x, &y) ? (x, y) : null;
        }
    }

    // ---- Capture -----------------------------------------------------------------------------

    /// <summary>This window for session.json (App.CaptureSession); null when it has no tabs.</summary>
    public SessionWindow? CaptureWindow(bool includeScrollback)
    {
        if (tabs.Count == 0 || window.Layout is null) return null;
        window.SyncTabs();
        bool full = (Sdl.GetWindowFlags(window.SdlWindow) & Sdl.WINDOW_FULLSCREEN) != 0;
        var size = full ? _windowedSize : WindowPoints();
        var position = full ? null : Position;
        var captured = new SessionWindow
        {
            Width = size.W,
            Height = size.H,
            X = position?.X,
            Y = position?.Y,
            Fullscreen = full,
            FontZoom = Math.Round(window.FontZoom, 4),
            ActiveTab = Math.Max(0, tabs.ActiveIndex),
        };
        foreach (var tab in tabs.Items)
        {
            if (tab.Layout is null) continue;
            // Agent-team teammates are ephemeral: the lead's Claude Code makes new ones (Teammates/WindowTeammates.cs).
            // So are command panes (Panes/RunPane.cs).
            int zoomed = SessionLayout.LeafIndex(tab.Layout, tab.Zoomed, IsTemporary);
            captured.Tabs.Add(new SessionTab
            {
                Title = tab.SessionTitle,
                Color = tab.Color,
                Focused = Math.Max(0, SessionLayout.LeafIndex(tab.Layout, tab.Focused, IsTemporary)),
                Zoomed = zoomed >= 0 ? zoomed : null,
                Layout = SessionLayout.Capture(tab.Layout, p => CapturePane(p, includeScrollback ? window.Settings.RestoreScrollbackLines : 0), IsTemporary),
            });
        }
        return captured;
    }

    /// <summary>
    /// A tab that is about to close, for Reopen Closed Tab (Windowing/WindowReopen.cs): as session.json would keep it,
    /// with up to <paramref name="scrollbackLines"/> lines of each pane's text.
    /// </summary>
    public SessionTab CaptureTab(Tab tab, int scrollbackLines)
    {
        var layout = ReferenceEquals(tab, tabs.Active) ? window.Layout : tab.Layout;
        var focused = ReferenceEquals(tab, tabs.Active) ? window.Focused : tab.Focused;
        return new SessionTab
        {
            Title = tab.SessionTitle,
            Color = tab.Color,
            Focused = Math.Max(0, SessionLayout.LeafIndex(layout, focused, IsTemporary)),
            Layout = SessionLayout.Capture(layout, p => CapturePane(p, scrollbackLines), IsTemporary),
        };
    }

    /// <summary>The tab's panes again, each from its saved form with its old text (Reopen Closed Tab).</summary>
    public void SpawnTabPanes(Tab tab, SessionTab saved, RectI bounds, int scrollbackLines, List<Pane> spawned)
    {
        var root = SessionLayout.Sanitize(saved.Layout);
        tab.Layout = SessionLayout.Spawn(root, bounds, window.Gap,
            (_, pane, rect) => SpawnSavedPane(pane, rect, ScrollbackReplay(pane.Scrollback, scrollbackLines, SessionScrollback.ReopenedSeparator)), spawned);
        var panes = tab.Layout.LeafList;
        tab.Focused = panes[Math.Clamp(saved.Focused, 0, panes.Count - 1)];
        foreach (var p in panes) if (p != tab.Focused) p.Focus.Snap(0);
    }

    /// <summary>Not saved: an agent-team teammate, and a command pane (`erikterm cli run`) the user didn't keep.</summary>
    private static bool IsTemporary(Pane p) => p.Teammate is not null || p.Run is { Pinned: false } || p.Automations is not null;

    /// <summary>The foreground program is the pane's profile itself (wsl, say): the profile brings it back, not restore_programs.</summary>
    internal static bool IsProfileProgram(Pane pane, string foreground) =>
        pane.Profile is { } profile && string.Equals(RestorePrograms.NameOf(foreground), profile.ProgramName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// This window for the handoff file (Upgrade/UpgradeRestart.cs): like <see cref="CaptureWindow"/>, with every pane
    /// (teammates too) carrying its running process, its pty copy from <paramref name="fds"/> and its terminal. Under the lock.
    /// </summary>
    public SessionWindow? CaptureHandoff(IReadOnlyDictionary<Pane, int> fds)
    {
        if (CaptureWindow(includeScrollback: false) is not { } captured) return null;
        captured.Tabs.Clear();
        foreach (var tab in tabs.Items)
        {
            if (tab.Layout is null) continue;
            int zoomed = SessionLayout.LeafIndex(tab.Layout, tab.Zoomed);
            captured.Tabs.Add(new SessionTab
            {
                Id = tab.Id,
                Title = tab.CustomTitle,
                Color = tab.Color,
                Focused = Math.Max(0, SessionLayout.LeafIndex(tab.Layout, tab.Focused)),
                Zoomed = zoomed >= 0 ? zoomed : null,
                Layout = SessionLayout.Capture(tab.Layout, p => CaptureLive(p, fds)),
            });
        }
        return captured;
    }

    private SessionPane CaptureLive(Pane pane, IReadOnlyDictionary<Pane, int> fds)
    {
        var saved = new SessionPane { Cwd = pane.SessionDirectory, Profile = pane.Profile?.Name, Agent = window.CaptureAgentResume(pane) };
        if (!fds.TryGetValue(pane, out int fd) || fd < 0) return saved; // no copy: the new process starts a shell there
        saved.Live = new HandoffPane
        {
            Id = pane.Id,
            Fd = fd,
            Pid = pane.Pty.ProcessId,
            LaunchArgv = [.. pane.LaunchArgv],
            LaunchCwd = pane.LaunchCwd,
            CloseOnExit = pane.CloseOnExit,
            CreatedByTmux = pane.CreatedByTmux,
            TmuxTitle = pane.TmuxTitle,
            ExitCode = pane.Exited ? pane.ExitCode : null,
            LaunchedAgent = pane.LaunchedAgent?.ToList(),
            MarkKey = pane.MarkKey,
            Run = Upgrade.HandoffRun.Of(pane), RunsMinimized = pane.RunsMinimized,
            Teammate = pane.Teammate is { } t ? new HandoffTeammate
            {
                LeadId = t.LeadId, Name = t.Name, Team = t.Team, AgentId = t.AgentId, Color = t.Color, Parked = t.Parked, Confirmed = t.Confirmed,
            } : null,
        };
        lock (gate) saved.Live.Terminal = pane.Term.CaptureSnapshot();
        return saved;
    }

    /// <summary>A pane as session.json keeps it, with at most <paramref name="scrollbackLines"/> lines of its text (0: none).</summary>
    public SessionPane CapturePane(Pane pane, int scrollbackLines)
    {
        var settings = window.Settings;
        var saved = new SessionPane { Cwd = pane.SessionDirectory, Profile = pane.Profile?.Name };
        if (pane.Run is { Pinned: false } || pane.Automations is not null) return saved; // the only pane left of its tab: the tab comes back, not the run or its output
        saved.Container = window.CaptureContainer(pane); // WindowFeatures/WindowContainers.cs
        if (saved.Container is null && pane.Pty.ForegroundProcessName is { } fg && !RestorePrograms.IsShell(fg) && !IsProfileProgram(pane, fg))
            saved.Program = RestorePrograms.Capture(fg, pane.Pty.ForegroundArguments(), settings.RestorePrograms, pane.LaunchedAgent); // Worktrees/WindowWorktrees.cs
        saved.Agent = window.CaptureAgentResume(pane); // Agents/WindowAgentResume.cs
        if (scrollbackLines > 0)
        {
            lock (gate) saved.Scrollback = pane.Term.ExportStyledLines(scrollbackLines);
            if (saved.Scrollback.Count == 0) saved.Scrollback = null;
        }
        return saved;
    }
}
