using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>An operation in progress in a work tree, from the files git keeps while it runs.</summary>
internal enum GitOperation { None, Rebase, Merge, CherryPick, Revert, Bisect }

/// <summary>Where a remote lives, for its icon.</summary>
internal enum GitHost { None, GitHub, AzureDevOps, GitLab, Bitbucket, Codeberg, Other }

/// <summary>An operation in progress and its details.</summary>
/// <param name="Head">Rebase: the branch being rebased; merge: the branch merged in.</param>
/// <param name="Onto">Rebase: what it goes onto (a branch, else a short commit).</param>
/// <param name="Sha">Cherry-pick and revert: the commit (7 characters).</param>
/// <param name="Step">Rebase: the step, of <paramref name="Total"/>.</param>
internal sealed record GitOpState(GitOperation Op, string? Head = null, string? Onto = null, string? Sha = null, int Step = 0, int Total = 0)
{
    public static readonly GitOpState None = new(GitOperation.None);
}

/// <summary>
/// What the git segment reads from the git directory's files, on every prompt and without running git: an operation in
/// progress (rebase with its step, merge, cherry-pick, revert, bisect; from the work tree's own git directory, so each
/// worktree has its own), whether this is a linked worktree and how many the repository has, the tag a detached HEAD sits
/// on, and the remote's host (from <c>config</c>).
/// </summary>
internal sealed partial record GitFacts(GitOpState State, bool IsWorktree, int WorktreeCount, string? Tag, GitHost Host)
{
    internal const string Remote = "remote";

    public static readonly GitFacts None = new(GitOpState.None, false, 0, null, GitHost.None);

    private static readonly ConcurrentDictionary<string, (long Stamp, Dictionary<string, string> Tags)> s_tags = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (long Stamp, GitConfigFile Config)> s_configs = new(StringComparer.Ordinal);

