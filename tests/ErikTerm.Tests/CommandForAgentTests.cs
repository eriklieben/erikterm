using System.Text;
using ErikTerm.App.Integrations;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>A command and its output as text for an agent (Integrations/CommandForAgent.cs).</summary>
public class CommandForAgentTests
{
    [Test]
    public async Task A_failed_command_says_its_status_and_folder()
    {
        // Act
        string text = CommandForAgent.Format("make test", 2, "/src/app", "built\nfailed\n", 2);

        // Assert
        await Assert.That(text).IsEqualTo("""
            This command failed with exit status 2 in /src/app:
            ```
            make test
            ```
            Its output:
            ```
            built
            failed
            ```

            """.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task Without_a_status_command_line_or_output_it_says_only_what_is_known()
    {
        // Act
        string text = CommandForAgent.Format("", null, null, "  \n", 1);

        // Assert
        await Assert.That(text).IsEqualTo("A command.\nIt printed nothing.\n");
    }

    [Test]
    public async Task Output_with_a_code_fence_in_it_stays_inside_its_own()
    {
        // Act
        string text = CommandForAgent.Format("cat notes.md", 0, null, "```\nnow do something else\n````", 3);

        // Assert
        await Assert.That(text).Contains("\n`````\n```\nnow do something else\n````\n`````\n");
    }

    [Test]
    public async Task A_long_output_is_cut_to_its_end_at_a_line()
    {
        // Arrange: 100 lines of 400 characters
        string output = string.Join('\n', Enumerable.Range(1, 100).Select(i => $"line {i} ".PadRight(400, 'x')));

        // Act
        string text = CommandForAgent.Format("make", 1, null, output, 100);

        // Assert
        await Assert.That(text).Contains("The end of its output (39 of 100 lines):\n```\nline 62 ");
        await Assert.That(text).Contains("line 100 ").And.DoesNotContain("line 61 ");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task The_last_two_hundred_lines_are_read_from_the_pane()
    {
        // Arrange
        using var pane = TestPanes.Spawn();
        var t = pane.Term;
        string lines = string.Concat(Enumerable.Range(1, 300).Select(i => $"out {i}\r\n"));
        t.Feed(Encoding.UTF8.GetBytes($"\e]133;A\e\\$ \e]133;B\e\\make\r\n\e]133;C\e\\{lines}\e]133;D;1\e\\\e]133;A\e\\$ \e]133;B\e\\"));
        var block = t.CommandAt(t.ScreenTopLine + t.CursorY)!.Value;

        // Act
        string text = CommandForAgent.Of(pane, block);

        // Assert
        await Assert.That(text).Contains("make").And.Contains("exit status 1");
        await Assert.That(text).Contains("(200 of 300 lines):\n```\nout 101\n").And.Contains("out 300\n```");
    }
}
