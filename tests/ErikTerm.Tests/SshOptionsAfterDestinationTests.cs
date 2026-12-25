using ErikTerm.App.Cli;

namespace ErikTerm.Tests;

/// <summary>
/// <c>erikterm ssh host -p 2222</c>: ssh reads options after the destination too, so the connections erikterm makes
/// before the real one (the lookup and the terminfo install) have to carry them. Nothing here connects anywhere.
/// </summary>
public class SshOptionsAfterDestinationTests
{
    private static readonly Func<string, string?> InsideErikterm = name => name == "TERM_PROGRAM" ? "erikterm" : null;

    [Test]
    public async Task Options_written_after_the_destination_are_options()
    {
        // Act
        var a = SshCommand.Split(["host", "-p", "2222", "-l", "admin"]);

        // Assert
        await Assert.That(a.Destination).IsEqualTo("host");
        await Assert.That(a.Options).IsEquivalentTo(new[] { "-p", "2222", "-l", "admin" }, CollectionOrdering.Matching);
        await Assert.That(a.Command).IsEmpty();
    }

    [Test]
    public async Task Options_before_and_after_the_destination_are_kept_in_order()
    {
        // Act
        var a = SshCommand.Split(["-v", "user@host", "-p2222", "-oStrictHostKeyChecking=no"]);

        // Assert
        await Assert.That(a.Destination).IsEqualTo("user@host");
        await Assert.That(a.Options).IsEquivalentTo(new[] { "-v", "-p2222", "-oStrictHostKeyChecking=no" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_command_starts_at_the_first_word_after_the_destination_that_is_no_option()
    {
        // Act: -la belongs to ls, not to ssh
        var a = SshCommand.Split(["host", "-p", "2222", "ls", "-la"]);

        // Assert
        await Assert.That(a.Options).IsEquivalentTo(new[] { "-p", "2222" }, CollectionOrdering.Matching);
        await Assert.That(a.Command).IsEquivalentTo(new[] { "ls", "-la" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_double_dash_after_the_destination_ends_the_options()
    {
        // Act
        var a = SshCommand.Split(["host", "--", "-p", "2222"]);

        // Assert
        await Assert.That(a.Options).IsEmpty();
        await Assert.That(a.Command).IsEquivalentTo(new[] { "-p", "2222" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task After_a_double_dash_before_the_destination_what_follows_it_is_the_command()
    {
        // Act: as ssh, which reads no option after "--"
        var a = SshCommand.Split(["-v", "--", "host", "-p", "2222"]);

        // Assert
        await Assert.That(a.Options).IsEquivalentTo(new[] { "-v" }, CollectionOrdering.Matching);
        await Assert.That(a.Destination).IsEqualTo("host");
        await Assert.That(a.Command).IsEquivalentTo(new[] { "-p", "2222" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_lookup_and_the_install_connection_use_the_port_written_after_the_destination()
    {
        // Arrange
        var a = SshCommand.Split(["host", "-p", "2222", "-l", "admin"]);

        // Act
        var resolve = SshCommand.ResolveArgv("ssh", a);
        var install = SshCommand.InstallArgv("ssh", a);

        // Assert
        await Assert.That(resolve).IsEquivalentTo(new[] { "ssh", "-p", "2222", "-l", "admin", "-G", "--", "host" }, CollectionOrdering.Matching);
        await Assert.That(install.Take(9)).IsEquivalentTo(new[] { "ssh", "-p", "2222", "-l", "admin", "-T", "-o", "ClearAllForwardings=yes", "--" }, CollectionOrdering.Matching);
        await Assert.That(install[9]).IsEqualTo("host");
    }

    [Test]
    public async Task What_would_change_the_install_connection_is_dropped_after_the_destination_as_before_it()
    {
        // Arrange: a forward and "no command" written after the destination
        var a = SshCommand.Split(["host", "-N", "-L", "80:a:80", "-p", "2222"]);

        // Act
        var install = SshCommand.InstallArgv("ssh", a);

        // Assert
        await Assert.That(install.Take(3)).IsEquivalentTo(new[] { "ssh", "-p", "2222" }, CollectionOrdering.Matching);
        await Assert.That(install).DoesNotContain("-N");
        await Assert.That(install).DoesNotContain("-L");
    }

    [Test]
    public async Task The_real_connection_still_runs_as_typed()
    {
        // Arrange
        string dir = Path.Combine(Path.GetTempPath(), "et-ssh-after-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        IReadOnlyList<string>? installed = null, resolved = null;

        // Act
        var plan = SshCommand.Prepare(["host", "-p", "2222"], "/bin/ssh", InsideErikterm, Path.Combine(dir, "c"),
            (argv, _) => { installed = argv; return SshCommand.InstallResult.Installed; }, argv => { resolved = argv; return null; });

        // Assert
        await Assert.That(plan.Argv).IsEquivalentTo(new[] { "/bin/ssh", "host", "-p", "2222" }, CollectionOrdering.Matching);
        await Assert.That(installed!.Take(3)).IsEquivalentTo(new[] { "/bin/ssh", "-p", "2222" }, CollectionOrdering.Matching);
        await Assert.That(resolved!.Take(3)).IsEquivalentTo(new[] { "/bin/ssh", "-p", "2222" }, CollectionOrdering.Matching);
        Directory.Delete(dir, recursive: true);
    }
}
