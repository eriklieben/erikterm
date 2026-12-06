using ErikTerm.App.Profiles;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Profile detection on the machine the tests run on (Profiles/ProfileDetection.cs): /etc/shells and $SHELL on Linux and
/// macOS, the Windows shells and wsl.exe on Windows. CI runs these on all three, each on its own platform.
/// </summary>
public class ProfileDetectionMachineTests
{
    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task UnixShellsAreExecutableAndNamedOnce()
    {
        // Act
        var profiles = ProfileDetection.DetectUnix();

        // Assert
        foreach (var p in profiles)
        {
            await Assert.That(ProfileDetection.IsExecutable(p.Argv[0])).IsTrue();
            await Assert.That(p.Name).IsEqualTo(Path.GetFileName(p.Argv[0]));
            await Assert.That(p.Detected).IsTrue();
        }
        await Assert.That(profiles.Select(p => p.Name).Distinct().Count()).IsEqualTo(profiles.Count);
        await Assert.That(profiles.Select(p => ProfileDetection.RealPath(p.Argv[0])).Distinct().Count()).IsEqualTo(profiles.Count);
    }

    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task TheUsersOwnShellComesFirst()
    {
        // Arrange
        string? shell = Environment.GetEnvironmentVariable("SHELL");
        bool usable = shell is { Length: > 0 } && shell[0] == '/' && ProfileDetection.IsExecutable(shell)
            && ProfileDetection.ParseEtcShells(shell).Count == 1; // not nologin and the like

        // Act
        var profiles = ProfileDetection.DetectUnix();

        // Assert
        if (!usable) return; // no $SHELL to look for (a bare container)
        await Assert.That(profiles).IsNotEmpty();
        await Assert.That(ProfileDetection.RealPath(profiles[0].Argv[0])).IsEqualTo(ProfileDetection.RealPath(shell!));
        await Assert.That(profiles[0].Argv.Length).IsEqualTo(OperatingSystem.IsMacOS() ? 2 : 1);
    }

    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task RealPathFollowsALinkedFolderAndALinkedFile()
    {
        // Arrange
        var temp = Directory.CreateTempSubdirectory("erikterm-realpath-");
        try
        {
            string real = Path.Combine(temp.FullName, "real");
            Directory.CreateDirectory(real);
            string shell = Path.Combine(real, "sh");
            File.WriteAllText(shell, "#!/bin/sh\n");
            Directory.CreateSymbolicLink(Path.Combine(temp.FullName, "linked"), real);
            File.CreateSymbolicLink(Path.Combine(temp.FullName, "alias"), shell);

            // Act
            string viaFolder = ProfileDetection.RealPath(Path.Combine(temp.FullName, "linked", "sh"));
            string viaFile = ProfileDetection.RealPath(Path.Combine(temp.FullName, "alias"));
            string plain = ProfileDetection.RealPath(shell);
            string missing = ProfileDetection.RealPath(Path.Combine(temp.FullName, "nothing", "here"));

            // Assert
            await Assert.That(viaFolder).IsEqualTo(shell);
            await Assert.That(viaFile).IsEqualTo(shell);
            await Assert.That(plain).IsEqualTo(shell);
            await Assert.That(missing).IsEqualTo(Path.Combine(temp.FullName, "nothing", "here"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Test]
    [ExcludeOn(OS.Windows)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task OnlyFilesWithAnExecuteBitAreShells()
    {
        // Arrange
        var temp = Directory.CreateTempSubdirectory("erikterm-exec-");
        try
        {
            string runnable = Path.Combine(temp.FullName, "runnable");
            string plain = Path.Combine(temp.FullName, "plain");
            File.WriteAllText(runnable, "");
            File.WriteAllText(plain, "");
            File.SetUnixFileMode(runnable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            // Act
            bool[] results =
            [
                ProfileDetection.IsExecutable(runnable),
                ProfileDetection.IsExecutable(plain),
                ProfileDetection.IsExecutable(Path.Combine(temp.FullName, "missing")),
                ProfileDetection.IsExecutable(temp.FullName), // a folder isn't a shell
            ];

            // Assert
            await Assert.That(results).IsEquivalentTo([true, false, false, false], CollectionOrdering.Matching);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Test]
    [RunOn(OS.Windows)]
    public async Task WindowsHasCommandPromptAndShellsThatExist()
    {
        // Act
        var profiles = ProfileDetection.DetectWindows();

        // Assert
        await Assert.That(profiles.Select(p => p.Name)).Contains("Command Prompt");
        foreach (var p in profiles)
        {
            await Assert.That(File.Exists(p.Argv[0])).IsTrue();
            await Assert.That(ProfileDetection.IsExecutable(p.Argv[0])).IsTrue();
        }
        await Assert.That(profiles.Select(p => p.Name).Distinct().Count()).IsEqualTo(profiles.Count);
    }

    [Test]
    public async Task WslGivesNoneOrProfilesThatStartADistribution()
    {
        // Act (Linux and macOS have no wsl.exe; a Windows runner may have WSL with or without distributions)
        var profiles = ProfileDetection.DetectWsl();

        // Assert
        if (!OperatingSystem.IsWindows()) await Assert.That(profiles).IsEmpty();
        foreach (var p in profiles)
        {
            await Assert.That(p.Name).StartsWith("WSL: ");
            await Assert.That(p.Argv.Length).IsEqualTo(3);
            await Assert.That(p.Argv[1]).IsEqualTo("-d");
            await Assert.That(p.Name).IsEqualTo(ProfileDetection.WslName(p.Argv[2]));
        }
    }

    [Test]
    public async Task TheSharedCatalogFindsThisMachinesShells()
    {
        // Act
        var detected = ProfileCatalog.Shared.DetectedProfiles();

        // Assert (every CI runner has at least one shell: bash, zsh or cmd.exe)
        await Assert.That(detected).IsNotEmpty();
        await Assert.That(detected.All(p => p.Detected)).IsTrue();
    }
}

/// <summary>The edges of profile reading, the catalog and Switch Pane To that the main tests don't reach.</summary>
public class ProfileEdgeTests
{
    [Test]
    public async Task ASingleProfileTableCountsAsOne()
    {
        // Act ([profile] where [[profile]] was meant)
        var r = SettingsLoader.Parse("[profile]\nname = \"fish\"\ncommand = \"fish -l\"\n");

        // Assert
        await Assert.That(r.Settings.Profiles.Single().Name).IsEqualTo("fish");
        await Assert.That(r.Settings.Profiles[0].Command!).IsEquivalentTo(["fish", "-l"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ATextFieldThatIsNoStringIsReported()
    {
        // Act
        var r = SettingsLoader.Parse("[[profile]]\nname = \"fish\"\ncommand = \"fish\"\ncwd = 3\n");

        // Assert
        await Assert.That(r.Settings.Profiles.Single().Cwd).IsNull();
        await Assert.That(r.Diagnostics.Single()).Contains("cwd must be a string");
    }

    [Test]
    public async Task AVariableThatIsNoStringIsReportedAndTheOthersKept()
    {
        // Act
        var r = SettingsLoader.Parse("[[profile]]\nname = \"fish\"\ncommand = \"fish\"\nenv = { EDITOR = \"nvim\", COUNT = 3 }\n");

        // Assert
        await Assert.That(r.Settings.Profiles.Single().Environment.Keys).IsEquivalentTo(["EDITOR"], CollectionOrdering.Matching);
        await Assert.That(r.Diagnostics.Single()).Contains("env.COUNT must be a string");
    }

    [Test]
    [Arguments("/usr/bin/zsh", "zsh")]
    [Arguments(@"C:\Windows\System32\wsl.exe", "wsl")]
    [Arguments(@"C:\Program Files\PowerShell\7\pwsh.exe", "pwsh")]
    public async Task TheProgramNameIsTheFilesName(string program, string expected)
    {
        // Arrange
        var profile = new ShellProfile { Name = "x", Argv = [program, "-l"] };

        // Act
        string name = profile.ProgramName;

        // Assert
        await Assert.That(name).IsEqualTo(expected);
    }

    [Test]
    public async Task SlowDetectionThatFailsGivesOnlyTheFastShells()
    {
        // Arrange
        var catalog = new ProfileCatalog(() => [new ShellProfile { Name = "zsh", Argv = ["/bin/zsh"], Detected = true }],
            () => throw new IOException("wsl.exe went away"), _ => false);

        // Act
        catalog.Prime();
        var none = catalog.Find(new Settings(), "WSL: Ubuntu"); // waits for the slow part
        var names = catalog.DetectedProfiles().Select(p => p.Name).ToList();

        // Assert
        await Assert.That(none).IsNull();
        await Assert.That(names).IsEquivalentTo(["zsh"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ALookupGivesUpWhenSlowDetectionBreaks()
    {
        // Arrange (an error detection doesn't expect faults the task, so waiting for it throws)
        var catalog = new ProfileCatalog(() => [], () =>
        {
            Thread.Sleep(300);
            throw new NotSupportedException("broken");
        }, _ => false);

        // Act
        catalog.Prime();
        var found = catalog.Find(new Settings(), "WSL: Ubuntu");

        // Assert
        await Assert.That(found).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // FakeFeatureWindow's panes run /bin/sh (TestPanes)
    public async Task APickerWithNothingToPickSaysHowToAddOne()
    {
        // Arrange (every shell this machine has, hidden; the lookup of a name nobody has waits for WSL on Windows)
        ProfileCatalog.Shared.Find(new Settings(), "\u2400 no such profile");
        var hidden = new Settings { Profiles = [.. ProfileCatalog.Shared.DetectedProfiles().Select(p => new ProfileSettings { Name = p.Name, Hidden = true })] };
        using var window = new FakeFeatureWindow(hidden);
        var profiles = new WindowProfiles(window, window, (_, _, _) => { }, new WindowProfiles.PaneSwitching((_, run) => run(), _ => { }, new Lock()));

        // Act
        profiles.Execute("NewTabWithProfile", "");

        // Assert
        await Assert.That(window.Palette).IsNull();
        await Assert.That(window.Toasts.Single().Title).IsEqualTo("No profiles found");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // FakeFeatureWindow's panes run /bin/sh (TestPanes)
    public async Task ASwitchWhoseProgramCantStartKeepsThePanesProfile()
    {
        // Arrange
        var settings = new Settings { Profiles = [new ProfileSettings { Name = "Work", Command = ["ssh", "work"] }] };
        using var window = new FakeFeatureWindow(settings) { RespawnFails = true };
        var schemes = 0;
        var profiles = new WindowProfiles(window, window, (_, _, _) => { }, new WindowProfiles.PaneSwitching((_, run) => run(), _ => schemes++, new Lock()));
        var pane = window.Focused;
        var before = pane.LaunchArgv;

        // Act
        profiles.Execute("SwitchPaneProfile", "Work");

        // Assert
        await Assert.That(window.Calls.Single()).StartsWith("Respawn ssh work");
        await Assert.That(pane.Profile).IsNull();
        await Assert.That(pane.LaunchArgv).IsEqualTo(before);
        await Assert.That(schemes).IsEqualTo(0);
    }
}
