using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The lines of Issues &amp; PRs' details pane for one pull request (pure, for the tests), in the CI box's line model
/// (<see cref="CiLine"/>), its checks built by the CI box's own row building: the header (title; where, who and which
/// branches; when; draft; mergeability; auto-merge), the reviewers with their votes, the checks or policies failing
/// first, the linked work items or the issues it closes, the comment threads, and the description as plain text. A part
/// that couldn't be fetched is a failure line; the other parts still show.
/// </summary>
internal static partial class PullRequestDetailsView
{
    /// <summary>A description is cut here (a few screens of text).</summary>
    public const int MaxDescriptionChars = 20_000;
    private const string Dot = " · ";

    /// <summary>The pane's lines; <paramref name="d"/> null: still loading, with what the list knows.</summary>
    public static List<CiLine> Lines(InboxItem item, PullRequestDetails? d, DateTimeOffset now)
    {
        if (d is null)
            return [new CiLine(CiLineKind.Title, item.Title), new CiLine(CiLineKind.Sub, Where(item, item.Author, item.HeadBranch, item.BaseBranch)),
                new CiLine(CiLineKind.Sub, "loading…")];
        var lines = new List<CiLine>();
        AddHeader(lines, item, d, now);
        AddReviewers(lines, d);
        AddChecks(lines, d, now);
        AddLinked(lines, item, d);
        AddThreads(lines, d);
        AddDescription(lines, d);
        return lines;
    }

    /// <summary>"acme/app #46 · alice · fix/parser → main".</summary>
    private static string Where(InboxItem item, string? author, string? head, string? target)
    {
        var parts = new List<string>(3) { InboxText.Reference(item) };
        if (author is { Length: > 0 }) parts.Add(author);
        if (head is { Length: > 0 } || target is { Length: > 0 }) parts.Add($"{head ?? "?"} → {target ?? "?"}");
        return string.Join(Dot, parts);
    }

    private static void AddHeader(List<CiLine> lines, InboxItem item, PullRequestDetails d, DateTimeOffset now)
    {
        lines.Add(new CiLine(CiLineKind.Title, d.Title.Length > 0 ? d.Title : item.Title));
        lines.Add(new CiLine(CiLineKind.Sub, Where(item, d.Author, d.HeadBranch, d.BaseBranch)));
        if (When(d, now) is { Length: > 0 } when) lines.Add(new CiLine(CiLineKind.Sub, when));
        if (d.Error is { } error)
        {
            lines.Add(Failure(error));
            return;
        }
        lines.Add(MergeLine(d));
        if (d.AutoMerge is { } auto) lines.Add(new CiLine(CiLineKind.Sub, auto));
    }

    /// <summary>"opened 3d ago · updated 2h ago · draft".</summary>
    internal static string When(PullRequestDetails d, DateTimeOffset now)
    {
        var parts = new List<string>(3);
        if (Ago(d.CreatedAt, now) is { } opened) parts.Add("opened " + opened);
        if (Ago(d.UpdatedAt, now) is { } updated) parts.Add("updated " + updated);
        if (d.Draft) parts.Add("draft");
        return string.Join(Dot, parts);
    }

    private static string? Ago(string? at, DateTimeOffset now) => InboxText.Age(at, now) switch
    {
        "" => null,
        "now" => "just now",
        var age => age + " ago",
    };

    /// <summary>Whether it would merge now, as a row with its mark.</summary>
    internal static CiLine MergeLine(PullRequestDetails d)
    {
        string target = d.BaseBranch is { Length: > 0 } b ? b : "the target";
        var (mark, text) = d.Mergeable switch
        {
            CiMergeable.Conflicts => (CiMark.Fail, "conflicts with " + target),
            CiMergeable.Clean => (CiMark.Pass, "no conflicts, can merge"),
            CiMergeable.Behind => (CiMark.Waiting, $"behind {target}: update the branch first"),
            CiMergeable.Blocked => (CiMark.Waiting, "blocked: " + (d.BlockedBy ?? "not mergeable yet")),
            _ => (CiMark.Queued, "mergeability not known yet"),
        };
        return new CiLine(CiLineKind.Row, text, Mark: mark);
    }

    private static CiLine Failure(string text) => new(CiLineKind.Row, text, Mark: CiMark.Fail);

    // ---- Reviewers ----------------------------------------------------------------------------------------------

    private static void AddReviewers(List<CiLine> lines, PullRequestDetails d)
    {
        if (d.Error is not null && d.Reviewers.Count == 0) return;
        lines.Add(new CiLine(CiLineKind.Header, "REVIEWERS"));
        if (d.Reviewers.Count == 0) lines.Add(new CiLine(CiLineKind.Sub, "no reviewers"));
        lines.AddRange(d.Reviewers.OrderBy(r => r.Required ? 0 : 1).Select(ReviewerLine));
    }

