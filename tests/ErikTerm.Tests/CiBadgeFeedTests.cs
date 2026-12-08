using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;

namespace ErikTerm.Tests;

/// <summary>
/// One gh call for a PR: the CI part's fetch (Integrations/Ci/GitHubCi.cs) also feeds the GitHub tab badge
/// (WindowFeatures/WindowGitHub.cs Feed), which then doesn't poll for itself (WindowCi.FeedsBadge).
/// </summary>
public class CiBadgeFeedTests
{
    private const string Root = "/repo", Branch = "fix/sonar-reliability";

    private static (WindowGitHub GitHub, FakeFeatureWindow Window) NewGitHub()
    {
        var window = new FakeFeatureWindow();
        var jobs = new BackgroundJobs(() => { });
        var tracks = new PaneTracks();
        var launches = new WindowLaunches(window, window, null!);
        return (new WindowGitHub(window, jobs, tracks, launches, new Lock()), window);
    }

    private static CiTrack Track(CiHost host = CiHost.GitHub, CiPrState state = CiPrState.Open)
    {
        var t = new CiTrack
        {
            Root = Root, Branch = Branch,
            Remote = host == CiHost.GitHub ? CiRemote.GitHub("you/erikterm") : new CiRemote(CiHost.AzureDevOps, null, "contoso", "web", "shop"),
            Provider = new CiNameOnly(host),
        };
        var pr = new CiPr { Number = 44, Title = "Fix", Head = Branch, Base = "main", State = state, Checks = [new CiRow("test", CiMark.Running)],
            MergedAt = state == CiPrState.Merged ? DateTimeOffset.UtcNow.AddMinutes(-1) : null };
        CiFollow.Apply(t, CiResult<CiPr>.Of(pr), null, 0, DateTimeOffset.UtcNow);
        return t;
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // the window's panes are real ptys running /bin/sh (TestPanes)
    public async Task One_gh_call_feeds_both_the_CI_part_and_the_badge()
    {
        // Arrange
        var tools = new RecordedTools().Answer("gh pr view", CiRecordedJson.GhPrOpen);
        var (github, window) = NewGitHub();
        using var _ = window;
        var expected = GitHubParser.FromPr(GitHubParser.ParsePr(CiRecordedJson.GhPrOpen)!);

        // Act
        var pr = new GitHubCi(tools.Run).PullRequest(new CiQuery(Root, Branch, CiRemote.GitHub("you/erikterm")));
        github.Feed(Root, Branch, "you/erikterm", pr.Value!.Badge!);

        // Assert
        await Assert.That(tools.Calls.Count).IsEqualTo(1);
        await Assert.That(pr.Value.Number).IsEqualTo(44);
        await Assert.That(github.StatusFor(Root, Branch)).IsEqualTo(expected);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // the window's panes are real ptys running /bin/sh (TestPanes)
    public async Task Checks_that_finish_in_a_fed_status_toast_like_the_badges_own_fetch()
    {
        // Arrange
        var (github, window) = NewGitHub();
        using var _ = window;
        window.IsFocused = false;
        var pending = new GitHubStatus { PrNumber = 44, PrTitle = "Fix", PrUrl = "https://github.com/you/erikterm/pull/44", Checks = CheckState.Pending, ChecksPending = 1 };

        // Act
        github.Feed(Root, Branch, "you/erikterm", pending);
        github.Feed(Root, Branch, "you/erikterm", pending with { Checks = CheckState.Fail, ChecksPending = 0, ChecksFailed = 1 });

        // Assert
        await Assert.That(window.Toasts.Select(t => (t.Kind, t.Title))).IsEquivalentTo([(ToastKind.Error, "CI failed")]);
        await Assert.That(github.StatusFor(Root, Branch)!.Checks).IsEqualTo(CheckState.Fail);
    }

    [Test]
    public async Task Only_a_shown_GitHub_PR_still_polled_feeds_the_badge()
    {
        // Arrange
        var open = Track();
        var merged = Track(state: CiPrState.Merged);
        var closed = Track(state: CiPrState.Closed);
        var ado = Track(CiHost.AzureDevOps);
        var fake = CiFakes.Make("running", DateTimeOffset.UtcNow)!;
        fake.Fake = true; // as cifake: sets it

        // Act
        var feeds = new[]
        {
            WindowCi.FeedsBadge(open, attached: true), WindowCi.FeedsBadge(open, attached: false), WindowCi.FeedsBadge(merged, attached: true),
            WindowCi.FeedsBadge(closed, attached: true), WindowCi.FeedsBadge(ado, attached: true), WindowCi.FeedsBadge(fake, attached: true),
        };

        // Assert
        await Assert.That(feeds).IsEquivalentTo([true, false, true, false, false, false], CollectionOrdering.Matching);
    }
}
