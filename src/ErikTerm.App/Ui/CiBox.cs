using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Ui;

/// <summary>What a line of the expanded CI box is; <see cref="CiLineKind.Body"/>: running text (Issues &amp; PRs' details pane).</summary>
internal enum CiLineKind : byte { Title, Sub, Header, Row, Agent, Doing, More, Hint, Body }

/// <summary>
/// A line of the expanded CI box: its text, the text on its right (a duration, "1 of 2", "GitHub"), a row's mark and
/// the row itself (<see cref="Row"/>, which Enter and o act on; null for lines that aren't rows).
/// </summary>
internal sealed record CiLine(CiLineKind Kind, string Text, string Right = "", CiMark? Mark = null, CiRow? Row = null);

/// <summary>
/// The expanded CI box's content for one tab, built from the track (pure, for the tests): the PR tab (title, branch →
/// base, the agent when there is one, the checks failing first, reviews or policies) or the base branch's tab (the
/// build for the merge commit, or the latest). Rebuilt when the track changes, the tab changes, or a second passes
/// (the durations); never per frame.
/// </summary>
internal sealed record CiBoxModel(IReadOnlyList<CiLine> Lines, string PrTab, CiMark? PrMark, string BaseTab, CiMark? BaseMark)
{
    /// <summary>At most this many rows of a list show; the rest are "+N more".</summary>
    public const int MaxRows = 10;

    /// <summary>The lines that are rows (the selection moves through these), in order.</summary>
    public IEnumerable<CiLine> Rows => Lines.Where(l => l.Row is not null);

    /// <summary>At most this many lines of the message show in the send question; the rest are "… N more lines".</summary>
    public const int PreviewLines = 8;

    /// <param name="agentName">The agent running in the pane, which <c>s</c> sends failures to; null: none, so no <c>s</c>.</param>
    /// <param name="send">Failures on their way to that agent: the question shows instead of the tab.</param>
    public static CiBoxModel Build(CiTrack t, int tab, bool agent, bool focused, DateTimeOffset now, string? agentName = null, CiSend? send = null)
    {
        var pr = t.Pr ?? new CiPr();
        string number = t.Provider.PrPrefix + pr.Number;
        string baseName = pr.Base.Length > 0 ? pr.Base : "main";
        string host = t.Provider.Host == CiHost.GitHub ? "GitHub" : "Azure DevOps";
        CiMark? prMark = MarkOf(pr);
        List<CiLine> lines;
        if (send is not null && ReferenceEquals(send.Track, t)) lines = SendLines(send, agentName ?? "the agent", focused);
        else
        {
            lines = tab == 1 ? BaseLines(t, pr, number, baseName, host, now) : PrLines(t, pr, number, host, agent, now);
            if (focused) lines.Add(HintLine(t, tab, agentName));
        }
        return new CiBoxModel(lines, "PR " + number, prMark, baseName, t.Base?.Mark);
    }

    /// <summary>The PR tab's mark: a pass once merged, else its checks' (none without checks).</summary>
    internal static CiMark? MarkOf(CiPr pr)
    {
        if (pr.State == CiPrState.Merged) return CiMark.Pass;
        var checks = CiSummary.Of(pr.Checks);
        return checks.Any ? checks.Mark : null;
    }

    /// <summary>The keys line of a focused box: s only with an agent to send failures to, x only while following.</summary>
    private static CiLine HintLine(CiTrack t, int tab, string? agentName)
    {
        string open = t.Provider.Host == CiHost.GitHub ? "log in a split" : "open in browser";
        string sendKey = agentName is not null && CiFailures.Rows(t, tab, null).Count > 0 ? "|s|send to " + agentName : "";
        string stop = t.Following ? "|x|stop following" : "";
        string watch = WatchKey(t);
        return new CiLine(CiLineKind.Hint, "←→|tab|Enter|" + open + "|o|browser" + sendKey + watch + stop + "|Esc|collapse");
    }

