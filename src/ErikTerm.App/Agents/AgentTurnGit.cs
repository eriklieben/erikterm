using System.Diagnostics;
using System.Text;
using ErikTerm.App.Compare;
using ErikTerm.Ui.Compare;

namespace ErikTerm.App.Agents;

/// <summary>The working tree as it was when an agent's turn started: a git tree kept alive by <see cref="Ref"/>.</summary>
internal sealed record TurnSnapshot(string Root, string Tree, string Ref, DateTime At);

/// <summary>What undoing a turn did; <see cref="Error"/> is null when every file went back.</summary>
internal sealed record TurnUndoResult(int Restored, int Deleted, string? Error);

/// <summary>
/// The git side of "What did this agent change?". A snapshot is a tree of the whole working tree (tracked files with
/// their uncommitted changes, plus untracked files that aren't ignored), written through a throwaway copy of the index:
/// the user's index, branches and commits stay as they are, and nothing is signed or committed. The tree is held by a
/// ref under <see cref="RefRoot"/> so git gc keeps it (a ref may name a tree; log and gc are fine with that). Every
/// call runs git as an argv and blocks: call it off the UI thread. Hashing the work tree runs the repository's content
/// filters, so a repository whose own configuration is neither plain nor trusted gets no snapshots
/// (<see cref="Integrations.GitTrust"/>).
/// </summary>
internal static class AgentTurnGit
{
    /// <summary>Where snapshots live: <c>refs/erikterm/turns/&lt;process&gt;-&lt;pane&gt;/&lt;n&gt;</c>.</summary>
    public const string RefRoot = "refs/erikterm/turns/";

    /// <summary>Snapshots kept per pane: the last turn, the one before, and a few more.</summary>
    public const int Keep = 5;

    /// <summary>Hashing a large untracked file can take a while; past this the snapshot is given up.</summary>
    private const int AddTimeoutMs = 60_000;

    /// <summary>The ref folder of one pane of one erikterm process (pane ids are only unique within a process).</summary>
    public static string PaneRefDir(int processId, int paneId) => $"{RefRoot}{processId}-{paneId}";

    private static GitResult Git(string root, params string[] arguments) => GitTool.Run(root, arguments);

    private static string Text(GitResult r) => Encoding.UTF8.GetString(r.Stdout);

