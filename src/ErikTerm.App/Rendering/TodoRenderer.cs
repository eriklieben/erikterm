using System.Globalization;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>How a to-do list lies in a pane: when it doesn't fit, the finished steps at the top fold into one line first.</summary>
/// <param name="Folded">How many rows from the top one line stands for; 0: none.</param>
/// <param name="Height">What the list then takes; more than there is room for: it scrolls.</param>
internal readonly record struct TodoFit(int Folded, float Height)
{
    /// <param name="heights">The rows' heights.</param>
    /// <param name="over">How many rows at the top are finished steps.</param>
    /// <param name="line">The height of the line that stands for folded rows.</param>
    public static TodoFit Of(IReadOnlyList<float> heights, int over, float line, float room)
    {
        float total = heights.Sum();
        int folded = 0;
        while (total > room && folded < over)
        {
            total -= heights[folded] - (folded == 0 ? line : 0);
            folded++;
        }
        return folded == 1 ? new TodoFit(0, heights.Sum()) : new TodoFit(folded, total); // one line for one step says less than the step
    }
}

/// <summary>
/// Draws a to-do pane (<see cref="TodoView"/>) in place of its terminal's cells: the title with the progress and a bar, the
/// steps with round marks, the current one on a tinted band, and the sections. Text is in the terminal's font and size.
/// A list that changes moves to its new state; nothing here runs while it stays as it is, but for the mark of a step in
/// progress, which breathes as an agent's dot does.
/// </summary>
internal static class TodoRenderer
{
    /// <summary>What every part draws with.</summary>
    private readonly record struct Brush(DrawList Dl, Theme Th, float Px, float Line, float Left, float Right, float Alpha, long Now);

    private const string NeedsYou = "needs you";

    public static void Draw(DrawList dl, Theme th, Pane pane, RectF rect, bool focused, long now)
    {
        var run = pane.Run!;
        var view = run.Todo!;
        run.Hints.Clear();
        view.Targets.Clear();
        float pad = MathF.Round(th.S(14)), line = dl.Fonts.CellHeight;
        var b = new Brush(dl, th, dl.Fonts.GridPx, line, rect.X + pad, rect.Right - pad, pane.Appear.Value(now), now);
        if (b.Alpha <= 0.01f || b.Right - b.Left < line) return;
        dl.PushClip(rect);
        float top = Header(b, view, MathF.Round(rect.Y + th.S(8)));
        float footer = MathF.Round(line * 1.5f), bottom = rect.Bottom - th.S(4);
        bool foot = bottom - top > footer + line * 3;
        Rows(b, view, top, rect.Y, bottom - (foot ? footer : 0) - top);
        if (foot) Footer(b, run, view, bottom - footer, footer, focused);
        dl.PopClip();
    }

    // ---- Title ------------------------------------------------------------------------------------------------

    private static float Header(in Brush b, TodoView view, float y)
    {
        var list = view.List;
        float baseline = Widgets.Baseline(b.Dl, b.Px, y, b.Line), right = b.Right;
        if (list.Total > 0)
        {
            float w = b.Dl.Measure(list.Progress, b.Px);
            if (w < (b.Right - b.Left) / 2)
            {
                b.Dl.Text(list.Progress, b.Right - w, baseline, b.Px, b.Th.Muted, b.Alpha);
                right -= w + b.Th.S(12);
            }
        }
        b.Dl.Text(b.Dl.Ellipsize(list.Title, b.Px, right - b.Left, FontStyle.Bold), b.Left, baseline, b.Px, b.Th.Foreground, b.Alpha, FontStyle.Bold);
        y += b.Line + MathF.Round(b.Th.S(6));
        if (list.Total == 0) return y;
        float h = MathF.Max(2, MathF.Round(b.Th.S(4))), share = view.Progress.Value(b.Now);
        var track = new RectF(b.Left, y, b.Right - b.Left, h);
        b.Dl.RoundRect(track, h / 2, Colors.Mix(b.Th.Background, b.Th.Foreground, 0.16f), b.Alpha);
        if (share > 0) b.Dl.RoundRect(track with { W = MathF.Max(h, track.W * share) }, h / 2, b.Th.Success, b.Alpha);
        return y + h + MathF.Round(b.Th.S(8));
    }

    // ---- Rows -------------------------------------------------------------------------------------------------

    private static float HeightOf(TodoLine line, float cell) => MathF.Round(cell * line switch
    {
        { Kind: TodoLineKind.Section } => 1.9f,
        { Kind: TodoLineKind.Step, Section: 0 } or { Review: true } => 1.35f,
        _ => 1.1f,
    });

