using ErikTerm.Core;

namespace ErikTerm.Ui;

/// <summary>
/// Where the find bar sits in its pane. It floats over the text at the top right, so a match in the first rows would
/// lie under it, and at the top of the history there is nothing above to scroll into view. Instead of moving the text,
/// the bar moves: to the bottom right while it would cover the current match at the top, and back when the same
/// happens there. After the view has settled on a match it also moves off any other match it hides, when the other
/// place hides none.
/// </summary>
public static class SearchBarDock
{
    /// <summary>
    /// The bar's two places (with a little room around them) and the pane's cell grid on screen: its top-left corner
    /// and the size of a cell, all in pixels.
    /// </summary>
    public readonly record struct Layout(RectF Top, RectF Bottom, float GridX, float GridY, int CellW, int CellH)
    {
        /// <summary>The bar has been laid out (it is drawn before it can cover anything).</summary>
        public bool Known => CellW > 0 && CellH > 0 && Top.W > 0;

        public RectF Place(bool atBottom) => atBottom ? Bottom : Top;
    }

    /// <summary>The lines a pane shows: the first one (absolute), and how many rows and columns.</summary>
    public readonly record struct View(long Top, int Rows, int Columns);

    /// <summary>True when a cell of <paramref name="match"/> that is in view lies under <paramref name="bar"/>.</summary>
    public static bool Covers(RectF bar, in Layout layout, in View view, SearchMatch match)
    {
        long first = Math.Max(match.StartLine, view.Top), last = Math.Min(match.EndLine, view.Top + view.Rows - 1);
        for (long line = first; line <= last; line++)
        {
            float y = layout.GridY + (line - view.Top) * layout.CellH;
            if (y >= bar.Bottom || y + layout.CellH <= bar.Y) continue;
            int startCol = line == match.StartLine ? match.StartCol : 0;
            int endCol = line == match.EndLine ? match.EndCol : view.Columns - 1;
            if (layout.GridX + startCol * layout.CellW < bar.Right && layout.GridX + (endCol + 1) * layout.CellW > bar.X) return true;
        }
        return false;
    }

    /// <summary>True when the bar at <paramref name="bar"/> lies over any match that is in view.</summary>
    public static bool CoversAny(RectF bar, in Layout layout, in View view, TerminalSearch search)
    {
        var matches = search.Matches;
        long bottom = view.Top + view.Rows - 1;
        // A match that began a few rows above the view may still reach into it (as the highlights assume).
        for (int i = search.LowerBound(view.Top - 16); i < matches.Count && matches[i].StartLine <= bottom; i++)
            if (Covers(bar, in layout, in view, matches[i])) return true;
        return false;
    }

    /// <summary>
    /// Whether the bar should change places: it covers the current match where it is and wouldn't at the other place.
    /// With <paramref name="settled"/> (the view just came to rest on a match) also when it hides another match and
    /// the other place hides none. When both places cover the current match it stays where it is.
    /// </summary>
    public static bool ShouldMove(bool atBottom, in Layout layout, in View view, SearchMatch? current, TerminalSearch search, bool settled)
    {
        if (!layout.Known) return false;
        RectF here = layout.Place(atBottom), there = layout.Place(!atBottom);
        if (current is { } match)
        {
            if (Covers(here, in layout, in view, match)) return !Covers(there, in layout, in view, match);
            if (Covers(there, in layout, in view, match)) return false;
        }
        return settled && CoversAny(here, in layout, in view, search) && !CoversAny(there, in layout, in view, search);
    }
}
