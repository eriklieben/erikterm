using System.Globalization;
using System.Text;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>The git segment.</summary>
internal sealed partial class PromptBuilder
{
    private const string BranchIcon = " ", Onto = " onto ";

    /// <summary>
    /// The git block: [worktree] [upstream host] HEAD [↑↓≡≢] [✓✗●] [· main −12] [working | staging] [stash] [merged]
    /// [worktrees]. HEAD is the branch (cut to branch_max_length), a tag or commit when detached, or the operation in
    /// progress. The block's colour follows the state: yellow with changes, red behind its upstream, green ahead, blue
    /// otherwise; the pull request's checks never change it.
    /// </summary>
    internal Segment GitSegment(GitPromptInfo g, GitFacts facts, GitHead head, GitSegmentOptions o, bool nerd)
    {
        var st = g.Status;
        var sb = new StringBuilder(64);
        Prefix(sb, st, facts, o, nerd);
        HeadText(sb, g, facts, o, nerd);
        if (st is not null && o.ShowStatus) BranchStatus(sb, st);
        if (o.ShowCi && !g.Detached && ci?.Get(head.Root, g.Branch) is { } mark) sb.Append(' ').Append(CiGlyph(mark));
        if (o.ShowDrift && g is { DefaultBranch: { } main, BehindDefault: > 0 })
            sb.Append(" · ").Append(main).Append(" −").Append(g.BehindDefault.ToString(CultureInfo.InvariantCulture));
        bool dirty = st is not null && Changes(sb, st, o, nerd);
        if (o.ShowCleanup && facts.IsWorktree && Merged(g)) sb.Append(nerd ? " \U000F00E2 merged" : " merged");
        if (o.ShowWorktreeCount && facts.WorktreeCount > 0)
            sb.Append(nerd ? "  " : " worktrees ").Append(facts.WorktreeCount.ToString(CultureInfo.InvariantCulture));
        return new Segment("git", BlockColor(dirty, st), false, [new SegmentRun(sb.ToString())]);
    }

    /// <summary>The worktree marker and the upstream's host.</summary>
    private static void Prefix(StringBuilder sb, GitStatusInfo? st, GitFacts facts, GitSegmentOptions o, bool nerd)
    {
        if (o.ShowWorktree && facts.IsWorktree) sb.Append(nerd ? " " : "wt ");
        if (nerd && o.ShowUpstreamIcon && st?.Upstream is not null && facts.Host != GitHost.None) sb.Append(HostIcon(facts.Host)).Append(' ');
    }

    private static char CiGlyph(PromptCiMark mark) => mark switch
    {
        PromptCiMark.Pass => '✓',
        PromptCiMark.Fail => '✗',
        _ => '●',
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

    /// <summary>"  ?1 ~2 |  +1" and the stash; true when there are changes to show (the block turns yellow).</summary>
    private static bool Changes(StringBuilder sb, GitStatusInfo st, GitSegmentOptions o, bool nerd)
    {
        var working = st.Working;
        if (!o.ShowUntracked) working.Untracked = 0;
        bool showWorking = o.ShowWorking && working.Changed, showStaging = o.ShowStaging && st.Staging.Changed;
        if (showWorking) Counts(sb.Append(Word(nerd, "  ", " ")), working);
        if (showWorking && showStaging) sb.Append(" |");
        if (showStaging) Counts(sb.Append(Word(nerd, "  ", " ")), st.Staging);
        if (o.ShowStash && st.Stash is > 0) sb.Append(Word(nerd, "  ", " stash ")).Append(st.Stash.Value.ToString(CultureInfo.InvariantCulture));
        return showWorking || showStaging;
    }

    /// <summary>The operation in progress, else the tag or commit of a detached HEAD, else the branch.</summary>
    private static void HeadText(StringBuilder sb, GitPromptInfo g, GitFacts f, GitSegmentOptions o, bool nerd)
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
        if (!g.Detached) sb.Append(branchIcon).Append(Clip(g.Branch, o.BranchMaxLength));
        else if (f.Tag is not null) sb.Append(Word(nerd, " ", "")).Append(current);
        else sb.Append(Word(nerd, " ", "")).Append(current);
    }

    /// <summary>The icon with Nerd Font glyphs, else the word.</summary>
    private static string Word(bool nerd, string icon, string word) => nerd ? icon : word;

    /// <summary>↑ahead ↓behind, ≢ when the upstream is gone, ≡ in step with it, nothing without one.</summary>
    private static void BranchStatus(StringBuilder sb, GitStatusInfo st)
    {
        if (st.UpstreamGone)
        {
            sb.Append(" ≢");
            return;
        }
        if (st.Ahead > 0) sb.Append(" ↑").Append(st.Ahead.ToString(CultureInfo.InvariantCulture));
        if (st.Behind > 0) sb.Append(" ↓").Append(st.Behind.ToString(CultureInfo.InvariantCulture));
        if (st.Ahead == 0 && st.Behind == 0 && st.Upstream is not null) sb.Append(" ≡");
    }

    /// <summary>"?1 +2 ~3 -1 x1": untracked, added, modified, deleted, unmerged; zeros left out.</summary>
    internal static StringBuilder Counts(StringBuilder sb, GitCounts c)
    {
        int start = sb.Length;
        Count(sb, start, '?', c.Untracked);
        Count(sb, start, '+', c.Added);
        Count(sb, start, '~', c.Modified);
        Count(sb, start, '-', c.Deleted);
        Count(sb, start, 'x', c.Unmerged);
        return sb;

        static void Count(StringBuilder sb, int start, char mark, int n)
        {
            if (n <= 0) return;
            if (sb.Length > start) sb.Append(' ');
            sb.Append(mark).Append(n.ToString(CultureInfo.InvariantCulture));
        }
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