    /// <summary>w: watch an open PR until it merges, or stop watching it.</summary>
    private static string WatchKey(CiTrack t)
    {
        if (t.Watch is not null) return "|w|stop watching";
        return t.Phase == CiPhase.Open ? "|w|watch until merged" : "";
    }

    /// <summary>
    /// The send question: what goes to whom and how many lines, a note when some logs couldn't be read, the message's
    /// first lines, and Enter / Esc; while the logs are read, just that.
    /// </summary>
    private static List<CiLine> SendLines(CiSend send, string agentName, bool focused)
    {
        string what = CiFailures.What(send.Tab, send.Rows.Count);
        var lines = new List<CiLine>();
        if (send.Stage == CiSendStage.Reading)
        {
            lines.Add(new CiLine(CiLineKind.Title, $"Send {what} to {agentName}"));
            lines.Add(new CiLine(CiLineKind.Sub, "reading the failed logs…"));
            if (focused) lines.Add(new CiLine(CiLineKind.Hint, "Esc|cancel"));
            return lines;
        }
        lines.Add(new CiLine(CiLineKind.Title, $"Send {what} to {agentName}?", Counted.Of(send.Lines, "line")));
        if (send.Note is { } note) lines.Add(new CiLine(CiLineKind.Sub, note));
        lines.Add(new CiLine(CiLineKind.Header, "MESSAGE"));
        var preview = send.Message.Split('\n');
        int shown = preview.Length > PreviewLines ? PreviewLines - 1 : preview.Length;
        for (int i = 0; i < shown; i++) lines.Add(new CiLine(CiLineKind.Sub, preview[i]));
        if (shown < preview.Length) lines.Add(new CiLine(CiLineKind.More, $"… {Counted.Of(preview.Length - shown, "more line")}"));
        if (focused) lines.Add(new CiLine(CiLineKind.Hint, "Enter|send it and press Enter|Esc|cancel"));
        return lines;
    }

    private static List<CiLine> PrLines(CiTrack t, CiPr pr, string number, string host, bool agent, DateTimeOffset now)
    {
        var lines = new List<CiLine>
        {
            new(CiLineKind.Title, number + " " + pr.Title, host),
            new(CiLineKind.Sub, $"{pr.Head} → {pr.Base} · {Updated(t, now)}"),
        };
        if (t.Watch is { } w)
        {
            lines.Add(new CiLine(CiLineKind.Header, "WATCHING UNTIL MERGED"));
            lines.Add(new CiLine(CiLineKind.Sub, w.Status, w.MaxRounds > 0 ? $"{w.Rounds} of {Counted.Of(w.MaxRounds, "fix", "fixes")}" : ""));
        }
        if (agent)
        {
            lines.Add(new CiLine(CiLineKind.Header, "AGENT"));
            lines.Add(new CiLine(CiLineKind.Agent, ""));
            lines.Add(new CiLine(CiLineKind.Doing, ""));
        }
        bool ado = t.Provider.Host == CiHost.AzureDevOps;
        var s = CiSummary.Of(pr.Checks);
        string head = ado ? "PIPELINES" : "CHECKS";
        string header = head;
        if (s.Any) header = $"{head} · {s.Counts(ado ? "succeeded" : "passed").ToUpperInvariant()}";
        lines.Add(new CiLine(CiLineKind.Header, header));
        if (!s.Any) lines.Add(new CiLine(CiLineKind.Sub, ado ? "no pipeline has run on it" : "no checks"));
        AddRows(lines, pr.Checks, now);
        if (pr.Reviews is { } review)
        {
            lines.Add(new CiLine(CiLineKind.Header, "REVIEWS"));
            lines.Add(RowLine(review, now));
        }
        if (pr.Policies.Count > 0)
        {
            lines.Add(new CiLine(CiLineKind.Header, "POLICIES"));
            AddRows(lines, pr.Policies, now, sort: false);
        }
        return lines;
    }

