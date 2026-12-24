using System.Globalization;

namespace ErikTerm.App.Integrations.Ci;

/// <summary>
/// GitHub through gh: the pull request with its checks rollup and reviews (<c>gh pr view --json …</c>, one GraphQL call),
/// and the base branch's workflow runs (<c>gh run list</c>, with each run's jobs from <c>gh run view --json jobs</c>
/// when the box shows them). Conditional requests (If-None-Match) aren't used: gh pr view is a GraphQL query, which
/// has no ETags, and at 30 s it stays far inside GitHub's hourly budget.
/// </summary>
internal sealed class GitHubCi(CiRun run) : ICiProvider
{
    private const string Json = "--json";
    public const int TimeoutMs = 15_000;

    /// <summary>The fields <c>gh pr view</c> is asked for.</summary>
    public const string PrFields = "number,title,state,url,isDraft,reviewDecision,statusCheckRollup,headRefName,baseRefName,mergeCommit,mergedAt,latestReviews,headRefOid,mergeable,mergeStateStatus";

    /// <summary>The fields <c>gh run list</c> is asked for.</summary>
    public const string RunFields = "databaseId,name,workflowName,status,conclusion,url,headSha,event,startedAt,updatedAt";

    /// <summary>How many runs' jobs one fetch reads at most (one gh call each).</summary>
    public const int MaxDetailedRuns = 3;

    public CiHost Host => CiHost.GitHub;
    public string Tool => "gh";
    public string LoginHint => "gh auth login";
    public string PrPrefix => "#";

    /// <summary>The argv for the PR: by number when known, else the branch's.</summary>
    public static string[] PrArgv(in CiQuery q) =>
        ["gh", "pr", "view", q.Pr > 0 ? q.Pr.ToString(CultureInfo.InvariantCulture) : q.Branch, Json, PrFields];

    public CiResult<CiPr> PullRequest(in CiQuery q)
    {
        if (q.Pr <= 0 && !CiText.IsBranch(q.Branch)) return CiResult<CiPr>.Not(CiOutcome.NotFound);
        var r = run(PrArgv(in q), q.Root, TimeoutMs);
        if (!r.Ok) return CiResult<CiPr>.Not(GitHubParser.IsNoPr(r.Stderr) ? CiOutcome.NotFound : CiText.Classify(in r));
        return GitHubParser.ParsePr(r.Stdout) is { Number: > 0 } pr
            ? CiResult<CiPr>.Of(FromPr(pr) with { Badge = GitHubParser.FromPr(pr) })
            : CiResult<CiPr>.Not(CiOutcome.Failed);
    }

    /// <summary>The box's view of gh's PR: its checks as rows, and a review row.</summary>
    public static CiPr FromPr(GhPullRequest pr) => new()
    {
        Number = pr.Number,
        Title = pr.Title ?? "",
        Url = GitHubParser.IsGitHubUrl(pr.Url) ? pr.Url : null,
        State = pr.State?.ToUpperInvariant() switch { "MERGED" => CiPrState.Merged, "CLOSED" => CiPrState.Closed, _ => CiPrState.Open },
        Head = pr.HeadRefName ?? "",
        Base = pr.BaseRefName ?? "",
        MergeCommit = CiText.IsCommit(pr.MergeCommit?.Oid) ? pr.MergeCommit!.Oid : null,
        MergedAt = CiText.Time(pr.MergedAt),
        Draft = pr.IsDraft,
        Checks = pr.StatusCheckRollup is { } checks ? [.. checks.Select(Check)] : [],
        Reviews = Reviews(pr.ReviewDecision, pr.LatestReviews),
        HeadCommit = CiText.IsCommit(pr.HeadRefOid) ? pr.HeadRefOid : null,
        Mergeable = Mergeable(pr.Mergeable, pr.MergeStateStatus, pr.IsDraft),
        BlockedBy = BlockedBy(pr.MergeStateStatus, pr.ReviewDecision, pr.IsDraft),
    };

    /// <summary>
    /// gh's <c>mergeable</c> and <c>mergeStateStatus</c> as one answer. UNSTABLE (a check that isn't required failed)
    /// and HAS_HOOKS merge; conflicts win over everything else.
    /// </summary>
    public static CiMergeable Mergeable(string? mergeable, string? state, bool draft)
    {
        if (string.Equals(mergeable, "CONFLICTING", StringComparison.OrdinalIgnoreCase)) return CiMergeable.Conflicts;
        if (draft) return CiMergeable.Blocked;
        return state?.ToUpperInvariant() switch
        {
            "CLEAN" or "HAS_HOOKS" or "UNSTABLE" => CiMergeable.Clean,
            "BLOCKED" or "DRAFT" => CiMergeable.Blocked,
            "BEHIND" => CiMergeable.Behind,
            "DIRTY" => CiMergeable.Conflicts,
            _ => CiMergeable.Unknown,
        };
    }

