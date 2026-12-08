namespace ErikTerm.App.Integrations.Ci;

/// <summary>
/// Where a branch's CI part is: no PR (nothing shows), the PR open, merged and looking for the base branch's build,
/// following that build, merged without a build, or finished with.
/// </summary>
internal enum CiPhase : byte
{
    /// <summary>No pull request (or none known yet): no CI part.</summary>
    None,
    /// <summary>The PR is open: its checks.</summary>
    Open,
    /// <summary>The PR merged: looking for the build the merge started on the base branch.</summary>
    Merged,
    /// <summary>Following the base branch's build for the merge commit.</summary>
    MainRunning,
    /// <summary>That build passed: shown a moment, then the CI part leaves.</summary>
    MainPassed,
    /// <summary>That build failed: shown until the user has looked at it.</summary>
    MainFailed,
    /// <summary>Merged, and no build turned up (a [skip ci] merge): "merged · no CI", then it leaves.</summary>
    NoCi,
    /// <summary>The PR was closed without merging, or following ended: no CI part until the branch gets a new PR.</summary>
    Done,
}

/// <summary>What a fetch changed that the user should hear about.</summary>
internal enum CiEvent : byte { None, ChecksPassed, ChecksFailed, MainPassed, MainFailed }

/// <summary>What WindowCi offers the box: the keys and clicks on the CI part run these.</summary>
internal interface ICiActions
{
    /// <summary>The row's log in a split (gh), else the row in the browser.</summary>
    void OpenLog(CiTrack track, CiRow row);
    /// <summary>The PR, the build or a row in the browser.</summary>
    void OpenBrowser(CiTrack track, string? url);
    /// <summary>x: stop following the base branch's build.</summary>
    void StopFollowing(CiTrack track);
    /// <summary>The user opened the box on it: a failed build may leave once the box closes.</summary>
    void Seen(CiTrack track);
    /// <summary>s: reads the failed <paramref name="rows"/>' logs for the pane's agent, then asks (<see cref="CiSend"/>).</summary>
    void SendFailures(CiTrack track, Panes.AgentPane agent, IReadOnlyList<CiRow> rows, int tab);
    /// <summary>Enter on the question: the message goes to the pane's agent and the box collapses.</summary>
    void ConfirmSend(CiTrack track, Panes.AgentPane agent);
    /// <summary>w: starts Watch PR Until Merged (after a yes to its merge command), or stops it.</summary>
    void ToggleWatch(CiTrack track, Panes.AgentPane agent);
}

/// <summary>
/// A repository + branch's CI (shared by the panes on it). After a merge, the panes that showed it keep it while it
/// follows the base branch's build, even after a checkout of that branch (WindowCi).
/// </summary>
internal sealed class CiTrack
{
    public required string Root, Branch;
    public required CiRemote Remote;
    public required ICiProvider Provider;
    public ICiActions? Actions;
    public RefreshState State;
    public CiPr? Pr;
    public CiBuild? Base;
    public CiPhase Phase;
    /// <summary>When <see cref="Phase"/> last changed (Environment.TickCount64).</summary>
    public long PhaseAt;
    /// <summary>How long the CI part has been on screen in this phase (MainPassed and NoCi leave after a while of it).</summary>
    public long ShownMs;
    /// <summary>The last fetch failed this way (Ok when it worked): offline keeps the last state, dimmed.</summary>
    public CiOutcome Error;
    /// <summary>When the shown state was fetched (wall clock, for "updated 12 s ago").</summary>
    public DateTimeOffset FetchedAt;
    /// <summary>The user opened the box (or a log) on a failed build: it leaves once the box closes.</summary>
    public bool Seen;
    /// <summary>A made-up state for screenshots (WindowCi's cifake step): never fetched.</summary>
    public bool Fake;
    /// <summary>Bumped on every change the box shows.</summary>
    public int Version;
    /// <summary>Its failures went to an agent: until then (Environment.TickCount64), poll as if running, for the agent's push.</summary>
    public long AwaitPushUntil;
    /// <summary>Watch PR Until Merged is on (<see cref="CiWatchRules"/>): null when not.</summary>
    public CiWatch? Watch;

    public string Key => CiFollow.Key(Root, Branch);

    /// <summary>Following the base branch's build after a merge: the panes keep it across a checkout.</summary>
    public bool Following => Phase is CiPhase.Merged or CiPhase.MainRunning or CiPhase.MainPassed or CiPhase.MainFailed or CiPhase.NoCi;

    /// <summary>Whether the box has a CI part for it.</summary>
    public bool Shows => Pr is not null && Phase is not (CiPhase.None or CiPhase.Done);

    /// <summary>Stale: the last fetch failed (offline), so what shows is dimmed, with its age.</summary>
    public bool Stale => Error is CiOutcome.Offline or CiOutcome.TimedOut or CiOutcome.Failed or CiOutcome.RateLimited;
}