    public static GitFacts Read(GitHead head, bool wantHost = false)
    {
        try
        {
            var state = Operation(head);
            bool worktree = !SamePath(head.GitDir, head.CommonDir);
            int count = CountWorktrees(head.CommonDir);
            string? tag = head.Detached && head.Oid is { Length: >= 40 } oid ? TagOf(head.CommonDir, oid) : null;
            var host = wantHost ? HostOf(head) : GitHost.None;
            return new GitFacts(state, worktree, count, tag, host);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return None; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Linked worktrees: the folders in the common git directory's <c>worktrees</c> (the main one isn't counted).</summary>
    internal static int CountWorktrees(string commonDir)
    {
        string dir = Path.Combine(commonDir, "worktrees");
        if (!Directory.Exists(dir)) return 0;
        int n = 0;
        foreach (string _ in Directory.EnumerateDirectories(dir)) n++;
        return n;
    }

    private static GitOpState Operation(GitHead head)
    {
        string g = head.GitDir;
        if (Directory.Exists(Path.Combine(g, "rebase-merge"))) return Rebase(head, "rebase-merge", "msgnum", "end");
        if (Directory.Exists(Path.Combine(g, "rebase-apply"))) return Rebase(head, "rebase-apply", "next", "last");
        if (File.Exists(Path.Combine(g, "MERGE_HEAD")))
            return new GitOpState(GitOperation.Merge, Head: MergeTheirs(ReadFile(g, "MERGE_MSG")) ?? Short(ReadFile(g, "MERGE_HEAD")));
        if (File.Exists(Path.Combine(g, "CHERRY_PICK_HEAD"))) return new GitOpState(GitOperation.CherryPick, Sha: Short(ReadFile(g, "CHERRY_PICK_HEAD")));
        if (File.Exists(Path.Combine(g, "REVERT_HEAD"))) return new GitOpState(GitOperation.Revert, Sha: Short(ReadFile(g, "REVERT_HEAD")));
        if (File.Exists(Path.Combine(g, "BISECT_LOG"))) return new GitOpState(GitOperation.Bisect);
        return GitOpState.None;
    }

    private static GitOpState Rebase(GitHead head, string dir, string step, string total) =>
        new(GitOperation.Rebase, HeadName(head.GitDir, Path.Combine(dir, "head-name"), head), Onto(head, Path.Combine(dir, "onto")), null,
            Int(head.GitDir, Path.Combine(dir, step)), Int(head.GitDir, Path.Combine(dir, total)));

    private static string? ReadFile(string dir, string file)
    {
        string path = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? SmallFile.ReadText(path)?.Trim() : null;
    }

    private static int Int(string dir, string file) => int.TryParse(ReadFile(dir, file), out int n) ? n : 0;

    private static string? Short(string? sha) => sha is { Length: > 7 } ? sha[..7] : sha;

    private const string HeadsPrefix = "refs/heads/";

    /// <summary>"refs/heads/feat/x" → "feat/x"; "detached HEAD" → the commit.</summary>
    private static string? HeadName(string dir, string file, GitHead head)
    {
        string? name = ReadFile(dir, file);
        if (name is null || name == "detached HEAD") return head.Branch;
        return name.StartsWith(HeadsPrefix, StringComparison.Ordinal) ? name[HeadsPrefix.Length..] : name;
    }

    /// <summary>The branch whose tip is the rebase's onto commit, else the commit's first 7 characters.</summary>
    private static string? Onto(GitHead head, string file)
    {
        string? sha = ReadFile(head.GitDir, file);
        if (sha is not { Length: >= 40 }) return Short(sha);
        return BranchAt(head.CommonDir, sha) ?? Short(sha);
    }

    /// <summary>A local branch at <paramref name="sha"/>: loose refs under refs/heads, then packed-refs.</summary>
    private static string? BranchAt(string commonDir, string sha)
    {
        string heads = Path.Combine(commonDir, "refs", "heads");
        if (Directory.Exists(heads))
        {
            foreach (string file in Directory.EnumerateFiles(heads, "*", SearchOption.AllDirectories).Take(2000))
            {
                string relative = Path.GetRelativePath(heads, file);
                if (string.Equals(ReadFile(heads, relative), sha, StringComparison.OrdinalIgnoreCase))
                    return relative.Replace(Path.DirectorySeparatorChar, '/');
            }
        }
        foreach (var (refSha, name) in PackedRefs(commonDir))
            if (name.StartsWith(HeadsPrefix, StringComparison.Ordinal) && string.Equals(refSha, sha, StringComparison.OrdinalIgnoreCase))
                return name[HeadsPrefix.Length..];
        return null;
    }

    [GeneratedRegex(@"^Merge (?:remote-tracking )?(?:branch|commit|tag) '(?<theirs>[^']{1,250})'", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex MergeMessage();

    /// <summary>What a merge brings in, from MERGE_MSG ("Merge branch 'feat/x'").</summary>
    internal static string? MergeTheirs(string? message) =>
        message is not null && MergeMessage().Match(message) is { Success: true } m ? m.Groups["theirs"].Value : null;

    private static IEnumerable<(string Sha, string Name)> PackedRefs(string commonDir)
    {
        string path = Path.Combine(commonDir, "packed-refs");
        if (!SmallFile.IsRegular(path)) yield break; // read line by line (it can be big), so not something that never ends
        string? last = null;
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '^')
            {
                if (last is not null) yield return (line[1..].Trim(), last); // an annotated tag's commit
                continue;
            }
            int space = line.IndexOf(' ');
            if (space <= 0) continue;
            last = line[(space + 1)..].Trim();
            yield return (line[..space], last);
        }
    }

    /// <summary>
    /// The tag pointing exactly at <paramref name="oid"/>: loose lightweight tags and packed-refs (where an annotated tag
    /// has its commit on the ^ line). A loose annotated tag names a tag object, which isn't read here.
    /// </summary>
    internal static string? TagOf(string commonDir, string oid)
    {
        string tagsDir = Path.Combine(commonDir, "refs", "tags");
        long stamp = Stamp(Path.Combine(commonDir, "packed-refs")) * 31 + Stamp(tagsDir);
        if (!s_tags.TryGetValue(commonDir, out var cached) || cached.Stamp != stamp)
        {
            cached = (stamp, LoadTags(commonDir, tagsDir));
            s_tags[commonDir] = cached;
        }
        return cached.Tags.TryGetValue(oid.ToLowerInvariant(), out string? tag) ? tag : null;
    }

    private static Dictionary<string, string> LoadTags(string commonDir, string tagsDir)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (sha, name) in PackedRefs(commonDir))
            if (name.StartsWith("refs/tags/", StringComparison.Ordinal)) tags[sha.ToLowerInvariant()] = name["refs/tags/".Length..];
        if (!Directory.Exists(tagsDir)) return tags;
        // A repository with thousands of loose tags: those past 500 aren't looked at.
        foreach (string file in Directory.EnumerateFiles(tagsDir, "*", SearchOption.AllDirectories).Take(500))
        {
            string relative = Path.GetRelativePath(tagsDir, file);
            if (ReadFile(tagsDir, relative) is { Length: >= 40 } sha) tags[sha[..40].ToLowerInvariant()] = relative.Replace(Path.DirectorySeparatorChar, '/');
        }
        return tags;
    }

    private static long Stamp(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The host of the remote the branch tracks (branch.NAME.remote), else origin's, else the first one's.</summary>
    private static GitHost HostOf(GitHead head)
    {
        string path = Path.Combine(head.CommonDir, "config");
        long stamp = Stamp(path);
        if (stamp == 0) return GitHost.None;
        if (!s_configs.TryGetValue(path, out var cached) || cached.Stamp != stamp)
        {
            cached = (stamp, GitConfigFile.Parse(SmallFile.ReadText(path) ?? ""));
            s_configs[path] = cached;
        }
        var config = cached.Config;
        string? name = head.Detached ? null : config.Get("branch", head.Branch, Remote);
        if (name is null or ".") name = config.Get(Remote, "origin", "url") is not null ? "origin" : config.FirstRemote();
        return name is not null && config.Get(Remote, name, "url") is { } url ? HostOfUrl(url) : GitHost.None;
    }

    /// <summary>The host in a remote URL: https://HOST/…, ssh://user@HOST/…, or user@HOST:path.</summary>
    internal static GitHost HostOfUrl(string url)
    {
        string u = url.Trim();
        string host;
        if (Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Host.Length > 0) host = uri.Host;
        else
        {
            int colon = u.IndexOf(':');
            if (colon <= 0) return GitHost.Other;
            host = u[(u.IndexOf('@') + 1)..colon];
        }
        host = host.ToLowerInvariant();
        if (host is "github.com" or "ssh.github.com") return GitHost.GitHub;
        if (host is "dev.azure.com" or "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" || host.EndsWith(".visualstudio.com", StringComparison.Ordinal))
            return GitHost.AzureDevOps;
        return host switch
        {
            "gitlab.com" => GitHost.GitLab,
            "bitbucket.org" => GitHost.Bitbucket,
            "codeberg.org" => GitHost.Codeberg,
            _ => GitHost.Other,
        };
    }

    /// <summary>
    /// origin's default branch from local refs only: what <c>refs/remotes/origin/HEAD</c> points at, else origin's
    /// <c>main</c> or <c>master</c> when it exists. Null without one.
    /// </summary>
    internal static string? DefaultBranch(string commonDir)
    {
        const string Prefix = "ref: refs/remotes/origin/";
        if (ReadFile(commonDir, "refs/remotes/origin/HEAD") is { } head && head.StartsWith(Prefix, StringComparison.Ordinal))
            return head[Prefix.Length..];
        foreach (string name in (ReadOnlySpan<string>)["main", "master"])
        {
            if (File.Exists(Path.Combine(commonDir, "refs", "remotes", "origin", name))) return name;
            foreach (var (_, refName) in PackedRefs(commonDir))
                if (refName == "refs/remotes/origin/" + name) return name;
        }
        return null;
    }
}

