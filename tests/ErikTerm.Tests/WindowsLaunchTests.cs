using System.Diagnostics;
using ErikTerm.App.Cli;
using ErikTerm.App.Compare;
using ErikTerm.App.Containers;
using ErikTerm.App.Integrations;
using ErikTerm.App.Tmux;

namespace ErikTerm.Tests;

/// <summary>
/// Windows launch decisions, checked on any OS: each launcher builds its ProcessStartInfo on a fake Windows layout
/// (temp folders with stand-in .exe, .cmd and extensionless files) with <c>windows: true</c>, and
/// <see cref="WindowsLaunch"/> says whether CreateProcess could start it and whether the arguments arrive as they are.
/// </summary>
public class WindowsLaunchTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "erikterm-windows-launch-" + Guid.NewGuid().ToString("N"));

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>Creates the files (paths relative to the root, '/'-separated) and returns the root's full path of the first.</summary>
    private string Place(params string[] files)
    {
        foreach (string f in files)
        {
            string path = At(f);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, f.EndsWith(".exe", StringComparison.Ordinal) ? "MZ" : "#!/bin/sh\n");
        }
        return At(files[0]);
    }

    private string At(string relative) => Path.Combine(_root, Path.Combine(relative.Split('/')));

    private static WindowsLaunchPlan Plan(ProcessStartInfo psi, params string[] searchDirectories) =>
        WindowsLaunch.Of(psi, searchDirectories, File.Exists);

    // ---- The model ------------------------------------------------------------------------------------------

    [Test]
    public async Task ABareNameGetsExeAddedAndIsSearchedForInOrder()
    {
        // Arrange
        Place("app/tool.exe", "path/tool.exe");

        // Act
        var plan = WindowsLaunch.Resolve("tool", [At("app"), At("path")], File.Exists);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(Path.Combine(At("app"), "tool.exe"));
    }

    [Test]
    public async Task ABareNameNeverFindsAScriptBesideItsLauncher()
    {
        // Arrange
        Place("wbin/az", "wbin/az.cmd");

        // Act
        var plan = WindowsLaunch.Resolve("az", [At("wbin")], File.Exists);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.NotFound); // CreateProcess adds .exe, never .cmd
    }

    [Test]
    public async Task AzsBashScriptByItsPathIsNotAProgram()
    {
        // Arrange: what ToolRunner.Search returned on Windows before az.cmd was preferred
        string script = Place("CLI2/wbin/az");

        // Act
        var plan = WindowsLaunch.Resolve(script, [], File.Exists);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.NotAProgram);
        await Assert.That(plan.CanStart).IsFalse();
    }

    [Test]
    public async Task APathWithoutAnExtensionGetsNoExeAdded()
    {
        // Arrange: a BROWSER of C:/tools/browser where the program is C:/tools/browser.exe
        Place("tools/browser.exe");

        // Act
        var plan = WindowsLaunch.Resolve(At("tools/browser"), [], File.Exists);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.NotFound);
    }

    [Test]
    [Arguments("tools/script.ps1")]
    [Arguments("tools/script.sh")]
    [Arguments("tools/script.py")]
    [Arguments("tools/script")]
    public async Task ScriptsForOtherInterpretersAreNotPrograms(string file)
    {
        // Arrange
        string path = Place(file);

        // Act
        var plan = WindowsLaunch.Resolve(path, [], File.Exists);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.NotAProgram);
    }

    [Test]
    public async Task ABatchFileRunsThroughCmdAndArgumentsWithCmdMetacharactersAreFlagged()
    {
        // Arrange
        string cmd = Place("npm/tool.cmd");
        var psi = new ProcessStartInfo(cmd) { UseShellExecute = false };
        foreach (string a in (string[])["plain", "a&calc", "50%", "C:\\a b\\c"]) psi.ArgumentList.Add(a);

        // Act
        var plan = Plan(psi);
        var reparsed = WindowsLaunch.ReparsedArguments(plan, psi);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ThroughCmd);
        await Assert.That(reparsed.ToArray()).IsEquivalentTo(["a&calc", "50%"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheSearchOrderStartsWithTheApplicationAndCurrentDirectories()
    {
        // Arrange
        const string path = "C:\\tools;\"C:\\Program Files\\Git\\cmd\";;";

        // Act
        var dirs = WindowsLaunch.SearchDirectories("C:\\erikterm", "C:\\repo", "C:\\Windows\\System32", "C:\\Windows", path);

        // Assert
        await Assert.That(dirs.ToArray()).IsEquivalentTo(
            ["C:\\erikterm", "C:\\repo", "C:\\Windows\\System32", "C:\\Windows", "C:\\tools", "C:\\Program Files\\Git\\cmd"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShellExecuteIsNotCreateProcess()
    {
        // Arrange
        var psi = new ProcessStartInfo("https://example.com/") { UseShellExecute = true };

        // Act
        var plan = Plan(psi);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ShellExecute);
    }

    // ---- ToolRunner -------------------------------------------------------------------------------------------

    [Test]
    public async Task AzIsFoundAsItsLauncherAndStartedThroughItsPythonWithArgumentsIntact()
    {
        // Arrange
        Place("CLI2/wbin/az", "CLI2/wbin/az.cmd", "CLI2/python.exe");
        const string wiql = "SELECT [System.Id] FROM workitems WHERE [System.Title] CONTAINS '50% & up ^!'";

        // Act
        string? az = ToolRunner.Search("az", At("CLI2/wbin"), windows: true);
        var psi = ToolRunner.StartInfo(az!, ["az", "boards", "query", "--wiql", wiql]);
        var plan = Plan(psi);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(At("CLI2/python.exe"));
        await Assert.That(WindowsLaunch.ReparsedArguments(plan, psi)).IsEmpty();
    }

    [Test]
    public async Task AnNpmToolIsFoundAsItsCmdLauncherNotTheBashScriptBesideIt()
    {
        // Arrange: npm's global folder holds name, name.cmd and name.ps1
        Place("npm/devcontainer", "npm/devcontainer.cmd", "npm/devcontainer.ps1");

        // Act
        string? found = ToolRunner.Search("devcontainer", At("npm"), windows: true);
        var plan = Plan(ToolRunner.StartInfo(found!, ["devcontainer", "--version"]));

        // Assert
        await Assert.That(found).IsEqualTo(At("npm/devcontainer.cmd"));
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ThroughCmd);
    }

    [Test]
    public async Task AFolderWithOnlyAnExtensionlessScriptHasNoProgram()
    {
        // Arrange
        Place("bin/tool");

        // Act
        string? found = ToolRunner.Search("tool", At("bin"), windows: true);

        // Assert
        await Assert.That(found).IsNull();
    }

    [Test]
    public async Task AProgramPathWithoutAnExtensionStartsTheExeBesideIt()
    {
        // Arrange: the BROWSER / EDITOR case, C:/tools/hx for C:/tools/hx.exe
        Place("tools/hx.exe");

        // Act
        string? program = ToolRunner.ProgramPath(At("tools/hx"), null, windows: true);
        var plan = WindowsLaunch.Resolve(program!, [], File.Exists);

        // Assert
        await Assert.That(program).IsEqualTo(At("tools/hx.exe"));
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
    }

    // ---- The launchers ----------------------------------------------------------------------------------------

    [Test]
    public async Task GitStartsDirectlyWithArgumentsIntact()
    {
        // Arrange
        Place("Git/cmd/git.exe", "Git/cmd/git"); // a stray script beside it doesn't win

        // Act
        var psi = GitTool.StartInfo(null, ["log", "--format=%H & %s"], null, At("Git/cmd"), windows: true);
        var plan = Plan(psi!);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(At("Git/cmd/git.exe"));
        await Assert.That(WindowsLaunch.ReparsedArguments(plan, psi!)).IsEmpty();
    }

    [Test]
    public async Task TheMergetoolEditorDefaultsToNotepad()
    {
        // Arrange
        Place("Windows/System32/notepad.exe");
        string file = At("merge/conflict.txt");

        // Act
        var psi = MergeHost.EditorStartInfo(_ => null, file, 3, windows: true, n => ToolRunner.ProgramPath(n, At("Windows/System32"), windows: true));
        var plan = Plan(psi!);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(psi!.ArgumentList.ToArray()).IsEquivalentTo([file], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AVisualOfVsCodeStartsItsCmdLauncherWithTheFileIntact()
    {
        // Arrange: VS Code's bin folder holds code (for Git Bash) and code.cmd
        Place("VS Code/bin/code", "VS Code/bin/code.cmd");
        string file = At("merge/conflict.txt");
        Func<string, string?> env = name => name == "VISUAL" ? "code --wait" : null;

        // Act
        var psi = MergeHost.EditorStartInfo(env, file, 3, windows: true, n => ToolRunner.ProgramPath(n, At("VS Code/bin"), windows: true));
        var plan = Plan(psi!);

        // Assert
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ThroughCmd);
        await Assert.That(psi!.ArgumentList.ToArray()).IsEquivalentTo(["--wait", file], CollectionOrdering.Matching);
        await Assert.That(WindowsLaunch.ReparsedArguments(plan, psi)).IsEmpty();
    }

    [Test]
    public async Task TheDevcontainerCliIsNpmsCmdLauncher()
    {
        // Arrange
        Place("AppData/npm/devcontainer", "AppData/npm/devcontainer.cmd");

        // Act
        string? cli = ContainerEngine.DevcontainerCliOutsidePath(At("home"), At("AppData"), windows: true);
        var plan = Plan(DevcontainerCommand.VisibleStartInfo([cli!, "up", "--workspace-folder", At("src/app")]));

        // Assert
        await Assert.That(cli).IsEqualTo(At("AppData/npm/devcontainer.cmd"));
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ThroughCmd);
    }

    [Test]
    public async Task DevcontainerUpPassesAFolderWithACmdMetacharacterThroughCmd()
    {
        // Arrange: a known risk, kept visible here: devcontainer.cmd re-parses its arguments, so a folder named
        // "R&D" reaches cmd unquoted (.NET quotes only spaces and quotes). Starting node with the CLI's script, as
        // ToolRunner does for az, would take cmd out.
        string cli = Place("AppData/npm/devcontainer.cmd");
        var psi = DevcontainerCommand.VisibleStartInfo([cli, "up", "--workspace-folder", At("R&D")]);

        // Act
        var reparsed = WindowsLaunch.ReparsedArguments(Plan(psi), psi);

        // Assert
        await Assert.That(reparsed.ToArray()).IsEquivalentTo([At("R&D")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task SshStartsDirectlyWithItsArgumentsAndTerm()
    {
        // Arrange
        Place("Windows/System32/OpenSSH/ssh.exe");
        string? ssh = ToolRunner.Search("ssh.exe", At("Windows/System32/OpenSSH"), windows: true);
        var plan = new SshCommand.Plan([ssh!, "-t", "host", "cd 'a b' && exec $SHELL"], "xterm-256color", null);

        // Act
        var psi = SshCommand.ChildStartInfo(ssh!, plan);
        var launch = Plan(psi);

        // Assert
        await Assert.That(launch.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(WindowsLaunch.ReparsedArguments(launch, psi)).IsEmpty();
        await Assert.That(psi.Environment["TERM"]).IsEqualTo("xterm-256color");
    }

    [Test]
    public async Task TheStatusLinePassthroughStartsCmdItself()
    {
        // Arrange
        string comSpec = Place("Windows/System32/cmd.exe");

        // Act
        var psi = AgentCli.PassthroughStart("my-prompt --theme x", windows: true, comSpec);
        var plan = Plan(psi);

        // Assert: cmd is the program, by design (the command is the user's own command line)
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(comSpec);
    }

    [Test]
    public async Task RealTmuxSkipsAHardLinkedShimAndExtensionlessFiles()
    {
        // Arrange: the Windows shim is a hard link to erikterm.exe: same size and timestamps, nothing to resolve
        string self = Place("erikterm/erikterm.exe");
        File.WriteAllText(self, "erikterm build");
        string shim = At("shim/tmux.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(shim)!);
        File.Copy(self, shim);
        File.SetLastWriteTimeUtc(shim, File.GetLastWriteTimeUtc(self));
        Place("msys/tmux", "real/tmux.exe");
        string path = string.Join(Path.PathSeparator, At("shim"), At("msys"), At("real"));

        // Act
        string? found = TmuxHandoff.FindReal(path, self, windows: true);

        // Assert
        await Assert.That(found).IsEqualTo(At("real/tmux.exe"));
        await Assert.That(Plan(new ProcessStartInfo(found!)).How).IsEqualTo(WindowsStart.Direct);
    }

    // ---- The audit --------------------------------------------------------------------------------------------

    /// <summary>
    /// Every place in src that starts a process with Process.Start, and how many times, as audited for Windows (see
    /// docs/development/README.md, "Windows behaviour in tests on Linux"). A new one fails this test: check what it
    /// starts on Windows, give it a test with <c>windows: true</c> above when it decides anything there, then add it.
    /// </summary>
    private static readonly Dictionary<string, int> AuditedLaunchSites = new(StringComparer.Ordinal)
    {
        ["src/ErikTerm.App/Cli/AgentCli.cs"] = 1,
        ["src/ErikTerm.App/Cli/DevcontainerCommand.cs"] = 1,
        ["src/ErikTerm.App/Cli/SshCommand.cs"] = 2,
        ["src/ErikTerm.App/Compare/GitTool.cs"] = 1,
        ["src/ErikTerm.App/Compare/MergeTool.cs"] = 1,
        ["src/ErikTerm.App/Host/ProcessNotifications.cs"] = 1,
        ["src/ErikTerm.App/Integrations/ToolRunner.cs"] = 2,
        ["src/ErikTerm.App/LinkOpener.cs"] = 1,
        ["src/ErikTerm.App/Profiles/ProfileDetection.cs"] = 1,
        ["src/ErikTerm.App/Prompt/PromptServer.cs"] = 1,
        ["src/ErikTerm.App/Rendering/FontLocator.cs"] = 1,
        ["src/ErikTerm.App/SettingsPage/SettingsTool.cs"] = 1,
        ["src/ErikTerm.App/Tmux/TmuxHandoff.cs"] = 2,
        ["src/ErikTerm.App/Upgrade/UpgradeProbe.cs"] = 1,
    };

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ErikTerm.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("repository root not found");
    }

    [Test]
    public async Task EveryProcessStartInSrcIsAudited()
    {
        // Arrange
        string root = RepoRoot();

        // Act
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal)) continue;
            int count = File.ReadLines(file).Count(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && l.Contains("Process.Start(", StringComparison.Ordinal));
            if (count > 0) found[relative] = count;
        }

        // Assert
        await Assert.That(found).IsEquivalentTo(AuditedLaunchSites);
    }
}
