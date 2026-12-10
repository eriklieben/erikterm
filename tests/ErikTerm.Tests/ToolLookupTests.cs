using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;

namespace ErikTerm.Tests;

/// <summary>Tools are started by the full path found on PATH: a bare name would also find a file in the current directory.</summary>
public class ToolLookupTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "erikterm-tool-lookup-" + Guid.NewGuid().ToString("N"));

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string PlaceFakeGit()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, OperatingSystem.IsWindows() ? "git.exe" : "git");
        File.WriteAllText(path, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Test]
    public async Task GitIsStartedByItsFullPathFromPath()
    {
        // Arrange
        string git = PlaceFakeGit();

        // Act
        var psi = GitTool.StartInfo(null, ["version"], null, _dir);

        // Assert
        await Assert.That(psi).IsNotNull();
        await Assert.That(psi!.FileName).IsEqualTo(git);
        await Assert.That(Path.IsPathRooted(psi.FileName)).IsTrue();
    }

    [Test]
    public async Task GitThatIsNotOnPathIsNotStartedByBareName()
    {
        // Arrange
        Directory.CreateDirectory(_dir);

        // Act
        var psi = GitTool.StartInfo(null, ["version"], null, _dir);

        // Assert
        await Assert.That(psi).IsNull();
    }

    [Test]
    public async Task AToolThatIsNotOnPathReportsThatInsteadOfBeingStartedByBareName()
    {
        // Arrange
        string[] argv = ["erikterm-no-such-tool-" + Guid.NewGuid().ToString("N")];

        // Act
        var result = ToolRunner.Run(argv, null, 1000);

        // Assert
        await Assert.That(result.Ok).IsFalse();
        await Assert.That(result.StartError).IsEqualTo($"{argv[0]} isn't on PATH");
    }

    /// <summary>The Azure CLI's Windows layout: CLI2\python.exe, and in CLI2\wbin az.cmd beside a bash script named az.</summary>
    private (string Wbin, string Python) PlaceFakeAzureCli(bool withPython = true)
    {
        string cli = Path.Combine(_dir, "CLI2"), wbin = Path.Combine(cli, "wbin");
        Directory.CreateDirectory(wbin);
        File.WriteAllText(Path.Combine(wbin, "az"), "#!/usr/bin/env bash\n");
        File.WriteAllText(Path.Combine(wbin, "az.cmd"), "@echo off\n");
        string python = Path.Combine(cli, "python.exe");
        if (withPython) File.WriteAllText(python, "");
        return (wbin, python);
    }

    [Test]
    public async Task OnWindowsAzIsFoundAsItsLauncherNotTheBashScriptBesideIt()
    {
        // Arrange
        var (wbin, _) = PlaceFakeAzureCli();

        // Act
        string? found = ToolRunner.Search("az", wbin, windows: true);

        // Assert
        await Assert.That(found).IsEqualTo(Path.Combine(wbin, "az.cmd"));
    }

    [Test]
    public async Task AzIsStartedThroughItsOwnPythonWithTheArgumentsUntouched()
    {
        // Arrange
        var (wbin, python) = PlaceFakeAzureCli();
        const string wiql = "SELECT [System.Id] FROM workitems WHERE [System.State] NOT IN ('Closed', 'Done') AND [System.Title] CONTAINS '50% & up ^!'";

        // Act
        var psi = ToolRunner.StartInfo(Path.Combine(wbin, "az.cmd"), ["az", "boards", "query", "--wiql", wiql]);

        // Assert
        await Assert.That(psi.FileName).IsEqualTo(python);
        await Assert.That(psi.ArgumentList.ToArray()).IsEquivalentTo(["-IBm", "azure.cli", "boards", "query", "--wiql", wiql], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAzCmdWithoutThePythonBesideItIsStartedAsItIs()
    {
        // Arrange
        var (wbin, _) = PlaceFakeAzureCli(withPython: false);
        string azCmd = Path.Combine(wbin, "az.cmd");

        // Act
        var psi = ToolRunner.StartInfo(azCmd, ["az", "version"]);

        // Assert
        await Assert.That(ToolRunner.AzurePython(azCmd)).IsNull();
        await Assert.That(psi.FileName).IsEqualTo(azCmd);
        await Assert.That(psi.ArgumentList.ToArray()).IsEquivalentTo(["version"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task OtherToolsAreStartedByTheirOwnPath()
    {
        // Arrange
        string git = PlaceFakeGit();

        // Act
        var psi = ToolRunner.StartInfo(git, ["git", "status"]);

        // Assert
        await Assert.That(psi.FileName).IsEqualTo(git);
        await Assert.That(psi.ArgumentList.ToArray()).IsEquivalentTo(["status"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposingAnIpcServerTwiceIsHarmless()
    {
        // Arrange
        Directory.CreateDirectory(_dir);
        var server = new IpcServer(Path.Combine(_dir, "s.sock"), _ => Task.FromResult(new IpcResponse { Ok = true }));
        server.Dispose();

        // Act and Assert
        await Assert.That(() => server.Dispose()).ThrowsNothing();
    }
}
