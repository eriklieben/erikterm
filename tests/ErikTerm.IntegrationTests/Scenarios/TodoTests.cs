using ErikTerm.IntegrationTests.Harness;

namespace ErikTerm.IntegrationTests.Scenarios;

/// <summary>`erikterm cli todo` as an agent in a pane uses it: the shell in the first pane is the caller.</summary>
public class TodoTests
{
    private static Dictionary<string, string> Env => new() { ["ET"] = Platform.ShPath(AppRun.Executable) };

    private const string First = "# Release 40\n- [x] Final version chosen\n- [x] All tests on it\n- [-] Shadow by the wheels: moves to 41\n- [~] Last round of checks\n- [ ] Your signature\n- [ ] Push\n\n"
        + "## Running\n- [~] r26-speed-bumps: near tests, joined 41\n- [~] r39-gears: the steps off screen\n\n## Waiting\n- [ ] r36-faster-tests: at most 4 graphics jobs\n";

    private static int s_count;

    /// <summary>Shows <paramref name="list"/> (null: --close) from the caller's shell; what the command printed, with "exit=N".</summary>
    private static async Task<string> TodoAsync(AppRun run, string? list, string callerId)
    {
        int n = Interlocked.Increment(ref s_count);
        string cwd = Path.Combine(run.Directory, "cwd"), output = Path.Combine(cwd, $"todo-{n}.txt");
        if (list is not null) await File.WriteAllTextAsync(Path.Combine(cwd, $"todo-{n}.md"), list);
        string command = list is null ? "\"$ET\" cli todo --close" : $"\"$ET\" cli todo < todo-{n}.md";
        await run.CliAsync("send-text", "--no-paste", "--pane-id", callerId, $"{{ {command}; echo \"exit=$?\"; }} > todo-{n}.tmp 2>&1; mv todo-{n}.tmp todo-{n}.txt\r");
        await Wait.UntilAsync(() => File.Exists(output), $"{command} never ended", 30_000);
        return (await File.ReadAllTextAsync(output)).ReplaceLineEndings("\n");
    }

