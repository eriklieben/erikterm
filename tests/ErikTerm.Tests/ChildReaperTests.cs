using System.Diagnostics;
using System.Text;
using ErikTerm.App.Panes;
using ErikTerm.Core;
using ErikTerm.Pty;

namespace ErikTerm.Tests;

/// <summary>Programs of closed and reused panes are collected, so none stays behind as an exited process (ErikTerm.Pty/ChildReaper.cs).</summary>
[RunOn(OS.Linux | OS.MacOS)]
[NotInParallel(Isolation.Processes)]
public class ChildReaperTests
{
    private static Pty.Pty Sh(string script) => PtyLeaks.Track(() => Pty.Pty.Spawn(new PtyOptions
    {
        Program = "/bin/sh",
        Arguments = ["sh", "-c", script],
    }));

    /// <summary>Signal 0 reaches a process until its parent has collected it, exited or not.</summary>
    private static bool InProcessTable(int pid) => Native.kill(pid, 0) == 0;

    private static async Task<bool> Collected(int pid)
    {
        var time = Stopwatch.StartNew();
        while (time.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (!InProcessTable(pid)) return true;
            await Task.Delay(20);
        }
        return false;
    }

    private static async Task<bool> Shows(Pane pane, Lock gate, char first)
    {
        var time = Stopwatch.StartNew();
        while (time.Elapsed < TimeSpan.FromSeconds(20))
        {
            lock (gate) if (pane.Term.CellAt(0, 0).Rune == first) return true;
            await Task.Delay(10);
        }
        return false;
    }

    [Test]
    public async Task AProgramReplacedInItsPaneIsCollected()
    {
        // Arrange: a pane made with a placeholder, as an agent makes its teammates' panes
        var gate = new Lock();
        using var pane = new Pane(new Terminal(40, 6, 100), Sh("exec cat"));
        pane.StartReader(gate, () => { });
        int placeholder = pane.Pty.ProcessId;

        // Act
        pane.Respawn(Sh("exec sleep 60"), gate, () => { });

        // Assert
        await Assert.That(await Collected(placeholder)).IsTrue();
        await Assert.That(InProcessTable(pane.Pty.ProcessId)).IsTrue();
    }

    [Test]
    public async Task AProgramThatTakesItsTimeToQuitIsCollectedAfterItsPaneClosed()
    {
        // Arrange: it goes on for longer than the pane's reader waits for the exit status
        var gate = new Lock();
        var pane = new Pane(new Terminal(40, 6, 100), Sh("trap 'trap \"\" HUP; sleep 1; exit 0' HUP; echo ready; while :; do sleep 0.05; done"));
        pane.StartReader(gate, () => { });
        int pid = pane.Pty.ProcessId;
        bool ready = await Shows(pane, gate, 'r');

        // Act
        pane.Dispose();
        await Task.Delay(500);
        bool stillQuitting = InProcessTable(pid);

        // Assert
        await Assert.That(ready).IsTrue();
        await Assert.That(stillQuitting).IsTrue();
        await Assert.That(await Collected(pid)).IsTrue();
    }

    [Test]
    public async Task TheExitStatusIsStillThereForWhoAsksAfterAHangup()
    {
        // Arrange
        using var pty = Sh("trap 'exit 7' HUP; echo ready; while :; do sleep 0.05; done");
        var buffer = new byte[64];
        int read = await Bounded.Run(() => pty.Read(buffer));

        // Act
        pty.Hangup();
        await Collected(pty.ProcessId);
        int code = await Bounded.Run(pty.WaitForExit);

        // Assert
        await Assert.That(Encoding.UTF8.GetString(buffer, 0, read)).StartsWith("ready");
        await Assert.That(code).IsEqualTo(7);
    }

    [Test]
    public async Task AHandedOverProgramThatIsHungUpIsCollected()
    {
        // Arrange: known by its process id only, as after an upgrade restart
        var pty = Sh("exec sleep 60");
        int pid = pty.ProcessId;
        int fd = pty.DuplicateForHandoff();
        pty.Dispose();

        // Act
        Pty.Pty.HangupProcess(pid, fd);

        // Assert
        await Assert.That(await Collected(pid)).IsTrue();
    }

    [Test]
    [RunOn(OS.Linux)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task TheChildrenOfThisProcessAreFound()
    {
        // Arrange
        using var pty = Sh("exec sleep 60");

        // Act
        var children = ChildReaper.Children();

        // Assert
        await Assert.That(children).Contains(pty.ProcessId);
        await Assert.That(children).DoesNotContain(Environment.ProcessId);
        pty.Hangup();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // Windows has no children to collect
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task LooksLessAndLessOften()
    {
        // Arrange
        int delay = ChildReaper.FirstMs;

        // Act
        int second = ChildReaper.NextDelay(delay);
        for (int i = 0; i < 20; i++) delay = ChildReaper.NextDelay(delay);

        // Assert
        await Assert.That(second).IsEqualTo(200);
        await Assert.That(delay).IsEqualTo(ChildReaper.SlowestMs);
    }
}
