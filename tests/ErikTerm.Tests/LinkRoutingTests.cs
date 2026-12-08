using ErikTerm.App;

namespace ErikTerm.Tests;

/// <summary>Where a clicked hyperlink goes: erikterm: verbs, local and remote file: links, the system opener.</summary>
public class LinkRoutingTests
{
    private static bool LocalOnly(string host) => host is "" or "localhost" or "mybox";

    [Test]
    [Arguments("erikterm:worktrees", "Internal")]
    [Arguments("ERIKTERM:worktrees", "Internal")]
    [Arguments("erikterm:settings", "InternalUnknown")]
    [Arguments("erikterm:SendString?text=rm", "InternalUnknown")]
    [Arguments("erikterm://worktrees", "InternalUnknown")]
    [Arguments("file:///home/me/global.json", "LocalFile")]
    [Arguments("file://localhost/home/me/global.json", "LocalFile")]
    [Arguments("file://mybox/home/me/global.json", "LocalFile")]
    [Arguments("file://elsewhere/home/me/global.json", "RemoteFile")]
    [Arguments("file:relative/path", "Refused")]
    [Arguments("https://github.com/erikterm/erikterm", "System")]
    [Arguments("www.example.com", "System")]
    [Arguments("mailto:someone@example.com", "System")]
    [Arguments("javascript:alert(1)", "Refused")]
    [Arguments("vscode://file/x", "Refused")]
    public async Task Links_are_routed_by_scheme_and_host(string uri, string expected)
    {
        // Arrange
        var kind = Enum.Parse<LinkRouteKind>(expected);

        // Act
        var route = LinkRoute.Of(uri, LocalOnly, windows: false);

        // Assert
        await Assert.That(route.Kind).IsEqualTo(kind);
    }

    [Test]
    [Arguments("erikterm:worktrees")]
    [Arguments("erikterm:anything")]
    public async Task The_system_opener_never_takes_erikterm_links(string uri)
    {
        // Arrange / Act
        string? normalized = LinkOpener.Normalize(uri);
        string? error = LinkOpener.Open(uri);

        // Assert
        await Assert.That(normalized).IsNull();
        await Assert.That(error).IsEqualTo("Not a link erikterm opens");
    }

    // ---- erikterm: verbs --------------------------------------------------------------------------

    [Test]
    public async Task The_worktrees_verb_parses_without_a_path()
    {
        // Arrange / Act
        var link = InternalLink.Parse("erikterm:worktrees");

        // Assert
        await Assert.That(link).IsNotNull();
        await Assert.That(link!.Verb).IsEqualTo(InternalVerb.Worktrees);
        await Assert.That(link.Path).IsNull();
        await Assert.That(link.Label).IsEqualTo("Open worktrees");
        await Assert.That(link.MenuLabel).IsEqualTo("Open Worktrees");
    }

    [Test]
    public async Task The_worktrees_verb_takes_a_percent_encoded_absolute_path()
    {
        // Arrange
        string path = Path.Combine(Path.GetTempPath(), "my repo", "a+b");
        string uri = "erikterm:worktrees?path=" + Uri.EscapeDataString(path);

        // Act
        var link = InternalLink.Parse(uri);

        // Assert
        await Assert.That(link?.Path).IsEqualTo(path);
    }

    [Test]
    [Arguments("erikterm:")]
    [Arguments("erikterm:worktree")]
    [Arguments("erikterm:Worktrees")]
    [Arguments("erikterm:worktrees/")]
    [Arguments("erikterm:worktrees?")]
    [Arguments("erikterm:worktrees?cwd=%2Ftmp")]
    [Arguments("erikterm:worktrees?path=relative")]
    [Arguments("erikterm:worktrees?path=")]
    [Arguments("erikterm:worktrees?path=%2Fa&path=%2Fb")]
    [Arguments("erikterm:worktrees?path=%2Fa&run=x")]
    [Arguments("erikterm:worktrees?path=%2Fa%00b")]
    [Arguments("erikterm:worktrees#top")]
    [Arguments("erikterm:worktrees\n")]
    [Arguments("erikterm:SendString?text=ls")]
    [Arguments("erikterm:NewAgentWorktree")]
    [Arguments("erikterm:CleanUpWorktrees")]
    [Arguments("erikterm://worktrees")]
    [Arguments("erikterms:worktrees")]
    [Arguments("https://erikterm/worktrees")]
    public async Task The_verb_parser_rejects_everything_but_worktrees(string uri)
    {
        // Arrange / Act
        var link = InternalLink.Parse(uri);

        // Assert
        await Assert.That(link).IsNull();
    }

