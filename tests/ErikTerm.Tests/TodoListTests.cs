using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;

namespace ErikTerm.Tests;

/// <summary>The lists `erikterm cli todo` shows: reading them, and going from one version to the next (Panes/TodoList.cs, TodoView.cs).</summary>
public class TodoListTests
{
    private const string Release = """
        # Release 40
        - [x] Tests: 14,405 good
        - [-] Shadow by the wheels
        - [~] **Last** round of `checks`
        - [?] Your signature
        - [ ] Push

        PC: on

        ## Running
        - [~] r26-wheels: near tests
        - r39-trees: the elm's shape
        """;

    private static TodoList Parse(string markdown) => TodoList.Parse(markdown, out string? problem) ?? throw new InvalidOperationException(problem);

    [Test]
    public async Task Markdown_becomes_a_title_steps_text_and_sections()
    {
        // Act
        var list = Parse(Release);

        // Assert
        await Assert.That(list.Title).IsEqualTo("Release 40");
        await Assert.That(list.Lines).IsEquivalentTo(new TodoLine[]
        {
            new(TodoLineKind.Step, "Tests: 14,405 good", TodoState.Done), new(TodoLineKind.Step, "Shadow by the wheels", TodoState.Dropped),
            new(TodoLineKind.Step, "Last round of checks", TodoState.Working), new(TodoLineKind.Step, "Your signature", TodoState.NeedsYou),
            new(TodoLineKind.Step, "Push"), new(TodoLineKind.Text, "PC: on"), new(TodoLineKind.Section, "Running", Section: 1),
            new(TodoLineKind.Step, "r26-wheels: near tests", TodoState.Working, 1), new(TodoLineKind.Step, "r39-trees: the elm's shape", TodoState.Later, 1),
        });
        await Assert.That(list.Progress).IsEqualTo("2 of 5"); // the sections' steps don't count
        await Assert.That(list.Current!.Text).IsEqualTo("Your signature"); // what waits for the user comes first
    }

    [Test]
    [Arguments("")]
    [Arguments("# Only a title\n\n")]
    public async Task Without_a_line_to_show_there_is_no_list(string markdown)
    {
        // Act
        var list = TodoList.Parse(markdown, out string? problem);

        // Assert
        await Assert.That(list).IsNull();
        await Assert.That(problem).Contains("standard input");
    }

    [Test]
    public async Task A_list_that_is_too_long_is_refused()
    {
        // Act
        var lines = TodoList.Parse(string.Concat(Enumerable.Repeat("- [ ] step\n", TodoList.MaxLines + 1)), out string? manyLines);
        var chars = TodoList.Parse("- [ ] " + new string('a', TodoList.MaxChars), out string? manyChars);

        // Assert
        await Assert.That((lines, chars)).IsEqualTo(((TodoList?)null, (TodoList?)null));
        await Assert.That(manyLines).Contains("lines");
        await Assert.That(manyChars).Contains("characters");
    }

    [Test]
    public async Task Control_characters_never_reach_the_pane()
    {
        // Act
        var list = Parse("# T\e]0;x\a\n- [x] a\e[2Jb\u202Ec");

        // Assert
        await Assert.That(list.ToText().Any(c => char.IsControl(c) && c != '\n')).IsFalse();
        await Assert.That(list.Title.Any(char.IsControl)).IsFalse();
        await Assert.That(list.Lines[0].Text).DoesNotContain("\u202E");
    }

    [Test]
    public async Task The_panes_text_says_what_it_shows()
    {
        // Act
        string text = Parse(Release).ToText();

        // Assert
        await Assert.That(text).StartsWith("Release 40 · 2 of 5\n[x] Tests: 14,405 good\n[-] Shadow by the wheels\n[~] Last round of checks\n[?] Your signature (needs you)\n[ ] Push\n");
        await Assert.That(text).Contains("\n\nRunning\n[~] r26-wheels: near tests");
    }

    [Test]
    public async Task A_step_keeps_its_row_and_its_mark_changes_there()
    {
        // Arrange
        var view = new TodoView(Parse("- [~] Build\n- [ ] Test\n- [ ] Push"), DateTime.UnixEpoch);
        var (build, test, push) = (view.Rows[0], view.Rows[1], view.Rows[2]);

        // Act: one is new in the middle, and one has another text at its place
        bool changed = view.Show(Parse("- [x] Build\n- [~] Test (3 failed)\n- [ ] Push"), now: 1000, ms: 100, DateTime.UnixEpoch.AddHours(1));

        // Assert
        await Assert.That(changed).IsTrue();
        await Assert.That(view.Rows).IsEquivalentTo([build, test, push]);
        await Assert.That((build.Before, build.Line.State)).IsEqualTo((TodoState.Working, TodoState.Done));
        await Assert.That((build.Change.Value(1000), build.Change.Value(2000))).IsEqualTo((0f, 1f));
        await Assert.That(test.Line.Text).IsEqualTo("Test (3 failed)");
        await Assert.That(push.IsAnimating(1000)).IsFalse();
        await Assert.That((view.IsAnimating(1050), view.IsAnimating(2000))).IsEqualTo((true, false));
        await Assert.That(view.ChangedAt).IsEqualTo(DateTime.UnixEpoch.AddHours(1));
    }