/// <summary>What the collapsed box shows for the CI part: a mark (none: just the PR), the text, a dimmer tail, and the red tint.</summary>
internal readonly record struct CiCollapsed(CiMark? Mark, string Text, string Dim, bool Red);

/// <summary>
/// The rules of the CI part, as pure functions on a <see cref="CiTrack"/>: what a fetch's answers do to it (and which
/// toast they ask for), how often to poll, which tab opens, and what the collapsed box says.
/// </summary>
internal static class CiFollow
{
    /// <summary>A merged PR seen for the first time counts as just merged for this long (the box follows its build).</summary>
    public const long JustMergedMs = 60 * 60_000;
    /// <summary>After a merge, how long to look for the base branch's build before saying "merged · no CI".</summary>
    public const long NoCiAfterMs = 3 * 60_000;
    /// <summary>How long "main passed" stays on screen before the CI part leaves.</summary>
    public const long PassedShownMs = 8_000;
    /// <summary>How long "merged · no CI" stays on screen.</summary>
    public const long NoCiShownMs = 20_000;

    public static string Key(string root, string branch) => root + "\n" + branch;

    /// <summary>
    /// Applies a fetch: the PR's answer, and the base build's (null when it wasn't asked for). Returns the event worth a
    /// toast, if any. A failed fetch keeps what was there and marks it stale; signed out drops the CI part.
    /// </summary>
    public static CiEvent Apply(CiTrack t, CiResult<CiPr> pr, CiResult<CiBuild>? build, long now, DateTimeOffset wall)
    {
        var before = (t.Phase, Summary: t.Pr is { } p0 ? CiSummary.Of(p0.Checks) : default);
        bool changed = false;
        var error = ErrorOf(pr, build);
        if (error != t.Error) { t.Error = error; changed = true; }
        changed |= ApplyPr(t, pr, now, wall);
        if (build is { } br) changed |= ApplyBuild(t, br, now, wall);
        if (t.Phase == CiPhase.Merged && now - t.PhaseAt >= NoCiAfterMs && t.Base is null) { SetPhase(t, CiPhase.NoCi, now); changed = true; }
        if (changed) t.Version++;
        return EventFor(before.Phase, before.Summary, t);
    }

    /// <summary>The error to show: the PR's answer when it failed, else the build's (none when both were fine).</summary>
    internal static CiOutcome ErrorOf(CiResult<CiPr> pr, CiResult<CiBuild>? build)
    {
        if (pr.Outcome is not (CiOutcome.Ok or CiOutcome.NotFound)) return pr.Outcome;
        return build?.Outcome is { } b and not (CiOutcome.Ok or CiOutcome.NotFound) ? b : CiOutcome.Ok;
    }

    /// <summary>Takes the PR's answer: the PR and its phase, or none when it's gone or signed out. True when that changed anything.</summary>
    private static bool ApplyPr(CiTrack t, CiResult<CiPr> pr, long now, DateTimeOffset wall)
    {
        bool changed = false;
        switch (pr.Outcome)
        {
            case CiOutcome.Ok:
                var value = pr.Value!;
                if (!value.Equivalent(t.Pr)) changed = true;
                t.Pr = value;
                t.FetchedAt = wall;
                changed |= PhaseFromPr(t, value, now, wall);
                break;
            case CiOutcome.NotFound when !t.Following:
                if (t.Pr is not null || t.Phase != CiPhase.None) changed = true;
                t.Pr = null;
                t.Base = null;
                SetPhase(t, CiPhase.None, now);
                break;
            case CiOutcome.SignedOut:
                if (t.Pr is not null) changed = true;
                t.Pr = null;
                t.Base = null;
                SetPhase(t, CiPhase.None, now);
                break;
        }
        return changed;
    }

    private static bool PhaseFromPr(CiTrack t, CiPr pr, long now, DateTimeOffset wall)
    {
        var old = t.Phase;
        switch (pr.State)
        {
            case CiPrState.Open:
                if (old != CiPhase.Open) { t.Base = null; t.Seen = false; SetPhase(t, CiPhase.Open, now); }
                break;
            case CiPrState.Merged when !t.Following && old != CiPhase.Done:
                // Seen open and now merged, or merged a moment ago: follow its build. An old merge: nothing to show.
                bool fresh = old == CiPhase.Open || (pr.MergedAt is { } at && wall - at < TimeSpan.FromMilliseconds(JustMergedMs));
                t.Base = null;
                SetPhase(t, fresh ? CiPhase.Merged : CiPhase.Done, now);
                break;
            case CiPrState.Closed:
                SetPhase(t, CiPhase.Done, now);
                break;
        }
        return t.Phase != old;
    }

