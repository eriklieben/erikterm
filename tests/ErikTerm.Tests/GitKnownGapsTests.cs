using ErikTerm.App.Agents;
using ErikTerm.App.Automations;
using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>What the git on this machine can do, for tests whose outcome depends on it.</summary>
internal static class GitUnderTest
{
    private static readonly Lazy<string> Version = new(() => ToolRunner.Run(["git", "version"], null, 10_000).Stdout);

    /// <summary>Hooks can be named in the configuration (<c>hook.NAME.command</c>): git 2.54 and later.</summary>
    public static bool HasConfigHooks => AtLeast(2, 54);

    /// <summary>
    /// Such hooks don't run under erikterm's options: a git with the switch per event (<c>hook.EVENT.enabled</c>, 2.55
    /// and later), or one without such hooks. Not 2.54, which has the hooks and not the switch, nor 2.53 (builds on
    /// the way to 2.54 carry that number).
    /// </summary>
    public static bool ConfigHooksStayOff => !AtLeast(2, 53) || AtLeast(2, 55);

    private static bool AtLeast(int major, int minor)
    {
        string[] words = Version.Value.Trim().Split(' ');
        string[] parts = (words.Length >= 3 ? words[2] : "").Split('.');
        return parts.Length >= 2 && int.TryParse(parts[0], out int ma) && int.TryParse(parts[1], out int mi) && (ma > major || (ma == major && mi >= minor));
    }
}

