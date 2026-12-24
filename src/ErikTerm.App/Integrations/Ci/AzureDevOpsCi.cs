using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ErikTerm.App.Integrations.Ci;

// The JSON az prints (the azure-devops extension). Keys are the SDK models' attribute names in camelCase, enums are the
// server's camelCase strings ("active", "inProgress"), dates ISO strings with "+00:00"; every key is optional here.

/// <summary><c>az repos pr list</c> / <c>az repos pr show</c>: a GitPullRequest.</summary>
internal sealed class AdoPr
{
    public int PullRequestId { get; set; }
    public string? Title { get; set; }
    public string? Status { get; set; }               // active, completed, abandoned
    public bool? IsDraft { get; set; }
    public string? SourceRefName { get; set; }        // refs/heads/…
    public string? TargetRefName { get; set; }
    public string? ClosedDate { get; set; }
    public AdoCommitRef? LastMergeCommit { get; set; }
    public List<AdoReviewer>? Reviewers { get; set; }
    public List<AdoWorkItemRef>? WorkItemRefs { get; set; } // pr show only
    public string? MergeStatus { get; set; }          // notSet, queued, conflicts, succeeded, rejectedByPolicy, failure
    public AdoCommitRef? LastMergeSourceCommit { get; set; }
}

internal sealed class AdoCommitRef
{
    public string? CommitId { get; set; }
}

/// <summary>A reviewer: vote 10 approved, 5 approved with suggestions, 0 none, -5 waiting for the author, -10 rejected.</summary>
internal sealed class AdoReviewer
{
    public string? DisplayName { get; set; }
    public int? Vote { get; set; }
    public bool? IsRequired { get; set; }
}

internal sealed class AdoWorkItemRef
{
    public string? Id { get; set; }
}

/// <summary><c>az repos pr policy list</c>: a PolicyEvaluationRecord.</summary>
internal sealed class AdoPolicy
{
    public string? Status { get; set; }               // queued, running, approved, rejected, notApplicable, broken
    public AdoPolicyConfiguration? Configuration { get; set; }
    public AdoPolicyContext? Context { get; set; }
}

internal sealed class AdoPolicyConfiguration
{
    public bool? IsBlocking { get; set; }
    public bool? IsEnabled { get; set; }
    public AdoPolicyType? Type { get; set; }
    public AdoPolicySettings? Settings { get; set; }
}

internal sealed class AdoPolicyType
{
    public string? DisplayName { get; set; }          // Build, Minimum number of reviewers, Work item linking, …
}

internal sealed class AdoPolicySettings
{
    public string? DisplayName { get; set; }          // a build validation's own name, when set
    public int? BuildDefinitionId { get; set; }
    public int? MinimumApproverCount { get; set; }
}

internal sealed class AdoPolicyContext
{
    public long? BuildId { get; set; }
    public bool? IsExpired { get; set; }
}

/// <summary><c>az pipelines runs list</c>: a Build.</summary>
internal sealed class AdoBuild
{
    public long Id { get; set; }
    public string? BuildNumber { get; set; }
    public string? Status { get; set; }               // notStarted, inProgress, completed, cancelling, postponed, none
    public string? Result { get; set; }               // succeeded, partiallySucceeded, failed, canceled, none
    public string? Reason { get; set; }
    public AdoDefinition? Definition { get; set; }
    public string? SourceBranch { get; set; }
    public string? SourceVersion { get; set; }
    public string? StartTime { get; set; }
    public string? FinishTime { get; set; }
}

internal sealed class AdoDefinition
{
    public long Id { get; set; }
    public string? Name { get; set; }
}

/// <summary><c>az devops invoke --area build --resource timeline</c>: a build's timeline.</summary>
internal sealed class AdoTimeline
{
    public List<AdoRecord>? Records { get; set; }
}