    private static List<CiLine> BaseLines(CiTrack t, CiPr pr, string number, string baseName, string host, DateTimeOffset now)
    {
        var b = t.Base;
        bool following = t.Following;
        var lines = new List<CiLine>
        {
            new(CiLineKind.Title, following ? $"{baseName} · from {number}" : $"{baseName} · latest build", host),
        };
        string commit = b?.Commit is { Length: >= 7 } c ? c[..7] + " " : "";
        string about = (commit + (following ? pr.Title : b?.Title ?? "")).Trim();
        lines.Add(new CiLine(CiLineKind.Sub, about.Length > 0 ? $"{about} · {Updated(t, now)}" : Updated(t, now)));
        if (following)
        {
            lines.Add(new CiLine(CiLineKind.Header, "PULL REQUEST"));
            string verb = t.Provider.Host == CiHost.GitHub ? "merged" : "completed";
            lines.Add(new CiLine(CiLineKind.Row, $"{number} {verb}", pr.MergedAt is { } at ? CiOrder.Ago(now - at) : "", CiMark.Pass,
                new CiRow($"{number} {verb}", CiMark.Pass, Url: pr.Url)));
        }
        if (b is null)
        {
            lines.Add(new CiLine(CiLineKind.Header, $"{baseName.ToUpperInvariant()} BUILD"));
            string what = t.Phase switch
            {
                CiPhase.NoCi => "no build for the merge commit",
                CiPhase.Merged => "looking for the build of the merge…",
                _ => "no build yet",
            };
            lines.Add(new CiLine(CiLineKind.Sub, what));
            return lines;
        }
        var s = CiSummary.Of(b.Rows);
        string header = $"{baseName.ToUpperInvariant()} BUILD · {s.Counts().ToUpperInvariant()}";
        if (b.AlsoCovers.Count > 0) header += " · ALSO COVERS " + string.Join(", ", b.AlsoCovers.Select(n => t.Provider.PrPrefix + n));
        lines.Add(new CiLine(CiLineKind.Header, header));
        AddRows(lines, b.Rows, now, sort: false);
        return lines;
    }

    private static string Updated(CiTrack t, DateTimeOffset now)
    {
        if (t.FetchedAt == default) return "updating…";
        string ago = "updated " + CiOrder.Ago(now - t.FetchedAt);
        return t.Stale ? ago + " · offline" : ago;
    }

    /// <summary>The rows as lines (failing first unless <paramref name="sort"/> is false), at most <see cref="MaxRows"/>, then "+N more".</summary>
    internal static void AddRows(List<CiLine> lines, IReadOnlyList<CiRow> rows, DateTimeOffset now, bool sort = true)
    {
        var list = sort ? CiOrder.Sorted(rows) : [.. rows];
        foreach (var r in list.Take(MaxRows)) lines.Add(RowLine(r, now));
        if (list.Count > MaxRows) lines.Add(new CiLine(CiLineKind.More, $"+{list.Count - MaxRows} more"));
    }

    private static CiLine RowLine(CiRow r, DateTimeOffset now)
    {
        string right = r.Detail ?? (r.Duration(now) is { } d ? CiOrder.Duration(d) : "");
        return new CiLine(CiLineKind.Row, r.Name, right, r.Mark, r);
    }
}

/// <summary>Where the expanded box's tabs and rows were drawn, and the model they were drawn from (main thread).</summary>
internal sealed class CiBoxHits
{
    public const int MaxRows = 32;
    public RectF PrTab, BaseTab;
    public readonly RectF[] RowRects = new RectF[MaxRows];
    public readonly CiRow?[] RowValues = new CiRow?[MaxRows];
    public int Count;

    // The cached model and its measured size: rebuilt when its key changes.
    public CiBoxModel? Model;
    public (int Version, int Tab, long Second, bool Agent, bool Focused, float Px, int AgentTexts) Key;
    public float Width;

    // The collapsed CI part, cached until the track changes (AgentCornerBox.CiPart).
    public (int Version, bool Alone, CiPhase Phase) CollapsedKey = (-1, false, CiPhase.None);
    public CiCollapsed? Collapsed;
    public CiTrack? CollapsedTrack, ModelTrack;

    public void Clear()
    {
        PrTab = BaseTab = default;
        Count = 0;
    }

