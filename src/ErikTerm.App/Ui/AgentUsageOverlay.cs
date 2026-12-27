using System.Globalization;
using ErikTerm.App.Agents;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>One running agent in the Agent Usage panel (texts as the overview has them).</summary>
internal sealed record AgentUsageLine(string Title, string Where, AgentUsage? Usage);

/// <summary>One day of the chart: its totals and each profile's part (none for a day recorded before profiles were kept).</summary>
internal sealed record AgentUsageDay(DateOnly Day, AgentCostTotals Totals, List<AgentProfileTotals> Profiles);

/// <summary>
/// The spending per Claude Code profile: each of the chart's days, and today, the last 7 days, this month and last month.
/// </summary>
internal sealed record AgentUsageProfiles(List<AgentUsageDay> Days, List<AgentProfileTotals> Today, List<AgentProfileTotals> Week,
    List<AgentProfileTotals> Month, List<AgentProfileTotals> LastMonth);

/// <summary>
/// One model of one agent in the Agent Usage panel: the agent's id (Agents/AgentSessionFiles.cs), the model's, and its
/// estimated cost today, in the last 7 days and this month.
/// </summary>
internal sealed record AgentModelLine(string Agent, string Model, double Today, double Week, double Month)
{
    /// <summary>The model's name as its agent shows it ("GPT-5.4", "Claude Sonnet 5.5"); by default made from its id.</summary>
    public string Name { get; init; } = ModelCosts.Name(Model);

    /// <summary>Each Claude Code profile's part of it, as far as it is known.</summary>
    public IReadOnlyList<AgentModelPart> Parts { get; init; } = [];

    /// <summary>What it cost in <paramref name="period"/>.</summary>
    public double In(ModelPeriod period) => period switch
    {
        ModelPeriod.Today => Today,
        ModelPeriod.Week => Week,
        _ => Month,
    };
}