    /// <param name="origin">What the rows' animated places count from: the pane's top, so a pane that moves takes them along.</param>
    private static void Rows(in Brush b, TodoView view, float top, float origin, float room)
    {
        var rows = view.Rows;
        float cell = b.Line, foldHeight = MathF.Round(cell * 1.35f);
        int over = 0;
        while (over < rows.Count && rows[over].Line is { Kind: TodoLineKind.Step, Section: 0 } l && TodoList.IsOver(l.State)) over++;
        var heights = rows.ConvertAll(r => HeightOf(r.Line, cell));
        var fit = TodoFit.Of(heights, over, foldHeight, room);
        view.Scroll.Row = cell;
        bool moved = view.Scroll.Layout(heights.Sum(), fit.Height, room, b.Now);
        int folded = view.Scroll.Unfolded ? 0 : fit.Folded;
        float offset = MathF.Round(view.Scroll.Offset(b.Now)), y = top;
        var area = new RectF(b.Left - b.Th.S(14), top, b.Right - b.Left + 2 * b.Th.S(14), room);
        b.Dl.PushClip(area);
        if (folded > 0)
        {
            Mark(b, TodoState.Done, y - offset, foldHeight, MarkSize(b), b.Alpha);
            Text(b, string.Create(CultureInfo.InvariantCulture, $"{folded} steps finished"), TextLeft(b), y - offset, foldHeight, b.Th.Muted, b.Alpha);
            y += foldHeight;
        }
        for (int i = folded; i < rows.Count; i++)
        {
            var row = rows[i];
            float place = y - origin;
            if (row.Y.Target < 0 || moved) row.Y.Snap(place);
            else row.Y.Set(place, b.Now, b.Th.AnimationMs * 1.5f);
            float at = MathF.Round(origin + row.Y.Value(b.Now)) - offset;
            if (at < area.Bottom && at + heights[i] > area.Y) Row(b with { Alpha = b.Alpha * row.Appear.Value(b.Now) }, view, row, at, heights[i]);
            y += heights[i];
        }
        foreach (var row in rows.Take(folded)) row.Y.Snap(-1); // placed anew when it shows again
        b.Dl.PopClip();
        KeepInside(view, area);
        if (view.Scroll.Needed) Thumb(b, area, offset, y - top);
    }

    /// <summary>What is scrolled out of view can't be clicked.</summary>
    private static void KeepInside(TodoView view, RectF area)
    {
        for (int i = view.Targets.Count - 1; i >= 0; i--)
        {
            var (rect, line, tick) = view.Targets[i];
            float y0 = MathF.Max(rect.Y, area.Y), y1 = MathF.Min(rect.Bottom, area.Bottom);
            if (y1 <= y0) view.Targets.RemoveAt(i);
            else view.Targets[i] = (rect with { Y = y0, H = y1 - y0 }, line, tick);
        }
    }

    /// <summary>The part of the list that is in view, on the pane's right edge: that there is more, and where.</summary>
    private static void Thumb(in Brush b, RectF area, float offset, float height)
    {
        float w = MathF.Max(2, MathF.Round(b.Th.S(4))), h = MathF.Min(area.H, MathF.Max(b.Th.S(24), area.H * area.H / height));
        float y = area.Y + (area.H - h) * Math.Clamp(offset / MathF.Max(1, height - area.H), 0, 1);
        b.Dl.RoundRect(new RectF(area.Right - w - b.Th.S(1), MathF.Round(y), w, h), w / 2, b.Th.Foreground, 0.3f * b.Alpha);
    }

    private static void Row(in Brush b, TodoView view, TodoRow row, float y, float h)
    {
        var line = row.Line;
        if (line.Kind == TodoLineKind.Section) Section(b, view, line, y, h);
        else if (line.Kind == TodoLineKind.Text) Linked(b, view, line, line.Text, (b.Left, y, h), b.Th.Muted);
        else if (line.Review) Review(b, view, row, y, h);
        else if (line.Section == 0) Step(b, view, row, y, h);
        else Job(b, view, row, y, h);
    }

    private static float MarkSize(in Brush b) => MathF.Round(b.Px * 0.92f);
    private static float TextLeft(in Brush b) => b.Left + MarkSize(b) + MathF.Round(b.Px * 0.7f);

    /// <summary>How much a step stands out: the one worked on and the one that waits for the user do, the others are muted.</summary>
    private static float Weight(TodoRow row, long now)
    {
        float before = IsCurrent(row.Before) ? 1 : 0, after = IsCurrent(row.Line.State) ? 1 : 0;
        return before + (after - before) * row.Change.Value(now);
    }

