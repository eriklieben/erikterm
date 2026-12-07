namespace ErikTerm.App.Integrations.Ci;

/// <summary>Where a repository's pull requests and builds live, picked from its remote (<see cref="CiRemote"/>).</summary>
internal enum CiHost : byte { GitHub, AzureDevOps }

/// <summary>
/// The state of one check, job, pipeline run or policy. <see cref="Waiting"/>: it can't start yet, for another job, an
/// approval or a reviewer; <see cref="Queued"/>: it will start on its own.
/// </summary>
internal enum CiMark : byte { Queued, Running, Waiting, Pass, Fail, Skipped }

/// <summary>A pull request's state: open (Azure DevOps "active"), merged ("completed") or closed ("abandoned").</summary>
internal enum CiPrState : byte { Open, Merged, Closed }

/// <summary>
/// Whether the host would merge the PR now: <see cref="Clean"/> yes; <see cref="Blocked"/> not yet (a review, a rule, a
/// draft); <see cref="Behind"/> the base branch moved on and the repository wants the branch up to date first;
/// <see cref="Conflicts"/> it can't merge without resolving them; <see cref="Unknown"/> not worked out yet (GitHub
/// computes it on request).
/// </summary>
internal enum CiMergeable : byte { Unknown, Clean, Blocked, Behind, Conflicts }

/// <summary>How a fetch went: an answer, nothing there, or why there's no answer.</summary>
internal enum CiOutcome : byte { Ok, NotFound, Offline, SignedOut, NoExtension, RateLimited, TimedOut, Failed }

/// <summary>
/// One row of the expanded box: a check, a job, a pipeline run, a stage or a policy. <see cref="Detail"/> stands in for
/// the duration on the right ("1 of 2", "waits for tests"); <see cref="RunId"/> and <see cref="Url"/> are what Enter and
/// o open.
/// </summary>
internal sealed record CiRow(string Name, CiMark Mark, DateTimeOffset? Started = null, DateTimeOffset? Finished = null,
    string? Detail = null, long RunId = 0, string? Url = null)
{
    /// <summary>How long it ran (finished) or has been running (<paramref name="now"/>), or null when it hasn't started.</summary>
    public TimeSpan? Duration(DateTimeOffset now)
    {
        if (Started is not { } s) return null;
        var end = Finished ?? (Mark is CiMark.Running ? now : (DateTimeOffset?)null);
        return end is { } e && e >= s ? e - s : null;
    }

    public bool IsDone => Mark is CiMark.Pass or CiMark.Fail or CiMark.Skipped;
}

/// <summary>
/// A pull request with what runs on it. <see cref="Checks"/>: GitHub's checks, or Azure DevOps' pipeline runs;
/// <see cref="Policies"/>: Azure DevOps' branch policies (GitHub: none); <see cref="Reviews"/>: GitHub's review line.
/// </summary>
internal sealed record CiPr
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string? Url { get; init; }
    public CiPrState State { get; init; }
    public string Head { get; init; } = "";
    public string Base { get; init; } = "";
    public string? MergeCommit { get; init; }
    public DateTimeOffset? MergedAt { get; init; }
    public bool Draft { get; init; }
    /// <summary>The commit at the PR's head, which its checks ran on (null when the host didn't say).</summary>
    public string? HeadCommit { get; init; }
    public CiMergeable Mergeable { get; init; }
    /// <summary>What holds a <see cref="CiMergeable.Blocked"/> PR back, in a few words ("review required"), when known.</summary>
    public string? BlockedBy { get; init; }
    public IReadOnlyList<CiRow> Checks { get; init; } = [];
    public IReadOnlyList<CiRow> Policies { get; init; } = [];
    public CiRow? Reviews { get; init; }

    /// <summary>
    /// GitHub: the same answer as the tab badge's status (gh's PR fields hold both), so one fetch feeds the badge too
    /// (WindowGitHub.Feed). Not part of <see cref="Equivalent"/>: it says nothing the rows don't.
    /// </summary>
    public GitHubStatus? Badge { get; init; }

    public bool Equivalent(CiPr? o) => o is not null && Number == o.Number && Title == o.Title && State == o.State && Head == o.Head
        && Base == o.Base && MergeCommit == o.MergeCommit && Draft == o.Draft && Reviews == o.Reviews
        && HeadCommit == o.HeadCommit && Mergeable == o.Mergeable && BlockedBy == o.BlockedBy
        && Checks.SequenceEqual(o.Checks) && Policies.SequenceEqual(o.Policies);
}