    /// <summary>The tab at (x, y): 0, 1, or -1.</summary>
    public int TabAt(float x, float y)
    {
        if (PrTab.Contains(x, y)) return 0;
        return BaseTab.Contains(x, y) ? 1 : -1;
    }

    /// <summary>The selectable row at (x, y), or -1.</summary>
    public int RowAt(float x, float y)
    {
        for (int i = 0; i < Count; i++)
            if (RowRects[i].Contains(x, y)) return i;
        return -1;
    }
}

/// <summary>
/// The corner box's CI part. Collapsed: a mark and a number after the agent's amount, with a thin separator ("◐ 3/5",
/// "✓ #44", "✗ 2 failed"), or alone in a box of its own. Expanded: a subtle tab strip ("PR #44" and the base branch,
/// each with its mark), then the selected tab's lines (<see cref="CiBoxModel"/>). Marks are drawn, not typed: a
/// spinner while running, the codicon check and cross, a half disc while waiting, a ring while queued.
/// </summary>
internal static class CiBox
{
    public const int CheckIcon = 0xEAB2; // codicon check
    public const int CrossIcon = 0xEA76; // codicon close

    /// <summary>The CI part's font size: the box's.</summary>
    public static float Px(Theme th) => th.UiPx * 0.8f;

    private static float HeaderPx(Theme th) => th.UiPx * 0.66f;

    /// <summary>The width of a mark and the gap after it.</summary>
    public static float MarkWidth(Theme th) => MathF.Round(th.S(11));

    /// <summary>The separator between the agent's part and the CI part: its width with the gaps on both sides.</summary>
    public static float SeparatorWidth(Theme th) => MathF.Round(th.S(17));

    /// <summary>The collapsed CI part's width: the mark, the text and the dimmer tail.</summary>
    public static float CollapsedWidth(DrawList dl, Theme th, in CiCollapsed c)
    {
        float px = Px(th), w = 0;
        if (c.Mark is not null) w += MarkWidth(th) + th.S(5);
        w += dl.Measure(c.Text, px);
        if (c.Dim.Length > 0) w += th.S(6) + dl.Measure(c.Dim, px);
        return w;
    }

    /// <summary>Draws the collapsed CI part from <paramref name="x"/> on the box's text row (baseline <paramref name="b"/>).</summary>
    public static void DrawCollapsed(DrawList dl, Theme th, in CiCollapsed c, float x, float b, CollapsedInk ink)
    {
        var (text, dim, alpha, spin) = ink;
        float px = Px(th);
        var m = dl.MetricsFor(px);
        if (c.Mark is { } mark)
        {
            Mark(dl, th, mark, x, b - m.Ascender + m.Height / 2, alpha, spin);
            x += MarkWidth(th) + th.S(5);
        }
        x += dl.Text(c.Text, x, b, px, text, alpha);
        if (c.Dim.Length > 0) dl.Text(c.Dim, x + th.S(6), b, px, dim, alpha);
    }

    /// <summary>The collapsed part's colours (its text and dimmer tail), its opacity and the spinner's clock.</summary>
    public readonly record struct CollapsedInk(uint Text, uint Dim, float Alpha, long Spin);

    /// <summary>The thin line between the agent's part and the CI part, centred in <see cref="SeparatorWidth"/>.</summary>
    public static void Separator(DrawList dl, Theme th, float x, float cy, float rowH, uint color, float alpha)
    {
        float w = SeparatorWidth(th), h = MathF.Round(rowH * 0.6f);
        float lx = MathF.Round(x + w / 2);
        dl.Rect(lx, MathF.Round(cy - h / 2), lx + 1, MathF.Round(cy + h / 2), color, alpha * 0.35f);
    }

