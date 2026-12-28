using System.Diagnostics;
using ErikTerm.App.Automations;
using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>
/// A program a repository's configuration names, for the tests that check erikterm's own git never starts one: it only
/// creates a marker file. <see cref="Ran"/> says whether git started it.
/// </summary>
internal sealed class GitTrap : IDisposable
{
    private readonly string _marker = Path.Combine(Path.GetTempPath(), "ettrap" + Guid.NewGuid().ToString("N")[..12]);

    public bool Ran => File.Exists(_marker);

    /// <summary>A shell command that leaves the marker (and passes its input on, as a filter must).</summary>
    public string Command => $"touch '{_marker}'; cat";

    /// <summary>The same as an executable script in <paramref name="path"/> (a hook, a signature checker).</summary>
    public void WriteScript(string path, int exitCode = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"#!/bin/sh\ntouch '{_marker}'\nexit {exitCode}\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Reset() => File.Delete(_marker);

    public void Dispose() => File.Delete(_marker);

    /// <summary>git as someone typing it would run it, without the user's own configuration: shows that the trap is live.</summary>
    public static string Plain(string directory, params string[] arguments)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory, UseShellExecute = false };
        psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        foreach (string a in arguments) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    /// <summary>Makes the work tree look just extracted: every file's time differs from what the index recorded, so git reads each again.</summary>
    public static void Extracted(TempRepo repo, int year = 2001)
    {
        foreach (string file in Directory.EnumerateFiles(repo.Dir))
            File.SetLastWriteTimeUtc(file, new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }
}

/// <summary>The options and environment every git that erikterm starts gets, wherever it is started from.</summary>
public class GitHardeningTests
{
    private static readonly string[] Always = ["-c", "safe.bareRepository=explicit", "-c", "core.fsmonitor=", "-c", "log.showSignature=false"];

    [Test]
    public async Task By_default_no_hook_runs_and_submodules_are_not_entered()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.None, windows: false);

        // Assert
        string[] noHooks = [.. GitHardening.HookEvents.SelectMany(e => new[] { "-c", $"hook.{e}.enabled=false" })];
        await Assert.That(options).IsEquivalentTo([.. Always, "-c", "core.hooksPath=/dev/null", "-c", "merge.renormalize=false", .. noHooks, "-c", "diff.ignoreSubmodules=dirty"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task On_windows_the_hooks_path_is_the_null_device()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.None, GitHardening.HooksPath(windows: true, ownEmptyFolder: null));

        // Assert
        await Assert.That(options).Contains("core.hooksPath=NUL");
    }