    /// <summary>"Dana (you)" with its vote's mark, and on the right "approved · required · team".</summary>
    internal static CiLine ReviewerLine(PrReviewer r)
    {
        var marks = new List<string>(3) { VoteText(r) };
        if (r.Required) marks.Add("required");
        if (r.Team) marks.Add("team");
        return new CiLine(CiLineKind.Row, r.You ? r.Name + " (you)" : r.Name, string.Join(Dot, marks), VoteMark(r.Vote));
    }

    internal static string VoteText(PrReviewer r) => r.Vote switch
    {
        PrVote.Approved => "approved",
        PrVote.ApprovedWithSuggestions => "approved with suggestions",
        PrVote.WaitingForAuthor => "waiting for author",
        PrVote.Rejected => "rejected",
        PrVote.ChangesRequested => "changes requested",
        PrVote.Commented => r.Requested ? "commented, asked again" : "commented",
        PrVote.Dismissed => "dismissed",
        PrVote.Declined => "declined",
        _ => r.Requested ? "review requested" : "no vote yet",
    };

    internal static CiMark VoteMark(PrVote vote) => vote switch
    {
        PrVote.Approved or PrVote.ApprovedWithSuggestions => CiMark.Pass,
        PrVote.Rejected or PrVote.ChangesRequested => CiMark.Fail,
        PrVote.WaitingForAuthor => CiMark.Waiting,
        PrVote.Dismissed or PrVote.Declined => CiMark.Skipped,
        _ => CiMark.Queued,
    };

    // ---- Checks, linked items, threads ----------------------------------------------------------------------------

    private static void AddChecks(List<CiLine> lines, PullRequestDetails d, DateTimeOffset now)
    {
        if (d.Error is not null && d.ChecksError is null && d.Checks.Count == 0) return;
        string head = d.Policies ? "POLICIES" : "CHECKS";
        var s = CiSummary.Of(d.Checks);
        lines.Add(new CiLine(CiLineKind.Header, s.Any ? $"{head}{Dot}{s.Counts().ToUpperInvariant()}" : head));
        if (d.ChecksError is { } error) lines.Add(Failure(error));
        else if (!s.Any) lines.Add(new CiLine(CiLineKind.Sub, d.Policies ? "no policies" : "no checks"));
        CiBoxModel.AddRows(lines, d.Checks, now);
    }

    private static void AddLinked(List<CiLine> lines, InboxItem item, PullRequestDetails d)
    {
        if (d.Error is not null && d.LinkedError is null && d.Linked.Count == 0) return;
        lines.Add(new CiLine(CiLineKind.Header, item.IsAzureDevOps ? "LINKED WORK ITEMS" : "CLOSES"));
        if (d.LinkedError is { } error) lines.Add(Failure(error));
        else if (d.Linked.Count == 0) lines.Add(new CiLine(CiLineKind.Sub, item.IsAzureDevOps ? "no linked work items" : "no issues"));
        lines.AddRange(d.Linked.Select(l => new CiLine(CiLineKind.Sub, l.Title is { } title ? l.Reference + "  " + title : l.Reference, l.State ?? "")));
    }

    private static void AddThreads(List<CiLine> lines, PullRequestDetails d)
    {
        if (d.Threads is null && d.ThreadsError is null) return;
        lines.Add(new CiLine(CiLineKind.Header, "COMMENTS"));
        if (d.ThreadsError is { } error) lines.Add(Failure(error));
        else if (d.Threads is { } t) lines.Add(new CiLine(CiLineKind.Sub, ThreadsText(t)));
    }

    /// <summary>"2 open threads · 5 resolved · 3 comments"; "no comments".</summary>
    internal static string ThreadsText(PrThreads t)
    {
        var parts = new List<string>(3);
        if (t.Open > 0) parts.Add(Counted.Of(t.Open, "open thread"));
        if (t.Resolved > 0) parts.Add($"{t.Resolved} resolved");
        if (t.Comments > 0) parts.Add(Counted.Of(t.Comments, "comment"));
        return parts.Count > 0 ? string.Join(Dot, parts) : "no comments";
    }

    private static void AddDescription(List<CiLine> lines, PullRequestDetails d)
    {
        string text = Sanitize(d.Description);
        if (text.Length == 0 && d.Error is not null) return;
        lines.Add(new CiLine(CiLineKind.Header, "DESCRIPTION"));
        if (text.Length == 0) lines.Add(new CiLine(CiLineKind.Sub, "no description"));
        else lines.AddRange(text.Split('\n').Select(p => new CiLine(CiLineKind.Body, p)));
    }

