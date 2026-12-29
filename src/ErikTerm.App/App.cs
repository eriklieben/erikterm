using System.Collections.Concurrent;
using ErikTerm.App.Agents;
using ErikTerm.App.Host;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Native;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Profiles;
using ErikTerm.App.Search;
using ErikTerm.App.Session;
using ErikTerm.App.Ui;
using ErikTerm.App.Upgrade;
using ErikTerm.App.Vim;
using ErikTerm.App.WindowFeatures;
using ErikTerm.App.Worktrees;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App;

/// <summary>
/// The process: the SDL event loop and the windows (<see cref="TermWindow"/>), each with its own renderer, fonts,
/// atlas, tabs and overlays. SDL addresses events to a window by id; <see cref="Dispatch"/> hands them to it. PTY
/// reader threads feed terminals under the one <see cref="Lock"/> and wake the loop with one process-wide event,
/// whichever window their pane is in. What the process keeps besides lives in the parts it holds (Host/): the
/// configuration (<see cref="ProcessConfig"/>), the control socket (<see cref="ControlSocket"/>, <see cref="IpcRequests"/>),
/// the session (<see cref="SessionKeeper"/>), moving tabs between windows (<see cref="TabTearOff"/>), every window's
/// panes as one set (<see cref="ProcessPanes"/>), notifications (<see cref="ProcessNotifications"/>), frame pacing
/// (<see cref="FramePacer"/>) and the debug script (<see cref="DebugScript"/>). The windows talk to the process
/// through this class: the members below hand each request to the part that owns it.
/// </summary>
#pragma warning disable S6640 // Native interop: the SDL event loop passes event structs by pointer (WaitEventTimeout, PushEvent).
internal sealed unsafe class App : IConfigOwner, IAccessibilityOwner, ITearOffOwner, IDebugScriptOwner, INotificationProcess, IAgentProcess<Pane>,
    Tabs.ITabSwitcherProcess, IVimProcess, IWorktreeProcess<Pane>, IUpgradeOwner, WindowFeatures.IAutomationSource
