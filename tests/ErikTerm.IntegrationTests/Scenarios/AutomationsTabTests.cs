using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// The Automations tab (WindowFeatures/WindowAutomations.cs, Rendering/AutomationsRenderer.cs): the config file in the
/// editor, and beside it every automation with the chosen one's diagram. The editor is a stand-in called nvim that only
/// writes down how it was called.
/// </summary>
public class AutomationsTabTests
{
    private const string Nvim = "#!/bin/sh\nprintf 'nvim' >> \"$FAKE_CALLS\"\nfor a in \"$@\"; do printf ' [%s]' \"$a\" >> \"$FAKE_CALLS\"; done\nprintf '\\n' >> \"$FAKE_CALLS\"\n"
        + "[ \"$1\" = --server ] && exit 0\necho the editor\nexec sleep 600\n";

    private static Dictionary<string, string> Env => new() { ["VISUAL"] = "nvim", ["EDITOR"] = "nvim" };

    private const string Size = "initial_cols = 170\ninitial_rows = 40\n";

    private static string Automation(string name, string more = "") => $"""

        [[automation]]
        name = "{name}"
        schedule = "daily 07:30"
        repo = "~"
        agent = "claude"
        prompt = "Look at the open issues of {name}"
        {more}

        """;

    private static string Three => Automation("morning-check", "skip_above = 80\nmax_cost = 2") + Automation("nightly-tests", "enabled = false") + Automation("weekly-report");

    private static string Palette(string command) => $"action:ActivateCommandPalette\ntype:{command}\nkey:enter\nsleep:900\n";

    private static string ConfigOf(AppRun run) => Path.Combine(run.Directory, "erikterm.toml");

    /// <summary>The line of the [[automation]] with this name, from 1.</summary>
    private static int LineOf(AppRun run, string name)
    {
        string[] lines = File.ReadAllLines(ConfigOf(run));
        return Array.FindLastIndex(lines, Array.IndexOf(lines, $"name = \"{name}\""), l => l == "[[automation]]") + 1;
    }

    /// <summary>The pane with the focus in the newest tab.</summary>
    private static string Active(System.Text.Json.JsonElement[] panes) =>
        panes.Where(p => p.Int("tab_id") == panes.Max(q => q.Int("tab_id"))).Single(p => p.Bool("is_active")).Int("pane_id").ToString();

