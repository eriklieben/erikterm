using System.Text;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Session;
using ErikTerm.App.Teammates;
using ErikTerm.App.Ui;
using ErikTerm.App.Upgrade;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>When a command pane closes by itself, and who may use it again (Panes/RunPane.cs).</summary>
public class RunPaneTests
{
    private const int Caller = 3;

    private static RunPane Run(bool keep = false, params string[] argv) => new() { Caller = Caller, Argv = argv, Keep = keep };

    [Test]
    public async Task It_closes_once_its_time_is_over()
    {
        // Arrange
        var run = Run();

        // Act
        bool first = run.CountDown(1000, 5000, inUse: false), early = run.CountDown(5999, 5000, inUse: false), due = run.CountDown(6000, 5000, inUse: false);

        // Assert
        await Assert.That((first, early, due)).IsEqualTo((false, false, true));
    }

    [Test]
    public async Task Using_it_stops_the_countdown_which_then_starts_again_from_the_full_time()
    {
        // Arrange
        var run = Run();
        run.CountDown(1000, 5000, inUse: false);

        // Act
        bool used = run.CountDown(9000, 5000, inUse: true);
        long? whileUsed = run.CloseAt;
        run.CountDown(10_000, 5000, inUse: false);

        // Assert
        await Assert.That(used).IsFalse();
        await Assert.That(whileUsed).IsNull();
        await Assert.That(run.CloseAt).IsEqualTo(15_000);
    }