    private static bool IsCurrent(TodoState s) => s is TodoState.Working or TodoState.NeedsYou;

    private static uint Tone(Theme th, TodoState s) => s switch
    {
        TodoState.Done => th.Success,
        TodoState.Working => th.Accent,
        TodoState.NeedsYou => th.Warning,
        _ => th.Muted,
    };

    /// <summary>A step of the list itself: its mark, its text, and on a tinted band while it is the one that counts.</summary>
    private static void Step(in Brush b, TodoView view, TodoRow row, float y, float h)
    {
        var th = b.Th;
        var state = row.Line.State;
        float weight = Weight(row, b.Now), outset = MathF.Round(th.S(7)), gap = MathF.Round(th.S(2)); // so that the bands of two steps in a row don't touch
        if (weight > 0.01f)
        {
            uint tone = Tone(th, IsCurrent(state) ? state : row.Before);
            b.Dl.RoundRect(new RectF(b.Left - outset, y + gap, b.Right - b.Left + 2 * outset, h - 2 * gap), th.S(6), tone, 0.15f * weight * b.Alpha);
        }
        Marks(b, row, y, h, MarkSize(b));
        float x = TextLeft(b), right = b.Right;
        if (state == TodoState.NeedsYou && b.Dl.Measure(NeedsYou, b.Px) is var w && w < (b.Right - x) * 0.45f)
        {
            b.Dl.Text(NeedsYou, b.Right - w, Widgets.Baseline(b.Dl, b.Px, y, h), b.Px, th.Warning, b.Alpha * row.Change.Value(b.Now));
            right -= w + th.S(10);
        }
        uint rest = Colors.Mix(th.Muted, th.Foreground, state == TodoState.Later ? 0.45f : 0.2f);
        Linked(b with { Right = right }, view, row.Line, row.Line.Text, (x, y, h), Colors.Mix(rest, th.Foreground, weight));
    }

    /// <summary>Something for the user to look at: a mark they tick off with a click, its text, and where its link goes.</summary>
    private static void Review(in Brush b, TodoView view, TodoRow row, float y, float h)
    {
        var line = row.Line;
        float size = MarkSize(b), x = TextLeft(b), right = b.Right;
        Marks(b, row, y, h, size);
        var mark = new RectF(b.Left - b.Th.S(6), y, x - b.Left, h);
        view.Targets.Add((mark, line, true));
        if (view.Hover == (line, true) && line.ToReview) b.Dl.RoundRect(new RectF(b.Left, MathF.Round(y + h / 2 - size / 2), size, size), size / 2, b.Th.Success, 0.35f * b.Alpha);
        if (Place(line) is { } place && b.Dl.Measure(place, b.Px) is var w && w < (b.Right - x) * 0.4f)
        {
            b.Dl.Text(place, b.Right - w, Widgets.Baseline(b.Dl, b.Px, y, h), b.Px, b.Th.Muted, 0.8f * b.Alpha);
            right -= w + b.Th.S(10);
        }
        if (line.Link is null) view.Targets.Add((new RectF(x, y, right - x, h), line, true)); // nothing to open: all of it ticks
        Linked(b with { Right = right }, view, line, line.Text, (x, y, h), line.ToReview ? b.Th.Foreground : b.Th.Muted);
    }

