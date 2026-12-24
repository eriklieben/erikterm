using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.App.Prompt;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// How the prompt is laid out: whole blocks on rows, the right side giving way a segment at a time, quiet text, the path's
/// folders that stand out, soft fills and the empty line that depends on the last command's output (both for erikterm only).
/// </summary>
public partial class PromptLayoutTests
{
    private sealed class FixedGit(GitPromptInfo? info) : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => info;
    }

    [GeneratedRegex(@"\e\[[0-9;:]*m|\e\][^\e]*\e\\")]
    private static partial Regex Escapes();

    private static string Visible(string text) => Escapes().Replace(text, "");

    private static readonly PromptLook Powerline = new(PromptPreset.Powerline, PromptCaps.Round, Nerd: true);

    private static PromptInput Input(string cwd, int width, bool erikterm = false, bool first = true) =>
        new(PromptShell.None, cwd, 0, null, width, "", new DateTime(2026, 12, 8, 14, 2, 0)) { First = first, Facts = new PromptFacts { Erikterm = erikterm } };

    private static string Left(string answer) => answer.Split(PromptBuilder.RightSeparator)[0];

    private static Segment Quiet(string name, int keep, string lead, string text, string? brief = null)
    {
        var s = Segment.Of(name, PromptRender.Green, false, lead, text);
        (s.Style, s.Align, s.Keep) = (SegmentStyle.Quiet, SegmentAlign.Right, keep);
        if (brief is not null) s.Short = [new SegmentRun(lead.TrimEnd()) { Lead = true }, new SegmentRun(brief)];
        return s;
    }

    private static string Joined(List<Segment> segments)
    {
        var line = new AnsiLine(PromptShell.None);
        PromptRender.Joined(line, segments, PromptRender.Dot);
        return Visible(line.ToString());
    }

    // ---- Rows -----------------------------------------------------------------------------------------------------

    [Test]
    public async Task A_block_that_does_not_fit_moves_to_the_next_row_whole()
    {
        // Arrange: 23 + 22 columns of blocks and their ends
        List<Segment> blocks =
        [
            Segment.Of("path", PromptRender.BrightWhite, true, "~/src/webshop/checkout"),
            Segment.Of("git", PromptRender.Yellow, false, "feature/address +1 ●2"),
        ];

        // Act
        var wide = PromptRender.Rows(blocks, Powerline, 80);
        var narrow = PromptRender.Rows(blocks, Powerline, 30);
        var unknown = PromptRender.Rows(blocks, Powerline, 0);

        // Assert: one row when it fits or the width isn't known; else the git block starts its own row, uncut
        await Assert.That((wide.Count, unknown.Count, narrow.Count)).IsEqualTo((1, 1, 2));
        await Assert.That(narrow[0].Select(s => s.Name)).IsEquivalentTo(["path"]);
        await Assert.That(narrow[1][0].Runs[0].Text).IsEqualTo("feature/address +1 ●2");
        await Assert.That(narrow.Max(row => PromptRender.Measure(row, Powerline))).IsLessThanOrEqualTo(30);
    }

    [Test]
    public async Task A_block_wider_than_the_terminal_is_cut_by_its_own_rule_or_at_its_end()
    {
        // Arrange
        var ruled = Segment.Of("git", PromptRender.Yellow, false, "feature/checkout-address-validation ↑1");
        ruled.Narrow = room => [new SegmentRun("fits " + room)];
        var plain = Segment.Of("az", PromptRender.Blue, false, "A subscription with a very long name");

        // Act
        var rows = PromptRender.Rows([ruled, plain], Powerline, 24);

        // Assert: each on its own row, at most 24 columns; the first by its rule, the second with an ellipsis
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[0][0].Runs[0].Text).StartsWith("fits ");
        await Assert.That(rows[1][0].Runs[0].Text).EndsWith("…");
        await Assert.That(rows.Max(row => PromptRender.Measure(row, Powerline))).IsLessThanOrEqualTo(24);
    }

    [Test]
    [Arguments("feature/checkout-address-validation", 20, "feature/che…lidation")]
    [Arguments("main", 20, "main")]
    [Arguments("abcdefgh", 4, "abc…")]
    public async Task A_long_name_keeps_its_start_and_its_end(string name, int max, string expected)
    {
        // Arrange
        // Act
        string cut = PromptRender.ClipMiddle(name, max);

        // Assert
        await Assert.That(cut).IsEqualTo(expected);
    }

    // ---- The right side -------------------------------------------------------------------------------------------

    [Test]
    public async Task A_crowded_right_side_gives_way_from_the_least_important_segment()
    {
        // Arrange: Azure matters least, then the versions (which can shrink to "what to do"), the duration most
        List<Segment> Right() =>
        [
            Quiet("duration", 80, "T ", "1.4s"),
            Quiet("az", 20, "A ", "Contoso Production"),
            Quiet("dotnet", 40, "D ", "11.0.101 → net10 R", brief: " R"),
            Quiet("node", 41, "N ", "26.10.0"),
        ];

        // Act
        string all = Joined(PromptBuilder.FitRight(Right(), 80));
        string withoutAzure = Joined(PromptBuilder.FitRight(Right(), 45));
        string shortForm = Joined(PromptBuilder.FitRight(Right(), 25));
        string durationOnly = Joined(PromptBuilder.FitRight(Right(), 8));
        string nothing = Joined(PromptBuilder.FitRight(Right(), 3));

        // Assert
        await Assert.That(all).IsEqualTo("T 1.4s  A Contoso Production  D 11.0.101 → net10 R  N 26.10.0");
        await Assert.That(withoutAzure).IsEqualTo("T 1.4s  D 11.0.101 → net10 R  N 26.10.0");
        await Assert.That(shortForm).IsEqualTo("T 1.4s  D R  N 26.10.0");
        await Assert.That(durationOnly).IsEqualTo("T 1.4s");
        await Assert.That(nothing).IsEmpty();
    }

    [Test]
    public async Task The_right_side_ends_the_first_row_and_gives_way_to_a_long_left_side()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), name => name == "HOME" ? tmp.Path : null);
        var settings = SettingsLoader.Parse("[prompt]\nsegments = [\"path\", \"duration\", \"time\"]\n[prompt.segment.path]\npath_style = \"folder\"\n").Settings.Prompt;
        var input = new PromptInput(PromptShell.None, tmp.Path, 0, 4200, 60, "", new DateTime(2026, 12, 8, 14, 2, 0)) { First = true };

        // Act
        string roomy = Visible(Left(builder.Prompt(input, settings))).Split('\n')[0];
        string tight = Visible(Left(builder.Prompt(input with { Width = 12 }, settings))).Split('\n')[0];

        // Assert: ends one column short of the width; with no room the time goes first, then the duration
        await Assert.That(roomy.Length).IsEqualTo(59);
        await Assert.That(roomy).EndsWith("\uF43A 4.2s · 14:02");
        await Assert.That(tight).DoesNotContain("14:02").And.DoesNotContain("4.2s");
    }

    [Test]
    public async Task A_quiet_segment_keeps_its_icon_in_colour_and_dims_its_text()
    {
        // Arrange
        var line = new AnsiLine(PromptShell.None);

        // Act
        PromptRender.Joined(line, [Quiet("node", 40, "N ", "26.10.0")], PromptRender.Dot);

        // Assert: the icon green (32), the text bright white (97), both on the terminal's background
        await Assert.That(line.ToString()).IsEqualTo("\e[27;32;49mN \e[27;97;49m26.10.0");
    }

    [Test]
    [Arguments("path", "Left")]
    [Arguments("git", "Left")]
    [Arguments("duration", "Right")]
    [Arguments("az", "Right")]
    [Arguments("dotnet", "Right")]
    [Arguments("node", "Right")]
    [Arguments("exit", "Right")]
    public async Task The_folder_and_git_are_on_the_left_and_the_surroundings_on_the_right(string segment, string side)
    {
        // Arrange
        // Act
        var align = PromptBuilder.DefaultAlign(segment);

        // Assert
        await Assert.That(align.ToString()).IsEqualTo(side);
    }

    // ---- The path -------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("~/src/webshop/src/app", 2, "webshop,app")]
    [Arguments("~/src/webshop", 0, "webshop")]
    [Arguments("~/Downloads", -1, "Downloads")]
    [Arguments("~", -1, "~")]
    [Arguments("/", -1, "")]
    [Arguments("~/…/app/checkout", 4, "checkout")]
    public async Task The_repository_folder_and_the_last_folder_stand_out(string shown, int below, string strong)
    {
        // Arrange
        // Act
        var runs = PromptBuilder.PathRuns(shown, below);

        // Assert: the runs spell the path, and only those folders are strong
        await Assert.That(string.Concat(runs.Select(r => r.Text))).IsEqualTo(shown);
        await Assert.That(string.Join(',', runs.Where(r => r.Strong).Select(r => r.Text))).IsEqualTo(strong);
    }

    [Test]
    [Arguments("/work/shop", "/work/shop", 0)]
    [Arguments("/work/shop", "/work/shop/src/app", 2)]
    [Arguments("/work/shop", "/work/shopping", -1)]
    [Arguments(null, "/work/shop", -1)]
    public async Task The_depth_below_the_repository_counts_folders(string? root, string cwd, int expected)
    {
        // Arrange
        // Act
        int depth = PromptBuilder.DepthBelow(root, cwd);

        // Assert
        await Assert.That(depth).IsEqualTo(expected);
    }

    [Test]
    public async Task Strong_runs_are_bold_in_the_terminals_text_colour_on_the_surface()
    {
        // Arrange
        var path = new Segment("path", PromptRender.BrightWhite, true, PromptBuilder.PathRuns("~/src/shop", 0));
        var line = new AnsiLine(PromptShell.None);

        // Act
        PromptRender.Segments(line, [path], new PromptLook(PromptPreset.Powerline, PromptCaps.None, Nerd: true));

        // Assert: "~/src/" bright white on black, "shop" bold in the default colour, then bold off for the closing space
        await Assert.That(line.ToString()).IsEqualTo("\e[27;97;40m ~/src/\e[1;27;39;40mshop\e[22;27;97;40m \e[0m");
    }

    // ---- Only for erikterm ----------------------------------------------------------------------------------------

    [Test]
    public async Task Soft_blocks_are_tints_for_erikterm_and_solid_everywhere_else()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var status = new GitStatusInfo { Upstream = "origin/main" };
        var builder = new PromptBuilder(new FixedGit(new GitPromptInfo("main", false, status, 0, 0)), _ => null);
        var settings = new PromptSettings { Names = ["git"] };
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n"); // git shows inside a repository only

        // Act
        string inside = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true), settings));
        string elsewhere = Left(builder.Prompt(Input(tmp.Path, 80), settings));
        string solid = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true), settings with { Fill = BlockFill.Solid }));

        // Assert: blue (4) at 24 percent behind blue text, only where erikterm draws it
        await Assert.That(inside).Contains("\e[27;34;48:5:4:24m").And.Contains("\e[27;38:5:4:24;49m");
        await Assert.That(elsewhere).DoesNotContain(":5:").And.Contains("\e[7;34;49m");
        await Assert.That(solid).IsEqualTo(elsewhere);
    }

    [Test]
    public async Task The_empty_line_is_erikterms_gap_or_a_newline()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = new PromptSettings { Names = ["path"] };

        // Act
        string inside = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true, first: false), settings));
        string elsewhere = Left(builder.Prompt(Input(tmp.Path, 80, first: false), settings));
        string always = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true, first: false), settings with { BlankLineAfterOutput = false }));
        string first = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true), settings));
        string never = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true, first: false), settings with { BlankLine = false }));

        // Assert
        await Assert.That(inside).StartsWith(PromptBuilder.GapSequence);
        await Assert.That(elsewhere).StartsWith("\n").And.DoesNotContain(PromptBuilder.GapSequence);
        await Assert.That(always).StartsWith("\n").And.DoesNotContain(PromptBuilder.GapSequence);
        await Assert.That(first).DoesNotContain(PromptBuilder.GapSequence).And.DoesNotStartWith("\n");
        await Assert.That(never).DoesNotContain(PromptBuilder.GapSequence).And.DoesNotStartWith("\n");
    }

    [Test]
    public async Task The_frame_ties_the_rows_to_the_input_line_and_the_filler_leads_to_the_right_side()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = SettingsLoader.Parse("[prompt]\nsegments = [\"path\", \"time\"]\nframe = true\nfiller = \"·\"\ncaps = \"none\"\n[prompt.segment.path]\npath_style = \"folder\"\n").Settings.Prompt;
        string folder = Path.GetFileName(tmp.Path);

        // Act
        string[] lines = Visible(Left(builder.Prompt(Input(tmp.Path, 40), settings))).Split('\n');

        // Assert: 39 columns, dots between the block and the time, the connector before the marker
        await Assert.That(lines[0]).IsEqualTo("╭─ " + folder + "  " + new string('·', 39 - 2 - (folder.Length + 2) - 2 - 5) + " 14:02");
        await Assert.That(lines[1]).IsEqualTo("╰─❯ ");
    }

    // ---- Settings -------------------------------------------------------------------------------------------------

    [Test]
    public async Task The_new_settings_are_read_from_the_config()
    {
        // Arrange
        const string toml = "[prompt]\nfill = \"solid\"\nframe = true\nfiller = \"─\"\nblank_line = \"after_output\"\n[prompt.segment.git]\nstyle = \"quiet\"\n";

        // Act
        var result = SettingsLoader.Parse(toml);
        var p = result.Settings.Prompt;
        var always = SettingsLoader.Parse("[prompt]\nblank_line = true\n").Settings.Prompt;
        var defaults = new PromptSettings();

        // Assert
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((p.Fill, p.Frame, p.Filler, p.BlankLine, p.BlankLineAfterOutput)).IsEqualTo((BlockFill.Solid, true, "─", true, true));
        await Assert.That(p.Spec("git").Style).IsEqualTo(SegmentStyle.Quiet);
        await Assert.That((always.BlankLine, always.BlankLineAfterOutput)).IsEqualTo((true, false));
        await Assert.That((defaults.Fill, defaults.Frame, defaults.Filler, defaults.BlankLineAfterOutput)).IsEqualTo((BlockFill.Soft, false, "", true));
    }

    [Test]
    [Arguments("fill = \"faint\"", "\"soft\" or \"solid\"")]
    [Arguments("blank_line = \"sometimes\"", "\"after_output\"")]
    [Arguments("filler = \"··\"", "at most 1 characters")]
    public async Task A_wrong_value_for_a_new_setting_is_reported(string line, string hint)
    {
        // Arrange
        // Act
        var result = SettingsLoader.Parse("[prompt]\n" + line + "\n");

        // Assert
        await Assert.That(string.Join('\n', result.Diagnostics)).Contains(hint);
    }

    // ---- What the terminal does for it ------------------------------------------------------------------------------

    private static Terminal Feed(Terminal t, string s)
    {
        t.Feed(Encoding.UTF8.GetBytes(s));
        return t;
    }

    private const string A = "\e]133;A\e\\", C = "\e]133;C\e\\", D = "\e]133;D;0\e\\", Gap = PromptBuilder.GapSequence;

    [Test]
    public async Task A_tinted_palette_colour_is_that_colour_over_the_background()
    {
        // Arrange
        var t = new Terminal(20, 4);
        uint blue = t.Palette.ResolveBackground(TermColor.Indexed(4)), back = t.Palette.Background;

        // Act: blue at 25 percent behind blue text, then the same palette colour without a percentage
        Feed(t, "\e[34;48:5:4:25mx\e[48:5:4my");
        uint tint = t.Palette.ResolveBackground(t.CellAt(0, 0).Bg);

        // Assert: each channel a quarter of the way from the background to the colour
        await Assert.That(TermColor.IsTint(t.CellAt(0, 0).Bg)).IsTrue();
        await Assert.That(TermColor.IsIndexed(t.CellAt(1, 0).Bg)).IsTrue();
        foreach (int shift in (int[])[16, 8, 0])
        {
            long over = (blue >> shift) & 0xFF, under = (back >> shift) & 0xFF;
            await Assert.That((long)((tint >> shift) & 0xFF)).IsEqualTo((over * 25 + under * 75 + 50) / 100);
        }
    }

    [Test]
    public async Task The_gap_is_an_empty_line_only_after_a_command_that_printed_something()
    {
        // Arrange: a prompt, a command without output, a prompt, a command with output, a prompt
        var t = new Terminal(20, 10);

        // Act
        Feed(t, A + "> cd\r\n" + C + D + A + Gap + "> ls\r\n" + C + "file\r\n" + D + A + Gap + "> ");

        // Assert: the second prompt follows the first directly; the third stands apart from the output
        await Assert.That(t.GetScreenText()).StartsWith("> cd\n> ls\nfile\n\n>");
        await Assert.That(t.FindPrompt(t.ScreenTopLine + 9, -1)).IsEqualTo(t.ScreenTopLine + 4); // the mark moved down with the prompt
    }

    [Test]
    public async Task The_gap_is_taken_once_however_often_the_prompt_is_drawn()
    {
        // Arrange
        var t = Feed(new Terminal(20, 10), A + "> ls\r\n" + C + "file\r\n" + D + A + Gap + "> ");

        // Act: the shell draws the prompt again in place (a redraw after git, a resize)
        Feed(t, "\r" + A + Gap + "> ");

        // Assert
        await Assert.That(t.GetScreenText()).StartsWith("> ls\nfile\n\n>\n\n");
    }

    [Test]
    public async Task Without_prompt_marks_the_gap_is_always_an_empty_line()
    {
        // Arrange
        var t = new Terminal(20, 10);

        // Act: a shell without erikterm's integration, twice
        Feed(t, "> cd\r\n" + Gap + "> cd\r\n" + Gap + "> ");

        // Assert
        await Assert.That(t.GetScreenText()).StartsWith("> cd\n\n> cd\n\n>");
    }
}
