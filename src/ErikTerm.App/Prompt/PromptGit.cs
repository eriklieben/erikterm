using System.Collections.Concurrent;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>Files in one state: untracked, added, modified (renamed and copied count as modified), deleted, unmerged.</summary>
internal struct GitCounts
{
    public int Untracked, Added, Modified, Deleted, Unmerged;

    public readonly bool Changed => Untracked + Added + Modified + Deleted + Unmerged > 0;

    /// <summary>One status letter of porcelain v2 (X for the index, Y for the work tree).</summary>
    public void Add(char code)
    {
        switch (code)
        {
            case 'D': Deleted++; break;
            case 'A': Added++; break;
            case '?': Untracked++; break;
            case 'U': Unmerged++; break;
            case 'M' or 'R' or 'C' or 'm': Modified++; break;
        }
    }
}

/// <summary>
/// What git said about a work tree: <c>git status --porcelain=v2 --branch --show-stash</c> (upstream, ahead/behind, the
/// work tree's and the index's changes, the stash) and <c>git diff --numstat HEAD</c> (lines added and deleted).
/// </summary>
internal sealed record GitStatusInfo
{
    public string? Upstream { get; init; }
    /// <summary>There is an upstream, and git didn't compare with it: the branch it tracked is gone.</summary>
    public bool UpstreamGone { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public GitCounts Working { get; init; }
    public GitCounts Staging { get; init; }
    /// <summary>Entries in the stash; null when git didn't say (before 2.35).</summary>
    public int? Stash { get; init; }

    /// <summary>
    /// Porcelain v2 with --branch (and --show-stash) headers. X counts in <see cref="Staging"/>, Y in <see cref="Working"/>,
    /// untracked files in the work tree; during a merge or rebase a file both sides added (AA) is one conflict in the index.
    /// Null when the output isn't porcelain v2 (no branch.head).
    /// </summary>
    public static GitStatusInfo? Parse(string output, bool merging = false)
    {
        var h = new Headers();
        GitCounts working = default, staging = default;
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            if (line.StartsWith("# ")) h.Read(line[2..]);
            else if (line.Length >= 4 && line[0] is '1' or '2' or 'u' && line[1] == ' ') Entry(line, merging, ref working, ref staging);
            else if (line.Length > 1 && line[0] == '?') working.Untracked++;
        }
        if (h.Head is null) return null;
        return new GitStatusInfo
        {
            Upstream = h.Upstream, UpstreamGone = h.Upstream is not null && !h.Compared, Ahead = h.Ahead, Behind = h.Behind,
            Working = working, Staging = staging, Stash = h.Stash,
        };
    }

    /// <summary>The "# branch.*" and "# stash" header lines.</summary>
    private sealed class Headers
    {
        public string? Head, Upstream;
        public int Ahead, Behind;
        public int? Stash;
        public bool Compared;

        public void Read(ReadOnlySpan<char> h)
        {
            if (h.StartsWith("branch.head ")) Head = h["branch.head ".Length..].ToString();
            else if (h.StartsWith("branch.upstream ")) Upstream = h["branch.upstream ".Length..].ToString();
            else if (h.StartsWith("branch.ab ")) Compared = AheadBehind(h["branch.ab ".Length..], ref Ahead, ref Behind);
            else if (h.StartsWith("stash ") && int.TryParse(h["stash ".Length..], out int n)) Stash = n;
        }

        private static bool AheadBehind(ReadOnlySpan<char> ab, ref int ahead, ref int behind)
        {
            int space = ab.IndexOf(' ');
            if (space <= 0) return false;
            int.TryParse(ab[..space].TrimStart('+'), out ahead);
            int.TryParse(ab[(space + 1)..].TrimStart('-'), out behind);
            return true;
        }
    }

    /// <summary>A changed entry: its index (staging) and work tree letters; with <paramref name="merging"/>, AA is a conflict.</summary>
    private static void Entry(ReadOnlySpan<char> line, bool merging, ref GitCounts working, ref GitCounts staging)
    {
        if (merging && line[2] == 'A' && line[3] == 'A')
        {
            staging.Unmerged++;
            return;
        }
        staging.Add(line[2]);
        working.Add(line[3]);
    }
}

