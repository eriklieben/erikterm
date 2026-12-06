using System.Globalization;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Agents;

/// <summary>
/// The state of the Agent Sessions browser (<see cref="Ui.AgentSessionsOverlay"/> draws it): the sessions, the scope (the
/// focused pane's repository, or everything), the filter, the selection and the details view. No I/O.
/// </summary>
internal sealed class AgentSessionBrowser
{
    public const int PageRows = 10;

    private IReadOnlyList<PastSession> _all = [];
    private readonly List<PastSession> _shown = [];
    private HashSet<string> _open = [];

    /// <summary>The focused pane's repository (<see cref="PastSessionFiles.RepoKey"/>), or null.</summary>
    public string? ScopeRepo { get; private set; }

    /// <summary>The focused pane's directory: the scope when it isn't in a repository; null when unknown.</summary>
    public string? ScopeDirectory { get; private set; }

    /// <summary>All sessions, not just the scope's.</summary>
    public bool ShowAll { get; private set; }

    public string Filter { get; private set; } = "";

    /// <summary>Typing goes to the filter (after <c>/</c> or a first typed character).</summary>
    public bool Filtering { get; private set; }

    /// <summary>The selected session's details are shown instead of the list.</summary>
    public bool Details { get; private set; }

    public int Selected { get; private set; }

    /// <summary>A scan has delivered sessions.</summary>
    public bool Loaded { get; private set; }

    /// <summary>The sessions that pass the scope and the filter, newest first.</summary>
    public IReadOnlyList<PastSession> Shown => _shown;

    public PastSession? Current => Selected < _shown.Count ? _shown[Selected] : null;

    /// <summary>There is a scope to toggle: the focused pane's directory is known.</summary>
    public bool HasScope => ScopeRepo is not null || ScopeDirectory is not null;

    /// <summary>The scope's name: the repository's folder ("erikterm"), else the directory's.</summary>
    public string ScopeName
    {
        get
        {
            string? root = ScopeRepo is { } repo ? RepoFolder(repo) : ScopeDirectory;
            if (root is null) return "";
            string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name.Length > 0 ? name : root;
        }
    }

    /// <summary>A repository key's working folder: the folder that holds its .git.</summary>
    private static string RepoFolder(string repo) =>
        Path.GetFileName(repo) == ".git" && Path.GetDirectoryName(repo) is { } parent ? parent : repo;

    /// <summary>Starts over for the focused pane in <paramref name="directory"/> (in repository <paramref name="repoKey"/>).</summary>
    public void Open(string? directory, string? repoKey, IEnumerable<string>? openSessionIds = null)
    {
        ScopeDirectory = directory;
        ScopeRepo = repoKey;
        ShowAll = !HasScope;
        Filter = "";
        Filtering = Details = Loaded = false;
        Selected = 0;
        _open = openSessionIds is null ? [] : new HashSet<string>(openSessionIds, StringComparer.Ordinal);
        _all = [];
        _shown.Clear();
    }

    /// <summary>The session is open in a pane right now.</summary>
    public bool IsOpen(PastSession s) => _open.Contains(s.Id);

    /// <summary>A scan's result; the selected session stays selected when it is still shown.</summary>
    public void Load(IReadOnlyList<PastSession> sessions)
    {
        _all = sessions;
        Loaded = true;
        Refilter(keepSelection: true);
    }

    public void ToggleScope()
    {
        if (!HasScope) return;
        ShowAll = !ShowAll;
        Refilter(keepSelection: true);
    }

    public void Move(int delta)
    {
        if (_shown.Count == 0) return;
        Selected = Math.Clamp(Selected + delta, 0, _shown.Count - 1);
    }

    public void Select(int index)
    {
        if (index >= 0 && index < _shown.Count) Selected = index;
    }

    public void StartFilter()
    {
        Details = false;
        Filtering = true;
    }

    public void Type(string text)
    {
        Details = false;
        Filtering = true;
        Filter += text;
        Refilter(keepSelection: false);
    }

    /// <summary>Removes the filter's last character; with nothing left, typing stops going to the filter.</summary>
    public void Backspace()
    {
        if (Filter.Length == 0)
        {
            Filtering = false;
            return;
        }
        var info = new StringInfo(Filter);
        Filter = info.LengthInTextElements <= 1 ? "" : info.SubstringByTextElements(0, info.LengthInTextElements - 1);
        Refilter(keepSelection: false);
    }

