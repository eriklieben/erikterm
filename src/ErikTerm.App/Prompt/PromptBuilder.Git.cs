using System.Globalization;
using System.Text;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>The git segment.</summary>
internal sealed partial class PromptBuilder
{
    private const string BranchIcon = " ", Onto = " onto ";

    /// <summary>
    /// The git block: [worktree] [upstream host] HEAD [↑↓≡≢ or the status-off mark] [+staged ●modified ?untracked !conflicts] [✓✗○] [· main −12]
    /// [stash] [merged] [worktrees]. HEAD is the branch (its middle left out past branch_max_length), a tag or commit when
    /// detached, or the operation in progress. The counts are the ones the pane's git pill shows. The block's colour
    /// follows the state: red with conflicts, yellow with changes, red behind its upstream, green ahead, blue otherwise;
    /// the pull request's checks never change it.
    /// </summary>
    internal Segment GitSegment(GitPromptInfo g, GitFacts facts, GitHead head, GitSegmentOptions o, bool nerd)
    {
        var st = g.Status;
        var runs = GitRuns(g, facts, head, o, nerd, o.BranchMaxLength, out bool dirty);
        bool conflicts = st is not null && Math.Max(st.Working.Unmerged, st.Staging.Unmerged) > 0;
        var segment = new Segment("git", conflicts ? PromptRender.Red : BlockColor(dirty, st), false, runs);
        int width = runs.Sum(r => PromptRender.Columns(r.Text));
        // Wider than the terminal by itself: the branch name gives up its middle, down to a few letters; then the end is cut.
        segment.Narrow = room =>
        {
            int branch = Math.Max(8, Math.Min(g.Branch.Length, o.BranchMaxLength) - (width - room));
            var narrow = GitRuns(g, facts, head, o, nerd, branch, out _);
            if (narrow.Sum(r => PromptRender.Columns(r.Text)) <= room) return narrow;
            return [new SegmentRun(PromptRender.ClipEnd(string.Concat(narrow.Select(r => r.Text)), room))];
        };
        return segment;
    }

    /// <summary>
    /// The git block's text in runs, each with what it says when pointed at and what a click on it types (inside erikterm):
    /// the branch <c>git switch</c>, ↑ <c>git push</c>, ↓ <c>git pull</c>, the counts <c>git status</c>.
    /// </summary>
    private List<SegmentRun> GitRuns(GitPromptInfo g, GitFacts facts, GitHead head, GitSegmentOptions o, bool nerd, int branchMax, out bool dirty)
    {
        var st = g.Status;
        var runs = new List<SegmentRun>(8);
        var sb = new StringBuilder(64);
        Prefix(sb, st, facts, o, nerd);
        HeadText(sb, g, facts, o, nerd, branchMax);
        bool plainBranch = !g.Detached && (!o.ShowState || facts.State.Op == GitOperation.None);
        runs.Add(new SegmentRun(sb.ToString()) { Action = plainBranch ? PromptAction.Type("git switch ", $"Branch {g.Branch}: types git switch") : null });
        if (st is not null && o.ShowStatus) BranchStatus(runs, st);
        if (g.Limited is { } why) Part(runs, nerd ? StatusOffIcon : StatusOffMark, StatusOff(why));
        dirty = st is not null && Changes(runs, st, o, nerd);
        if (o.ShowCi && !g.Detached && ci?.Get(head.Root, g.Branch) is { } mark) Part(runs, CiGlyph(mark).ToString(), PromptAction.Say(ChecksTip(mark)));
        Surroundings(runs, g, facts, o, nerd);
        return runs;
    }

    /// <summary>Before the counts of changed and of untracked files: a pencil, and a new file (<see cref="Ui.RepoBadge"/> draws the same).</summary>
    private const string ChangedIcon = "\uf040", UntrackedIcon = "\uea7f";

    /// <summary>The mark where the counts would be, when erikterm didn't run git status here: a lock, or without Nerd Font glyphs a crossed circle.</summary>
    private const string StatusOffIcon = "\uf023", StatusOffMark = "⊘";

    /// <summary>
    /// What the mark says and does. For a configuration that isn't trusted, a click inside erikterm brings the
    /// question back on the window's bar; it types nothing. In another terminal the mark is only a mark.
    /// </summary>
    private static PromptAction StatusOff(string why) => why == Integrations.GitTrust.UntrustedReason
        ? PromptAction.Trust("No git status: this repository's git configuration isn't trusted")
        : PromptAction.Say("No git status: " + why);

