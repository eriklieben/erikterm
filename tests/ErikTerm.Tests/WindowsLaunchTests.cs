using System.Diagnostics;
using ErikTerm.App.Cli;
using ErikTerm.App.Compare;
using ErikTerm.App.Containers;
using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Tmux;
using ErikTerm.App.Worktrees;
using ErikTerm.Pty;
using ErikTerm.Ui;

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
    public async Task AnUnrecognisedDevcontainerCmdStillRunsThroughCmd()
    {
        // Arrange: a devcontainer.cmd that isn't cmd-shim's text
        Place("AppData/npm/devcontainer", "AppData/npm/devcontainer.cmd");

        // Act
        string? cli = ContainerEngine.DevcontainerCliOutsidePath(At("home"), At("AppData"), windows: true);
        var plan = Plan(DevcontainerCommand.VisibleStartInfo([cli!, "up", "--workspace-folder", At("src/app")], null, windows: true));

        // Assert
        await Assert.That(cli).IsEqualTo(At("AppData/npm/devcontainer.cmd"));
        await Assert.That(plan.How).IsEqualTo(WindowsStart.ThroughCmd);
    }

    private const string DevcontainerScript = @"node_modules\@devcontainers\cli\devcontainer.js";

    /// <summary>npm's global folder in AppData with the devcontainer CLI as npm 11 installs it, node.exe beside it or not.</summary>
    private string NpmGlobalDevcontainer(bool nodeBeside)
    {
        Place("AppData/npm/devcontainer", "AppData/npm/node_modules/@devcontainers/cli/devcontainer.js");
        if (nodeBeside) Place("AppData/npm/node.exe");
        return PlaceShim("AppData/npm/devcontainer.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, DevcontainerScript));
    }

    [Test]
    [Arguments("R&D")]
    [Arguments("\"&|<>^%!")]
    public async Task DevcontainerUpStartsNodeWithAFolderWithCmdMetacharactersIntact(string name)
    {
        // Arrange: devcontainer.cmd would let cmd.exe parse the folder again; erikterm starts its node.exe instead
        NpmGlobalDevcontainer(nodeBeside: true);
        string cli = ContainerEngine.DevcontainerCliOutsidePath(At("home"), At("AppData"), windows: true)!;
        string folder = At("src/" + name);

        // Act
        var psi = DevcontainerCommand.VisibleStartInfo([cli, "up", "--workspace-folder", folder, "--docker-path", "docker"], null, windows: true);
        var plan = Plan(psi);
        string[] argv = [psi.FileName, .. psi.ArgumentList];

        // Assert: node.exe starts directly, and the CRT splits its command line back into the same folder
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(At("AppData/npm/node.exe"));
        await Assert.That(WindowsLaunch.ReparsedArguments(plan, psi)).IsEmpty();
        await Assert.That(WindowsCommandLine.Parse(WindowsCommandLine.Build(argv)).ToArray()).IsEquivalentTo(
            [At("AppData/npm/node.exe"), At("AppData/npm/node_modules/@devcontainers/cli/devcontainer.js"), "up", "--workspace-folder", folder, "--docker-path", "docker"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task DevcontainerUpFindsNodeOnPathWhenItIsNotBesideTheShim()
    {
        // Arrange
        string cli = NpmGlobalDevcontainer(nodeBeside: false);
        Place("nodejs/node.exe");

        // Act
        var psi = DevcontainerCommand.VisibleStartInfo([cli, "up"], At("nodejs"), windows: true);

        // Assert
        await Assert.That(Plan(psi).How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(psi.FileName).IsEqualTo(At("nodejs/node.exe"));
    }

    [Test]
    public async Task DevcontainerUpRunsTheShimThroughCmdWhenThereIsNoNodeExe()
    {
        // Arrange: no node.exe beside the shim or on PATH
        string cli = NpmGlobalDevcontainer(nodeBeside: false);

        // Act
        var psi = DevcontainerCommand.VisibleStartInfo([cli, "up"], At("nowhere"), windows: true);

        // Assert
        await Assert.That(psi.FileName).IsEqualTo(cli);
        await Assert.That(Plan(psi).How).IsEqualTo(WindowsStart.ThroughCmd);
    }

    [Test]
    public async Task ToolRunnerStartsAnNpmShimThroughItsNodeOnWindowsOnly()
    {
        // Arrange
        string cli = NpmGlobalDevcontainer(nodeBeside: true);
        string[] argv = ["devcontainer", "read-configuration", "--workspace-folder", At("R&D")];

        // Act
        var onWindows = ToolRunner.StartInfo(cli, argv, null, windows: true);
        var elsewhere = ToolRunner.StartInfo(cli, argv, null, windows: false);

        // Assert
        await Assert.That(onWindows.FileName).IsEqualTo(At("AppData/npm/node.exe"));
        await Assert.That(onWindows.ArgumentList.ToArray()).IsEquivalentTo(
            [At("AppData/npm/node_modules/@devcontainers/cli/devcontainer.js"), "read-configuration", "--workspace-folder", At("R&D")], CollectionOrdering.Matching);
        await Assert.That(elsewhere.FileName).IsEqualTo(cli);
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

    // ---- npm .cmd shims (agents) ------------------------------------------------------------------------------

    /// <summary>A prompt with every character cmd.exe would take as an operator, a variable or an escape.</summary>
    private const string HostilePrompt = "fix \"the bug\" & echo pwned | more < in > out ^ 100% !PATH!";

    private const string CopilotScript = @"node_modules\@github\copilot\index.js";

    /// <summary>Writes <paramref name="text"/> to the shim (path relative to the root) exactly as given, and returns its full path.</summary>
    private string PlaceShim(string relative, string text)
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A global npm folder as npm 11 leaves it for Copilot CLI: the three launchers and the package, node.exe beside them or not.</summary>
    private string NpmGlobalCopilot(string template = NpmShimFixtures.Shebang902, bool nodeBeside = false)
    {
        Place("npm/copilot", "npm/copilot.ps1", "npm/node_modules/@github/copilot/index.js");
        if (nodeBeside) Place("npm/node.exe");
        return PlaceShim("npm/copilot.cmd", NpmShimFixtures.Shim(template, CopilotScript));
    }

    /// <summary>A search directory as WindowsCommandLine joins it (dir + name), so a Linux temp folder works.</summary>
    private string Dir(string relative) => At(relative) + Path.DirectorySeparatorChar;

    private static Func<string, string?> OnPath(params string[] dirs) => name => WindowsCommandLine.ResolveProgram(name, dirs, File.Exists);

    [Test]
    [Arguments(NpmShimFixtures.Shebang902)]
    [Arguments(NpmShimFixtures.Shebang500)]
    public async Task AnNpmShimRunsTheNodeBesideItWithTheScript(string template)
    {
        // Arrange
        string shim = NpmGlobalCopilot(template, nodeBeside: true);

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(target).IsNotNull();
        await Assert.That(target!.Program).IsEqualTo(At("npm/node.exe"));
        await Assert.That(target.Arguments.ToArray()).IsEquivalentTo([At("npm/node_modules/@github/copilot/index.js")], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(NpmShimFixtures.Shebang902)]
    [Arguments(NpmShimFixtures.Shebang500)]
    public async Task AnNpmShimWithoutNodeBesideItRunsTheNodeOnPath(string template)
    {
        // Arrange
        string shim = NpmGlobalCopilot(template);
        Place("nodejs/node.exe");

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, OnPath(Dir("nodejs")));

        // Assert
        await Assert.That(target?.Program).IsEqualTo(At("nodejs/node.exe"));
    }

    [Test]
    public async Task AnNpmShimWhoseNodeIsNoExeIsNotResolved()
    {
        // Arrange: node on PATH only as a batch file (or not at all)
        string shim = NpmGlobalCopilot();

        // Act
        var viaCmd = NpmShim.Resolve(shim, File.Exists, _ => At("nvm/node.cmd"));
        var none = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(viaCmd).IsNull();
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task AShebangsArgumentsComeBeforeTheScript()
    {
        // Arrange: #!/usr/bin/env -S node --no-warnings
        Place("npm/node.exe", "npm/node_modules/tool/cli.js");
        string shim = PlaceShim("npm/tool.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, @"node_modules\tool\cli.js", args: "--no-warnings"));

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(target!.Arguments.ToArray()).IsEquivalentTo(["--no-warnings", At("npm/node_modules/tool/cli.js")], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AShimForAnExeRunsTheExe()
    {
        // Arrange
        Place("npm/node_modules/tool/bin/tool.exe");
        string shim = PlaceShim("npm/tool.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Native, @"node_modules\tool\bin\tool.exe"));

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(target?.Program).IsEqualTo(At("npm/node_modules/tool/bin/tool.exe"));
        await Assert.That(target!.Arguments).IsEmpty();
    }

    [Test]
    public async Task AShimWithLfLineEndsIsStillRecognised()
    {
        // Arrange: a checkout or copy that turned CRLF into LF
        Place("npm/node.exe", "npm/node_modules/@github/copilot/index.js");
        string shim = PlaceShim("npm/copilot.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, CopilotScript).Replace("\r\n", "\n", StringComparison.Ordinal));

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(target?.Program).IsEqualTo(At("npm/node.exe"));
    }

    [Test]
    [Arguments("@echo off\r\nnode \"%~dp0\\node_modules\\@github\\copilot\\index.js\" %*\r\n")] // hand-written
    [Arguments("@ECHO off\r\nGOTO start\r\n")] // cut short
    public async Task ACmdThatIsNoCmdShimIsNotResolved(string text)
    {
        // Arrange
        Place("npm/node.exe", "npm/node_modules/@github/copilot/index.js");
        string shim = PlaceShim("npm/copilot.cmd", text);

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(target).IsNull();
    }

    [Test]
    [Arguments("\"%_prog%\"  \"%dp0%", "\"%_prog%\"  & calc & \"%dp0%")] // a command slipped onto the last line
    [Arguments("CALL :find_dp0\r\n", "CALL :find_dp0\r\nSET NODE_OPTIONS=--require=x\r\n")] // an extra line
    [Arguments("SET \"_prog=node\"", "SET \"_prog=C:\\other\\node\"")] // another interpreter
    [Arguments(" %*\r\n", " %* --extra\r\n")] // extra arguments
    public async Task AnAlteredShimIsNotResolved(string find, string replace)
    {
        // Arrange
        Place("npm/node.exe", "npm/node_modules/@github/copilot/index.js");
        string text = NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, CopilotScript).Replace(find, replace, StringComparison.Ordinal);
        string shim = PlaceShim("npm/copilot.cmd", text);

        // Act
        var target = NpmShim.Resolve(shim, File.Exists, _ => null);

        // Assert
        await Assert.That(text).IsNotEqualTo(NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, CopilotScript));
        await Assert.That(target).IsNull();
    }

    [Test]
    public async Task AShimWhoseScriptIsGoneOrThatIsTooLongIsNotResolved()
    {
        // Arrange
        Place("npm/node.exe");
        string gone = PlaceShim("npm/copilot.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, CopilotScript));
        Place("npm/node_modules/@github/copilot/index.js");
        string padded = PlaceShim("npm/big.cmd", NpmShimFixtures.Shim(NpmShimFixtures.Shebang902, CopilotScript) + new string('\n', NpmShim.MaxBytes));

        // Act
        var whenGone = NpmShim.Parse(File.ReadAllText(gone), At("npm/missing"), File.Exists, _ => null);
        var whenPadded = NpmShim.Resolve(padded, File.Exists, _ => null);

        // Assert
        await Assert.That(whenGone).IsNull();
        await Assert.That(whenPadded).IsNull();
    }

    [Test]
    public async Task AnAgentPaneStartsTheShimsNodeDirectlyWithThePromptIntact()
    {
        // Arrange: New Agent Worktree runs ["copilot", "-i", prompt]; only copilot.cmd (and the bash script) are on PATH
        NpmGlobalCopilot(nodeBeside: true);
        string[] search = [Dir("npm")];
        string[] argv = ["copilot", "-i", HostilePrompt];

        // Act
        var launch = WindowsCommandLine.Launch("copilot", argv, search, File.Exists,
            shim => NpmShim.Resolve(shim, File.Exists, OnPath(search)), "C:\\Windows\\System32\\cmd.exe", _ => false);
        var plan = WindowsLaunch.Resolve(launch!.Value.Application, [], File.Exists);

        // Assert: node.exe starts (no cmd.exe), and the CRT splits the command line back into the same prompt
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
        await Assert.That(plan.Program).IsEqualTo(At("npm/node.exe"));
        await Assert.That(WindowsCommandLine.Parse(launch.Value.CommandLine).ToArray()).IsEquivalentTo(
            [At("npm/node.exe"), At("npm/node_modules/@github/copilot/index.js"), "-i", HostilePrompt], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnyOtherBatchFileInAPaneStillRunsThroughCmd()
    {
        // Arrange
        PlaceShim("bin/tool.cmd", "@echo off\r\nnode \"%~dp0\\tool.js\" %*\r\n");
        string[] search = [Dir("bin")];

        // Act
        var launch = WindowsCommandLine.Launch("tool", ["tool", "x"], search, File.Exists,
            shim => NpmShim.Resolve(shim, File.Exists, OnPath(search)), "C:\\Windows\\System32\\cmd.exe", _ => false);
        var exe = WindowsCommandLine.Launch("tool.cmd", ["tool.cmd", "x"], search, File.Exists, _ => null, "C:\\Windows\\System32\\cmd.exe", _ => false);

        // Assert: a bare name finds no .exe and the .cmd isn't a shim: nothing to start; by its name it goes through cmd
        await Assert.That(launch).IsNull();
        await Assert.That(exe!.Value.Application).IsEqualTo("C:\\Windows\\System32\\cmd.exe");
    }

    [Test]
    public async Task AnExeOfTheSameNameWinsOverTheShim()
    {
        // Arrange
        NpmGlobalCopilot(nodeBeside: true);
        Place("bin/copilot.exe");
        string[] search = [Dir("bin"), Dir("npm")];

        // Act
        var launch = WindowsCommandLine.Launch("copilot", ["copilot"], search, File.Exists,
            shim => NpmShim.Resolve(shim, File.Exists, OnPath(search)), "C:\\Windows\\System32\\cmd.exe", _ => false);

        // Assert
        await Assert.That(launch!.Value.Application).IsEqualTo(At("bin/copilot.exe"));
    }

    [Test]
    public async Task NpmInstalledAgentsAreOfferedAndAnyOtherBatchFileIsNot()
    {
        // Arrange: copilot from npm, codex as a hand-written .cmd
        NpmGlobalCopilot(nodeBeside: true);
        PlaceShim("npm/codex.cmd", "@echo off\r\nnode \"%~dp0\\codex.js\" %*\r\n");

        // Act
        var agents = WindowWorktrees<Pane>.AvailableAgents(WorktreeLauncher.BuiltIn, At("npm"), windows: true);

        // Assert
        await Assert.That(agents.Select(a => a.Command).ToArray()).IsEquivalentTo(["copilot"]);
    }

    [Test]
    public async Task ResumeAcceptsAnExeOrAnNpmShimButNoOtherBatchFile()
    {
        // Arrange
        string shim = NpmGlobalCopilot(nodeBeside: true);
        string other = PlaceShim("npm/codex.cmd", "@echo off\r\nnode \"%~dp0\\codex.js\" %*\r\n");
        string exe = Place("bin/claude.exe");

        // Act
        bool shimStarts = ToolRunner.StartsAgent(shim, At("npm"), windows: true);
        bool otherStarts = ToolRunner.StartsAgent(other, At("npm"), windows: true);
        bool exeStarts = ToolRunner.StartsAgent(exe, At("npm"), windows: true);

        // Assert
        await Assert.That(shimStarts).IsTrue();
        await Assert.That(otherStarts).IsFalse();
        await Assert.That(exeStarts).IsTrue();
    }

    [Test]
    public async Task WithEnvStartsAnNpmAgentThroughItsNodeWithTheProfileSet()
    {
        // Arrange: an automation's profile on Windows: erikterm cli with-env COPILOT_HOME=... -- copilot
        string shim = NpmGlobalCopilot(nodeBeside: true);
        var env = new Dictionary<string, string> { ["COPILOT_HOME"] = At("R&D/.copilot-work") };

        // Act
        var psi = ErikTerm.App.Cli.AutomationCli.WithEnvStartInfo(shim, ["copilot", "--banner"], env, null, windows: true);
        var plan = Plan(psi);

        // Assert
        await Assert.That(psi.FileName).IsEqualTo(At("npm/node.exe"));
        await Assert.That(psi.ArgumentList.ToArray()).IsEquivalentTo([At("npm/node_modules/@github/copilot/index.js"), "--banner"], CollectionOrdering.Matching);
        await Assert.That(psi.Environment["COPILOT_HOME"]).IsEqualTo(At("R&D/.copilot-work"));
        await Assert.That(plan.How).IsEqualTo(WindowsStart.Direct);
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
        ["src/ErikTerm.App/Cli/AutomationCli.cs"] = 1,
        ["src/ErikTerm.App/Cli/DevcontainerCommand.cs"] = 1,
        ["src/ErikTerm.App/Cli/SshCommand.cs"] = 2,
        ["src/ErikTerm.App/Compare/GitTool.cs"] = 1,
        ["src/ErikTerm.App/Compare/MergeTool.cs"] = 1,
        ["src/ErikTerm.App/Host/ProcessNotifications.cs"] = 1,
        ["src/ErikTerm.App/Integrations/ToolRunner.cs"] = 2,
        ["src/ErikTerm.App/Native/SleepBlock.cs"] = 1, // Linux and macOS only: Windows has a system call for it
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
