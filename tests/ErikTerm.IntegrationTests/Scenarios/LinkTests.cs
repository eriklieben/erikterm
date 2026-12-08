namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Where Ctrl+click sends an OSC 8 hyperlink: <c>erikterm:worktrees</c> opens the worktree list inside erikterm, a
/// local <c>file:</c> link opens in the editor, and a link to a program is never handed to the system opener (a
/// stand-in here, like the editor).
/// </summary>
public class LinkTests
{
    /// <summary>A printf command line that prints <paramref name="text"/> as an OSC 8 link to <paramref name="uri"/>.</summary>
    private static string PrintLink(string uri, string text) =>
        $"clear; printf '\\033]8;;{uri.Replace("%", "%%")}\\033\\\\{text}\\033]8;;\\033\\\\ end of link\\n'";

    [Test]
    public async Task Ctrl_click_on_an_erikterm_worktrees_link_opens_the_worktree_list()
    {
        // Arrange: a repository pane that prints the link the prompt puts on its worktree segment.
        string dir = AppRun.NewDirectory();
        var repo = GitRepo.Simple(Path.Combine(dir, "repo"));
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = repo.Path,
            Script = """
                wait-file:printed
                sleep:300
                shot:printed.bmp
                mouse:2,0
                ctrl:1
                sleep:500
                shot:hover.bmp
                cellclick:2,0
                ctrl:0
                sleep:2500
                shot:list.bmp
                key:escape
                sleep:600
                shot:closed.bmp
                wait-file:done
                close-window
                """,
        });

        // Act
        await run.TypeAsync(PrintLink("erikterm:worktrees", "worktrees"));
        await run.WaitForTextAsync("end of link");
        run.Release("printed");

        // Assert: the hint, then the list over the window, gone again after Escape; nothing reached the opener.
        var printed = await Checks.RenderedAsync(run, "printed.bmp");
        var hover = await Checks.RenderedAsync(run, "hover.bmp");
        var list = await Checks.RenderedAsync(run, "list.bmp");
        var closed = await Checks.RenderedAsync(run, "closed.bmp");
        await Checks.DifferAsync(printed, hover, 0.0002, "the hovered link and its hint");
        await Checks.DifferAsync(hover, list, 0.05, "the worktree list");
        await Checks.DifferAsync(list, closed, 0.05, "the list closed");
        await Assert.That(run.Calls.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal))).IsFalse();
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Ctrl_click_on_a_file_link_opens_the_editor_at_its_line()
    {
        // Arrange: editor_open = "split" runs $VISUAL (a stand-in) in a split.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "editor_open = \"split\"",
            Script = """
                wait-file:printed
                mouse:2,0
                ctrl:1
                sleep:400
                cellclick:2,0
                ctrl:0
                sleep:1200
                wait-file:done
                close-window
                """,
        });
        string file = Path.Combine(run.Directory, "cwd", "global.json");
        File.WriteAllText(file, "{\n  \"sdk\": {\n    \"version\": \"10.0.100\"\n  }\n}\n");

        // Act
        await run.TypeAsync(PrintLink(FileUri(file) + "#L3", "global.json"));
        await run.WaitForTextAsync("end of link");
        run.Release("printed");
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith("editor", StringComparison.Ordinal)), "the editor started");

        // Assert: the editor got the file and the line; the system opener never ran.
        string call = run.Calls.First(c => c.StartsWith("editor", StringComparison.Ordinal));
        await Assert.That(call).Contains("global.json");
        await Assert.That(call).Contains("3");
        await Assert.That(run.Calls.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal))).IsFalse();
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Ctrl_click_on_a_file_link_to_a_program_never_runs_it()
    {
        // Arrange: editor_open = "system" hands files to the opener, which would run a program.
        await using var run = AppRun.Start(new Scenario
        {
            Config = "editor_open = \"system\"",
            Script = """
                wait-file:program
                mouse:2,0
                ctrl:1
                sleep:400
                cellclick:2,0
                ctrl:0
                sleep:800
                wait-file:notes
                mouse:2,0
                ctrl:1
                sleep:400
                cellclick:2,0
                ctrl:0
                sleep:800
                wait-file:done
                close-window
                """,
        });
        string cwd = Path.Combine(run.Directory, "cwd");
        string program = Path.Combine(cwd, OperatingSystem.IsWindows() ? "tool.bat" : "tool");
        File.WriteAllText(program, OperatingSystem.IsWindows() ? "@echo off\r\n" : "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string notes = Path.Combine(cwd, "notes.txt");
        File.WriteAllText(notes, "notes\n");

        // Act: the program first, then a plain file.
        await run.TypeAsync(PrintLink(FileUri(program), "program"));
        await run.WaitForTextAsync("end of link");
        run.Release("program");
        await Task.Delay(2000);
        string[] afterProgram = run.Calls;
        await run.TypeAsync(PrintLink(FileUri(notes), "notesfile"));
        await run.WaitForTextAsync("notesfile");
        run.Release("notes");
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal)), "the opener started for the text file");

        // Assert: only the text file reached the opener.
        await Assert.That(afterProgram.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal))).IsFalse();
        string[] opened = run.Calls.Where(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal)).ToArray();
        await Assert.That(opened.Length).IsEqualTo(1);
        await Assert.That(opened[0]).Contains("notes.txt");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    /// <summary>A file: URL for a local path (Windows: file:///C:/…), percent-encoded.</summary>
    private static string FileUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;
}
