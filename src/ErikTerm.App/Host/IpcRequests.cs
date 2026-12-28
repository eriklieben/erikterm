using ErikTerm.App.Agents;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Profiles;
using ErikTerm.App.WindowFeatures;

namespace ErikTerm.App.Host;

/// <summary>
/// Runs <c>erikterm cli</c> requests on the main thread (<see cref="ControlSocket"/> brings them). Requests about a
/// pane, tab or window go to the window holding it (WindowFeatures/WindowIpc.cs); <c>list</c>, <c>agents</c>, <c>inbox</c>, window commands,
/// <c>wait-for-state</c> and <c>new-window</c> (a second <c>erikterm</c> launch with single_instance) are handled here.
/// </summary>
internal sealed class IpcRequests(IWindowOwner owner, ProcessConfig config, ProcessPanes panes, InboxProviders inbox, Func<IpcRequest, IpcResponse> automation,
    PaneAccessPolicy access, Lock gate)
{
    private readonly PaneWaitList _paneWaits = new();
    private ProgramWaiting? _programs;

    /// <summary>`wait`, and what is left of command panes that closed (Host/ProgramWaiting.cs).</summary>
    private ProgramWaiting Programs => _programs ??= new ProgramWaiting(new WaitingHost(LivePane, Reading, () => config.Settings), access, EndedPrograms.Shared, gate);

    private static long Now => Environment.TickCount64;

    private ErikTerm.Ui.WindowSet<TermWindow, Tab> Windows => owner.Windows;

    public IpcResponse Handle(IpcRequest r)
    {
        try
        {
            switch (r.Command)
            {
                case "list":
                    var list = new List<PaneInfo>();
                    for (int i = 0; i < Windows.Count; i++) if (!Windows[i].CloseRequested) Windows[i].ListPanes(list);
                    return new IpcResponse { Ok = true, Panes = list };
                case "reload-config":
                    config.OnConfigChanged();
                    return IpcResponse.Success();
                case "new-window": return NewWindow(r);
                case "activate-window": return ActivateWindow(r);
                case "agents": return Agents(); // every window's
                case "inbox": return Inbox(r); // Issues & PRs (Integrations/Inbox.cs)
                case "automation": return automation(r); // App.cs (Automations/AutomationRunner.cs)
                case "wait-for-state": return WaitForState(r);
                case "spawn" when r.NewWindow: return SpawnWindow(r);
                case "wait":
                    IdentifyCaller(r);
                    return Programs.Wait(r);
                case "get-text":
                    IdentifyCaller(r);
                    if (Programs.ClosedText(r) is { } closed) return closed;
                    break;
                case "send-text" or "send-to-agent" or "split-pane" or "spawn" or "run" or "todo" or "ask": IdentifyCaller(r); break; // WindowFeatures/WindowPaneAccess.cs
            }
            var w = WindowFor(r);
            var response = w.HandleIpc(r); // WindowFeatures/WindowIpc.cs
            w.RequestRedraw();
            return response;
        }
        catch (IpcException ex)
        {
            return IpcResponse.Failure(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return IpcResponse.Failure(ex.Message);
        }
    }

    /// <summary>Who sent a request that reads or types into a pane: its pane, whether an agent runs there, a name to show.</summary>
    private void IdentifyCaller(IpcRequest r)
    {
        if (panes.PaneOfProcess(r.FromPid) is { } pane)
        {
            r.FromPaneId = pane.Id;
            r.FromAgent = pane.Agent.Definition is not null;
            r.FromName = pane.Agent.Definition?.Name ?? pane.Label;
        }
        else r.FromName = ErikTerm.Pty.ProcessInfo.NameOf(r.FromPid) ?? "A program outside erikterm";
        r.FromReview = IsFromOwnReview(r, panes.IsOwnReview);
    }

    /// <summary>
    /// Whether <paramref name="r"/> is the review erikterm started itself sending comments to an agent, the one request
    /// that goes through without remote_control's question. <paramref name="ownReview"/> says whether a connection (its
    /// process, when it was accepted) is such a review's (ProcessPanes.IsOwnReview). Not judged by the caller's
    /// executable and arguments: any program can run `erikterm review`, or turn into it once connected.
    /// </summary>
    internal static bool IsFromOwnReview(IpcRequest r, Func<int, long, bool> ownReview) =>
        r.Command == "send-to-agent" && ownReview(r.FromPid, r.ConnectedAt);

    private IpcResponse Agents()
    {
        long now = Now;
        var list = new List<AgentInfo>();
        foreach (var row in panes.AgentRows()) list.Add(WindowAgents<Pane>.ToAgentInfo(row, now));
        return new IpcResponse { Ok = true, Agents = list };
    }

    /// <summary>
    /// The inbox of the open panes' repositories, inbox_repos and [[inbox_azure_devops]]: gh and az run on the thread
    /// pool side by side (or the minute-old reports answer), and the reply follows. When every provider failed, their
    /// reasons are the command's error; else the failures ride along in the report. The items come in the overlay's
    /// groups, "This repository" being the calling pane's.
    /// </summary>
    private IpcResponse Inbox(IpcRequest r)
    {
        var scope = panes.InboxScope(config.Settings);
        var grouping = new InboxGrouping(panes.InboxHere(r.PaneId), config.Settings.InboxBotBranches);
        var later = new TaskCompletionSource<IpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() => later.TrySetResult(InboxResponse(inbox, scope, grouping)));
        return new IpcResponse { Ok = true, Later = later };
    }

    internal static IpcResponse InboxResponse(InboxProviders inbox, InboxScope scope, InboxGrouping? grouping = null)
    {
        try
        {
            var report = inbox.LoadAll(scope, force: false);
            if (InboxProviders.AllFailed(report, scope)) return IpcResponse.Failure(string.Join("; ", report.Errors!.Select(e => e.Message)));
            report.Items = (grouping ?? InboxGrouping.Default).Assign(report.Items);
            return new IpcResponse { Ok = true, Inbox = report };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return IpcResponse.Failure(ex.Message);
        }
    }

    // ---- wait-for-state ----------------------------------------------------------------------------------------

    /// <summary>Never blocks: the reply is sent when <see cref="CheckPaneWaits"/> settles the wait.</summary>
    private IpcResponse WaitForState(IpcRequest r)
    {
        if (WaitStates.Parse(r.State) is not { } targets) throw new IpcException($"invalid state '{r.State}' (expected {WaitStates.Expected})");
        if (!config.Settings.AgentStatus && targets.Any(t => t != WaitStates.Exit)) throw new IpcException("agent_status is off in the config: only --state exit can be waited for");
        int id = r.PaneId ?? WindowFor(r).FocusedPaneId;
        if (PaneWaitViewOf(id) is null) return IpcResponse.Failure($"no pane with id {id}", CliExit.PaneGone);
        var later = _paneWaits.Add(id, targets, r.TimeoutMs is { } ms ? Now + ms : null);
        CheckPaneWaits(Now);
        return new IpcResponse { Ok = true, Later = later };
    }

    /// <summary>Hook from the event loop, after the windows' ticks have polled the agents.</summary>
    public void CheckPaneWaits(long now)
    {
        _paneWaits.Check(now, PaneWaitViewOf);
        Programs.Check(now);
    }

    /// <summary>When the soonest --timeout of a wait-for-state or wait runs out.</summary>
    public int WakeMs(long now) => Math.Min(_paneWaits.WakeMs(now), Programs.WakeMs(now));

    private PaneWaitView? PaneWaitViewOf(int id) => LivePane(id) is { } pane ? new PaneWaitView(pane.Agent.State, pane.Held) : null;

    private Pane? LivePane(int id)
    {
        for (int i = 0; i < Windows.Count; i++)
            if (!Windows[i].CloseRequested && Windows[i].SyncedPane(id) is { } pane) return pane;
        return null;
    }

    /// <summary>A request that reads <paramref name="pane"/>, asked about in the pane's own window.</summary>
    private IpcResponse Reading(IpcRequest r, Pane pane, Func<IpcResponse> run)
    {
        var w = WindowFor(new IpcRequest { PaneId = pane.Id });
        w.RequestRedraw();
        return w.CheckReading(r, pane, run);
    }

    // ---- Windows -----------------------------------------------------------------------------------------------

    /// <summary>The window a request is about (IpcRouting): --window-id, the window holding --pane-id / --tab-id, or the focused one.</summary>
    private TermWindow WindowFor(IpcRequest r)
    {
        var entries = new List<IpcWindowEntry>(Windows.Count);
        var live = new List<TermWindow>(Windows.Count);
        int focused = -1;
        for (int i = 0; i < Windows.Count; i++)
        {
            var w = Windows[i];
            if (w.CloseRequested) continue;
            if (ReferenceEquals(w, Windows.Focused)) focused = live.Count;
            live.Add(w);
            entries.Add(new IpcWindowEntry((int)w.Id, id => w.HasPane(id), id => w.TabById(id) is not null));
        }
        int index = IpcRouting.Resolve(r, entries, focused, out string? error);
        return index >= 0 ? live[index] : throw new IpcException(error ?? "no window");
    }

    /// <summary>`spawn --new-window`: a window with one pane (in --cwd, or the requesting pane's directory).</summary>
    private IpcResponse SpawnWindow(IpcRequest r)
    {
        if (r.Cwd is { } cwd && !Directory.Exists(cwd)) throw new IpcException($"no such directory: {cwd}");
        string? from = null;
        if (r.PaneId is { } paneId)
            for (int i = 0; i < Windows.Count && from is null; i++)
                if (Windows[i].PaneStartDirectory(paneId) is { } dir) from = dir;
        return OpenWindowFor(r.Argv, r.Cwd ?? from ?? config.Settings.DefaultCwd);
    }

    private IpcResponse OpenWindowFor(string[]? argv, string? cwd, ShellProfile? profile = null)
    {
        TermWindow w;
        try
        {
            w = owner.CreateWindow(new TermWindow.OpenOptions { Command = argv, Cwd = cwd, Profile = profile, Quiet = true });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new IpcException($"couldn't open a window: {ex.Message}");
        }
        return new IpcResponse { Ok = true, WindowId = (int)w.Id, PaneId = w.FocusedPaneId };
    }

    private IpcResponse ActivateWindow(IpcRequest r)
    {
        if (r.WindowId is not { } id) throw new IpcException("activate-window needs --window-id");
        if (id <= 0 || owner.WindowById((uint)id) is not { CloseRequested: false } w) throw new IpcException($"no window with id {id}");
        w.RequestAttention();
        return IpcResponse.Success();
    }

    // ---- Single instance ---------------------------------------------------------------------------------------

    /// <summary>
    /// A second <c>erikterm</c> (single_instance = true, no --new-process; <see cref="LaunchForwarder"/>) asks for a
    /// window instead of starting a process. Only accepted with the same config file, --set overrides and --class.
    /// </summary>
    private IpcResponse NewWindow(IpcRequest r)
    {
        if (!SameInstanceConfig(r.ConfigFile, r.Overrides, r.WindowClass))
            return IpcResponse.Failure("this instance runs a different configuration");
        if (r.Cwd is { } cwd && !Directory.Exists(cwd)) r.Cwd = null;
        if (r.OpenLayout is { } layout) return OpenLayout(layout, r.Cwd);
        ShellProfile? profile = null;
        if (r.OpenProfile is { } name && (profile = ProfileCatalog.Shared.Find(config.Settings, name)) is null) throw new IpcException($"no profile named '{name}'");
        var response = OpenWindowFor(r.Argv, r.Cwd ?? config.Settings.DefaultCwd, profile);
        if (owner.WindowById((uint)(response.WindowId ?? 0)) is { } w) w.RequestAttention();
        return response;
    }

    /// <summary>A forwarded <c>erikterm --layout</c>: a tab in the focused window (a window of its own when there is none).</summary>
    private IpcResponse OpenLayout(string name, string? cwd)
    {
        if (WindowLayouts.Plan(config.ConfigPath, config.Settings, name, cwd, out string? error) is not { } plan) throw new IpcException(error ?? $"no layout named '{name}'");
        TermWindow? target = Windows.Focused is { CloseRequested: false } focused ? focused : null;
        for (int i = 0; target is null && i < Windows.Count; i++) if (!Windows[i].CloseRequested) target = Windows[i];
        if (target is null)
        {
            try
            {
                target = owner.CreateWindow(new TermWindow.OpenOptions { Layout = plan, Quiet = true });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                throw new IpcException($"couldn't open a window: {ex.Message}");
            }
        }
        else if (target.OpenLayoutTab(plan) is null) throw new IpcException($"layout {name} couldn't open (see the window's message)");
        target.RequestAttention();
        target.RequestRedraw();
        return new IpcResponse { Ok = true, WindowId = (int)target.Id, PaneId = target.FocusedPaneId };
    }

    private bool SameInstanceConfig(string? configFile, string[]? overrides, string? windowClass)
    {
        if (configFile is null || !string.Equals(Path.GetFullPath(configFile), config.ConfigPath, StringComparison.Ordinal)) return false;
        if (!(overrides ?? []).SequenceEqual(config.Overrides.Select(o => o.Text))) return false;
        return string.Equals(windowClass ?? "", App.WindowClass ?? "", StringComparison.Ordinal);
    }
}