    /// <summary>A mark centred on (<paramref name="x"/> + its width / 2, <paramref name="cy"/>).</summary>
    public static void Mark(DrawList dl, Theme th, CiMark mark, float x, float cy, float alpha, long spin)
    {
        float size = MarkWidth(th), cx = x + size / 2, r = size / 2 - th.S(0.5f);
        switch (mark)
        {
            case CiMark.Running:
                float stroke = MathF.Max(1, th.S(2));
                Spinner.Draw(dl, cx, cy, size / 2 - stroke / 2, stroke, new SpinnerInk(th.Accent, alpha, spin));
                break;
            case CiMark.Pass or CiMark.Fail:
                float px = size * 1.05f;
                var g = dl.Atlas.Get(mark == CiMark.Pass ? CheckIcon : CrossIcon, FontStyle.Regular, px);
                var gm = dl.MetricsFor(px);
                dl.Glyph(mark == CiMark.Pass ? CheckIcon : CrossIcon, cx - g.Left - g.Width / 2f, MathF.Round(cy - gm.Height / 2 + gm.Ascender),
                    px, mark == CiMark.Pass ? th.Success : th.Danger, alpha);
                break;
            case CiMark.Waiting:
                dl.RoundedOutline(new RectF(cx - r, cy - r, 2 * r, 2 * r), r, MathF.Max(1, th.S(1.2f)), th.Warning, alpha);
                dl.PushClip(new RectF(cx - r, cy - r, r, 2 * r));
                dl.RoundRect(new RectF(cx - r, cy - r, 2 * r, 2 * r), r, th.Warning, alpha);
                dl.PopClip();
                break;
            case CiMark.Queued:
                float q = r * 0.7f;
                dl.RoundedOutline(new RectF(cx - q, cy - q, 2 * q, 2 * q), q, MathF.Max(1, th.S(1)), th.Muted, alpha);
                break;
            default: // skipped
                dl.Rect(MathF.Round(cx - r * 0.6f), MathF.Round(cy), MathF.Round(cx + r * 0.6f), MathF.Round(cy) + MathF.Max(1, MathF.Round(th.S(1.2f))), th.Muted, alpha);
                break;
        }
    }

    // ---- Expanded ---------------------------------------------------------------------------------

    /// <summary>The expanded box's padding (left, top, right, bottom), in pixels.</summary>
    private static (float L, float T, float R, float B) Padding(Theme th) => (th.S(14), th.S(6), th.S(12), th.S(10));

    private static float RowGap(Theme th) => th.S(4);

    /// <summary>The model for the pane's track, rebuilt only when its key changed (the track, the tab, the second, …).</summary>
    public static CiBoxModel ModelFor(DrawList dl, Theme th, AgentPane a, CiTrack t, int tab, bool agent, DateTimeOffset now)
    {
        var hits = a.CiHits;
        string? agentName = a.Definition?.Name;
        var key = (t.Version, tab, now.ToUnixTimeSeconds(), agent, a.BoxFocused, Px(th),
            HashCode.Combine(agent ? HashCode.Combine(a.PillText, a.AmountText, a.DoingText) : 0, agentName, a.CiSendVersion));
        if (hits.Model is not null && hits.Key == key && ReferenceEquals(hits.ModelTrack, t)) return hits.Model;
        hits.ModelTrack = t;
        var model = CiBoxModel.Build(t, tab, agent, a.BoxFocused, now, agentName, a.CiSending);
        hits.Model = model;
        hits.Key = key;
        hits.Width = Measure(dl, th, a, model);
        return model;
    }

    /// <summary>The widest line, plus the padding, within 280 to 460 points.</summary>
    private static float Measure(DrawList dl, Theme th, AgentPane a, CiBoxModel m)
    {
        float px = Px(th), hp = HeaderPx(th), lead = MarkWidth(th) + th.S(8), w = 0;
        foreach (var l in m.Lines)
        {
            float lw = l.Kind switch
            {
                CiLineKind.Header => dl.Measure(l.Text, hp),
                CiLineKind.Row => lead + dl.Measure(l.Text, px) + (l.Right.Length > 0 ? th.S(24) + dl.Measure(l.Right, px) : 0),
                CiLineKind.Agent => lead + dl.Measure(a.PillText, px) + th.S(24) + dl.Measure(a.AmountText, px),
                CiLineKind.Doing => a.DoingText.Length > 0 ? lead + dl.Measure(a.DoingText, px) : 0,
                CiLineKind.Hint => HintWidth(dl, th, l.Text),
                _ => dl.Measure(l.Text, px) + (l.Right.Length > 0 ? th.S(24) + dl.Measure(l.Right, px) : 0),
            };
            w = MathF.Max(w, lw);
        }
        float tabs = TabWidth(dl, th, m.PrTab, m.PrMark) + th.S(16) + TabWidth(dl, th, m.BaseTab, m.BaseMark);
        var p = Padding(th);
        // A little slack: fallback glyphs (→, ·) can draw wider than they measure.
        return MathF.Round(Math.Clamp(MathF.Max(w, tabs) + th.S(12), th.S(280), th.S(460)) + p.L + p.R);
    }

