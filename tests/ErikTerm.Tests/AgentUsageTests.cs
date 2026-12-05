using ErikTerm.App.Agents;
using ErikTerm.App.Cli;
using ErikTerm.App.Ipc;
using ErikTerm.App.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>Agent Usage: the per-day cost ledger, the statusLine's rate_limits, and the limit warnings.</summary>
public class AgentUsageTests
{
    private static readonly DateOnly Day1 = new(2026, 12, 4), Day2 = new(2026, 12, 5);
    private const long T0 = 1_796_000_000_000; // Unix ms, any fixed moment

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "et-usage-" + Guid.NewGuid().ToString("N"), AgentCostLedger.FileName);

    private static void Remove(string file)
    {
        string? dir = Path.GetDirectoryName(file);
        if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    // ---- Ledger ---------------------------------------------------------------------------------

    [Test]
    public async Task A_session_adds_only_what_is_new_since_its_last_report()
    {
        // Arrange
        var ledger = new AgentCostLedger();

        // Act
        ledger.Record("s1", 0.40, 60_000, 10_000, Day1, T0, 0);
        ledger.Record("s1", 0.40, 60_000, 10_000, Day1, T0 + 1000, 1); // the same totals again
        ledger.Record("s1", 1.00, 120_000, 25_000, Day1, T0 + 2000, 2);

        // Assert
        var day = ledger.Day(Day1);
        await Assert.That(day.CostUsd).IsEqualTo(1.00).Within(1e-9);
        await Assert.That((day.DurationMs, day.ApiDurationMs, day.Sessions)).IsEqualTo((120_000L, 25_000L, 1));
    }

    [Test]
    public async Task Sessions_are_counted_separately_and_without_an_id_nothing_is_recorded()
    {
        // Arrange
        var ledger = new AgentCostLedger();

        // Act
        ledger.Record("a", 0.50, null, null, Day1, T0, 0);
        ledger.Record("b", 0.25, null, null, Day1, T0, 0);
        bool recorded = ledger.Record(null, 9.99, null, null, Day1, T0, 0);

        // Assert
        await Assert.That(recorded).IsFalse();
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(0.75).Within(1e-9);
        await Assert.That(ledger.Day(Day1).Sessions).IsEqualTo(2);
    }

    [Test]
    public async Task A_cost_that_went_down_starts_again_from_there()
    {
        // Arrange: /clear sets the session's cost back to 0
        var ledger = new AgentCostLedger();
        ledger.Record("s1", 2.00, null, null, Day1, T0, 0);

        // Act
        ledger.Record("s1", 0.10, null, null, Day1, T0 + 1000, 1);
        ledger.Record("s1", 0.30, null, null, Day1, T0 + 2000, 2);

        // Assert
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(2.30).Within(1e-9);
    }

    [Test]
    public async Task Spending_after_midnight_goes_to_the_new_day()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", 1.00, null, null, Day1, T0, 0);

        // Act
        ledger.Record("s1", 1.60, null, null, Day2, T0 + 3_600_000, 1);

        // Assert
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(1.00).Within(1e-9);
        await Assert.That(ledger.Day(Day2).CostUsd).IsEqualTo(0.60).Within(1e-9);
        await Assert.That((ledger.Day(Day1).Sessions, ledger.Day(Day2).Sessions)).IsEqualTo((1, 1));
        await Assert.That(ledger.LastDays(Day2, 7).CostUsd).IsEqualTo(1.60).Within(1e-9);
        await Assert.That(ledger.LastDays(Day2, 1).CostUsd).IsEqualTo(0.60).Within(1e-9);
    }

    [Test]
    public async Task A_resumed_session_carries_on_after_a_restart_without_counting_twice()
    {
        // Arrange
        string path = TempFile();
        try
        {
            var first = new AgentCostLedger();
            first.Record("s1", 1.00, null, null, Day1, T0, 0);
            first.Save(path, Day1, T0);

            // Act: erikterm restarts; the same session reports its running total again, then more
            var second = AgentCostLedger.Load(path);
            second.Record("s1", 1.00, null, null, Day1, T0 + 1000, 1);
            second.Record("s1", 1.50, null, null, Day1, T0 + 2000, 2);
            second.Save(path, Day1, T0 + 2000);
            var reloaded = AgentCostLedger.Load(path);

            // Assert
            await Assert.That(reloaded.Day(Day1).CostUsd).IsEqualTo(1.50).Within(1e-9);
            await Assert.That(reloaded.Day(Day1).Sessions).IsEqualTo(1);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task Two_processes_saving_to_one_file_add_up()
    {
        // Arrange
        string path = TempFile();
        try
        {
            var a = AgentCostLedger.Load(path);
            var b = AgentCostLedger.Load(path);
            a.Record("sa", 1.00, null, null, Day1, T0, 0);
            b.Record("sb", 2.00, null, null, Day1, T0, 0);

            // Act
            a.Save(path, Day1, T0);
            b.Save(path, Day1, T0);
            a.Record("sa", 1.25, null, null, Day1, T0 + 1000, 1);
            a.Save(path, Day1, T0 + 1000);

            // Assert
            var day = AgentCostLedger.Load(path).Day(Day1);
            await Assert.That(day.CostUsd).IsEqualTo(3.25).Within(1e-9);
            await Assert.That(day.Sessions).IsEqualTo(2);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task Pruning_drops_old_days_and_sessions_not_seen_for_a_while()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        var old = Day2.AddDays(-AgentCostLedger.KeepDays);
        ledger.Record("old", 5.00, null, null, old, T0 - AgentCostLedger.KeepDays * 86_400_000L - 1, 0);
        ledger.Record("new", 1.00, null, null, Day2, T0, 0);

        // Act
        ledger.Prune(Day2, T0);

        // Assert
        await Assert.That(ledger.Day(old).CostUsd).IsEqualTo(0.0);
        await Assert.That(ledger.Day(Day2).CostUsd).IsEqualTo(1.00).Within(1e-9);
        await Assert.That(ledger.SessionCount).IsEqualTo(1);
    }

    [Test]
    public async Task Pruning_keeps_at_most_the_newest_sessions()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        for (int i = 0; i < AgentCostLedger.MaxSessions + 10; i++) ledger.Record($"s{i}", 0.01, null, null, Day2, T0 + i, 0);

        // Act
        ledger.Prune(Day2, T0 + 10_000);

        // Assert
        await Assert.That(ledger.SessionCount).IsEqualTo(AgentCostLedger.MaxSessions);
    }

    [Test]
    public async Task A_malformed_file_is_an_empty_ledger()
    {
        // Arrange
        string path = TempFile();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "{ not json");

            // Act
            var ledger = AgentCostLedger.Load(path);
            ledger.Record("s1", 0.50, null, null, Day1, T0, 0);
            ledger.Save(path, Day1, T0);

            // Assert
            await Assert.That(AgentCostLedger.Load(path).Day(Day1).CostUsd).IsEqualTo(0.50).Within(1e-9);
        }
        finally { Remove(path); }
    }

    // ---- statusLine rate_limits -----------------------------------------------------------------

    [Test]
    public async Task The_status_line_rate_limits_and_durations_are_read()
    {
        // Arrange
        const string json = """
            {"session_id":"s1","cost":{"total_cost_usd":0.5,"total_duration_ms":45000,"total_api_duration_ms":2300},
             "rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1738425600},
                            "seven_day":{"used_percentage":41.2,"resets_at":1738857600},
                            "spend_limit":{"used_percentage":62.8,"resets_at":1740787200,"used_usd":314.12,"limit_usd":500,"period":"monthly"}}}
            """;

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That((u.DurationMs, u.ApiDurationMs)).IsEqualTo((45000L, 2300L));
        await Assert.That(u.Limits!.Select(l => (l.Kind, l.UsedPercent, l.ResetsAt)).ToList())
            .IsEquivalentTo([("five_hour", 23.5, 1738425600L), ("seven_day", 41.2, 1738857600L), ("spend_limit", 62.8, 1740787200L)]);
        var spend = u.Limits![2];
        await Assert.That((spend.UsedUsd, spend.LimitUsd, spend.Period)).IsEqualTo(((double?)314.12, (double?)500.0, "monthly"));
    }

    [Test]
    [Arguments("""{"session_id":"s1"}""")]
    [Arguments("""{"rate_limits":{}}""")]
    [Arguments("""{"rate_limits":{"five_hour":{"resets_at":1738425600}}}""")]
    public async Task Missing_rate_limits_are_null(string json)
    {
        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That(u.Limits).IsNull();
    }

    [Test]
    public async Task A_window_on_its_own_is_read()
    {
        // Act
        var u = AgentCli.ParseStatusline("""{"rate_limits":{"seven_day":{"used_percentage":90}}}""")!;

        // Assert
        await Assert.That(u.Limits!.Count).IsEqualTo(1);
        await Assert.That((u.Limits[0].Kind, u.Limits[0].UsedPercent, u.Limits[0].ResetsAt)).IsEqualTo(("seven_day", 90.0, 0L));
    }

    // ---- Warnings -------------------------------------------------------------------------------

    private const long Now = 1_800_000_000; // Unix seconds

    private static UsageLimit FiveHour(double percent, long resetsAt = Now + 3600) => new("five_hour", percent, resetsAt);

    [Test]
    public async Task Each_threshold_warns_once_per_window()
    {
        // Arrange
        var watch = new UsageLimitWatch();

        // Act
        var at50 = watch.Update([FiveHour(50)], Now);
        var at81 = watch.Update([FiveHour(81)], Now);
        var at85 = watch.Update([FiveHour(85, Now + 3605)], Now); // the same window, reported with a little jitter
        var at96 = watch.Update([FiveHour(96)], Now);
        var at99 = watch.Update([FiveHour(99)], Now);

        // Assert
        await Assert.That(at50).IsEmpty();
        await Assert.That(at81.Select(w => w.Threshold).ToList()).IsEquivalentTo([80]);
        await Assert.That(at85).IsEmpty();
        await Assert.That(at96.Select(w => w.Threshold).ToList()).IsEquivalentTo([95]);
        await Assert.That(at99).IsEmpty();
    }

    [Test]
    public async Task Jumping_past_both_thresholds_warns_once_at_the_higher()
    {
        // Arrange
        var watch = new UsageLimitWatch();

        // Act
        var first = watch.Update([FiveHour(97)], Now);
        var again = watch.Update([FiveHour(98)], Now);

        // Assert
        await Assert.That(first.Select(w => w.Threshold).ToList()).IsEquivalentTo([95]);
        await Assert.That(again).IsEmpty();
    }

    [Test]
    public async Task A_new_window_warns_again_and_an_expired_one_is_not_shown()
    {
        // Arrange
        var watch = new UsageLimitWatch();
        watch.Update([FiveHour(85)], Now);

        // Act
        var next = watch.Update([FiveHour(82, Now + 5 * 3600 + 3600)], Now + 5 * 3600);
        var later = watch.Current(Now + 20 * 3600);

        // Assert
        await Assert.That(next.Select(w => w.Threshold).ToList()).IsEquivalentTo([80]);
        await Assert.That(later).IsEmpty();
    }

    [Test]
    public async Task Windows_are_kept_per_kind_shortest_first()
    {
        // Arrange
        var watch = new UsageLimitWatch();

        // Act
        watch.Update([new UsageLimit("seven_day", 40, Now + 86400), FiveHour(10)], Now);
        watch.Update([FiveHour(12)], Now);
        var current = watch.Current(Now);

        // Assert
        await Assert.That(current.Select(l => (l.Kind, l.UsedPercent)).ToList()).IsEquivalentTo([("five_hour", 12.0), ("seven_day", 40.0)]);
        await Assert.That(current[0].Kind).IsEqualTo("five_hour");
    }

    [Test]
    public async Task The_book_records_cost_and_returns_the_warnings()
    {
        // Arrange
        var book = new AgentUsageBook(null) { Clock = () => new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero) };
        var report = new UsageInfo
        {
            SessionId = "s1", CostUsd = 0.75,
            Limits = [new LimitInfo { Kind = "five_hour", UsedPercent = 90, ResetsAt = book.Clock().ToUnixTimeSeconds() + 600 }],
        };

        // Act
        var warnings = book.Report(report, 0);

        // Assert
        await Assert.That(warnings.Select(w => (w.Limit.Label, w.Threshold)).ToList()).IsEquivalentTo([("5-hour", 80)]);
        await Assert.That(book.Ledger.Day(Day2).CostUsd).IsEqualTo(0.75).Within(1e-9);
    }

    // ---- Texts ----------------------------------------------------------------------------------

    [Test]
    [Arguments(2 * 3600 + 14 * 60, "resets in 2h 14m")]
    [Arguments(45 * 60, "resets in 45m")]
    [Arguments(3 * 86400, "resets Tue 10:00")]
    [Arguments(0, "resets now")]
    public async Task Reset_times_read_as_time_left_or_a_day(long inSeconds, string expected)
    {
        // Arrange: Saturday 2026-12-05 10:00 UTC
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var limit = new UsageLimit("five_hour", 50, now.ToUnixTimeSeconds() + inSeconds);

        // Act
        string text = limit.ResetText(now);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task Spend_limits_show_dollars_and_their_period()
    {
        // Arrange
        var limit = new UsageLimit("spend_limit", 62.8, 0, 314.12, 500, "monthly");

        // Act
        var (label, amount) = (limit.Label, limit.Amount());

        // Assert
        await Assert.That((label, amount)).IsEqualTo(("Monthly spend", "$314 of $500"));
    }

    [Test]
    public async Task Totals_name_sessions_only_for_a_single_day()
    {
        // Arrange
        var totals = new AgentCostTotals(2.5, 3_600_000, 42 * 60_000, 3);

        // Act
        string day = AgentUsageOverlay.TotalsText(totals, sessions: true);
        string week = AgentUsageOverlay.TotalsText(totals, sessions: false);

        // Assert
        await Assert.That(day).IsEqualTo("$2.50 · 3 sessions · 42m working");
        await Assert.That(week).IsEqualTo("$2.50 · 42m working");
    }
}
