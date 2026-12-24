using System.Text;

namespace ErikTerm.Ui;

/// <summary>Shortening text that doesn't fit where it is shown.</summary>
public static class TextCut
{
    /// <summary>
    /// <paramref name="text"/> with its middle replaced by an ellipsis so that it fits in <paramref name="maxWidth"/>:
    /// its start and its end both stay. For text whose end matters as much as its start, such as a command line that a
    /// key press runs, where cutting the end off would hide what it does last. <paramref name="advance"/> is a
    /// character's width.
    /// </summary>
    public static string Middle(string text, float maxWidth, Func<Rune, float> advance)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(advance);
        var runes = text.EnumerateRunes().ToArray();
        float total = 0;
        foreach (var r in runes) total += advance(r);
        if (total <= maxWidth) return text;

        float room = maxWidth - advance(new Rune('…'));
        int head = 0, tail = runes.Length;
        float used = 0;
        // One from the start, one from the end, in turn, while they fit.
        while (head < tail)
        {
            float a = advance(runes[head]);
            if (used + a > room) break;
            used += a;
            head++;
            if (head >= tail) break;
            float b = advance(runes[tail - 1]);
            if (used + b > room) break;
            used += b;
            tail--;
        }
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < head; i++) sb.Append(runes[i].ToString());
        sb.Append('…');
        for (int i = tail; i < runes.Length; i++) sb.Append(runes[i].ToString());
        return sb.ToString();
    }
}
