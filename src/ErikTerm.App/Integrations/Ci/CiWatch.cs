using ErikTerm.Ui;

namespace ErikTerm.App.Integrations.Ci;

/// <summary>
/// Watch PR Until Merged on a <see cref="CiTrack"/>: the merge command the user said yes to, the pane whose agent fixes
/// what fails, and how far the fixing got. Lives on the track (<see cref="CiTrack.Watch"/>) until the PR merges, or the
/// watch stops and says why. Only while erikterm runs: it isn't saved.
/// </summary>
internal sealed class CiWatch
{
    /// <summary>The pane whose agent gets the failures (its id), and that agent's name for the messages.</summary>
    public required int PaneId;
    public required string AgentName;
    /// <summary>How the PR merges, settled when the watch started (the command the user saw).</summary>
    public required CiMergeHow How;
    /// <summary>At most this many fix rounds (pr_watch_fix_rounds); 0: failures stop the watch at once.</summary>
    public required int MaxRounds;
    /// <summary>Fix rounds sent so far.</summary>
    public int Rounds;
    /// <summary>A round went to the agent and its push hasn't shown up yet.</summary>
    public bool AwaitingPush;
    /// <summary>The PR's head when the last round went (null: the host doesn't say).</summary>
    public string? SentHead;
    /// <summary>When the last round went (Environment.TickCount64).</summary>
    public long SentAt;
    /// <summary>The agent has worked since the last round went.</summary>
    public bool SawWorking;
    /// <summary>When the agent went idle again after working (0: it hasn't).</summary>
    public long IdleSince;
    /// <summary>
    /// A push arrived (or the watch started on a PR without checks): until the checks are seen running, what they show
    /// is the old commit's (Azure DevOps lists the last run) or nothing yet (GitHub), so neither counts.
    /// </summary>
    public bool WaitRun;
    /// <summary>Since when <see cref="WaitRun"/> (Environment.TickCount64): after <see cref="CiWatchRules.ChecksStartMs"/> what shows counts.</summary>
    public long WaitRunSince;
    /// <summary>A step is under way in the background (the logs are read, the merge runs): nothing else starts.</summary>
    public bool Busy;
    /// <summary>The merge command ran and worked: waiting for the host to say merged.</summary>
    public bool MergeSent;
    /// <summary>What the watch is doing, for the box: "waits for checks", "fixing · round 1 of 3", "merging…".</summary>
    public string Status = "starting";
}

/// <summary>What the watch does next.</summary>
internal enum CiWatchAction : byte
{
    /// <summary>Nothing now: wait for the checks, a review, the agent or the next fetch.</summary>
    None,
    /// <summary>Send the failed checks' logs to the agent (a fix round).</summary>
    SendFailures,
    /// <summary>Send "bring the branch up to date with the base branch" to the agent (a fix round).</summary>
    SendUpdate,
    /// <summary>Run the merge command.</summary>
    Merge,
    /// <summary>It merged: the watch is done.</summary>
    Merged,
    /// <summary>The watch stops; <see cref="CiWatchStep.Text"/> says why.</summary>
    Stop,
}

/// <summary>The next step and the words for it: the status the box shows, or why the watch stops.</summary>
internal readonly record struct CiWatchStep(CiWatchAction Action, string Text);

/// <summary>What the watch needs to know about the pane's agent: whether one runs there, and whether it is between turns.</summary>
internal readonly record struct CiWatchAgent(bool Present, bool Idle);

/// <summary>
/// The rules of Watch PR Until Merged, as functions of the track, the watch and the agent (the tests drive them):
/// checks fail → the logs go to the agent, up to <see cref="CiWatch.MaxRounds"/> times, one round per head commit;
/// checks pass and the host would merge → the merge command; conflicts, or a branch that has to be up to date first →
/// the agent is asked to bring it up to date (a round too). A review or a rule it can't do anything about: it waits.
/// </summary>
internal static class CiWatchRules
{
    /// <summary>The agent finished its turn and nothing was pushed: after this long the watch gives up on the round.</summary>
    public const long NoPushGraceMs = 3 * 60_000;
    /// <summary>How long to wait for checks to start after a push before taking what shows (a repository may have none).</summary>
    public const long ChecksStartMs = 5 * 60_000;

