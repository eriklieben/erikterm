using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>What <see cref="WindowInbox"/> needs from its window: TermWindow implements it, tests use a fake.</summary>
internal interface IInboxWindow : IWindowChrome
{
    /// <summary>The key bindings: the inbox's own key closes it again.</summary>
    Dictionary<KeyChord, ActionSpec> InboxKeys { get; }
    string[] ShortcutFor(ActionSpec action);
    /// <summary>The inbox is opening: the menus and pop-ups it replaces close.</summary>
    void CloseOverlaysForInbox(long now);
    /// <summary>Runs <paramref name="work"/> off the main thread, then <paramref name="then"/> on it (null when it threw).</summary>
    void RunInBackground<T>(Func<T?> work, Action<T?> then, bool wake = false) where T : class;
    /// <summary>A github.com or dev.azure.com page in the browser.</summary>
    void OpenLink(string url);
    /// <summary>New Agent Worktree for the repository at <paramref name="cwd"/>, with <paramref name="prompt"/> typed in.</summary>
    void OpenAgentWorktree(string cwd, string prompt);
    /// <summary>The review of the worktree at <paramref name="root"/> (its tab when one is open).</summary>
    void OpenReviewAt(string root);
    /// <summary>The focused pane's repository: its pull requests go under "This repository".</summary>
    InboxHere? InboxHere { get; }
    /// <summary>inbox_bot_branches: pull requests from these branches go under "Bot updates".</summary>
    IReadOnlyList<string> InboxBotBranches { get; }
}

/// <summary>
/// Issues &amp; PRs for one window (<see cref="InboxOverlay"/>): what to look at next across the GitHub repositories and
/// Azure DevOps projects of the open panes, <c>inbox_repos</c> and <c>[[inbox_azure_devops]]</c>. Each provider
/// (<see cref="InboxProviders"/>, shared by every window and the CLI) is fetched in the background on its own, side by
/// side, and cached for a minute, so opening it again shows the list at once; one provider's failure is a quiet line
/// that leaves the other's items.
/// <para>
/// Enter on a pull request opens erikterm's review when a local worktree has its branch checked out (looked up with
/// <c>git worktree list</c> in a checkout a pane is in), else its page; Enter on an issue or work item, or <c>n</c> on
/// anything, opens New Agent Worktree in that checkout: with <c>#N</c> for GitHub, where the form looks the number up,
/// and with <c>AB#N</c> and the title for an Azure DevOps work item.
/// </para>
/// TermWindow forwards its hook points here: the action, keys, text, mouse, drawing and the palette.
/// </summary>
internal sealed class WindowInbox
{
    /// <summary>The action, and its first name, which existing bindings may still use.</summary>
    public const string Action = "Inbox", GitHubAction = "GitHubInbox";

    private readonly IInboxWindow _window;
    private readonly InboxProviders _inbox;
    private readonly Func<InboxScope> _scopeSource;
    private readonly Func<string, string, string?> _findWorktree;
    private readonly InboxOverlay _overlay = new();
    private readonly Dictionary<string, int> _generation = new(StringComparer.Ordinal);
    private InboxScope _scope = InboxScope.Empty;

    private sealed record WorktreePath(string? Path);

    /// <param name="findWorktree">(a checkout's root, branch) → the worktree with that branch checked out, or null; git by default.</param>
    public WindowInbox(IInboxWindow window, InboxProviders inbox, Func<InboxScope> scope, Func<string, string, string?>? findWorktree = null)
    {
        _window = window;
        _inbox = inbox;
        _scopeSource = scope;
        _findWorktree = findWorktree ?? WorktreeWithBranch;
        _overlay.Activate = Activate;
        _overlay.NewWorktree = StartWorktree;
        _overlay.Browse = Browse;
        _overlay.Refresh = () => Fetch(force: true);
    }

    private static long Now => Environment.TickCount64;

    /// <summary>Whether <paramref name="name"/> opens the inbox: <see cref="Action"/> or <see cref="GitHubAction"/>.</summary>
    public static bool IsInboxAction(string name) => name is Action or GitHubAction;

