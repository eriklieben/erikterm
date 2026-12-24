using ErikTerm.App;

namespace ErikTerm.Tests;

/// <summary>Where a clicked hyperlink goes: local and remote file: links, the system opener, and refused schemes.</summary>
public class LinkRoutingTests
{
    private static bool LocalOnly(string host) => host is "" or "localhost" or "mybox";

    [Test]
    [Arguments("erikterm:worktrees", "Refused")]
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
    public async Task Unknown_schemes_like_erikterm_are_refused_by_the_opener(string uri)
    {
        // Arrange / Act
        string? normalized = LinkOpener.Normalize(uri);
        string? error = LinkOpener.Open(uri);

        // Assert
        await Assert.That(normalized).IsNull();
        await Assert.That(error).IsEqualTo("Not a link erikterm opens");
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
    [Arguments("file:///home/me/100%ZZ.txt", false, "/home/me/100%ZZ.txt")]
    public async Task File_urls_decode_to_local_paths(string uri, bool windows, string expected)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows);

        // Assert
        await Assert.That(url?.Path).IsEqualTo(expected);
        await Assert.That(url!.Local).IsTrue();
    }

    [Test]
    [Arguments("file:///home/me/notes.txt%1b:=os.exit(1)")]   // ESC
    [Arguments("file:///home/me/a%07b")]                      // BEL
    [Arguments("file:///home/me/a%09b")]                      // TAB
    [Arguments("file:///home/me/a%0Ab")]
    [Arguments("file:///home/me/a%0Db")]
    [Arguments("file:///home/me/a%00b")]
    [Arguments("file:///home/me/a%7Fb")]                      // DEL
    [Arguments("file:///home/me/a%C2%9Bb")]                   // C1 CSI (U+009B)
    [Arguments("file:///home/me/a\u001bb")]                   // not percent-encoded
    [Arguments("file://my\u001bbox/home/me/a")]                // in the host
    public async Task A_file_url_with_a_control_character_is_not_a_file_link(string uri)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: false);
        var route = LinkRoute.Of(uri, LocalOnly, windows: false);

        // Assert
        await Assert.That(url).IsNull();
        await Assert.That(route.Kind).IsEqualTo(LinkRouteKind.Refused);
    }

    [Test]
    [Arguments("file:////files.example/share/a.txt")]
    [Arguments("file://///files.example/share/a.txt")]
    [Arguments("file://localhost//files.example/share/a.txt")]
    [Arguments("file://mybox//files.example/share/a.txt")]
    [Arguments("file:///%5C%5Cfiles.example/share/a.txt")]     // \\files.example
    [Arguments("file:///%2F%2Ffiles.example/share/a.txt")]
    [Arguments("file:///%5C%5C%3F%5CC:%5Csrc%5Ca.txt")]        // \\?\C:\src\a.txt
    [Arguments("file:////./pipe/x")]
    [Arguments("file://///?/C:/src/a.txt")]
    [Arguments("file:///%5C%3F%3F%5CC:%5Ca.txt")]              // \??\C:\a.txt
    public async Task On_windows_a_file_url_for_a_network_or_device_path_is_refused(string uri)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: true);
        var route = LinkRoute.Of(uri, LocalOnly, windows: true);
        string? refusal = LinkOpener.Refusal(uri, LocalOnly, windows: true, _ => false);

        // Assert: not a file link at all, so it is neither looked at on hover nor handed to the opener.
        await Assert.That(url).IsNull();
        await Assert.That(route.Kind).IsEqualTo(LinkRouteKind.Refused);
        await Assert.That(refusal).IsEqualTo("Not a file link erikterm opens");
    }

    [Test]
    [Arguments("file:////srv/data/a.txt", "//srv/data/a.txt")]
    [Arguments("file://localhost//srv/data/a.txt", "//srv/data/a.txt")]
    public async Task Elsewhere_two_leading_slashes_stay_a_local_path(string uri, string expected)
    {
        // Arrange / Act
        var url = FileUrl.Parse(uri, LocalOnly, windows: false);

        // Assert
        await Assert.That(url?.Path).IsEqualTo(expected);
    }

    [Test]
    [Arguments(@"\\server\share\x", true, true)]
    [Arguments("//server/share/x", true, true)]
    [Arguments(@"\/server/share", true, true)]
    [Arguments(@"\\?\C:\x", true, true)]
    [Arguments(@"\\.\COM1", true, true)]
    [Arguments(@"\??\C:\x", true, true)]
    [Arguments(@"C:\src\x", true, false)]
    [Arguments("C:/src/x", true, false)]
    [Arguments(@"\src\x", true, false)]
    [Arguments("/src/x", true, false)]
    [Arguments(@"src\x", true, false)]
    [Arguments("", true, false)]
    [Arguments("//server/share/x", false, false)]
    [Arguments(@"\\server\share\x", false, false)]
    public async Task Network_and_device_paths_are_recognized_on_windows_only(string path, bool windows, bool expected)
    {
        // Act
        bool network = NetworkPaths.IsNetworkOrDevice(path, windows);

        // Assert
        await Assert.That(network).IsEqualTo(expected);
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
    [Arguments("file:///src/a.cs#L999999999", 0, 0)]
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
    [Arguments("file:///src/b.cs", null, 0, 0)]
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
    [Arguments("x", null, false)]
    [Arguments("C:/x/tool.xyz", null, false)]
    [Arguments("C:/x/tool.xyz", "", false)]
    [Arguments("1:/x/a.txt", null, true)]
    [Arguments("C:/x/a.txt", " .TXT ; .exe", true)]
    public async Task Windows_paths_without_a_drive_or_pathext_are_still_checked(string path, string? pathExt, bool expected)
    {
        // Arrange / Act
        bool runs = ProgramFiles.RunsProgram(path, LinkPlatform.Windows, _ => true, pathExt);

        // Assert: the execute bit means nothing on Windows; a colon past the drive names a stream.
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
            string loopA = Path.Combine(dir, "a.txt"), loopB = Path.Combine(dir, "b.txt");
            File.CreateSymbolicLink(loopA, loopB);
            File.CreateSymbolicLink(loopB, loopA);

            // Act
            bool toolRuns = ProgramFiles.RunsProgram(tool);
            bool textRuns = ProgramFiles.RunsProgram(text);
            bool linkRuns = ProgramFiles.RunsProgram(link);
            bool dirRuns = ProgramFiles.RunsProgram(dir);
            bool loopRuns = ProgramFiles.RunsProgram(loopA);

            // Assert
            await Assert.That(toolRuns).IsTrue();
            await Assert.That(textRuns).IsFalse();
            await Assert.That(linkRuns).IsTrue();
            await Assert.That(dirRuns).IsFalse();
            await Assert.That(loopRuns).IsTrue(); // a link that can't be followed reads as the link itself (mode 777): refused
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    [Arguments("https://github.com/acme/app/pull/46?a=1,2#x")]
    [Arguments("http://example.com")]
    [Arguments("mailto:someone@example.com")]
    [Arguments("ssh://host/repo")]
    public async Task OnWindowsALinkGoesToTheShellNotExplorer(string target)
    {
        // Act
        bool windows = LinkOpener.ShellOpens(target, windows: true);
        bool elsewhere = LinkOpener.ShellOpens(target, windows: false);

        // Assert
        await Assert.That(windows).IsTrue();
        await Assert.That(elsewhere).IsFalse();
    }

    [Test]
    public async Task OnWindowsAFileLinkStillGoesToExplorer()
    {
        // Act
        bool shell = LinkOpener.ShellOpens("FILE:///C:/Users/me/notes.txt", windows: true);

        // Assert
        await Assert.That(shell).IsFalse();
    }

    [Test]
    public async Task TheOpenerGetsTheLinkAsOneArgumentWithoutAShell()
    {
        // Arrange
        const string link = "file:///home/me/a b,c.txt";

        // Act
        var psi = LinkOpener.OpenerStartInfo("/usr/bin/xdg-open", link);

        // Assert
        await Assert.That(psi.UseShellExecute).IsFalse();
        await Assert.That(psi.FileName).IsEqualTo("/usr/bin/xdg-open");
        await Assert.That(psi.ArgumentList.ToArray()).IsEquivalentTo([link], CollectionOrdering.Matching);
    }

    [Test]
    public async Task OnWindowsBrowserPicksTheProgramForWebLinksOnly()
    {
        // Arrange
        const string browser = @"C:\Tools\browser.exe";

        // Act
        string? web = LinkOpener.Browser("https://example.com/a", browser);
        string? mail = LinkOpener.Browser("mailto:someone@example.com", browser);
        string? unset = LinkOpener.Browser("https://example.com/a", null);
        string? empty = LinkOpener.Browser("https://example.com/a", "");

        // Assert
        await Assert.That(web).IsEqualTo(browser);
        await Assert.That(mail).IsNull();
        await Assert.That(unset).IsNull();
        await Assert.That(empty).IsNull();
    }

    [Test]
    public async Task ABrowserPathWithoutExtensionStartsTheExeBesideIt()
    {
        // Arrange
        string dir = Path.Combine(Path.GetTempPath(), "erikterm-browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "browser"), exe = script + ".exe", other = Path.Combine(dir, "other.cmd");
        File.WriteAllText(script, "#!/bin/sh\n");
        File.WriteAllText(exe, "");
        File.WriteAllText(other, "");
        try
        {
            // Act
            string? withExe = LinkOpener.BrowserProgram(script);
            string? asIs = LinkOpener.BrowserProgram(other);
            string? missing = LinkOpener.BrowserProgram(Path.Combine(dir, "nothing"));

            // Assert
            await Assert.That(withExe).IsEqualTo(exe);
            await Assert.That(asIs).IsEqualTo(other);
            await Assert.That(missing).IsNull();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
