using System.Text.Json;
using ErikTerm.App.Agents;
using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

public class UsageRebuildTests
{
    private const string Me = "11111111-1111-1111-1111-111111111111", Other = "22222222-2222-2222-2222-222222222222";
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static string Message(string at) => $"{{\"type\":\"assistant\",\"timestamp\":\"{at}\"}}";

    private static string CostState(string session, double cost, long duration = 0, double opus = 0, double haiku = 0) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["type"] = "cost-state",
        ["sessionId"] = session,
        ["totalCostUSD"] = cost,
        ["totalDuration"] = duration,
        ["totalAPIDuration"] = duration / 2,
        ["modelUsage"] = new Dictionary<string, object>
        {
            ["claude-opus-5-5"] = new Dictionary<string, double> { ["costUSD"] = opus },
            ["claude-haiku-5-5"] = new Dictionary<string, double> { ["costUSD"] = haiku },
        },
    });

    private static UsageTotals Totals(string at, double cost, long duration = 0) =>
        new(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture), cost, duration, 0, new Dictionary<string, double>());

    // ---- Claude Code transcripts ----------------------------------------------------------------

    [Test]
    public async Task A_cost_record_is_at_the_time_of_the_line_before_it_and_only_this_sessions_count()
    {
        // Arrange
        string[] lines =
        [
            Message("2026-12-14T08:00:00.000Z"), CostState(Me, 5),
            Message("2026-12-14T09:30:00.000Z"), CostState(Other, 900), CostState(Me, 8),
        ];

        // Act
        var totals = UsageRebuild.ReadClaude(lines, Me);

        // Assert
        await Assert.That(totals.Select(t => t.CostUsd).ToArray()).IsEquivalentTo(new[] { 5.0, 8.0 });
        await Assert.That(totals[1].At).IsEqualTo(DateTimeOffset.Parse("2026-12-14T09:30:00Z"));
    }

    [Test]
    public async Task A_cost_record_before_any_dated_line_is_skipped()
    {
        // Act
        var totals = UsageRebuild.ReadClaude([CostState(Me, 5), "{broken", Message("2026-12-14T08:00:00Z"), CostState(Me, 6)], Me);

        // Assert
        await Assert.That(totals.Count).IsEqualTo(1);
        await Assert.That(totals[0].CostUsd).IsEqualTo(6.0);
    }

    [Test]
    public async Task What_a_session_spent_is_what_its_running_total_grew_by()
    {
        // Act
        var steps = UsageRebuild.StepsOf([Totals("2026-12-13T10:00Z", 5, 1000), Totals("2026-12-14T10:00Z", 8, 3000)], forked: false);

        // Assert
        await Assert.That(steps.Select(s => s.CostUsd).ToArray()).IsEquivalentTo(new[] { 5.0, 3.0 });
        await Assert.That(steps.Select(s => s.DurationMs).ToArray()).IsEquivalentTo(new long[] { 1000, 2000 });
    }

    [Test]
    public async Task A_fork_does_not_count_what_it_carried_over_from_its_parent()
    {
        // Act
        var steps = UsageRebuild.StepsOf([Totals("2026-12-14T10:00Z", 1900), Totals("2026-12-14T11:00Z", 1905)], forked: true);

        // Assert
        await Assert.That(steps.Sum(s => s.CostUsd)).IsEqualTo(5.0);
    }

    [Test]
    public async Task A_total_that_fell_to_near_zero_started_again_and_one_that_went_back_a_little_adds_nothing()
    {
        // Act
        var steps = UsageRebuild.StepsOf(
            [Totals("2026-12-14T10:00Z", 100), Totals("2026-12-14T11:00Z", 90), Totals("2026-12-14T12:00Z", 95), Totals("2026-12-14T13:00Z", 4), Totals("2026-12-14T14:00Z", 6)],
            forked: false);

        // Assert (100, nothing for 90, 5 for 95, the whole 4 again, then 2)
        await Assert.That(steps.Select(s => s.CostUsd).ToArray()).IsEquivalentTo(new[] { 100.0, 5.0, 4.0, 2.0 });
    }

    [Test]
    public async Task The_models_of_a_step_add_up_to_its_cost()
    {
        // Arrange
        var totals = UsageRebuild.ReadClaude([Message("2026-12-14T08:00:00Z"), CostState(Me, 10, opus: 9, haiku: 1), Message("2026-12-14T09:00:00Z"), CostState(Me, 14, opus: 11, haiku: 2)], Me);

        // Act
        var steps = UsageRebuild.StepsOf(totals, forked: false);

        // Assert (4 more: opus grew by 2 and haiku by 1, so 8/3 and 4/3)
        await Assert.That(steps[1].Models["claude-code/claude-opus-5-5"]).IsEqualTo(8.0 / 3, new Tolerance());
        await Assert.That(steps[1].Models.Values.Sum()).IsEqualTo(4.0, new Tolerance());
    }

    private sealed class Tolerance : IEqualityComparer<double>
    {
        public bool Equals(double a, double b) => Math.Abs(a - b) < 1e-9;
        public int GetHashCode(double d) => d.GetHashCode();
    }

    // ---- Copilot CLI logs -----------------------------------------------------------------------

    private static string Call(string at, string model, double nano, long duration = 1000) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["type"] = "session.usage_record",
        ["timestamp"] = at,
        ["data"] = new Dictionary<string, object>
        {
            ["usage"] = new Dictionary<string, object>
            {
                ["model"] = model, ["modelDisplayName"] = "GPT-5.4", ["duration"] = duration,
                ["copilotUsage"] = new Dictionary<string, object> { ["totalNanoAiu"] = nano },
            },
        },
    });

    [Test]
    public async Task A_copilot_model_call_costs_its_ai_credits_at_a_cent_each()
    {
        // Arrange
        var names = new Dictionary<string, string>();

        // Act
        var steps = UsageRebuild.ReadCopilot(["{\"type\":\"session.start\"}", Call("2026-12-14T10:00:00Z", "gpt-5.4", 2e9, 1500)], names);

        // Assert
        await Assert.That(steps.Count).IsEqualTo(1);
        await Assert.That(steps[0].CostUsd).IsEqualTo(0.02, new Tolerance());
        await Assert.That(steps[0].ApiDurationMs).IsEqualTo(1500L);
        await Assert.That(steps[0].Models.ContainsKey("copilot-cli/gpt-5.4")).IsTrue();
        await Assert.That(names["copilot-cli/gpt-5.4"]).IsEqualTo("GPT-5.4");
    }

    // ---- Days -----------------------------------------------------------------------------------

    [Test]
    public async Task A_step_is_on_the_day_it_was_in_local_time_and_a_session_counts_once_a_day()
    {
        // Arrange: UTC+2, so 23:30 UTC on the 13th is half past one on the 14th.
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
        var days = new UsageRebuild.Days(zone);
        var empty = new Dictionary<string, double>();

        // Act
        days.Add(Me, [new UsageStep(DateTimeOffset.Parse("2026-12-13T23:30:00Z"), 3, 10, 5, empty), new UsageStep(DateTimeOffset.Parse("2026-12-14T08:00:00Z"), 2, 0, 0, empty),
            new UsageStep(DateTimeOffset.Parse("2026-12-12T08:00:00Z"), 99, 0, 0, empty)], new DateOnly(2026, 12, 13));

        // Assert
        var day = days.Result().Single();
        await Assert.That(day.Day).IsEqualTo("2026-12-14");
        await Assert.That(day.CostUsd).IsEqualTo(5.0);
        await Assert.That(day.Sessions).IsEqualTo(1);
        await Assert.That(day.DurationMs).IsEqualTo(10L);
    }

    // ---- The ledger -----------------------------------------------------------------------------

    private static string LedgerFile(string dir, params (string Day, double Cost)[] days)
    {
        string path = Path.Combine(dir, "agent-usage.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = 1,
            ["days"] = days.Select(d => new Dictionary<string, object> { ["day"] = d.Day, ["cost_usd"] = d.Cost, ["sessions"] = 3 }),
            ["sessions"] = new[] { new Dictionary<string, object> { ["id"] = Me, ["cost_usd"] = 40.0, ["day"] = "2026-12-14", ["seen"] = 1 } },
        }));
        return path;
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "et-rebuild-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task Replacing_days_swaps_those_in_the_range_and_keeps_the_rest_and_the_sessions()
    {
        // Arrange
        string dir = TempDir();
        var ledger = AgentCostLedger.LoadStrict(LedgerFile(dir, ("2026-12-01", 10), ("2026-12-13", 500), ("2026-12-14", 700), ("2026-12-15", 20)))!;

        // Act
        ledger.ReplaceDays(new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 14), [new AgentCostDay { Day = "2026-12-14", CostUsd = 7 }], new Dictionary<string, string>());

        // Assert
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 1)).CostUsd).IsEqualTo(10.0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 13)).CostUsd).IsEqualTo(0.0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 14)).CostUsd).IsEqualTo(7.0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 15)).CostUsd).IsEqualTo(20.0);
        await Assert.That(ledger.Session(Me)).IsEqualTo(40.0);
    }

    [Test]
    public async Task A_ledger_file_that_cannot_be_read_is_not_taken_for_an_empty_one()
    {
        // Arrange
        string dir = TempDir();
        string path = Path.Combine(dir, "agent-usage.json");
        await File.WriteAllTextAsync(path, "{not json");

        // Act
        var broken = AgentCostLedger.LoadStrict(path);
        var missing = AgentCostLedger.LoadStrict(Path.Combine(dir, "none.json"));

        // Assert
        await Assert.That(broken).IsNull();
        await Assert.That(missing).IsNotNull();
    }

    // ---- erikterm cli rebuild-usage -------------------------------------------------------------

    private sealed record Machine(string Dir, UsageRebuildCli.UsagePaths Paths);

    /// <summary>A Claude transcript over two days, an older one, a Copilot log, and a saved ledger that counted too much.</summary>
    private static Machine ArrangeMachine()
    {
        string dir = TempDir();
        string project = Path.Combine(dir, "claude", "projects", "-work");
        Directory.CreateDirectory(project);
        string transcript = Path.Combine(project, Me + ".jsonl");
        File.WriteAllLines(transcript, [Message("2026-12-13T10:00:00Z"), CostState(Me, 5, opus: 5), Message("2026-12-14T10:00:00Z"), CostState(Me, 8, opus: 8)]);
        File.SetLastWriteTime(transcript, new DateTime(2026, 12, 14, 10, 0, 0));
        string older = Path.Combine(project, "44444444-4444-4444-4444-444444444444.jsonl");
        File.WriteAllLines(older, [Message("2026-12-12T10:00:00Z"), CostState("44444444-4444-4444-4444-444444444444", 2, opus: 2)]);
        File.SetLastWriteTime(older, new DateTime(2026, 12, 12, 10, 0, 0));
        string session = Path.Combine(dir, "copilot", "session-state", Other);
        Directory.CreateDirectory(session);
        string events = Path.Combine(session, "events.jsonl");
        File.WriteAllLines(events, [Call("2026-12-14T09:00:00Z", "gpt-5.4", 3e9)]);
        File.SetLastWriteTime(events, new DateTime(2026, 12, 14, 9, 0, 0));
        string ledger = LedgerFile(dir, ("2026-12-01", 10), ("2026-12-13", 500), ("2026-12-14", 700));
        return new Machine(dir, new UsageRebuildCli.UsagePaths(ledger, Path.Combine(dir, "claude"), Path.Combine(dir, "copilot")));
    }

    private static (int Exit, string Output) Rebuild(Machine m, params string[] args)
    {
        var inv = CliParser.Parse(["rebuild-usage", .. args]);
        var stdout = new StringWriter();
        int exit = UsageRebuildCli.Run(inv, stdout, m.Paths, TimeZoneInfo.Utc, Noon);
        return (exit, stdout.ToString());
    }

    [Test]
    public async Task Without_apply_it_shows_saved_against_rebuilt_and_changes_nothing()
    {
        // Arrange
        var m = ArrangeMachine();
        string before = await File.ReadAllTextAsync(m.Paths.Ledger);

        // Act
        var (exit, output) = Rebuild(m, "--days", "3");

        // Assert
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(output).Contains("$500.00");
        await Assert.That(output).Contains("Nothing was changed");
        await Assert.That(await File.ReadAllTextAsync(m.Paths.Ledger)).IsEqualTo(before);
        await Assert.That(Directory.GetFiles(m.Dir, "*.bak", SearchOption.AllDirectories).Length).IsEqualTo(0);
    }

    [Test]
    public async Task With_apply_it_keeps_a_copy_and_replaces_the_days_with_what_the_files_say()
    {
        // Arrange
        var m = ArrangeMachine();
        string before = await File.ReadAllTextAsync(m.Paths.Ledger);

        // Act
        var (exit, _) = Rebuild(m, "--days", "3", "--apply");

        // Assert: the 13th is Claude's 5, the 14th is Claude's 3 more and Copilot's 3 credits ($0.03); the 1st is outside the days.
        var ledger = AgentCostLedger.LoadStrict(m.Paths.Ledger)!;
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 13)).CostUsd).IsEqualTo(5.0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 14)).CostUsd).IsEqualTo(3.03, new Tolerance());
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 1)).CostUsd).IsEqualTo(10.0);
        await Assert.That(ledger.ModelsBetween(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14)).Keys).Contains("copilot-cli/gpt-5.4");
        await Assert.That(ledger.ModelName("copilot-cli/gpt-5.4")).IsEqualTo("GPT-5.4");
        string backup = Directory.GetFiles(m.Dir, "agent-usage.json.*.bak").Single();
        await Assert.That(await File.ReadAllTextAsync(backup)).IsEqualTo(before);
    }

    [Test]
    public async Task Days_older_than_the_oldest_file_are_not_rebuilt_because_what_was_there_may_be_gone()
    {
        // Arrange: every file is from the 14th, so the 13th has nothing to be rebuilt from.
        var m = ArrangeMachine();
        File.SetLastWriteTime(Path.Combine(m.Dir, "claude", "projects", "-work", Me + ".jsonl"), new DateTime(2026, 12, 14, 10, 0, 0));
        File.SetLastWriteTime(Path.Combine(m.Dir, "claude", "projects", "-work", "44444444-4444-4444-4444-444444444444.jsonl"), new DateTime(2026, 12, 14, 10, 0, 0));
        File.SetLastWriteTime(Path.Combine(m.Dir, "copilot", "session-state", Other, "events.jsonl"), new DateTime(2026, 12, 14, 9, 0, 0));

        // Act
        Rebuild(m, "--days", "3", "--apply");

        // Assert: from the 14th on only; the 13th stays as saved.
        var ledger = AgentCostLedger.LoadStrict(m.Paths.Ledger)!;
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 13)).CostUsd).IsEqualTo(500.0);
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 14)).CostUsd).IsEqualTo(3.03, new Tolerance());
    }

    [Test]
    public async Task A_session_saved_without_any_file_left_keeps_what_was_saved_for_it()
    {
        // Arrange: a ledger session on the 14th that no transcript has (its id is not Me or Other).
        var m = ArrangeMachine();
        string gone = "33333333-3333-3333-3333-333333333333";
        string json = (await File.ReadAllTextAsync(m.Paths.Ledger)).Replace(Me, gone);
        await File.WriteAllTextAsync(m.Paths.Ledger, json);

        // Act
        Rebuild(m, "--days", "3", "--apply");

        // Assert: 3 from Claude, 0.03 from Copilot and the 40 saved for the session that is gone.
        var ledger = AgentCostLedger.LoadStrict(m.Paths.Ledger)!;
        await Assert.That(ledger.Day(new DateOnly(2026, 12, 14)).CostUsd).IsEqualTo(43.03, new Tolerance());
    }

    [Test]
    public async Task With_nothing_on_disk_to_go_by_it_changes_nothing_and_says_so()
    {
        // Arrange
        string dir = TempDir();
        string ledger = LedgerFile(dir, ("2026-12-14", 700));
        var m = new Machine(dir, new UsageRebuildCli.UsagePaths(ledger, Path.Combine(dir, "none"), Path.Combine(dir, "none2")));

        // Act
        var (exit, output) = Rebuild(m, "--apply");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("nothing to rebuild from");
        await Assert.That(AgentCostLedger.LoadStrict(ledger)!.Day(new DateOnly(2026, 12, 14)).CostUsd).IsEqualTo(700.0);
    }

    [Test]
    public async Task A_ledger_file_that_cannot_be_read_stops_the_rebuild()
    {
        // Arrange
        var m = ArrangeMachine();
        await File.WriteAllTextAsync(m.Paths.Ledger, "{not json");

        // Act
        var (exit, output) = Rebuild(m, "--apply");

        // Assert
        await Assert.That(exit).IsEqualTo(1);
        await Assert.That(output).Contains("can't be read");
        await Assert.That(await File.ReadAllTextAsync(m.Paths.Ledger)).IsEqualTo("{not json");
    }

    [Test]
    [Arguments("0")]
    [Arguments("401")]
    [Arguments("many")]
    public async Task The_number_of_days_must_be_a_whole_number_the_ledger_can_hold(string days)
    {
        // Act
        var ex = Assert.Throws<CliUsageException>(() => CliParser.Parse(["rebuild-usage", "--days", days]));

        // Assert
        await Assert.That(ex.Message).Contains("--days");
    }
}
