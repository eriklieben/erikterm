namespace ErikTerm.App.Integrations.Ci;

/// <summary>A provider that is never asked (made-up states): it only names the host.</summary>
internal sealed class CiNameOnly(CiHost host) : ICiProvider
{
    public CiHost Host => host;
    public string Tool => host == CiHost.GitHub ? "gh" : "az";
    public string LoginHint => host == CiHost.GitHub ? "gh auth login" : "az login";
    public string PrPrefix => host == CiHost.GitHub ? "#" : "!";
    public CiResult<CiPr> PullRequest(in CiQuery q) => CiResult<CiPr>.Not(CiOutcome.NotFound);
    public CiResult<CiBuild> BaseBuild(in CiQuery q, string baseBranch, string? mergeCommit, bool detailed) => CiResult<CiBuild>.Not(CiOutcome.NotFound);
    public string[]? LogCommand(CiRow row) => null;

    /// <summary>A made-up log for each row (the screenshots' send to the agent).</summary>
    public CiFailureLogs FailureLogs(in CiQuery q, IReadOnlyList<CiRow> rows) =>
        new([.. rows.Select(r => new CiJobLog(r.Name, CiFakes.Log(r.Name), r.Url))]);

    public CiMergeHow? MergeHow(in CiQuery q, ErikTerm.Config.PrMergeMethod setting, out string? error)
    {
        error = null;
        return host == CiHost.GitHub ? CiMergeHow.Squash : CiMergeHow.Default;
    }