    private static float TabWidth(DrawList dl, Theme th, string label, CiMark? mark) =>
        (mark is null ? 0 : MarkWidth(th) + th.S(5)) + dl.Measure(label, HeaderPx(th) * 1.1f);

    /// <summary>The expanded box's size for <paramref name="m"/>.</summary>
    public static (float W, float H) Size(DrawList dl, Theme th, AgentPane a, CiBoxModel m)
    {
        var p = Padding(th);
        float h = p.T + TabStripHeight(dl, th);
        foreach (var l in m.Lines) h += LineHeight(dl, th, a, l);
        return (a.CiHits.Width, MathF.Round(h + p.B));
    }

    private static float TabStripHeight(DrawList dl, Theme th) => MathF.Round(dl.MetricsFor(HeaderPx(th) * 1.1f).Height + th.S(12));

    private static float LineHeight(DrawList dl, Theme th, AgentPane a, CiLine l)
    {
        float row = dl.MetricsFor(Px(th)).Height + RowGap(th);
        return l.Kind switch
        {
            CiLineKind.Header => th.S(8) + dl.MetricsFor(HeaderPx(th)).Height + th.S(4),
            CiLineKind.Doing => a.DoingText.Length > 0 ? row : 0,
            CiLineKind.Hint => th.S(10) + row,
            _ => row,
        };
    }

    /// <summary>What the expanded box draws with besides the model: the tab shown, the selected row, the colours.</summary>
    public readonly record struct ExpandedInk(int Tab, int Selected, uint Text, uint Dim, uint Fill, float Alpha, long Spin);

    /// <summary>
    /// Draws the expanded CI box's content into <paramref name="box"/> and records where its tabs and rows went
    /// (<see cref="AgentPane.CiHits"/>), for clicks.
    /// </summary>
    public static void DrawExpanded(DrawList dl, Theme th, AgentPane a, CiBoxModel m, RectF box, in ExpandedInk ink, long now)
    {
        var hits = a.CiHits;
        hits.Clear();
        var p = Padding(th);
        float px = Px(th);
        float x = box.X + p.L, right = box.Right - p.R, y = box.Y + p.T;
        y += DrawTabs(dl, th, m, new LineSpot(x, right, y, 0, 0), in ink, hits);

        var rm = dl.MetricsFor(px);
        int rowIndex = 0;
        foreach (var l in m.Lines)
        {
            float lh = LineHeight(dl, th, a, l);
            if (lh <= 0) continue;
            var at = new LineSpot(x, right, y, MathF.Round(y + rm.Ascender), lh);
            if (l.Kind == CiLineKind.Row) rowIndex = DrawRow(dl, th, l, at, in ink, hits, rowIndex);
            else DrawLine(dl, th, a, l, at, in ink, now);
            y += lh;
        }
    }

    /// <summary>One line of the expanded box: its left edge and right end, its top, its baseline and its height.</summary>
    private readonly record struct LineSpot(float X, float Right, float Y, float B, float H);

