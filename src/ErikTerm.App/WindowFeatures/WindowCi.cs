using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.WindowFeatures;

/// <summary>Where <see cref="WindowCi"/> learns what to follow: each pane's repository and branch, and GitHub's PR badge poll.</summary>
internal sealed record CiSources(PaneTracks Tracks, WindowGitHub GitHub);

/// <summary>
/// The corner box's CI part: for each pane whose repository and branch has a pull request, the PR's checks (GitHub
/// through gh, Azure DevOps through az, picked from the remote: <see cref="CiRemote"/>), then after the merge the base
/// branch's build for the merge commit, which the pane keeps following after a checkout until it ends
/// (<see cref="CiFollow"/>). One <see cref="CiTrack"/> per repository + branch, shared by the panes on it; the box reads
/// <see cref="AgentPane.Ci"/> (Ui/CiBox.cs, Agents/WindowAgents.cs).
/// <para>
/// GitHub: a branch's PR is found by WindowGitHub's badge poll (it runs anyway), and only a branch with one gets a track.
/// Azure DevOps: the track looks for an active PR itself. Polling: every 30 s while something runs and the tab is in
/// front, every 3 minutes once settled, three times slower in the background, backing off on errors; within two
/// seconds after a <c>git push</c> in a pane (OSC 133's finished command). Offline keeps the last state, dimmed; signed
/// out drops the part and says once how to sign in.
/// </para>
/// </summary>
internal sealed class WindowCi(IFeatureWindow window, IPaneInput input, BackgroundJobs jobs, CiSources sources, WindowLaunches launches, InfoBar infoBar, Lock gate)
    : ICiActions
{
    // Named as the constructor's parameters were before they became CiSources.
    private readonly PaneTracks tracks = sources.Tracks;
    private readonly WindowGitHub github = sources.GitHub;

    private sealed class Fetch
    {
        public CiResult<CiPr> Pr;
        public CiResult<CiBuild>? Build;
    }

    private readonly Dictionary<string, CiTrack> _tracks = new(StringComparer.Ordinal);
    /// <summary>The track each pane shows (by pane id): kept across a checkout while it follows a build.</summary>
    private readonly Dictionary<int, CiTrack> _byPane = [];
    /// <summary>The last finished command seen in each pane, to notice a push.</summary>
    private readonly Dictionary<int, FinishedCommand> _lastCommand = [];
    private readonly HashSet<CiHost> _hinted = [];
    private readonly List<int> _dead = [];
    private GitHubCi? _gh;
    private AzureDevOpsCi? _az;
    private long _lastScan, _pruneAt;

    /// <summary>After a push, look again this soon: long enough for the host to have registered the new run.</summary>
    /// <summary>The spinner's frame step: about 30 frames for its one turn a second, smooth without redrawing every vsync.</summary>
    public const int SpinFrameMs = 33;

    public const int AfterPushMs = 2_000;

    private static long Now => Environment.TickCount64;

    private GitHubCi Gh => _gh ??= new GitHubCi(Run);
    private AzureDevOpsCi Az => _az ??= new AzureDevOpsCi(Run);

    private static ToolResult Run(IReadOnlyList<string> argv, string? cwd, int timeoutMs) => ToolRunner.Run(argv, cwd, timeoutMs);

    /// <summary>Whether the CI part is on for a host: its setting, git status, and its tool installed.</summary>
    public bool Enabled(CiHost host)
    {
        var s = window.Settings;
        if (!s.GitStatus) return false;
        return host == CiHost.GitHub ? s.GithubStatus && github.Enabled : s.AzureDevopsStatus && ToolRunner.Has("az");
    }

    // ==== Scan ====================================================================================

    /// <summary>
    /// Hook from the integrations' scan (every 250 ms): gives each pane its track, notices pushes, lets time pass for
    /// the phases that leave on their own, and starts the fetches that are due.
    /// </summary>
    public void Scan(long now)
    {
        long elapsed = _lastScan == 0 ? 0 : Math.Min(1000, now - _lastScan);
        _lastScan = now;
        var visible = window.VisiblePanes();
        var tabs = window.Tabs;
        var items = tabs.Items;
        _dead.AddRange(_byPane.Keys.Where(id => window.FindPane(id) is null));
        foreach (int id in _dead) { _byPane.Remove(id); _lastCommand.Remove(id); }
        _dead.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var leaves = (ReferenceEquals(items[i], tabs.Active) ? window.Layout : items[i].Layout).LeafList;
            for (int j = 0; j < leaves.Count; j++) Attach(leaves[j], now, visible.Contains(leaves[j]));
        }
        if (items.Count == 0) foreach (var p in window.Layout.LeafList) Attach(p, now, true);

        foreach (var t in _tracks.Values) TickTrack(t, now, elapsed, visible);
        PublishToPrompt();
        foreach (var t in _tracks.Values.Where(t => t.Watch is not null).ToList()) Drive(t, now);
        Schedule(now, visible);
        if (now >= _pruneAt) { _pruneAt = now + 10_000; Prune(); }
    }

    private void Attach(Pane pane, long now, bool visible)
    {
        var a = pane.Agent;
        var want = Wanted(pane);
        // A pane that follows a merge's build keeps it after a checkout (of the base branch, say) until it ends.
        if (_byPane.TryGetValue(pane.Id, out var had) && !ReferenceEquals(had, want) && Keeps(had)) want = had;
        if (want is null) _byPane.Remove(pane.Id);
        else _byPane[pane.Id] = want;
        if (!ReferenceEquals(a.Ci, want)) Show(a, want, visible);
        Appear(a, want, now, visible);
        if (want is not null) NoticePush(pane, want, now);
    }

    /// <summary>
    /// Hands each branch's pull request checks to the shell prompt (<see cref="Prompt.PromptCiBoard"/>): ✓ ✗ ● for an open
    /// pull request with checks, nothing when it has none, isn't open, or the last fetch failed (stale).
    /// </summary>
    private void PublishToPrompt()
    {
        long at = Environment.TickCount64;
        foreach (var t in _tracks.Values)
            Prompt.PromptCiBoard.Shared.Publish(t.Root, t.Branch, PromptMark(t), at);
    }

    /// <summary>The checks of the track's open pull request as the prompt shows them; null without checks or when stale.</summary>
    private static Prompt.PromptCiMark? PromptMark(CiTrack t)
    {
        if (t.Pr is not { State: CiPrState.Open } pr || t.Stale || CiSummary.Of(pr.Checks) is not { Any: true } summary) return null;
        return summary.Mark switch
        {
            CiMark.Fail => Prompt.PromptCiMark.Fail,
            CiMark.Pass or CiMark.Skipped => Prompt.PromptCiMark.Pass,
            _ => Prompt.PromptCiMark.Running,
        };
    }

    /// <summary>A track a pane keeps when its branch changes: a made-up one, or a merge's build it follows.</summary>
    private bool Keeps(CiTrack had) => had.Fake || (had.Following && Enabled(had.Remote.Host));

    /// <summary>The pane shows <paramref name="want"/> now: its box starts over on the first tab, and a pending send is dropped.</summary>
    private void Show(AgentPane a, CiTrack? want, bool visible)
    {
        a.Ci = want;
        a.CiTab = null;
        a.CiRow = -1;
        if (a.CiSending is not null) a.SetCiSending(null);
        if (visible) window.Redraw();
    }

    /// <summary>Fades the CI part in or out with the track's showing.</summary>
    private void Appear(AgentPane a, CiTrack? want, long now, bool visible)
    {
        bool shows = want is { Shows: true } && (want.Fake || window.Settings.GitStatus);
        float target = shows ? 1 : 0;
#pragma warning disable S1244 // Target only ever holds a value set here.
        if (a.CiAppear.Target != target) { a.CiAppear.Set(target, now, window.Anim * (shows ? 1.2f : 2f)); if (visible) window.Redraw(); }
#pragma warning restore S1244
    }

    /// <summary>The track for the pane's repository and branch, created when there is something to look at; else null.</summary>
    private CiTrack? Wanted(Pane pane)
    {
        if (tracks.Of(pane)?.Repo is not { Root: { } root, Status: { Detached: false } status, Ci: { } remote }) return null;
        if (!Enabled(remote.Host) || !WorktreeList.IsSafeBranch(status.Branch)) return null; // a branch name as git would accept it, before it reaches gh or az
        string key = CiFollow.Key(root, status.Branch);
        if (_tracks.TryGetValue(key, out var t)) return t;
        // GitHub: only a branch the badge's poll found a PR for (it runs anyway); Azure DevOps looks for itself.
        if (remote.Host == CiHost.GitHub && github.StatusFor(root, status.Branch) is not { HasPr: true, PrState: not "CLOSED" }) return null;
        t = new CiTrack { Root = root, Branch = status.Branch, Remote = remote, Provider = remote.Host == CiHost.GitHub ? Gh : Az, Actions = this };
        if (remote.Host == CiHost.GitHub && github.StatusFor(root, status.Branch) is { PrNumber: > 0 } gs)
            t.Pr = new CiPr { Number = gs.PrNumber, Title = gs.PrTitle ?? "", Url = gs.PrUrl, Head = status.Branch }; // until the first fetch
        RefreshPolicy.Request(ref t.State);
        _tracks[key] = t;
        return t;
    }

    /// <summary>A push (or a PR made or merged from the shell) just finished in the pane: look again in two seconds.</summary>
    private void NoticePush(Pane pane, CiTrack t, long now)
    {
        FinishedCommand last;
        lock (gate) last = pane.Term.LastFinishedCommand;
        bool known = _lastCommand.TryGetValue(pane.Id, out var seen);
        if (known && seen.Equals(last)) return;
        _lastCommand[pane.Id] = last;
        if (!known) return; // the first look: what finished before isn't news
        string text;
        lock (gate) text = pane.Term.CommandText(last);
        if (!IsPush(text)) return;
        RefreshPolicy.RequestAt(ref t.State, now + AfterPushMs);
        tracks.ScanSoon();
    }

    /// <summary>Commands after which CI starts or a PR changes: git push, gh pr create|merge, az repos pr create|update.</summary>
    public static bool IsPush(string command)
    {
        var c = command.Trim();
        return c.Contains("git push", StringComparison.Ordinal) || c.Contains("gh pr create", StringComparison.Ordinal)
            || c.Contains("gh pr merge", StringComparison.Ordinal) || c.Contains("az repos pr create", StringComparison.Ordinal)
            || c.Contains("az repos pr update", StringComparison.Ordinal);
    }

    /// <summary>
    /// Time passes for the phases that leave on their own: "main passed" and "merged · no CI" after a while on screen,
    /// a failed build once seen and its box closed.
    /// </summary>
    private void TickTrack(CiTrack t, long now, long elapsed, List<Pane> visible)
    {
        if (!t.Following) return;
        bool shown = false, open = false;
        foreach (var a in visible.Select(p => p.Agent).Where(a => ReferenceEquals(a.Ci, t)))
        {
            shown = true;
            open |= a.BoxExpanded == true;
        }
        int version = t.Version;
        CiFollow.Tick(t, now, elapsed, shown && window.IsFocused, open);
        if (t.Version != version) window.Redraw();
    }

    private void Schedule(long now, List<Pane> visible)
    {
        foreach (var t in _tracks.Values)
        {
            if (t.State.InFlight || !_byPane.ContainsValue(t)) continue;
            // Finished with (closed, or its build followed to the end): only a push looks again.
            if (t.Phase == CiPhase.Done && !t.State.Wanted && t.State.DueAt == 0) continue;
            bool foreground = window.IsFocused && visible.Any(p => ReferenceEquals(p.Agent.Ci, t));
            var timing = CiFollow.Timing(CiFollow.Pending(t) || CiFollow.AwaitingPush(t, now) || CiWatchRules.Pending(t), foreground, FeedsBadge(t, attached: true) && Enabled(CiHost.GitHub));
            if (RefreshPolicy.Due(t.State, now, timing, periodic: true)) Start(t, now, visible);
        }
    }

    private void Start(CiTrack t, long now, List<Pane> visible)
    {
        bool mainTab = visible.Any(p => ReferenceEquals(p.Agent.Ci, t) && p.Agent.BoxExpanded == true && AgentCornerBox.CiTab(p.Agent, t) == 1);
        var plan = CiFollow.Plan(t, mainTab);
        RefreshPolicy.Started(ref t.State, now);
        var provider = t.Provider;
        var q = new CiQuery(t.Root, t.Branch, t.Remote, plan.Pr);
        string baseBranch = t.Pr?.Base ?? "";
        jobs.Run(() =>
        {
            var pr = provider.PullRequest(in q);
            CiResult<CiBuild>? build = null;
            // The base branch's build: after the merge, the merge commit's; else the latest, now that the PR is known.
            var mergeCommit = pr.Value is { State: CiPrState.Merged, MergeCommit: { } m } ? m : plan.MergeCommit;
            string branch = pr.Value?.Base is { Length: > 0 } b ? b : baseBranch;
            if (pr.Outcome == CiOutcome.Ok && branch.Length > 0 && (plan.Build || pr.Value!.State == CiPrState.Merged))
                build = provider.BaseBuild(in q, branch, pr.Value!.State == CiPrState.Merged ? mergeCommit : null, plan.Detailed || pr.Value.State == CiPrState.Merged);
            return new Fetch { Pr = pr, Build = build };
        }, r => Done(t, r));
    }

    private void Done(CiTrack t, Fetch? r)
    {
        long now = Now;
        var outcome = OutcomeOf(r);
        RefreshPolicy.Completed(ref t.State, now, outcome switch
        {
            CiOutcome.Ok or CiOutcome.NotFound => RefreshOutcome.Ok,
            CiOutcome.TimedOut => RefreshOutcome.TimedOut,
            CiOutcome.RateLimited => RefreshOutcome.RateLimited,
            _ => RefreshOutcome.Failed,
        }, RefreshTiming.Ci);
        if (r is null) return;
        if (outcome is CiOutcome.SignedOut or CiOutcome.NoExtension) Hint(t, outcome);
        int version = t.Version;
        if (r.Pr.Value?.Badge is { } badge) github.Feed(t.Root, t.Branch, t.Remote.Slug ?? "", badge); // the tab badge's status, from the same gh call
        var ev = CiFollow.Apply(t, r.Pr, r.Build, now, DateTimeOffset.UtcNow);
        if (ev != CiEvent.None) Announce(t, ev);
        Drive(t, now);
        if (t.Version != version) window.Redraw();
    }

    /// <summary>How a fetch went: the PR's answer, or when that was fine, the build's.</summary>
    private static CiOutcome OutcomeOf(Fetch? r)
    {
        if (r is null) return CiOutcome.Failed;
        if (r.Pr.Outcome is not (CiOutcome.Ok or CiOutcome.NotFound)) return r.Pr.Outcome;
        return r.Build?.Outcome ?? CiOutcome.Ok;
    }

    /// <summary>WindowGitHub.FedElsewhere: a GitHub track a pane shows, still polling, fetches the PR for the badge.</summary>
    public bool FeedsBadge(string root, string branch) =>
        _tracks.TryGetValue(CiFollow.Key(root, branch), out var t) && Enabled(CiHost.GitHub) && FeedsBadge(t, _byPane.ContainsValue(t));

    /// <summary>
    /// Whether a track's fetches bring the badge's status: a GitHub PR a pane shows, not finished with (a closed PR, or
    /// a merge's build followed to the end, isn't polled any more; the badge then polls for itself again).
    /// </summary>
    public static bool FeedsBadge(CiTrack t, bool attached) =>
        attached && !t.Fake && t.Remote.Host == CiHost.GitHub && t.Shows && t.Phase != CiPhase.Done;

    /// <summary>Once per host: how to sign in (or add az's extension), since the CI part can't show without it.</summary>
    private void Hint(CiTrack t, CiOutcome outcome)
    {
        if (!_hinted.Add(t.Provider.Host)) return;
        string host = t.Provider.Host == CiHost.GitHub ? "GitHub" : "Azure DevOps";
        string how = outcome == CiOutcome.NoExtension ? "az extension add --name azure-devops" : t.Provider.LoginHint;
        window.Toast(ToastKind.Info, $"{host} CI needs a sign-in", $"Run {how} to see checks in the corner box");
    }

    /// <summary>"main passed" / "main failed" (and an Azure DevOps PR's checks ending; gh's have WindowGitHub's toast), when you're looking elsewhere.</summary>
    private void Announce(CiTrack t, CiEvent ev)
    {
        if (ev is CiEvent.ChecksPassed or CiEvent.ChecksFailed && (t.Provider.Host == CiHost.GitHub || t.Watch is not null)) return;
        if (!LookingElsewhere(t)) return;
        var pr = t.Pr!;
        string number = t.Provider.PrPrefix + pr.Number;
        string baseName = pr.Base.Length > 0 ? pr.Base : "main";
        bool pass = ev is CiEvent.MainPassed or CiEvent.ChecksPassed;
        string title = AnnounceTitle(ev, baseName);
        string? url = ev is CiEvent.MainPassed or CiEvent.MainFailed ? t.Base?.Url : pr.Url;
        Action? open = url is null ? null : () => OpenUrl(url);
        string detail = $"{number} {pr.Title}";
        if (!pass && SendAction(t) is { } send) ToastWithSend(title, detail, open, send);
        else window.ToastWithAction(pass ? ToastKind.Success : ToastKind.Error, title, detail, "Open", open);
        window.Redraw();
    }

    internal static string AnnounceTitle(CiEvent ev, string baseName) => ev switch
    {
        CiEvent.MainPassed => $"{baseName} passed",
        CiEvent.MainFailed => $"{baseName} failed",
        CiEvent.ChecksPassed => "CI passed",
        _ => "CI failed",
    };

    /// <summary>A failure's toast with the send button, and Open when there's a link.</summary>
    private void ToastWithSend(string title, string detail, Action? open, Action send)
    {
        if (open is null) window.ToastWithAction(ToastKind.Error, title, detail, SendLabel, send);
        else window.ToastWithActions(ToastKind.Error, title, detail, ("Open", open), (SendLabel, send));
    }

    /// <summary>The window is in the background, or the focused pane doesn't show this track.</summary>
    private bool LookingElsewhere(CiTrack t) => !window.IsFocused || !ReferenceEquals(window.Focused.Agent.Ci, t);

    /// <summary>Forgets tracks no pane shows any more.</summary>
    private void Prune()
    {
        var used = new HashSet<CiTrack>(_byPane.Values);
        foreach (var key in _tracks.Where(kv => !used.Contains(kv.Value) && !kv.Value.State.InFlight).Select(kv => kv.Key).ToList()) _tracks.Remove(key);
    }

    /// <summary>Whether every pane's box is hidden (agent_status_box = "hidden", or Show or Hide): set by the window.</summary>
    public Func<bool> BoxesHidden { get; set; } = static () => false;

    /// <summary>
    /// A ring spinner turns in a box on screen: the window then redraws <see cref="SpinFrameMs"/> apart while it has
    /// focus. Never with animations off (the ring stands still) or the boxes hidden; only panes of the tab in front count.
    /// </summary>
    public bool Spins()
    {
        if (window.Settings.AnimationDurationMs <= 0 || BoxesHidden()) return false;
        foreach (var p in window.VisiblePanes())
            if (p.Agent.Ci is { Shows: true } t && (CiFollow.Pending(t) || t.Base?.Mark == CiMark.Running)) return true;
        return false;
    }

    // ==== Actions (the box's keys and clicks) =====================================================

    public void OpenLog(CiTrack track, CiRow row)
    {
        Seen(track);
        if (track.Provider.LogCommand(row) is { } argv) launches.SplitRun(track.Root, Held(argv));
        else OpenBrowser(track, row.Url ?? track.Base?.Url ?? track.Pr?.Url);
    }

    public void OpenBrowser(CiTrack track, string? url)
    {
        Seen(track);
        if (url is not null) OpenUrl(url);
    }

    public void StopFollowing(CiTrack track)
    {
        CiFollow.Stop(track, Now);
        window.Redraw();
    }

    public void Seen(CiTrack track)
    {
        if (track.Phase == CiPhase.MainFailed) track.Seen = true;
    }

    // ==== Failures to the agent ===================================================================

    /// <summary>The CI failed toast's button that sends the failures to the pane's agent.</summary>
    public const string SendLabel = "Send to agent";

    /// <summary>Opens the pane's box with the keyboard on it (WindowAgents.ExpandBox): set by the window.</summary>
    public Action<Pane> ExpandBox { get; set; } = static _ => { };

    /// <summary>Shows the pane, switching tabs if needed (WindowAgents.JumpToPane): set by the window.</summary>
    public Func<Pane, bool> JumpTo { get; set; } = static _ => false;

    public void SendFailures(CiTrack track, AgentPane agent, IReadOnlyList<CiRow> rows, int tab)
    {
        if (rows.Count == 0) return;
        Seen(track);
        var send = new CiSend { Track = track, Rows = rows, Tab = tab };
        agent.SetCiSending(send);
        var provider = track.Provider;
        var q = new CiQuery(track.Root, track.Branch, track.Remote, track.Pr?.Number ?? 0);
        jobs.Run(() => provider.FailureLogs(in q, rows), logs => Ready(agent, send, logs), wakeLoop: true); // the user waits for the question
        window.Redraw();
    }

    /// <summary>The logs are read: the message, and the question in the box (unless it was dropped meanwhile).</summary>
    private void Ready(AgentPane a, CiSend send, CiFailureLogs? logs)
    {
        if (!ReferenceEquals(a.CiSending, send)) return;
        logs ??= CiFailureLogs.LinksOnly(send.Rows, "The logs couldn't be read: those are names and links only.");
        send.Message = CiFailures.Message(send.Track, send.Tab, send.Rows, logs);
        send.Lines = CiFailures.LineCount(send.Message);
        send.Note = logs.Note;
        send.Stage = CiSendStage.Confirm;
        a.SetCiSending(send);
        window.Redraw();
    }

    public void ConfirmSend(CiTrack track, AgentPane agent)
    {
        if (agent.CiSending is not { Stage: CiSendStage.Confirm } send) return;
        if (PaneOf(agent) is not { } pane || pane.Exited || agent.Definition is not { } definition)
        {
            agent.SetCiSending(null);
            window.Toast(ToastKind.Info, "No coding agent to send to", "The pane no longer runs one");
            return;
        }
        if (AgentSend.AwaitsAnswer(agent.Tracker.State, agent.Tracker.Source, agent.Heuristic.State))
        {
            window.Toast(ToastKind.Info, $"{definition.Name} is waiting for an answer", "Answer it there first, then send again");
            return;
        }
        bool bracketed;
        lock (gate) bracketed = pane.Term.BracketedPaste;
        var (payload, _) = AgentSend.Payload(send.Message, bracketed, window.Settings.PasteSanitize, submit: true);
        if (payload.Length > 0) input.SendInput(pane, payload);
        agent.SetCiSending(null);
        agent.BoxExpanded = false;
        agent.BoxFocused = false;
        track.AwaitPushUntil = Now + CiFailures.AwaitPushMs;
        window.Toast(ToastKind.Success, $"Sent CI failures to {definition.Name}", Counted.Of(send.Lines, "line"));
        window.Redraw();
    }

    /// <summary>The pane in this window whose agent state is <paramref name="a"/>.</summary>
    private Pane? PaneOf(AgentPane a)
    {
        if (ReferenceEquals(window.Focused.Agent, a)) return window.Focused;
        for (int i = 0; i < window.TabCount; i++)
            if (window.TabLayout(i).LeafList.FirstOrDefault(p => ReferenceEquals(p.Agent, a)) is { } found) return found;
        return null;
    }

    /// <summary>
    /// The palette's and the toast's way in: shows the pane, opens its box on the tab with the failures and starts the
    /// send there. False when the pane has no agent or nothing failed.
    /// </summary>
    public bool StartSend(Pane pane)
    {
        var a = pane.Agent;
        if (pane.Exited || a.Definition is null || a.Ci is not { } t || CiFailures.FailedTab(t) is not (>= 0 and var tab)) return false;
        if (!ReferenceEquals(window.Focused, pane)) JumpTo(pane);
        a.CiTab = tab;
        a.CiRow = -1;
        ExpandBox(pane);
        a.BoxFocused = true;
        SendFailures(t, a, CiFailures.Rows(t, tab, null), tab);
        return true;
    }

    /// <summary>The toast's "Send to agent": for a pane showing the track whose agent can take it, else null.</summary>
    private Action? SendAction(CiTrack t)
    {
        foreach (var (id, shown) in _byPane)
        {
            if (!ReferenceEquals(shown, t) || window.FindPane(id) is not { Exited: false, Agent.Definition: not null } pane) continue;
            return () => StartSend(pane);
        }
        return null;
    }

    /// <summary>
    /// WindowGitHub's "CI failed" toast: the send button's action for the branch's track, or null. The track may not
    /// have the failed checks yet (the toast comes from the same answer, a moment before the track takes it), so what
    /// failed is looked at when the button is clicked.
    /// </summary>
    public Action? SendAction(string root, string branch) =>
        _tracks.TryGetValue(CiFollow.Key(root, branch), out var t) ? SendAction(t) : null;

    /// <summary>Only https links to GitHub or Azure DevOps go to the browser.</summary>
    private void OpenUrl(string url)
    {
        if (!IsCiUrl(url)) return;
        Clipboard.OpenLink(window, url);
    }

    public static bool IsCiUrl(string url) => GitHubParser.IsGitHubUrl(url)
        || (url.Length < 2048 && !url.AsSpan().ContainsAny(" \0\n\r\t\"'<>`") && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https"
            && (u.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase)));

    /// <summary>argv that runs <paramref name="argv"/> and waits for Enter, so a log that prints and exits stays readable.</summary>
    private static string[] Held(string[] argv) =>
        ["sh", "-c", "\"$@\"; s=$?; printf '\\n\\033[2m[exit %s · press Enter to close]\\033[0m' \"$s\"; read -r _", "sh", .. argv];

    // ==== Watch PR Until Merged ===================================================================

    /// <summary>The key of the watch's question in the info bar.</summary>
    public const string WatchKey = "ci-watch";

    /// <summary>How a PR will merge, or why it can't be watched (<see cref="ICiProvider.MergeHow"/>).</summary>
    private sealed record MergePlan(CiMergeHow? How, string? Error);

    public void ToggleWatch(CiTrack track, AgentPane agent)
    {
        if (track.Watch is not null) StopWatch(track, $"Stopped watching {track.Provider.PrPrefix}{track.Pr?.Number}", null);
        else if (PaneOf(agent) is { } pane) StartWatch(pane);
    }

    /// <summary>
    /// The palette's and w's way in: works out how the PR merges (GitHub's <c>auto</c> asks gh), then asks in the info
    /// bar, showing the merge command. False when the pane's PR isn't open or is watched already.
    /// </summary>
    public bool StartWatch(Pane pane)
    {
        if (pane.Agent.Ci is not { Shows: true, Phase: CiPhase.Open, Pr: { } pr, Watch: null } t) return false;
        var provider = t.Provider;
        var q = new CiQuery(t.Root, t.Branch, t.Remote, pr.Number);
        var setting = window.Settings.PrMergeMethod;
        jobs.Run(() => new MergePlan(provider.MergeHow(in q, setting, out string? error), error), plan => AskWatch(pane, t, plan), wakeLoop: true);
        return true;
    }

    /// <summary>The question: the merge command, who fixes failures and how often, and that it runs only while erikterm does.</summary>
    private void AskWatch(Pane pane, CiTrack t, MergePlan? plan)
    {
        if (t.Pr is not { } pr || t.Phase != CiPhase.Open || t.Watch is not null) return;
        string number = t.Provider.PrPrefix + pr.Number;
        if (plan?.How is not { } how)
        {
            window.Toast(ToastKind.Error, $"Can't watch {number}", plan?.Error ?? "The merge method couldn't be worked out");
            return;
        }
        var q = new CiQuery(t.Root, t.Branch, t.Remote, pr.Number);
        string command = CiWatchRules.CommandText(t.Provider.MergeArgv(in q, pr.Number, how, "0000000"));
        string? agentName = pane.Exited ? null : pane.Agent.Definition?.Name;
        int rounds = window.Settings.PrWatchFixRounds;
        string host = t.Provider.Host == CiHost.GitHub ? "GitHub" : "Azure DevOps";
        string fixes = agentName is null || rounds == 0
            ? "Failed checks stop the watch."
            : $"Failed checks and merge conflicts go to {agentName}, up to {Counted.Of(rounds, "time")}.";
        infoBar.Show(new InfoBarMessage
        {
            Key = WatchKey,
            Priority = 5,
            Tone = InfoBarTone.Accent,
            Icon = RepoBadge.PullRequestIcon,
            Label = number,
            Text = $"Watch {number} until it merges?",
            Detail = $"{fixes} When the checks pass and {host} allows the merge, erikterm runs: {command}. Only while erikterm runs.",
            Buttons =
            [
                new InfoBarButton("Watch and Merge", () => Arm(pane, t, how), primary: true),
                new InfoBarButton("Cancel", () => infoBar.Remove(WatchKey, Now)),
            ],
            Dismissed = () => infoBar.Remove(WatchKey, Now),
        }, window.Theme, Now);
        window.Redraw();
    }

    private void Arm(Pane pane, CiTrack t, CiMergeHow how)
    {
        long now = Now;
        infoBar.Remove(WatchKey, now);
        if (t.Pr is not { } pr || t.Phase != CiPhase.Open || t.Watch is not null) return;
        var w = new CiWatch
        {
            PaneId = pane.Id,
            AgentName = pane.Agent.Definition?.Name ?? "the agent",
            How = how,
            MaxRounds = Math.Max(0, window.Settings.PrWatchFixRounds), // without an agent, a failure stops it and says so
        };
        CiWatchRules.Started(w, pr, now);
        t.Watch = w;
        t.Version++;
        t.State.BlockedUntil = 0;
        RefreshPolicy.RequestAt(ref t.State, now);
        tracks.ScanSoon();
        window.Redraw();
    }

    /// <summary>Stops the watch: <paramref name="reason"/> null when you stopped it, else why it stopped (an error toast).</summary>
    public void StopWatch(CiTrack t, string title, string? reason)
    {
        if (t.Watch is null) return;
        t.Watch = null;
        t.Version++;
        if (reason is null) window.Toast(ToastKind.Info, title, null);
        else window.ToastWithAction(ToastKind.Error, title, reason, "Open", t.Pr?.Url is { } url ? () => OpenUrl(url) : null);
        window.Redraw();
    }

    /// <summary>The pane's agent as the watch sees it: there, and between turns with no question open and no send pending.</summary>
    private CiWatchAgent AgentOf(CiWatch w, out Pane? pane)
    {
        pane = window.FindPane(w.PaneId);
        if (pane is not { Exited: false, Agent: { Definition: not null } a }) return new CiWatchAgent(false, false);
        bool idle = a.State is not (AgentState.Working or AgentState.Waiting) && a.CiSending is null
            && !AgentSend.AwaitsAnswer(a.Tracker.State, a.Tracker.Source, a.Heuristic.State);
        return new CiWatchAgent(true, idle);
    }

    /// <summary>One step of the watch: the rules say what's next (<see cref="CiWatchRules.Next"/>), this does it.</summary>
    private void Drive(CiTrack t, long now)
    {
        if (t.Watch is not { } w) return;
        var step = CiWatchRules.Next(t, w, AgentOf(w, out var pane), now);
        if (w.Status != step.Text)
        {
            w.Status = step.Text;
            t.Version++;
            window.Redraw();
        }
        string number = t.Provider.PrPrefix + (t.Pr?.Number ?? 0);
        switch (step.Action)
        {
            case CiWatchAction.SendFailures: SendRound(t, w, pane!, update: false); break;
            case CiWatchAction.SendUpdate: SendRound(t, w, pane!, update: true); break;
            case CiWatchAction.Merge: RunMerge(t, w); break;
            case CiWatchAction.Merged:
                t.Watch = null;
                t.Version++;
                window.Toast(ToastKind.Success, $"Merged {number}", t.Pr?.Title);
                window.Redraw();
                break;
            case CiWatchAction.Stop: StopWatch(t, $"Stopped watching {number}", step.Text); break;
        }
    }

    /// <summary>A fix round: the failed checks' logs (read first, in the background) or the update request, to the agent.</summary>
    private void SendRound(CiTrack t, CiWatch w, Pane pane, bool update)
    {
        if (update)
        {
            Deliver(t, w, pane, CiWatchRules.UpdateMessage(t), "the update request");
            return;
        }
        var rows = CiFailures.Rows(t, 0, null);
        var provider = t.Provider;
        var q = new CiQuery(t.Root, t.Branch, t.Remote, t.Pr?.Number ?? 0);
        w.Busy = true;
        w.Status = "reading the failed logs";
        t.Version++;
        jobs.Run(() => provider.FailureLogs(in q, rows), logs =>
        {
            w.Busy = false;
            if (!ReferenceEquals(t.Watch, w)) return;
            logs ??= CiFailureLogs.LinksOnly(rows, "The logs couldn't be read: those are names and links only.");
            Deliver(t, w, pane, CiFailures.Message(t, 0, rows, logs), "CI failures");
        }, wakeLoop: true);
    }

    /// <summary>Types the message into the agent and submits it, unless it got busy meanwhile (the next step tries again).</summary>
    private void Deliver(CiTrack t, CiWatch w, Pane pane, string message, string what)
    {
        if (t.Pr is not { } pr || !AgentOf(w, out var current).Idle || !ReferenceEquals(current, pane)) return;
        bool bracketed;
        lock (gate) bracketed = pane.Term.BracketedPaste;
        var (payload, _) = AgentSend.Payload(message, bracketed, window.Settings.PasteSanitize, submit: true);
        if (payload.Length == 0) return;
        input.SendInput(pane, payload);
        long at = Now;
        CiWatchRules.Sent(w, pr, at);
        t.AwaitPushUntil = at + CiFailures.AwaitPushMs;
        w.Status = $"{w.AgentName} is fixing · {CiWatchRules.Round(w)}";
        t.Version++;
        window.Toast(ToastKind.Info, $"Sent {what} to {w.AgentName}", $"{t.Provider.PrPrefix}{pr.Number}, {CiWatchRules.Round(w)}");
        window.Redraw();
    }

    /// <summary>Runs the merge command in the background; when it worked, looks again soon so the box follows the build.</summary>
    private void RunMerge(CiTrack t, CiWatch w)
    {
        if (t.Pr is not { } pr) return;
        var provider = t.Provider;
        var q = new CiQuery(t.Root, t.Branch, t.Remote, pr.Number);
        var argv = provider.MergeArgv(in q, pr.Number, w.How, pr.HeadCommit);
        string number = provider.PrPrefix + pr.Number;
        w.Busy = true;
        w.Status = "merging…";
        t.Version++;
        jobs.Run(() => new MergePlan(null, provider.Merge(in q, argv)), r =>
        {
            w.Busy = false;
            if (!ReferenceEquals(t.Watch, w)) return;
            if (r?.Error is { } error)
            {
                StopWatch(t, $"{number} didn't merge", error);
                return;
            }
            w.MergeSent = true;
            t.Version++;
            RefreshPolicy.RequestAt(ref t.State, Now + AfterPushMs);
            tracks.ScanSoon();
            window.Redraw();
        }, wakeLoop: true);
    }

    // ==== Palette ================================================================================

    /// <summary>Palette hook: CI entries for the focused pane's PR.</summary>
    public void AddCommands(List<Command> list)
    {
        if (window.Focused.Agent.Ci is not { Shows: true } t) return;
        var pr = t.Pr!;
        string number = t.Provider.PrPrefix + pr.Number;
        void Add(string id, string title, int icon, Action run) =>
            list.Add(new Command { Id = "ci:" + id, Category = "CI", Title = title, Icon = icon, Run = run });
        if (pr.Url is { } url) Add("open-pr", $"Open PR {number} in Browser", RepoBadge.PullRequestIcon, () => OpenBrowser(t, url));
        if (t.Base?.Url is { } buildUrl) Add("open-build", $"Open the {t.Base.Branch} Build in Browser", Icons.Refresh, () => OpenBrowser(t, buildUrl));
        if (t.Following) Add("stop", "Stop Following the Build", Icons.Eye, () => StopFollowing(t));
        var focused = window.Focused;
        if (focused.Agent.Definition is not null && !focused.Exited && CiFailures.FailedTab(t) >= 0)
            Add("send-failures", "Send Failures to Agent", Icons.Send, () => StartSend(focused));
        if (t.Watch is not null) Add("unwatch", $"Stop Watching PR {number}", Icons.Eye, () => StopWatch(t, $"Stopped watching {number}", null));
        else if (t.Phase == CiPhase.Open) Add("watch", $"Watch PR {number} Until Merged…", Icons.Eye, () => StartWatch(focused));
        Add("refresh", "Refresh CI", Icons.Refresh, () => { t.State.BlockedUntil = 0; RefreshPolicy.RequestAt(ref t.State, Now); tracks.ScanSoon(); });
    }

    // ==== Made-up states, for screenshots ===========================================================

    /// <summary>
    /// Debug script step <c>cifake:STATE</c>: puts a made-up CI state on the focused pane, never fetched (see
    /// <see cref="CiFakes"/> for the states). <c>cifake:off</c> takes it away.
    /// </summary>
    public bool RunScriptStep(string kind, string arg)
    {
        if (kind != "cifake") return false;
        var pane = window.Focused;
        if (arg == "off")
        {
            _byPane.Remove(pane.Id);
            pane.Agent.Ci = null;
            window.Redraw();
            return true;
        }
        if (CiFakes.Make(arg, DateTimeOffset.UtcNow) is not { } fake) return true;
        long now = Now;
        fake.Actions = this;
        fake.Fake = true;
        fake.State.Ever = true;
        fake.State.InFlight = true; // never fetched
        fake.PhaseAt = now;
        fake.Version++;
        string key = "fake\n" + pane.Id;
        _tracks[key] = fake;
        _byPane[pane.Id] = fake;
        pane.Agent.Ci = fake;
        pane.Agent.CiTab = null;
        pane.Agent.CiRow = -1;
        pane.Agent.CiAppear.Set(1, now, 0);
        window.Redraw();
        return true;
    }
}
