using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.Core;

namespace ErikTerm.App.Panes;

/// <summary>How a step of a to-do list stands.</summary>
internal enum TodoState
{
    /// <summary><c>- [ ]</c></summary>
    Later,
    /// <summary><c>- [~]</c></summary>
    Working,
    /// <summary><c>- [?]</c>: it waits for the user.</summary>
    NeedsYou,
    /// <summary><c>- [x]</c></summary>
    Done,
    /// <summary><c>- [-]</c>: it isn't going to be done here.</summary>
    Dropped,
}

/// <summary>A review page that waits for the user (`erikterm cli ask`, Cli/AskCli.cs).</summary>
internal sealed record TodoPage(string Title, string Url)
{
    public string Key => Url + "\n" + Title;
}

internal enum TodoLineKind { Step, Section, Text }

/// <param name="State">Of a step; Later for other lines.</param>
/// <param name="Section">Which <c>##</c> section it is in, counted from 1; 0: the list itself, before the first one.</param>
/// <param name="Link">What a click on it opens: a URL, or a file (from the caller's folder when it isn't a whole path).</param>
/// <param name="Review">A step of a review section: the user ticks it off.</param>
internal sealed record TodoLine(TodoLineKind Kind, string Text, TodoState State = TodoState.Later, int Section = 0, string? Link = null, bool Review = false)
{
    /// <summary>What a tick is remembered by: another text or link is something new to look at.</summary>
    public string Key => Link + "\n" + Text;
    public bool ToReview => Review && !TodoList.IsOver(State);
}

/// <summary>
/// The list a to-do pane shows (WindowFeatures/WindowTodos.cs): Markdown with a <c># title</c>, steps (<c>- [x] text</c>, see <see cref="TodoState"/>),
/// <c>## sections</c> with steps of their own, and other lines as plain text. The steps before the first section are the
/// list's progress; those in sections are what goes on beside it. A section called Review has what the user should look at,
/// which only they tick off. A line can have a link: <c>[text](target)</c>, or a web address as it is.
/// </summary>
internal sealed partial class TodoList
{
    /// <summary>More than fits on any screen; a longer list is refused rather than cut without a word.</summary>
    public const int MaxLines = 300, MaxChars = 32_768;

    public const string DefaultTitle = "Todo";

    /// <summary>The Markdown it was read from (kept across a restart that keeps the shells).</summary>
    public string Source { get; private init; } = "";
    public string Title { get; private init; } = DefaultTitle;
    public IReadOnlyList<TodoLine> Lines { get; private init; } = [];
    /// <summary>The list's own steps: all of them, and those that are over (done or dropped).</summary>
    public int Total { get; private init; }
    public int Over { get; private init; }
    /// <summary>The first step that needs the user, else the first one that is worked on, else the next; null: nothing left.</summary>
    public TodoLine? Current { get; private init; }

    /// <summary>What the user hasn't looked at yet.</summary>
    public int ToReview { get; private init; }

    public string Progress => string.Create(CultureInfo.InvariantCulture, $"{Over} of {Total}");

    public static bool IsOver(TodoState state) => state is TodoState.Done or TodoState.Dropped;

    /// <summary>The list in <paramref name="markdown"/>; null and why not in <paramref name="problem"/> when there is none to show.</summary>
    public static TodoList? Parse(string markdown, out string? problem)
    {
        problem = null;
        if (markdown.Length > MaxChars) problem = $"the list is too long (at most {MaxChars} characters)";
        string? title = null;
        var lines = new List<TodoLine>();
        int section = 0;
        bool review = false;
        foreach (string line in problem is null ? markdown.ReplaceLineEndings("\n").Split('\n').Select(l => CommandLineText.Clean(l)).Where(l => l.Length > 0) : [])
        {
            if (title is null && lines.Count == 0 && line.StartsWith("# ", StringComparison.Ordinal)) title = Plain(line[2..]);
            else if (line.StartsWith('#') && line.TrimStart('#') is { Length: > 0 } heading && heading[0] == ' ')
            {
                lines.Add(new TodoLine(TodoLineKind.Section, Plain(heading), Section: ++section));
                review = ReviewTitle().IsMatch(lines[^1].Text);
            }
            else lines.Add(Step(line, section, review) ?? WithLink(new TodoLine(TodoLineKind.Text, line, Section: section)));
        }
        if (lines.Count > MaxLines) problem = $"the list is too long (at most {MaxLines} lines)";
        else if (lines.Count == 0) problem ??= "no list: give it as Markdown on standard input, one \"- [ ] step\" per line";
        if (problem is not null) return null;
        return Of(markdown, title is { Length: > 0 } ? title : DefaultTitle, lines);
    }

    private static TodoList Of(string source, string title, List<TodoLine> lines)
    {
        var own = lines.FindAll(l => l is { Kind: TodoLineKind.Step, Section: 0 });
        return new TodoList
        {
            Source = source, Title = title, Lines = lines, ToReview = lines.Count(l => l.ToReview),
            Total = own.Count, Over = own.Count(l => IsOver(l.State)),
            Current = own.Find(l => l.State == TodoState.NeedsYou) ?? own.Find(l => l.State == TodoState.Working) ?? own.Find(l => l.State == TodoState.Later),
        };
    }

