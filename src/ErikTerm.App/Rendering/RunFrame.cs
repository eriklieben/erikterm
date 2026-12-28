using System.Globalization;
using ErikTerm.App.Notifications;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>What a command pane's frame says.</summary>
/// <param name="ClosesIn">Seconds until it closes by itself; null: it isn't counting down.</param>
internal readonly record struct RunLabel(string Command, bool Ended, int? ExitCode, long Ms, int? ClosesIn)
{
    public static RunLabel Of<TPane>(TPane pane, RunPane run, long now) where TPane : class, Teammates.ITeammatePane<TPane> =>
        new(run.Command, pane.Held, pane.ExitCode, pane.ProgramMs(now), pane.Held && run.CloseAt is { } at ? SecondsLeft(at - now) : null);

    /// <summary>4001 ms left still reads "5s": the number shown is never 0 while the pane is there.</summary>
    public static int SecondsLeft(long ms) => (int)Math.Max(1, (ms + 999) / 1000);

    /// <summary>The state after the command, the fullest first; a narrow pane shows a later one.</summary>
    public string[] States()
    {
        string time = CommandNotice.Duration(Ms);
        if (!Ended) return [$"running · {time}", time];
        string status = ExitCode is { } code ? "exit " + code.ToString(CultureInfo.InvariantCulture) : "ended";
        if (ClosesIn is not { } left) return [$"{status} · {time}", status];
        return [$"{status} · {time} · closes in {left}s", $"{time} · closes in {left}s", $"closes in {left}s", status];
    }

    /// <summary>
    /// The command and state that fit in <paramref name="room"/>: the fullest state that leaves the command at least a
    /// few letters, then a state alone, then nothing (the icon still says how it stands).
    /// </summary>
    public (string Command, string State) Fit(float room, Func<string, float> measure, Func<string, float, string> ellipsize)
    {
        var states = States();
        float full = measure(Command), least = MathF.Min(full, measure("command …"));
        foreach (string state in states)
        {
            float left = room - measure(Separator + state);
            if (left >= least) return (full <= left ? Command : ellipsize(Command, left), state);
        }
        return ("", Array.Find(states, s => measure(s) <= room) ?? "");
    }

    public const string Separator = " · ";
}

/// <summary>What the last line of an ended command pane offers; Minimize is also the button in the top line.</summary>
internal enum RunHint { Again, Close, Keep, Minimize }

/// <summary>
/// The frame of a command pane (`erikterm cli run`), which tells it from an ordinary pane in any theme and without
/// colour: a thin dashed line all around, in a muted accent, with the command and its state in the top line and, once
/// the program ended, the keys in the bottom one. A pane the user keeps gets an unbroken line. The frame has room of
/// its own (<see cref="Room"/>), so it never covers output, and that room stays the same when the program ends, so the
/// output doesn't move either.
/// </summary>
internal static class RunFrame
{
    /// <summary>Lays <paramref name="pane"/> out in <paramref name="r"/>: what is left for its terminal, all of it for an ordinary pane.</summary>
    public static RectI Place(Pane pane, RectI r, Theme th, int cellHeight)
    {
        pane.FrameRoom = pane.Run is null or { Todo: not null } ? default : Room(r, th, cellHeight);
        return Inner(r, pane.FrameRoom);
    }

    /// <summary>The room on each side. A low pane gives up the bottom line, then the top one, for its rows.</summary>
    public static Padding Room(RectI outer, Theme th, int cellHeight)
    {
        int line = (int)MathF.Round(th.UiPx * 1.6f), thin = (int)MathF.Round(th.S(5)), side = (int)MathF.Round(th.S(8));
        int top = outer.H >= line + thin + cellHeight ? line : thin;
        int bottom = outer.H >= 2 * line + 3 * cellHeight ? line : thin;
        return new Padding(side, top, side, bottom);
    }

    public static RectI Inner(RectI r, Padding room) =>
        new(r.X + room.Left, r.Y + room.Top, Math.Max(1, r.W - room.Left - room.Right), Math.Max(1, r.H - room.Top - room.Bottom));

    public static RectF Outer(RectF inner, Padding room) =>
        new(inner.X - room.Left, inner.Y - room.Top, inner.W + room.Left + room.Right, inner.H + room.Top + room.Bottom);

