using TUnit.Core.Enums;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>
/// Issues &amp; PRs' details pane, drawn for real: → on a pull request fetches its details from a stand-in gh (a spinner
/// while it answers), the pane sits beside the list in a wide window and replaces it in a narrow one, scrolls with the
/// keys, fetches again with r, follows a click on another pull request's row and goes back to the list with ←, Esc or a
/// click on an issue.
/// </summary>
public class InboxDetailsTests
{
    // gh as the details pane calls it: `pr view` waits for the test (the spinner shows meanwhile) unless told to fail,
    // `api graphql` for the threads answers at once; everything else (the list's own fetch) answers nothing. The two run at
    // once, so each call is logged in one write.
    private const string Gh = """
        #!/bin/sh
        line=gh; for a in "$@"; do line="$line [$a]"; done; printf '%s\n' "$line" >> "$FAKE_CALLS"
        d=$(dirname "$FAKE_CALLS")
        case "$1 $2" in
          "pr view")
            [ -f "$d/fail" ] && { echo 'GraphQL: Could not resolve to a PullRequest' >&2; exit 1; }
            while [ ! -f "$d/answer" ]; do sleep 0.1; done
            cat "$d/view.json" ;;
          "api graphql")
            case "$*" in
              *reviewThreads*) cat "$d/threads.json" ;;
              *) printf '{}\n' ;;
            esac ;;
          *) exit 0 ;;
        esac
        """;

    private const string Threads = """
        {"data":{"viewer":{"login":"me"},"repository":{"pullRequest":{"comments":{"totalCount":4},
          "reviewThreads":{"totalCount":3,"nodes":[{"isResolved":false},{"isResolved":true},{"isResolved":true}]}}}}}
        """;

    /// <summary>A pull request with reviewers, checks, linked issues and a description long enough to scroll.</summary>
    private static string View()
    {
        string body = string.Join("\\n", Enumerable.Range(1, 60).Select(i => $"Line {i} of the description, long enough to wrap in the pane at least once or twice, and in a narrower window a few more times"));
        return """
            {"author":{"login":"alice"},"autoMergeRequest":{"enabledBy":{"login":"alice"},"mergeMethod":"SQUASH"},
             "baseRefName":"main","headRefName":"feature-1","headRefOid":"0123456789abcdef0123456789abcdef01234567","isDraft":false,
             "body":"BODY",
             "closingIssuesReferences":[{"number":12,"repository":{"name":"app","owner":{"login":"acme"}}}],
             "createdAt":"2026-12-01T09:00:00Z","updatedAt":"2026-12-05T10:00:00Z",
             "latestReviews":[{"author":{"login":"bob"},"state":"APPROVED"},{"author":{"login":"carol"},"state":"CHANGES_REQUESTED"}],
             "mergeStateStatus":"DIRTY","mergeable":"CONFLICTING","reviewDecision":"CHANGES_REQUESTED",
             "reviewRequests":[{"__typename":"User","login":"me"},{"__typename":"Team","name":"Core","slug":"core"}],
             "statusCheckRollup":[
               {"__typename":"CheckRun","completedAt":"2026-12-05T10:05:00Z","conclusion":"SUCCESS","name":"build","startedAt":"2026-12-05T10:00:00Z","status":"COMPLETED","workflowName":"CI"},
               {"__typename":"CheckRun","completedAt":"2026-12-05T10:07:00Z","conclusion":"FAILURE","name":"test","startedAt":"2026-12-05T10:00:00Z","status":"COMPLETED","workflowName":"CI"},
               {"__typename":"StatusContext","context":"sonarcloud","startedAt":"2026-12-05T10:00:00Z","state":"PENDING"}],
             "title":"Parse the config file once"}
            """.Replace("BODY", body, StringComparison.Ordinal);
    }

    private const string ListShot = "list.bmp", Done = "done", Answer = "answer";

    /// <summary>
    /// erikterm with the stand-in gh and its answers; <paramref name="fail"/>: gh can't find the pull request,
    /// <paramref name="answered"/>: it answers at once instead of waiting for <see cref="Answer"/>.
    /// </summary>
    private static AppRun Start(string script, string config = "", bool fail = false, bool answered = false)
    {
        string dir = AppRun.NewDirectory();
        File.WriteAllText(Path.Combine(dir, "view.json"), View());
        File.WriteAllText(Path.Combine(dir, "threads.json"), Threads);
        if (fail) File.WriteAllText(Path.Combine(dir, "fail"), "");
        if (answered) File.WriteAllText(Path.Combine(dir, Answer), "");
        return AppRun.Start(new Scenario { Directory = dir, Config = config, Fakes = { ["gh"] = Gh }, Script = script });
    }

    /// <summary>The widest run of pixels unlike the window's edge on the rows between 15% and 45% of the height: the overlay's panel.</summary>
    private static int PanelWidth(Bmp bmp)
    {
        int widest = 0;
        for (int y = bmp.Height * 15 / 100; y < bmp.Height * 45 / 100; y += 4)
        {
            int edge = bmp[1, y], first = -1, last = -1;
            for (int x = 0; x < bmp.Width; x++)
            {
                if (bmp[x, y] == edge) continue;
                if (first < 0) first = x;
                last = x;
            }
            if (first >= 0) widest = Math.Max(widest, last - first + 1);
        }
        return widest;
    }

    /// <summary>The numbers of the pull requests gh was asked about, in order: "[1] [2]".</summary>
    private static string Views(AppRun run) =>
        string.Join(" ", run.Calls.Where(c => c.StartsWith("gh [pr] [view]", StringComparison.Ordinal)).Select(c => c.Split(' ')[3]));

