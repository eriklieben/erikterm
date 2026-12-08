namespace ErikTerm.Tests;

/// <summary>A test that can't open a pty fails with the numbers that say why (Support/PtyOpenFailure.cs).</summary>
public class PtyOpenFailureTests
{
    [Test]
    public async Task The_message_has_the_errno_the_tests_ptys_and_the_systems()
    {
        // Arrange
        var mac = new PtyOpenFailure.SystemPtys("kern.tty.ptmx_max", "511", "/dev/ttys* devices", "509");

        // Act
        string message = PtyOpenFailure.Message("posix_openpt failed: errno 6", 12, 340, mac);
        string unknown = PtyOpenFailure.Message("openpty failed", -1, 0, new("pty limit", "unknown", "ptys in use", "unknown"));

        // Assert
        await Assert.That(message).IsEqualTo("posix_openpt failed: errno 6 (errno 6). Tests have 12 pty(s) open now and opened 340 in this run; "
            + "kern.tty.ptmx_max = 511, /dev/ttys* devices = 509.");
        await Assert.That(unknown).IsEqualTo("openpty failed (errno unknown). Tests have unknown pty(s) open now and opened 0 in this run; "
            + "pty limit = unknown, ptys in use = unknown.");
    }

    [Test]
    [Arguments("posix_openpt failed: errno 6", true)]
    [Arguments("openpty failed: errno 2", true)]
    [Arguments("ptsname_r failed: errno 22", true)]
    [Arguments("CreatePseudoConsole failed", true)]
    [Arguments("posix_spawnp('/nonexistent') failed: errno 2", false)]
    public async Task Only_a_failure_to_open_the_pty_itself_is_explained(string text, bool expected)
    {
        // Arrange
        var ex = new IOException(text);

        // Act
        bool explained = PtyOpenFailure.Is(ex);

        // Assert
        await Assert.That(explained).IsEqualTo(expected);
        await Assert.That(PtyOpenFailure.Is(new InvalidOperationException(text))).IsFalse();
    }

    [Test]
    public async Task A_failed_open_is_thrown_again_with_the_numbers_and_the_original_inside()
    {
        // Arrange
        var original = new IOException("posix_openpt failed: errno 6");

        // Act
        var thrown = Catch(() => PtyLeaks.Track(() => throw original));
        var other = Catch(() => PtyLeaks.Track(() => throw new FileNotFoundException("no such program")));

        // Assert
        await Assert.That(thrown).IsTypeOf<IOException>();
        await Assert.That(thrown!.InnerException).IsSameReferenceAs(original);
        await Assert.That(thrown.Message).StartsWith("posix_openpt failed: errno 6 (errno 6). Tests have ").And.Contains(" in this run; ");
        if (OperatingSystem.IsLinux()) await Assert.That(thrown.Message).Contains("/proc/sys/kernel/pty/max = ").And.DoesNotContain("= unknown");
        await Assert.That(other).IsTypeOf<FileNotFoundException>(); // starting the program is not about ptys: left as it was
    }

    [Test]
    public async Task What_cant_be_read_is_unknown()
    {
        // Arrange
        Func<string> fails = () => throw new UnauthorizedAccessException();

        // Act
        string failed = PtyOpenFailure.Try(fails);
        string empty = PtyOpenFailure.Try(() => "");
        string read = PtyOpenFailure.Try(() => "4096");

        // Assert
        await Assert.That((failed, empty, read)).IsEqualTo(("unknown", "unknown", "4096"));
    }

    private static Exception? Catch(Action action)
    {
        try { action(); }
        catch (Exception ex) { return ex; }
        return null;
    }
}