    /// <summary>
    /// A tree of the working tree as it is now, untracked files included and ignored files left out; null when it
    /// couldn't be written. The temporary index starts as a copy of the real one, so unchanged files aren't hashed again.
    /// </summary>
    public static string? WorkTreeTree(string root)
    {
        // This runs on its own at every turn of an agent, and git add hashes each changed file through the repository's filters.
        var read = Integrations.GitTrust.WorkTree(root);
        if (!read.Ok) return null;
        string? scratch = null;
        try
        {
            scratch = ScratchDirectory();
            string temp = Path.Combine(scratch, "index");
            if (IndexPath(root) is { } index && File.Exists(index)) File.Copy(index, temp);
            var environment = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = temp };
            var add = GitTool.Run(root, ["add", "-A", "--ignore-errors", "--", "."], environment, AddTimeoutMs, read.Allow);
            // --ignore-errors: an unreadable file is left out (exit 1) instead of losing the whole snapshot.
            if (add.ExitCode is not (0 or 1)) return null;
            var tree = GitTool.Run(root, ["write-tree"], environment);
            return tree.Ok && tree.Text.Length > 0 ? tree.Text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            TryDeleteDirectory(scratch); // the index and, when git was cut off, its lock file
        }
    }

    /// <summary>
    /// A new folder under the temp directory for one git run's files (the copied index, a list of paths), which only
    /// the user can enter (0700 on Unix; on Windows the user's own temp folder): the temp directory is shared, and
    /// both files name the repository's files.
    /// </summary>
    internal static string ScratchDirectory() => Directory.CreateTempSubdirectory("erikterm-turn-").FullName;

    private static void TryDeleteDirectory(string? directory)
    {
        if (directory is null) return;
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a stray folder in the temp directory does no harm */ }
    }

    private static string? IndexPath(string root)
    {
        var r = Git(root, "rev-parse", "--git-path", "index");
        return r.Ok && r.Text.Length > 0 ? Path.GetFullPath(r.Text, root) : null;
    }

    /// <summary>
    /// Records the working tree of the repository containing <paramref name="cwd"/> as <c>refDir/number</c>; null when
    /// it isn't a repository or git failed. <paramref name="previous"/>: the pane's last snapshot; when nothing changed
    /// since, it is returned again instead of a new ref.
    /// </summary>
    public static TurnSnapshot? Take(string cwd, string refDir, int number, TurnSnapshot? previous = null)
    {
        if (GitTool.TopLevel(cwd) is not { } root) return null;
        if (WorkTreeTree(root) is not { } tree) return null;
        if (previous is not null && previous.Root == root && previous.Tree == tree) return previous;
        string name = $"{refDir}/{number}";
        if (!Git(root, "update-ref", "--no-deref", name, tree).Ok) return null;
        return new TurnSnapshot(root, tree, name, DateTime.Now);
    }

    /// <summary>
    /// The files that differ between <paramref name="fromTree"/> and the working tree now, untracked files included,
    /// with line counts. No rename detection: each path is restored or deleted on its own by <see cref="Undo"/>.
    /// Null when git failed.
    /// </summary>
    public static List<ReviewFile>? Changes(string root, string fromTree)
    {
        if (WorkTreeTree(root) is not { } now) return null;
        string[] common = ["diff-tree", "-r", "--no-renames", "--no-ext-diff", "--no-textconv", "--no-color", "-z"];
        var status = Git(root, [.. common, "--name-status", fromTree, now, "--"]);
        if (!status.Ok) return null;
        var counts = Git(root, [.. common, "--numstat", fromTree, now, "--"]);
        return ReviewParser.WithCounts(ReviewParser.NameStatus(Text(status)), ReviewParser.Numstat(Text(counts)));
    }

    /// <summary>
    /// Puts <paramref name="files"/> back the way <paramref name="tree"/> has them: a file the turn added is deleted,
    /// any other is written from the snapshot. Only the working tree changes (<c>git restore --worktree</c>): the index,
    /// branches and commits are left alone, and nothing is forced.
    /// </summary>
    public static TurnUndoResult Undo(string root, string tree, IReadOnlyList<ReviewFile> files)
    {
        int deleted = 0;
        var errors = new List<string>();
        foreach (string path in files.Where(f => f.Change == ReviewChange.Added).Select(f => f.Path))
            deleted += DeleteAdded(root, path, errors) ? 1 : 0;

        var restore = files.Where(f => f.Change != ReviewChange.Added).Select(f => f.Path).ToList();
        int restored = restore.Count > 0 ? Restore(root, tree, restore, errors) : 0;
        return new TurnUndoResult(restored, deleted, errors.Count == 0 ? null : string.Join("; ", errors));
    }

    /// <summary>Deletes a file the turn added; false (with the reason in <paramref name="errors"/>) when it stays.</summary>
    private static bool DeleteAdded(string root, string path, List<string> errors)
    {
        string full = Path.GetFullPath(Path.Combine(root, path));
        string inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(inside, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            errors.Add($"{path} is outside the repository; left as it is"); // never delete outside the work tree
            return false;
        }
        try
        {
            var info = new FileInfo(full);
            if (info.Exists || info.LinkTarget is not null)
            {
                info.Delete();
                return true;
            }
            if (Directory.Exists(full)) errors.Add($"{path} is a folder now; left as it is");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{path}: {ex.Message}");
        }
        return false;
    }

    /// <summary>Writes <paramref name="paths"/> back from <paramref name="tree"/>; returns how many (all or none).</summary>
    private static int Restore(string root, string tree, List<string> paths, List<string> errors)
    {
        string? scratch = null;
        try
        {
            scratch = ScratchDirectory();
            string list = Path.Combine(scratch, "paths");
            File.WriteAllText(list, string.Join('\0', paths) + "\0", new UTF8Encoding(false));
            // Undo is what the user asked for: the files come back as a checkout would write them, with the repository's filters and hooks.
            var r = GitTool.Run(root, ["--literal-pathspecs", "restore", "--source=" + tree, "--worktree", "--pathspec-from-file=" + list, "--pathspec-file-nul"],
                allow: Integrations.GitPermissions.UserAsked);
            if (r.Ok) return paths.Count;
            errors.Add(FirstLine(r.Stderr) ?? "git restore failed");
        }
        catch (IOException ex) { errors.Add(ex.Message); }
        finally { TryDeleteDirectory(scratch); }
        return 0;
    }

    /// <summary>The snapshot refs under <paramref name="refDir"/> (or under every pane's folder when it is <see cref="RefRoot"/>).</summary>
    public static List<string> Refs(string root, string refDir)
    {
        string prefix = refDir.EndsWith('/') ? refDir : refDir + "/";
        var r = Git(root, "for-each-ref", "--format=%(refname)", prefix);
        return r.Ok ? [.. Text(r).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];
    }

    /// <summary>Deletes the pane's refs that aren't in <paramref name="keep"/> (all of them when it's empty).</summary>
    public static void Prune(string root, string refDir, IReadOnlyCollection<string> keep)
    {
        foreach (string name in Refs(root, refDir).Where(n => !keep.Contains(n)))
            Git(root, "update-ref", "--no-deref", "-d", name);
    }

    /// <summary>
    /// Deletes the refs of erikterm processes that are gone (one that crashed or was killed couldn't clean up after
    /// itself). Another running process's refs, and this one's, stay.
    /// </summary>
    public static void PruneOrphans(string root, int processId)
    {
        foreach (string name in Refs(root, RefRoot))
        {
            if (OwnerProcess(name) is not { } pid || pid == processId || IsRunning(pid)) continue;
            Git(root, "update-ref", "--no-deref", "-d", name);
        }
    }

    /// <summary>The process id in <c>refs/erikterm/turns/&lt;pid&gt;-&lt;pane&gt;/&lt;n&gt;</c>, or null for a name that isn't one of ours.</summary>
    public static int? OwnerProcess(string refName)
    {
        if (!refName.StartsWith(RefRoot, StringComparison.Ordinal)) return null;
        string rest = refName[RefRoot.Length..];
        int dash = rest.IndexOf('-');
        return dash > 0 && int.TryParse(rest.AsSpan(0, dash), out int pid) ? pid : null;
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? FirstLine(string text)
    {
        int newline = text.IndexOf('\n');
        string line = (newline < 0 ? text : text[..newline]).Trim();
        return line.Length > 0 ? line : null;
    }
}