    private static bool ApplyBuild(CiTrack t, CiResult<CiBuild> br, long now, DateTimeOffset wall)
    {
        var old = (t.Phase, t.Base);
        if (br.Outcome == CiOutcome.Ok)
        {
            var b = br.Value!;
            if (!b.Equivalent(t.Base)) t.Base = b;
            t.FetchedAt = wall;
            FollowBuild(t, b, now);
        }
        else if (br.Outcome == CiOutcome.NotFound && t.Phase is CiPhase.Open) t.Base = null;
        return old.Phase != t.Phase || !ReferenceEquals(old.Base, t.Base);
    }

    /// <summary>After a merge, the phase follows the base build's mark.</summary>
    private static void FollowBuild(CiTrack t, CiBuild b, long now)
    {
        if (t.Phase is not (CiPhase.Merged or CiPhase.MainRunning or CiPhase.MainPassed or CiPhase.MainFailed or CiPhase.NoCi)) return;
        var next = b.Mark switch { CiMark.Fail => CiPhase.MainFailed, CiMark.Pass or CiMark.Skipped => CiPhase.MainPassed, _ => CiPhase.MainRunning };
        if (next != t.Phase) SetPhase(t, next, now);
    }

    private static CiEvent EventFor(CiPhase was, CiSummary checksWere, CiTrack t)
    {
        bool wasFollowing = was is CiPhase.Merged or CiPhase.MainRunning;
        if (wasFollowing && t.Phase == CiPhase.MainPassed) return CiEvent.MainPassed;
        if (wasFollowing && t.Phase == CiPhase.MainFailed) return CiEvent.MainFailed;
        if (was == CiPhase.Open && t.Phase == CiPhase.Open && checksWere.Mark == CiMark.Running && t.Pr is { } pr)
        {
            var now = CiSummary.Of(pr.Checks);
            if (now.Settled) return now.Mark == CiMark.Fail ? CiEvent.ChecksFailed : CiEvent.ChecksPassed;
        }
        return CiEvent.None;
    }

    public static void SetPhase(CiTrack t, CiPhase phase, long now)
    {
        if (t.Phase == phase) return;
        t.Phase = phase;
        t.PhaseAt = now;
        t.ShownMs = 0;
        if (phase != CiPhase.MainFailed) t.Seen = false;
    }

    /// <summary>
    /// Time passing with the CI part on screen (<paramref name="shown"/>) for <paramref name="ms"/>: "main passed" and
    /// "merged · no CI" leave after a while of being seen; a failed build once it was seen and its box is closed.
    /// Returns whether it left.
    /// </summary>
    public static bool Tick(CiTrack t, long now, long ms, bool shown, bool boxOpen)
    {
        if (shown) t.ShownMs += ms;
        bool leave = t.Phase switch
        {
            CiPhase.MainPassed => t.ShownMs >= PassedShownMs,
            CiPhase.NoCi => t.ShownMs >= NoCiShownMs,
            CiPhase.MainFailed => t.Seen && !boxOpen,
            CiPhase.Merged => now - t.PhaseAt >= NoCiAfterMs && t.Base is null,
            _ => false,
        };
        if (!leave) return false;
        SetPhase(t, t.Phase == CiPhase.Merged ? CiPhase.NoCi : CiPhase.Done, now);
        t.Version++;
        return t.Phase == CiPhase.Done;
    }

    /// <summary>Stops following (x): the CI part leaves.</summary>
    public static void Stop(CiTrack t, long now)
    {
        if (!t.Following) return;
        SetPhase(t, CiPhase.Done, now);
        t.Version++;
    }

    /// <summary>
    /// What the next fetch asks for: the PR (by number once known), and the base branch's build: the merge commit's while
    /// following (with jobs or stages), else its latest (with them only while the box shows the main tab).
    /// </summary>
    public static (int Pr, bool Build, string? MergeCommit, bool Detailed) Plan(CiTrack t, bool mainTabOpen)
    {
        int number = t.Pr?.Number ?? 0;
        if (t.Following) return (number, t.Pr?.MergeCommit is not null && t.Pr.Base.Length > 0, t.Pr?.MergeCommit, true);
        return (number, t.Phase == CiPhase.Open && t.Pr is { Base.Length: > 0 }, null, mainTabOpen);
    }

    /// <summary>Whether anything it shows is still running: polled every 30 s then, else every 3 minutes.</summary>
    public static bool Pending(CiTrack t) => t.Phase switch
    {
        CiPhase.Merged or CiPhase.MainRunning => true,
        CiPhase.Open => t.Pr is { } pr && CiSummary.Of(pr.Checks).Mark == CiMark.Running,
        _ => false,
    };