/// <summary>What the git segment and the diff segment show. <see cref="Status"/> null: only the branch is known.</summary>
internal sealed record GitPromptInfo(string Branch, bool Detached, GitStatusInfo? Status, int Added, int Deleted)
{
    /// <summary>
    /// Why only the branch is known, when that is erikterm's own choice: git wasn't run, because the repository's
    /// configuration is neither plain nor trusted (<see cref="GitTrust"/>). Null otherwise.
    /// </summary>
    public string? Limited { get; init; }
    /// <summary>False: git wasn't asked for the changed lines, so <see cref="Added"/> and <see cref="Deleted"/> say nothing (not "none").</summary>
    public bool LinesCounted { get; init; } = true;
    /// <summary>origin's default branch ("main"), when the branch isn't it; null otherwise or when unknown.</summary>
    public string? DefaultBranch { get; init; }
    /// <summary>Commits on origin's default branch that this branch doesn't have.</summary>
    public int BehindDefault { get; init; }
    /// <summary>Commits on this branch that origin's default branch doesn't have.</summary>
    public int AheadOfDefault { get; init; }

    public static GitPromptInfo BranchOnly(GitHead head) => new(head.Branch, head.Detached, null, 0, 0);
}

/// <summary>Where the prompt's git data comes from: run now (outside erikterm) or the instance's cache.</summary>
internal interface IGitSource
{
    GitPromptInfo? Get(GitHead head);

    /// <summary><see cref="Get(GitHead)"/> for a prompt that shows the lines added and deleted, or (<paramref name="lines"/> false) one that doesn't.</summary>
    GitPromptInfo? Get(GitHead head, bool lines) => Get(head);
}

/// <summary>What a run of git is for: its time limit, whether the changed lines are shown, and whether somebody waits for it (see <see cref="PromptGit.Run"/>).</summary>
internal readonly record struct GitAsk(int TimeoutMs, bool Lines, bool Soon);

/// <summary>
/// Runs git for the prompt: <c>git status --porcelain=v2 --branch --show-stash</c> (upstream, ahead/behind, change counts and
/// the stash in one call) next to <c>git diff --numstat HEAD</c> (the +/- lines). Plain <c>git status</c>, not
/// <c>--no-optional-locks</c>: it writes the refreshed index back, so a checkout or build doesn't leave every later run
/// slow. Writing the index would run the repository's post-index-change hook: no hook runs, nor its fsmonitor
/// program, nor a fetch for a missing object (<see cref="GitHardening"/>, as for every git erikterm starts). A repository
/// whose own configuration is neither plain nor trusted gets no git at all, only the branch (<see cref="GitTrust"/>).
/// git before 2.35 has no --show-stash: then the stash is counted from its reflog. The untracked files of a big
/// repository can be counted beside the status (<see cref="GitUntracked"/>).
/// </summary>
internal static class PromptGit
{
    /// <summary>Set once a git refused --show-stash (exit 129, usage): later runs leave it out.</summary>
    private static volatile bool s_noShowStash;

    /// <summary>The commands, side by side, within <paramref name="timeoutMs"/>; null when git failed or ran out of time.</summary>
    /// <param name="lines">Also the lines added and deleted, which take a git of their own.</param>
    /// <param name="soon">Somebody waits: a big repository's untracked files are counted beside the status, sooner done for a little more work.</param>
    /// <param name="bigIndex">From which size of the index (bytes) a repository is big.</param>
    public static GitPromptInfo? Run(GitHead head, int timeoutMs, bool lines = true, bool soon = false, long bigIndex = GitUntracked.BigIndexBytes)
    {
        var apart = soon && GitUntracked.IsBig(head, bigIndex) ? Task.Run(() => GitUntracked.MayCountApart(head, timeoutMs)) : null;
        var read = GitTrust.WorkTree(head);
        bool split = apart?.GetAwaiter().GetResult() ?? false; // waited for in any case: no process is left behind
        if (read.Blocked is { } why) return GitPromptInfo.BranchOnly(head) with { Limited = why };
        split = split && !read.Allow.HasFlag(GitPermissions.Submodules); // without untracked files status leaves those of submodules out too
        var diff = !lines ? null : Task.Run(() => ToolRunner.Run(["git", "-C", head.Root, "diff", "--numstat", "--no-renames", "HEAD"], null, timeoutMs, optionalLocks: true, git: read.Allow));
        string? defaultBranch = head.Detached ? null : GitFacts.DefaultBranch(head.CommonDir);
        if (defaultBranch == head.Branch) defaultBranch = null;
        var drift = defaultBranch is null ? null : Task.Run(() => ToolRunner.Run(
            ["git", "-C", head.Root, "rev-list", "--left-right", "--count", "HEAD...refs/remotes/origin/" + defaultBranch], null, timeoutMs, optionalLocks: true));
        var status = ReadStatus(head, timeoutMs, read.Allow, split);
        // All are waited for, also when status failed: a git that ran out of time is stopped first and killed right after.
        // A process that exits in between (prompt print) would leave it stopped for good.
        var d = diff?.GetAwaiter().GetResult();
        var apartFromMain = drift?.GetAwaiter().GetResult();
        if (status is null) return null;
        (int added, int deleted) = d is { Ok: true } counted ? Numstat(counted.Stdout) : (0, 0);
        var info = new GitPromptInfo(head.Branch, head.Detached, status, added, deleted) { LinesCounted = lines };
        if (apartFromMain is { Ok: true } r && LeftRight(r.Stdout) is var (ahead, behind))
            info = info with { DefaultBranch = defaultBranch, AheadOfDefault = ahead, BehindDefault = behind };
        return info;
    }