    public string[] MergeArgv(in CiQuery q, int pr, CiMergeHow how, string? head) =>
        host == CiHost.GitHub ? ["gh", "pr", "merge", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--squash"]
            : ["az", "repos", "pr", "update", "--id", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--status", "completed"];

    /// <summary>Made-up states never merge.</summary>
    public string? Merge(in CiQuery q, string[] argv) => "a made-up pull request can't merge";
}

/// <summary>
/// Made-up CI states for screenshots and the reference scenes (debug script step <c>cifake:STATE</c>), with made-up
/// names and numbers. GitHub: running, passed, failed, nochecks, merged, main-running, main-passed, main-failed, noci;
/// Azure DevOps: ado, ado-running, ado-batched.
/// </summary>
internal static class CiFakes
{
    public static readonly string[] States =
        ["running", "passed", "failed", "nochecks", "merged", "main-running", "main-passed", "main-failed", "noci", "ado", AdoRunning, "ado-batched"];

    private const string AdoRunning = "ado-running";

    public static CiTrack? Make(string state, DateTimeOffset now)
    {
        bool ado = state.StartsWith("ado", StringComparison.Ordinal);
        var host = ado ? CiHost.AzureDevOps : CiHost.GitHub;
        var t = new CiTrack
        {
            Root = Path.Combine("fake", "erikterm"), // a label only: nothing is run or read there (CiNameOnly is never asked)
            Branch = ado ? "feature/invoice-export" : "fix/sonar-reliability",
            Remote = ado ? new CiRemote(CiHost.AzureDevOps, null, "contoso", "web", "shop") : CiRemote.GitHub("you/erikterm"),
            Provider = new CiNameOnly(host),
            FetchedAt = now.AddSeconds(-12),
        };
        var f = new Clock(now);
        bool made = ado ? AzureDevOps(t, state, f) : GitHub(t, state, f);
        return made ? t : null;
    }

    /// <summary>Times so many seconds ago, and rows that started and ran so long.</summary>
    private readonly record struct Clock(DateTimeOffset Now)
    {
        public DateTimeOffset Ago(int s) => Now.AddSeconds(-s);
        public CiRow Done(string name, CiMark mark, int started, int took, long run = 0) => new(name, mark, Ago(started), Ago(started - took), RunId: run);
        public CiRow Running(string name, int started, long run = 0) => new(name, CiMark.Running, Ago(started), RunId: run);
    }

    /// <summary>A made-up failed test run's log tail.</summary>
    public static IReadOnlyList<string> Log(string job) =>
    [
        $"Run {job}",
        "  Determining projects to restore...",
        "  All projects are up-to-date for restore.",
        "  ErikTerm.Tests -> /home/runner/work/erikterm/tests/bin/Release/ErikTerm.Tests.dll",
        "failed Invoice_export_keeps_the_currency (12ms)",
        "  Expected: \"EUR 12.50\"",
        "  But was:  \"12.50\"",
        "    at ErikTerm.Tests.InvoiceTests.Invoice_export_keeps_the_currency() in InvoiceTests.cs:line 41",
        "Test run summary: Failed!",
        "  total: 2141, failed: 1, succeeded: 2139, skipped: 1",
        "##[error]Process completed with exit code 1.",
    ];

#pragma warning disable S1075 // made-up pull request and run links for screenshots: they are data, not endpoints anyone calls
    private static bool GitHub(CiTrack t, string state, Clock f)
    {
        var pr = new CiPr { Number = 44, Title = "Resolve SonarCloud issues", Head = "fix/sonar-reliability", Base = "main", Url = "https://github.com/you/erikterm/pull/44" };
        var review = new CiRow("review required", CiMark.Waiting, Detail: "none yet");
        var merged = pr with { State = CiPrState.Merged, MergeCommit = "790bbba1c2d3e4f5", MergedAt = f.Ago(120), Checks = Checks(f, false, false) };
        (t.Pr, t.Base, t.Phase) = state switch
        {
            "running" => (pr with { Checks = Checks(f, false, true), Reviews = review }, null, CiPhase.Open),
            "passed" => (pr with { Checks = Checks(f, false, false), Reviews = new CiRow("approved", CiMark.Pass, Detail: "1 approved") }, null, CiPhase.Open),
            "failed" => (pr with { Checks = Checks(f, true, true), Reviews = review }, null, CiPhase.Open),
            "nochecks" => (pr, null, CiPhase.Open),
            "merged" => (merged, null, CiPhase.Merged),
            "main-running" => (merged, MainBuild(f, false, false), CiPhase.MainRunning),
            "main-passed" => (merged, MainBuild(f, false, true), CiPhase.MainPassed),
            "main-failed" => (merged, MainBuild(f, true, true), CiPhase.MainFailed),
            "noci" => (merged, null, CiPhase.NoCi),
            _ => ((CiPr?)null, (CiBuild?)null, CiPhase.None),
        };
        return t.Pr is not null;
    }

    private static IReadOnlyList<CiRow> Checks(Clock f, bool fail, bool running) =>
    [
        f.Done("test (windows)", fail ? CiMark.Fail : CiMark.Pass, 300, 252, 901),
        f.Done("SonarCloud quality gate", fail ? CiMark.Fail : CiMark.Pass, 200, 63, 902),
        running ? f.Running("integration (macos)", 160, 903) : f.Done("integration (macos)", CiMark.Pass, 260, 160, 903),
        running && !fail ? f.Running("test (linux)", 231, 904) : f.Done("test (linux)", CiMark.Pass, 280, 231, 904),
        f.Done("test (macos)", CiMark.Pass, 330, 302, 905),
        f.Done("code quality", CiMark.Pass, 150, 138, 906),
    ];

    private static CiBuild MainBuild(Clock f, bool failed, bool done) => new()
    {
        Branch = "main", Title = "CI", Commit = "790bbba1c2d3e4f5", Mark = Outcome(failed, done),
        Rows =
        [
            WindowsTest(f, failed, done),
            f.Done("test (linux)", CiMark.Pass, 260, 224, 990),
            f.Done("code quality", CiMark.Pass, 200, 125, 990),
            Release(f, failed, done),
        ],
        Url = "https://github.com/you/erikterm/actions/runs/990", RunId = 990,
    };

    private static CiRow WindowsTest(Clock f, bool failed, bool done)
    {
        if (!done) return f.Running("test (windows)", 200, 990);
        return f.Done("test (windows)", failed ? CiMark.Fail : CiMark.Pass, 260, 200, 990);
    }

    private static CiMark Outcome(bool failed, bool done)
    {
        if (!done) return CiMark.Running;
        return failed ? CiMark.Fail : CiMark.Pass;
    }

    private static CiRow Release(Clock f, bool failed, bool done)
    {
        if (!done) return new CiRow("release", CiMark.Waiting, Detail: "waits for tests", RunId: 990);
        return failed ? new CiRow("release", CiMark.Skipped, Detail: "skipped") : f.Done("release", CiMark.Pass, 50, 40, 990);
    }

    private static bool AzureDevOps(CiTrack t, string state, Clock f)
    {
        var pr = new CiPr { Number = 128, Title = "Add invoice export", Head = "feature/invoice-export", Base = "main", Url = "https://dev.azure.com/contoso/web/_git/shop/pullrequest/128" };
        switch (state)
        {
            case "ado" or AdoRunning:
                t.Pr = pr with { Checks = Pipelines(f, state == AdoRunning), Policies = Policies(state == AdoRunning) };
                t.Phase = CiPhase.Open;
                return true;
            case "ado-batched":
                t.Pr = pr with { State = CiPrState.Merged, MergeCommit = "77a9d21e0f1a2b3c", MergedAt = f.Ago(240) };
                t.Base = Batched(f);
                t.Phase = CiPhase.MainRunning;
                return true;
            default:
                return false;
        }
    }

    private static IReadOnlyList<CiRow> Pipelines(Clock f, bool running) =>
    [
        running ? new CiRow("PR validation #20261206.4", CiMark.Running, f.Ago(370), RunId: 20931) : f.Done("PR validation #20261206.4", CiMark.Pass, 600, 370, 20931),
        f.Done("CI #20261206.3", CiMark.Pass, 900, 707, 20930),
    ];

    private static IReadOnlyList<CiRow> Policies(bool running) =>
    [
        new CiRow("Build validation", running ? CiMark.Running : CiMark.Pass, RunId: 20931),
        new CiRow("Required reviewers", CiMark.Waiting, Detail: "1 of 2"),
        new CiRow("Linked work items", CiMark.Pass, Detail: "AB#4312"),
        new CiRow("Comments resolved", CiMark.Pass),
    ];

    private static CiBuild Batched(Clock f) => new()
    {
        Branch = "main", Title = "CI #20261206.5", Commit = "77a9d21e0f1a2b3c", Mark = CiMark.Running, AlsoCovers = [126, 127],
        Url = "https://dev.azure.com/contoso/web/_build/results?buildId=20940", RunId = 20940,
        Rows =
        [
            f.Done("Build", CiMark.Pass, 900, 312, 20940),
            f.Done("Test", CiMark.Pass, 588, 520, 20940),
            new CiRow("Deploy to staging", CiMark.Waiting, f.Ago(60), Detail: "waiting for approval", RunId: 20940),
            new CiRow("Deploy to production", CiMark.Queued, RunId: 20940),
        ],
    };
#pragma warning restore S1075
}