    public bool IsOpen => _overlay.IsOpen;
    public bool IsAnimating(long now) => _overlay.IsAnimating(now);
    internal InboxOverlay Overlay => _overlay;

    public void Draw(DrawList dl, Theme overlayTheme, RectF area, long now) => _overlay.Draw(dl, overlayTheme, area, now);

    public void Close(long now) => _overlay.Close(now);

    /// <summary>Hook from Execute: Inbox (or GitHubInbox). Its own key closes it again.</summary>
    public void Open(long now)
    {
        if (_overlay.IsOpen) { _overlay.Close(now); return; }
        _window.CloseOverlaysForInbox(now);
        _scope = _scopeSource();
        _overlay.Open(_window.Theme, now, new InboxGrouping(_window.InboxHere, _window.InboxBotBranches));
        foreach (var source in _inbox.All)
        {
            var cached = source.HasScope(_scope) ? source.Cached(_scope) : null;
            if (cached is not null) _overlay.Show(cached);
            if (cached is null || !source.IsFresh(cached)) Fetch(source, force: false);
        }
        _window.Redraw();
    }

    /// <summary>Asks every provider again (<c>r</c>: past the cache), with the scope as it is now.</summary>
    private void Fetch(bool force)
    {
        _scope = _scopeSource();
        foreach (var source in _inbox.All) Fetch(source, force);
    }

    /// <summary>
    /// Asks one provider in the background (its cache answers while it's fresh, unless <paramref name="force"/>); only
    /// its latest answer is shown. A provider with nothing to look in shows an empty report at once.
    /// </summary>
    private void Fetch(InboxSource source, bool force)
    {
        var scope = _scope;
        string provider = source.Provider;
        int generation = _generation[provider] = _generation.GetValueOrDefault(provider) + 1;
        if (!source.HasScope(scope))
        {
            _overlay.Show(new InboxReport { Provider = provider });
            _window.Redraw();
            return;
        }
        _overlay.StartLoading(provider);
        _window.RunInBackground(() => source.Load(scope, force), report =>
        {
            if (generation != _generation[provider]) return;
            _overlay.Show(report ?? new InboxReport { Provider = provider, Repos = [.. scope.Repos], Error = InboxProviders.FailedText(provider) });
            _window.Redraw();
        }, wake: true);
        _window.Redraw();
    }

    // ---- What a row does ----------------------------------------------------------------------------------------

    /// <summary>
    /// Enter: a pull request in the review when its branch is checked out here, else in the browser; an issue or work
    /// item in New Agent Worktree.
    /// </summary>
    private void Activate(InboxItem item)
    {
        if (!item.IsPullRequest) { StartWorktree(item); return; }
        if (item.CrossRepository || item.HeadBranch is not { Length: > 0 } branch || _scope.CheckoutOf(item) is not { } root)
        {
            Browse(item);
            _overlay.Close(Now);
            return;
        }
        _overlay.Close(Now);
        _window.RunInBackground(() => new WorktreePath(_findWorktree(root, branch)), found =>
        {
            if (found?.Path is { } path) _window.OpenReviewAt(path);
            else Browse(item);
        }, wake: true);
    }

    /// <summary><c>n</c> (and Enter on an issue or work item): New Agent Worktree with the item's reference, in a checkout of its repository or project.</summary>
    private void StartWorktree(InboxItem item)
    {
        if (_scope.CheckoutOf(item) is not { } root)
        {
            _window.Toast(ToastKind.Error, $"No checkout of {CheckoutName(item)} is open", "Open a pane in one to start a worktree there, or press o for the browser");
            return;
        }
        _overlay.Close(Now);
        _window.OpenAgentWorktree(root, WorktreePrompt(item));
    }

    /// <summary>What a checkout is missing for: the repository, or an Azure DevOps work item's project.</summary>
    private static string CheckoutName(InboxItem item)
    {
        if (!item.IsAzureDevOps) return item.Repo;
        return item.IsPullRequest ? $"{item.Project}/{item.Repo}" : item.Project ?? "";
    }

