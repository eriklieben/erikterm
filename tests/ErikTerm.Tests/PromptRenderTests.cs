using System.Text.RegularExpressions;
using ErikTerm.App.Cli;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The presets' ANSI output, each shell's escaping, the right side's alignment, and the agent status line.</summary>
public partial class PromptRenderTests
{
    private sealed class FixedGit(GitPromptInfo? info) : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => info;
    }

    [GeneratedRegex(@"\e\[([0-9;]*)m")]
    private static partial Regex SgrPattern();

    [GeneratedRegex(@"\e\[[0-9;]*m")]
    private static partial Regex Escapes();

    /// <summary>Every SGR parameter in <paramref name="text"/> that isn't a palette colour, reverse video or a reset.</summary>
    private static List<int> NonPaletteCodes(string text) =>
        [.. SgrPattern().Matches(text).SelectMany(m => m.Groups[1].Value.Split(';')).Select(int.Parse)
            .Where(n => !(n is 0 or 7 or 27 or 39 or 49 or (>= 30 and <= 37) or (>= 90 and <= 97) or (>= 40 and <= 47) or (>= 100 and <= 107)))];

    private static string Visible(string text) => Escapes().Replace(text, "");

    private static List<Segment> Sample() =>
    [
        Segment.Of("path", PromptRender.Blue, false, "~/Repository/erikterm"),
        Segment.Of("git", PromptRender.Red, false, "main ↓3"),
        new Segment("diff", PromptRender.BrightWhite, true, [new SegmentRun("+12", PromptRender.Green), new SegmentRun(" "), new SegmentRun("-3", PromptRender.Red)]),
        new Segment("context", PromptRender.BrightWhite, true, [new SegmentRun("62K/1M "), new SegmentRun("", PromptRender.Green, Bar: 0.16), new SegmentRun(" 16%")]),
    ];

    private static string Draw(IReadOnlyList<Segment> segments, PromptPreset preset, PromptCaps caps = PromptCaps.Round, bool nerd = true)
    {
        var line = new AnsiLine(PromptShell.None);
        PromptRender.Segments(line, segments, preset, caps, nerd);
        return line.ToString();
    }

    [Test]
    [Arguments("Powerline", true)]
    [Arguments("Powerline", false)]
    [Arguments("Chevrons", true)]
    [Arguments("Pills", true)]
    [Arguments("Pills", false)]
    [Arguments("Plain", true)]
    [Arguments("Compact", false)]
    public async Task Every_preset_uses_palette_colours_only(string presetName, bool nerd)
    {
        // Arrange
        var preset = Enum.Parse<PromptPreset>(presetName);

        // Act
        string text = Draw(Sample(), preset, nerd: nerd);

        // Assert
        await Assert.That(NonPaletteCodes(text)).IsEmpty();
        await Assert.That(text).DoesNotContain("38;").And.DoesNotContain("48;");
        await Assert.That(text).EndsWith("\e[0m");
        await Assert.That(Visible(text)).Contains("~/Repository/erikterm").And.Contains("main ↓3");
    }

    [Test]
    [Arguments("Round", "\uE0B6 ~/Repository/erikterm \uE0B0 main ↓3 \uE0B4")]
    [Arguments("Sharp", " ~/Repository/erikterm \uE0B0 main ↓3 \uE0B0")]
    [Arguments("None", " ~/Repository/erikterm \uE0B0 main ↓3 ")]
    public async Task Powerline_caps_are_round_sharp_or_flat(string capsName, string expected)
    {
        // Arrange
        var caps = Enum.Parse<PromptCaps>(capsName);

        // Act
        string text = Draw(Sample()[..2], PromptPreset.Powerline, caps);

        // Assert
        await Assert.That(Visible(text)).IsEqualTo(expected);
        // The path block is reverse video in blue (its text the scheme's background); the arrow is blue on the git block's red.
        await Assert.That(text).Contains("\e[7;34;49m ~/Repository/erikterm ").And.Contains("\e[27;34;41m\uE0B0");
    }

    [Test]
    public async Task Two_surface_blocks_are_split_by_a_thin_arrow()
    {
        // Arrange
        var segments = Sample()[2..];

        // Act
        string text = Draw(segments, PromptPreset.Powerline);

        // Assert
        await Assert.That(Visible(text)).StartsWith("\uE0B6 +12 -3 \uE0B1 62K/1M ");
        await Assert.That(text).Contains("\e[27;90;40m\uE0B1");
    }

    [Test]
    [Arguments("Round", "\uE0B6 ~/Repository/erikterm \uE0B4 \uE0B6 main ↓3 \uE0B4")]
    [Arguments("Sharp", " ~/Repository/erikterm \uE0B0  main ↓3 \uE0B0")]
    [Arguments("None", " ~/Repository/erikterm   main ↓3 ")]
    public async Task Pills_caps_are_round_sharp_or_flat(string capsName, string expected)
    {
        // Arrange
        var caps = Enum.Parse<PromptCaps>(capsName);

        // Act
        string text = Draw(Sample()[..2], PromptPreset.Pills, caps);

        // Assert
        await Assert.That(Visible(text)).IsEqualTo(expected);
    }

    [Test]
    public async Task Chevrons_have_a_flat_start_a_gap_and_a_notch_in_the_next_block()
    {
        // Arrange
        var segments = Sample()[..2];

        // Act
        string text = Draw(segments, PromptPreset.Chevrons);

        // Assert
        await Assert.That(Visible(text)).IsEqualTo(" ~/Repository/erikterm \uE0B0 \uE0B0 main ↓3 \uE0B0");
        await Assert.That(text).StartsWith("\e[7;34;49m ~/Repository"); // flat left edge
        await Assert.That(text).Contains("\e[27;34;49m\uE0B0\e[0m "); // the path's arrow on the terminal's background, then the gap
        await Assert.That(text).Contains("\e[7;31;49m\uE0B0"); // the notch: the background's colour on red
    }

    [Test]
    public async Task Plain_is_joined_with_dots_and_bars_are_cells_in_their_colour()
    {
        // Arrange
        var segments = Sample();

        // Act
        string text = Draw(segments, PromptPreset.Plain);

        // Assert
        await Assert.That(Visible(text)).IsEqualTo("~/Repository/erikterm · main ↓3 · +12 -3 · 62K/1M " + new string(' ', 10) + " 16%");
        await Assert.That(text).Contains("\e[27;32;42m  \e[27;90;100m        "); // 2 of 10 cells green, the rest bright black
    }

    [Test]
    public async Task Plain_and_pill_segments_follow_the_blocks()
    {
        // Arrange
        var blocks = Sample()[..1];
        var weekly = Segment.Of("weekly", PromptRender.Gray, true, "7d 55%");
        weekly.Style = SegmentStyle.Plain;
        var cache = Segment.Of("cache", PromptRender.Green, true, "59m/1h");
        cache.Style = SegmentStyle.Pill;
        var limits = Segment.Of("limits", PromptRender.Yellow, true, "5h 10%");
        limits.Style = SegmentStyle.Plain;

        // Act
        string text = Draw([.. blocks, cache, weekly, limits], PromptPreset.Powerline);

        // Assert
        await Assert.That(Visible(text)).IsEqualTo("\uE0B6 ~/Repository/erikterm \uE0B4 \uE0B6 59m/1h \uE0B4 7d 55% · 5h 10%");
        await Assert.That(text).Contains("\e[27;32;40m 59m/1h "); // the pill: green on the surface
    }

    [Test]
    public async Task Rendering_allocates_little()
    {
        // Arrange
        var segments = Sample();
        for (int i = 0; i < 50; i++) Draw(segments, PromptPreset.Powerline);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        const int Runs = 2000;
        for (int i = 0; i < Runs; i++) Draw(segments, PromptPreset.Powerline);
        watch.Stop();
        long perRender = (GC.GetAllocatedBytesForCurrentThread() - before) / Runs;

        // Assert
        Console.WriteLine($"render: {watch.Elapsed.TotalMicroseconds / Runs:0.0} µs, {perRender} bytes");
        await Assert.That(perRender).IsLessThan(8 * 1024);
    }

    [Test]
    [Arguments("Zsh", "%{\e[27;34;49m%}50%% done%{\e[0m%}")]
    [Arguments("Bash", "\u0001\e[27;34;49m\u000250% done\u0001\e[0m\u0002")]
    [Arguments("Fish", "\e[27;34;49m50% done\e[0m")]
    [Arguments("Pwsh", "\e[27;34;49m50% done\e[0m")]
    public async Task Escapes_are_marked_the_way_each_shell_measures_width(string shellName, string expected)
    {
        // Arrange
        var line = new AnsiLine(Enum.Parse<PromptShell>(shellName));

        // Act
        line.Style(PromptRender.Blue).Text("50% done").Reset();

        // Assert
        await Assert.That(line.ToString()).IsEqualTo(expected);
        await Assert.That(line.Width).IsEqualTo(8);
    }

    [Test]
    public async Task Control_characters_in_a_folder_name_are_shown_as_question_marks()
    {
        // Arrange
        var line = new AnsiLine(PromptShell.Bash);

        // Act
        line.Text("evil\e]0;x\a\ndir");

        // Assert
        await Assert.That(line.ToString()).IsEqualTo("evil?]0;x??dir");
        await Assert.That(line.Width).IsEqualTo(14);
    }

    [Test]
    public async Task Wide_characters_count_two_columns()
    {
        // Arrange
        var line = new AnsiLine(PromptShell.Zsh);

        // Act
        line.Text("日本");

        // Assert
        await Assert.That(line.Width).IsEqualTo(4);
    }

    private static PromptInput Input(string cwd, int width, int exit = 0, long? ms = null, PromptShell shell = PromptShell.Bash, bool first = true) =>
        new(shell, cwd, exit, ms, width, "", new DateTime(2026, 12, 8, 14, 2, 0)) { First = first };

    private static string Unwrap(string text) => text.Replace("\x01", "").Replace("\x02", "").Replace("%{", "").Replace("%}", "");

    /// <summary>The answer's LEFT, RIGHT and TRANSIENT parts.</summary>
    private static string[] Parts(string answer) => answer.Split(PromptBuilder.RightSeparator);

    [Test]
    public async Task The_answer_has_left_right_and_transient_parts()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings { Names = ["path"] };

        // Act
        string[] ok = Parts(builder.Prompt(Input(tmp.Path, 80, shell: PromptShell.Fish), settings));
        string[] failed = Parts(builder.Prompt(Input(tmp.Path, 80, exit: 2, shell: PromptShell.Fish), settings));
        string[] off = Parts(builder.Prompt(Input(tmp.Path, 80, shell: PromptShell.Fish), settings with { Transient = false }));

        // Assert
        await Assert.That(ok.Length).IsEqualTo(3);
        await Assert.That(ok[2]).IsEqualTo("\e[27;90;49m❯\e[0m "); // dim after a command that worked
        await Assert.That(failed[2]).IsEqualTo("\e[27;90;49m❯\e[0m "); // dim too: red would sit beside the next command in the scrollback
        await Assert.That(off[2]).IsEmpty();
    }

    [Test]
    public async Task An_empty_line_comes_before_every_prompt_but_the_first()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings { Names = ["path"] };

        // Act
        string first = builder.Prompt(Input(tmp.Path, 80, first: true), settings);
        string later = builder.Prompt(Input(tmp.Path, 80, first: false), settings);
        string none = builder.Prompt(Input(tmp.Path, 80, first: false), settings with { BlankLine = false });

        // Assert
        await Assert.That(first).DoesNotStartWith("\n");
        await Assert.That(later).StartsWith("\n");
        await Assert.That(none).DoesNotStartWith("\n");
    }

    [Test]
    public async Task The_right_side_ends_one_column_short_of_the_width_on_the_first_line()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        // The last folder only: the temp folder's path is much longer on macOS and Windows, the line must fit in 100.
        var settings = SettingsLoader.Parse("[prompt]\nsegments = [\"path\", \"exit\", \"duration\", \"time\"]\n[prompt.segment.path]\npath_style = \"folder\"\n").Settings.Prompt;

        // Act
        string text = builder.Prompt(Input(tmp.Path, 100, exit: 1, ms: 4200), settings);
        string[] lines = Visible(Unwrap(Parts(text)[0])).Split('\n');

        // Assert
        await Assert.That(lines.Length).IsEqualTo(2);
        await Assert.That(lines[0].Length).IsEqualTo(99);
        await Assert.That(lines[0]).EndsWith("✘ 1 · \uF43A 4.2s · 14:02");
        await Assert.That(lines[1]).IsEqualTo("❯ ");
        await Assert.That(text).Contains("\e[27;31;49m\x02❯"); // a failed command turns the marker red
    }

    [Test]
    public async Task A_short_command_shows_no_duration_and_a_narrow_terminal_no_right_side()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings { Names = ["path", "duration", "time"] };

        // Act
        string quick = Visible(builder.Prompt(Input(tmp.Path, 200, ms: 400), settings));
        string narrow = Visible(builder.Prompt(Input(tmp.Path, 10, ms: 5000), settings));

        // Assert
        await Assert.That(quick).DoesNotContain("\uF43A").And.Contains("14:02");
        await Assert.That(narrow).DoesNotContain("14:02");
    }

    [Test]
    [Arguments(820L, "820ms")]
    [Arguments(1200L, "1.2s")]
    [Arguments(123_000L, "2m 3s")]
    [Arguments(3_720_000L, "1h 2m")]
    public async Task Durations_are_milliseconds_seconds_then_minutes_and_hours(long ms, string expected)
    {
        // Arrange
        long value = ms;

        // Act
        string text = PromptBuilder.Duration(value);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task Zsh_and_fish_get_the_right_side_separately_on_a_one_line_prompt()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings { Preset = PromptPreset.Compact, Names = ["path", "time"], NerdGlyphs = false };

        // Act
        string[] zsh = Parts(builder.Prompt(Input(tmp.Path, 80, shell: PromptShell.Zsh), settings));
        string bash = Visible(Unwrap(Parts(builder.Prompt(Input(tmp.Path, 80, shell: PromptShell.Bash), settings))[0]));

        // Assert
        await Assert.That(zsh[0]).DoesNotContain("\n");
        await Assert.That(Visible(Unwrap(zsh[0]))).EndsWith("> ");
        await Assert.That(Visible(Unwrap(zsh[1]))).IsEqualTo("14:02");
        await Assert.That(bash).EndsWith(" 14:02 > ");
    }

    [Test]
    public async Task A_lead_a_marker_and_a_title_are_drawn_as_configured()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string cwd = Directory.CreateDirectory(Path.Combine(tmp.Path, "project")).FullName;
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings
        {
            Preset = PromptPreset.Chevrons, Names = ["path"], Lead = "\U000F17AB", Marker = "…", MarkerColor = 4, Title = "terminal in {folder}",
        };

        // Act
        string left = Parts(builder.Prompt(Input(cwd, 0, shell: PromptShell.Fish), settings))[0];

        // Assert
        await Assert.That(left).StartsWith("\e]2;terminal in project\e\\\e[27;34;49m\U000F17AB\e[0m ");
        await Assert.That(left).Contains("\e[7;36;49m \e[27;33;46m\uF07C \e[7;36;49m"); // chevrons: a yellow folder icon on the cyan path block
        await Assert.That(left).EndsWith("\n\e[27;34;49m…\e[0m ");
    }

    [Test]
    public async Task The_git_and_diff_segments_come_from_the_git_source()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        var status = new GitStatusInfo { Upstream = "origin/main", Behind = 3, Working = new GitCounts { Modified = 2 } };
        var builder = new PromptBuilder(new FixedGit(new GitPromptInfo("main", false, status, 12, 3)), _ => null);
        var settings = new PromptSettings { Preset = PromptPreset.Plain, Names = ["git", "diff"] };

        // Act
        string text = Visible(Parts(builder.Prompt(Input(tmp.Path, 0, shell: PromptShell.Pwsh), settings))[0]);

        // Assert
        await Assert.That(text).IsEqualTo("\uE0A0 main ↓3 \uF040 2 · +12 -3\n❯ ");
    }

    [Test]
    public async Task A_colour_override_replaces_the_segments_colour()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings
        {
            Preset = PromptPreset.Plain, Names = ["path"],
            Options = new Dictionary<string, SegmentSpec> { ["path"] = new("path") { Color = 13 } },
        };

        // Act
        string text = builder.Prompt(Input(tmp.Path, 0, shell: PromptShell.Fish), settings);

        // Assert
        await Assert.That(text).StartsWith("\e[27;95;49m");
    }

    [Test]
    public async Task Segments_that_are_not_listed_are_never_looked_up()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        tmp.File("global.json", "{}");
        tmp.File("package.json", "{}");
        var git = new CountingGit();
        var asked = new List<string>();
        var builder = new PromptBuilder(git, name => { lock (asked) asked.Add(name); return null; });
        var settings = new PromptSettings { Names = ["path"] };

        // Act
        builder.Prompt(Input(tmp.Path, 80), settings);

        // Assert
        await Assert.That(git.Calls).IsEqualTo(0);
        await Assert.That(asked.Where(n => n is not ("HOME" or "USERPROFILE"))).IsEmpty();
    }

    private sealed class CountingGit : IGitSource
    {
        public int Calls;
        public GitPromptInfo? Get(GitHead head)
        {
            Calls++;
            return null;
        }
    }

    [Test]
    [Arguments("~/Repository/a-folder-name-longer-than-thirty-chars/src", 30, "~/Repository/../src")]
    [Arguments("~/Repository/erikterm/src", 30, "~/Repository/erikterm/src")]
    [Arguments("/very/long/path", 3, "/../../path")]
    [Arguments("C:\\Users\\erik\\source", 4, "C:\\..\\erik\\source")]
    public async Task The_short_style_shortens_long_folder_names_between_the_ends(string path, int maxFolderLength, string expected)
    {
        // Arrange
        string p = path;

        // Act
        string shortened = PromptPaths.ShortFolders(p, maxFolderLength);

        // Assert
        await Assert.That(shortened).IsEqualTo(expected);
    }

    [Test]
    [Arguments("~/a/b/c/d/erikterm/src", 12, "~/…/src")]
    [Arguments("~/a/b/c/d/erikterm/src", 16, "~/…/erikterm/src")]
    [Arguments("~/short", 40, "~/short")]
    public async Task Long_paths_lose_folders_from_the_middle(string path, int max, string expected)
    {
        // Arrange
        string p = path;

        // Act
        string shortened = PromptPaths.Shorten(p, max);

        // Assert
        await Assert.That(shortened).IsEqualTo(expected);
    }

    [Test]
    [Arguments("^22.22.2 || >=24.15.0", "^22.22.2 || >=2…")]
    [Arguments("22.1.0", "22.1.0")]
    [Arguments(">=20 <22 || 24 || 26", ">=20 <22 || 24…")]
    public async Task A_long_wanted_node_range_is_clipped(string range, string expected)
    {
        // Arrange
        const int Max = 16;

        // Act
        string clipped = PromptBuilder.Clip(range, Max);

        // Assert
        await Assert.That(clipped).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/home/me", "/home/me", "~")]
    [Arguments("/home/me/Repository", "/home/me", "~/Repository")]
    [Arguments("/home/meself", "/home/me", "/home/meself")]
    public async Task The_home_folder_is_shown_as_a_tilde(string cwd, string home, string expected)
    {
        // Arrange
        string c = cwd;

        // Act
        string shown = PromptPaths.Tilde(c, home);

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    // ---- The agent status line ---------------------------------------------------------------------------------

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 14, 2, 0, TimeSpan.Zero);

    private static UsageInfo Usage() => new()
    {
        Model = "Opus 5.5", CostUsd = 0.42, ContextPercent = 38, ContextTokens = 380_000, ContextSize = 1_000_000, Effort = "medium",
    };

    private static UsageInfo FullUsage()
    {
        var u = Usage();
        u.Limits = [new LimitInfo { Kind = "seven_day", UsedPercent = 55, ResetsAt = Now.AddDays(3).ToUnixTimeSeconds() }];
        (u.CacheHitPercent, u.CacheTtlSeconds, u.CacheAt) = (99.4, 3600, Now.AddSeconds(-60).ToUnixTimeSeconds());
        return u;
    }

    [Test]
    public async Task The_compact_preset_is_exactly_the_line_before()
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var usage = Usage();

        // Act
        string line = builder.Statusline(usage, new StatuslineSettings { Preset = PromptPreset.Compact }, null, Now);

        // Assert
        await Assert.That(line).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx");
        await Assert.That(line).IsEqualTo(AgentCli.FormatLine(usage));
    }

    [Test]
    public async Task The_default_line_is_the_folder_blocks_and_the_weekly_limit_as_dim_text()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var usage = FullUsage();
        usage.Cwd = tmp.Path;
        string day = Now.AddDays(3).ToLocalTime().ToString("ddd", System.Globalization.CultureInfo.InvariantCulture);

        // Act
        string line = builder.Statusline(usage, new StatuslineSettings { Configured = true }, null, Now);

        // Assert
        await Assert.That(Visible(line)).EndsWith(" \uE0B4 \uF073 7d 55% · resets " + day);
        await Assert.That(Visible(line)).DoesNotContain("Opus").And.DoesNotContain("$");
        await Assert.That(line).Contains("\e[27;90;49m\uF073 7d 55%");
    }

    [Test]
    public async Task With_nothing_to_show_the_default_line_falls_back_to_the_plain_one()
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);

        // Act
        string line = builder.Statusline(Usage(), new StatuslineSettings { Configured = true }, null, Now);

        // Assert
        await Assert.That(line).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx");
    }

    [Test]
    public async Task The_full_preset_adds_model_context_and_the_cache_and_weekly_pills()
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);

        // Act
        string line = builder.Statusline(FullUsage(), new StatuslineSettings { Configured = true, Preset = PromptPreset.Full }, null, Now);

        // Assert
        await Assert.That(Visible(line)).IsEqualTo(
            "\uE0B6 Opus 5.5 · medium \uE0B1 \uF27B 380K/1M " + new string(' ', 10) + " 38% \uE0B4 \uE0B6 \uF1C0 59m/1h · 99% hit \uE0B4 \uE0B6 \uF073 55% \uE0B4");
        await Assert.That(line).Contains("\e[27;32;42m    \e[27;90;100m      "); // 4 of 10 cells in the level's green
        await Assert.That(line).Contains("\e[27;33;40m \uF073 55% "); // the weekly pill in its level's yellow
        await Assert.That(NonPaletteCodes(line)).IsEmpty();
    }

    [Test]
    [Arguments(BlockFill.Soft, true, true)]
    [Arguments(BlockFill.Solid, true, false)]
    [Arguments(BlockFill.Soft, false, false)] // outside erikterm: the colours aren't known
    public async Task Soft_blocks_are_plain_RGB_colours_mixed_from_the_scheme(BlockFill fill, bool inside, bool soft)
    {
        // Arrange: blue 0x0000C8 at 24 % over black is 0x000030
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var usage = Usage();
        usage.Cwd = tmp.Path;
        var palette = new ErikTerm.Core.Palette { Background = 0x000000, [PromptRender.Blue] = 0x0000C8 };
        var settings = new StatuslineSettings
        {
            Configured = true, Names = ["path"], Fill = fill,
            Options = new Dictionary<string, SegmentSpec> { ["path"] = new("path") { Color = PromptRender.Blue } },
        };

        // Act
        string line = builder.Statusline(usage, settings, null, Now, inside ? palette : null);

        // Assert
        await Assert.That(line.Contains("48;2;0;0;48m")).IsEqualTo(soft);
        await Assert.That(line).DoesNotContain("48:5:"); // erikterm's own code: an agent wouldn't pass it on
    }

    [Test]
    [Arguments(0, 1)]
    [Arguments(200, 1)]
    [Arguments(60, 2)]
    [Arguments(44, 3)]
    [Arguments(20, 4)]
    public async Task A_line_wider_than_the_pane_goes_on_in_more_rows(int width, int rows)
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new StatuslineSettings { Configured = true, Preset = PromptPreset.Full };

        // Act
        string[] lines = Visible(builder.Statusline(FullUsage(), settings, null, Now, width: width)).Split('\n');

        // Assert
        await Assert.That(lines.Length).IsEqualTo(rows);
        await Assert.That(string.Concat(lines)).Contains("Opus 5.5").And.Contains("380K/1M").And.Contains("99% hit").And.Contains("55%");
        if (width >= 44) await Assert.That(lines.Max(PromptRender.Columns)).IsLessThanOrEqualTo(width);
    }

    [Test]
    public async Task An_expired_cache_turns_red_and_unknown_figures_are_left_out()
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var expired = Usage();
        (expired.CacheTtlSeconds, expired.CacheAt) = (300, Now.AddMinutes(-10).ToUnixTimeSeconds());
        var hitOnly = Usage();
        hitOnly.CacheHitPercent = 80;
        var settings = new StatuslineSettings { Configured = true, Names = ["cache"] };

        // Act
        string a = builder.Statusline(expired, settings, null, Now);
        string b = Visible(builder.Statusline(hitOnly, settings, null, Now));

        // Assert
        await Assert.That(Visible(a)).IsEqualTo("\uE0B6 \uF1C0 0m/5m \uE0B4");
        await Assert.That(a).Contains("\e[27;31;40m");
        await Assert.That(b).IsEqualTo("\uE0B6 \uF1C0 80% hit \uE0B4");
    }

    [Test]
    public async Task The_plain_preset_shows_the_context_and_copilot_credits()
    {
        // Arrange
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new StatuslineSettings { Configured = true, Preset = PromptPreset.Plain, Names = ["model", "context", "cost"], NerdGlyphs = false };
        var copilot = Usage();
        (copilot.CostUsd, copilot.CostEstimated, copilot.AiCredits) = (0.42, true, 42);

        // Act
        string line = Visible(builder.Statusline(copilot, settings, null, Now));

        // Assert
        await Assert.That(line).IsEqualTo("Opus 5.5 · medium · 380K/1M " + new string(' ', 10) + " 38% · ~$0.42 · 42 credits");
    }

    [Test]
    [Arguments(30, "HH:mm")]
    [Arguments(3 * 24 * 60, "ddd")]
    public async Task A_reset_within_a_day_shows_the_time_else_the_weekday(int minutes, string format)
    {
        // Arrange
        var at = Now.AddMinutes(minutes);

        // Act
        string text = PromptBuilder.Resets(at, Now);

        // Assert
        await Assert.That(text).IsEqualTo(at.ToLocalTime().ToString(format, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task The_effort_is_read_from_the_status_line_json()
    {
        // Arrange
        const string json = """{ "model": { "display_name": "Opus 5.5" }, "effort": { "level": "high" }, "cost": { "total_cost_usd": 1.5 } }""";

        // Act
        var usage = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That(usage.Effort).IsEqualTo("high");
    }

    [Test]
    public async Task The_cache_figures_come_from_the_end_of_the_transcript()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string transcript = tmp.File("session.jsonl", string.Join("\n",
            """{"type":"assistant","timestamp":"2026-12-08T13:00:00Z","message":{"usage":{"input_tokens":5,"cache_creation_input_tokens":1000,"cache_read_input_tokens":0,"cache_creation":{"ephemeral_1h_input_tokens":1000,"ephemeral_5m_input_tokens":0}}}}""",
            """{"type":"user","message":{"content":"hi"}}""",
            """{"type":"assistant","timestamp":"2026-12-08T14:00:00Z","message":{"usage":{"input_tokens":10,"cache_creation_input_tokens":0,"cache_read_input_tokens":990}}}""",
            ""));
        string json = "{ \"model\": \"Opus 5.5\", \"transcript_path\": " + System.Text.Json.JsonSerializer.Serialize(transcript) + " }";

        // Act
        var usage = AgentCli.ParseStatusline(json)!;

        // Assert
        await Assert.That(usage.CacheHitPercent).IsEqualTo(99.0);
        await Assert.That(usage.CacheTtlSeconds).IsEqualTo(3600);
        await Assert.That(usage.CacheAt).IsEqualTo(new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds());
    }

    [Test]
    public async Task Without_a_config_file_the_cli_draws_the_default_line()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = Path.Combine(tmp.Path, "none.toml");
        Func<string, string?> env = name => name == "ERIKTERM_CONFIG_FILE" ? config : null;

        // Act
        string line = AgentCli.DrawLine(Usage(), env);

        // Assert
        await Assert.That(line).IsEqualTo("Opus 5.5 · $0.42 · 38% ctx"); // no folder, no limits: nothing for the default segments
    }

    [Test]
    public async Task The_cli_reads_only_the_statusline_table_of_the_config()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string config = tmp.File("erikterm.toml", "font_size = 13\n[statusline]\npreset = \"plain\"\nsegments = [\"model\", \"cost\"]\n");
        Func<string, string?> env = name => name == "ERIKTERM_CONFIG_FILE" ? config : null;

        // Act
        string line = AgentCli.DrawLine(Usage(), env);

        // Assert
        await Assert.That(Visible(line)).IsEqualTo("Opus 5.5 · medium · $0.42");
    }
}