    /// <summary>Why a blocked PR waits: a draft, a review, else a rule of the branch's protection.</summary>
    public static string? BlockedBy(string? state, string? decision, bool draft)
    {
        if (draft || string.Equals(state, "DRAFT", StringComparison.OrdinalIgnoreCase)) return "draft";
        if (!string.Equals(state, "BLOCKED", StringComparison.OrdinalIgnoreCase)) return null;
        return decision?.ToUpperInvariant() switch
        {
            "REVIEW_REQUIRED" => "review required",
            "CHANGES_REQUESTED" => "changes requested",
            _ => "branch protection",
        };
    }

    /// <summary>A check of the rollup: a CheckRun (status, conclusion) or a commit status (state).</summary>
    public static CiRow Check(GhCheck c)
    {
        string name = c.Name ?? c.Context ?? "check";
        string? url = c.DetailsUrl ?? c.TargetUrl;
        CiMark mark;
        if (c.State is { Length: > 0 } state && c.Status is null)
            mark = state.ToUpperInvariant() switch { "SUCCESS" => CiMark.Pass, "FAILURE" or "ERROR" => CiMark.Fail, _ => CiMark.Running };
        else mark = Mark(c.Status, c.Conclusion);
        return new CiRow(name, mark, CiText.Time(c.StartedAt), mark is CiMark.Running ? null : CiText.Time(c.CompletedAt),
            RunId: GitHubParser.RunIdFromUrl(url), Url: GitHubParser.IsGitHubUrl(url) ? url : null);
    }

    /// <summary>A check run's, job's or workflow run's mark (gh writes these upper case in the rollup, lower case elsewhere).</summary>
    public static CiMark Mark(string? status, string? conclusion)
    {
        switch (status?.ToUpperInvariant())
        {
            case "IN_PROGRESS": return CiMark.Running;
            case "QUEUED" or "REQUESTED" or "PENDING": return CiMark.Queued;
            case "WAITING": return CiMark.Waiting;
            case "COMPLETED" or null or "": break;
            default: return CiMark.Running;
        }
        return conclusion?.ToUpperInvariant() switch
        {
            "SUCCESS" => CiMark.Pass,
            "NEUTRAL" or "SKIPPED" => CiMark.Skipped,
            "FAILURE" or "TIMED_OUT" or "CANCELLED" or "ACTION_REQUIRED" or "STARTUP_FAILURE" or "STALE" => CiMark.Fail,
            null or "" => status is null or "" ? CiMark.Queued : CiMark.Pass,
            _ => CiMark.Pass,
        };
    }

    /// <summary>
    /// The review row: approved, changes requested, or a review still required ("none yet", or how many approved so far);
    /// null when no review is required and none was given.
    /// </summary>
    public static CiRow? Reviews(string? decision, List<GhReview>? latest)
    {
        int approved = latest?.Count(r => string.Equals(r.State, "APPROVED", StringComparison.OrdinalIgnoreCase)) ?? 0;
        string? Approvals() => approved > 0 ? $"{approved} approved" : null;
        return decision?.ToUpperInvariant() switch
        {
            "APPROVED" => new CiRow("approved", CiMark.Pass, Detail: Approvals()),
            "CHANGES_REQUESTED" => new CiRow("changes requested", CiMark.Fail),
            "REVIEW_REQUIRED" => new CiRow("review required", CiMark.Waiting, Detail: Approvals() ?? "none yet"),
            _ => approved > 0 ? new CiRow("approved", CiMark.Pass, Detail: Approvals()) : null,
        };
    }

    public const string RepoMergeFields = "squashMergeAllowed,mergeCommitAllowed,rebaseMergeAllowed";

    public CiMergeHow? MergeHow(in CiQuery q, ErikTerm.Config.PrMergeMethod setting, out string? error)
    {
        error = null;
        switch (setting)
        {
            case ErikTerm.Config.PrMergeMethod.Squash: return CiMergeHow.Squash;
            case ErikTerm.Config.PrMergeMethod.Merge: return CiMergeHow.Merge;
            case ErikTerm.Config.PrMergeMethod.Rebase: return CiMergeHow.Rebase;
        }
        var r = run(["gh", "repo", "view", Json, RepoMergeFields], q.Root, TimeoutMs);
        if (r.Ok && AllowedMerge(r.Stdout) is { } how) return how;
        error = r.Ok ? "the repository allows no merge method gh knows" : "gh couldn't say which merge methods the repository allows";
        return null;
    }

