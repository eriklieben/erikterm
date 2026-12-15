using System.Globalization;
using ErikTerm.App.Agents;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>One running agent in the Agent Usage panel (texts as the overview has them).</summary>
internal sealed record AgentUsageLine(string Title, string Where, AgentUsage? Usage);

/// <summary>
/// One model of one agent in the Agent Usage panel: the agent's id (Agents/AgentSessionFiles.cs), the model's, and its
/// estimated cost today, in the last 7 days and this month.
/// </summary>
internal sealed record AgentModelLine(string Agent, string Model, double Today, double Week, double Month)
{
    /// <summary>The model's name as its agent shows it ("GPT-5.4", "Claude Sonnet 5.5"); by default made from its id.</summary>
    public string Name { get; init; } = ModelCosts.Name(Model);

    /// <summary>What it cost in <paramref name="period"/>.</summary>
    public double In(ModelPeriod period) => period switch
    {
        ModelPeriod.Today => Today,
        ModelPeriod.Week => Week,
        _ => Month,
    };
}

/// <summary>The days Agent Usage's bars and By model cover: this month (the default), today, or the last 7 days.</summary>
internal enum ModelPeriod { Month, Today, Week }

/// <summary>
/// A row under By model: an agent's (<see cref="Agent"/>: "Claude Code" and its total), or one of its models: the model's
/// id (its colour), its name, its share of what all agents' models cost in the period (0 to 1) and "~$1.20".
/// </summary>
internal readonly record struct AgentModelRow(string Model, string Name, double Share, string Cost, bool Agent = false);

/// <summary>
/// What the Agent Usage panel shows; <see cref="Days"/> is the last seven days' cost, oldest first, ending <see cref="Today"/>.
/// <see cref="MonthTotals"/> is the calendar month to date, <see cref="LastMonthTotals"/> the whole month before it;
/// <see cref="Models"/> the models recorded this month (null: none); <see cref="MonthDays"/> this month's cost per day,
/// from the 1st to today.
/// </summary>
internal sealed record AgentUsageView(List<AgentUsageLine> Agents, AgentCostTotals TodayTotals, AgentCostTotals WeekTotals, double[] Days, DateOnly Today,
    List<UsageLimit> Limits, DateTimeOffset Now, AgentCostTotals MonthTotals = default, AgentCostTotals LastMonthTotals = default,
    List<AgentModelLine>? Models = null, double[]? MonthDays = null)
{
    /// <summary>The numbers are being worked out again from the agents' session files: shown as "updating" next to Cost.</summary>
    public bool Updating { get; init; }
}

/// <summary>One line under Cost: a label and its value; a dim one is shown muted.</summary>
internal readonly record struct AgentCostLine(string Label, string Value, bool Dim = false);

/// <summary>
/// Agent Usage (palette, <c>AgentUsage</c>): the account's usage windows as bars with their reset times, what agents
/// spent today, in the last seven days, this month and (dim, when there was any) last month, a bar per day, what each
/// agent's models cost (By model, grouped per agent, when any was recorded this month) and each running agent's model,
/// cost and context use. Tab or a click on By model's title picks this month (a bar for each of its days), today or the
/// last 7 days (seven bars).
/// Esc, Enter, the action's key or a click elsewhere closes it. Data comes from Agents/AgentUsageBook.cs.
/// </summary>
internal sealed class AgentUsageOverlay
{
    private AgentUsageView? _view;
    private bool _open;
    private Tween _visible = new(0);
    private float _animMs = 160;
    private RectF _periodTitle;

    public bool IsOpen => _open;
    public bool IsAnimating(long now) => _visible.IsAnimating(now);

    /// <summary>The days the bars and By model show; this month each time the panel opens.</summary>
    public ModelPeriod Period { get; private set; }

    public void Open(Theme th, AgentUsageView view, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _view = view;
        Period = ModelPeriod.Month;
        _visible.Set(1, now, _animMs);
    }

    /// <summary>Tab: the next period, this month → today → the last 7 days → this month.</summary>
    public void NextPeriod() => Period = Next(Period);

