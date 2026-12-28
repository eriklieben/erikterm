using System.Globalization;
using ErikTerm.App.Panes;
using ErikTerm.Core;

namespace ErikTerm.App.Integrations;

/// <summary>A command and what it printed, as text for a coding agent (*Send to Agent…* in a command's menu).</summary>
internal static class CommandForAgent
{
    /// <summary>The most that is sent of the output: its end, where a failure usually is.</summary>
    public const int MaxLines = 200, MaxChars = 16_000;

    /// <summary>The message for a command of <paramref name="pane"/>. Caller holds the terminal lock.</summary>
    public static string Of(Pane pane, CommandBlock b)
    {
        var t = pane.Term;
        long start = Math.Max(b.OutputStart, b.OutputEnd - MaxLines + 1);
        string output = t.GetText(start, 0, b.OutputEnd, t.Columns - 1);
        // The shell only says where it is now: right for the last command, a guess for an earlier one.
        bool last = t.CommandAt(t.ScreenTopLine + t.CursorY) is { } latest && latest.PromptLine == b.PromptLine;
        return Format(b.Command, b.ExitCode == Row.NoExitCode ? null : b.ExitCode, last ? pane.WorkingDirectory : null, output, b.LineCount);
    }

    /// <summary><paramref name="output"/> is the end of what it printed, of <paramref name="lines"/> lines in all.</summary>
    internal static string Format(string command, int? exitCode, string? directory, string output, int lines)
    {
        output = output.TrimEnd();
        bool cut = output.Length > MaxChars;
        if (cut) output = End(output);
        string status = exitCode switch { null => "", 0 => " (exit status 0)", _ => string.Create(CultureInfo.InvariantCulture, $" failed with exit status {exitCode}") };
        string where = directory is null ? "" : $" in {directory}";
        string head = command.Length > 0 ? $"This command{status}{where}:\n{Fenced(command)}\n" : $"A command{status}{where}.\n";
        if (output.Length == 0) return head + "It printed nothing.\n";
        int shown = output.Count(c => c == '\n') + 1;
        string part = cut || lines > MaxLines ? string.Create(CultureInfo.InvariantCulture, $"The end of its output ({shown} of {lines} lines)") : "Its output";
        return $"{head}{part}:\n{Fenced(output)}\n";
    }

    /// <summary>The last <see cref="MaxChars"/>, from the start of a line where there is one.</summary>
    private static string End(string output)
    {
        string end = output[^MaxChars..];
        int line = end.IndexOf('\n');
        if (line >= 0 && line < end.Length - 1) return end[(line + 1)..];
        return char.IsLowSurrogate(end[0]) ? end[1..] : end;
    }

    /// <summary>Between fences longer than any run of backticks in it, so what was printed can't end the block.</summary>
    private static string Fenced(string text)
    {
        int longest = 0, run = 0;
        foreach (char c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        string fence = new('`', Math.Max(3, longest + 1));
        return $"{fence}\n{text}\n{fence}";
    }
}