    /// <summary>How the pull request's checks stand, for the hint.</summary>
    private static string ChecksTip(PromptCiMark mark) => mark switch
    {
        PromptCiMark.Pass => "The pull request's checks passed",
        PromptCiMark.Fail => "The pull request's checks failed",
        _ => "The pull request's checks are running",
    };

    /// <summary>
    /// What a click on the drift from the default branch does: types the git log that lists it. Only for a name that can
    /// stand in a command line as it is (<see cref="PromptActions.IsPlainRef"/>); any other name gets the tip alone.
    /// </summary>
    private static PromptAction BehindAction(string main, int behind) => PromptActions.IsPlainRef(main)
        ? PromptAction.Type($"git log --oneline HEAD..origin/{main}", $"{behind} on {main} that this branch lacks: types git log")
        : PromptAction.Say($"{behind} on {main} that this branch lacks");

    /// <summary>What follows the branch's own state: the drift from the default branch, the stash, the merged hint and the worktrees.</summary>
    private static void Surroundings(List<SegmentRun> runs, GitPromptInfo g, GitFacts facts, GitSegmentOptions o, bool nerd)
    {
        var st = g.Status;
        if (o.ShowDrift && g is { DefaultBranch: { } main, BehindDefault: > 0 })
            Part(runs, "· " + main + " −" + g.BehindDefault.ToString(CultureInfo.InvariantCulture), BehindAction(main, g.BehindDefault));
        if (st is not null && o.ShowStash && st.Stash is > 0)
            Part(runs, Word(nerd, "  ", " stash ").TrimStart() + st.Stash.Value.ToString(CultureInfo.InvariantCulture), PromptAction.Type("git stash list", "Stashes: types git stash list"));
        if (o.ShowCleanup && facts.IsWorktree && Merged(g))
            Part(runs, (nerd ? " \U000F00E2 merged" : " merged").TrimStart(), PromptAction.Say("This branch is merged: the worktree can be removed"));
        if (o.ShowWorktreeCount && facts.WorktreeCount > 0)
            Part(runs, (nerd ? "  " : " worktrees ").TrimStart() + facts.WorktreeCount.ToString(CultureInfo.InvariantCulture),
                PromptAction.Type("git worktree list", "Linked worktrees: types git worktree list"));
    }

    /// <summary>A space, then <paramref name="text"/> as a run with <paramref name="action"/>.</summary>
    private static void Part(List<SegmentRun> runs, string text, PromptAction? action)
    {
        runs.Add(new SegmentRun(" "));
        runs.Add(new SegmentRun(text) { Action = action });
    }

    /// <summary>The worktree marker and the upstream's host.</summary>
    private static void Prefix(StringBuilder sb, GitStatusInfo? st, GitFacts facts, GitSegmentOptions o, bool nerd)
    {
        if (o.ShowWorktree && facts.IsWorktree) sb.Append(nerd ? " " : "wt ");
        if (nerd && o.ShowUpstreamIcon && st?.Upstream is not null && facts.Host != GitHost.None) sb.Append(HostIcon(facts.Host)).Append(' ');
    }

    /// <summary>✓ passed, ✗ failed, ○ running (an open circle: ● is the count of modified files).</summary>
    private static char CiGlyph(PromptCiMark mark) => mark switch
    {
        PromptCiMark.Pass => '✓',
        PromptCiMark.Fail => '✗',
        _ => '○',
    };

    /// <summary>Yellow with changes, else red behind the upstream, green ahead of it, blue otherwise.</summary>
    private static int BlockColor(bool dirty, GitStatusInfo? st)
    {
        if (dirty) return PromptRender.Yellow;
        if (st is { Behind: > 0 }) return PromptRender.Red;
        return st is { Ahead: > 0 } ? PromptRender.Green : PromptRender.Blue;
    }

    /// <summary>
    /// The branch is done with: its upstream is gone, or it was pushed and origin's default branch has all of it and moved
    /// on (a branch just made from the default branch, with nothing pushed, doesn't count).
    /// </summary>
    internal static bool Merged(GitPromptInfo g)
    {
        if (g.Status is not { } st) return false;
        if (st.UpstreamGone) return true;
        return st.Upstream is not null && g.DefaultBranch is not null && g.AheadOfDefault == 0 && g.BehindDefault > 0;
    }