    [Test]
    public async Task The_tab_shows_every_automation_and_the_chosen_ones_diagram()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Fakes = { ["nvim"] = Nvim },
            Config = Size + Three,
            Script = "wait-file:open\n" + Palette("Automation: Open") + """
                shot:first.bmp
                key:down
                sleep:700
                shot:second.bmp
                key:j
                key:k
                key:up
                sleep:700
                shot:again.bmp
                wait-file:done
                close-window
                """,
        });
        await run.WaitForPanesAsync(p => p.Length == 1);

        // Act
        run.Release("open");
        var panes = await run.WaitForPanesAsync(p => p.Length == 3);
        await run.WaitForFileAsync("again.bmp");

        // Assert
        var first = await Checks.RenderedAsync(run, "first.bmp");
        await Checks.DifferAsync(first, await Checks.RenderedAsync(run, "second.bmp"), because: "another automation is chosen");
        await Assert.That(panes.Select(p => p.Int("tab_id")).Distinct().Count()).IsEqualTo(2);
        if (!OperatingSystem.IsWindows()) // erikterm gives Neovim an address there, and tells it where to go
        {
            string[] calls = [.. run.Calls.Where(c => c.StartsWith("nvim", StringComparison.Ordinal))];
            await Assert.That(calls[0]).Contains("[--listen]").And.Contains($"cursor({LineOf(run, "morning-check")},1)");
            await Assert.That(calls[1]).Contains("[--remote-send]").And.Contains($"cursor({LineOf(run, "nightly-tests")},1)");
        }
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_click_chooses_an_automation_and_enter_goes_to_the_editor_or_opens_it_again()
    {
        // Arrange: a click on the second row of the list
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Fakes = { ["nvim"] = Nvim },
            Config = Size + Three,
            Script = "wait-file:open\n" + Palette("Automation: Open") + """
                shot:open.bmp
                move:1000,117
                click:1000,117
                sleep:700
                shot:clicked.bmp
                key:enter
                wait-file:closed
                action:ActivatePaneDirection(Right)
                sleep:300
                key:enter
                wait-file:done
                close-window
                """,
        });
        string shell = Active(await run.WaitForPanesAsync(p => p.Length == 1));

        // Act
        run.Release("open");
        var open = await run.WaitForPanesAsync(p => p.Length == 3);
        string automations = Active(open), editor = open.Select(p => p.Int("pane_id").ToString()).Single(id => id != shell && id != automations);
        await run.WaitForFileAsync("clicked.bmp");
        var edits = await run.WaitForPanesAsync(p => Active(p) == editor);
        await run.CliAsync("kill-pane", "--pane-id", editor);
        await run.WaitForPanesAsync(p => p.Length == 2);
        run.Release("closed");
        var again = await run.WaitForPanesAsync(p => p.Length == 3);

        // Assert
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "open.bmp"), await Checks.RenderedAsync(run, "clicked.bmp"), because: "the second one is chosen");
        await Assert.That(edits.Length).IsEqualTo(3);
        await Assert.That(again.Any(p => p.Int("pane_id").ToString() == editor)).IsFalse(); // a new one
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_mistake_in_the_file_is_shown_and_a_save_chooses_what_was_changed()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Fakes = { ["nvim"] = Nvim },
            Config = Size + Three,
            Script = "wait-file:open\n" + Palette("Automation: Open") + """
                shot:right.bmp
                wait-file:broken
                sleep:2500
                shot:wrong.bmp
                wait-file:repaired
                sleep:2500
                shot:changed.bmp
                key:escape
                wait-file:done
                close-window
                """,
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        run.Release("open");
        await run.WaitForPanesAsync(p => p.Length == 3);
        await run.WaitForFileAsync("right.bmp");
        string text = await File.ReadAllTextAsync(ConfigOf(run));

        // Act
        await File.WriteAllTextAsync(ConfigOf(run), text.Replace("agent = \"claude\"\nprompt = \"Look at the open issues of nightly", "agent = 3\nprompt = \"Look at the open issues of nightly"));
        run.Release("broken");
        await run.WaitForFileAsync("wrong.bmp");
        await File.WriteAllTextAsync(ConfigOf(run), text.Replace("Look at the open issues of weekly-report", "Write the report of this week, and mention every pull request"));
        run.Release("repaired");
        await run.WaitForFileAsync("changed.bmp");
        var closed = await run.WaitForPanesAsync(p => p.Length == 2); // Esc closes it, the editor stays

        // Assert
        var right = await Checks.RenderedAsync(run, "right.bmp");
        await Checks.DifferAsync(right, await Checks.RenderedAsync(run, "wrong.bmp"), because: "the mistake is shown");
        await Checks.DifferAsync(right, await Checks.RenderedAsync(run, "changed.bmp"), because: "the changed one is chosen");
        await Assert.That(closed.Length).IsEqualTo(2);
        run.Release("done");
        await Assert.That(await run.WaitForExitAsync(60_000)).IsEqualTo(0).Because(run.Output); // the mistake is in its log, so no CleanExit
    }

    [Test]
    public async Task A_new_automation_is_added_to_the_file_switched_off_and_shown()
    {
        // Arrange: none yet, so the palette has only New
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Fakes = { ["nvim"] = Nvim },
            Config = Size,
            Script = "wait-file:open\n" + Palette("Automation: New") + "sleep:1500\nshot:one.bmp\nwait-file:more\n" + Palette("Automation: New") + "sleep:1500\nshot:two.bmp\nwait-file:done\nclose-window",
        });
        await run.WaitForPanesAsync(p => p.Length == 1);

        // Act
        run.Release("open");
        await run.WaitForPanesAsync(p => p.Length == 3);
        await run.WaitForFileAsync("one.bmp");
        string first = await File.ReadAllTextAsync(ConfigOf(run));
        run.Release("more");
        await run.WaitForFileAsync("two.bmp");
        string second = await File.ReadAllTextAsync(ConfigOf(run));
        var panes = await run.PanesAsync();

        // Assert
        await Assert.That(first).Contains("name = \"my-automation\"").And.Contains("enabled = false");
        await Assert.That(second).Contains("name = \"my-automation-2\"");
        await Assert.That(panes.Length).IsEqualTo(3); // in the tab that was there
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "one.bmp"), await Checks.RenderedAsync(run, "two.bmp"), because: "there are two, with the new one chosen");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_run_is_followed_in_the_diagram_and_enter_goes_to_its_tab()
    {
        // Arrange
        string dir = AppRun.NewDirectory();
        var repo = GitRepo.Simple(Path.Combine(dir, "repo"));
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Env = Env,
            Fakes = { ["nvim"] = Nvim },
            Config = Size + Three.Replace("repo = \"~\"", "repo = '" + repo.Path + "'"),
            Script = "wait-file:open\n" + Palette("Automation: Open") + "shot:before.bmp\nwait-file:run\n" + Palette("Automation: Run Now") + "key:enter\nwait-file:runs\n"
                + Palette("Automation: Open") + "sleep:1500\nshot:runs.bmp\nkey:enter\nsleep:700\nshot:there.bmp\nwait-file:done\nclose-window",
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        run.Release("open");
        await run.WaitForPanesAsync(p => p.Length == 3);
        await run.WaitForFileAsync("before.bmp");

        // Act
        run.Release("run");
        await run.WaitForPanesAsync(p => p.Length == 4, 60_000);
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith("claude", StringComparison.Ordinal)), "the agent never started", 60_000);
        run.Release("runs");

        // Assert
        var runs = await Checks.RenderedAsync(run, "runs.bmp");
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "before.bmp"), runs, because: "the step it is at is lit up");
        await Checks.DifferAsync(runs, await Checks.RenderedAsync(run, "there.bmp"), because: "its tab is in front");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
