using ErikTerm.App.Integrations;
using ErikTerm.App.Integrations.Ci;
using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Issues &amp; PRs' details pane: on a pull request's row, → or Space opens its details (fetched then, never while moving
/// through the list; <see cref="OpenDetails"/>), ← or Esc goes back to the list with the same row selected. When the
/// window is wide enough (<see cref="IsWide"/>) the pane sits to the right of the list and the overlay grows; else it
/// takes the list's place. In the pane ↑/↓ and PgUp/PgDn scroll, Enter reviews (as in the list), <c>o</c> opens the
/// browser and <c>r</c> fetches it again.
/// </summary>
internal sealed partial class InboxOverlay
{
    /// <summary>The list's width, in UI font sizes; the details pane's beside it.</summary>
    internal const float ListEms = 56, DetailsEms = 44;

    private InboxItem? _detailsItem;
    private PullRequestDetails? _details;
    private bool _detailsLoading;
    private int _detailsScroll, _detailsPage = 1, _detailsMaxScroll;
    private RectF _detailsArea;
    private List<CiLine>? _wrapped;
    private (PullRequestDetails? Details, string? Key, float Width, float Px, long Minute) _wrapKey;

    /// <summary>→ or Space on a pull request: the window shows its cached details or fetches them (<see cref="ShowDetails"/>).</summary>
    public Action<InboxItem>? OpenDetails;
    /// <summary><c>r</c> in the details: fetch them again, past the cache.</summary>
    public Action<InboxItem>? RefreshDetails;

    public bool DetailsOpen => _detailsItem is not null;
    /// <summary>The pull request whose details are open; null in the list.</summary>
    public InboxItem? DetailsItem => _detailsItem;
    public bool DetailsLoading => _detailsLoading;
    /// <summary>The details shown; null while the first fetch runs.</summary>
    public PullRequestDetails? Details => _details;
    internal int DetailsScroll => _detailsScroll;

    /// <summary>The pane's lines as they are now, before wrapping (for tests).</summary>
    internal List<CiLine> DetailLines => _detailsItem is { } item ? PullRequestDetailsView.Lines(item, _details, Clock()) : [];

    /// <summary>
    /// Whether the details sit beside the list: the window has room for the list and the pane, <see cref="ListEms"/> +
    /// <see cref="DetailsEms"/> UI font sizes, plus the margins: about 1,660 pixels at the default
    /// command_palette_font_size (12 pt) and scale 1.
    /// </summary>
    internal static bool IsWide(float windowWidth, Theme th) => windowWidth - th.S(48) >= th.UiPx * (ListEms + DetailsEms) + th.S(16);

    /// <summary>The pane is opened on <paramref name="item"/> and the window asked for its details.</summary>
    private void OpenDetailsOf(InboxItem item)
    {
        _detailsItem = item;
        _details = null;
        _detailsLoading = false;
        _detailsScroll = 0;
        _detailsMaxScroll = int.MaxValue; // until the pane is drawn, which knows how far it can go
        _wrapped = null;
        OpenDetails?.Invoke(item);
    }

    /// <summary>
    /// The window's answer for <paramref name="item"/>: its details (null: none yet) and whether a fetch runs. Ignored
    /// when the pane has gone back to the list or to another pull request meanwhile.
    /// </summary>
    public void ShowDetails(InboxItem item, PullRequestDetails? details, bool loading)
    {
        if (_detailsItem is not { } open || PullRequestDetailsLoader.KeyOf(open) != PullRequestDetailsLoader.KeyOf(item)) return;
        if (details is not null) _details = details; // while it fetches again (r), the details shown stay
        _detailsLoading = loading;
        _wrapped = null;
    }

    /// <summary>← / Esc: back to the list, the same row selected.</summary>
    private void CloseDetails()
    {
        _detailsItem = null;
        _details = null;
        _detailsLoading = false;
        _wrapped = null;
        _detailsArea = default;
    }

    /// <summary>A key while the details are open: every key is taken (no text reaches the filter).</summary>
    private bool DetailsKey(uint key, ushort mod)
    {
        bool plain = (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_LALT | Sdl.KMOD_GUI)) == 0;
        switch (key)
        {
            case Sdl.K_ESCAPE or Sdl.K_LEFT: CloseDetails(); break;
            case Sdl.K_UP: ScrollDetails(-1); break;
            case Sdl.K_DOWN: ScrollDetails(1); break;
            case Sdl.K_PAGEUP: ScrollDetails(-_detailsPage); break;
            case Sdl.K_PAGEDOWN or Sdl.K_SPACE: ScrollDetails(_detailsPage); break;
            case Sdl.K_HOME: _detailsScroll = 0; break;
            case Sdl.K_END: _detailsScroll = _detailsMaxScroll; break;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Activate?.Invoke(_detailsItem!); break;
            default:
                if (plain) DetailsLetter(key);
                break;
        }
        return true;
    }

    private void DetailsLetter(uint key)
    {
        switch (key)
        {
            case 'k': ScrollDetails(-1); break;
            case 'j': ScrollDetails(1); break;
            case 'o': Browse?.Invoke(_detailsItem!); break;
            case 'r': RefreshDetails?.Invoke(_detailsItem!); break;
        }
    }

    /// <summary>Scrolls by <paramref name="lines"/> (wrapped lines), within what there is (as far as the last drawing knows).</summary>
    private void ScrollDetails(int lines) => _detailsScroll = Math.Clamp(_detailsScroll + lines, 0, Math.Max(0, _detailsMaxScroll));

    // ---- Drawing ----------------------------------------------------------------------------------------------

    private static float DetailsPx(Theme th) => th.UiPx * 0.85f;

    private static float HeadingPx(Theme th) => th.UiPx * 0.72f;

    /// <summary>A line's height in the pane.</summary>
    private static float DetailsLineHeight(Theme th, CiLineKind kind) => kind switch
    {
        CiLineKind.Title => MathF.Round(th.UiPx * 1.4f),
        CiLineKind.Header => MathF.Round(HeadingPx(th) * 1.4f + th.S(12)),
        _ => MathF.Round(DetailsPx(th) * 1.55f),
    };

    /// <summary>The pane's lines wrapped to <paramref name="width"/>; rebuilt when the details, the width or the minute (the ages) change.</summary>
    private List<CiLine> Wrapped(DrawList dl, Theme th, float width)
    {
        var item = _detailsItem!;
        var now = Clock();
        var key = (_details, (string?)PullRequestDetailsLoader.KeyOf(item), width, th.UiPx, now.ToUnixTimeSeconds() / 60);
        if (_wrapped is not null && _wrapKey == key) return _wrapped;
        float titlePx = th.UiPx, px = DetailsPx(th);
        _wrapped = PullRequestDetailsView.Wrap(PullRequestDetailsView.Lines(item, _details, now),
            (text, bold) => bold ? dl.Measure(text, titlePx, FontStyle.Bold) : dl.Measure(text, px), width);
        _wrapKey = key;
        return _wrapped;
    }

    /// <summary>The height the pane wants for its lines, at most <paramref name="max"/>.</summary>
    private float DetailsHeight(DrawList dl, Theme th, float width, float max)
    {
        float h = th.S(8);
        foreach (var line in Wrapped(dl, th, width - 2 * th.S(18)))
        {
            h += DetailsLineHeight(th, line.Kind);
            if (h >= max) return max;
        }
        return h;
    }

    private void DrawDetails(DrawList dl, Theme th, RectF area, float v, long now)
    {
        _detailsArea = area;
        float pad = th.S(18);
        var lines = Wrapped(dl, th, area.W - 2 * pad);
        UpdateScroll(th, lines, area.H - th.S(8));
        dl.PushClip(area);
        float y = area.Y + th.S(4);
        for (int i = _detailsScroll; i < lines.Count && y < area.Bottom; i++)
        {
            float h = DetailsLineHeight(th, lines[i].Kind);
            DrawDetailLine(dl, th, lines[i], new RectF(area.X + pad, y, area.W - 2 * pad, h), v, now);
            y += h;
        }
        dl.PopClip();
        if (_detailsMaxScroll > 0) DrawScrollbar(dl, th, area, lines.Count, v);
    }

    /// <summary>How far the pane can scroll (the last line at the bottom) and a page's worth of lines, for the keys.</summary>
    private void UpdateScroll(Theme th, List<CiLine> lines, float height)
    {
        float h = 0;
        int first = lines.Count;
        while (first > 0 && h + DetailsLineHeight(th, lines[first - 1].Kind) <= height) h += DetailsLineHeight(th, lines[--first].Kind);
        _detailsMaxScroll = first;
        _detailsScroll = Math.Clamp(_detailsScroll, 0, _detailsMaxScroll);
        _detailsPage = Math.Max(1, (int)(height / DetailsLineHeight(th, CiLineKind.Body)) - 1);
    }

    private void DrawScrollbar(DrawList dl, Theme th, RectF area, int count, float v)
    {
        float track = area.H - th.S(12);
        float shown = MathF.Max(0.08f, 1f - (float)_detailsMaxScroll / Math.Max(1, count));
        float top = area.Y + th.S(6) + track * (1 - shown) * _detailsScroll / Math.Max(1, _detailsMaxScroll);
        dl.RoundRect(new RectF(area.Right - th.S(6), top, th.S(3), track * shown), th.S(1.5f), th.Muted, 0.35f * v);
    }

    private static void DrawDetailLine(DrawList dl, Theme th, CiLine line, RectF at, float v, long now)
    {
        float px = DetailsPx(th);
        switch (line.Kind)
        {
            case CiLineKind.Title:
                dl.Text(line.Text, at.X, Widgets.Baseline(dl, th.UiPx, at.Y, at.H), th.UiPx, th.PanelFg, v, FontStyle.Bold);
                break;
            case CiLineKind.Header:
                float hp = HeadingPx(th);
                dl.Text(dl.Ellipsize(line.Text, hp, at.W), at.X, Widgets.Baseline(dl, hp, at.Y + th.S(10), at.H - th.S(10)), hp, th.Muted, v, FontStyle.Bold);
                break;
            case CiLineKind.Row:
                float lead = CiBox.MarkWidth(th) + th.S(8);
                if (line.Mark is { } mark) CiBox.Mark(dl, th, mark, at.X, at.Y + at.H / 2, v, now);
                TextAndRight(dl, th, line, new RectF(at.X + lead, at.Y, at.W - lead, at.H), th.PanelFg, v);
                break;
            case CiLineKind.Body:
                dl.Text(line.Text, at.X, Widgets.Baseline(dl, px, at.Y, at.H), px, Colors.Mix(th.PanelFg, th.Muted, 0.15f), v);
                break;
            default:
                TextAndRight(dl, th, line, at, th.Muted, v);
                break;
        }
    }

    /// <summary>A line's text, shortened to leave room for its right-hand text (a duration, a vote, a state).</summary>
    private static void TextAndRight(DrawList dl, Theme th, CiLine line, RectF at, uint color, float v)
    {
        float px = DetailsPx(th), b = Widgets.Baseline(dl, px, at.Y, at.H);
        float rw = line.Right.Length > 0 ? dl.Measure(line.Right, px) : 0;
        if (rw > 0) dl.Text(line.Right, at.Right - rw, b, px, th.Muted, v);
        float room = at.W - (rw > 0 ? rw + th.S(14) : 0);
        dl.Text(dl.Ellipsize(line.Text, px, room), at.X, b, px, color, v);
    }

    /// <summary>The footer's hints while the details are open.</summary>
    private static void DetailsHints(ref FooterHints hints)
    {
        hints.Add(InboxOverlayKeys.Arrows, "scroll");
        hints.Add(InboxOverlayKeys.Enter, "review");
        hints.Add(InboxOverlayKeys.Browser, "browser");
        hints.Add(InboxOverlayKeys.Refresh, "refresh");
        hints.Add(InboxOverlayKeys.Back, "back");
    }
}
