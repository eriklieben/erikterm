using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>The pane a request wants to read or type into: its id, its agent-team lead (a teammate) and the pane that opened it.</summary>
internal readonly record struct PaneAccessTarget(int Id, int? Lead, int? OpenedBy);

/// <summary>What a request does to the pane it names.</summary>
internal enum PaneAccessKind { Read, Type }

/// <summary>
/// The review erikterm started itself in a pane: the process it started as, and when (Stopwatch.GetTimestamp, taken
/// once the process existed).
/// </summary>
internal readonly record struct ReviewLaunch(int ProcessId, long StartedAt);

/// <summary>
/// remote_control's rules (pure, so testable): which `erikterm cli` requests that read or type into a pane go through
/// at once, and which ask first. The caller is known by its process (Ipc/IpcServer.cs: the socket's peer, matched to a
/// pane by Host/ProcessPanes.PaneOfProcess), never by what the request says about itself.
/// </summary>
internal static class PaneAccessRules
{
    /// <summary>
    /// True: go ahead. Always with remote_control = "full"; else for a pane's own panes (itself, panes it opened, its
    /// agent-team teammates), the review erikterm started itself sending comments to an agent
    /// (<see cref="IsOwnReview"/>), an agent when agents may use other panes, and a pane the user said "Always" for.
    /// Everything else asks.
    /// </summary>
    public static bool Allowed(string mode, bool agentsAllowed, int? from, bool fromAgent, bool fromReview, bool trusted, PaneAccessTarget target)
    {
        if (mode == "full" || fromReview || trusted) return true;
        if (from is { } f && (f == target.Id || target.Lead == f || target.OpenedBy == f)) return true;
        return fromAgent && agentsAllowed;
    }

    /// <summary>
    /// Whether a request comes from the review erikterm started itself. What a process is called proves nothing: any
    /// program can start erikterm's executable with <c>review</c> as its argument, or become it after connecting. So
    /// the caller has to be the very process erikterm started for the review (<paramref name="launch"/>): the pane
    /// still runs it (<paramref name="paneProcess"/>, <paramref name="running"/>), the system names it as the
    /// connection's other end (<paramref name="peer"/>), and the connection was accepted after it started
    /// (<paramref name="connectedAt"/>), so it isn't one an earlier process with the same id left open. On Windows
    /// the review runs under the pane's cmd.exe, so there the other end is the one erikterm that cmd started first,
    /// remembered from the moment the pane was made (<paramref name="peerIsItsTool"/>, Pty.IsStartedProgram). There the
    /// rule is as tight as the system allows and no tighter: a program running as the same user, at the same
    /// integrity level, can change what the user's other programs do (docs/guide/scripting.md).
    /// </summary>
    public static bool IsOwnReview(ReviewLaunch? launch, int paneProcess, bool running, int peer, long connectedAt, bool peerIsItsTool = false) =>
        launch is { ProcessId: > 0 } started && running && peer > 0 && (peer == started.ProcessId || peerIsItsTool)
        && paneProcess == started.ProcessId && connectedAt > started.StartedAt;

    /// <summary>
    /// Whether <paramref name="argv"/> starts erikterm's own review: <paramref name="self"/> (this executable) with
    /// <c>review</c> as its first argument. Only for commands erikterm builds itself (WindowLaunches.SpawnToolTab).
    /// </summary>
    public static bool StartsOwnReview(IReadOnlyList<string> argv, string? self) =>
        self is { Length: > 0 } && argv.Count > 1 && argv[0] == self && argv[1] == "review";

    /// <summary>The question: "claude (pane 3) wants to type into bash (pane 1)".</summary>
    public static string Question(string from, int? fromPane, PaneAccessKind kind, string target, int targetPane) =>
        $"{from}{(fromPane is { } p ? $" (pane {p})" : "")} wants to {(kind == PaneAccessKind.Type ? "type into" : "read")} {target} (pane {targetPane})";

