using System.Text;

namespace ErikTerm.Core;

/// <summary>
/// Command lines as text to keep and show: a command line that is stored, typed again or run again has to read the
/// way it runs.
/// </summary>
public static class CommandLineText
{
    /// <summary>
    /// A character that changes how a line reads without showing: the bidirectional embedding, override and isolate
    /// controls and marks (which can make a line read in another order than it runs in) and the zero-width ones (which
    /// can hide a difference between two lines).
    /// </summary>
    public static bool IsHidden(char c) =>
        c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069' or '\u200e' or '\u200f' or '\u061c'
            or >= '\u200b' and <= '\u200d' or '\u2060' or '\ufeff';

    /// <summary>One line without hidden characters: controls (a newline in a multi-line command) become spaces.</summary>
    public static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (IsHidden(c)) continue;
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// <paramref name="s"/> for a title: every run of white space as one space, so padding can't push the rest of the
    /// line out of view.
    /// </summary>
    public static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