    public void ToggleDetails()
    {
        if (Current is not null) Details = !Details;
    }

    /// <summary>Esc: closes the details, then the filter; true when nothing was left to close (the browser closes).</summary>
    public bool Escape()
    {
        if (Details)
        {
            Details = false;
            return false;
        }
        if (!Filtering && Filter.Length == 0) return true;
        Filtering = false;
        Filter = "";
        Refilter(keepSelection: true);
        return false;
    }

    private void Refilter(bool keepSelection)
    {
        string? keep = keepSelection ? Current?.File : null;
        _shown.Clear();
        string[] words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var s in _all)
            if (InScope(s) && Matches(s, words)) _shown.Add(s);
        int index = keep is null ? -1 : _shown.FindIndex(s => s.File == keep);
        Selected = index >= 0 ? index : 0;
        if (_shown.Count == 0) Details = false;
    }

    /// <summary>In the scope: the same repository, else under the focused directory; everything with <see cref="ShowAll"/>.</summary>
    public bool InScope(PastSession s)
    {
        if (ShowAll) return true;
        if (ScopeRepo is not null) return s.RepoKey == ScopeRepo;
        return ScopeDirectory is not null && IsUnder(s.Directory, ScopeDirectory);
    }

    private static bool IsUnder(string path, string root)
    {
        string r = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path == r || path.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>Every word appears in the title or the directory (ignoring case); the conversation is never searched.</summary>
    public static bool Matches(PastSession s, string[] words)
    {
        foreach (string w in words)
        {
            bool hit = (s.Title?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) || s.Directory.Contains(w, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }
}

/// <summary>How the session browser writes a session's fields.</summary>
internal static class AgentSessionText
{
    /// <summary>The title the agent stored, else the directory's name.</summary>
    public static string Title(PastSession s)
    {
        if (s.Title is { } title) return title;
        string name = Path.GetFileName(s.Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.Length > 0 ? name : s.Directory;
    }

    /// <summary>"Claude", "Copilot", or the id for an agent erikterm doesn't know.</summary>
    public static string Agent(string agentId) => AgentCatalog.ById(agentId)?.Name ?? agentId;

    /// <summary>
    /// The directory with the home folder as ~ and, past three parts, only the last two ("…/erikterm/src"), so rows from
    /// deep worktree folders stay readable.
    /// </summary>
    public static string Folder(string directory, string home)
    {
        string d = directory;
        string prefix = "";
        if (home.Length > 1 && (d == home || d.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
        {
            d = d[home.Length..];
            prefix = "~";
        }
        string[] parts = d.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 3) return "…" + Path.DirectorySeparatorChar + parts[^2] + Path.DirectorySeparatorChar + parts[^1];
        return prefix.Length > 0 ? prefix + d : directory;
    }

    /// <summary>When, in local time: "14:32" today, "yesterday", a weekday for the last week, then "3 Dec", and "3 Dec 2025" in another year.</summary>
    public static string When(DateTime utc, DateTime nowLocal)
    {
        var at = utc.ToLocalTime();
        var inv = CultureInfo.InvariantCulture;
        int days = (nowLocal.Date - at.Date).Days;
        if (days <= 0) return at.ToString("HH:mm", inv);
        if (days == 1) return "yesterday";
        if (days < 7) return at.ToString("ddd", inv);
        return at.Year == nowLocal.Year ? at.ToString("d MMM", inv) : at.ToString("d MMM yyyy", inv);
    }

    /// <summary>A full local date and time for the details: "2026-12-06 14:32".</summary>
    public static string Stamp(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What erikterm recorded the session spending: dollars, else Copilot's premium requests; null when nothing was recorded.</summary>
    public static string? Cost((double CostUsd, double PremiumRequests)? recorded)
    {
        if (recorded is not { } r) return null;
        if (r.CostUsd > 0) return AgentUsage.Cost(r.CostUsd);
        return r.PremiumRequests > 0 ? AgentUsage.Requests(r.PremiumRequests) : null;
    }
}
