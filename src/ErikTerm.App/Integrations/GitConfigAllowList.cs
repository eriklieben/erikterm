using System.Text;

namespace ErikTerm.App.Integrations;

/// <summary>
/// One setting of a repository's own configuration, named as git names it: the section and the variable in lower
/// case (git compares them without case), the subsection as written (git compares it with case).
/// </summary>
/// <param name="Subsection">The part in quotes (<c>[remote "origin"]</c>); null when the section has none.</param>
/// <param name="Value">The value; empty for a variable without one (git reads that as true).</param>
internal sealed record GitSetting(string Section, string? Subsection, string Variable, string Value)
{
    /// <summary><c>remote.origin.url</c>: the name <c>git config</c> takes.</summary>
    public string Key => Subsection is null ? $"{Section}.{Variable}" : $"{Section}.{Subsection}.{Variable}";

    /// <summary>
    /// The setting of one entry of <c>git config --list -z</c> (<c>key LF value</c>, or the key alone): the section
    /// ends at the first dot and the variable starts after the last one; null for a key without both.
    /// </summary>
    public static GitSetting? FromListEntry(string entry)
    {
        int newline = entry.IndexOf('\n');
        string key = newline < 0 ? entry : entry[..newline], value = newline < 0 ? "" : entry[(newline + 1)..];
        int first = key.IndexOf('.'), last = key.LastIndexOf('.');
        if (first <= 0 || last == key.Length - 1) return null;
        return new GitSetting(key[..first].ToLowerInvariant(), first == last ? null : key[(first + 1)..last], key[(last + 1)..].ToLowerInvariant(), value);
    }
}

/// <summary>What a setting's value has to be for the setting to count as plain.</summary>
internal enum GitValueRule
{
    /// <summary>Any value: the setting can't name a program, an address or a file outside the repository, whatever it holds.</summary>
    Any,
    /// <summary>No command, or git-lfs or git-crypt exactly as their own install commands write them (<see cref="GitConfigAllowList.IsWellKnownFilter"/>).</summary>
    WellKnownFilter,
    /// <summary>No driver, or <c>true</c> (the "keep ours" recipe of git's documentation).</summary>
    NoDriver,
    /// <summary>An address that doesn't start a remote helper by name (<c>ext::…</c>, <c>anything::…</c>).</summary>
    NoHelper,
    /// <summary>One of git's own update modes; <c>!command</c> is a program.</summary>
    UpdateMode,
    /// <summary>The work tree the repository was found from, and no other folder (the caller compares the paths).</summary>
    OwnWorkTree,
}

/// <summary>Settings that are plain for one reason. A name is <c>section.variable</c>, <c>section.*.variable</c> (any subsection) or <c>section.**</c> (the whole section).</summary>
internal sealed record GitPlainGroup(string Why, GitValueRule Rule, string[] Settings);

