using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ui;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// A watched PR in the corner box (Ui/CiBox.cs, Integrations/Ci/CiFollow.cs) and the made-up states' provider that is
/// never asked (Integrations/Ci/CiFakes.cs).
/// </summary>
public class CiWatchBoxTests
{
    private static readonly DateTimeOffset Wall = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private static CiWatch Watch(int rounds, int max) => new()
    {
        PaneId = 1, AgentName = "Claude Code", How = CiMergeHow.Squash, MaxRounds = max, Rounds = rounds, Status = "waits for checks",
    };

    [Test]
    public async Task A_watched_PR_tab_says_what_the_watch_does_and_how_many_fix_rounds_went()
    {
        // Arrange
        var t = CiFakes.Make("running", Wall)!;
        t.Watch = Watch(1, 3);

        // Act
        var model = CiBoxModel.Build(t, 0, agent: false, focused: true, Wall);

        // Assert
        int header = model.Lines.ToList().FindIndex(l => l.Kind == CiLineKind.Header && l.Text == "WATCHING UNTIL MERGED");
        await Assert.That(header).IsGreaterThan(0);
        var status = model.Lines[header + 1];
        await Assert.That(status.Kind).IsEqualTo(CiLineKind.Sub);
        await Assert.That(status.Text).IsEqualTo("waits for checks");
        await Assert.That(status.Right).IsEqualTo("1 of 3 fixes");
        await Assert.That(model.Lines[^1].Text).Contains("|w|stop watching");
    }

    [Test]
    public async Task A_watch_without_fix_rounds_shows_no_count()
    {
        // Arrange
        var t = CiFakes.Make("running", Wall)!;
        t.Watch = Watch(0, 0);

        // Act
        var model = CiBoxModel.Build(t, 0, agent: false, focused: false, Wall);

        // Assert
        await Assert.That(model.Lines.Single(l => l.Text == "waits for checks").Right).IsEqualTo("");
    }

    [Test]
    [Arguments("running", "|w|watch until merged")]
    [Arguments("merged", "")]
    public async Task W_is_offered_only_while_the_PR_is_open(string state, string expected)
    {
        // Arrange
        var t = CiFakes.Make(state, Wall)!;

        // Act
        string hint = CiBoxModel.Build(t, 0, agent: false, focused: true, Wall).Lines[^1].Text;

        // Assert
        await Assert.That(hint.Contains("|w|", StringComparison.Ordinal)).IsEqualTo(expected.Length > 0);
        if (expected.Length > 0) await Assert.That(hint).Contains(expected);
    }

    [Test]
    [Arguments(0, "watch")]
    [Arguments(2, "watch 2/3")]
    public async Task The_collapsed_box_says_watch_and_the_rounds_sent(int rounds, string expected)
    {
        // Arrange
        var t = CiFakes.Make("passed", Wall)!;
        t.Watch = Watch(rounds, 3);

        // Act
        var box = CiFollow.Collapsed(t, alone: false);

        // Assert
        await Assert.That(box!.Value.Dim).IsEqualTo(expected);
    }

    [Test]
    [Arguments("GitHub", "Squash", "gh pr merge 44 --squash")]
    [Arguments("AzureDevOps", "Default", "az repos pr update --id 44 --status completed")]
    public async Task The_made_up_provider_names_a_merge_but_never_merges(string host, string how, string command)
    {
        // Arrange
        var provider = new CiNameOnly(Enum.Parse<CiHost>(host));
        var q = new CiQuery("fake", "fix/x", CiRemote.GitHub("you/erikterm"), 44);

        // Act
        var merge = provider.MergeHow(in q, PrMergeMethod.Auto, out string? error);
        string argv = string.Join(' ', provider.MergeArgv(in q, 44, merge!.Value, null));
        string? merged = provider.Merge(in q, ["gh", "pr", "merge"]);

        // Assert
        await Assert.That(merge).IsEqualTo(Enum.Parse<CiMergeHow>(how));
        await Assert.That(error).IsNull();
        await Assert.That(argv).IsEqualTo(command);
        await Assert.That(merged).IsEqualTo("a made-up pull request can't merge");
    }

    [Test]
    public async Task The_made_up_provider_gives_a_made_up_log_for_each_failed_row()
    {
        // Arrange
        var t = CiFakes.Make("failed", Wall)!;
        var rows = CiFailures.Rows(t, 0, null);
        var q = new CiQuery("fake", "fix/x", t.Remote, 44);

        // Act
        var logs = t.Provider.FailureLogs(in q, rows);

        // Assert
        await Assert.That(logs.Jobs.Select(j => j.Name)).IsEquivalentTo(rows.Select(r => r.Name), CollectionOrdering.Matching);
        await Assert.That(logs.Jobs[0].Lines[0]).IsEqualTo("Run " + rows[0].Name);
    }
}