    /// <summary>
    /// Files staged (+), changed in the work tree (a pencil), untracked (a new file) and in conflict (!), with the signs of
    /// the pane's git pill; " +1 ●2 ?1 !1" without Nerd Font glyphs; zeros left out. True when there is one to show (the block turns yellow).
    /// </summary>
    private static bool Changes(List<SegmentRun> runs, GitStatusInfo st, GitSegmentOptions o, bool nerd)
    {
        int staged = o.ShowStaging ? st.Staging.Added + st.Staging.Modified + st.Staging.Deleted : 0;
        int modified = o.ShowWorking ? st.Working.Added + st.Working.Modified + st.Working.Deleted : 0;
        int untracked = o.ShowWorking && o.ShowUntracked ? st.Working.Untracked : 0;
        int conflicts = Math.Max(st.Working.Unmerged, st.Staging.Unmerged);
        var action = PromptAction.Type("git status", nerd
            ? $"Staged (+), changed ({ChangedIcon}), untracked ({UntrackedIcon}) and in conflict (!): types git status"
            : "Staged (+), changed (●), untracked (?) and in conflict (!): types git status");
        Count("+", staged);
        Count(nerd ? ChangedIcon + " " : "●", modified);
        Count(nerd ? UntrackedIcon + " " : "?", untracked);
        Count("!", conflicts);
        return staged + modified + untracked + conflicts > 0;

        void Count(string mark, int n)
        {
            if (n > 0) Part(runs, mark + n.ToString(CultureInfo.InvariantCulture), action);
        }
    }

    /// <summary>The operation in progress, else the tag or commit of a detached HEAD, else the branch.</summary>
    private static void HeadText(StringBuilder sb, GitPromptInfo g, GitFacts f, GitSegmentOptions o, bool nerd, int branchMax)
    {
        string branchIcon = nerd ? BranchIcon : "";
        string current = g.Detached ? f.Tag ?? g.Branch : g.Branch;
        var state = o.ShowState ? f.State : GitOpState.None;
        switch (state.Op)
        {
            case GitOperation.Rebase:
                sb.Append(Word(nerd, " ", "rebase ")).Append(state.Head ?? current).Append(Onto).Append(branchIcon).Append(state.Onto ?? "?");
                if (state.Total > 0) sb.Append(' ').Append(state.Step.ToString(CultureInfo.InvariantCulture)).Append('/').Append(state.Total.ToString(CultureInfo.InvariantCulture));
                return;
            case GitOperation.Merge:
                sb.Append(Word(nerd, " ", "merge ")).Append(current).Append(" ← ").Append(state.Head ?? "?");
                return;
            case GitOperation.CherryPick:
                sb.Append(Word(nerd, " ", "cherry-pick ")).Append(state.Sha ?? "?").Append(Onto).Append(branchIcon).Append(current);
                return;
            case GitOperation.Revert:
                sb.Append(Word(nerd, " ", "revert ")).Append(state.Sha ?? "?").Append(Onto).Append(branchIcon).Append(current);
                return;
            case GitOperation.Bisect:
                sb.Append("bisect ");
                break;
        }
        if (!g.Detached) sb.Append(branchIcon).Append(PromptRender.ClipMiddle(g.Branch, branchMax));
        else if (f.Tag is not null) sb.Append(Word(nerd, " ", "")).Append(current);
        else sb.Append(Word(nerd, " ", "")).Append(current);
    }

    /// <summary>The icon with Nerd Font glyphs, else the word.</summary>
    private static string Word(bool nerd, string icon, string word) => nerd ? icon : word;

    /// <summary>↑ahead ↓behind, ≢ when the upstream is gone, ≡ in step with it, nothing without one.</summary>
    private static void BranchStatus(List<SegmentRun> runs, GitStatusInfo st)
    {
        if (st.UpstreamGone)
        {
            Part(runs, "≢", PromptAction.Say("The upstream branch is gone"));
            return;
        }
        if (st.Ahead > 0) Part(runs, "↑" + st.Ahead.ToString(CultureInfo.InvariantCulture), PromptAction.Type("git push", $"{st.Ahead} to push: types git push"));
        if (st.Behind > 0) Part(runs, "↓" + st.Behind.ToString(CultureInfo.InvariantCulture), PromptAction.Type("git pull", $"{st.Behind} to pull: types git pull"));
        if (st.Ahead == 0 && st.Behind == 0 && st.Upstream is not null) Part(runs, "≡", PromptAction.Say("In step with " + st.Upstream));
    }

    /// <summary>The upstream's host: GitHub, Azure DevOps, GitLab, Bitbucket, Codeberg, or git's own icon for any other.</summary>
    internal static string HostIcon(GitHost host) => host switch
    {
        GitHost.GitHub => "",
        GitHost.AzureDevOps => "",
        GitHost.GitLab => "",
        GitHost.Bitbucket => "",
        GitHost.Codeberg => "",
        _ => "",
    };
}