/// <summary>A timeline record: a Stage, Phase, Job, Task, Checkpoint or Checkpoint.Approval.</summary>
internal sealed class AdoRecord
{
    public string? Id { get; set; }
    public string? ParentId { get; set; }
    public string? Type { get; set; }
    public string? Name { get; set; }
    public string? State { get; set; }                // pending, inProgress, completed
    public string? Result { get; set; }               // succeeded, succeededWithIssues, failed, canceled, skipped, abandoned
    public string? StartTime { get; set; }
    public string? FinishTime { get; set; }
    public int? Order { get; set; }
    public AdoLogRef? Log { get; set; }
}

/// <summary>A timeline record's log: its id in the build's logs.</summary>
internal sealed class AdoLogRef
{
    public int Id { get; set; }
}

/// <summary><c>az devops invoke --area build --resource logs</c> for one log, asked for as JSON: its lines.</summary>
internal sealed class AdoLogLines
{
    public int Count { get; set; }
    public List<string>? Value { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(AdoPr))]
[JsonSerializable(typeof(List<AdoPr>))]
[JsonSerializable(typeof(List<AdoPolicy>))]
[JsonSerializable(typeof(List<AdoBuild>))]
[JsonSerializable(typeof(AdoTimeline))]
[JsonSerializable(typeof(AdoLogLines))]
internal sealed partial class AdoJsonContext : JsonSerializerContext;

/// <summary>
/// Azure DevOps through az and its azure-devops extension, with the organization, project and repository passed
/// explicitly (from the remote, never az's defaults or git detection): the PR (<c>az repos pr list|show</c>), its
/// pipeline runs (<c>az pipelines runs list</c> on refs/pull/N/merge) and branch policies (<c>az repos pr policy list</c>),
/// and the base branch's runs, found after a merge by <c>lastMergeCommit</c> against each run's <c>sourceVersion</c>;
/// a batched run that took several merges is found with <c>git merge-base --is-ancestor</c>. Stages come from the
/// build's timeline (<c>az devops invoke</c>). az prints no logs, so a run opens in the browser; for the agent, the failed
/// tasks' logs are read through <c>az devops invoke</c> too (<see cref="FailureLogs"/>).
/// </summary>
internal sealed partial class AzureDevOpsCi(CiRun run) : ICiProvider
{
    public const int TimeoutMs = 30_000; // az starts slowly (Python)

    public CiHost Host => CiHost.AzureDevOps;
    public string Tool => "az";
    public string LoginHint => "az login";
    public string PrPrefix => "!";

    private const string Az = "az";
    private const string Repos = "repos";

    /// <summary>
    /// The organization (its URL always starts with https://dev.azure.com/, so no other host is asked). The values that
    /// come from a remote URL or a branch (project, repository, branch) are passed as <c>--option=value</c> below, one
    /// argument each, so az can't read one as an option.
    /// </summary>
    internal static string[] Common(CiRemote r) => ["--org", r.OrgUrl, "--detect", "false", "--only-show-errors", "--output", "json"];

    /// <summary>The argv for the PR: <c>pr show</c> by number (it takes no project or repository), else the branch's open one.</summary>
    public static string[] PrArgv(in CiQuery q) => q.Pr > 0
        ? [Az, Repos, "pr", "show", "--id", q.Pr.ToString(CultureInfo.InvariantCulture), .. Common(q.Remote)]
        : [Az, Repos, "pr", "list", "--source-branch=" + q.Branch, "--status", "active", "--top", "1",
            "--project=" + q.Remote.Project, "--repository=" + q.Remote.Repo, .. Common(q.Remote)];

    public static string[] PolicyArgv(CiRemote r, int pr) => [Az, Repos, "pr", "policy", "list", "--id", pr.ToString(CultureInfo.InvariantCulture), .. Common(r)];

    public static string[] RunsArgv(CiRemote r, string branchRef, int top) =>
        ["az", "pipelines", "runs", "list", "--branch=" + branchRef, "--top", top.ToString(CultureInfo.InvariantCulture), "--project=" + r.Project, .. Common(r)];