/// <summary>
/// The settings a repository's own configuration may hold for erikterm to run git there on its own without asking
/// (<see cref="GitTrust"/>). A setting is on the list only when it can be said why it cannot make one of those git
/// commands (status, diff, add into a private index, merge-tree, and an automation's commit and push) start a
/// program the repository names, contact an address it names, or read or write outside the repository. Everything
/// else, known to git or not, is off it: git has had more settings that name a program than any list of those, so
/// the list is of what is known to be harmless instead. <c>include</c> and <c>includeIf</c> are not on it either: what
/// they pull in isn't the repository's own file.
/// </summary>
internal static class GitConfigAllowList
{
    public static readonly GitPlainGroup[] Groups =
    [
        new("What git init and git clone write: the repository's format and how the file system behaves. Read by git itself, never passed to a program.", GitValueRule.Any,
        [
            "core.repositoryformatversion", "core.filemode", "core.bare", "core.logallrefupdates", "core.ignorecase", "core.precomposeunicode",
            "core.symlinks", "core.hidedotfiles", "core.sharedrepository", "core.longpaths",
            "extensions.worktreeconfig", "extensions.objectformat", "extensions.compatobjectformat", "extensions.refstorage", "extensions.partialclone",
            "extensions.preciousobjects", "extensions.noop", "extensions.relativeworktrees",
        ]),
        new("How git's own code treats line endings, paths, the index and its object store: switches and numbers for built-in behaviour.", GitValueRule.Any,
        [
            "core.autocrlf", "core.eol", "core.safecrlf", "core.quotepath", "core.whitespace", "core.abbrev", "core.commentchar", "core.commentstring",
            "core.sparsecheckout", "core.sparsecheckoutcone", "core.untrackedcache", "core.splitindex", "core.preloadindex", "core.checkstat", "core.trustctime",
            "core.commitgraph", "core.multipackindex", "core.compression", "core.loosecompression", "core.bigfilethreshold", "core.deltabasecachelimit",
            "core.packedgitlimit", "core.packedgitwindowsize", "core.fsync", "core.fsyncmethod", "core.fsyncobjectfiles",
            "index.version", "index.threads", "index.sparse", "index.skiphash", "feature.manyfiles", "feature.experimental",
            "gc.auto", "gc.autodetach", "gc.autopacklimit", "maintenance.auto", "maintenance.strategy",
        ]),
        new("Remotes and branches: names, refspecs and which branch follows which. erikterm's own reads contact no remote, and a missing object isn't fetched (GIT_NO_LAZY_FETCH).", GitValueRule.Any,
        [
            "remote.*.fetch", "remote.*.push", "remote.*.tagopt", "remote.*.prune", "remote.*.prunetags", "remote.*.mirror", "remote.*.skipdefaultupdate",
            "remote.*.skipfetchall", "remote.*.promisor", "remote.*.partialclonefilter", "remote.*.gh-resolved", "remote.pushdefault",
            "branch.*.remote", "branch.*.merge", "branch.*.rebase", "branch.*.pushremote", "branch.*.description",
            "branch.*.vscode-merge-base", "branch.*.github-pr-owner-number", "branch.*.gh-merge-base", "branch.*.gk-merge-base", "branch.*.gk-merge-target",
            "branch.autosetupmerge", "branch.autosetuprebase", "branch.sort", "checkout.defaultremote", "init.defaultbranch",
        ]),
        new("A remote's address. Only an automation's push uses it; an address that starts a remote helper by name is not plain.", GitValueRule.NoHelper,
            ["remote.*.url", "remote.*.pushurl"]),
        new("Settings erikterm sets itself on the command line of every git it starts on its own, so the repository's value never applies there.", GitValueRule.Any,
        [
            "core.hookspath", "core.fsmonitor", "core.fsmonitorhookversion", "log.showsignature", "merge.renormalize", "diff.ignoresubmodules",
            "submodule.*.ignore",
        ]),
        new("Who commits, and whether commits and tags are signed. The signing program is yours: gpg.program and its kin are not on the list.", GitValueRule.Any,
        [
            "user.name", "user.email", "user.useconfigonly", "user.signingkey", "author.name", "author.email", "committer.name", "committer.email",
            "commit.gpgsign", "tag.gpgsign", "tag.sort",
        ]),
        new("Defaults of commands erikterm never runs on its own (pull, rebase, fetch), or a choice among git's built-in behaviours.", GitValueRule.Any,
        [
            "pull.rebase", "pull.ff", "merge.ff", "merge.conflictstyle", "merge.autostash", "rebase.autostash", "rebase.autosquash", "rebase.updaterefs",
            "push.default", "push.autosetupremote", "fetch.prune", "fetch.prunetags", "rerere.enabled", "rerere.autoupdate",
            "diff.renames", "diff.algorithm", "diff.colormoved", "status.showuntrackedfiles", "status.branch", "status.short", "status.aheadbehind",
            "status.relativepaths", "advice.**", "color.**",
        ]),
        new("Submodules: where they come from and which are active. erikterm's git never looks inside one (--ignore-submodules=dirty) and never updates one.", GitValueRule.Any,
            ["submodule.*.url", "submodule.*.active", "submodule.*.branch", "submodule.active"]),
        new("How git submodule update brings a submodule up to date, when it is one of git's own modes.", GitValueRule.UpdateMode, ["submodule.*.update"]),
        new("A submodule's git directory names its work tree. Plain when that is the folder the repository was found from.", GitValueRule.OwnWorkTree, ["core.worktree"]),
        new("Content filters in the standard form of git-lfs or git-crypt: a bare program name from your PATH with fixed arguments.", GitValueRule.WellKnownFilter,
            ["filter.*.clean", "filter.*.smudge", "filter.*.process", "diff.*.textconv"]),
        new("What git-lfs keeps beside its filter: its format, how it signs in to a server and what it downloads. Cleaning a file, all erikterm's commands ask of it, contacts no server and runs nothing.", GitValueRule.Any,
        [
            "filter.*.required", "lfs.repositoryformatversion", "lfs.*.access", "lfs.*.locksverify", "lfs.locksverify", "lfs.url", "lfs.pushurl",
            "lfs.fetchinclude", "lfs.fetchexclude",
        ]),
        new("A merge driver that runs nothing, and a driver's description.", GitValueRule.NoDriver, ["merge.*.driver"]),
        new("A merge driver's description.", GitValueRule.Any, ["merge.*.name"]),
        new("Sections of other tools, which git and the filters above never read: git-gui's window, git-flow, git-svn, and prompt themes.", GitValueRule.Any,
            ["gui.**", "gitflow.**", "svn-remote.**", "svn.**", "oh-my-zsh.**", "bash.**"]),
    ];

