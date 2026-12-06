namespace ErikTerm.Ui.Compare;

/// <summary>
/// A review thread of the branch's GitHub pull request: where its first comment is and who wrote it, with the replies
/// in <see cref="Body"/>. <see cref="Quoted"/> holds the commented lines from the diff hunk, so the thread can find its
/// lines in the files as they are here.
/// </summary>
/// <param name="RootId">The first comment's id.</param>
/// <param name="LastId">The newest comment's id: a new reply makes it another thread for <see cref="GitHubThreadSet.SetAside"/>.</param>
/// <param name="StartLine">1-based, on the pull request's head (or base for <see cref="ReviewCommentSide.Old"/>); 0 for a comment on the whole file.</param>
/// <param name="Outdated">GitHub's position is gone: the line changed after the comment.</param>
public sealed record GitHubReviewThread(long RootId, long LastId, string Author, string Path, ReviewCommentSide Side, int StartLine, int EndLine,
    string[] Quoted, string Body, bool Outdated, bool Resolved);

/// <summary>What loading the pull request's threads gave.</summary>
/// <param name="PrNumber">0: no open pull request, or no gh; nothing to show.</param>
/// <param name="ResolvedKnown">False when GitHub couldn't say which threads are resolved: then they all show.</param>
/// <param name="Problem">Why nothing could be loaded; the threads already shown stay.</param>
/// <param name="Reviews">The reviewers' verdicts in words ("alice approved"), or null.</param>
public sealed record GitHubReviewLoad(int PrNumber, IReadOnlyList<GitHubReviewThread> Threads, bool ResolvedKnown = true, string? Problem = null, string? Reviews = null)
{
    public static GitHubReviewLoad None { get; } = new(0, []);

    public static GitHubReviewLoad Failed(string problem) => new(0, [], Problem: problem);
}

/// <summary>
/// The GitHub threads of a review as comments: resolved ones hidden unless asked for, and the ones sent to the agent or
/// hidden with x set aside until someone replies. Their ids start at <see cref="FirstId"/>, far above the ones written here.
/// </summary>
public sealed class GitHubThreadSet
{
    public const long FirstId = 1L << 40;

    private readonly HashSet<(long Root, long Last)> _setAside = [];
    private readonly Dictionary<long, GitHubReviewThread> _byId = [];
    private IReadOnlyList<GitHubReviewThread> _threads = [];
    private List<ReviewComment> _visible = [];

    public int PrNumber { get; private set; }
    public bool ShowResolved { get; private set; }
    public bool ResolvedKnown { get; private set; } = true;
    public string? Reviews { get; private set; }
    public int HiddenResolved { get; private set; }
    public int SetAsideCount { get; private set; }
    public int ResolvedCount { get; private set; }

    /// <summary>The threads on screen and to send, as comments.</summary>
    public IReadOnlyList<ReviewComment> Visible => _visible;

    public static bool IsGitHub(long id) => id >= FirstId;

    public GitHubReviewThread? ThreadOf(long id) => _byId.GetValueOrDefault(id);

    public void Apply(GitHubReviewLoad load)
    {
        PrNumber = load.PrNumber;
        _threads = load.PrNumber > 0 ? load.Threads : [];
        ResolvedKnown = load.ResolvedKnown;
        Reviews = load.PrNumber > 0 ? load.Reviews : null;
        Rebuild();
    }

    /// <summary>Another branch: nothing of the last one stays.</summary>
    public void Clear()
    {
        _setAside.Clear();
        ShowResolved = false;
        Apply(GitHubReviewLoad.None);
    }

    public void ToggleResolved()
    {
        ShowResolved = !ShowResolved;
        Rebuild();
    }

    /// <summary>Hides these threads until a reply comes in; ids that aren't GitHub threads are ignored.</summary>
    public void SetAside(IEnumerable<long> ids)
    {
        foreach (long id in ids)
            if (ThreadOf(id) is { } thread) _setAside.Add((thread.RootId, thread.LastId));
        Rebuild();
    }

    private void Rebuild()
    {
        _visible = [];
        _byId.Clear();
        HiddenResolved = SetAsideCount = ResolvedCount = 0;
        for (int i = 0; i < _threads.Count; i++)
        {
            var thread = _threads[i];
            if (thread.Resolved) ResolvedCount++;
            if (_setAside.Contains((thread.RootId, thread.LastId))) { SetAsideCount++; continue; }
            if (thread.Resolved && !ShowResolved) { HiddenResolved++; continue; }
            long id = FirstId + i;
            _byId[id] = thread;
            _visible.Add(new ReviewComment(id, thread.Path, thread.Side, thread.StartLine, thread.EndLine, thread.Quoted, thread.Body, null, thread.Author));
        }
    }

    /// <summary>The note line of the review, or null without a pull request.</summary>
    public string? Note()
    {
        if (PrNumber <= 0) return null;
        var parts = new List<string> { $"PR #{PrNumber}: {Counted.Of(_visible.Count, "GitHub thread")}" };
        if (!ResolvedKnown) parts.Add("resolved or not is unknown, all shown");
        else if (HiddenResolved > 0) parts.Add($"{HiddenResolved} resolved hidden (H shows)");
        else if (ShowResolved && ResolvedCount > 0) parts.Add($"{ResolvedCount} resolved shown (H hides)");
        if (SetAsideCount > 0) parts.Add($"{SetAsideCount} sent or hidden");
        if (Reviews is { } reviews) parts.Add(reviews);
        return string.Join(", ", parts);
    }
}