    public static void Draw(DrawList dl, Theme th, Pane pane, RunPane run, bool focused, long now)
    {
        float a = pane.Appear.Value(now);
        var room = pane.FrameRoom;
        var outer = Outer(pane.Rect.Value(now), room);
        run.Hints.Clear();
        if (a <= 0.01f || room.Left == 0 || outer.W < th.S(40)) return;

        var label = RunLabel.Of(pane, run, now);
        float x0 = MathF.Round(outer.X + th.S(1)), x1 = MathF.Round(outer.Right - th.S(1));
        float y0 = MathF.Round(outer.Y + room.Top / 2f), y1 = MathF.Round(outer.Bottom - room.Bottom / 2f);
        var pen = new Pen(dl, LineColor(th, label, focused), a, MathF.Max(1, MathF.Round(th.S(1.2f))), run.Pinned ? 0 : MathF.Round(th.S(5)));
        float button = DrawMinimize(dl, th, run, new LineSlot(x0, x1, outer.Y, room.Top), focused, a);
        float labelEnd = DrawLabel(dl, th, label, new LineSlot(x0, button, outer.Y, room.Top), focused, a);
        float hintsEnd = pane.Held ? DrawHints(dl, th, run, new LineSlot(x0, x1, outer.Bottom - room.Bottom, room.Bottom), focused, a) : x0;
        pen.Across(x0, labelEnd > x0 ? x0 + th.S(LabelIndent - 5) : x0, y0);
        pen.Across(labelEnd, button, y0);
        if (button < x1) pen.Across(x1 - th.S(LabelIndent - 5), x1, y0);
        pen.Across(x0, hintsEnd > x0 ? x0 + th.S(LabelIndent - 5) : x0, y1);
        pen.Across(hintsEnd, x1, y1);
        pen.Down(x0, y0, y1);
        pen.Down(x1 - pen.Width, y0, y1);
    }

    private const float LabelIndent = 14;

    private static uint LineColor(Theme th, in RunLabel label, bool focused)
    {
        uint tone = label is { Ended: true, ExitCode: not 0 } ? th.Danger : th.Accent;
        return Colors.Mix(th.Background, tone, focused ? 0.85f : 0.55f);
    }

    /// <summary>A stretch of the frame's top or bottom that text can stand in.</summary>
    private readonly record struct LineSlot(float Left, float Right, float Y, float Height);

    /// <summary>The icon, the command and its state in the top line; returns where the line goes on.</summary>
    private static float DrawLabel(DrawList dl, Theme th, RunLabel label, LineSlot slot, bool focused, float a)
    {
        float px = MathF.Round(th.UiPx * 0.88f);
        if (slot.Height < px) return slot.Left;
        var (icon, tone) = StateLook(th, label);
        float x = slot.Left + th.S(LabelIndent), baseline = Widgets.Baseline(dl, px, slot.Y, slot.Height);
        float iconRoom = dl.Atlas.Get(icon, FontStyle.Regular, px).Advance + th.S(7);
        var style = focused ? FontStyle.Bold : FontStyle.Regular;
        var (command, state) = label.Fit(slot.Right - th.S(LabelIndent) - x - iconRoom, s => dl.Measure(s, px, style), (s, w) => dl.Ellipsize(s, px, w, style));
        dl.Glyph(icon, x, baseline, px, tone, a);
        x += iconRoom;
        if (command.Length > 0) x += dl.Text(command, x, baseline, px, th.Foreground, a, style) + dl.Text(RunLabel.Separator, x + dl.Measure(command, px, style), baseline, px, th.Muted, a, style);
        x += dl.Text(state, x, baseline, px, label.Ended ? tone : Colors.Mix(th.Foreground, th.Muted, 0.4f), a, style);
        return x + th.S(7);
    }

