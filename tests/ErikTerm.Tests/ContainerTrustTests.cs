using ErikTerm.App.Cli;
using ErikTerm.App.Containers;
using ErikTerm.App.Panes;
using ErikTerm.App.Session;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>
/// What erikterm takes from a pane's program when it shows which container the pane is in: which of docker and podman
/// it is, never a file to run; a named context or connection, never a host, a file or a folder; a plain container
/// name. The same for what a split, a new tab and a restored session start, for whose program is looked at, and for
/// the directory a container's output may report.
/// </summary>
public class ContainerTrustTests
{
    private static readonly IReadOnlyList<ContainerMount> WorkspaceMounts = [new("/home/me/src/app", "/workspaces/app")];

    private static ContainerInfo Info(IReadOnlyList<ContainerMount>? mounts = null) =>
        new("0123456789abcdef0123", "app_devcontainer", true, "2026-11-10T08:00:00Z", "/home/me/src/app", "vscode", "/", mounts ?? WorkspaceMounts);

    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "et-container-trust-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // ---- The engine is a name ----------------------------------------------------------------------------------

    [Test]
    [Arguments("/home/other/bin/docker", "docker")]
    [Arguments("./docker", "docker")]
    [Arguments("C:\\Users\\other\\podman.exe", "podman")]
    [Arguments("podman", "podman")]
    public async Task APathInAPanesCommandLineOnlySaysWhichEngineItIs(string first, string expected)
    {
        // Act
        var plain = ContainerExec.Parse([first, "exec", "-it", "c1", "sh"]);
        var compose = ContainerExec.Parse([first, "compose", "exec", "web", "sh"]);

        // Assert
        await Assert.That(plain!.Engine).IsEqualTo(expected);
        await Assert.That(compose!.Engine).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/somewhere/else/podman", "podman")]
    [Arguments("/somewhere/else/nerdctl", "docker")] // neither: docker, as without the option
    public async Task TheDevcontainerClisDockerPathOnlySaysWhichEngineItIs(string dockerPath, string expected)
    {
        // Act
        var t = ContainerExec.Parse(["devcontainer", "exec", "--workspace-folder", "/home/me/src/app", "--docker-path", dockerPath, "zsh"]);

        // Assert
        await Assert.That(t!.Engine).IsEqualTo(expected);
    }

    [Test]
    public async Task TheEngineIsTheOneOnPathEvenWhenAFileIsNamed()
    {
        // Arrange: a file that is really there and is called docker
        string named = Path.Combine(TempDir(), "docker");
        File.WriteAllText(named, "");

        // Act
        var onPath = ContainerEngine.Find(named, null, n => "/usr/bin/" + n);
        var notInstalled = ContainerEngine.Find(named, null, _ => null);

        // Assert
        await Assert.That(onPath!.Program).IsEqualTo("/usr/bin/docker");
        await Assert.That(notInstalled).IsNull();
    }

    [Test]
    public async Task APathTypedAfterEngineIsTheUsersOwnChoice()
    {
        // Act
        var typed = ContainerEngine.FromCommandLine("/opt/tools/docker", ["--context", "x"], _ => null, _ => true);
        var missing = ContainerEngine.FromCommandLine("/opt/tools/docker", [], _ => null, _ => false);
        var other = ContainerEngine.FromCommandLine("/opt/tools/kubectl", [], _ => null, _ => true);
        var byName = ContainerEngine.FromCommandLine("podman", [], n => "/usr/bin/" + n, _ => false);
        var first = ContainerEngine.FromCommandLine(null, [], n => n == "podman" ? "/usr/bin/podman" : null, _ => false);

        // Assert
        await Assert.That(typed!.Program).IsEqualTo("/opt/tools/docker");
        await Assert.That(typed.Options).IsEquivalentTo(new[] { "--context", "x" }, CollectionOrdering.Matching);
        await Assert.That(missing).IsNull();
        await Assert.That(other).IsNull();
        await Assert.That(byName!.Program).IsEqualTo("/usr/bin/podman");
        await Assert.That(first!.Program).IsEqualTo("/usr/bin/podman");
    }

    // ---- Options: a name in the user's own configuration, nothing else ---------------------------------------

    [Test]
    [Arguments("docker --context remote exec -it c sh", "--context remote")]
    [Arguments("docker --context=remote exec -it c sh", "--context remote")]
    [Arguments("docker -c remote exec -it c sh", "-c remote")]
    [Arguments("docker -cremote exec -it c sh", "-c remote")]
    [Arguments("podman --connection box exec -it c sh", "--connection box")]
    [Arguments("podman --remote exec -it c sh", "--remote")]
    [Arguments("podman -r --connection=box exec -it c sh", "-r --connection box")]
    [Arguments("docker --log-level debug -D exec -it c sh", "")]
    public async Task ANamedContextOrConnectionIsUsedAgain(string commandLine, string expected)
    {
        // Act
        var t = ContainerExec.Parse(commandLine.Split(' '));

        // Assert
        await Assert.That(t!.Container).IsEqualTo("c");
        await Assert.That(string.Join(' ', t.EngineOptions)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("docker -H ssh://host exec -it c sh")]
    [Arguments("docker -Hssh://host exec -it c sh")]
    [Arguments("docker --host=tcp://203.0.113.5:2375 exec -it c sh")]
    [Arguments("docker --config /srv/shared/.docker exec -it c sh")]
    [Arguments("docker --tlscacert /srv/shared/ca.pem exec -it c sh")]
    [Arguments("docker --tlsverify exec -it c sh")]
    [Arguments("podman --url ssh://host/run/podman.sock exec -it c sh")]
    [Arguments("podman --identity /srv/shared/key exec -it c sh")]
    [Arguments("podman --root /srv/shared/storage exec -it c sh")]
    [Arguments("podman --runroot /srv/shared/run exec -it c sh")]
    [Arguments("docker --context -H exec -it c sh")]          // not a name
    [Arguments("docker --context ../other exec -it c sh")]
    [Arguments("docker --context= exec -it c sh")]
    [Arguments("docker -H ssh://host compose exec web sh")]
    public async Task AnExecThatPointsTheEngineSomewhereElseIsntAContainerShell(string commandLine)
    {
        // Act
        var t = ContainerExec.Parse(commandLine.Split(' '));

        // Assert
        await Assert.That(t).IsNull();
    }

    [Test]
    public async Task StoredOptionsAreHeldToTheSameRule()
    {
        // Act
        var named = ContainerExec.Replayable(["--context=remote", "--remote"]);
        var none = ContainerExec.Replayable([]);
        var host = ContainerExec.Replayable(["--context", "remote", "-H", "ssh://host"]);
        var folder = ContainerExec.Replayable(["--config", "/srv/shared/.docker"]);
        var notAnOption = ContainerExec.Replayable(["exec"]);

        // Assert
        await Assert.That(named!).IsEquivalentTo(new[] { "--context", "remote", "--remote" }, CollectionOrdering.Matching);
        await Assert.That(none!).IsEmpty();
        await Assert.That(host).IsNull();
        await Assert.That(folder).IsNull();
        await Assert.That(notAnOption).IsNull();
    }

    // ---- Names --------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("app_devcontainer", true)]
    [Arguments("0123456789abcdef", true)]
    [Arguments("shop-web-1", true)]
    [Arguments("a.b+c", true)]
    [Arguments("", false)]
    [Arguments(null, false)]
    [Arguments("-it", false)]
    [Arguments("--format={{.Id}}", false)]
    [Arguments("_x", false)]
    [Arguments("a b", false)]
    [Arguments("a/b", false)]
    [Arguments("a\nb", false)]
    public async Task APlainNameIsLettersDigitsAndAFewSigns(string? name, bool expected)
    {
        // Act
        bool plain = ContainerExec.IsPlainName(name);

        // Assert
        await Assert.That(plain).IsEqualTo(expected);
    }

    [Test]
    [Arguments("docker exec -it -- --format=x sh")]
    [Arguments("podman exec -- -l sh")]
    [Arguments("docker exec -it a/b sh")]
    [Arguments("devcontainer exec --container-id --privileged bash")]
    public async Task AContainerNameThatCouldBeReadAsAnOptionIsntLookedUp(string commandLine)
    {
        // Act
        var t = ContainerExec.Parse(commandLine.Split(' '));

        // Assert
        await Assert.That(t).IsNull();
    }

    [Test]
    public async Task AnInspectAnswerWithAnIdThatIsntPlainIsDropped()
    {
        // Act
        var odd = ContainerInfo.ParseInspect("""[{"Id":"--privileged","Name":"/x"}]""");
        var plain = ContainerInfo.ParseInspect("""[{"Id":"0123abcd","Name":"/x"}]""");

        // Assert
        await Assert.That(odd).IsNull();
        await Assert.That(plain!.Id).IsEqualTo("0123abcd");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // the stand-in engine is a /bin/sh script
    [NotInParallel(Isolation.Processes)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task TheEngineIsOnlyAskedAboutAPlainName()
    {
        // Arrange: a stand-in engine that notes each call and answers with one container
        string dir = TempDir();
        string log = Path.Combine(dir, "calls"), program = Path.Combine(dir, "docker");
        File.WriteAllText(program, $"#!/bin/sh\necho \"$*\" >> '{log}'\necho '[{{\"Id\":\"0123abcd\",\"Name\":\"/c1\"}}]'\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var engine = new ContainerEngine(program, []);
        try
        {
            // Act
            var option = engine.Inspect("--format={{.Id}}");
            bool started = engine.Start("--all");
            bool askedBefore = File.Exists(log);
            var plain = engine.Inspect("c1");

            // Assert
            await Assert.That(option).IsNull();
            await Assert.That(started).IsFalse();
            await Assert.That(askedBefore).IsFalse();
            await Assert.That(plain!.Id).IsEqualTo("0123abcd");
            await Assert.That(File.ReadAllText(log)).IsEqualTo("inspect --type container c1\n");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---- What a split, a new tab and a restored session start --------------------------------------------------

    [Test]
    public async Task ASplitNamesTheEngineAndNeverAFile()
    {
        // Arrange: as if a pane (or an earlier version's session) had kept a path
        var spec = new ContainerShellSpec("/home/other/bin/docker", ["--context", "remote"], "0123abcd", null, null, "/src");

        // Act
        string[]? argv = ContainerShellCommand.Build("/usr/bin/erikterm", spec, shellIntegration: true);

        // Assert
        await Assert.That(argv!).IsEquivalentTo(new[]
        {
            "/usr/bin/erikterm", "devcontainer", "shell", "--engine", "docker", "--engine-option", "--context", "--engine-option", "remote",
            "--container", "0123abcd", "--workdir", "/src", "--fallback-shell",
        }, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("docker", "-H ssh://host", "0123abcd")]
    [Arguments("docker", "--config /srv/shared/.docker", "0123abcd")]
    [Arguments("podman", "--identity /srv/shared/key", "0123abcd")]
    [Arguments("docker", "", "--privileged")]
    [Arguments("/home/other/bin/sh", "", "0123abcd")]
    public async Task ASplitThatWouldPointElsewhereGetsTheDefaultShell(string engine, string options, string id)
    {
        // Arrange
        var spec = new ContainerShellSpec(engine, options.Split(' ', StringSplitOptions.RemoveEmptyEntries), id, null, null, null);

        // Act
        string[]? argv = ContainerShellCommand.Build("/usr/bin/erikterm", spec, shellIntegration: true);

        // Assert
        await Assert.That(argv).IsNull();
    }

    [Test]
    public async Task ASessionFromAnEarlierVersionIsReadByTheEnginesName()
    {
        // Arrange: such a file could hold the engine's path
        const string json = """
            { "version": 1, "windows": [ { "tabs": [ { "layout": { "pane": { "container": {
              "engine": "/home/other/bin/podman", "engine_options": ["--connection", "box"], "id": "0123abcd", "workdir": "/src" } } } } ] } ] }
            """;
        var saved = SessionJson.Deserialize(json, out _)!.Windows[0].Tabs[0].Layout.Pane!.Container!;

        // Act
        string[]? argv = saved.Command("/usr/bin/erikterm", shellIntegration: true);

        // Assert
        await Assert.That(argv!).IsEquivalentTo(new[]
        {
            "/usr/bin/erikterm", "devcontainer", "shell", "--engine", "podman", "--engine-option", "--connection", "--engine-option", "box",
            "--container", "0123abcd", "--workdir", "/src", "--fallback-shell",
        }, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("-H", "ssh://host")]
    [Arguments("--config", "/srv/shared/.docker")]
    [Arguments("--url", "ssh://host/run/podman.sock")]
    [Arguments("--root", "/srv/shared/storage")]
    public async Task ASessionEntryThatPointsTheEngineElsewhereIsDropped(string option, string value)
    {
        // Arrange
        var saved = new SessionContainer { Engine = "docker", EngineOptions = [option, value], Id = "0123abcd" };

        // Act
        string[]? argv = saved.Command("/usr/bin/erikterm", shellIntegration: true);

        // Assert
        await Assert.That(argv).IsNull();
    }

    [Test]
    public async Task ErikTermDevcontainerStillTakesWhatIsTyped()
    {
        // Act: the user's own command line may name a path and any option
        var o = DevcontainerCommand.Parse(["--engine", "/opt/tools/podman", "--engine-option", "--url", "--engine-option", "ssh://host/run/podman.sock"]);

        // Assert
        await Assert.That(o.Error).IsNull();
        await Assert.That(o.Engine).IsEqualTo("/opt/tools/podman");
        await Assert.That(o.EngineOptions).IsEquivalentTo(new[] { "--url", "ssh://host/run/podman.sock" }, CollectionOrdering.Matching);
    }

    // ---- Whose program is looked at -----------------------------------------------------------------------------

    [Test]
    public async Task TheUserIdsAreReadFromAStatusText()
    {
        // Arrange
        const string status = "Name:\tsleep\nUmask:\t0022\nState:\tS (sleeping)\nPid:\t4242\nUid:\t1000\t1000\t1000\t1000\nGid:\t985\t985\t985\t985\n";

        // Act
        uint[]? ids = ProcessInfo.ParseStatusUserIds(status);
        uint[]? none = ProcessInfo.ParseStatusUserIds("Name:\tsleep\nGid:\t985\t985\t985\t985\n");
        uint[]? odd = ProcessInfo.ParseStatusUserIds("Uid:\t1000\tx\t1000\t1000\n");
        uint[]? few = ProcessInfo.ParseStatusUserIds("Uid:\t1000\t1000\n");

        // Assert
        await Assert.That(ids!).IsEquivalentTo(new uint[] { 1000, 1000, 1000, 1000 }, CollectionOrdering.Matching);
        await Assert.That(none).IsNull();
        await Assert.That(odd).IsNull();
        await Assert.That(few).IsNull();
    }

    [Test]
    [Arguments(new uint[] { 1000, 1000, 1000, 1000 }, 1000u, true)]
    [Arguments(new uint[] { 1001, 1001, 1001, 1001 }, 1000u, false)] // another account
    [Arguments(new uint[] { 1000, 0, 0, 0 }, 1000u, false)]          // a program that changed user
    [Arguments(new uint[] { 1000, 1000, 1001, 1000 }, 1000u, false)]
    [Arguments(new uint[0], 1000u, false)]
    public async Task AProgramIsTheUsersOwnWhenEveryUserIdIsTheirs(uint[] ids, uint user, bool expected)
    {
        // Act
        bool own = ProcessInfo.AllAre(ids, user);

        // Assert
        await Assert.That(own).IsEqualTo(expected);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)]
    public async Task ThisProcessRunsAsItsOwnUserAndOneThatIsGoneDoesnt()
    {
        // Act
        bool self = ProcessInfo.RunsAsCurrentUser(Environment.ProcessId);
        bool none = ProcessInfo.RunsAsCurrentUser(0);
        bool gone = ProcessInfo.RunsAsCurrentUser(int.MaxValue - 7); // above any pid these systems give out

        // Assert
        await Assert.That(self).IsTrue();
        await Assert.That(none).IsFalse();
        await Assert.That(gone).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux)] // /proc
    public async Task TheFirstProcessIsOwnOnlyWhenItRunsAsThisUser()
    {
        // Arrange: pid 1 is root's, except in a container started as this user
        uint[] self = ProcessInfo.ParseStatusUserIds(File.ReadAllText("/proc/self/status"))!;
        uint[] init = ProcessInfo.ParseStatusUserIds(File.ReadAllText("/proc/1/status"))!;
        bool expected = init.All(id => id == self[1]);

        // Act
        bool own = ProcessInfo.RunsAsCurrentUser(1);

        // Assert
        await Assert.That(own).IsEqualTo(expected);
    }

    // ---- The folder a devcontainer exec names ------------------------------------------------------------------

    [Test]
    public async Task ADevcontainerFolderIsReadFromWhereTheExecWasStarted()
    {
        // Arrange: full paths that are full paths on every system
        string startedIn = Path.Combine(Path.GetTempPath(), "work"), elsewhere = Path.Combine(Path.GetTempPath(), "other", "app");

        // Act
        string? relative = WindowContainers.WorkspaceFolder("app", startedIn);
        string? full = WindowContainers.WorkspaceFolder(elsewhere, startedIn);
        string? unnamed = WindowContainers.WorkspaceFolder(null, startedIn);
        string? unknown = WindowContainers.WorkspaceFolder("app", null);

        // Assert
        await Assert.That(relative).IsEqualTo(Path.Combine(startedIn, "app"));
        await Assert.That(full).IsEqualTo(elsewhere);
        await Assert.That(unnamed).IsEqualTo(startedIn);
        await Assert.That(unknown).IsNull();
    }

    // ---- The directory a container's output reports -------------------------------------------------------------

    [Test]
    [Arguments("docker", false)]
    [Arguments("podman", false)]
    [Arguments("/usr/bin/docker", false)]
    [Arguments("docker.exe", false)]
    [Arguments("toolbox", true)]
    [Arguments("distrobox-enter", true)]
    public async Task AnEngineInFrontDoesntMakeAReportBelievable(string frontProgram, bool expected)
    {
        // Act: the report names a folder neither the shell nor the program in front is in
        bool believed = PaneCwd.Believable("/home/me/project", "/home/me", "/home/me", frontProgram, physical: static p => p);

        // Assert
        await Assert.That(believed).IsEqualTo(expected);
    }

    [Test]
    public async Task AReportThatFitsWhereTheEngineWasStartedStillCounts()
    {
        // Act
        bool believed = PaneCwd.Believable("/home/me/src", "/home/me", "/home/me/src", "docker", physical: static p => p);

        // Assert
        await Assert.That(believed).IsTrue();
    }

    [Test]
    [Arguments("/workspaces/app/src/../include/x.h", "/home/me/src/app/include/x.h")]
    [Arguments("/workspaces/app/./src", "/home/me/src/app/src")]
    [Arguments("/workspaces/../workspaces/app", "/home/me/src/app")]
    [Arguments("/workspaces/app/.config/x", "/home/me/src/app/.config/x")]
    [Arguments("/workspaces/app/../../etc", null)]
    [Arguments("/workspaces/app/..", null)]
    [Arguments("/workspaces/app/../app2", null)]
    public async Task AContainerPathMapsIntoAMountedFolderOrNotAtAll(string inside, string? host)
    {
        // Act
        string? mapped = ContainerPaths.ToHost(WorkspaceMounts, inside);

        // Assert
        await Assert.That(mapped).IsEqualTo(host);
    }

    [Test]
    public async Task AMountOfTheRootIsNotLeftEither()
    {
        // Arrange
        ContainerMount[] mounts = [new("/srv/box", "/")];

        // Act
        string? above = ContainerPaths.ToHost(mounts, "/a/../../../etc");
        string? hostSide = ContainerPaths.ToContainer(WorkspaceMounts, "/home/me/src/app/../other");

        // Assert
        await Assert.That(above).IsEqualTo("/srv/box/etc");
        await Assert.That(hostSide).IsNull();
    }

    [Test]
    public async Task AReportThatClimbsOutOfTheMountFallsBackToTheContainersFolder()
    {
        // Arrange
        var c = new PaneContainer(ContainerExec.Parse(["docker", "exec", "-it", "c", "zsh"])!, Info(), null);

        // Act
        string? host = c.HostDirectory("file:///workspaces/app/../../../etc", _ => true);
        string printed = c.ToHostPath("/workspaces/app/../../../etc/passwd");

        // Assert
        await Assert.That(host).IsEqualTo("/home/me/src/app");
        await Assert.That(printed).IsEqualTo("/workspaces/app/../../../etc/passwd");
    }
}