/// <summary>The parts of a git config file the prompt needs: <c>[section "sub"]</c> and <c>[section.sub]</c> headers, key = value.</summary>
internal sealed class GitConfigFile
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private string? _firstRemote;

    public string? Get(string section, string sub, string key) => _values.TryGetValue(section + "\n" + sub + "\n" + key, out string? v) ? v : null;
    public string? FirstRemote() => _firstRemote;

    public static GitConfigFile Parse(string text)
    {
        var c = new GitConfigFile();
        string section = "", sub = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                (section, sub) = Header(line);
                if (section == GitFacts.Remote && sub.Length > 0) c._firstRemote ??= sub;
                continue;
            }
            var (key, value) = KeyValue(line);
            c._values[section + "\n" + sub + "\n" + key] = value;
        }
        return c;
    }

    /// <summary>"key = value" (quotes taken off), a bare "key" is true.</summary>
    private static (string Key, string Value) KeyValue(string line)
    {
        int eq = line.IndexOf('=');
        if (eq < 0) return (line.ToLowerInvariant(), "true");
        string value = line[(eq + 1)..].Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        return (line[..eq].Trim().ToLowerInvariant(), value);
    }

    private static (string Section, string Sub) Header(string line)
    {
        int end = line.LastIndexOf(']');
        string inside = (end > 0 ? line[1..end] : line[1..]).Trim();
        int quote = inside.IndexOf('"');
        if (quote > 0)
            return (inside[..quote].Trim().ToLowerInvariant(), inside[(quote + 1)..].TrimEnd('"').Replace("\\\"", "\"").Replace("\\\\", "\\"));
        int dot = inside.IndexOf('.');
        return dot > 0 ? (inside[..dot].ToLowerInvariant(), inside[(dot + 1)..]) : (inside.ToLowerInvariant(), "");
    }
}