    /// <summary>What there is when only review pages wait: no steps of a program's own.</summary>
    public static TodoList Empty { get; } = Of("", "Waiting for you", []);

    /// <summary>This list with <paramref name="pages"/> in its review section (one of its own when there is none), and what the user ticked off done.</summary>
    public TodoList With(IReadOnlySet<string> reviewed, IReadOnlyList<TodoPage> pages)
    {
        var lines = Lines.ToList();
        if (pages.Count > 0) AddTo(lines, pages);
        return Of(Source, Title, lines.ConvertAll(l => l.ToReview && reviewed.Contains(l.Key) ? l with { State = TodoState.Done } : l));
    }

    private static void AddTo(List<TodoLine> lines, IReadOnlyList<TodoPage> pages)
    {
        int after = lines.FindLastIndex(l => l.Review);
        if (after < 0) after = lines.FindIndex(l => l.Kind == TodoLineKind.Section && ReviewTitle().IsMatch(l.Text));
        if (after < 0)
        {
            after = lines.Count;
            lines.Add(new TodoLine(TodoLineKind.Section, "Review", Section: lines.Count(l => l.Kind == TodoLineKind.Section) + 1));
        }
        int section = lines[after].Section;
        lines.InsertRange(after + 1, pages.Select(p => new TodoLine(TodoLineKind.Step, p.Title, Section: section, Link: p.Url, Review: true)));
    }

    /// <summary>The list without the lines that say <paramref name="text"/>; null when none does. What is left may be <see cref="Empty"/>.</summary>
    public TodoList? Without(string text)
    {
        var kept = Source.ReplaceLineEndings("\n").Split('\n').ToList();
        int taken = kept.RemoveAll(raw => (Step(CommandLineText.Clean(raw), 0, false) ?? WithLink(new TodoLine(TodoLineKind.Text, CommandLineText.Clean(raw)))).Text == text);
        return taken == 0 ? null : Parse(string.Join('\n', kept), out _) ?? Empty;
    }

    /// <summary>"- [x] text" (also with * or +); a bullet without a box is a step still to do. Null: not a step.</summary>
    private static TodoLine? Step(string line, int section, bool review)
    {
        if (line.Length < 3 || line[0] is not ('-' or '*' or '+') || line[1] != ' ') return null;
        string text = line[2..].TrimStart();
        var state = TodoState.Later;
        if (text.Length >= 3 && text[0] == '[' && text[2] == ']' && (text.Length == 3 || text[3] == ' '))
        {
            state = text[1] switch
            {
                'x' or 'X' => TodoState.Done,
                '-' => TodoState.Dropped,
                '~' or '/' or '>' => TodoState.Working,
                '?' or '!' => TodoState.NeedsYou,
                _ => TodoState.Later,
            };
            text = text[3..];
        }
        if (review && !IsOver(state)) state = TodoState.Later; // it waits for the user either way
        return WithLink(new TodoLine(TodoLineKind.Step, text, state, section, Review: review)) is { Text.Length: > 0 } step ? step : null;
    }

    /// <summary>The line with its first link taken out of its text, and without marks.</summary>
    private static TodoLine WithLink(TodoLine line)
    {
        if (MarkdownLink().Match(line.Text) is { Success: true } m)
            return line with { Text = Plain(line.Text[..m.Index] + m.Groups[1].Value + line.Text[(m.Index + m.Length)..]), Link = m.Groups[2].Value };
        return line with { Text = Plain(line.Text), Link = WebAddress().Match(line.Text) is { Success: true } web ? web.Value.TrimEnd('.', ',', ';', ':', ')', '`', '*') : null };
    }

    [GeneratedRegex(@"\[([^\[\]]+)\]\(<?([^()<>\s]+)>?\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"^((for|to|needs) )?(your )?review$", RegexOptions.IgnoreCase)]
    private static partial Regex ReviewTitle();

    /// <summary>Without the marks of bold text and code, which the pane doesn't style.</summary>
    private static string Plain(string text) => text.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal).Trim();

    /// <summary>The list as the pane's text, for get-text, search and screen readers: what it shows, in words.</summary>
    public string ToText()
    {
        var sb = new StringBuilder(Title);
        if (Total > 0) sb.Append(" · ").Append(Progress);
        sb.Append('\n');
        foreach (var line in Lines)
        {
            if (line.Kind == TodoLineKind.Section) sb.Append('\n');
            if (line.Kind == TodoLineKind.Step) sb.Append(Mark(line.State));
            sb.Append(line.Text);
            if (line.Link is { } link && !line.Text.Contains(link, StringComparison.Ordinal)) sb.Append(" (").Append(link).Append(')');
            if (line.State == TodoState.NeedsYou) sb.Append(" (needs you)");
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    private static string Mark(TodoState state) => state switch
    {
        TodoState.Done => "[x] ",
        TodoState.Dropped => "[-] ",
        TodoState.Working => "[~] ",
        TodoState.NeedsYou => "[?] ",
        _ => "[ ] ",
    };
}
