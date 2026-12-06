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
    public async Task EachSectionHasAHeadingAndTheFirstItemIsSelected()
    {
        // Arrange
        var h = new Harness();

        // Act
        var rows = h.Overlay.Lines.Select(l => l.Item is null ? $"[{l.Section} {l.Count}]" : $"#{l.Item.Number}").ToList();

        // Assert
        await Assert.That(rows).IsEquivalentTo(
            ["[review_requested 2]", "#9", "#7", "[my_pull_request 2]", "#46", "#47", "[assigned_issue 1]", "#12"], CollectionOrdering.Matching);
        await Assert.That(h.Selected).IsEqualTo(9);
        await Assert.That(h.Overlay.Message).IsNull();
    }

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
        await Assert.That(overlay.Lines[1].Item?.Number).IsEqualTo(9);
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
    public async Task ArrowsSkipHeadingsAndWrap()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_DOWN);
        int? third = h.Selected;
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_UP);
        int? wrapped = h.Selected;
        h.Key('j');
        int? afterJ = h.Selected;
        h.Key('k');
        h.Overlay.HandleWheel(-2, 0);
        int? wheeled = h.Selected;

        // Assert
        await Assert.That(third).IsEqualTo(46);
        await Assert.That(wrapped).IsEqualTo(12);
        await Assert.That(afterJ).IsEqualTo(9);
        await Assert.That(wheeled).IsEqualTo(7);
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
        await Assert.That(h.Selected).IsEqualTo(46);
    }

    [Test]
    public async Task AFailureKeepsTheItemsAlreadyShownWithAQuietLine()
    {
        // Arrange
        var h = new Harness();

        // Act
        h.Overlay.Show(new InboxReport { Repos = ["acme/app"], Error = "gh isn't signed in (gh auth login)" });

        // Assert
        await Assert.That(h.Overlay.Lines.Count).IsEqualTo(8);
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
        await Assert.That(h.Calls).IsEquivalentTo(["open #9", "worktree #9", "browse #9", "refresh"], CollectionOrdering.Matching);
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
        await Assert.That(restored).IsEqualTo(8);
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
        public bool Throw;

        public WindowHarness()
        {
            Inbox = new GitHubInbox(argv =>
            {
                GhCalls.Add(argv);
                return Throw ? throw new InvalidOperationException("broken") : Answer;
            }, () => Clock, () => true);
            Azure = new AzureDevOpsInbox(Az.Run, () => Clock, () => true);
            Sut = new WindowInbox(Window, new InboxProviders(Inbox, Azure), () => Scope, (root, branch) => { Lookups.Add((root, branch)); return Worktree; });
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
        await Assert.That(h.Sut.Overlay.Lines.Count).IsEqualTo(8);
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
        await Assert.That(h.Sut.Overlay.Lines.Count).IsEqualTo(8);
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
        await Assert.That(shown).IsEqualTo(8);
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
    public async Task AForksPullRequestGoesStraightToTheBrowser()
    {
        // Arrange
        var h = new WindowHarness();
        h.OpenAndLoad();
        h.Select(9);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);

        // Assert
        await Assert.That(h.Lookups).IsEmpty();
        await Assert.That(h.Window.Links).IsEquivalentTo(["https://github.com/acme/lib/pull/9"]);
        await Assert.That(h.Sut.IsOpen).IsFalse();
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
        bool wheel = h.Sut.Wheel(-1, 0);
        int? selected = h.Sut.Overlay.Selected?.Number;
        bool down = h.Sut.MouseDown(1, 1, 0);

        // Assert
        await Assert.That(move && wheel && down).IsTrue();
        await Assert.That(selected).IsEqualTo(7);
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
        await Assert.That(h.Sut.Overlay.Lines.Count(l => l.Item is null)).IsEqualTo(3);
        await Assert.That(h.Sut.Overlay.Selected!.Title).IsEqualTo("Parse the config file once");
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
        var headings = h.Sut.Overlay.Lines.Where(l => l.Item is null).Select(l => $"{l.Section} {l.Count} {l.WorkItems}").ToList();

        // Assert
        await Assert.That(jobs).IsEqualTo(2);
        await Assert.That(headings).IsEquivalentTo(
            ["review_requested 5 True", "my_pull_request 4 True", "assigned_issue 5 True"], CollectionOrdering.Matching);
        await Assert.That(h.Sut.Overlay.Lines[1].Item!.Number).IsEqualTo(133);
        await Assert.That(h.Sut.Overlay.Selected!.Number).IsEqualTo(9); // GitHub came first: the selection stays where it was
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
    public async Task AnAzurePullRequestOfAnotherRepositoryOpensItsPage()
    {
        // Arrange
        var h = new WindowHarness();
        h.WithAzureDevOps();
        h.OpenAndLoad();
        h.Select(127);

        // Act
        h.Sut.KeyDown(Sdl.K_RETURN, None, 0);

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
        await Assert.That(h.Sut.Overlay.Lines.Single(l => l.Section == InboxSection.AssignedIssue && l.Item is null).WorkItems).IsTrue();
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
}
