using ErikTerm.App.Windowing;

namespace ErikTerm.App.Panes;

/// <summary>
/// The mouse on a pane's sticky command header (StickyHeaderRenderer.cs): the pointer turns into a hand over it, and a
/// click scrolls the pane to that command's prompt, which flashes like after ScrollToPrompt.
/// </summary>
internal sealed class WindowStickyHeaders(IWindowHost window, Lock gate)
{
    private Pane? _hovered;

    /// <summary>The pane whose header is under the pointer, or null.</summary>
    private Pane? HeaderAt(float x, float y) =>
        window.PaneAt(x, y) is { StickyHeader: { Prompt: >= 0 } h } pane && h.Bounds.Contains(x, y) ? pane : null;

    /// <summary>Hook from OnMouseMove. True when the pointer is over a header (the cursor is set).</summary>
    public bool Hover(float x, float y)
    {
        var pane = HeaderAt(x, y);
        if (!ReferenceEquals(pane, _hovered))
        {
            if (_hovered is not null) _hovered.StickyHeader.Hovered = false;
            if (pane is not null) pane.StickyHeader.Hovered = true;
            _hovered = pane;
            window.Redraw();
        }
        if (pane is null) return false;
        if (!pane.StickyHeader.Hovered) { pane.StickyHeader.Hovered = true; window.Redraw(); } // shown again under a resting pointer
        window.SetCursor(window.CursorPointer);
        return true;
    }

    /// <summary>Hook from OnMouseDown (left button). True when the press was on a header: the view goes to its prompt.</summary>
    public bool MouseDown(float x, float y, long now)
    {
        if (HeaderAt(x, y) is not { } pane) return false;
        long prompt = pane.StickyHeader.Prompt;
        lock (gate) pane.Term.ScrollViewToLine(prompt);
        pane.StickyHeader.Hide();
        _hovered = null;
        pane.Scroll.Snap();
        pane.ScrollActivityAt = now;
        pane.Links.FlashLine = prompt;
        pane.Links.Flash.Snap(1);
        pane.Links.Flash.Set(0, now, 700);
        window.Focus(pane);
        window.Redraw();
        return true;
    }

    /// <summary>The pane closed or left the window.</summary>
    public void Forget(Pane? pane)
    {
        if (pane is null || ReferenceEquals(_hovered, pane)) _hovered = null;
    }
}
