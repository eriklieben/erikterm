using System.Text.Json;
using ErikTerm.App.Agents;

namespace ErikTerm.Tests;

/// <summary>A session counts once, whatever its folder is called now, and on the days it spent (Agents/UsageIndex.cs, Agents/UsageDays.cs).</summary>
public class UsageCountedOnceTests
{
    private const string Me = "11111111-1111-1111-1111-111111111111";
    private static readonly DateOnly Since = new(2026, 12, 1), The12th = new(2026, 12, 12), The13th = new(2026, 12, 13), The14th = new(2026, 12, 14);

    private sealed record Machine(string Projects, UsagePaths Paths)
    {
        public string Folder(string name) => Path.Combine(Projects, name);
    }

    private static string Message(string at) => $"{{\"type\":\"assistant\",\"timestamp\":\"{at}\"}}";

    private static string CostState(double cost) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["type"] = "cost-state", ["sessionId"] = Me, ["totalCostUSD"] = cost, ["totalDuration"] = 1000, ["totalAPIDuration"] = 500,
        ["modelUsage"] = new Dictionary<string, object> { ["claude-opus-5-5"] = new Dictionary<string, double> { ["costUSD"] = cost } },
    });

    /// <summary>One session's transcript, in the folder of a project called old.</summary>
    private static Machine ArrangeMachine(params string[] lines)
    {
        string dir = Path.Combine(Path.GetTempPath(), "et-once-" + Guid.NewGuid().ToString("N"));
        var m = new Machine(Path.Combine(dir, "claude", "projects"),
            new UsagePaths(Path.Combine(dir, "agent-usage.json"), Path.Combine(dir, "agent-usage-index.json"), [Path.Combine(dir, "claude")], [Path.Combine(dir, "copilot")]));
        Directory.CreateDirectory(m.Folder("-old"));
        string transcript = Path.Combine(m.Folder("-old"), Me + ".jsonl");
        File.WriteAllLines(transcript, lines);
        File.SetLastWriteTime(transcript, new DateTime(2026, 12, 12, 10, 0, 0));
        return m;
    }

    private static UsageSnapshot Refreshed(Machine m, UsageIndex index)
    {
        index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);
        return index.Snapshot();
    }

    private static AgentCostLedger Shown(Machine m, AgentCostLedger ledger)
    {
        var (from, days) = Refreshed(m, new UsageIndex()).Rebuilt(ledger, Since, The14th);
        return ledger.WithDays(from, The14th, days, new Dictionary<string, string>());
    }

    private static double Cost(AgentCostLedger shown, DateOnly day) => Math.Round(shown.Day(day).CostUsd, 6);

    [Test]
    [RunOn(OS.Linux | OS.MacOS)]
    public async Task A_renamed_project_with_links_under_its_old_names_counts_once()
    {
        // Arrange: read before the rename, which leaves two links
        var m = ArrangeMachine(Message("2026-12-13T10:00:00Z"), CostState(5));
        var index = new UsageIndex();
        Refreshed(m, index);
        Directory.Move(m.Folder("-old"), m.Folder("-new"));
        Directory.CreateSymbolicLink(m.Folder("-old"), "-new");
        Directory.CreateSymbolicLink(m.Folder("-other"), m.Folder("-new"));
        Directory.CreateSymbolicLink(m.Folder("-gone"), "-nowhere");

        // Act
        var snapshot = Refreshed(m, index);
        index.Save(m.Paths.Index);
        string saved = await File.ReadAllTextAsync(m.Paths.Index);

        // Assert
        await Assert.That(snapshot.Days.Single().CostUsd).IsEqualTo(5.0);
        await Assert.That(snapshot.Days.Single().Sessions).IsEqualTo(1);
        await Assert.That(saved).Contains("-new").And.DoesNotContain("-old");
    }

    [Test]
    public async Task A_renamed_project_without_a_link_counts_once_and_goes_on()
    {
        // Arrange
        var m = ArrangeMachine(Message("2026-12-13T10:00:00Z"), CostState(5));
        var index = new UsageIndex();
        Refreshed(m, index);
        Directory.Move(m.Folder("-old"), m.Folder("-new"));
        await File.AppendAllLinesAsync(Path.Combine(m.Folder("-new"), Me + ".jsonl"), [Message("2026-12-14T10:00:00Z"), CostState(7)]);

        // Act
        var snapshot = Refreshed(m, index);

        // Assert
        await Assert.That(snapshot.Days.Select(d => d.CostUsd)).IsEquivalentTo([5.0, 2.0]);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)]
    public async Task A_link_to_a_folder_elsewhere_is_read_and_two_to_the_same_once()
    {
        // Arrange
        var m = ArrangeMachine();
        string elsewhere = Path.Combine(Path.GetDirectoryName(m.Paths.Index)!, "elsewhere");
        Directory.Move(m.Folder("-old"), elsewhere);
        Directory.CreateSymbolicLink(m.Folder("-a"), elsewhere);
        Directory.CreateSymbolicLink(m.Folder("-b"), elsewhere);

        // Act
        var folders = AgentSessionFiles.SessionFolders(m.Projects, out var aliases);

        // Assert
        await Assert.That(folders.Select(d => d.Name)).IsEquivalentTo(["-a"]);
        await Assert.That(aliases.Select(d => d.Name)).IsEquivalentTo(["-b"]);
    }

    [Test]
    public async Task A_session_that_wrote_its_cost_when_it_ended_counts_on_the_days_it_spent()
    {
        // Arrange: the status line saw 3, 4 and 1 on three days; the file has all 8 on the last
        var m = ArrangeMachine(Message("2026-12-14T10:00:00Z"), CostState(8));
        var ledger = new AgentCostLedger();
        ledger.Record(Me, new AgentCostReport(3, 100, 50), The12th, 1, 1);
        ledger.Record(Me, new AgentCostReport(7, 200, 90), The13th, 2, 2);
        ledger.Record(Me, new AgentCostReport(8, 300, 95), The14th, 3, 3);

        // Act
        var shown = Shown(m, ledger);

        // Assert
        await Assert.That(new[] { Cost(shown, The12th), Cost(shown, The13th), Cost(shown, The14th) }).IsEquivalentTo([3.0, 4.0, 1.0], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(shown.SessionsBetween(The12th, The14th)).IsEqualTo(1);
        await Assert.That(Math.Round(shown.ModelsBetween(The12th, The12th)["claude-code/claude-opus-5-5"], 6)).IsEqualTo(3.0);
        await Assert.That(Math.Round(shown.ByProfile(The13th, The13th).Single().Totals.CostUsd, 6)).IsEqualTo(4.0);
    }

    [Test]
    public async Task A_day_whose_cost_all_belongs_to_earlier_ones_has_no_session_left()
    {
        // Arrange
        var m = ArrangeMachine(Message("2026-12-14T10:00:00Z"), CostState(8));
        var ledger = new AgentCostLedger();
        ledger.Record(Me, new AgentCostReport(8, 0, 0), The13th, 1, 1);

        // Act
        var shown = Shown(m, ledger);

        // Assert
        await Assert.That(Cost(shown, The13th)).IsEqualTo(8.0);
        await Assert.That(shown.Day(The14th).Sessions).IsEqualTo(0);
        await Assert.That(Cost(shown, The14th)).IsEqualTo(0.0);
    }

    [Test]
    public async Task A_running_session_counts_on_each_day_what_it_spent_then()
    {
        // Arrange: its file has no cost yet
        var m = ArrangeMachine(Message("2026-12-12T10:00:00Z"));
        var ledger = new AgentCostLedger();
        ledger.Record(Me, new AgentCostReport(400, 0, 0), The12th, 1, 1);
        ledger.Record(Me, new AgentCostReport(421, 0, 0), The14th, 2, 2);

        // Act
        var shown = Shown(m, ledger);

        // Assert
        await Assert.That(Cost(shown, The12th)).IsEqualTo(400.0);
        await Assert.That(Cost(shown, The14th)).IsEqualTo(21.0);
    }

    [Test]
    public async Task A_total_saved_before_the_days_were_kept_goes_where_the_saved_days_have_room()
    {
        // Arrange: a ledger as an older version wrote it: 400 on the 12th, 21 on the 14th, all one session's
        var m = ArrangeMachine(Message("2026-12-12T10:00:00Z"));
        await File.WriteAllTextAsync(m.Paths.Ledger, $$"""
            {"version":1,"days":[{"day":"2026-12-12","cost_usd":400,"sessions":1},{"day":"2026-12-14","cost_usd":21,"sessions":1}],
             "sessions":[{"id":"{{Me}}","cost_usd":421,"day":"2026-12-14","seen":5}]}
            """);
        var ledger = AgentCostLedger.Load(m.Paths.Ledger);

        // Act
        var before = Shown(m, ledger);
        ledger.Record(Me, new AgentCostReport(423, 0, 0), The14th, 6, 6); // and it goes on
        var after = Shown(m, ledger);

        // Assert
        await Assert.That(Cost(before, The12th)).IsEqualTo(400.0);
        await Assert.That(Cost(before, The14th)).IsEqualTo(21.0);
        await Assert.That(Cost(after, The12th)).IsEqualTo(400.0);
        await Assert.That(Cost(after, The14th)).IsEqualTo(23.0);
    }

    [Test]
    public async Task What_a_fork_carried_over_is_not_counted_for_it()
    {
        // Arrange
        var m = ArrangeMachine(Message("2026-12-12T10:00:00Z"));
        var ledger = new AgentCostLedger();
        ledger.Record("parent", new AgentCostReport(100, 0, 0), The13th, 1, 1);
        ledger.Record("fork", new AgentCostReport(102, 0, 0, "parent"), The14th, 2, 2);

        // Act
        var shown = Shown(m, ledger);

        // Assert
        await Assert.That(Cost(shown, The13th)).IsEqualTo(100.0);
        await Assert.That(Cost(shown, The14th)).IsEqualTo(2.0);
    }

    [Test]
    public async Task The_days_of_a_session_are_saved()
    {
        // Arrange
        var m = ArrangeMachine();
        var ledger = new AgentCostLedger();
        ledger.Record(Me, new AgentCostReport(3, 0, 0), The13th, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1);
        ledger.Save(m.Paths.Ledger, The14th, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        // Act
        var back = AgentCostLedger.Load(m.Paths.Ledger).SessionsByDay().Single();

        // Assert
        await Assert.That(back.Spent!["2026-12-13"].CostUsd).IsEqualTo(3.0);
    }
}