    public static ModelPeriod Next(ModelPeriod p) => p switch
    {
        ModelPeriod.Month => ModelPeriod.Today,
        ModelPeriod.Today => ModelPeriod.Week,
        _ => ModelPeriod.Month,
    };

    /// <summary>A click: on By model's title it picks the next period (true); anywhere else the caller closes the panel.</summary>
    public bool Click(float x, float y)
    {
        if (!_open || _periodTitle.W <= 0 || !_periodTitle.Contains(x, y)) return false;
        NextPeriod();
        return true;
    }

    /// <summary>By model's title: "By model · this month".</summary>
    public static string PeriodTitle(ModelPeriod p) => "By model · " + p switch
    {
        ModelPeriod.Today => "today",
        ModelPeriod.Week => "last 7 days",
        _ => "this month",
    };

    /// <summary>New numbers while open (about twice a second).</summary>
    public void Show(AgentUsageView view) => _view = view;

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    /// <summary>
    /// "$1.23 · 3 sessions · 42m working"; just the cost when the rest is unknown. Sessions only for one day: summed
    /// over days, a session that ran on two of them would count twice.
    /// </summary>
    public static string TotalsText(AgentCostTotals t, bool sessions)
    {
        var parts = new List<string>(3) { AgentUsage.Cost(t.CostUsd) ?? "$0.00" };
        if (sessions && t.Sessions > 0) parts.Add(t.Sessions == 1 ? "1 session" : $"{t.Sessions} sessions");
        if (t.ApiDurationMs >= 60_000) parts.Add(UsageLimit.Duration(TimeSpan.FromMilliseconds(t.ApiDurationMs)) + " working");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The lines under Cost: today, the last 7 days, this month and last month (dim, only when something was spent then).
    /// </summary>
    public static List<AgentCostLine> CostLines(AgentUsageView view)
    {
        var lines = new List<AgentCostLine>(4)
        {
            new("Today", TotalsText(view.TodayTotals, sessions: true)),
            new("Last 7 days", TotalsText(view.WeekTotals, sessions: false)),
            new("This month", TotalsText(view.MonthTotals, sessions: false)),
        };
        var last = view.LastMonthTotals;
        if (last.CostUsd > 0) lines.Add(new("Last month", TotalsText(last, sessions: false), Dim: true));
        return lines;
    }

    /// <summary>By model shows at most this many models of each agent, the most expensive first.</summary>
    public const int MaxModelLines = 5;

    /// <summary>
    /// The rows under By model for <paramref name="period"/>: per agent that spent anything then (the most first) a row
    /// with its name and total ("Claude Code", "$12.00"; Copilot CLI's "~", an estimate from AI credits), then its models
    /// that cost anything, the most expensive first, each with its share of what all agents' models cost together
    /// (estimates, so "~$0.42"). At most <see cref="MaxModelLines"/> models an agent; <paramref name="more"/> the models left out.
    /// </summary>
    public static List<AgentModelRow> ModelRows(AgentUsageView view, ModelPeriod period, out int more)
    {
        var spent = (view.Models ?? []).Where(m => m.In(period) > 0).ToList();
        double total = spent.Sum(m => m.In(period));
        var rows = new List<AgentModelRow>();
        more = 0;
        var agents = spent.GroupBy(m => m.Agent, StringComparer.Ordinal)
            .OrderByDescending(g => g.Sum(m => m.In(period))).ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var agent in agents)
        {
            double sum = agent.Sum(m => m.In(period));
            string cost = AgentUsage.Amount(sum, estimated: agent.Key != AgentSessionFiles.ClaudeAgent) ?? "";
            rows.Add(new AgentModelRow("", AgentTitle(agent.Key), sum / total, cost, Agent: true));
            var models = agent.OrderByDescending(m => m.In(period)).ThenBy(m => m.Model, StringComparer.Ordinal).ToList();
            rows.AddRange(models.Take(MaxModelLines).Select(m =>
                new AgentModelRow(m.Model, m.Name, m.In(period) / total, ModelCosts.Cost(m.In(period)))));
            more += Math.Max(0, models.Count - MaxModelLines);
        }
        return rows;
    }