    private static readonly Dictionary<string, GitValueRule> Plain = [];
    private static readonly Dictionary<string, GitValueRule> PlainInSubsection = [];
    private static readonly HashSet<string> WholeSections = new(StringComparer.Ordinal);

#pragma warning disable S3963 // The lookup tables are built from the list above, which stays the one place to read and change.
    static GitConfigAllowList()
    {
        foreach (var group in Groups)
        {
            foreach (string name in group.Settings)
            {
                int dot = name.IndexOf('.');
                string section = name[..dot], rest = name[(dot + 1)..];
                if (rest == "**") WholeSections.Add(section);
                else if (rest.StartsWith("*.", StringComparison.Ordinal)) PlainInSubsection.Add(section + "." + rest[2..], group.Rule);
                else Plain.Add(name, group.Rule);
            }
        }
    }
#pragma warning restore S3963

    /// <summary>
    /// True when <paramref name="setting"/> is on the list and its value is what its group asks for.
    /// <paramref name="isOwnWorkTree"/>: whether a path a setting names as the work tree is the one the repository was
    /// found from; without it such a setting is not plain.
    /// </summary>
    public static bool IsPlain(GitSetting setting, Func<string, bool>? isOwnWorkTree = null)
    {
        if (WholeSections.Contains(setting.Section)) return true;
        var table = setting.Subsection is null ? Plain : PlainInSubsection;
        if (!table.TryGetValue(setting.Section + "." + setting.Variable, out var rule)) return false;
        return rule switch
        {
            GitValueRule.Any => true,
            GitValueRule.WellKnownFilter => IsWellKnownFilter(setting.Value),
            GitValueRule.NoDriver => setting.Value.Trim() is "" or "true",
            GitValueRule.NoHelper => !NamesHelper(setting.Value),
            GitValueRule.UpdateMode => setting.Value is "checkout" or "rebase" or "merge" or "none",
            GitValueRule.OwnWorkTree => isOwnWorkTree is not null && isOwnWorkTree(setting.Value),
            _ => false,
        };
    }

    /// <summary>
    /// <c>NAME::address</c>: git runs the program <c>git-remote-NAME</c> for it (<c>ext::</c> runs any command line).
    /// An address in brackets (<c>ssh://[::1]/repo</c>) has its colons after a slash or a bracket, not after a name.
    /// </summary>
    internal static bool NamesHelper(string address)
    {
        int at = address.IndexOf("::", StringComparison.Ordinal);
        return at > 0 && address.AsSpan(0, at).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+-.") < 0;
    }