    /// <summary>
    /// The tab strip at the top of <paramref name="at"/>: dim labels, the shown one brighter with a soft underline, a
    /// faint line under the strip. Returns the strip's height.
    /// </summary>
    private static float DrawTabs(DrawList dl, Theme th, CiBoxModel m, LineSpot at, in ExpandedInk ink, CiBoxHits hits)
    {
        float y = at.Y, stripH = TabStripHeight(dl, th);
        float tx = at.X;
        hits.PrTab = DrawTab(dl, th, new TabSpot(m.PrTab, m.PrMark, ink.Tab == 0, y, stripH), ref tx, ink);
        hits.BaseTab = DrawTab(dl, th, new TabSpot(m.BaseTab, m.BaseMark, ink.Tab == 1, y, stripH), ref tx, ink);
        dl.Rect(at.X, MathF.Round(y + stripH - th.S(3)), at.Right, MathF.Round(y + stripH - th.S(3)) + 1, ink.Text, ink.Alpha * 0.08f);
        return stripH;
    }

    /// <summary>One tab of the strip: its label and mark, whether it is the one shown, the strip's top and height.</summary>
    private readonly record struct TabSpot(string Label, CiMark? Badge, bool On, float Y, float StripH);

    /// <summary>Draws one tab at <paramref name="tx"/> and moves it past the tab; returns where a click picks it.</summary>
    private static RectF DrawTab(DrawList dl, Theme th, in TabSpot tab, ref float tx, in ExpandedInk ink)
    {
        var (label, badge, on, y, stripH) = tab;
        float alpha = ink.Alpha, tabPx = HeaderPx(th) * 1.1f;
        var tm = dl.MetricsFor(tabPx);
        float w = TabWidth(dl, th, label, badge);
        float cy = y + (stripH - th.S(4)) / 2;
        float lx = tx;
        if (badge is { } mk) { Mark(dl, th, mk, lx, cy, alpha * (on ? 1 : 0.7f), ink.Spin); lx += MarkWidth(th) + th.S(5); }
        dl.Text(label, lx, MathF.Round(cy - tm.Height / 2 + tm.Ascender), tabPx, on ? ink.Text : ink.Dim, alpha);
        if (on) dl.RoundRect(new RectF(tx, y + stripH - th.S(4) - 1, w, MathF.Max(2, MathF.Round(th.S(2)))), th.S(1), ink.Text, alpha * 0.45f);
        var hit = new RectF(tx - th.S(4), y, w + th.S(8), stripH);
        tx += w + th.S(16);
        return hit;
    }

    /// <summary>A selectable row: its highlight when selected, its place for clicks, its mark and texts. Returns the next row's index.</summary>
    private static int DrawRow(DrawList dl, Theme th, CiLine l, LineSpot at, in ExpandedInk ink, CiBoxHits hits, int rowIndex)
    {
        float px = Px(th), alpha = ink.Alpha, x = at.X, y = at.Y;
        var rect = new RectF(x - th.S(5), y - th.S(1), at.Right - x + th.S(10), at.H);
        if (rowIndex == ink.Selected) dl.RoundRect(rect, th.S(3), ink.Text, alpha * 0.08f);
        if (rowIndex < CiBoxHits.MaxRows) { hits.RowRects[rowIndex] = rect; hits.RowValues[rowIndex] = l.Row; hits.Count = rowIndex + 1; }
        if (l.Mark is { } mark) Mark(dl, th, mark, x, y + dl.MetricsFor(px).Height / 2, alpha, ink.Spin);
        TextWithRight(dl, l.Text, l.Right, new TextRow(x + MarkWidth(th) + th.S(8), at.Right, at.B, px), (ink.Text, ink.Dim), alpha);
        return rowIndex + 1;
    }