    /// <summary>An agent's name over its models: "Claude Code", "Copilot CLI", else its id.</summary>
    public static string AgentTitle(string agent) => agent switch
    {
        AgentSessionFiles.ClaudeAgent => "Claude Code",
        AgentSessionFiles.CopilotAgent => "Copilot CLI",
        _ => agent,
    };

    /// <summary>The dim line under the rows: "3 more models", or "Nothing recorded today" when there are no rows; null for neither.</summary>
    public static string? ModelNote(int rows, int more, ModelPeriod period)
    {
        if (rows == 0) return period == ModelPeriod.Today ? "Nothing recorded today" : "Nothing recorded in the last 7 days";
        if (more <= 0) return null;
        return more == 1 ? "1 more model" : $"{more} more models";
    }

    /// <summary>A running agent's model, with Copilot's AI credits after it: "gpt-5.4 · 42 credits".</summary>
    public static string ModelText(AgentUsage? u)
    {
        string model = u?.Model ?? "";
        if (AgentUsage.Credits(u?.AiCredits) is not { } credits) return model;
        return model.Length == 0 ? credits : $"{model} · {credits}";
    }

    /// <summary>The bar color of a usage window: accent, yellow from 80%, red from 95%.</summary>
    public static uint LimitColor(Theme th, double percent)
    {
        if (percent >= 95) return th.Danger;
        return percent >= 80 ? th.Warning : th.Accent;
    }

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f || _view is not { } view) return;
        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx, small = px * 0.85f;
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float lineH = MathF.Round(px * 1.9f), sectionH = MathF.Round(px * 2.0f), agentH = MathF.Round(px * 3.1f), chartH = MathF.Round(px * 5.2f);
        int limitRows = Math.Max(1, view.Limits.Count);
        var costLines = CostLines(view);
        bool byModel = view.Models is { Count: > 0 };
        int more = 0;
        var modelRows = byModel ? ModelRows(view, Period, out more) : [];
        string? modelNote = byModel ? ModelNote(modelRows.Count, more, Period) : null;
        int costRows = costLines.Count;
        int noteRows = modelNote is null ? 0 : 1;
        float modelsH = byModel ? sectionH + (modelRows.Count + noteRows) * lineH : 0;
        int maxAgents = Math.Max(1, (int)((window.H * 0.8f - headerH - footerH - 3 * sectionH - limitRows * lineH - costRows * lineH - chartH - modelsH) / agentH));
        int agentRows = Math.Clamp(view.Agents.Count, 1, maxAgents);
        float width = MathF.Round(Widgets.FitWidth(px * 46, th.S(420), window.W - th.S(48)));
        float height = headerH + 3 * sectionH + limitRows * lineH + costRows * lineH + chartH + modelsH + agentRows * agentH + th.S(10) + footerH;
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + MathF.Max(th.S(12), window.H * 0.1f) + slide), width, height);
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18), left = panel.X + pad, right = panel.Right - pad;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = left + dl.Glyph(Icons.Graph, left, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Agent Usage", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        string today = "today " + (AgentUsage.Cost(view.TodayTotals.CostUsd) ?? "$0.00");
        dl.Text(today, right - dl.Measure(today, small), hb, small, th.Muted, v);
        Divider(dl, th, panel, panel.Y + headerH - 1, v);

        dl.PushClip(panel);
        float y = panel.Y + headerH;
        y = Section(dl, th, "Usage limits", left, y, sectionH, v);
        y = DrawLimits(dl, th, view, new RectF(left, y, right - left, lineH), v);
        y = Section(dl, th, "Cost", left, y, sectionH, v);
        if (view.Updating) UpdatingNote(dl, th, right, y - sectionH, sectionH, now, v);
        foreach (var line in costLines) y = Row(dl, th, line.Label, line.Value, new RectF(left, y, right - left, lineH), v, line.Dim);
        DrawDays(dl, th, BarDays(view, Period), view.Today, new RectF(left, y + th.S(4), right - left, chartH - th.S(8)), v);
        y += chartH;
        _periodTitle = default;
        if (byModel)
        {
            _periodTitle = new RectF(left, y, right - left, sectionH);
            y = Section(dl, th, PeriodTitle(Period), left, y, sectionH, v);
            const string tabHint = "tab";
            float hintPx = th.UiPx * 0.78f;
            dl.Text(tabHint, right - dl.Measure(tabHint, hintPx), Widgets.Baseline(dl, hintPx, y - sectionH * 0.8f, sectionH), hintPx, th.Muted, v);
            foreach (var row in modelRows) y = ModelRow(dl, th, row, new RectF(left, y, right - left, lineH), v);
            if (modelNote is not null) y = Row(dl, th, "", modelNote, new RectF(left, y, right - left, lineH), v, dim: true);
        }
        y = Section(dl, th, "Running agents", left, y, sectionH, v);
        DrawAgents(dl, th, view, new RectF(left, y, right - left, agentRows * agentH), agentH, v);
        dl.PopClip();

        float fy = panel.Bottom - footerH;
        Divider(dl, th, panel, fy, v);
        var hints = new FooterHints(dl, th, left, fy + footerH / 2, Widgets.Baseline(dl, px * 0.82f, fy, footerH), v, th.S(18));
        hints.Add(AgentSessionsKeys.Tab, "period");
        hints.Add(AgentsOverlayKeys.Esc, "close");
    }

    /// <summary>
    /// A row under By model, returning the y under it: an agent's name and total in bold; a model's swatch and name
    /// indented under it, its share as a bar in its colour, and what it cost.
    /// </summary>
    private static float ModelRow(DrawList dl, Theme th, AgentModelRow row, RectF r, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        float b = Widgets.Baseline(dl, px, r.Y, r.H);
        if (row.Agent)
        {
            dl.Text(dl.Ellipsize(row.Name, px, r.W * 0.6f, FontStyle.Bold), r.X, b, px, th.PanelFg, v, FontStyle.Bold);
            dl.Text(row.Cost, r.Right - dl.Measure(row.Cost, small, FontStyle.Bold), b, small, th.PanelFg, v, FontStyle.Bold);
            return r.Bottom;
        }
        float indent = th.S(14), lw = r.W * 0.3f, costW = dl.Measure("~$9,999", small);
        float sw = ModelSwatch.Draw(dl, th, row.Model, r.X + indent, r.Y + r.H / 2, v);
        dl.Text(dl.Ellipsize(row.Name, px, lw - indent - sw - th.S(8)), r.X + indent + sw, b, px, Colors.Mix(th.PanelFg, th.Muted, 0.2f), v);
        float barH = MathF.Round(MathF.Max(th.S(4), px * 0.38f)), barW = MathF.Max(th.S(20), r.W - lw - costW - th.S(12));
        ModelSwatch.Bar(dl, th, row.Model, new RectF(r.X + lw, MathF.Round(r.Y + (r.H - barH) / 2), barW, barH), row.Share, v);
        dl.Text(row.Cost, r.Right - dl.Measure(row.Cost, small), b, small, th.PanelFg, v);
        return r.Bottom;
    }

    private static void Divider(DrawList dl, Theme th, RectF panel, float y, float v) =>
        dl.Rect(new RectF(panel.X + th.S(1), y, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);

    /// <summary>The dots after "updating": one more every half second, then none.</summary>
    public static string UpdatingText(long now) => "updating" + new string('.', (int)(now / 500 % 4));

    /// <summary>"updating..." at the right end of a section's line, while the numbers above are being worked out again.</summary>
    private static void UpdatingNote(DrawList dl, Theme th, float right, float y, float h, long now, float v)
    {
        float px = th.UiPx * 0.78f;
        string text = UpdatingText(now);
        dl.Text(text, right - dl.Measure("updating...", px), Widgets.Baseline(dl, px, y + h * 0.2f, h), px, th.Accent, v);
    }

    /// <summary>A small muted section title; returns the y under it.</summary>
    private static float Section(DrawList dl, Theme th, string title, float x, float y, float h, float v)
    {
        float px = th.UiPx * 0.78f;
        dl.Text(title.ToUpperInvariant(), x, Widgets.Baseline(dl, px, y + h * 0.2f, h), px, th.Muted, v, FontStyle.Bold);
        return y + h;
    }

    /// <summary>"label ........ value" on one line, muted when <paramref name="dim"/>; returns the y under it.</summary>
    private static float Row(DrawList dl, Theme th, string label, string value, RectF r, float v, bool dim = false)
    {
        float px = th.UiPx;
        float b = Widgets.Baseline(dl, px, r.Y, r.H);
        float lw = r.W * 0.3f;
        dl.Text(dl.Ellipsize(label, px, lw - th.S(8)), r.X, b, px, dim ? th.Muted : Colors.Mix(th.PanelFg, th.Muted, 0.2f), v);
        dl.Text(dl.Ellipsize(value, px, r.W - lw), r.X + lw, b, px, dim ? th.Muted : th.PanelFg, v);
        return r.Bottom;
    }

    /// <summary>One line per usage window: name, bar, amount, reset time. A note when there is none.</summary>
    private static float DrawLimits(DrawList dl, Theme th, AgentUsageView view, RectF line, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        if (view.Limits.Count == 0)
        {
            const string none = "Not reported yet: Claude Code sends them on Pro and Max plans";
            dl.Text(dl.Ellipsize(none, small, line.W), line.X, Widgets.Baseline(dl, small, line.Y, line.H), small, th.Muted, v);
            return line.Bottom;
        }
        float y = line.Y;
        float labelW = line.W * 0.3f, resetW = dl.Measure("resets in 99h 59m", small), amountW = dl.Measure("$999 of $999", small);
        foreach (var l in view.Limits)
        {
            float b = Widgets.Baseline(dl, px, y, line.H);
            dl.Text(dl.Ellipsize(l.Label, px, labelW - th.S(8)), line.X, b, px, Colors.Mix(th.PanelFg, th.Muted, 0.2f), v);
            float barX = line.X + labelW, barW = MathF.Max(th.S(20), line.W - labelW - resetW - amountW - th.S(24));
            float barH = MathF.Round(MathF.Max(th.S(4), px * 0.38f));
            var track = new RectF(barX, MathF.Round(y + (line.H - barH) / 2), barW, barH);
            uint c = LimitColor(th, l.UsedPercent);
            dl.RoundRect(track, barH / 2, th.Muted, 0.25f * v);
            float fill = MathF.Round(barW * (float)Math.Clamp(l.UsedPercent / 100, 0, 1));
            if (fill > 0) dl.RoundRect(track with { W = MathF.Max(fill, barH) }, barH / 2, c, 0.95f * v);
            string amount = l.Amount();
            dl.Text(amount, barX + barW + th.S(10), b, small, l.UsedPercent >= 80 ? c : th.PanelFg, v, FontStyle.Bold);
            string reset = l.ResetText(view.Now);
            dl.Text(reset, line.Right - dl.Measure(reset, small), b, small, th.Muted, v);
            y += line.H;
        }
        return y;
    }

    /// <summary>The bars' days for <paramref name="period"/>, oldest first and ending today: the month's, else the last seven.</summary>
    public static double[] BarDays(AgentUsageView view, ModelPeriod period) =>
        period == ModelPeriod.Month && view.MonthDays is { } month ? month : view.Days;

    /// <summary>
    /// A day bar's label without its cost: the weekday for a week's bars or fewer in the month; the day of the month past
    /// that, only the 1st, every fifth and today when the bars are too narrow (<paramref name="narrow"/>) for each.
    /// </summary>
    public static string DayName(DateOnly day, int days, bool today, bool narrow)
    {
        if (days <= 7) return day.ToString("ddd", CultureInfo.InvariantCulture);
        bool shown = !narrow || today || day.Day == 1 || day.Day % 5 == 0;
        return shown ? day.Day.ToString(CultureInfo.InvariantCulture) : "";
    }

    /// <summary>A small bar per day, today's in the accent color, with the day under each and its cost when that fits.</summary>
    private static void DrawDays(DrawList dl, Theme th, double[] days, DateOnly today, RectF r, float v)
    {
        float small = th.UiPx * 0.72f;
        float labelH = MathF.Round(small * 1.6f);
        double max = days.Length == 0 ? 0 : days.Max();
        int n = days.Length;
        // At least seven slots: early in a month the bars keep their width instead of filling the panel.
        int slots = Math.Max(n, 7);
        float gap = th.S(n > 7 ? 3 : 8), w = (r.W - gap * (slots - 1)) / slots, barArea = r.H - labelH;
        bool narrow = dl.Measure("30", small) > w;
        for (int i = 0; i < n; i++)
        {
            float bx = MathF.Round(r.X + i * (w + gap));
            bool isToday = i == n - 1;
            uint c = isToday ? th.Accent : Colors.Mix(th.Accent, th.Muted, 0.55f);
            dl.RoundRect(new RectF(bx, r.Y + barArea - th.S(2), w, th.S(2)), th.S(1), th.Muted, 0.25f * v); // the baseline
            if (days[i] > 0) // then max is too
            {
                float h = MathF.Max(th.S(3), MathF.Round((barArea - th.S(4)) * (float)(days[i] / max)));
                dl.RoundRect(new RectF(bx, r.Y + barArea - h, w, h), th.S(3), c, (isToday ? 0.95f : 0.8f) * v);
            }
            string label = WithCost(dl, DayName(today.AddDays(i - n + 1), n, isToday, narrow), days[i], small, w);
            dl.Text(label, bx + (w - dl.Measure(label, small)) / 2, Widgets.Baseline(dl, small, r.Bottom - labelH, labelH), small,
                isToday ? th.PanelFg : th.Muted, v);
        }
    }

    /// <summary>A day's label with what it cost after it, when something was spent and that fits in <paramref name="w"/>.</summary>
    private static string WithCost(DrawList dl, string label, double cost, float small, float w) =>
        cost > 0 && AgentUsage.Cost(cost) is { } text && dl.Measure($"{label} {text}", small) <= w ? $"{label} {text}" : label;

    /// <summary>Each running agent: title and where on the left, model and cost on the right, a context bar under them.</summary>
    private static void DrawAgents(DrawList dl, Theme th, AgentUsageView view, RectF area, float rowH, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        if (view.Agents.Count == 0)
        {
            const string none = "No coding agents running";
            dl.Text(none, area.X, Widgets.Baseline(dl, small, area.Y, rowH), small, th.Muted, v);
            return;
        }
        int shown = Math.Max(1, (int)(area.H / rowH));
        for (int i = 0; i < Math.Min(shown, view.Agents.Count); i++)
        {
            var a = view.Agents[i];
            float top = area.Y + i * rowH;
            float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
            var u = a.Usage;
            string cost = u?.Amount() ?? "";
            float costW = dl.Measure(cost, px, FontStyle.Bold);
            dl.Text(cost, area.Right - costW, l1, px, th.PanelFg, v, FontStyle.Bold);
            string model = ModelText(u);
            float modelW = model.Length == 0 ? 0 : dl.Measure(model, small);
            float modelX = area.Right - costW - (costW > 0 ? th.S(12) : 0) - modelW;
            if (model.Length > 0) dl.Text(model, modelX, l1, small, th.Muted, v);
            dl.Text(dl.Ellipsize(a.Title, px, modelX - area.X - th.S(12), FontStyle.Bold), area.X, l1, px, th.PanelFg, v, FontStyle.Bold);

            float ctxW = th.S(90);
            string ctx = AgentUsage.Context(u?.ContextFraction * 100) ?? "";
            float ctxTextW = dl.Measure(ctx, small);
            dl.Text(dl.Ellipsize(a.Where, small, area.W - ctxW - ctxTextW - th.S(24)), area.X, l2, small, th.Muted, v);
            if (u?.ContextFraction is not { } f) continue;
            dl.Text(ctx, area.Right - ctxTextW, l2, small, th.Muted, v);
            float barH = MathF.Round(MathF.Max(th.S(3), px * 0.3f));
            var track = new RectF(area.Right - ctxTextW - th.S(8) - ctxW, MathF.Round(l2 - small * 0.35f - barH / 2), ctxW, barH);
            dl.RoundRect(track, barH / 2, th.Muted, 0.25f * v);
            float fill = MathF.Round(ctxW * f);
            if (fill > 0) dl.RoundRect(track with { W = MathF.Max(fill, barH) }, barH / 2, LimitColor(th, f * 100), 0.9f * v);
        }
    }
}
