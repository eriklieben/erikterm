namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Where Ctrl+click sends an OSC 8 hyperlink: a local <c>file:</c> link opens in the editor, and a link to a program
/// is never handed to the system opener (a stand-in here, like the editor).
/// </summary>
public class LinkTests
{
    /// <summary>A printf command line that prints <paramref name="text"/> as an OSC 8 link to <paramref name="uri"/>.</summary>
    private static string PrintLink(string uri, string text) =>
        $"clear; printf '\\033]8;;{uri.Replace("%", "%%")}\\033\\\\{text}\\033]8;;\\033\\\\ end of link\\n'";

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
                wait-file:quick
                action:QuickSelect
                sleep:400
                key:a
                sleep:400
                action:QuickSelect
                sleep:400
                ckey:a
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

        // Quick select: a label copies the link; Ctrl+label opens it like a click (the editor again).
        run.Release("quick");
        await Wait.UntilAsync(() => run.Calls.Count(c => c.StartsWith("editor", StringComparison.Ordinal)) >= 2, "the editor started from quick select");

        // Assert: the editor got the file and the line; the system opener never ran.
        string call = run.Calls.First(c => c.StartsWith("editor", StringComparison.Ordinal));
        await Assert.That(call).Contains("global.json");
        await Assert.That(call).Contains("3");
        await Assert.That(run.Calls.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal))).IsFalse();
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Ctrl_click_on_an_image_opens_the_systems_app_and_not_the_editor()
    {
        // Arrange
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
                sleep:800
                wait-file:done
                close-window
                """,
        });
        string image = Path.Combine(run.Directory, "cwd", "shot.png");
        File.WriteAllBytes(image, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]);

        // Act
        await run.TypeAsync(PrintLink(FileUri(image), "shot.png"));
        await run.WaitForTextAsync("end of link");
        run.Release("printed");
        await Wait.UntilAsync(() => run.Calls.Any(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal)), "the opener started for the image");

        // Assert
        await Assert.That(run.Calls.Single(c => c.StartsWith(Platform.Opener, StringComparison.Ordinal))).Contains("shot.png");
        await Assert.That(run.Calls.Any(c => c.StartsWith("editor", StringComparison.Ordinal))).IsFalse();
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