    /// <summary>What would be typed, on one line and short: control characters shown as ␍, ␛ and the like.</summary>
    public static string Preview(string text, int max = 60)
    {
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, max + 1));
        foreach (char c in text)
        {
            if (sb.Length >= max) { sb.Append('…'); break; }
            sb.Append(c switch
            {
                '\r' or '\n' => '⏎',
                '\t' => '⇥',
                '\x1b' => '␛',
                < ' ' or '\x7f' => '·',
                _ => c,
            });
        }
        return "“" + sb + "”";
    }
}

/// <summary>
/// The process-wide half of remote_control: whether agents may use other panes now (remote_control_agents, or the
/// palette's toggle until the setting changes), and the panes the user trusts ("Always for …").
/// </summary>
internal sealed class PaneAccessPolicy
{
    private bool? _agents;          // the palette's choice
    private bool _agentsSetting;    // remote_control_agents when it was made
    private readonly HashSet<int> _trusted = [];

    public bool AgentsAllowed(bool setting)
    {
        if (_agents is { } chosen && setting == _agentsSetting) return chosen;
        _agents = null; // the setting changed since: it wins
        return setting;
    }

    /// <summary>The palette's toggle: the other way round from now, for the running erikterm.</summary>
    public bool ToggleAgents(bool setting)
    {
        bool now = !AgentsAllowed(setting);
        (_agents, _agentsSetting) = (now, setting);
        return now;
    }

    /// <summary>Whether <paramref name="r"/> may use <paramref name="target"/> without a question (<see cref="PaneAccessRules.Allowed"/>).</summary>
    public bool Allows(Config.Settings s, Ipc.IpcRequest r, PaneAccessTarget target) =>
        PaneAccessRules.Allowed(s.RemoteControl, AgentsAllowed(s.RemoteControlAgents), r.FromPaneId, r.FromAgent, r.FromReview,
            r.FromPaneId is { } from && IsTrusted(from), target);

    public bool IsTrusted(int paneId) => _trusted.Contains(paneId);
    public void Trust(int paneId) => _trusted.Add(paneId);
}

/// <summary>
/// remote_control = "ask" in one window: a request that reads or types into one of its panes from somewhere that
/// isn't allowed outright (<see cref="PaneAccessRules.Allowed"/>) waits while the window's bar asks
/// "[Tab 2 · ~/src] python3 wants to type into bash (pane 1) “rm -rf …” [Allow] [Always for python3] [Deny] ✕".
/// The caller gets the request's answer when the user allows it, an error when they deny it (✕ too) or after
/// <see cref="AskMs"/> without an answer.
/// </summary>
internal sealed class WindowPaneAccess(IFeatureWindow window, InfoBar infoBar, PaneAccessPolicy policy)
{
    /// <summary>How long a question waits for an answer before the request is refused.</summary>
    public const int AskMs = 60_000;
    public const int Priority = 60;

    private sealed class Pending(string key, long expires, TaskCompletionSource<IpcResponse> later, Func<IpcResponse> run)
    {
        public readonly string Key = key;
        public readonly long Expires = expires;
        public readonly TaskCompletionSource<IpcResponse> Later = later;
        public readonly Func<IpcResponse> Run = run;
    }

    private readonly List<Pending> _pending = [];
    private static int _next;

    private static long Now => Environment.TickCount64;

    /// <summary>
    /// The request <paramref name="r"/> to read or type into <paramref name="target"/>: <paramref name="run"/>'s answer
    /// now when it is allowed, else a reply that comes once the user has answered.
    /// </summary>
    public IpcResponse Check(IpcRequest r, Pane target, PaneAccessKind kind, Func<IpcResponse> run)
    {
        var pane = new PaneAccessTarget(target.Id, target.Teammate?.LeadId, target.OpenedBy);
        return policy.Allows(window.Settings, r, pane) ? run() : Ask(r, target, kind, run);
    }

