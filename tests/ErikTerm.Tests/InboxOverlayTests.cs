using ErikTerm.App.Integrations;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>Issues &amp; PRs' list: sections, moving, the filter, its keys, both providers, and what the window does with a row.</summary>
public class InboxOverlayTests
{
    private const ushort None = 0;

    private static InboxReport Report(string? error = null) =>
        new() { Repos = ["acme/app", "acme/lib"], Items = GitHubInbox.Parse(GitHubInboxTests.Answer)!, Error = error };

    private sealed class Harness
    {
        public readonly InboxOverlay Overlay = new();
        public readonly List<string> Calls = [];

        public Harness(InboxReport? report = null)
        {
            Overlay.Activate = i => Calls.Add($"open #{i.Number}");
            Overlay.NewWorktree = i => Calls.Add($"worktree #{i.Number}");
            Overlay.Browse = i => Calls.Add($"browse #{i.Number}");
            Overlay.Refresh = () => Calls.Add("refresh");
            Overlay.Open(new Theme(), 0);
            Overlay.Show(report ?? Report());
        }

        public bool Key(uint key, ushort mod = None) => Overlay.HandleKey(key, mod, 0);
        public int? Selected => Overlay.Selected?.Number;
    }

    // ---- Rows ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task EachGroupHasAHeadingAndTheFirstItemIsSelected()
    {
        // Arrange
        var h = new Harness();

        // Act
        var rows = h.Overlay.Lines.Select(Row).ToList();

        // Assert: #9 is a draft review request, #7 waits for my vote
        await Assert.That(rows).IsEquivalentTo(
            ["[needs_my_vote 1]", "#7", "[drafts 1]", "#9", "[my_pull_requests 2]", "#46", "#47", "[work_items 1]", "#12"], CollectionOrdering.Matching);
        await Assert.That(h.Selected).IsEqualTo(7);
        await Assert.That(h.Overlay.Message).IsNull();
    }

    private static string Row(InboxOverlay.Line l) => l.Kind switch
    {
        InboxOverlay.LineKind.Group => $"[{l.Group} {l.Count}{(l.Folded ? " folded" : "")}]",
        InboxOverlay.LineKind.Fold => $"<{l.Count}{(l.Folded ? " folded" : "")}>",
        _ => $"{(l.Nested ? "  " : "")}#{l.Item!.Number}",
    };

    [Test]
    public async Task TheHighlightIsOnTheFirstItemWhenTheListArrives()
    {
        // Arrange: the list opens empty (still loading), then the answer comes.
        var overlay = new InboxOverlay();
        overlay.Open(new Theme(), 0);
        float whileLoading = overlay.HighlightRow(0);

        // Act
        overlay.Show(Report());

        // Assert: on the first item, below its section's heading, not on the heading
        await Assert.That(whileLoading).IsEqualTo(0f);
        await Assert.That(overlay.HighlightRow(0)).IsEqualTo(1f);
        await Assert.That(overlay.Lines[1].Item?.Number).IsEqualTo(7);
    }

    [Test]
    public async Task TheHighlightFollowsItsItemWhenTheOtherHostsItemsArriveAbove()
    {
        // Arrange: Azure DevOps answers first, with a pull request of mine; GitHub's items sort in above it.
        var overlay = new InboxOverlay();
        overlay.Open(new Theme(), 0);
        var mine = new InboxItem
        {
            Provider = InboxProvider.AzureDevOps, Section = InboxSection.MyPullRequest, Organization = "contoso", Project = "web",
            Repo = "shop", Number = 128, Title = "Checkout", UpdatedAt = "2020-01-01T00:00:00Z",
        };
        overlay.Show(new InboxReport { Provider = InboxProvider.AzureDevOps, Items = [mine] });

        // Act
        overlay.Show(Report());
        int row = overlay.Lines.ToList().FindIndex(l => l.Item?.Number == 128);

        // Assert
        await Assert.That(overlay.Selected?.Number).IsEqualTo(128);
        await Assert.That(overlay.HighlightRow(0)).IsEqualTo((float)row);
        await Assert.That(row).IsGreaterThan(1);
    }

