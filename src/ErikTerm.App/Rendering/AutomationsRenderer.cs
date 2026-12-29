using ErikTerm.App.Automations;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Rendering;

/// <summary>
/// Draws the pane of the Automations tab (<see cref="AutomationsView"/>) in place of its terminal's cells: what is wrong
/// in the file, the automations when there are several, and the chosen one's diagram, with the step its run is at lit
/// up. No background of its own, so a transparent window stays one. Text is in the terminal's font and size.
/// </summary>
internal static class AutomationsRenderer
{
    private readonly record struct Brush(DrawList Dl, Theme Th, float Px, float Line, float Left, float Right, float Alpha, long Now)
    {
        public float Width => Right - Left;
    }

    public static void Draw(DrawList dl, Theme th, Pane pane, RectF rect, bool focused, long now)
    {
        var view = pane.Automations!;
        view.Rows.Clear();
        view.RunAt = default;
        float pad = MathF.Round(th.S(14)), line = dl.Fonts.CellHeight;
        var b = new Brush(dl, th, dl.Fonts.GridPx, line, rect.X + pad, rect.Right - pad, pane.Appear.Value(now), now);
        if (b.Alpha <= 0.01f || b.Width < line * 4) return;
        dl.PushClip(rect);
        float y = MathF.Round(rect.Y + th.S(8)), bottom = rect.Bottom - th.S(4);
        if (view.Problem is { } problem) y = Problem(b, problem, y);
        if (view.Cards.Count > 1) y = List(b, view, y, (bottom - y) * 0.4f);
        if (view.Card is { } card)
        {
            y = Head(b, card, y);
            float footer = focused && bottom - y > line * 6 ? MathF.Round(line * 1.5f) : 0;
            Diagram(b, view, card, new RectF(b.Left, y, b.Width, bottom - footer - y));
            if (footer > 0) Footer(b, view, card, bottom - footer, footer);
        }
        else if (view.Problem is null) Text(b, "No automations yet. Automation: New… in the command palette adds one.", b.Left, y, line, th.Muted);
        dl.PopClip();
    }

    // ---- Above the diagram ------------------------------------------------------------------------------------

    /// <summary>The first mistake in the file; under it, everything is as it was before.</summary>
    private static float Problem(in Brush b, string problem, float y)
    {
        var dl = b.Dl;
        float px = b.Px, inset = MathF.Round(b.Th.S(10));
        var lines = NotificationsPanelDetail.Wrap(problem, t => dl.Measure(t, px), b.Width - 2 * inset, 3);
        var box = new RectF(b.Left, y, b.Width, MathF.Round((lines.Count + 0.7f) * b.Line));
        dl.RoundRect(box, b.Th.S(6), b.Th.Danger, 0.16f * b.Alpha);
        for (int i = 0; i < lines.Count; i++)
            Text(b, lines[i], b.Left + inset, y + b.Line * (0.35f + i), b.Line, Colors.Mix(b.Th.Danger, b.Th.Foreground, 0.55f));
        return box.Bottom + MathF.Round(b.Line * 0.5f);
    }

    /// <summary>The automations, the chosen one on a band; as many as fit <paramref name="room"/>, around it.</summary>
    private static float List(in Brush b, AutomationsView view, float y, float room)
    {
        float h = MathF.Round(b.Line * 1.4f), outset = MathF.Round(b.Th.S(7));
        int shown = Math.Clamp((int)(room / h), 1, view.Cards.Count), first = Math.Clamp(view.Selected - shown / 2, 0, view.Cards.Count - shown);
        for (int i = first; i < first + shown; i++, y += h)
        {
            var row = new RectF(b.Left - outset, y, b.Width + 2 * outset, h);
            view.Rows.Add((row, i));
            if (i == view.Selected) b.Dl.RoundRect(row, b.Th.S(6), b.Th.Accent, 0.15f * b.Alpha);
            Row(b, view.Cards[i], y, h, i == view.Selected);
        }
        y += MathF.Round(b.Line * 0.4f);
        b.Dl.Rect(b.Left, y, b.Right, y + MathF.Max(1, MathF.Round(b.Th.S(1))), b.Th.Split, 0.6f * b.Alpha);
        return y + MathF.Round(b.Line * 0.6f);
    }

