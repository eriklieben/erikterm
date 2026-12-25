using System.Security.Cryptography;

namespace ErikTerm.App.Prompt;

/// <summary>
/// What a part of the prompt does when it is pointed at or clicked inside erikterm: <see cref="Verb"/> is "cd" (go to
/// the folder <see cref="Arg"/>), "type" (type <see cref="Arg"/> at the prompt, without running it), "copy" (copy
/// <see cref="Arg"/>), "trust" (show the question about the pane's repository on the window's bar again; nothing goes
/// to the shell) or "tip" (nothing: only <see cref="Tip"/> shows).
/// </summary>
internal readonly record struct PromptAction(string Verb, string Arg, string Tip)
{
    public bool Clickable => Verb is "cd" or "type" or "copy" or TrustVerb;

    /// <summary>The verb of the mark that stands where the git counts would be (Prompt/PromptBuilder.Git.cs).</summary>
    public const string TrustVerb = "trust";

    /// <summary>What a click does, for the hint beside the tip.</summary>
    public string Hint => Verb switch
    {
        "cd" => "Click to go there",
        "type" => "Click to type it",
        "copy" => "Click to copy",
        TrustVerb => "Click to decide",
        _ => "",
    };

    public static PromptAction Cd(string folder, string tip) => new("cd", folder, tip);
    public static PromptAction Type(string text, string tip) => new("type", text, tip);
    public static PromptAction Copy(string text, string tip) => new("copy", text, tip);
    public static PromptAction Trust(string tip) => new(TrustVerb, "", tip);
    public static PromptAction Say(string tip) => new("tip", "", tip);
}

/// <summary>
/// The prompt's parts as links only the pane they were drawn for honours. The prompt wraps a part in an OSC 8 hyperlink
/// with the scheme <see cref="Scheme"/> and the key of the pane whose shell asked for it (<see cref="KeyFor"/>); the
/// window shows the link's tip on hover and does what it says on a plain click (WindowLinks). The keys come from a
/// secret that is random per process and never leaves it, so text that comes from elsewhere (a file shown with cat, a
/// remote host's output) can't make a link that types or changes folders: without the pane's key it is an ordinary
/// link to a scheme nothing opens. A prompt gets a key only when the process that asks for it runs in a pane (the
/// system says which process asks: Panes/LivePanes.cs), and then that pane's: a program outside erikterm's panes gets a
/// prompt without links, and a link printed in another pane than its own does nothing there. A program in a pane can
/// read that pane's key from its prompt; it can print into that pane anyway. What a link may do is limited all the
/// same: nothing with a control character (<see cref="Parse"/>), "cd" only to a folder that exists, at an empty prompt
/// with a shell in front, and the links are left out where an address is shown or copied (<see cref="IsPromptLink"/>).
/// </summary>
internal static class PromptActions
{
    public const string Scheme = "erikterm-prompt:";

    /// <summary>This process's secret: every pane's key is made from it, and it is never sent anywhere itself.</summary>
    private static readonly byte[] s_secret = RandomNumberGenerator.GetBytes(32);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> s_keys = new();

    /// <summary>
    /// The key of pane <paramref name="paneId"/> (Pane.Id, never used twice in one process): the links of a prompt drawn
    /// for that pane carry it, and only that pane's window part honours them. One pane's key says nothing about another's.
    /// </summary>
    public static string KeyFor(int paneId) => s_keys.GetOrAdd(paneId, static id =>
        Convert.ToHexString(HMACSHA256.HashData(s_secret, System.Text.Encoding.ASCII.GetBytes("pane " + id.ToString(System.Globalization.CultureInfo.InvariantCulture))), 0, 12).ToLowerInvariant());

    /// <summary>The link for <paramref name="action"/>, signed with <paramref name="key"/>.</summary>
    public static string Uri(string key, PromptAction action) =>
        $"{Scheme}{key}?do={action.Verb}&arg={System.Uri.EscapeDataString(action.Arg)}&tip={System.Uri.EscapeDataString(action.Tip)}";

    /// <summary>The action of a link made with <paramref name="key"/>; null for any other link.</summary>
    public static PromptAction? Parse(string uri, string key)
    {
        if (!uri.StartsWith(Scheme, StringComparison.Ordinal)) return null;
        var rest = uri.AsSpan(Scheme.Length);
        int query = rest.IndexOf('?');
        if (query < 0 || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(rest[..query].ToString()), System.Text.Encoding.ASCII.GetBytes(key))) return null;
        string verb = "", arg = "", tip = "";
        foreach (var range in rest[(query + 1)..].Split('&'))
        {
            var pair = rest[(query + 1)..][range];
            int eq = pair.IndexOf('=');
            if (eq < 0) continue;
            string value = System.Uri.UnescapeDataString(pair[(eq + 1)..].ToString());
            switch (pair[..eq])
            {
                case "do": verb = value; break;
                case "arg": arg = value; break;
                case "tip": tip = value; break;
            }
        }
        if (verb is not ("cd" or "type" or "copy" or "tip" or PromptAction.TrustVerb)) return null;
        // Nothing a click types or copies may hold a line break or another control character: a line break runs what was
        // typed, at once in a shell without bracketed paste.
        return arg.AsSpan().ContainsAnyInRange('\0', '\u001f') || arg.Contains('\u007f') ? null : new PromptAction(verb, arg, tip);
    }

    /// <summary>
    /// A link of erikterm's prompt, whoever made it. Such a link carries the key, so it is left out wherever a link's
    /// address is shown or copied (quick select, the link menu): from the clipboard it could reach a program that then
    /// prints links of its own.
    /// </summary>
    public static bool IsPromptLink(string uri) => uri.StartsWith(Scheme, StringComparison.Ordinal);

    /// <summary>
    /// A branch or ref name that can stand in a command line as it is: letters, digits and <c>. _ / -</c>, not starting
    /// with a dash. git allows far more in a ref name (<c>; $ { } | ^</c>), and the name comes from the repository.
    /// </summary>
    public static bool IsPlainRef(string name) =>
        name.Length > 0 && name[0] != '-' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '/' or '-');
}