    /// <summary>What git status says, its untracked files counted beside it when <paramref name="split"/>; null when either git failed.</summary>
    private static GitStatusInfo? ReadStatus(GitHead head, int timeoutMs, GitPermissions allow, bool split)
    {
        var untracked = split ? Task.Run(() => GitUntracked.Count(head, timeoutMs, allow)) : null;
        var st = Status(head, timeoutMs, allow, tracked: split);
        int? newFiles = untracked?.GetAwaiter().GetResult(); // also when status failed (see Run)
        if (split && newFiles is null) return null; // no number rather than a wrong one
        if (!st.Ok || GitStatusInfo.Parse(st.Stdout, Merging(head)) is not { } parsed) return null;
        if (newFiles is { } n) parsed = parsed with { Working = parsed.Working with { Untracked = n } };
        return parsed.Stash is null ? parsed with { Stash = StashFromReflog(head.CommonDir) } : parsed;
    }

    private static bool Merging(GitHead head) =>
        File.Exists(Path.Combine(head.GitDir, "MERGE_HEAD")) || Directory.Exists(Path.Combine(head.GitDir, "rebase-merge"))
        || Directory.Exists(Path.Combine(head.GitDir, "rebase-apply"));

    /// <summary>git status; <paramref name="tracked"/>: without the untracked files.</summary>
    private static ToolResult Status(GitHead head, int timeoutMs, GitPermissions allow, bool tracked)
    {
        bool withStash = !s_noShowStash;
        var st = Status(head, timeoutMs, allow, tracked, withStash);
        if (st.Ok || st.ExitCode != 129 || !withStash) return st;
        s_noShowStash = true;
        return Status(head, timeoutMs, allow, tracked, withStash: false);
    }

    private static ToolResult Status(GitHead head, int timeoutMs, GitPermissions allow, bool tracked, bool withStash)
    {
        List<string> argv = ["git", "-C", head.Root, "status", "--porcelain=v2", "--branch"];
        if (withStash) argv.Add("--show-stash");
        if (tracked) argv.Add("--untracked-files=no");
        return ToolRunner.Run(argv, null, timeoutMs, optionalLocks: true, git: allow);
    }