    // ---- The description as plain text --------------------------------------------------------------------------

    [GeneratedRegex(@"\x1b(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)?|.)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EscapeRegex();

    [GeneratedRegex(@"<!--.*?(?:-->|$)", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"!\[([^\]\n]{0,200})\]\([^)\n]{0,2000}\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MarkdownImageRegex();

    [GeneratedRegex(@"<img\b[^<>]{0,2000}>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlImageRegex();

    [GeneratedRegex(@"</?[A-Za-z][A-Za-z0-9-]{0,30}(?:\s[^<>]{0,2000})?/?>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTagRegex();

    /// <summary>
    /// The description as plain text: Markdown kept as it is written, but images as "[image: alt]", HTML comments
    /// (templates' hints) and tags left out, escape sequences and other control and format characters stripped, tabs as
    /// four spaces, at most one empty line in a row, cut at <see cref="MaxDescriptionChars"/>.
    /// </summary>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (text.Length > MaxDescriptionChars) text = text[..MaxDescriptionChars] + "…";
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        try
        {
            text = EscapeRegex().Replace(text, "");
            text = HtmlCommentRegex().Replace(text, "");
            text = MarkdownImageRegex().Replace(text, m => m.Groups[1].Length > 0 ? $"[image: {m.Groups[1].Value}]" : "[image]");
            text = HtmlImageRegex().Replace(text, "[image]");
            text = HtmlTagRegex().Replace(text, "");
        }
        catch (RegexMatchTimeoutException) { /* the text as far as it got: the characters below are still stripped */ }
        return Collapse(Plain(text));
    }

    /// <summary>Line breaks kept, tabs as four spaces, every other control or format character (bidi overrides too) left out.</summary>
    private static string Plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '\n') sb.Append(c);
            else if (c == '\t') sb.Append("    ");
            else if (!char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Trailing spaces off each line, at most one empty line in a row, none at the start or the end.</summary>
    private static string Collapse(string text)
    {
        var kept = new List<string>();
        foreach (string line in text.Split('\n').Select(l => l.TrimEnd()))
        {
            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)) continue;
            kept.Add(line);
        }
        while (kept.Count > 0 && kept[^1].Length == 0) kept.RemoveAt(kept.Count - 1);
        return string.Join('\n', kept);
    }

    // ---- Wrapping -----------------------------------------------------------------------------------------------

    /// <summary>
    /// The lines with the title and the description's lines wrapped at word boundaries to <paramref name="width"/>
    /// (<paramref name="measure"/>: a text's width, bold or not); a word wider than that is broken. Other lines are
    /// left for drawing to shorten.
    /// </summary>
    public static List<CiLine> Wrap(IReadOnlyList<CiLine> lines, Func<string, bool, float> measure, float width)
    {
        var wrapped = new List<CiLine>(lines.Count);
        foreach (var line in lines)
        {
            if (line.Kind is CiLineKind.Title or CiLineKind.Body)
            {
                bool bold = line.Kind == CiLineKind.Title;
                wrapped.AddRange(WrapText(line.Text, s => measure(s, bold), width).Select(t => line with { Text = t }));
            }
            else wrapped.Add(line);
        }
        return wrapped;
    }

    /// <summary>One line of text wrapped to <paramref name="width"/>: its indentation kept on each piece, an empty line kept.</summary>
    internal static List<string> WrapText(string text, Func<string, float> measure, float width)
    {
        if (text.Length == 0 || measure(text) <= width) return [text];
        string indent = text[..(text.Length - text.TrimStart(' ').Length)];
        if (measure(indent) > width / 2) indent = "";
        var pieces = new List<string>();
        string current = "";
        foreach (string word in text.TrimStart(' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = current.Length == 0 ? indent + word : current + " " + word;
            if (measure(candidate) <= width) { current = candidate; continue; }
            if (current.Length > 0) pieces.Add(current);
            current = Break(indent + word, measure, width, pieces);
        }
        if (current.Length > 0) pieces.Add(current);
        return pieces;
    }

    /// <summary>A word wider than the line, in pieces that fit (added to <paramref name="pieces"/>); returns the last one.</summary>
    private static string Break(string word, Func<string, float> measure, float width, List<string> pieces)
    {
        while (word.Length > 1 && measure(word) > width)
        {
            int fit = Fits(word, measure, width);
            if (fit < word.Length && char.IsHighSurrogate(word[fit - 1]) && fit > 1) fit--;
            pieces.Add(word[..fit]);
            word = word[fit..];
        }
        return word;
    }

    /// <summary>How many of <paramref name="word"/>'s first characters fit (at least one).</summary>
    private static int Fits(string word, Func<string, float> measure, float width)
    {
        int lo = 1, hi = word.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(word[..mid]) <= width) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }
}