    [Test]
    public async Task A_list_that_is_longer_than_its_pane_scrolls()
    {
        // Arrange: thirty steps, eight of them finished, in a pane of twenty lines
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Config = "initial_cols = 150\ninitial_rows = 20",
            Script = """
                wait-file:open
                sleep:700
                shot:top.bmp
                action:ActivatePaneDirection(Right)
                key:end
                sleep:500
                shot:end.bmp
                key:home
                sleep:500
                shot:home.bmp
                wait-file:done
                close-window
                """,
        });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString();
        string list = "# Long\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"- [{(i <= 8 ? 'x' : ' ')}] Step {i}\n"));

        // Act
        string opened = await TodoAsync(run, list, caller);
        run.Release("open");
        await run.WaitForFileAsync("home.bmp");

        // Assert
        await Assert.That(opened).IsEqualTo("exit=0\n");
        var end = await Checks.RenderedAsync(run, "end.bmp");
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "top.bmp"), end, because: "the last steps are in view");
        await Checks.DifferAsync(end, await Checks.RenderedAsync(run, "home.bmp"), because: "the first steps are, unfolded");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_list_opens_beside_its_caller_changes_in_place_hides_and_closes()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Config = "initial_cols = 150\ninitial_rows = 34", // room for the list on the right
            Script = """
                wait-file:open
                sleep:700
                shot:open.bmp
                wait-file:changed
                sleep:700
                shot:changed.bmp
                action:ToggleTodoPane
                sleep:600
                shot:hidden.bmp
                wait-file:shown
                action:ToggleTodoPane
                sleep:600
                shot:shown.bmp
                wait-file:done
                close-window
                """,
        });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString();

        // Act
        string opened = await TodoAsync(run, First, caller);
        var panes = await run.PanesAsync();
        string list = panes.Single(p => p.Int("pane_id").ToString() != caller).Int("pane_id").ToString();
        string text = await run.CliAsync("get-text", "--pane-id", list);
        run.Release("open");
        await run.WaitForFileAsync("open.bmp");
        await TodoAsync(run, First.Replace("[~] Last", "[x] Last").Replace("[ ] Your", "[?] Your"), caller);
        var afterChange = await run.PanesAsync();
        string changedText = await run.CliAsync("get-text", "--pane-id", list);
        run.Release("changed");
        await run.WaitForFileAsync("hidden.bmp");
        var hidden = await run.PanesAsync();
        run.Release("shown");
        await run.WaitForFileAsync("shown.bmp");
        string closed = await TodoAsync(run, null, caller);
        var afterClose = await run.WaitForPanesAsync(p => p.Length == 1);

        // Assert
        await Assert.That(opened).IsEqualTo("exit=0\n");
        await Assert.That(panes.Single(p => p.Bool("is_active")).Int("pane_id").ToString()).IsEqualTo(caller); // the focus stays
        await Assert.That(text).Contains("Release 40 · 3 of 6").And.Contains("[~] Last round of checks");
        await Assert.That(afterChange.Length).IsEqualTo(2); // the same pane
        await Assert.That(changedText).Contains("4 of 6").And.Contains("[?] Your signature (needs you)");
        await Assert.That(hidden.Single(p => p.Int("pane_id").ToString() == list).Bool("parked")).IsTrue();
        await Assert.That(closed).IsEqualTo("exit=0\n");
        await Assert.That(afterClose[0].Int("pane_id").ToString()).IsEqualTo(caller);
        var open = await Checks.RenderedAsync(run, "open.bmp");
        var changed = await Checks.RenderedAsync(run, "changed.bmp");
        await Checks.DifferAsync(open, changed, because: "another step is current");
        await Checks.DifferAsync(changed, await Checks.RenderedAsync(run, "hidden.bmp"), because: "the list is a pill");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_list_the_user_closed_stays_closed_until_there_is_another()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = "wait-file:open\naction:CloseTodoPane\nsleep:400\nshot:closed.bmp\nwait-file:done\nclose-window" });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString();

        // Act
        await TodoAsync(run, First, caller);
        run.Release("open");
        await run.WaitForFileAsync("closed.bmp");
        string again = await TodoAsync(run, First, caller);
        var stillClosed = await run.PanesAsync();
        await TodoAsync(run, "# Release 41\n- [ ] Start\n", caller);
        var another = await run.PanesAsync();

        // Assert
        await Assert.That(again).Contains("The user closed the list \"Release 40\"").And.EndsWith("exit=0\n");
        await Assert.That(stillClosed.Length).IsEqualTo(1);
        await Assert.That(another.Length).IsEqualTo(2);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_list_goes_with_its_callers_pane_and_an_empty_one_is_refused()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario { Env = Env, Script = "wait-file:split\naction:SplitVertical\nsleep:400\nshot:split.bmp\nwait-file:done\nclose-window" });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString();
        run.Release("split");
        await run.WaitForPanesAsync(p => p.Length == 2);

        // Act
        string empty = await TodoAsync(run, "", caller);
        await TodoAsync(run, First, caller);
        var before = await run.PanesAsync();
        await run.CliAsync("kill-pane", "--pane-id", caller);
        var after = await run.WaitForPanesAsync(p => p.Length == 1);

        // Assert
        await Assert.That(empty).Contains("no list").And.EndsWith("exit=1\n");
        await Assert.That(before.Length).IsEqualTo(3);
        await Assert.That(after[0].Int("pane_id").ToString()).IsNotEqualTo(caller);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task The_user_ticks_off_what_there_is_to_review_and_the_caller_hears_of_it()
    {
        // Arrange: the marks are in the list's left margin; the click is on the first item's
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env,
            Config = "initial_cols = 150\ninitial_rows = 34",
            Script = "wait-file:open\nsleep:700\nshot:open.bmp\nclick:933,282\nsleep:700\nshot:ticked.bmp\nwait-file:all\nclick:1325,248\nwait-file:done\nclose-window",
        });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString();
        const string List = "# Release 40\n- [x] Checks\n- [~] Your review\n- [ ] Push\n\n## Review\n- [ ] [Pull request 155](https://github.com/o/r/pull/155)\n- [ ] [The new shadows](shots/shadows.png)\n- [ ] http://localhost:5199/review/\n";

        // Act
        await TodoAsync(run, List, caller);
        run.Release("open");
        await run.WaitForFileAsync("ticked.bmp");
        string told = await TodoAsync(run, List, caller);
        run.Release("all"); // "Open all"
        await Wait.UntilAsync(() => run.Calls.Any(c => c.Contains("5199/review")), "the review page never opened");

        // Assert
        await Assert.That(string.Join("\n", run.Calls)).DoesNotContain("pull/155"); // ticked off already
        await Checks.DifferAsync(await Checks.RenderedAsync(run, "open.bmp"), await Checks.RenderedAsync(run, "ticked.bmp"), share: 0.0004, because: "an item is ticked off");
        await Assert.That(told).IsEqualTo("Reviewed by the user: Pull request 155\nexit=0\n");
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task Answers_of_a_review_page_go_to_the_program_that_asked_and_it_takes_the_page_off_the_list()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env, Config = "initial_cols = 150\ninitial_rows = 34",
            Script = "wait-file:asked\nsleep:700\nshot:asked.bmp\nwait-file:done\nclose-window",
        });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString(), cwd = Path.Combine(run.Directory, "cwd");
        await run.CliAsync("send-text", "--no-paste", "--pane-id", caller,
            "\"$ET\" cli ask --new page && \"$ET\" cli ask --title 'Two houses' page > answers.tmp 2> asked.txt; mv answers.tmp answers.txt\r");
        string url = "";
        await Wait.UntilAsync(() => (url = Address(Path.Combine(cwd, "asked.txt"))).Length > 0, "the page never opened", 30_000);
        var panes = await run.WaitForPanesAsync(p => p.Length == 2);
        string list = panes.Single(p => p.Int("pane_id").ToString() != caller).Int("pane_id").ToString();
        run.Release("asked");
        await run.WaitForFileAsync("asked.bmp");

        // Act: what the page's button does
        using var http = new HttpClient();
        string style = await http.GetStringAsync(url + "ask.css");
        using var post = new HttpRequestMessage(HttpMethod.Post, url + "answers") { Content = new StringContent("{\"answers\":[{\"key\":\"corner\",\"answer\":\"Yes\",\"note\":\"nice\"}]}", System.Text.Encoding.UTF8, "application/json") };
        post.Headers.Add("Origin", new Uri(url).GetLeftPart(UriPartial.Authority));
        using var reply = await http.SendAsync(post);
        await Wait.UntilAsync(() => File.Exists(Path.Combine(cwd, "answers.txt")), "the command never ended", 30_000);
        string text = await run.CliAsync("get-text", "--pane-id", list);
        await run.CliAsync("send-text", "--no-paste", "--pane-id", caller, "\"$ET\" cli todo --remove 'Two houses'\r");
        await run.WaitForPanesAsync(p => p.Length == 1); // nothing else was on the list

        // Assert
        await Assert.That((await File.ReadAllTextAsync(Path.Combine(cwd, "answers.txt"))).ReplaceLineEndings("\n")).IsEqualTo("The user answered \"Two houses\":\n1. corner: Yes (nice)\n");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(cwd, "page", "answers.json"))).Contains("\"nice\"");
        await Assert.That(text).Contains("[x] Two houses");
        await Assert.That(style).Contains("color-scheme: dark; }"); // the window's theme
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    [Test]
    public async Task A_list_closed_while_a_page_waits_becomes_a_pill_and_closes_with_the_answers()
    {
        // Arrange
        await using var run = AppRun.Start(new Scenario
        {
            Env = Env, Config = "initial_cols = 150\ninitial_rows = 34",
            Script = "wait-file:asked\naction:ActivatePaneDirection(Right)\nsleep:300\nkey:escape\nsleep:600\nshot:pill.bmp\nwait-file:done\nclose-window",
        });
        string caller = (await run.WaitForPanesAsync(p => p.Length == 1))[0].Int("pane_id").ToString(), cwd = Path.Combine(run.Directory, "cwd");
        await run.CliAsync("send-text", "--no-paste", "--pane-id", caller,
            "\"$ET\" cli ask --new page && \"$ET\" cli ask --title 'Two houses' page > answers.tmp 2> asked.txt; mv answers.tmp answers.txt\r");
        string url = "";
        await Wait.UntilAsync(() => (url = Address(Path.Combine(cwd, "asked.txt"))).Length > 0, "the page never opened", 30_000);
        await run.WaitForPanesAsync(p => p.Length == 2);

        // Act
        run.Release("asked");
        await Checks.RenderedAsync(run, "pill.bmp");
        var closed = await run.PanesAsync();
        using var http = new HttpClient();
        using var post = new HttpRequestMessage(HttpMethod.Post, url + "answers") { Content = new StringContent("{\"answers\":[{\"key\":\"corner\",\"answer\":\"Yes\"}]}", System.Text.Encoding.UTF8, "application/json") };
        post.Headers.Add("Origin", new Uri(url).GetLeftPart(UriPartial.Authority));
        using var reply = await http.SendAsync(post);

        // Assert
        await Assert.That(closed.Length).IsEqualTo(2); // still there, as a pill
        await run.WaitForPanesAsync(p => p.Length == 1);
        run.Release("done");
        await Checks.CleanExitAsync(run);
    }

    private static string Address(string file)
    {
        if (!File.Exists(file)) return "";
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string text = new StreamReader(stream).ReadToEnd();
        int at = text.IndexOf("http://", StringComparison.Ordinal), end = at < 0 ? -1 : text.IndexOf('\n', at);
        return end < 0 ? "" : text[at..end].Trim();
    }
}