    [Test]
    [Arguments("", 0, 5000L)]
    [Arguments("", 1, null)]
    [Arguments("", null, null)]
    [Arguments("run_close_after = 0", 0, 0L)]
    [Arguments("run_close_after = \"never\"", 0, null)]
    [Arguments("run_close_failed_after = 30", 0, 5000L)]
    [Arguments("run_close_failed_after = 30", 3, 30_000L)]
    [Arguments("run_close_failed_after = 30", null, 30_000L)]
    [Arguments("run_close_failed_after = \" Never\"", 1, null)]
    public async Task The_settings_say_how_long_it_stays_after_success_and_after_a_failure(string config, int? exitCode, long? expected)
    {
        // Arrange
        var parsed = SettingsLoader.Parse(config);

        // Act
        long? after = Run().CloseAfter(exitCode, parsed.Settings);

        // Assert
        await Assert.That(parsed.Diagnostics).IsEmpty();
        await Assert.That(after).IsEqualTo(expected);
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task A_kept_one_stays_whatever_the_settings_say(bool keep, bool pinned)
    {
        // Arrange
        var settings = new Settings { RunCloseAfterSeconds = 1, RunCloseFailedAfterSeconds = 1 };
        var run = Run(keep);
        run.Pinned = pinned;

        // Act
        long? success = run.CloseAfter(0, settings), failure = run.CloseAfter(1, settings);

        // Assert
        await Assert.That((success, failure)).IsEqualTo(((long?)null, (long?)null));
    }

    [Test]
    [Arguments("run_close_after = \"soon\"")]
    [Arguments("run_close_after = -1")]
    [Arguments("run_close_after = true")]
    public async Task A_time_that_is_none_is_reported_and_the_default_stays(string config)
    {
        // Act
        var parsed = SettingsLoader.Parse(config);

        // Assert
        await Assert.That(parsed.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(parsed.Settings.RunCloseAfterSeconds).IsEqualTo(5);
    }

    [Test]
    public async Task Only_its_own_caller_uses_it_again()
    {
        // Arrange
        var run = Run();
        var ofNobody = new RunPane();

        // Act
        bool same = run.IsFor(Caller), other = run.IsFor(4), outside = ofNobody.IsFor(null);

        // Assert
        await Assert.That((same, other, outside)).IsEqualTo((true, false, false));
    }

    [Test]
    public async Task A_kept_pane_or_one_whose_shell_got_input_is_not_used_again()
    {
        // Arrange
        var kept = Run();
        var typedInto = Run();
        var answered = Run();

        // Act
        kept.Pinned = true;
        typedInto.NoteInput(() => "bash");
        answered.NoteInput(() => "npm"); // an answer to the command itself

        // Assert
        await Assert.That((kept.IsFor(Caller), typedInto.IsFor(Caller), answered.IsFor(Caller))).IsEqualTo((false, false, true));
    }

    [Test]
    public async Task The_command_is_shown_quoted_and_on_one_line()
    {
        // Arrange
        var run = Run(false, "git", "commit", "-m", "two words\nand more");

        // Act
        string command = run.Command;

        // Assert
        await Assert.That(command).StartsWith("git commit -m ");
        await Assert.That(command).Contains("'two words");
        await Assert.That(command).DoesNotContain("\n");
    }

    [Test]
    [RunOn(TUnit.Core.Enums.OS.Linux | TUnit.Core.Enums.OS.MacOS)]
    public async Task The_program_is_looked_up_on_the_callers_path()
    {
        // Arrange: a directory with a file that can't be run, and one with the program.
        string dir = Directory.CreateTempSubdirectory("run-path").FullName;
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(dir, "a")).FullName, second = Directory.CreateDirectory(Path.Combine(dir, "b")).FullName;
            File.WriteAllText(Path.Combine(first, "tool"), "");
            string program = Path.Combine(second, "tool");
            File.WriteAllText(program, "");
#pragma warning disable CA1416 // not on Windows: RunOn
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserExecute);
#pragma warning restore CA1416

            // Act
            string found = RunProgram.Find("tool", first + ":" + second), given = RunProgram.Find("./tool", first), without = RunProgram.Find("tool", null);
            var missing = Assert.Throws<IOException>(() => RunProgram.Find("tool", first));

            // Assert
            await Assert.That((found, given, without)).IsEqualTo((program, "./tool", "tool"));
            await Assert.That(missing.Message).IsEqualTo("tool: no such program on the PATH");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>What a command pane's frame says, and what a narrow one leaves out (Rendering/RunFrame.cs). One pixel a character.</summary>
public class RunFrameTests
{
    private static float Measure(string s) => s.Length;
    private static string Ellipsize(string s, float w) => s.Length <= w ? s : s[..(int)(w - 1)] + "…";

    private static string Shown(RunLabel label, float room)
    {
        var (command, state) = label.Fit(room, Measure, Ellipsize);
        return command.Length > 0 ? command + RunLabel.Separator + state : state;
    }

    private static readonly RunLabel Running = new("pnpm test --watch", Ended: false, null, 48_000, null);
    private static readonly RunLabel Failed = new("pnpm test --watch", Ended: true, 1, 48_000, null);
    private static readonly RunLabel Done = new("pnpm test --watch", Ended: true, 0, 48_000, 4);

    [Test]
    public async Task A_wide_pane_shows_everything()
    {
        // Act
        string running = Shown(Running, 80), failed = Shown(Failed, 80), done = Shown(Done, 80);

        // Assert
        await Assert.That(running).IsEqualTo("pnpm test --watch · running · 48s");
        await Assert.That(failed).IsEqualTo("pnpm test --watch · exit 1 · 48s");
        await Assert.That(done).IsEqualTo("pnpm test --watch · exit 0 · 48s · closes in 4s");
    }

    [Test]
    [Arguments(30, "pnpm test --w… · running · 48s")]
    [Arguments(17, "pnpm test … · 48s")]
    [Arguments(13, "running · 48s")]
    [Arguments(4, "48s")]
    [Arguments(2, "")]
    public async Task A_narrow_pane_shortens_the_command_first_and_keeps_the_state(int room, string expected)
    {
        // Act
        string shown = Shown(Running, room);

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(room);
        await Assert.That(shown).IsEqualTo(expected);
    }

    [Test]
    public async Task The_status_is_the_last_thing_a_failed_pane_drops()
    {
        // Act
        string shown = Shown(Failed, 8);

        // Assert
        await Assert.That(shown).IsEqualTo("exit 1");
    }

    [Test]
    [Arguments(5000, 5)]
    [Arguments(4001, 5)]
    [Arguments(4000, 4)]
    [Arguments(1, 1)]
    [Arguments(-20, 1)]
    public async Task The_countdown_never_shows_zero(long ms, int seconds)
    {
        // Act
        int shown = RunLabel.SecondsLeft(ms);

        // Assert
        await Assert.That(shown).IsEqualTo(seconds);
    }

    [Test]
    public async Task The_last_line_uses_fewer_words_in_a_narrow_pane_and_offers_no_keep_when_kept()
    {
        // Act
        string Hints(bool pinned, float room, bool canMinimize = false) => string.Join(" · ", RunFrame.HintsFor(pinned, canMinimize, room, Measure).Select(h => h.Key + h.Words));
        string wide = Hints(false, 80), kept = Hints(true, 80), narrow = Hints(false, 35), tiny = Hints(false, 15), withStrip = Hints(false, 80, canMinimize: true), none = Hints(false, 5);

        // Assert
        await Assert.That(wide).IsEqualTo("Enter runs it again · Esc closes · K keeps it open");
        await Assert.That(kept).IsEqualTo("Enter runs it again · Esc closes");
        await Assert.That(narrow).IsEqualTo("Enter again · Esc close · K keep");
        await Assert.That(tiny).IsEqualTo("Enter · Esc · K");
        await Assert.That(withStrip).IsEqualTo("Enter runs it again · Esc closes · K keeps it open · M minimizes");
        await Assert.That(none).IsEqualTo("");
    }

    [Test]
    public async Task A_low_pane_gives_its_lines_to_the_terminal()
    {
        // Arrange
        var theme = new Theme();
        const int Cell = 20;

        // Act
        var tall = RunFrame.Room(new RectI(0, 0, 400, 400), theme, Cell);
        var low = RunFrame.Room(new RectI(0, 0, 400, 70), theme, Cell);
        var flat = RunFrame.Room(new RectI(0, 0, 400, 30), theme, Cell);

        // Assert
        await Assert.That(tall.Bottom).IsEqualTo(tall.Top);
        await Assert.That(low.Top).IsEqualTo(tall.Top);
        await Assert.That(low.Bottom).IsLessThan(low.Top);
        await Assert.That(flat.Top).IsEqualTo(flat.Bottom);
    }

    [Test]
    public async Task The_outer_rectangle_is_the_inner_one_with_its_room()
    {
        // Arrange
        var outer = new RectI(10, 20, 400, 300);
        var room = RunFrame.Room(outer, new Theme(), 20);

        // Act
        var inner = RunFrame.Inner(outer, room);
        var back = RunFrame.Outer(inner, room);

        // Assert
        await Assert.That(inner.H).IsEqualTo(300 - room.Top - room.Bottom);
        await Assert.That(back).IsEqualTo((RectF)outer);
    }
}

/// <summary>What is remembered of programs that ended (Panes/EndedPrograms.cs).</summary>
public class EndedProgramsTests
{
    private const int Caller = 1;

    private static Terminal Term(string text, int columns = 20, int rows = 4)
    {
        var t = new Terminal(columns, rows, 5000);
        t.Feed(Encoding.UTF8.GetBytes(text));
        return t;
    }

    private static EndedProgram RunOf(int pane, int caller = Caller, int program = 1) =>
        new(pane, program, 0, 10, Run: true, OpenedBy: caller) { Text = ClosedText.Of(Term("text")) };

    [Test]
    public async Task The_status_of_the_last_program_or_a_given_one_is_found()
    {
        // Arrange
        var ended = new EndedPrograms();
        ended.Add(new EndedProgram(7, 1, 1, 10));
        ended.Add(new EndedProgram(7, 2, 5, 10));

        // Act
        var last = ended.Find(7);
        var first = ended.Find(7, 1);
        var unknown = ended.Find(8);

        // Assert
        await Assert.That((last?.ExitCode, first?.ExitCode)).IsEqualTo((5, 1));
        await Assert.That(unknown).IsNull();
    }

    [Test]
    public async Task Only_so_many_programs_and_texts_of_a_caller_are_kept()
    {
        // Arrange
        var ended = new EndedPrograms();
        ended.Add(RunOf(500, caller: 2));

        // Act
        for (int pane = 10; pane < 10 + EndedPrograms.MaxTextsPerCaller + 1; pane++) ended.Add(RunOf(pane));
        var oldest = ended.Find(10);
        var next = ended.Find(11);
        var ofOther = ended.Find(500);
        for (int pane = 100; pane < 100 + EndedPrograms.MaxPrograms; pane++) ended.Add(new EndedProgram(pane, 1, 0, 1));

        // Assert
        await Assert.That(oldest).IsNotNull();
        await Assert.That(oldest!.Text).IsNull();
        await Assert.That(next!.Text).IsNotNull();
        await Assert.That(ofOther!.Text).IsNotNull();
        await Assert.That(ended.Find(11)).IsNull();
    }

    [Test]
    public async Task The_runs_of_a_pane_are_forgotten_when_it_closes()
    {
        // Arrange
        var ended = new EndedPrograms();
        ended.Add(RunOf(7));
        ended.Add(RunOf(8, caller: 2));
        ended.Add(new EndedProgram(Caller, 1, 0, 10));

        // Act
        ended.PaneClosed(Caller, lastProgram: 1);

        // Assert
        await Assert.That(ended.Find(7)).IsNull();
        await Assert.That(ended.Find(8)).IsNotNull();
        await Assert.That(ended.Find(Caller)).IsNotNull(); // its own status can still be asked
    }

    [Test]
    public async Task An_old_status_is_not_that_of_a_program_the_close_cut_off()
    {
        // Arrange
        var ended = new EndedPrograms();
        ended.Add(new EndedProgram(7, 1, 0, 10));

        // Act
        ended.PaneClosed(7, lastProgram: 2);

        // Assert
        await Assert.That(ended.Find(7)).IsNull();
    }

    [Test]
    public async Task The_kept_text_reads_like_the_live_pane_and_is_bounded()
    {
        // Arrange
        var small = Term("one\r\ntwo\r\nthree\r\nfour\r\nfive");
        var big = Term(string.Concat(Enumerable.Range(0, 3000).Select(i => $"line {i}\r\n")));

        // Act
        var kept = ClosedText.Of(small);
        string screen = kept.Text(null, null), above = kept.Text(-1, 0);
        string all = ClosedText.Of(big).Text(-5000, null);

        // Assert
        await Assert.That(screen).IsEqualTo("two\nthree\nfour\nfive\n");
        await Assert.That(above).IsEqualTo("one\ntwo\n");
        await Assert.That(all.Split('\n').Length).IsLessThanOrEqualTo(ClosedText.MaxRows + 1);
        await Assert.That(all).Contains("line 2999");
    }

    [Test]
    public async Task Text_is_found_across_wrapped_rows()
    {
        // Arrange
        var kept = ClosedText.Of(Term("0123456789 the server is ready in 412 ms"));

        // Act
        string? line = kept.Find("server is ready in"), none = kept.Find("READY");

        // Assert
        await Assert.That(line).IsEqualTo("0123456789 the server is ready in 412 ms");
        await Assert.That(none).IsNull();
    }
}

/// <summary>`erikterm cli run` in a window without a screen (WindowFeatures/WindowRuns.cs): the pane it takes and where it opens one.</summary>
[RunOn(TUnit.Core.Enums.OS.Linux | TUnit.Core.Enums.OS.MacOS)]
public class WindowRunsTests
{
    private static readonly IpcResponse Split = new() { Ok = true, PaneId = 99 };

    private static IpcRequest Request(Pane caller) => new() { Command = "run", Argv = ["/bin/true"], PaneId = caller.Id, FromPaneId = caller.Id };

    private static (IpcResponse Response, bool SplitAsked) Run(FakeFeatureWindow window, IpcRequest r, Action<RunPane>? started = null)
    {
        bool asked = false;
        var pills = new WindowTeammates<Pane>(window).Runs;
        var response = new WindowRuns(window, window, new IpcTargets(window), pills).Run(r, (_, run) =>
        {
            asked = true;
            started?.Invoke(run);
            return Split;
        });
        return (response, asked);
    }

    /// <summary>A command pane of <paramref name="caller"/> next to it, its program ended unless <paramref name="running"/>.</summary>
    private static Pane CommandPane(FakeFeatureWindow window, Pane caller, bool running = false)
    {
        var pane = window.SplitActive();
        (pane.Run, pane.Held, pane.OpenedBy) = (RunPane.For(Request(caller)), !running, caller.Id);
        return pane;
    }

    [Test]
    public async Task The_callers_ended_pane_is_used_again_and_still_belongs_to_it()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var pane = CommandPane(window, caller);

        // Act
        var (response, split) = Run(window, Request(caller));

        // Assert
        await Assert.That(split).IsFalse();
        await Assert.That(response.PaneId).IsEqualTo(pane.Id);
        await Assert.That(response.Program).IsEqualTo(pane.ProgramNumber);
        await Assert.That(pane.OpenedBy).IsEqualTo(caller.Id);
        await Assert.That(window.Focused).IsEqualTo(caller);
    }

    [Test]
    [Arguments("running")]
    [Arguments("new-pane")]
    [Arguments("other caller")]
    [Arguments("from outside")]
    [Arguments("kept")]
    [Arguments("not a run")]
    public async Task Any_other_pane_is_left_alone(string why)
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var pane = CommandPane(window, caller, running: why == "running");
        var r = Request(caller);
        switch (why)
        {
            case "new-pane": r.NewPane = true; break;
            case "other caller": r.FromPaneId = caller.Id + 1000; break;
            case "from outside": r.FromPaneId = null; break;
            case "kept": pane.Run!.Pinned = true; break;
            case "not a run": pane.Run = null; break;
        }

        // Act
        var (_, split) = Run(window, r);

        // Assert
        await Assert.That(split).IsTrue();
        await Assert.That(window.RunsInPanes).IsEmpty();
        await Assert.That(r.NoFocus).IsTrue();
    }

