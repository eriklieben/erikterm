using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>
/// What makes a prompt without a cache sooner done, and that it says the same: the lines added and deleted asked only
/// when they are shown, and the untracked files of a big repository counted beside the status.
/// </summary>
public class PromptGitSpeedTests
{
    private const int Patience = 30_000;
    private const string Edited = "src/a.txt", Commit = "commit";

    private static void Git(string cwd, params string[] arguments)
    {
        var result = ToolRunner.Run(["git", "-C", cwd, "-c", "user.email=t@example.invalid", "-c", "user.name=t", "-c", "commit.gpgsign=false",
            "-c", "protocol.file.allow=always", .. arguments], null, Patience);
        if (!result.Ok) throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {result.Stderr}");
    }

    /// <summary>A repository with two committed folders, an ignore file, and changes and new files of every kind.</summary>
    private static string Busy(PromptTempDir tmp)
    {
        string repo = tmp.Sub("repo");
        Git(repo, "init", "-q", "-b", "main");
        Write(tmp, Edited, "one\n");
        Write(tmp, "src/b.txt", "one\n");
        Write(tmp, "docs/c.txt", "one\n");
        Write(tmp, ".gitignore", "*.log\nout/\n");
        Git(repo, "add", "-A");
        Git(repo, Commit, "-q", "-m", "first");
        Write(tmp, Edited, "two\n");
        File.Delete(Path.Combine(repo, "docs", "c.txt"));
        Write(tmp, "src/staged.txt", "x\n");
        Git(repo, "add", "src/staged.txt");
        Write(tmp, "new.txt", "x\n");
        Write(tmp, "src/näme with space.txt", "x\n");
        Write(tmp, "whole/new/folder/x.txt", "x\n");
        Write(tmp, "whole/new/y.txt", "x\n");
        Write(tmp, "src/debug.log", "x\n");
        Write(tmp, "out/built.txt", "x\n");
        Write(tmp, "only-ignored/z.log", "x\n");
        tmp.Sub("repo", "empty", "deeper");
        return repo;
    }

    private static void Write(PromptTempDir tmp, string path, string content) =>
        tmp.File(Path.Combine(["repo", .. path.Split('/')]), content);

    /// <summary>Changes the busy repository into one git treats in a way of its own.</summary>
    private static void Arrange(string kind, PromptTempDir tmp, string repo)
    {
        switch (kind)
        {
            case "nested repository":
                Git(tmp.Sub("repo", "vendor", "inner"), "init", "-q");
                Write(tmp, "vendor/inner/file.txt", "x\n");
                Git(tmp.Sub("repo", "vendor", "bare-of-files"), "init", "-q");
                break;
            case "conflict":
                Git(repo, "stash", "-q");
                Git(repo, "checkout", "-q", "-b", "other");
                Write(tmp, Edited, "theirs\n");
                Git(repo, Commit, "-q", "-am", "theirs");
                Git(repo, "checkout", "-q", "main");
                Write(tmp, Edited, "ours\n");
                Git(repo, Commit, "-q", "-am", "ours");
                ToolRunner.Run(["git", "-C", repo, "-c", "user.email=t@example.invalid", "-c", "user.name=t", "merge", "-q", "other"], null, Patience);
                break;
            case "submodule":
                string other = tmp.Sub("other");
                Git(other, "init", "-q");
                Git(other, Commit, "-q", "--allow-empty", "-m", "first");
                Git(repo, "submodule", "--quiet", "add", other, "sub");
                Write(tmp, "sub/untracked.txt", "x\n");
                break;
            case "sparse checkout":
                Git(repo, "stash", "-q");
                Git(repo, "sparse-checkout", "set", "src");
                Write(tmp, "docs/new.txt", "x\n");
                break;
            case "own ignore file":
                Write(tmp, ".git/info/exclude", "new.txt\n");
                break;
            case "removed from the index":
                Git(repo, "rm", "-q", "--cached", "src/b.txt");
                break;
        }
    }

    // ---- The untracked files counted apart ------------------------------------------------------------------------------