    public static string[] TimelineArgv(CiRemote r, long buildId) =>
        ["az", "devops", "invoke", "--area", "build", "--resource", "timeline",
            "--route-parameters", "project=" + r.Project, "buildId=" + buildId.ToString(CultureInfo.InvariantCulture), .. Common(r)];

    public CiResult<CiPr> PullRequest(in CiQuery q)
    {
        if (q.Pr <= 0 && !CiText.IsBranch(q.Branch)) return CiResult<CiPr>.Not(CiOutcome.NotFound);
        var r = run(PrArgv(in q), q.Root, TimeoutMs);
        if (!r.Ok) return CiResult<CiPr>.Not(IsNotFound(r.Stderr) ? CiOutcome.NotFound : CiText.Classify(in r));
        AdoPr? pr = q.Pr > 0 ? Parse(r.Stdout, AdoJsonContext.Default.AdoPr) : Parse(r.Stdout, AdoJsonContext.Default.ListAdoPr)?.FirstOrDefault();
        if (pr is null) return CiResult<CiPr>.Not(q.Pr > 0 || !IsJsonArray(r.Stdout) ? CiOutcome.Failed : CiOutcome.NotFound);
        if (pr.PullRequestId <= 0) return CiResult<CiPr>.Not(CiOutcome.Failed);

        var runs = run(RunsArgv(q.Remote, $"refs/pull/{pr.PullRequestId}/merge", 20), q.Root, TimeoutMs);
        if (!runs.Ok) return CiResult<CiPr>.Not(CiText.Classify(in runs));
        var policies = run(PolicyArgv(q.Remote, pr.PullRequestId), q.Root, TimeoutMs);
        if (!policies.Ok) return CiResult<CiPr>.Not(CiText.Classify(in policies));
        var builds = Parse(runs.Stdout, AdoJsonContext.Default.ListAdoBuild);
        var evaluations = Parse(policies.Stdout, AdoJsonContext.Default.ListAdoPolicy);
        if (builds is null || evaluations is null) return CiResult<CiPr>.Not(CiOutcome.Failed);
        return CiResult<CiPr>.Of(FromPr(pr, q.Remote, builds, evaluations));
    }

    public CiMergeHow? MergeHow(in CiQuery q, ErikTerm.Config.PrMergeMethod setting, out string? error)
    {
        error = null;
        switch (setting)
        {
            case ErikTerm.Config.PrMergeMethod.Squash: return CiMergeHow.Squash;
            case ErikTerm.Config.PrMergeMethod.Merge: return CiMergeHow.Merge;
            case ErikTerm.Config.PrMergeMethod.Rebase:
                error = "az completes a pull request as a merge or a squash; pr_merge_method = \"rebase\" is for GitHub";
                return null;
            default: return CiMergeHow.Default;
        }
    }

    /// <summary><c>az repos pr update --id N --status completed</c>, with <c>--squash true|false</c> unless the default.</summary>
    public string? Merge(in CiQuery q, string[] argv)
    {
        var r = run(argv, q.Root, CiText.MergeTimeoutMs);
        return CiText.MergeError(in r);
    }

    public string[] MergeArgv(in CiQuery q, int pr, CiMergeHow how, string? head)
    {
        string[] argv = [Az, Repos, "pr", "update", "--id", pr.ToString(CultureInfo.InvariantCulture), "--status", "completed"];
        if (how is CiMergeHow.Squash or CiMergeHow.Merge) argv = [.. argv, "--squash", how == CiMergeHow.Squash ? "true" : "false"];
        return [.. argv, .. Common(q.Remote)];
    }

    private static bool IsNotFound(string stderr) => stderr.Contains("TF401180", StringComparison.Ordinal) // pull request not found
        || stderr.Contains("could not be found", StringComparison.OrdinalIgnoreCase);

    private static bool IsJsonArray(string s) => s.TrimStart().StartsWith('[');

