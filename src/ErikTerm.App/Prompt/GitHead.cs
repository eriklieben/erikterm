using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// A work tree's branch, read from its files without running git: the <c>.git</c> directory (or the <c>.git</c> file of a
/// worktree or submodule, <c>gitdir: …</c>), its <c>HEAD</c> (<c>ref: refs/heads/main</c>, or a commit when detached), and
/// the modification times of the files whose change means git's answer may have changed (<see cref="Stamp"/>).
/// </summary>
/// <param name="Root">The work tree's top directory (where <c>.git</c> is).</param>
/// <param name="GitDir">The work tree's own git directory (for a linked worktree: <c>.git/worktrees/NAME</c>).</param>
/// <param name="CommonDir">Where refs, packed-refs and objects live (the main <c>.git</c>).</param>
/// <param name="Branch">The branch, or the commit's first 7 characters when <paramref name="Detached"/>.</param>
/// <param name="Oid">The commit HEAD names when <paramref name="Detached"/> (all of it), else null.</param>
internal sealed record GitHead(string Root, string GitDir, string CommonDir, string Branch, bool Detached, long Stamp, string? Oid = null)
{
    private const string HeadFile = "HEAD";

    /// <summary>
    /// The work tree <paramref name="cwd"/> is in, or null (no repository, or a bare one, or unreadable). Found the way
    /// git finds it, to the letter, because what erikterm reads here decides what git is allowed to do there
    /// (<see cref="GitTrust"/>): a <c>.git</c> folder that isn't a git directory is passed over and the search goes on
    /// further up; a <c>.git</c> file that doesn't lead to one ends it.
    /// </summary>
    public static GitHead? Find(string cwd)
    {
        string? dir = cwd;
        for (int depth = 0; dir is not null && depth < 128; depth++, dir = Path.GetDirectoryName(dir))
        {
            string dotGit = Path.Combine(dir, ".git");
            try
            {
                if (Directory.Exists(dotGit))
                {
                    if (Read(dir, dotGit) is { } head) return head;
                }
                else if (File.Exists(dotGit)) return GitDirFromFile(dotGit, dir) is { } linked ? Read(dir, linked) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }
        return null;
    }

    private const string GitDirPrefix = "gitdir: ";

    /// <summary>
    /// The directory a <c>.git</c> file names (<c>gitdir: ../.git/worktrees/x</c>, relative to the file's folder), read as
    /// git reads it: the prefix with its one space, then the path up to the line breaks at the end. Nothing else is
    /// trimmed, since a folder's name may end in a space.
    /// </summary>
    internal static string? GitDirFromFile(string file, string folder)
    {
        if (ReadExact(file) is not { } text || !text.StartsWith(GitDirPrefix, StringComparison.Ordinal)) return null;
        string path = text[GitDirPrefix.Length..].TrimEnd('\n', '\r');
        return path.Length == 0 ? null : Path.GetFullPath(path, folder);
    }

    /// <summary>
    /// Where <paramref name="gitDir"/> keeps what its worktrees share: the folder its <c>commondir</c> file names
    /// (relative to it; only the line breaks at the end are not part of the name), itself without that file, null when
    /// the file can't be used.
    /// </summary>
    internal static string? CommonDirOf(string gitDir)
    {
        string file = Path.Combine(gitDir, "commondir");
        if (!Path.Exists(file)) return gitDir;
        if (ReadExact(file) is not { Length: > 0 } text) return null;
        string path = text.TrimEnd('\n', '\r');
        return path.Length == 0 ? gitDir : Path.GetFullPath(path, gitDir);
    }

    /// <summary>A file of .git as its bytes say (no byte order mark is taken off); null when it isn't a small regular file or names nothing a path can hold.</summary>
    private static string? ReadExact(string file) =>
        SmallFile.ReadBytes(file) is { } bytes && Array.IndexOf(bytes, (byte)0) < 0 ? System.Text.Encoding.UTF8.GetString(bytes) : null;

    /// <summary>What git accepts as a HEAD: <c>ref:</c> and a name under <c>refs/</c>, or a commit id.</summary>
    internal static bool IsHead(string text)
    {
        if (text.StartsWith("ref:", StringComparison.Ordinal)) return text.AsSpan(4).TrimStart(" \t\n\v\f\r").StartsWith("refs/", StringComparison.Ordinal);
        return text.Length >= 40 && text.AsSpan(0, 40).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
    }

    /// <summary>
    /// The head of the git directory <paramref name="gitDir"/>, or null when git wouldn't take it for one: it asks for
    /// a HEAD it can read, and for <c>objects</c> and <c>refs</c> where the shared part is.
    /// </summary>
    private static GitHead? Read(string root, string gitDir)
    {
        string headFile = Path.Combine(gitDir, HeadFile);
        // These files are whatever the folder holds: only regular, small ones are read (SmallFile).
        if (!File.Exists(headFile) || ReadExact(headFile) is not { } text || !IsHead(text)) return null;
        if (CommonDirOf(gitDir) is not { } common) return null;
        if (!Directory.Exists(Path.Combine(common, "objects")) || !Directory.Exists(Path.Combine(common, "refs"))) return null;
        (string branch, bool detached, string? refName) = ParseHead(text);
        long stamp = StampOf(gitDir, common, refName);
        return new GitHead(root, gitDir, common, branch, detached, stamp, detached ? text.Trim() : null);
    }

    /// <summary>
    /// <c>ref: refs/heads/main</c> → ("main", false, "refs/heads/main"); another ref → its name; a commit id → its first 7
    /// characters, detached.
    /// </summary>
    internal static (string Branch, bool Detached, string? Ref) ParseHead(string text)
    {
        string head = text.Trim();
        if (head.StartsWith("ref:", StringComparison.Ordinal))
        {
            string name = head[4..].Trim();
            string branch = name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name["refs/heads/".Length..] : name;
            return (branch, false, name);
        }
        if (head.Length == 0) return (HeadFile, true, null);
        return (head.Length >= 7 ? head[..7] : head, true, null);
    }

    /// <summary>
    /// One number for the modification times of HEAD, the index, HEAD's reflog, the branch's ref, packed-refs, FETCH_HEAD
    /// and the stash's reflog: a commit, checkout, add, fetch, pull or stash changes it. Edits in the work tree don't
    /// (nothing in .git moves).
    /// </summary>
    internal static long StampOf(string gitDir, string commonDir, string? refName)
    {
        long h = 17;
        h = Mix(h, gitDir, HeadFile);
        h = Mix(h, gitDir, "index");
        h = Mix(h, gitDir, Path.Combine("logs", HeadFile));
        h = Mix(h, gitDir, "FETCH_HEAD");
        h = Mix(h, commonDir, "packed-refs");
        if (!ReferenceEquals(gitDir, commonDir)) h = Mix(h, commonDir, "FETCH_HEAD");
        h = Mix(h, commonDir, Path.Combine("logs", "refs", "stash"));
        if (refName is not null) h = Mix(h, commonDir, refName.Replace('/', Path.DirectorySeparatorChar));
        return h;
    }

    private static long Mix(long h, string dir, string name)
    {
        long ticks;
        try { ticks = File.GetLastWriteTimeUtc(Path.Combine(dir, name)).Ticks; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ticks = 0; }
        return unchecked(h * 31 + ticks);
    }
}
