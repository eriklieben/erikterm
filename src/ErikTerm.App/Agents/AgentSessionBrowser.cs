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
            string name = SessionPaths.Name(root, Windows);
            return name.Length > 0 ? name : root;
        }
    }

    /// <summary>A repository key's working folder: the folder that holds its .git.</summary>
    private string RepoFolder(string repo) =>
        string.Equals(SessionPaths.Name(repo, Windows), ".git", SessionPaths.Comparison(Windows)) ? repo[..^".git".Length] : repo;

    /// <summary>Paths are Windows paths: both separators, a drive letter, and no case. Tests set it.</summary>
    public bool Windows { get; init; } = OperatingSystem.IsWindows();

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
        _shown.AddRange(_all.Where(s => InScope(s) && Matches(s, words)));
        int index = keep is null ? -1 : _shown.FindIndex(s => s.File == keep);
        Selected = index >= 0 ? index : 0;
        if (_shown.Count == 0) Details = false;
    }

    /// <summary>In the scope: the same repository, else under the focused directory; everything with <see cref="ShowAll"/>.</summary>
    public bool InScope(PastSession s)
    {
        if (ShowAll) return true;
        if (ScopeRepo is not null) return string.Equals(s.RepoKey, ScopeRepo, SessionPaths.Comparison(Windows));
        return ScopeDirectory is not null && SessionPaths.IsUnder(s.Directory, ScopeDirectory, Windows);
    }

    /// <summary>Every word appears in the title, the teammate's name or the directory (ignoring case); the conversation is never searched.</summary>
    public static bool Matches(PastSession s, string[] words) =>
        words.All(w => Has(s.Title, w) || Has(s.Teammate, w) || Has(s.Directory, w));

    private static bool Has(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>How the session browser writes a session's fields.</summary>
internal static class AgentSessionText
{
    /// <summary>The title the agent stored, else a teammate's name, else the directory's name.</summary>
    public static string Title(PastSession s)
    {
        if ((s.Title ?? s.Teammate) is { } title) return title;
        string name = SessionPaths.Name(s.Directory, OperatingSystem.IsWindows());
        return name.Length > 0 ? name : s.Directory;
    }

    /// <summary>"teammate r37-viaduct", just "teammate" when its name is the title already; null for a session that isn't one.</summary>
    public static string? Teammate(PastSession s)
    {
        if (s.Teammate is not { } name) return null;
        return Title(s) == name ? "teammate" : "teammate " + name;
    }

    /// <summary>"Claude", "Copilot", or the id for an agent erikterm doesn't know.</summary>
    public static string Agent(string agentId) => AgentCatalog.ById(agentId)?.Name ?? agentId;

    /// <summary>The agent, with the profile folder it ran under when that isn't the default one: "Claude Code (claude-work)".</summary>
    public static string Agent(PastSession s) =>
        s.Home is { } home && Path.GetFileName(home.TrimEnd('/', '\\')).TrimStart('.') is { Length: > 0 } profile ? $"{Agent(s.Agent)} ({profile})" : Agent(s.Agent);

    /// <summary>
    /// The directory with the home folder as ~ and, past three parts, only the last two ("…/erikterm/src"), so rows from
    /// deep worktree folders stay readable.
    /// </summary>
    /// <param name="windows">Windows paths: both separators, no case (default: this machine's).</param>
    public static string Folder(string directory, string home, bool? windows = null)
    {
        bool win = windows ?? OperatingSystem.IsWindows();
        string d = directory, prefix = "";
        string h = SessionPaths.Trim(home, win);
        if (h.Length > 1 && SessionPaths.IsUnder(d, h, win))
        {
            d = d[h.Length..];
            prefix = "~";
        }
        string[] parts = SessionPaths.Parts(d, win);
        if (parts.Length <= 3) return prefix.Length > 0 ? prefix + d : directory;
        char sep = SessionPaths.SeparatorIn(directory, win);
        return "…" + sep + parts[^2] + sep + parts[^1];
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

    /// <summary>
    /// What erikterm recorded the session spending, with "~" when <paramref name="estimated"/> (GitHub Copilot CLI's,
    /// worked out from its AI credits); null when nothing was recorded.
    /// </summary>
    public static string? Cost(double? recordedUsd, bool estimated = false) =>
        recordedUsd is > 0 ? AgentUsage.Amount(recordedUsd, estimated) : null;
}

/// <summary>
/// Comparing and taking apart the paths agents record, which come from the machine's own platform: on Windows both
/// separators count, a drive root ("C:\") stays whole and case doesn't matter. The platform is a parameter so both
/// kinds can be tested anywhere.
/// </summary>
internal static class SessionPaths
{
    public static StringComparison Comparison(bool windows) => windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsSeparator(char c, bool windows) => c == '/' || (windows && c == '\\');

    /// <summary>The path without trailing separators, except a root's own ("/", "C:\").</summary>
    public static string Trim(string path, bool windows)
    {
        int end = path.Length;
        while (end > 1 && IsSeparator(path[end - 1], windows) && !(windows && end == 3 && path[1] == ':')) end--;
        return path[..end];
    }

    /// <summary><paramref name="path"/> is <paramref name="root"/> or inside it.</summary>
    public static bool IsUnder(string path, string root, bool windows)
    {
        string r = Slashes(Trim(root, windows), windows), p = Slashes(Trim(path, windows), windows);
        var cmp = Comparison(windows);
        if (string.Equals(p, r, cmp)) return true;
        if (!p.StartsWith(r, cmp) || p.Length <= r.Length) return false;
        return IsSeparator(r[^1], windows) || IsSeparator(p[r.Length], windows);
    }

    /// <summary>Windows: every separator as '/', so "C:\\x" and "C:/x" compare equal (the length doesn't change).</summary>
    private static string Slashes(string path, bool windows) => windows ? path.Replace('\\', '/') : path;

    /// <summary>The path's parts between separators ("C:" counts as one).</summary>
    public static string[] Parts(string path, bool windows) =>
        path.Split(windows ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The last part, or "" for a root.</summary>
    public static string Name(string path, bool windows)
    {
        string[] parts = Parts(Trim(path, windows), windows);
        if (parts.Length == 0 || (windows && parts.Length == 1 && parts[0].EndsWith(':'))) return "";
        return parts[^1];
    }

    /// <summary>The separator the path uses (the first one in it), else the platform's.</summary>
    public static char SeparatorIn(string path, bool windows)
    {
        int at = path.AsSpan().IndexOfAny(windows ? "/\\" : "/");
        if (at >= 0) return path[at];
        return windows ? '\\' : '/';
    }
}