    [Test]
    public async Task In_a_wide_window_the_details_sit_beside_the_list_and_scroll()
    {
        // Arrange: a window wide enough for the list and the pane side by side.
        await using var run = Start("""
                action:Inbox
                inboxfake
                sleep:500
                shot:list.bmp
                key:right
                sleep:300
                shot:loading.bmp
                wait-file:answer
                sleep:1200
                shot:details.bmp
                key:down
                key:j
                key:pagedown
                key:space
                sleep:300
                shot:scrolled.bmp
                key:end
                key:pageup
                key:k
                key:up
                key:home
                sleep:300
                shot:top.bmp
                key:r
                sleep:1200
                shot:refreshed.bmp
                key:left
                sleep:300
                shot:back.bmp
                key:escape
                wait-file:done
                close-window
                """, config: WideWindow);

        // Act: the list, then → on its first pull request while gh hasn't answered.
        var list = await Checks.RenderedAsync(run, ListShot);
        var loading = await Checks.RenderedAsync(run, "loading.bmp");
        run.Release(Answer);

        // Assert: the overlay grew to the right for the pane, the details replaced what the list knew, the keys scrolled
        // the pane and Home brought it back, r fetched again, and ← went back to the list as it was.
        var details = await Checks.RenderedAsync(run, "details.bmp");
        var scrolled = await Checks.RenderedAsync(run, "scrolled.bmp");
        var top = await Checks.RenderedAsync(run, "top.bmp");
        var refreshed = await Checks.RenderedAsync(run, "refreshed.bmp");
        var back = await Checks.RenderedAsync(run, "back.bmp");
        await Assert.That(PanelWidth(loading)).IsGreaterThan(PanelWidth(list) * 3 / 2);
        await Checks.DifferAsync(loading, details, because: "the details arrived");
        await Checks.DifferAsync(details, scrolled, because: "the keys scrolled the pane");
        await Assert.That(top.DifferenceFrom(details)).IsLessThan(0.002);
        await Assert.That(refreshed.DifferenceFrom(details)).IsLessThan(0.002);
        await Assert.That(PanelWidth(back)).IsEqualTo(PanelWidth(list));
        await Assert.That(Views(run)).IsEqualTo("[1] [1]").Because(string.Join("\n", run.Calls));
        await Assert.That(run.Calls.Where(c => c.StartsWith("gh [pr] [view]", StringComparison.Ordinal)).All(c => c.Contains("[-R] [acme/app]", StringComparison.Ordinal))).IsTrue();
        run.Release(Done);
        await Checks.CleanExitAsync(run);
    }

    private const string WideWindow = "initial_cols = 250\ninitial_rows = 40";

    [Test]
    [RunOn(OS.Linux)] // the clicks are at the rows' places with Linux's fonts (the window's height is in rows)
    public async Task A_click_on_another_pull_request_shows_its_details_and_on_an_issue_goes_back_to_the_list()
    {
        // Arrange: the wide window; gh answers at once.
        await using var run = Start("""
                action:Inbox
                inboxfake
                sleep:500
                shot:list.bmp
                key:right
                sleep:1200
                shot:first.bmp
                click:600,465
                sleep:1200
                shot:clicked.bmp
                key:left
                key:right
                sleep:300
                click:600,740
                sleep:300
                shot:closed.bmp
                key:escape
                wait-file:done
                close-window
                """, config: WideWindow, answered: true);

        // Act: the details of #1, a click on "Faster startup" (#2), ← and → (its cached details), a click on an issue.
        var list = await Checks.RenderedAsync(run, ListShot);
        var first = await Checks.RenderedAsync(run, "first.bmp");
        var clicked = await Checks.RenderedAsync(run, "clicked.bmp");
        var closed = await Checks.RenderedAsync(run, "closed.bmp");

        // Assert
        await Checks.DifferAsync(first, clicked, because: "the click selected another pull request");
        await Assert.That(PanelWidth(clicked)).IsEqualTo(PanelWidth(first));
        await Assert.That(PanelWidth(closed)).IsEqualTo(PanelWidth(list));
        await Assert.That(Views(run)).IsEqualTo("[1] [2]").Because(string.Join("\n", run.Calls));
        run.Release(Done);
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task In_a_narrow_window_the_details_replace_the_list_and_a_failure_is_a_line()
    {
        // Arrange: the default window, too narrow for both, and a gh that can't find the pull request.
        await using var run = Start("""
                action:Inbox
                inboxfake
                sleep:500
                shot:list.bmp
                key:space
                sleep:1200
                shot:failed.bmp
                key:escape
                sleep:300
                shot:back.bmp
                key:escape
                wait-file:done
                close-window
                """, fail: true);

        // Act
        var list = await Checks.RenderedAsync(run, ListShot);
        var failed = await Checks.RenderedAsync(run, "failed.bmp");
        var back = await Checks.RenderedAsync(run, "back.bmp");

        // Assert: the pane took the list's place in the same width, and Esc brought the list back.
        await Checks.DifferAsync(list, failed, because: "the pane replaced the list");
        await Assert.That(PanelWidth(failed)).IsEqualTo(PanelWidth(list));
        await Assert.That(back.DifferenceFrom(list)).IsLessThan(0.002);
        await Assert.That(Views(run)).IsEqualTo("[1]");
        run.Release(Done);
        await Checks.CleanExitAsync(run);
    }
}
