using System.Text;
using System.Text.Json;
using ErikTerm.App.Recording;
using ErikTerm.Core;
using ErikTerm.Ui.Recording;

namespace ErikTerm.Tests;

/// <summary>Writing a pane's recording: the asciicast v2 header and event lines, as the recorder's thread writes them.</summary>
public class CastRecorderTests
{
    private static readonly CastHeader Header = new()
    {
        Width = 80, Height = 24, Timestamp = 1_700_000_000, Title = "make test",
        Env = new Dictionary<string, string> { ["TERM"] = "xterm-erikterm", ["SHELL"] = "/bin/zsh" },
    };

    /// <summary>A recorder on a memory stream with a clock in milliseconds the test moves.</summary>
    private sealed class Rig
    {
        public long Ms;
        public readonly MemoryStream Stream = new();
        public readonly CastRecorder Recorder;

        public Rig(CastRecorderOptions? options = null, CastHeader? header = null) =>
            Recorder = new CastRecorder(Stream, header ?? Header, options, clock: () => Ms, ticksPerSecond: 1000);

        /// <summary>Stops the recording and returns the file's lines.</summary>
        public async Task<string[]> FinishAsync()
        {
            var result = await Recorder.StopAsync();
            if (result.Error is not null) throw new InvalidOperationException(result.Error);
            return Encoding.UTF8.GetString(Stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    private static (double Time, string Code, string Data) Event(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var a = doc.RootElement;
        return (a[0].GetDouble(), a[1].GetString()!, a[2].GetString()!);
    }

    [Test]
    public async Task The_header_is_asciicast_v2_with_size_time_title_and_env()
    {
        // Arrange
        var rig = new Rig(new CastRecorderOptions { IdleTimeLimit = 2 });

        // Act
        var lines = await rig.FinishAsync();

        // Assert
        using var doc = JsonDocument.Parse(lines[0]);
        var h = doc.RootElement;
        await Assert.That(h.GetProperty("version").GetInt32()).IsEqualTo(2);
        await Assert.That(h.GetProperty("width").GetInt32()).IsEqualTo(80);
        await Assert.That(h.GetProperty("height").GetInt32()).IsEqualTo(24);
        await Assert.That(h.GetProperty("timestamp").GetInt64()).IsEqualTo(1_700_000_000);
        await Assert.That(h.GetProperty("idle_time_limit").GetDouble()).IsEqualTo(2);
        await Assert.That(h.GetProperty("title").GetString()).IsEqualTo("make test");
        await Assert.That(h.GetProperty("env").GetProperty("TERM").GetString()).IsEqualTo("xterm-erikterm");
        await Assert.That(h.GetProperty("env").GetProperty("SHELL").GetString()).IsEqualTo("/bin/zsh");
        await Assert.That(lines).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Output_becomes_timed_o_events()
    {
        // Arrange
        var rig = new Rig();

        // Act
        rig.Ms = 250;
        rig.Recorder.Output("hello\r\n"u8);
        rig.Ms = 1500;
        rig.Recorder.Output("world"u8);
        var lines = await rig.FinishAsync();

        // Assert
        await Assert.That(lines).Count().IsEqualTo(3);
        await Assert.That(Event(lines[1])).IsEqualTo((0.25, "o", "hello\r\n"));
        await Assert.That(Event(lines[2])).IsEqualTo((1.5, "o", "world"));
        await Assert.That(lines[1]).IsEqualTo("""[0.25,"o","hello\r\n"]""");
    }

    [Test]
    public async Task Control_characters_are_escaped_and_the_line_stays_one_line()
    {
        // Arrange
        var rig = new Rig();

        // Act
        rig.Recorder.Output("\e[31mred\e[0m\t\"q\"\\\a\0"u8);
        var lines = await rig.FinishAsync();

        // Assert: every control character as \u escape, quotes and backslashes escaped, one JSON line.
        await Assert.That(lines).Count().IsEqualTo(2);
        await Assert.That(lines[1]).DoesNotContain("\e");
        await Assert.That(lines[1]).Contains("\\u001B[31m");
        await Assert.That(Event(lines[1]).Data).IsEqualTo("\e[31mred\e[0m\t\"q\"\\\a\0");
    }

    [Test]
    public async Task A_character_split_between_two_chunks_is_written_whole()
    {
        // Arrange: "é" is C3 A9, "😀" is F0 9F 98 80: both cut in the middle.
        var rig = new Rig();
        byte[] bytes = Encoding.UTF8.GetBytes("café \U0001F600!");
        int cut1 = 4, cut2 = 8; // after C3, and inside the emoji

        // Act
        rig.Recorder.Output(bytes.AsSpan(0, cut1));
        rig.Ms = 10;
        rig.Recorder.Output(bytes.AsSpan(cut1, cut2 - cut1));
        rig.Ms = 20;
        rig.Recorder.Output(bytes.AsSpan(cut2));
        var lines = await rig.FinishAsync();

        // Assert: no replacement characters, and the text comes back exactly.
        string all = string.Concat(lines.Skip(1).Select(l => Event(l).Data));
        await Assert.That(all).IsEqualTo("café \U0001F600!");
        await Assert.That(all).DoesNotContain("�");
    }

    [Test]
    public async Task Invalid_utf8_becomes_replacement_characters_not_broken_json()
    {
        // Arrange
        var rig = new Rig();

        // Act: a stray continuation byte, an overlong form, and a sequence cut off by the end of the recording.
        rig.Recorder.Output([(byte)'a', 0x80, (byte)'b', 0xC0, 0xAF, (byte)'c', 0xE2, 0x82]);
        var lines = await rig.FinishAsync();

        // Assert
        string all = string.Concat(lines.Skip(1).Select(l => Event(l).Data));
        await Assert.That(all.Replace("�", "")).IsEqualTo("abc");
        await Assert.That(all.Count(c => c == '�')).IsGreaterThanOrEqualTo(3);
    }

    [Test]
    public async Task Resizes_become_r_events()
    {
        // Arrange
        var rig = new Rig();

        // Act
        rig.Ms = 500;
        rig.Recorder.Resize(100, 30);
        var lines = await rig.FinishAsync();

        // Assert
        await Assert.That(Event(lines[1])).IsEqualTo((0.5, "r", "100x30"));
    }

    [Test]
    public async Task Long_pauses_are_cut_to_the_idle_limit()
    {
        // Arrange
        var rig = new Rig(new CastRecorderOptions { IdleTimeLimit = 2 });

        // Act: a 10 s pause, then a short one.
        rig.Ms = 1000;
        rig.Recorder.Output("a"u8);
        rig.Ms = 11_000;
        rig.Recorder.Output("b"u8);
        rig.Ms = 11_500;
        rig.Recorder.Output("c"u8);
        var lines = await rig.FinishAsync();

        // Assert: 1, then 1 + 2 (cut), then 3 + 0.5.
        await Assert.That(lines.Skip(1).Select(l => Event(l).Time).ToArray()).IsEquivalentTo(new[] { 1.0, 3.0, 3.5 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Input_is_left_out_unless_the_setting_asks_for_it()
    {
        // Arrange
        var off = new Rig();
        var on = new Rig(new CastRecorderOptions { RecordInput = true });

        // Act
        off.Recorder.Input("secret\r"u8);
        on.Recorder.Input("ls\r"u8);
        var offLines = await off.FinishAsync();
        var onLines = await on.FinishAsync();

        // Assert
        await Assert.That(offLines).Count().IsEqualTo(1);
        await Assert.That(Event(onLines[1])).IsEqualTo((0.0, "i", "ls\r"));
    }

    [Test]
    public async Task When_the_queue_is_full_output_is_dropped_and_marked_not_waited_for()
    {
        // Arrange: room for 4 bytes, so no chunk of 10 fits.
        var rig = new Rig(new CastRecorderOptions { MaxQueuedBytes = 4 });

        // Act
        for (int i = 0; i < 2000; i++) rig.Recorder.Output("0123456789"u8);
        var result = await rig.Recorder.StopAsync();
        var lines = Encoding.UTF8.GetString(rig.Stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Assert: nothing blocked, the dropped bytes are counted and a marker says where.
        await Assert.That(result.DroppedBytes).IsGreaterThan(0);
        await Assert.That(lines.Skip(1).Any(l => Event(l).Code == "m" && Event(l).Data.Contains("dropped"))).IsTrue();
        await Assert.That(result.DroppedBytes).IsEqualTo(20_000);
        await Assert.That(lines.Count(l => l.StartsWith('['))).IsEqualTo(1); // one marker for the whole gap
    }

    [Test]
    public async Task Nothing_is_taken_after_stop()
    {
        // Arrange
        var rig = new Rig();
        rig.Recorder.Output("before"u8);

        // Act
        var lines = await rig.FinishAsync();
        rig.Recorder.Output("after"u8);

        // Assert
        await Assert.That(lines).Count().IsEqualTo(2);
        await Assert.That(rig.Recorder.Stopped).IsTrue();
    }

    [Test]
    public async Task A_recording_file_parses_back_with_its_output()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-cast").FullName;
        string path = Path.Combine(dir, "a.cast");
        try
        {
            var recorder = CastRecorder.Create(path, Header, new CastRecorderOptions { IdleTimeLimit = 2 });

            // Act
            recorder.Output("$ echo hi\r\nhi\r\n"u8);
            recorder.Resize(120, 40);
            var result = recorder.Stop();
            var cast = CastFile.Load(path);

            // Assert
            await Assert.That(result).IsNotNull();
            await Assert.That(result!.Path).IsEqualTo(path);
            await Assert.That(cast.Header.Width).IsEqualTo(80);
            await Assert.That(cast.Header.IdleTimeLimit).IsEqualTo(2.0);
            await Assert.That(cast.Events.Where(e => e.Code == "o").Select(e => e.Data).ToArray()).IsEquivalentTo(new[] { "$ echo hi\r\nhi\r\n" }, CollectionOrdering.Matching);
            await Assert.That(cast.Events.Any(e => e is { Code: "r", Data: "120x40" })).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Create_never_overwrites_an_existing_file()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-cast").FullName;
        string path = Path.Combine(dir, "taken.cast");
        File.WriteAllText(path, "keep");
        try
        {
            // Act / Assert
            await Assert.That(() => CastRecorder.Create(path, Header)).Throws<IOException>();
            await Assert.That(File.ReadAllText(path)).IsEqualTo("keep");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Times_are_written_with_at_most_microseconds()
    {
        // Act / Assert
        await Assert.That(Asciicast.FormatTime(1.25)).IsEqualTo("1.25");
        await Assert.That(Asciicast.FormatTime(0.1234567)).IsEqualTo("0.123457");
        await Assert.That(Asciicast.FormatTime(3)).IsEqualTo("3");
        await Assert.That(Asciicast.FormatTime(-1)).IsEqualTo("0");
    }

    [Test]
    public async Task A_title_with_a_broken_surrogate_still_writes_a_header()
    {
        // Arrange
        var header = Header with { Title = "bad \uD800 title" };

        // Act
        var line = Encoding.UTF8.GetString(Asciicast.HeaderLine(header));

        // Assert
        using var doc = JsonDocument.Parse(line);
        await Assert.That(doc.RootElement.GetProperty("title").GetString()).IsEqualTo("bad � title");
    }

    [Test]
    public async Task The_screen_snapshot_redraws_text_colours_and_the_cursor()
    {
        // Arrange
        var term = new Terminal(20, 3);
        term.Feed("one\r\n\e[31mtwo\e[0m"u8);

        // Act
        string snapshot = WindowRecording.ScreenSnapshot(term);
        var replay = new Terminal(20, 3);
        replay.Feed(Encoding.UTF8.GetBytes(snapshot));

        // Assert: the same text in the same places, the cursor after "two".
        await Assert.That(replay.GetText(replay.ScreenTopLine, 0, replay.ScreenTopLine + 2, 19).TrimEnd('\n', ' ')).IsEqualTo(term.GetText(term.ScreenTopLine, 0, term.ScreenTopLine + 2, 19).TrimEnd('\n', ' '));
        await Assert.That((replay.CursorX, replay.CursorY)).IsEqualTo((3, 1));
        await Assert.That(snapshot).Contains("31");
    }
}

/// <summary><c>erikterm play</c> is a command of its own, like <c>review</c>.</summary>
public class PlayEntryTests
{
    [Test]
    public async Task Play_is_its_own_entry()
    {
        // Act
        var entry = ErikTerm.App.EntryCommand.Classify(["play", "demo.cast"], invokedAsTmux: false, "--erikterm-pty-exec");

        // Assert
        await Assert.That(entry).IsEqualTo(ErikTerm.App.EntryKind.Play);
    }
}

/// <summary>Reading recordings: erikterm's and asciinema's v2, the versions it refuses, and broken files.</summary>
public class CastFileTests
{
    private const string Valid = """
        {"version": 2, "width": 100, "height": 30, "timestamp": 1504467315, "idle_time_limit": 1.5, "title": "Demo", "env": {"TERM": "xterm-256color", "SHELL": "/bin/zsh"}}
        [0.248848, "o", "\u001b[1;31mHello \u001b[32mWorld!\u001b[0m\n"]
        [1.001376, "o", "That was ok\rThis is better."]
        [1.5, "r", "80x24"]
        [2.143733, "i", "x"]
        [3.0, "m", "chapter"]

        """;

    [Test]
    public async Task An_asciinema_v2_recording_reads_with_its_header_and_events()
    {
        // Act
        var cast = CastFile.Parse(Valid);

        // Assert
        await Assert.That(cast.Header.Width).IsEqualTo(100);
        await Assert.That(cast.Header.Height).IsEqualTo(30);
        await Assert.That(cast.Header.IdleTimeLimit).IsEqualTo(1.5);
        await Assert.That(cast.Header.Title).IsEqualTo("Demo");
        await Assert.That(cast.Header.Env["TERM"]).IsEqualTo("xterm-256color");
        await Assert.That(cast.Events).Count().IsEqualTo(5);
        await Assert.That(cast.Events[0]).IsEqualTo(new CastEvent(0.248848, "o", "\e[1;31mHello \e[32mWorld!\e[0m\n"));
        await Assert.That(cast.Truncated).IsFalse();
    }

    [Test]
    public async Task A_v1_recording_is_refused_with_how_to_convert_it()
    {
        // Arrange: asciicast v1 is one JSON document over several lines.
        const string v1 = """
            {
              "version": 1,
              "width": 80,
              "height": 24,
              "duration": 1.5,
              "stdout": [[0.5, "hi"]]
            }
            """;

        // Act / Assert
        var ex = await Assert.That(() => CastFile.Parse(v1)).Throws<CastFormatException>();
        await Assert.That(ex!.Message).Contains("v1");
        await Assert.That(ex.Message).Contains("convert");
    }

    [Test]
    public async Task A_v3_recording_is_refused()
    {
        // Arrange
        const string v3 = "{\"version\": 3, \"term\": {\"cols\": 80, \"rows\": 24}}\n[0.5, \"o\", \"hi\"]\n";

        // Act / Assert
        var ex = await Assert.That(() => CastFile.Parse(v3)).Throws<CastFormatException>();
        await Assert.That(ex!.Message).Contains("v3");
    }

    [Test]
    [Arguments("")]
    [Arguments("hello there\n")]
    [Arguments("[1, \"o\", \"x\"]\n")]
    [Arguments("{\"width\": 80, \"height\": 24}\n")]
    [Arguments("{\"version\": 2, \"height\": 24}\n")]
    [Arguments("{\"version\": 2, \"width\": 0, \"height\": 24}\n")]
    public async Task Files_that_arent_recordings_fail_clearly(string text)
    {
        // Act / Assert
        var ex = await Assert.That(() => CastFile.Parse(text)).Throws<CastFormatException>();
        await Assert.That(ex!.Message.Length).IsGreaterThan(10);
    }

    [Test]
    [Arguments("not json")]
    [Arguments("{\"a\": 1}")]
    [Arguments("[1, \"o\"]")]
    [Arguments("[\"1\", \"o\", \"x\"]")]
    [Arguments("[-1, \"o\", \"x\"]")]
    [Arguments("[1, \"o\", 5]")]
    public async Task A_broken_event_line_names_its_line_number(string line)
    {
        // Arrange
        string text = "{\"version\": 2, \"width\": 80, \"height\": 24}\n[0.1, \"o\", \"ok\"]\n" + line + "\n[0.3, \"o\", \"more\"]\n";

        // Act / Assert
        var ex = await Assert.That(() => CastFile.Parse(text)).Throws<CastFormatException>();
        await Assert.That(ex!.Message).StartsWith("line 3:");
    }

    [Test]
    public async Task A_last_line_cut_off_half_way_is_left_out()
    {
        // Arrange: a recording that stopped while writing.
        const string text = "{\"version\": 2, \"width\": 80, \"height\": 24}\n[0.1, \"o\", \"ok\"]\n[0.2, \"o\", \"cut of";

        // Act
        var cast = CastFile.Parse(text);

        // Assert
        await Assert.That(cast.Events).Count().IsEqualTo(1);
        await Assert.That(cast.Truncated).IsTrue();
    }

    [Test]
    public async Task Events_out_of_order_keep_the_files_order()
    {
        // Arrange
        const string text = "{\"version\": 2, \"width\": 80, \"height\": 24}\n[2, \"o\", \"a\"]\n[1, \"o\", \"b\"]\n";

        // Act
        var cast = CastFile.Parse(text);

        // Assert
        await Assert.That(cast.Events.Select(e => e.Time).ToArray()).IsEquivalentTo(new[] { 2.0, 2.0 }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Windows_line_endings_and_a_bom_are_fine()
    {
        // Arrange
        const string text = "﻿{\"version\": 2, \"width\": 80, \"height\": 24}\r\n[0.5, \"o\", \"hi\"]\r\n";

        // Act
        var cast = CastFile.Parse(text);

        // Assert
        await Assert.That(cast.Events.Single().Data).IsEqualTo("hi");
    }
}

/// <summary>The player's position, speed, pause and seeking, as pure logic.</summary>
public class CastPlaybackTests
{
    private static CastEvent O(double t, string data) => new(t, "o", data);

    private static string Written(CastPlayback p, PlaybackStep step) =>
        (step.Reset ? "<reset>" : "") + string.Concat(Enumerable.Range(step.From, step.To - step.From).Select(p.Output));

    [Test]
    public async Task Output_comes_out_when_its_time_has_come()
    {
        // Arrange
        var p = new CastPlayback([O(0, "a"), O(1, "b"), O(2.5, "c")], null);

        // Act
        string first = Written(p, p.Advance(0));
        string second = Written(p, p.Advance(0.9));
        string third = Written(p, p.Advance(0.2));
        string fourth = Written(p, p.Advance(5));

        // Assert
        await Assert.That((first, second, third, fourth)).IsEqualTo(("a", "", "b", "c"));
        await Assert.That(p.Ended).IsTrue();
        await Assert.That(p.Position).IsEqualTo(2.5);
    }

    [Test]
    public async Task Only_output_events_are_played_but_every_event_counts_for_time()
    {
        // Arrange: an input event and a resize between outputs.
        var p = new CastPlayback([O(1, "a"), new CastEvent(2, "i", "x"), new CastEvent(3, "r", "80x24"), O(4, "b")], null);

        // Act / Assert
        await Assert.That(p.Count).IsEqualTo(2);
        await Assert.That(p.Duration).IsEqualTo(4);
    }

    [Test]
    public async Task Pauses_longer_than_the_idle_limit_play_as_the_limit()
    {
        // Arrange
        var p = new CastPlayback([O(1, "a"), O(31, "b"), O(32, "c")], idleTimeLimit: 2);

        // Act / Assert: 1, 1 + 2, 3 + 1.
        await Assert.That(new[] { p.TimeOf(0), p.TimeOf(1), p.TimeOf(2) }).IsEquivalentTo(new[] { 1.0, 3.0, 4.0 }, CollectionOrdering.Matching);
        await Assert.That(p.Duration).IsEqualTo(4);
    }

    [Test]
    public async Task Speed_scales_the_time_and_steps_through_the_speeds()
    {
        // Arrange
        var p = new CastPlayback([O(2, "a")], null);

        // Act
        p.Faster(); // 1.5
        p.Faster(); // 2
        string early = Written(p, p.Advance(0.9));
        string due = Written(p, p.Advance(0.1));

        // Assert
        await Assert.That(p.Speed).IsEqualTo(2);
        await Assert.That((early, due)).IsEqualTo(("", "a"));
    }

    [Test]
    public async Task Speed_stays_within_its_range()
    {
        // Arrange
        var p = new CastPlayback([O(1, "a")], null);

        // Act
        for (int i = 0; i < 20; i++) p.Slower();
        double slowest = p.Speed;
        for (int i = 0; i < 20; i++) p.Faster();

        // Assert
        await Assert.That(slowest).IsEqualTo(CastPlayback.Speeds[0]);
        await Assert.That(p.Speed).IsEqualTo(CastPlayback.Speeds[^1]);
    }

    [Test]
    public async Task Paused_time_does_not_move()
    {
        // Arrange
        var p = new CastPlayback([O(1, "a")], null);

        // Act
        p.TogglePause();
        string whilePaused = Written(p, p.Advance(10));
        var due = p.SecondsUntilNext;
        p.TogglePause();
        string after = Written(p, p.Advance(1));

        // Assert
        await Assert.That((whilePaused, after)).IsEqualTo(("", "a"));
        await Assert.That(due).IsNull();
    }

    [Test]
    public async Task Seeking_forward_writes_the_skipped_output_at_once()
    {
        // Arrange
        var p = new CastPlayback([O(0, "a"), O(3, "b"), O(6, "c"), O(9, "d")], null);
        p.Advance(0);

        // Act
        var step = p.Seek(5);

        // Assert
        await Assert.That(Written(p, step)).IsEqualTo("b");
        await Assert.That(p.Position).IsEqualTo(5);
    }

    [Test]
    public async Task Seeking_back_resets_and_replays_from_the_start()
    {
        // Arrange
        var p = new CastPlayback([O(0, "a"), O(3, "b"), O(6, "c"), O(9, "d")], null);
        p.Advance(8);

        // Act
        var step = p.Seek(-5);

        // Assert: everything up to 3 s again, after a reset.
        await Assert.That(Written(p, step)).IsEqualTo("<reset>ab");
        await Assert.That(p.Position).IsEqualTo(3);
        await Assert.That(Written(p, p.Advance(3))).IsEqualTo("c");
    }

    [Test]
    public async Task Seeking_is_clamped_to_the_recording()
    {
        // Arrange
        var p = new CastPlayback([O(1, "a"), O(2, "b")], null);

        // Act
        string forward = Written(p, p.Seek(100));
        double end = p.Position;
        string back = Written(p, p.Seek(-100));

        // Assert
        await Assert.That((forward, end)).IsEqualTo(("ab", 2.0));
        await Assert.That(back).IsEqualTo("<reset>");
        await Assert.That(p.Position).IsEqualTo(0);
    }

    [Test]
    public async Task The_wait_until_the_next_event_follows_the_speed()
    {
        // Arrange
        var p = new CastPlayback([O(0, "a"), O(4, "b")], null);
        p.Advance(1);

        // Act
        double atNormal = p.SecondsUntilNext!.Value;
        p.Faster();
        p.Faster(); // 2×
        double atDouble = p.SecondsUntilNext!.Value;

        // Assert
        await Assert.That(atNormal).IsEqualTo(3);
        await Assert.That(atDouble).IsEqualTo(1.5);
    }

    [Test]
    public async Task An_empty_recording_has_ended_at_once()
    {
        // Act
        var p = new CastPlayback([], null);

        // Assert
        await Assert.That(p.Ended).IsTrue();
        await Assert.That(p.SecondsUntilNext).IsNull();
        await Assert.That(p.Advance(1).IsEmpty).IsTrue();
    }

    [Test]
    public async Task The_title_says_where_how_fast_and_about_the_size()
    {
        // Arrange
        var p = new CastPlayback([O(0, "a"), O(125, "b")], null);
        p.Advance(42);
        p.Faster();
        p.Faster();
        p.TogglePause();

        // Act
        string title = PlayerTitle.Format("demo", p, PlayerTitle.SizeNote(120, 40, 80, 24));

        // Assert
        await Assert.That(title).IsEqualTo("⏸ demo · 0:42 / 2:05 · 2× · recorded at 120×40, pane is 80×24");
        await Assert.That(PlayerTitle.SizeNote(80, 24, 80, 24)).IsNull();
        await Assert.That(PlayerTitle.Clock(3723)).IsEqualTo("1:02:03");
    }
}

/// <summary>The player's keys, also when the recording switched the terminal's key encodings.</summary>
public class PlayerKeysTests
{
    private static PlayerKey[] Keys(string input) => [.. PlayerKeys.Parse(Encoding.UTF8.GetBytes(input))];

    [Test]
    [Arguments(" ", PlayerKey.PauseResume)]
    [Arguments("q", PlayerKey.Quit)]
    [Arguments("\x03", PlayerKey.Quit)]
    [Arguments("+", PlayerKey.Faster)]
    [Arguments("=", PlayerKey.Faster)]
    [Arguments("-", PlayerKey.Slower)]
    [Arguments("\e[C", PlayerKey.Forward)]
    [Arguments("\e[D", PlayerKey.Back)]
    [Arguments("\eOC", PlayerKey.Forward)]
    [Arguments("\eOD", PlayerKey.Back)]
    [Arguments("\e[1;1D", PlayerKey.Back)]
    [Arguments("\e[113u", PlayerKey.Quit)]
    [Arguments("\e[32u", PlayerKey.PauseResume)]
    [Arguments("\e[99;5u", PlayerKey.Quit)]
    public async Task Each_key_is_read_in_every_encoding(string input, PlayerKey expected)
    {
        // Act / Assert
        await Assert.That(Keys(input)).IsEquivalentTo(new[] { expected }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Replies_to_the_recordings_queries_are_not_keys()
    {
        // Arrange: an OSC 11 colour reply (with q, l and - in it), a cursor report, DA, a DCS reply and an SGR mouse click.
        const string input = "\e]11;rgb:1e1e/2020/3030\e\\\e[12;5R\e[?62;22c\eP1$r0m\e\\\e[<0;10;5M\e[113;1:3u";

        // Act / Assert
        await Assert.That(Keys(input)).IsEmpty();
    }

    [Test]
    public async Task Several_keys_in_one_read_all_count()
    {
        // Act / Assert
        await Assert.That(Keys("+ \e[Cq")).IsEquivalentTo(new[] { PlayerKey.Faster, PlayerKey.PauseResume, PlayerKey.Forward, PlayerKey.Quit }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task An_x10_mouse_report_is_skipped_with_its_raw_bytes()
    {
        // Act / Assert: CSI M and three bytes (32 is a space here: button 1 down).
        await Assert.That(Keys("\e[M !!q")).IsEquivalentTo(new[] { PlayerKey.Quit }, CollectionOrdering.Matching);
    }
}

/// <summary>Where recordings go and what they are called.</summary>
public class RecordingFilesTests
{
    [Test]
    public async Task The_videos_folder_wins_when_it_exists()
    {
        // Act
        string withVideos = RecordingFiles.DefaultFolder("/home/u", "/home/u/Videos", _ => true);
        string without = RecordingFiles.DefaultFolder("/home/u", "/home/u/Videos", _ => false);
        string none = RecordingFiles.DefaultFolder("/home/u", null, _ => true);

        // Assert
        await Assert.That(withVideos).IsEqualTo(Path.Combine("/home/u/Videos", "erikterm"));
        await Assert.That(without).IsEqualTo(Path.Combine("/home/u", "erikterm-recordings"));
        await Assert.That(none).IsEqualTo(Path.Combine("/home/u", "erikterm-recordings"));
    }

    [Test]
    public async Task The_xdg_videos_folder_is_read_from_user_dirs()
    {
        // Arrange
        const string dirs = "# written by xdg-user-dirs-update\nXDG_DESKTOP_DIR=\"$HOME/Desktop\"\nXDG_VIDEOS_DIR=\"$HOME/Filme\"\n";

        // Act / Assert
        await Assert.That(RecordingFiles.VideosFolderFromUserDirs(dirs, "/home/u")).IsEqualTo("/home/u/Filme");
        await Assert.That(RecordingFiles.VideosFolderFromUserDirs("XDG_VIDEOS_DIR=\"$HOME/\"\n", "/home/u")).IsNull();
        await Assert.That(RecordingFiles.VideosFolderFromUserDirs("XDG_VIDEOS_DIR=\"/data/videos\"\n", "/home/u")).IsEqualTo("/data/videos");
        await Assert.That(RecordingFiles.VideosFolderFromUserDirs("", "/home/u")).IsNull();
    }

    [Test]
    public async Task The_file_name_is_the_start_time_and_a_safe_title()
    {
        // Arrange
        var at = new DateTime(2026, 12, 5, 14, 30, 12);

        // Act / Assert
        await Assert.That(RecordingFiles.FileName(at, "make test: ~/src/app")).IsEqualTo("2026-12-05-143012-make-test-src-app.cast");
        await Assert.That(RecordingFiles.FileName(at, "../../etc/passwd")).IsEqualTo("2026-12-05-143012-etc-passwd.cast");
        await Assert.That(RecordingFiles.FileName(at, "   ")).IsEqualTo("2026-12-05-143012.cast");
        await Assert.That(RecordingFiles.FileName(at, "Übersicht ✓")).IsEqualTo("2026-12-05-143012-Übersicht.cast");
        await Assert.That(RecordingFiles.Slug(new string('a', 200)).Length).IsEqualTo(60);
    }

    [Test]
    public async Task A_taken_name_gets_a_number()
    {
        // Arrange
        var taken = new HashSet<string> { Path.Combine("/r", "a.cast"), Path.Combine("/r", "a-2.cast") };

        // Act / Assert
        await Assert.That(RecordingFiles.UniquePath("/r", "a.cast", taken.Contains)).IsEqualTo(Path.Combine("/r", "a-3.cast"));
        await Assert.That(RecordingFiles.UniquePath("/r", "b.cast", taken.Contains)).IsEqualTo(Path.Combine("/r", "b.cast"));
    }
}