    [Test]
    public async Task Without_a_side_it_opens_where_both_halves_stay_readable()
    {
        // Arrange: 80 columns are too few for two halves of 60, so it goes below.
        using var window = new FakeFeatureWindow();
        var r = Request(window.Focused);

        // Act
        Run(window, r);

        // Assert
        await Assert.That(r.Direction).IsEqualTo("Down");
        await Assert.That(r.PaneId).IsEqualTo(window.Focused.Id);
    }

    [Test]
    public async Task One_next_to_one_that_still_runs_starts_as_a_pill()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var server = CommandPane(window, caller, running: true);
        bool parked = false, byItself = true;

        // Act
        Run(window, Request(caller), run => parked = run.Pill.Parked);
        server.Run = null;
        Run(window, Request(caller), run => byItself = run.Pill.Parked);

        // Assert
        await Assert.That(parked).IsTrue();
        await Assert.That(server.LayoutHidden).IsFalse();
        await Assert.That(byItself).IsFalse();
    }

    [Test]
    public async Task With_a_side_it_takes_the_screen_unless_the_user_is_in_the_other_one()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var server = CommandPane(window, caller, running: true);
        var (first, second) = (Request(caller), Request(caller));
        first.Direction = second.Direction = "Right";
        bool? whileFocused = null, otherwise = null;

        // Act
        window.Focus(server);
        Run(window, first, run => whileFocused = run.Pill.Parked);
        bool serverStayed = !server.LayoutHidden;
        window.Focus(caller);
        Run(window, second, run => otherwise = run.Pill.Parked);

        // Assert
        await Assert.That((whileFocused, serverStayed)).IsEqualTo((true, true));
        await Assert.That((otherwise, server.LayoutHidden)).IsEqualTo((false, true));
    }

    [Test]
    public async Task When_it_cannot_start_the_one_shown_stays()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var server = CommandPane(window, caller, running: true);
        var r = Request(caller);
        r.Direction = "Right";

        // Act
        Assert.Throws<IOException>(() => Run(window, r, _ => throw new IOException("no")));

        // Assert
        await Assert.That(server.LayoutHidden).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_pill_used_again_opens_unless_the_user_minimized_it(bool byUser)
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var pane = CommandPane(window, caller);
        pane.Run!.Pill.Parked = true;
        caller.RunsMinimized = byUser;

        // Act
        var (response, split) = Run(window, Request(caller));

        // Assert
        await Assert.That((response.PaneId, split)).IsEqualTo((pane.Id, false));
        await Assert.That(pane.LayoutHidden).IsEqualTo(byUser);
        await Assert.That(window.Focused).IsEqualTo(caller);
    }

    [Test]
    public async Task The_pane_on_screen_is_used_again_before_a_pill()
    {
        // Arrange: the pill ended last.
        using var window = new FakeFeatureWindow();
        var caller = window.Focused;
        var shown = CommandPane(window, caller);
        var pill = CommandPane(window, caller);
        pill.Run!.Pill.Parked = true;
        (shown.ProgramEndedAt, pill.ProgramEndedAt) = (1000, 2000);

        // Act
        var (response, _) = Run(window, Request(caller));

        // Assert
        await Assert.That(response.PaneId).IsEqualTo(shown.Id);
    }

    [Test]
    public async Task A_program_or_directory_that_is_not_there_is_an_error_before_a_pane_opens()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var missing = Request(window.Focused);
        (missing.Argv, missing.SearchPath) = (["no-such-program"], "/usr/bin");
        var nowhere = Request(window.Focused);
        nowhere.Cwd = "/no/such/directory";

        // Act
        var program = Assert.Throws<IOException>(() => Run(window, missing));
        var directory = Assert.Throws<ErikTerm.App.IpcException>(() => Run(window, nowhere));

        // Assert
        await Assert.That(program.Message).Contains("no-such-program");
        await Assert.That(directory.Message).Contains("/no/such/directory");
    }

    [Test]
    public async Task A_hand_over_keeps_the_command_pane()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var pane = CommandPane(window, window.Focused);
        (pane.LaunchArgv, pane.ProgramStartedAt, pane.ProgramEndedAt) = (pane.Run!.Argv, 1000, 4000);
        pane.Run.Pill.Parked = true;
        var after = window.NewPane();
        after.LaunchArgv = pane.LaunchArgv;

        // Act
        HandoffRun.Of(pane)!.ApplyTo(after);
        var ordinary = HandoffRun.Of(window.Focused);

        // Assert
        await Assert.That(after.Run!.IsFor(window.Focused.Id)).IsTrue();
        await Assert.That(after.Run.Command).IsEqualTo("/bin/true");
        await Assert.That(after.ProgramMs(9000)).IsEqualTo(3000);
        await Assert.That(after.LayoutHidden).IsTrue();
        await Assert.That(ordinary).IsNull();
    }
}
