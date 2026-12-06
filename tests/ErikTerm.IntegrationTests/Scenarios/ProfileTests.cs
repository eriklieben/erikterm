using System.Text.RegularExpressions;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Shell profiles (docs/guide/profiles.md): tabs and splits opened with a profile, Switch Pane To with and without the
/// close prompt, default_profile, <c>--profile NAME</c>, and a session that brings a pane's profile back. The profiles run
/// the scenarios' sh (<see cref="Platform.Shell"/>, Git for Windows' on Windows), each with a variable of its own that
/// shows which one a pane runs.
/// </summary>
public class ProfileTests
{
    private const string Alpha = "alpha-profile", Beta = "beta-profile";

    /// <summary>
    /// Two profiles: alpha (its own folder, variable, colors, icon and tab color) and beta (only a variable), plus
    /// <paramref name="extra"/> top-level settings. Both run the scenarios' sh.
    /// </summary>
    private static string Config(string alphaDir, string extra = "") => $"""
        {extra}
        [[profile]]
        name = "{Alpha}"
        command = [{Platform.Toml(Platform.Shell)}]
        cwd = {Platform.Toml(alphaDir)}
        env = {"{"} PROFILE_MARK = "alpha" {"}"}
        color_scheme = "Tokyo Night"
        icon = "A"
        color = "red"

        [[profile]]
        name = "{Beta}"
        command = [{Platform.Toml(Platform.Shell)}]
        env = {"{"} PROFILE_MARK = "beta" {"}"}
        """;

    /// <summary>A run directory with the alpha profile's folder in it.</summary>
    private static (string Dir, string AlphaDir) NewDirectory()
    {
        string dir = AppRun.NewDirectory();
        string alphaDir = Path.Combine(dir, "alpha-dir");
        Directory.CreateDirectory(alphaDir);
        return (dir, alphaDir);
    }