    /// <summary>Any line but a row.</summary>
    private static void DrawLine(DrawList dl, Theme th, AgentPane a, CiLine l, LineSpot at, in ExpandedInk ink, long now)
    {
        float px = Px(th), alpha = ink.Alpha;
        float x = at.X, right = at.Right, y = at.Y, b = at.B;
        switch (l.Kind)
        {
            case CiLineKind.Title:
                TextWithRight(dl, l.Text, l.Right, new TextRow(x, right, b, px), (ink.Text, ink.Dim), alpha, FontStyle.Bold);
                break;
            case CiLineKind.Sub or CiLineKind.More:
                dl.Text(dl.Ellipsize(l.Text, px, right - x), x, b, px, ink.Dim, alpha);
                break;
            case CiLineKind.Header:
                float hb = MathF.Round(y + th.S(8) + dl.MetricsFor(HeaderPx(th)).Ascender);
                dl.Text(dl.Ellipsize(l.Text, HeaderPx(th), right - x), x, hb, HeaderPx(th), ink.Dim, alpha * 0.85f);
                break;
            case CiLineKind.Agent:
                AgentLine(dl, th, a, at, ink, now);
                break;
            case CiLineKind.Doing:
                dl.Text(dl.Ellipsize(a.DoingText, px, right - x - MarkWidth(th) - th.S(8)), x + MarkWidth(th) + th.S(8), b, px, ink.Dim, alpha);
                break;
            case CiLineKind.Hint:
                float hy = y + th.S(5);
                dl.Rect(x, MathF.Round(hy), right, MathF.Round(hy) + 1, ink.Text, alpha * 0.08f);
                Hint(dl, th, l.Text, x, MathF.Round(hy + th.S(5) + dl.MetricsFor(px).Ascender), (ink.Text, ink.Dim), alpha);
                break;
        }
    }

    private static void AgentLine(DrawList dl, Theme th, AgentPane a, LineSpot at, in ExpandedInk ink, long now)
    {
        var (x, right, y, b, _) = at;
        float px = Px(th);
        var s = a.State == AgentState.None ? a.PillState : a.State;
        float dot = AgentCornerBox.DotSize(th);
        AgentBadge.Dot(dl, th, s, new AgentBadge.DotSpot(x + MarkWidth(th) / 2, y + dl.MetricsFor(px).Height / 2, dot), ink.Alpha, now);
        float tx = x + MarkWidth(th) + th.S(8);
        float amount = a.AmountText.Length > 0 ? dl.Measure(a.AmountText, px) : 0;
        tx += dl.Text(a.PillLead, tx, b, px, ink.Text, ink.Alpha);
        dl.Text(a.PillStateText, tx, b, px, s == AgentState.Waiting ? th.Danger : ink.Text, ink.Alpha);
        if (amount > 0) dl.Text(a.AmountText, right - amount, b, px, ink.Dim, ink.Alpha);
    }

    /// <summary>Where a text line goes: its left edge, its right end, its baseline and its size.</summary>
    private readonly record struct TextRow(float X, float Right, float B, float FontPx);

    /// <summary>A text on the left, ellipsized to leave room for the one on the right.</summary>
    private static void TextWithRight(DrawList dl, string left, string rightText, TextRow row, (uint Text, uint Dim) c, float alpha,
        FontStyle style = FontStyle.Regular)
    {
        var (x, right, b, px) = row;
        float rw = rightText.Length > 0 ? dl.Measure(rightText, px) : 0;
        if (rw > 0) dl.Text(rightText, right - rw, b, px, c.Dim, alpha);
        float room = right - x - (rw > 0 ? rw + dl.Measure("  ", px) : 0);
        dl.Text(dl.Ellipsize(left, px, room, style), x, b, px, c.Text, alpha, style);
    }

    /// <summary>"key|words|key|words…": the keys bright, their words dim.</summary>
    private static float HintWidth(DrawList dl, Theme th, string hint)
    {
        float px = HeaderPx(th) * 1.1f, w = 0;
        var parts = hint.Split('|');
        for (int i = 0; i < parts.Length; i++) w += dl.Measure(parts[i], px) + th.S(i % 2 == 0 ? 4 : 10);
        return w;
    }

    private static void Hint(DrawList dl, Theme th, string hint, float x, float b, (uint Text, uint Dim) c, float alpha)
    {
        float px = HeaderPx(th) * 1.1f;
        var parts = hint.Split('|');
        for (int i = 0; i < parts.Length; i++)
            x += dl.Text(parts[i], x, b, px, i % 2 == 0 ? c.Text : c.Dim, alpha, i % 2 == 0 ? FontStyle.Bold : FontStyle.Regular) + th.S(i % 2 == 0 ? 4 : 10);
    }
}
