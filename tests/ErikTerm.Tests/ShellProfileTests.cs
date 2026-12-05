using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Profiles;
using ErikTerm.App.Session;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>wsl.exe -l -q's output: UTF-16LE, a BOM or none, blank lines, the default marker (Profiles/ProfileDetection.cs).</summary>
public class WslListTests
{
    private static byte[] Utf16(string text, bool bom) => [.. (bom ? new byte[] { 0xFF, 0xFE } : []), .. Encoding.Unicode.GetBytes(text)];

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ReadsUtf16WithOrWithoutABom(bool bom)
    {
        // Arrange
        var output = Utf16("Ubuntu\r\nDebian\r\n", bom);

        // Act
        var list = ProfileDetection.ParseWslList(output);

        // Assert
        await Assert.That(list).IsEquivalentTo(["Ubuntu", "Debian"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DropsBlankLinesNulsAndDockerDesktop()
    {
        // Arrange (wsl pads with NULs and blank lines; Docker Desktop has distributions of its own)
        var output = Utf16("\r\nUbuntu-22.04\0\r\n\r\ndocker-desktop\r\ndocker-desktop-data\r\n  \r\nkali-linux\r\n", bom: false);

        // Act
        var list = ProfileDetection.ParseWslList(output);

        // Assert
        await Assert.That(list).IsEquivalentTo(["Ubuntu-22.04", "kali-linux"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TakesOffTheDefaultMarkerAndTheHeaderOfAPlainList()
    {
        // Arrange (wsl -l without -q)
        var output = Utf16("Windows Subsystem for Linux Distributions:\r\nUbuntu (Default)\r\nDebian\r\n", bom: true);

        // Act
        var list = ProfileDetection.ParseWslList(output);

        // Assert
        await Assert.That(list).IsEquivalentTo(["Ubuntu", "Debian"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReadsUtf8WhenWslUtf8IsSet()
    {
        // Arrange (WSL_UTF8=1)
        var output = Encoding.UTF8.GetBytes("Ubuntu\nAlpine\n");

        // Act
        var list = ProfileDetection.ParseWslList(output);

        // Assert
        await Assert.That(list).IsEquivalentTo(["Ubuntu", "Alpine"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task NothingFromNoOutput()
    {
        // Act
        var list = ProfileDetection.ParseWslList([]);

        // Assert
        await Assert.That(list).IsEmpty();
    }

    [Test]
    public async Task EachDistributionStartsWithWslDashD()
    {
        // Act
        var profiles = ProfileDetection.WslProfiles(["Ubuntu"], @"C:\Windows\System32\wsl.exe");

        // Assert
        await Assert.That(profiles[0].Name).IsEqualTo("WSL: Ubuntu");
        await Assert.That(profiles[0].Argv).IsEquivalentTo([@"C:\Windows\System32\wsl.exe", "-d", "Ubuntu"], CollectionOrdering.Matching);
        await Assert.That(profiles[0].Detected).IsTrue();
    }
}

/// <summary>/etc/shells: parsing, which exist, the user's shell first, /bin and /usr/bin counted once.</summary>
public class EtcShellsTests
{
    private const string ArchShells = """
        # Pathnames of valid login shells.
        # See shells(5) for details.

        /bin/sh
        /bin/bash
        /bin/zsh
        /usr/bin/zsh
        /usr/bin/git-shell
        /usr/bin/fish   # comment after a path
        /bin/fish
        /usr/bin/nologin
        /usr/bin/systemd-home-fallback-shell
        relative/shell
        """;

    [Test]
    public async Task ListsTheShellsWithoutCommentsAndNonShells()
    {
        // Act
        var list = ProfileDetection.ParseEtcShells(ArchShells);

        // Assert
        await Assert.That(list).IsEquivalentTo(["/bin/sh", "/bin/bash", "/bin/zsh", "/usr/bin/zsh", "/usr/bin/fish", "/bin/fish"], CollectionOrdering.Matching);
    }

    /// <summary>Arch: /bin is a link to usr/bin, and sh a link to bash.</summary>
    private static string ArchRealPath(string path)
    {
        string real = path.StartsWith("/bin/", StringComparison.Ordinal) ? "/usr" + path : path;
        return real == "/usr/bin/sh" ? "/usr/bin/bash" : real;
    }

    [Test]
    public async Task TheUsersShellComesFirstAndEachShellOnce()
    {
        // Arrange
        var listed = ProfileDetection.ParseEtcShells(ArchShells);

        // Act
        var profiles = ProfileDetection.UnixShells(listed, "/usr/bin/zsh", _ => true, ArchRealPath, macOS: false);

        // Assert (sh is bash under another name)
        await Assert.That(profiles.Select(p => p.Name)).IsEquivalentTo(["zsh", "bash", "fish"], CollectionOrdering.Matching);
        await Assert.That(profiles[0].Argv).IsEquivalentTo(["/usr/bin/zsh"], CollectionOrdering.Matching);
        await Assert.That(profiles[1].Argv).IsEquivalentTo(["/bin/bash"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShellsThatDontExistAreLeftOut()
    {
        // Arrange
        var listed = new List<string> { "/bin/bash", "/usr/bin/fish", "/usr/bin/tcsh" };

        // Act
        var profiles = ProfileDetection.UnixShells(listed, "/opt/missing/zsh", p => p != "/usr/bin/tcsh" && p != "/opt/missing/zsh", p => p, macOS: false);

        // Assert
        await Assert.That(profiles.Select(p => p.Name)).IsEquivalentTo(["bash", "fish"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheUsersShellCountsEvenWhenNotListed()
    {
        // Arrange (a shell from Nix or Homebrew)
        var listed = new List<string> { "/bin/bash" };

        // Act
        var profiles = ProfileDetection.UnixShells(listed, "/home/u/.nix-profile/bin/fish", _ => true, p => p, macOS: false);

        // Assert
        await Assert.That(profiles.Select(p => p.Name)).IsEquivalentTo(["fish", "bash"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task MacOsStartsLoginShells()
    {
        // Act
        var profiles = ProfileDetection.UnixShells(["/bin/zsh"], null, _ => true, p => p, macOS: true);

        // Assert
        await Assert.That(profiles[0].Argv).IsEquivalentTo(["/bin/zsh", "-l"], CollectionOrdering.Matching);
    }
}

/// <summary>The Windows shells that are installed (file checks only).</summary>
public class WindowsShellDetectionTests
{
    private const string System32 = @"C:\Windows\System32";

    [Test]
    public async Task FindsPowerShellCommandPromptAndGitBash()
    {
        // Arrange
        string[] programFiles = [@"C:\Program Files", @"C:\Program Files (x86)"];
        var files = new HashSet<string>
        {
            Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Path.Combine(System32, "cmd.exe"),
            Path.Combine(programFiles[0], "PowerShell", "7", "pwsh.exe"),
            Path.Combine(programFiles[0], "Git", "bin", "bash.exe"),
        };

        // Act
        var profiles = ProfileDetection.WindowsShells(System32, programFiles, null, _ => null, files.Contains);

        // Assert
        await Assert.That(profiles.Select(p => p.Name)).IsEquivalentTo(["PowerShell", "Windows PowerShell", "Command Prompt", "Git Bash"], CollectionOrdering.Matching);
        await Assert.That(profiles[3].Argv.Skip(1)).IsEquivalentTo(["--login", "-i"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task PowerShell7OnPathWinsAndMissingOnesAreLeftOut()
    {
        // Arrange
        string pwsh = @"D:\tools\pwsh.exe";
        var files = new HashSet<string> { Path.Combine(System32, "cmd.exe") };

        // Act
        var profiles = ProfileDetection.WindowsShells(System32, [@"C:\Program Files"], null, name => name == "pwsh.exe" ? pwsh : null, files.Contains);

        // Assert
        await Assert.That(profiles.Select(p => p.Name)).IsEquivalentTo(["PowerShell", "Command Prompt"], CollectionOrdering.Matching);
        await Assert.That(profiles[0].Argv[0]).IsEqualTo(pwsh);
    }
}

/// <summary>[[profile]] and default_profile in the config (ErikTerm.Config/Profiles.cs).</summary>
public class ProfileConfigTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml);

    [Test]
    public async Task ReadsEveryField()
    {
        // Arrange
        const string toml = """
            default_profile = "Ubuntu (work)"

            [[profile]]
            name = "Ubuntu (work)"
            command = ["wsl.exe", "-d", "Ubuntu"]
            cwd = "/srv"
            env = { EDITOR = "nvim" }
            color_scheme = "Tokyo Night"
            icon = "🐧"
            color = "yellow"
            """;

        // Act
        var r = Parse(toml);
        var p = r.Settings.Profiles[0];

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.DefaultProfile).IsEqualTo("Ubuntu (work)");
        await Assert.That(p.Name).IsEqualTo("Ubuntu (work)");
        await Assert.That(p.Command!).IsEquivalentTo(["wsl.exe", "-d", "Ubuntu"], CollectionOrdering.Matching);
        await Assert.That(p.Cwd).IsEqualTo("/srv");
        await Assert.That(p.Environment["EDITOR"]).IsEqualTo("nvim");
        await Assert.That(p.Scheme?.Name).IsEqualTo("Tokyo Night");
        await Assert.That(p.Icon).IsEqualTo("🐧");
        await Assert.That(p.Color).IsNotNull();
        await Assert.That(p.Hidden).IsFalse();
    }

    [Test]
    public async Task ACommandLineIsSplitIntoWords()
    {
        // Act
        var p = Parse("[[profile]]\nname = \"git bash\"\ncommand = '\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i'\n").Settings.Profiles[0];

        // Assert
        await Assert.That(p.Command!).IsEquivalentTo([@"C:\Program Files\Git\bin\bash.exe", "--login", "-i"], CollectionOrdering.Matching);
        await Assert.That(p.CommandText).IsEqualTo("\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i");
    }

    [Test]
    public async Task AHiddenProfileNeedsOnlyItsName()
    {
        // Act
        var r = Parse("[[profile]]\nname = \"Command Prompt\"\nhidden = true\n");

        // Assert
        await Assert.That(r.Diagnostics).IsEmpty();
        await Assert.That(r.Settings.Profiles[0].Hidden).IsTrue();
        await Assert.That(r.Settings.Profiles[0].Command).IsNull();
    }

    [Test]
    [Arguments("[[profile]]\ncommand = \"fish\"\n", "needs a name")]
    [Arguments("[[profile]]\nname = \"x\"\ncommand = []\n", "command must be")]
    [Arguments("[[profile]]\nname = \"x\"\ncommand = 3\n", "command must be")]
    public async Task ABadProfileIsReportedAndSkipped(string toml, string problem)
    {
        // Act
        var r = Parse(toml);

        // Assert
        await Assert.That(r.Settings.Profiles).IsEmpty();
        await Assert.That(r.Diagnostics.Any(d => d.Contains(problem, StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task BadFieldsAreReportedAndTheProfileKept()
    {
        // Arrange
        const string toml = """
            [[profile]]
            name = "fish"
            colour_scheme = "Dracula"
            color_scheme = "No Such Scheme"
            color = "not-a-color"
            icon = "a very long icon text"
            env = "EDITOR=nvim"
            hidden = "yes"
            """;

        // Act
        var r = Parse(toml);
        var p = r.Settings.Profiles[0];

        // Assert
        await Assert.That(r.Diagnostics.Count).IsEqualTo(6);
        await Assert.That(r.Diagnostics.Any(d => d.Contains("color_scheme", StringComparison.Ordinal) && d.Contains("colour_scheme", StringComparison.Ordinal))).IsTrue();
        await Assert.That((p.Scheme, p.Color, p.Icon, p.Hidden)).IsEqualTo((null, null, null, false));
        await Assert.That(p.Environment).IsEmpty();
    }

    [Test]
    public async Task TheSameNameTwiceKeepsTheFirst()
    {
        // Act
        var r = Parse("[[profile]]\nname = \"fish\"\ncommand = \"fish\"\n[[profile]]\nname = \"FISH\"\ncommand = \"fish -l\"\n");

        // Assert
        await Assert.That(r.Settings.Profiles.Count).IsEqualTo(1);
        await Assert.That(r.Settings.Profiles[0].Command!).IsEquivalentTo(["fish"], CollectionOrdering.Matching);
        await Assert.That(r.Diagnostics.Single()).Contains("defined twice");
    }

    [Test]
    public async Task NoProfilesAndNoDefaultByDefault()
    {
        // Act
        var s = Parse("").Settings;

        // Assert
        await Assert.That(s.Profiles).IsEmpty();
        await Assert.That(s.DefaultProfile).IsNull();
    }

    [Test]
    [Arguments("fish -l", new[] { "fish", "-l" })]
    [Arguments("  pwsh   -NoLogo  ", new[] { "pwsh", "-NoLogo" })]
    [Arguments("\"C:\\Program Files\\x.exe\" -a \"b c\"", new[] { "C:\\Program Files\\x.exe", "-a", "b c" })]
    [Arguments("say \\\"hi\\\" \"\"", new[] { "say", "\"hi\"", "" })]
    public async Task CommandLinesSplitLikeAShell(string line, string[] expected)
    {
        // Act
        var words = Profiles.SplitCommandLine(line);

        // Assert
        await Assert.That(words).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }
}

/// <summary>Detected and configured profiles merged, hidden ones dropped, and default_profile with its fallback.</summary>
public class ProfileCatalogTests
{
    private static readonly List<ShellProfile> Found =
    [
        new() { Name = "zsh", Argv = ["/usr/bin/zsh"], Detected = true },
        new() { Name = "bash", Argv = ["/bin/bash"], Detected = true },
        new() { Name = "fish", Argv = ["/usr/bin/fish"], Detected = true },
    ];

    private static ProfileSettings Configured(string name, IReadOnlyList<string>? command = null) => new() { Name = name, Command = command };

    [Test]
    public async Task ConfiguredComeFirstThenTheFoundOnes()
    {
        // Arrange
        ProfileSettings[] configured = [Configured("Work", ["ssh", "work"])];

        // Act
        var merged = ProfileCatalog.Merge(Found, configured, _ => false);

        // Assert
        await Assert.That(merged.Select(p => p.Name)).IsEquivalentTo(["Work", "zsh", "bash", "fish"], CollectionOrdering.Matching);
        await Assert.That(merged[0].Detected).IsFalse();
    }

    [Test]
    public async Task HiddenTakesAFoundShellOut()
    {
        // Arrange
        ProfileSettings[] configured = [Configured("BASH") with { Hidden = true }];

        // Act
        var merged = ProfileCatalog.Merge(Found, configured, _ => false);

        // Assert
        await Assert.That(merged.Select(p => p.Name)).IsEquivalentTo(["zsh", "fish"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AConfiguredProfileChangesTheFoundOneAndKeepsItsCommand()
    {
        // Arrange
        var scheme = ColorSchemes.Find("Tokyo Night");
        ProfileSettings[] configured =
        [
            Configured("fish") with { Cwd = "/src", Scheme = scheme, Icon = "🐟", Environment = new Dictionary<string, string> { ["A"] = "1" } },
        ];

        // Act
        var merged = ProfileCatalog.Merge(Found, configured, _ => false);
        var fish = merged.Single(p => p.Name == "fish");

        // Assert
        await Assert.That(merged.Count).IsEqualTo(3);
        await Assert.That(merged[0]).IsSameReferenceAs(fish);
        await Assert.That(fish.Argv).IsEquivalentTo(["/usr/bin/fish"], CollectionOrdering.Matching);
        await Assert.That((fish.Cwd, fish.Scheme, fish.Icon, fish.Detected)).IsEqualTo(("/src", scheme, "🐟", true));
        await Assert.That(fish.Environment["A"]).IsEqualTo("1");
    }

    [Test]
    public async Task AProfileWithNothingToStartIsLeftOut()
    {
        // Arrange
        ProfileSettings[] configured = [Configured("Nothing")];

        // Act
        var merged = ProfileCatalog.Merge(Found, configured, _ => false);

        // Assert
        await Assert.That(merged.Any(p => p.Name == "Nothing")).IsFalse();
    }

    [Test]
    public async Task AnExistingPathWithSpacesRunsAsOneWord()
    {
        // Arrange
        const string path = @"C:\Program Files\PowerShell\7\pwsh.exe";
        ProfileSettings[] configured = [Configured("pwsh", Profiles.SplitCommandLine(path)) with { CommandText = path }];

        // Act
        var merged = ProfileCatalog.Merge([], configured, p => p == path);

        // Assert
        await Assert.That(merged[0].Argv).IsEquivalentTo([path], CollectionOrdering.Matching);
    }

    private static ProfileCatalog Catalog(Func<List<ShellProfile>>? slow = null) => new(() => [.. Found], slow, _ => false);

    [Test]
    public async Task NoDefaultProfileKeepsDefaultProg()
    {
        // Arrange
        var settings = new Settings { DefaultProg = ["fish", "-l"] };

        // Act
        var catalog = Catalog();

        // Assert
        await Assert.That(catalog.Default(settings)).IsNull();
        await Assert.That(catalog.DefaultShell(settings)).IsEquivalentTo(["fish", "-l"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task NoDefaultProfileAndNoDefaultProgIsThePlatformShell()
    {
        // Act
        var shell = Catalog().DefaultShell(new Settings());

        // Assert
        await Assert.That(shell).IsEquivalentTo(ErikTerm.Pty.Pty.DefaultShellCommand(), CollectionOrdering.Matching);
    }

    [Test]
    public async Task DefaultProfileByNameInAnyCase()
    {
        // Arrange
        var settings = new Settings { DefaultProfile = "BASH", DefaultProg = ["fish"] };

        // Act
        var catalog = Catalog();

        // Assert
        await Assert.That(catalog.Default(settings)?.Name).IsEqualTo("bash");
        await Assert.That(catalog.DefaultShell(settings)).IsEquivalentTo(["/bin/bash"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnUnknownDefaultProfileFallsBack()
    {
        // Arrange
        var settings = new Settings { DefaultProfile = "WSL: Ubuntu", DefaultProg = ["fish"] };

        // Act
        var catalog = Catalog();

        // Assert
        await Assert.That(catalog.Default(settings)).IsNull();
        await Assert.That(catalog.DefaultShell(settings)).IsEquivalentTo(["fish"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ADefaultProfileHiddenByTheConfigFallsBack()
    {
        // Arrange
        var settings = new Settings { DefaultProfile = "zsh", Profiles = [Configured("zsh") with { Hidden = true }] };

        // Act
        var found = Catalog().Default(settings);

        // Assert
        await Assert.That(found).IsNull();
    }

    [Test]
    public async Task ALookupByNameWaitsForSlowDetection()
    {
        // Arrange (WSL's list arrives after a moment)
        var catalog = Catalog(() =>
        {
            Thread.Sleep(150);
            return ProfileDetection.WslProfiles(["Ubuntu"], "wsl.exe");
        });
        var settings = new Settings { DefaultProfile = "wsl: ubuntu" };

        // Act
        catalog.Prime();
        var found = catalog.Default(settings);

        // Assert
        await Assert.That(found?.Argv).IsEquivalentTo(["wsl.exe", "-d", "Ubuntu"], CollectionOrdering.Matching);
        await Assert.That(catalog.All(settings).Select(p => p.Name)).Contains("WSL: Ubuntu");
    }

    [Test]
    public async Task TheMergedListFollowsAReloadedConfig()
    {
        // Arrange
        var catalog = Catalog();
        var before = new Settings();
        var after = new Settings { Profiles = [Configured("zsh") with { Hidden = true }] };

        // Act
        int countBefore = catalog.All(before).Count;
        int countAfter = catalog.All(after).Count;

        // Assert
        await Assert.That((countBefore, countAfter)).IsEqualTo((3, 2));
    }
}

/// <summary>Where else a profile's name goes: key bindings, layout files and a forwarded --profile launch.</summary>
public class ProfileNameUseTests
{
    [Test]
    [Arguments("NewTabWithProfile(WSL: Ubuntu)", "NewTabWithProfile", "WSL: Ubuntu")]
    [Arguments("SplitHorizontalWithProfile('fish')", "SplitHorizontalWithProfile", "fish")]
    [Arguments("SplitVerticalWithProfile(Ubuntu, work)", "SplitVerticalWithProfile", "Ubuntu, work")]
    public async Task KeyBindingsTakeAProfileName(string text, string name, string arg)
    {
        // Act
        bool ok = ActionSpec.TryParse(text, out var action, out _);

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That((action.Name, action.Arg)).IsEqualTo((name, arg));
    }

    [Test]
    public async Task WithoutANameItIsThePicker()
    {
        // Act
        bool ok = ActionSpec.TryParse("NewTabWithProfile", out var action, out _);

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(action.Arg).IsNull();
    }

    [Test]
    public async Task ALayoutPaneKeepsItsProfile()
    {
        // Arrange
        var layout = new ProjectLayout { Name = "wsl" };
        layout.Tree = new SessionNode { Pane = new SessionPane { Cwd = "~", Profile = "WSL: Ubuntu" } };

        // Act
        string text = LayoutToml.Write(layout);
        var (back, problems) = LayoutToml.Parse(text, "wsl");

        // Assert
        await Assert.That(text).Contains("profile = \"WSL: Ubuntu\"");
        await Assert.That(problems).IsEmpty();
        await Assert.That(back!.Tree.Pane!.Profile).IsEqualTo("WSL: Ubuntu");
    }

    [Test]
    public async Task AnUnknownProfileInALayoutGivesTheDefaultShellAndSaysSo()
    {
        // Arrange
        var layout = new ProjectLayout { Name = "x" };
        layout.Tree = new SessionNode { Pane = new SessionPane { Profile = "gone" } };

        // Act
        var plan = ProjectLayouts.Plan(layout, null, _ => null, _ => true, "/home/u", windows: false, profileFound: _ => false);

        // Assert
        await Assert.That(plan.Panes[0].Profile).IsNull();
        await Assert.That(plan.Warnings.Single()).Contains("no profile named gone");
    }

    [Test]
    public async Task ALaunchWithAProfileAsksTheInstanceForIt()
    {
        // Act
        var request = LaunchForwarder.Request(null, "/work", "/cfg/erikterm.toml", [], null, profile: "WSL: Ubuntu");

        // Assert
        await Assert.That((request.Command, request.OpenProfile, request.OpenLayout)).IsEqualTo(("new-window", "WSL: Ubuntu", (string?)null));
    }
}

/// <summary>The window's side (WindowFeatures/WindowProfiles.cs): palette entries, actions by name, the picker and the + menu.</summary>
[RunOn(OS.Linux | OS.MacOs)] // FakeFeatureWindow's panes run /bin/sh (TestPanes)
public class WindowProfilesTests
{
    private static Settings WithProfiles() => new()
    {
        DefaultProfile = "Work",
        Profiles =
        [
            new ProfileSettings { Name = "Work", Command = ["ssh", "work"], Cwd = "/srv", Icon = "W" },
            new ProfileSettings { Name = "Ubuntu, old", Command = ["wsl.exe", "-d", "Ubuntu-18.04"] },
        ],
    };

    /// <summary>Switches at once (the close prompt's decision is ProfileSwitch.RunningProgram, tested on its own); records schemes applied.</summary>
    private static WindowProfiles.PaneSwitching Switching(FakeFeatureWindow window) =>
        new((_, run) => run(), pane => window.Calls.Add("Scheme " + (pane.Profile?.Scheme?.Name ?? "window")), new Lock());

    private static (FakeFeatureWindow Window, WindowProfiles Profiles, List<List<ErikTerm.App.Ui.ContextMenu.Item>> Menus) Make()
    {
        var window = new FakeFeatureWindow(WithProfiles());
        var menus = new List<List<ErikTerm.App.Ui.ContextMenu.Item>>();
        return (window, new WindowProfiles(window, window, (items, _, _) => menus.Add(items), Switching(window)), menus);
    }

    [Test]
    public async Task ThePaletteHasATabBothSplitsAndASwitchForEachProfile()
    {
        // Arrange
        var (window, profiles, _) = Make();
        var list = new List<ErikTerm.App.Ui.Command>();

        // Act
        profiles.AddCommands(list);

        // Assert
        using var _ = window;
        var work = list.Where(c => c.Title == "Work").Select(c => c.Category + ": " + c.Title).ToList();
        await Assert.That(work).IsEquivalentTo(["New Tab: Work", "Split Right: Work", "Split Down: Work", "Switch Pane To: Work"], CollectionOrdering.Matching);
        await Assert.That(list.First(c => c.Title == "Work").Detail).StartsWith("default · ");
        await Assert.That(list.First(c => c.Title == "Work").Action).IsEqualTo(new ActionSpec("NewTabWithProfile", "Work"));
    }

    [Test]
    public async Task ByNameATabStartsInTheProfilesFolder()
    {
        // Arrange
        var (window, profiles, _) = Make();

        // Act
        profiles.Execute("NewTabWithProfile", "ubuntu, OLD");
        profiles.Execute("NewTabWithProfile", "work");

        // Assert
        using var _ = window;
        await Assert.That(window.ProfilesOpened).IsEquivalentTo([("Tab", (string?)"Ubuntu, old"), ("Tab", (string?)"Work")], CollectionOrdering.Matching);
        await Assert.That(window.TabsSpawnedIn[1]).IsEqualTo("/srv");
    }

    [Test]
    public async Task SplitsGoRightAndDown()
    {
        // Arrange
        var (window, profiles, _) = Make();

        // Act
        profiles.Execute("SplitHorizontalWithProfile", "Work");
        profiles.Execute("SplitVerticalWithProfile", "Work");

        // Assert
        using var _ = window;
        await Assert.That(window.ProfilesOpened).IsEquivalentTo([("Horizontal", (string?)"Work"), ("Vertical", (string?)"Work")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnUnknownNameSaysWhichProfilesThereAre()
    {
        // Arrange
        var (window, profiles, _) = Make();

        // Act
        profiles.Execute("NewTabWithProfile", "Nope");

        // Assert
        using var _ = window;
        await Assert.That(window.ProfilesOpened).IsEmpty();
        await Assert.That(window.Toasts.Single().Title).Contains("Nope");
        await Assert.That(window.Toasts.Single().Detail!).Contains("Work");
    }

    [Test]
    public async Task WithoutANameThePickerOpensAndRunsThePick()
    {
        // Arrange
        var (window, profiles, _) = Make();

        // Act
        profiles.Execute("SplitVerticalWithProfile", "");
        window.Palette!.Value.Commands.First(c => c.Title == "Work").Run!();

        // Assert
        using var _ = window;
        await Assert.That(window.Palette!.Value.Options.Placeholder).IsEqualTo("Split down with…");
        await Assert.That(window.ProfilesOpened.Single()).IsEqualTo(("Vertical", (string?)"Work"));
    }

    [Test]
    public async Task ThePlusMenuListsTheProfilesWithTheDefaultMarked()
    {
        // Arrange
        var (window, profiles, menus) = Make();

        // Act
        profiles.OpenMenu(10, 20);
        menus.Single()[0].Run!();

        // Assert
        using var _ = window;
        var labels = menus.Single().Where(i => !i.IsSeparator).Select(i => i.Label).ToList();
        await Assert.That(labels[0]).IsEqualTo("W  Work  (default)");
        await Assert.That(labels[1]).IsEqualTo("Ubuntu, old");
        await Assert.That(labels[^1]).IsEqualTo("New Tab with Profile…");
        await Assert.That(window.ProfilesOpened.Single()).IsEqualTo(("Tab", (string?)"Work"));
    }

    [Test]
    public async Task SwitchPaneToIsOfferedForEveryProfileButThePanesOwn()
    {
        // Arrange
        var (window, profiles, _) = Make();
        window.Focused.Profile = ProfileCatalog.FindIn(ProfileCatalog.Shared.All(window.Settings), "Work");
        var list = new List<ErikTerm.App.Ui.Command>();

        // Act
        profiles.AddCommands(list);

        // Assert
        using var _ = window;
        var switches = list.Where(c => c.Category == "Switch Pane To").Select(c => c.Title).ToList();
        await Assert.That(switches).Contains("Ubuntu, old");
        await Assert.That(switches).DoesNotContain("Work");
    }

    [Test]
    public async Task SwitchingRunsTheProfileInThePaneAndRemembersIt()
    {
        // Arrange
        var (window, profiles, _) = Make();
        var pane = window.Focused;

        // Act
        profiles.Execute("SwitchPaneProfile", "Ubuntu, old");

        // Assert
        using var _ = window;
        await Assert.That(window.Calls[0]).StartsWith("Respawn wsl.exe -d Ubuntu-18.04");
        await Assert.That(pane.Profile?.Name).IsEqualTo("Ubuntu, old");
        await Assert.That(pane.LaunchArgv).IsEquivalentTo(["wsl.exe", "-d", "Ubuntu-18.04"], CollectionOrdering.Matching);
        await Assert.That(window.Calls[1]).IsEqualTo("Scheme window");
    }

    [Test]
    public async Task SwitchingToTheSameProfileDoesNothing()
    {
        // Arrange
        var (window, profiles, _) = Make();
        profiles.Execute("SwitchPaneProfile", "Work");
        window.Calls.Clear();

        // Act
        profiles.Execute("SwitchPaneProfile", "work");

        // Assert
        using var _ = window;
        await Assert.That(window.Calls).IsEmpty();
        await Assert.That(window.Toasts.Single().Title).Contains("already");
    }

    [Test]
    public async Task AMissingDefaultProfileIsSaidOnce()
    {
        // Arrange (the once-per-process flag is static: only this test may trip it)
        using var window = new FakeFeatureWindow(new Settings { DefaultProfile = "No Such Profile" });
        var profiles = new WindowProfiles(window, window, (_, _, _) => { }, Switching(window));

        // Act
        profiles.WarnMissingDefault();
        profiles.WarnMissingDefault();

        // Assert
        await Assert.That(window.Toasts.Count).IsEqualTo(1);
        await Assert.That(window.Toasts[0].Title).Contains("No Such Profile");
    }
}

/// <summary>Switch Pane To: asking first or switching at once, and where the new program starts (Profiles/ProfileSwitch.cs).</summary>
public class ProfileSwitchTests
{
    private static readonly IReadOnlyList<string> Shells = Settings.DefaultSkipCloseConfirmation;

    private static ShellProfile Wsl(string distro, string? cwd = null) =>
        new() { Name = "WSL: " + distro, Argv = [@"C:\Windows\System32\wsl.exe", "-d", distro], Cwd = cwd };

    private static readonly ShellProfile Pwsh = new() { Name = "PowerShell", Argv = [@"C:\Program Files\PowerShell\7\pwsh.exe"] };

    [Test]
    [Arguments("zsh", null, null, null)]          // a shell at its prompt: at once
    [Arguments("-bash", null, null, null)]        // a login shell
    [Arguments("pwsh.exe", null, null, null)]
    [Arguments("wsl", null, "wsl", null)]         // the profile's own program (Windows can't see into WSL): at once
    [Arguments("nvim", null, null, "nvim")]       // a program runs: ask
    [Arguments("node", "Claude Code", null, "Claude Code")] // an agent: ask, by its name
    [Arguments("wsl", "Claude Code", "wsl", "Claude Code")] // an agent known to run in it: ask
    public async Task AsksOnlyWhenSomethingElseRuns(string foreground, string? agent, string? profileProgram, string? expected)
    {
        // Act
        string? running = ProfileSwitch.RunningProgram(WindowCloseConfirmation.AlwaysPrompt, foreground, agent, Shells, profileProgram);

        // Assert
        await Assert.That(running).IsEqualTo(expected);
    }

    [Test]
    public async Task NeverPromptSwitchesAtOnce()
    {
        // Act
        string? running = ProfileSwitch.RunningProgram(WindowCloseConfirmation.NeverPrompt, "nvim", null, Shells, null);

        // Assert
        await Assert.That(running).IsNull();
    }

    [Test]
    [Arguments(new[] { "wsl.exe", "-d", "Ubuntu" }, "Ubuntu")]
    [Arguments(new[] { @"C:\Windows\System32\wsl.exe", "--distribution", "Debian", "--cd", "~" }, "Debian")]
    [Arguments(new[] { "wsl" }, "")]
    [Arguments(new[] { "pwsh.exe" }, null)]
    public async Task KnowsWhichDistributionAProfileStarts(string[] argv, string? expected)
    {
        // Act
        string? distro = ProfileSwitch.WslDistribution(argv);

        // Assert
        await Assert.That(distro).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/mnt/c/Users/x", "Ubuntu", @"C:\Users\x")]
    [Arguments("/mnt/d", "Ubuntu", @"D:\")]
    [Arguments("/home/x/src", "Ubuntu", @"\\wsl$\Ubuntu\home\x\src")]
    [Arguments("/home/x", "", null)]
    [Arguments("/mntx/c", "Ubuntu", @"\\wsl$\Ubuntu\mntx\c")]
    public async Task WslFoldersAsWindowsSeesThem(string path, string distro, string? expected)
    {
        // Act
        string? windows = ProfileSwitch.WslToWindows(path, distro);

        // Assert
        await Assert.That(windows).IsEqualTo(expected);
    }

    [Test]
    [Arguments(@"\\wsl$\Ubuntu\home\x", "Ubuntu", "/home/x")]
    [Arguments(@"\\wsl.localhost\ubuntu\etc", "Ubuntu", "/etc")]
    [Arguments(@"\\wsl$\Ubuntu", "Ubuntu", "/")]
    [Arguments(@"\\wsl$\Debian\home", "Ubuntu", null)]
    [Arguments(@"\\wsl$\Ubuntu-22.04\home", "Ubuntu", null)]
    public async Task TheWslShareBackToLinuxPaths(string path, string distro, string? expected)
    {
        // Act
        string? inside = ProfileSwitch.WindowsShareToWsl(path, distro);

        // Assert
        await Assert.That(inside).IsEqualTo(expected);
    }

    [Test]
    public async Task FromPowerShellToWslTheWindowsFolderGoesToWslCd()
    {
        // Act
        var (cwd, argv) = ProfileSwitch.Plan(@"C:\Users\x\src", null, Wsl("Ubuntu"), windows: true, _ => true);

        // Assert
        await Assert.That(cwd).IsNull();
        await Assert.That(argv[1..]).IsEquivalentTo(["-d", "Ubuntu", "--cd", @"C:\Users\x\src"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FromWslToPowerShellTheFolderBecomesAWindowsOne()
    {
        // Act
        var drive = ProfileSwitch.Plan("/mnt/c/Users/x", "Ubuntu", Pwsh, windows: true, _ => true);
        var share = ProfileSwitch.Plan("/home/x", "Ubuntu", Pwsh, windows: true, _ => true);

        // Assert
        await Assert.That(drive.Cwd).IsEqualTo(@"C:\Users\x");
        await Assert.That(share.Cwd).IsEqualTo(@"\\wsl$\Ubuntu\home\x");
        await Assert.That(share.Argv).IsEquivalentTo(Pwsh.Argv, CollectionOrdering.Matching);
    }

    [Test]
    public async Task WithinOneDistributionTheLinuxFolderIsKept()
    {
        // Act
        var (_, argv) = ProfileSwitch.Plan("/home/x", "Ubuntu", Wsl("Ubuntu") with { Name = "Ubuntu (work)" }, windows: true, _ => false);

        // Assert
        await Assert.That(argv[^2..]).IsEquivalentTo(["--cd", "/home/x"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnotherDistributionsHomeIsLeftToWslItsDrivesAreShared()
    {
        // Act
        var home = ProfileSwitch.Plan("/home/x", "Debian", Wsl("Ubuntu"), windows: true, _ => true);
        var drive = ProfileSwitch.Plan("/mnt/c/work", "Debian", Wsl("Ubuntu"), windows: true, _ => true);

        // Assert
        await Assert.That(home.Argv.Contains("--cd")).IsFalse();
        await Assert.That(drive.Argv[^1]).IsEqualTo(@"C:\work");
    }

    [Test]
    public async Task AFolderThatCantBeUsedFallsBackToTheProfilesOwn()
    {
        // Act
        var gone = ProfileSwitch.Plan(@"C:\gone", null, Pwsh with { Cwd = @"C:\Users\x" }, windows: true, _ => false);
        var wslGone = ProfileSwitch.Plan(@"C:\gone", null, Wsl("Ubuntu", cwd: @"C:\Users\x"), windows: true, _ => false);
        var unknown = ProfileSwitch.Plan(null, null, Pwsh, windows: true, _ => true);

        // Assert
        await Assert.That(gone.Cwd).IsEqualTo(@"C:\Users\x");
        await Assert.That((wslGone.Cwd, wslGone.Argv.Length)).IsEqualTo(((string?)@"C:\Users\x", 3));
        await Assert.That(unknown.Cwd).IsNull();
    }

    [Test]
    public async Task ThePanesFolderWinsOverTheProfilesOwnCwd()
    {
        // Arrange
        var work = Wsl("Ubuntu", cwd: @"C:\Users\x") with { Argv = ["wsl.exe", "~", "-d", "Ubuntu", "--cd", "/srv"] };

        // Act
        var pwsh = ProfileSwitch.Plan(@"D:\src", null, Pwsh with { Cwd = @"C:\Users\x" }, windows: true, _ => true);
        var wsl = ProfileSwitch.Plan(@"D:\src", null, work, windows: true, _ => true);
        var linux = ProfileSwitch.Plan("/home/x/src", null, new ShellProfile { Name = "fish", Argv = ["fish"], Cwd = "/srv" }, windows: false, _ => true);

        // Assert
        await Assert.That(pwsh.Cwd).IsEqualTo(@"D:\src");
        await Assert.That(wsl.Cwd).IsNull();
        await Assert.That(wsl.Argv).IsEquivalentTo(["wsl.exe", "-d", "Ubuntu", "--cd", @"D:\src"], CollectionOrdering.Matching);
        await Assert.That(linux.Cwd).IsEqualTo("/home/x/src");
    }

    [Test]
    [Arguments(@"c:\users\x", @"c:\users\x")]                          // a lower-case drive goes to wsl as it is
    [Arguments(@"C:/Users/x", @"C:/Users/x")]                          // forward slashes
    [Arguments(@"C:\Program Files\My App", @"C:\Program Files\My App")] // spaces: one word, no quotes added
    [Arguments(@"\\wsl.localhost\UBUNTU\home\my docs", "/home/my docs")] // its own share, any case
    [Arguments(@"\\wsl$\Ubuntu", "/")]
    [Arguments(@"\\server\share\x", null)]                             // a network share: wsl's own default
    public async Task FromWindowsTheFolderReachesWslCdAsOneWord(string current, string? expected)
    {
        // Act
        var (_, argv) = ProfileSwitch.Plan(current, null, Wsl("Ubuntu"), windows: true, _ => true);

        // Assert
        string? cd = argv.Length == 5 && argv[3] == "--cd" ? argv[4] : null;
        await Assert.That(cd).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/mnt/c/Program Files/My App", @"C:\Program Files\My App")]
    [Arguments("/mnt/C/Users/x", @"C:\Users\x")]
    [Arguments("/mnt/d/", @"D:\")]
    [Arguments("/home/me/my docs", @"\\wsl$\Ubuntu\home\me\my docs")]
    [Arguments("/", @"\\wsl$\Ubuntu\")]
    public async Task FromWslTheFolderBecomesAWindowsOneWithSpacesAndDriveCase(string current, string expected)
    {
        // Act
        var (cwd, _) = ProfileSwitch.Plan(current, "Ubuntu", Pwsh, windows: true, _ => true);

        // Assert
        await Assert.That(cwd).IsEqualTo(expected);
    }

    [Test]
    public async Task OnLinuxTheFolderIsKeptWhenItIsThere()
    {
        // Arrange
        var fish = new ShellProfile { Name = "fish", Argv = ["/usr/bin/fish"], Cwd = "/srv" };

        // Act
        var kept = ProfileSwitch.Plan("/home/x/src", null, fish, windows: false, _ => true);
        var gone = ProfileSwitch.Plan("/home/x/gone", null, fish, windows: false, _ => false);

        // Assert
        await Assert.That(kept.Cwd).IsEqualTo("/home/x/src");
        await Assert.That(gone.Cwd).IsEqualTo("/srv");
    }

    [Test]
    public async Task ThePromptSaysSwitch()
    {
        // Act
        string text = CloseConfirmation.Text(CloseScope.Switch, ["nvim"]);

        // Assert
        await Assert.That(text).IsEqualTo("Switch this pane to another profile? nvim is still running");
        await Assert.That(CloseConfirmation.ConfirmLabel(CloseScope.Switch)).IsEqualTo("Switch");
    }
}