    /// <summary>
    /// The next step. Notes the agent's turns on <paramref name="w"/> as it goes (working, then idle again), and drops
    /// <see cref="CiWatch.AwaitingPush"/> once a new head (or new checks) shows the push arrived.
    /// </summary>
    public static CiWatchStep Next(CiTrack t, CiWatch w, CiWatchAgent agent, long now)
    {
        if (t.Pr is not { } pr) return new(CiWatchAction.None, "looking for the pull request");
        switch (pr.State)
        {
            case CiPrState.Merged: return new(CiWatchAction.Merged, "merged");
            case CiPrState.Closed: return new(CiWatchAction.Stop, "the pull request was closed");
        }
        if (w.Busy) return new(CiWatchAction.None, w.Status);
        if (w.MergeSent) return new(CiWatchAction.None, "merging…");

        var checks = CiSummary.Of(pr.Checks);
        if (w.AwaitingPush) NoteAgent(w, pr, checks, agent, now);
        if (w.AwaitingPush) return AwaitingPush(w, now);

        if (w.WaitRun)
        {
            if (checks.Mark == CiMark.Running || now - w.WaitRunSince >= ChecksStartMs) w.WaitRun = false;
            else return new(CiWatchAction.None, "waits for checks to start");
        }
        if (checks.Mark == CiMark.Running) return new(CiWatchAction.None, "waits for checks");
        if (checks.Mark == CiMark.Fail) return FixRound(w, agent, CiWatchAction.SendFailures, $"{Counted.Of(checks.Failed, "check")} failed");
        return MergeStep(w, pr, agent);
    }

    /// <summary>A round went and its push hasn't shown up: give up when the agent stopped or it took too long, else wait.</summary>
    private static CiWatchStep AwaitingPush(CiWatch w, long now)
    {
        if (w.SawWorking && w.IdleSince > 0 && now - w.IdleSince >= NoPushGraceMs)
            return new(CiWatchAction.Stop, $"{w.AgentName} finished its turn without pushing a fix");
        if (now - w.SentAt >= CiFailures.AwaitPushMs) return new(CiWatchAction.Stop, $"no push from {w.AgentName} within 20 minutes");
        return new(CiWatchAction.None, $"{w.AgentName} is fixing · {Round(w)}");
    }

    /// <summary>The checks passed: merge when the host would, bring the branch up to date when it must, else wait.</summary>
    private static CiWatchStep MergeStep(CiWatch w, CiPr pr, CiWatchAgent agent) => pr.Mergeable switch
    {
        CiMergeable.Clean => new(CiWatchAction.Merge, "merging…"),
        CiMergeable.Conflicts => FixRound(w, agent, CiWatchAction.SendUpdate, "merge conflicts with " + BaseName(pr)),
        CiMergeable.Behind => FixRound(w, agent, CiWatchAction.SendUpdate, $"behind {BaseName(pr)}, which it must be up to date with"),
        CiMergeable.Blocked => new(CiWatchAction.None, "waits: " + (pr.BlockedBy ?? "the host doesn't allow the merge yet")),
        _ => new(CiWatchAction.None, "checks passed · asking whether it can merge"),
    };

    /// <summary>A fix round when one is left and the agent is there and free; else wait for it, or stop.</summary>
    private static CiWatchStep FixRound(CiWatch w, CiWatchAgent agent, CiWatchAction action, string what)
    {
        if (w.MaxRounds == 0) return new(CiWatchAction.Stop, what + " (fixing by the agent is off: pr_watch_fix_rounds = 0)");
        if (w.Rounds >= w.MaxRounds) return new(CiWatchAction.Stop, $"{what} after {Counted.Of(w.Rounds, "fix round")}");
        if (!agent.Present) return new(CiWatchAction.Stop, what + ", and no coding agent runs in the pane to fix it");
        if (!agent.Idle) return new(CiWatchAction.None, $"{what} · waits for {w.AgentName} to finish its turn");
        return new(action, $"{what} · sending to {w.AgentName}");
    }