    private static readonly string[] LfsCommands =
    [
        "git-lfs clean -- %f", "git-lfs smudge -- %f", "git-lfs filter-process",
        "git-lfs smudge --skip -- %f", "git-lfs filter-process --skip", // git lfs install --skip-smudge
    ];

    /// <summary>
    /// A filter command erikterm lets git run: none at all, git-lfs as <c>git lfs install</c> writes it, or git-crypt
    /// as <c>git-crypt unlock</c> writes it (<c>"git-crypt" clean</c>, with <c>--key-name=NAME</c> for a named key). The
    /// program is a bare name, so it comes from your PATH and never from the repository's folder.
    /// </summary>
    internal static bool IsWellKnownFilter(string command)
    {
        string text = command.Trim();
        if (text.Length == 0 || Array.IndexOf(LfsCommands, text) >= 0) return true;
        const string Crypt = "git-crypt", Quoted = "\"git-crypt\"";
        string rest;
        if (text.StartsWith(Quoted + " ", StringComparison.Ordinal)) rest = text[(Quoted.Length + 1)..];
        else if (text.StartsWith(Crypt + " ", StringComparison.Ordinal)) rest = text[(Crypt.Length + 1)..];
        else return false;
        int space = rest.IndexOf(' ');
        string verb = space < 0 ? rest : rest[..space];
        if (verb is not ("clean" or "smudge" or "diff")) return false;
        if (space < 0) return true;
        const string KeyName = "--key-name=";
        string option = rest[(space + 1)..];
        return option.StartsWith(KeyName, StringComparison.Ordinal) && option.Length > KeyName.Length
            && option.AsSpan(KeyName.Length).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-") < 0;
    }
}

