using System.Security.Cryptography;

namespace ErikTerm.App.Prompt;

/// <summary>
/// What a part of the prompt does when it is pointed at or clicked inside erikterm: <see cref="Verb"/> is "cd" (go to
/// the folder <see cref="Arg"/>), "type" (type <see cref="Arg"/> at the prompt, without running it), "copy" (copy
/// <see cref="Arg"/>) or "tip" (nothing: only <see cref="Tip"/> shows).
/// </summary>
internal readonly record struct PromptAction(string Verb, string Arg, string Tip)
{
    public bool Clickable => Verb is "cd" or "type" or "copy";

    /// <summary>What a click does, for the hint beside the tip.</summary>
    public string Hint => Verb switch
    {
        "cd" => "Click to go there",
        "type" => "Click to type it",
        "copy" => "Click to copy",
        _ => "",
    };

    public static PromptAction Cd(string folder, string tip) => new("cd", folder, tip);
    public static PromptAction Type(string text, string tip) => new("type", text, tip);
    public static PromptAction Copy(string text, string tip) => new("copy", text, tip);
    public static PromptAction Say(string tip) => new("tip", "", tip);
}

/// <summary>
/// The prompt's parts as links only this erikterm honours. The prompt wraps a part in an OSC 8 hyperlink with the
/// scheme <see cref="Scheme"/> and this process's <see cref="Key"/>; the window shows the link's tip on hover and does
/// what it says on a plain click (WindowLinks). The key is random per process and never leaves it except in the prompt
/// it draws for its own panes, so text a program prints (a file shown with cat, a remote host's output) can't make a
/// link that types or changes folders: without the key it is an ordinary link to a scheme nothing opens.
/// </summary>
internal static class PromptActions
{
    public const string Scheme = "erikterm-prompt:";

    /// <summary>This process's key.</summary>
    public static readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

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
        return verb is "cd" or "type" or "copy" or "tip" ? new PromptAction(verb, arg, tip) : null;
    }
}