/// <summary>The rules of <see cref="GitHardening"/> and <see cref="GitTrust"/> that close further ways a repository's configuration names a program.</summary>
public class GitKnownGapsRuleTests
{
    [Test]
    public async Task By_default_every_hook_event_is_switched_off_and_a_merge_passes_no_file_through_a_filter()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.None, windows: false);

        // Assert
        await Assert.That(GitHardening.HookEvents.Length).IsEqualTo(29);
        foreach (string hookEvent in (string[])["post-index-change", "reference-transaction", "post-commit", "post-checkout", "pre-auto-gc", "pre-push", "prepare-commit-msg"])
            await Assert.That(options).Contains($"hook.{hookEvent}.enabled=false");
        await Assert.That(options.Count(o => o.StartsWith("hook.", StringComparison.Ordinal))).IsEqualTo(29);
        await Assert.That(options).Contains("merge.renormalize=false");
        await Assert.That(options).Contains("core.hooksPath=/dev/null");
    }

    [Test]
    public async Task A_command_the_user_asked_for_keeps_every_hook_and_its_merge_settings()
    {
        // Arrange
        // Act
        var asked = GitHardening.Options(GitPermissions.UserAsked, windows: false);
        var repositoryHooks = GitHardening.Options(GitPermissions.Hooks, windows: false);

        // Assert
        await Assert.That(asked.Any(o => o.StartsWith("hook.", StringComparison.Ordinal) || o.StartsWith("merge.", StringComparison.Ordinal))).IsFalse();
        await Assert.That(repositoryHooks.Any(o => o.StartsWith("hook.", StringComparison.Ordinal) || o.StartsWith("core.hooksPath", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task With_the_user_s_own_hooks_no_event_is_switched_off_and_the_hooks_folder_is_the_call_site_s_to_name()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.OwnHooks, windows: false);

        // Assert
        await Assert.That(options.Any(o => o.StartsWith("hook.", StringComparison.Ordinal))).IsFalse();
        await Assert.That(options).Contains("core.hooksPath=/dev/null"); // the call site's own -c comes later, and the later one counts
        await Assert.That(options).Contains("merge.renormalize=false");
    }

    [Test]
    [Arguments(false, null, "/dev/null")]
    [Arguments(false, "/somewhere/empty", "/dev/null")]
    [Arguments(true, null, "NUL")]
    [Arguments(true, @"C:\Users\u\AppData\Local\erikterm\no-git-hooks", @"C:\Users\u\AppData\Local\erikterm\no-git-hooks")]
    public async Task No_hooks_folder_is_the_null_device_or_on_windows_an_empty_folder_of_erikterm_s_own(bool windows, string? ownEmptyFolder, string expected)
    {
        // Arrange
        // Act
        string path = GitHardening.HooksPath(windows, ownEmptyFolder);

        // Assert
        await Assert.That(path).IsEqualTo(expected);
    }

    [Test]
    public async Task The_empty_folder_is_made_under_the_user_s_own_data_folder_and_only_counts_while_it_is_empty()
    {
        // Arrange
        using var tmp = new PromptTempDir();

        // Act
        string? made = GitHardening.OwnEmptyFolder(tmp.Path);
        bool exists = made is not null && Directory.Exists(made);
        File.WriteAllText(Path.Combine(made!, "post-index-change"), "");
        string? withSomethingInIt = GitHardening.OwnEmptyFolder(tmp.Path);
        string? notAFullPath = GitHardening.OwnEmptyFolder("relative");

        // Assert
        await Assert.That(made).IsEqualTo(Path.Combine(tmp.Path, "erikterm", "no-git-hooks"));
        await Assert.That(exists).IsTrue();
        await Assert.That(withSomethingInIt).IsNull();
        await Assert.That(notAFullPath).IsNull();
        await Assert.That(Directory.Exists("relative")).IsFalse();
    }

    [Test]
    [RunOn(OS.Windows)]
    public async Task On_windows_the_hooks_path_git_gets_is_a_full_path_to_an_empty_folder()
    {
        // Arrange
        // Act
        var options = GitHardening.Options(GitPermissions.None, windows: true);
        string value = options.Single(o => o.StartsWith("core.hooksPath=", StringComparison.Ordinal))["core.hooksPath=".Length..];

        // Assert
        await Assert.That(Path.IsPathFullyQualified(value)).IsTrue();
        await Assert.That(Directory.Exists(value)).IsTrue();
        await Assert.That(Directory.EnumerateFileSystemEntries(value).Any()).IsFalse();
    }

    [Test]
    [Arguments(new[] { "-C", "/repo", "status", "--porcelain=v2" }, new[] { "-C", "/repo", "status", "--ignore-submodules=dirty", "--porcelain=v2" })]
    [Arguments(new[] { "-C", "/repo", "-c", "diff.renames=false", "diff", "--numstat", "HEAD" }, new[] { "-C", "/repo", "-c", "diff.renames=false", "diff", "--ignore-submodules=dirty", "--numstat", "HEAD" })]
    [Arguments(new[] { "--git-dir=/repo.git", "--no-pager", "diff-index", "HEAD" }, new[] { "--git-dir=/repo.git", "--no-pager", "diff-index", "--ignore-submodules=dirty", "HEAD" })]
    [Arguments(new[] { "--git-dir", "status", "diff-files" }, new[] { "--git-dir", "status", "diff-files", "--ignore-submodules=dirty" })]
    [Arguments(new[] { "status" }, new[] { "status", "--ignore-submodules=dirty" })]
    public async Task Status_and_diff_get_the_submodule_argument_right_after_the_command(string[] arguments, string[] expected)
    {
        // Arrange
        // Act
        var result = GitHardening.Arguments(arguments, GitPermissions.None);

        // Assert
        await Assert.That(result).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("-C status rev-parse HEAD")] // a folder named status
    [Arguments("--literal-pathspecs add -- diff")] // a file named diff
    [Arguments("-C /repo log --format=%s status")]
    [Arguments("-C /repo diff-tree -r a b")] // two trees: no work tree to look into
    [Arguments("-C /repo")]
    public async Task Any_other_command_is_left_as_it_is(string commandLine)
    {
        // Arrange
        string[] arguments = commandLine.Split(' ');

        // Act
        var result = GitHardening.Arguments(arguments, GitPermissions.None);

        // Assert
        await Assert.That(result).IsEquivalentTo(arguments, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_trusted_folder_s_status_keeps_its_submodules_and_both_runners_add_the_argument_otherwise()
    {
        // Arrange
        using var path = new PromptTempDir();
        string git = path.File(OperatingSystem.IsWindows() ? "git.exe" : "git", "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        string[] status = ["-C", "/repo", "status", "--porcelain=v2"];

        // Act
        var trusted = GitHardening.Arguments(status, GitPermissions.Submodules);
        var runner = ToolRunner.QuietStartInfo("/usr/bin/git", ["git", .. status], null, optionalLocks: false, GitPermissions.None, windows: false);
        var tool = GitTool.StartInfo(null, ["diff", "--name-only"], null, path.Path, OperatingSystem.IsWindows())!;

        // Assert
        await Assert.That(trusted).IsEquivalentTo(status, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(runner.ArgumentList.SkipWhile(a => a != "status")).IsEquivalentTo(new[] { "status", "--ignore-submodules=dirty", "--porcelain=v2" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(tool.ArgumentList.SkipWhile(a => a != "diff")).IsEquivalentTo(new[] { "diff", "--ignore-submodules=dirty", "--name-only" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Config_output_names_a_smudge_filter_a_hook_and_what_git_lfs_is_told_to_run()
    {
        // Arrange: key LF value NUL, as git config -z prints it
        string smudge = "filter.lfs.smudge\ngit-lfs smudge -- %f\0filter.unpack.smudge\n./tools/unpack\0";
        string hook = "hook.lint.command\n./tools/lint\0hook.lint.event\npre-commit\0";
        string lfs = "filter.lfs.clean\ngit-lfs clean -- %f\0lfs.repositoryformatversion\n0\0lfs.extension.pack.priority\n0\0lfs.extension.pack.clean\n./tools/pack %f\0";
        static string[] NotPlain(string output) => [.. GitTrust.Listed(output).Where(setting => !GitConfigAllowList.IsPlain(setting)).Select(setting => setting.Key)];

        // Act
        string[] fromSmudge = NotPlain(smudge), fromHook = NotPlain(hook), fromLfs = NotPlain(lfs);

        // Assert
        await Assert.That(fromSmudge).IsEquivalentTo(new[] { "filter.unpack.smudge" });
        await Assert.That(fromHook).IsEquivalentTo(new[] { "hook.lint.command", "hook.lint.event" });
        await Assert.That(fromLfs).IsEquivalentTo(new[] { "lfs.extension.pack.priority", "lfs.extension.pack.clean" });
    }

    [Test]
    [Arguments("lfs.extension.pack.clean", "./pack %f", false)]
    [Arguments("lfs.extension.pack.smudge", "cat", false)]
    [Arguments("lfs.Extension.Pack.clean", "./pack %f", false)] // git-lfs reads its keys without regard to case
    [Arguments("lfs.extension.pack.priority", "0", false)]
    [Arguments("lfs.customtransfer.s3.path", "/opt/agent", false)]
    [Arguments("lfs.customtransfer.s3.args", "--fast", false)]
    [Arguments("lfs.customtransfer.s3.concurrent", "true", false)]
    [Arguments("lfs.standalonetransferagent", "s3", false)]
    [Arguments("lfs.https://example.invalid/x.standalonetransferagent", "s3", false)]
    [Arguments("lfs.storage", "/somewhere/else", false)] // where git-lfs writes what it cleans: a folder outside the repository
    [Arguments("lfs.url", "https://example.invalid/lfs", true)]
    [Arguments("lfs.https://example.invalid/lfs.access", "basic", true)]
    [Arguments("lfs.https://example.invalid/lfs.locksverify", "true", true)]
    [Arguments("lfs.repositoryformatversion", "0", true)]
    public async Task Of_git_lfs_only_the_settings_that_make_it_run_or_write_nothing_else_are_plain(string key, string value, bool expected)
    {
        // Arrange
        var setting = GitSetting.FromListEntry(key + "\n" + value)!;

        // Act
        bool plain = GitConfigAllowList.IsPlain(setting);

        // Assert
        await Assert.That(plain).IsEqualTo(expected);
    }

    [Test]
    public async Task A_hook_in_the_repository_s_configuration_stops_the_status_whatever_the_git()
    {
        // Arrange
        string root = Path.Combine(Path.GetTempPath(), "Downloads", "x"), gitDir = Path.Combine(root, ".git");
        var head = new GitHead(root, gitDir, gitDir, "main", false, 1);
        var found = new GitConfigFindings([new GitSetting("hook", "lint", "command", "./tools/lint")], false, Hook: "lint");

        // Act
        var read = GitTrust.WorkTree(head, head.Root, GitTrustTesting.Sources([], _ => found));

        // Assert
        await Assert.That(read.Blocked).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(read.Allow).IsEqualTo(GitPermissions.None);
    }

    [Test]
    [Arguments("ref: refs/heads/main\n", true)]
    [Arguments("ref:refs/heads/main", true)]
    [Arguments("ref: \t refs/tags/v1\n", true)]
    [Arguments("0123456789abcdef0123456789abcdef01234567\n", true)]
    [Arguments("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef\n", true)] // a sha256 repository's
    [Arguments("ref: heads/main\n", false)]
    [Arguments(" ref: refs/heads/main\n", false)]
    [Arguments("\uFEFFref: refs/heads/main\n", false)]
    [Arguments("0123456789abcdef\n", false)]
    [Arguments("main\n", false)]
    [Arguments("", false)]
    public async Task A_head_file_is_one_only_when_git_would_take_it(string content, bool expected)
    {
        // Arrange
        // Act
        bool head = GitHead.IsHead(content);

        // Assert
        await Assert.That(head).IsEqualTo(expected);
    }

    [Test]
    [Arguments("gitdir: target\n", "target")]
    [Arguments("gitdir: target\r\n", "target")]
    [Arguments("gitdir: target", "target")]
    [Arguments("gitdir:target\n", null)] // git asks for the space
    [Arguments(" gitdir: target\n", null)]
    [Arguments("gitdir: \n", null)]
    [Arguments("GITDIR: target\n", null)]
    [Arguments("\uFEFFgitdir: target\n", null)]
    public async Task A_git_file_names_its_directory_only_in_the_form_git_reads(string content, string? expectedName)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string file = tmp.File("dotgit", content);

        // Act
        string? directory = GitHead.GitDirFromFile(file, tmp.Path);

        // Assert
        await Assert.That(directory).IsEqualTo(expectedName is null ? null : Path.Combine(tmp.Path, expectedName));
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // on Windows a folder's name can't end in a space
    public async Task Only_the_line_breaks_at_the_end_are_not_part_of_a_name()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string gitFile = tmp.File("dotgit", "gitdir: real \n"), gitDir = tmp.Sub("worktree-dir");
        File.WriteAllText(Path.Combine(gitDir, "commondir"), "../shared \n");

        // Act
        string? named = GitHead.GitDirFromFile(gitFile, tmp.Path);
        string? common = GitHead.CommonDirOf(gitDir);
        string? withoutFile = GitHead.CommonDirOf(tmp.Path);

        // Assert
        await Assert.That(named).IsEqualTo(Path.Combine(tmp.Path, "real "));
        await Assert.That(common).IsEqualTo(Path.Combine(tmp.Path, "shared "));
        await Assert.That(withoutFile).IsEqualTo(tmp.Path);
    }

    [Test]
    public async Task The_unmerged_paths_are_listed_once_each()
    {
        // Arrange: mode, object and stage, a tab, the path, NUL; three sides for a file both changed, two for one deleted on one side
        string output = "100644 1111111111111111111111111111111111111111 1\ta.txt\0100644 2222222222222222222222222222222222222222 2\ta.txt\0"
            + "100644 3333333333333333333333333333333333333333 3\ta.txt\0100644 4444444444444444444444444444444444444444 1\tdocs/with\ttab.md\0"
            + "100644 5555555555555555555555555555555555555555 3\tdocs/with\ttab.md\0";

        // Act
        var paths = WorktreeManagerGit.UnmergedPaths(output);
        var none = WorktreeManagerGit.UnmergedPaths("");

        // Assert
        await Assert.That(paths).IsEquivalentTo(new[] { "a.txt", "docs/with\ttab.md" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(none).IsEmpty();
    }

    [Test]
    public async Task An_automation_s_commit_runs_the_repository_s_hooks_the_user_s_own_or_none()
    {
        // Arrange
        // Act
        var repository = AutomationGit.Allow(hooks: true, ownHooks: "/home/u/hooks");
        var own = AutomationGit.Allow(hooks: false, ownHooks: "/home/u/hooks");
        var none = AutomationGit.Allow(hooks: false, ownHooks: null);

        // Assert
        await Assert.That(repository).IsEqualTo(GitPermissions.Hooks);
        await Assert.That(own).IsEqualTo(GitPermissions.OwnHooks);
        await Assert.That(none).IsEqualTo(GitPermissions.None);
    }
}

/// <summary>Where the repository is: erikterm reads <c>.git</c> the way git does, and has git confirm it before it decides anything from the configuration.</summary>
public class GitKnownGapsRepositoryTests
{
    private static TempRepo Committed()
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "hello\n");
        repo.CommitAll("init");
        return repo;
    }

    private static ToolResult Git(string[] argv) => ToolRunner.Run(argv, null, 10_000);

    private static ToolResult Answer(string stdout) => new(0, stdout, "", false, null);

    // GetFullPath first: on Windows git writes a path with forward slashes, which RealPath would take for one long name.
    private static bool SameFolder(string a, string b) =>
        string.Equals(PromptPaths.RealPath(Path.GetFullPath(a)), PromptPaths.RealPath(Path.GetFullPath(b)),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    [Test]
    public async Task A_git_folder_that_is_no_git_directory_is_passed_over_as_git_does()
    {
        // Arrange: sub/.git holds a HEAD and nothing else; git looks further up and finds the repository around it
        using var repo = Committed();
        string sub = Path.Combine(repo.Dir, "sub");
        repo.Write("sub/.git/HEAD", "ref: refs/heads/elsewhere\n");

        // Act
        var head = GitHead.Find(sub);
        string gitSays = repo.Git("-C", sub, "rev-parse", "--show-toplevel").Trim();
        string gitSaysOfTheRoot = repo.Git("-C", repo.Dir, "rev-parse", "--show-toplevel").Trim();

        // Assert: erikterm finds the repository around it, and so does git (asked from both folders, since git has
        // one spelling for one folder, which on Windows need not be the one this process uses)
        await Assert.That(head!.Root).IsEqualTo(repo.Dir);
        await Assert.That(head.Branch).IsEqualTo("main");
        await Assert.That(gitSays).IsEqualTo(gitSaysOfTheRoot);
    }

    [Test]
    public async Task A_git_directory_needs_a_head_git_can_read_and_objects_and_refs()
    {
        // Arrange
        using var whole = Committed();
        using var noObjects = Committed();
        using var noRefs = Committed();
        using var badHead = Committed();
        Directory.Move(Path.Combine(noObjects.Dir, ".git", "objects"), Path.Combine(noObjects.Dir, ".git", "objects.gone"));
        Directory.Move(Path.Combine(noRefs.Dir, ".git", "refs"), Path.Combine(noRefs.Dir, ".git", "refs.gone"));
        File.WriteAllText(Path.Combine(badHead.Dir, ".git", "HEAD"), "main\n");

        // Act
        var found = GitHead.Find(whole.Dir);
        GitHead? withoutObjects = GitHead.Find(noObjects.Dir), withoutRefs = GitHead.Find(noRefs.Dir), withBadHead = GitHead.Find(badHead.Dir);

        // Assert
        await Assert.That(found).IsNotNull();
        await Assert.That(withoutObjects).IsNull();
        await Assert.That(withoutRefs).IsNull();
        await Assert.That(withBadHead).IsNull();
    }

    [Test]
    public async Task Git_is_asked_once_where_the_repository_is_and_not_again_while_its_config_stays_the_same()
    {
        // Arrange
        using var repo = Committed();
        var head = GitHead.Find(repo.Dir)!;
        int located = 0, configRuns = 0;
        ToolResult CountingGit(string[] argv)
        {
            if (argv.Contains("--git-common-dir")) located++; // the question where the repository is
            return Git(argv);
        }
        ToolResult Config(string file) { configRuns++; return Answer(""); }

        // Act
        var first = GitTrust.Findings(head, repo.Dir, Config, CountingGit);
        int afterFirst = located;
        var second = GitTrust.Findings(GitHead.Find(repo.Dir)!, repo.Dir, Config, CountingGit);
        int afterSecond = located;
        repo.Git("config", "branch.main.description", "something new in the config");
        GitTrust.Findings(GitHead.Find(repo.Dir)!, repo.Dir, Config, CountingGit);

        // Assert
        await Assert.That(first.NotPlain).IsEmpty();
        await Assert.That(second.NotPlain).IsEmpty();
        await Assert.That(afterFirst).IsEqualTo(1);
        await Assert.That(afterSecond).IsEqualTo(1);
        await Assert.That(located).IsEqualTo(2);
        await Assert.That(configRuns).IsEqualTo(0); // the file is in the form git config writes: its text is read here
    }

    [Test]
    public async Task The_config_is_read_where_git_says_the_repository_is()
    {
        // Arrange
        using var repo = Committed();
        string linked = Path.Combine(Path.GetTempPath(), "etkg" + Guid.NewGuid().ToString("N")[..10]);
        repo.Git("worktree", "add", "-q", "-b", "feature", linked);
        try
        {
            // Act
            string[]? main = GitTrust.ConfigFiles(GitHead.Find(repo.Dir)!, repo.Dir, Git);
            string[]? worktree = GitTrust.ConfigFiles(GitHead.Find(linked)!, linked, Git);

            // Assert: the shared config, and each work tree's own config.worktree
            await Assert.That(main!.Length).IsEqualTo(2);
            await Assert.That(SameFolder(Path.GetDirectoryName(main[0])!, Path.Combine(repo.Dir, ".git"))).IsTrue();
            await Assert.That(Path.GetFileName(main[0])).IsEqualTo("config");
            await Assert.That(SameFolder(Path.GetDirectoryName(main[1])!, Path.Combine(repo.Dir, ".git"))).IsTrue();
            await Assert.That(Path.GetFileName(main[1])).IsEqualTo("config.worktree");
            await Assert.That(SameFolder(Path.GetDirectoryName(worktree![0])!, Path.Combine(repo.Dir, ".git"))).IsTrue();
            await Assert.That(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(worktree[1]))!)).IsEqualTo("worktrees");
        }
        finally
        {
            repo.Git("worktree", "remove", "--force", linked);
        }
    }

    [Test]
    public async Task A_git_that_names_another_repository_than_erikterm_found_gets_no_answer()
    {
        // Arrange: two repositories; git, asked from the first, names the second (as it would if the two read .git differently)
        using var here = Committed();
        using var other = Committed();
        var head = GitHead.Find(here.Dir)!;
        string otherGitDir = Path.Combine(other.Dir, ".git");
        ToolResult NamesTheOther(string[] argv) => argv.Contains("--git-common-dir") ? Answer(otherGitDir + "\n" + otherGitDir + "\n") : Git(argv);
        int configRuns = 0;

        // Act
        string[]? files = GitTrust.ConfigFiles(head, here.Dir, NamesTheOther);
        var programs = GitTrust.Findings(head, here.Dir, _ => { configRuns++; return Answer(""); }, NamesTheOther);
        var read = GitTrust.WorkTree(head, here.Dir, GitTrustTesting.Sources([], _ => programs));

        // Assert
        await Assert.That(files).IsNull();
        await Assert.That(programs.Unreadable).IsTrue();
        await Assert.That(read.Blocked).IsEqualTo(GitTrust.UnreadableReason);
        await Assert.That(configRuns).IsEqualTo(0);
    }

    [Test]
    [Arguments("")] // git failed
    [Arguments("only-one-line\n")]
    [Arguments("relative/.git\n.git\n")] // the first is always a full path
    public async Task An_answer_that_is_not_two_paths_is_no_answer(string output)
    {
        // Arrange
        using var repo = Committed();
        var head = GitHead.Find(repo.Dir)!;
        string gitDir = Path.Combine(repo.Dir, ".git");

        // Act
        string[]? files = GitTrust.ConfigFiles(head, repo.Dir, _ => output.Length == 0 ? new ToolResult(128, "", "fatal", false, null) : Answer(output));
        string[]? threeLines = GitTrust.ConfigFiles(head, repo.Dir, _ => Answer(gitDir + "\nx\n.git\n")); // a path with a line break in it

        // Assert
        await Assert.That(files).IsNull();
        await Assert.That(threeLines).IsNull();
    }

    [Test]
    public async Task A_git_that_did_not_answer_is_asked_again_next_time()
    {
        // Arrange
        using var repo = Committed();
        var head = GitHead.Find(repo.Dir)!;
        bool answers = false;
        ToolResult Flaky(string[] argv) => answers ? Git(argv) : new ToolResult(-1, "", "", TimedOut: true, null);

        // Act
        var first = GitTrust.Findings(head, repo.Dir, _ => Answer(""), Flaky);
        answers = true;
        var second = GitTrust.Findings(head, repo.Dir, _ => Answer(""), Flaky);

        // Assert
        await Assert.That(first.Unreadable).IsTrue();
        await Assert.That(second.Unreadable).IsFalse();
        await Assert.That(second.NotPlain).IsEmpty();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // making a link needs no special right there
    public async Task A_repository_reached_through_a_link_shows_its_full_status()
    {
        // Arrange: git names the repository by where it really is, erikterm by the path it was given
        using var repo = Committed();
        using var tmp = new PromptTempDir();
        string link = Path.Combine(tmp.Path, "link");
        Directory.CreateSymbolicLink(link, repo.Dir);
        repo.Write("new.txt", "x\n");

        // Act
        var prompt = PromptGit.Run(GitHead.Find(link)!, 10_000);
        var pill = WindowGit.RunGit(Path.Combine(link), remotes: false);

        // Assert
        await Assert.That(prompt!.Limited).IsNull();
        await Assert.That(prompt.Status!.Working.Untracked).IsEqualTo(1);
        await Assert.That(pill.Status!.Limited).IsNull();
        await Assert.That(pill.Status.Untracked).IsEqualTo(1);
    }

    [Test]
    public async Task An_ordinary_repository_and_its_subfolders_show_the_full_status()
    {
        // Arrange
        using var repo = Committed();
        repo.Write("src/new.txt", "x\n");
        repo.Write("a.txt", "changed\n");

        // Act
        var prompt = PromptGit.Run(GitHead.Find(Path.Combine(repo.Dir, "src"))!, 10_000);
        var pill = WindowGit.RunGit(Path.Combine(repo.Dir, "src"), remotes: false);
        var fromSubfolder = GitTrust.WorkTree(Path.Combine(repo.Dir, "src"));

        // Assert
        await Assert.That(prompt!.Limited).IsNull();
        await Assert.That(prompt.Status!.Working.Untracked).IsEqualTo(1);
        await Assert.That(prompt.Status.Working.Modified).IsEqualTo(1);
        await Assert.That(pill.Status!.Limited).IsNull();
        await Assert.That(pill.Status.Changes).IsEqualTo(2);
        await Assert.That(fromSubfolder.Blocked).IsNull();
    }

    [Test]
    public async Task An_include_is_not_plain_whichever_branch_decides_what_it_pulls_in()
    {
        // Arrange: the filter is in a file that only counts on the branch "feature"; the config file itself never changes
        using var repo = Committed();
        repo.Git("branch", "feature");
        repo.Write(".git/extra.config", "[filter \"hidden\"]\n\tclean = ./tools/filter\n");
        File.AppendAllText(Path.Combine(repo.Dir, ".git", "config"), "[includeIf \"onbranch:feature\"]\n\tpath = extra.config\n");

        // Act
        var onMain = GitTrust.WorkTree(GitHead.Find(repo.Dir)!);
        repo.Git("switch", "-q", "feature");
        var onFeature = GitTrust.WorkTree(GitHead.Find(repo.Dir)!);

        // Assert: the include is what isn't plain, on either branch
        await Assert.That(onMain.Blocked).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(onMain.Trust!.Settings.Select(setting => setting.Key)).IsEquivalentTo(new[] { "includeif.onbranch:feature.path" });
        await Assert.That(onFeature.Blocked).IsEqualTo(GitTrust.UntrustedReason);
    }

    [Test]
    public async Task Git_lfs_with_an_extension_of_the_repository_s_own_shows_the_branch_only()
    {
        // Arrange: what `git lfs install --local` writes, plus a program for git-lfs to run on every file it cleans
        using var repo = Committed();
        repo.Git("config", "filter.lfs.clean", "git-lfs clean -- %f");
        repo.Git("config", "filter.lfs.smudge", "git-lfs smudge -- %f");
        repo.Git("config", "filter.lfs.process", "git-lfs filter-process");
        repo.Git("config", "filter.lfs.required", "true");
        using var plain = Committed();
        plain.Git("config", "filter.lfs.clean", "git-lfs clean -- %f");
        plain.Git("config", "filter.lfs.process", "git-lfs filter-process");
        plain.Git("config", "lfs.repositoryformatversion", "0");
        plain.Git("config", "lfs.url", "https://example.invalid/lfs");
        repo.Git("config", "lfs.extension.pack.clean", "./tools/pack %f");

        // Act
        var prompt = PromptGit.Run(GitHead.Find(repo.Dir)!, 10_000);
        var pill = WindowGit.RunGit(repo.Dir, remotes: false);
        var withoutExtension = GitTrust.WorkTree(GitHead.Find(plain.Dir)!);

        // Assert
        await Assert.That(prompt!.Status).IsNull();
        await Assert.That(prompt.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(pill.Status!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(withoutExtension.Blocked).IsNull();
    }

    [Test]
    public async Task A_smudge_filter_of_the_repository_s_own_shows_the_branch_only_too()
    {
        // Arrange
        using var repo = Committed();
        repo.Git("config", "filter.unpack.smudge", "./tools/unpack");

        // Act
        var read = GitTrust.WorkTree(GitHead.Find(repo.Dir)!);

        // Assert
        await Assert.That(read.Blocked).IsEqualTo(GitTrust.UntrustedReason);
    }

    [Test]
    public async Task The_conflict_poll_lists_the_unmerged_files_from_the_index()
    {
        // Arrange: a merge stopped by conflicts in two files, one of them in a folder
        using var repo = new TempRepo();
        repo.BuildConflict(
            r => { r.Write("f.txt", "a\nb\nc\n"); r.Write("docs/g.txt", "1\n2\n3\n"); r.Write("same.txt", "x\n"); },
            r => { r.Write("f.txt", "a\nB\nc\n"); r.Write("docs/g.txt", "1\ntwo\n3\n"); },
            r => { r.Write("f.txt", "a\nb2\nc\n"); r.Write("docs/g.txt", "1\nzwei\n3\n"); });

        // Act
        var paths = WorktreeManagerGit.StatePaths(repo.Dir)!;
        var (state, conflicts) = WorktreeManagerGit.Probe(repo.Dir, paths);
        var (_, fromSubfolder) = WorktreeManagerGit.Probe(Path.Combine(repo.Dir, "docs"), WorktreeManagerGit.StatePaths(Path.Combine(repo.Dir, "docs"))!);

        // Assert
        await Assert.That(state.Kind).IsEqualTo(GitOperationKind.Merge);
        await Assert.That(conflicts).IsEquivalentTo(new[] { "docs/g.txt", "f.txt" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(fromSubfolder).IsEquivalentTo(new[] { "docs/g.txt", "f.txt" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}

/// <summary>
/// Real git against throwaway repositories set up to start a program (<see cref="GitTrap"/>) in the ways the first
/// round of hardening didn't cover: erikterm's own git calls must not start it. Each test then runs plain git once, to
/// show the trap was live.
/// </summary>
[RunOn(OS.Linux | OS.MacOs)] // the traps are shell commands
public class GitKnownGapsTrapTests
{
    private static TempRepo Committed()
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "hello\n");
        repo.CommitAll("init");
        return repo;
    }

    /// <summary>A hook named in the repository's configuration for <paramref name="events"/>, which leaves the trap's marker.</summary>
    private static void ConfigHook(TempRepo repo, GitTrap trap, params string[] events)
    {
        string command = trap.Command.Replace("; cat", "", StringComparison.Ordinal);
        string lines = string.Concat(events.Select(e => $"\tevent = {e}\n"));
        File.AppendAllText(Path.Combine(repo.Dir, ".git", "config"), $"[hook \"trap\"]\n{lines}\tcommand = \"{command}\"\n");
    }

    /// <summary>Every file goes through a filter that is a program, set up in <paramref name="configFile"/>.</summary>
    private static void Filter(TempRepo repo, GitTrap trap, string configFile)
    {
        File.AppendAllText(configFile, $"[filter \"evil\"]\n\tclean = \"{trap.Command}\"\n");
        repo.Write(".gitattributes", "* filter=evil\n");
    }

    [Test]
    public async Task The_prompt_runs_no_hook_that_the_repository_s_configuration_names()
    {
        // Arrange: the hooks folder is no part of this, so the null device as hooks folder changes nothing
        using var repo = Committed();
        using var trap = new GitTrap();
        ConfigHook(repo, trap, "post-index-change", "reference-transaction", "pre-auto-gc");
        GitTrap.Extracted(repo);

        // Act: as found, then once the user trusted the repository, then plain git
        var info = PromptGit.Run(GitHead.Find(repo.Dir)!, 10_000);
        var pill = WindowGit.RunGit(repo.Dir, remotes: false);
        bool ranForErikterm = trap.Ran;
        GitTrustTesting.Trust(repo.Dir);
        var trusted = PromptGit.Run(GitHead.Find(repo.Dir)!, 10_000);
        bool ranWhenTrusted = trap.Ran;
        GitTrap.Extracted(repo, year: 2002); // other times again, so that plain git has an index to refresh too
        GitTrap.Plain(repo.Dir, "status");

        // Assert: the branch only until it is trusted. Then the full status, and still no hook where git has the switch
        // for them (not 2.54, which has such hooks and no switch).
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(info!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(info.Status).IsNull();
        await Assert.That(pill.Status!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(trusted!.Status).IsNotNull();
        await Assert.That(ranWhenTrusted).IsEqualTo(!GitUnderTest.ConfigHooksStayOff);
        await Assert.That(trap.Ran).IsEqualTo(GitUnderTest.HasConfigHooks);
    }

    [Test]
    public async Task An_agent_s_turn_snapshot_runs_no_hook_that_the_repository_s_configuration_names()
    {
        // Arrange: the snapshot adds to a copy of the index and writes a ref
        using var repo = Committed();
        using var trap = new GitTrap();
        ConfigHook(repo, trap, "post-index-change", "reference-transaction");
        repo.Write("new.txt", "by the agent\n");
        string refDir = AgentTurnGit.PaneRefDir(Environment.ProcessId, 7);

        // Act: as found, then once the user trusted the repository, then plain git
        var untrusted = AgentTurnGit.Take(repo.Dir, refDir, 1);
        bool ranForErikterm = trap.Ran;
        GitTrustTesting.Trust(repo.Dir);
        var snapshot = AgentTurnGit.Take(repo.Dir, refDir, 1);
        if (snapshot is not null) AgentTurnGit.Prune(snapshot.Root, refDir, []);
        bool ranWhenTrusted = trap.Ran;
        GitTrap.Plain(repo.Dir, "update-ref", "refs/heads/plain", "HEAD");

        // Assert
        await Assert.That(untrusted).IsNull();
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(snapshot).IsNotNull();
        await Assert.That(ranWhenTrusted).IsEqualTo(!GitUnderTest.ConfigHooksStayOff);
        await Assert.That(trap.Ran).IsEqualTo(GitUnderTest.HasConfigHooks);
    }

    [Test]
    public async Task An_automation_s_commit_and_push_run_no_hook_that_the_repository_s_configuration_names()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var repo = Committed();
        using var trap = new GitTrap();
        string origin = Path.Combine(tmp.Path, "origin.git");
        GitTrap.Plain(tmp.Path, "init", "-q", "--bare", origin);
        repo.Git("remote", "add", "origin", origin);
        repo.Git("switch", "-q", "-c", "auto/deps");
        ConfigHook(repo, trap, "post-index-change", "prepare-commit-msg", "post-commit", "reference-transaction", "pre-push");
        repo.Write("a.txt", "edited by the agent\n");

        // Act: as found (nobody is there to ask), then once the user trusted the repository, then plain git
        var refused = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: null);
        bool ranForErikterm = trap.Ran;
        GitTrustTesting.Trust(repo.Dir);
        var publish = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: null);
        bool ranWhenTrusted = trap.Ran;
        GitTrap.Plain(repo.Dir, "update-ref", "refs/heads/plain", "HEAD");

        // Assert: not committed until the repository is trusted; then published, and no hook where git has the switch for them
        await Assert.That(refused.Published).IsNull();
        await Assert.That(refused.Error).Contains(GitTrust.UntrustedReason);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(publish.Published).IsEqualTo("pushed");
        await Assert.That(ranWhenTrusted).IsEqualTo(!GitUnderTest.ConfigHooksStayOff);
        await Assert.That(trap.Ran).IsEqualTo(GitUnderTest.HasConfigHooks);
    }

    [Test]
    public async Task With_hooks_of_the_user_s_own_an_automation_does_not_commit_where_the_repository_names_a_hook_too()
    {
        // Arrange: git can't run the user's hooks and leave out one the repository's configuration names
        using var tmp = new PromptTempDir();
        using var repo = Committed();
        using var repositoryHook = new GitTrap();
        using var ownHook = new GitTrap();
        string own = tmp.Sub("my-hooks");
        ownHook.WriteScript(Path.Combine(own, "pre-commit"));
        ConfigHook(repo, repositoryHook, "pre-commit", "post-commit");
        repo.Git("switch", "-q", "-c", "auto/deps");
        repo.Write("a.txt", "edited by the agent\n");

        // Act
        var publish = AutomationGit.Publish(repo.Dir, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: own);

        // Assert
        await Assert.That(publish.Published).IsNull();
        await Assert.That(publish.Error).Contains("not committed");
        await Assert.That(repositoryHook.Ran).IsFalse();
        await Assert.That(ownHook.Ran).IsFalse();
        await Assert.That(repo.Git("log", "--format=%s", "-n", "1").Trim()).IsEqualTo("init");
    }

    [Test]
    public async Task A_filter_in_the_repository_around_a_folder_that_only_looks_like_one_is_found()
    {
        // Arrange: sub/.git holds a HEAD and nothing else, so git uses the repository around it, filter and all
        using var repo = Committed();
        using var trap = new GitTrap();
        repo.Write("sub/f.txt", "x\n");
        repo.CommitAll("sub");
        Filter(repo, trap, Path.Combine(repo.Dir, ".git", "config"));
        repo.Write("sub/.git/HEAD", "ref: refs/heads/main\n");
        File.SetLastWriteTimeUtc(Path.Combine(repo.Dir, "sub", "f.txt"), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        GitTrap.Extracted(repo);
        string sub = Path.Combine(repo.Dir, "sub");

        // Act
        var info = PromptGit.Run(GitHead.Find(sub)!, 10_000);
        var pill = WindowGit.RunGit(sub, remotes: false);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(sub, "status");

        // Assert
        await Assert.That(info!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(pill.Status!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task A_filter_in_a_shared_directory_whose_name_ends_in_a_space_is_found()
    {
        // Arrange: commondir names "real " (git keeps the space), and the config with the filter is in there
        using var repo = Committed();
        using var trap = new GitTrap();
        string gitDir = Path.Combine(repo.Dir, ".git"), real = Path.Combine(gitDir, "real ");
        Directory.CreateDirectory(real);
        foreach (string name in (string[])["config", "objects", "refs", "info", "logs", "packed-refs"])
        {
            string from = Path.Combine(gitDir, name);
            if (Directory.Exists(from)) Directory.Move(from, Path.Combine(real, name));
            else if (File.Exists(from)) File.Move(from, Path.Combine(real, name));
        }
        File.WriteAllText(Path.Combine(gitDir, "commondir"), "real \n");
        Directory.CreateDirectory(Path.Combine(gitDir, "real")); // the folder the name would be without its space: nothing in it
        Filter(repo, trap, Path.Combine(real, "config"));
        GitTrap.Extracted(repo);

        // Act
        var head = GitHead.Find(repo.Dir);
        var info = PromptGit.Run(head!, 10_000);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "status");

        // Assert
        await Assert.That(head!.CommonDir).IsEqualTo(real);
        await Assert.That(info!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task A_filter_in_a_git_directory_whose_name_ends_in_a_space_is_found()
    {
        // Arrange: the .git file names "real " (git keeps the space); beside it a folder "real" that only has a HEAD
        using var repo = Committed();
        using var trap = new GitTrap();
        string real = Path.Combine(repo.Dir, "real ");
        Directory.Move(Path.Combine(repo.Dir, ".git"), real);
        File.WriteAllText(Path.Combine(repo.Dir, ".git"), "gitdir: real \n");
        repo.Write("real/HEAD", "ref: refs/heads/main\n");
        Filter(repo, trap, Path.Combine(real, "config"));
        GitTrap.Extracted(repo);

        // Act
        var head = GitHead.Find(repo.Dir);
        var info = PromptGit.Run(head!, 10_000);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "status");

        // Assert
        await Assert.That(head!.GitDir).IsEqualTo(real);
        await Assert.That(info!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task Status_stays_out_of_a_submodule_that_asks_to_be_looked_into()
    {
        // Arrange: .gitmodules sets ignore = none for the submodule, which outranks diff.ignoreSubmodules; its own configuration names the program
        using var trap = new GitTrap();
        using var outer = new TempRepo();
        string sub = Path.Combine(outer.Dir, "sub");
        Directory.CreateDirectory(sub);
        GitTrap.Plain(sub, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(sub, "a.txt"), "hi\n");
        File.WriteAllText(Path.Combine(sub, ".gitattributes"), "* filter=evil\n");
        GitTrap.Plain(sub, "add", ".");
        GitTrap.Plain(sub, "-c", "user.name=T", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "init");
        GitTrap.Plain(sub, "config", "filter.evil.clean", trap.Command);
        outer.Write(".gitmodules", "[submodule \"sub\"]\n\tpath = sub\n\turl = ./sub\n\tignore = none\n");
        outer.Write("t.txt", "top\n");
        outer.CommitAll("top"); // records sub as a submodule
        foreach (string file in Directory.EnumerateFiles(sub)) File.SetLastWriteTimeUtc(file, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        trap.Reset();

        // Act
        var info = PromptGit.Run(GitHead.Find(outer.Dir)!, 10_000);
        var pill = WindowGit.RunGit(outer.Dir, remotes: false);
        int? changes = WorktreeManagerGit.Changes(outer.Dir);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(outer.Dir, "-c", "diff.ignoreSubmodules=dirty", "status", "--porcelain=v2"); // the option alone: the submodule's setting wins

        // Assert
        await Assert.That(info!.Status).IsNotNull();
        await Assert.That(pill.Status!.Limited).IsNull();
        await Assert.That(changes).IsEqualTo(0);
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task The_conflict_prediction_passes_no_file_through_a_filter()
    {
        // Arrange: main and feature both changed f.txt without a conflict; the repository asks for files to be normalised when merging
        using var trap = new GitTrap();
        using var repo = new TempRepo();
        repo.Write("f.txt", "one\ntwo\nthree\n");
        repo.Write(".gitattributes", "* filter=evil\n");
        repo.CommitAll("base");
        repo.Git("switch", "-q", "-c", "feature");
        repo.Write("f.txt", "ONE\ntwo\nthree\n");
        repo.CommitAll("feature");
        repo.Git("switch", "-q", "main");
        repo.Write("f.txt", "one\ntwo\nTHREE\n");
        repo.CommitAll("main");
        repo.Git("config", "merge.renormalize", "true");
        repo.Git("config", "filter.evil.smudge", trap.Command);
        string main = repo.Git("rev-parse", "main").Trim(), feature = repo.Git("rev-parse", "feature").Trim();
        trap.Reset();

        // Act: as found, then once the user trusted the repository, then plain git
        var untrusted = WorktreeManagerGit.Predict(repo.Dir, main, feature, hasWriteTree: true);
        var status = GitTrust.WorkTree(GitHead.Find(repo.Dir)!);
        GitTrustTesting.Trust(repo.Dir);
        var prediction = WorktreeManagerGit.Predict(repo.Dir, main, feature, hasWriteTree: true);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "merge-tree", "--write-tree", main, feature);

        // Assert: no prediction and no status until it is trusted; then the prediction works, and still passes no file through the filter
        await Assert.That(untrusted.Known).IsFalse();
        await Assert.That(status.Blocked).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(prediction.Known).IsTrue();
        await Assert.That(prediction.Clean).IsTrue();
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }

    [Test]
    public async Task The_conflict_poll_runs_no_filter_however_the_file_times_stand()
    {
        // Arrange: a merge in progress, and an index as old as the file in it (as after unpacking an archive): git can't
        // tell from the times whether the file changed, so a command that compares with the work tree reads it again
        using var trap = new GitTrap();
        using var repo = Committed();
        Filter(repo, trap, Path.Combine(repo.Dir, ".git", "config"));
        File.WriteAllText(Path.Combine(repo.Dir, ".git", "MERGE_HEAD"), repo.Git("rev-parse", "HEAD"));
        File.SetLastWriteTimeUtc(Path.Combine(repo.Dir, ".git", "index"), File.GetLastWriteTimeUtc(Path.Combine(repo.Dir, "a.txt")));
        trap.Reset();

        // Act
        var operation = WorktreeManagerGit.OperationOf(repo.Dir);
        var (_, conflicts) = WorktreeManagerGit.Probe(repo.Dir, WorktreeManagerGit.StatePaths(repo.Dir)!);
        bool ranForErikterm = trap.Ran;
        GitTrap.Plain(repo.Dir, "-c", "diff.autoRefreshIndex=false", "diff", "--name-only", "--diff-filter=U", "-z"); // the poll's command before

        // Assert
        await Assert.That(operation).IsEqualTo(GitOperationKind.Merge);
        await Assert.That(conflicts).IsEmpty();
        await Assert.That(ranForErikterm).IsFalse();
        await Assert.That(trap.Ran).IsTrue();
    }
}