    [Test]
    [Arguments("as it is")]
    [Arguments("nested repository")]
    [Arguments("conflict")]
    [Arguments("submodule")]
    [Arguments("sparse checkout")]
    [Arguments("own ignore file")]
    [Arguments("removed from the index")]
    [NotInParallel(Isolation.Processes)]
    public async Task Untracked_files_counted_apart_give_what_status_says(string kind)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Busy(tmp);
        Arrange(kind, tmp, repo);
        var head = GitHead.Find(repo)!;

        // Act
        bool apart = GitUntracked.MayCountApart(head, Patience);
        var together = PromptGit.Run(head, Patience);
        var beside = PromptGit.Run(head, Patience, soon: true, bigIndex: 0);

        // Assert
        await Assert.That(apart).IsTrue();
        await Assert.That(together!.Status!.Working.Untracked).IsGreaterThan(0);
        await Assert.That(beside).IsEqualTo(together);
    }

    [Test]
    [Arguments("status.showUntrackedFiles", "no", 0)]
    [Arguments("status.showUntrackedFiles", "all", 4)]
    [Arguments("core.untrackedCache", "true", 3)]
    [Arguments("feature.manyFiles", "true", 3)]
    [NotInParallel(Isolation.Processes)]
    public async Task A_setting_about_untracked_files_leaves_them_to_status(string setting, string value, int untracked)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Busy(tmp);
        Git(repo, "config", setting, value);
        var head = GitHead.Find(repo)!;

        // Act
        bool apart = GitUntracked.MayCountApart(head, Patience);
        var info = GitTrust.WorkTree(head).Ok ? PromptGit.Run(head, Patience, soon: true, bigIndex: 0) : null;

        // Assert
        await Assert.That(apart).IsFalse();
        await Assert.That(info?.Status?.Working.Untracked ?? untracked).IsEqualTo(untracked); // a setting that needs trust shows the branch only
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task An_index_that_keeps_a_cache_of_untracked_files_leaves_them_to_status()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Busy(tmp);
        Git(repo, "update-index", "--force-untracked-cache");
        Git(repo, "status");
        var head = GitHead.Find(repo)!;

        // Act
        bool apart = GitUntracked.MayCountApart(head, Patience);

        // Assert
        await Assert.That(apart).IsFalse();
    }

    [Test]
    public async Task A_repository_is_big_by_the_size_of_its_index()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("repo", ".git", "HEAD"), "ref: refs/heads/main\n");
        var head = GitHead.Find(tmp.Sub("repo"))!;

        // Act
        bool without = GitUntracked.IsBig(head);
        tmp.File(Path.Combine("repo", ".git", "index"), new string('x', (int)GitUntracked.BigIndexBytes - 1));
        bool small = GitUntracked.IsBig(head);
        tmp.File(Path.Combine("repo", ".git", "index"), new string('x', (int)GitUntracked.BigIndexBytes));
        bool big = GitUntracked.IsBig(head);

        // Assert
        await Assert.That((without, small, big)).IsEqualTo((false, false, true));
    }

    // ---- Only what is shown ---------------------------------------------------------------------------------------------

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task What_is_not_asked_for_stays_out_and_the_status_is_the_same()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repo = Busy(tmp);
        var head = GitHead.Find(repo)!;

        // Act
        var all = PromptGit.Run(head, Patience)!;
        var status = PromptGit.Run(head, Patience, lines: false)!;

        // Assert
        await Assert.That((all.Added, all.Deleted)).IsEqualTo((2, 2));
        await Assert.That((status.Added, status.Deleted)).IsEqualTo((0, 0));
        await Assert.That(status.Status).IsEqualTo(all.Status);
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task Outside_erikterm_the_status_is_the_same_with_and_without_the_lines()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = GitHead.Find(Busy(tmp))!;

        // Act
        var with = new LocalGitSource(Patience).Get(head)!;
        var without = new LocalGitSource(Patience, lines: false).Get(head)!;

        // Assert
        await Assert.That(without).IsEqualTo(with with { Added = 0, Deleted = 0, LinesCounted = false });
        await Assert.That((with.Added, with.Status!.Working.Untracked)).IsEqualTo((2, 3));
    }
}
