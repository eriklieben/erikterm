using ErikTerm.App.Notifications;

namespace ErikTerm.App.Security;

/// <summary>
/// The question before a paste of several lines into a program that hasn't turned on bracketed paste
/// (paste_confirm_multiline; WindowFeatures/WindowPasteConfirm.cs shows it on the window's info bar). Such a program
/// can't tell pasted text from typing: every line break is Enter, so a shell runs each line as it arrives, before
/// the next one can be read. Many shells and REPLs never turn the mode on, and any program can turn it off.
/// <para>
/// One line needs no question, and neither does a line that ends in a line break: that is one command, as visible
/// in the pane as if it were typed. Texts erikterm builds itself (snippets, a recent command, dropped file names,
/// <c>erikterm cli send-text</c>) are not asked about; only what comes from the clipboard or the primary selection,
/// which any web page or program can have filled.
/// </para>
/// </summary>
internal static class PastePrompt
{
    /// <summary>With the OSC 52 question: both hold up something until the user answers.</summary>
    public const int Priority = Osc52Prompt.Priority;

    /// <summary>The button labels (the first is the suggested answer).</summary>
    public static readonly string[] Answers = ["Paste", "Cancel"];

    /// <summary>Longest stretch of the first line shown.</summary>
    private const int MaxFirstLine = 80;

    /// <summary>The info bar key: a newer paste into the same pane replaces the question about the older one.</summary>
    public static string Key(int paneId) => "paste:" + paneId;

    /// <summary>
    /// Whether to ask: the setting is on, some pane the text goes to isn't in bracketed-paste mode, and the text has a
    /// line break before its end.
    /// </summary>
    public static bool Asks(string text, bool allBracketed, bool confirm) => confirm && !allBracketed && Lines(text) > 1;

    /// <summary>
    /// The lines the paste holds; line breaks at its end don't start another one. A line break is what the paste
    /// sends as Enter (<see cref="PasteSanitizer.LineBreakAt"/>), no more and no less.
    /// </summary>
    public static int Lines(string text)
    {
        var body = Body(text);
        return body.IsEmpty ? 0 : PasteSanitizer.LineBreaks(body) + 1;
    }

    /// <param name="who">The pane's program (its foreground process, else its title).</param>
    /// <param name="morePanes">Panes that get a copy through broadcast input.</param>
    /// <param name="text">The text to paste.</param>
    public static (string Text, string Detail) Texts(string? who, int morePanes, string text)
    {
        string name = NotificationText.Clean(who, NotificationText.MaxApp);
        string into = name.Length > 0 ? name : "this pane";
        if (morePanes > 0) into += $" and {morePanes} more pane{(morePanes == 1 ? "" : "s")}";
        return ($"Paste {Lines(text)} lines into {into}?",
            $"Every line break is sent as Enter. First line: {NotificationText.Clean(FirstLine(text), MaxFirstLine)}");
    }

    /// <summary>The first line with something on it, by the same line breaks as <see cref="Lines"/>.</summary>
    private static string FirstLine(string text)
    {
        var rest = Body(text);
        while (!rest.IsEmpty)
        {
            int end = rest.IndexOfAny('\r', '\n');
            var line = end < 0 ? rest : rest[..end];
            if (!line.IsWhiteSpace()) return line.Trim().ToString();
            if (end < 0) break;
            rest = rest[(end + PasteSanitizer.LineBreakAt(rest, end))..];
        }
        return "";
    }

    private static ReadOnlySpan<char> Body(string text) => text.AsSpan().TrimEnd("\r\n");
}
