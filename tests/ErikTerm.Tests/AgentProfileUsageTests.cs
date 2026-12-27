using ErikTerm.App.Agents;
using ErikTerm.App.Ipc;
using ErikTerm.App.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>
/// Agent Usage with more than one Claude Code profile (CLAUDE_CONFIG_DIR, one per subscription): usage windows and
/// spending kept per profile, and the panel's details for the part pointed at or picked with the keyboard.
/// </summary>
public class AgentProfileUsageTests
{
    private const string Work = "/home/u/.claude-work";
    private static readonly DateOnly Day = new(2026, 12, 5);
    private const long T0 = 1_796_000_000_000;
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Test]
    [Arguments(null, null)]
    [Arguments("", null)]
    [Arguments("/home/u/.claude", null)]
    [Arguments("/home/u/.claude/", null)]
    [Arguments("/home/u\\.claude", null)] // as Windows may write it
    [Arguments("/home/u/.claude-work/", Work)]
    [Arguments(Work, Work)]
    public async Task The_config_folder_is_the_profile_and_the_default_one_is_null(string? configDir, string? expected)
    {
        // Act
        string? profile = AgentProfile.FromConfigDir(configDir, "/home/u");

        // Assert
        await Assert.That(profile).IsEqualTo(expected);
    }

    [Test]
    public async Task A_profile_is_named_after_its_folder()
    {
        // Act
        string[] labels = [AgentProfile.Label(null), AgentProfile.Label(Work), AgentProfile.Label(AgentProfile.Copilot), AgentProfile.Label("C:\\Users\\u\\claude2")];

        // Assert
        await Assert.That(labels).IsEquivalentTo(new[] { "claude", "claude-work", "copilot", "claude2" });
    }

    [Test]
    public async Task Each_profile_keeps_its_own_usage_windows_and_warnings()
    {
        // Arrange
        var watch = new UsageLimitWatch();
        long now = T0 / 1000, resets = now + 3600;

        // Act
        var first = watch.Update([new UsageLimit("five_hour", 85, resets)], now);
        var second = watch.Update([new UsageLimit("five_hour", 20, resets, Profile: Work)], now);
        var third = watch.Update([new UsageLimit("five_hour", 90, resets, Profile: Work)], now);
        var current = watch.Current(now);

        // Assert: the work profile's report doesn't replace the default one's, and warns on its own
        await Assert.That(current.Select(l => (l.Profile, l.UsedPercent))).IsEquivalentTo(new (string?, double)[] { (null, 85), (Work, 90) });
        await Assert.That(first.Count).IsEqualTo(1);
        await Assert.That(second.Count).IsEqualTo(0);
        await Assert.That(third.Single().Limit.Profile).IsEqualTo(Work);
        await Assert.That(watch.ProfileCount).IsEqualTo(2);
    }

    [Test]
    public async Task A_day_is_split_by_profile_and_the_split_survives_a_save()
    {
        // Arrange
        string file = Path.Combine(Path.GetTempPath(), "et-usage-" + Guid.NewGuid().ToString("N"), AgentCostLedger.FileName);
        try
        {
            var ledger = new AgentCostLedger();
            ledger.Record("a", new AgentCostReport(1.00, null, 60_000), Day, T0, 0);
            ledger.Record("b", new AgentCostReport(2.50, null, null), Day, T0, 0, Work);
            ledger.Record("b", new AgentCostReport(3.00, null, null), Day, T0 + 1, 1, Work);

            // Act
            ledger.Save(file, Day, T0);
            var loaded = AgentCostLedger.Load(file);
            var split = loaded.ByProfile(Day, Day);

            // Assert
            await Assert.That(loaded.Day(Day).CostUsd).IsEqualTo(4.00).Within(1e-9);
            await Assert.That(split.Select(p => p.Profile)).IsEquivalentTo(new string?[] { null, Work });
            await Assert.That(split[0].Totals.CostUsd).IsEqualTo(1.00).Within(1e-9);
            await Assert.That(split[0].Totals.ApiDurationMs).IsEqualTo(60_000);
            await Assert.That(split[1].Totals.CostUsd).IsEqualTo(3.00).Within(1e-9);
        }
        finally
        {
            if (Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task A_day_is_split_by_automation_with_its_runs_and_survives_a_save()
    {
        // Arrange: two telemetry runs (sessions), one deps run, and a session by hand
        string file = Path.Combine(Path.GetTempPath(), "et-usage-" + Guid.NewGuid().ToString("N"), AgentCostLedger.FileName);
        try
        {
            var ledger = new AgentCostLedger();
            ledger.Record("t1", new AgentCostReport(0.10, null, null), Day, T0, 0, automation: "telemetry");
            ledger.Record("t1", new AgentCostReport(0.25, null, null), Day, T0 + 1, 1, automation: "telemetry");
            ledger.Record("t2", new AgentCostReport(0.20, null, null), Day, T0 + 2, 2, automation: "telemetry");
            ledger.Record("d1", new AgentCostReport(1.50, null, null), Day.AddDays(-1), T0, 0, Work, "deps");
            ledger.Record("me", new AgentCostReport(3.00, null, null), Day, T0, 0);

            // Act
            ledger.Save(file, Day, T0 + 3);
            var loaded = AgentCostLedger.Load(file);
            var today = loaded.ByAutomation(Day, Day);
            var both = loaded.ByAutomation(Day.AddDays(-1), Day);

            // Assert
            await Assert.That(today.Count).IsEqualTo(1);
            await Assert.That(today[0].Name).IsEqualTo("telemetry");
            await Assert.That(today[0].Totals.CostUsd).IsEqualTo(0.45).Within(1e-9);
            await Assert.That(today[0].Totals.Sessions).IsEqualTo(2);
            await Assert.That(both.Select(a => a.Name)).IsEquivalentTo(new[] { "deps", "telemetry" }); // most spent first
            await Assert.That(loaded.Day(Day).CostUsd).IsEqualTo(3.45).Within(1e-9); // the day's total is unchanged
        }
        finally
        {
            if (Path.GetDirectoryName(file) is { } dir && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task A_report_from_an_automated_tab_goes_to_its_automation()
    {
        // Arrange
        var book = new AgentUsageBook(null) { Clock = () => Now };

        // Act
        book.Report(new UsageInfo { SessionId = "s", CostUsd = 0.40 }, 0, "telemetry");
        book.Report(new UsageInfo { SessionId = "x", CostUsd = 1.00 }, 0);

        // Assert
        var split = book.Ledger.ByAutomation(Day, Day);
        await Assert.That(split.Count).IsEqualTo(1);
        await Assert.That(split[0].Totals.CostUsd).IsEqualTo(0.40).Within(1e-9);
    }

    [Test]
    public async Task A_bad_automation_name_in_the_file_is_dropped()
    {
        // Arrange
        string file = Path.Combine(Path.GetTempPath(), "et-usage-" + Guid.NewGuid().ToString("N"), AgentCostLedger.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            await File.WriteAllTextAsync(file, """{"version":1,"days":[{"day":"2026-12-05","cost_usd":2,"duration_ms":0,"api_duration_ms":0,"sessions":2,"automations":{"ok":{"cost_usd":1,"sessions":-3},"bad\u0007":{"cost_usd":1}}}],"sessions":[]}""");

            // Act
            var split = AgentCostLedger.Load(file).ByAutomation(Day, Day);

            // Assert
            await Assert.That(split.Select(a => a.Name)).IsEquivalentTo(new[] { "ok" });
            await Assert.That(split[0].Totals.Sessions).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Test]
    public async Task A_day_from_before_profiles_has_no_split()
    {
        // Arrange
        string file = Path.Combine(Path.GetTempPath(), "et-usage-" + Guid.NewGuid().ToString("N"), AgentCostLedger.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            await File.WriteAllTextAsync(file, """{"version":1,"days":[{"day":"2026-12-05","cost_usd":2.5,"duration_ms":0,"api_duration_ms":0,"sessions":1}],"sessions":[]}""");

            // Act
            var ledger = AgentCostLedger.Load(file);

            // Assert
            await Assert.That(ledger.Day(Day).CostUsd).IsEqualTo(2.5).Within(1e-9);
            await Assert.That(ledger.ByProfile(Day, Day)).IsEmpty();
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Test]
    public async Task A_report_goes_to_its_profile()
    {
        // Arrange
        var book = new AgentUsageBook(null) { Clock = () => Now };

        // Act
        book.Report(new UsageInfo { SessionId = "s1", CostUsd = 1.25, Profile = Work, Limits = [new LimitInfo { Kind = "seven_day", UsedPercent = 40 }] }, 1);
        book.Report(new UsageInfo { SessionId = "s2", CostUsd = 0.75, Limits = [new LimitInfo { Kind = "seven_day", UsedPercent = 10 }] }, 2);

        // Assert
        var split = book.Ledger.ByProfile(Day, Day);
        await Assert.That(split.Select(p => (p.Profile, p.Totals.CostUsd))).IsEquivalentTo(new (string?, double)[] { (null, 0.75), (Work, 1.25) });
        await Assert.That(book.Limits.Current(Now.ToUnixTimeSeconds()).Select(l => l.Profile)).IsEquivalentTo(new string?[] { null, Work });
    }

    [Test]
    public async Task A_day_bar_shows_its_total_and_each_profiles_part()
    {
        // Arrange: Friday had $1 recorded before profiles were kept
        var friday = Day.AddDays(-1);
        var view = TwoProfiles(new AgentUsageDay(friday, new AgentCostTotals(4.50, 0, 120_000, 2),
            [new(null, new AgentCostTotals(2.00, 0, 0, 0)), new(Work, new AgentCostTotals(1.50, 0, 0, 0))]));

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Day, 5))!;

        // Assert
        await Assert.That(tip.Title).IsEqualTo("Fri Dec 4");
        await Assert.That(tip.Lines.Select(l => l.Text)).IsEquivalentTo(new[]
        {
            "$4.50 · 2 sessions · 2m working", "claude  $2.00", "claude-work  $1.50", "not by profile  $1.00",
        });
        await Assert.That(tip.Lines.Count(l => l.Dot)).IsEqualTo(2);
    }

    [Test]
    public async Task A_usage_window_names_its_profile_when_there_are_several()
    {
        // Arrange
        var view = TwoProfiles();

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Limit, 1))!;

        // Assert
        await Assert.That(tip.Title).IsEqualTo("claude-work · 5-hour");
        await Assert.That(tip.Lines[0].Text).IsEqualTo("62% used");
        await Assert.That(tip.Lines[1].Text).IsEqualTo("Resets in 2h 0m · Sat Dec 5 12:00");
    }

    [Test]
    public async Task With_one_profile_nothing_names_it()
    {
        // Arrange
        var view = new AgentUsageView([], default, default, new double[7], Day, [new UsageLimit("five_hour", 10, Now.ToUnixTimeSeconds() + 60)], Now);

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Limit, 0))!;

        // Assert
        await Assert.That(AgentUsageOverlay.ProfilesOf(view).Count).IsEqualTo(1);
        await Assert.That(tip.Title).IsEqualTo("5-hour");
        await Assert.That(tip.TitleDot).IsFalse();
    }

    [Test]
    public async Task A_running_agent_shows_its_cost_context_and_profile()
    {
        // Arrange
        var usage = new AgentUsage("Opus 5.5", 0.42, null, 76_000, 200_000, "s1", Profile: Work);
        var view = TwoProfiles() with { Agents = [new AgentUsageLine("fix the build", "erikterm · main", usage)] };

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Agent, 0))!;

        // Assert
        await Assert.That(tip.Lines.Select(l => l.Text)).IsEquivalentTo(new[]
        {
            "erikterm · main", "Opus 5.5", "Cost $0.42", "Context 38% · 76k of 200k tokens", "claude-work",
        });
    }

    [Test]
    public async Task Up_and_down_treat_the_day_bars_as_one_row_and_enter_it_at_today()
    {
        // Arrange: 2 limits, 3 cost lines, 7 days, 1 agent
        var order = AgentUsageOverlay.Items(TwoProfiles() with { Agents = [new AgentUsageLine("a", "", null)] }, 3, 1);
        var lastCost = new AgentUsageItem(AgentUsagePart.Cost, 2);
        var monday = new AgentUsageItem(AgentUsagePart.Day, 2);

        // Act
        var down = AgentUsageOverlay.Next(order, lastCost, 1, rows: true);
        var downAgain = AgentUsageOverlay.Next(order, down, 1, rows: true);
        var right = AgentUsageOverlay.Next(order, monday, 1, rows: false);
        var up = AgentUsageOverlay.Next(order, monday, -1, rows: true);
        var first = AgentUsageOverlay.Next(order, null, 1, rows: true);

        // Assert
        await Assert.That(down).IsEqualTo(new AgentUsageItem(AgentUsagePart.Day, 6));
        await Assert.That(downAgain).IsEqualTo(new AgentUsageItem(AgentUsagePart.Agent, 0));
        await Assert.That(right).IsEqualTo(new AgentUsageItem(AgentUsagePart.Day, 3));
        await Assert.That(up).IsEqualTo(lastCost);
        await Assert.That(first).IsEqualTo(new AgentUsageItem(AgentUsagePart.Limit, 0));
    }

    [Test]
    public async Task Profiles_get_different_colours()
    {
        // Arrange: a scheme whose magenta is close to its accent
        var th = new Theme { Accent = 0xCBA6F7, Magenta = 0xC6A0F6, Cyan = 0x94E2D5, Success = 0xA6E3A1, Info = 0x89B4FA };

        // Act
        uint[] colours = [AgentUsageOverlay.ProfileColor(th, 0), AgentUsageOverlay.ProfileColor(th, 1), AgentUsageOverlay.ProfileColor(th, 2)];

        // Assert: the farthest first, so the near-accent magenta isn't handed out early
        await Assert.That(colours).IsEquivalentTo(new uint[] { 0xCBA6F7, 0xA6E3A1, 0x89B4FA });
    }

    [Test]
    public async Task Token_counts_read_short()
    {
        await Assert.That(new[] { AgentUsageOverlay.Tokens(950), AgentUsageOverlay.Tokens(76_400), AgentUsageOverlay.Tokens(1_240_000) })
            .IsEquivalentTo(new[] { "950", "76k", "1.2M" });
    }

    // ---- Agent Usage Settings -------------------------------------------------------------------

    [Test]
    public async Task A_name_and_colour_set_for_a_profile_are_kept_with_the_other_preferences()
    {
        // Arrange
        string dir = Path.Combine(Path.GetTempPath(), "et-prefs-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "preferences.json");
        try
        {
            ErikTerm.App.Notifications.PreferencesStore.Save(path, new ErikTerm.App.Notifications.PreferencesFile { WorktreeAgent = "claude" });
            var settings = new AgentProfileSettings(path);

            // Act
            string? error = settings.Set(Work, "  Work  ", "Purple");
            settings.Set(null, "", "not a colour"); // nothing left: no entry
            var reread = new AgentProfileSettings(path);
            var prefs = ErikTerm.App.Notifications.PreferencesStore.Load(path);

            // Assert
            await Assert.That(error).IsNull();
            await Assert.That(reread.Look(Work)).IsEqualTo(new AgentProfileLook("Work", "magenta"));
            await Assert.That(reread.Look(null)).IsEqualTo(new AgentProfileLook("claude", null));
            await Assert.That(prefs.WorktreeAgent).IsEqualTo("claude");
            await Assert.That(prefs.AgentProfiles!.Keys).IsEquivalentTo(new[] { Work });
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task The_panel_uses_the_name_and_colour_set_for_a_profile()
    {
        // Arrange
        var th = new Theme { Accent = 0xCBA6F7, Magenta = 0xF5C2E7, Cyan = 0x94E2D5, Success = 0xA6E3A1, Info = 0x89B4FA };
        th.Ansi[3] = 0xF9E2AF;
        var looks = new Dictionary<string, AgentProfileLook> { [Work] = new("Work", "yellow") };
        var view = TwoProfiles() with { Looks = looks };
        var profiles = AgentUsageOverlay.ProfilesOf(view);

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Limit, 1))!;
        uint work = AgentUsageOverlay.ColorOf(th, view, profiles, Work), main = AgentUsageOverlay.ColorOf(th, view, profiles, null);

        // Assert
        await Assert.That(tip.Title).IsEqualTo("Work · 5-hour");
        await Assert.That(work).IsEqualTo(0xF9E2AFu);
        await Assert.That(main).IsEqualTo(0xCBA6F7u);
    }

    [Test]
    public async Task In_the_settings_typing_renames_and_the_arrows_change_the_colour()
    {
        // Arrange
        var saved = new List<AgentProfileRow>();
        var dialog = new AgentUsageSettingsOverlay { Changed = r => { saved.Add(r); return null; } };
        dialog.Open(new Theme(), [new AgentProfileRow(null, "~/.claude (default)", "", null), new AgentProfileRow(Work, "~/.claude-work", "", null)], 0);

        // Act: rename the default one, then give the work one the second colour, then reset its name
        dialog.Text("Personal");
        dialog.Key(ErikTerm.App.Native.Sdl.K_BACKSPACE, 0, 0);
        dialog.Key(ErikTerm.App.Native.Sdl.K_DOWN, 0, 0);
        dialog.Key(ErikTerm.App.Native.Sdl.K_DOWN, 0, 0);
        dialog.Key(ErikTerm.App.Native.Sdl.K_DOWN, 0, 0);
        dialog.Key(ErikTerm.App.Native.Sdl.K_RIGHT, 0, 0);
        dialog.Key(ErikTerm.App.Native.Sdl.K_RIGHT, 0, 0);

        // Assert
        await Assert.That(dialog.Rows[0].Name).IsEqualTo("Persona");
        await Assert.That(dialog.Rows[1].Color).IsEqualTo(AgentUsageSettingsOverlay.ColorChoices[2]);
        await Assert.That(saved[^1]).IsEqualTo(dialog.Rows[1]);
        await Assert.That(AgentUsageSettingsOverlay.Where("/home/u/.claude-work", "/home/u")).IsEqualTo("~/.claude-work");
    }

    /// <summary>A view with a 5-hour window for the default profile and the work one, and spending from both.</summary>
    private static AgentUsageView TwoProfiles(params AgentUsageDay[] days)
    {
        long resets = Now.ToUnixTimeSeconds() + 7200;
        var limits = new List<UsageLimit> { new("five_hour", 30, resets), new("five_hour", 62, resets, Profile: Work) };
        var daily = new double[7];
        foreach (var d in days) daily[6 - (Day.DayNumber - d.Day.DayNumber)] = d.Totals.CostUsd;
        var profiles = new AgentUsageProfiles([.. days], [], [], [], []);
        return new AgentUsageView([], default, default, daily, Day, limits, Now, Profiles: profiles);
    }

    /// <summary>12 on Opus (9 the default profile's), 3 on Haiku (the work one's) and 1 of the work one's without a model.</summary>
    private static AgentUsageView ModelsOfTwoProfiles() => TwoProfiles() with
    {
        MonthTotals = new AgentCostTotals(16, 0, 0, 2), MonthDays = new double[20],
        Profiles = new AgentUsageProfiles([], [], [], [new(null, new(9, 0, 0, 0)), new(Work, new(7, 0, 0, 0))], []),
        Models =
        [
            new AgentModelLine(AgentSessionFiles.ClaudeAgent, "claude-opus-5-5", 0, 0, 12) { Parts = [new(Work, 0, 0, 3), new(null, 0, 0, 9)] },
            new AgentModelLine(AgentSessionFiles.ClaudeAgent, "claude-haiku-5-5", 0, 0, 3) { Parts = [new(null, 0, 0, 0), new(Work, 0, 0, 3)] },
        ],
    };

    [Test]
    public async Task A_model_of_two_profiles_is_one_row_with_the_main_ones_part_marked()
    {
        // Act
        var view = ModelsOfTwoProfiles();
        var rows = AgentUsageOverlay.ModelRows(view, ModelPeriod.Month, out _);
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Model, 1), ModelPeriod.Month)!;

        // Assert
        await Assert.That(rows.Select(r => (r.Name, r.Share, r.Main))).IsEquivalentTo(
            new (string, double, double?)[] { ("Claude Code", 15 / 16.0, null), ("Opus 5.5", 0.75, 9 / 16.0), ("Haiku 5.5", 3 / 16.0, 0), ("Unknown model", 1 / 16.0, null) },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(tip.Title).IsEqualTo("Opus 5.5");
        await Assert.That(tip.Lines.Select(l => l.Text)).IsEquivalentTo(["~$12", "claude  ~$9.00", "claude-work  ~$3.00"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Listed_per_profile_the_rows_add_up_to_the_cost_too()
    {
        // Act
        var rows = AgentUsageOverlay.ProfileModelRows(ModelsOfTwoProfiles(), ModelPeriod.Month, out int more);

        // Assert
        await Assert.That(rows.Select(r => (r.Name, r.Cost, r.OfProfile ? r.Profile ?? "default" : null))).IsEquivalentTo(
            new (string, string, string?)[]
            {
                ("Claude Code", "$9.00", "default"), ("Opus 5.5", "~$9.00", null),
                ("Claude Code", "$7.00", Work), ("Haiku 5.5", "~$3.00", null), ("Opus 5.5", "~$3.00", null), ("Unknown model", "$1.00", null),
            }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(more).IsEqualTo(0);
    }

    [Test]
    public async Task Every_bar_of_the_month_can_be_picked_and_so_can_a_model_with_a_split()
    {
        // Arrange: 20 days of the month, 7 in the week
        var view = ModelsOfTwoProfiles();
        var rows = AgentUsageOverlay.ModelRows(view, ModelPeriod.Month, out _);

        // Act
        var month = AgentUsageOverlay.Items(view, 3, 0, period: ModelPeriod.Month, models: rows);
        var week = AgentUsageOverlay.Items(view, 3, 0, period: ModelPeriod.Week);

        // Assert
        await Assert.That(month.Count(i => i.Part == AgentUsagePart.Day)).IsEqualTo(20);
        await Assert.That(week.Count(i => i.Part == AgentUsagePart.Day)).IsEqualTo(7);
        await Assert.That(month.Where(i => i.Part == AgentUsagePart.Model).Select(i => i.Index)).IsEquivalentTo([1, 2]);
    }

    [Test]
    [Arguments(60f, 58f, 2f, 98.0, 2.0)]
    [Arguments(60f, 60f, 0f, 1000.0, 0.01)]
    [Arguments(3f, 3f, 0f, 98.0, 2.0)]
    public async Task A_small_profiles_part_of_a_bar_stays_visible(float height, float first, float second, double a, double b)
    {
        // Act: 2 at least, for a part of 1% or more, in a bar that has room for it
        var heights = AgentUsageOverlay.PartHeights([a, b], height, 2);

        // Assert
        await Assert.That(heights).IsEquivalentTo(new[] { first, second }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_day_rebuilt_from_the_session_files_keeps_its_split_by_profile()
    {
        // Arrange
        var ledger = new AgentCostLedger();
        var day = new DateOnly(2026, 12, 10);
        ledger.Record("a", new AgentCostReport(2.0, 1000, 800), day, 1, 1, "/home/u/.claude-work");
        ledger.Record("b", new AgentCostReport(1.0, 1000, 800), day, 2, 2, null);
        var rebuilt = new AgentCostDay { Day = AgentCostLedger.DayKey(day), CostUsd = 3.5, Sessions = 2 };

        // Act
        var shown = ledger.WithDays(day, day, [rebuilt], new Dictionary<string, string>());

        // Assert
        await Assert.That(shown.Day(day).CostUsd).IsEqualTo(3.5);
        var split = shown.ByProfile(day, day).ToDictionary(p => p.Profile ?? "", p => p.Totals.CostUsd);
        await Assert.That(split["/home/u/.claude-work"]).IsEqualTo(2.0);
        await Assert.That(split[""]).IsEqualTo(1.0);
        await Assert.That(ledger.ByProfile(day, day).Count).IsEqualTo(2);
    }

    // ---- Automations in Agent Usage -------------------------------------------------------------------

    [Test]
    [Arguments(1, 0.25)]
    [Arguments(2, 0.225)]
    [Arguments(3, null)] // nothing spent
    [Arguments(8, null)] // before the days that are kept
    public async Task The_automations_share_of_a_day_is_counted_from_today_back(int fromEnd, double? expected)
    {
        // Act
        double? share = AgentUsageOverlay.AutomationShare(WithAutomations() with { AutomationDays = [0, 0, 0, 0, 0, 0.90, 1.00] }, fromEnd, 4);

        // Assert
        await Assert.That(share).IsEqualTo(expected);
    }

    [Test]
    [Arguments(25, 1, "24 more")]
    [Arguments(3, 3, null)]
    [Arguments(0, 1, null)]
    public async Task The_running_agents_title_says_how_many_do_not_fit(int agents, int shown, string? expected)
    {
        // Act
        string? note = AgentUsageOverlay.AgentsNote(agents, shown);

        // Assert
        await Assert.That(note).IsEqualTo(expected);
    }

    private static AgentUsageView WithAutomations(bool cards = false)
    {
        var spark = new double[AgentUsageAutomation.SparkDays];
        spark[^1] = 1.12;
        spark[^2] = 0.90;
        var runs = new List<ErikTerm.App.Automations.AutomationRun>
        {
            new() { Started = Now.AddHours(-2).ToUnixTimeMilliseconds(), State = ErikTerm.App.Automations.AutomationRunState.Done, CostUsd = 0.20 },
            new() { Started = Now.AddHours(-1).ToUnixTimeMilliseconds(), State = ErikTerm.App.Automations.AutomationRunState.Done, CostUsd = 0.09, Waited = true },
        };
        var telemetry = new AgentUsageAutomation("telemetry", spark, new AgentCostTotals(1.12, 0, 0, 6), new AgentCostTotals(6.84, 0, 0, 41),
            new AgentCostTotals(21.30, 0, 0, 128), new AgentCostTotals(18.02, 0, 0, 100), "hourly", "claude", runs);
        var days = new double[] { 3.10, 6.20, 5.05, 2.40, 4.33, 5.50, 4.82 };
        var autoDays = new double[] { 0, 0, 0, 0, 0, 0.90, 1.12 };
        return new AgentUsageView([], new AgentCostTotals(4.82, 0, 0, 9), new AgentCostTotals(31.40, 0, 0, 0), days, Day, [], Now,
            new AgentCostTotals(88.15, 0, 0, 0), Automations: [telemetry], AutomationDays: autoDays, AutomationCards: cards);
    }

    [Test]
    public async Task An_automation_tip_says_what_it_cost_its_runs_and_average()
    {
        // Arrange
        var view = WithAutomations();

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Automation, 0))!;

        // Assert
        await Assert.That(tip.Title).IsEqualTo("telemetry · hourly");
        await Assert.That(tip.Lines.Select(l => l.Text)).Contains("This month  $21 · 128 runs");
        await Assert.That(tip.Lines.Select(l => l.Text)).Contains("Average per run  $0.17");
        await Assert.That(tip.Lines[^1].Text).EndsWith("$0.09 · done, waited on you");
    }

    [Test]
    public async Task A_day_tip_splits_by_hand_from_automations()
    {
        // Arrange
        var view = WithAutomations();

        // Act
        var tip = AgentUsageOverlay.Tip(view, new AgentUsageItem(AgentUsagePart.Day, 6))!;

        // Assert
        var texts = tip.Lines.Select(l => l.Text).ToList();
        await Assert.That(texts).Contains("by hand  $3.70");
        await Assert.That(texts).Contains("automations  $1.12");
        await Assert.That(texts).Contains("  telemetry  $1.12");
    }

    [Test]
    public async Task Automations_come_after_the_day_bars_in_keyboard_order()
    {
        // Act
        var items = AgentUsageOverlay.Items(WithAutomations(), costLines: 3, agentsShown: 0, automationsShown: 1);

        // Assert
        await Assert.That(items[^1]).IsEqualTo(new AgentUsageItem(AgentUsagePart.Automation, 0));
        await Assert.That(items[^2].Part).IsEqualTo(AgentUsagePart.Day);
    }

    [Test]
    [Arguments(21.30, 18.02, "↑ 18% vs Nov")]
    [Arguments(5.75, 6.05, "↓ 5% vs Nov")]
    [Arguments(1.10, 0.0, "new")]
    [Arguments(0.0, 0.0, "")]
    public async Task A_card_compares_this_month_with_last(double month, double last, string expected)
    {
        // Act
        string trend = AgentUsageOverlay.Trend(month, last, Day);

        // Assert
        await Assert.That(trend).IsEqualTo(expected);
    }

    [Test]
    public async Task A_day_far_above_the_usual_stands_out_in_the_sparkline()
    {
        // Act
        var spikes = AgentUsageOverlay.Spikes([0.4, 0.45, 0, 0.5, 1.2, 0.42]);

        // Assert
        await Assert.That(spikes).IsEquivalentTo(new[] { false, false, false, false, true, false });
    }

    [Test]
    public async Task The_notes_over_the_section_follow_the_layout()
    {
        // Act
        string list = AgentUsageOverlay.AutomationsNote(WithAutomations());
        string cards = AgentUsageOverlay.AutomationsNote(WithAutomations(cards: true));

        // Assert
        await Assert.That(list).IsEqualTo("14 days · 7 days");
        await Assert.That(cards).IsEqualTo("this month · $21 of $88");
    }

    [Test]
    public async Task A_new_run_moves_the_last_one_into_a_short_history()
    {
        // Arrange
        var record = new ErikTerm.App.Automations.AutomationRecord();

        // Act
        for (int i = 0; i < ErikTerm.App.Automations.AutomationRecord.HistoryKept + 5; i++)
        {
            record.Archive();
            record.LastRun = new ErikTerm.App.Automations.AutomationRun { Started = i, State = ErikTerm.App.Automations.AutomationRunState.Done, Detail = "long text", Branch = "b" };
        }

        // Assert
        await Assert.That(record.History!.Count).IsEqualTo(ErikTerm.App.Automations.AutomationRecord.HistoryKept);
        await Assert.That(record.History.All(r => r.Detail is null && r.Branch is null)).IsTrue();
        var recent = record.Recent(12);
        await Assert.That(recent.Count).IsEqualTo(12);
        await Assert.That(recent[^1].Started).IsEqualTo(ErikTerm.App.Automations.AutomationRecord.HistoryKept + 4);
    }

    [Test]
    public async Task The_cards_choice_is_kept_in_preferences()
    {
        // Arrange
        string dir = Path.Combine(Path.GetTempPath(), "et-prefs-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "preferences.json");
        try
        {
            // Act
            var error = new AgentProfileSettings(path).SetAutomationCards(true);
            bool read = new AgentProfileSettings(path).AutomationCards;

            // Assert
            await Assert.That(error).IsNull();
            await Assert.That(read).IsTrue();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