    [Test]
    public async Task ArrowsStopOnHeadingsTooAndWrap()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Key(Sdl.K_DOWN);
        int? heading = h.Selected;
        h.Key(Sdl.K_DOWN);
        int? third = h.Selected;
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_UP);
        int? wrapped = h.Selected;
        h.Key('j');
        h.Key('j');
        int? afterJ = h.Selected;
        h.Key('k');
        h.Overlay.HandleWheel(-3, 0);
        int? wheeled = h.Selected;

        // Assert
        await Assert.That(heading).IsNull();
        await Assert.That(third).IsEqualTo(9);
        await Assert.That(wrapped).IsEqualTo(12);
        await Assert.That(afterJ).IsEqualTo(7);
        await Assert.That(wheeled).IsEqualTo(9);
    }

    [Test]
    public async Task TheSelectionStaysOnItsItemWhenTheListComesAgain()
    {
        // Arrange
        var h = new Harness();
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_DOWN);

        // Act
        h.Overlay.Show(Report());

        // Assert
        await Assert.That(h.Selected).IsEqualTo(9);
    }

    [Test]
    public async Task AFailureKeepsTheItemsAlreadyShownWithAQuietLine()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Overlay.Show(new InboxReport { Repos = ["acme/app"], Error = "gh isn't signed in (gh auth login)" });

        // Assert
        await Assert.That(h.Overlay.Lines.Count).IsEqualTo(9);
        await Assert.That(h.Overlay.Message).IsEqualTo("gh isn't signed in (gh auth login)");
    }

    [Test]
    public async Task AFailureWithNothingShownIsTheOnlyLine()
    {
        // Arrange
        var h = new Harness(new InboxReport { Repos = ["acme/app"], Error = "gh isn't installed" });

        // Assert
        await Assert.That(h.Overlay.Lines).IsEmpty();
        await Assert.That(h.Overlay.Message).IsEqualTo("gh isn't installed");
        await Assert.That(h.Selected).IsNull();
    }

    [Test]
    public async Task WithoutRepositoriesTheLineSaysWhereToAddThem()
    {
        // Arrange
        var h = new Harness(new InboxReport());

        // Assert
        await Assert.That(h.Overlay.Message!).Contains("inbox_repos");
    }

    // ---- Keys ---------------------------------------------------------------------------------------------------

    [Test]
    public async Task EnterNAndOActOnTheSelectedItem()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Key(Sdl.K_RETURN);
        h.Key('n');
        h.Key('o');
        h.Key('r');

        // Assert
        await Assert.That(h.Calls).IsEquivalentTo(["open #7", "worktree #7", "browse #7", "refresh"], CollectionOrdering.Matching);
        await Assert.That(h.Overlay.IsOpen).IsTrue(); // the window closes it when it goes somewhere
    }

    [Test]
    public async Task HeldModifiersKeepLettersFromActing()
    {
        // Arrange
        var h = new Harness();

        // Act
        bool used = h.Key('n', Sdl.KMOD_CTRL);
        h.Key('o', Sdl.KMOD_LALT);

        // Assert
        await Assert.That(used).IsFalse();
        await Assert.That(h.Calls).IsEmpty();
    }

    [Test]
    public async Task OtherKeysLeaveTheirTextAlone()
    {
        // Arrange
        var h = new Harness();

        // Act
        bool used = h.Key('x');
        h.Overlay.HandleText("x");

        // Assert
        await Assert.That(used).IsFalse();
        await Assert.That(h.Overlay.Filtering).IsFalse();
        await Assert.That(h.Overlay.Filter).IsEqualTo("");
    }

    [Test]
    public async Task SlashFiltersAndEveryWordMustMatch()
    {
        // Arrange
        var h = new Harness();

        // Act
        bool used = h.Key('/');
        bool typed = h.Key('p');
        h.Overlay.HandleText("app pars");
        var rows = h.Overlay.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Number).ToList();

        // Assert
        await Assert.That(used).IsTrue();
        await Assert.That(typed).IsFalse(); // a letter goes to the filter as text
        await Assert.That(h.Overlay.Filtering).IsTrue();
        await Assert.That(rows).IsEquivalentTo([7]);
        await Assert.That(h.Selected).IsEqualTo(7);
    }

    [Test]
    public async Task ASlashTypedWithShiftStartsTheFilterToo()
    {
        // Arrange
        var h = new Harness();

        // Act
        bool used = h.Key('7', Sdl.KMOD_SHIFT);
        h.Overlay.HandleText("/");
        h.Overlay.HandleText("#12");

        // Assert
        await Assert.That(used).IsFalse();
        await Assert.That(h.Overlay.Filter).IsEqualTo("#12");
        await Assert.That(h.Selected).IsEqualTo(12);
    }

    [Test]
    public async Task TextStartingWithASlashFiltersByTheRest()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Overlay.HandleText("/carol");

        // Assert
        await Assert.That(h.Overlay.Filtering).IsTrue();
        await Assert.That(h.Overlay.Filter).IsEqualTo("carol");
        await Assert.That(h.Selected).IsEqualTo(12);
    }

    [Test]
    public async Task TheFilterFindsAuthorsAndSections()
    {
        // Arrange
        var h = new Harness();
        h.Key('/');

        // Act
        h.Overlay.HandleText("carol");
        var byAuthor = h.Overlay.Lines.Count(l => l.Item is not null);
        h.Key(Sdl.K_ESCAPE);
        h.Key('/');
        h.Overlay.HandleText("review");
        var bySection = h.Overlay.Lines.Count(l => l.Item is not null);

        // Assert
        await Assert.That(byAuthor).IsEqualTo(1);
        await Assert.That(bySection).IsEqualTo(2);
    }

    [Test]
    public async Task WhileFilteringLettersAreTextAndEnterStillOpens()
    {
        // Arrange
        var h = new Harness();
        h.Key('/');
        h.Overlay.HandleText("feat");

        // Act
        bool n = h.Key('n');
        bool ctrlN = h.Key('n', Sdl.KMOD_CTRL);
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(n).IsFalse();
        await Assert.That(ctrlN).IsTrue(); // swallowed: no text, no action
        await Assert.That(h.Calls).IsEquivalentTo(["open #47"]);
    }

    [Test]
    public async Task BackspaceShortensTheFilterAndThenLeavesIt()
    {
        // Arrange
        var h = new Harness();
        h.Key('/');
        h.Overlay.HandleText("ab");

        // Act
        h.Key(Sdl.K_BACKSPACE);
        string one = h.Overlay.Filter;
        h.Key(Sdl.K_BACKSPACE);
        h.Key(Sdl.K_BACKSPACE);

        // Assert
        await Assert.That(one).IsEqualTo("a");
        await Assert.That(h.Overlay.Filter).IsEqualTo("");
        await Assert.That(h.Overlay.Filtering).IsFalse();
    }

    [Test]
    public async Task EscapeClearsTheFilterFirstThenCloses()
    {
        // Arrange
        var h = new Harness();
        h.Key('/');
        h.Overlay.HandleText("zzz");
        int empty = h.Overlay.Lines.Count;

        // Act
        h.Key(Sdl.K_ESCAPE);
        bool openAfterFirst = h.Overlay.IsOpen;
        int restored = h.Overlay.Lines.Count;
        h.Key(Sdl.K_ESCAPE);

        // Assert
        await Assert.That(empty).IsEqualTo(0);
        await Assert.That(openAfterFirst).IsTrue();
        await Assert.That(restored).IsEqualTo(9);
        await Assert.That(h.Overlay.IsOpen).IsFalse();
    }

    [Test]
    public async Task NothingSelectedMeansNothingRuns()
    {
        // Arrange
        var h = new Harness(new InboxReport { Repos = ["acme/app"] });

        // Act
        h.Key(Sdl.K_RETURN);
        h.Key(Sdl.K_DOWN);
        h.Key('o');

        // Assert
        await Assert.That(h.Calls).IsEmpty();
    }

    [Test]
    public async Task OpeningAgainStartsClean()
    {
        // Arrange
        var h = new Harness();
        h.Key('/');
        h.Overlay.HandleText("feat");
        h.Overlay.StartLoading(InboxProvider.GitHub);

        // Act
        h.Overlay.Close(0);
        h.Overlay.Open(new Theme(), 0);

        // Assert
        await Assert.That(h.Overlay.Filter).IsEqualTo("");
        await Assert.That(h.Overlay.Filtering).IsFalse();
        await Assert.That(h.Overlay.Lines).IsEmpty();
        await Assert.That(h.Overlay.Loading).IsFalse();
        await Assert.That(h.Overlay.Message).IsNull();
    }

    [Test]
    public async Task AClickOutsideCloses()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Overlay.HandleMouseMove(5, 5, 0);
        h.Overlay.HandleMouseDown(5, 5, 0);

        // Assert
        await Assert.That(h.Overlay.IsOpen).IsFalse();
        await Assert.That(h.Calls).IsEmpty();
    }

    // ---- Groups and folds ---------------------------------------------------------------------------------------

    /// <summary>
    /// Two renovate updates of vite (one fold), one of react, a review request waiting for my vote, one I approved, and
    /// one of my own: rows 0 [needs 1] #7, 2 [bots 3] &lt;2&gt; #23, 5 [approved 1] #8, 7 [mine 1] #46.
    /// </summary>
    private static InboxReport BotReport()
    {
        static InboxItem Pr(int number, int hoursAgo, string title, string? branch = null, string section = InboxSection.ReviewRequested, string repo = "acme/app") => new()
        {
            Section = section, Repo = repo, Number = number, Title = title, HeadBranch = branch, Author = branch is null ? "alice" : "renovate[bot]",
            UpdatedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo).ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        };
        var approved = Pr(8, 6, "Approved one");
        approved.MyVote = InboxVote.Approved;
        return new InboxReport
        {
            Repos = ["acme/app", "acme/lib"],
            Items =
            [
                Pr(21, 1, "Update dependency vite to v6.0.2", "renovate/vite-6.x"),
                Pr(22, 2, "Update dependency vite to v6.0.1", "renovate/vite-6.x", repo: "acme/lib"),
                Pr(23, 3, "Update dependency react to v19", "renovate/react-19.x"),
                Pr(7, 4, "Fix the parser"),
                approved,
                Pr(46, 5, "feat: status", section: InboxSection.MyPullRequest),
            ],
        };
    }

    [Test]
    public async Task ABotsNearIdenticalUpdatesFoldIntoOneRow()
    {
        // Arrange
        var h = new Harness(BotReport());

        // Act
        var rows = h.Overlay.Lines.Select(Row).ToList();
        var fold = h.Overlay.Lines.Single(l => l.Kind == InboxOverlay.LineKind.Fold);

        // Assert
        await Assert.That(rows).IsEquivalentTo(
            ["[needs_my_vote 1]", "#7", "[bot_updates 3]", "<2 folded>", "#23", "[approved_by_me 1]", "#8", "[my_pull_requests 1]", "#46"], CollectionOrdering.Matching);
        await Assert.That(fold.Item!.Number).IsEqualTo(21); // the newest one stands for the fold
        await Assert.That(fold.Members!.Select(i => i.Number)).IsEquivalentTo([21, 22], CollectionOrdering.Matching);
        await Assert.That(h.Overlay.Summary.Text()).IsEqualTo("5 to review · 1 needs you · 3 bots");
    }

    [Test]
    public async Task LeftAndRightFoldTheGroupUnderTheCursor()
    {
        // Arrange
        var h = new Harness(BotReport());

        // Act
        h.Key(Sdl.K_LEFT); // on #7: its group folds, the cursor goes to the heading
        var folded = h.Overlay.Lines.Select(Row).Take(3).ToList();
        int? onHeading = h.Selected;
        h.Key(Sdl.K_RIGHT);
        var unfolded = h.Overlay.Lines.Select(Row).Take(2).ToList();
        h.Key(Sdl.K_SPACE);
        bool spaceFolds = h.Overlay.Lines[0].Folded;
        h.Key(Sdl.K_RETURN);
        bool enterUnfolds = !h.Overlay.Lines[0].Folded;

        // Assert
        await Assert.That(folded).IsEquivalentTo(["[needs_my_vote 1 folded]", "[bot_updates 3]", "<2 folded>"], CollectionOrdering.Matching);
        await Assert.That(onHeading).IsNull();
        await Assert.That(unfolded).IsEquivalentTo(["[needs_my_vote 1]", "#7"], CollectionOrdering.Matching);
        await Assert.That(spaceFolds).IsTrue();
        await Assert.That(enterUnfolds).IsTrue();
        await Assert.That(h.Calls).IsEmpty(); // Enter on a heading folds, it opens nothing
    }

    [Test]
    public async Task RightUnfoldsABotFoldAndLeftOnAMemberFoldsItAgain()
    {
        // Arrange
        var h = new Harness(BotReport());
        h.Key('2'); // the second group's heading
        h.Key(Sdl.K_DOWN); // its fold

        // Act
        h.Key(Sdl.K_RIGHT);
        var open = h.Overlay.Lines.Skip(2).Take(5).Select(Row).ToList();
        h.Key(Sdl.K_DOWN);
        int? member = h.Selected;
        h.Key(Sdl.K_RIGHT); // a member is a pull request: its details open
        bool details = h.Overlay.DetailsOpen;
        h.Key(Sdl.K_LEFT); // back to the list
        h.Key(Sdl.K_LEFT);
        var closed = h.Overlay.Lines.Skip(2).Take(3).Select(Row).ToList();
        var cursor = h.Overlay.Lines[(int)h.Overlay.HighlightRow(100_000)];

        // Assert
        await Assert.That(open).IsEquivalentTo(["[bot_updates 3]", "<2>", "  #21", "  #22", "#23"], CollectionOrdering.Matching);
        await Assert.That(member).IsEqualTo(21);
        await Assert.That(details).IsTrue();
        await Assert.That(closed).IsEquivalentTo(["[bot_updates 3]", "<2 folded>", "#23"], CollectionOrdering.Matching);
        await Assert.That(cursor.Kind).IsEqualTo(InboxOverlay.LineKind.Fold);
    }

    [Test]
    public async Task DigitsJumpToAGroupsHeading()
    {
        // Arrange
        var h = new Harness(BotReport());

        // Act
        bool four = h.Key('4');
        var fourth = h.Overlay.Lines[(int)h.Overlay.HighlightRow(100_000)];
        bool nine = h.Key('9'); // there are only four groups: the cursor stays
        var still = h.Overlay.Lines[(int)h.Overlay.HighlightRow(100_000)];
        bool shifted = h.Key('1', Sdl.KMOD_SHIFT); // text on some layouts

        // Assert
        await Assert.That(four && nine).IsTrue();
        await Assert.That(fourth.Group).IsEqualTo(InboxGroup.MyPullRequests);
        await Assert.That(fourth.Kind).IsEqualTo(InboxOverlay.LineKind.Group);
        await Assert.That(still).IsEqualTo(fourth);
        await Assert.That(shifted).IsFalse();
    }

    [Test]
    [Arguments("bot", new[] { 21, 22, 23 })]
    [Arguments("needs", new[] { 7 })]
    [Arguments("approved", new[] { 8 })]
    [Arguments("renovate/react", new[] { 23 })]
    [Arguments("vite acme/lib", new[] { 22 })]
    public async Task TheFilterFindsStatesAndBranchesWithEveryFoldOpen(string filter, int[] expected)
    {
        // Arrange
        var h = new Harness(BotReport());
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_LEFT); // the bots' group folded

        // Act
        h.Overlay.HandleText("/" + filter);
        var items = h.Overlay.Lines.Where(l => l.Kind == InboxOverlay.LineKind.Item).Select(l => l.Item!.Number).ToList();

        // Assert
        await Assert.That(items).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task AFoldedGroupStaysFoldedWhenTheListComesAgain()
    {
        // Arrange
        var h = new Harness(BotReport());
        h.Key('3');
        h.Key(Sdl.K_LEFT);

        // Act
        h.Overlay.Show(BotReport());
        h.Overlay.Close(0);
        h.Overlay.Open(new Theme(), 0);
        h.Overlay.Show(BotReport());

        // Assert
        await Assert.That(h.Overlay.Lines.Single(l => l.Group == InboxGroup.ApprovedByMe).Folded).IsTrue();
    }

    // ---- The window's side --------------------------------------------------------------------------------------

    private sealed class FakeWindow : IInboxWindow
    {
        private readonly Queue<Action> _background = new();
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }
        public int Redraws;
        public readonly List<string> Toasts = [];
        public readonly List<string> Links = [];
        public readonly List<(string Cwd, string Prompt)> Forms = [];
        public readonly List<string> Reviews = [];
        public int Closed;
        public Dictionary<KeyChord, ActionSpec> InboxKeys { get; } = [];
        public InboxHere? InboxHere { get; set; }
        public IReadOnlyList<string> InboxBotBranches { get; set; } = ["renovate/**", "dependabot/**"];

        public void Redraw() => Redraws++;
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(title);
        public string[] ShortcutFor(ActionSpec action) => ["Ctrl", "Shift", "I"];
        public void CloseOverlaysForInbox(long now) => Closed++;
        /// <summary>Like BackgroundJobs: work that throws hands back null.</summary>
        public void RunInBackground<T>(Func<T?> work, Action<T?> then, bool wake = false) where T : class => _background.Enqueue(() =>
        {
            T? result = null;
            try { result = work(); }
            catch (InvalidOperationException) { /* null, as BackgroundJobs gives */ }
            then(result);
        });
        public void OpenLink(string url) => Links.Add(url);
        public void OpenAgentWorktree(string cwd, string prompt) => Forms.Add((cwd, prompt));
        public void OpenReviewAt(string root) => Reviews.Add(root);
        public InfoBar InfoBar { get; } = new();
        public PullRequestPlaces Places { get; set; } = ErikTerm.App.Integrations.PullRequestPlaces.None;
        public PullRequestPlaces PullRequestPlaces() => Places;
        public readonly List<(string Root, string[] Args, string Key, string Title)> PrReviews = [];
        public void OpenPullRequestReview(string root, string[] args, string key, string title) => PrReviews.Add((root, args, key, title));

        public int Pending => _background.Count;

        public void Drain()
        {
            while (_background.TryDequeue(out var job)) job();
        }
    }

    private sealed class WindowHarness
    {
        public readonly FakeWindow Window = new();
        public readonly List<string[]> GhCalls = [];
        public readonly GitHubInbox Inbox;
        public readonly FakeAz Az = new();
        public readonly AzureDevOpsInbox Azure;
        public InboxScope Scope = InboxScope.Build([("acme/app", "/src/app")], ["acme/lib"]);
        public string? Worktree = "/src/app.worktrees/fix-parser";
        public readonly List<(string Root, string Branch)> Lookups = [];
        public readonly WindowInbox Sut;
        public long Clock = 1000;
        public ToolResult Answer = new(0, GitHubInboxTests.Answer, "", false, null);
        /// <summary>The details' <c>gh pr view</c> and <c>gh api graphql</c> answers.</summary>
        public ToolResult PrView = AzInboxJson.Ok(PrDetailsJson.GhView), Conversation = AzInboxJson.Ok(PrDetailsJson.GhConversation);
        public int DetailCalls
        {
            get { lock (GhCalls) return GhCalls.Count(c => c is [_, "pr", "view", ..]); }
        }
        public bool Throw;
        /// <summary>git in the checkouts: no folder is a repository unless <see cref="FakeGit.Remotes"/> says so.</summary>
        public readonly FakeGit Git = new();
        public readonly List<string[]> Tools = [];
        public ToolResult ToolAnswer = new(0, "", "", false, null);

        public WindowHarness()
        {
            Inbox = new GitHubInbox(argv =>
            {
                lock (GhCalls) GhCalls.Add(argv); // the details' two calls run side by side
                if (Throw) throw new InvalidOperationException("broken");
                if (argv is [_, "pr", "view", ..]) return PrView;
                return argv.Any(a => a.Contains("reviewThreads", StringComparison.Ordinal)) ? Conversation : Answer;
            }, () => Clock, () => true);
            Azure = new AzureDevOpsInbox(Az.Run, () => Clock, () => true);
            var checkouts = new PullRequestCheckouts(Git.Run, _ => [], (argv, _) => { Tools.Add(argv); return ToolAnswer; });
            Sut = new WindowInbox(Window, new InboxProviders(Inbox, Azure), () => Scope, (root, branch) => { Lookups.Add((root, branch)); return Worktree; },
                checkouts, argv => { Tools.Add(argv); return ToolAnswer; });
        }

        public void OpenAndLoad()
        {
            Sut.Open(0);
            Window.Drain();
        }

        /// <summary>Both providers: acme/app (a pane in /src/app), and contoso/web with its team (a pane in its shop repository, /src/shop).</summary>
        public void WithAzureDevOps() => Scope = InboxScope.Build([("acme/app", "/src/app")], ["acme/lib"])
            .WithAzureDevOps([("contoso", "web", "shop", "/src/shop")], [new InboxAzureDevOpsSettings("contoso", "web", "web Team")]);

        /// <summary>Selects the item numbered <paramref name="number"/>.</summary>
        public void Select(int number)
        {
            for (int i = 0; i < 30 && Sut.Overlay.Selected?.Number != number; i++) Sut.KeyDown(Sdl.K_DOWN, None, 0);
        }
    }

    [Test]
    public async Task OpeningFetchesInTheBackgroundWithASpinner()
    {
        // Arrange
        var h = new WindowHarness();

        // Act
        h.Sut.Open(0);
        bool loading = h.Sut.Overlay.Loading;
        h.Window.Drain();

        // Assert
        await Assert.That(loading).IsTrue();
        await Assert.That(h.Sut.Overlay.Loading).IsFalse();
        await Assert.That(h.Sut.IsOpen).IsTrue();
        await Assert.That(h.Window.Closed).IsEqualTo(1);
        await Assert.That(h.GhCalls.Count).IsEqualTo(1);
        await Assert.That(h.Sut.Overlay.Lines.Count).IsEqualTo(9);
    }

    [Test]
    public async Task OpeningAgainWithinAMinuteShowsTheCacheAtOnce()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Sut.Open(0); // its own action closes it

        // Act
        h.Sut.Open(0);
        int pending = h.Window.Pending;

        // Assert
        await Assert.That(pending).IsEqualTo(0);
        await Assert.That(h.Sut.Overlay.Loading).IsFalse();
        await Assert.That(h.Sut.Overlay.Lines.Count).IsEqualTo(9);
    }

    [Test]
    public async Task AnOldCacheShowsWhileItRefreshes()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Sut.Close(0);
        h.Clock += GitHubInbox.FreshMs;

        // Act
        h.Sut.Open(0);
        int shown = h.Sut.Overlay.Lines.Count;
        bool loading = h.Sut.Overlay.Loading;
        h.Window.Drain();

        // Assert
        await Assert.That(shown).IsEqualTo(9);
        await Assert.That(loading).IsTrue();
        await Assert.That(h.GhCalls.Count).IsEqualTo(2);
    }

    [Test]
    public async Task RRefreshesPastTheCacheAndOnlyTheLatestAnswerCounts()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();

        // Act
        h.Sut.KeyDown('r', None, 0);
        h.Answer = new ToolResult(0, """{"data":{}}""", "", false, null);
        h.Sut.KeyDown('r', None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.GhCalls.Count).IsEqualTo(3);
        await Assert.That(h.Sut.Overlay.Lines).IsEmpty();
    }

    [Test]
    public async Task WithoutRepositoriesNothingIsFetched()
    {
        // Arrange
        var h = new WindowHarness { Scope = InboxScope.Empty };

        // Act
        h.Sut.Open(0);

        // Assert
        await Assert.That(h.Window.Pending).IsEqualTo(0);
        await Assert.That(h.Sut.Overlay.Message!).Contains("inbox_repos");
    }

    [Test]
    public async Task AFetchThatThrowsShowsAQuietLine()
    {
        // Arrange
        var h = new WindowHarness();
        h.Throw = true;

        // Act
        h.OpenAndLoad();

        // Assert
        await Assert.That(h.Sut.Overlay.Loading).IsFalse();
        await Assert.That(h.Sut.Overlay.Message).IsEqualTo("gh failed");
    }

    [Test]
    public async Task EnterOnAnIssueOpensNewAgentWorktreeInItsCheckout()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(12);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);

        // Assert
        await Assert.That(h.Window.Forms).IsEquivalentTo([("/src/app", "#12")]);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task NOnAPullRequestOpensTheFormWithItsNumber()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(46);

        // Act
        h.Sut.KeyDown('n', None, 0);

        // Assert
        await Assert.That(h.Window.Forms).IsEquivalentTo([("/src/app", "#46")]);
    }

    [Test]
    public async Task WithoutACheckoutTheFormCantOpen()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(9); // acme/lib: only in inbox_repos

        // Act
        h.Sut.KeyDown('n', None, 0);

        // Assert
        await Assert.That(h.Window.Forms).IsEmpty();
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["No checkout of acme/lib is open"]);
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task EnterOnAPullRequestWithItsBranchCheckedOutOpensTheReview()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(7);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.Lookups).IsEquivalentTo([("/src/app", "fix/parser")]);
        await Assert.That(h.Window.Reviews).IsEquivalentTo(["/src/app.worktrees/fix-parser"]);
        await Assert.That(h.Window.Links).IsEmpty();
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task EnterOnAPullRequestWithoutAWorktreeOpensItsPage()
    {
        // Arrange
        var h = new WindowHarness { Worktree = null };
        h.OpenAndLoad();
        h.Select(46);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.Window.Reviews).IsEmpty();
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://github.com/acme/app/pull/46"]);
    }

    [Test]
    public async Task AForksPullRequestWithoutACheckoutOpensItsPage()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(9);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.Lookups).IsEmpty(); // a fork's branch is never checked out here
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://github.com/acme/lib/pull/9"]);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task EnterOnAPullRequestWithoutAWorktreeFetchesItIntoACheckoutAndReviewsIt()
    {
        // Arrange
        var h = new WindowHarness { Worktree = null };
        h.Git.Remotes["/home/me/code/app"] = "remote.origin.url git@github.com:acme/app.git\n";
        h.Git.PrRefs = "refs/erikterm/pr/3\nrefs/erikterm/pr/46\n";
        h.Window.Places = new PullRequestPlaces(null, ["/src/other"], ["/home/me/code/app"], null);
        h.OpenAndLoad();
        h.Select(46);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        var review = h.Window.PrReviews.Single();
        await Assert.That(review.Root).IsEqualTo("/home/me/code/app");
        await Assert.That(review.Args[..3]).IsEquivalentTo(["review", "--pr", "46"], CollectionOrdering.Matching);
        await Assert.That(review.Args[^2..]).IsEquivalentTo(["--base", "origin/main"], CollectionOrdering.Matching);
        await Assert.That(review.Key).IsEqualTo("/home/me/code/app#acme/app#46");
        await Assert.That(h.Git.Of("fetch").Single()).Contains("+refs/pull/46/head:refs/erikterm/pr/46");
        await Assert.That(h.Git.Of("update-ref").Select(a => a[2])).IsEquivalentTo(["refs/erikterm/pr/3"]); // 46 is listed
        await Assert.That(h.Window.Toasts).Contains("Fetching acme/app #46");
        await Assert.That(h.Window.Links).IsEmpty();
    }

    [Test]
    public async Task WithoutACheckoutReposRootOffersACloneFirst()
    {
        // Arrange
        var reposRoot = Directory.CreateTempSubdirectory("etclone");
        string target = Path.Join(reposRoot.FullName, "app");
        var h = new WindowHarness { Worktree = null };
        h.Window.Places = new PullRequestPlaces(null, [], [], reposRoot.FullName);
        h.OpenAndLoad();
        h.Select(46);

        try
        {
            // Act
            h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
            h.Window.Drain();
            var offer = h.Window.InfoBar.Current;
            offer!.Buttons[0].Run(); // Clone and Review
            h.Git.Remotes[target] = "remote.origin.url https://github.com/acme/app\n";
            h.Window.Drain();

            // Assert
            await Assert.That(offer.Text).Contains($"Clone it into {target}?");
            await Assert.That(offer.Detail).Contains(PullRequestVotes.CommandText(["gh", "repo", "clone", "acme/app", target]));
            await Assert.That(h.Tools.Single()).IsEquivalentTo(["gh", "repo", "clone", "acme/app", target], CollectionOrdering.Matching);
            await Assert.That(h.Window.PrReviews.Single().Root).IsEqualTo(target);
            await Assert.That(h.Window.Links).IsEmpty();
        }
        finally { reposRoot.Delete(recursive: true); }
    }

    [Test]
    public async Task AVoteFromTheReviewIsAskedWithItsCommandThenCastAndShownInTheList()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        var request = new ErikTerm.App.Ipc.IpcRequest { Command = "pr-vote", Repository = "acme/app", PullRequest = 7, Title = "Fix the parser", Vote = "approve" };

        // Act
        var response = h.Sut.IpcVote(request);
        var question = h.Window.InfoBar.Current;
        int ranBefore = h.Tools.Count;
        question!.Buttons[0].Run();
        h.Window.Drain();

        // Assert
        await Assert.That(response.Ok).IsTrue();
        await Assert.That(question.Text).IsEqualTo("Approve acme/app #7?");
        await Assert.That(question.Detail).Contains("erikterm runs: gh pr review 7 -R acme/app --approve");
        await Assert.That(ranBefore).IsEqualTo(0); // nothing runs before the button
        await Assert.That(h.Tools.Single()).IsEquivalentTo(["gh", "pr", "review", "7", "-R", "acme/app", "--approve"], CollectionOrdering.Matching);
        await Assert.That(h.Window.Toasts).Contains("Approved acme/app #7");
        await Assert.That(h.Sut.Overlay.Lines.Where(l => l.Item?.Number == 7).Select(l => l.Item!.MyVote)).Contains(InboxVote.Approved);
        await Assert.That(h.Window.InfoBar.IsShown).IsFalse();
    }

    [Test]
    public async Task AVoteThatFailsSaysWhyAndLeavesTheListAlone()
    {
        // Arrange
        var h = new WindowHarness { ToolAnswer = new ToolResult(1, "", "GraphQL: Can not approve your own pull request", false, null) };
        h.OpenAndLoad();

        // Act
        h.Sut.IpcVote(new ErikTerm.App.Ipc.IpcRequest { Command = "pr-vote", Repository = "acme/app", PullRequest = 46, Vote = "approve" });
        h.Window.InfoBar.Current!.Buttons[0].Run();
        h.Window.Drain();

        // Assert
        await Assert.That(h.Window.Toasts).Contains("acme/app #46: the vote didn't go through");
        await Assert.That(h.Inbox.Kept!.Items.Where(i => i.Number == 46).All(i => i.MyVote is null)).IsTrue();
    }

    [Test]
    public async Task OOpensThePageAndKeepsTheListOpen()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(12);

        // Act
        h.Sut.KeyDown('o', None, 0);

        // Assert
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://github.com/acme/app/issues/12"]);
        await Assert.That(h.Sut.IsOpen).IsTrue();
        await Assert.That(h.Window.SuppressText).IsTrue();
    }

    [Test]
    public async Task ALinkThatIsntGitHubsIsntOpened()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(47);

        // Act
        h.Sut.KeyDown('o', None, 0);

        // Assert
        await Assert.That(h.Window.Links).IsEmpty();
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["No link for acme/app#47"]);
    }

    [Test]
    public async Task ItsOwnKeyClosesIt()
    {
        // Arrange
        var h = new WindowHarness();
        KeyChord.TryParse("CTRL+SHIFT+i", out var chord, out _);
        ActionSpec.TryParse("GitHubInbox", out var action, out _);
        h.Window.InboxKeys[chord] = action;
        h.OpenAndLoad();

        // Act
        bool taken = h.Sut.KeyDown('i', Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT, 0);

        // Assert
        await Assert.That(taken).IsTrue();
        await Assert.That(h.Sut.IsOpen).IsFalse();
        await Assert.That(h.Window.SuppressText).IsTrue();
    }

    [Test]
    public async Task TextGoesToTheFilter()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();

        // Act
        h.Sut.KeyDown('/', None, 0);
        bool took = h.Sut.TextInput("carol");

        // Assert
        await Assert.That(took).IsTrue();
        await Assert.That(h.Sut.Overlay.Filter).IsEqualTo("carol");
    }

    [Test]
    public async Task WhenClosedItTakesNothing()
    {
        // Arrange
        var h = new WindowHarness();

        // Act
        bool[] taken = [h.Sut.KeyDown('n', None, 0), h.Sut.TextInput("x"), h.Sut.MouseDown(1, 1, 0), h.Sut.MouseMove(1, 1, 0), h.Sut.Wheel(1, 0)];

        // Assert
        await Assert.That(taken.Any(t => t)).IsFalse();
        await Assert.That(h.Sut.IsAnimating(0)).IsFalse();
    }

    [Test]
    public async Task WhenOpenItTakesTheMouse()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();

        // Act
        bool move = h.Sut.MouseMove(1, 1, 0);
        bool wheel = h.Sut.Wheel(-2, 0);
        int? selected = h.Sut.Overlay.Selected?.Number;
        bool down = h.Sut.MouseDown(1, 1, 0);

        // Assert
        await Assert.That(move && wheel && down).IsTrue();
        await Assert.That(selected).IsEqualTo(9);
        await Assert.That(h.Sut.IsOpen).IsFalse(); // the click was outside the list
    }

    [Test]
    public async Task TheDebugStepShowsMadeUpItemsInEverySection()
    {
        // Arrange
        var h = new WindowHarness();

        // Act
        bool other = h.Sut.RunScriptStep("ghfake", 0);
        bool taken = h.Sut.RunScriptStep("inboxfake", 0);
        h.Window.Drain(); // the fetch the opening started comes back too late to count

        // Assert
        await Assert.That(other).IsFalse();
        await Assert.That(taken).IsTrue();
        await Assert.That(h.Sut.IsOpen).IsTrue();
        await Assert.That(h.Sut.Overlay.Lines.Count(l => l.Kind == InboxOverlay.LineKind.Group)).IsEqualTo(5);
        await Assert.That(h.Sut.Overlay.Selected!.Title).IsEqualTo("Parse the config file once");
    }

    [Test]
    public async Task TheFocusedPanesRepositoryComesFirst()
    {
        // Arrange: the pane is in contoso/web's shop repository
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.Window.InboxHere = InboxHere.AzureDevOps("contoso", "web", "shop");

        // Act
        h.OpenAndLoad();
        var first = h.Sut.Overlay.Lines.TakeWhile(l => l.Kind != InboxOverlay.LineKind.Group || l.Group == InboxGroup.ThisRepository).Select(Row).ToList();

        // Assert: shop's pull requests, any section (133 the team's, 128 and 125 mine), newest first; pricing service's draft isn't here
        await Assert.That(first).IsEquivalentTo(["[this_repository 4]", "#133", "#131", "#128", "#125"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheBotBranchesComeFromTheWindow()
    {
        // Arrange: GitHub's #46 is on feat/status
        var h = new WindowHarness();
        h.Window.InboxBotBranches = ["feat/*"];

        // Act
        h.OpenAndLoad();
        var bots = h.Sut.Overlay.Lines.Single(l => l.Group == InboxGroup.BotUpdates && l.Kind == InboxOverlay.LineKind.Group);

        // Assert: #46 and #47 (feat/more), both mine, are bots now, each its own row
        await Assert.That(bots.Count).IsEqualTo(2);
        await Assert.That(h.Sut.Overlay.Summary.Bots).IsEqualTo(2);
    }

    [Test]
    public async Task ThePaletteHasIt()
    {
        // Arrange
        var h = new WindowHarness();
        var list = new List<Command>();

        // Act
        h.Sut.AddCommands(list);

        // Assert
        await Assert.That(list.Count).IsEqualTo(1);
        await Assert.That(list[0].Category).IsEqualTo("");
        await Assert.That(list[0].Title).IsEqualTo("Issues & PRs…");
        await Assert.That(list[0].SearchText).StartsWith("Issues & PRs…  review requests");
        await Assert.That(list[0].Action!.Value.Name).IsEqualTo("Inbox");
        await Assert.That(list[0].Shortcut).IsEquivalentTo(["Ctrl", "Shift", "I"]);
    }

    [Test]
    public async Task BothActionNamesOpenItAndTheOldOneIsKept()
    {
        // Arrange
        var h = new WindowHarness();
        KeyChord.TryParse("CTRL+SHIFT+i", out var chord, out _);
        ActionSpec.TryParse("GitHubInbox", out var old, out _);
        h.Window.InboxKeys[chord] = old;
        h.OpenAndLoad();

        // Act
        bool closedByOld = h.Sut.KeyDown('i', Sdl.KMOD_CTRL | Sdl.KMOD_SHIFT, 0);

        // Assert
        await Assert.That(WindowInbox.IsInboxAction("Inbox")).IsTrue();
        await Assert.That(WindowInbox.IsInboxAction("GitHubInbox")).IsTrue();
        await Assert.That(WindowInbox.IsInboxAction("ShowWorktrees")).IsFalse();
        await Assert.That(DefaultKeys.Table.Any(k => k.Chord == "CTRL+SHIFT+i" && k.Action == "Inbox")).IsTrue();
        await Assert.That(closedByOld).IsTrue();
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    // ---- Azure DevOps beside GitHub -----------------------------------------------------------------------------

    [Test]
    public async Task BothProvidersAreFetchedOnTheirOwnAndMixedInTheSections()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();

        // Act
        h.Sut.Open(0);
        int jobs = h.Window.Pending;
        h.Window.Drain();
        var headings = h.Sut.Overlay.Lines.Where(l => l.Kind == InboxOverlay.LineKind.Group).Select(l => $"{l.Group} {l.Count} {l.WorkItems}").ToList();

        // Assert
        await Assert.That(jobs).IsEqualTo(2);
        await Assert.That(headings).IsEquivalentTo(
            ["needs_my_vote 3 False", "waiting_for_author 1 False", "drafts 1 False", "my_pull_requests 4 False", "work_items 5 True"], CollectionOrdering.Matching);
        await Assert.That(h.Sut.Overlay.Lines[1].Item!.Number).IsEqualTo(133);
        await Assert.That(h.Sut.Overlay.Selected!.Number).IsEqualTo(7); // GitHub came first: the selection stays where it was
        await Assert.That(h.Sut.Overlay.ScopeText()).IsEqualTo("2 repositories  ·  1 project");
        await Assert.That(h.Sut.Overlay.Message).IsNull();
    }

    [Test]
    public async Task OneProviderFailingKeepsTheOthersItemsWithItsLine()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.Az.Overrides["connectionData"] = new ToolResult(1, "", "ERROR: 'devops' is misspelled or not recognized by the system.", false, null);
        h.Answer = new ToolResult(1, "", "HTTP 401: Bad credentials", false, null);

        // Act
        h.OpenAndLoad();

        // Assert
        await Assert.That(h.Sut.Overlay.Lines).IsEmpty();
        await Assert.That(h.Sut.Overlay.Messages).IsEquivalentTo(
            ["gh isn't signed in (gh auth login)", "az's azure-devops extension isn't installed (az extension add --name azure-devops)"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AzureDevOpsFailingLeavesGitHubsItems()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.Az.Overrides["connectionData"] = new ToolResult(-1, "", "", true, null);

        // Act
        h.OpenAndLoad();

        // Assert
        await Assert.That(h.Sut.Overlay.Lines.Count(l => l.Item is not null)).IsEqualTo(5);
        await Assert.That(h.Sut.Overlay.Message).IsEqualTo("Azure DevOps didn't answer in time");
    }

    [Test]
    public async Task EnterOnAWorkItemStartsAWorktreeWithItsIdAndTitle()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(4211);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);

        // Assert
        await Assert.That(h.Window.Forms).IsEquivalentTo([("/src/shop", "AB#4211 Bug: Totals round the wrong way")]);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task EnterOnAnAzurePullRequestWithItsBranchCheckedOutOpensTheReview()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(131);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.Lookups).IsEquivalentTo([("/src/shop", "feature/prices")]);
        await Assert.That(h.Window.Reviews).IsEquivalentTo(["/src/app.worktrees/fix-parser"]);
    }

    [Test]
    public async Task AnAzurePullRequestOfARepositoryWithoutACheckoutOpensItsPage()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(127);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert
        await Assert.That(h.Lookups).IsEmpty();
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://dev.azure.com/contoso/web/_git/pricing%20service/pullrequest/127"]);
    }

    [Test]
    public async Task NOnAnAzurePullRequestWithoutACheckoutSaysSo()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(127);

        // Act
        h.Sut.KeyDown('n', None, 0);
        h.Select(128);
        h.Sut.KeyDown('n', None, 0);

        // Assert
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["No checkout of web/pricing service is open"]);
        await Assert.That(h.Window.Forms).IsEquivalentTo([("/src/shop", "Work on pull request !128 (branch feature/basket): Checkout keeps the basket")]);
    }

    [Test]
    public async Task OOpensAWorkItemsPage()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(4212);

        // Act
        h.Sut.KeyDown('o', None, 0);

        // Assert
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://dev.azure.com/contoso/web/_workitems/edit/4212"]);
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task OnlyAzureDevOpsPagesOpenForItsItems()
    {
        // Arrange
        InboxItem Item(string url) => new() { Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Project = "web", Number = 1, Url = url };

        // Act
        bool[] opens =
        [
            WindowInbox.IsPageUrl(Item("https://dev.azure.com/contoso/web/_workitems/edit/1")),
            WindowInbox.IsPageUrl(Item("https://dev.azure.com.evil.example/x")),
            WindowInbox.IsPageUrl(Item("http://dev.azure.com/contoso")),
            WindowInbox.IsPageUrl(Item("")),
        ];

        // Assert
        await Assert.That(opens).IsEquivalentTo([true, false, false, false], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAzureItemWithoutAPageSaysWhy()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.Az.Overrides["boards query|@Me"] = new ToolResult(0, "[{\"fields\":{\"System.Title\":\"No id\"}}]", "", false, null);
        h.OpenAndLoad();
        h.Select(0);

        // Act
        h.Sut.KeyDown('o', None, 0);

        // Assert
        await Assert.That(h.Sut.Overlay.Selected!.Title).IsEqualTo("No id");
        await Assert.That(h.Window.Links).IsEmpty();
        await Assert.That(h.Window.Toasts).IsEquivalentTo(["No link for web #0"]);
    }

    [Test]
    public async Task TheWorktreePromptFollowsTheProvider()
    {
        // Arrange
        var gh = new InboxItem { Section = InboxSection.AssignedIssue, Repo = "acme/app", Number = 12, Title = "x" };
        var task = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.AssignedIssue, Number = 7, Title = "Do it" };
        var pr = new InboxItem { Provider = InboxProvider.AzureDevOps, Section = InboxSection.MyPullRequest, Number = 9, Title = "Fix" };

        // Act
        string[] prompts = [WindowInbox.WorktreePrompt(gh), WindowInbox.WorktreePrompt(task), WindowInbox.WorktreePrompt(pr)];

        // Assert
        await Assert.That(prompts).IsEquivalentTo(["#12", "AB#7 Do it", "Work on pull request !9: Fix"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheFilterFindsTeamsTypesAndBangNumbers()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();

        // Act
        h.Sut.KeyDown('/', None, 0);
        h.Sut.TextInput("team");
        var team = h.Sut.Overlay.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Number).ToList();
        h.Sut.KeyDown(Sdl.K_ESCAPE, None, 0);
        h.Sut.KeyDown('/', None, 0);
        h.Sut.TextInput("!127");
        var bang = h.Sut.Overlay.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Number).ToList();
        h.Sut.KeyDown(Sdl.K_ESCAPE, None, 0);
        h.Sut.KeyDown('/', None, 0);
        h.Sut.TextInput("user story");
        var story = h.Sut.Overlay.Lines.Where(l => l.Item is not null).Select(l => l.Item!.Number).ToList();

        // Assert
        await Assert.That(team).IsEquivalentTo([133, 4212, 4300], CollectionOrdering.Matching);
        await Assert.That(bang).IsEquivalentTo([127]);
        await Assert.That(story).IsEquivalentTo([4100]);
    }

    [Test]
    public async Task TheDebugStepShowsAzureDevOpsItemsToo()
    {
        // Arrange
        var h = new WindowHarness();

        // Act
        h.Sut.RunScriptStep("inboxfake", 0);
        var items = h.Sut.Overlay.Lines.Where(l => l.Item is not null).Select(l => l.Item!).ToList();

        // Assert
        await Assert.That(items.Count(i => i.IsAzureDevOps)).IsEqualTo(4);
        await Assert.That(items.Count(i => i.Team)).IsEqualTo(2);
        await Assert.That(h.Sut.Overlay.Lines.Single(l => l.Group == InboxGroup.WorkItems && l.Kind == InboxOverlay.LineKind.Group).WorkItems).IsTrue();
        await Assert.That(WindowInbox.SampleAzureDevOpsReport().Items.All(i => WindowInbox.IsPageUrl(i))).IsTrue();
    }

    [Test]
    public async Task NothingToLookInAnywhereSaysWhereToAddIt()
    {
        // Arrange
        var h = new WindowHarness { Scope = InboxScope.Empty };

        // Act
        h.Sut.Open(0);

        // Assert
        await Assert.That(h.Sut.Overlay.Messages.Single()).Contains("[[inbox_azure_devops]]");
        await Assert.That(h.Sut.Overlay.ScopeText()).IsEqualTo("");
    }

    // ---- A pull request's details -----------------------------------------------------------------------------------

    [Test]
    public async Task MovingThroughTheListNeverFetchesDetails()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();

        // Act
        for (int i = 0; i < 6; i++) h.Sut.KeyDown(Sdl.K_DOWN, None, 0);
        h.Sut.KeyDown(Sdl.K_UP, None, 0);
        h.Sut.KeyDown('j', None, 0);
        h.Sut.MouseMove(0, 0, 0);
        h.Sut.Wheel(-2, 0);

        // Assert
        await Assert.That(h.Window.Pending).IsEqualTo(0);
        await Assert.That(h.GhCalls.Count).IsEqualTo(1); // the list's own call only
        await Assert.That(h.Sut.Overlay.DetailsOpen).IsFalse();
    }

    [Test]
    public async Task RightFetchesTheDetailsInTheBackgroundOnceThenTheCacheAnswers()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(7);

        // Act
        h.Sut.KeyDown(Sdl.K_RIGHT, None, 0);
        bool loading = h.Sut.Overlay.DetailsLoading;
        int pending = h.Window.Pending;
        h.Window.Drain();
        var shown = h.Sut.Overlay.Details;
        h.Sut.KeyDown(Sdl.K_LEFT, None, 0);
        int? back = h.Sut.Overlay.Selected?.Number;
        h.Sut.KeyDown(Sdl.K_SPACE, None, 0);
        int cachedPending = h.Window.Pending;
        bool cachedShown = h.Sut.Overlay.Details is not null && !h.Sut.Overlay.DetailsLoading;

        // Assert
        await Assert.That(loading).IsTrue();
        await Assert.That(pending).IsEqualTo(1);
        await Assert.That(shown?.Title).IsEqualTo("Fix the parser");
        await Assert.That(h.GhCalls.Count).IsEqualTo(3); // the list, then gh pr view and gh api graphql
        await Assert.That(back).IsEqualTo(7);
        await Assert.That(cachedPending).IsEqualTo(0);
        await Assert.That(cachedShown).IsTrue();
        await Assert.That(h.DetailCalls).IsEqualTo(1);
    }

    [Test]
    public async Task RInTheDetailsFetchesThemAgainKeepingTheOldOnesMeanwhile()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(7);
        h.Sut.KeyDown(Sdl.K_RIGHT, None, 0);
        h.Window.Drain();

        // Act
        h.Sut.KeyDown('r', None, 0);
        bool loading = h.Sut.Overlay.DetailsLoading;
        bool kept = h.Sut.Overlay.Details is not null;
        h.Window.Drain();

        // Assert
        await Assert.That(loading).IsTrue();
        await Assert.That(kept).IsTrue();
        await Assert.That(h.DetailCalls).IsEqualTo(2);
        await Assert.That(h.Sut.Overlay.DetailsLoading).IsFalse();
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task ANewHeadInTheListFetchesTheOpenDetailsAgain()
    {
        // Arrange: the list and gh pr view agree on #7's head
        const string Old = "0123456789abcdef0123456789abcdef01234567", New = "fedcba9876543210fedcba9876543210fedcba98";
        static string WithHead(string json, string head) => json.Replace("\"headRefName\":\"fix/parser\",", $"\"headRefName\":\"fix/parser\",\"headRefOid\":\"{head}\",", StringComparison.Ordinal);
        var h = new WindowHarness { Answer = AzInboxJson.Ok(WithHead(GitHubInboxTests.Answer, Old)) };
        h.OpenAndLoad();
        h.Select(7);
        h.Sut.KeyDown(Sdl.K_RIGHT, None, 0);
        h.Window.Drain();

        // Act: a push; the list is fetched again
        h.Answer = AzInboxJson.Ok(WithHead(GitHubInboxTests.Answer, New));
        h.PrView = AzInboxJson.Ok(PrDetailsJson.GhView.Replace(Old, New, StringComparison.Ordinal));
        h.Sut.Overlay.Refresh!();
        h.Window.Drain(); // the list, which starts the details' fetch
        h.Window.Drain();

        // Assert
        await Assert.That(h.DetailCalls).IsEqualTo(2);
        await Assert.That(h.Sut.Overlay.Details?.HeadCommit).IsEqualTo(New);
    }

    [Test]
    public async Task AFailedFetchShowsItsReasonInThePane()
    {
        // Arrange
        var h = new WindowHarness { PrView = new ToolResult(1, "", "GraphQL: Could not resolve to a PullRequest with the number of 7.", false, null) };
        h.OpenAndLoad();
        h.Select(7);

        // Act
        h.Sut.KeyDown(Sdl.K_RIGHT, None, 0);
        h.Window.Drain();
        var lines = h.Sut.Overlay.DetailLines.Select(l => l.Text).ToList();

        // Assert
        await Assert.That(lines).Contains("couldn't load the pull request: gh: GraphQL: Could not resolve to a PullRequest with the number of 7.");
        await Assert.That(lines).Contains("1 open thread · 2 resolved · 4 comments");
    }

    [Test]
    public async Task EnterInTheDetailsReviewsAsInTheList()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(7);
        h.Sut.KeyDown(Sdl.K_RIGHT, None, 0);
        h.Window.Drain();

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);
        h.Window.Drain();

        // Assert: the worktree with its branch is reviewed, as Enter in the list does
        await Assert.That(h.Window.Reviews).IsEquivalentTo(["/src/app.worktrees/fix-parser"], CollectionOrdering.Matching);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }
}
