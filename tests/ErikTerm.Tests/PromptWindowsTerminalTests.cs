using System.Diagnostics;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>
/// Under WSL in Windows Terminal the prompt's init script reports the folder with Windows Terminal's own sequence
/// (OSC 9;9). A folder name may hold any byte but a slash, and one with an ESC or a BEL would end that sequence early
/// and have the rest of the name read as sequences: such a folder is not reported.
/// </summary>
public class PromptWindowsTerminalTests
{
    [Test]
    [Arguments("Zsh", "$PWD$__erikterm_prompt_wtdir != *[[:cntrl:]]*")]
    [Arguments("Bash", "$PWD$__erikterm_prompt_wtdir != *[[:cntrl:]]*")]
    [Arguments("Fish", "and not string match -qr '[[:cntrl:]]' -- \"$PWD\"")]
    [Arguments("Pwsh", "$env:WT_SESSION -and $cwd -notmatch '\\p{Cc}'")]
    public async Task Every_shell_checks_the_folder_name_before_reporting_it(string shellName, string guard)
    {
        // Arrange
        var shell = Enum.Parse<PromptShell>(shellName);

        // Act
        string script = PromptInit.Script(shell, "/usr/bin/erikterm");
        string reporting = script.Split('\n').Single(line => line.Contains("9;9;") && !line.TrimStart().StartsWith('#'));
        string guarded = script.Split('\n').Single(line => line.Contains(guard));

        // Assert: the sequence is printed in one place, and that place (or the "if" around it) has the check.
        await Assert.That(script.IndexOf(guarded, StringComparison.Ordinal)).IsLessThanOrEqualTo(script.IndexOf(reporting, StringComparison.Ordinal));
        await Assert.That(script.IndexOf(reporting, StringComparison.Ordinal) - script.IndexOf(guarded, StringComparison.Ordinal)).IsLessThan(guarded.Length + reporting.Length);
    }

    /// <summary>The lines of the zsh or bash hook that report the folder to Windows Terminal: from their comment to the closing <c>fi</c>.</summary>
    private static string WindowsTerminalLines(PromptShell shell)
    {
        string[] lines = PromptInit.Script(shell, "/usr/bin/erikterm").Split('\n');
        int first = Array.FindIndex(lines, line => line.Contains("# Windows Terminal (WSL)"));
        int report = Array.FindIndex(lines, first, line => line.Contains("9;9;") && !line.TrimStart().StartsWith('#'));
        int last = Array.FindIndex(lines, report, line => line.Trim() == "fi");
        return string.Join('\n', lines[first..(last + 1)]);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    [Arguments("bash", "plain folder", true)]
    [Arguments("bash", "esc\u001b]52;c;QUJD\u0007folder", false)]
    [Arguments("bash", "bel\u0007folder", false)]
    [Arguments("bash", "line\nbreak", false)]
    [Arguments("zsh", "plain folder", true)]
    [Arguments("zsh", "esc\u001b]52;c;QUJD\u0007folder", false)]
    [Arguments("zsh", "bel\u0007folder", false)]
    [Arguments("zsh", "line\nbreak", false)]
    public async Task The_shell_reports_a_plain_folder_and_skips_one_with_a_control_character(string shell, string folder, bool reported)
    {
        // Arrange: the hook's lines run in the real shell, in that folder, with a wslpath that gives the path back.
        if (ErikTerm.App.Integrations.ToolRunner.Find(shell) is not { } program) return; // the shell isn't installed here
        string root = Directory.CreateTempSubdirectory("etwt").FullName;
        string dir = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        string script = "wslpath() { printf %s \"$2\"; }\nWT_SESSION=1\ncd \"$1\" || exit 9\n" + WindowsTerminalLines(shell == "zsh" ? PromptShell.Zsh : PromptShell.Bash);
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in (string[])["-c", script, "sh", dir]) start.ArgumentList.Add(arg);
        try
        {
            // Act
            using var process = Process.Start(start)!;
            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            // Assert
            await Assert.That(output).IsEqualTo(reported ? $"\e]9;9;{dir}\e\\" : "");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