    /// <summary>The button at the end of the top line, for a pane whose caller has a strip it can go to; returns where the line stops.</summary>
    private static float DrawMinimize(DrawList dl, Theme th, RunPane run, LineSlot slot, bool focused, float a)
    {
        float px = MathF.Round(th.UiPx * 0.88f), icon = MathF.Round(px * 1.1f), left = slot.Right - th.S(LabelIndent) - icon;
        if (run.Pill.LeadId == 0 || slot.Height < px || left - slot.Left < th.S(60)) return slot.Right;
        dl.Glyph(Icons.ChromeMinimize, left, Widgets.Baseline(dl, px, slot.Y, slot.Height), px, focused ? th.Foreground : Colors.Mix(th.Foreground, th.Muted, 0.4f), a);
        float from = left - th.S(7);
        run.Hints.Add((new RectF(from, slot.Y, slot.Right - from, slot.Height), RunHint.Minimize));
        return from;
    }

    private static (int Icon, uint Tone) StateLook(Theme th, in RunLabel label)
    {
        if (!label.Ended) return (Icons.Play, th.Accent);
        return label.ExitCode == 0 ? (Icons.Check, th.Success) : (Icons.Error, th.Danger);
    }

    // ---- The last line ---------------------------------------------------------------------------------------

    private static readonly (RunHint Hint, string Key, string Full, string Short)[] AllHints =
    [
        (RunHint.Again, "Enter", "runs it again", "again"), (RunHint.Close, "Esc", "closes", "close"), (RunHint.Keep, "K", "keeps it open", "keep"),
        (RunHint.Minimize, "M", "minimizes", "minimize"),
    ];

    /// <summary>The keys and what they do, as long as fits: in words, in a word each, or only the keys. No K for a pane that is kept already, and no M for one without a strip to go to.</summary>
    public static List<(RunHint Hint, string Key, string Words)> HintsFor(bool pinned, bool canMinimize, float room, Func<string, float> measure)
    {
        var offered = AllHints.Where(h => h.Hint switch { RunHint.Keep => !pinned, RunHint.Minimize => canMinimize, _ => true }).ToList();
        for (int size = 0; size < 3; size++)
        {
            var hints = offered.ConvertAll(h => (h.Hint, h.Key, size switch { 0 => " " + h.Full, 1 => " " + h.Short, _ => "" }));
            if (measure(string.Join(RunLabel.Separator, hints.Select(h => h.Key + h.Item3))) <= room) return hints;
        }
        return [];
    }

    private static float DrawHints(DrawList dl, Theme th, RunPane run, LineSlot slot, bool focused, float a)
    {
        float px = MathF.Round(th.UiPx * 0.82f);
        if (slot.Height < px) return slot.Left;
        float x = slot.Left + th.S(LabelIndent), baseline = Widgets.Baseline(dl, px, slot.Y, slot.Height);
        var hints = HintsFor(run.Pinned, run.Pill.LeadId > 0, slot.Right - th.S(LabelIndent) - x, s => dl.Measure(s, px, FontStyle.Bold));
        if (hints.Count == 0) return slot.Left;
        uint keyColor = focused ? th.Foreground : Colors.Mix(th.Foreground, th.Muted, 0.35f);
        foreach (var (hint, key, words) in hints)
        {
            if (hint != hints[0].Hint) x += dl.Text(RunLabel.Separator, x, baseline, px, th.Muted, a);
            float start = x;
            x += dl.Text(key, x, baseline, px, keyColor, a, FontStyle.Bold);
            x += dl.Text(words, x, baseline, px, Colors.Mix(th.Foreground, th.Muted, 0.6f), a);
            run.Hints.Add((new RectF(start, slot.Y, x - start, slot.Height), hint));
        }
        return x + th.S(7);
    }

    /// <summary>The frame's line: dashes of <paramref name="Dash"/> pixels, or unbroken (0).</summary>
    private readonly record struct Pen(DrawList Dl, uint Color, float Alpha, float Width, float Dash)
    {
        public void Across(float from, float to, float y)
        {
            if (to <= from) return;
            if (Dash <= 0) Dl.Rect(from, y, to, y + Width, Color, Alpha);
            else for (float x = from; x < to; x += Dash * 2) Dl.Rect(x, y, MathF.Min(x + Dash, to), y + Width, Color, Alpha);
        }

        public void Down(float x, float from, float to)
        {
            if (Dash <= 0) Dl.Rect(x, from, x + Width, to + Width, Color, Alpha);
            else for (float y = from; y < to; y += Dash * 2) Dl.Rect(x, y, x + Width, MathF.Min(y + Dash, to + Width), Color, Alpha);
        }
    }
}
