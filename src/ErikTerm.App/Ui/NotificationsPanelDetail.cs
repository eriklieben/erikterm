using ErikTerm.App.Notifications;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The right side of the Notifications panel's detail view: the selected notification's title and tags, its body, a
/// map of its window (the tab strip with its tab marked, and the tab's panes showing what is on their screens, its pane
/// marked: Ui/NotificationsPanelMap.cs), and Jump / Dismiss. The map is asked for (<see cref="INotificationPlaces"/>)
/// when the selection changes and once a second while shown, not every frame. A closed pane says so instead.
/// </summary>
internal sealed class NotificationsPanelDetail
{
    private const long RefreshMs = 1000;

    private NotificationItem? _item;
    private PaneMap? _map;
    private long _refreshAt;
    private RectF _jump, _dismiss;
    private int _hover; // 1 Jump, 2 Dismiss

    /// <summary>Jump was clicked.</summary>
    public bool OverJump(float x, float y) => _item is not null && _map is not null && _jump.Contains(x, y);
    public bool OverDismiss(float x, float y) => _item is not null && _dismiss.Contains(x, y);

    public void Hover(float x, float y)
    {
        if (OverJump(x, y)) _hover = 1;
        else if (OverDismiss(x, y)) _hover = 2;
        else _hover = 0;
    }

    /// <summary>Asks again where <paramref name="item"/>'s pane is and what it shows (selection changed, or a second passed).</summary>
    public bool Sync(INotificationPlaces? places, NotificationItem? item, long now)
    {
        if (ReferenceEquals(item, _item) && now < _refreshAt) return false;
        _item = item;
        _refreshAt = now + RefreshMs;
        _map = item is null ? null : places?.MapOf(item.PaneId);
        return true;
    }

    /// <summary>When the pane's screens are read again (for the event loop's sleep).</summary>
    public long RefreshAt => _item is null ? long.MaxValue : _refreshAt;

    public void Draw(DrawList dl, Theme th, RectF r, NotificationLine? line, uint viewer, float v)
    {
        _jump = _dismiss = default;
        if (line?.Item is not { } it)
        {
            string msg = "Nothing selected";
            dl.Text(msg, r.X + (r.W - dl.Measure(msg, th.UiPx)) / 2, Widgets.Baseline(dl, th.UiPx, r.Y, r.H), th.UiPx, th.Muted, v);
            return;
        }
        float px = th.UiPx, gap = th.S(14);
        float y = Title(dl, th, line, it, r, v);
        y = Body(dl, th, it, r, y, v) + gap;
        y = Label(dl, th, WhereLabel(viewer), r, y, v);
        float bottomH = MathF.Round(px * 2.4f);
        Map(dl, th, new RectF(r.X, y, r.W, MathF.Max(px * 4, r.Bottom - bottomH - gap - y)), it, v);
        Buttons(dl, th, new RectF(r.X, r.Bottom - bottomH, r.W, bottomH), v);
    }

    private string WhereLabel(uint viewer)
    {
        if (_map is null) return "WHERE · CLOSED";
        return _map.WindowId == viewer ? $"WHERE · THIS WINDOW (WINDOW {_map.WindowId})" : $"WHERE · WINDOW {_map.WindowId}";
    }

    /// <summary>"Claude finished" with its tags; returns the y below it.</summary>
    private static float Title(DrawList dl, Theme th, NotificationLine line, NotificationItem it, RectF r, float v)
    {
        float px = th.UiPx * 1.15f, b = MathF.Round(r.Y + px * 1.2f);
        string title = dl.Ellipsize($"{it.Sender} {it.What}", px, r.W * 0.6f, FontStyle.Bold);
        float x = r.X + dl.Text(title, r.X, b, px, th.PanelFg, v, FontStyle.Bold) + th.S(12);
        string tag = NotificationGroups.Tag(it);
        if (line.Attention)
            x += NotificationsPanelLines.Chip(dl, th, "waiting", x, b, new ChipInk(NotificationsPanelLines.Attention(th),
                Colors.Mix(th.PanelBg, NotificationsPanelLines.Attention(th), 0.22f)), v) + th.S(8);
        if (tag.Length > 0) x += NotificationsPanelLines.Tag(dl, th, tag, x, b, v) + th.S(8);
        if (line.Teammates > 0)
            NotificationsPanelLines.Chip(dl, th, line.Teammates == 1 ? "1 subagent below" : $"{line.Teammates} subagents below", x, b,
                new ChipInk(Colors.Mix(th.Success, th.PanelFg, 0.3f), Colors.Mix(th.PanelBg, th.Success, 0.2f)), v);
        return b + px * 0.5f;
    }

    private static float Body(DrawList dl, Theme th, NotificationItem it, RectF r, float y, float v)
    {
        if (it.Body.Length == 0) return y;
        float px = th.UiPx * 0.9f, lh = MathF.Round(px * 1.45f);
        foreach (string row in Wrap(it.Body, s => dl.Measure(s, px), r.W, 3))
        {
            y += lh;
            dl.Text(row, r.X, y, px, Colors.Mix(th.PanelFg, th.Muted, 0.25f), v);
        }
        return y + lh * 0.3f;
    }

    private static float Label(DrawList dl, Theme th, string text, RectF r, float y, float v)
    {
        float px = th.UiPx * 0.74f;
        y += MathF.Round(px * 1.4f);
        dl.Text(dl.Ellipsize(text, px, r.W, FontStyle.Bold), r.X, y, px, th.Muted, v, FontStyle.Bold);
        return y + MathF.Round(px * 0.8f);
    }