    /// <summary><c>gh repo view --json squashMergeAllowed,…</c>: squash when allowed, else a merge commit, else rebase.</summary>
    public static CiMergeHow? AllowedMerge(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool Allowed(string name) => root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(name, out var v)
                && v.ValueKind == System.Text.Json.JsonValueKind.True;
            if (Allowed("squashMergeAllowed")) return CiMergeHow.Squash;
            if (Allowed("mergeCommitAllowed")) return CiMergeHow.Merge;
            return Allowed("rebaseMergeAllowed") ? CiMergeHow.Rebase : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// <c>gh pr merge N --squash --match-head-commit SHA</c>: gh refuses when the head moved on since. No
    /// <c>--delete-branch</c>: it would switch the local checkout (a worktree, often) to the base branch.
    /// </summary>
    public string? Merge(in CiQuery q, string[] argv)
    {
        var r = run(argv, q.Root, CiText.MergeTimeoutMs);
        return CiText.MergeError(in r);
    }

    public string[] MergeArgv(in CiQuery q, int pr, CiMergeHow how, string? head)
    {
        string flag = how switch { CiMergeHow.Merge => "--merge", CiMergeHow.Rebase => "--rebase", _ => "--squash" };
        string[] argv = ["gh", "pr", "merge", pr.ToString(CultureInfo.InvariantCulture), flag];
        return CiText.IsCommit(head) ? [.. argv, "--match-head-commit", head!] : argv;
    }

    /// <summary>The argv for the base branch's runs: those of a commit, or the branch's latest pushes.</summary>
    public static string[] RunsArgv(string baseBranch, string? mergeCommit) => mergeCommit is not null
        ? ["gh", "run", "list", "--commit", mergeCommit, "--limit", "20", Json, RunFields]
        : ["gh", "run", "list", "--branch=" + baseBranch, "--event", "push", "--limit", "10", Json, RunFields];

    public CiResult<CiBuild> BaseBuild(in CiQuery q, string baseBranch, string? mergeCommit, bool detailed)
    {
        if (!CiText.IsBranch(baseBranch) || (mergeCommit is not null && !CiText.IsCommit(mergeCommit))) return CiResult<CiBuild>.Not(CiOutcome.NotFound);
        var r = run(RunsArgv(baseBranch, mergeCommit), q.Root, TimeoutMs);
        if (!r.Ok) return CiResult<CiBuild>.Not(CiText.Classify(in r));
        if (GitHubParser.ParseRuns(r.Stdout) is not { } runs) return CiResult<CiBuild>.Not(CiOutcome.Failed);
        var picked = PickRuns(runs, mergeCommit);
        if (picked.Count == 0) return CiResult<CiBuild>.Not(CiOutcome.NotFound);
        List<CiRow>? jobs = null;
        if (detailed)
        {
            jobs = [];
            foreach (var one in picked.Take(MaxDetailedRuns))
            {
                var v = run(["gh", "run", "view", one.DatabaseId.ToString(CultureInfo.InvariantCulture), Json, "jobs"], q.Root, TimeoutMs);
                if (!v.Ok) return CiResult<CiBuild>.Not(CiText.Classify(in v));
                if (ParseJobs(v.Stdout) is not { } view) return CiResult<CiBuild>.Not(CiOutcome.Failed);
                jobs.AddRange(Jobs(view, one));
            }
        }
        return CiResult<CiBuild>.Of(Build(baseBranch, picked, jobs));
    }

    /// <summary>The runs of the commit asked for, else those of the newest commit in the list (gh lists newest first).</summary>
    public static List<GhRun> PickRuns(List<GhRun> runs, string? mergeCommit)
    {
        string? sha = mergeCommit ?? runs.FirstOrDefault()?.HeadSha;
        if (sha is null) return [.. runs.Take(1)];
        return [.. runs.Where(r => string.Equals(r.HeadSha, sha, StringComparison.OrdinalIgnoreCase))];
    }

    public static GhRunView? ParseJobs(string json)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize(json, GhJsonContext.Default.GhRunView); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>A run's jobs as rows (the run's id on each, so Enter opens that run's log).</summary>
    public static IEnumerable<CiRow> Jobs(GhRunView view, GhRun run) => (view.Jobs ?? []).Select(j =>
    {
        var mark = Mark(j.Status, j.Conclusion);
        return new CiRow(j.Name ?? "job", mark, CiText.Time(j.StartedAt), mark is CiMark.Running ? null : CiText.Time(j.CompletedAt),
            Detail: mark is CiMark.Waiting or CiMark.Queued ? "waiting" : null, RunId: run.DatabaseId,
            Url: JobUrl(j, run));
    });

    /// <summary>The job's own link, else its run's (only GitHub links).</summary>
    private static string? JobUrl(GhJob j, GhRun run)
    {
        if (GitHubParser.IsGitHubUrl(j.Url)) return j.Url;
        return GitHubParser.IsGitHubUrl(run.Url) ? run.Url : null;
    }

    /// <summary>The build: its runs, with their jobs as rows when read, else the runs themselves.</summary>
    public static CiBuild Build(string baseBranch, List<GhRun> runs, List<CiRow>? jobs)
    {
        var runRows = runs.Select(r =>
        {
            var mark = Mark(r.Status, r.Conclusion);
            return new CiRow(r.WorkflowName ?? r.Name ?? "workflow", mark, CiText.Time(r.StartedAt), mark is CiMark.Running ? null : CiText.Time(r.UpdatedAt),
                RunId: r.DatabaseId, Url: GitHubParser.IsGitHubUrl(r.Url) ? r.Url : null);
        }).ToList();
        var rows = jobs is { Count: > 0 } ? jobs : runRows;
        var summary = CiSummary.Of(runRows);
        // The run worth opening: a failed one, else a running one, else the first.
        var main = runRows.FirstOrDefault(r => r.Mark == CiMark.Fail) ?? runRows.FirstOrDefault(r => !r.IsDone) ?? runRows[0];
        return new CiBuild
        {
            Branch = baseBranch,
            Title = string.Join(", ", runRows.Select(r => r.Name).Distinct()),
            Commit = runs[0].HeadSha,
            Mark = summary.Mark,
            Rows = rows,
            Url = main.Url,
            RunId = main.RunId,
        };
    }

    /// <summary>
    /// <c>gh run view ID --log-failed</c> for a failed row; <c>gh run view ID</c> (its jobs and steps, so far) otherwise.
    /// </summary>
    public string[]? LogCommand(CiRow row)
    {
        if (row.RunId <= 0) return null;
        string id = row.RunId.ToString(CultureInfo.InvariantCulture);
        return row.Mark == CiMark.Fail ? ["gh", "run", "view", id, "--log-failed"] : ["gh", "run", "view", id];
    }

    /// <summary>
    /// <c>gh run view ID --log-failed</c> once per run of the rows: each row's job's failed steps (all the run's failed
    /// jobs when no job carries a row's name). A row without a run (a commit status, SonarCloud) is its name and link.
    /// </summary>
    public CiFailureLogs FailureLogs(in CiQuery q, IReadOnlyList<CiRow> rows)
    {
        var jobs = new List<CiJobLog>();
        string? note = null;
        foreach (var row in rows.Where(r => r.RunId <= 0)) jobs.Add(new CiJobLog(row.Name, [], row.Url));
        foreach (var group in rows.Where(r => r.RunId > 0).GroupBy(r => r.RunId).Take(CiFailures.MaxRuns))
        {
            var r = run(["gh", "run", "view", group.Key.ToString(CultureInfo.InvariantCulture), "--log-failed"], q.Root, LogTimeoutMs);
            var logs = r.Ok ? CiFailures.ParseGhLog(r.Stdout) : [];
            if (logs.Count == 0)
            {
                note ??= r.Ok ? "gh printed no failed steps for some of these" : $"gh couldn't read some logs ({CiFailures.FirstLine(r.Stderr) ?? CiText.Classify(in r).ToString()})";
                jobs.AddRange(group.Select(row => new CiJobLog(row.Name, [], row.Url)));
                continue;
            }
            jobs.AddRange(Matched(group.ToList(), logs));
        }
        return new CiFailureLogs(jobs, note is null ? null : note + ": those are names and links only.");
    }

    /// <summary>A run's job logs for its rows: those named like a row (with the row's link), else all of them.</summary>
    public static IEnumerable<CiJobLog> Matched(List<CiRow> rows, List<CiJobLog> logs)
    {
        var named = logs.Where(l => rows.Any(r => string.Equals(r.Name, l.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(l => l with { Url = rows.First(r => string.Equals(r.Name, l.Name, StringComparison.OrdinalIgnoreCase)).Url }).ToList();
        if (named.Count == 0) return logs.Select(l => l with { Url = rows[0].Url });
        var unmatched = rows.Where(r => !logs.Any(l => string.Equals(r.Name, l.Name, StringComparison.OrdinalIgnoreCase))).Select(r => new CiJobLog(r.Name, [], r.Url));
        return named.Concat(unmatched);
    }

    /// <summary>A log takes longer than a JSON answer: gh downloads the run's log archive.</summary>
    public const int LogTimeoutMs = 45_000;
}