/// <summary>[prompt] and [statusline] in erikterm.toml, and the command line of erikterm prompt.</summary>
public class PromptConfigTests
{
    [Test]
    public async Task Prompt_and_statusline_tables_are_read()
    {
        // Arrange
        const string toml = """
            [prompt]
            preset = "Chevrons"
            segments = ["path", "git", "node", "exit", "time"]
            caps = "sharp"
            glyphs = "plain"
            duration_min = "2s"
            newline = false
            blank_line = false
            transient = false
            lead = "x"
            lead_color = "blue"
            marker = "…"
            marker_color = "bright_black"
            marker_error_color = 9
            title = "terminal in {folder}"
            [prompt.segment.path]
            path_style = "folder"
            max_folder_length = 12
            icon = true
            icon_color = "yellow"
            [prompt.segment.git]
            show_stash = false
            show_ci = false
            branch_max_length = 20
            [prompt.segment.time]
            align = "left"
            style = "pill"
            color = "red"

            [statusline]
            preset = "full"
            caps = "none"
            [statusline.segment.weekly]
            style = "block"
            color = "grey"
            """;

        // Act
        var result = SettingsLoader.Parse(toml);
        var p = result.Settings.Prompt;
        var s = result.Settings.Statusline;

        // Assert
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((p.Preset, p.Caps, p.NerdGlyphs, p.DurationMinMs, p.TwoLines, p.BlankLine, p.Transient))
            .IsEqualTo((PromptPreset.Chevrons, PromptCaps.Sharp, false, 2000, false, false, false));
        await Assert.That((p.Lead, p.LeadColor, p.Marker, p.MarkerColor, p.MarkerErrorColor, p.Title)).IsEqualTo(("x", 4, "…", 8, 9, "terminal in {folder}"));
        await Assert.That(p.Segments).IsEquivalentTo(["path", "git", "node", "exit", "time"], CollectionOrdering.Matching);
        var path = p.Spec("path");
        await Assert.That((path.PathStyle, path.MaxFolderLength, path.Icon, path.IconColor)).IsEqualTo((PathStyle.Folder, 12, (bool?)true, (int?)3));
        var git = p.Spec("git").Git;
        await Assert.That((git.ShowStash, git.ShowCi, git.ShowWorking, git.BranchMaxLength)).IsEqualTo((false, false, true, 20));
        var time = p.Spec("time");
        await Assert.That((time.Align, time.Style, time.Color)).IsEqualTo(((SegmentAlign?)SegmentAlign.Left, (SegmentStyle?)SegmentStyle.Pill, (int?)1));
        await Assert.That((s.Preset, s.Caps, s.Spec("weekly").Style, s.Spec("weekly").Color))
            .IsEqualTo((PromptPreset.Full, PromptCaps.None, (SegmentStyle?)SegmentStyle.Block, (int?)8));
        await Assert.That(s.Segments).IsEquivalentTo(StatuslineSettings.FullSegments, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Without_the_tables_the_defaults_stand()
    {
        // Arrange
        const string toml = "font_size = 12\n";

        // Act
        var s = SettingsLoader.Parse(toml).Settings;

        // Assert
        await Assert.That((s.Prompt.Preset, s.Prompt.Caps, s.Prompt.NerdGlyphs, s.Prompt.DurationMinMs, s.Prompt.TwoLines, s.Prompt.Transient, s.Prompt.BlankLine))
            .IsEqualTo((PromptPreset.Powerline, PromptCaps.Round, true, 500, true, true, true));
        await Assert.That(s.Prompt.Segments).IsEquivalentTo(["path", "git", "duration", "az", "angular", "dotnet", "node"], CollectionOrdering.Matching);
        await Assert.That((s.Statusline.Preset, s.Statusline.Caps)).IsEqualTo((PromptPreset.Powerline, PromptCaps.Round));
        await Assert.That(s.Statusline.Segments).IsEquivalentTo(["path", "git", "dotnet", "node", "weekly"], CollectionOrdering.Matching);
        await Assert.That((s.Statusline.Configured, SettingsLoader.Parse("[statusline]\n").Settings.Statusline.Configured)).IsEqualTo((false, true));
    }

    [Test]
    public async Task Bad_values_are_reported_and_left_at_their_defaults()
    {
        // Arrange
        const string toml = """
            [prompt]
            preset = "full"
            segments = ["path", "gti"]
            glyphs = "emoji"
            caps = "square"
            duration_min = "soon"
            colrs = "red"
            [prompt.segment.path]
            color = "#ff0000"
            path_style = "tiny"
            [prompt.segment.node]
            style = "block"
            [statusline]
            [statusline.segment.model]
            align = "right"
            """;

        // Act
        var result = SettingsLoader.Parse(toml);
        var p = result.Settings.Prompt;
        string all = string.Join("\n", result.Diagnostics);

        // Assert
        await Assert.That(result.Diagnostics.Count).IsEqualTo(11);
        await Assert.That(all).Contains("did you mean \"git\"").And.Contains("isn't in prompt.segments").And.Contains("statusline.segment.model.align");
        await Assert.That(p.Segments).IsEquivalentTo(["path"], CollectionOrdering.Matching);
        await Assert.That((p.Preset, p.Caps, p.NerdGlyphs, p.DurationMinMs, p.Spec("path").Color, p.Spec("path").PathStyle))
            .IsEqualTo((PromptPreset.Powerline, PromptCaps.Round, true, 500, (int?)null, PathStyle.Short));
    }

    [Test]
    [Arguments("blue", 4)]
    [Arguments("Bright_Blue", 12)]
    [Arguments("bright-red", 9)]
    [Arguments("brightwhite", 15)]
    [Arguments("gray", 8)]
    [Arguments("11", 11)]
    [Arguments("16", null)]
    [Arguments("orange", null)]
    public async Task Colours_are_ansi_names_or_palette_indexes(string name, int? expected)
    {
        // Arrange
        string n = name;

        // Act
        int? index = PromptConfig.ColorIndex(n);

        // Assert
        await Assert.That(index).IsEqualTo(expected);
    }

    [Test]
    public async Task Print_reads_the_shells_state_from_its_options()
    {
        // Arrange
        string[] args = ["print", "--shell", "zsh", "--cwd", "/tmp", "--exit", "127", "--duration-ms", "-1", "--width", "120", "--local", "--first"];

        // Act
        bool ok = PromptCli.ParsePrint(args, _ => "/usr/bin", out var print, out string? error);
        var q = print.Query;
        bool local = print.Local;

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(error).IsNull();
        await Assert.That((q.Shell, q.Cwd, q.Exit, q.DurationMs, q.Width, q.Path, local, q.First)).IsEqualTo(("zsh", "/tmp", 127, (long?)null, 120, "/usr/bin", true, true));
        await Assert.That(PromptCli.ParsePrint(["print", "--shell", "tcsh"], _ => null, out _, out string? bad)).IsFalse();
        await Assert.That(bad).Contains("--shell");
    }

    [Test]
    [Arguments("Zsh", "zsocket")]
    [Arguments("Bash", "PROMPT_COMMAND")]
    [Arguments("Fish", "fish_right_prompt")]
    [Arguments("Pwsh", "function global:prompt")]
    public async Task Each_shell_gets_a_hook_that_runs_this_erikterm(string shellName, string marker)
    {
        // Arrange
        var shell = Enum.Parse<PromptShell>(shellName);

        // Act
        string script = PromptInit.Script(shell, "/opt/it's here/erikterm", "/run/it's/prompt.sock");

        // Assert
        await Assert.That(script).Contains(marker);
        string quoted = shell switch
        {
            PromptShell.Fish => @"'/opt/it\'s here/erikterm'",
            PromptShell.Pwsh => "'/opt/it''s here/erikterm'",
            _ => @"'/opt/it'\''s here/erikterm'",
        };
        await Assert.That(script).Contains(quoted);
        await Assert.That(script).DoesNotContain("@EXE@").And.DoesNotContain("@SERVICE@").And.DoesNotContain("@OS@");
    }

    [Test]
    [Arguments("Zsh", "if [[ $TERM_PROGRAM != erikterm ]]; then")]
    [Arguments("Bash", "if [[ $TERM_PROGRAM != erikterm ]]; then")]
    [Arguments("Fish", "if test \"$TERM_PROGRAM\" != erikterm")]
    [Arguments("Pwsh", "if ($env:TERM_PROGRAM -ne 'erikterm') {")]
    public async Task Outside_erikterm_the_init_loads_the_same_integration_for_the_prompt_marks(string shellName, string guard)
    {
        // Arrange
        var shell = Enum.Parse<PromptShell>(shellName);
        string file = shell switch { PromptShell.Zsh => "erikterm.zsh", PromptShell.Bash => "erikterm.bash", PromptShell.Fish => "erikterm.fish", _ => "erikterm.ps1" };

        // Act
        string script = PromptInit.Script(shell, "/usr/bin/erikterm");

        // Assert
        string integration = ShellIntegration.ScriptText(file)!;
        await Assert.That(integration).Contains("133;A");
        await Assert.That(script).Contains(guard);
        await Assert.That(script).Contains(integration.TrimEnd());
        await Assert.That(script.IndexOf(guard, StringComparison.Ordinal)).IsGreaterThan(script.IndexOf("__erikterm_prompt", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("Zsh", "add-zle-hook-widget line-finish __erikterm_prompt_line_finish")]
    [Arguments("Fish", "--final-rendering")]
    [Arguments("Pwsh", "InvokePrompt()")]
    public async Task The_transient_prompt_is_hooked_where_the_shell_can_redraw_it(string shellName, string hook)
    {
        // Arrange
        var shell = Enum.Parse<PromptShell>(shellName);

        // Act
        string script = PromptInit.Script(shell, "/usr/bin/erikterm");

        // Assert
        await Assert.That(script).Contains(hook);
        await Assert.That(script).Contains("--first").And.Contains("9;9;");
    }

    [Test]
    public async Task Zsh_keeps_the_marks_by_changing_only_the_variable_inside_PS1()
    {
        // Arrange
        string script = PromptInit.Script(PromptShell.Zsh, "/usr/bin/erikterm");

        // Act
        int finish = script.IndexOf("__erikterm_prompt_line_finish() {", StringComparison.Ordinal);
        string body = script[finish..script.IndexOf("\n}", finish, StringComparison.Ordinal)];

        // Assert
        await Assert.That(body).Contains("__erikterm_prompt_ps1=$__erikterm_prompt_transient").And.Contains("zle .reset-prompt");
        await Assert.That(body).DoesNotContain("PS1=");
        await Assert.That(script).Contains("PS1='${__erikterm_prompt_ps1}'");
    }

    [Test]
    [Arguments("Zsh")]
    [Arguments("Bash")]
    [Arguments("Fish")]
    public async Task No_shell_script_redirects_the_shells_own_error_output(string shellName)
    {
        // Arrange
        string script = PromptInit.Script(Enum.Parse<PromptShell>(shellName), "/usr/bin/erikterm");

        // Act: an exec without a command keeps its redirects for the rest of the shell
        string[] lasting = [.. script.Split('\n').Where(l => Regex.IsMatch(l, @"^\s*exec\s[^|;]*\s2>"))];

        // Assert
        await Assert.That(lasting).IsEmpty();
    }

    [Test]
    public async Task Zsh_still_prints_errors_after_the_redraw_connection_closes()
    {
        // Arrange: the function as the script has it, and a descriptor for it to close
        string zsh = new[] { "/usr/bin/zsh", "/bin/zsh", "/usr/local/bin/zsh" }.FirstOrDefault(File.Exists) ?? "";
        if (zsh.Length == 0) { Skip.Test("zsh is not installed"); return; }
        string script = PromptInit.Script(PromptShell.Zsh, "/usr/bin/erikterm");
        int start = script.IndexOf("__erikterm_prompt_close() {", StringComparison.Ordinal);
        string close = script[start..(script.IndexOf("\n}", start, StringComparison.Ordinal) + 2)];
        string program = close + "\nexec {fd}>/dev/null\n__erikterm_prompt_fd=$fd\n__erikterm_prompt_close\n"
            + "print -u2 to-stderr\nprint \"fd=[$__erikterm_prompt_fd]\"\n";
        var info = new System.Diagnostics.ProcessStartInfo(zsh) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-f");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(program);

        // Act
        using var process = System.Diagnostics.Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(10_000);
        await process.WaitForExitAsync(timeout.Token);

        // Assert: the descriptor is closed, and what the shell writes to stderr afterwards still arrives
        await Assert.That((await stdout).Trim()).IsEqualTo("fd=[]");
        await Assert.That(stderr.Trim()).IsEqualTo("to-stderr");
    }

    [Test]
    public async Task PowerShell_binds_Enter_at_load_and_follows_the_prompts_lines_without_the_slow_cmdlets()
    {
        // Arrange
        var shell = PromptShell.Pwsh;

        // Act
        string script = PromptInit.Script(shell, "/usr/bin/erikterm");

        // Assert: Enter bound where the line is (a binding of your own after it wins); the transient part decides at run time
        await Assert.That(script).Contains("[Microsoft.PowerShell.PSConsoleReadLine]::SetKeyHandler('Enter'").And.Contains("if ($global:__ErikTermPromptTransient) {");
        await Assert.That(script).Contains("GetOptions().ExtraPromptLineCount = $extra");
        await Assert.That(script).DoesNotContain("Get-Command").And.DoesNotContain("Get-PSReadLineOption").And.DoesNotContain("Set-PSReadLineKeyHandler").And.DoesNotContain("Get-Module");
    }

    [Test]
    public async Task The_prompt_entry_point_is_its_own_command()
    {
        // Arrange
        string[] args = ["prompt", "init", "zsh"];

        // Act
        var kind = ErikTerm.App.EntryCommand.Classify(args, invokedAsTmux: false, "--spawn-helper");

        // Assert
        await Assert.That(kind.ToString()).IsEqualTo("Prompt");
    }
}
