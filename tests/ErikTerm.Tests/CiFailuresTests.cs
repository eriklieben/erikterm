using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Agents;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Sending CI failures to the agent (Integrations/Ci/CiFailures.cs, the providers' FailureLogs, the box's question in
/// Ui/CiBox.cs), on recorded gh and az output.
/// </summary>
public class CiFailuresTests
{
    private static readonly DateTimeOffset Wall = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly CiRemote Gh = CiRemote.GitHub("you/erikterm");
    private static readonly CiRemote Ado = new(CiHost.AzureDevOps, null, "contoso", "web", "shop");

    private static CiTrack Failed(string state = "failed") => CiFakes.Make(state, Wall)!;

    // ---- Which rows ----------------------------------------------------------------------------

    [Test]
    public async Task A_selected_failed_check_goes_alone_and_otherwise_every_failed_check_goes()
    {
        // Arrange
        var t = Failed();
        var checks = t.Pr!.Checks;
        var passed = checks.First(c => c.Mark == CiMark.Pass);

        // Act
        var none = CiFailures.Rows(t, 0, null);
        var one = CiFailures.Rows(t, 0, checks[1]);
        var notFailed = CiFailures.Rows(t, 0, passed);
        var review = CiFailures.Rows(t, 0, t.Pr.Reviews);

        // Assert
        await Assert.That(none.Select(r => r.Name)).IsEquivalentTo(["test (windows)", "SonarCloud quality gate"], CollectionOrdering.Matching);
        await Assert.That(one.Select(r => r.Name)).IsEquivalentTo(["SonarCloud quality gate"], CollectionOrdering.Matching);
        await Assert.That(notFailed.Count).IsEqualTo(2);
        await Assert.That(review.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("failed", 0)]
    [Arguments("main-failed", 1)]
    [Arguments("running", -1)]
    [Arguments("passed", -1)]
    [Arguments("main-passed", -1)]
    public async Task The_tab_with_failures_is_the_PRs_while_open_and_the_base_branchs_after_a_failed_merge_build(string state, int tab)
    {
        // Arrange
        var t = Failed(state);

        // Act
        int found = CiFailures.FailedTab(t);

        // Assert
        await Assert.That(found).IsEqualTo(tab);
    }

    // ---- Reading logs --------------------------------------------------------------------------

    [Test]
    public async Task Ghs_failed_log_groups_by_job_without_times_colours_or_redrawn_progress()
    {
        // Act
        var jobs = CiFailures.ParseGhLog(CiRecordedJson.GhLogFailed);

        // Assert
        await Assert.That(jobs.Select(j => j.Name)).IsEquivalentTo(["test (windows)", "lint"], CollectionOrdering.Matching);
        await Assert.That(jobs[0].Lines).IsEquivalentTo(
            ["dotnet test", "Restoring 100%", "failed Export_keeps_the_currency", "##[error]Process completed with exit code 1."], CollectionOrdering.Matching);
        await Assert.That(jobs[1].Lines).IsEquivalentTo(["src/Invoice.cs(4,1): error WHITESPACE"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_line_without_a_tab_belongs_to_the_job_before_it_and_control_characters_go()
    {
        // Act
        var jobs = CiFailures.ParseGhLog("orphan line\nbuild\tstep\t2026-12-06T09:00:00Z first\nsecond\u0007 part\u001b]8;;x\u0007\n");

        // Assert
        await Assert.That(jobs.Count).IsEqualTo(1);
        await Assert.That(jobs[0].Lines).IsEquivalentTo(["first", "second part"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task GitHub_reads_one_failed_log_per_run_and_a_status_without_a_run_is_its_link()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh run view 12345 --log-failed", CiRecordedJson.GhLogFailed);
        var gh = new GitHubCi(tools.Run);
        CiRow[] rows =
        [
            new("test (windows)", CiMark.Fail, RunId: 12345, Url: "https://github.com/you/erikterm/actions/runs/12345/job/678"),
            new("SonarCloud Code Analysis", CiMark.Fail, Url: "https://sonarcloud.io/dashboard?id=you_erikterm"),
        ];

        // Act
        var logs = gh.FailureLogs(new CiQuery("/repo", "fix/x", Gh, 44), rows);

        // Assert
        await Assert.That(tools.Calls).IsEquivalentTo(["gh run view 12345 --log-failed"], CollectionOrdering.Matching);
        await Assert.That(logs.Jobs.Select(j => (j.Name, j.Lines.Count))).IsEquivalentTo(
            [("SonarCloud Code Analysis", 0), ("test (windows)", 4)], CollectionOrdering.Matching);
        await Assert.That(logs.Jobs[1].Url).IsEqualTo(rows[0].Url);
        await Assert.That(logs.Note).IsNull();
    }

    [Test]
    public async Task A_run_whose_jobs_carry_other_names_gives_all_its_failed_jobs()
    {
        // Arrange
        var rows = new List<CiRow> { new("CI / test", CiMark.Fail, RunId: 1, Url: "https://github.com/you/erikterm/actions/runs/1") };

        // Act
        var jobs = GitHubCi.Matched(rows, CiFailures.ParseGhLog(CiRecordedJson.GhLogFailed)).ToList();

        // Assert
        await Assert.That(jobs.Select(j => j.Name)).IsEquivalentTo(["test (windows)", "lint"], CollectionOrdering.Matching);
        await Assert.That(jobs.All(j => j.Url == rows[0].Url)).IsTrue();
    }

    [Test]
    public async Task A_row_no_job_is_named_after_comes_as_its_link_beside_the_ones_that_matched()
    {
        // Arrange
        var rows = new List<CiRow> { new("lint", CiMark.Fail, RunId: 1), new("deploy", CiMark.Fail, RunId: 1, Url: "https://github.com/x/y/actions/runs/1") };

        // Act
        var jobs = GitHubCi.Matched(rows, CiFailures.ParseGhLog(CiRecordedJson.GhLogFailed)).ToList();

        // Assert
        await Assert.That(jobs.Select(j => (j.Name, j.Lines.Count))).IsEquivalentTo([("lint", 1), ("deploy", 0)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_log_gh_cant_read_leaves_the_names_and_links_and_says_why()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh run view 12345", "", exit: 1, stderr: "run 12345 is still in progress; logs will be available when it is complete\n");
        var gh = new GitHubCi(tools.Run);

        // Act
        var logs = gh.FailureLogs(new CiQuery("/repo", "fix/x", Gh, 44), [new CiRow("test (windows)", CiMark.Fail, RunId: 12345)]);

        // Assert
        await Assert.That(logs.Jobs.Single().Lines.Count).IsEqualTo(0);
        await Assert.That(logs.Note).IsEqualTo(
            "gh couldn't read some logs (run 12345 is still in progress; logs will be available when it is complete): those are names and links only.");
    }

    [Test]
    public async Task An_empty_failed_log_says_gh_printed_nothing()
    {
        // Arrange
        var gh = new GitHubCi(new RecordedTools().Answer("gh run view 7", "").Run);

        // Act
        var logs = gh.FailureLogs(new CiQuery("/repo", "fix/x", Gh, 44), [new CiRow("test", CiMark.Fail, RunId: 7)]);

        // Assert
        await Assert.That(logs.Note).IsEqualTo("gh printed no failed steps for some of these: those are names and links only.");
    }

    [Test]
    public async Task Azure_DevOps_reads_the_failed_tasks_log_through_the_timeline_and_the_logs_route()
    {
        // Arrange
        var tools = new RecordedTools()
            .Answer("az devops invoke --area build --resource timeline", CiRecordedJson.AzFailedTimeline)
            .Answer("az devops invoke --area build --resource logs", CiRecordedJson.AzLogLines);
        var az = new AzureDevOpsCi(tools.Run);

        // Act
        var logs = az.FailureLogs(new CiQuery("/repo", "feature/x", Ado, 128), [new CiRow("PR validation #20261206.4", CiMark.Fail, RunId: 20931)]);

        // Assert
        await Assert.That(tools.Calls[1]).IsEqualTo(
            "az devops invoke --area build --resource logs --route-parameters project=web buildId=20931 logId=7 --org https://dev.azure.com/contoso --detect false --only-show-errors --output json");
        var job = logs.Jobs.Single();
        await Assert.That(job.Name).IsEqualTo("Build and test › Test");
        await Assert.That(job.Lines).IsEquivalentTo(
            ["##[section]Starting: Test", "Failed Invoice_export_keeps_the_currency", "##[error]Process completed with exit code 1."], CollectionOrdering.Matching);
        await Assert.That(job.Url).IsEqualTo("https://dev.azure.com/contoso/web/_build/results?buildId=20931");
        await Assert.That(logs.Note).IsNull();
    }

    [Test]
    public async Task Azure_DevOps_without_its_logs_sends_the_names_and_links_and_says_so()
    {
        // Arrange: the timeline reads, the log doesn't; a second build has no timeline at all
        var tools = new RecordedTools()
            .Answer("az devops invoke --area build --resource timeline --route-parameters project=web buildId=20931", CiRecordedJson.AzFailedTimeline)
            .Answer("az devops invoke --area build --resource logs", "", exit: 1, stderr: "ERROR: The requested resource does not support http method 'GET'.");
        var az = new AzureDevOpsCi(tools.Run);
        CiRow[] rows = [new("PR validation", CiMark.Fail, RunId: 20931), new("CI", CiMark.Fail, RunId: 20930), new("Build validation", CiMark.Fail)];

        // Act
        var logs = az.FailureLogs(new CiQuery("/repo", "feature/x", Ado, 128), rows);

        // Assert
        await Assert.That(logs.Jobs.Select(j => j.Name)).IsEquivalentTo(["Build validation", "Build and test › Test", "CI"], CollectionOrdering.Matching);
        await Assert.That(logs.Jobs.All(j => j.Lines.Count == 0)).IsTrue();
        await Assert.That(logs.Jobs[2].Url).IsEqualTo("https://dev.azure.com/contoso/web/_build/results?buildId=20930");
        await Assert.That(logs.Note).IsEqualTo("Azure DevOps didn't hand out some logs through az: those are names and links only.");
    }

    [Test]
    public async Task On_the_base_tab_only_the_failed_stages_tasks_go()
    {
        // Arrange
        var timeline = new AdoTimeline
        {
            Records =
            [
                new AdoRecord { Id = "s1", Type = "Stage", Name = "Build" },
                new AdoRecord { Id = "s2", Type = "Stage", Name = "Deploy" },
                new AdoRecord { Id = "t1", ParentId = "s1", Type = "Task", Name = "Compile", Result = "failed", Log = new AdoLogRef { Id = 4 } },
                new AdoRecord { Id = "t2", ParentId = "s2", Type = "Task", Name = "Release", Result = "failed", Log = new AdoLogRef { Id = 9 } },
                new AdoRecord { Id = "t3", ParentId = "s2", Type = "Task", Name = "No log", Result = "failed" },
            ],
        };

        // Act
        var deploy = AzureDevOpsCi.FailedTasks(timeline, ["Deploy"]);
        var any = AzureDevOpsCi.FailedTasks(timeline, ["CI #20261206.5"]);

        // Assert
        await Assert.That(deploy).IsEquivalentTo([("Release", 9)], CollectionOrdering.Matching);
        await Assert.That(any).IsEquivalentTo([("Compile", 4), ("Release", 9)], CollectionOrdering.Matching);
    }

    // ---- The message ---------------------------------------------------------------------------

    [Test]
    [Arguments(new[] { 500, 20, 300 }, new[] { 150, 20, 150 })]
    [Arguments(new[] { 200, 200, 200, 200 }, new[] { 100, 100, 100, 100 })]
    [Arguments(new[] { 10, 1000, 1000 }, new[] { 10, 150, 150 })]
    [Arguments(new[] { 150, 150, 150, 150, 150 }, new[] { 80, 80, 80, 80, 80 })]
    [Arguments(new[] { 0, 90 }, new[] { 0, 90 })]
    public async Task Each_job_gets_at_most_150_lines_and_all_of_them_400_shared_fairly(int[] counts, int[] expected)
    {
        // Act
        var shares = CiFailures.Shares(counts);

        // Assert
        await Assert.That(shares).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(shares.Sum()).IsLessThanOrEqualTo(CiFailures.MaxTotalLines);
    }

    [Test]
    public async Task The_message_says_what_failed_then_each_jobs_tail_fenced_then_the_links()
    {
        // Arrange
        var t = Failed();
        var rows = CiFailures.Rows(t, 0, null);
        var long_ = Enumerable.Range(1, 200).Select(i => "line " + i).ToList();
        var logs = new CiFailureLogs([new CiJobLog("test (windows)", long_), new CiJobLog("SonarCloud quality gate", [], "https://sonarcloud.io/x")], "A note.");

        // Act
        string message = CiFailures.Message(t, 0, rows, logs);

        // Assert
        var lines = message.Split('\n');
        await Assert.That(lines[0]).IsEqualTo("CI failed on PR #44 (fix/sonar-reliability): test (windows), SonarCloud quality gate. Fix it and push.");
        await Assert.That(lines[2]).IsEqualTo("test (windows) (last 150 lines of the failed steps' log):");
        await Assert.That(lines[3]).IsEqualTo("```");
        await Assert.That(lines[4]).IsEqualTo("line 51");
        await Assert.That(lines[153]).IsEqualTo("line 200");
        await Assert.That(lines[154]).IsEqualTo("```");
        await Assert.That(lines[156]).IsEqualTo("SonarCloud quality gate: no log here, see https://sonarcloud.io/x");
        await Assert.That(lines[^1]).IsEqualTo("A note.");
        await Assert.That(CiFailures.LineCount(message)).IsEqualTo(lines.Length);
    }

    [Test]
    public async Task After_a_merge_the_message_names_the_base_branch_and_a_short_log_goes_whole()
    {
        // Arrange
        var t = Failed("main-failed");
        var rows = CiFailures.Rows(t, 1, null);
        var logs = new CiFailureLogs([new CiJobLog("test (windows)", ["boom"]), new CiJobLog("lint", [])]);

        // Act
        string message = CiFailures.Message(t, 1, rows, logs);

        // Assert
        await Assert.That(message).StartsWith("The main build failed after PR #44 (fix/sonar-reliability) was merged: test (windows). Fix it and push.");
        await Assert.That(message).Contains("test (windows) (the failed steps' log):\n```\nboom\n```");
        await Assert.That(message).EndsWith("lint: no log here");
    }

    [Test]
    public async Task A_log_with_a_fence_in_it_gets_a_longer_fence()
    {
        // Act
        string plain = CiFailures.Fence(["no backticks", "one ` here"]);
        string longer = CiFailures.Fence(["```csharp", "a ```` b"]);

        // Assert
        await Assert.That(plain).IsEqualTo("```");
        await Assert.That(longer).IsEqualTo("`````");
    }

    [Test]
    public async Task Small_texts_count_and_trim_as_the_question_shows_them()
    {
        // Act
        var texts = (CiFailures.What(0, 2), CiFailures.What(1, 1), CiFailures.LineCount(""), CiFailures.FirstLine("\n  oops \nmore"), CiFailures.FirstLine(" \n"),
            CiFailures.FirstLine(new string('x', 200))!.Length);

        // Assert
        await Assert.That(texts).IsEqualTo(("2 failed checks", "1 failed job", 0, "oops", (string?)null, 161));
    }

    [Test]
    public async Task Made_up_states_have_made_up_logs()
    {
        // Arrange
        var t = Failed();

        // Act
        var logs = t.Provider.FailureLogs(new CiQuery(t.Root, t.Branch, t.Remote, 44), CiFailures.Rows(t, 0, null));

        // Assert
        await Assert.That(logs.Jobs.Count).IsEqualTo(2);
        await Assert.That(logs.Jobs.All(j => j.Lines.Count > 5)).IsTrue();
    }

    [Test]
    public async Task LinksOnly_gives_every_row_its_link_and_the_note()
    {
        // Act
        var logs = CiFailureLogs.LinksOnly([new CiRow("a", CiMark.Fail, Url: "https://github.com/a")], "why");

        // Assert
        var job = logs.Jobs.Single();
        await Assert.That((job.Name, job.Lines.Count, job.Url)).IsEqualTo(("a", 0, "https://github.com/a"));
        await Assert.That(logs.Note).IsEqualTo("why");
    }

    // ---- Polling for the agent's push ----------------------------------------------------------

    [Test]
    public async Task After_a_send_the_failed_PR_polls_like_a_running_one_for_a_while()
    {
        // Arrange
        var t = Failed();
        t.AwaitPushUntil = 10_000;
        var running = Failed("running");
        running.AwaitPushUntil = 10_000;

        // Act
        var states = (CiFollow.AwaitingPush(t, 5_000), CiFollow.AwaitingPush(t, 10_000), CiFollow.AwaitingPush(running, 5_000), CiFollow.Pending(t));

        // Assert
        await Assert.That(states).IsEqualTo((true, false, false, false));
    }

    // ---- The box's question --------------------------------------------------------------------

    [Test]
    public async Task The_hint_offers_s_only_with_an_agent_and_failures()
    {
        // Arrange
        var failed = Failed();
        var passed = Failed("passed");

        // Act
        string with = CiBoxModel.Build(failed, 0, agent: true, focused: true, Wall, "Claude Code").Lines[^1].Text;
        string without = CiBoxModel.Build(failed, 0, agent: false, focused: true, Wall).Lines[^1].Text;
        string nothingFailed = CiBoxModel.Build(passed, 0, agent: true, focused: true, Wall, "Claude Code").Lines[^1].Text;

        // Assert
        await Assert.That(with).Contains("|s|send to Claude Code|");
        await Assert.That(without).DoesNotContain("|s|");
        await Assert.That(nothingFailed).DoesNotContain("|s|");
    }

    [Test]
    public async Task While_the_logs_are_read_the_box_says_so()
    {
        // Arrange
        var t = Failed();
        var send = new CiSend { Track = t, Rows = CiFailures.Rows(t, 0, null) };

        // Act
        var model = CiBoxModel.Build(t, 0, agent: true, focused: true, Wall, "Claude Code", send);

        // Assert
        await Assert.That(model.Lines.Select(l => l.Text)).IsEquivalentTo(
            ["Send 2 failed checks to Claude Code", "reading the failed logs…", "Esc|cancel"], CollectionOrdering.Matching);
        await Assert.That(model.Rows.Any()).IsFalse();
    }

    [Test]
    public async Task The_question_shows_the_line_count_the_note_and_the_first_lines()
    {
        // Arrange
        var t = Failed();
        var rows = CiFailures.Rows(t, 0, null);
        string message = CiFailures.Message(t, 0, rows, t.Provider.FailureLogs(default, rows));
        var send = new CiSend
        {
            Track = t, Rows = rows, Stage = CiSendStage.Confirm, Message = message, Lines = CiFailures.LineCount(message), Note = "Some logs couldn't be read.",
        };

        // Act
        var model = CiBoxModel.Build(t, 0, agent: true, focused: true, Wall, "Claude Code", send);

        // Assert
        await Assert.That(model.Lines[0]).IsEqualTo(new CiLine(CiLineKind.Title, "Send 2 failed checks to Claude Code?", $"{send.Lines} lines"));
        await Assert.That(model.Lines[1].Text).IsEqualTo("Some logs couldn't be read.");
        await Assert.That(model.Lines[2].Text).IsEqualTo("MESSAGE");
        await Assert.That(model.Lines[3].Text).StartsWith("CI failed on PR #44");
        await Assert.That(model.Lines.Count(l => l.Kind == CiLineKind.Sub)).IsEqualTo(1 + CiBoxModel.PreviewLines - 1);
        await Assert.That(model.Lines[^2].Text).IsEqualTo($"… {send.Lines - (CiBoxModel.PreviewLines - 1)} more lines");
        await Assert.That(model.Lines[^1].Text).IsEqualTo("Enter|send it and press Enter|Esc|cancel");
    }

    [Test]
    public async Task A_short_message_shows_whole_and_an_unfocused_box_has_no_hint()
    {
        // Arrange
        var t = Failed();
        var send = new CiSend { Track = t, Rows = CiFailures.Rows(t, 0, null), Stage = CiSendStage.Confirm, Message = "one\ntwo", Lines = 2 };

        // Act
        var model = CiBoxModel.Build(t, 0, agent: true, focused: false, Wall, "Codex", send);

        // Assert
        await Assert.That(model.Lines.Select(l => l.Kind)).IsEquivalentTo(
            [CiLineKind.Title, CiLineKind.Header, CiLineKind.Sub, CiLineKind.Sub], CollectionOrdering.Matching);
    }
}

/// <summary>The send on a window (WindowFeatures/WindowCi.cs): made-up CI on a real pane, the logs read, then sent.</summary>
public class CiSendWindowTests : IDisposable
{
    // Made in each test, never in the constructor: the window's panes are real ptys running /bin/sh, which only the
    // Unix runs (RunOn) may start.
    private FakeFeatureWindow _window = null!;
    private readonly BackgroundJobs _jobs = new(() => { });
    private WindowGitHub _github = null!;
    private WindowCi _ci = null!;
    private readonly List<string> _calls = [];

    private void Open()
    {
        _window = new FakeFeatureWindow();
        var tracks = new PaneTracks();
        var launches = new WindowLaunches(_window, _window, null!);
        _github = new WindowGitHub(_window, _jobs, tracks, launches, new Lock());
        _ci = new WindowCi(_window, _window, _jobs, new CiSources(tracks, _github), launches, new InfoBar(), new Lock())
        {
            ExpandBox = p => { _calls.Add("expand"); p.Agent.BoxExpanded = true; },
            JumpTo = p => { _calls.Add("jump"); _window.Focus(p); return true; },
        };
    }

    public void Dispose()
    {
        _window?.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task Settle()
    {
        for (int i = 0; i < 200 && _jobs.Busy; i++)
        {
            _jobs.Drain();
            await Task.Delay(10);
        }
        _jobs.Drain();
    }

    private Pane FailedWithAgent(string state = "failed")
    {
        Open();
        var pane = _window.Focused;
        _ci.RunScriptStep("cifake", state);
        pane.Agent.Definition = AgentCatalog.Claude;
        return pane;
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // the window's panes are real ptys running /bin/sh (TestPanes)
    public async Task The_palettes_send_opens_the_box_asks_and_Enter_types_the_message_into_the_agent()
    {
        // Arrange
        var pane = FailedWithAgent();
        var commands = new List<Command>();
        _ci.AddCommands(commands);
        var send = commands.Single(c => c.Id == "ci:send-failures");

        // Act
        send.Run!();
        var reading = pane.Agent.CiSending?.Stage;
        await Settle();
        var asking = pane.Agent.CiSending!;
        _ci.ConfirmSend(pane.Agent.Ci!, pane.Agent);

        // Assert
        await Assert.That(send.Title).IsEqualTo("Send Failures to Agent");
        await Assert.That(reading).IsEqualTo(CiSendStage.Reading);
        await Assert.That(asking.Stage).IsEqualTo(CiSendStage.Confirm);
        await Assert.That(asking.Message).StartsWith("CI failed on PR #44 (fix/sonar-reliability): test (windows), SonarCloud quality gate. Fix it and push.");
        await Assert.That(_calls).IsEquivalentTo(["expand"], CollectionOrdering.Matching);
        var typed = _window.Inputs.Single();
        await Assert.That(typed.Pane).IsEqualTo(pane);
        await Assert.That(typed.Text).Contains("Fix it and push.");
        await Assert.That(typed.Text).EndsWith("\r");
        await Assert.That(pane.Agent.CiSending).IsNull();
        await Assert.That(pane.Agent.BoxExpanded).IsFalse();
        await Assert.That(pane.Agent.Ci!.AwaitPushUntil).IsGreaterThan(Environment.TickCount64);
        await Assert.That(_window.Toasts[^1]).IsEqualTo((ToastKind.Success, "Sent CI failures to Claude", (string?)$"{asking.Lines} lines"));
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task Without_an_agent_or_a_failure_there_is_nothing_to_send()
    {
        // Arrange
        var pane = FailedWithAgent("passed");
        var commands = new List<Command>();

        // Act
        _ci.AddCommands(commands);
        bool passed = _ci.StartSend(pane);
        pane.Agent.Definition = null;
        _ci.RunScriptStep("cifake", "failed");
        _ci.AddCommands(commands);
        bool noAgent = _ci.StartSend(pane);

        // Assert
        await Assert.That(commands.Any(c => c.Id == "ci:send-failures")).IsFalse();
        await Assert.That(passed || noAgent).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task A_send_dropped_while_the_logs_are_read_stays_dropped()
    {
        // Arrange
        var pane = FailedWithAgent();
        _ci.StartSend(pane);

        // Act
        pane.Agent.SetCiSending(null);
        await Settle();
        _ci.ConfirmSend(pane.Agent.Ci!, pane.Agent);

        // Assert
        await Assert.That(pane.Agent.CiSending).IsNull();
        await Assert.That(_window.Inputs.Count).IsEqualTo(0);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task An_agent_that_waits_for_an_answer_or_left_gets_nothing()
    {
        // Arrange
        var pane = FailedWithAgent();
        _ci.StartSend(pane);
        await Settle();

        // Act
        pane.Agent.Heuristic = new AgentReport(AgentState.Waiting, AgentSource.Heuristic, 0);
        _ci.ConfirmSend(pane.Agent.Ci!, pane.Agent);
        bool keptAsking = pane.Agent.CiSending is not null;
        pane.Agent.Definition = null;
        _ci.ConfirmSend(pane.Agent.Ci!, pane.Agent);

        // Assert
        await Assert.That(keptAsking).IsTrue();
        await Assert.That(_window.Inputs.Count).IsEqualTo(0);
        await Assert.That(_window.Toasts.Select(t => t.Title)).IsEquivalentTo(
            ["Claude is waiting for an answer", "No coding agent to send to"], CollectionOrdering.Matching);
        await Assert.That(pane.Agent.CiSending).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // real ptys
    public async Task The_CI_failed_toast_gets_a_send_button_that_opens_the_question_in_the_agents_pane()
    {
        // Arrange
        var pane = FailedWithAgent();
        _window.IsFocused = false;
        _github.SendFailures = (_, _) => () => _ci.StartSend(pane);
        var pending = new GitHubStatus { PrNumber = 44, PrTitle = "Fix", PrUrl = "https://github.com/you/erikterm/pull/44", Checks = CheckState.Pending, ChecksPending = 1 };

        // Act
        _github.Feed("/repo", "fix/x", "you/erikterm", pending);
        _github.Feed("/repo", "fix/x", "you/erikterm", pending with { Checks = CheckState.Fail, ChecksPending = 0, ChecksFailed = 1 });
        var buttons = _window.ToastButtons[^1];
        buttons[1].Run();
        await Settle();

        // Assert
        await Assert.That(buttons.Select(b => b.Label)).IsEquivalentTo(["Open", WindowCi.SendLabel], CollectionOrdering.Matching);
        await Assert.That(pane.Agent.CiSending?.Stage).IsEqualTo(CiSendStage.Confirm);
        await Assert.That(pane.Agent.BoxFocused).IsTrue();
        await Assert.That(_ci.SendAction("/nowhere", "main") is null).IsTrue();
    }
}
