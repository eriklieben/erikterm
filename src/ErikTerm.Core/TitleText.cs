using System.Globalization;
using System.Text;

namespace ErikTerm.Core;

/// <summary>
/// How long a title may be. A program names its pane with OSC 0 / 2 and may send up to the 64 KiB an OSC holds, and
/// the title of the focused pane becomes the window's. A Wayland compositor takes no message over 4096 bytes and ends
/// the connection of a client that sends one, which would end every window; nothing shows more than a few hundred
/// characters of a title anyway. So a title is cut where it is kept (<see cref="Terminal.Title"/>: the tab, the
/// control socket's answers and the tmux formats read that) and again where one is handed to the window, whoever it
/// came from.
/// </summary>
public static class TitleText
{
    /// <summary>
    /// The most bytes a title has as UTF-8, which is how the compositor gets it. Half of Wayland's 4096, the limit
    /// kitty and foot use: the message has a header and padding of its own, and a compositor passes the title on to
    /// task bars and window lists in messages that add theirs.
    /// </summary>
    public const int MaxUtf8Bytes = 2048;

    /// <summary>
    /// <paramref name="title"/> itself when it fits in <paramref name="maxBytes"/> of UTF-8, else its start up to the
    /// last whole character that does: a base character goes together with its combining marks, an emoji with its
    /// joiners, and a surrogate pair is never split.
    /// </summary>
    public static string Fit(string title, int maxBytes = MaxUtf8Bytes)
    {
        // A UTF-16 unit is at most three bytes of UTF-8 (a surrogate pair is four for two): most titles end here.
        if (title.Length <= maxBytes / 3 || Encoding.UTF8.GetByteCount(title) <= maxBytes) return title;

        var text = title.AsSpan();
        int kept = 0, bytes = 0;
        while (kept < text.Length)
        {
            int next = StringInfo.GetNextTextElementLength(text[kept..]);
            int size = Utf8Size(text.Slice(kept, next));
            if (bytes + size > maxBytes) break;
            kept += next;
            bytes += size;
        }

        // One character with more marks than fit: better a part of it than no title at all.
        if (kept == 0) kept = WholeCodePoints(text, maxBytes);
        return title[..kept];
    }

    /// <summary>The length of the longest start of <paramref name="text"/> that fits and ends between two code points.</summary>
    private static int WholeCodePoints(ReadOnlySpan<char> text, int maxBytes)
    {
        int kept = 0, bytes = 0;
        while (kept < text.Length)
        {
            int next = char.IsHighSurrogate(text[kept]) && kept + 1 < text.Length && char.IsLowSurrogate(text[kept + 1]) ? 2 : 1;
            int size = Utf8Size(text.Slice(kept, next));
            if (bytes + size > maxBytes) break;
            kept += next;
            bytes += size;
        }
        return kept;
    }

    private static int Utf8Size(ReadOnlySpan<char> text) => Encoding.UTF8.GetByteCount(text);
}