    /// <summary>
    /// The profile a pane runs, by its variable: "alpha", "beta", or "" for none. Typed again a few times when it doesn't
    /// show: text that reaches a pane before its shell reads input can be lost (seen on Windows).
    /// </summary>
    private static async Task<string> MarkAsync(AppRun run, int paneId)
    {
        string id = paneId.ToString();
        string text = "";
        // A word of this call's own after the value: an earlier mark in the pane's output doesn't count.
        string nonce = Guid.NewGuid().ToString("N")[..8];
        var pattern = new Regex(@"mark-(\w*)-" + nonce);
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            await run.CliAsync("send-text", "--no-paste", "--pane-id", id, $"echo mark-$PROFILE_MARK-{nonce}\r");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5_000)
            {
                // The typed line has "$PROFILE_MARK" where the output has its value: only the output matches.
                text = await run.CliAsync("get-text", "--pane-id", id);
                if (pattern.Match(text) is { Success: true } m) return m.Groups[1].Value;
                await Task.Delay(150);
            }
            // the shell wasn't reading yet: once more
        }
        throw new TimeoutException($"pane {id} never echoed its mark; last:\n{text}\nlog:\n{run.Output}");
    }

    [Test]
    public async Task Tabs_and_splits_open_with_a_profile()
    {
        // Arrange: a tab with alpha, a split right with beta, a split down with alpha from the palette, the + button's
        // menu, and a tab with beta picked from the list NewTabWithProfile shows without a name.
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = Config(alphaDir),
            Script = $"""
                shot:plain.bmp
                action:NewTabWithProfile({Alpha})
                sleep:600
                shot:alpha-tab.bmp
                action:SplitHorizontalWithProfile({Beta})
                sleep:600
                action:ActivateCommandPalette
                type:Split Down: {Alpha}
                sleep:200
                key:enter
                sleep:600
                menutab:+
                sleep:400
                shot:plus-menu.bmp
                key:escape
                sleep:200
                action:NewTabWithProfile
                sleep:300
                type:{Beta}
                sleep:200
                key:enter
                sleep:600
                wait-file:done
                close-window
                """,
        });

        // Act
        var panes = await run.WaitForPanesAsync(p => p.Length == 5 && p.Tabs() == 3);
        var split = panes.Where(p => p.Int("tab_index") == 1).OrderBy(p => p.Int("pane_id")).ToArray();
        var first = panes.Single(p => p.Int("tab_index") == 0);
        var last = panes.Single(p => p.Int("tab_index") == 2);

        // Assert: each pane runs its profile, with its variable; the alpha tab starts in alpha's folder and the splits
        // where the pane they split from is.
        await Assert.That(await MarkAsync(run, first.Int("pane_id"))).IsEqualTo("");
        await Assert.That(split.Length).IsEqualTo(3);
        await Assert.That(await MarkAsync(run, split[0].Int("pane_id"))).IsEqualTo("alpha");
        await Assert.That(await MarkAsync(run, split[1].Int("pane_id"))).IsEqualTo("beta");
        await Assert.That(await MarkAsync(run, split[2].Int("pane_id"))).IsEqualTo("alpha");
        await Assert.That(await MarkAsync(run, last.Int("pane_id"))).IsEqualTo("beta");
        // Read again now that every shell has answered: current_path is the foreground process's directory, and in the
        // list from when the panes appeared that can still be the spawn helper (macOS), in erikterm's own.
        var now = await run.PanesAsync();
        foreach (var p in split.Select(s => now.Single(x => x.Int("pane_id") == s.Int("pane_id"))))
            await Assert.That(Platform.SamePath(p.Str("current_path"), alphaDir)).IsTrue().Because(p.ToString());
        // Right of the first, then below the second.
        await Assert.That(split[1].Int("left")).IsGreaterThan(0);
        await Assert.That(split[1].Int("top")).IsEqualTo(0);
        await Assert.That(split[2].Int("left")).IsEqualTo(split[1].Int("left"));
        await Assert.That(split[2].Int("top")).IsGreaterThan(0);

        var plain = await Checks.RenderedAsync(run, "plain.bmp");
        var alphaTab = await Checks.RenderedAsync(run, "alpha-tab.bmp");
        await Checks.DifferAsync(plain, alphaTab, 0.2, because: "the alpha pane in its own colors (Tokyo Night)");
        var menu = await Checks.RenderedAsync(run, "plus-menu.bmp");
        await Checks.DifferAsync(alphaTab, menu, because: "the + button's profile menu");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Switch_pane_to_another_profile_asks_while_a_program_runs()
    {
        // Arrange: default_profile names no profile, so the pane runs default_prog; it switches to beta at once (only
        // the shell runs), then to alpha while sleep runs: Escape keeps the pane, Enter switches; Restart Pane keeps alpha.
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = Config(alphaDir, "window_close_confirmation = \"AlwaysPrompt\"\ndefault_profile = \"missing-profile\""),
            Script = $"""
                wait-file:ready
                action:SwitchPaneProfile({Beta})
                sleep:600
                wait-file:busy
                action:SwitchPaneProfile({Alpha})
                sleep:600
                shot:switch-prompt.bmp
                key:escape
                sleep:300
                wait-file:kept
                action:SwitchPaneProfile({Alpha})
                sleep:600
                key:enter
                sleep:600
                wait-file:switched
                action:RestartPane
                sleep:600
                wait-file:done
                close-window
                """,
        });
        var pane = (await run.WaitForPanesAsync(p => p.Length == 1)).Single();
        int id = pane.Int("pane_id");
        string mark = await MarkAsync(run, id);
        run.Release("ready");

        // Act / Assert 1: at once, in place, after a line that says so.
        string text = await run.WaitForTextAsync($"switched to {Beta}", ["--pane-id", id.ToString()]);
        await Assert.That(mark).IsEqualTo("");
        await Assert.That(text).Contains("mark--"); // the output from before the switch stays
        await Assert.That(await MarkAsync(run, id)).IsEqualTo("beta");
        var panes = await run.PanesAsync();
        await Assert.That(panes.Single().Int("pane_id")).IsEqualTo(id);

        // Act / Assert 2: with sleep running the close prompt asks; Escape keeps sleep and beta.
        await run.CliAsync("send-text", "--no-paste", "--pane-id", id.ToString(), "sleep 600\r");
        await run.WaitForPanesAsync(p => p[0].Str("foreground_process_name") == "sleep");
        run.Release("busy");
        await Checks.RenderedAsync(run, "switch-prompt.bmp");
        text = await run.CliAsync("get-text", "--pane-id", id.ToString());
        await Assert.That(text).DoesNotContain($"switched to {Alpha}");
        await Assert.That((await run.PanesAsync())[0].Str("foreground_process_name")).IsEqualTo("sleep");

        // Act / Assert 3: Enter switches; alpha starts in the pane's folder, not in its own.
        run.Release("kept");
        await run.WaitForTextAsync($"switched to {Alpha}", ["--pane-id", id.ToString()]);
        await Assert.That(await MarkAsync(run, id)).IsEqualTo("alpha");
        pane = (await run.WaitForPanesAsync(p => p[0].Str("foreground_process_name") != "sleep")).Single();
        await Assert.That(Platform.SamePath(pane.Str("current_path"), Path.Combine(dir, "cwd"))).IsTrue().Because(pane.ToString());

        // Act / Assert 4: Restart Pane starts alpha again (a new shell, with alpha's variable).
        int pid = pane.Int("pid");
        run.Release("switched");
        await run.WaitForPanesAsync(p => p[0].Int("pid") != pid);
        await Assert.That(await MarkAsync(run, id)).IsEqualTo("alpha");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task The_profile_argument_comes_before_the_default_profile()
    {
        // Arrange: default_profile alpha, started with --profile beta; a new tab and a split then run alpha.
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = Config(alphaDir, $"default_profile = \"{Alpha}\""),
            Args = ["--profile", Beta],
            Script = """
                action:SpawnTab
                sleep:600
                action:SplitHorizontal
                sleep:600
                wait-file:done
                close-window
                """,
        });

        // Act
        var panes = await run.WaitForPanesAsync(p => p.Length == 3 && p.Tabs() == 2);
        var first = panes.Single(p => p.Int("tab_index") == 0);
        var second = panes.Where(p => p.Int("tab_index") == 1).ToArray();

        // Assert
        await Assert.That(await MarkAsync(run, first.Int("pane_id"))).IsEqualTo("beta");
        foreach (var p in second)
        {
            int id = p.Int("pane_id");
            await Assert.That(await MarkAsync(run, id)).IsEqualTo("alpha");
            // Read again now that alpha's shell has answered: current_path is the foreground process's directory, and
            // in the list from when the pane appeared that can still be the spawn helper (macOS), in erikterm's own.
            var pane = (await run.PanesAsync()).Single(x => x.Int("pane_id") == id);
            await Assert.That(Platform.SamePath(pane.Str("current_path"), alphaDir)).IsTrue().Because(pane.ToString());
        }
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task An_unknown_profile_argument_stops_the_start()
    {
        // Arrange
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = Config(alphaDir),
            Args = ["--profile", "no-such-profile"],
        });

        // Act
        int code = await run.WaitForExitAsync();

        // Assert: said in the terminal that asked, with the profiles there are.
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(run.Output).Contains("--profile no-such-profile: no such profile");
        await Assert.That(run.Output).Contains(Alpha);
    }

    [Test]
    [Arguments("--layout", "duo")]
    [Arguments("-e", "sh")]
    public async Task The_profile_argument_takes_no_other_thing_to_open(string other, string value)
    {
        // Arrange
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario { Directory = dir, Config = Config(alphaDir), Args = ["--profile", Beta, other, value] });

        // Act
        int code = await run.WaitForExitAsync();

        // Assert
        await Assert.That(code).IsEqualTo(2);
        await Assert.That(run.Output).Contains("--profile can't be used with -e or --layout");
    }

    [Test]
    public async Task A_restored_session_brings_back_the_panes_profile()
    {
        // Arrange: a first run with a second tab running alpha, saved on close.
        var (dir, alphaDir) = NewDirectory();
        string config = Config(alphaDir, "restore_session = true");
        await using (var first = AppRun.Start(new Scenario
        {
            Directory = dir,
            KeepDirectory = true,
            Restore = true,
            Config = config,
            Script = $"""
                action:NewTabWithProfile({Alpha})
                sleep:600
                wait-file:saved
                close-window
                """,
        }))
        {
            var panes = await first.WaitForPanesAsync(p => p.Length == 2);
            await Assert.That(await MarkAsync(first, panes.Single(p => p.Int("tab_index") == 1).Int("pane_id"))).IsEqualTo("alpha");
            string session = AppRun.SessionFileOf(dir);
            await Wait.UntilAsync(() => File.Exists(session) && File.ReadAllText(session).Contains(Alpha, StringComparison.Ordinal), "the session saved the profile");
            first.Release("saved");
            await Checks.CleanExitAsync(first);
        }

        // Act: the second run restores it, and --profile adds a beta tab after the restored ones.
        await using var second = AppRun.Start(new Scenario
        {
            Directory = dir,
            Restore = true,
            Config = config,
            Args = ["--profile", Beta],
            Script = "wait-file:checked\nclose-window",
        });
        var restored = await second.WaitForPanesAsync(p => p.Length == 3 && p.Tabs() == 3);

        // Assert
        await Assert.That(await MarkAsync(second, restored.Single(p => p.Int("tab_index") == 0).Int("pane_id"))).IsEqualTo("");
        await Assert.That(await MarkAsync(second, restored.Single(p => p.Int("tab_index") == 1).Int("pane_id"))).IsEqualTo("alpha");
        await Assert.That(await MarkAsync(second, restored.Single(p => p.Int("tab_index") == 2).Int("pane_id"))).IsEqualTo("beta");
        second.Release("checked");
        await Checks.CleanExitAsync(second);
    }

    [Test]
    public async Task A_layout_opens_its_panes_with_their_profiles_and_saves_them()
    {
        // Arrange: a layout of an alpha pane (the name in another case) and one whose profile is gone; in a repository,
        // so Save Tab as Layout… has a project to save it for.
        var (dir, alphaDir) = NewDirectory();
        string project = Path.Combine(dir, "proj");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        Directory.CreateDirectory(Path.Combine(dir, "layouts"));
        await File.WriteAllTextAsync(Path.Combine(dir, "layouts", "duo.toml"), $"""
            title = "duo"
            [layout]
            split = "horizontal"
            [layout.first]
            profile = "{Alpha.ToUpperInvariant()}"
            [layout.second]
            profile = "gone-profile"
            """);
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = project,
            Config = Config(alphaDir),
            Args = ["--layout", "duo"],
            Script = """
                wait-file:checked
                action:SaveLayout
                sleep:300
                key:enter
                sleep:300
                key:enter
                sleep:500
                wait-file:done
                close-window
                """,
        });

        // Act
        var panes = (await run.WaitForPanesAsync(p => p.Length == 2)).OrderBy(p => p.Int("pane_id")).ToArray();

        // Assert: alpha in the first pane, the default shell in the second.
        await Assert.That(await MarkAsync(run, panes[0].Int("pane_id"))).IsEqualTo("alpha");
        await Assert.That(await MarkAsync(run, panes[1].Int("pane_id"))).IsEqualTo("");
        run.Release("checked");
        // Saved again, the alpha pane keeps its profile by its own name.
        string layouts = Path.Combine(dir, "layouts");
        string Saved() => string.Join("\n", Directory.GetFiles(layouts, "*.toml").Select(File.ReadAllText));
        await Wait.UntilAsync(() => Saved().Contains($"profile = \"{Alpha}\"", StringComparison.Ordinal), "the saved layout names the profile");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_second_launch_with_a_profile_opens_a_window_of_the_running_instance()
    {
        // Arrange: a running erikterm with single_instance.
        var (dir, alphaDir) = NewDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = Config(alphaDir, "single_instance = true"),
            Script = "wait-file:checked\nclose-window\nsleep:500\nclose-window",
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        var start = new System.Diagnostics.ProcessStartInfo(AppRun.Executable)
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string a in new[] { "--config-file", Path.Combine(dir, "erikterm.toml"), "--profile", Beta }) start.ArgumentList.Add(a);
        start.Environment.Clear();
        foreach (var (k, v) in AppRun.PrivateEnvironment(dir)) start.Environment[k] = v;

        // Act
        using var second = System.Diagnostics.Process.Start(start)!;
        string stderr = await second.StandardError.ReadToEndAsync();
        await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        var panes = await run.WaitForPanesAsync(p => p.Length == 2);

        // Assert: handed over; the new window runs beta.
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(stderr);
        await Assert.That(panes.Windows()).IsEqualTo(2);
        var opened = panes.OrderBy(p => p.Int("window_id")).Last();
        await Assert.That(await MarkAsync(run, opened.Int("pane_id"))).IsEqualTo("beta");
        run.Release("checked");
        await Checks.CleanExitAsync(run);
    }
}
