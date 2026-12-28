using ErikTerm.App.Panes;
using ErikTerm.Core;

namespace ErikTerm.App.Ipc;

/// <summary>Literal text in a line whose trailing blanks were trimmed.</summary>
internal static class LineSearch
{
    /// <summary>Whether <paramref name="line"/> has <paramref name="text"/> in it. The blanks <paramref name="text"/> ends with ("Password: ") may be the ones that were trimmed.</summary>
    public static bool Has(string line, string text)
    {
        if (line.Contains(text, StringComparison.Ordinal)) return true;
        int blanks = text.Length - text.TrimEnd(' ').Length;
        return blanks > 0 && blanks < text.Length && (line + new string(' ', blanks)).Contains(text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Looks for a text in a terminal again and again while output arrives: the whole scrollback once, then only what can
/// have changed since, which is the screen and the lines that scrolled off it. Wrapped rows count as one line.
/// </summary>
internal sealed class TextScan(string text)
{
    private long _from;
    private long _version = -1;
    private int _reflows = -1;

    public string Text { get; } = text;

    /// <summary>The first line, trimmed, that has the text in it; null: not there (yet). With the terminal locked.</summary>
    public string? Next(Terminal t)
    {
        if (t.ContentVersion == _version && t.ReflowCount == _reflows) return null;
        if (t.ReflowCount != _reflows) _from = 0; // the lines have other numbers now
        (_version, _reflows) = (t.ContentVersion, t.ReflowCount);
        string? found = Look(t, StartOf(t, Math.Max(_from, t.FirstLine)));
        _from = t.ScreenTopLine; // rows on the screen can still change, those above it can't
        return found;
    }

    /// <summary>Back over the rows <paramref name="line"/> continues, as far as a match could reach.</summary>
    private long StartOf(Terminal t, long line)
    {
        int rows = Text.Length / Math.Max(1, t.Columns) + 2;
        while (rows-- > 0 && line > t.FirstLine && t.GetLine(line - 1) is { Wrapped: true }) line--;
        return line;
    }

    private string? Look(Terminal t, long line)
    {
        while (line < t.EndLine)
        {
            long last = line;
            while (last + 1 < t.EndLine && t.GetLine(last) is { Wrapped: true }) last++;
            string joined = t.GetText(line, 0, last, t.Columns - 1);
            if (LineSearch.Has(joined, Text)) return joined.Trim();
            line = last + 1;
        }
        return null;
    }
}

/// <summary>What a wait sees of a live pane: the program it runs now, whether that ended, and its terminal.</summary>
internal readonly record struct ProgramView(int Program, bool Ended, int? ExitCode, long DurationMs, Terminal Term);

/// <summary>
/// The `erikterm cli wait` requests in progress: for a pane's program to end, or for a text to appear. Like
/// <see cref="PaneWaitList"/>: the event loop calls <see cref="Check"/> on each pass it makes anyway (output and exits
/// wake it), so a wait costs no wake-ups beyond its own deadline, and nothing at all when there is none. Main thread.
/// </summary>
internal sealed class ProgramWaitList(Lock gate)
{
    private sealed class Wait(int paneId, int? program, string? text, long? deadline)
    {
        public readonly int PaneId = paneId;
        public readonly int? Program = program;
        public readonly TextScan? Scan = text is null ? null : new TextScan(text);
        public readonly long? Deadline = deadline;
        public readonly TaskCompletionSource<IpcResponse> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>The pane's terminal: its last output can still be searched when the pane closed in between.</summary>
        public Terminal? Term;
        /// <summary>The program last seen running in the pane.</summary>
        public int? Seen;
    }

    private readonly List<Wait> _waits = [];

    public int Count => _waits.Count;

    /// <param name="program">The program of the pane to wait for (<see cref="Pane.ProgramNumber"/>); null: whichever ends.</param>
    /// <param name="text">The text to wait for; null: only the program's end.</param>
    /// <param name="deadline">When to give up (in the clock <see cref="Check"/> is given); null: never.</param>
    public TaskCompletionSource<IpcResponse> Add(int paneId, int? program, string? text, long? deadline)
    {
        var wait = new Wait(paneId, program, text, deadline);
        _waits.Add(wait);
        return wait.Reply;
    }

    /// <summary>Answers every wait that is settled. <paramref name="live"/> gives a pane, or null when it is gone; <paramref name="ended"/> what is known of a program that ended.</summary>
    public void Check(long now, Func<int, ProgramView?> live, Func<int, int?, EndedProgram?> ended)
    {
        for (int i = _waits.Count - 1; i >= 0; i--)
        {
            var wait = _waits[i];
            if (!wait.Reply.Task.IsCompleted) // else cancelled: the client hung up
            {
                if (Outcome(wait, now, live, ended) is not { } reply) continue;
                wait.Reply.TrySetResult(reply);
            }
            _waits.RemoveAt(i);
        }
    }

    private IpcResponse? Outcome(Wait wait, long now, Func<int, ProgramView?> live, Func<int, int?, EndedProgram?> ended)
    {
        var pane = live(wait.PaneId);
        bool itsProgram = pane is { } p && (wait.Program is null || wait.Program == p.Program);
        if (itsProgram) (wait.Term, wait.Seen) = (pane!.Value.Term, pane.Value.Program);
        if (wait.Scan is { } scan && (itsProgram || pane is null) && wait.Term is { } term)
        {
            string? line;
            lock (gate) line = scan.Next(term);
            if (line is not null) return ProgramReplies.Matched(wait.PaneId, line);
        }
        if (itsProgram && !pane!.Value.Ended) return TimedOut(wait, now);
        var end = itsProgram ? new EndedProgram(wait.PaneId, pane!.Value.Program, pane.Value.ExitCode, pane.Value.DurationMs) : ended(wait.PaneId, wait.Program ?? wait.Seen);
        return ProgramReplies.Ended(wait.PaneId, end, wait.Scan?.Text);
    }

    private static IpcResponse? TimedOut(Wait wait, long now)
    {
        if (wait.Deadline is not { } deadline || now < deadline) return null;
        string what = wait.Scan is { } scan ? $"to show \"{scan.Text}\"" : "to end";
        return IpcResponse.Failure($"timed out waiting for pane {wait.PaneId} {what}; its program goes on running", RunExit.TimedOut);
    }

    /// <summary>Until the nearest deadline, for the event loop's sleep; int.MaxValue when none is set.</summary>
    public int WakeMs(long now)
    {
        long ms = int.MaxValue;
        foreach (var wait in _waits)
            if (wait.Deadline is { } deadline) ms = Math.Min(ms, Math.Max(1, deadline - now));
        return (int)ms;
    }
}

/// <summary>The answers to a wait.</summary>
internal static class ProgramReplies
{
    public static IpcResponse Matched(int paneId, string line) => new() { Ok = true, PaneId = paneId, Matched = line };

    /// <summary>The program ended: its status, or a failure when that isn't known or <paramref name="text"/> was what the wait was for.</summary>
    public static IpcResponse Ended(int paneId, EndedProgram? end, string? text)
    {
        if (end is null) return Closed(paneId);
        if (text is not null)
        {
            string status = end.ExitCode is { } n ? $" (exit {n})" : "";
            return IpcResponse.Failure($"the program in pane {paneId} ended{status} without showing \"{text}\"", CliExit.Failed);
        }
        if (end.ExitCode is not { } code) return IpcResponse.Failure($"the program in pane {paneId} ended, but its exit status isn't known", RunExit.ErikTermFailed);
        return new IpcResponse { Ok = true, PaneId = paneId, ExitStatus = code, DurationMs = end.DurationMs };
    }

    public static IpcResponse Closed(int paneId) => IpcResponse.Failure($"pane {paneId} closed", RunExit.ErikTermFailed);
}
