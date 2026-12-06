using System.Globalization;

namespace ErikTerm.Config;

/// <summary>
/// When an <c>[[automation]]</c> runs, in local wall-clock time:
/// <list type="bullet">
/// <item><c>daily 09:30</c>, <c>weekdays 09:30</c>, <c>weekends 10:00</c>, <c>mon,wed 18:00</c>, <c>mon-fri 08:00</c>; several
/// times with commas: <c>weekdays 09:00,13:30</c>.</item>
/// <item><c>every 2h</c>, <c>every 30m</c>: counted from local midnight, so <c>every 2h</c> is 00:00, 02:00, …, and an
/// interval that doesn't divide the day starts over at midnight. At least <see cref="MinIntervalMinutes"/> minutes.</item>
/// <item>A five-field cron line (<c>minute hour day-of-month month day-of-week</c>) with <c>*</c>, lists, ranges, steps
/// and names (<c>jan</c>, <c>mon</c>), or <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, <c>@monthly</c>, <c>@yearly</c>. As
/// in cron, a day-of-month and a day-of-week that are both restricted match when either does.</item>
/// </list>
/// Daylight saving time: a time skipped when the clocks go forward runs that much later (02:30 becomes 03:30); a time
/// that happens twice when they go back runs once, the first time.
/// </summary>
public sealed class AutomationSchedule
{
    public const int MinIntervalMinutes = 5;
    private const int MinutesPerDay = 24 * 60;
    /// <summary>How far ahead <see cref="Next"/> looks: a 29 February that falls on a given weekday can take decades, but no schedule needs more than this.</summary>
    private const int SearchDays = 366 * 8;

    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
    private static readonly string[] MonthNames = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    private static readonly string[] FullDayNames = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];

    private readonly int[] _minutes;          // minutes of the day, sorted
    private readonly bool[] _monthDays;       // 1..31
    private readonly bool[] _months;          // 1..12
    private readonly bool[] _weekDays;        // 0 = Sunday .. 6
    private readonly bool _eitherDay;         // cron: day-of-month and day-of-week both restricted

    /// <summary>The schedule as written in the config.</summary>
    public string Text { get; }

    private AutomationSchedule(string text, IEnumerable<int> minutes, bool[] monthDays, bool[] months, bool[] weekDays, bool eitherDay)
    {
        Text = text;
        _minutes = minutes.Distinct().Order().ToArray();
        _monthDays = monthDays;
        _months = months;
        _weekDays = weekDays;
        _eitherDay = eitherDay;
    }

    public override string ToString() => Text;

    // ---- Parsing ------------------------------------------------------------------------------------

    /// <summary>Reads a schedule; false with <paramref name="error"/> (what is wrong, and the forms it takes) when it can't.</summary>
    public static bool TryParse(string? text, out AutomationSchedule? schedule, out string error)
    {
        schedule = null;
        string trimmed = text?.Trim() ?? "";
        string[] words = trimmed.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        error = words.Length switch
        {
            0 => "is empty",
            1 when words[0].StartsWith('@') => ParseMacro(trimmed, words[0], out schedule),
            2 when words[0] == "every" => ParseInterval(trimmed, words[1], out schedule),
            2 => ParseDaysAndTimes(trimmed, words[0], words[1], out schedule),
            5 => ParseCron(trimmed, words, out schedule),
            _ => "isn't a schedule",
        };
        if (schedule is not null) return true;
        error += " (expected \"daily 09:30\", \"weekdays 09:30\", \"mon,wed 18:00\", \"every 2h\", \"every 30m\" or a cron line like \"30 9 * * 1-5\")";
        return false;
    }

    private static string ParseMacro(string text, string macro, out AutomationSchedule? schedule)
    {
        string? cron = macro switch
        {
            "@hourly" => "0 * * * *",
            "@daily" or "@midnight" => "0 0 * * *",
            "@weekly" => "0 0 * * 0",
            "@monthly" => "0 0 1 * *",
            "@yearly" or "@annually" => "0 0 1 1 *",
            _ => null,
        };
        schedule = null;
        if (cron is null) return $"{macro} isn't known";
        ParseCron(text, cron.Split(' '), out schedule);
        return "";
    }

    private static string ParseInterval(string text, string amount, out AutomationSchedule? schedule)
    {
        schedule = null;
        if (amount.Length < 2) return $"\"{amount}\" isn't an interval like 2h or 30m";
        char unit = amount[^1];
        if (unit is not ('h' or 'm') || !int.TryParse(amount.AsSpan(0, amount.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count <= 0)
            return $"\"{amount}\" isn't an interval like 2h or 30m";
        long minutes = unit == 'h' ? count * 60L : count;
        if (minutes < MinIntervalMinutes) return $"runs at most every {MinIntervalMinutes} minutes";
        if (minutes > MinutesPerDay) return "an interval can be at most 24h (use \"daily HH:MM\" or a cron line)";
        var times = new List<int>();
        for (int m = 0; m < MinutesPerDay; m += (int)minutes) times.Add(m);
        schedule = new AutomationSchedule(text, times, All(32, 1), All(13, 1), All(7, 0), eitherDay: false);
        return "";
    }

    private static string ParseDaysAndTimes(string text, string days, string times, out AutomationSchedule? schedule)
    {
        schedule = null;
        var weekDays = new bool[7];
        string? dayError = days switch
        {
            "daily" => SetDays(weekDays, 0, 1, 2, 3, 4, 5, 6),
            "weekdays" => SetDays(weekDays, 1, 2, 3, 4, 5),
            "weekends" => SetDays(weekDays, 0, 6),
            _ => ParseDayList(days, weekDays),
        };
        if (dayError is not null) return dayError;
        var minutes = new List<int>();
        foreach (string time in times.Split(','))
        {
            if (!TryParseTime(time, out int minute)) return $"\"{time}\" isn't a time like 09:30";
            minutes.Add(minute);
        }
        schedule = new AutomationSchedule(text, minutes, All(32, 1), All(13, 1), weekDays, eitherDay: false);
        return "";
    }

    private static string? SetDays(bool[] weekDays, params int[] days)
    {
        foreach (int d in days) weekDays[d] = true;
        return null;
    }

    /// <summary>mon,wed or mon-fri (or full names); a range may wrap round the week (fri-mon).</summary>
    private static string? ParseDayList(string list, bool[] weekDays)
    {
        foreach (string part in list.Split(','))
        {
            string[] ends = part.Split('-');
            if (ends.Length > 2 || ends.Any(e => DayIndex(e) < 0)) return $"\"{part}\" isn't a day (daily, weekdays, weekends, or mon, tue, … with commas or a range like mon-fri)";
            int d = DayIndex(ends[0]), to = DayIndex(ends[^1]);
            weekDays[d] = true;
            while (d != to)
            {
                d = (d + 1) % 7;
                weekDays[d] = true;
            }
        }
        return null;
    }

    private static int DayIndex(string name)
    {
        int i = Array.IndexOf(DayNames, name);
        return i >= 0 ? i : Array.IndexOf(FullDayNames, name);
    }

    /// <summary>H:MM or HH:MM, 00:00 to 23:59.</summary>
    private static bool TryParseTime(string text, out int minuteOfDay)
    {
        minuteOfDay = 0;
        int colon = text.IndexOf(':');
        if (colon is < 1 or > 2 || text.Length - colon != 3) return false;
        if (!int.TryParse(text.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out int hour) || hour > 23) return false;
        if (!int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int minute) || minute > 59) return false;
        minuteOfDay = hour * 60 + minute;
        return true;
    }

    private static string ParseCron(string text, string[] fields, out AutomationSchedule? schedule)
    {
        schedule = null;
        var minute = new bool[60];
        var hour = new bool[24];
        var monthDays = new bool[32];
        var months = new bool[13];
        var weekDays = new bool[8];
        string? error = CronField(fields[0], "minute", minute, 0, 59, null)
                        ?? CronField(fields[1], "hour", hour, 0, 23, null)
                        ?? CronField(fields[2], "day of the month", monthDays, 1, 31, null)
                        ?? CronField(fields[3], "month", months, 1, 12, MonthNames)
                        ?? CronField(fields[4], "day of the week", weekDays, 0, 7, DayNames);
        if (error is not null) return error;
        if (weekDays[7]) weekDays[0] = true; // 7 is Sunday too
        var minutes = new List<int>();
        for (int h = 0; h < 24; h++)
            for (int m = 0; m < 60; m++)
                if (hour[h] && minute[m]) minutes.Add(h * 60 + m);
        bool eitherDay = !fields[2].StartsWith('*') && !fields[4].StartsWith('*');
        schedule = new AutomationSchedule(text, minutes, monthDays, months, weekDays[..7], eitherDay);
        return "";
    }

    /// <summary>One cron field: <c>*</c>, <c>*/n</c>, <c>a</c>, <c>a-b</c>, <c>a-b/n</c>, <c>a/n</c>, comma-separated.</summary>
    private static string? CronField(string field, string what, bool[] set, int min, int max, string[]? names)
    {
        var spec = new CronSpec(what, min, max, names);
        foreach (string item in field.Split(','))
        {
            if (CronItem(item, spec, out int from, out int to, out int step) is { } error) return error;
            for (int v = from; v <= to; v += step) set[v] = true;
        }
        return null;
    }

    /// <summary>What a cron field is called, the values it takes and the names it knows (months, days of the week).</summary>
    private readonly record struct CronSpec(string What, int Min, int Max, string[]? Names);

    /// <summary>One comma-separated item of a cron field: the values it sets, from, to and step; an error when it is bad.</summary>
    private static string? CronItem(string item, in CronSpec spec, out int from, out int to, out int step)
    {
        (from, to) = (0, -1);
        int slash = item.IndexOf('/');
        string range = slash >= 0 ? item[..slash] : item;
        step = 1;
        if (slash >= 0 && (!int.TryParse(item.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out step) || step <= 0))
            return $"the {spec.What} field has a bad step in \"{item}\"";
        if (range.Length == 0) return OutOfRange(item, spec);
        if (range == "*")
        {
            (from, to) = (spec.Min, spec.Max);
            return null;
        }
        return CronRange(item, range, spec, stepped: slash >= 0, out from, out to);
    }

    /// <summary>a, a-b, or a with a step (a/n: from a to the end of the field).</summary>
    private static string? CronRange(string item, string range, in CronSpec spec, bool stepped, out int from, out int to)
    {
        to = -1;
        int dash = range.IndexOf('-', 1);
        if (!TryCronValue(dash >= 0 ? range[..dash] : range, spec, out from)) return OutOfRange(item, spec);
        to = from;
        if (dash >= 0 && !TryCronValue(range[(dash + 1)..], spec, out to)) return OutOfRange(item, spec);
        if (dash < 0 && stepped) to = spec.Max;
        if (to < from) return $"the {spec.What} field's range \"{item}\" runs backwards";
        return null;
    }

    private static string OutOfRange(string item, in CronSpec spec) => $"the {spec.What} field \"{item}\" is out of range ({spec.Min}-{spec.Max})";

    private static bool TryCronValue(string text, in CronSpec spec, out int value)
    {
        int named = spec.Names is null ? -1 : Array.IndexOf(spec.Names, text);
        if (named >= 0)
        {
            value = named + (spec.Names == MonthNames ? 1 : 0);
            return true;
        }
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= spec.Min && value <= spec.Max;
    }

    private static bool[] All(int length, int from)
    {
        var set = new bool[length];
        for (int i = from; i < length; i++) set[i] = true;
        return set;
    }

    // ---- When ---------------------------------------------------------------------------------------

    /// <summary>
    /// The first time this schedule runs strictly after <paramref name="after"/>, in <paramref name="zone"/>'s wall-clock
    /// time; null when it never does (a cron line for 30 February).
    /// </summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        if (_minutes.Length == 0) return null;
        DateTime wall = TimeZoneInfo.ConvertTime(after, zone).DateTime;
        DateTime day = wall.Date;
        int fromMinute = wall.Hour * 60 + wall.Minute + 1; // whole minutes: a slot within the current minute has passed
        for (int d = 0; d < SearchDays; d++, day = day.AddDays(1), fromMinute = 0)
        {
            if (!DayMatches(day)) continue;
            int start = Array.BinarySearch(_minutes, fromMinute);
            for (int i = start >= 0 ? start : ~start; i < _minutes.Length; i++)
            {
                var at = Instant(DateTime.SpecifyKind(day.AddMinutes(_minutes[i]), DateTimeKind.Unspecified), zone);
                if (at > after) return at;
            }
        }
        return null;
    }

    private bool DayMatches(DateTime day)
    {
        if (!_months[day.Month]) return false;
        bool monthDay = _monthDays[day.Day], weekDay = _weekDays[(int)day.DayOfWeek];
        return _eitherDay ? monthDay || weekDay : monthDay && weekDay;
    }

    /// <summary>A wall-clock time as an instant: one skipped by the clocks going forward moves on by the gap; one that happens twice is the first.</summary>
    public static DateTimeOffset Instant(DateTime wall, TimeZoneInfo zone)
    {
        if (zone.IsAmbiguousTime(wall)) return new DateTimeOffset(wall, zone.GetAmbiguousTimeOffsets(wall).Max());
        if (!zone.IsInvalidTime(wall)) return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        DateTime before = wall;
        for (int i = 0; i < 24 * 60 && zone.IsInvalidTime(before); i++) before = before.AddMinutes(-1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(before));
    }
}
