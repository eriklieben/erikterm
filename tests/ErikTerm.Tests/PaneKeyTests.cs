using ErikTerm.App.Cli;
using ErikTerm.App.Integrations;

namespace ErikTerm.Tests;

/// <summary>
/// The pane's shell key stays with the pane's shell: <c>erikterm ssh</c> and <c>erikterm devcontainer</c> take it out
/// of their own process before they start anything (<see cref="PaneKey"/>), so no program they start can inherit it.
/// These tests change this process's environment, so they run apart from the others.
/// </summary>
[NotInParallel(Isolation.Processes)]
public class PaneKeyTests
{
    private const string Key = "a-key-only-the-panes-shell-should-know";

    [Test]
    public async Task Erikterm_ssh_drops_the_key_before_anything_else()
    {
        // Arrange
        Environment.SetEnvironmentVariable(ShellIntegration.MarkKeyVariable, Key);

        // Act: --help returns before ssh is looked for, so nothing is started
        int code = SshCommand.Run(["--help"]);

        // Assert
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(Environment.GetEnvironmentVariable(ShellIntegration.MarkKeyVariable)).IsNull();
    }

    [Test]
    public async Task Erikterm_devcontainer_drops_the_key_before_anything_else()
    {
        // Arrange
        Environment.SetEnvironmentVariable(ShellIntegration.MarkKeyVariable, Key);

        // Act: --help returns before an engine is looked for, so nothing is started
        int code = DevcontainerCommand.Run(["--help"]);

        // Assert
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(Environment.GetEnvironmentVariable(ShellIntegration.MarkKeyVariable)).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // starts /bin/sh
    public async Task A_program_started_afterwards_does_not_get_the_key()
    {
        // Arrange
        Environment.SetEnvironmentVariable(ShellIntegration.MarkKeyVariable, Key);
        string[] argv = ["/bin/sh", "-c", "echo \"key=${" + ShellIntegration.MarkKeyVariable + "-none}\""];
        string before = ToolRunner.Run(argv, null, 30_000).Stdout.Trim();

        // Act
        PaneKey.DropFromThisProcess();
        string after = ToolRunner.Run(argv, null, 30_000).Stdout.Trim();

        // Assert
        await Assert.That(before).IsEqualTo("key=" + Key);
        await Assert.That(after).IsEqualTo("key=none");
    }
}