    [Test]
    public async Task A_command_the_user_asked_for_keeps_their_hooks_but_not_the_rest()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.UserAsked, windows: false);

        // Assert
        await Assert.That(options).IsEquivalentTo(Always, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("git", true)]
    [Arguments("/usr/bin/git", true)]
    [Arguments(@"C:\Program Files\Git\cmd\git.exe", true)]
    [Arguments("gh", false)]
    [Arguments("/opt/git-lfs", false)]
    [Arguments("legit", false)]
    public async Task Git_is_recognised_by_name_or_path(string program, bool expected)
    {
        // Arrange
        // Act
        bool git = GitHardening.IsGit(program);

        // Assert
        await Assert.That(git).IsEqualTo(expected);
    }

    [Test]
    public async Task ToolRunner_puts_the_options_before_what_the_call_site_passes()
    {
        // Arrange
        string[] argv = ["git", "-C", "/repo", "status", "--porcelain=v2"];

        // Act
        var psi = ToolRunner.QuietStartInfo("/usr/bin/git", argv, null, optionalLocks: false, GitPermissions.None, windows: false);

        // Assert
        var expected = new List<string>(GitHardening.Options(GitPermissions.None, windows: false)) { "-C", "/repo", "status", "--ignore-submodules=dirty", "--porcelain=v2" };
        await Assert.That(psi.ArgumentList).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(psi.Environment["GIT_NO_LAZY_FETCH"]).IsEqualTo("1");
    }

    [Test]
    public async Task ToolRunner_leaves_lazy_fetch_alone_for_a_command_the_user_asked_for()
    {
        // Arrange
        string[] argv = ["git", "-C", "/repo", "worktree", "add", "../wt"];

        // Act
        var psi = ToolRunner.QuietStartInfo("/usr/bin/git", argv, null, optionalLocks: false, GitPermissions.UserAsked, windows: false);

        // Assert
        await Assert.That(psi.ArgumentList).DoesNotContain("core.hooksPath=/dev/null");
        await Assert.That(psi.Environment.ContainsKey("GIT_NO_LAZY_FETCH")).IsEqualTo(Environment.GetEnvironmentVariable("GIT_NO_LAZY_FETCH") is not null);
    }

    [Test]
    public async Task ToolRunner_changes_nothing_for_another_program()
    {
        // Arrange
        string[] argv = ["gh", "pr", "view"];

        // Act
        var psi = ToolRunner.QuietStartInfo("/usr/bin/gh", argv, null, optionalLocks: false, GitPermissions.None, windows: false);

        // Assert
        await Assert.That(psi.ArgumentList).IsEquivalentTo(new[] { "pr", "view" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task GitTool_gets_the_same_options_and_environment()
    {
        // Arrange
        using var path = new PromptTempDir();
        string git = path.File(OperatingSystem.IsWindows() ? "git.exe" : "git", "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // Act
        var psi = GitTool.StartInfo(null, ["rev-parse", "--show-toplevel"], null, path.Path, OperatingSystem.IsWindows())!;

        // Assert
        var expected = new List<string>(GitHardening.Options(GitPermissions.None, OperatingSystem.IsWindows())) { "rev-parse", "--show-toplevel" };
        await Assert.That(psi.ArgumentList).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(psi.Environment["GIT_NO_LAZY_FETCH"]).IsEqualTo("1");
    }

    [Test]
    public async Task The_automatic_git_log_calls_never_check_signatures()
    {
        // Arrange
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ErikTerm.App"));
        string[] files = ["Integrations/Ci/AzureDevOpsCi.cs", "Integrations/WorktreeManagerGit.cs", "Compare/ReviewTool.cs"];

        // Act
        var logCalls = files.SelectMany(f => File.ReadLines(Path.Combine(root, f))).Where(l => l.Contains("\"log\",", StringComparison.Ordinal)).ToList();

        // Assert
        await Assert.That(logCalls.Count).IsEqualTo(3);
        await Assert.That(logCalls.All(l => l.Contains("\"--no-show-signature\"", StringComparison.Ordinal))).IsTrue();
    }
}

/// <summary><see cref="GitHardening.GitDir"/>: which bare repository erikterm names to git, and which it leaves refused.</summary>
public class GitHardeningBareRepositoryTests
{
    /// <summary>A bare repository with one commit on main, made from a throwaway clone source.</summary>
    private static string Bare(PromptTempDir tmp, string name)
    {
        using var seed = new TempRepo();
        seed.Write("a.txt", "one\n");
        seed.CommitAll("init");
        string bare = Path.Combine(tmp.Path, name);
        GitTrap.Plain(tmp.Path, "clone", "-q", "--bare", seed.Dir, bare);
        return bare;
    }

    [Test]
    public async Task A_bare_repository_on_its_own_is_named_to_git()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string bare = Bare(tmp, "repo.git");

        // Act
        string[] gitDir = GitHardening.GitDir(bare);

        // Assert
        await Assert.That(gitDir).IsEquivalentTo(new[] { "--git-dir=" + bare });
    }

    [Test]
    public async Task A_git_directory_inside_a_checkout_is_not()
    {
        // Arrange: what a clone can deliver, a tracked folder that looks like a git directory
        using var outer = new TempRepo();
        string embedded = Path.Combine(outer.Dir, "vendor", "cache");
        Directory.CreateDirectory(Path.Combine(embedded, "objects"));
        Directory.CreateDirectory(Path.Combine(embedded, "refs"));
        File.WriteAllText(Path.Combine(embedded, "HEAD"), "ref: refs/heads/main\n");

        // Act
        string[] embeddedDir = GitHardening.GitDir(embedded), ownGitDir = GitHardening.GitDir(Path.Combine(outer.Dir, ".git")), checkout = GitHardening.GitDir(outer.Dir);

        // Assert
        await Assert.That(embeddedDir).IsEmpty();
        await Assert.That(ownGitDir).IsEmpty();
        await Assert.That(checkout).IsEmpty();
    }

    [Test]
    public async Task The_worktree_overlay_still_works_in_a_bare_repository_and_from_its_worktrees()
    {
        // Arrange: the "bare repository plus worktrees" layout
        using var tmp = new PromptTempDir();
        string bare = Bare(tmp, "repo.git"), first = Path.Combine(tmp.Path, "wt-main"), second = Path.Combine(tmp.Path, "wt-feature");
        GitTrap.Plain(bare, "worktree", "add", "-q", first, "main");

        // Act
        var fromBare = WorktreeGit.Probe(bare, out string? bareError);
        var fromWorktree = WorktreeGit.Probe(first, out string? worktreeError);
        string? created = WorktreeGit.Create(new WorktreeRequest("feature", second, "main", new WorktreeAgent("shell", "Shell", "sh", [], []), "", [], null, bare));
        var inventory = WorktreeManagerGit.Inventory(first, out string? inventoryError);

        // Assert
        await Assert.That(bareError).IsNull();
        await Assert.That(worktreeError).IsNull();
        // The same folder, with links followed: on macOS the temp folder is under /var, a link to /private/var, and git
        // names the bare repository by its real path from a worktree.
        await Assert.That(PromptPaths.RealPath(fromWorktree!.MainRoot)).IsEqualTo(PromptPaths.RealPath(fromBare!.MainRoot));
        await Assert.That(fromWorktree.Branches).Contains("main");
        await Assert.That(created).IsNull();
        await Assert.That(File.Exists(Path.Combine(second, "a.txt"))).IsTrue();
        await Assert.That(inventoryError).IsNull();
        await Assert.That(inventory!.Entries.Count).IsEqualTo(3);
        await Assert.That(inventory.TargetOid).IsNotNull();
    }

    [Test]
    public async Task A_linked_worktree_of_a_normal_repository_shows_its_full_status()
    {
        // Arrange
        using var repo = new TempRepo();
        repo.Write("a.txt", "one\n");
        repo.CommitAll("init");
        string linked = Path.Combine(Path.GetTempPath(), "etwt" + Guid.NewGuid().ToString("N")[..10]);
        repo.Git("worktree", "add", "-q", "-b", "feature", linked);
        try
        {
            File.WriteAllText(Path.Combine(linked, "new.txt"), "x\n");

            // Act
            var pill = WindowGit.RunGit(linked, remotes: true);
            var prompt = PromptGit.Run(GitHead.Find(linked)!, 5000);

            // Assert
            await Assert.That(pill.Status!.Branch).IsEqualTo("feature");
            await Assert.That(pill.Status.Untracked).IsEqualTo(1);
            await Assert.That(pill.Status.Limited).IsNull();
            await Assert.That(prompt!.Status!.Working.Untracked).IsEqualTo(1);
        }
        finally
        {
            repo.Git("worktree", "remove", "--force", linked);
        }
    }
}

/// <summary>
/// Real git against throwaway repositories that are set up to start a program (<see cref="GitTrap"/>) through their own
/// configuration: erikterm's git calls must not start it. Each test then runs plain git once, to show the trap was live.
/// </summary>
[RunOn(OS.Linux | OS.MacOS)] // the traps are shell commands
public class GitHardeningTrapTests
{
    private static TempRepo Committed()
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "hello\n");
        repo.CommitAll("init");
        return repo;
    }

    [Test]
    public async Task The_prompt_writes_the_index_back_without_running_the_post_index_change_hook()
    {
        // Arrange
        using var repo = Committed();
        using var trap = new GitTrap();
        trap.WriteScript(Path.Combine(repo.Dir, ".git", "hooks", "post-index-change"));
        repo.Git("config", "core.hooksPath", Path.Combine(repo.Dir, ".git", "hooks")); // whatever hooks folder the machine's own git configuration names
        GitTrap.Extracted(repo);
        var indexBefore = File.GetLastWriteTimeUtc(Path.Combine(repo.Dir, ".git", "index"));

        // Act
        var info = PromptGit.Run(GitHead.Find(repo.Dir)!, 5000);
        bool ranForErikterm = trap.Ran;
        var indexAfter = File.GetLastWriteTimeUtc(Path.Combine(repo.Dir, ".git", "index"));
        GitTrap.Extracted(repo, year: 2002); // other times again, so that plain git has an index to refresh too
        GitTrap.Plain(repo.Dir, "status");

        // Assert
        await Assert.That(info!.Status).IsNotNull();
        await Assert.That(indexAfter).IsNotEqualTo(indexBefore); // the refreshed index is still written, which keeps the next prompt fast
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task A_hooks_path_in_the_repository_s_configuration_is_not_used_either()
    {
        // Arrange
        using var repo = Committed();
        using var trap = new GitTrap();
        trap.WriteScript(Path.Combine(repo.Dir, ".hooks", "post-index-change"));
        repo.Git("config", "core.hooksPath", ".hooks");
        GitTrap.Extracted(repo);

        // Act
        var info = PromptGit.Run(GitHead.Find(repo.Dir)!, 5000);

        // Assert
        await Assert.That(info!.Status).IsNotNull();
        await Assert.That(trap.Ran).IsFalse();
    }

    [Test]
    public async Task The_conflict_poll_does_not_run_the_repository_s_fsmonitor_program()
    {
        // Arrange
        using var repo = Committed();
        using var trap = new GitTrap();
        string monitor = Path.Combine(repo.Dir, ".git", "fsmon.sh");
        trap.WriteScript(monitor, exitCode: 1);
        repo.Git("config", "core.fsmonitor", monitor);
        File.WriteAllText(Path.Combine(repo.Dir, ".git", "MERGE_HEAD"), repo.Git("rev-parse", "HEAD"));
        GitTrap.Extracted(repo);

        // Act
        var operation = WorktreeManagerGit.OperationOf(repo.Dir);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "-c", "diff.autoRefreshIndex=false", "diff", "--name-only", "--diff-filter=U", "-z");

        // Assert
        await Assert.That(operation).IsEqualTo(GitOperationKind.Merge);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task The_pill_does_not_take_a_git_directory_inside_a_checkout_for_the_repository()
    {
        // Arrange: a folder of the checkout that is itself a git directory, with a work tree and a filter of its own
        using var outer = Committed();
        using var inner = Committed();
        using var trap = new GitTrap();
        string embedded = Path.Combine(outer.Dir, "vendor", "cache"), work = Path.Combine(outer.Dir, "vendor", "wt");
        Directory.CreateDirectory(work);
        Directory.Move(Path.Combine(inner.Dir, ".git"), embedded);
        File.WriteAllText(Path.Combine(work, "a.txt"), "hello\n");
        File.WriteAllText(Path.Combine(work, ".gitattributes"), "* filter=evil\n");
        GitTrap.Plain(embedded, "config", "-f", "config", "core.bare", "false");
        GitTrap.Plain(embedded, "config", "-f", "config", "core.worktree", "../wt");
        GitTrap.Plain(embedded, "config", "-f", "config", "filter.evil.clean", trap.Command);

        // Act
        var pill = WindowGit.RunGit(embedded, remotes: false);
        var direct = ToolRunner.Run(["git", "-C", embedded, "status", "--porcelain=v2", "--branch"], null, 5000);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(embedded, "status", "--porcelain=v2", "--branch");

        // Assert: the pill shows the checkout the folder is in, and a git started in the folder refuses it
        await Assert.That(pill.Status!.Branch).IsEqualTo("main");
        await Assert.That(direct.Ok).IsFalse();
        await Assert.That(direct.Stderr).Contains("safe.bareRepository");
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task The_prompt_s_diff_does_not_fetch_an_object_a_partial_clone_left_out()
    {
        // Arrange: a "partial clone" whose remote names a program, with the committed version of a.txt missing
        if (GitVersion() < new Version(2, 45)) { Skip.Test("GIT_NO_LAZY_FETCH needs git 2.45"); return; }
        using var repo = Committed();
        using var trap = new GitTrap();
        string blob = repo.Git("rev-parse", "HEAD:a.txt").Trim();
        string loose = Path.Combine(repo.Dir, ".git", "objects", blob[..2], blob[2..]);
        File.SetAttributes(loose, FileAttributes.Normal);
        File.Delete(loose);
        repo.Git("config", "extensions.partialClone", "origin");
        repo.Git("config", "remote.origin.promisor", "true");
        repo.Git("config", "remote.origin.url", repo.Dir);
        repo.Git("config", "remote.origin.uploadpack", trap.Command.Replace("; cat", "; false", StringComparison.Ordinal));
        repo.Write("a.txt", "changed\n");

        // Act
        PromptGit.Run(GitHead.Find(repo.Dir)!, 5000);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "diff", "--numstat", "--no-renames", "HEAD");

        // Assert
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task Git_log_does_not_start_the_configured_signature_checker()
    {
        // Arrange: a commit that carries a signature header, and a repository that asks to check signatures with its own program
        using var repo = Committed();
        using var trap = new GitTrap();
        string checker = Path.Combine(repo.Dir, ".git", "gpg.sh");
        trap.WriteScript(checker, exitCode: 1);
        string tree = repo.Git("rev-parse", "HEAD^{tree}").Trim(), parent = repo.Git("rev-parse", "HEAD").Trim();
        string raw = $"tree {tree}\nparent {parent}\nauthor T <t@example.invalid> 1700000000 +0000\ncommitter T <t@example.invalid> 1700000000 +0000\n"
            + "gpgsig -----BEGIN PGP SIGNATURE-----\n \n iQEzBAABCAAdFiEE\n -----END PGP SIGNATURE-----\n\nsigned\n";
        string file = Path.Combine(repo.Dir, ".git", "raw-commit");
        File.WriteAllText(file, raw);
        string signed = repo.Git("hash-object", "-t", "commit", "-w", file).Trim();
        repo.Git("update-ref", "refs/heads/main", signed);
        repo.Git("config", "log.showSignature", "true");
        repo.Git("config", "gpg.program", checker);

        // Act
        var log = ToolRunner.Run(["git", "-C", repo.Dir, "log", "--first-parent", "--format=%s", parent + ".." + signed], null, 5000);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "log", "--first-parent", "--format=%s", parent + ".." + signed);

        // Assert
        await Assert.That(log.Stdout.Trim()).IsEqualTo("signed");
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task An_automation_s_commit_and_push_run_no_hooks_unless_it_asks_for_them()
    {
        // Arrange: a worktree with a change, hooks that would run on commit and on push, and an origin to push to
        using var tmp = new PromptTempDir();
        using var repo = Committed();
        using var trap = new GitTrap();
        string origin = Path.Combine(tmp.Path, "origin.git");
        GitTrap.Plain(tmp.Path, "init", "-q", "--bare", origin);
        repo.Git("remote", "add", "origin", origin);
        repo.Git("switch", "-q", "-c", "auto/deps");
        trap.WriteScript(Path.Combine(repo.Dir, ".git", "hooks", "pre-commit"));
        trap.WriteScript(Path.Combine(repo.Dir, ".git", "hooks", "pre-push"));
        repo.Git("config", "core.hooksPath", Path.Combine(repo.Dir, ".git", "hooks")); // whatever hooks folder the machine's own git configuration names
        repo.Write("a.txt", "edited by the agent\n");

        // Act
        var quiet = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: null);
        bool ranByDefault = trap.Ran;
        repo.Write("a.txt", "edited again\n");
        var withHooks = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump again", "body", draftPr: false, hooks: true, ownHooks: null);

        // Assert
        await Assert.That(quiet.Published).IsEqualTo("pushed");
        await Assert.That(GitTrap.Plain(origin, "log", "--format=%s", "auto/deps")).Contains("deps: bump");
        await Assert.That(ranByDefault).IsFalse();
        await Assert.That(withHooks.Published).IsEqualTo("pushed");
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task The_user_s_own_push_guard_still_stops_an_automation_s_push_while_the_repository_s_hooks_stay_off()
    {
        // Arrange: a hooks folder of the user's own, outside the worktree, whose pre-push refuses; and hooks in the repository
        using var tmp = new PromptTempDir();
        using var repo = Committed();
        using var repositoryHook = new GitTrap();
        using var ownGuard = new GitTrap();
        string origin = Path.Combine(tmp.Path, "origin.git"), own = tmp.Sub("my-hooks");
        GitTrap.Plain(tmp.Path, "init", "-q", "--bare", origin);
        repo.Git("remote", "add", "origin", origin);
        repo.Git("switch", "-q", "-c", "auto/deps");
        ownGuard.WriteScript(Path.Combine(own, "pre-push"), exitCode: 1);
        repositoryHook.WriteScript(Path.Combine(repo.Dir, ".git", "hooks", "pre-commit"));
        repositoryHook.WriteScript(Path.Combine(repo.Dir, ".git", "hooks", "pre-push"));
        repo.Git("config", "core.hooksPath", Path.Combine(repo.Dir, ".git", "hooks")); // the repository tries to put its own folder in place
        repo.Write("a.txt", "edited by the agent\n");

        // Act
        var publish = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: own);

        // Assert: committed, the user's guard ran and refused the push, nothing of the repository's ran
        await Assert.That(publish.Published).IsNull();
        await Assert.That(publish.Error).IsNotNull();
        await Assert.That(ownGuard.Ran).IsTrue();
        await Assert.That(repositoryHook.Ran).IsFalse();
        await Assert.That(repo.Git("log", "--format=%s", "-n", "1").Trim()).IsEqualTo("deps: bump");
        await Assert.That(GitTrap.Plain(origin, "branch", "--list", "auto/deps").Trim()).IsEqualTo("");
    }

    /// <summary>git with a global configuration of the test's own, as <see cref="AutomationGit.UserHooksPath"/> asks it.</summary>
    private static Func<string[], ToolResult> GitWithGlobalConfig(string file) => argv =>
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.Environment["GIT_CONFIG_GLOBAL"] = file;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        foreach (string a in argv.Skip(1)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return new ToolResult(p.ExitCode, output, error, false, null);
    };

    [Test]
    public async Task The_user_s_own_hooks_folder_counts_only_from_their_configuration_and_outside_the_worktree()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var repo = Committed();
        string own = tmp.Sub("my-hooks"), inWorktree = Path.Combine(repo.Dir, ".husky"), inGitDir = Path.Combine(repo.Dir, ".git", "hooks");
        Directory.CreateDirectory(inWorktree);
        Directory.CreateDirectory(inGitDir);
        string Config(string? hooksPath)
        {
            string file = Path.Combine(tmp.Path, Guid.NewGuid().ToString("N")[..8] + ".gitconfig");
            File.WriteAllText(file, hooksPath is null ? "[user]\n\tname = T\n" : $"[core]\n\thooksPath = {hooksPath.Replace("\\", "/")}\n");
            return file;
        }
        repo.Git("config", "core.hooksPath", inWorktree); // the repository's own setting is never the user's

        // Act
        string? outside = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(own)));
        string? notSet = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(null)));
        string? insideWorktree = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(inWorktree)));
        string? insideGitDir = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(inGitDir)));
        string? relative = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(".husky")));
        string? missing = AutomationGit.UserHooksPath(repo.Dir, GitWithGlobalConfig(Config(Path.Combine(tmp.Path, "gone"))));

        // Assert
        await Assert.That(outside).IsEqualTo(own);
        await Assert.That(notSet).IsNull();
        await Assert.That(insideWorktree).IsNull();
        await Assert.That(insideGitDir).IsNull();
        await Assert.That(relative).IsNull();
        await Assert.That(missing).IsNull();
    }

    private static Version GitVersion()
    {
        string[] words = GitTrap.Plain(Path.GetTempPath(), "version").Trim().Split(' ');
        string[] numbers = words.Length >= 3 ? words[2].Split('.') : [];
        return numbers.Length >= 2 && int.TryParse(numbers[0], out int major) && int.TryParse(numbers[1], out int minor) ? new Version(major, minor) : new Version(0, 0);
    }
}
