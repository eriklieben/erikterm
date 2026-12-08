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
    public List<SegmentRun> Runs => runs;

    public static Segment Of(string name, int color, bool surface, string text) =>
        new(name, color, surface, [new SegmentRun(text)]);
}

/// <summary>
/// Draws segments in a <see cref="PromptPreset"/> with <see cref="PromptCaps"/>. Only palette colours: a solid block is
/// reverse video, so its text takes the scheme's background whatever the scheme; the surface is ANSI black (40), dim text
/// bright black (90). The powerline separators (U+E0B0–E0BF) are drawn by erikterm itself to fill the cell exactly.
/// </summary>
internal static class PromptRender
{
    public const int Black = 0, Red = 1, Green = 2, Yellow = 3, Blue = 4, Magenta = 5, Cyan = 6, White = 7, Gray = 8, BrightWhite = 15;
    /// <summary>Behind the surface blocks and pills.</summary>
    public const int Surface = Black;

    // Nerd Font powerline glyphs: right-pointing arrow, rounded left and right caps.
    public const string Arrow = "\uE0B0", ThinArrow = "\uE0B1", RoundLeft = "\uE0B6", RoundRight = "\uE0B4";
    public const string Dot = " · ";
    /// <summary>Cells in a context bar.</summary>
    public const int BarCells = 10;

    /// <summary>
    /// Draws <paramref name="segments"/>: the block-style ones in <paramref name="preset"/>'s row, then the plain and pill
    /// ones after it. Plain and compact draw everything as text. Ends with default colours.
    /// </summary>
    public static void Segments(AnsiLine line, IReadOnlyList<Segment> segments, PromptPreset preset, PromptCaps caps, bool nerd)
    {
        if (segments.Count == 0) return;
        if (preset is PromptPreset.Plain or PromptPreset.Compact)
        {
            Joined(line, segments, Dot);
            line.Reset();
            return;
        }
        var blocks = new List<Segment>(segments.Count);
        foreach (var s in segments) if (s.Style == SegmentStyle.Block) blocks.Add(s);
        if (blocks.Count > 0)
        {
            switch (preset)
            {
                case PromptPreset.Chevrons: Chevrons(line, blocks, nerd); break;
                case PromptPreset.Pills: Pills(line, blocks, caps, nerd); break;
                default: Powerline(line, blocks, caps, nerd); break;
            }
        }
        Tail(line, segments, blocks.Count == 0, caps, nerd);
        line.Reset();
    }

    /// <summary>After the blocks: plain segments as text (joined with dim dots), pill segments as capsules.</summary>
    private static void Tail(AnsiLine line, IReadOnlyList<Segment> segments, bool first, PromptCaps caps, bool nerd)
    {
        bool plainBefore = false;
        foreach (var s in segments)
        {
            if (s.Style == SegmentStyle.Block) continue;
            line.Reset();
            bool pill = s.Style == SegmentStyle.Pill;
            if (!pill && plainBefore) line.Style(Gray).Text(" ·");
            if (!first) line.Text(" "); // a plain segment before means it isn't the first
            if (pill) Pill(line, s, s.Color, caps, nerd, onSurface: true);
            else Runs(line, s, AnsiLine.Default, solid: false);
            plainBefore = !pill;
            first = false;
        }
    }