    /// <summary>
    /// What New Agent Worktree starts with: <c>#N</c> for GitHub (the form looks it up); for Azure DevOps, which the form
    /// can't look up, <c>AB#N</c> and the work item's type and title, or the pull request's number, branch and title.
    /// </summary>
    internal static string WorktreePrompt(InboxItem item)
    {
        if (!item.IsAzureDevOps) return $"#{item.Number}";
        if (!item.IsPullRequest) return $"AB#{item.Number} {(item.WorkItemType is { Length: > 0 } type ? type + ": " : "")}{item.Title}";
        string branch = item.HeadBranch is { Length: > 0 } b ? $" (branch {b})" : "";
        return $"Work on pull request !{item.Number}{branch}: {item.Title}";
    }

    /// <summary><c>o</c>: the item's page (only github.com and dev.azure.com links reach the browser).</summary>
    private void Browse(InboxItem item)
    {
        if (IsPageUrl(item)) _window.OpenLink(item.Url);
        else _window.Toast(ToastKind.Error, $"No link for {InboxText.Reference(item, compact: true)}",
            item.IsAzureDevOps ? "az didn't give enough to build a dev.azure.com address" : "gh didn't give a github.com address");
    }

    /// <summary>An item's page the browser may open: github.com for GitHub, an https dev.azure.com page for Azure DevOps.</summary>
    internal static bool IsPageUrl(InboxItem item) => item.IsAzureDevOps
        ? item.Url.StartsWith("https://dev.azure.com/", StringComparison.Ordinal) && Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Host == "dev.azure.com"
        : GitHubParser.IsGitHubUrl(item.Url);

    /// <summary>The worktree of <paramref name="root"/>'s repository that has <paramref name="branch"/> checked out, from git.</summary>
    internal static string? WorktreeWithBranch(string root, string branch)
    {
        var result = GitTool.Run(root, "worktree", "list", "--porcelain");
        if (!result.Ok) return null;
        return WorktreeList.Parse(result.Text).Find(e => e.Branch == branch && !e.Bare && e.Prunable is null && Directory.Exists(e.Path))?.Path;
    }

    // ---- Input --------------------------------------------------------------------------------------------------

    /// <summary>Hook from OnKeyDown. True: the inbox is open and took the key (printable keys arrive as text for the filter).</summary>
    public bool KeyDown(uint key, ushort mod, long now)
    {
        if (!_overlay.IsOpen) return false;
        if (KeyNames.Chord(key, mod) is { } chord && _window.InboxKeys.TryGetValue(chord, out var action) && IsInboxAction(action.Name))
        {
            _overlay.Close(now);
            _window.SuppressText = true;
        }
        else _window.SuppressText = _overlay.HandleKey(key, mod, now);
        _window.Redraw();
        return true;
    }

