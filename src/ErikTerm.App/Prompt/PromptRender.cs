using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>
/// One coloured run of a segment's text. <see cref="Color"/>: its own colour (<see cref="SegmentColor"/>: the segment's).
/// <see cref="Bar"/> set: a bar of that fill (0–1) in <see cref="Color"/> instead of text.
/// </summary>
internal readonly record struct SegmentRun(string Text, int Color = SegmentRun.SegmentColor, double? Bar = null)
{
    /// <summary>The run takes the segment's colour.</summary>
    public const int SegmentColor = -2;

    /// <summary>The segment's icon, or its word without Nerd Font glyphs: what a quiet segment keeps in colour.</summary>
    public bool Lead { get; init; }

    /// <summary>
    /// Stands out from the runs around it: bold, and on the surface or as plain text in the terminal's own text colour
    /// (the repository's folder and the last folder of the path).
    /// </summary>
    public bool Strong { get; init; }

    /// <summary>What pointing at the run says and a click on it does, inside erikterm (<see cref="PromptActions"/>).</summary>
    public PromptAction? Action { get; init; }
}

/// <summary>
/// One segment as the presets draw it. A block is either solid (<see cref="Surface"/> false: filled with
/// <see cref="Color"/>, its text in the scheme's background through reverse video) or on the surface (ANSI black, text in
/// <see cref="Color"/>). <see cref="Style"/> says whether it is in the row of blocks, plain text after them, or a pill of
/// its own after them; <see cref="Align"/> puts a prompt segment on the right.
/// </summary>
internal sealed class Segment(string name, int color, bool surface, List<SegmentRun> runs)
{
    public string Name => name;
    public int Color { get; set; } = color;
    public bool Surface { get; set; } = surface;
    public SegmentStyle Style { get; set; } = SegmentStyle.Block;
    public SegmentAlign Align { get; set; } = SegmentAlign.Left;
    public List<SegmentRun> Runs { get; set; } = runs;

    /// <summary>On a crowded right side the segment with the lowest number gives way first.</summary>
    public int Keep { get; set; } = 50;

    /// <summary>A shorter form for a crowded right side (an icon and ⟳), or null: the segment is left out then.</summary>
    public List<SegmentRun>? Short { get; set; }

    /// <summary>
    /// The runs for a block that is wider than the terminal by itself, cut to the columns given (the path leaves folders
    /// out, git cuts the branch name), or null: the text is cut at its end.
    /// </summary>
    public Func<int, List<SegmentRun>>? Narrow { get; set; }

    public static Segment Of(string name, int color, bool surface, string text) =>
        new(name, color, surface, [new SegmentRun(text)]);

    /// <summary>An icon (or its word) and the text after it.</summary>
    public static Segment Of(string name, int color, bool surface, string lead, string text) =>
        new(name, color, surface, lead.Length > 0 ? [new SegmentRun(lead) { Lead = true }, new SegmentRun(text)] : [new SegmentRun(text)]);
}

/// <summary>How segments are drawn: the preset, the blocks' ends, Nerd Font glyphs, and in erikterm soft fills and a surface mixed from the scheme (<paramref name="Tints"/>).</summary>
internal readonly record struct PromptLook(PromptPreset Preset, PromptCaps Caps, bool Nerd, bool Soft = false, bool Tints = false)
{
    /// <summary>
    /// Behind the surface blocks and pills. ANSI black is the scheme's own background in some schemes and a black slab in
    /// others; erikterm mixes a step from the background towards the text instead, which shows in every scheme.
    /// </summary>
    public int Surface => Tints ? AnsiLine.TextTint(PromptRender.SurfacePercent) : PromptRender.Black;

    /// <summary>The empty part of a bar and the thin line between two surface blocks, a step further than <see cref="Surface"/>.</summary>
    public int Track => Tints ? AnsiLine.TextTint(PromptRender.TrackPercent) : PromptRender.Gray;

    public bool Text => Preset is PromptPreset.Plain or PromptPreset.Compact;
}

/// <summary>
/// Draws segments in a <see cref="PromptPreset"/> with <see cref="PromptCaps"/>. Only palette colours: a solid block is
/// reverse video, so its text takes the scheme's background whatever the scheme; the surface is ANSI black (40) or, in
/// erikterm, a mix of the scheme's text and background (<see cref="PromptLook.Surface"/>), dim text bright black (90). The powerline separators (U+E0B0–E0BF) are drawn by erikterm itself to fill the cell exactly.
/// </summary>
internal static class PromptRender
{
    public const int Black = 0, Red = 1, Green = 2, Yellow = 3, Blue = 4, Magenta = 5, Cyan = 6, White = 7, Gray = 8, BrightWhite = 15;
    /// <summary>How much of the text colour the surface and a bar's empty part take, in percent.</summary>
    public const int SurfacePercent = 22, TrackPercent = 34;

