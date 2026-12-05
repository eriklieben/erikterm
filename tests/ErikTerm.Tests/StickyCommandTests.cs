using System.Text;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>
/// sticky_command_header: which command a scrolled-back pane pins at its top (a binary search over the prompt lines),
/// what it shows (command line, status, duration), and when it shows nothing.
/// </summary>
public class StickyCommandTests
{
    private static void Feed(Terminal t, string s) => t.Feed(Encoding.UTF8.GetBytes(s));

    /// <summary>A whole command: prompt, typed line, output, exit status. The shell sends the command line when <paramref name="sendLine"/>.</summary>
    private static void Command(Terminal t, string cmd, int status, int outputLines, bool sendLine = false)
    {
        string c = sendLine ? $"\e]133;C;cmdline_url={Uri.EscapeDataString(cmd)}\e\\" : "\e]133;C\e\\";
        Feed(t, $"\e]133;A\e\\$ \e]133;B\e\\{cmd}\r\n{c}");
        for (int i = 0; i < outputLines; i++) Feed(t, $"{cmd} output {i}\r\n");
        Feed(t, $"\e]133;D;{status}\e\\");
    }

    private static void Prompt(Terminal t) => Feed(t, "\e]133;A\e\\$ \e]133;B\e\\");

    // ---- PromptAbove: the binary search -------------------------------------------------------

    [Test]
    public async Task NoPromptsPicksNothing()
    {
        // Arrange
        long[] prompts = [];

        // Act
        long picked = StickyCommand.PromptAbove(prompts, 50);

        // Assert
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task AViewAboveTheFirstPromptPicksNothing()
    {
        // Arrange
        long[] prompts = [10, 40];

        // Act
        long picked = StickyCommand.PromptAbove(prompts, 5);

        // Assert
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task APromptOnTheTopRowIsVisibleSoNothingIsPicked()
    {
        // Arrange
        long[] prompts = [10, 40, 90];

        // Act
        long picked = StickyCommand.PromptAbove(prompts, 40);

        // Assert
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    [Arguments(11L, 10L)]
    [Arguments(39L, 10L)]
    [Arguments(41L, 40L)]
    [Arguments(89L, 40L)]
    [Arguments(5000L, 90L)]
    public async Task TheNearestPromptAboveTheTopRowIsPicked(long viewTop, long expected)
    {
        // Arrange
        long[] prompts = [10, 40, 90];

        // Act
        long picked = StickyCommand.PromptAbove(prompts, viewTop);

        // Assert
        await Assert.That(picked).IsEqualTo(expected);
    }

    [Test]
    public async Task ManyPromptsAreSearchedNotScanned()
    {
        // Arrange: 100,000 prompts three lines apart
        var prompts = new long[100_000];
        for (int i = 0; i < prompts.Length; i++) prompts[i] = i * 3L;

        // Act
        long picked = StickyCommand.PromptAbove(prompts, 3L * 54_321 + 2);

        // Assert
        await Assert.That(picked).IsEqualTo(3L * 54_321);
    }

    // ---- Pick: on a terminal ------------------------------------------------------------------

    [Test]
    public async Task ScrolledBackIntoALongOutputPicksItsCommand()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "short", 0, 2);
        Command(t, "long", 0, 100);
        Prompt(t);
        var marks = new ScrollMarks();
        marks.Update(t);
        long longPrompt = marks.LineAt(1);

        // Act: the top row is in the middle of "long"'s output
        t.ScrollViewToLine(longPrompt + 50);
        long picked = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(picked).IsEqualTo(longPrompt);
        await Assert.That(t.PromptCommandText(picked)).IsEqualTo("long");
    }

    [Test]
    public async Task ThePromptOnTheTopRowShowsNoHeader()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "long", 0, 100);
        Prompt(t);
        var marks = new ScrollMarks();
        marks.Update(t);

        // Act
        t.ScrollViewToLine(marks.LineAt(0));
        long picked = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(t.ViewOffset).IsGreaterThan(0);
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task TheLiveViewShowsNoHeader()
    {
        // Arrange: the long output pushed its prompt off the top, but the view isn't scrolled back
        var t = new Terminal(40, 10, 1000);
        Command(t, "long", 0, 100);
        var marks = new ScrollMarks();

        // Act
        long picked = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task WithoutShellIntegrationThereIsNoHeader()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        for (int i = 0; i < 100; i++) Feed(t, $"plain {i}\r\n");
        t.ScrollView(30);
        var marks = new ScrollMarks();

        // Act
        long picked = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(t.ViewOffset).IsEqualTo(30);
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task TheAlternateScreenShowsNoHeader()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "long", 0, 100);
        Prompt(t);
        var marks = new ScrollMarks();

