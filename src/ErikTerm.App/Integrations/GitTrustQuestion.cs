using System.Globalization;
using System.Text;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Integrations;

/// <summary>
/// The texts of "trust this repository's git configuration?" (WindowFeatures/WindowGitTrust.cs shows it on the
/// window's info bar, the pill's menu and the palette). Everything listed comes from a file the repository supplies,
/// which may be hostile: each setting is one plain line, capped, with control characters turned into spaces and
/// characters that reorder or hide text shown as <c>�</c>, so that what is read is what is there.
/// </summary>
internal static class GitTrustQuestion
{
    /// <summary>The info bar key: one question per window at a time.</summary>
    public const string Key = "git-trust";

    /// <summary>
    /// Below every question that holds something up (a paste, a clipboard write, closing a window): this one waits
    /// for nothing, the branch shows meanwhile.
    /// </summary>
    public const int Priority = 4;

    /// <summary>The button labels, in the bar's order.</summary>
    public static readonly string[] Answers = ["Trust", "Show all", "Keep branch only"];

    /// <summary>How many settings the bar names before it counts the rest.</summary>
    public const int Shown = 2;

    private const int MaxKey = 48, MaxValue = 64, MaxLine = 400;

    /// <summary>
    /// The bar's question and, after it, what was found and what happens meanwhile. The bar is one line and cuts what
    /// doesn't fit, so the settings come first: in a narrow window the first one is still there to read.
    /// </summary>
    public static (string Text, string Detail) Texts(IReadOnlyList<GitSetting> settings) =>
        ("Trust this repository?", $"{Summary(settings, Shown)} in its git config. Branch only until you do.");

    /// <summary>"filter.strip.clean → tools/strip-secrets.sh, hook.x.command → scripts/reindex and 3 more".</summary>
    public static string Summary(IReadOnlyList<GitSetting> settings, int shown)
    {
        if (settings.Count == 0) return "nothing erikterm knows of";
        string named = string.Join(", ", settings.Take(shown).Select(Describe));
        int more = settings.Count - shown;
        return more > 0 ? $"{named} and {more.ToString(CultureInfo.InvariantCulture)} more" : named;
    }

    /// <summary>One setting, short: its name as <c>git config</c> takes it, and what it is set to.</summary>
    public static string Describe(GitSetting setting)
    {
        string key = Plain(setting.Key, MaxKey), value = Plain(setting.Value, MaxValue);
        return value.Length == 0 ? key : $"{key} → {value}";
    }

    /// <summary>One setting in full, as a line of the list behind "Show all": <c>name = value</c>.</summary>
    public static string Line(GitSetting setting)
    {
        string value = Plain(setting.Value, MaxLine);
        return value.Length == 0 ? Plain(setting.Key, MaxLine) : $"{Plain(setting.Key, MaxLine)} = {value}";
    }

    /// <summary>
    /// <paramref name="text"/> as one harmless line of at most <paramref name="max"/> characters: a character that
    /// reorders, joins or hides text (the bidirectional controls, zero-width characters, a soft hyphen, half of a
    /// surrogate pair) becomes <c>�</c>, a control character (an escape sequence's first) a space.
    /// </summary>
    public static string Plain(string text, int max)
    {
        var shown = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes()) // half a surrogate pair comes out of this as U+FFFD already
        {
            bool hidden = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
            shown.Append(hidden ? "\ufffd" : rune.ToString());
        }
        return NotificationText.Clean(shown.ToString(), max);
    }

    /// <summary>What the pill and the dialogs call the state, for the palette's and the menu's entries.</summary>
    public static bool CanTrust(GitTrustState? trust) => trust is { Repository: not null, Kind: GitTrustKind.Asks or GitTrustKind.Declined };

    /// <summary>A repository the user trusted, by answer or by running git there: the one case "stop trusting" is for.</summary>
    public static bool CanStopTrusting(GitTrustState? trust) => trust is { Repository: not null, Kind: GitTrustKind.Answered or GitTrustKind.Used };
}

/// <summary>
/// "The user ran git here themselves" (git_trust_after_command), from a command line that came with the pane's own
/// shell key. Only what is certain counts: one plain <c>git</c> command and nothing else on the line, so the folder
/// the shell is in afterwards is the folder git ran in; a command that works with the repository in that folder
/// (not one that names another with <c>-C</c> or <c>--git-dir</c>, sets configuration for the one run, or only
/// prints help); and one that did not end in an error git reports before it reads a repository. Whoever looks at an
/// unfamiliar repository with <c>git config --list</c>, or with hooks and helpers switched off by <c>-c</c>, has not
/// said they trust it.
/// </summary>
internal static class GitTypedCommand
{
    /// <summary>The commands that read the repository's configuration and work with its files or history.</summary>
    private static readonly HashSet<string> Commands = new(StringComparer.Ordinal)
    {
        "status", "diff", "add", "commit", "log", "show", "switch", "checkout", "restore", "pull", "push", "fetch", "merge", "rebase", "stash",
        "branch", "tag", "reset", "blame", "grep", "rm", "mv", "clean", "cherry-pick", "revert", "worktree", "reflog", "shortlog", "describe", "bisect",
    };

    /// <summary>git's own options that leave the command in this folder's repository, with its configuration as it is.</summary>
    private static readonly string[] HarmlessOptions = ["--no-pager", "-p", "--paginate", "--no-optional-locks", "--literal-pathspecs", "--no-replace-objects"];

    /// <summary>Characters with which a shell does more than start one program: a second command, a substitution, a redirection, a line break.</summary>
    private const string ShellSyntax = ";&|`$()<>{}\\\n\r";

    /// <summary>True when <paramref name="commandLine"/>, which ended with <paramref name="exitCode"/>, was a git command run in the shell's own folder.</summary>
    public static bool Counts(string commandLine, int exitCode)
    {
        // 0, 1 (a diff with differences) and 141 (the pager was closed early); 128 and 129 are git's "fatal" and "usage".
        if (exitCode is not (0 or 1 or 141) || commandLine.AsSpan().IndexOfAny(ShellSyntax) >= 0) return false;
        string[] words = commandLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words[0] != "git") return false;
        int i = 1;
        while (i < words.Length && words[i].StartsWith('-'))
        {
            if (Array.IndexOf(HarmlessOptions, words[i]) < 0) return false;
            i++;
        }
        if (i >= words.Length || !Commands.Contains(words[i])) return false;
        for (int j = i + 1; j < words.Length; j++)
            if (words[j] is "--help" or "-h") return false;
        return true;
    }
}