    // Nerd Font powerline glyphs: right-pointing arrow, rounded left and right caps.
    public const string Arrow = "\uE0B0", ThinArrow = "\uE0B1", RoundLeft = "\uE0B6", RoundRight = "\uE0B4";
    public const string Dot = " · ";
    /// <summary>Cells in a context bar.</summary>
    public const int BarCells = 10;

    /// <summary>How much of a block's colour a soft fill takes, in percent.</summary>
    public const int SoftPercent = 24;

    /// <summary>
    /// Draws <paramref name="segments"/>: the block-style ones in <paramref name="preset"/>'s row, then the plain, quiet
    /// and pill ones after it. Plain and compact draw everything as text. Ends with default colours.
    /// </summary>
    public static void Segments(AnsiLine line, IReadOnlyList<Segment> segments, PromptPreset preset, PromptCaps caps, bool nerd) =>
        Segments(line, segments, new PromptLook(preset, caps, nerd));

    public static void Segments(AnsiLine line, IReadOnlyList<Segment> segments, PromptLook look)
    {
        if (segments.Count == 0) return;
        if (look.Text)
        {
            Joined(line, segments, Dot);
            line.Reset();
            return;
        }
        var blocks = new List<Segment>(segments.Count);
        foreach (var s in segments) if (s.Style == SegmentStyle.Block) blocks.Add(s);
        if (blocks.Count > 0)
        {
            switch (look.Preset)
            {
                case PromptPreset.Chevrons: Chevrons(line, blocks, look); break;
                case PromptPreset.Pills: Pills(line, blocks, look); break;
                default: Powerline(line, blocks, look); break;
            }
        }
        Tail(line, segments, blocks.Count == 0, look);
        line.Reset();
    }

    /// <summary>Columns <paramref name="segments"/> take when drawn in <paramref name="look"/>.</summary>
    public static int Measure(IReadOnlyList<Segment> segments, PromptLook look)
    {
        var line = new AnsiLine(PromptShell.None);
        Segments(line, segments, look);
        return line.Width;
    }

    /// <summary>
    /// <paramref name="segments"/> in rows of at most <paramref name="width"/> columns, broken between blocks only: a block
    /// that doesn't fit after the ones before it starts a row of its own, whole. One that is wider than
    /// <paramref name="width"/> by itself is cut to fit (<see cref="Segment.Narrow"/>, else at its end). Segments that
    /// aren't blocks stay with the last row. One row when <paramref name="width"/> isn't known (0) or the look is text.
    /// </summary>
    public static List<List<Segment>> Rows(IReadOnlyList<Segment> segments, PromptLook look, int width)
    {
        var rows = new List<List<Segment>> { new(segments.Count) };
        if (width <= 0 || look.Text)
        {
            rows[0].AddRange(segments);
            return rows;
        }
        foreach (var s in segments)
        {
            var row = rows[^1];
            if (s.Style != SegmentStyle.Block)
            {
                row.Add(s);
                continue;
            }
            row.Add(s);
            if (Measure(row, look) <= width) continue;
            if (row.Count > 1)
            {
                row.RemoveAt(row.Count - 1);
                row = [s];
                rows.Add(row);
            }
            int over = Measure(row, look) - width;
            if (over > 0) Shorten(s, over);
        }
        return rows;
    }

    /// <summary>Takes at least <paramref name="over"/> columns off a block that is too wide by itself.</summary>
    private static void Shorten(Segment s, int over)
    {
        int text = s.Runs.Where(r => r.Bar is null).Sum(r => Columns(r.Text));
        int room = Math.Max(4, text - over);
        if (s.Narrow is { } narrow)
        {
            s.Runs = narrow(room);
            return;
        }
        for (int i = s.Runs.Count - 1; i >= 0 && over > 0; i--)
        {
            var run = s.Runs[i];
            if (run.Bar is not null || run.Lead) continue;
            int had = Columns(run.Text);
            string cut = ClipEnd(run.Text, Math.Max(1, had - over));
            over -= had - Columns(cut);
            s.Runs[i] = run with { Text = cut };
        }
    }

    /// <summary>Columns of <paramref name="text"/> as the terminal counts them.</summary>
    public static int Columns(string text)
    {
        int n = 0;
        foreach (var rune in text.EnumerateRunes()) n += ErikTerm.Core.CharWidth.Of(rune.Value);
        return n;
    }

