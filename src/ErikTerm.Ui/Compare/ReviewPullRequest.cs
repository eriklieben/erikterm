namespace ErikTerm.Ui.Compare;

/// <summary>
/// A pull request reviewed in a local checkout (<c>erikterm review --pr</c>, from Issues &amp; PRs): its head was fetched
/// into <see cref="Ref"/> and is compared with <see cref="Base"/>, the target branch as fetched from <see cref="Remote"/>.
/// <see cref="Repo"/> is "owner/name" on GitHub and "organization/project/repository" on Azure DevOps.
/// </summary>
public sealed record ReviewPullRequest(string Repo, int Number, string Title, string HeadBranch, string Remote, string Base)
{
    /// <summary>Where the fetched heads are kept: refs/erikterm/pr/N, never a branch.</summary>
    public const string RefPrefix = "refs/erikterm/pr/";

    /// <summary>A pull request from a fork (GitHub): its branch isn't on <see cref="Remote"/>.</summary>
    public bool Fork { get; init; }

    public bool IsGitHub => Repo.Count(c => c == '/') == 1;

    /// <summary>"#42" on GitHub, "!42" on Azure DevOps.</summary>
    public string Reference => (IsGitHub ? "#" : "!") + Number;

    /// <summary>The fetched head: refs/erikterm/pr/N.</summary>
    public string Ref => RefPrefix + Number;

    /// <summary>"acme/app #42", or "web/shop !42" (project and repository) on Azure DevOps.</summary>
    public string Label
    {
        get
        {
            if (IsGitHub) return $"{Repo} {Reference}";
            int slash = Repo.IndexOf('/');
            return $"{Repo[(slash + 1)..]} {Reference}";
        }
    }
}

/// <summary>A vote on a pull request from its review.</summary>
public enum ReviewVote { Approve, WaitForAuthor, Reject }

/// <summary>What a pull request's review asks of the erikterm around it; every call runs on a background thread.</summary>
public interface IReviewPullRequestHost
{
    /// <summary>
    /// Asks erikterm to show the vote's exact command and cast it once confirmed; null when it is asking, else why it
    /// can't. <paramref name="message"/> is the text of a request for changes (GitHub needs one).
    /// </summary>
    string? Vote(ReviewPullRequest pr, ReviewVote vote, string? message);

    /// <summary>Asks erikterm for a worktree of the pull request's branch in the checkout at <paramref name="root"/>, in a new tab; null on success.</summary>
    string? Worktree(ReviewPullRequest pr, string root);
}

/// <summary>For a review outside erikterm: nothing to vote or start a worktree through.</summary>
internal sealed class NoPullRequestHost : IReviewPullRequestHost
{
    public string? Vote(ReviewPullRequest pr, ReviewVote vote, string? message) => "Voting needs erikterm around the review";
    public string? Worktree(ReviewPullRequest pr, string root) => "A worktree needs erikterm around the review";
}

/// <summary>
/// A pull request review's own keys: <c>A</c> approves, <c>W</c> waits for the author (on GitHub: requests changes,
/// with a message typed here first), <c>X</c> rejects (Azure DevOps), <c>w</c> starts a worktree of its branch. A vote is
/// only asked for here: erikterm shows the command in its info bar and runs it after you confirm there.
/// </summary>
internal sealed class ReviewPullRequestActions(IBackground background, IReviewPullRequestHost host, IReviewCommentView view)
{
    private const int EditorWidth = 72, EditorRows = 4;

    private CommentEditor? _editor;
    private bool _busy;
    private int _textWidth = EditorWidth - 4;

    public bool EditorOpen => _editor is not null;

    private ReviewPullRequest? PullRequest => view.Snapshot?.PullRequest;

    /// <summary>The keys; false when <paramref name="letter"/> isn't one, or this isn't a pull request's review.</summary>
    public bool OnCommandKey(char letter)
    {
        if (PullRequest is not { } pr || letter is not ('A' or 'W' or 'X' or 'w')) return false;
        switch (letter)
        {
            case 'A': Ask(pr, ReviewVote.Approve, null); break;
            case 'W' when pr.IsGitHub: _editor = new CommentEditor(""); break;
            case 'W': Ask(pr, ReviewVote.WaitForAuthor, null); break;
            case 'X' when pr.IsGitHub: view.Say("GitHub has no reject: W requests changes"); break;
            case 'X': Ask(pr, ReviewVote.Reject, null); break;
            default: StartWorktree(pr); break;
        }
        return true;
    }