    /// <summary>
    /// Its failures went to an agent a moment ago and still show: polled every 30 s (like running checks, without the
    /// spinner) so the run the agent's push starts shows up soon. The agent's own git push isn't a shell command the
    /// pane sees finish, so polling is what notices it.
    /// </summary>
    public static bool AwaitingPush(CiTrack t, long now) =>
        now < t.AwaitPushUntil && t.Phase == CiPhase.Open && t.Pr is { } pr && CiSummary.Of(pr.Checks).Mark == CiMark.Fail;

    /// <summary>
    /// The polling timing: every 30 s while anything runs and the window is in front, every 3 minutes once settled; three
    /// times slower in a background window or tab. Errors back off as <see cref="RefreshPolicy"/> does.
    /// </summary>
    /// <param name="feedsBadge">
    /// The fetch also feeds the tab badge (WindowCi.FeedsBadge), which then doesn't poll: never slower than the badge's
    /// own period, so a background window still hears of finished checks within a minute.
    /// </param>
    public static RefreshTiming Timing(bool pending, bool foreground, bool feedsBadge = false)
    {
        int period = pending ? 30_000 : 180_000;
        if (!foreground) period *= 3;
        if (feedsBadge) period = Math.Min(period, pending ? RefreshTiming.GitHubPendingPeriodMs : RefreshTiming.GitHub.PeriodMs);
        return RefreshTiming.Ci with { PeriodMs = period };
    }

    private static string Join(string a, string b)
    {
        if (a.Length == 0) return b;
        return b.Length == 0 ? a : a + " · " + b;
    }

    /// <summary>The tab that opens: the PR's while it's open, the base branch's once merged and its build ran or runs.</summary>
    public static int AutoTab(CiTrack t) => t.Phase is CiPhase.MainRunning or CiPhase.MainFailed or CiPhase.MainPassed ? 1 : 0;

    /// <summary>
    /// The collapsed box's CI part. Open: a spinner and how many checks finished ("◐ 3/5"), "✗ 2 failed" (red), or
    /// "✓ #44"; after the merge "✓ #44 merged → main", "◐ main 2/4 #44" (with "+2" for a batched run's other PRs),
    /// "✓ main #44", "✗ main failed #44" (red) or "✓ #44 merged · no CI". <paramref name="alone"/>: no agent part
    /// beside it, so a running PR also names itself. Null when there is no CI part.
    /// </summary>
    public static CiCollapsed? Collapsed(CiTrack t, bool alone)
    {
        if (!t.Shows) return null;
        var pr = t.Pr!;
        string number = t.Provider.PrPrefix + pr.Number;
        string covers = t.Base is { AlsoCovers.Count: > 0 } b ? " +" + b.AlsoCovers.Count : "";
        string baseName = pr.Base.Length > 0 ? pr.Base : "main";
        switch (t.Phase)
        {
            case CiPhase.Open:
                return OpenCollapsed(t, pr, number, alone);
            case CiPhase.Merged:
                return new CiCollapsed(CiMark.Pass, number + " merged", "→ " + baseName, false);
            case CiPhase.MainRunning:
                var m = t.Base is { } build ? CiSummary.Of(build.Rows) : default;
                return new CiCollapsed(CiMark.Running, m.Any ? $"{baseName} {m.Done}/{m.Total}" : baseName, number + covers, false);
            case CiPhase.MainPassed:
                return new CiCollapsed(CiMark.Pass, baseName, number + covers, false);
            case CiPhase.MainFailed:
                return new CiCollapsed(CiMark.Fail, baseName + " failed", number + covers, true);
            case CiPhase.NoCi:
                return new CiCollapsed(CiMark.Pass, number + " merged", "· no CI", false);
            default:
                return null;
        }
    }

    /// <summary>The collapsed box's CI part while the PR is open (<see cref="Collapsed"/>).</summary>
    private static CiCollapsed OpenCollapsed(CiTrack t, CiPr pr, string number, bool alone)
    {
        var s = CiSummary.Of(pr.Checks);
        string watch = WatchLabel(t.Watch);
        if (!s.Any) return new CiCollapsed(null, number, watch, false);
        return s.Mark switch
        {
            CiMark.Fail => new CiCollapsed(CiMark.Fail, $"{s.Failed} failed", watch, true),
            CiMark.Running => new CiCollapsed(CiMark.Running, $"{s.Done}/{s.Total}", Join(alone ? number : "", watch), false),
            _ => new CiCollapsed(CiMark.Pass, number, watch, false),
        };
    }

    /// <summary>"watch 2/5" once a watch has sent rounds, "watch" before that, "" when nothing is watched.</summary>
    private static string WatchLabel(CiWatch? w)
    {
        if (w is null) return "";
        return w.Rounds > 0 ? $"watch {w.Rounds}/{w.MaxRounds}" : "watch";
    }
}