    [Test]
    [Arguments("/home/me/repo", "/home/me/repo", "/home/me/repo")]
    [Arguments("/home/me/repo", "/home/me/repo/src/app", "/home/me/repo")]
    [Arguments("/home/me/repo/", "/home/me/repo", "/home/me/repo")]
    [Arguments("/home/me/other", "/home/me/repo", null)]
    [Arguments("/home/me/repo/src", "/home/me/repo", null)]
    [Arguments("/home/me/re", "/home/me/repo", null)]
    [Arguments("/home/me/repo/../../../etc", "/home/me/repo", null)]
    [Arguments("relative", "/home/me/repo", null)]
    public async Task A_link_path_counts_only_when_the_pane_is_inside_it(string path, string cwd, string? expected)
    {
        // Arrange: Unix paths (the check is the same on Windows with its own separators).
        if (OperatingSystem.IsWindows()) return;

        // Act
        string? dir = InternalLink.DirectoryFor(path, cwd, windows: false);

        // Assert
        await Assert.That(dir?.TrimEnd('/')).IsEqualTo(expected);
    }

    // ---- file: URLs -------------------------------------------------------------------------------

    [Test]
    [Arguments("file:///home/me/a%20b/global.json", false, "/home/me/a b/global.json")]
    [Arguments("file://localhost/home/me/%C3%A9t%C3%A9.txt", false, "/home/me/été.txt")]
    [Arguments("file:/home/me/x.cs", false, "/home/me/x.cs")]
    [Arguments("file:///C:/src/app/Program.cs", true, "C:/src/app/Program.cs")]
    [Arguments("file:///c%3A/src/My%20App/a.cs", true, "c:/src/My App/a.cs")]
    [Arguments("FILE:///C:/x.cs", true, "C:/x.cs")]
    [Arguments("file:///C:/src/a.cs", false, "/C:/src/a.cs")]
    [Arguments("file:///home/me/a.cs?query=1", false, "/home/me/a.cs")]
    public async Task File_urls_decode_to_local_paths(string uri, bool windows, string expected)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows);

        // Assert
        await Assert.That(url?.Path).IsEqualTo(expected);
        await Assert.That(url!.Local).IsTrue();
    }

    [Test]
    [Arguments("file://server/share/a.txt", "server")]
    [Arguments("file://evil.example.com/etc/passwd", "evil.example.com")]
    public async Task File_urls_on_another_computer_are_not_local(string uri, string host)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: false);

        // Assert
        await Assert.That(url!.Local).IsFalse();
        await Assert.That(url.Host).IsEqualTo(host);
    }

    [Test]
    [Arguments("file://host")]
    [Arguments("file:relative.txt")]
    [Arguments("file:///a%00b")]
    [Arguments("file:///a%0Ab")]
    [Arguments("http:///a")]
    public async Task Malformed_file_urls_are_rejected(string uri)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: false);

        // Assert
        await Assert.That(url).IsNull();
    }

    [Test]
    [Arguments("file:///src/a.cs#L12", 12, 0)]
    [Arguments("file:///src/a.cs#L12C5", 12, 5)]
    [Arguments("file:///src/a.cs#l7", 7, 0)]
    [Arguments("file:///src/a.cs#12", 12, 0)]
    [Arguments("file:///src/a.cs#12:4", 12, 4)]
    [Arguments("file:///src/a.cs#L12-L20", 12, 0)]
    [Arguments("file:///src/a.cs#readme", 0, 0)]
    [Arguments("file:///src/a.cs#L99999999999", 0, 0)]
    [Arguments("file:///src/a.cs", 0, 0)]
    public async Task The_fragment_gives_the_line_and_column(string uri, int line, int col)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: false)!;

        // Assert
        await Assert.That(url.Line).IsEqualTo(line);
        await Assert.That(url.Column).IsEqualTo(col);
        await Assert.That(url.Path).IsEqualTo("/src/a.cs");
    }

    [Test]
    [Arguments("file:///src/a.cs:12", "/src/a.cs", 12, 0)]
    [Arguments("file:///src/a.cs:12:5", "/src/a.cs", 12, 5)]
    [Arguments("file:///src/a.cs:12#L3", "/src/a.cs", 3, 0)]
    [Arguments("file:///src/a.cs#L3", "/src/a.cs", 3, 0)]
    [Arguments("file:///src/b.cs:12", null, 0, 0)]
    public async Task A_line_suffix_on_the_path_is_used_when_the_file_has_none(string uri, string? path, int line, int col)
    {
        // Arrange
        var url = FileUrl.Parse(uri, LocalOnly, windows: false)!;

        // Act
        var at = url.Resolve(p => p == "/src/a.cs");

        // Assert
        await Assert.That(at?.Path).IsEqualTo(path);
        await Assert.That(at?.Line ?? 0).IsEqualTo(line);
        await Assert.That(at?.Column ?? 0).IsEqualTo(col);
    }

    [Test]
    public async Task A_file_whose_name_ends_in_a_number_opens_as_itself()
    {
        // Arrange
        var url = FileUrl.Parse("file:///logs/build:12", LocalOnly, windows: false)!;

        // Act
        var at = url.Resolve(p => p == "/logs/build:12");

        // Assert
        await Assert.That(at?.Path).IsEqualTo("/logs/build:12");
        await Assert.That(at?.Line).IsEqualTo(0);
    }

    // ---- Programs are never opened ---------------------------------------------------------------

    [Test]
    [Arguments("C:/Users/me/Downloads/setup.exe", "Windows", false, true)]
    [Arguments("C:/x/run.BAT", "Windows", false, true)]
    [Arguments("C:/x/run.cmd", "Windows", false, true)]
    [Arguments("C:/x/profile.ps1", "Windows", false, true)]
    [Arguments("C:/x/old.com", "Windows", false, true)]
    [Arguments("C:/x/screen.scr", "Windows", false, true)]
    [Arguments("C:/x/install.msi", "Windows", false, true)]
    [Arguments("C:/x/Shortcut.lnk", "Windows", false, true)]
    [Arguments("C:/x/script.vbs", "Windows", false, true)]
    [Arguments("C:/x/page.hta", "Windows", false, true)]
    [Arguments("C:/x/setup.exe.", "Windows", false, true)]
    [Arguments("C:/x/setup.exe  ", "Windows", false, true)]
    [Arguments("C:/x/notes.txt:hidden.exe", "Windows", false, true)]
    [Arguments("C:/x/custom.xyz", "Windows", false, true)]
    [Arguments("C:/x/notes.txt", "Windows", true, false)]
    [Arguments("C:/x/global.json", "Windows", false, false)]
    [Arguments("/home/me/bin/tool", "Linux", true, true)]
    [Arguments("/home/me/app.desktop", "Linux", false, true)]
    [Arguments("/home/me/App.AppImage", "Linux", false, true)]
    [Arguments("/home/me/setup.exe", "Linux", false, true)]
    [Arguments("/home/me/global.json", "Linux", false, false)]
    [Arguments("/home/me/run.ps1", "Linux", false, false)]
    [Arguments("/Applications/Evil.app", "MacOS", false, true)]
    [Arguments("/Applications/Evil.app/", "MacOS", false, true)]
    [Arguments("/Users/me/run.command", "MacOS", false, true)]
    [Arguments("/Users/me/bin/tool", "MacOS", true, true)]
    [Arguments("/Users/me/package.json", "MacOS", false, false)]
    public async Task Files_that_run_as_programs_are_recognized_per_platform(string path, string platformName, bool executeBit, bool expected)
    {
        // Arrange: PATHEXT adds .xyz on Windows.
        var platform = Enum.Parse<LinkPlatform>(platformName);

        // Act
        bool runs = ProgramFiles.RunsProgram(path, platform, _ => executeBit, pathExt: ".COM;.EXE;.XYZ");

        // Assert
        await Assert.That(runs).IsEqualTo(expected);
    }

    [Test]
    public async Task The_opener_refuses_file_links_to_programs_and_other_computers()
    {
        // Arrange
        static bool Runs(string p) => p.EndsWith(".exe", StringComparison.Ordinal);

        // Act
        string? program = LinkOpener.Refusal("file:///C:/Users/me/setup.exe", LocalOnly, windows: true, Runs);
        string? remote = LinkOpener.Refusal("file://elsewhere/home/me/a.txt", LocalOnly, windows: false, Runs);
        string? fine = LinkOpener.Refusal("file:///home/me/a.txt", LocalOnly, windows: false, Runs);
        string? web = LinkOpener.Refusal("https://example.com/setup.exe", LocalOnly, windows: false, Runs);

        // Assert
        await Assert.That(program).IsEqualTo("erikterm doesn't run programs from links: setup.exe");
        await Assert.That(remote).IsEqualTo("The file is on another computer (elsewhere)");
        await Assert.That(fine).IsNull();
        await Assert.That(web).IsNull();
    }

    [Test]
    public async Task An_executable_file_on_disk_is_refused_through_its_execute_bit()
    {
        // Arrange
        if (OperatingSystem.IsWindows()) return;
        string dir = Directory.CreateTempSubdirectory("etlinks").FullName;
        try
        {
            string tool = Path.Combine(dir, "tool"), text = Path.Combine(dir, "notes.txt"), link = Path.Combine(dir, "readme.txt");
            File.WriteAllText(tool, "#!/bin/sh\n");
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(text, "hi\n");
            File.CreateSymbolicLink(link, tool);

            // Act
            bool toolRuns = ProgramFiles.RunsProgram(tool);
            bool textRuns = ProgramFiles.RunsProgram(text);
            bool linkRuns = ProgramFiles.RunsProgram(link);
            bool dirRuns = ProgramFiles.RunsProgram(dir);

            // Assert
            await Assert.That(toolRuns).IsTrue();
            await Assert.That(textRuns).IsFalse();
            await Assert.That(linkRuns).IsTrue();
            await Assert.That(dirRuns).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