    public void OnPaste(string text) => _editor?.Insert(text);

    public void OnEditorKey(KeyEvent key)
    {
        if (key.Key == TuiKey.Esc || (key.Key == TuiKey.Char && key.Ctrl && key.Rune == 'c')) { _editor = null; return; }
        if (key.Key != TuiKey.Enter) { _editor!.OnKey(key, _textWidth); return; }
        string message = _editor!.Text.Trim();
        if (message.Length == 0) { view.Say("Say what should change: GitHub needs a message to request changes", error: true); return; }
        _editor = null;
        if (PullRequest is { } pr) Ask(pr, ReviewVote.WaitForAuthor, message);
    }

    private void Ask(ReviewPullRequest pr, ReviewVote vote, string? message)
    {
        if (_busy) return;
        _busy = true;
        background.Run(() => host.Vote(pr, vote, message), problem =>
        {
            _busy = false;
            if (problem is null) view.Say($"{VoteName(pr, vote)} {pr.Reference}? Confirm it in erikterm's bar above");
            else view.Say(problem, error: true);
        });
    }

    private void StartWorktree(ReviewPullRequest pr)
    {
        if (_busy || view.Snapshot is not { } snapshot) return;
        _busy = true;
        view.Say($"Creating a worktree for {pr.Reference}...");
        background.Run(() => host.Worktree(pr, snapshot.Root), problem =>
        {
            _busy = false;
            if (problem is null) view.Say($"The worktree of {pr.Reference} is open in a new tab");
            else view.Say(problem, error: true);
        });
    }

    /// <summary>"Approve", "Request changes on" (GitHub), "Wait for the author on", "Reject": what the status line says.</summary>
    internal static string VoteName(ReviewPullRequest pr, ReviewVote vote) => vote switch
    {
        ReviewVote.Approve => "Approve",
        ReviewVote.Reject => "Reject",
        _ => pr.IsGitHub ? "Request changes on" : "Wait for the author on",
    };

    /// <summary>The footer's keys of a pull request's review.</summary>
    public static string[] FooterItems(ReviewPullRequest pr) => pr.IsGitHub
        ? ["A approve", "W request changes", "w worktree"]
        : ["A approve", "W wait for author", "X reject", "w worktree"];

    public void RenderPopup(Frame f)
    {
        if (_editor is not { } editor || PullRequest is not { } pr) return;
        var theme = view.Theme;
        int width = Math.Min(EditorWidth, f.Width - 4), inner = width - 4;
        _textWidth = Math.Max(1, inner);
        var rows = TuiText.Wrap(editor.Text, _textWidth);
        int textRows = Math.Clamp(rows.Count, EditorRows, EditorRows * 2);
        int height = textRows + 4;
        int x = Math.Max(0, (f.Width - width) / 2), y = Math.Max(0, (f.Height - height) / 2);
        f.Fill(x, y, width, height, theme.Text, theme.Surface0);
        f.Text(x + 2, y + 1, inner, $"Request changes on {pr.Label}: what should change?", theme.Subtext, theme.Surface0, CellAttrs.Bold);
        int caretRow = editor.RowOfCaret(_textWidth);
        int top = Math.Clamp(caretRow - textRows + 1, 0, Math.Max(0, rows.Count - textRows));
        for (int r = 0; r < textRows && top + r < rows.Count; r++)
        {
            var (start, end) = rows[top + r];
            f.Text(x + 2, y + 2 + r, inner, editor.Text.AsSpan(start, end - start), theme.Text, theme.Surface0);
        }
        int caretX = x + 2 + TuiText.Width(editor.Text.AsSpan(rows[caretRow].Start, editor.Caret - rows[caretRow].Start));
        f.Put(Math.Min(caretX, x + width - 3), y + 2 + caretRow - top, " ", theme.OnAccent, theme.Lavender);
        f.Text(x + 2, y + height - 1, inner, "Enter continue (erikterm shows the command first)  ·  Ctrl+N new line  ·  Esc cancel", theme.Overlay, theme.Surface0);
    }
}
