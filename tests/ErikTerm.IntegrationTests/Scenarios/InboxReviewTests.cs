namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Enter on a pull request in Issues &amp; PRs reviews it in the checkout you already have: the pane's repository is
/// found by its GitHub remote, the pull request's head is fetched into refs/erikterm/pr/N and a review tab compares it
/// with the target, where F fetches it again.
/// </summary>
public class InboxReviewTests
{
    [Test]
    public async Task Enter_on_a_pull_request_fetches_it_into_your_checkout_and_opens_its_review()
    {
        // Arrange: "GitHub" is a local repository with the pull request's head at refs/pull/1/head; the pane is in a clone
        // whose origin says github.com/acme/app, which git sends to that repository instead.
        string dir = AppRun.NewDirectory();
        var host = GitRepo.Simple(Path.Combine(dir, "host"));
        host.Run("switch", "-q", "-c", "feature-1");
        host.Write("src/parser.txt", "parse once\n").Commit("Parse the config file once");
        host.Run("update-ref", "refs/pull/1/head", "HEAD");
        host.Run("switch", "-q", "main");
        string app = Path.Combine(dir, "app");
        host.Run("clone", "-q", host.Path, app);
        var checkout = new GitRepo(app);
        checkout.Run("remote", "set-url", "origin", "https://github.com/acme/app.git");
        checkout.Run("config", $"url.{new Uri(host.Path).AbsoluteUri}.insteadOf", "https://github.com/acme/app.git");
        await using var run = AppRun.Start(new Scenario
        {
            Directory = dir,
            Cwd = app,
            Config = "git_status = true",
            Script = """
                sleep:1000
                action:Inbox
                inboxfake
                sleep:500
                key:enter
                wait-file:listed
                type:F
                wait-file:done
                close-window
                """,
        });

        // Act: Enter on the first row, "Parse the config file once" (acme/app #1).
        var panes = await run.WaitForPanesAsync(p => p.Tabs() == 2, timeoutMs: 60_000);
        var review = panes.Single(p => p.Int("tab_index") == 1);
        string id = review.Int("pane_id").ToString(System.Globalization.CultureInfo.InvariantCulture);
        string listed = await run.WaitForTextAsync("parser.txt", ["--pane-id", id], timeoutMs: 60_000);
        run.Release("listed");

        // Assert: the head is in refs/erikterm/pr/1 (no branch was made or switched), the review tab is titled after the
        // pull request and lists its file, and F fetched it again.
        await Assert.That(checkout.Run("rev-parse", "refs/erikterm/pr/1").Trim()).IsEqualTo(host.Run("rev-parse", "feature-1").Trim());
        await Assert.That(checkout.Run("branch", "--show-current").Trim()).IsEqualTo("main");
        await Assert.That(review.TabTitle()).IsEqualTo("review: acme/app #1");
        await Assert.That(listed).Contains("acme/app #1");
        string fetched = await run.WaitForTextAsync("Fetched acme/app #1 from origin", ["--pane-id", id], timeoutMs: 60_000);
        await Assert.That(fetched).Contains("parser.txt");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }
}