    /// <summary><paramref name="text"/> cut to <paramref name="max"/> columns, ending in an ellipsis when it was cut.</summary>
    public static string ClipEnd(string text, int max)
    {
        if (Columns(text) <= max) return text;
        var sb = new System.Text.StringBuilder(max);
        int used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            int w = ErikTerm.Core.CharWidth.Of(rune.Value);
            if (used + w > max - 1) break;
            sb.Append(rune.ToString());
            used += w;
        }
        return sb.ToString().TrimEnd() + "…";
    }

    /// <summary>
    /// <paramref name="text"/> cut to <paramref name="max"/> columns by leaving out its middle: a branch name keeps its
    /// start and its end, which is where names of branches differ.
    /// </summary>
    public static string ClipMiddle(string text, int max)
    {
        if (text.Length <= max || max < 5) return text.Length <= max ? text : ClipEnd(text, max);
        int head = (max - 1) * 3 / 5, tail = max - 1 - head;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }

    /// <summary>
    /// After the blocks: plain and quiet segments as text, pill segments as capsules. Quiet ones have two spaces between
    /// them, a plain one a dim dot.
    /// </summary>
    private static void Tail(AnsiLine line, IReadOnlyList<Segment> segments, bool first, PromptLook look)
    {
        Segment? before = null;
        foreach (var s in segments)
        {
            if (s.Style == SegmentStyle.Block) continue;
            line.Reset();
            bool pill = s.Style == SegmentStyle.Pill;
            if (before is not null) TextGap(line, before, s);
            else if (!first) line.Text(" ");
            if (pill) Pill(line, s, s.Color, look, onSurface: true);
            else Runs(line, s, AnsiLine.Default, s.Style == SegmentStyle.Quiet ? RunMode.Quiet : RunMode.Text);
            before = s;
            first = false;
        }
    }

    /// <summary>Between two segments drawn as text: two spaces between quiet ones, else a dim dot.</summary>
    private static void TextGap(AnsiLine line, Segment before, Segment next)
    {
        if (before.Style == SegmentStyle.Pill || next.Style == SegmentStyle.Pill) line.Reset().Text(" ");
        else if (before.Style == SegmentStyle.Quiet && next.Style == SegmentStyle.Quiet) line.Reset().Text("  ");
        else line.Style(Gray).Text(Dot);
    }

    /// <summary>Text in each segment's colour (a quiet one: its icon only), joined with dim separators.</summary>
    public static void Joined(AnsiLine line, IReadOnlyList<Segment> segments, string separator)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            bool quiet = segments[i].Style == SegmentStyle.Quiet;
            if (i > 0 && quiet && segments[i - 1].Style == SegmentStyle.Quiet) line.Reset().Text("  ");
            else if (i > 0) line.Style(Gray).Text(separator);
            Runs(line, segments[i], AnsiLine.Default, quiet ? RunMode.Quiet : RunMode.Text);
        }
    }

    /// <summary>What a block is filled with in <paramref name="look"/>: the surface, its colour, or a soft tint of it.</summary>
    public static int Fill(Segment s, PromptLook look)
    {
        if (s.Surface) return look.Surface;
        return look.Soft && s.Color is >= 0 and < 16 ? AnsiLine.Tint(s.Color, SoftPercent) : s.Color;
    }

    /// <summary>
    /// Blocks with a space either side of the text and an arrow into the next (a thin one between blocks of the same fill,
    /// the surface ones). Round: a half circle before the first and after the last; sharp: no cap before and an arrow after
    /// the last; none: no cap before and no arrow after the last.
    /// </summary>
    private static void Powerline(AnsiLine line, List<Segment> blocks, PromptLook look)
    {
        bool nerd = look.Nerd;
        if (nerd && look.Caps == PromptCaps.Round) line.Style(Fill(blocks[0], look)).Text(RoundLeft);
        for (int i = 0; i < blocks.Count; i++)
        {
            Body(line, blocks[i], look);
            if (!nerd) continue;
            int fill = Fill(blocks[i], look);
            if (i + 1 < blocks.Count && fill == Fill(blocks[i + 1], look)) line.Style(look.Track, fill).Text(ThinArrow); // two blocks of one fill: an arrow would vanish
            else if (i + 1 < blocks.Count) line.Style(fill, Fill(blocks[i + 1], look)).Text(Arrow);
            else if (look.Caps != PromptCaps.None) line.Style(fill).Text(look.Caps == PromptCaps.Round ? RoundRight : Arrow);
        }
    }

    /// <summary>
    /// Chevrons with a gap of the terminal's background between them: the first block's left edge is flat, the others have a
    /// notch (an arrow in the background's colour on the block, through reverse video), each ends in an arrow.
    /// </summary>
    private static void Chevrons(AnsiLine line, List<Segment> blocks, PromptLook look)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            int fill = Fill(blocks[i], look);
            if (i > 0)
            {
                line.Reset().Text(" ");
                if (look.Nerd) line.Style(fill, AnsiLine.Default, reverse: true).Text(Arrow);
            }
            Body(line, blocks[i], look);
            if (look.Nerd) line.Style(fill).Text(Arrow);
        }
    }

    /// <summary>Each block a capsule of its own, a space between them.</summary>
    private static void Pills(AnsiLine line, List<Segment> blocks, PromptLook look)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            if (i > 0) line.Reset().Text(" ");
            Pill(line, blocks[i], Fill(blocks[i], look), look, onSurface: false);
        }
    }

    /// <summary>
    /// One capsule: round half circles either side, sharp (an arrow after), or none. <paramref name="onSurface"/>: a pill
    /// segment after the blocks, its text in its colour on the surface.
    /// </summary>
    private static void Pill(AnsiLine line, Segment s, int fill, PromptLook look, bool onSurface)
    {
        int bg = onSurface ? look.Surface : fill;
        if (look.Nerd && look.Caps == PromptCaps.Round) line.Style(bg).Text(RoundLeft);
        if (onSurface)
        {
            line.Style(s.Color, bg).Text(" ");
            Runs(line, s, bg, RunMode.Text, look.Track);
            line.Style(s.Color, bg).Text(" ");
        }
        else Body(line, s, look);
        if (!look.Nerd || look.Caps == PromptCaps.None) return;
        line.Style(bg).Text(look.Caps == PromptCaps.Round ? RoundRight : Arrow);
    }

    /// <summary>A block's inside: a space, its runs, a space.</summary>
    private static void Body(AnsiLine line, Segment s, PromptLook look)
    {
        int fill = Fill(s, look);
        bool soft = !s.Surface && fill != s.Color;
        BlockStyle(line, s, fill, soft).Text(" ");
        if (s.Surface) Runs(line, s, fill, RunMode.Text, look.Track);
        else Runs(line, s, fill, soft ? RunMode.Soft : RunMode.Solid, look.Track);
        BlockStyle(line, s, fill, soft).Text(" ");
    }

    private static AnsiLine BlockStyle(AnsiLine line, Segment s, int fill, bool soft)
    {
        if (s.Surface || soft) return line.Style(s.Color, fill);
        return line.Style(s.Color, AnsiLine.Default, reverse: true);
    }

    /// <summary>How a segment's runs take their colours.</summary>
    private enum RunMode
    {
        /// <summary>Text on the surface or on the terminal's background: each run in its colour.</summary>
        Text,
        /// <summary>A solid block: runs without a colour of their own in the scheme's background (reverse video).</summary>
        Solid,
        /// <summary>A soft block: runs without a colour of their own in the block's colour, on its tint.</summary>
        Soft,
        /// <summary>Quiet text: the icon in the segment's colour, the rest dim.</summary>
        Quiet,
    }

    /// <summary>
    /// The segment's runs on <paramref name="bg"/> (a solid block: its own colour). A run with a colour of its own (an
    /// icon, a count) keeps it in every mode. Bars are a row of cells, the empty ones in <paramref name="track"/>.
    /// </summary>
    private static void Runs(AnsiLine line, Segment s, int bg, RunMode mode, int track = Gray)
    {
        foreach (var run in s.Runs)
        {
            bool own = run.Color != SegmentRun.SegmentColor;
            int color = own ? run.Color : s.Color;
            if (run.Bar is { } fill)
            {
                Bar(line, fill, color, track);
                continue;
            }
            switch (mode)
            {
                case RunMode.Solid when !own: line.Style(s.Color, AnsiLine.Default, reverse: true, bold: run.Strong); break;
                case RunMode.Solid: line.Style(color, s.Color, bold: run.Strong); break;
                case RunMode.Quiet when !own && !run.Lead: line.Style(BrightWhite, bg, bold: run.Strong); break;
                case RunMode.Text when run.Strong && !own: line.Style(AnsiLine.Default, bg, bold: true); break;
                default: line.Style(color, bg, bold: run.Strong); break;
            }
            if (run.Action is { } action && line.ActionKey is { } key) line.Link(PromptActions.Uri(key, action)).Text(run.Text).Link(null);
            else line.Text(run.Text);
        }
    }

    /// <summary><see cref="BarCells"/> cells: the filled ones in <paramref name="color"/>, the rest in <paramref name="track"/>.</summary>
    public static void Bar(AnsiLine line, double fill, int color, int track)
    {
        int filled = (int)Math.Round(Math.Clamp(fill, 0, 1) * BarCells);
        if (filled > 0) line.Style(color, color).Spaces(filled);
        if (filled < BarCells) line.Style(track, track).Spaces(BarCells - filled);
    }

    /// <summary>Green below half, yellow below 80 %, red from there: how full a context or a limit is.</summary>
    public static int Level(double fraction) => fraction switch
    {
        < 0.5 => Green,
        < 0.8 => Yellow,
        _ => Red,
    };
}
