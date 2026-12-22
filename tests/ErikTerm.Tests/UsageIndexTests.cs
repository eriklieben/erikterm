using System.Text.Json;
using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;
using ErikTerm.App.Ui;

namespace ErikTerm.Tests;

public class UsageIndexTests
{
    private const string Me = "11111111-1111-1111-1111-111111111111", Fork = "22222222-2222-2222-2222-222222222222";
    private static readonly DateOnly Since = new(2026, 12, 1), Today = new(2026, 12, 14);

    private sealed record Machine(string Dir, UsagePaths Paths, string Transcript);

    private static string Message(string at) => $"{{\"type\":\"assistant\",\"timestamp\":\"{at}\"}}";

    private static string CostState(string session, double cost) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["type"] = "cost-state", ["sessionId"] = session, ["totalCostUSD"] = cost, ["totalDuration"] = 1000, ["totalAPIDuration"] = 500,
        ["modelUsage"] = new Dictionary<string, object> { ["claude-opus-5-5"] = new Dictionary<string, double> { ["costUSD"] = cost } },
    });

    private static Machine ArrangeMachine(params string[] lines)
    {
        string dir = Path.Combine(Path.GetTempPath(), "et-index-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(dir, "claude", "projects", "-work");
        Directory.CreateDirectory(project);
        string transcript = Path.Combine(project, Me + ".jsonl");
        File.WriteAllLines(transcript, lines);
        File.SetLastWriteTime(transcript, new DateTime(2026, 12, 13, 10, 0, 0)); // the day it is about
        var paths = new UsagePaths(Path.Combine(dir, "agent-usage.json"), Path.Combine(dir, "agent-usage-index.json"), [Path.Combine(dir, "claude")], [Path.Combine(dir, "copilot")]);
        return new Machine(dir, paths, transcript);
    }

    private static string[] FirstDay() => [Message("2026-12-13T10:00:00Z"), CostState(Me, 5)];

    private static double Cost(UsageSnapshot s, string day) => s.Days.FirstOrDefault(d => d.Day == day)?.CostUsd ?? 0;

    private static UsageIndex Refreshed(Machine m, UsageIndex? index = null)
    {
        index ??= new UsageIndex();
        index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);
        return index;
    }

    [Test]
    public async Task A_file_that_grew_is_read_from_where_it_stopped_not_counted_again()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        var index = Refreshed(m);

        // Act
        File.AppendAllLines(m.Transcript, [Message("2026-12-14T09:00:00Z"), CostState(Me, 8)]);
        bool changed = index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);

        // Assert
        var snapshot = index.Snapshot();
        await Assert.That(changed).IsTrue();
        await Assert.That(Cost(snapshot, "2026-12-13")).IsEqualTo(5.0);
        await Assert.That(Cost(snapshot, "2026-12-14")).IsEqualTo(3.0);
    }

    [Test]
    public async Task A_file_that_did_not_change_is_not_read_again()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        var index = Refreshed(m);

        // Act
        bool changed = index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);

        // Assert
        await Assert.That(changed).IsFalse();
    }

    [Test]
    public async Task A_line_still_being_written_counts_once_it_is_finished()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        var index = Refreshed(m);
        File.AppendAllText(m.Transcript, Message("2026-12-14T09:00:00Z") + "\n" + CostState(Me, 8)); // no newline yet

        // Act
        index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);
        double unfinished = Cost(index.Snapshot(), "2026-12-14");
        File.AppendAllText(m.Transcript, "\n");
        index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);

        // Assert
        await Assert.That(unfinished).IsEqualTo(0.0);
        await Assert.That(Cost(index.Snapshot(), "2026-12-14")).IsEqualTo(3.0);
    }

    [Test]
    public async Task A_file_that_was_replaced_is_read_from_the_start()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        var index = Refreshed(m);

        // Act: shorter than before, different start.
        File.WriteAllLines(m.Transcript, [Message("2026-12-14T09:00:00Z"), CostState(Me, 2)]);
        index.Refresh(m.Paths, Since, TimeZoneInfo.Utc);

        // Assert
        var snapshot = index.Snapshot();
        await Assert.That(Cost(snapshot, "2026-12-13")).IsEqualTo(0.0);
        await Assert.That(Cost(snapshot, "2026-12-14")).IsEqualTo(2.0);
    }

    [Test]
    public async Task A_saved_index_carries_on_after_a_restart_and_a_fork_stays_a_fork()
    {
        // Arrange: a fork whose first record holds its parent's 1900.
        var m = ArrangeMachine(FirstDay());
        string fork = Path.Combine(Path.GetDirectoryName(m.Transcript)!, Fork + ".jsonl");
        string derived = JsonSerializer.Serialize(new Dictionary<string, object> { ["type"] = "derived-from", ["sessions"] = new[] { new Dictionary<string, string> { ["id"] = Me, ["via"] = "fork" } } });
        File.WriteAllLines(fork, [derived, Message("2026-12-14T08:00:00Z"), CostState(Fork, 1900)]);
        var first = Refreshed(m);
        first.Save(m.Paths.Index);

        // Act
        File.AppendAllLines(fork, [Message("2026-12-14T09:00:00Z"), CostState(Fork, 1904)]);
        File.AppendAllLines(m.Transcript, [Message("2026-12-14T09:00:00Z"), CostState(Me, 8)]);
        var again = Refreshed(m, UsageIndex.Load(m.Paths.Index));

        // Assert: 5 + 3 of its own, and 4 of the fork's: not 1900.
        await Assert.That(Cost(again.Snapshot(), "2026-12-13") + Cost(again.Snapshot(), "2026-12-14")).IsEqualTo(12.0);
    }

    [Test]
    public async Task What_a_file_spent_stays_when_the_agent_cleans_it_up_and_coverage_does_not_move_forward()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        File.SetLastWriteTime(m.Transcript, new DateTime(2026, 12, 13, 10, 0, 0));
        var index = Refreshed(m);
        var covered = index.Snapshot().CoveredFrom;
        index.Save(m.Paths.Index);

        // Act
        File.Delete(m.Transcript);
        var later = UsageIndex.Load(m.Paths.Index);
        later.Refresh(m.Paths, Since, TimeZoneInfo.Utc);

        // Assert
        var snapshot = later.Snapshot();
        await Assert.That(Cost(snapshot, "2026-12-13")).IsEqualTo(5.0);
        await Assert.That(snapshot.CoveredFrom).IsEqualTo(covered);
        await Assert.That(snapshot.Known).Contains(Me);
    }

    [Test]
    public async Task An_index_file_that_cannot_be_read_is_an_empty_one_read_again_from_the_files()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        await File.WriteAllTextAsync(m.Paths.Index, "{not json");

        // Act
        var index = Refreshed(m, UsageIndex.Load(m.Paths.Index));

        // Assert
        await Assert.That(Cost(index.Snapshot(), "2026-12-13")).IsEqualTo(5.0);
    }

    [Test]
    public async Task A_fork_that_has_spent_nothing_of_its_own_is_still_a_session_with_a_file()
    {
        // Arrange: the ledger counted 1900 for it; its file only holds its parent's totals.
        var m = ArrangeMachine(FirstDay());
        string fork = Path.Combine(Path.GetDirectoryName(m.Transcript)!, Fork + ".jsonl");
        string derived = JsonSerializer.Serialize(new Dictionary<string, object> { ["type"] = "derived-from", ["sessions"] = new[] { new Dictionary<string, string> { ["id"] = Me, ["via"] = "fork" } } });
        File.WriteAllLines(fork, [derived, Message("2026-12-13T08:00:00Z"), CostState(Fork, 1900)]);
        File.SetLastWriteTime(fork, new DateTime(2026, 12, 13, 10, 0, 0));
        var book = ArrangeBook(m, out var service);
        book.Ledger.Record(Fork, new AgentCostReport(1900, 0, 0), new DateOnly(2026, 12, 13), 1, 1);

        // Act
        service.Refresh(Today, Since);

        // Assert
        await Assert.That(book.Shown(Today).Day(new DateOnly(2026, 12, 13)).CostUsd).IsEqualTo(5.0);
    }

    // ---- The service ----------------------------------------------------------------------------

    [Test]
    public async Task The_service_refreshes_in_the_background_and_not_again_within_a_few_seconds()
    {
        // Arrange
        var m = ArrangeMachine(FirstDay());
        long now = 100_000;
        var service = new UsageIndexService(m.Paths, TimeZoneInfo.Utc, () => now);

        // Act
        bool first = service.Start(Today, out var run);
        await run;
        bool tooSoon = service.Start(Today, out _);
        now += UsageIndexService.MinGapMs;
        bool later = service.Start(Today, out var again);
        await again;

        // Assert
        await Assert.That(first).IsTrue();
        await Assert.That(service.Updating).IsFalse();
        await Assert.That(tooSoon).IsFalse();
        await Assert.That(later).IsTrue();
        await Assert.That(Cost(service.Snapshot!, "2026-12-13")).IsEqualTo(5.0);
        await Assert.That(File.Exists(m.Paths.Index)).IsTrue();
    }

    // ---- What the panel shows -------------------------------------------------------------------

    private static AgentUsageBook ArrangeBook(Machine m, out UsageIndexService service)
    {
        service = new UsageIndexService(m.Paths, TimeZoneInfo.Utc);
        return new AgentUsageBook(null) { Index = service };
    }

    [Test]
    public async Task The_panel_shows_the_ledger_until_the_files_have_been_read_and_then_what_they_say()
    {
        // Arrange: the ledger counted 100 for the 13th, the files say 5.
        var m = ArrangeMachine(FirstDay());
        var book = ArrangeBook(m, out var service);
        book.Ledger.Record("old-session", new AgentCostReport(100, 0, 0), new DateOnly(2026, 12, 13), 1, 1);
        var day = new DateOnly(2026, 12, 13);

        // Act
        double before = book.Shown(Today).Day(day).CostUsd;
        service.Refresh(Today, Since);
        double after = book.Shown(Today).Day(day).CostUsd;

        // Assert: 5 from the file, plus the 100 of a session that has no file.
        await Assert.That(before).IsEqualTo(100.0);
        await Assert.That(after).IsEqualTo(105.0);
        await Assert.That(book.Ledger.Day(day).CostUsd).IsEqualTo(100.0);
    }

    [Test]
    public async Task A_session_with_a_file_is_not_counted_twice_by_the_panel()
    {
        // Arrange: the ledger counted this session's 5 on the 13th too.
        var m = ArrangeMachine(FirstDay());
        var book = ArrangeBook(m, out var service);
        book.Ledger.Record(Me, new AgentCostReport(500, 0, 0), new DateOnly(2026, 12, 13), 1, 1);

        // Act
        service.Refresh(Today, Since);

        // Assert
        await Assert.That(book.Shown(Today).Day(new DateOnly(2026, 12, 13)).CostUsd).IsEqualTo(5.0);
    }

    [Test]
    public async Task Every_profiles_folder_is_read()
    {
        // Arrange: another profile's session spent 7 on the 13th.
        var m = ArrangeMachine(FirstDay());
        string work = Path.Combine(m.Dir, "claude-work");
        string project = Path.Combine(work, "projects", "-work");
        Directory.CreateDirectory(project);
        await File.WriteAllLinesAsync(Path.Combine(project, Fork + ".jsonl"), [Message("2026-12-13T11:00:00Z"), CostState(Fork, 7)]);
        m = m with { Paths = m.Paths with { ClaudeHomes = [.. m.Paths.ClaudeHomes, work] } };

        // Act
        var snapshot = Refreshed(m).Snapshot();

        // Assert
        await Assert.That(Cost(snapshot, "2026-12-13")).IsEqualTo(12.0);
        await Assert.That(snapshot.Known).Contains(Fork);
    }

    [Test]
    public async Task Each_day_and_model_is_split_by_the_profile_whose_folder_has_the_file()
    {
        // Arrange: a second profile's session spent 7; one of its sessions has a file without a cost yet.
        var m = ArrangeMachine(FirstDay());
        string work = Path.Combine(m.Dir, "claude-work"), project = Path.Combine(work, "projects", "-work");
        const string running = "33333333-3333-3333-3333-333333333333";
        Directory.CreateDirectory(project);
        await File.WriteAllLinesAsync(Path.Combine(project, Fork + ".jsonl"), [Message("2026-12-13T11:00:00Z"), CostState(Fork, 7)]);
        await File.WriteAllLinesAsync(Path.Combine(project, running + ".jsonl"), [Message("2026-12-13T11:00:00Z")]);
        m = m with { Paths = m.Paths with { ClaudeHomes = [.. m.Paths.ClaudeHomes, work] } };
        var book = ArrangeBook(m, out var service);
        var day = new DateOnly(2026, 12, 13);
        book.Ledger.Record(running, new AgentCostReport(2, 0, 0), day, 1, 1); // from before profiles were kept
        book.Ledger.Record("copilot", new AgentCostReport(1, 0, 0), day, 1, 1, ":copilot:octo-cat");

        // Act
        service.Refresh(Today, Since);
        var shown = book.Shown(Today);

        // Assert
        var split = shown.ByProfile(day, day).ToDictionary(p => p.Profile ?? "", p => p.Totals.CostUsd);
        await Assert.That(split[m.Paths.ClaudeHomes[0]]).IsEqualTo(5.0);
        await Assert.That(split[work]).IsEqualTo(9.0);
        await Assert.That(split[":copilot:octo-cat"]).IsEqualTo(1.0);
        await Assert.That(shown.Day(day).CostUsd).IsEqualTo(15.0);
        await Assert.That(shown.ModelsByProfile(day, day)[work]["claude-code/claude-opus-5-5"]).IsEqualTo(7.0);
    }

    [Test]
    public async Task A_session_the_files_have_no_cost_for_keeps_the_models_the_ledger_recorded()
    {
        // Arrange: 100, of which 60 was split over its models.
        var m = ArrangeMachine(FirstDay());
        var book = ArrangeBook(m, out var service);
        var day = new DateOnly(2026, 12, 13);
        book.Ledger.Record("running", new AgentCostReport(60, 0, 0), day, 1, 1);
        book.Ledger.RecordModels("running", AgentSessionFiles.ClaudeAgent, [new ModelCost("claude-haiku-5-5", "Haiku 5.5", 60, 1)], day, 1);
        book.Ledger.Record("running", new AgentCostReport(100, 0, 0), day, 2, 2);

        // Act
        service.Refresh(Today, Since);
        var shown = book.Shown(Today);

        // Assert
        var models = shown.ModelsBetween(day, day);
        await Assert.That(shown.Day(day).CostUsd).IsEqualTo(105.0);
        await Assert.That(models["claude-code/claude-haiku-5-5"]).IsEqualTo(60.0);
        await Assert.That(models["claude-code/claude-opus-5-5"]).IsEqualTo(5.0);
    }

    [Test]
    public async Task A_session_that_spent_on_two_days_is_one_session_of_the_week()
    {
        // Arrange: one session on the 13th and 14th, and one only the ledger knows.
        var m = ArrangeMachine([.. FirstDay(), Message("2026-12-14T09:00:00Z"), CostState(Me, 8)]);
        var book = ArrangeBook(m, out var service);
        book.Ledger.Record("no-file", new AgentCostReport(1, 0, 0), Today, 1, 1);
        book.Ledger.Record("before", new AgentCostReport(1, 0, 0), new DateOnly(2026, 12, 2), 1, 1);

        // Act
        service.Refresh(Today, Since);
        var shown = book.Shown(Today);

        // Assert: before the oldest file only a day's number is known, not which sessions.
        await Assert.That(shown.LastDays(Today, 7).Sessions).IsEqualTo(3);
        await Assert.That(shown.SessionsBetween(Today.AddDays(-6), Today)).IsEqualTo(2);
        await Assert.That(shown.SessionsBetween(Since, Today)).IsNull();
    }

    [Test]
    public async Task The_panel_says_updating_while_the_files_are_read_with_dots_that_move()
    {
        // Act
        var dots = new[] { 0L, 500, 1000, 1500, 2000 }.Select(AgentUsageOverlay.UpdatingText).ToArray();

        // Assert
        await Assert.That(dots).IsEquivalentTo(new[] { "updating", "updating.", "updating..", "updating...", "updating" });
        await Assert.That(new AgentUsageBook(null).Updating).IsFalse();
    }
}
