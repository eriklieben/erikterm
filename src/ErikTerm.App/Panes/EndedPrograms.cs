using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.Core;

namespace ErikTerm.App.Panes;

/// <summary>The last lines of a pane, kept after it closed: plain text, one entry per row.</summary>
internal sealed class ClosedText
{
    /// <summary>The most rows kept of a pane.</summary>
    public const int MaxRows = 1000;

    private readonly List<(string Text, bool Wrapped)> _rows = [];
    private int _screenTop; // the index of the screen's first row: line 0 for get-text

    /// <summary>With the terminal locked.</summary>
    public static ClosedText Of(Terminal t)
    {
        var kept = new ClosedText();
        long from = Math.Max(t.FirstLine, t.EndLine - MaxRows);
        for (long line = from; line < t.EndLine; line++)
            kept._rows.Add((t.GetText(line, 0, line, t.Columns - 1), t.GetLine(line)?.Wrapped == true));
        kept._screenTop = (int)Math.Max(0, t.ScreenTopLine - from);
        return kept;
    }

    /// <summary>As <see cref="TextExport.Plain"/> gives it for a live pane: line 0 is the top of the screen; <paramref name="joined"/>: wrapped rows as one line.</summary>
    public string Text(int? startLine, int? endLine, bool joined = true)
    {
        long from = Math.Max(0, _screenTop + (long)(startLine ?? 0)), to = Math.Min(_rows.Count - 1L, endLine is { } end ? _screenTop + (long)end : long.MaxValue);
        var sb = new StringBuilder();
        for (long i = from; i <= to; i++)
        {
            var (text, wrapped) = _rows[(int)i];
            sb.Append(text);
            if (!joined || !wrapped || i == to) sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The first line with <paramref name="text"/> in it, trimmed; null: none.</summary>
    public string? Find(string text) => Array.Find(Text(-_screenTop, null).Split('\n'), line => LineSearch.Has(line, text))?.Trim();
}

/// <summary>How a pane's program ended. <paramref name="Program"/> counts the programs that ran in the pane (<see cref="Pane.ProgramNumber"/>).</summary>
/// <param name="ExitCode">Its status (128 + n for a signal); null when the system didn't say.</param>
/// <param name="Run">It ran in a command pane (`erikterm cli run`): what is left of it is only for the pane that opened that one.</param>
/// <param name="OpenedBy">The pane that opened the pane, for that rule.</param>
internal sealed record EndedProgram(int PaneId, int Program, int? ExitCode, long DurationMs, bool Run = false, int? OpenedBy = null)
{
    /// <summary>A command pane's last output; null for other panes, and once newer runs took its place.</summary>
    public ClosedText? Text { get; set; }
}

/// <summary>
/// The programs that ended lately, so `erikterm cli wait` can still tell their status, and `get-text` a command pane's
/// last output, when the pane has closed. A few, in memory only, and those of a caller go when its pane closes.
/// </summary>
internal sealed class EndedPrograms
{
    /// <summary>This process's; tests make their own.</summary>
    public static readonly EndedPrograms Shared = new();

    public const int MaxPrograms = 64, MaxTextsPerCaller = 4;

    private readonly Lock _lock = new();
    private readonly List<EndedProgram> _programs = []; // oldest first

    public void Add(EndedProgram ended)
    {
        lock (_lock)
        {
            _programs.RemoveAll(p => p.PaneId == ended.PaneId && p.Program == ended.Program);
            _programs.Add(ended);
            if (_programs.Count > MaxPrograms) _programs.RemoveAt(0);
            if (ended.Text is not null) DropOldTexts(ended);
        }
    }

    private void DropOldTexts(EndedProgram newest)
    {
        int texts = 0;
        for (int i = _programs.Count - 1; i >= 0; i--)
        {
            var p = _programs[i];
            if (p.Text is null || p.OpenedBy != newest.OpenedBy) continue;
            bool replaced = p.PaneId == newest.PaneId && !ReferenceEquals(p, newest);
            if (replaced || ++texts > MaxTextsPerCaller) p.Text = null;
        }
    }

    /// <summary>The last program that ended in pane <paramref name="paneId"/>, or program <paramref name="program"/> of it; null: unknown.</summary>
    public EndedProgram? Find(int paneId, int? program = null)
    {
        lock (_lock) return _programs.FindLast(p => p.PaneId == paneId && (program is null || p.Program == program));
    }

    /// <summary>
    /// Hook from Pane.Dispose: what the pane's own runs left goes with it, and what programs before its last one
    /// (<paramref name="lastProgram"/>) left, so an old status is never taken for that of a program that was cut off.
    /// </summary>
    public void PaneClosed(int paneId, int lastProgram)
    {
        lock (_lock) _programs.RemoveAll(p => (p.Run && p.OpenedBy == paneId) || (p.PaneId == paneId && p.Program != lastProgram));
    }
}
