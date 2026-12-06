using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>[[automation]] schedules: the forms they take, what is refused, and the next run across days, months and daylight saving time.</summary>
public class AutomationScheduleTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    // Built here, not looked up: Windows runners don't always know IANA ids, and a lookup in a static field would fail
    // the whole class. These rules are today's (EU since 1996, US since 2007).

    /// <summary>Amsterdam: UTC+1, summer time UTC+2 from the last Sunday of March 02:00 to the last Sunday of October 03:00.</summary>
    private static TimeZoneInfo Amsterdam => Zone("Test/Amsterdam", 1,
        TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
        TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));

    /// <summary>New York: UTC-5, summer time UTC-4 from the second Sunday of March to the first Sunday of November, both 02:00.</summary>
    private static TimeZoneInfo NewYork => Zone("Test/New_York", -5,
        TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday),
        TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday));

    private static TimeZoneInfo Zone(string id, int offsetHours, TimeZoneInfo.TransitionTime start, TimeZoneInfo.TransitionTime end)
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromHours(offsetHours), id, id + " standard", id + " summer", [rule]);
    }

    private static AutomationSchedule Parse(string text)
    {
        if (!AutomationSchedule.TryParse(text, out var schedule, out string error)) throw new InvalidOperationException(error);
        return schedule!;
    }

    /// <summary>The next run after <paramref name="after"/> (UTC, "yyyy-MM-dd HH:mm"), as UTC text.</summary>
    private static string NextUtc(string schedule, string after, TimeZoneInfo? zone = null)
    {
        var from = DateTimeOffset.Parse(after + "Z", System.Globalization.CultureInfo.InvariantCulture);
        var next = Parse(schedule).Next(from, zone ?? Utc);
        return next is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "never";
    }

    // ---- Forms ---------------------------------------------------------------------------------------

    [Test]
    [Arguments("daily 09:30", "2026-12-07 08:00", "2026-12-07 09:30")]
    [Arguments("daily 09:30", "2026-12-07 09:30", "2026-12-08 09:30")]
    [Arguments("daily 9:05", "2026-12-07 10:00", "2026-12-08 09:05")]
    [Arguments("daily 00:00", "2026-12-31 23:59", "2027-01-01 00:00")]
    [Arguments("Daily 23:59", "2026-12-07 23:59", "2026-12-08 23:59")]
    [Arguments("daily 09:00,17:30", "2026-12-07 10:00", "2026-12-07 17:30")]
    public async Task DailyRunsAtItsTimes(string schedule, string after, string expected)
    {
        // Act
        string next = NextUtc(schedule, after);

        // Assert
        await Assert.That(next).IsEqualTo(expected);
    }

    [Test]
    [Arguments("2026-12-04 10:00", "2026-12-07 07:30")] // Friday after the run: Monday
    [Arguments("2026-12-05 06:00", "2026-12-07 07:30")] // Saturday: Monday
    [Arguments("2026-12-07 07:29", "2026-12-07 07:30")] // Monday just before
    [Arguments("2026-12-10 08:00", "2026-12-11 07:30")] // Thursday after: Friday
    public async Task WeekdaysSkipTheWeekend(string after, string expected)
    {
        // Act
        string next = NextUtc("weekdays 07:30", after);

        // Assert
        await Assert.That(next).IsEqualTo(expected);
    }

    [Test]
    public async Task WeekendsRunOnSaturdayAndSunday()
    {
        // Act
        string saturday = NextUtc("weekends 10:00", "2026-12-07 00:00");
        string sunday = NextUtc("weekends 10:00", "2026-12-12 10:00");

        // Assert
        await Assert.That(saturday).IsEqualTo("2026-12-12 10:00");
        await Assert.That(sunday).IsEqualTo("2026-12-13 10:00");
    }

    [Test]
    [Arguments("mon,wed 18:00", "2026-12-07 18:00", "2026-12-09 18:00")]
    [Arguments("mon,wed 18:00", "2026-12-09 19:00", "2026-12-14 18:00")]
    [Arguments("monday,friday 08:00", "2026-12-08 00:00", "2026-12-11 08:00")]
    [Arguments("mon-fri 08:00", "2026-12-12 00:00", "2026-12-14 08:00")]
    [Arguments("fri-mon 08:00", "2026-12-08 00:00", "2026-12-11 08:00")] // a range round the week end
    [Arguments("fri-mon 08:00", "2026-12-14 09:00", "2026-12-18 08:00")]
    [Arguments("sun 12:00", "2026-12-07 00:00", "2026-12-13 12:00")]
    public async Task NamedDaysRunOnThoseDays(string schedule, string after, string expected)
    {
        // Act
        string next = NextUtc(schedule, after);

        // Assert
        await Assert.That(next).IsEqualTo(expected);
    }

    [Test]
    [Arguments("every 2h", "2026-12-07 09:15", "2026-12-07 10:00")]
    [Arguments("every 2h", "2026-12-07 22:00", "2026-12-08 00:00")]
    [Arguments("every 30m", "2026-12-07 09:15", "2026-12-07 09:30")]
    [Arguments("every 5m", "2026-12-07 09:59", "2026-12-07 10:00")]
    [Arguments("every 7h", "2026-12-07 21:30", "2026-12-08 00:00")] // starts over at midnight
    [Arguments("every 24h", "2026-12-07 00:00", "2026-12-08 00:00")]
    [Arguments("every 90m", "2026-12-07 01:00", "2026-12-07 01:30")]
    public async Task IntervalsCountFromMidnight(string schedule, string after, string expected)
    {
        // Act
        string next = NextUtc(schedule, after);

        // Assert
        await Assert.That(next).IsEqualTo(expected);
    }

    [Test]
    [Arguments("30 9 * * 1-5", "2026-12-05 00:00", "2026-12-07 09:30")]
    [Arguments("*/15 * * * *", "2026-12-07 09:01", "2026-12-07 09:15")]
    [Arguments("0 0 1 * *", "2026-12-07 00:00", "2027-01-01 00:00")]
    [Arguments("0 12 * jan,jul *", "2026-12-07 00:00", "2027-01-01 12:00")]
    [Arguments("0 8 * * sun", "2026-12-07 00:00", "2026-12-13 08:00")]
    [Arguments("0 8 * * 7", "2026-12-07 00:00", "2026-12-13 08:00")] // 7 is Sunday too
    [Arguments("0 0 29 2 *", "2026-12-07 00:00", "2028-02-29 00:00")]
    [Arguments("0 9 13 * 5", "2026-12-07 00:00", "2026-12-11 09:00")] // day 13 OR a Friday: Friday 11th comes first
    [Arguments("0 9 1-7/2 * *", "2026-12-02 00:00", "2026-12-03 09:00")]
    [Arguments("5/20 10 * * *", "2026-12-07 10:06", "2026-12-07 10:25")]
    [Arguments("0 0 31 2 *", "2026-12-07 00:00", "never")]
    [Arguments("@hourly", "2026-12-07 09:01", "2026-12-07 10:00")]
    [Arguments("@daily", "2026-12-07 09:01", "2026-12-08 00:00")]
    [Arguments("@weekly", "2026-12-07 09:01", "2026-12-13 00:00")]
    [Arguments("@monthly", "2026-12-07 09:01", "2027-01-01 00:00")]
    [Arguments("@yearly", "2026-12-07 09:01", "2027-01-01 00:00")]
    public async Task CronLinesRunAsCronWould(string schedule, string after, string expected)
    {
        // Act
        string next = NextUtc(schedule, after);

        // Assert
        await Assert.That(next).IsEqualTo(expected);
    }

    [Test]
    public async Task ARunWithinTheCurrentMinuteHasPassed()
    {
        // Arrange
        var schedule = Parse("daily 09:30");
        var after = new DateTimeOffset(2026, 12, 7, 9, 30, 20, TimeSpan.Zero);

        // Act
        var next = schedule.Next(after, Utc);

        // Assert
        await Assert.That(next).IsEqualTo(new DateTimeOffset(2026, 12, 8, 9, 30, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task TheNextRunIsInTheZonesWallClock()
    {
        // Act: 09:30 in New York (UTC-5 in December) is 14:30 UTC.
        string next = NextUtc("daily 09:30", "2026-12-07 12:00", NewYork);

        // Assert
        await Assert.That(next).IsEqualTo("2026-12-07 14:30");
    }

    [Test]
    public async Task TheTextIsKeptAsWritten()
    {
        // Act
        var schedule = Parse("  weekdays 07:30 ");

        // Assert
        await Assert.That(schedule.Text).IsEqualTo("weekdays 07:30");
        await Assert.That(schedule.ToString()).IsEqualTo("weekdays 07:30");
    }

    // ---- Refused ------------------------------------------------------------------------------------

    [Test]
    [Arguments(null, "is empty")]
    [Arguments("", "is empty")]
    [Arguments("daily", "isn't a schedule")]
    [Arguments("daily 25:00", "isn't a time")]
    [Arguments("daily 9:60", "isn't a time")]
    [Arguments("daily 0930", "isn't a time")]
    [Arguments("daily 123:00", "isn't a time")]
    [Arguments("someday 09:00", "isn't a day")]
    [Arguments("mon-xyz 09:00", "isn't a day")]
    [Arguments("every 2d", "isn't an interval")]
    [Arguments("every h", "isn't an interval")]
    [Arguments("every 0h", "isn't an interval")]
    [Arguments("every 2m", "at most every 5 minutes")]
    [Arguments("every 25h", "at most 24h")]
    [Arguments("@sometimes", "isn't known")]
    [Arguments("60 * * * *", "minute")]
    [Arguments("* 24 * * *", "hour")]
    [Arguments("* * 0 * *", "day of the month")]
    [Arguments("* * * 13 *", "month")]
    [Arguments("* * * * 8", "day of the week")]
    [Arguments("*/0 * * * *", "bad step")]
    [Arguments("5-1 * * * *", "runs backwards")]
    [Arguments(",5 * * * *", "out of range")]
    [Arguments("1-60 * * * *", "out of range")]
    [Arguments("* * * xyz-dec *", "out of range")]
    [Arguments("1 2 3 4", "isn't a schedule")]
    [Arguments("a b c d e f", "isn't a schedule")]
    public async Task BadSchedulesAreRefusedWithAReason(string? text, string reason)
    {
        // Act
        bool ok = AutomationSchedule.TryParse(text, out var schedule, out string error);

        // Assert
        await Assert.That(ok).IsFalse();
        await Assert.That(schedule).IsNull();
        await Assert.That(error).Contains(reason);
        await Assert.That(error).Contains("expected \"daily 09:30\"");
    }

    // ---- Daylight saving time -----------------------------------------------------------------------

    [Test]
    public async Task ATimeTheClocksSkipRunsThatMuchLater()
    {
        // Arrange: Amsterdam goes from 02:00 to 03:00 on 29 March 2026.
        var schedule = Parse("daily 02:30");
        var after = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.FromHours(1));

        // Act
        var next = schedule.Next(after, Amsterdam)!.Value;

        // Assert: 01:30 UTC, which is 03:30 summer time.
        await Assert.That(next.UtcDateTime).IsEqualTo(new DateTime(2026, 3, 29, 1, 30, 0, DateTimeKind.Utc));
        await Assert.That(TimeZoneInfo.ConvertTime(next, Amsterdam).Hour).IsEqualTo(3);
    }

    [Test]
    public async Task TheDayAfterTheClocksGoForwardRunsOnTime()
    {
        // Arrange
        var schedule = Parse("daily 02:30");
        var after = new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero);

        // Act
        var next = schedule.Next(after, Amsterdam)!.Value;

        // Assert: 02:30 summer time is 00:30 UTC.
        await Assert.That(next.UtcDateTime).IsEqualTo(new DateTime(2026, 3, 30, 0, 30, 0, DateTimeKind.Utc));
    }

    [Test]
    public async Task ATimeThatHappensTwiceRunsOnce()
    {
        // Arrange: Amsterdam goes from 03:00 back to 02:00 on 25 October 2026.
        var schedule = Parse("daily 02:30");
        var after = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

        // Act
        var first = schedule.Next(after, Amsterdam)!.Value;
        var second = schedule.Next(first, Amsterdam)!.Value;

        // Assert: the first 02:30 (summer time, 00:30 UTC), then the next day's.
        await Assert.That(first.UtcDateTime).IsEqualTo(new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc));
        await Assert.That(second.UtcDateTime).IsEqualTo(new DateTime(2026, 10, 26, 1, 30, 0, DateTimeKind.Utc));
    }

    [Test]
    public async Task AnIntervalThroughTheRepeatedHourRunsEachWallTimeOnce()
    {
        // Arrange
        var schedule = Parse("every 30m");
        var at = new DateTimeOffset(2026, 10, 24, 23, 45, 0, TimeSpan.Zero); // 01:45 summer time
        var runs = new List<string>();

        // Act
        for (int i = 0; i < 5; i++)
        {
            at = schedule.Next(at, Amsterdam)!.Value;
            runs.Add(TimeZoneInfo.ConvertTime(at, Amsterdam).ToString("HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture));
        }

        // Assert: strictly later each time, and 02:00 and 02:30 only once.
        await Assert.That(runs).IsEquivalentTo(["02:00 +02:00", "02:30 +02:00", "03:00 +01:00", "03:30 +01:00", "04:00 +01:00"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnIntervalOverTheSkippedHourKeepsMovingForward()
    {
        // Arrange
        var schedule = Parse("every 30m");
        var at = new DateTimeOffset(2026, 3, 29, 0, 45, 0, TimeSpan.Zero); // 01:45 winter time
        var runs = new List<DateTimeOffset>();

        // Act
        for (int i = 0; i < 4; i++)
        {
            at = schedule.Next(at, Amsterdam)!.Value;
            runs.Add(at);
        }

        // Assert: 02:00 and 02:30 don't exist and move on by an hour, onto 03:00 and 03:30, which run once each.
        await Assert.That(runs.Select(r => TimeZoneInfo.ConvertTime(r, Amsterdam).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)))
            .IsEquivalentTo(["03:00", "03:30", "04:00", "04:30"], CollectionOrdering.Matching);
        await Assert.That(runs.Zip(runs.Skip(1)).All(p => p.Second > p.First)).IsTrue();
    }

    [Test]
    public async Task NewYorksSpringForwardMovesASkippedRunOn()
    {
        // Arrange: 8 March 2026, 02:00 becomes 03:00.
        var schedule = Parse("30 2 * * *");
        var after = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(-5));

        // Act
        var next = schedule.Next(after, NewYork)!.Value;

        // Assert
        await Assert.That(next.UtcDateTime).IsEqualTo(new DateTime(2026, 3, 8, 7, 30, 0, DateTimeKind.Utc));
    }

    [Test]
    public async Task AWallTimeIsAnInstantInTheZone()
    {
        // Arrange
        var noon = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Unspecified);

        // Act
        var instant = AutomationSchedule.Instant(noon, Amsterdam);

        // Assert
        await Assert.That(instant.Offset).IsEqualTo(TimeSpan.FromHours(2));
    }
}
