using ErikTerm.App.Agents;
using ErikTerm.App.Cli;
using ErikTerm.App.Ipc;
using ErikTerm.App.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>Agent Usage: the per-day cost ledger, the statusLine's rate_limits, the limit warnings, and GitHub Copilot CLI's billing.</summary>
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
        ledger.Record("s1", new AgentCostReport(0.40, 60_000, 10_000), Day1, T0, 0);
        ledger.Record("s1", new AgentCostReport(0.40, 60_000, 10_000), Day1, T0 + 1000, 1); // the same totals again
        ledger.Record("s1", new AgentCostReport(1.00, 120_000, 25_000), Day1, T0 + 2000, 2);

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
        ledger.Record("a", new AgentCostReport(0.50, null, null), Day1, T0, 0);
        ledger.Record("b", new AgentCostReport(0.25, null, null), Day1, T0, 0);
        bool recorded = ledger.Record(null, new AgentCostReport(9.99, null, null), Day1, T0, 0);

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
        ledger.Record("s1", new AgentCostReport(2.00, null, null), Day1, T0, 0);

        // Act
        ledger.Record("s1", new AgentCostReport(0.10, null, null), Day1, T0 + 1000, 1);
        ledger.Record("s1", new AgentCostReport(0.30, null, null), Day1, T0 + 2000, 2);

        // Assert
        await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(2.30).Within(1e-9);
    }

    [Test]
    public async Task Spending_after_midnight_goes_to_the_new_day()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("s1", new AgentCostReport(1.00, null, null), Day1, T0, 0);

        // Act
        ledger.Record("s1", new AgentCostReport(1.60, null, null), Day2, T0 + 3_600_000, 1);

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
            first.Record("s1", new AgentCostReport(1.00, null, null), Day1, T0, 0);
            first.Save(path, Day1, T0);

            // Act: erikterm restarts; the same session reports its running total again, then more
            var second = AgentCostLedger.Load(path);
            second.Record("s1", new AgentCostReport(1.00, null, null), Day1, T0 + 1000, 1);
            second.Record("s1", new AgentCostReport(1.50, null, null), Day1, T0 + 2000, 2);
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
            a.Record("sa", new AgentCostReport(1.00, null, null), Day1, T0, 0);
            b.Record("sb", new AgentCostReport(2.00, null, null), Day1, T0, 0);

            // Act
            a.Save(path, Day1, T0);
            b.Save(path, Day1, T0);
            a.Record("sa", new AgentCostReport(1.25, null, null), Day1, T0 + 1000, 1);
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
        ledger.Record("old", new AgentCostReport(5.00, null, null), old, T0 - AgentCostLedger.KeepDays * 86_400_000L - 1, 0);
        ledger.Record("new", new AgentCostReport(1.00, null, null), Day2, T0, 0);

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
        for (int i = 0; i < AgentCostLedger.MaxSessions + 10; i++) ledger.Record($"s{i}", new AgentCostReport(0.01, null, null), Day2, T0 + i, 0);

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
            ledger.Record("s1", new AgentCostReport(0.50, null, null), Day1, T0, 0);
            ledger.Save(path, Day1, T0);

            // Assert
            await Assert.That(AgentCostLedger.Load(path).Day(Day1).CostUsd).IsEqualTo(0.50).Within(1e-9);
        }
        finally { Remove(path); }
    }

    // ---- Months and retention ------------------------------------------------------------------

    [Test]
    public async Task This_month_and_last_month_end_at_the_month_boundaries()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("a", new AgentCostReport(1.00, null, null), new DateOnly(2026, 10, 31), T0, 0);
        ledger.Record("b", new AgentCostReport(2.00, null, null), new DateOnly(2026, 11, 1), T0 + 1, 0);
        ledger.Record("c", new AgentCostReport(4.00, null, null, 3), new DateOnly(2026, 11, 30), T0 + 2, 0);
        ledger.Record("d", new AgentCostReport(8.00, null, null), new DateOnly(2026, 12, 1), T0 + 3, 0);
        ledger.Record("e", new AgentCostReport(16.00, null, null, 5), new DateOnly(2026, 12, 6), T0 + 4, 0);
        var today = new DateOnly(2026, 12, 6);

        // Act
        var month = ledger.MonthToDate(today);
        var last = ledger.LastMonth(today);
        var firstDay = ledger.MonthToDate(new DateOnly(2026, 12, 1));

        // Assert
        await Assert.That((month.CostUsd, month.PremiumRequests, month.Sessions)).IsEqualTo((24.0, 5.0, 2));
        await Assert.That((last.CostUsd, last.PremiumRequests)).IsEqualTo((6.0, 3.0));
        await Assert.That(firstDay.CostUsd).IsEqualTo(8.0);
    }

    [Test]
    public async Task Last_month_of_January_is_December_of_the_year_before()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("a", new AgentCostReport(1.50, null, null), new DateOnly(2026, 12, 31), T0, 0);
        ledger.Record("b", new AgentCostReport(2.50, null, null), new DateOnly(2027, 1, 1), T0 + 1, 0);

        // Act
        var last = ledger.LastMonth(new DateOnly(2027, 1, 15));
        var month = ledger.MonthToDate(new DateOnly(2027, 1, 15));

        // Assert
        await Assert.That(last.CostUsd).IsEqualTo(1.50).Within(1e-9);
        await Assert.That(month.CostUsd).IsEqualTo(2.50).Within(1e-9);
    }

    [Test]
    public async Task The_month_changes_at_local_midnight_not_at_UTC_midnight()
    {
        // Arrange: UTC+2, so both reports are on 30 November in UTC but on either side of local midnight
        var offset = TimeSpan.FromHours(2);
        var at = new DateTimeOffset(2026, 11, 30, 23, 30, 0, offset);
        var book = new AgentUsageBook(null) { Clock = () => at };
        book.Report(new UsageInfo { SessionId = "s1", CostUsd = 1.00 }, 1);
        at = new DateTimeOffset(2026, 12, 1, 0, 30, 0, offset);
        book.Report(new UsageInfo { SessionId = "s1", CostUsd = 3.00 }, 2);
        var today = DateOnly.FromDateTime(book.Clock().DateTime);

        // Act
        var month = book.Ledger.MonthToDate(today);
        var last = book.Ledger.LastMonth(today);

        // Assert
        await Assert.That(today).IsEqualTo(new DateOnly(2026, 12, 1));
        await Assert.That(month.CostUsd).IsEqualTo(2.00).Within(1e-9);
        await Assert.That(last.CostUsd).IsEqualTo(1.00).Within(1e-9);
    }

    [Test]
    public async Task Pruning_keeps_400_days_and_sessions_for_35()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        var kept = Day2.AddDays(-399);
        var dropped = Day2.AddDays(-400);
        ledger.Record("dropped", new AgentCostReport(5.00, null, null), dropped, T0 - 1, 0);
        ledger.Record("kept", new AgentCostReport(2.00, null, null), kept, T0 - 1, 0);
        ledger.Record("stale", new AgentCostReport(1.00, null, null), Day2.AddDays(-36), T0 - AgentCostLedger.SessionKeepDays * 86_400_000L - 1, 0);

        // Act
        ledger.Prune(Day2, T0);

        // Assert
        await Assert.That(ledger.Day(dropped).CostUsd).IsEqualTo(0.0);
        await Assert.That(ledger.Day(kept).CostUsd).IsEqualTo(2.00).Within(1e-9);
        await Assert.That(ledger.Day(Day2.AddDays(-36)).CostUsd).IsEqualTo(1.00).Within(1e-9);
        await Assert.That(ledger.SessionCount).IsEqualTo(2);
    }

    [Test]
    public async Task An_old_35_day_file_loads_and_keeps_its_days_from_now_on()
    {
        // Arrange: a file as the 35-day ledger wrote it
        string path = TempFile();
        try
        {
            var days = Enumerable.Range(0, 35).Select(i => Day2.AddDays(-i))
                .Select(d => $$"""{"day":"{{AgentCostLedger.DayKey(d)}}","cost_usd":1,"duration_ms":0,"api_duration_ms":0,"sessions":1}""");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, $$"""{"version":1,"days":[{{string.Join(",", days)}}],"sessions":[]}""");
            var later = Day2.AddDays(60);

            // Act
            var loaded = AgentCostLedger.Load(path);
            var before = loaded.LastDays(Day2, 35);
            loaded.Record("s1", new AgentCostReport(2.00, null, null), later, T0 + 60 * 86_400_000L, 1);
            loaded.Save(path, later, T0 + 60 * 86_400_000L);
            var after = AgentCostLedger.Load(path);

            // Assert
            await Assert.That((before.CostUsd, before.Sessions)).IsEqualTo((35.0, 35));
            await Assert.That(after.LastDays(Day2, 35).CostUsd).IsEqualTo(35.0);
            await Assert.That(after.Day(later).CostUsd).IsEqualTo(2.00).Within(1e-9);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task A_full_ledger_of_400_days_and_sessions_fits_in_the_file()
    {
        // Arrange
        string path = TempFile();
        try
        {
            var ledger = new AgentCostLedger();
            for (int i = 0; i < AgentCostLedger.KeepDays; i++)
                ledger.Record($"session-{Guid.NewGuid():N}", new AgentCostReport(1234.56, 3_600_000, 1_800_000, 99.5), Day2.AddDays(-i), T0 - i, 0);

            // Act
            ledger.Save(path, Day2, T0);
            var loaded = AgentCostLedger.Load(path);

            // Assert
            await Assert.That(loaded.Day(Day2.AddDays(1 - AgentCostLedger.KeepDays)).CostUsd).IsEqualTo(1234.56).Within(1e-9);
            await Assert.That(loaded.LastDays(Day2, AgentCostLedger.KeepDays).Sessions).IsEqualTo(AgentCostLedger.KeepDays);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task The_panel_shows_this_month_and_last_month_only_when_there_was_any()
    {
        // Arrange
        var some = new AgentCostTotals(9.5, 0, 0, 2);
        var quiet = View(month: some, lastMonth: default);
        var busy = View(month: some, lastMonth: new AgentCostTotals(1234, 0, 0, 9, 7));

        // Act
        var quietLines = AgentUsageOverlay.CostLines(quiet);
        var busyLines = AgentUsageOverlay.CostLines(busy);

        // Assert
        await Assert.That(quietLines.Select(l => l.Label)).IsEquivalentTo(["Today", "Last 7 days", "This month"]);
        await Assert.That(quietLines[2]).IsEqualTo(new AgentCostLine("This month", "$9.50"));
        await Assert.That(busyLines.Select(l => l.Label)).IsEquivalentTo(["Today", "Last 7 days", "This month", "Last month"]);
        await Assert.That(busyLines[3]).IsEqualTo(new AgentCostLine("Last month", "$1,234 · 7 premium requests", Dim: true));
    }

    [Test]
    public async Task The_premium_request_line_counts_this_month_too()
    {
        // Arrange: none in the last 7 days, but earlier this month
        var none = new AgentCostTotals(0, 0, 0, 0);
        var view = View(month: new AgentCostTotals(0, 0, 0, 0, 21), lastMonth: default);

        // Act
        var lines = AgentUsageOverlay.CostLines(view);
        string? text = AgentUsageOverlay.PremiumRequestsText(none, none, new AgentCostTotals(0, 0, 0, 0, 21));

        // Assert
        await Assert.That(text).IsEqualTo("0 today · 0 in the last 7 days · 21 this month");
        await Assert.That(lines[^1]).IsEqualTo(new AgentCostLine("Premium requests", "0 today · 0 in the last 7 days · 21 this month"));
    }

    private static AgentUsageView View(AgentCostTotals month, AgentCostTotals lastMonth) =>
        new([], default, default, new double[7], Day2, [], new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), month, lastMonth);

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

    // ---- GitHub Copilot CLI ---------------------------------------------------------------------

    /// <summary>A Copilot CLI status line payload, after the community schema; <paramref name="aiUsed"/> is the ai_used member, or "" for none.</summary>
    private static string CopilotPayload(string aiUsed, string usedPercentage = "\"used_percentage\": 38,") => $$"""
        {
          "cwd": "/home/u/src/erikterm",
          "session_id": "c0ffee00-1111-2222-3333-444455556666",
          "session_name": null,
          "transcript_path": "/home/u/.copilot/session-state/c0ffee00/events.jsonl",
          "username": "someone",
          "model": { "id": "gpt-5.4", "display_name": "GPT-5.4", "auto_tier": null, "reasoning_effort": "medium" },
          "workspace": { "current_dir": "/home/u/src/erikterm" },
          "version": "1.0.40",
          "allow_all_enabled": false,
          "cost": { "total_api_duration_ms": 30000, "total_duration_ms": 61000, "total_lines_added": 12, "total_lines_removed": 3,
                    "total_premium_requests": 12 },
          {{aiUsed}}
          "context_window": { "context_window_size": 200000, "total_input_tokens": 912000, "total_output_tokens": 8100,
                              "total_tokens": 920100, {{usedPercentage}} "remaining_percentage": 62,
                              "current_context_tokens": 76000, "current_context_used_percentage": 38, "last_call_input_tokens": 76000 }
        }
        """;

    [Test]
    public async Task A_Copilot_payload_with_ai_credits_estimates_the_cost()
    {
        // Arrange: 42 credits, at one cent each
        string json = CopilotPayload("\"ai_used\": { \"formatted\": \"42 AI credits\", \"total_nano_aiu\": 42000000000 },");

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That((u.Model, u.SessionId, u.Cwd)).IsEqualTo(("GPT-5.4", "c0ffee00-1111-2222-3333-444455556666", "/home/u/src/erikterm"));
        await Assert.That((u.PremiumRequests, u.AiCredits, u.CostEstimated)).IsEqualTo(((double?)12, (double?)42, (bool?)true));
        await Assert.That(u.CostUsd!.Value).IsEqualTo(0.42).Within(1e-9);
        await Assert.That((u.ContextPercent, u.ContextTokens, u.ContextSize)).IsEqualTo(((double?)38, (long?)76000, (long?)200000));
        await Assert.That((u.DurationMs, u.ApiDurationMs)).IsEqualTo(((long?)61000, (long?)30000));
        await Assert.That(u.Limits).IsNull();
        await Assert.That(AgentCli.FormatLine(u)).IsEqualTo("GPT-5.4 · ~$0.42 · 38% ctx");
    }

    [Test]
    [Arguments("")]
    [Arguments("\"ai_used\": null,")]
    [Arguments("\"ai_used\": { \"formatted\": null, \"total_nano_aiu\": null },")]
    [Arguments("\"ai_used\": { \"formatted\": null, \"total_nano_aiu\": 0 },")]
    public async Task A_Copilot_payload_without_ai_credits_shows_its_premium_requests(string aiUsed)
    {
        // Arrange
        string json = CopilotPayload(aiUsed);

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That((u.CostUsd, u.CostEstimated)).IsEqualTo(((double?)null, (bool?)null));
        await Assert.That(u.PremiumRequests).IsEqualTo(12.0);
        await Assert.That(AgentCli.FormatLine(u)).IsEqualTo("GPT-5.4 · 12 req · 38% ctx");
    }

    [Test]
    public async Task Zero_credits_without_premium_requests_are_an_estimated_zero()
    {
        // Arrange: the start of a session on usage-based billing
        const string json = """{"model":{"id":"gpt-5.4"},"cost":{"total_premium_requests":0},"ai_used":{"total_nano_aiu":0}}""";

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That((u.CostUsd, u.CostEstimated, u.AiCredits)).IsEqualTo(((double?)0, (bool?)true, (double?)0));
        await Assert.That(AgentCli.FormatLine(u)).IsEqualTo("gpt-5.4 · ~$0.00");
    }

    [Test]
    public async Task Copilot_context_comes_from_the_current_tokens_not_the_session_total()
    {
        // Arrange: no used_percentage, nor the current one; total_input_tokens (912000) is cumulative
        string json = CopilotPayload("", usedPercentage: "").Replace("\"current_context_used_percentage\": 38,", "");

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That(u.ContextTokens).IsEqualTo(76000L);
        await Assert.That(u.ContextPercent).IsEqualTo(38.0);
    }

    [Test]
    public async Task Copilot_without_used_percentage_takes_the_current_one()
    {
        // Arrange
        string json = CopilotPayload("", usedPercentage: "").Replace("\"current_context_used_percentage\": 38", "\"current_context_used_percentage\": 41.5");

        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That(u.ContextPercent).IsEqualTo(41.5);
    }

    [Test]
    [Arguments("""{"cost":{"total_premium_requests":-3},"ai_used":{"total_nano_aiu":-5}}""")]
    [Arguments("""{"cost":{"total_premium_requests":"12"},"ai_used":{"total_nano_aiu":"42"}}""")]
    public async Task Nonsense_Copilot_numbers_are_ignored(string json)
    {
        // Act
        var u = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That((u.PremiumRequests, u.AiCredits, u.CostUsd)).IsEqualTo(((double?)null, (double?)null, (double?)null));
    }

    [Test]
    public async Task A_Claude_Code_payload_has_no_Copilot_fields()
    {
        // Arrange
        const string json = """
            {"session_id":"s1","model":{"display_name":"Opus 5.5"},"cost":{"total_cost_usd":0.4213},
             "context_window":{"total_input_tokens":76000,"context_window_size":200000,"used_percentage":38}}
            """;

        // Act
        var u = AgentCli.ParseStatusline(json)!;
        string wire = IpcJson.Encode(new IpcRequest { Command = "report-usage", Usage = u });

        // Assert
        await Assert.That((u.PremiumRequests, u.AiCredits, u.CostEstimated)).IsEqualTo(((double?)null, (double?)null, (bool?)null));
        await Assert.That(u.ContextTokens).IsEqualTo(76000L);
        await Assert.That(AgentCli.FormatLine(u)).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx");
        await Assert.That(wire).DoesNotContain("premium_requests");
        await Assert.That(wire).DoesNotContain("ai_credits");
        await Assert.That(wire).DoesNotContain("cost_estimated");
    }

    [Test]
    public async Task Copilot_usage_goes_over_the_wire_and_old_reports_still_decode()
    {
        // Arrange
        var req = new IpcRequest
        {
            Command = "report-usage", PaneId = 2,
            Usage = new UsageInfo { Model = "GPT-5.4", CostUsd = 0.42, PremiumRequests = 12, AiCredits = 42, CostEstimated = true },
        };
        const string old = """{"command":"report-usage","pane_id":2,"usage":{"model":"Opus 5.5","cost_usd":0.42}}""";
        const string newer = """{"command":"report-usage","usage":{"model":"x","cost_usd":1,"some_later_field":{"a":[1,2]},"premium_requests":3}}""";

        // Act
        string line = IpcJson.Encode(req);
        var back = IpcJson.DecodeRequest(line)!.Usage!;
        var fromOld = IpcJson.DecodeRequest(old)!.Usage!;
        var fromNewer = IpcJson.DecodeRequest(newer)!.Usage!;

        // Assert
        await Assert.That(line).Contains("\"premium_requests\":12,\"ai_credits\":42,\"cost_estimated\":true");
        await Assert.That((back.PremiumRequests, back.AiCredits, back.CostEstimated)).IsEqualTo(((double?)12, (double?)42, (bool?)true));
        await Assert.That((fromOld.CostUsd, fromOld.PremiumRequests, fromOld.CostEstimated)).IsEqualTo(((double?)0.42, (double?)null, (bool?)null));
        await Assert.That((fromNewer.CostUsd, fromNewer.PremiumRequests)).IsEqualTo(((double?)1, (double?)3)); // unknown fields are skipped
    }

    [Test]
    [Arguments(0.42, true, 12.0, "~$0.42")]
    [Arguments(0.42, false, null, "$0.42")]
    [Arguments(null, false, 12.0, "12 req")]
    [Arguments(null, false, 0.33, "0.33 req")]
    [Arguments(null, false, null, null)]
    public async Task The_amount_is_the_cost_else_the_premium_requests(double? usd, bool estimated, double? requests, string? expected)
    {
        // Act
        string? amount = AgentUsage.Amount(usd, estimated, requests);

        // Assert
        await Assert.That(amount).IsEqualTo(expected);
    }

    [Test]
    [Arguments(42.0, "42 credits")]
    [Arguments(1.0, "1 credit")]
    [Arguments(0.5, "0.5 credits")]
    [Arguments(null, null)]
    [Arguments(-1.0, null)]
    public async Task Credits_read_as_a_count(double? credits, string? expected)
    {
        // Act
        string? text = AgentUsage.Credits(credits);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task Premium_requests_add_only_what_is_new_and_count_as_a_session()
    {
        // Arrange
        var ledger = new AgentCostLedger();

        // Act
        ledger.Record("c1", new AgentCostReport(null, 1000, 500, 3), Day1, T0, 0);
        bool again = ledger.Record("c1", new AgentCostReport(null, 1000, 500, 3), Day1, T0 + 1000, 1);
        ledger.Record("c1", new AgentCostReport(null, 2000, 900, 7.5), Day1, T0 + 2000, 2);
        ledger.Record("c2", new AgentCostReport(null, null, null, 2), Day1, T0 + 3000, 3);

        // Assert
        var day = ledger.Day(Day1);
        await Assert.That(again).IsFalse();
        await Assert.That((day.PremiumRequests, day.CostUsd, day.Sessions)).IsEqualTo((9.5, 0.0, 2));
        await Assert.That((day.DurationMs, day.ApiDurationMs)).IsEqualTo((2000L, 900L));
    }

    [Test]
    public async Task Premium_requests_that_went_down_start_again_from_there()
    {
        // Arrange: a reset (/clear) sets the running count back
        var ledger = new AgentCostLedger();
        ledger.Record("c1", new AgentCostReport(null, null, null, 10), Day1, T0, 0);

        // Act
        ledger.Record("c1", new AgentCostReport(null, null, null, 1), Day1, T0 + 1000, 1);
        ledger.Record("c1", new AgentCostReport(null, null, null, 4), Day2, T0 + 2000, 2);

        // Assert
        await Assert.That(ledger.Day(Day1).PremiumRequests).IsEqualTo(11.0);
        await Assert.That(ledger.Day(Day2).PremiumRequests).IsEqualTo(3.0);
        await Assert.That(ledger.LastDays(Day2, 7).PremiumRequests).IsEqualTo(14.0);
    }

    [Test]
    public async Task A_report_without_premium_requests_keeps_the_count()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        ledger.Record("c1", new AgentCostReport(null, null, null, 5), Day1, T0, 0);

        // Act: a report that leaves the field out, then the count goes on
        ledger.Record("c1", new AgentCostReport(null, 1000, null), Day1, T0 + 1000, 1);
        ledger.Record("c1", new AgentCostReport(null, null, null, 6), Day1, T0 + 2000, 2);

        // Assert
        await Assert.That(ledger.Day(Day1).PremiumRequests).IsEqualTo(6.0);
    }

    [Test]
    public async Task A_resumed_Copilot_session_is_not_counted_twice_after_a_restart()
    {
        // Arrange
        string path = TempFile();
        try
        {
            var first = new AgentCostLedger();
            first.Record("c1", new AgentCostReport(0.20, null, null, 4), Day1, T0, 0);
            first.Save(path, Day1, T0);

            // Act
            var second = AgentCostLedger.Load(path);
            second.Record("c1", new AgentCostReport(0.20, null, null, 4), Day1, T0 + 1000, 1);
            second.Record("c1", new AgentCostReport(0.30, null, null, 6), Day1, T0 + 2000, 2);
            second.Save(path, Day1, T0 + 2000);
            var day = AgentCostLedger.Load(path).Day(Day1);

            // Assert
            await Assert.That((day.PremiumRequests, day.Sessions)).IsEqualTo((6.0, 1));
            await Assert.That(day.CostUsd).IsEqualTo(0.30).Within(1e-9);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task A_file_from_before_premium_requests_loads_and_is_added_to()
    {
        // Arrange: the format as it was, without premium_requests
        string path = TempFile();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, $$"""
                {"version":1,"days":[{"day":"2026-12-04","cost_usd":1.5,"duration_ms":60000,"api_duration_ms":20000,"sessions":1}],
                 "sessions":[{"id":"s1","cost_usd":1.5,"duration_ms":60000,"api_duration_ms":20000,"day":"2026-12-04","seen":{{T0}}}]}
                """);

            // Act
            var ledger = AgentCostLedger.Load(path);
            var before = ledger.Day(Day1);
            ledger.Record("s1", new AgentCostReport(1.5, 60000, 20000), Day1, T0 + 1000, 1); // the Claude session again: nothing new
            ledger.Record("c1", new AgentCostReport(null, null, null, 2), Day1, T0 + 2000, 2);
            ledger.Save(path, Day1, T0 + 2000);
            var after = AgentCostLedger.Load(path).Day(Day1);

            // Assert
            await Assert.That((before.CostUsd, before.PremiumRequests, before.Sessions)).IsEqualTo((1.5, 0.0, 1));
            await Assert.That((after.CostUsd, after.PremiumRequests, after.Sessions)).IsEqualTo((1.5, 2.0, 2));
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task Premium_requests_are_left_out_of_the_file_while_there_are_none()
    {
        // Arrange
        string path = TempFile();
        try
        {
            var ledger = new AgentCostLedger();
            ledger.Record("s1", new AgentCostReport(0.5, null, null), Day1, T0, 0);

            // Act
            ledger.Save(path, Day1, T0);
            string claudeOnly = await File.ReadAllTextAsync(path);
            ledger.Record("c1", new AgentCostReport(null, null, null, 3), Day1, T0 + 1000, 1);
            ledger.Save(path, Day1, T0 + 1000);
            string withCopilot = await File.ReadAllTextAsync(path);

            // Assert
            await Assert.That(claudeOnly).DoesNotContain("premium_requests");
            await Assert.That(withCopilot).Contains("\"premium_requests\":3");
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task A_bad_premium_request_count_in_the_file_reads_as_zero()
    {
        // Arrange
        string path = TempFile();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, $$"""
                {"days":[{"day":"2026-12-04","cost_usd":1,"premium_requests":-4}],
                 "sessions":[{"id":"c1","cost_usd":0,"premium_requests":-9,"seen":{{T0}}}]}
                """);

            // Act
            var ledger = AgentCostLedger.Load(path);
            ledger.Record("c1", new AgentCostReport(null, null, null, 2), Day1, T0 + 1000, 1);

            // Assert
            await Assert.That(ledger.Day(Day1).CostUsd).IsEqualTo(1.0);
            await Assert.That(ledger.Day(Day1).PremiumRequests).IsEqualTo(2.0);
        }
        finally { Remove(path); }
    }

    [Test]
    public async Task The_book_records_Copilot_requests_and_estimated_cost()
    {
        // Arrange
        var book = new AgentUsageBook(null) { Clock = () => new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero) };
        var u = AgentCli.ParseStatusline(CopilotPayload("\"ai_used\": { \"total_nano_aiu\": 42000000000 },"))!;

        // Act
        var warnings = book.Report(u, 0);

        // Assert
        var day = book.Ledger.Day(Day2);
        await Assert.That(warnings).IsEmpty();
        await Assert.That(day.CostUsd).IsEqualTo(0.42).Within(1e-9);
        await Assert.That(day.PremiumRequests).IsEqualTo(12.0);
    }

    [Test]
    public async Task The_panel_shows_premium_requests_only_when_there_were_any()
    {
        // Arrange
        var none = new AgentCostTotals(1.0, 0, 0, 1);
        var today = new AgentCostTotals(0, 0, 0, 1, 14);
        var week = new AgentCostTotals(0, 0, 0, 0, 63);

        // Act
        string? without = AgentUsageOverlay.PremiumRequestsText(none, none);
        string? with = AgentUsageOverlay.PremiumRequestsText(today, week);
        string? earlierInTheWeek = AgentUsageOverlay.PremiumRequestsText(none, week);

        // Assert
        await Assert.That(without).IsNull();
        await Assert.That(with).IsEqualTo("14 today · 63 in the last 7 days");
        await Assert.That(earlierInTheWeek).IsEqualTo("0 today · 63 in the last 7 days");
    }

    [Test]
    public async Task A_running_Copilot_agent_shows_its_credits_or_requests()
    {
        // Arrange
        var credits = new AgentUsage("GPT-5.4", 0.42, 38, null, null, "c1", PremiumRequests: 12, AiCredits: 42, CostEstimated: true);
        var requests = new AgentUsage("GPT-5.4", null, 38, null, null, "c2", PremiumRequests: 12);
        var claude = new AgentUsage("Opus 5.5", 0.42, 38, null, null, "s1");

        // Act
        var texts = new[] { credits, requests, claude }.Select(u => (AgentUsageOverlay.ModelText(u), u.Amount())).ToList();

        // Assert
        await Assert.That(texts).IsEquivalentTo([("GPT-5.4 · 42 credits", (string?)"~$0.42"), ("GPT-5.4", "12 req"), ("Opus 5.5", "$0.42")]);
        await Assert.That(AgentUsageOverlay.ModelText(null)).IsEqualTo("");
        await Assert.That(AgentUsageOverlay.ModelText(credits with { Model = null })).IsEqualTo("42 credits");
    }

    [Test]
    public async Task The_agents_table_shows_Copilot_requests_as_the_cost()
    {
        // Arrange
        var agents = new List<AgentInfo>
        {
            new() { PaneId = 1, Name = "Copilot", State = "working", Usage = new UsageInfo { PremiumRequests = 12, ContextPercent = 38 } },
            new() { PaneId = 2, Name = "Copilot", State = "idle", Usage = new UsageInfo { CostUsd = 0.42, CostEstimated = true } },
        };

        // Act
        string table = AgentCli.FormatAgents(agents);

        // Assert
        await Assert.That(table).Contains("12 req");
        await Assert.That(table).Contains("~$0.42");
        await Assert.That(table).Contains("total $0.42");
    }
}