#pragma warning restore S6640
{
    /// <summary>--new-process: don't hand this launch to a running erikterm (single_instance).</summary>
    internal static bool NewProcess { get; set; }
    /// <summary>--class NAME (also the SDL app id): only instances with the same class share a process.</summary>
    internal static string? WindowClass { get; set; }
    /// <summary>--no-restore: start with a fresh window (it is still saved).</summary>
    internal static bool NoRestore { get; set; }
    /// <summary>--layout NAME: open that project layout (layouts/NAME.toml) in a tab (WindowFeatures/WindowLayouts.cs).</summary>
    internal static string? LayoutName { get; set; }
    /// <summary>--profile NAME: the first window runs that profile (Profiles/ProfileCatalog.cs).</summary>
    internal static string? ProfileName { get; set; }

    private readonly string[]? _command;
    private readonly ProcessConfig _config;
    private readonly AccessibilityWatcher _accessibility;
    private readonly ControlSocket _socket;
    private readonly IpcRequests _ipc;
    /// <summary>remote_control: agents' permission and the trusted panes, for every window (WindowFeatures/WindowPaneAccess.cs).</summary>
    internal readonly WindowFeatures.PaneAccessPolicy PaneAccess = new();
    private readonly Func<IpcRequest, IpcResponse> _handleIpc;
    private readonly SessionKeeper _session;
    private readonly QuitSignals _quitSignals;
    private readonly RecentKeeper _recent = new(RecentHistory.DefaultPath());
    private readonly Agents.AgentUsageBook _agentUsage = new(Agents.AgentCostLedger.DefaultPath(), PreferencesStore.DefaultPath()) { Index = new Agents.UsageIndexService(Agents.UsagePaths.ThisMachine()) };
    /// <summary>Issues &amp; PRs' providers, shared by the windows and <c>erikterm cli inbox</c> (Integrations/Inbox.cs).</summary>
    internal readonly Integrations.InboxProviders Inbox = new();
    private readonly ProcessPanes _panes;
    private readonly ProcessNotifications _notifications;
    private readonly TabTearOff _tearOff;
    private readonly DebugScript _script;
    private readonly WindowErrors _errors = new();
    private readonly FramePacer _pacer;
    private readonly LiveResizeWatch _liveResize;
    private readonly SystemCursors _cursors = new();
    private readonly UpgradeRestart _upgrade;
    private readonly Automations.AutomationRunner _automations;
    /// <summary>Every run that ended or was skipped (automation-runs.jsonl): Automation: Run History…, erikterm cli automation log.</summary>
    internal Automations.AutomationLog AutomationLog { get; } = new(Automations.AutomationLog.DefaultPath());

    /// <summary>Guards every terminal: reader threads feed under it, the main thread reads and draws under it.</summary>
    internal readonly Lock Lock = new();
    /// <summary>The user's last input in any window: the screensaver's shared idle time (Windowing/WindowScreensaver.cs).</summary>
    internal readonly Windowing.ScreensaverClock ScreensaverClock = new();
    private readonly StayAwake _stayAwake = new(new Native.SleepBlock());
    private bool _onBattery;
    private long _powerCheckedAt = long.MinValue;

    /// <summary>Whether the computer runs on its battery (the screensaver's frame rate), asked of SDL at most every 30 seconds.</summary>
    internal bool OnBattery(long now)
    {
        if (now - _powerCheckedAt < 30_000) return _onBattery;
        _powerCheckedAt = now;
        _onBattery = Native.Sdl.GetPowerInfo(0, 0) == Native.Sdl.POWERSTATE_ON_BATTERY;
        return _onBattery;
    }

    /// <summary>OSC 52 writes from reader threads; applied on the main thread by the window that has the pane (TickClipboard).</summary>
    internal readonly ConcurrentQueue<(Terminal Term, ClipboardTarget Target, string Text)> ClipboardWrites = new();

    private uint _wakeEvent;
    private int _wakePending;
    private bool _quit;
    private readonly bool _configPathChosen;

    /// <param name="configPathChosen">The config path was given (--config-file, $ERIKTERM_CONFIG_FILE): say so when the file isn't there.</param>
    public App(string configPath, string[]? command, IReadOnlyList<ConfigOverride> overrides, bool configPathChosen = false)
    {
        _command = command;
        _configPathChosen = configPathChosen;
        _accessibility = new AccessibilityWatcher(this);
        _config = new ProcessConfig(configPath, overrides, this, _accessibility, pathChosen: configPathChosen);
        _panes = new ProcessPanes(Windows);
        _socket = new ControlSocket(Wake, () => _config.Settings);
        _ipc = new IpcRequests(this, _config, _panes, Inbox, AutomationIpc, PaneAccess, Lock);
        _handleIpc = _ipc.Handle;
        _session = new SessionKeeper(SessionStore.DefaultPath(WindowClass), CaptureSession);
        _quitSignals = new QuitSignals(() => { _quit = true; Wake(); });
        _notifications = new ProcessNotifications(this, _config, _panes, Lock);
        _tearOff = new TabTearOff(this);
        _script = new DebugScript(this, _tearOff);
        _pacer = new FramePacer(Windows, _errors, _tearOff);
        _liveResize = new LiveResizeWatch(this, _pacer);
        _upgrade = new UpgradeRestart(this);
        _automations = new Automations.AutomationRunner(new Automations.AppAutomationHost(this, _panes, AutomationLog), new Automations.AutomationStore(Automations.AutomationStore.DefaultPath()));
    }

    private static long Now => Environment.TickCount64;

    // ==== Startup ==============================================================================

    /// <summary>
    /// --layout NAME: the plan for its tab (null without --layout), or false after saying in the terminal that asked why
    /// the file can't open.
    /// </summary>
    private bool TryPlanLayout(out LayoutPlan? layout)
    {
        layout = null;
        if (LayoutName is not { } layoutName) return true;
        layout = WindowLayouts.Plan(ConfigPath, Settings, layoutName, Environment.CurrentDirectory, out string? layoutError);
        if (layout is not null) return true;
        Console.Error.WriteLine($"erikterm: --layout {layoutName}: {layoutError}");
        return false;
    }

    /// <summary>--layout and --profile: what can't open is reported here, in the terminal that asked, before anything starts.</summary>
    private bool TryPlanLaunch(out LayoutPlan? layout, out ShellProfile? profile)
    {
        profile = null;
        return TryPlanLayout(out layout) && TryFindProfile(out profile);
    }

    /// <summary>--profile NAME: the profile (null without --profile), or false after saying in the terminal that asked that there is none by that name.</summary>
    private bool TryFindProfile(out ShellProfile? profile)
    {
        profile = null;
        if (ProfileName is not { } name) return true;
        profile = ProfileCatalog.Shared.Find(Settings, name);
        if (profile is not null) return true;
        var known = ProfileCatalog.Shared.All(Settings).Select(p => p.Name).ToList();
        Console.Error.WriteLine($"erikterm: --profile {name}: no such profile ({(known.Count == 0 ? "none found" : string.Join(", ", known))})");
        return false;
    }

    /// <summary>
    /// The windows a start opens: the previous erikterm's (an upgrade restart), else the saved session's (--layout's or
    /// --profile's tab in the first), else one new window.
    /// </summary>
    private void OpenFirstWindows(HandoffFile? handoff, bool handedOver, List<SessionWindow> restore, LayoutPlan? layout, ShellProfile? profile)
    {
        if (handoff is not null) OpenHandedOver(handoff);
        else if (restore.Count > 0) OpenRestored(restore, layout, profile);
        else CreateWindow(new TermWindow.OpenOptions { Command = handedOver ? null : _command, Layout = layout, Profile = profile });
        if (handedOver) UpgradeRestart.FinishIncoming(handoff, Windows.Count > 0 ? Windows[0] : null); // hangs up what wasn't adopted
    }

    /// <summary>The saved windows, with --layout's or --profile's tab in the first; the list is emptied after.</summary>
    private void OpenRestored(List<SessionWindow> restore, LayoutPlan? layout, ShellProfile? profile)
    {
        CreateWindow(new TermWindow.OpenOptions { Restore = restore[0], Quiet = false, Layout = layout, Profile = profile });
        for (int i = 1; i < restore.Count; i++) CreateWindow(new TermWindow.OpenOptions { Restore = restore[i], Quiet = true });
        restore.Clear();
    }

    public int Run()
    {
        _config.LoadInitial();
        // An upgrade restart: the previous erikterm exec'd into this one and handed its panes over (Upgrade/UpgradeRestart.cs).
        var handoff = UpgradeRestart.TakeIncoming();
        bool handedOver = UpgradeRestart.Incoming is not null;
        LayoutPlan? layout = null;
        ShellProfile? profile = null;
        if (!handedOver && !TryPlanLaunch(out layout, out profile)) return 1;
        ProfileCatalog.Shared.Prime(); // Windows: WSL's distributions are looked up while SDL starts
        // single_instance: a window in the running erikterm instead (Ipc/LaunchForwarder.cs); --layout: a tab there
        if (!handedOver && !NewProcess && Settings.SingleInstance
            && LaunchForwarder.TryForward(_command, ConfigPath, _config.Overrides, WindowClass, LayoutName, ProfileName)) return 0;
        FileTableRoom.ReserveInBackground(); // Linux: the 65th open file would hold up the first window
        _accessibility.StartRead(); // Linux: gsettings / the portal while SDL starts
        (Rendering.FontLocator.Current as Rendering.FontconfigLocator)?.Prefetch(Settings.Font); // runs while SDL starts
        _recent.Apply(Settings.RememberCommands); // recent commands and directories
        // Saved windows; after a failed handoff the session the previous process saved just before.
        var restore = Settings.RestoreSession && handoff is null && (handedOver || (_command is null && !NoRestore)) ? _session.LoadRestorable() : [];
        _script.LoadFile();

        // SDL_VIDEO_WAYLAND_PREFER_LIBDECOR stays off: libdecor loads GTK (60 ms of startup, 26 MB). SDL still uses it by
        // itself on a compositor that can't draw window decorations.
        Sdl.SetHint("SDL_KEYCODE_OPTIONS", "unmodified,latin_letters"); // bindings match regardless of Shift/layout
        // Closing the last window goes through its close prompt (Windowing/CloseConfirmFlow.cs), not straight to SDL_EVENT_QUIT.
        Sdl.SetHint("SDL_QUIT_ON_LAST_WINDOW_CLOSE", "0");
        Sdl.SetHint("SDL_IME_IMPLEMENTED_UI", "composition"); // text being composed is drawn at the cursor (Windowing/ImeComposer.cs)
        if (!Sdl.Init(Sdl.INIT_VIDEO | Sdl.INIT_EVENTS)) throw new InvalidOperationException("SDL_Init: " + Sdl.GetError());
        if (OperatingSystem.IsMacOS()) MacMenu.DetachCloseShortcut(); // Cmd+W is a binding, not "close the window" (Native/MacMenu.cs)
        try
        {
            _wakeEvent = Sdl.RegisterEvents(1);
            Rendering.FallbackResolver.Shared.Wake = Wake; // fallback fonts are found off-thread; redraw when one arrives
            _tearOff.IsWayland = Sdl.GetCurrentVideoDriver() == "wayland";
            _config.SetSystemLight(SystemIsLight()); // color_scheme = { dark, light }: the one for the system, before the first window
            _cursors.Create();
            _quitSignals.Register(); // SIGTERM / SIGHUP save the session
            // Control socket for `erikterm cli`; before the first pane spawns. remote_control = "off": none at all.
            if (Settings.RemoteControl != "off") _socket.Start();

            OpenFirstWindows(handoff, handedOver, restore, layout, profile);
            if (!handedOver) ShowFirstStartHint();
            _session.Started = true;

            _config.Watch();
            _config.WatchSchemeFiles();
            _liveResize.Start(); // Windows: draw from inside the modal resize loop
            EventLoop();
            return 0;
        }
        finally
        {
            _liveResize.Stop(); // before the windows go
            SaveSessionOnExit(); // never throws
            _recent.Save();
            _agentUsage.Save(); // agent spending (Agents/AgentCostLedger.cs)
            _config.Dispose(); // the config and scheme file watchers
            _socket.Stop();
            _tearOff.HideGhost();
            bool handingOver = UpgradeRestart.Pending is not null; // the panes go on in the next process (Program execs it)
            for (int i = Windows.Count - 1; i >= 0; i--)
            {
                var w = Windows[i];
                Windows.Remove(w);
                w.Destroy(disposePanes: !w.PanesMoved && !handingOver);
            }
            Sdl.Quit();
        }
    }

    /// <summary>The windows the previous process handed over, with their running panes; one that fails to open is skipped.</summary>
    private void OpenHandedOver(HandoffFile handoff)
    {
        var marked = new List<TermWindow>();
        for (int i = 0; i < handoff.Windows.Count; i++)
        {
            var saved = handoff.Windows[i];
            try
            {
                string? mark = Placing.MarkFor(handoff.Desktop, i);
                var w = CreateWindow(new TermWindow.OpenOptions { Restore = saved.Window, Handoff = true, Quiet = i > 0, HeldTitle = mark });
                w.SavesSession = saved.SavesSession;
                if (mark is not null) marked.Add(w);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
            {
                Console.Error.WriteLine($"erikterm: couldn't reopen a window after the restart: {ex.Message}");
            }
        }
        if (Windows.Count == 0) CreateWindow(new TermWindow.OpenOptions());
        Placing.Restore(handoff.Desktop, marked, Wake);
    }

    /// <summary>Run's cleanup, while the windows are still open: the signals go, then the session is saved (or forgotten).</summary>
    private void SaveSessionOnExit()
    {
        try
        {
            _quitSignals.Dispose();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"erikterm: session: {ex.Message}");
            return;
        }
        if (UpgradeRestart.Pending is null) _session.SaveOnExit(); // a restart saved it before handing the panes over
    }

    // ==== Windows ==============================================================================

    /// <summary>The open windows, which owns which tab, and focus order (ErikTerm.Ui/WindowSet.cs).</summary>
    public WindowSet<TermWindow, Tab> Windows { get; } = new();

    /// <summary>Where the windows go after a restart into a new version (Upgrade/WindowPlacing.cs).</summary>
    public WindowPlacing Placing { get; } = new(global::ErikTerm.App.Notifications.HyprlandWorkspaces.SocketPath(Environment.GetEnvironmentVariable), Sdl.PumpEvents);

    /// <summary>Hook from a window that has its renderer and needs its fonts and colours next: the first one waits for the system's preferences.</summary>
    public void BeforeWindowLook() => _accessibility.ApplyFirst(); // reduce motion, contrast, text size (Host/AccessibilityWatcher.cs)

    /// <summary>Opens a window (throws when SDL or the first pane fails) and makes it the debug script's target.</summary>
    public TermWindow CreateWindow(TermWindow.OpenOptions options, TermWindow? prepared = null)
    {
        var w = prepared ?? new TermWindow(this);
        w.Open(options);
        if (!Windows.Contains(w)) Windows.Add(w, w.Tabs);
        else Windows.Focus(w);
        _script.OnWindowOpened(w);
        return w;
    }

    /// <summary>SpawnWindow (Ctrl+Shift+N): a new window in this process.</summary>
    public TermWindow? SpawnWindow(string? cwd, TermWindow? from, string[]? command = null)
    {
        try
        {
            return CreateWindow(new TermWindow.OpenOptions { Cwd = cwd, Command = command, Quiet = true });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            from?.Toast(ToastKind.Error, "Couldn't open a new window", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Closes a window (its close button, its last tab gone). The last window isn't closed here: the loop ends, and Run's
    /// cleanup saves the session with it first.
    /// </summary>
    public void CloseWindow(TermWindow w)
    {
        if (!Windows.Contains(w)) return;
        if (Windows.Count == 1)
        {
            _quit = true;
            if (w.ClosedLastPane) _session.ClosedLastPane = true; // the user exited the last shell: forget the session
            return;
        }
        _tearOff.Cancel(w);
        Windows.Remove(w);
        _script.OnWindowClosed(w);
        w.Destroy(disposePanes: !w.PanesMoved);
    }

    /// <summary>Closes windows that asked to (last pane exited, last tab moved away) at a point where nothing is using them.</summary>
    private void CloseRequestedWindows()
    {
        for (int i = Windows.Count - 1; i >= 0 && !_quit; i--)
        {
            if (i >= Windows.Count) continue;
            var w = Windows[i];
            if (w.CloseRequested) CloseWindow(w);
        }
    }

    public TermWindow? WindowById(uint id)
    {
        if (id == 0) return null;
        for (int i = 0; i < Windows.Count; i++)
            if (Windows[i].Id == id) return Windows[i];
        return null;
    }

    /// <summary>The other open windows, in the order they were opened (palette / menu entries).</summary>
    internal List<TermWindow> OtherWindows(TermWindow w)
    {
        var list = new List<TermWindow>();
        for (int i = 0; i < Windows.Count; i++)
            if (!ReferenceEquals(Windows[i], w) && !Windows[i].CloseRequested) list.Add(Windows[i]);
        return list;
    }

    /// <summary>Hook from TermWindow.Handle on focus gain: the most recently used window gets keyboard-less requests (cli).</summary>
    internal void OnWindowFocused(TermWindow w)
    {
        Windows.Focus(w);
        _accessibility.RequestRead(); // back from the system's settings, perhaps
        _upgrade.OnWindowFocused(w); // a new version installed meanwhile? (Upgrade/UpgradeRestart.cs)
    }

    /// <summary>Restart erikterm (Keep Shells), asked for in <paramref name="w"/> (Upgrade/UpgradeRestart.cs).</summary>
    internal void RequestUpgradeRestart(TermWindow w) => _upgrade.Request(w);

    public void Wake()
    {
        if (Interlocked.Exchange(ref _wakePending, 1) == 0)
        {
            var ev = new Sdl.Event { Type = _wakeEvent };
            Sdl.PushEvent(&ev);
        }
    }

    private void ToastAll(ToastKind kind, string title, string? detail = null)
    {
        for (int i = 0; i < Windows.Count; i++) Windows[i].Toast(kind, title, detail);
    }

    /// <summary>
    /// The very first start: the keys for the palette and the settings, once, in the first window (Host/FirstStartHint.cs).
    /// Not when erikterm was started to run a program (-e) or with a config file named: those starts are someone's set-up.
    /// </summary>
    private void ShowFirstStartHint()
    {
        if (_command is not null || _configPathChosen || Windows.Count == 0) return;
        Windows[0].ShowFirstStartHint(PreferencesStore.DefaultPath());
    }

    private static bool SystemIsLight() =>
        SystemTheme.IsLight(Sdl.GetSystemTheme(), Environment.GetEnvironmentVariable(SystemTheme.PretendVariable));

    /// <summary>The system went light or dark: color_scheme = { dark, light } follows in every window, as after a reload.</summary>
    public void SystemThemeChanged(bool light)
    {
        if (_config.SetSystemLight(light) is not { } old) return; // one scheme for both, or the appearance it already had
        for (int i = 0; i < Windows.Count; i++) Windows[i].ApplyReloadedSettings(old);
    }

    /// <summary>A theme picked in the palette: every window's panes take it.</summary>
    internal void ApplySchemeToAllWindows()
    {
        for (int i = 0; i < Windows.Count; i++) Windows[i].ApplyScheme();
    }

    /// <summary>Every open window that saves (not -e windows), in the order they were opened; null when there are none.</summary>
    private SessionFile? CaptureSession(bool includeScrollback)
    {
        var file = new SessionFile();
        for (int i = 0; i < Windows.Count; i++)
        {
            var w = Windows[i];
            if (!w.SavesSession || w.CloseRequested) continue;
            if (w.CaptureWindow(includeScrollback) is { } saved) file.Windows.Add(saved); // Windowing/WindowSession.cs
        }
        return file.Windows.Count > 0 ? file : null;
    }

    // ==== Event loop ===========================================================================

    private void EventLoop()
    {
        long lastEventAt = Now;
        while (!_quit)
        {
            int counted = Windows.Count;
            WaitForEvents(NextWaitMs(counted, lastEventAt), ref lastEventAt);
            if (_quit) return;
            FlushDueKeys();
            CloseRequestedWindows();
            if (_quit) return;

            Volatile.Write(ref _wakePending, 0);
            DrainIpc(); // `erikterm cli` requests
            ReapExitedPanes();
            CloseRequestedWindows();
            if (_quit) return;
            _config.ReloadIfDue();
            _accessibility.Tick();
            _tearOff.Tick(Now);
            Placing.Tick(); // after a restart into a new version (Upgrade/WindowPlacing.cs)
            TickClipboard();
            TickWindows();
            _ipc.CheckPaneWaits(Now); // wait-for-state, wait
            _session.Tick(Now); // debounced session save
            _recent.Tick(Now);
            _agentUsage.Tick(Now);
            _automations.Tick(Now); // [[automation]] runs (Automations/AutomationRunner.cs)
            if (_stayAwake.Due(Now)) _stayAwake.Tick(Now, Settings.StayAwake, AgentsAtWork, () => OnBattery(Now)); // Host/StayAwake.cs
            _script.Run(Now);
            CloseRequestedWindows();
            if (_quit) return;
            _pacer.RenderWindows(counted);
            if (_pacer.AnyWindowHoldsFloodFrame()) Volatile.Write(ref _wakePending, 1); // the hold's own deadline ends this pass's wait
        }
    }

    /// <summary>How long the loop may sleep: what it is doing now, capped by the soonest wake-up any window asks for.</summary>
    private int NextWaitMs(int count, long lastEventAt)
    {
        long now = Now;
        int timeout = _pacer.ScanWindows(count, now, out bool animating, out bool sync, out bool screenshot);
        int wait = LoopWaitMs(animating, sync, screenshot, now, lastEventAt);
        timeout = Math.Min(Math.Min(Math.Min(wait, timeout), _tearOff.WakeMs(now)), _pacer.UnpacedWakeMs);
        return Math.Min(timeout, _ipc.WakeMs(now)); // the --timeout of a wait-for-state or wait
    }

    private int LoopWaitMs(bool animating, bool sync, bool screenshot, long now, long lastEventAt)
    {
        if (animating) return _pacer.AnimatingWaitMs; // no vsync wait will pace the loop
        if (_script.HasSteps) return DebugScript.WaitMs;
        if (sync || _config.ReloadPending) return 10;
        return screenshot ? 50 : IdleTick.Ms(now, lastEventAt);
    }

    private void WaitForEvents(int timeout, ref long lastEventAt)
    {
        Sdl.Event ev;
        if (!Sdl.WaitEventTimeout(&ev, timeout)) return;
        lastEventAt = Now;
        do
        {
            Dispatch(ref ev);
        } while (!_quit && Sdl.PollEvent(&ev));
    }

    /// <summary>Every pane's agent, for stay_awake.</summary>
    private IEnumerable<AgentAtWork> AgentsAtWork()
    {
        for (int i = 0; i < Windows.Count; i++)
            foreach (var pane in Windows[i].AllPanes())
                if (!pane.Exited) yield return new AgentAtWork(pane.Agent.State == ErikTerm.Ui.AgentStatus.AgentState.Working, pane.Agent.Tracker.Since, pane.Agent.LastOutputAt);
    }

    private void FlushDueKeys()
    {
        for (int i = 0; i < Windows.Count; i++) Windows[i].FlushPendingKeyIfDue(Now); // Windowing/KeyInputRouter.cs
    }

    private void ReapExitedPanes()
    {
        for (int i = 0; i < Windows.Count; i++) if (!Windows[i].CloseRequested) Windows[i].ReapExitedPanes();
    }

    private void TickWindows()
    {
        for (int i = 0; i < Windows.Count; i++)
        {
            var w = Windows[i];
            if (w.CloseRequested) continue;
            try { w.ReleaseExpiredSynchronizedOutput(Now); w.Tick(Now); }
            catch (Exception ex) when (!WindowErrors.IsFatal(ex)) { _errors.Report(w, "tick", ex); }
        }
    }

    /// <summary>One SDL event: the process's own, else the window it names.</summary>
    private void Dispatch(ref Sdl.Event ev)
    {
        if (ev.Type == _wakeEvent) return;
        if (ev.Type == Sdl.EVENT_QUIT) { _quit = true; return; }
        if (ev.Type == Sdl.EVENT_SYSTEM_THEME_CHANGED) { SystemThemeChanged(SystemIsLight()); _accessibility.RequestRead(now: true); return; }
        _tearOff.OnEvent(ref ev); // a pending drop: did the pointer show up in another window?
        if (WindowById(ev.WindowID) is not { CloseRequested: false } w) return; // the ghost popup, a closed window, no window
        bool keep;
        try { keep = w.Handle(ref ev); }
        catch (Exception ex) when (!WindowErrors.IsFatal(ex)) { _errors.Report(w, "event", ex); keep = true; }
        if (!keep) CloseWindow(w);
    }

    /// <summary>Runs pending CLI requests and keeps the last-focused marker current.</summary>
    private void DrainIpc()
    {
        if (!_socket.Running) return;
        bool focused = false;
        for (int i = 0; i < Windows.Count; i++) focused |= Windows[i].IsWindowFocused;
        _socket.Drain(focused, _handleIpc);
    }

    /// <summary>OSC 52: the window that has the pane now applies (and toasts) the write.</summary>
    private void TickClipboard()
    {
        while (ClipboardWrites.TryDequeue(out var c))
        {
            TermWindow? owner = null;
            for (int i = 0; i < Windows.Count && owner is null; i++)
                if (Windows[i].HasTerminal(c.Term)) owner = Windows[i];
            (owner ?? Windows.Focused)?.ApplyClipboardWrite(c.Term, c.Target, c.Text);
        }
    }

    // ==== What the windows ask of the process ==================================================

    // Configuration (Host/ProcessConfig.cs)
    public Settings Settings => _config.Settings;

    /// <summary>What Issues &amp; PRs looks in: the panes' repositories, inbox_repos and [[inbox_azure_devops]].</summary>
    internal Integrations.InboxScope InboxScope() => _panes.InboxScope(_config.Settings);
    /// <summary>The repositories the panes of every window are in: where Enter on a pull request looks first.</summary>
    internal List<string> RepoRoots() => _panes.RepoRoots();
    public Dictionary<KeyChord, ActionSpec> Keys => _config.Keys;
    public string ConfigPath => _config.ConfigPath;
    /// <summary>A theme chosen from the palette (any window); applies to all windows until the config reloads.</summary>
    internal ColorScheme? SchemeOverride { get => _config.SchemeOverride; set => _config.SchemeOverride = value; }
    /// <summary>What the accessibility settings came to with the system's preferences (Theme.From takes HighContrast).</summary>
    internal EffectiveAccessibility Accessibility => _accessibility.Effective;
    internal void OnConfigChanged() => _config.OnConfigChanged();
    internal void ReloadSchemesQuietly() => _config.ReloadSchemesQuietly();
    internal List<ColorScheme> AllSchemes() => _config.AllSchemes();
    internal List<string> ConfigProblems() => _config.Problems();

    /// <summary>erikterm cli automation list|run|enable|disable (log reads the file itself: Cli/AutomationCli.cs).</summary>
    private IpcResponse AutomationIpc(IpcRequest r)
    {
        string name = r.AutomationName ?? "";
        switch (r.AutomationAction)
        {
            case "list":
                return new IpcResponse
                {
                    Ok = true,
                    Automations = _automations.Lines().Select(l => new AutomationInfo
                    {
                        Name = l.Name, Schedule = l.Schedule, Enabled = l.Enabled, Running = l.Running, Next = l.Next, Last = l.Last, Missed = l.Missed,
                    }).ToList(),
                };
            case "run":
                if (!_automations.Names().Contains(name)) return IpcResponse.Failure($"no automation '{name}' (one of: {string.Join(", ", _automations.Names())})");
                return _automations.RunNow(name) is { } problem ? IpcResponse.Failure($"{name} didn't start: {problem}") : new IpcResponse { Ok = true, Output = $"started {name}\n" };
            case "enable" or "disable":
                bool on = r.AutomationAction == "enable";
                string state = on ? "enabled" : "disabled";
                return _automations.SetEnabled(name, on)
                    ? new IpcResponse { Ok = true, Output = $"{name} is {state} until its enabled changes in the config\n" }
                    : IpcResponse.Failure($"no automation '{name}' (one of: {string.Join(", ", _automations.Names())})");
            default:
                return IpcResponse.Failure($"automation: unknown action '{r.AutomationAction}'");
        }
    }

    /// <summary>The palette category of the automation commands.</summary>
    private const string AutomationCategory = "Automation";

    /// <summary>Hook from TermWindow.BuildCommands: Automation: Run Now… and Enable or Disable…, when the config has any.</summary>
    internal void AddAutomationCommands(List<Command> list, TermWindow w)
    {
        if (w.FocusedPane.Agent.AutomatedBy is { } origin)
            list.Add(new Command
            {
                Id = "automation-this-run", Category = AutomationCategory, Title = "This Tab's Run…", Icon = Icons.Robot,
                Detail = $"{origin.Name} · {origin.StartedAt.ToLocalTime():ddd HH:mm}", Run = () => ShowAutomationRun(w, w.FocusedPane, origin),
            });
        if (Settings.Automations.Count > 0 || File.Exists(AutomationLog.Path))
            list.Add(new Command { Id = "automation-history", Category = AutomationCategory, Title = "Run History…", Icon = Icons.History, Run = () => ShowRunHistory(w) });
        list.Add(new Command { Id = "automation-new", Category = AutomationCategory, Title = "New…", Icon = Icons.Add, Detail = "adds an example to the configuration file, switched off", Run = () => w.NewAutomation() });
        if (Settings.Automations.Count == 0) return;
        list.Add(new Command { Id = "automation-open", Category = AutomationCategory, Title = "Open…", Icon = Icons.Robot, Detail = "the settings and a diagram of each", Run = () => OpenAutomations(w, null) });
        list.Add(new Command { Id = "automation-run", Category = AutomationCategory, Title = "Run Now…", Icon = Icons.Rerun, Run = () => PickAutomation(w, run: true) });
        list.Add(new Command { Id = "automation-toggle", Category = AutomationCategory, Title = "Enable or Disable…", Icon = Icons.History, Run = () => PickAutomation(w, run: false) });
    }

    /// <summary>
    /// Automation: This Tab's Run…: what the scheduled run was (name, agent, schedule, when, branch, prompt) as a list,
    /// each copied when picked, with Copy Prompt and Type Prompt Again first, to redo it by hand.
    /// </summary>
    private static void ShowAutomationRun(TermWindow w, Pane pane, Automations.AutomationOrigin o)
    {
        Command Copy(string id, string title, string value, string? detail = null) => new()
        {
            Id = "automation-run-" + id, Category = "", Title = title, Icon = Icons.Copy, Detail = detail ?? value,
            Run = () => { Sdl.SetClipboardText(value); w.Toast(ToastKind.Success, $"Copied the {title.ToLowerInvariant()}", Ellipsis(value)); },
        };
        string flat = o.Prompt.ReplaceLineEndings(" ");
        var list = new List<Command>
        {
            new()
            {
                Id = "automation-run-copy", Category = "", Title = "Copy Prompt", Icon = Icons.Copy, Detail = Ellipsis(flat),
                Run = () => { Sdl.SetClipboardText(o.Prompt); w.Toast(ToastKind.Success, "Copied the prompt", "Paste it into the agent to do the run again"); },
            },
            new()
            {
                Id = "automation-run-type", Category = "", Title = "Type Prompt Again", Icon = Icons.Send, Detail = "into this tab's agent, as the run did",
                Run = () =>
                {
                    if (w.TypeAutomationPrompt(pane, o.Prompt) is { } error) w.Toast(ToastKind.Error, "Prompt not typed", error);
                },
            },
            Copy("name", "Automation", o.Name),
            Copy("agent", "Agent", o.Agent),
            Copy("schedule", "Schedule", o.Schedule),
            Copy("started", "Started", o.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (o.Branch is { } branch) list.Add(Copy("branch", "Branch", branch));
        list.Add(Copy("prompt", "Prompt", o.Prompt, Ellipsis(flat)));
        ((WindowFeatures.IFeatureWindow)w).OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = $"Automation {o.Name}: pick a line to copy it",
            Noun = "details",
        });
    }

    /// <summary>Automation: Run History…: every logged run, newest first; picking one lists what it did, each line copied when picked.</summary>
    private void ShowRunHistory(TermWindow w)
    {
        var entries = AutomationLog.Read(limit: 300);
        var list = entries.Select((e, i) => new Command
        {
            Id = $"automation-history-{i}", Category = "", Title = $"{e.Automation} · {DateTimeOffset.FromUnixTimeMilliseconds(e.Started).ToLocalTime():ddd MMM d HH:mm}",
            Icon = e.State switch
            {
                Automations.AutomationRunState.Done => Icons.Robot,
                Automations.AutomationRunState.Skipped => Icons.History,
                _ => Icons.Warning,
            },
            Detail = string.Join(" · ", new[] { Cli.AutomationCli.Result(e), e.CostUsd is > 0 ? ErikTerm.Ui.AgentStatus.AgentUsage.Cost(e.CostUsd.Value) : null, e.Detail }.Where(s => !string.IsNullOrEmpty(s))),
            Run = () => ShowLoggedRun(w, e),
        }).ToList();
        if (list.Count == 0) { w.Toast(ToastKind.Info, "No runs logged yet", "Each run is logged once it ends or is skipped"); return; }
        ((WindowFeatures.IFeatureWindow)w).OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = "Which run? (type a name or a day)",
            Noun = list.Count == 1 ? "run" : "runs",
        });
    }

    private static void ShowLoggedRun(TermWindow w, Automations.AutomationLogEntry e)
    {
        Command Copy(string id, string title, string value, string? detail = null) => new()
        {
            Id = "automation-log-" + id, Category = "", Title = title, Icon = Icons.Copy, Detail = detail ?? Ellipsis(value.ReplaceLineEndings(" ")),
            Run = () => { Sdl.SetClipboardText(value); w.Toast(ToastKind.Success, $"Copied the {title.ToLowerInvariant()}", Ellipsis(value.ReplaceLineEndings(" "))); },
        };
        var list = new List<Command>();
        if (e.Output is { } output)
        {
            string last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
            list.Add(Copy("output", "Output", output, $"{output.Split('\n').Length} lines · {Ellipsis(last)}"));
        }
        if (e.Prompt is { } prompt) list.Add(Copy("prompt", "Prompt", prompt));
        list.Add(Copy("result", "Result", Cli.AutomationCli.Result(e) + (e.Detail is { } d ? ": " + d : "")));
        if (e.Branch is { } branch && e.Cleaned != true) list.Add(Copy("branch", "Branch", branch));
        if (e.CostUsd is > 0) list.Add(Copy("cost", "Cost", ErikTerm.Ui.AgentStatus.AgentUsage.Cost(e.CostUsd.Value) ?? ""));
        var started = DateTimeOffset.FromUnixTimeMilliseconds(e.Started).ToLocalTime();
        string took = e.Ended > e.Started ? " · took " + Cli.AgentCli.Duration((int)((e.Ended - e.Started) / 1000)) : "";
        list.Add(Copy("started", "Started", started.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), started.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + took));
        if (e.Agent is { } agent) list.Add(Copy("agent", "Agent", agent, e.Profile is { } profile ? $"{agent} · {profile}" : agent));
        ((WindowFeatures.IFeatureWindow)w).OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = $"{e.Automation} at {started:ddd HH:mm}: pick a line to copy it",
            Noun = "details",
        });
    }

    private static string Ellipsis(string s) => s.Length <= 200 ? s : s[..199] + "…";

    private void PickAutomation(TermWindow w, bool run)
    {
        var list = _automations.Lines().Select(line => new Command
        {
            Id = "automation:" + line.Name, Category = AutomationCategory, Title = line.Name, Icon = run ? Icons.Rerun : Icons.History,
            Detail = $"{line.Schedule} · {(line.Enabled ? "enabled" : "disabled")} · next {line.Next}",
            Run = run ? () => RunAutomationNow(w, line.Name) : () => ToggleAutomation(w, line.Name),
        }).ToList();
        ((WindowFeatures.IFeatureWindow)w).OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = run ? "Run which automation now?" : "Enable or disable which automation?",
            Noun = list.Count == 1 ? "automation" : "automations",
        });
    }

    /// <summary>The Automations tab with <paramref name="name"/> chosen: the one there is, in whichever window, or a new one in <paramref name="w"/>.</summary>
    internal void OpenAutomations(TermWindow w, string? name)
    {
        for (int i = 0; i < Windows.Count; i++)
        {
            if (Windows[i].CloseRequested || Windows[i].ShowAutomations(name) is not { } pane) continue;
            _panes.JumpToAgentPane(pane);
            return;
        }
        w.OpenAutomations(name);
    }

    List<Automations.AutomationCard> WindowFeatures.IAutomationSource.AutomationCards() => _automations.Cards();
    string? WindowFeatures.IAutomationSource.AutomationProblem => _config.AutomationProblem;
    bool WindowFeatures.IAutomationSource.JumpToRun(int paneId) => _panes.JumpToPane(paneId);

    private void RunAutomationNow(TermWindow w, string name)
    {
        if (_automations.RunNow(name) is { } problem) w.Toast(ToastKind.Error, $"{name} didn't start", problem);
        else w.Toast(ToastKind.Info, $"Starting {name}…", "In a background tab: the notification bar says when it finishes or waits");
    }

    private void ToggleAutomation(TermWindow w, string name) =>
        w.Toast(ToastKind.Success, _automations.Toggle(name) ? $"{name} is enabled" : $"{name} is disabled", "Until its enabled changes in the config");

    /// <summary>Hook from TermWindow.BuildCommands: Show Config Problems (a list in the palette).</summary>
    internal void AddConfigCommands(List<Command> list, TermWindow w)
    {
        int count = ConfigProblems().Count;
        list.Add(new Command
        {
            Id = "config-problems", Category = "Window",
            Title = count == 0 ? "Show Config Problems (none)" : $"Show Config Problems ({count})",
            Icon = Icons.Warning,
            Run = () => w.ShowConfigProblems(ConfigProblems(), _config.Kept),
        });
    }

    // Session (Session/SessionKeeper.cs) and recent commands (Session/RecentKeeper.cs)
    /// <summary>Hook from TermWindow.BuildCommands (toasts go to that window).</summary>
    internal void AddSessionCommands(List<Command> list, TermWindow w)
    {
        _session.AddCommands(list, w.Toast);
        _upgrade.AddCommands(list, w); // Restart erikterm (Keep Shells)
    }
    /// <summary>Recent commands and directories of every window; null while remember_commands is off.</summary>
    internal RecentHistory? Recent => _recent.Recent;
    /// <summary>Clear Recent Commands and Directories (palette).</summary>
    internal bool ForgetRecent() => _recent.Forget();
    /// <summary>A theme catalogue download is under way (Integrations/ThemeCatalog.cs); set and cleared from worker tasks too.</summary>
    internal volatile bool ThemeDownloadRunning;

    // Control socket (Ipc/ControlSocket.cs)
    /// <summary>
    /// Hook from SpawnPane: ERIKTERM_SOCKET / ERIKTERM_PANE, so `erikterm cli` in the pane targets it, and the tmux
    /// emulation's variables when <paramref name="tmuxEmulation"/> is on for the window.
    /// <paramref name="paneId"/>: an existing pane (respawn), else the next one.
    /// </summary>
    internal void AddIpcEnvironment(Dictionary<string, string> env, bool tmuxEmulation, int? paneId = null) =>
        _socket.AddEnvironment(env, tmuxEmulation, paneId ?? Pane.PeekNextId());
    /// <summary>Whether the tmux emulation's shim directory exists (the emulation can work in this process).</summary>
    internal bool TmuxShimAvailable => _socket.TmuxShimAvailable;

    // Mouse cursors (Host/SystemCursors.cs)
    internal nint CursorText => _cursors.Text;
    internal nint CursorDefault => _cursors.Default;
    internal nint CursorEw => _cursors.Ew;
    internal nint CursorNs => _cursors.Ns;
    internal nint CursorPointer => _cursors.Pointer;
    internal void SetCursor(nint cursor) => _cursors.Set(cursor);
    internal void PointerInput(PointerInput input) => _cursors.OnInput(input, Settings.MouseHideWhileTyping); // mouse_hide_while_typing

    // Moving tabs between windows (Host/TabTearOff.cs)
    /// <summary>The compositor places windows and doesn't tell their positions (no global pointer between windows).</summary>
    internal bool IsWayland => _tearOff.IsWayland;
    internal bool CanMoveTab(Tab tab, TermWindow? to) => _tearOff.CanMoveTab(tab, to);
    internal bool CanDetachTab(TermWindow from) => _tearOff.CanDetachTab(from);
    internal void MoveTab(Tab tab, TermWindow to, int index) => _tearOff.MoveTab(tab, to, index);
    internal void MoveTabToWindow(TermWindow from, Tab tab, int windowId) => _tearOff.MoveTabToWindow(from, tab, windowId);
    internal void MoveTabToNewWindow(TermWindow from, Tab tab) => _tearOff.MoveTabToNewWindow(from, tab);
    internal void OnTabDragged(TermWindow from, float x, float y) => _tearOff.OnTabDragged(from, x, y);
    internal void OnTabDropped(TermWindow from, Tab tab, float x, float y) => _tearOff.OnTabDropped(from, tab, x, y);

    // Every window's panes (Host/ProcessPanes.cs)
    internal List<PaneSearchTarget<Pane>> PaneSearchTargets(TermWindow origin) => _panes.SearchTargets(origin);
    internal bool RevealSearchHit(Pane pane, PaneSearchQuery query, SearchMatch match) => _panes.RevealSearchHit(pane, query, match);
    internal bool JumpToReview(string root) => _panes.JumpToReview(root);
    internal List<WindowFeatures.ServerPane> ServerPanes() => _panes.ServerPanes();
    internal bool JumpToPane(int paneId) => _panes.JumpToPane(paneId);

    /// <summary>The process's notification center, in step with the current settings (Host/ProcessNotifications.cs).</summary>
    public NotificationCenter Notifications => _notifications.Center;

    private readonly OutputAlertSet _outputAlerts = new();

    /// <summary>[[alert]] rules for every pane's reader thread, in step with the current settings, and Pause Output Alerts.</summary>
    public OutputAlertSet OutputAlerts
    {
        get
        {
            var rules = Settings.Alerts;
            if (!ReferenceEquals(_outputAlerts.Rules, rules)) _outputAlerts.Rules = rules;
            return _outputAlerts;
        }
    }

    // ==== The parts' and the windows' interfaces ===============================================

    bool IWindowOwner.Quitting => _quit;
    bool IAccessibilityOwner.LoopRunning => _wakeEvent != 0;
    bool IAccessibilityOwner.IsWayland => _tearOff.IsWayland;

    void IAccessibilityOwner.SystemAccessibilityChanged()
    {
        var before = _accessibility.Effective;
        var old = _config.Reapply();
        if (_accessibility.Effective == before && Settings == old) return; // a contrast theme's colours can change with the flags as they were
        for (int i = 0; i < Windows.Count; i++) Windows[i].ApplyReloadedSettings(old); // Windowing/ActionDispatcher.cs
    }
    TermWindow ITearOffOwner.NewWindow() => new(this);

    Lock IUpgradeOwner.TerminalLock => Lock;
    void IUpgradeOwner.SaveSessionBeforeUpgrade() => _session.SaveOnExit();
    void IUpgradeOwner.QuitForUpgrade()
    {
        _quit = true;
        Wake();
    }
    void ITearOffOwner.RetargetScript(TermWindow w) => _script.Target = w;

    void IConfigOwner.ApplyReloadedSettings(Settings old)
    {
        _recent.Apply(Settings.RememberCommands);
        for (int i = 0; i < Windows.Count; i++) Windows[i].ApplyReloadedSettings(old); // Windowing/ActionDispatcher.cs
    }

    void IConfigOwner.ToastAll(ToastKind kind, string title, string? detail) => ToastAll(kind, title, detail);

    void IConfigOwner.AddFontWarnings(List<string> problems)
    {
        for (int i = 0; i < Windows.Count; i++)
            foreach (var warning in Windows[i].FontWarnings.Where(w => !problems.Contains(w)))
                problems.Add(warning);
    }

    int IPaneTabs.TabOf(int paneId) => _notifications.TabOf(paneId);
    int IPaneTabs.LeadOf(int paneId) => _notifications.LeadOf(paneId);

    void INotificationProcess.DrainAgentFocusRequests() => _panes.DrainFocusRequests();
    int INotificationProcess.NotificationPaneStamp() => _notifications.PaneStamp();
    void INotificationProcess.PruneNotificationPanes(long now) => _notifications.PrunePanes(now);
    INotificationPlaces INotificationProcess.NotificationPlaces => _notifications;
    string? INotificationProcess.NotificationElsewhere(int paneId, uint viewer) => _notifications.Elsewhere(paneId, viewer);
    void INotificationProcess.RefreshNotificationPlaces(long now) => _notifications.RefreshPlaces(now);
    bool INotificationProcess.JumpToNotification(NotificationItem item) => _notifications.Jump(item);

    bool IAgentProcess<Pane>.AnyWindowFocused => _notifications.AnyWindowFocused;
    int IAgentProcess<Pane>.WindowCount => Windows.Count;
    Agents.AgentUsageBook IAgentProcess<Pane>.Usage => _agentUsage;

    /// <summary>Show or Hide of the agent status boxes, for every window until erikterm quits; null follows agent_status_box.</summary>
    bool? IAgentProcess<Pane>.AgentBoxesHidden
    {
        get => _agentBoxesHidden;
        set
        {
            _agentBoxesHidden = value;
            foreach (var w in Windows.Windows) w.RequestRedraw();
        }
    }
    private bool? _agentBoxesHidden;
    void IAgentProcess<Pane>.DrainAgentFocusRequests() => _panes.DrainFocusRequests();
    List<AgentRow<Pane>> IAgentProcess<Pane>.AgentRows() => _panes.AgentRows();
    List<Automations.AutomationLine> IAgentProcess<Pane>.AutomationLines() => _automations.Lines();
    void IAgentProcess<Pane>.OpenAutomation(string name)
    {
        var window = Windows[0];
        for (int i = 0; i < Windows.Count; i++)
            if (((WindowFeatures.IFeatureWindow)Windows[i]).IsCurrentWindow) window = Windows[i];
        OpenAutomations(window, name);
    }
    List<Automations.AutomationSummary> IAgentProcess<Pane>.AutomationSummaries() => _automations.Summaries(12);
    void IAgentProcess<Pane>.JumpToAgentPane(Pane pane) => _panes.JumpToAgentPane(pane);
    List<AgentPaneRef<Pane>> IAgentProcess<Pane>.CollectAgentPanes() => _panes.CollectAgentPanes();

    List<ColorScheme> IVimProcess.AllSchemes() => _config.AllSchemes();
    void IVimProcess.SetSchemeOverride(ColorScheme scheme) => _config.SchemeOverride = scheme;
    void IVimProcess.ApplySchemeToAllWindows() => ApplySchemeToAllWindows();
    void IVimProcess.AddSessionOverride(ConfigOverride setting) => _config.AddSessionOverride(setting);

    Dictionary<string, List<WorktreePaneRef<Pane>>> IWorktreeProcess<Pane>.PanesByWorktree(List<string> roots) => _panes.ByWorktree(roots);
    bool IWorktreeProcess<Pane>.JumpToWorktree(string path, List<string> roots) => _panes.JumpToWorktree(path, roots);
    GitHubStatus? IWorktreeProcess<Pane>.KnownGitHubStatus(string root, string branch) => _panes.KnownGitHubStatus(root, branch);
}