    private static void Row(in Brush b, AutomationCard card, float y, float h, bool selected)
    {
        float dot = MathF.Round(b.Px * 0.5f), x = b.Left + dot + MathF.Round(b.Px * 0.6f);
        uint tone = Tone(b, card);
        b.Dl.RoundRect(new RectF(b.Left, MathF.Round(y + (h - dot) / 2), dot, dot), dot / 2, tone, b.Alpha);
        string next = card.Run?.Says ?? AgentsOverlayKeys.Next(card.Line);
        float w = b.Dl.Measure(next, b.Px);
        if (w < b.Width * 0.5f) Text(b, next, b.Right - w, y, h, card.Run is null ? b.Th.Muted : tone);
        else w = 0;
        float weight = card.Line.Enabled ? 0.6f : 0.1f;
        if (selected) weight = 1;
        uint color = Colors.Mix(b.Th.Muted, b.Th.Foreground, weight);
        Text(b with { Right = b.Right - w - b.Th.S(12) }, card.Settings.Name, x, y, h, color, selected ? FontStyle.Bold : FontStyle.Regular);
    }

    /// <summary>The colour of how it is: running (pulsing), waiting for you, on, or off.</summary>
    private static uint Tone(in Brush b, AutomationCard card)
    {
        if (card.Run is not { } run) return card.Line.Enabled ? b.Th.Success : Colors.Mix(b.Th.Background, b.Th.Muted, 0.6f);
        return Colors.Mix(b.Th.Background, run.NeedsYou ? b.Th.Warning : b.Th.Accent, b.Th.AnimationMs > 0 ? AgentBadge.Pulse(b.Now) : 1);
    }

    /// <summary>The automation's name, and how it goes: the run with its time and cost, or the next and the last one.</summary>
    private static float Head(in Brush b, AutomationCard card, float y)
    {
        Text(b, card.Settings.Name, b.Left, y, b.Line, b.Th.Foreground, FontStyle.Bold);
        y += b.Line;
        Text(b, Status(card, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), b.Left, y, b.Line, card.Run is null ? b.Th.Muted : Colors.Mix(Tone(b, card), b.Th.Foreground, 0.4f));
        return y + MathF.Round(b.Line * 1.7f);
    }

    internal static string Status(AutomationCard card, long unixMs)
    {
        if (card.Run is { } run)
        {
            string text = run.Started > 0 ? $"{run.Says} · {Cli.AgentCli.Duration((int)Math.Clamp((unixMs - run.Started) / 1000, 0, int.MaxValue))}" : run.Says;
            return run.CostUsd is > 0 and var cost ? $"{text} · {AgentUsage.Cost(cost)}" : text;
        }
        string next = AgentsOverlayKeys.Next(card.Line);
        string last = card.Line.Last == AutomationText.NeverRun ? card.Line.Last : "last " + card.Line.Last;
        return card.Line.Missed.Length > 0 ? $"{next} · missed {card.Line.Missed} · {last}" : $"{next} · {last}";
    }

    private static void Footer(in Brush b, AutomationsView view, AutomationCard card, float y, float h)
    {
        float x = b.Left;
        if (view.Cards.Count > 1) Hint(b, "↑↓", " choose", ref x, y, h);
        Hint(b, "Enter", card.Run?.PaneId is null ? " edits" : " goes to the run", ref x, y, h);
        Hint(b, "Esc", " closes", ref x, y, h);
    }

    private static void Hint(in Brush b, string key, string words, ref float x, float y, float h)
    {
        float baseline = Widgets.Baseline(b.Dl, b.Px, y, h);
        x += b.Dl.Text(key, x, baseline, b.Px, b.Th.Foreground, b.Alpha, FontStyle.Bold);
        x += b.Dl.Text(words + "   ", x, baseline, b.Px, b.Th.Muted, b.Alpha);
    }

    // ---- The diagram ------------------------------------------------------------------------------------------

    private static void Diagram(in Brush b, AutomationsView view, AutomationCard card, RectF area)
    {
        if (area.H < b.Line) return;
        var dl = b.Dl;
        float px = b.Px;
        var layout = AutomationLayout.Of(AutomationDiagram.Graph(card.Settings), t => dl.Measure(t, px), b.Line, area.W);
        view.ScrollMax = MathF.Max(0, layout.Height + b.Th.S(4) - area.H);
        view.ScrollBy(0); // the pane may have grown
        float x = area.X, y = MathF.Round(area.Y - view.Scroll);
        dl.PushClip(area with { X = area.X - b.Th.S(4), W = area.W + b.Th.S(8) });
        Agent(b, layout, x, y);
        foreach (var arrow in layout.Arrows) Arrow(b, arrow, x, y);
        foreach (var box in layout.Boxes)
        {
            var rect = Moved(box.Rect, x, y);
            bool here = card.Run?.Step == box.Step.Id;
            if (here) view.RunAt = Within(rect, area);
            Box(b, card, box, rect, here);
        }
        dl.PopClip();
    }

    private static RectF Within(RectF r, RectF area)
    {
        float top = MathF.Max(r.Y, area.Y);
        return r with { Y = top, H = MathF.Max(0, MathF.Min(r.Bottom, area.Bottom) - top) };
    }

