namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>Project layouts: Save Tab as Layout…, Open Layout… and erikterm --layout (WindowFeatures/WindowLayouts.cs).</summary>
public class ProjectLayoutTests
{
    /// <summary>A run directory whose panes start in proj/, a git repository with a frontend/ folder.</summary>
    private static (string Dir, string Project) ProjectDirectory()
    {
        string dir = AppRun.NewDirectory();
        string project = Path.Combine(dir, "proj");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        Directory.CreateDirectory(Path.Combine(project, "frontend"));
        return (dir, project);
    }

    private static bool InFrontend(System.Text.Json.JsonElement pane, string project) =>
        Platform.SamePath(pane.Str("current_path"), Path.Combine(project, "frontend"));

    [Test]
    public async Task A_three_pane_tab_is_saved_as_a_layout_and_opened_again()
    {
        // Arrange: claude | (sleep in frontend / a shell), in a repository.
        var (dir, project) = ProjectDirectory();
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = project,
            Script = """
                action:SplitHorizontal
                sleep:500
                action:SplitVertical
                sleep:500
                wait-file:running
                action:SaveLayout
                sleep:300
                shot:name.bmp
                key:enter
                sleep:300
                shot:folders.bmp
                key:enter
                sleep:500
                wait-file:saved
                action:OpenLayout
                sleep:300
                shot:picker.bmp
                key:enter
                sleep:1500
                shot:opened.bmp
                wait-file:opened
                close-window
                """,
        });
        var panes = await run.WaitForPanesAsync(p => p.Length == 3);
        string[] ids = panes.Select(p => p.Int("pane_id")).Order().Select(id => id.ToString()).ToArray();
        // Type only once each shell shows its prompt: Git for Windows' sh drops what arrives while it starts ("$ laude").
        foreach (string id in ids) await run.WaitForTextAsync("$", ["--pane-id", id]);
        await run.CliAsync("send-text", "--no-paste", "--pane-id", ids[0], "claude\r");
        await run.CliAsync("send-text", "--no-paste", "--pane-id", ids[1], "cd frontend\r");
        await run.CliAsync("send-text", "--no-paste", "--pane-id", ids[1], "sleep 600\r");
        await run.WaitForTextAsync("fake agent in", ["--pane-id", ids[0]]);
        await run.WaitForPanesAsync(p => p.Any(x => Platform.SamePath(x.Str("current_path"), Path.Combine(project, "frontend"))));
        await Task.Delay(1000); // the agent reports itself, sleep is in the foreground
        run.Release("running");

        // Act: saved as "proj" (the repository's name), relative to the project; then opened from the picker.
        string file = await run.WaitForFileAsync(Path.Combine("layouts", "proj.toml"));
        string text = await File.ReadAllTextAsync(file);
        run.Release("saved");
        // Each pane's folder is known once its program runs there (macOS: after the spawn helper execs it).
        var opened = await run.WaitForPanesAsync(p => p.Length == 6 && p.Tabs() == 2
            && p.Count(x => x.TabTitle() == "proj" && InFrontend(x, project)) == 1);
        var tab = opened.Where(p => p.TabTitle() == "proj").ToArray();
        // The commands start as the panes' own programs (Windows: cmd /c, then the stand-in): give them time to run.
        await Wait.UntilAsync(() => run.Calls.Count(c => c == "claude") >= 2, "the layout's claude started");

        // Assert: the file has the tree, the folders relative to the project and each pane's command; the agent starts fresh.
        await Assert.That(text).Contains("relative = true");
        await Assert.That(text).Contains("[layout.second.second]");
        await Assert.That(text).Contains("split = \"vertical\"");
        await Assert.That(text).Contains("command = \"claude\"").Because(text);
        await Assert.That(text).Contains("cwd = \"frontend\"").Because(text);
        await Assert.That(text).Contains("sleep").Because(text);
        await Assert.That(tab.Length).IsEqualTo(3).Because(string.Join("\n", opened.Select(p => p.ToString())));
        await Assert.That(tab.Count(p => InFrontend(p, project))).IsEqualTo(1);
        await Assert.That(run.Calls.Count(c => c == "claude")).IsEqualTo(2).Because(string.Join("\n", run.Calls));
        var name = await Checks.RenderedAsync(run, "name.bmp");
        var folders = await Checks.RenderedAsync(run, "folders.bmp");
        await Checks.DifferAsync(name, folders, because: "the name prompt gives way to the folder choice");
        run.Release("opened");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task The_layout_argument_opens_a_window_with_the_layout()
    {
        // Arrange: a layout file written by hand, fixed folders.
        var (dir, project) = ProjectDirectory();
        Directory.CreateDirectory(Path.Combine(dir, "layouts"));
        await File.WriteAllTextAsync(Path.Combine(dir, "layouts", "two.toml"), $"""
            title = "two"
            [layout]
            split = "horizontal"
            ratio = 0.7
            [layout.first]
            cwd = {Platform.Toml(project)}
            command = "claude --model haiku"
            [layout.second]
            cwd = {Platform.Toml(Path.Combine(project, "frontend"))}
            """);
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Args = ["--layout", "two"],
            Script = "sleep:1000\nshot:two.bmp\nwait-file:checked\nclose-window",
        });

        // Act
        // macOS: a pane's folder is erikterm's own until the spawn helper execs its program, so wait for the folder itself.
        var panes = await run.WaitForPanesAsync(p => p.Length == 2 && p.Count(x => InFrontend(x, project)) == 1);
        await Wait.UntilAsync(() => run.Calls.Contains("claude [--model] [haiku]"), "the layout's command ran");

        // Assert: one tab, the two panes in their folders, the first running the command.
        await Assert.That(panes.Tabs()).IsEqualTo(1);
        await Assert.That(panes.All(p => p.TabTitle() == "two")).IsTrue();
        await Assert.That(panes.Count(p => InFrontend(p, project))).IsEqualTo(1);
        await Assert.That(panes.Max(p => p.Cols())).IsGreaterThan(panes.Min(p => p.Cols()));
        await run.WaitForFileAsync("two.bmp");
        await Assert.That(run.Calls).Contains("claude [--model] [haiku]");
        run.Release("checked");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_second_launch_with_a_layout_opens_it_as_a_tab_of_the_running_instance()
    {
        // Arrange: a running erikterm with single_instance, and a relative layout.
        var (dir, project) = ProjectDirectory();
        Directory.CreateDirectory(Path.Combine(dir, "layouts"));
        await File.WriteAllTextAsync(Path.Combine(dir, "layouts", "web.toml"),
            "relative = true\n[layout]\nsplit = \"vertical\"\n[layout.first]\ncwd = \"frontend\"\n[layout.second]\ncwd = \".\"\ncommand = \"claude\"\n");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Config = "single_instance = true",
            Script = "wait-file:checked\nclose-window",
        });
        await run.WaitForPanesAsync(p => p.Length == 1);
        var start = new System.Diagnostics.ProcessStartInfo(AppRun.Executable)
        {
            WorkingDirectory = project, // relative folders: this repository
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string a in new[] { "--config-file", Path.Combine(dir, "erikterm.toml"), "--layout", "web" }) start.ArgumentList.Add(a);
        start.Environment.Clear();
        foreach (var (k, v) in AppRun.PrivateEnvironment(dir)) start.Environment[k] = v;

        // Act
        using var second = System.Diagnostics.Process.Start(start)!;
        string stderr = await second.StandardError.ReadToEndAsync();
        await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        var panes = await run.WaitForPanesAsync(p => p.Length == 3 && p.Count(x => InFrontend(x, project)) == 1);

        // Assert: the launch was handed over; the layout is a new tab of the running window, in the repository.
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(stderr);
        await Assert.That(stderr).Contains("opened layout web in window");
        await Assert.That(panes.Windows()).IsEqualTo(1);
        await Assert.That(panes.Tabs()).IsEqualTo(2);
        var tab = panes.Where(p => p.Bool("tab_active")).ToArray();
        await Assert.That(tab.Length).IsEqualTo(2);
        await Assert.That(tab.Count(p => InFrontend(p, project))).IsEqualTo(1);
        run.Release("checked");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_broken_layout_is_reported_and_nothing_opens()
    {
        // Arrange
        var (dir, _) = ProjectDirectory();
        Directory.CreateDirectory(Path.Combine(dir, "layouts"));
        await File.WriteAllTextAsync(Path.Combine(dir, "layouts", "bad.toml"), "[layout]\nsplit = \"sideways\"\n[layout.first]\n[layout.second]\n");
        await using var run = AppRun.Start(new Scenario { Directory = dir, Args = ["--layout", "bad"] });

        // Act
        int code = await run.WaitForExitAsync();

        // Assert
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(run.Output).Contains("--layout bad:");
        await Assert.That(run.Output).Contains("line 2: layout.split must be");
    }
}
