using System.Globalization;
using ErikTerm.Core;

namespace ErikTerm.Ui;

/// <summary>How the command a sticky header shows ended, as far as erikterm knows.</summary>
public enum StickyCommandStatus
{
    /// <summary>No exit status was reported (the shell sends no OSC 133;D, or nothing ran).</summary>
    Unknown,
    /// <summary>It is still running.</summary>
    Running,
    /// <summary>It exited with status 0.</summary>
    Succeeded,
    /// <summary>It exited with another status.</summary>
    Failed,
}

/// <summary>
/// sticky_command_header: which command a pane scrolled back into the history pins at its top. That is the command
/// whose output is on the view's first row once its prompt has scrolled off above it; none while the prompt itself is
/// on screen, at the live view, on the alternate screen or without shell integration marks. Found by a binary search
/// over the pane's sorted prompt lines (<see cref="ScrollMarks"/>), so it costs nothing per frame however long the
/// history is.
/// </summary>
public static class StickyCommand
{
    /// <summary>
    /// The prompt (one of the sorted <paramref name="prompts"/>) whose block holds <paramref name="viewTop"/> while the
    /// prompt itself is above it, or -1: no prompt above, or one is on <paramref name="viewTop"/> itself (visible).
    /// </summary>
    public static long PromptAbove(ReadOnlySpan<long> prompts, long viewTop)
    {
        int lo = 0, hi = prompts.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (prompts[mid] <= viewTop) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return -1;
        long prompt = prompts[lo - 1];
        return prompt == viewTop ? -1 : prompt;
    }

    /// <summary>
    /// The prompt line whose command the header shows for the pane's terminal right now, or -1. Brings
    /// <paramref name="marks"/> up to date first (call with the terminal locked); does nothing at the live view.
    /// </summary>
    public static long Pick(Terminal t, ScrollMarks marks)
    {
        if (t.IsAlternateScreen || t.ViewOffset <= 0 || !t.HasPromptMarks) return -1;
        marks.Update(t);
        return PromptAbove(marks.Lines, t.ViewTopLine);
    }

    /// <summary>The status to show for the prompt on <paramref name="promptLine"/>.</summary>
    public static StickyCommandStatus StatusOf(Terminal t, long promptLine)
    {
        if (promptLine == t.PromptLine && t.CommandRunning) return StickyCommandStatus.Running;
        int code = t.GetLine(promptLine)?.ExitCode ?? Row.NoExitCode;
        return code switch
        {
            Row.NoExitCode => StickyCommandStatus.Unknown,
            0 => StickyCommandStatus.Succeeded,
            _ => StickyCommandStatus.Failed,
        };
    }

    /// <summary>"0.4s", "3.2s", "12s", "1m 12s", "1h 3m", "2d 4h"; null when not known (negative).</summary>
    public static string? Duration(long ms)
    {
        if (ms < 0) return null;
        if (ms < 10_000) return (ms / 100 / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + "s";
        long s = ms / 1000;
        if (s < 60) return s.ToString(CultureInfo.InvariantCulture) + "s";
        long m = s / 60;
        if (m < 60) return string.Create(CultureInfo.InvariantCulture, $"{m}m {s % 60}s");
        long h = m / 60;
        if (h < 24) return string.Create(CultureInfo.InvariantCulture, $"{h}h {m % 60}m");
        return string.Create(CultureInfo.InvariantCulture, $"{h / 24}d {h % 24}h");
    }
}