    private static RectF Moved(RectF r, float x, float y) => r with { X = r.X + x, Y = r.Y + y };

    private static void Agent(in Brush b, AutomationLayout layout, float x, float y)
    {
        var frame = Moved(layout.Agent, x, y);
        b.Dl.RoundRect(frame, b.Th.S(8), b.Th.Foreground, 0.05f * b.Alpha);
        b.Dl.RoundedOutline(frame, b.Th.S(8), Hair(b), b.Th.Muted, 0.45f * b.Alpha);
        for (int i = 0; i < layout.AgentLines.Count; i++)
            Centered(b, layout.AgentLines[i], frame, frame.Y + b.Line * (0.3f + i), Colors.Mix(b.Th.Muted, b.Th.Foreground, 0.4f));
    }

    private static float Hair(in Brush b) => MathF.Max(1, MathF.Round(b.Th.S(1)));

    private static void Box(in Brush b, AutomationCard card, AutomationBox box, RectF rect, bool here)
    {
        var th = b.Th;
        uint tone = box.Step.Kind switch
        {
            AutomationStepKind.Start => th.Info,
            AutomationStepKind.Question => th.Warning,
            AutomationStepKind.Task => th.Accent,
            AutomationStepKind.Action => th.Success,
            _ => th.Muted,
        };
        if (here && card.Run is { NeedsYou: true }) tone = th.Warning;
        float pulse = here && th.AnimationMs > 0 ? AgentBadge.Pulse(b.Now) : 1, off = card.Line.Enabled || card.Run is not null ? 1 : 0.55f;
        float radius = box.Step.Kind == AutomationStepKind.Question ? MathF.Min(rect.H / 2, b.Line) : th.S(6);
        b.Dl.RoundRect(rect, radius, tone, (here ? 0.18f + 0.22f * pulse : 0.12f) * off * b.Alpha);
        b.Dl.RoundedOutline(rect, radius, here ? MathF.Max(2, MathF.Round(th.S(2))) : Hair(b), tone, (here ? 1 : 0.6f) * off * b.Alpha);
        float top = rect.Y + (rect.H - box.Lines.Count * b.Line) / 2;
        for (int i = 0; i < box.Lines.Count; i++)
            Centered(b, box.Lines[i], rect, top + i * b.Line, off < 1 ? Colors.Mix(th.Muted, th.Foreground, 0.4f) : th.Foreground);
    }

    private static void Arrow(in Brush b, AutomationArrow arrow, float x, float y)
    {
        float width = MathF.Max(1, MathF.Round(b.Th.S(1.4f))), half = width / 2;
        uint tone = Colors.Mix(b.Th.Background, b.Th.Muted, 0.85f);
        for (int i = 1; i < arrow.Points.Count; i++)
        {
            var (x0, y0) = arrow.Points[i - 1];
            var (x1, y1) = arrow.Points[i];
            float left = MathF.Round(x + MathF.Min(x0, x1) - half), top = MathF.Round(y + MathF.Min(y0, y1) - half); // whole pixels: never thinner than one
            b.Dl.Rect(left, top, left + width + MathF.Round(MathF.Abs(x1 - x0)), top + width + MathF.Round(MathF.Abs(y1 - y0)), tone, b.Alpha);
        }
        var (tx, ty) = arrow.Points[^1];
        var (fx, fy) = arrow.Points[^2];
        float dx = MathF.Sign(tx - fx), dy = MathF.Sign(ty - fy), head = MathF.Round(b.Line * 0.26f), stroke = MathF.Max(2, width);
        (tx, ty) = (tx + x - dx * stroke, ty + y - dy * stroke);
        b.Dl.Capsule(tx, ty, tx - dx * head - dy * head, ty - dy * head - dx * head, stroke, tone, b.Alpha);
        b.Dl.Capsule(tx, ty, tx - dx * head + dy * head, ty - dy * head + dx * head, stroke, tone, b.Alpha);
        if (arrow.Label.Length > 0) Text(b, arrow.Label, x + arrow.LabelAt.X, y + arrow.LabelAt.Y - b.Line / 2, b.Line, b.Th.Muted);
    }

    private static void Centered(in Brush b, string text, RectF rect, float y, uint color) =>
        b.Dl.Text(text, MathF.Round(rect.X + (rect.W - b.Dl.Measure(text, b.Px)) / 2), Widgets.Baseline(b.Dl, b.Px, y, b.Line), b.Px, color, b.Alpha);

    private static void Text(in Brush b, string text, float x, float y, float h, uint color, FontStyle style = FontStyle.Regular)
    {
        if (b.Right > x) b.Dl.Text(b.Dl.Ellipsize(text, b.Px, b.Right - x, style), x, Widgets.Baseline(b.Dl, b.Px, y, h), b.Px, color, b.Alpha, style);
    }
}