/// <summary>
/// A build of the base branch: the run (or runs) for the merge commit after a merge, else its latest. <see cref="Rows"/>:
/// its jobs or stages, else the runs themselves. <see cref="AlsoCovers"/>: other pull requests merged into the same
/// (batched) run.
/// </summary>
internal sealed record CiBuild
{
    public string Branch { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Commit { get; init; }
    public CiMark Mark { get; init; }
    public IReadOnlyList<CiRow> Rows { get; init; } = [];
    public IReadOnlyList<int> AlsoCovers { get; init; } = [];
    public string? Url { get; init; }
    public long RunId { get; init; }

    public bool Equivalent(CiBuild? o) => o is not null && Branch == o.Branch && Title == o.Title && Commit == o.Commit && Mark == o.Mark
        && Url == o.Url && RunId == o.RunId && Rows.SequenceEqual(o.Rows) && AlsoCovers.SequenceEqual(o.AlsoCovers);
}

/// <summary>Counts of a list of rows, and the mark they add up to.</summary>
internal readonly record struct CiSummary(CiMark Mark, int Total, int Failed, int Running, int Passed, int Waiting)
{
    public int Done => Total - Running - Waiting;
    public bool Any => Total > 0;
    public bool Settled => Total > 0 && Running == 0 && Waiting == 0;

    /// <summary>
    /// A failure fails the lot; else anything not finished keeps it running; else it passed. Queued and waiting rows count
    /// as not finished (<see cref="Waiting"/>), skipped ones as passed.
    /// </summary>
    public static CiSummary Of(IReadOnlyList<CiRow> rows)
    {
        int failed = 0, running = 0, passed = 0, waiting = 0;
        foreach (var r in rows)
        {
            switch (r.Mark)
            {
                case CiMark.Fail: failed++; break;
                case CiMark.Running: running++; break;
                case CiMark.Queued or CiMark.Waiting: waiting++; break;
                default: passed++; break;
            }
        }
        CiMark mark;
        if (failed > 0) mark = CiMark.Fail;
        else if (running > 0 || waiting > 0) mark = CiMark.Running;
        else mark = CiMark.Pass;
        return new CiSummary(mark, rows.Count, failed, running, passed, waiting);
    }

    /// <summary>"2 failed, 1 running, 3 passed" (only the parts there are; "1 waiting" for queued and waiting ones).</summary>
    public string Counts(string passedWord = "passed")
    {
        var parts = new List<string>(4);
        if (Failed > 0) parts.Add($"{Failed} failed");
        if (Running > 0) parts.Add($"{Running} running");
        if (Passed > 0) parts.Add($"{Passed} {passedWord}");
        if (Waiting > 0) parts.Add($"{Waiting} waiting");
        return string.Join(", ", parts);
    }
}

/// <summary>Sorting for the expanded box: failing first, then running, then waiting, then passed and skipped.</summary>
internal static class CiOrder
{
    public static int Rank(CiMark m) => m switch
    {
        CiMark.Fail => 0,
        CiMark.Running => 1,
        CiMark.Waiting or CiMark.Queued => 2,
        CiMark.Pass => 3,
        _ => 4,
    };

    /// <summary>The rows in box order; stable within a rank, so the provider's order holds there.</summary>
    public static List<CiRow> Sorted(IEnumerable<CiRow> rows) => [.. rows.Select((r, i) => (r, i)).OrderBy(t => Rank(t.r.Mark)).ThenBy(t => t.i).Select(t => t.r)];

    /// <summary>"4m 12s", "38s", "1h 02m".</summary>
    public static string Duration(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes:00}m";
        if (d.TotalMinutes >= 1) return $"{(int)d.TotalMinutes}m {d.Seconds:00}s";
        return $"{(int)d.TotalSeconds}s";
    }

    /// <summary>"12 s ago", "4 min ago", "2 h ago".</summary>
    public static string Ago(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalMinutes < 1) return $"{(int)d.TotalSeconds} s ago";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        return $"{(int)d.TotalHours} h ago";
    }
}