    /// <summary>The site a link goes to, which its text can't hide; null: no link, or the text is the address itself.</summary>
    internal static string? Place(TodoLine line)
    {
        if (line.Link is not { } link || line.Text.Contains(link, StringComparison.Ordinal)) return null;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.IsFile) return Path.GetFileName(link.TrimEnd('/'));
        return uri.IdnHost.Length > 0 ? uri.IdnHost : uri.Scheme;
    }

    /// <summary>Text, which opens the line's link when it has one: in the accent, underlined under the pointer.</summary>
    private static void Linked(in Brush b, TodoView view, TodoLine line, string text, (float X, float Y, float H) at, uint color)
    {
        var (x, y, h) = at;
        if (line.Link is null)
        {
            Text(b, text, x, y, h, color, b.Alpha);
            return;
        }
        if (b.Right <= x) return;
        uint tone = line.Review && !line.ToReview ? color : Colors.Mix(b.Th.Accent, b.Th.Foreground, 0.25f);
        Text(b, text, x, y, h, tone, b.Alpha);
        float w = MathF.Min(b.Dl.Measure(text, b.Px), b.Right - x), under = MathF.Round(Widgets.Baseline(b.Dl, b.Px, y, h) + b.Px * 0.18f);
        view.Targets.Add((new RectF(x, y, w, h), line, false));
        if (view.Hover == (line, false)) b.Dl.Rect(x, under, x + w, under + MathF.Max(1, MathF.Round(b.Th.S(1))), tone, b.Alpha);
    }

    private static void Section(in Brush b, TodoView view, TodoLine line, float y, float h)
    {
        float rule = MathF.Round(y + h * 0.18f), text = MathF.Round(y + h * 0.38f), rest = h - (text - y);
        b.Dl.Rect(b.Left, rule, b.Right, rule + MathF.Max(1, MathF.Round(b.Th.S(1))), b.Th.Split, 0.6f * b.Alpha);
        var steps = view.List.Lines.Where(l => l.Kind == TodoLineKind.Step && l.Section == line.Section).ToList();
        int open = steps.Count(l => l.ToReview);
        string count = open > 0 ? string.Create(CultureInfo.InvariantCulture, $"{open} to review") : steps.Count.ToString(CultureInfo.InvariantCulture);
        float w = b.Dl.Measure(count, b.Px);
        if (count != "0") b.Dl.Text(count, b.Right - w, Widgets.Baseline(b.Dl, b.Px, text, rest), b.Px, open > 0 ? b.Th.Warning : b.Th.Muted, b.Alpha);
        float right = b.Right - w - b.Th.S(12);
        if (steps.Count(l => l is { ToReview: true, Link: not null }) > 1) right = OpenAll(b, view, line, right, text, rest);
        Text(b with { Right = right }, line.Text, b.Left, text, rest, b.Th.Muted, b.Alpha);
    }

    /// <summary>The review section's button, left of the count; where the heading now ends.</summary>
    private static float OpenAll(in Brush b, TodoView view, TodoLine section, float right, float y, float h)
    {
        const string Label = "Open all";
        float pad = b.Th.S(7), w = b.Dl.Measure(Label, b.Px) + 2 * pad, x = right - w;
        if (x < b.Left + b.Dl.Measure(section.Text, b.Px) + b.Th.S(8)) return right; // no room
        bool hover = view.Hover == (section, false);
        var box = new RectF(x, y, w, h);
        b.Dl.RoundRect(box, b.Th.S(5), b.Th.Accent, (hover ? 0.32f : 0.16f) * b.Alpha);
        b.Dl.Text(Label, x + pad, Widgets.Baseline(b.Dl, b.Px, y, h), b.Px, Colors.Mix(b.Th.Accent, b.Th.Foreground, 0.35f), b.Alpha);
        view.Targets.Add((box, section, false));
        return x - b.Th.S(8);
    }

    /// <summary>A line of a section: a small mark, and "name: what it does" in two columns.</summary>
    private static void Job(in Brush b, TodoView view, TodoRow row, float y, float h)
    {
        float dot = MathF.Round(b.Px * 0.45f), x = b.Left + dot + MathF.Round(b.Px * 0.6f);
        Marks(b, row, y, h, dot);
        var (name, detail) = Split(row.Line.Text);
        uint tone = Colors.Mix(b.Th.Muted, b.Th.Foreground, 0.2f + 0.8f * Weight(row, b.Now));
        if (detail is null)
        {
            Linked(b, view, row.Line, name, (x, y, h), tone);
            return;
        }
        float column = 0, gap = b.Dl.Measure(" ", b.Px) * 2;
        foreach (var l in view.List.Lines)
            if (l.Kind == TodoLineKind.Step && l.Section == row.Line.Section && Split(l.Text) is (var n, not null)) column = MathF.Max(column, b.Dl.Measure(n, b.Px));
        column = MathF.Min(column, (b.Right - x) * 0.45f);
        Linked(b with { Right = x + column }, view, row.Line, name, (x, y, h), tone);
        Text(b, detail, x + column + gap, y, h, b.Th.Muted, b.Alpha);
    }

    /// <summary>"r26-wheels: near tests" is a name and what it does.</summary>
    internal static (string Name, string? Detail) Split(string text)
    {
        int colon = text.IndexOf(": ", StringComparison.Ordinal);
        return colon <= 0 ? (text, null) : (text[..colon], text[(colon + 2)..].Trim());
    }

    // ---- Marks ------------------------------------------------------------------------------------------------

    /// <summary>The mark of the state it had, fading out under the one it has.</summary>
    private static void Marks(in Brush b, TodoRow row, float y, float h, float size)
    {
        float change = row.Change.Value(b.Now);
        if (change < 1) Mark(b, row.Before, y, h, size, b.Alpha * (1 - change));
        Mark(b, row.Line.State, y, h, size, b.Alpha * change);
    }

    private static void Mark(in Brush b, TodoState state, float y, float h, float size, float alpha)
    {
        if (alpha <= 0.01f) return;
        var dl = b.Dl;
        uint tone = Tone(b.Th, state);
        bool small = size < b.Px * 0.6f;
        float middle = y + h / 2, x = b.Left, top = MathF.Round(middle - size / 2);
        var disc = new RectF(x, top, size, size);
        // Paler by its colour, not by its alpha: the parts a disc is made of would show where they overlap.
        float strength = state == TodoState.Dropped ? 0.6f : 1;
        if (IsCurrent(state) && b.Th.AnimationMs > 0) strength = AgentBadge.Pulse(b.Now);
        uint fill = Colors.Mix(b.Th.Background, small && IsCurrent(state) ? b.Th.Warning : tone, strength);
        switch (state)
        {
            case TodoState.Later: Ring(b, disc, tone, alpha); break;
            case TodoState.Working when !small:
                Ring(b, disc, tone, alpha);
                float core = MathF.Round(size * 0.5f), inset = (size - core) / 2;
                dl.RoundRect(new RectF(x + inset, top + inset, core, core), core / 2, fill, alpha);
                break;
            case TodoState.Working or TodoState.NeedsYou:
                dl.RoundRect(disc, size / 2, fill, alpha);
                break;
            default:
                dl.RoundRect(disc, size / 2, fill, alpha);
                if (!small) Cut(b, disc, state, alpha);
                break;
        }
    }

    private static void Ring(in Brush b, RectF disc, uint tone, float alpha) =>
        AgentBadge.Ring(b.Dl, disc.X, disc.Y, disc.W, MathF.Max(1, MathF.Round(b.Th.S(1.3f))), tone, alpha);

    /// <summary>The check in a finished step's disc, or the dash in a dropped one's, in the background's colour.</summary>
    private static void Cut(in Brush b, RectF disc, TodoState state, float alpha)
    {
        float s = disc.W, width = MathF.Max(1.4f, s * 0.13f);
        void Stroke(in Brush brush, float x0, float y0, float x1, float y1) =>
            brush.Dl.Capsule(disc.X + x0 * s, disc.Y + y0 * s, disc.X + x1 * s, disc.Y + y1 * s, width, brush.Th.Background, alpha);
        if (state == TodoState.Dropped) Stroke(b, 0.29f, 0.5f, 0.71f, 0.5f);
        else
        {
            Stroke(b, 0.28f, 0.52f, 0.44f, 0.68f);
            Stroke(b, 0.44f, 0.68f, 0.73f, 0.35f);
        }
    }

    // ---- Last line --------------------------------------------------------------------------------------------

    private static readonly (RunHint Hint, string Key, string Words)[] Keys = [(RunHint.Minimize, "M", " hides"), (RunHint.Close, "Esc", " closes")];

    /// <summary>When the list last changed; the keys, which also work with a click, while the pane has the focus.</summary>
    private static void Footer(in Brush b, RunPane run, TodoView view, float y, float h, bool focused)
    {
        float baseline = Widgets.Baseline(b.Dl, b.Px, y, h), x = b.Left;
        if (!focused)
        {
            Text(b, "Changed " + view.ChangedAt.ToString("HH:mm", CultureInfo.InvariantCulture), x, y, h, b.Th.Muted, 0.75f * b.Alpha);
            return;
        }
        foreach (var (hint, key, words) in Keys)
        {
            if (hint == RunHint.Minimize && run.Pill.LeadId == 0) continue; // no strip it could go to
            float start = x;
            x += b.Dl.Text(key, x, baseline, b.Px, b.Th.Foreground, b.Alpha, FontStyle.Bold);
            x += b.Dl.Text(words, x, baseline, b.Px, b.Th.Muted, b.Alpha);
            run.Hints.Add((new RectF(start, y, x - start, h), hint));
            x += b.Dl.Measure("   ", b.Px);
        }
    }

    private static void Text(in Brush b, string text, float x, float y, float h, uint color, float alpha)
    {
        if (b.Right > x) b.Dl.Text(b.Dl.Ellipsize(text, b.Px, b.Right - x), x, Widgets.Baseline(b.Dl, b.Px, y, h), b.Px, color, alpha);
    }
}