/// <summary>One profile's part of what a model cost (null: the default profile).</summary>
internal readonly record struct AgentModelPart(string? Profile, double Today, double Week, double Month)
{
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
/// id (its colour; "" for what no model is known for), its name, its share of what was spent in the period (0 to 1) and
/// "~$1.20".
/// </summary>
internal readonly record struct AgentModelRow(string Model, string Name, double Share, string Cost, bool Agent = false)
{
    /// <summary>With several profiles in one list: the main one's share, drawn as a line under the bar; null: not split.</summary>
    public double? Main { get; init; }
    /// <summary>With several profiles in one list: what each spent on the model, for its details.</summary>
    public IReadOnlyList<(string? Profile, double Cost)>? Parts { get; init; }
    /// <summary>An agent's row that is one profile's (<see cref="Profile"/>): its dot, and its name after the agent's.</summary>
    public bool OfProfile { get; init; }
    public string? Profile { get; init; }
}

/// <summary>
/// What the Agent Usage panel shows; <see cref="Days"/> is the last seven days' cost, oldest first, ending <see cref="Today"/>.
/// <see cref="MonthTotals"/> is the calendar month to date, <see cref="LastMonthTotals"/> the whole month before it;
/// <see cref="Models"/> the models recorded this month (null: none); <see cref="MonthDays"/> this month's cost per day,
/// from the 1st to today. <see cref="Profiles"/> splits the spending by profile (null: not known); <see cref="Looks"/>
/// holds the names and colours set for profiles in Agent Usage Settings, keyed by AgentProfileSettings.Key (a profile not
/// in it: its folder's name).
/// </summary>
internal sealed record AgentUsageView(List<AgentUsageLine> Agents, AgentCostTotals TodayTotals, AgentCostTotals WeekTotals, double[] Days, DateOnly Today,
    List<UsageLimit> Limits, DateTimeOffset Now, AgentCostTotals MonthTotals = default, AgentCostTotals LastMonthTotals = default,
    List<AgentModelLine>? Models = null, double[]? MonthDays = null, AgentUsageProfiles? Profiles = null,
    Dictionary<string, AgentProfileLook>? Looks = null, List<AgentUsageAutomation>? Automations = null, double[]? AutomationDays = null,
    bool AutomationCards = false)
{
    /// <summary>The numbers are being worked out again from the agents' session files: shown as "updating" next to Cost.</summary>
    public bool Updating { get; init; }

    /// <summary>How many sessions spent something in the last seven days, this month and last month, each counted once; null: not known.</summary>
    public int? WeekSessions { get; init; }
    public int? MonthSessions { get; init; }
    public int? LastMonthSessions { get; init; }
}

/// <summary>
/// One [[automation]] in Agent Usage: what the agents in its runs' tabs spent over the last <see cref="SparkDays"/> days
/// (<see cref="Days"/>, oldest first, ending today), today, in the last 7 days, this month and last month (Sessions:
/// its runs that spent something), and, while it is configured, its schedule, agent and recent runs (oldest first).
/// </summary>
internal sealed record AgentUsageAutomation(string Name, double[] Days, AgentCostTotals Today, AgentCostTotals Week, AgentCostTotals Month,
    AgentCostTotals LastMonth, string? Schedule = null, string? Agent = null, List<Automations.AutomationRun>? Runs = null)
{
    public const int SparkDays = 14;
}

/// <summary>One line under Cost: a label and its value; a dim one is shown muted.</summary>
internal readonly record struct AgentCostLine(string Label, string Value, bool Dim = false);

/// <summary>What can be pointed at or picked with the keyboard in the panel: a usage window, a cost line, a day bar, a model or a running agent.</summary>
internal enum AgentUsagePart { Limit, Cost, Day, Model, Automation, Agent }

/// <summary>One of the panel's parts: its kind and its index among them.</summary>
internal readonly record struct AgentUsageItem(AgentUsagePart Part, int Index);

/// <summary>A line of an item's details; <see cref="Profile"/> puts that profile's dot before it when <see cref="Dot"/>.</summary>
internal readonly record struct AgentUsageTipLine(string Text, bool Dim = false, bool Dot = false, string? Profile = null);

/// <summary>The details of the item under the pointer or picked with the keyboard: what it is and its amounts.</summary>
internal sealed record AgentUsageTip(string Title, List<AgentUsageTipLine> Lines, bool TitleDot = false, string? Profile = null);

/// <summary>
/// Agent Usage (palette, <c>AgentUsage</c>): the account's usage windows as bars with their reset times, what agents
/// spent today, in the last seven days, this month and (dim, when there was any) last month, a bar per day, what each
/// agent's models cost (By model, grouped per agent, when any was recorded this month) and each running agent's model,
/// cost and context use. Tab or a click on By model's title picks this month (a bar for each of its days), today or the
/// last 7 days (seven bars). With more than one profile (a Claude Code CLAUDE_CONFIG_DIR, a Copilot CLI account) each
/// has its own colour: its usage windows under its name, its part of each day's bar, a dot before its agents. Pointing
/// at a part, or picking it with the arrow keys, shows its amounts. Esc, Enter, the action's key or a click outside
/// closes it. Data comes from Agents/AgentUsageBook.cs.
/// </summary>
internal sealed class AgentUsageOverlay
{
    private AgentUsageView? _view;
    private bool _open;
    private Tween _visible = new(0);
    private float _animMs = 160;
    private RectF _periodTitle;

    // From the last frame: the panel, where each part was drawn, and the parts in keyboard order.
    private RectF _panel;
    private readonly List<(RectF Rect, AgentUsageItem Item)> _hits = [];
    private readonly List<AgentUsageItem> _order = [];
    private AgentUsageItem? _selected;
    private bool _byMouse;

    /// <summary>The key that opens Agent Usage Settings from the panel.</summary>
    public static readonly string[] SettingsKey = ["s"];

    /// <summary>The key that lists By model per profile, and back in one list.</summary>
    public static readonly string[] PerProfileKey = ["p"];

    public bool IsOpen => _open;
    public bool IsAnimating(long now) => _visible.IsAnimating(now);

    /// <summary>The days the bars and By model show; this month each time the panel opens.</summary>
    public ModelPeriod Period { get; private set; }
    /// <summary>By model has a list per profile instead of one for all; not each time the panel opens.</summary>
    public bool PerProfile { get; private set; }
    /// <summary>The part whose details show (pointed at or picked), or null.</summary>
    public AgentUsageItem? Selected => _selected;

    public void Open(Theme th, AgentUsageView view, long now)
    {
        _animMs = th.AnimationMs;
        _open = true;
        _view = view;
        Period = ModelPeriod.Month;
        PerProfile = false;
        _selected = null;
        _hits.Clear();
        _order.Clear();
        _visible.Set(1, now, _animMs);
    }

    /// <summary>Tab: the next period, this month → today → the last 7 days → this month.</summary>
    public void NextPeriod()
    {
        Period = Next(Period);
        _selected = null; // the same bar or row is another day or model now
    }

    /// <summary>p: By model per profile, or in one list again; nothing with one profile.</summary>
    public void TogglePerProfile()
    {
        if (_view is not { } view || ClaudeProfiles(view).Count < 2) return;
        PerProfile = !PerProfile;
        _selected = null;
    }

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

    /// <summary>The pointer moved: its part shows its details. Off every part, details the pointer opened go away again.</summary>
    public void MouseMove(float x, float y)
    {
        if (!_open) return;
        if (HitTest(x, y) is { } item) (_selected, _byMouse) = (item, true);
        else if (_byMouse) _selected = null;
    }

    /// <summary>A click: false when it was outside the panel (that closes it); inside, it picks the part under it.</summary>
    public bool MouseDown(float x, float y)
    {
        if (!_panel.Contains(x, y)) return false;
        (_selected, _byMouse) = (HitTest(x, y), false);
        return true;
    }

    private AgentUsageItem? HitTest(float x, float y)
    {
        foreach (var (rect, item) in _hits)
            if (rect.Contains(x, y)) return item;
        return null;
    }

    /// <summary>
    /// Moves the pick: ↑/↓ (and k/j) part to part, the day bars counting as one row; ←/→ along the day bars (elsewhere like
    /// ↑/↓). False when the key isn't one of them (Tab picks the period: <see cref="NextPeriod"/>).
    /// </summary>
    public bool Key(uint key)
    {
        if (_order.Count == 0) return false;
        int step;
        bool rows;
        switch (key)
        {
            case Sdl.K_UP or 'k': (step, rows) = (-1, true); break;
            case Sdl.K_DOWN or 'j': (step, rows) = (1, true); break;
            case Sdl.K_LEFT or 'h': (step, rows) = (-1, false); break;
            case Sdl.K_RIGHT or 'l': (step, rows) = (1, false); break;
            default: return false;
        }
        _selected = Next(_order, _selected, step, rows);
        _byMouse = false;
        return true;
    }

    public static ModelPeriod Next(ModelPeriod p) => p switch
    {
        ModelPeriod.Month => ModelPeriod.Today,
        ModelPeriod.Today => ModelPeriod.Week,
        _ => ModelPeriod.Month,
    };

    /// <summary>
    /// The part after (or before) <paramref name="current"/> in <paramref name="order"/>, wrapping around; with
    /// <paramref name="rows"/> the day bars are one stop, entered at today. Nothing picked yet: the first part (the last going back).
    /// </summary>
    public static AgentUsageItem Next(List<AgentUsageItem> order, AgentUsageItem? current, int step, bool rows)
    {
        int n = order.Count;
        int i = current is { } c ? order.IndexOf(c) : -1;
        if (i < 0) return order[step > 0 ? 0 : n - 1];
        int j = (i + step + n) % n;
        if (!rows) return order[j];
        while (j != i && order[i].Part == AgentUsagePart.Day && order[j].Part == AgentUsagePart.Day) j = (j + step + n) % n; // leave the day row
        if (order[j].Part != AgentUsagePart.Day) return order[j];
        int last = j; // entering the day row: today, its last bar
        while (order[(last + 1) % n].Part == AgentUsagePart.Day && (last + 1) % n != j) last = (last + 1) % n;
        return order[last];
    }

    /// <summary>"$1.23"; "$0.00" for what can't be an amount.</summary>
    private static string Dollars(double usd) => AgentUsage.Cost(usd) ?? "$0.00";

    /// <summary>
    /// "$1.23 · 3 sessions · 42m working"; just the cost when the rest is unknown. Sessions only for one day, or
    /// counted over several (<see cref="Counted"/>): summed over days, a session that ran on two of them would count twice.
    /// </summary>
    public static string TotalsText(AgentCostTotals t, bool sessions)
    {
        var parts = new List<string>(3) { Dollars(t.CostUsd) };
        if (sessions && t.Sessions > 0) parts.Add(t.Sessions == 1 ? "1 session" : $"{t.Sessions} sessions");
        if (t.ApiDurationMs >= 60_000) parts.Add(UsageLimit.Duration(TimeSpan.FromMilliseconds(t.ApiDurationMs)) + " working");
        return string.Join(" · ", parts);
    }

    /// <summary>Several days' totals with <paramref name="sessions"/>, each counted once, in place of the days' numbers added up; null (not known) shows none.</summary>
    private static string Counted(AgentCostTotals t, int? sessions) => TotalsText(t with { Sessions = sessions ?? 0 }, sessions: true);

    /// <summary>
    /// The lines under Cost: today, the last 7 days, this month and last month (dim, only when something was spent then).
    /// </summary>
    public static List<AgentCostLine> CostLines(AgentUsageView view)
    {
        var lines = new List<AgentCostLine>(4)
        {
            new(TodayLabel, TotalsText(view.TodayTotals, sessions: true)),
            new(WeekLabel, Counted(view.WeekTotals, view.WeekSessions)),
            new(MonthLabel, Counted(view.MonthTotals, view.MonthSessions)),
        };
        var last = view.LastMonthTotals;
        if (last.CostUsd > 0) lines.Add(new(LastMonthLabel, Counted(last, view.LastMonthSessions), Dim: true));
        return lines;
    }

    /// <summary>By model shows at most this many models of each agent, the most expensive first.</summary>
    public const int MaxModelLines = 5;

    /// <summary>The row for what was spent in sessions whose models aren't known.</summary>
    public const string UnknownModel = "Unknown model";

    /// <summary>Everything spent in <paramref name="period"/>, whichever model it went to.</summary>
    private static double SpentIn(AgentUsageView view, ModelPeriod period) => period switch
    {
        ModelPeriod.Today => view.TodayTotals.CostUsd,
        ModelPeriod.Week => view.WeekTotals.CostUsd,
        _ => view.MonthTotals.CostUsd,
    };

    /// <summary>
    /// The rows under By model for <paramref name="period"/>: per agent that spent anything then (the most first) a row
    /// with its name and total ("Claude Code", "$12.00"; Copilot CLI's "~", an estimate from AI credits), then its models
    /// that cost anything, the most expensive first, each with its share of what was spent (estimates, so "~$0.42"). What
    /// no model is known for has a row of its own at the end, so the rows add up to the period's cost. At most
    /// <see cref="MaxModelLines"/> models an agent; <paramref name="more"/> the models left out. With several Claude Code
    /// profiles each model has the main one's share too.
    /// </summary>
    public static List<AgentModelRow> ModelRows(AgentUsageView view, ModelPeriod period, out int more)
    {
        var claude = ClaudeProfiles(view);
        var spent = (view.Models ?? []).Where(m => m.In(period) > 0).ToList();
        double known = spent.Sum(m => m.In(period)), rest = SpentIn(view, period) - known;
        if (rest < 0.005) rest = 0;
        double total = known + rest;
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
            rows.AddRange(models.Take(MaxModelLines).Select(m => Marked(m, period, total, claude)));
            more += Math.Max(0, models.Count - MaxModelLines);
        }
        if (rest > 0) rows.Add(new AgentModelRow("", UnknownModel, rest / total, AgentUsage.Amount(rest, estimated: false) ?? "", Agent: true));
        return rows;
    }

    /// <summary>A model's row, with its split when there are several <paramref name="claude"/> profiles and it is known; the first is the main one.</summary>
    private static AgentModelRow Marked(AgentModelLine m, ModelPeriod period, double total, List<string?> claude)
    {
        var row = new AgentModelRow(m.Model, m.Name, m.In(period) / total, ModelCosts.Cost(m.In(period)));
        var parts = claude.Count < 2 ? [] : m.Parts.Where(p => p.In(period) > 0).OrderBy(p => claude.IndexOf(p.Profile)).Select(p => (p.Profile, Cost: p.In(period))).ToList();
        if (parts.Count == 0) return row;
        return row with { Parts = parts, Main = parts.Where(p => p.Profile == claude[0]).Sum(p => p.Cost) / total };
    }

    /// <summary>The Claude Code profiles <paramref name="view"/> knows, the main one first (the default one, else the first by name).</summary>
    public static List<string?> ClaudeProfiles(AgentUsageView view) => [.. ProfilesOf(view).Where(p => !AgentProfile.IsCopilot(p))];

    /// <summary>
    /// The rows under By model listed per profile: for each Claude Code profile that spent anything (the most first) a row
    /// with its total, its models and what no model is known for; the other agents as in <see cref="ModelRows"/>; then what
    /// isn't known to be any profile's.
    /// </summary>
    public static List<AgentModelRow> ProfileModelRows(AgentUsageView view, ModelPeriod period, out int more)
    {
        double total = SpentIn(view, period), left = total;
        var rows = new List<AgentModelRow>();
        more = 0;
        foreach (var p in ProfilesIn(view, period).Where(p => !AgentProfile.IsCopilot(p.Profile) && p.Totals.CostUsd >= 0.005).OrderByDescending(p => p.Totals.CostUsd))
        {
            double spent = p.Totals.CostUsd;
            left -= spent;
            rows.Add(new AgentModelRow("", AgentTitle(AgentSessionFiles.ClaudeAgent), spent / total, AgentUsage.Amount(spent, estimated: false) ?? "", Agent: true) { OfProfile = true, Profile = p.Profile });
            var models = (view.Models ?? []).Select(m => (m.Model, m.Name, Cost: m.Parts.Where(x => x.Profile == p.Profile).Sum(x => x.In(period))))
                .Where(m => m.Cost > 0).OrderByDescending(m => m.Cost).ThenBy(m => m.Model, StringComparer.Ordinal).ToList();
            rows.AddRange(models.Take(MaxModelLines).Select(m => new AgentModelRow(m.Model, m.Name, m.Cost / total, ModelCosts.Cost(m.Cost))));
            more += Math.Max(0, models.Count - MaxModelLines);
            double unknown = spent - models.Sum(m => m.Cost);
            if (unknown >= 0.005) rows.Add(new AgentModelRow("", UnknownModel, unknown / total, AgentUsage.Amount(unknown, estimated: false) ?? ""));
        }
        var others = (view.Models ?? []).Where(m => m.Agent != AgentSessionFiles.ClaudeAgent).ToList();
        double othersSpent = others.Sum(m => m.In(period));
        var otherRows = ModelRows(view with { Models = others, TodayTotals = default, WeekTotals = default, MonthTotals = default }, period, out int othersMore);
        rows.AddRange(otherRows.Select(r => r with { Share = total > 0 ? r.Share * othersSpent / total : 0 }));
        more += othersMore;
        left -= othersSpent;
        if (left >= 0.005) rows.Add(new AgentModelRow("", "Not by profile", left / total, AgentUsage.Amount(left, estimated: false) ?? "", Agent: true));
        return rows;
    }

    private static List<AgentProfileTotals> ProfilesIn(AgentUsageView view, ModelPeriod period) => period switch
    {
        ModelPeriod.Today => view.Profiles?.Today,
        ModelPeriod.Week => view.Profiles?.Week,
        _ => view.Profiles?.Month,
    } ?? [];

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
    private const string TodayLabel = "Today", WeekLabel = "Last 7 days", MonthLabel = "This month", LastMonthLabel = "Last month";

    /// <summary>A cost line's totals and their split by profile; null for a line that has none.</summary>
    private static (AgentCostTotals Totals, List<AgentProfileTotals>? Split)? CostSplit(AgentUsageView view, string label) => label switch
    {
        TodayLabel => (view.TodayTotals, view.Profiles?.Today),
        WeekLabel => (view.WeekTotals, view.Profiles?.Week),
        MonthLabel => (view.MonthTotals, view.Profiles?.Month),
        LastMonthLabel => (view.LastMonthTotals, view.Profiles?.LastMonth),
        _ => null,
    };

    /// <summary>A running agent's model, with Copilot's AI credits after it: "gpt-5.4 · 42 credits".</summary>
    public static string ModelText(AgentUsage? u)
    {
        string model = u?.Model ?? "";
        if (AgentUsage.Credits(u?.AiCredits) is not { } credits) return model;
        return model.Length == 0 ? credits : $"{model} · {credits}";
    }

    /// <summary>The bar color of a usage window: accent, yellow from 80%, red from 95%.</summary>
    public static uint LimitColor(Theme th, double percent) => LimitColor(th, percent, th.Accent);

    /// <summary>A usage window's bar: <paramref name="normal"/> (its profile's colour), yellow from 80%, red from 95%.</summary>
    public static uint LimitColor(Theme th, double percent, uint normal)
    {
        if (percent >= 95) return th.Danger;
        return percent >= 80 ? th.Warning : normal;
    }

    // ---- Profiles -----------------------------------------------------------------------------------

    /// <summary>
    /// Every profile the view knows of (usage windows, running agents, spending), the default one first: more than one,
    /// and the panel tells them apart.
    /// </summary>
    public static List<string?> ProfilesOf(AgentUsageView view)
    {
        var all = view.Limits.Select(l => l.Profile).Concat(view.Agents.Where(a => a.Usage is not null).Select(a => a.Usage!.Profile));
        if (view.Profiles is { } p)
            all = all.Concat(p.Month.Concat(p.LastMonth).Concat(p.Week).Concat(p.Days.SelectMany(d => d.Profiles)).Where(t => t.Totals.CostUsd > 0).Select(t => t.Profile));
        var list = all.DistinctBy(profile => profile ?? "", StringComparer.Ordinal).ToList();
        list.Sort(AgentProfile.Compare);
        return list;
    }

    /// <summary>
    /// The colour of the <paramref name="index"/>th profile: the accent for the first, then from the scheme's magenta,
    /// cyan, green and blue each time the one farthest from every colour handed out so far (so a magenta that is nearly
    /// the accent comes last); round again past the last.
    /// </summary>
    public static uint ProfileColor(Theme th, int index)
    {
        var picked = new List<uint> { th.Accent };
        var left = new List<uint> { th.Magenta, th.Cyan, th.Success, th.Info };
        while (picked.Count <= index && left.Count > 0)
        {
            uint best = left.MaxBy(c => picked.Min(p => Distance(p, c)));
            picked.Add(best);
            left.Remove(best);
        }
        return picked[index % picked.Count];
    }

    private static float Distance(uint a, uint b)
    {
        int dr = Colors.R(a) - Colors.R(b), dg = Colors.G(a) - Colors.G(b), db = Colors.B(a) - Colors.B(b);
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    /// <summary>A profile's colour: the one set in Agent Usage Settings, else <see cref="ProfileColor"/> by its place among <paramref name="profiles"/>.</summary>
    public static uint ColorOf(Theme th, AgentUsageView view, List<string?> profiles, string? profile)
    {
        if (view.Looks?.GetValueOrDefault(AgentProfileSettings.Key(profile)).Color is { } name && TabColors.Resolve(name, th.Ansi, th.Brights) is { } rgb) return rgb;
        return ProfileColor(th, Math.Max(0, profiles.FindIndex(p => string.Equals(p, profile, StringComparison.Ordinal))));
    }

    /// <summary>A profile's name: the one set in Agent Usage Settings, else its folder's.</summary>
    public static string LabelOf(AgentUsageView view, string? profile) =>
        view.Looks?.TryGetValue(AgentProfileSettings.Key(profile), out var look) == true ? look.Label : AgentProfile.Label(profile);

    // ---- Details ------------------------------------------------------------------------------------

    /// <summary>
    /// The parts of <paramref name="view"/> in keyboard order: usage windows, cost lines, the bars of
    /// <paramref name="period"/>, the <paramref name="models"/> rows that have a split, automations, the running agents shown.
    /// </summary>
    public static List<AgentUsageItem> Items(AgentUsageView view, int costLines, int agentsShown, int automationsShown = 0,
        ModelPeriod period = ModelPeriod.Week, List<AgentModelRow>? models = null)
    {
        var list = new List<AgentUsageItem>();
        for (int i = 0; i < view.Limits.Count; i++) list.Add(new(AgentUsagePart.Limit, i));
        for (int i = 0; i < costLines; i++) list.Add(new(AgentUsagePart.Cost, i));
        for (int i = 0; i < BarDays(view, period).Length; i++) list.Add(new(AgentUsagePart.Day, i));
        for (int i = 0; i < (models?.Count ?? 0); i++)
            if (models![i].Parts is not null) list.Add(new(AgentUsagePart.Model, i));
        for (int i = 0; i < Math.Min(automationsShown, view.Automations?.Count ?? 0); i++) list.Add(new(AgentUsagePart.Automation, i));
        for (int i = 0; i < Math.Min(agentsShown, view.Agents.Count); i++) list.Add(new(AgentUsagePart.Agent, i));
        return list;
    }

    /// <summary>What a part's details say: its amounts, and with more than one profile each one's part; null for a part that isn't there.</summary>
    public static AgentUsageTip? Tip(AgentUsageView view, AgentUsageItem item, ModelPeriod period = ModelPeriod.Week)
    {
        bool several = ProfilesOf(view).Count > 1;
        return item.Part switch
        {
            AgentUsagePart.Limit when item.Index < view.Limits.Count => LimitTip(view, view.Limits[item.Index], several),
            AgentUsagePart.Cost when CostLines(view) is var costs && item.Index < costs.Count => CostTip(view, costs[item.Index], several),
            AgentUsagePart.Day when BarDays(view, period) is var bars && item.Index < bars.Length => DayTip(view, bars, item.Index, several),
            AgentUsagePart.Model when ModelRows(view, period, out _) is var models && item.Index < models.Count => ModelTip(view, models[item.Index]),
            AgentUsagePart.Automation when view.Automations is { } autos && item.Index < autos.Count => AutomationTip(view, autos[item.Index]),
            AgentUsagePart.Agent when item.Index < view.Agents.Count => AgentTip(view, view.Agents[item.Index], several),
            _ => null,
        };
    }

    private static AgentUsageTip LimitTip(AgentUsageView view, UsageLimit l, bool several)
    {
        var lines = new List<AgentUsageTipLine> { new(Math.Round(l.UsedPercent).ToString("0", CultureInfo.InvariantCulture) + "% used") };
        if (l.UsedUsd is not null && l.LimitUsd is > 0) lines.Add(new(l.Amount() + " spent"));
        if (l.ResetAt(view.Now) is { } at) lines.Add(new($"{Capitalize(l.ResetText(view.Now))} · {at}", Dim: true));
        return new AgentUsageTip(several ? $"{LabelOf(view, l.Profile)} · {l.Label}" : l.Label, lines, several, l.Profile);
    }

    /// <summary>A model's cost and what each profile spent of it; null when that isn't known.</summary>
    private static AgentUsageTip? ModelTip(AgentUsageView view, AgentModelRow row) => row.Parts is not { } parts ? null
        : new AgentUsageTip(row.Name, [new(row.Cost), .. parts.Select(p => new AgentUsageTipLine($"{LabelOf(view, p.Profile)}  {ModelCosts.Cost(p.Cost)}", Dot: true, Profile: p.Profile))]);

    private static AgentUsageTip CostTip(AgentUsageView view, AgentCostLine c, bool several)
    {
        var lines = new List<AgentUsageTipLine> { new(c.Value) };
        if (several && CostSplit(view, c.Label) is { Split: { } split } s) lines.AddRange(SplitLines(view, s.Totals, split));
        return new AgentUsageTip(c.Label, lines);
    }

    /// <summary>The <paramref name="index"/>th of the bars shown (<paramref name="bars"/>: this month's, else the last seven days').</summary>
    private static AgentUsageTip DayTip(AgentUsageView view, double[] bars, int index, bool several)
    {
        var day = view.Today.AddDays(index - bars.Length + 1);
        var detail = view.Profiles?.Days.FirstOrDefault(d => d.Day == day);
        var totals = detail?.Totals ?? new AgentCostTotals(bars[index], 0, 0, 0);
        string title = day.ToString("ddd MMM d", CultureInfo.InvariantCulture) + (day == view.Today ? " · today" : "");
        if (totals.CostUsd <= 0) return new AgentUsageTip(title, [new("Nothing spent", Dim: true)]);
        var lines = new List<AgentUsageTipLine> { new(TotalsText(totals, sessions: true)) };
        if (several && detail is not null) lines.AddRange(SplitLines(view, totals, detail.Profiles));
        lines.AddRange(AutomationDayLines(view, bars.Length - 1 - index, totals.CostUsd));
        return new AgentUsageTip(title, lines);
    }

    private static string AmountLabel(AgentUsage u)
    {
        if (u.CostEstimated) return "Estimated cost ";
        return u.CostUsd is null ? "Used " : "Cost ";
    }

    private static AgentUsageTip AgentTip(AgentUsageView view, AgentUsageLine a, bool several)
    {
        var u = a.Usage;
        var lines = new List<AgentUsageTipLine>();
        if (a.Where.Length > 0) lines.Add(new(a.Where, Dim: true));
        if (u is null) { lines.Add(new("Nothing reported yet", Dim: true)); return new AgentUsageTip(a.Title, lines); }
        if (ModelText(u) is { Length: > 0 } model) lines.Add(new(model));
        if (u.Amount() is { } amount) lines.Add(new(AmountLabel(u) + amount));
        if (ContextText(u) is { } ctx) lines.Add(new(ctx));
        if (several) lines.Add(new(LabelOf(view, u.Profile), Dot: true, Profile: u.Profile));
        return new AgentUsageTip(a.Title, lines);
    }

    /// <summary>Each profile's part of <paramref name="totals"/>, and what was recorded before profiles were kept (dim).</summary>
    private static IEnumerable<AgentUsageTipLine> SplitLines(AgentUsageView view, AgentCostTotals totals, List<AgentProfileTotals> split)
    {
        foreach (var p in split.Where(p => p.Totals.CostUsd > 0))
            yield return new($"{LabelOf(view, p.Profile)}  {TotalsText(p.Totals, sessions: false)}", Dot: true, Profile: p.Profile);
        double rest = totals.CostUsd - split.Sum(p => p.Totals.CostUsd);
        if (rest >= 0.005) yield return new($"not by profile  {AgentUsage.Cost(rest)}", Dim: true);
    }

    /// <summary>A day's split between what you ran by hand and what automations spent (each one dim), when they spent anything.</summary>
    /// <param name="back">How many days before today the day is.</param>
    private static IEnumerable<AgentUsageTipLine> AutomationDayLines(AgentUsageView view, int back, double total)
    {
        if (view.AutomationDays is not { } days || days.Length - 1 - back is not (var dayIndex and >= 0) || days[dayIndex] < 0.005) yield break;
        double auto = days[dayIndex];
        yield return new($"by hand  {AgentUsage.Cost(Math.Max(0, total - auto))}");
        yield return new($"automations  {AgentUsage.Cost(auto)}");
        foreach (var a in view.Automations ?? [])
        {
            int k = a.Days.Length - 1 - back;
            if (k >= 0 && a.Days[k] >= 0.005) yield return new($"  {a.Name}  {AgentUsage.Cost(a.Days[k])}", Dim: true);
        }
    }

    /// <summary>An automation's details: today, 7 days, this month (with runs), last month, the average run and the last one.</summary>
    public static AgentUsageTip AutomationTip(AgentUsageView view, AgentUsageAutomation a)
    {
        static string Line(AgentCostTotals t, bool runs)
        {
            string text = Dollars(t.CostUsd);
            if (runs && t.Sessions > 0) text += t.Sessions == 1 ? " · 1 run" : $" · {t.Sessions} runs";
            return text;
        }
        var lines = new List<AgentUsageTipLine>
        {
            new("Today  " + Line(a.Today, true)),
            new("Last 7 days  " + Line(a.Week, true)),
            new("This month  " + Line(a.Month, true)),
        };
        if (a.LastMonth.CostUsd > 0) lines.Add(new("Last month  " + Line(a.LastMonth, false), Dim: true));
        if (a.Month.Sessions > 0 && a.Month.CostUsd > 0) lines.Add(new("Average per run  " + AgentUsage.Cost(a.Month.CostUsd / a.Month.Sessions)));
        if (a.Runs is { Count: > 0 } runs && runs[^1] is var last)
        {
            string when = DateTimeOffset.FromUnixTimeMilliseconds(last.Started).ToOffset(view.Now.Offset).ToString("ddd HH:mm", CultureInfo.InvariantCulture);
            string cost = last.CostUsd is > 0 ? AgentUsage.Cost(last.CostUsd.Value) + " · " : "";
            lines.Add(new($"Last run {when}  {cost}{RunWord(last)}", Dim: true));
        }
        string title = a.Schedule is { } schedule ? $"{a.Name} · {schedule}" : a.Name;
        return new AgentUsageTip(title, lines);
    }

    /// <summary>How a run went, in a word: "done", "waited on you", "failed"…</summary>
    public static string RunWord(Automations.AutomationRun run) => run.State switch
    {
        Automations.AutomationRunState.Done when run.Waited == true => "done, waited on you",
        Automations.AutomationRunState.Done => "done",
        Automations.AutomationRunState.Failed => "failed",
        Automations.AutomationRunState.Skipped => "skipped",
        Automations.AutomationRunState.Exited => "agent exited",
        Automations.AutomationRunState.Closed => "tab closed",
        Automations.AutomationRunState.Waiting => "waiting on you",
        _ => "running",
    };

    /// <summary>A run's square: green done, yellow waited on you, red failed or ended early, accent while running.</summary>
    public static uint RunColor(Theme th, Automations.AutomationRun run) => run.State switch
    {
        Automations.AutomationRunState.Done => run.Waited == true ? th.Warning : th.Success,
        Automations.AutomationRunState.Waiting => th.Warning,
        Automations.AutomationRunState.Failed or Automations.AutomationRunState.Exited or Automations.AutomationRunState.Closed => th.Danger,
        Automations.AutomationRunState.Skipped => th.Muted,
        _ => th.Accent,
    };

    /// <summary>The days of a sparkline that stand out: more than twice the median of the days that spent anything.</summary>
    public static bool[] Spikes(double[] days)
    {
        var spent = days.Where(d => d > 0).OrderBy(d => d).ToArray();
        var spikes = new bool[days.Length];
        if (spent.Length < 3) return spikes;
        double median = spent[spent.Length / 2];
        for (int i = 0; i < days.Length; i++) spikes[i] = days[i] > 2 * median;
        return spikes;
    }

    /// <summary>"Context 38% · 76k of 200k tokens", "Context 38%", or null when unknown.</summary>
    public static string? ContextText(AgentUsage u)
    {
        if (u.ContextFraction is not { } f) return null;
        string text = "Context " + Math.Round(f * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        return u.ContextTokens is { } t && u.ContextSize is { } s and > 0 ? $"{text} · {Tokens(t)} of {Tokens(s)} tokens" : text;
    }

    /// <summary>"950", "76k", "1.2M".</summary>
    public static string Tokens(long n) => n switch
    {
        >= 1_000_000 => (n / 1e6).ToString(n >= 10_000_000 ? "0" : "0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => Math.Round(n / 1e3).ToString("0", CultureInfo.InvariantCulture) + "k",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The usage window rows: with several profiles each one's windows under its name (a null limit is that name's row).</summary>
    private static List<(string? Profile, UsageLimit? Limit, int Index)> LimitRows(AgentUsageView view, bool several)
    {
        var rows = new List<(string?, UsageLimit?, int)>();
        string? group = null;
        for (int i = 0; i < view.Limits.Count; i++)
        {
            var l = view.Limits[i];
            if (several && (i == 0 || !string.Equals(group, l.Profile, StringComparison.Ordinal))) rows.Add((l.Profile, null, -1));
            group = l.Profile;
            rows.Add((l.Profile, l, i));
        }
        return rows;
    }

    // ---- Drawing ------------------------------------------------------------------------------------

    /// <summary>The automations section: how many are shown, how high each is (cards are higher than lines), and all of it with its title.</summary>
    private static (int Count, float RowH, float Height) AutomationsSize(AgentUsageView view, Theme th, float lineH, float sectionH)
    {
        int count = Math.Min(view.Automations?.Count ?? 0, MaxAutomations);
        var (rowH, gap) = view.AutomationCards ? (MathF.Round(th.UiPx * 4.4f), th.S(4)) : (lineH, 0);
        return (count, rowH, count == 0 ? 0 : sectionH + count * rowH + gap);
    }

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f || _view is not { } view) return;
        dl.Rect(window, 0x000000, 0.28f * v);
        _hits.Clear();

        var profiles = ProfilesOf(view);
        bool several = profiles.Count > 1;
        var limitRows = LimitRows(view, several);
        float px = th.UiPx, small = px * 0.85f;
        float headerH = MathF.Round(px * 3.0f), footerH = MathF.Round(px * 2.3f);
        float lineH = MathF.Round(px * 1.9f), sectionH = MathF.Round(px * 2.0f), agentH = MathF.Round(px * 3.1f), chartH = MathF.Round(px * 5.2f);
        int limitCount = Math.Max(1, limitRows.Count);
        var costLines = CostLines(view);
        bool byModel = view.Models is { Count: > 0 };
        var (modelRows, modelNote) = RowsShown(view);
        int costRows = costLines.Count;
        int noteRows = modelNote is null ? 0 : 1;
        float modelsH = byModel ? sectionH + (modelRows.Count + noteRows) * lineH : 0;
        var (autoCount, autoRowH, autoH) = AutomationsSize(view, th, lineH, sectionH);
        int maxAgents = Math.Max(1, (int)((window.H * 0.8f - headerH - footerH - 3 * sectionH - limitCount * lineH - costRows * lineH - chartH - modelsH - autoH) / agentH));
        int agentRows = Math.Clamp(view.Agents.Count, 1, maxAgents);
        float width = MathF.Round(Widgets.FitWidth(px * 46, th.S(420), window.W - th.S(48)));
        float height = headerH + 3 * sectionH + limitCount * lineH + costRows * lineH + chartH + modelsH + autoH + agentRows * agentH + th.S(10) + footerH;
        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + MathF.Max(th.S(12), window.H * 0.1f) + slide), width, height);
        _panel = panel;
        _order.Clear();
        _order.AddRange(Items(view, costRows, agentRows, autoCount, Period, modelRows));
        if (_selected is { } sel && !_order.Contains(sel)) _selected = null;
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);

        float pad = th.S(18), left = panel.X + pad, right = panel.Right - pad;
        float hb = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = left + dl.Glyph(Icons.Graph, left, hb, px * 1.1f, th.Accent, v) + th.S(12);
        dl.Text("Agent Usage", x, hb, px * 1.1f, th.PanelFg, v, FontStyle.Bold);
        string today = "today " + Dollars(view.TodayTotals.CostUsd);
        dl.Text(today, right - dl.Measure(today, small), hb, small, th.Muted, v);
        Divider(dl, th, panel, panel.Y + headerH - 1, v);

        dl.PushClip(panel);
        float y = panel.Y + headerH;
        y = Section(dl, th, "Usage limits", left, y, sectionH, v);
        y = DrawLimits(dl, th, view, limitRows, profiles, new RectF(left, y, right - left, lineH), v);
        y = Section(dl, th, "Cost", left, y, sectionH, v);
        if (view.Updating) UpdatingNote(dl, th, right, y - sectionH, sectionH, now, v);
        for (int i = 0; i < costLines.Count; i++)
        {
            var row = new RectF(left, y, right - left, lineH);
            Hit(dl, th, row, new(AgentUsagePart.Cost, i), v);
            y = Row(dl, th, costLines[i].Label, costLines[i].Value, row, v, costLines[i].Dim);
        }
        DrawDays(dl, th, view, BarDays(view, Period), profiles, new RectF(left, y + th.S(4), right - left, chartH - th.S(8)), v);
        y += chartH;
        _periodTitle = default;
        if (byModel) y = DrawByModel(dl, th, view, (modelRows, modelNote), new RectF(left, y, right - left, lineH), sectionH, v);
        if (autoCount > 0) y = DrawAutomationsSection(dl, th, view, new RectF(left, y, right - left, autoRowH), autoCount, sectionH, v);
        if (AgentsNote(view.Agents.Count, agentRows) is { } hidden)
            dl.Text(hidden, right - dl.Measure(hidden, small), Widgets.Baseline(dl, small, y, sectionH), small, th.Muted, v);
        y = Section(dl, th, "Running agents", left, y, sectionH, v);
        DrawAgents(dl, th, view, profiles, new RectF(left, y, right - left, agentRows * agentH), agentH, v);
        dl.PopClip();

        float fy = panel.Bottom - footerH;
        Divider(dl, th, panel, fy, v);
        DrawHints(new FooterHints(dl, th, left, fy + footerH / 2, Widgets.Baseline(dl, px * 0.82f, fy, footerH), v, th.S(18)), view);

        if (_selected is { } item && Tip(view, item, Period) is { } tip && _hits.FindIndex(h => h.Item == item) is var at and >= 0)
            DrawTip(dl, th, view, tip, _hits[at].Rect, window, v);
    }

    /// <summary>The keys in the footer.</summary>
    private void DrawHints(FooterHints hints, AgentUsageView view)
    {
        hints.Add(AgentSessionsKeys.Tab, "period");
        hints.Add(AgentsOverlayKeys.Arrows, "details");
        if (view.Models is { Count: > 0 } && ClaudeProfiles(view).Count > 1) hints.Add(PerProfileKey, PerProfile ? "one list" : "per profile");
        if (view.Automations is { Count: > 0 }) hints.Add(CardsKey, view.AutomationCards ? "list" : "cards");
        hints.Add(SettingsKey, "profile settings");
        hints.Add(AgentsOverlayKeys.Esc, "close");
    }

    /// <summary>By model's rows as they are listed now, and the note under them; none without models.</summary>
    private (List<AgentModelRow> Rows, string? Note) RowsShown(AgentUsageView view)
    {
        if (view.Models is not { Count: > 0 }) return ([], null);
        bool perProfile = PerProfile && ClaudeProfiles(view).Count > 1;
        var rows = perProfile ? ProfileModelRows(view, Period, out int more) : ModelRows(view, Period, out more);
        return (rows, ModelNote(rows.Count, more, Period));
    }

    /// <summary>Right of the running agents' title: "24 more" when there is only room for some of them; null when all are shown.</summary>
    public static string? AgentsNote(int agents, int shown) => agents > shown ? $"{agents - shown} more" : null;

    /// <summary>Records where a part was drawn, and shades it when it is the one picked.</summary>
    private void Hit(DrawList dl, Theme th, RectF r, AgentUsageItem item, float v)
    {
        _hits.Add((r, item));
        if (_selected == item)
            dl.RoundRect(new RectF(r.X - th.S(6), r.Y, r.W + th.S(12), r.H), th.S(6), th.PanelFg, 0.07f * v);
    }

    /// <summary>The picked part's details in a small panel under it (over it when there's no room below).</summary>
    private static void DrawTip(DrawList dl, Theme th, AgentUsageView view, AgentUsageTip tip, RectF under, RectF window, float v)
    {
        var profiles = ProfilesOf(view);
        float px = th.UiPx * 0.9f, pad = th.S(10), dot = MathF.Round(px * 0.5f), dotGap = th.S(8);
        var m = dl.MetricsFor(px);
        float lineH = MathF.Round(m.Height * 1.4f);
        float DotW(bool hasDot) => hasDot ? dot + dotGap : 0;
        float w = DotW(tip.TitleDot) + dl.Measure(tip.Title, px, FontStyle.Bold);
        foreach (var l in tip.Lines) w = MathF.Max(w, DotW(l.Dot) + dl.Measure(l.Text, px));
        w = MathF.Min(w, window.W - th.S(24));
        float pw = MathF.Round(w + pad * 2), ph = MathF.Round(lineH * tip.Lines.Count + m.Height + pad * 2);
        float tx = Math.Clamp(MathF.Round(under.X), window.X + th.S(12), MathF.Max(window.X + th.S(12), window.Right - pw - th.S(12)));
        float ty = under.Bottom + th.S(4);
        if (ty + ph > window.Bottom - th.S(8)) ty = under.Y - ph - th.S(4);
        var r = new RectF(tx, MathF.Round(ty), pw, ph);
        Widgets.FloatingPanel(dl, th, r, th.S(8), v);

        float b = r.Y + pad + m.Ascender;
        void Line(string text, bool hasDot, string? profile, uint color, FontStyle style)
        {
            float lx = r.X + pad;
            if (hasDot)
            {
                dl.RoundRect(new RectF(lx, MathF.Round(b - m.Ascender / 2 - dot / 2 + th.S(1)), dot, dot), dot / 2, ColorOf(th, view, profiles, profile), v);
                lx += dot + dotGap;
            }
            dl.Text(dl.Ellipsize(text, px, r.Right - pad - lx, style), lx, b, px, color, v, style);
        }
        Line(tip.Title, tip.TitleDot, tip.Profile, th.PanelFg, FontStyle.Bold);
        foreach (var l in tip.Lines)
        {
            b += lineH;
            Line(l.Text, l.Dot, l.Profile, l.Dim ? th.Muted : th.PanelFg, FontStyle.Regular);
        }
    }

    /// <summary>
    /// A row under By model, returning the y under it: an agent's name and total in bold; a model's swatch and name
    /// indented under it, its share as a bar in its colour, with the main profile's part as a line under it
    /// (<paramref name="main"/> its colour), and what it cost.
    /// </summary>
    private static float ModelRow(DrawList dl, Theme th, AgentModelRow row, RectF r, uint main, float v)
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
        bool unknown = row.Model.Length == 0;
        float sw = unknown ? 0 : ModelSwatch.Draw(dl, th, row.Model, r.X + indent, r.Y + r.H / 2, v);
        dl.Text(dl.Ellipsize(row.Name, px, lw - indent - sw - th.S(8)), r.X + indent + sw, b, px, Colors.Mix(th.PanelFg, th.Muted, unknown ? 0.8f : 0.2f), v);
        float barH = MathF.Round(MathF.Max(th.S(4), px * 0.38f)), barW = MathF.Max(th.S(20), r.W - lw - costW - th.S(12));
        var bar = new RectF(r.X + lw, MathF.Round(r.Y + (r.H - barH) / 2), barW, barH);
        if (!unknown) ModelSwatch.Bar(dl, th, row.Model, bar, row.Share, v);
        if (row.Main is > 0 and var share)
            dl.Rect(new RectF(bar.X, bar.Bottom + th.S(2), MathF.Max(th.S(2), MathF.Round(barW * (float)Math.Min(1, share))), MathF.Max(1, th.S(2))), main, v);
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

    /// <summary>
    /// One line per usage window: name, bar, amount, reset time; with several profiles each one's windows under its name
    /// and dot, the bars in its colour. A note when there is none.
    /// </summary>
    private float DrawLimits(DrawList dl, Theme th, AgentUsageView view, List<(string? Profile, UsageLimit? Limit, int Index)> rows,
        List<string?> profiles, RectF line, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        if (rows.Count == 0)
        {
            const string none = "Not reported yet: Claude Code sends them on Pro and Max plans";
            dl.Text(dl.Ellipsize(none, small, line.W), line.X, Widgets.Baseline(dl, small, line.Y, line.H), small, th.Muted, v);
            return line.Bottom;
        }
        float y = line.Y;
        float labelW = line.W * 0.3f, resetW = dl.Measure("resets in 99h 59m", small), amountW = dl.Measure("$999 of $999", small);
        foreach (var (profile, l, index) in rows)
        {
            uint color = ColorOf(th, view, profiles, profile);
            if (l is null) // a profile's name over its windows
            {
                float sb = Widgets.Baseline(dl, small, y + line.H * 0.15f, line.H);
                float dot = MathF.Round(small * 0.55f);
                var m = dl.MetricsFor(small);
                dl.RoundRect(new RectF(line.X, MathF.Round(sb - m.Ascender / 2 - dot / 2 + th.S(1)), dot, dot), dot / 2, color, v);
                dl.Text(dl.Ellipsize(LabelOf(view, profile), small, line.W - dot - th.S(8), FontStyle.Bold), line.X + dot + th.S(8), sb, small,
                    Colors.Mix(th.PanelFg, color, 0.45f), v, FontStyle.Bold);
                y += line.H;
                continue;
            }
            var row = new RectF(line.X, y, line.W, line.H);
            Hit(dl, th, row, new(AgentUsagePart.Limit, index), v);
            float b = Widgets.Baseline(dl, px, y, line.H);
            dl.Text(dl.Ellipsize(l.Label, px, labelW - th.S(8)), line.X, b, px, Colors.Mix(th.PanelFg, th.Muted, 0.2f), v);
            float barX = line.X + labelW, barW = MathF.Max(th.S(20), line.W - labelW - resetW - amountW - th.S(24));
            float barH = MathF.Round(MathF.Max(th.S(4), px * 0.38f));
            var track = new RectF(barX, MathF.Round(y + (line.H - barH) / 2), barW, barH);
            uint c = LimitColor(th, l.UsedPercent, color);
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

    /// <summary>How much smaller than usual the day amounts' text may be to fit over the bars, tried in turn.</summary>
    private static readonly float[] AmountScales = [1, 0.95f, 0.9f, 0.85f, 0.8f];

    /// <summary>
    /// What is written over each day's bar (null: nothing was spent) and how much smaller than usual, so that each fits in
    /// <paramref name="room"/>: the amounts in full ("$1,163"), else short ("$1.2k"), else without the dollar sign ("1.2k");
    /// all of them the same way. <paramref name="width"/> measures a text at a scale (not in proportion: a font's widths are
    /// rounded to pixels). One that still doesn't fit is left out.
    /// </summary>
    public static (string?[] Texts, float Scale) DayAmounts(double[] days, Func<string, float, float> width, float room)
    {
        var full = Texts(d => AgentUsage.Cost(d));
        if (Fits(full, 1)) return (full, 1);
        var dollars = Texts(d => ShortCost(d, "$"));
        if (Largest(dollars) is { } scale) return (dollars, scale);
        var bare = Texts(d => ShortCost(d, ""));
        if (Largest(bare) is { } smaller) return (bare, smaller);
        float smallest = AmountScales[^1];
        return (Array.ConvertAll(bare, t => Fits([t], smallest) ? t : null), smallest);

        string?[] Texts(Func<double, string?> text) => Array.ConvertAll(days, d => d > 0 ? text(d) : null);
        bool Fits(string?[] all, float at) => Array.TrueForAll(all, t => t is null || width(t, at) <= room);
        float? Largest(string?[] all) => AmountScales.Where(s => Fits(all, s)).Select(s => (float?)s).FirstOrDefault();
    }

    /// <summary>An amount in as few characters as say something: "$1.2k", "$12k", "$294", "&lt;$1".</summary>
    private static string ShortCost(double usd, string sign) => usd switch
    {
        < 1 => "<" + sign + "1",
        < 999.5 => sign + usd.ToString("0", CultureInfo.InvariantCulture),
        < 9950 => sign + (usd / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => sign + (usd / 1000).ToString("0", CultureInfo.InvariantCulture) + "k",
    };

    /// <summary>
    /// A small bar per day of <paramref name="days"/> (oldest first, ending today), today's brighter, with what was spent
    /// above each (<see cref="DayAmounts"/>) and the day under it; with several profiles each bar is stacked by profile
    /// (what came before profiles were kept at the bottom, in the plain colour).
    /// </summary>
    private void DrawDays(DrawList dl, Theme th, AgentUsageView view, double[] days, List<string?> profiles, RectF r, float v)
    {
        float small = th.UiPx * 0.72f;
        float labelH = MathF.Round(small * 1.6f);
        double max = days.DefaultIfEmpty().Max();
        int n = days.Length;
        // At least seven slots: early in a month the bars keep their width instead of filling the panel.
        int slots = Math.Max(n, 7);
        float amountH = MathF.Round(small * 1.5f); // room over the tallest bar for its amount
        float gap = th.S(n > 7 ? 3 : 8), w = (r.W - gap * (slots - 1)) / slots, barArea = r.H - labelH;
        bool narrow = dl.Measure("30", small) > w;
        var (amounts, amountScale) = n == 0 ? ([], 1f) : DayAmounts(days, (t, scale) => dl.Measure(t, small * scale, FontStyle.Bold), w + gap - th.S(2));
        for (int i = 0; i < n; i++)
        {
            float bx = MathF.Round(r.X + i * (w + gap));
            var item = new AgentUsageItem(AgentUsagePart.Day, i);
            bool isToday = i == n - 1, picked = _selected == item;
            _hits.Add((new RectF(bx - gap / 2, r.Y, w + gap, r.H), item));
            if (picked) dl.RoundRect(new RectF(bx - th.S(3), r.Y - th.S(2), w + th.S(6), r.H + th.S(2)), th.S(6), th.PanelFg, 0.07f * v);
            bool bright = isToday || picked;
            uint text = bright ? th.PanelFg : th.Muted;
            float alpha = (bright ? 0.95f : 0.8f) * v;
            dl.RoundRect(new RectF(bx, r.Y + barArea - th.S(2), w, th.S(2)), th.S(1), th.Muted, 0.25f * v); // the baseline
            if (days[i] > 0) // then max is too
            {
                float h = MathF.Max(th.S(3), MathF.Round((barArea - amountH - th.S(4)) * (float)(days[i] / max)));
                var bar = new DayBar(new RectF(bx, r.Y + barArea - h, w, h), days[i], view.Today.AddDays(i - n + 1), alpha, bright);
                DrawDayAmount(dl, th, bar, amounts[i], small * amountScale, v);
                DrawDayBar(dl, th, view, profiles, bar);
                if (AutomationShare(view, n - i, days[i]) is { } share) DrawAutomationPart(dl, th, bar, share);
            }
            string label = DayName(view.Today.AddDays(i - n + 1), n, isToday, narrow);
            dl.Text(label, bx + (w - dl.Measure(label, small)) / 2, Widgets.Baseline(dl, small, r.Bottom - labelH, labelH), small, text, v);
        }
    }

    /// <summary>
    /// By model: its title (which period; a click on it picks the next) with whose part the lines under the bars are, a row
    /// per agent and model, and the note under them.
    /// </summary>
    private float DrawByModel(DrawList dl, Theme th, AgentUsageView view, (List<AgentModelRow> Rows, string? Note) models, RectF line, float sectionH, float v)
    {
        var (modelRows, modelNote) = models;
        var profiles = ProfilesOf(view);
        float left = line.X, right = line.Right, y = line.Y;
        _periodTitle = new RectF(left, y, right - left, sectionH);
        y = Section(dl, th, PeriodTitle(Period), left, y, sectionH, v);
        const string tabHint = "tab";
        float hintPx = th.UiPx * 0.78f;
        float hintB = Widgets.Baseline(dl, hintPx, y - sectionH * 0.8f, sectionH), hintX = right - dl.Measure(tabHint, hintPx);
        dl.Text(tabHint, hintX, hintB, hintPx, th.Muted, v);
        uint main = th.Accent;
        if (modelRows.Exists(r => r.Main is not null))
        {
            string? profile = ClaudeProfiles(view)[0];
            main = ColorOf(th, view, profiles, profile);
            string label = LabelOf(view, profile);
            float labelX = hintX - th.S(18) - dl.Measure(label, hintPx);
            dl.Text(label, labelX, hintB, hintPx, th.Muted, v);
            dl.Rect(new RectF(labelX - th.S(22), MathF.Round(hintB - dl.MetricsFor(hintPx).Ascender * 0.35f), th.S(16), MathF.Max(1, th.S(2))), main, v);
        }
        for (int i = 0; i < modelRows.Count; i++)
        {
            var row = new RectF(left, y, right - left, line.H);
            if (modelRows[i].Parts is not null) Hit(dl, th, row, new(AgentUsagePart.Model, i), v);
            if (modelRows[i].OfProfile) row = ProfileMark(dl, th, view, profiles, modelRows[i], row, v);
            y = ModelRow(dl, th, modelRows[i], row, main, v);
        }
        if (modelNote is not null) y = Row(dl, th, "", modelNote, new RectF(left, y, right - left, line.H), v, dim: true);
        return y;
    }

    /// <summary>The dot before a profile's row under By model and its name after the agent's; returns what is left of the row for the rest.</summary>
    private static RectF ProfileMark(DrawList dl, Theme th, AgentUsageView view, List<string?> profiles, AgentModelRow row, RectF r, float v)
    {
        float px = th.UiPx, dot = MathF.Round(px * 0.5f), indent = dot + th.S(8), b = Widgets.Baseline(dl, px, r.Y, r.H);
        dl.RoundRect(new RectF(r.X, MathF.Round(b - dl.MetricsFor(px).Ascender / 2 - dot / 2 + th.S(1)), dot, dot), dot / 2, ColorOf(th, view, profiles, row.Profile), v);
        float x = r.X + indent + dl.Measure(row.Name, px, FontStyle.Bold);
        dl.Text(dl.Ellipsize(" · " + LabelOf(view, row.Profile), px, r.W * 0.4f), x, b, px, th.Muted, v);
        return new RectF(r.X + indent, r.Y, r.W - indent, r.H);
    }

    /// <summary>Automations: the title with its note, and <paramref name="count"/> rows (or cards) of <paramref name="row"/>'s height.</summary>
    private float DrawAutomationsSection(DrawList dl, Theme th, AgentUsageView view, RectF row, int count, float sectionH, float v)
    {
        float left = row.X, right = row.Right, y = row.Y, small = th.UiPx * 0.85f;
        y = Section(dl, th, "Automations", left, y, sectionH, v);
        string note = AutomationsNote(view);
        dl.Text(note, right - dl.Measure(note, small), Widgets.Baseline(dl, small, row.Y, sectionH), small, th.Muted, v);
        y = DrawAutomations(dl, th, view, new RectF(left, y, right - left, count * row.H), count, row.H, v);
        return view.AutomationCards ? y + th.S(4) : y;
    }

    /// <summary>A day's bar as drawn: where, what was spent that day, how opaque, and whether it is today's or picked (the others are muted).</summary>
    private readonly record struct DayBar(RectF Rect, double Cost, DateOnly Day, float Alpha, bool Bright)
    {
        public uint Shade(Theme th, uint color) => Bright ? color : Colors.Mix(color, th.Muted, 0.55f);
    }

    /// <summary>The automations' share of a day's <paramref name="cost"/>, the <paramref name="fromEnd"/>th day from the end (1 = today); null when they spent nothing.</summary>
    public static double? AutomationShare(AgentUsageView view, int fromEnd, double cost)
    {
        if (view.AutomationDays is not { } days || fromEnd > days.Length) return null;
        double spent = days[^fromEnd];
        return spent >= 0.005 ? spent / cost : null;
    }

    /// <summary>What was spent that day, over its bar (null: no room for it).</summary>
    private static void DrawDayAmount(DrawList dl, Theme th, DayBar bar, string? spent, float px, float v)
    {
        if (spent is null) return;
        dl.Text(spent, bar.Rect.X + (bar.Rect.W - dl.Measure(spent, px, FontStyle.Bold)) / 2, MathF.Round(bar.Rect.Y - th.S(4)), px, bar.Bright ? th.PanelFg : th.Muted, v, FontStyle.Bold);
    }

    /// <summary>
    /// How high each part of a bar <paramref name="height"/> high is, in whole pixels that add up to it. A part of at least
    /// 1% gets <paramref name="min"/>, when they all fit, so a small one can be seen; the largest gives that up.
    /// </summary>
    public static float[] PartHeights(IReadOnlyList<double> costs, float height, float min)
    {
        double total = costs.Sum();
        if (total <= 0) return new float[costs.Count];
        float least = height >= min * costs.Count ? min : 0;
        var heights = costs.Select(c => MathF.Max(c >= total * 0.01 ? least : 0, MathF.Round(height * (float)(c / total)))).ToArray();
        int largest = Array.IndexOf(heights, heights.Max());
        heights[largest] = MathF.Max(0, heights[largest] + height - heights.Sum());
        return heights;
    }

    /// <summary>
    /// One day's bar: in the accent colour, or with several <paramref name="profiles"/> stacked by profile from the bottom
    /// (the unattributed rest first, in the plain colour); the topmost part keeps the rounded top.
    /// </summary>
    private static void DrawDayBar(DrawList dl, Theme th, AgentUsageView view, List<string?> profiles, DayBar bar)
    {
        var r = bar.Rect;
        var split = profiles.Count < 2 ? null : view.Profiles?.Days.FirstOrDefault(d => d.Day == bar.Day)?.Profiles.Where(p => p.Totals.CostUsd > 0).ToList();
        if (split is not { Count: > 0 })
        {
            dl.RoundRect(r, th.S(3), bar.Shade(th, th.Accent), bar.Alpha);
            return;
        }
        double rest = Math.Max(0, bar.Cost - split.Sum(p => p.Totals.CostUsd));
        var parts = new List<(double Cost, uint Color)>();
        if (rest > 0.005) parts.Add((rest, Colors.Mix(th.Muted, th.PanelBg, 0.2f)));
        parts.AddRange(split.Select(p => (p.Totals.CostUsd, ColorOf(th, view, profiles, p.Profile))));
        float bottom = r.Bottom;
        var heights = PartHeights([.. parts.Select(p => p.Cost)], r.H, th.S(3));
        int top = Array.FindLastIndex(heights, h => h > 0);
        for (int k = 0; k <= top; k++)
        {
            bool last = k == top;
            float ph = heights[k];
            if (ph <= 0) continue;
            var seg = new RectF(r.X, bottom - ph, r.W, ph);
            if (last) dl.RoundRect(seg, MathF.Min(th.S(3), ph / 2), bar.Shade(th, parts[k].Color), bar.Alpha);
            else dl.Rect(seg, bar.Shade(th, parts[k].Color), bar.Alpha);
            bottom -= ph;
        }
    }

    /// <summary>The automations' <paramref name="share"/> of a day's bar, at its bottom: stripes in the warning colour.</summary>
    private static void DrawAutomationPart(DrawList dl, Theme th, DayBar bar, double share)
    {
        var r = bar.Rect;
        float ah = MathF.Max(th.S(4), MathF.Round(r.H * (float)Math.Min(1, share)));
        uint color = bar.Shade(th, th.Warning);
        dl.Rect(new RectF(r.X, r.Bottom - ah, r.W, ah), color, 0.55f * bar.Alpha);
        float stripe = th.S(2), step = th.S(5);
        for (float sy = r.Bottom - stripe; sy >= r.Bottom - ah; sy -= step)
            dl.Rect(new RectF(r.X, sy, r.W, stripe), color, bar.Alpha);
    }

    /// <summary>
    /// Each running agent: title and where on the left (with several profiles a dot in its profile's colour first), model
    /// and cost on the right, a context bar under them.
    /// </summary>
    private void DrawAgents(DrawList dl, Theme th, AgentUsageView view, List<string?> profiles, RectF area, float rowH, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        if (view.Agents.Count == 0)
        {
            const string none = "No coding agents running";
            dl.Text(none, area.X, Widgets.Baseline(dl, small, area.Y, rowH), small, th.Muted, v);
            return;
        }
        bool several = profiles.Count > 1;
        int shown = Math.Max(1, (int)(area.H / rowH));
        for (int i = 0; i < Math.Min(shown, view.Agents.Count); i++)
        {
            var a = view.Agents[i];
            float top = area.Y + i * rowH;
            Hit(dl, th, new RectF(area.X, top + th.S(2), area.W, rowH - th.S(4)), new(AgentUsagePart.Agent, i), v);
            float l1 = MathF.Round(top + rowH * 0.40f), l2 = MathF.Round(top + rowH * 0.78f);
            var u = a.Usage;
            string cost = u?.Amount() ?? "";
            float costW = dl.Measure(cost, px, FontStyle.Bold);
            dl.Text(cost, area.Right - costW, l1, px, th.PanelFg, v, FontStyle.Bold);
            string model = ModelText(u);
            float modelW = model.Length == 0 ? 0 : dl.Measure(model, small);
            float modelX = area.Right - costW - (costW > 0 ? th.S(12) : 0) - modelW;
            if (model.Length > 0) dl.Text(model, modelX, l1, small, th.Muted, v);
            float tx = area.X;
            if (several && u is not null)
            {
                float dot = MathF.Round(px * 0.5f);
                var m = dl.MetricsFor(px);
                dl.RoundRect(new RectF(tx, MathF.Round(l1 - m.Ascender / 2 - dot / 2 + th.S(1)), dot, dot), dot / 2, ColorOf(th, view, profiles, u.Profile), v);
                tx += dot + th.S(8);
            }
            dl.Text(dl.Ellipsize(a.Title, px, modelX - tx - th.S(12), FontStyle.Bold), tx, l1, px, th.PanelFg, v, FontStyle.Bold);

            float ctxW = th.S(90);
            string ctx = AgentUsage.Context(u?.ContextFraction * 100) ?? "";
            float ctxTextW = dl.Measure(ctx, small);
            dl.Text(dl.Ellipsize(a.Where, small, area.Right - tx - ctxW - ctxTextW - th.S(24)), tx, l2, small, th.Muted, v);
            if (u?.ContextFraction is not { } f) continue;
            dl.Text(ctx, area.Right - ctxTextW, l2, small, th.Muted, v);
            float barH = MathF.Round(MathF.Max(th.S(3), px * 0.3f));
            var track = new RectF(area.Right - ctxTextW - th.S(8) - ctxW, MathF.Round(l2 - small * 0.35f - barH / 2), ctxW, barH);
            dl.RoundRect(track, barH / 2, th.Muted, 0.25f * v);
            float fill = MathF.Round(ctxW * f);
            if (fill > 0) dl.RoundRect(track with { W = MathF.Max(fill, barH) }, barH / 2, LimitColor(th, f * 100), 0.9f * v);
        }
    }

    // ---- Automations ----------------------------------------------------------------------------------

    /// <summary>The most automations listed; the rest are left out (they're sorted by what they spent).</summary>
    public const int MaxAutomations = 4;

    private static readonly string[] CardsKey = ["c"];

    /// <summary>Right of the section title: "14 days" over the list; over the cards, the automations' part of this month.</summary>
    public static string AutomationsNote(AgentUsageView view)
    {
        if (!view.AutomationCards) return $"{AgentUsageAutomation.SparkDays} days · 7 days";
        double month = view.Automations?.Sum(a => a.Month.CostUsd) ?? 0;
        return $"this month · {Dollars(month)} of {Dollars(view.MonthTotals.CostUsd)}";
    }

    /// <summary>
    /// Each automation (most spent first): as a list (robot, name, a sparkline of its last 14 days with a day that stands
    /// out in red, the last 7 days' cost), or as cards (name, schedule and agent, this month's cost; its last runs as
    /// squares, runs and average, this month against last). Returns the y under them.
    /// </summary>
    private float DrawAutomations(DrawList dl, Theme th, AgentUsageView view, RectF area, int count, float rowH, float v)
    {
        float px = th.UiPx;
        var autos = view.Automations!;
        for (int i = 0; i < count; i++)
        {
            var a = autos[i];
            float top = area.Y + i * rowH;
            var item = new AgentUsageItem(AgentUsagePart.Automation, i);
            if (view.AutomationCards) DrawCard(dl, th, view, a, new RectF(area.X, top + th.S(3), area.W, rowH - th.S(6)), item, v);
            else
            {
                var row = new RectF(area.X, top, area.W, rowH);
                Hit(dl, th, row, item, v);
                float baseline = Widgets.Baseline(dl, px, top, rowH);
                float x = area.X + dl.Glyph(Icons.Robot, area.X, baseline, px, th.Accent, v) + th.S(8);
                string cost = AgentUsage.Cost(a.Week.CostUsd) ?? "—";
                float costW = MathF.Max(dl.Measure(cost, px, FontStyle.Bold), dl.Measure("$00.00", px, FontStyle.Bold));
                dl.Text(cost, area.Right - dl.Measure(cost, px, FontStyle.Bold), baseline, px, a.Week.CostUsd > 0 ? th.PanelFg : th.Muted, v, FontStyle.Bold);
                float sparkW = th.S(84), sparkX = area.Right - costW - th.S(12) - sparkW;
                DrawSpark(dl, th, a.Days, new RectF(sparkX, top + rowH * 0.22f, sparkW, rowH * 0.56f), v);
                dl.Text(dl.Ellipsize(a.Name, px, sparkX - x - th.S(10)), x, baseline, px, th.PanelFg, v);
            }
        }
        return area.Y + count * rowH;
    }

    private static void DrawSpark(DrawList dl, Theme th, double[] days, RectF r, float v)
    {
        double max = days.Length == 0 ? 0 : days.Max();
        var spikes = Spikes(days);
        float gap = th.S(2), w = (r.W - gap * (days.Length - 1)) / days.Length;
        for (int k = 0; k < days.Length; k++)
        {
            float bx = r.X + k * (w + gap);
            dl.Rect(new RectF(bx, r.Bottom - th.S(1), w, th.S(1)), th.Muted, 0.3f * v);
            if (max <= 0 || days[k] <= 0) continue;
            float h = MathF.Max(th.S(2), MathF.Round(r.H * (float)(days[k] / max)));
            dl.Rect(new RectF(bx, r.Bottom - h, w, h), spikes[k] ? th.Danger : th.Warning, 0.85f * v);
        }
    }

    private void DrawCard(DrawList dl, Theme th, AgentUsageView view, AgentUsageAutomation a, RectF card, AgentUsageItem item, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        _hits.Add((card, item));
        bool picked = _selected == item;
        dl.RoundRect(card, th.S(8), th.PanelFg, (picked ? 0.08f : 0.035f) * v);
        dl.RoundedOutline(card, th.S(8), th.S(1), th.Muted, (picked ? 0.5f : 0.25f) * v);
        float pad = th.S(10), l = card.X + pad, rr = card.Right - pad;
        float b1 = MathF.Round(card.Y + card.H * 0.40f), b2 = MathF.Round(card.Y + card.H * 0.80f);

        string cost = Dollars(a.Month.CostUsd);
        float costW = dl.Measure(cost, px, FontStyle.Bold);
        dl.Text(cost, rr - costW, b1, px, th.PanelFg, v, FontStyle.Bold);
        float x = l + dl.Glyph(Icons.Robot, l, b1, px, th.Accent, v) + th.S(8);
        string name = dl.Ellipsize(a.Name, px, (rr - costW - x) * 0.55f, FontStyle.Bold);
        x += dl.Text(name, x, b1, px, th.PanelFg, v, FontStyle.Bold) + th.S(10);
        string meta = string.Join(" · ", new[] { a.Schedule, a.Agent }.Where(s => !string.IsNullOrEmpty(s)));
        if (meta.Length > 0) dl.Text(dl.Ellipsize(meta, small, rr - costW - th.S(12) - x), x, b1, small, th.Muted, v);

        // Line 2: the last runs as squares, then runs and average, and this month against last on the right.
        float sq = MathF.Round(px * 0.62f), sqGap = th.S(3), sx = l;
        var runs = a.Runs ?? [];
        const int slots = 12;
        for (int k = 0; k < slots; k++)
        {
            int idx = runs.Count - slots + k;
            var box = new RectF(sx, MathF.Round(b2 - small * 0.35f - sq / 2), sq, sq);
            if (idx >= 0) dl.RoundRect(box, th.S(2), RunColor(th, runs[idx]), 0.9f * v);
            else dl.RoundRect(box, th.S(2), th.Muted, 0.25f * v);
            sx += sq + sqGap;
        }
        dl.Text(CardStats(a), sx + th.S(8), b2, small, th.Muted, v);
        string trend = Trend(a.Month.CostUsd, a.LastMonth.CostUsd, view.Today);
        if (trend.Length > 0) dl.Text(trend, rr - dl.Measure(trend, small), b2, small, th.Muted, v);
    }

    /// <summary>A card's "5 runs · $0.12 avg", or that nothing was spent or run yet.</summary>
    private static string CardStats(AgentUsageAutomation a)
    {
        int runs = a.Month.Sessions;
        if (runs > 0 && a.Month.CostUsd > 0) return $"{ErikTerm.Ui.Counted.Of(runs, "run", "runs")} · {AgentUsage.Cost(a.Month.CostUsd / runs)} avg";
        return a.Runs is { Count: > 0 } ? "nothing spent this month" : "no runs yet";
    }

    /// <summary>"↑ 18% vs Nov", "↓ 5% vs Nov", "new" (nothing last month), or "" when nothing was spent at all.</summary>
    public static string Trend(double month, double lastMonth, DateOnly today)
    {
        if (month <= 0 && lastMonth <= 0) return "";
        if (lastMonth <= 0) return "new";
        string prev = today.AddMonths(-1).ToString("MMM", CultureInfo.InvariantCulture);
        double change = (month - lastMonth) / lastMonth * 100;
        return $"{(change >= 0 ? "↑" : "↓")} {Math.Abs(change).ToString("0", CultureInfo.InvariantCulture)}% vs {prev}";
    }
}
