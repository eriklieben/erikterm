using System.Buffers;
using System.Text;

namespace ErikTerm.App.Integrations;

/// <summary>
/// A string for PowerShell in single quotes, where nothing is expanded and only the quote itself needs care.
/// PowerShell takes five characters for a single quote: the plain one and the four typographic ones (U+2018, U+2019,
/// U+201A, U+201B), and any of them ends the string. Inside one, two quotes in a row stand for the second of them, so
/// each is written twice, as PowerShell's own <c>CodeGeneration.EscapeSingleQuotedStringContent</c> does. A folder
/// may have any of them in its name (a typographic apostrophe is what a phone or a Mac types), so every line erikterm
/// writes for PowerShell from a path or a name is quoted here.
/// </summary>
internal static class PowerShellQuote
{
    private static readonly SearchValues<char> SingleQuotes = SearchValues.Create("'\u2018\u2019\u201A\u201B");

    /// <summary>Whether PowerShell reads <paramref name="c"/> as a single quote.</summary>
    public static bool IsSingleQuote(char c) => SingleQuotes.Contains(c);

    /// <summary><paramref name="text"/> in single quotes, which PowerShell reads back as the same text.</summary>
    public static string Literal(string text)
    {
        if (text.AsSpan().IndexOfAny(SingleQuotes) < 0) return "'" + text + "'";
        var sb = new StringBuilder(text.Length + 8).Append('\'');
        foreach (char c in text)
        {
            sb.Append(c);
            if (IsSingleQuote(c)) sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }
}