    /// <summary>Plain text in each segment's colour, joined with dim separators.</summary>
    public static void Joined(AnsiLine line, IReadOnlyList<Segment> segments, string separator)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            if (i > 0) line.Style(Gray).Text(separator);
            Runs(line, segments[i], AnsiLine.Default, solid: false);
        }
    }

    /// <summary>What a block is filled with: its colour when solid, else the surface.</summary>
    public static int Fill(Segment s) => s.Surface ? Surface : s.Color;

    /// <summary>
    /// Blocks with a space either side of the text and an arrow into the next (a thin one between blocks of the same fill,
    /// the surface ones). Round: a half circle before the first;
    /// sharp: no cap before; none: no cap before and no arrow after the last.
    /// </summary>
    private static void Powerline(AnsiLine line, List<Segment> blocks, PromptCaps caps, bool nerd)
    {
        if (nerd && caps == PromptCaps.Round) line.Style(Fill(blocks[0])).Text(RoundLeft);
        for (int i = 0; i < blocks.Count; i++)
        {
            Body(line, blocks[i]);
            if (!nerd) continue;
            if (i + 1 < blocks.Count && Fill(blocks[i]) == Fill(blocks[i + 1])) line.Style(Gray, Fill(blocks[i])).Text(ThinArrow); // two surface blocks: an arrow would vanish
            else if (i + 1 < blocks.Count) line.Style(Fill(blocks[i]), Fill(blocks[i + 1])).Text(Arrow);
            else if (caps != PromptCaps.None) line.Style(Fill(blocks[i])).Text(Arrow);
        }
    }

    /// <summary>
    /// Chevrons with a gap of the terminal's background between them: the first block's left edge is flat, the others have a
    /// notch (an arrow in the background's colour on the block, through reverse video), each ends in an arrow.
    /// </summary>
    private static void Chevrons(AnsiLine line, List<Segment> blocks, bool nerd)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            if (i > 0)
            {
                line.Reset().Text(" ");
                if (nerd) line.Style(Fill(blocks[i]), AnsiLine.Default, reverse: true).Text(Arrow);
            }
            Body(line, blocks[i]);
            if (nerd) line.Style(Fill(blocks[i])).Text(Arrow);
        }
    }

    /// <summary>Each block a capsule of its own, a space between them.</summary>
    private static void Pills(AnsiLine line, List<Segment> blocks, PromptCaps caps, bool nerd)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            if (i > 0) line.Reset().Text(" ");
            Pill(line, blocks[i], Fill(blocks[i]), caps, nerd, onSurface: false);
        }
    }

    /// <summary>
    /// One capsule: round half circles either side, sharp (an arrow after), or none. <paramref name="onSurface"/>: a pill
    /// segment after the blocks, its text in its colour on the surface.
    /// </summary>
    private static void Pill(AnsiLine line, Segment s, int fill, PromptCaps caps, bool nerd, bool onSurface)
    {
        int bg = onSurface ? Surface : fill;
        if (nerd && caps == PromptCaps.Round) line.Style(bg).Text(RoundLeft);
        if (onSurface)
        {
            line.Style(s.Color, Surface).Text(" ");
            Runs(line, s, Surface, solid: false);
            line.Style(s.Color, Surface).Text(" ");
        }
        else Body(line, s);
        if (!nerd || caps == PromptCaps.None) return;
        line.Style(bg).Text(caps == PromptCaps.Round ? RoundRight : Arrow);
    }

    /// <summary>A block's inside: a space, its runs, a space.</summary>
    private static void Body(AnsiLine line, Segment s)
    {
        BlockStyle(line, s).Text(" ");
        Runs(line, s, s.Surface ? Surface : AnsiLine.Default, solid: !s.Surface);
        BlockStyle(line, s).Text(" ");
    }

    private static AnsiLine BlockStyle(AnsiLine line, Segment s) =>
        s.Surface ? line.Style(s.Color, Surface) : line.Style(s.Color, AnsiLine.Default, reverse: true);

    /// <summary>
    /// The segment's runs. In a solid block a run without a colour of its own takes the scheme's background (reverse
    /// video); one with a colour (an icon) is that colour on the block. Bars are a row of cells.
    /// </summary>
    private static void Runs(AnsiLine line, Segment s, int bg, bool solid)
    {
        foreach (var run in s.Runs)
        {
            int color = run.Color == SegmentRun.SegmentColor ? s.Color : run.Color;
            if (run.Bar is { } fill) Bar(line, fill, color, Gray);
            else
            {
                if (solid && run.Color == SegmentRun.SegmentColor) line.Style(s.Color, AnsiLine.Default, reverse: true);
                else if (solid) line.Style(color, s.Color);
                else line.Style(color, bg);
                line.Text(run.Text);
            }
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
