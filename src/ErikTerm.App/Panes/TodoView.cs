using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>A line on screen: what it says, and the animations that carry it from the list before to this one.</summary>
internal sealed class TodoRow(TodoLine line)
{
    public TodoLine Line { get; private set; } = line;
    /// <summary>The state it had, which <see cref="Change"/> (0 to 1) fades out.</summary>
    public TodoState Before { get; private set; } = line.State;
    public Tween Change = new(1);
    /// <summary>Its top, from the top of the pane; negative: not placed yet.</summary>
    public Tween Y = new(-1);
    public Tween Appear = new(1);

    public void Become(TodoLine next, long now, float ms)
    {
        if (next.State != Line.State)
        {
            Before = Line.State;
            Change.Snap(0);
            Change.Set(1, now, ms);
        }
        Line = next;
    }

    public bool IsAnimating(long now) => Change.IsAnimating(now) || Y.IsAnimating(now) || Appear.IsAnimating(now);
}

/// <summary>
/// The to-do list a pane shows (in <see cref="RunPane"/>), with what moves between one version of it
/// and the next: a step keeps its row by its text, or by its place when the text changed too, so its mark changes where
/// it is instead of the whole list being drawn anew. Rendering/TodoRenderer.cs draws it. Main thread.
/// </summary>
internal sealed class TodoView
{
    /// <summary>How long a change takes, against animation_duration_ms.</summary>
    private const float Slower = 2f;

    public TodoList List { get; private set; }
    /// <summary>The list as its program gave it, without the pages and ticks <see cref="List"/> has.</summary>
    public TodoList Base { get; private set; }
    public List<TodoPage> Pages { get; } = [];
    public List<TodoRow> Rows { get; private set; }
    /// <summary>The part of the list's steps that is over, 0 to 1.</summary>
    public Tween Progress;
    /// <summary>How far it is scrolled, when it is longer than its pane.</summary>
    public TodoScroll Scroll { get; } = new();
    /// <summary>When the list last changed, in local time.</summary>
    public DateTime ChangedAt { get; private set; }
    /// <summary>What the user ticked off, by <see cref="TodoLine.Key"/>: it stays so in the lists that come after.</summary>
    public HashSet<string> Reviewed { get; } = [];
    /// <summary>What a click does, as last drawn: a line's mark ticks it off, its text opens its link.</summary>
    public readonly List<(RectF Rect, TodoLine Line, bool Tick)> Targets = [];
    /// <summary>The one under the pointer.</summary>
    public (TodoLine Line, bool Tick)? Hover { get; set; }
    /// <summary>Closed by the program it belongs to, not by the user: the next list may open again.</summary>
    public bool ClosedByProgram { get; set; }
    /// <summary>The first of the <see cref="Pages"/> on which a program waits for the user's answers; null: none.</summary>
    public TodoPage? WaitsOn => Pages.Find(p => !Reviewed.Contains(p.Key));
    /// <summary>The user closed it while a page waited (<see cref="WaitsOn"/>): it is hidden, and closes once nothing waits any more.</summary>
    public bool ClosesLater { get; set; }

    /// <param name="pages">Review pages, after a restart that keeps the shells; <paramref name="reviewed"/>: and what the user ticked off.</param>
    public TodoView(TodoList list, DateTime at, IEnumerable<TodoPage>? pages = null, IEnumerable<string>? reviewed = null)
    {
        Base = list;
        Pages.AddRange(pages ?? []);
        Reviewed.UnionWith(reviewed ?? []);
        List = list = list.With(Reviewed, Pages);
        Rows = [.. list.Lines.Select(l => new TodoRow(l))];
        Progress = new Tween(Share(list));
        ChangedAt = at;
    }

    private static float Share(TodoList list) => list.Total == 0 ? 0 : list.Over / (float)list.Total;

    /// <summary>Shows <paramref name="list"/> instead. False when it says the same.</summary>
    /// <param name="ms">animation_duration_ms; 0: at once.</param>
    public bool Show(TodoList list, long now, float ms, DateTime at)
    {
        Base = list;
        list = list.With(Reviewed, Pages);
        if (list.Title == List.Title && list.Lines.SequenceEqual(List.Lines)) return false;
        var old = Rows;
        var rows = new TodoRow?[list.Lines.Count];
        var taken = new HashSet<TodoRow>();
        for (int i = 0; i < rows.Length; i++)
        {
            var line = list.Lines[i];
            rows[i] = old.Find(r => r.Line.Kind == line.Kind && r.Line.Section == line.Section && r.Line.Text == line.Text && !taken.Contains(r));
            if (rows[i] is { } same) taken.Add(same);
        }
        for (int i = 0; i < rows.Length; i++)
        {
            var line = list.Lines[i];
            if (rows[i] is null && i < old.Count && old[i].Line.Kind == line.Kind && old[i].Line.Section == line.Section && taken.Add(old[i])) rows[i] = old[i];
            if (rows[i] is { } row) row.Become(line, now, ms * Slower);
            else
            {
                rows[i] = row = new TodoRow(line);
                row.Appear.Snap(0);
                row.Appear.Set(1, now, ms * Slower);
            }
        }
        (List, Rows, ChangedAt) = (list, [.. rows.Select(r => r!)], at);
        Progress.Set(Share(list), now, ms * Slower);
        return true;
    }

    /// <summary>The user looked at it, or didn't after all. What the program says is done stays so.</summary>
    public void Tick(TodoLine line, long now, float ms)
    {
        if (!line.Review || (!Reviewed.Remove(line.Key) && (!line.ToReview || !Reviewed.Add(line.Key)))) return;
        Show(Base, now, ms, ChangedAt);
    }

    /// <summary>A review page waits for the user.</summary>
    public void Add(TodoPage page, long now, float ms, DateTime at)
    {
        if (!Pages.Contains(page)) Pages.Add(page);
        Reviewed.Remove(page.Key); // a follow-up can have the address and title of the page before it
        Show(Base, now, ms, at);
    }

    /// <summary>The page has the user's answers: it is ticked off, until its program takes it away.</summary>
    public void Answered(TodoPage page, long now, float ms, DateTime at)
    {
        Reviewed.Add(page.Key);
        Show(Base, now, ms, at);
    }

    /// <summary>Takes the pages and lines that say <paramref name="text"/> off the list. False when there is none.</summary>
    public bool Remove(string text, long now, float ms, DateTime at)
    {
        int pages = Pages.RemoveAll(p => p.Title == text);
        var rest = Base.Without(text);
        if (pages == 0 && rest is null) return false;
        Show(rest ?? Base, now, ms, at);
        return true;
    }

    /// <summary>The texts of what the user ticked off in this list, for the program that made it.</summary>
    public IEnumerable<string> ReviewedTexts => List.Lines.Where(l => l.Review && Reviewed.Contains(l.Key)).Select(l => l.Text);

    public bool IsAnimating(long now)
    {
        return Progress.IsAnimating(now) || Scroll.IsAnimating(now) || Rows.Exists(r => r.IsAnimating(now));
    }

    /// <summary>A step is worked on or waits for the user: its mark breathes.</summary>
    public bool Breathes => Rows.Exists(r => r.Line is { Kind: TodoLineKind.Step, State: TodoState.Working or TodoState.NeedsYou });
}