    [Test]
    public async Task A_new_step_fades_in_and_the_others_keep_their_rows()
    {
        // Arrange
        var view = new TodoView(Parse("- [ ] Build\n- [ ] Push"), DateTime.UnixEpoch);
        var (build, push) = (view.Rows[0], view.Rows[1]);

        // Act
        view.Show(Parse("- [ ] Build\n- [ ] Test\n- [ ] Push"), 1000, 100, DateTime.UnixEpoch);

        // Assert
        await Assert.That((view.Rows[0], view.Rows[2])).IsEqualTo((build, push));
        await Assert.That(view.Rows[1].Appear.Value(1000)).IsEqualTo(0f);
    }

    [Test]
    public async Task The_same_list_again_changes_nothing()
    {
        // Arrange
        var view = new TodoView(Parse(Release), DateTime.UnixEpoch);

        // Act
        bool changed = view.Show(Parse(Release), 1000, 100, DateTime.UnixEpoch.AddHours(1));

        // Assert
        await Assert.That(changed).IsFalse();
        await Assert.That(view.ChangedAt).IsEqualTo(DateTime.UnixEpoch);
        await Assert.That(view.IsAnimating(1000)).IsFalse();
    }

    [Test]
    [Arguments("- [x] a\n- [ ] b", false)]
    [Arguments("- [x] a\n- [~] b", true)]
    [Arguments("- [?] a", true)]
    public async Task Only_a_step_in_progress_or_waiting_breathes(string markdown, bool breathes)
    {
        // Act
        var view = new TodoView(Parse(markdown), DateTime.UnixEpoch);

        // Assert
        await Assert.That(view.Breathes).IsEqualTo(breathes);
    }

    [Test]
    [Arguments(100f, 0, 100f)] // all of it
    [Arguments(80f, 3, 80f)]   // three finished steps in one line
    [Arguments(40f, 6, 50f)]   // all six, and the rest scrolls
    public async Task Finished_steps_fold_first_and_then_the_list_scrolls(float room, int folded, float height)
    {
        // Arrange: ten rows, the first six finished
        float[] heights = [.. Enumerable.Repeat(10f, 10)];

        // Act
        var fit = TodoFit.Of(heights, over: 6, line: 10, room);

        // Assert
        await Assert.That(fit).IsEqualTo(new TodoFit(folded, height));
    }

    /// <summary>A list of 200 pixels, 150 with its finished steps folded, in <paramref name="room"/>.</summary>
    private static TodoScroll Scrolled(float room, params float[] by)
    {
        var scroll = new TodoScroll();
        scroll.Layout(all: 200, folded: 150, room, now: 0);
        foreach (float delta in by)
        {
            scroll.By(delta, now: 0, ms: 0);
            scroll.Layout(all: 200, folded: 150, room, now: 0);
        }
        return scroll;
    }

    [Test]
    [Arguments(100f, new[] { 30f }, 30f, false)]
    [Arguments(100f, new[] { 1000f }, 50f, false)]         // to the end and no further
    [Arguments(100f, new[] { 30f, -20f }, 10f, false)]
    [Arguments(100f, new[] { -10f }, 40f, true)]           // past the folded line: the steps are there, 50 more above
    [Arguments(100f, new[] { -1000f }, 0f, true)]
    [Arguments(100f, new[] { -1000f, 1000f }, 50f, false)] // back at the end they fold again
    [Arguments(170f, new[] { 10f }, 0f, false)]            // folded it fits: nothing below
    [Arguments(170f, new[] { -10f }, 20f, true)]
    public async Task Scrolling_stops_at_the_ends_and_unfolds_the_finished_steps(float room, float[] by, float offset, bool unfolded)
    {
        // Act
        var scroll = Scrolled(room, by);

        // Assert
        await Assert.That((scroll.Offset(0), scroll.Unfolded)).IsEqualTo((offset, unfolded));
    }

    [Test]
    public async Task A_list_that_gets_shorter_doesnt_stay_scrolled_past_its_end()
    {
        // Arrange
        var scroll = Scrolled(100, 50);

        // Act
        scroll.Layout(all: 120, folded: 120, room: 100, now: 0);
        float shorter = scroll.Offset(0);
        scroll.Layout(all: 80, folded: 80, room: 100, now: 0);

        // Assert
        await Assert.That((shorter, scroll.Offset(0), scroll.Needed)).IsEqualTo((20f, 0f, false));
    }

    [Test]
    public async Task Unfolding_is_told_once_so_the_rows_dont_glide()
    {
        // Arrange
        var scroll = Scrolled(100);

        // Act
        scroll.By(-10, now: 0, ms: 0);
        bool first = scroll.Layout(200, 150, 100, now: 0), second = scroll.Layout(200, 150, 100, now: 0);

        // Assert
        await Assert.That((first, second)).IsEqualTo((true, false));
    }