    /// <summary>The stash's entries: the lines of <c>logs/refs/stash</c> (what <c>git stash list</c> shows).</summary>
    internal static int StashFromReflog(string commonDir)
    {
        string path = Path.Combine(commonDir, "logs", "refs", "stash");
        try
        {
            int n = 0;
            foreach (string line in GitLines.Read(path)) if (line.Length > 0) n++; // counted line by line, within GitLines' limits
            return n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static readonly char[] CountSeparators = ['\t', ' '];

    /// <summary>"3\t12" from <c>git rev-list --left-right --count</c>: commits only on the left, only on the right.</summary>
    internal static (int Left, int Right)? LeftRight(string output)
    {
        var parts = output.Trim().Split(CountSeparators);
        return parts.Length == 2 && int.TryParse(parts[0], out int left) && int.TryParse(parts[1], out int right) ? (left, right) : null;
    }

    /// <summary>Lines added and deleted in <c>git diff --numstat</c> output (binary files, "-\t-", count as none).</summary>
    internal static (int Added, int Deleted) Numstat(string output)
    {
        long added = 0, deleted = 0;
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            int tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            var rest = line[(tab + 1)..];
            int tab2 = rest.IndexOf('\t');
            if (tab2 <= 0) continue;
            if (int.TryParse(line[..tab], out int a)) added += a;
            if (int.TryParse(rest[..tab2], out int r)) deleted += r;
        }
        return ((int)Math.Min(added, int.MaxValue), (int)Math.Min(deleted, int.MaxValue));
    }
}

/// <summary>Outside erikterm: git runs on every prompt, with a time limit; past it only the branch (from HEAD) shows.</summary>
/// <param name="lines">Whether the lines added and deleted are shown (the diff segment); git isn't asked for them otherwise.</param>
internal sealed class LocalGitSource(int timeoutMs, bool lines = true) : IGitSource
{
    public GitPromptInfo? Get(GitHead head) => PromptGit.Run(head, timeoutMs, lines, soon: true) ?? GitPromptInfo.BranchOnly(head);
}

/// <summary>
/// Inside erikterm: the instance answers from what git said last time and runs git again in the background after each
/// prompt, at most one run per repository at a time (a prompt during a run asks for one more after it). When the files
/// in .git moved since (a commit, checkout, add, fetch or stash: <see cref="GitHead.Stamp"/>) or the repository is new, the
/// answer waits for the run up to <c>waitMs</c>, so the prompt after such a command is current; edits in the work tree
/// show from the prompt after next. A shell that is sent the prompt again once git is done waits less:
/// <see cref="ThenRedrawn"/>, up to <c>redrawnWaitMs</c> (<c>waitMs</c> when not given).
/// <para>
/// Everybody in a repository shares its answer, but not everybody shows the lines added and deleted. In a big
/// repository they are counted only when somebody asked for them lately (<see cref="LinesKeptMs"/>); an answer without them says so
/// (<see cref="GitPromptInfo.LinesCounted"/>) and isn't current for somebody who does show them.
/// </para>
/// </summary>
internal sealed class CachedGitSource(int waitMs, int gitTimeoutMs = 3000, Func<GitHead, GitAsk, GitPromptInfo?>? run = null, int? redrawnWaitMs = null) : IGitSource
{
    private sealed class Entry
    {
        public GitPromptInfo? Info;
        public long InfoStamp;
        /// <summary>The trust answers' count when git was asked (<see cref="GitTrustStore.Epoch"/>): an answer since may have turned the status on or off.</summary>
        public int InfoEpoch;
        public Task? Running;
        public bool Again;
        /// <summary>Somebody waits for the run going on, or for the one after it.</summary>
        public bool Soon;
        public long UsedAt;
        /// <summary>When somebody last asked for the changed lines too; null: nobody did.</summary>
        public long? LinesAskedAt;
    }

    private const int MaxRepos = 64;
    /// <summary>How long a background run that nobody waits for waits before it starts (see <see cref="RunLater"/>).</summary>
    internal const int StartDelayMs = 3;
    /// <summary>How long after somebody asked for the changed lines every run still counts them, so callers who don't ask leave them current.</summary>
    internal const int LinesKeptMs = 10 * 60_000;
    private readonly ConcurrentDictionary<string, Entry> _repos = new(StringComparer.Ordinal);
    private readonly Func<GitHead, GitAsk, GitPromptInfo?> _run = run ?? RunGit;

    public GitPromptInfo? Get(GitHead head) => Get(head, lines: true);

    public GitPromptInfo? Get(GitHead head, bool lines) => Get(head, lines, waitMs);

    /// <summary>A run for a prompt that is on the screen already: nobody waits for it, so it takes the least work rather than the least time.</summary>
    public void Look(GitHead head, bool lines)
    {
        var e = _repos.GetOrAdd(head.Root, _ => new Entry());
        lock (e)
        {
            Asked(e, lines);
            Refresh(e, head, delayMs: 0, soon: false);
        }
        Prune();
    }

    private static void Asked(Entry e, bool lines)
    {
        e.UsedAt = Environment.TickCount64;
        if (lines) e.LinesAskedAt = e.UsedAt;
    }

    private GitPromptInfo? Get(GitHead head, bool lines, int waitAtMostMs)
    {
        var e = _repos.GetOrAdd(head.Root, _ => new Entry());
        Task running;
        bool current;
        lock (e)
        {
            Asked(e, lines);
            current = e.Info is { } info && (info.LinesCounted || !lines) && e.InfoStamp == head.Stamp && e.InfoEpoch == GitTrustStore.Epoch;
            running = Refresh(e, head, current ? StartDelayMs : 0, soon: true);
        }
        if (!current) running.Wait(waitAtMostMs);
        Prune();
        return Cached(e, head);
    }

    /// <summary>
    /// The run for <paramref name="root"/> still going (started by the last <see cref="Get(GitHead)"/>), or null when none is: what a
    /// prompt that wants to be redrawn once git has spoken waits for.
    /// </summary>
    public Task? Pending(string root) =>
        _repos.TryGetValue(root, out var e) && e.Running is { IsCompleted: false } running ? running : null;