    private static T? Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(json, type); }
        catch (JsonException) { return null; }
    }

    /// <summary>The box's view of a PR: the latest run of each pipeline on it as checks, and its policies.</summary>
    public static CiPr FromPr(AdoPr pr, CiRemote remote, List<AdoBuild> builds, List<AdoPolicy> policies) => new()
    {
        Number = pr.PullRequestId,
        Title = pr.Title ?? "",
        Url = $"{remote.ProjectUrl}/_git/{Uri.EscapeDataString(remote.Repo)}/pullrequest/{pr.PullRequestId}",
        State = pr.Status?.ToLowerInvariant() switch { "completed" => CiPrState.Merged, "abandoned" => CiPrState.Closed, _ => CiPrState.Open },
        Head = CiText.ShortRef(pr.SourceRefName),
        Base = CiText.ShortRef(pr.TargetRefName),
        MergeCommit = CiText.IsCommit(pr.LastMergeCommit?.CommitId) ? pr.LastMergeCommit!.CommitId : null,
        MergedAt = string.Equals(pr.Status, "completed", StringComparison.OrdinalIgnoreCase) ? CiText.Time(pr.ClosedDate) : null,
        Draft = pr.IsDraft == true,
        Checks = [.. Latest(builds).Select(b => Run(b, remote))],
        Policies = [.. policies.Where(p => p.Configuration?.IsEnabled != false).Select(p => Policy(p, pr))],
        HeadCommit = CiText.IsCommit(pr.LastMergeSourceCommit?.CommitId) ? pr.LastMergeSourceCommit!.CommitId : null,
        Mergeable = Mergeable(pr, policies, out string? blockedBy),
        BlockedBy = blockedBy,
    };

    /// <summary>
    /// Whether completing the PR would work now: not with conflicts, as a draft, with a reviewer's rejection or "waiting
    /// for the author", or while a blocking policy isn't approved (<paramref name="blockedBy"/> names it); else what the
    /// trial merge says (<c>mergeStatus</c>: succeeded, or still queued).
    /// </summary>
    public static CiMergeable Mergeable(AdoPr pr, List<AdoPolicy> policies, out string? blockedBy)
    {
        blockedBy = null;
        string status = pr.MergeStatus?.ToLowerInvariant() ?? "";
        if (status == "conflicts") return CiMergeable.Conflicts;
        if (pr.IsDraft == true) { blockedBy = "draft"; return CiMergeable.Blocked; }
        if (pr.Reviewers?.FirstOrDefault(r => r.Vote is -10 or -5) is { } no)
        {
            blockedBy = (no.Vote == -10 ? "rejected by " : "waiting for the author: ") + (no.DisplayName ?? "a reviewer");
            return CiMergeable.Blocked;
        }
        var unmet = policies.FirstOrDefault(p => p.Configuration is { IsEnabled: not false, IsBlocking: not false }
            && PolicyMark(p.Status) is not (CiMark.Pass or CiMark.Skipped));
        if (unmet is not null) { blockedBy = Policy(unmet, pr).Name; return CiMergeable.Blocked; }
        switch (status)
        {
            case "succeeded": return CiMergeable.Clean;
            case "rejectedbypolicy" or "failure": blockedBy = "the trial merge failed"; return CiMergeable.Blocked;
            default: return CiMergeable.Unknown;
        }
    }

    /// <summary>The newest run of each pipeline (by id: ids only grow).</summary>
    public static IEnumerable<AdoBuild> Latest(List<AdoBuild> builds) =>
        builds.GroupBy(b => b.Definition?.Id ?? 0).Select(g => g.MaxBy(b => b.Id)!).OrderBy(b => b.Definition?.Name, StringComparer.Ordinal);

    /// <summary>A pipeline run as a row: "PR validation #20261206.4".</summary>
    public static CiRow Run(AdoBuild b, CiRemote remote)
    {
        var mark = BuildMark(b.Status, b.Result);
        string name = (b.Definition?.Name ?? "pipeline") + (b.BuildNumber is { Length: > 0 } n ? " #" + n : "");
        return new CiRow(name, mark, CiText.Time(b.StartTime), mark is CiMark.Running ? null : CiText.Time(b.FinishTime),
            Detail: mark is CiMark.Queued ? "queued" : null, RunId: b.Id, Url: BuildUrl(remote, b.Id));
    }

    public static string BuildUrl(CiRemote remote, long id) => $"{remote.ProjectUrl}/_build/results?buildId={id.ToString(CultureInfo.InvariantCulture)}";

    public static CiMark BuildMark(string? status, string? result)
    {
        switch (status?.ToLowerInvariant())
        {
            case "inprogress" or "cancelling": return CiMark.Running;
            case "notstarted" or "postponed": return CiMark.Queued;
        }
        return result?.ToLowerInvariant() switch
        {
            "succeeded" => CiMark.Pass,
            "partiallysucceeded" or "failed" or "canceled" => CiMark.Fail,
            _ => status is null || status.Equals("none", StringComparison.OrdinalIgnoreCase) ? CiMark.Queued : CiMark.Pass,
        };
    }

    /// <summary>
    /// A policy as a row, named as the box shows it: build validation, required reviewers ("1 of 2" approvals), linked
    /// work items ("AB#4312"), comments resolved; others by their type's name.
    /// </summary>
    public static CiRow Policy(AdoPolicy p, AdoPr pr)
    {
        var mark = PolicyMark(p.Status);
        string type = p.Configuration?.Type?.DisplayName ?? "Policy";
        var (name, detail) = Describe(type, p, pr);
        if (detail == "expired") mark = CiMark.Waiting; // a build validation that has to run again
        if (p.Configuration?.IsBlocking == false && detail is null) detail = "optional";
        return new CiRow(name, mark, Detail: detail, RunId: p.Context?.BuildId ?? 0);
    }

    public static CiMark PolicyMark(string? status) => status?.ToLowerInvariant() switch
    {
        "approved" => CiMark.Pass,
        "rejected" or "broken" => CiMark.Fail,
        "running" => CiMark.Running,
        "notapplicable" => CiMark.Skipped,
        _ => CiMark.Waiting, // queued: waiting on someone, or on a build
    };

    /// <summary>A policy's name in the box and what it says on the right.</summary>
    private static (string Name, string? Detail) Describe(string type, AdoPolicy p, AdoPr pr)
    {
        var settings = p.Configuration?.Settings;
        return type.ToLowerInvariant() switch
        {
            "build" => (settings?.DisplayName is { Length: > 0 } d ? "Build validation: " + d : "Build validation", p.Context?.IsExpired == true ? "expired" : null),
            "minimum number of reviewers" => ("Required reviewers", Approvals(pr, settings?.MinimumApproverCount)),
            "required reviewers" => ("Required reviewers", null),
            "work item linking" => ("Linked work items", pr.WorkItemRefs?.FirstOrDefault()?.Id is { Length: > 0 } id && id.All(char.IsAsciiDigit) ? "AB#" + id : null),
            "comment requirements" => ("Comments resolved", null),
            _ => (type, null),
        };
    }

    /// <summary>"1 of 2": the approvals (votes of 5 or 10) out of those the policy needs.</summary>
    private static string? Approvals(AdoPr pr, int? need)
    {
        if (need is not > 0) return null;
        int approved = pr.Reviewers?.Count(r => r.Vote >= 5) ?? 0;
        return $"{Math.Min(approved, need.Value)} of {need.Value}";
    }

    public CiResult<CiBuild> BaseBuild(in CiQuery q, string baseBranch, string? mergeCommit, bool detailed)
    {
        if (!CiText.IsBranch(baseBranch) || (mergeCommit is not null && !CiText.IsCommit(mergeCommit))) return CiResult<CiBuild>.Not(CiOutcome.NotFound);
        var r = run(RunsArgv(q.Remote, "refs/heads/" + baseBranch, 20), q.Root, TimeoutMs);
        if (!r.Ok) return CiResult<CiBuild>.Not(CiText.Classify(in r));
        if (Parse(r.Stdout, AdoJsonContext.Default.ListAdoBuild) is not { } builds) return CiResult<CiBuild>.Not(CiOutcome.Failed);
        string root = q.Root;
        var picked = PickRuns(builds, mergeCommit, (a, b) => IsAncestor(root, a, b));
        if (picked.Count == 0) return CiResult<CiBuild>.Not(CiOutcome.NotFound);
        var covers = mergeCommit is not null && picked[0].SourceVersion is { } version && !version.Equals(mergeCommit, StringComparison.OrdinalIgnoreCase)
            ? OtherMerges(root, mergeCommit, version) : [];
        List<CiRow>? stages = null;
        if (detailed && picked.Count == 1)
        {
            var t = run(TimelineArgv(q.Remote, picked[0].Id), q.Root, TimeoutMs);
            // The timeline is extra: without it the run itself is the row.
            if (t.Ok && Parse(t.Stdout, AdoJsonContext.Default.AdoTimeline) is { } timeline) stages = Stages(timeline);
        }
        return CiResult<CiBuild>.Of(Build(baseBranch, q.Remote, picked, stages, covers));
    }

    /// <summary>
    /// The runs for <paramref name="mergeCommit"/>: those whose sourceVersion is it, else (a batched build) the oldest run
    /// whose commit contains it; without a commit, the runs of the newest one. <paramref name="isAncestor"/>(a, b): commit
    /// a is in b's history.
    /// </summary>
    public static List<AdoBuild> PickRuns(List<AdoBuild> builds, string? mergeCommit, Func<string, string, bool> isAncestor)
    {
        var newest = builds.OrderByDescending(b => b.Id).ToList();
        if (mergeCommit is null)
        {
            string? sha = newest.FirstOrDefault()?.SourceVersion;
            return sha is null ? [.. newest.Take(1)] : [.. newest.Where(b => b.SourceVersion == sha)];
        }
        var exact = newest.Where(b => string.Equals(b.SourceVersion, mergeCommit, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;
        var after = newest.AsEnumerable().Reverse().FirstOrDefault(b => CiText.IsCommit(b.SourceVersion) && isAncestor(mergeCommit, b.SourceVersion!));
        return after is null ? [] : [after];
    }

    private bool IsAncestor(string root, string a, string b) =>
        run(["git", "-C", root, "merge-base", "--is-ancestor", a, b], null, 5000).ExitCode == 0;

    [GeneratedRegex(@"^Merged PR (\d{1,9}):", RegexOptions.CultureInvariant)]
    private static partial Regex MergedPrRegex();

    /// <summary>The PRs merged after ours into a batched run's commit, from the merge commits' subjects ("Merged PR 127: …").</summary>
    private List<int> OtherMerges(string root, string ours, string runCommit)
    {
        var log = run(["git", "-C", root, "log", "--no-show-signature", "--first-parent", "--format=%s", ours + ".." + runCommit], null, 5000);
        return log.Ok ? MergedPrs(log.Stdout) : [];
    }

    /// <summary>The PR numbers in <c>git log --format=%s</c> output, oldest first.</summary>
    public static List<int> MergedPrs(string subjects)
    {
        var list = new List<int>();
        foreach (var line in subjects.Split('\n'))
            if (MergedPrRegex().Match(line.Trim()) is { Success: true } m && int.TryParse(m.Groups[1].ValueSpan, out int n)) list.Add(n);
        list.Reverse();
        return list;
    }

    /// <summary>
    /// The timeline's stages in order, each marked by its own state, or waiting with "waiting for approval" while an
    /// approval check under it is pending; null when the run has no stages.
    /// </summary>
    public static List<CiRow>? Stages(AdoTimeline timeline)
    {
        var records = timeline.Records ?? [];
        var byId = records.Where(r => r.Id is not null).GroupBy(r => r.Id!).ToDictionary(g => g.Key, g => g.First());
        var stages = records.Where(r => string.Equals(r.Type, "Stage", StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.Order ?? int.MaxValue).ToList();
        if (stages.Count == 0) return null;
        var waiting = new HashSet<string>();
        foreach (var r in records.Where(IsPendingApproval))
            if (StageAbove(r, byId) is { } stage) waiting.Add(stage.Id!);
        return [.. stages.Select(s =>
        {
            if (s.Id is not null && waiting.Contains(s.Id)) return new CiRow(s.Name ?? "stage", CiMark.Waiting, CiText.Time(s.StartTime), Detail: "waiting for approval");
            var mark = RecordMark(s.State, s.Result);
            return new CiRow(s.Name ?? "stage", mark, CiText.Time(s.StartTime), mark is CiMark.Running ? null : CiText.Time(s.FinishTime));
        })];
    }

    private static bool IsPendingApproval(AdoRecord r) =>
        string.Equals(r.Type, "Checkpoint.Approval", StringComparison.OrdinalIgnoreCase) && string.Equals(r.State, "inProgress", StringComparison.OrdinalIgnoreCase);

    /// <summary>The nearest stage <paramref name="r"/> sits under, following its parents; null when there is none.</summary>
    private static AdoRecord? StageAbove(AdoRecord r, Dictionary<string, AdoRecord> byId)
    {
        var p = r;
        while (p.ParentId is { } parent && byId.TryGetValue(parent, out var up))
        {
            p = up;
            if (string.Equals(p.Type, "Stage", StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    public static CiMark RecordMark(string? state, string? result)
    {
        switch (state?.ToLowerInvariant())
        {
            case "inprogress": return CiMark.Running;
            case "pending": return CiMark.Queued;
        }
        return result?.ToLowerInvariant() switch
        {
            "succeeded" or "succeededwithissues" => CiMark.Pass,
            "skipped" => CiMark.Skipped,
            "failed" or "canceled" or "abandoned" => CiMark.Fail,
            _ => CiMark.Queued,
        };
    }

    /// <summary>The build: one run with its stages, or the runs themselves.</summary>
    public static CiBuild Build(string baseBranch, CiRemote remote, List<AdoBuild> runs, List<CiRow>? stages, List<int> covers)
    {
        var runRows = runs.Select(b => Run(b, remote)).ToList();
        var summary = CiSummary.Of(runRows);
        var main = runRows.FirstOrDefault(r => r.Mark == CiMark.Fail) ?? runRows.FirstOrDefault(r => !r.IsDone) ?? runRows[0];
        // Stages are rows of the run: Enter opens the run (in the browser).
        var rows = stages is { Count: > 0 } ? stages.Select(s => s with { RunId = runs[0].Id, Url = BuildUrl(remote, runs[0].Id) }).ToList() : runRows;
        return new CiBuild
        {
            Branch = baseBranch,
            Title = string.Join(", ", runRows.Select(r => r.Name)),
            Commit = runs[0].SourceVersion,
            Mark = summary.Mark,
            Rows = rows,
            AlsoCovers = covers,
            Url = main.Url,
            RunId = main.RunId,
        };
    }

    /// <summary>az prints no run logs: Enter opens the run in the browser.</summary>
    public string[]? LogCommand(CiRow row) => null;

    /// <summary>At most this many failed tasks' logs are read per build.</summary>
    public const int MaxTaskLogs = 4;

    public static string[] LogArgv(CiRemote r, long buildId, int logId) =>
        ["az", "devops", "invoke", "--area", "build", "--resource", "logs",
            "--route-parameters", "project=" + r.Project, "buildId=" + buildId.ToString(CultureInfo.InvariantCulture), "logId=" + logId.ToString(CultureInfo.InvariantCulture),
            .. Common(r)];

    /// <summary>
    /// The failed tasks' logs of the rows' builds: the build's timeline names the failed tasks and their log ids, and
    /// the build's logs route gives each log's lines as JSON. Anything az won't hand out leaves the row (or the task)
    /// as its name and link, with a note saying so.
    /// </summary>
    public CiFailureLogs FailureLogs(in CiQuery q, IReadOnlyList<CiRow> rows)
    {
        var jobs = new List<CiJobLog>();
        bool missed = false;
        foreach (var row in rows.Where(r => r.RunId <= 0)) jobs.Add(new CiJobLog(row.Name, [], row.Url));
        foreach (var group in rows.Where(r => r.RunId > 0).GroupBy(r => r.RunId).Take(CiFailures.MaxRuns))
        {
            var read = BuildLogs(in q, group.Key, [.. group]);
            missed |= read.Missed;
            jobs.AddRange(read.Jobs);
        }
        return new CiFailureLogs(jobs, missed ? "Azure DevOps didn't hand out some logs through az: those are names and links only." : null);
    }

    private (List<CiJobLog> Jobs, bool Missed) BuildLogs(in CiQuery q, long buildId, List<CiRow> rows)
    {
        string url = BuildUrl(q.Remote, buildId);
        var t = run(TimelineArgv(q.Remote, buildId), q.Root, TimeoutMs);
        var tasks = t.Ok && Parse(t.Stdout, AdoJsonContext.Default.AdoTimeline) is { } timeline ? FailedTasks(timeline, rows.Select(r => r.Name)) : [];
        if (tasks.Count == 0) return ([.. rows.Select(r => new CiJobLog(r.Name, [], r.Url ?? url))], true);
        var jobs = new List<CiJobLog>();
        bool missed = false;
        foreach (var (name, logId) in tasks.Take(MaxTaskLogs))
        {
            var l = run(LogArgv(q.Remote, buildId, logId), q.Root, TimeoutMs);
            if (l.Ok && Parse(l.Stdout, AdoJsonContext.Default.AdoLogLines)?.Value is { Count: > 0 } lines)
                jobs.Add(new CiJobLog(name, [.. lines.Select(CiFailures.Clean)], url));
            else
            {
                missed = true;
                jobs.Add(new CiJobLog(name, [], url));
            }
        }
        return (jobs, missed);
    }

    /// <summary>
    /// The timeline's failed tasks with a log, named "job › task": those under a stage named like one of
    /// <paramref name="rowNames"/> (the base tab's stage rows), else all of them.
    /// </summary>
    public static List<(string Name, int LogId)> FailedTasks(AdoTimeline timeline, IEnumerable<string> rowNames)
    {
        var records = timeline.Records ?? [];
        var byId = records.Where(r => r.Id is not null).GroupBy(r => r.Id!).ToDictionary(g => g.Key, g => g.First());
        AdoRecord? Up(AdoRecord r, string type)
        {
            for (var p = r; p?.ParentId is { } parent && byId.TryGetValue(parent, out p);)
                if (string.Equals(p.Type, type, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }
        var failed = records.Where(r => string.Equals(r.Type, "Task", StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Result, "failed", StringComparison.OrdinalIgnoreCase) && r.Log is { Id: > 0 })
            .OrderBy(r => r.Order ?? int.MaxValue)
            .Select(r => (Record: r, Job: Up(r, "Job")?.Name, Stage: Up(r, "Stage")?.Name)).ToList();
        var names = rowNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inStage = failed.Where(f => f.Stage is not null && names.Contains(f.Stage)).ToList();
        return [.. (inStage.Count > 0 ? inStage : failed).Select(f =>
        {
            string task = f.Record.Name ?? "task";
            return (f.Job is { Length: > 0 } job && job != task ? $"{job} › {task}" : task, f.Record.Log!.Id);
        })];
    }
}