/// <summary>
/// Reads a git config file's text the way git does, for the files that are written the way <c>git config</c> writes
/// them: one section header or one <c>name = value</c> per line. That covers nearly every repository, and spares
/// starting git to list its configuration each time a prompt is drawn. What this reader decides from must be what git
/// will act on, so it doesn't try to follow git into the corners of the format: for a file that uses any of them
/// (a line continued with a backslash, an escape other than <c>\\</c> and <c>\"</c>, a section in the old
/// <c>[section.subsection]</c> form, a setting on its header's line, a carriage return, a byte order mark, bytes that
/// aren't UTF-8) it answers null, and the caller asks git itself.
/// </summary>
internal static class GitConfigText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The settings in a config file's bytes, in the file's order; null when the file isn't in the plain form.</summary>
    public static List<GitSetting>? Parse(ReadOnlySpan<byte> bytes)
    {
        try { return Parse(StrictUtf8.GetString(bytes)); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>The settings in a config file's text, in the file's order; null when the file isn't in the plain form.</summary>
    public static List<GitSetting>? Parse(string text)
    {
        var settings = new List<GitSetting>(16);
        string? section = null, subsection = null;
        foreach (var raw in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan()[raw];
            if (HasOddCharacter(line)) return null;
            line = line.Trim(Blank);
            if (line.IsEmpty || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                if (!Header(line, out section, out subsection)) return null;
            }
            else if (section is null || Setting(line, section, subsection) is not { } setting) return null;
            else settings.Add(setting);
        }
        return settings;
    }

    /// <summary>The white space git skips within a line that this reader takes: a space and a tab.</summary>
    private const string Blank = " \t";

    /// <summary>A control character other than a tab, or the byte order mark: git has rules of its own for each.</summary>
    private static bool HasOddCharacter(ReadOnlySpan<char> line)
    {
        foreach (char c in line)
            if (c < ' ' && c != '\t' || c is '\u007f' or '\ufeff') return true;
        return false;
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    /// <summary><c>[section]</c> or <c>[section "subsection"]</c> and nothing after it.</summary>
    private static bool Header(ReadOnlySpan<char> line, out string? section, out string? subsection)
    {
        (section, subsection) = (null, null);
        int i = 1;
        while (i < line.Length && IsNameCharacter(line[i])) i++;
        if (i == 1 || i >= line.Length) return false;
        string name = line[1..i].ToString().ToLowerInvariant();
        if (line[i] == ']')
        {
            section = name;
            return i == line.Length - 1;
        }
        int quote = i;
        while (quote < line.Length && Blank.Contains(line[quote])) quote++;
        // A subsection: in quotes, closed by the quote before the bracket that ends the line. One with a quote or a
        // backslash in it is escaped in the file, and left to git.
        if (quote == i || quote >= line.Length - 2 || line[quote] != '"' || line[^1] != ']' || line[^2] != '"') return false;
        var inner = line[(quote + 1)..^2];
        if (inner.IsEmpty || inner.ContainsAny('"', '\\')) return false;
        (section, subsection) = (name, inner.ToString());
        return true;
    }

    /// <summary><c>name</c> or <c>name = value</c>; null for anything git would read otherwise, or not at all.</summary>
    private static GitSetting? Setting(ReadOnlySpan<char> line, string section, string? subsection)
    {
        if (!char.IsAsciiLetter(line[0])) return null;
        int i = 1;
        while (i < line.Length && IsNameCharacter(line[i])) i++;
        string variable = line[..i].ToString().ToLowerInvariant();
        var rest = line[i..].TrimStart(Blank);
        if (rest.IsEmpty) return new GitSetting(section, subsection, variable, "");
        if (rest[0] != '=') return null;
        return Value(rest[1..]) is { } value ? new GitSetting(section, subsection, variable, value) : null;
    }

    /// <summary>
    /// A value as git reads it: white space around it dropped, quotes taken off (white space and comment characters
    /// inside them kept), <c>\\</c> and <c>\"</c> for the characters themselves, a <c>#</c> or <c>;</c> outside quotes
    /// starting a comment. Null for a tab inside it (git versions differ on it), another escape, a line continued with
    /// a backslash, or a quote left open.
    /// </summary>
    private static string? Value(ReadOnlySpan<char> text)
    {
        var value = new StringBuilder(text.Length);
        bool quoted = false;
        int keep = -1; // the length to cut back to when only white space (or a comment) follows
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i++];
            switch (PartOf(c, quoted))
            {
                case ValuePart.Blank:
                    if (!WhiteSpace(value, c, ref keep)) return null;
                    continue;
                case ValuePart.Comment:
                    i = text.Length;
                    continue;
                case ValuePart.Quote:
                    quoted = !quoted;
                    break;
                case ValuePart.Escape:
                    if (i >= text.Length || text[i] is not ('\\' or '"')) return null;
                    value.Append(text[i++]);
                    break;
                default:
                    value.Append(c);
                    break;
            }
            keep = -1;
        }
        if (quoted) return null;
        if (keep >= 0) value.Length = keep;
        return value.ToString();
    }

    private enum ValuePart { Text, Blank, Comment, Quote, Escape }

    /// <summary>What a character of a value is: white space and comment characters are only that outside quotes.</summary>
    private static ValuePart PartOf(char c, bool quoted) => c switch
    {
        '"' => ValuePart.Quote,
        '\\' => ValuePart.Escape,
        ' ' or '\t' when !quoted => ValuePart.Blank,
        '#' or ';' when !quoted => ValuePart.Comment,
        _ => ValuePart.Text,
    };

    /// <summary>
    /// White space outside quotes: dropped before the value starts, kept inside it, with <paramref name="keep"/> noting
    /// where it began in case nothing but white space follows. False for a tab inside the value.
    /// </summary>
    private static bool WhiteSpace(StringBuilder value, char c, ref int keep)
    {
        if (value.Length == 0) return true;
        if (c == '\t') return false;
        if (keep < 0) keep = value.Length;
        value.Append(c);
        return true;
    }
}