    /// <summary>Hook from OnTextInput.</summary>
    public bool TextInput(string text)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleText(text);
        _window.Redraw();
        return true;
    }

    public bool MouseDown(float x, float y, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleMouseDown(x, y, now);
        _window.Redraw();
        return true;
    }

    public bool MouseMove(float x, float y, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleMouseMove(x, y, now);
        _window.Redraw();
        return true;
    }

    public bool Wheel(int lines, long now)
    {
        if (!_overlay.IsOpen) return false;
        _overlay.HandleWheel(lines, now);
        _window.Redraw();
        return true;
    }

    /// <summary>
    /// Debug script step <c>inboxfake</c>: opens the list with made-up items in every section (a passing, a failing and a
    /// running check, a draft; Azure DevOps pull requests and work items, a team's among them), through the normal path,
    /// for screenshots and the off-screen tests without gh or az.
    /// </summary>
    public bool RunScriptStep(string kind, long now)
    {
        if (kind != "inboxfake") return false;
        if (!_overlay.IsOpen) Open(now);
        foreach (string provider in InboxProvider.All) _generation[provider] = _generation.GetValueOrDefault(provider) + 1; // a fetch still running doesn't replace it
        _overlay.Show(SampleReport());
        _overlay.Show(SampleAzureDevOpsReport());
        _window.Redraw();
        return true;
    }

    private static string HoursAgo(int hours) => DateTimeOffset.UtcNow.AddHours(-hours).ToString("o", System.Globalization.CultureInfo.InvariantCulture);

    internal static InboxReport SampleReport()
    {
        static InboxItem Item(string section, int number, string title, string? checks = null, bool draft = false) => new()
        {
            Section = section, Repo = "acme/app", Number = number, Title = title, Url = $"https://github.com/acme/app/pull/{number}",
            Author = "alice", UpdatedAt = HoursAgo(number), Checks = checks, IsDraft = draft, HeadBranch = $"feature-{number}",
        };
        return new InboxReport
        {
            Repos = ["acme/app"],
            Items =
            [
                Item(InboxSection.ReviewRequested, 1, "Parse the config file once", "pass"),
                Item(InboxSection.ReviewRequested, 2, "Faster startup", draft: true),
                Item(InboxSection.MyPullRequest, 3, "Fix the parser on empty input", "fail"),
                Item(InboxSection.MyPullRequest, 4, "Add a test for the cache", "pending"),
                Item(InboxSection.AssignedIssue, 5, "Crash when the config file is empty"),
                Bot(10, "acme/app", "Update dependency vite to v6.0.1"),
                Bot(11, "acme/lib", "Update dependency vite to v6.0.2"),
            ],
        };
    }

    /// <summary>A dependency update from a bot's branch, for the "Bot updates" group (folded with its twin).</summary>
    private static InboxItem Bot(int number, string repo, string title) => new()
    {
        Section = InboxSection.ReviewRequested, Repo = repo, Number = number, Title = title, Url = $"https://github.com/{repo}/pull/{number}",
        Author = "renovate[bot]", UpdatedAt = HoursAgo(number), Checks = "pass", HeadBranch = "renovate/vite-6.x",
    };

    internal static InboxReport SampleAzureDevOpsReport()
    {
        const string Org = "contoso", Project = "web";
        static InboxItem Pr(string section, int number, string title, int hours) => new()
        {
            Provider = InboxProvider.AzureDevOps, Section = section, Organization = Org, Project = Project, Repo = "shop", Number = number, Title = title,
            Url = $"https://dev.azure.com/{Org}/{Project}/_git/shop/pullrequest/{number}", Author = "Dana", UpdatedAt = HoursAgo(hours), HeadBranch = $"feature/{number}",
        };
        static InboxItem WorkItem(int id, string type, string title, int hours) => new()
        {
            Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Organization = Org, Project = Project, Number = id, Title = title,
            Url = $"https://dev.azure.com/{Org}/{Project}/_workitems/edit/{id}", UpdatedAt = HoursAgo(hours), WorkItemType = type, State = "Active",
        };
        var teamPr = Pr(InboxSection.ReviewRequested, 129, "Cache the price list", 7);
        teamPr.Team = true;
        var mine = Pr(InboxSection.MyPullRequest, 128, "Checkout keeps the basket", 6);
        mine.Checks = "pass";
        mine.ReviewDecision = AzureDevOpsInbox.WaitingForAuthor;
        var teamItem = WorkItem(4212, "Task", "Move the payment settings", 9);
        teamItem.Team = true;
        teamItem.AssignedTo = "Dana";
        return new InboxReport
        {
            Provider = InboxProvider.AzureDevOps,
            Projects = [$"{Org}/{Project}"],
            Items = [teamPr, mine, WorkItem(4211, "Bug", "Totals round the wrong way", 8), teamItem],
        };
    }

    /// <summary>Palette hook: Issues &amp; PRs….</summary>
    public void AddCommands(List<Command> list)
    {
        if (!ActionSpec.TryParse(Action, out var spec, out _)) return;
        string[] shortcut = _window.ShortcutFor(spec);
        if (shortcut.Length == 0 && ActionSpec.TryParse(GitHubAction, out var old, out _)) shortcut = _window.ShortcutFor(old); // bound by its first name
        list.Add(new Command
        {
            Id = Action, Category = "", Title = "Issues & PRs…", Icon = RepoBadge.PullRequestIcon, Action = spec, Shortcut = shortcut,
            Detail = "review requests, your pull requests, assigned issues and work items (GitHub, Azure DevOps)",
        });
    }
}