    /// <summary>
    /// The same cache and runs for a prompt that is drawn again once git is done (<see cref="Pending"/>): it waits only as
    /// long as nobody notices, which most repositories need no more than.
    /// </summary>
    public IGitSource ThenRedrawn => _thenRedrawn ??= new RedrawnSource(this, redrawnWaitMs ?? waitMs);

    private IGitSource? _thenRedrawn;

    private sealed class RedrawnSource(CachedGitSource owner, int waitAtMostMs) : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => Get(head, lines: true);

        public GitPromptInfo? Get(GitHead head, bool lines) => owner.Get(head, lines, waitAtMostMs);
    }

    /// <summary>What <see cref="Get(GitHead)"/> would answer from the cache right now, without starting a run or waiting for one.</summary>
    public IGitSource Peek => _peek ??= new PeekSource(this);

    private IGitSource? _peek;

    private sealed class PeekSource(CachedGitSource owner) : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) =>
            owner._repos.TryGetValue(head.Root, out var e) ? Cached(e, head) : GitPromptInfo.BranchOnly(head);
    }

    /// <summary>The entry's answer for <paramref name="head"/>: only the branch while git hasn't spoken, or for another branch since.</summary>
    private static GitPromptInfo Cached(Entry e, GitHead head)
    {
        lock (e)
        {
            if (e.Info is null) return GitPromptInfo.BranchOnly(head);
            // "Branch only" from before an answer to the trust question says nothing now: the run that is under way will.
            if (e.InfoEpoch != GitTrustStore.Epoch && e.Info.Limited is not null) return GitPromptInfo.BranchOnly(head);
            if (e.InfoStamp == head.Stamp || e.Info.Branch == head.Branch) return e.Info;
            return GitPromptInfo.BranchOnly(head); // another branch since: no counts rather than the old branch's
        }
    }

    /// <summary>Starts a run unless one is going (then asks it to go once more); the run to wait for. Called under the entry's lock.</summary>
    private Task Refresh(Entry e, GitHead head, int delayMs, bool soon)
    {
        e.Soon |= soon;
        if (e.Running is { IsCompleted: false } busy)
        {
            e.Again = true;
            return busy;
        }
        return e.Running = delayMs > 0 ? RunLater(e, head, delayMs) : Task.Run(() => RunLoop(e, head));
    }

    /// <summary>
    /// A run that isn't waited for starts a moment later: starting git (fork) right while the prompt is answered holds the
    /// answer up.
    /// </summary>
    private async Task RunLater(Entry e, GitHead head, int delayMs)
    {
        await Task.Delay(delayMs).ConfigureAwait(false);
        RunLoop(e, head);
    }

    private void RunLoop(Entry e, GitHead head)
    {
        while (true)
        {
            long stamp = head.Stamp;
            int epoch = GitTrustStore.Epoch;
            var info = _run(head, NextAsk(e));
            lock (e)
            {
                if (info is not null) (e.Info, e.InfoStamp, e.InfoEpoch) = (info, stamp, epoch);
                if (!e.Again) return;
                e.Again = false;
            }
            head = GitHead.Find(head.Root) ?? head; // the run asked for after this one sees the files as they are now
        }
    }

    /// <summary>
    /// The lines are left out only in a big repository: in a small one the second git is done before the first and
    /// leaving it out made the prompt no sooner.
    /// </summary>
    internal static GitPromptInfo? RunGit(GitHead head, GitAsk ask) =>
        PromptGit.Run(head, ask.TimeoutMs, ask.Lines || !GitUntracked.IsBig(head, GitUntracked.BigIndexBytes), ask.Soon);

    /// <summary>What the run about to start is for, from who asked since the one before it.</summary>
    private GitAsk NextAsk(Entry e)
    {
        lock (e)
        {
            bool lines = e.LinesAskedAt is { } at && Environment.TickCount64 - at < LinesKeptMs;
            var ask = new GitAsk(gitTimeoutMs, lines, e.Soon);
            e.Soon = false;
            return ask;
        }
    }

    /// <summary>Forgets the least recently used repositories past <see cref="MaxRepos"/>.</summary>
    private void Prune()
    {
        if (_repos.Count <= MaxRepos) return;
        foreach (var kv in _repos.OrderBy(kv => kv.Value.UsedAt).Take(_repos.Count - MaxRepos).Where(kv => kv.Value.Running is null or { IsCompleted: true }))
            _repos.TryRemove(kv);
    }
}