    private IpcResponse Ask(IpcRequest r, Pane target, PaneAccessKind kind, Func<IpcResponse> run)
    {
        long now = Now;
        string key = "pane-access:" + Interlocked.Increment(ref _next);
        var later = new TaskCompletionSource<IpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new Pending(key, now + AskMs, later, run);
        _pending.Add(pending);

        string from = r.FromName ?? "A program";
        var buttons = new List<InfoBarButton> { new("Allow", () => Answer(pending, allow: true), primary: false) };
        if (r.FromPaneId is { } fromPane)
            buttons.Add(new InfoBarButton($"Always for {from}", () => { policy.Trust(fromPane); Answer(pending, allow: true); }));
        buttons.Add(new InfoBarButton("Deny", () => Answer(pending, allow: false), primary: true));
        infoBar.Show(new InfoBarMessage
        {
            Key = key,
            Priority = Priority,
            Tone = InfoBarTone.Warning,
            Icon = kind == PaneAccessKind.Type ? Icons.Keyboard : Icons.Eye,
            Label = Where(target),
            Text = PaneAccessRules.Question(from, r.FromPaneId, kind, target.Label, target.Id),
            Detail = kind == PaneAccessKind.Type && r.Text is { Length: > 0 } text ? PaneAccessRules.Preview(text) : null,
            Buttons = [.. buttons],
            Dismissed = () => Answer(pending, allow: false),
        }, window.Theme, now);
        window.Redraw();
        return new IpcResponse { Ok = true, Later = later };
    }

    private void Answer(Pending p, bool allow)
    {
        if (!_pending.Remove(p)) return;
        infoBar.Remove(p.Key, Now);
        IpcResponse response;
        try { response = allow ? p.Run() : IpcResponse.Failure("refused: the user said no (remote_control = \"ask\")"); }
        catch (Exception ex) when (ex is IpcException or IOException or InvalidOperationException)
        {
            response = IpcResponse.Failure(ex.Message);
        }
        p.Later.TrySetResult(response);
        window.Redraw();
    }

    /// <summary>Tick hook: questions nobody answered in time are refused; ones whose caller hung up go away.</summary>
    public void Tick(long now)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var p = _pending[i];
            if (p.Later.Task.IsCompleted) // the caller left (IpcServer cancels it)
            {
                _pending.RemoveAt(i);
                infoBar.Remove(p.Key, now);
                window.Redraw();
            }
            else if (now >= p.Expires)
            {
                _pending.RemoveAt(i);
                infoBar.Remove(p.Key, now);
                p.Later.TrySetResult(IpcResponse.Failure("refused: nobody answered in time (remote_control = \"ask\")"));
                window.Redraw();
            }
        }
    }

    /// <summary>ChromeWakeMs hook: when the soonest question runs out (and now and then, to notice callers leaving).</summary>
    public int WakeMs(long now)
    {
        if (_pending.Count == 0) return int.MaxValue;
        long soonest = long.MaxValue;
        foreach (var p in _pending) soonest = Math.Min(soonest, p.Expires);
        return (int)Math.Clamp(soonest - now, 1, 1000);
    }

    /// <summary>The palette's "Allow Agents to Use Other Panes" (hook from AddCommands).</summary>
    public void AddCommands(List<Command> list)
    {
        if (window.Settings.RemoteControl != "ask") return;
        bool on = policy.AgentsAllowed(window.Settings.RemoteControlAgents);
        list.Add(new Command
        {
            Id = "remote-control-agents", Category = "Agents",
            Title = on ? "Stop Agents Using Other Panes  (now allowed)" : "Allow Agents to Use Other Panes  (now asks)",
            Icon = on ? Icons.Sparkle : Icons.Keyboard,
            Run = () =>
            {
                bool now = policy.ToggleAgents(window.Settings.RemoteControlAgents);
                window.Toast(ToastKind.Info, now ? "Agents may use other panes" : "Agents ask before using other panes",
                    now ? "A coding agent can read and type into any pane, until erikterm restarts" : "Reading or typing into another pane asks you first");
            },
        });
    }

    /// <summary>"Tab 2 · ~/src" (the tab only when there are several).</summary>
    private string Where(Pane pane)
    {
        var tabs = window.Tabs;
        for (int t = 0; t < tabs.Count; t++)
        {
            var layout = ReferenceEquals(tabs.Items[t], tabs.Active) ? window.Layout : tabs.Items[t].Layout;
            if (layout.LeafList.Any(p => ReferenceEquals(p, pane)))
                return NotificationText.Join(window.TabCount > 1 ? $"Tab {t + 1}" : "", WindowAgents<Pane>.PaneDirName(pane));
        }
        return WindowAgents<Pane>.PaneDirName(pane);
    }
}
