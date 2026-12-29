using System.Globalization;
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
    [Arguments("")]
    [Arguments("filler = \"·\"\n")]
    public async Task The_bar_tells_erikterm_where_its_gap_and_its_right_side_start(string filler)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var builder = new PromptBuilder(new FixedGit(null), _ => null);
        var settings = SettingsLoader.Parse("[prompt]\nsegments = [\"path\", \"time\"]\n" + filler + "caps = \"none\"\n[prompt.segment.path]\npath_style = \"folder\"\n").Settings.Prompt;

        // Act
        string inside = Left(builder.Prompt(Input(tmp.Path, 40, erikterm: true), settings)).Split('\n')[0];
        string elsewhere = Left(builder.Prompt(Input(tmp.Path, 40), settings));
        var mark = Regex.Match(inside, @"\e\]7502;right;(\d+);(\d+)\e\\$");
        string row = Visible(inside);
        int fill = int.Parse(mark.Groups[1].Value, CultureInfo.InvariantCulture), right = int.Parse(mark.Groups[2].Value, CultureInfo.InvariantCulture);

        // Assert: the mark ends the row; between the two columns one character repeated, and other text on both sides of it
        await Assert.That(mark.Success).IsTrue();
        await Assert.That(row[fill..right].Distinct().Count()).IsEqualTo(1);
        await Assert.That(row[..fill].TrimEnd()).EndsWith(Path.GetFileName(tmp.Path));
        await Assert.That(row[right..].TrimStart()).IsEqualTo("14:02");
        await Assert.That(row).Length().IsEqualTo(39);
        await Assert.That(elsewhere).DoesNotContain("7502;right");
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
    public async Task A_text_tint_follows_the_scheme_and_survives_being_written_out_again()
    {
        // Arrange
        var t = new Terminal(20, 4);
        t.Palette.Background = 0x000000;
        t.Palette.Foreground = 0xC8C8C8;

        // Act
        Feed(t, "\e[48:5:256:25mx");
        uint bg = t.CellAt(0, 0).Bg;
        uint dark = t.Palette.ResolveBackground(bg);
        (t.Palette.Background, t.Palette.Foreground) = (0xFFFFFF, 0x000000); // a light scheme, chosen afterwards
        uint light = t.Palette.ResolveBackground(bg);

        // Assert
        await Assert.That(dark).IsEqualTo(0x323232u);
        await Assert.That(light).IsEqualTo(0xBFBFBFu);
        await Assert.That(AnsiLine.TermTint(AnsiLine.TextTint(25))).IsEqualTo(bg);
        await Assert.That(AnsiLine.Bg(AnsiLine.TextTint(25))).IsEqualTo("48:5:256:25");
    }

    [Test]
    public async Task The_surface_shows_in_every_built_in_scheme()
    {
        // Arrange
        var surface = AnsiLine.TermTint(new PromptLook(PromptPreset.Powerline, PromptCaps.Round, true, Tints: true).Surface);

        // Act
        var invisible = ColorSchemes.All.Where(scheme =>
        {
            var palette = new Palette { Background = scheme.Background, Foreground = scheme.Foreground };
            return ErikTerm.App.Rendering.Contrast.Ratio(palette.ResolveBackground(surface), scheme.Background) < 1.25;
        }).Select(scheme => scheme.Name);

        // Assert
        await Assert.That(invisible).IsEmpty();
    }

    [Test]
    [Arguments(true, "48:5:256:22")]
    [Arguments(false, ";40m")] // another terminal draws only its own sixteen colours
    public async Task Surface_blocks_are_mixed_from_the_scheme_only_in_erikterm(bool erikterm, string expected)
    {
        // Arrange
        var line = new AnsiLine(PromptShell.None);
        var look = new PromptLook(PromptPreset.Powerline, PromptCaps.Round, true, Tints: erikterm);

        // Act
        PromptRender.Segments(line, [Segment.Of("path", PromptRender.BrightWhite, true, "~/src")], look);

        // Assert
        await Assert.That(line.ToString()).Contains(expected);
    }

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
    public async Task The_prompt_rows_are_known_while_it_is_typed_at_and_not_while_a_command_runs()
    {
        // Arrange: output, then a prompt of two rows with the cursor on its second
        var t = Feed(new Terminal(20, 10), "out\r\n" + A + "bar\r\n> ");

        // Act
        var typing = t.PromptRows;
        var running = Feed(t, "ls\r\n" + C).PromptRows;

        // Assert
        await Assert.That(typing).IsEqualTo((1, 2));
        await Assert.That(running).IsNull();
    }

    [Test]
    [Arguments(0, 1, 44f)]    // a prompt on the first rows: the pill goes below it (2 rows of 20, and the gap of 4)
    [Arguments(5, 6, 8f)]     // a prompt further down: the corner is free
    [Arguments(0, 9, 8f)]     // no room below the prompt: the corner
    [Arguments(-1, -1, 8f)]   // no prompt on screen
    public async Task The_git_pill_stays_clear_of_the_prompt_being_typed_at(int first, int last, float expected)
    {
        // Arrange: a pane of ten rows of 20 pixels; the pill is 30 high and usually 8 below the top
        var pane = new ErikTerm.Ui.RectF(0, 0, 800, 200);
        (int, int)? prompt = first < 0 ? null : (first, last);

        // Act
        float top = ErikTerm.App.WindowFeatures.WindowIntegrations.PillTop(pane, 8, 30, 4, prompt, 20);

        // Assert
        await Assert.That(top).IsEqualTo(expected);
    }

    // ---- Pointing at the bar and clicking it -------------------------------------------------------------------------

    [Test]
    public async Task An_action_survives_its_link_and_a_link_with_another_key_is_no_action()
    {
        // Arrange
        var action = PromptAction.Type("git log --oneline HEAD..origin/main", "3 on main & more: types git log");

        // Act
        string uri = PromptActions.Uri("k3y", action);
        var back = PromptActions.Parse(uri, "k3y");
        var forged = PromptActions.Parse(uri, "other");
        var plain = PromptActions.Parse("https://example.com/?do=type&arg=rm", "k3y");
        var unknownVerb = PromptActions.Parse(PromptActions.Scheme + "k3y?do=run&arg=x&tip=y", "k3y");

        // Assert
        await Assert.That(uri).StartsWith("erikterm-prompt:k3y?do=type&arg=git%20log").And.DoesNotContain(" ");
        await Assert.That(back).IsEqualTo(action);
        await Assert.That(forged).IsNull();
        await Assert.That(plain).IsNull();
        await Assert.That(unknownVerb).IsNull();
        await Assert.That(PromptActions.KeyFor(1).Length).IsEqualTo(24);
    }

    [Test]
    public async Task The_prompts_parts_are_links_only_with_a_key_for_a_shell_in_erikterm()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var settings = new PromptSettings { Names = ["path"] };
        var builder = new PromptBuilder(new FixedGit(null), _ => null);

        // Act
        string inside = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true) with { ActionKey = "k3y" }, settings));
        string elsewhere = Left(builder.Prompt(Input(tmp.Path, 80) with { ActionKey = "k3y" }, settings));
        string off = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true) with { ActionKey = "k3y" }, settings with { Actions = false }));
        string noKey = Left(builder.Prompt(Input(tmp.Path, 80, erikterm: true), settings));

        // Assert: the last folder copies the path; nothing is a link without the key, outside erikterm or when turned off
        await Assert.That(inside).Contains("\e]8;;erikterm-prompt:k3y?do=copy&arg=").And.Contains("\e]8;;\e\\");
        await Assert.That(elsewhere).DoesNotContain("\e]8;");
        await Assert.That(off).DoesNotContain("\e]8;");
        await Assert.That(noKey).DoesNotContain("\e]8;");
        await Assert.That(Visible(inside)).IsEqualTo(Visible(noKey));
    }

    [Test]
    [Arguments("type", "git status\nrm -rf x")]
    [Arguments("type", "git status\r")]
    [Arguments("copy", "/tmp/a\u001b]52;c;eA==\u0007")]
    [Arguments("cd", "/tmp/a\u007f")]
    public async Task A_link_whose_text_holds_a_line_break_or_a_control_character_is_no_action(string verb, string arg)
    {
        // Arrange: signed with the right key, as a program that got hold of the key could print it
        string uri = PromptActions.Uri("k3y", new PromptAction(verb, arg, "tip"));

        // Act
        var action = PromptActions.Parse(uri, "k3y");

        // Assert: a line break typed at the prompt runs the line
        await Assert.That(action).IsNull();
    }

    [Test]
    public async Task The_prompts_own_links_are_told_apart_by_their_scheme()
    {
        // Arrange
        string own = PromptActions.Uri("k3y", PromptAction.Type("git status", "tip"));

        // Act
        // Assert: quick select and the link menu leave these out, whatever key they carry
        await Assert.That(PromptActions.IsPromptLink(own)).IsTrue();
        await Assert.That(PromptActions.IsPromptLink("https://example.com/erikterm-prompt:")).IsFalse();
    }

    [Test]
    [Arguments("/home/u/src", "/home/u")]
    [Arguments("/home", "/")]
    [Arguments("/", null)]
    [Arguments(@"C:\Users\u", @"C:\Users")]
    [Arguments(@"C:\Users", @"C:\")]
    [Arguments(@"C:\", null)]
    [Arguments("/c/Users/u", "/c/Users")]
    [Arguments("src", null)]
    public async Task The_folder_above_keeps_the_separators_the_shell_wrote(string folder, string? expected)
    {
        // Arrange
        // Act
        string? above = PromptBuilder.ParentFolder(folder);

        // Assert: the same on every platform, so a path with / stays one on Windows
        await Assert.That(above).IsEqualTo(expected);
    }

    [Test]
    public async Task A_folder_of_the_path_goes_there_and_the_last_one_copies_the_path()
    {
        // Arrange
        // Act
        var runs = PromptBuilder.PathRuns("~/src/shop/app", 1, "/home/u/src/shop/app", "/home/u");
        var cut = PromptBuilder.PathRuns("~/…/shop/app", 1, "/home/u/src/shop/app", "/home/u");
        PromptAction? Of(List<SegmentRun> list, string text) => list.Single(r => r.Text == text).Action;

        // Assert: each folder goes to itself; with folders left out only the home folder and the ones after the gap are known
        await Assert.That(string.Concat(runs.Select(r => r.Text))).IsEqualTo("~/src/shop/app");
        await Assert.That(Of(runs, "~")).IsEqualTo(PromptAction.Cd("/home/u", "cd ~"));
        await Assert.That(Of(runs, "src")).IsEqualTo(PromptAction.Cd("/home/u/src", "cd ~/src"));
        await Assert.That(Of(runs, "shop")).IsEqualTo(PromptAction.Cd("/home/u/src/shop", "cd ~/src/shop"));
        await Assert.That(Of(runs, "app")).IsEqualTo(PromptAction.Copy("/home/u/src/shop/app", "Copy the path"));
        await Assert.That(Of(cut, "~")).IsEqualTo(PromptAction.Cd("/home/u", "cd ~"));
        await Assert.That(Of(cut, "shop")).IsEqualTo(PromptAction.Cd("/home/u/src/shop", "cd ~/…/shop"));
        await Assert.That(cut.Where(r => r.Text.Contains('…')).All(r => r.Action is null)).IsTrue();
    }

    [Test]
    public async Task The_git_blocks_parts_type_their_command()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        var head = GitHead.Find(tmp.Path)!;
        var status = new GitStatusInfo { Upstream = "origin/main", Ahead = 2, Behind = 1, Working = new GitCounts { Modified = 3 } };
        var builder = new PromptBuilder(new FixedGit(null), _ => null);

        // Act
        var segment = builder.GitSegment(new GitPromptInfo("main", false, status, 0, 0), GitFacts.Read(head), head, new GitSegmentOptions(), nerd: false);
        string? Typed(string text) => segment.Runs.Single(r => r.Text == text).Action is { Verb: "type" } a ? a.Arg : null;

        // Assert
        await Assert.That(string.Concat(segment.Runs.Select(r => r.Text))).IsEqualTo("main ↑2 ↓1 ●3");
        await Assert.That(Typed("main")).IsEqualTo("git switch ");
        await Assert.That(Typed("↑2")).IsEqualTo("git push");
        await Assert.That(Typed("↓1")).IsEqualTo("git pull");
        await Assert.That(Typed("●3")).IsEqualTo("git status");
    }

    [Test]
    public async Task Nothing_is_typed_yet_only_at_an_empty_prompt()
    {
        // Arrange
        var empty = Feed(new Terminal(40, 6), A + "bar\r\n> " + B);
        var typed = Feed(new Terminal(40, 6), A + "bar\r\n> " + B + "git");
        var running = Feed(new Terminal(40, 6), A + "> " + B + "ls\r\n" + C);

        // Act
        // Assert
        await Assert.That(PromptClick.NothingTyped(empty)).IsTrue();
        await Assert.That(PromptClick.NothingTyped(typed)).IsFalse();
        await Assert.That(PromptClick.NothingTyped(running)).IsFalse();
    }

    // ---- The running command's time, and when a command ended --------------------------------------------------------

    [Test]
    public async Task A_running_command_says_when_it_started_and_which_row_it_was_entered_on()
    {
        // Arrange: a prompt on the second row, a command entered there
        var t = Feed(new Terminal(40, 6), "out\r\n" + A + "> " + B);
        long before = t.CommandStartedAt;

        // Act
        long at = Environment.TickCount64;
        Feed(t, "sleep 5\r\n" + C);
        long started = t.CommandStartedAt, row = t.RunningCommandRow;
        Feed(t, D);

        // Assert
        await Assert.That(before).IsEqualTo(-1);
        await Assert.That(started).IsGreaterThanOrEqualTo(at);
        await Assert.That(row).IsEqualTo(t.ScreenTopLine + 1);
        await Assert.That((t.CommandStartedAt, t.RunningCommandRow)).IsEqualTo((-1L, -1L));
    }

    [Test]
    public async Task The_hover_text_of_a_finished_command_says_when_it_ended_and_how_long_it_ran()
    {
        // Arrange
        var t = Feed(new Terminal(40, 6), A + "> " + B + "make\r\n" + C + "built\r\n" + "\e]133;D;2\e\\" + A + "> ");
        var block = t.CommandAt(t.ScreenTopLine + 1)!.Value;

        // Act
        string text = ErikTerm.App.WindowFeatures.WindowPrompts.DescribeBlock(t, block);
        var ended = t.CommandEndedUtc(block.PromptLine);

        // Assert: the command, its output, its exit status, then the time it ended and how long it took
        await Assert.That(ended).IsNotNull();
        await Assert.That(text).StartsWith("make · 1 line · exit 2 · " + ended!.Value.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " · took 0.");
        await Assert.That(t.UsedColumns(t.ScreenTopLine)).IsEqualTo(6);
    }

    // ---- A click in the command line ---------------------------------------------------------------------------------

    private const string B = "\e]133;B\e\\";

    [Test]
    [Arguments(6, 1, "\e[D\e[D\e[D\e[D\e[D\e[D")]   // on the "c" of commit: six to the left from the end
    [Arguments(30, 1, "")]                                   // past the text: the end, where the cursor is
    [Arguments(0, 1, "\e[D\e[D\e[D\e[D\e[D\e[D\e[D\e[D\e[D\e[D")] // on the marker: the start of the command
    [Arguments(3, 0, null)]                                  // the row above (the bar): an ordinary click
    public async Task A_click_in_the_command_being_typed_gives_the_arrow_keys_to_get_there(int col, int row, string? expected)
    {
        // Arrange: a bar, then "> " and the command "git commit" with the cursor at its end
        var t = Feed(new Terminal(40, 6), A + "bar\r\n> " + B + "git commit");

        // Act
        string? keys = PromptClick.Keys(t, col, row);

        // Assert
        await Assert.That(keys).IsEqualTo(expected);
    }

    [Test]
    public async Task A_click_follows_a_command_that_wraps_and_counts_a_wide_character_once()
    {
        // Arrange: ten columns; "> " and "echo 日本 abcdef" wrap onto a second row, the cursor at the end
        var t = Feed(new Terminal(10, 6), A + "> " + B + "echo 日本 abcdef");

        // Act: the "e" of echo is 14 characters back (the two wide ones count once each)
        string? first = PromptClick.Keys(t, 2, 0);
        Feed(t, "\e[?1h"); // the shell asked for application cursor keys
        string? application = PromptClick.Keys(t, 2, 0);

        // Assert
        await Assert.That(first).IsEqualTo(string.Concat(Enumerable.Repeat("\e[D", 14)));
        await Assert.That(application).IsEqualTo(string.Concat(Enumerable.Repeat("\eOD", 14)));
    }

    [Test]
    public async Task A_click_is_left_alone_while_a_command_runs_or_a_program_takes_the_mouse()
    {
        // Arrange
        var running = Feed(new Terminal(40, 6), A + "> " + B + "sleep 5\r\n" + C);
        var mouse = Feed(new Terminal(40, 6), A + "> " + B + "git\e[?1000h");
        var noMark = Feed(new Terminal(40, 6), A + "> git");

        // Act
        // Assert
        await Assert.That(PromptClick.Keys(running, 3, 0)).IsNull();
        await Assert.That(PromptClick.Keys(mouse, 3, 0)).IsNull();
        await Assert.That(PromptClick.Keys(noMark, 3, 0)).IsNull();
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