    [Test]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)] // its pane runs /bin/sh
    public async Task A_restart_that_keeps_the_shells_keeps_the_list_and_that_it_was_hidden()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var (pane, next) = (window.SplitActive(), window.SplitActive());
        pane.Run = new RunPane { Caller = window.Focused.Id, Todo = new TodoView(Parse(Release), DateTime.UnixEpoch), Pill = new RunPill { Parked = true } };

        pane.Run.Todo!.Reviewed.Add("ticked");

        // Act
        ErikTerm.App.Upgrade.HandoffRun.Of(pane)!.ApplyTo(next);

        // Assert
        await Assert.That(next.Run!.Todo!.List.Lines).IsEquivalentTo(pane.Run.Todo!.List.Lines);
        await Assert.That(next.Run.Todo.Reviewed).IsEquivalentTo(["ticked"]);
        await Assert.That((next.Run.Caller, next.Run.Pill.Parked, next.Label)).IsEqualTo((pane.Run.Caller, true, "Release 40"));
    }

    private const string ToLookAt = "# T\n- [ ] Push\n\n## For review\n- [ ] [Pull request 155](https://github.com/o/r/pull/155)\n- [?] Shots at http://localhost:5199/review/.\n- [x] Old one\n";

    [Test]
    public async Task A_review_section_counts_what_is_left_and_its_lines_have_links()
    {
        // Act
        var list = Parse(ToLookAt);

        // Assert
        var steps = list.Lines.Where(l => l.Review).ToList();
        await Assert.That(steps.Select(l => (l.Text, l.Link, l.State))).IsEquivalentTo(new (string, string?, TodoState)[]
        {
            ("Pull request 155", "https://github.com/o/r/pull/155", TodoState.Later), ("Shots at http://localhost:5199/review/.", "http://localhost:5199/review/", TodoState.Later), ("Old one", null, TodoState.Done),
        });
        await Assert.That((list.ToReview, list.Progress)).IsEqualTo((2, "0 of 1"));
        await Assert.That(list.ToText()).Contains("[ ] Pull request 155 (https://github.com/o/r/pull/155)");
        await Assert.That(steps.Select(TodoRenderer.Place)).IsEquivalentTo(["github.com", null, null]);
    }

    [Test]
    public async Task What_the_user_ticked_off_stays_so_until_the_item_changes()
    {
        // Arrange
        var view = new TodoView(Parse(ToLookAt), DateTime.UnixEpoch);

        // Act
        view.Tick(view.List.Lines[2], 1000, 0);
        int left = view.List.ToReview;
        view.Show(Parse(ToLookAt.Replace("[ ] Push", "[x] Push")), 1000, 0, DateTime.UnixEpoch);
        int still = view.List.ToReview;
        string[] told = [.. view.ReviewedTexts];
        view.Show(Parse(ToLookAt.Replace("pull/155", "pull/156")), 1000, 0, DateTime.UnixEpoch);

        // Assert
        await Assert.That((left, still, view.List.ToReview)).IsEqualTo((1, 1, 2));
        await Assert.That(told).IsEquivalentTo(["Pull request 155"]);
    }

    [Test]
    public async Task A_second_click_takes_the_tick_away_and_the_programs_own_ticks_stay()
    {
        // Arrange
        var view = new TodoView(Parse(ToLookAt), DateTime.UnixEpoch);

        // Act
        view.Tick(view.List.Lines[2], 1000, 0);
        view.Tick(view.List.Lines[2], 1000, 0);
        view.Tick(view.List.Lines[4], 1000, 0);
        view.Tick(view.List.Lines[0], 1000, 0);

        // Assert
        await Assert.That(view.List.Lines).IsEquivalentTo(Parse(ToLookAt).Lines);
    }

    [Test]
    [Arguments("https://a.b/c", "https://a.b/c")]
    [Arguments("shots/a b.png", "file:///work/shots/a%20b.png")]
    [Arguments("/tmp/x.md", "file:///tmp/x.md")]
    [Arguments("javascript:alert(1)", "file:///work/javascript:alert(1)")]
    [ExcludeOn(TUnit.Core.Enums.OS.Windows)]
    public async Task A_path_in_a_list_opens_from_the_callers_folder(string link, string target)
    {
        // Act
        string opened = ErikTerm.App.WindowFeatures.WindowTodos.Target(link, "/work");

        // Assert
        await Assert.That(opened).IsEqualTo(target);
    }

    [Test]
    [Arguments("r26: near tests", "r26", "near tests")]
    [Arguments("no name", "no name", null)]
    [Arguments("at 14:21", "at 14:21", null)]
    public async Task A_section_line_is_a_name_and_what_it_does(string text, string name, string? detail)
    {
        // Act
        var split = TodoRenderer.Split(text);

        // Assert
        await Assert.That(split).IsEqualTo((name, detail));
    }
}