    /// <summary>The tab strip and the panes as they look now; a closed pane's place in words.</summary>
    private void Map(DrawList dl, Theme th, RectF box, NotificationItem it, float v)
    {
        if (_map is null) box = box with { H = MathF.Min(box.H, MathF.Round(th.UiPx * 5.5f)) };
        dl.Panel(box, th.S(8), Colors.Mix(th.PanelBg, th.Background, 0.5f), v, th.Border, v);
        var inner = box.Inset(th.S(10));
        if (_map is not { } map)
        {
            float px = th.UiPx * 0.9f, b = Widgets.Baseline(dl, px, inner.Y, MathF.Min(inner.H, px * 3));
            string was = NotificationText.Join(it.TabNumber > 0 ? $"Tab {it.TabNumber}" : "", it.PaneNumber > 0 ? $"pane {it.PaneNumber}" : "");
            string text = was.Length > 0 ? $"The pane has closed (it was {was} of Window {it.WindowId})" : "The pane has closed";
            dl.Text(dl.Ellipsize(text, px, inner.W), inner.X, b, px, th.Muted, v);
            dl.Text("There is nothing left to show of it.", inner.X, b + px * 1.6f, px, th.Muted, v * 0.8f);
            return;
        }
        float stripH = TabStrip(dl, th, map, inner, v);
        NotificationsPanelMap.Draw(dl, th, map, it, new RectF(inner.X, inner.Y + stripH, inner.W, MathF.Max(0, inner.H - stripH)), v);
    }

    private static float TabStrip(DrawList dl, Theme th, PaneMap map, RectF inner, float v)
    {
        float sp = th.UiPx * 0.78f, h = MathF.Round(sp * 1.9f), x = inner.X;
        for (int i = 0; i < map.Tabs.Count && x < inner.Right - th.S(30); i++)
        {
            bool here = i == map.Tab;
            string label = dl.Ellipsize(map.Tabs[i], sp, MathF.Min(th.S(180), inner.Right - x - th.S(16)), here ? FontStyle.Bold : FontStyle.Regular);
            float w = MathF.Round(dl.Measure(label, sp, here ? FontStyle.Bold : FontStyle.Regular) + th.S(16));
            var chip = new RectF(x, inner.Y, w, h);
            dl.RoundRect(chip, th.S(5), here ? th.Accent : Colors.Mix(th.PanelBg, th.PanelFg, 0.08f), v);
            dl.Text(label, x + th.S(8), Widgets.Baseline(dl, sp, chip.Y, h), sp, here ? th.PanelBg : th.Muted, v, here ? FontStyle.Bold : FontStyle.Regular);
            x += w + th.S(6);
        }
        return h + th.S(8);
    }

    private void Buttons(DrawList dl, Theme th, RectF row, float v)
    {
        float sp = th.UiPx * 0.85f, h = MathF.Round(sp * 2.1f), y = MathF.Round(row.Bottom - h);
        const string Jump = "↵  Jump to pane", Dismiss = "Dismiss";
        float jw = MathF.Round(dl.Measure(Jump, sp, FontStyle.Bold) + th.S(24)), dw = MathF.Round(dl.Measure(Dismiss, sp) + th.S(24));
        _jump = new RectF(row.X, y, jw, h);
        _dismiss = new RectF(_jump.Right + th.S(10), y, dw, h);
        bool can = _map is not null;
        uint fill = Colors.Mix(th.PanelBg, th.PanelFg, 0.1f);
        if (can) fill = Colors.Mix(th.Accent, th.PanelFg, _hover == 1 ? 0.15f : 0);
        dl.RoundRect(_jump, th.S(6), fill, v);
        dl.Text(Jump, _jump.X + th.S(12), Widgets.Baseline(dl, sp, y, h), sp, can ? th.PanelBg : th.Muted, v, FontStyle.Bold);
        dl.Panel(_dismiss, th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, _hover == 2 ? 0.15f : 0.05f), v, th.Border, v);
        dl.Text(Dismiss, _dismiss.X + th.S(12), Widgets.Baseline(dl, sp, y, h), sp, th.PanelFg, v);
    }

    /// <summary>Word-wraps <paramref name="text"/> to <paramref name="width"/> in at most <paramref name="max"/> rows; the last one ends in … when cut.</summary>
    public static List<string> Wrap(string text, Func<string, float> measure, float width, int max)
    {
        var rows = new List<string>();
        string row = "";
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string next = row.Length == 0 ? words[i] : row + " " + words[i];
            if (row.Length == 0 || measure(next) <= width) { row = next; continue; }
            rows.Add(row);
            row = words[i];
            if (rows.Count != max) continue;
            rows[^1] = Cut(rows[^1] + " " + string.Join(' ', words[i..]), measure, width);
            return rows;
        }
        if (row.Length > 0) rows.Add(measure(row) <= width ? row : Cut(row, measure, width));
        return rows;
    }

    /// <summary>The longest start of <paramref name="text"/> that fits <paramref name="width"/> with "…" after it.</summary>
    private static string Cut(string text, Func<string, float> measure, float width)
    {
        if (measure(text) <= width) return text;
        int n = text.Length;
        while (n > 0 && measure(text[..n].TrimEnd() + "…") > width) n--;
        return text[..n].TrimEnd() + "…";
    }
}