    /// <summary>The agent's turn after a round, and whether the push arrived (a new head, or the checks running again).</summary>
    private static void NoteAgent(CiWatch w, CiPr pr, CiSummary checks, CiWatchAgent agent, long now)
    {
        bool newHead = pr.HeadCommit is { } head && w.SentHead is { } sent ? head != sent : checks.Mark != CiMark.Fail;
        if (newHead || checks.Mark == CiMark.Running)
        {
            w.AwaitingPush = false;
            WaitForRun(w, checks, now);
            return;
        }
        if (!agent.Idle) { w.SawWorking = true; w.IdleSince = 0; }
        else if (w.SawWorking && w.IdleSince == 0) w.IdleSince = now;
    }

    /// <summary>Until the checks are seen running, what they show doesn't count (<see cref="CiWatch.WaitRun"/>).</summary>
    public static void WaitForRun(CiWatch w, CiSummary checks, long now)
    {
        if (checks.Mark == CiMark.Running) return;
        w.WaitRun = true;
        w.WaitRunSince = now;
    }

    /// <summary>A new watch on <paramref name="pr"/>: one without checks yet waits a while for them to start.</summary>
    public static void Started(CiWatch w, CiPr pr, long now)
    {
        var checks = CiSummary.Of(pr.Checks);
        if (!checks.Any) WaitForRun(w, checks, now);
    }

    /// <summary>A round just went to the agent: wait for its push.</summary>
    public static void Sent(CiWatch w, CiPr pr, long now)
    {
        w.Rounds++;
        w.AwaitingPush = true;
        w.SentHead = pr.HeadCommit;
        w.SentAt = now;
        w.SawWorking = false;
        w.IdleSince = 0;
    }

    /// <summary>"round 1 of 3".</summary>
    public static string Round(CiWatch w) => $"round {w.Rounds} of {w.MaxRounds}";

    /// <summary>Whether the track should be polled as if running: a round awaits its push, or the host is still working out the merge.</summary>
    public static bool Pending(CiTrack t) => t.Watch is { } w && t.Phase == CiPhase.Open
        && (w.AwaitingPush || w.MergeSent || w.WaitRun || t.Pr is { Mergeable: CiMergeable.Unknown } pr && CiSummary.Of(pr.Checks).Mark == CiMark.Pass);

    private static string BaseName(CiPr pr) => pr.Base.Length > 0 ? pr.Base : "the base branch";

    /// <summary>
    /// The message for <see cref="CiWatchAction.SendUpdate"/>: bring the branch up to date with the base branch (resolving
    /// the conflicts), check it still builds, and push.
    /// </summary>
    public static string UpdateMessage(CiTrack t)
    {
        var pr = t.Pr ?? new CiPr();
        string number = t.Provider.PrPrefix + pr.Number;
        string branch = pr.Head.Length > 0 ? pr.Head : t.Branch;
        string baseName = pr.Base.Length > 0 ? pr.Base : "main";
        string why = pr.Mergeable == CiMergeable.Conflicts
            ? $"PR {number} ({branch}) has merge conflicts with {baseName}."
            : $"PR {number} ({branch}) is behind {baseName}, and the repository wants it up to date before it merges.";
        return why + $" Fetch {baseName}, bring the branch up to date with it (resolve any conflicts), check that it still builds and its tests pass, and push.";
    }

    /// <summary>The merge command as the confirmation shows it, with the head the checks have to pass on as a placeholder.</summary>
    public static string CommandText(string[] argv) => string.Join(' ', argv.Select(a => CiText.IsCommit(a) ? "<the commit that passed>" : Quote(a)));

    private static string Quote(string a) => a.Length > 0 && a.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=')
        ? a : "'" + a.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