        // Act
        Feed(t, "\e[?1049h");
        t.ScrollView(30); // the alternate screen has no history to scroll
        long picked = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(picked).IsEqualTo(-1);
    }

    [Test]
    public async Task TheHeaderFollowsTheScroll()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "first", 0, 40);
        Command(t, "second", 1, 40);
        Prompt(t);
        var marks = new ScrollMarks();
        marks.Update(t);
        long first = marks.LineAt(0), second = marks.LineAt(1);

        // Act
        t.ScrollViewToLine(first + 20);
        long inFirst = StickyCommand.Pick(t, marks);
        t.ScrollViewToLine(second + 20);
        long inSecond = StickyCommand.Pick(t, marks);

        // Assert
        await Assert.That(inFirst).IsEqualTo(first);
        await Assert.That(inSecond).IsEqualTo(second);
    }

    // ---- What it shows ------------------------------------------------------------------------

    [Test]
    public async Task StatusSaysHowTheCommandEnded()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "ok", 0, 1);
        Command(t, "bad", 2, 1);
        Feed(t, "\e]133;A\e\\$ \e]133;B\e\\");
        Feed(t, "noisy\r\n\e]133;C\e\\still going\r\n");
        var marks = new ScrollMarks();
        marks.Update(t);

        // Act
        var ok = StickyCommand.StatusOf(t, marks.LineAt(0));
        var bad = StickyCommand.StatusOf(t, marks.LineAt(1));
        var running = StickyCommand.StatusOf(t, marks.LineAt(2));

        // Assert
        await Assert.That(ok).IsEqualTo(StickyCommandStatus.Succeeded);
        await Assert.That(bad).IsEqualTo(StickyCommandStatus.Failed);
        await Assert.That(running).IsEqualTo(StickyCommandStatus.Running);
        await Assert.That(t.GetLine(marks.LineAt(1))!.ExitCode).IsEqualTo(2);
    }

    [Test]
    public async Task DurationIsKeptOnThePromptAndSurvivesAReflow()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        long clock = 1000;
        t.CommandClock = () => clock;
        Feed(t, "\e]133;A\e\\$ \e]133;B\e\\make\r\n\e]133;C\e\\");
        clock += 72_500;
        Feed(t, "built\r\n\e]133;D;0\e\\");
        Prompt(t);
        var marks = new ScrollMarks();
        marks.Update(t);
        long before = t.CommandDurationMs(marks.LineAt(0));

        // Act
        t.Resize(25, 8);
        marks.Update(t);
        long after = t.CommandDurationMs(marks.LineAt(0));

        // Assert
        await Assert.That(before).IsEqualTo(72_500);
        await Assert.That(after).IsEqualTo(72_500);
        await Assert.That(StickyCommand.Duration(after)).IsEqualTo("1m 12s");
    }

    [Test]
    public async Task ARunningCommandHasNoDurationYet()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Feed(t, "\e]133;A\e\\$ \e]133;B\e\\sleep 9\r\n\e]133;C\e\\");

        // Act
        long ms = t.CommandDurationMs(t.PromptLine);

        // Assert
        await Assert.That(ms).IsEqualTo(-1);
    }

    [Test]
    public async Task TheCommandLineTheShellSentWins()
    {
        // Arrange
        var t = new Terminal(40, 10, 1000);
        Command(t, "git log --oneline", 0, 3, sendLine: true);
        var marks = new ScrollMarks();
        marks.Update(t);

        // Act
        string text = t.PromptCommandText(marks.LineAt(0));

        // Assert
        await Assert.That(text).IsEqualTo("git log --oneline");
    }

    [Test]
    [Arguments(-1L, null)]
    [Arguments(420L, "0.4s")]
    [Arguments(3_250L, "3.2s")]
    [Arguments(12_900L, "12s")]
    [Arguments(72_000L, "1m 12s")]
    [Arguments(3_780_000L, "1h 3m")]
    [Arguments(187_200_000L, "2d 4h")]
    public async Task DurationsReadShort(long ms, string? expected)
    {
        // Act
        string? text = StickyCommand.Duration(ms);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }
}
