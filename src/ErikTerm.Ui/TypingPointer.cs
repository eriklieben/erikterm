namespace ErikTerm.Ui;

/// <summary>What the mouse pointer hears about: text typed into a window, or the mouse itself.</summary>
public enum PointerInput
{
    /// <summary>Nothing that concerns the pointer.</summary>
    Other,
    /// <summary>Text was typed.</summary>
    Typed,
    /// <summary>The mouse moved, a button or the wheel was used, or the window lost the pointer or the focus.</summary>
    Mouse,
}

/// <summary>
/// mouse_hide_while_typing: the pointer goes away when you type, so it doesn't sit on the text you are reading, and
/// comes back as soon as the mouse is used. This only decides; SystemCursors hides and shows the pointer.
/// </summary>
public sealed class TypingPointer
{
    /// <summary>The pointer is hidden because of typing.</summary>
    public bool Hidden { get; private set; }

    /// <summary>
    /// Takes one input with the setting as it is now. Returns true to hide the pointer, false to show it again, and
    /// null when nothing changes. Turning the setting off shows a hidden pointer at the next input.
    /// </summary>
    public bool? Next(PointerInput input, bool enabled)
    {
        bool hide = enabled && input switch
        {
            PointerInput.Typed => true,
            PointerInput.Mouse => false,
            _ => Hidden,
        };
        if (hide == Hidden) return null;
        Hidden = hide;
        return hide;
    }
}
