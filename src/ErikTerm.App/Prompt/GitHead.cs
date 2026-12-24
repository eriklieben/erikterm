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

    /// <summary>The work tree <paramref name="cwd"/> is in, or null (no repository, or a bare one, or unreadable).</summary>
    public static GitHead? Find(string cwd)
    {
        string? dir = cwd;
        for (int depth = 0; dir is not null && depth < 128; depth++, dir = Path.GetDirectoryName(dir))
        {
            string dotGit = Path.Combine(dir, ".git");
            try
            {
                if (Directory.Exists(dotGit)) return Read(dir, dotGit);
                if (File.Exists(dotGit)) return GitDirFromFile(dotGit, dir) is { } linked ? Read(dir, linked) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        return null;
    }

    /// <summary>The directory a <c>.git</c> file names (<c>gitdir: ../.git/worktrees/x</c>, relative to the file's folder).</summary>
    internal static string? GitDirFromFile(string file, string folder)
    {
        if (SmallFile.ReadText(file)?.Trim() is not { } text || !text.StartsWith("gitdir:", StringComparison.Ordinal)) return null;
        string path = text["gitdir:".Length..].Trim();
        return path.Length == 0 ? null : Path.GetFullPath(path, folder);
    }

    private static GitHead? Read(string root, string gitDir)
    {
        string headFile = Path.Combine(gitDir, HeadFile);
        // These files are whatever the folder holds: only regular, small ones are read (SmallFile).
        if (!File.Exists(headFile) || SmallFile.ReadText(headFile) is not { } text) return null;
        string common = gitDir;
        string commonFile = Path.Combine(gitDir, "commondir");
        if (File.Exists(commonFile) && SmallFile.ReadText(commonFile)?.Trim() is { Length: > 0 } c) common = Path.GetFullPath(c, gitDir);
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
