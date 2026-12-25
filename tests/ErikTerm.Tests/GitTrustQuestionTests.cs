using System.Text;
using ErikTerm.App.Automations;
using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Prompt;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Who is trusted without a question and who is asked (<see cref="GitTrust"/> with the answers of
/// <see cref="GitTrustStore"/>), what the question says, which typed commands count as "ran git here", the prompt's
/// mark, the new setting, and an automation's commit.
/// </summary>
public class GitTrustDecisionTests
{
    private static GitHead Head(string root) => new(root, Path.Combine(root, ".git"), Path.Combine(root, ".git"), "main", false, 1);

    [Test]
    [Arguments(null, true, nameof(GitTrustKind.Asks), false)]
    [Arguments(nameof(GitTrustAnswer.Trusted), true, nameof(GitTrustKind.Answered), true)]
    [Arguments(nameof(GitTrustAnswer.Trusted), false, nameof(GitTrustKind.Answered), true)]
    [Arguments(nameof(GitTrustAnswer.Used), true, nameof(GitTrustKind.Used), true)]
    [Arguments(nameof(GitTrustAnswer.Used), false, nameof(GitTrustKind.Asks), false)]   // git_trust_after_command is off: the note doesn't count
    [Arguments(nameof(GitTrustAnswer.Declined), true, nameof(GitTrustKind.Declined), false)]
    public async Task A_repository_that_is_not_plain_gets_its_status_only_with_an_answer_that_trusts_it(string? kept, bool afterCommand, string expected, bool status)
    {
        GitTrustAnswer? answer = kept is null ? null : Enum.Parse<GitTrustAnswer>(kept);
        var kind = Enum.Parse<GitTrustKind>(expected);

        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string root = tmp.Sub("notebooks"), repository = GitTrustStore.Key(Path.Combine(root, ".git"));
        if (answer is { } given) _ = given == GitTrustAnswer.Used ? store.NoteUsed(repository) : store.Answer(repository, given);
        var sources = GitTrustTesting.Sources([], _ => GitTrustTesting.NotPlain(repository, GitTrustTesting.Filter), store, afterCommand);

        // Act
        var read = GitTrust.WorkTree(Head(root), root, sources);

        // Assert: trusted this way, git still stays out of submodules, as in any plain repository
        await Assert.That(read.Trust!.Kind).IsEqualTo(kind);
        await Assert.That(read.Ok).IsEqualTo(status);
        await Assert.That(read.Blocked).IsEqualTo(status ? null : GitTrust.UntrustedReason);
        await Assert.That(read.Allow).IsEqualTo(GitPermissions.None);
        await Assert.That(read.Trust.Settings).IsEquivalentTo(new[] { GitTrustTesting.Filter });
        await Assert.That(read.Trust.Repository).IsEqualTo(repository);
    }

    [Test]
    public async Task A_plain_repository_needs_no_answer()
    {
        // Arrange: answers that can't be read (a folder where the file would be) change nothing for it
        using var tmp = new PromptTempDir();
        string root = tmp.Sub("plain");
        var store = new GitTrustStore(tmp.Sub("state", "is-a-folder"));
        var sources = GitTrustTesting.Sources([], _ => new GitConfigFindings([], false, null, GitTrustStore.Key(Path.Combine(root, ".git"))), store);

        // Act
        var read = GitTrust.WorkTree(Head(root), root, sources);

        // Assert
        await Assert.That(read.Ok).IsTrue();
        await Assert.That(read.Trust!.Kind).IsEqualTo(GitTrustKind.Plain);
        await Assert.That(read.Trust.Settings).IsEmpty();
    }

    [Test]
    public async Task What_can_be_done_about_it_explains_itself()
    {
        // Arrange
        // Act
        string untrusted = GitTrust.Explain(GitTrust.UntrustedReason), unreadable = GitTrust.Explain(GitTrust.UnreadableReason), none = GitTrust.Explain(GitTrust.NoWorkTreeReason);

        // Assert
        await Assert.That(untrusted).Contains("Trust This Repository").And.Contains("git_trusted_folders");
        await Assert.That(unreadable).Contains("git_trusted_folders");
        await Assert.That(none).IsEqualTo(GitTrust.NoWorkTreeReason);
    }

    [Test]
    public async Task The_setting_is_on_unless_the_config_file_turns_it_off()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string off = tmp.File("off.toml", "font_size = 12\ngit_trust_after_command = false\n"), unset = tmp.File("unset.toml", "font_size = 12\n");
        string broken = tmp.File("broken.toml", "git_trust_after_command = [\n");

        // Act
        var parsedOff = SettingsLoader.Parse("git_trust_after_command = false").Settings;
        var parsedDefault = SettingsLoader.Parse("").Settings;

        // Assert: also for the processes that read only these two settings from the file
        await Assert.That(parsedDefault.GitTrustAfterCommand).IsTrue();
        await Assert.That(parsedOff.GitTrustAfterCommand).IsFalse();
        await Assert.That(GitTrust.ReadSettings(off).AfterCommand).IsFalse();
        await Assert.That(GitTrust.ReadSettings(unset).AfterCommand).IsTrue();
        await Assert.That(GitTrust.ReadSettings(broken).AfterCommand).IsTrue();
        await Assert.That(GitTrust.ReadSettings(Path.Combine(tmp.Path, "none.toml")).AfterCommand).IsTrue();
        await Assert.That(SettingsCatalog.All.Any(s => s.Key == GitTrust.AfterCommandKey)).IsTrue();
    }

    [Test]
    public async Task A_real_repository_with_a_filter_of_its_own_asks_and_shows_its_status_once_trusted()
    {
        // Arrange
        using var repo = new TempRepo();
        repo.Write("a.txt", "hello\n");
        repo.CommitAll("init");
        repo.Git("config", "filter.strip.clean", "tools/strip-secrets.sh");
        repo.Git("config", "core.sshCommand", "ssh -i ./key");
        repo.Write("new.txt", "x\n");
        var head = GitHead.Find(repo.Dir)!;

        // Act
        var asks = GitTrust.WorkTree(head);
        var promptBefore = PromptGit.Run(head, 10_000);
        var pillBefore = WindowGit.RunGit(repo.Dir, remotes: false);
        GitTrustStore.Default.Answer(asks.Trust!.Repository!, GitTrustAnswer.Trusted);
        var trusted = GitTrust.WorkTree(head);
        var promptAfter = PromptGit.Run(head, 10_000);
        GitTrustStore.Default.Answer(asks.Trust.Repository!, GitTrustAnswer.Declined);
        var declined = WindowGit.RunGit(repo.Dir, remotes: false);

        // Assert
        await Assert.That(asks.Trust.Kind).IsEqualTo(GitTrustKind.Asks);
        await Assert.That(asks.Trust.Settings.Select(s => s.Key)).IsEquivalentTo(new[] { "filter.strip.clean", "core.sshcommand" });
        await Assert.That(asks.Trust.Repository).IsEqualTo(GitTrustStore.Key(Path.Combine(repo.Dir, ".git")));
        await Assert.That(promptBefore!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(pillBefore.Trust!.Kind).IsEqualTo(GitTrustKind.Asks);
        await Assert.That(pillBefore.Status!.Limited).IsEqualTo(GitTrust.UntrustedReason);
        await Assert.That(trusted.Ok).IsTrue();
        await Assert.That(promptAfter!.Status!.Working.Untracked).IsEqualTo(1);
        await Assert.That(declined.Trust!.Kind).IsEqualTo(GitTrustKind.Declined);
        await Assert.That(declined.Status!.Limited).IsEqualTo(GitTrust.UntrustedReason);
    }

    [Test]
    public async Task A_work_tree_setting_is_plain_when_it_names_the_repository_s_own_folder_and_not_otherwise()
    {
        // Arrange: what a submodule's git directory says about its checkout, and the same setting pointing elsewhere
        using var own = new TempRepo();
        own.Write("a.txt", "hello\n");
        own.CommitAll("init");
        own.Git("config", "core.worktree", "..");
        using var elsewhere = new TempRepo();
        using var other = new PromptTempDir();
        elsewhere.Write("a.txt", "hello\n");
        elsewhere.CommitAll("init");
        File.AppendAllText(Path.Combine(elsewhere.Dir, ".git", "config"), $"[core]\n\tworktree = {other.Path.Replace('\\', '/')}\n");

        // Act
        var plain = GitHead.Find(own.Dir) is { } head ? GitTrust.WorkTree(head) : default;
        var notPlain = GitHead.Find(elsewhere.Dir) is { } otherHead ? GitTrust.WorkTree(otherHead) : default;

        // Assert
        await Assert.That(plain.Blocked).IsNull();
        await Assert.That(plain.Trust!.Kind).IsEqualTo(GitTrustKind.Plain);
        await Assert.That(notPlain.Blocked).IsNotNull();
    }

    [Test]
    public async Task The_prompt_s_cache_does_not_answer_branch_only_from_before_an_answer()
    {
        // Arrange: a repository as the prompt service sees it, first not trusted
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        Directory.CreateDirectory(Path.Combine(tmp.Path, ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(tmp.Path, ".git", "refs"));
        var head = GitHead.Find(tmp.Path)!;
        bool trusted = false;
        int runs = 0;
        var source = new CachedGitSource(waitMs: 5000, run: (h, _) =>
        {
            runs++;
            return trusted ? new GitPromptInfo(h.Branch, false, new GitStatusInfo(), 0, 0) : GitPromptInfo.BranchOnly(h) with { Limited = GitTrust.UntrustedReason };
        });
        source.Get(head);
        while (source.Pending(head.Root) is { } pending) pending.Wait(5000);

        // Act: the user answers; nothing in .git moved
        trusted = true;
        GitTrustStore.Default.Answer(Path.Combine(tmp.Path, "some-repository", ".git"), GitTrustAnswer.Trusted);
        var after = source.Get(head);

        // Assert: git was asked again, and its answer of now is what the prompt gets
        await Assert.That(after!.Limited).IsNull();
        await Assert.That(after.Status).IsNotNull();
        await Assert.That(runs).IsGreaterThanOrEqualTo(2);
    }
}

/// <summary>What the question says, and that what it quotes from the repository's file can't be more than a line of plain text.</summary>
public class GitTrustQuestionTextTests
{
    [Test]
    public async Task The_bar_names_the_first_settings_and_counts_the_rest()
    {
        // Arrange
        GitSetting[] settings =
        [
            new("filter", "strip", "clean", "tools/strip-secrets.sh"), new("hook", "reindex", "command", "scripts/reindex"),
            new("core", null, "sshcommand", "ssh -i key"), new("include", null, "path", "x"),
        ];

        // Act
        var (text, detail) = GitTrustQuestion.Texts(settings);
        string one = GitTrustQuestion.Summary(settings[..1], GitTrustQuestion.Shown), valueless = GitTrustQuestion.Describe(new GitSetting("core", null, "pager", ""));

        // Assert
        await Assert.That(text).IsEqualTo("Trust this repository?");
        await Assert.That(detail).IsEqualTo("filter.strip.clean → tools/strip-secrets.sh, hook.reindex.command → scripts/reindex and 2 more in its git config. Branch only until you do.");
        await Assert.That(one).IsEqualTo("filter.strip.clean → tools/strip-secrets.sh");
        await Assert.That(valueless).IsEqualTo("core.pager");
        await Assert.That(GitTrustQuestion.Answers).IsEquivalentTo(new[] { "Trust", "Show all", "Keep branch only" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("a\u001b[31mred\u001b[0m", "a [31mred [0m")]                  // an escape sequence loses its first character
    [Arguments("line one\nline two\r\n\tthree", "line one line two three")]   // one line
    [Arguments("safe\u202egnp.exe", "safe\ufffdgnp.exe")]                     // a character that turns the text round shows as what it is not
    [Arguments("a\u200bb\u2066c\u2069\u00add", "a\ufffdb\ufffdc\ufffd\ufffdd")] // zero-width, isolates, a soft hyphen
    [Arguments("bell\u0007 and \u009b csi", "bell and csi")]
    [Arguments("half \ud83d pair", "half \ufffd pair")]
    [Arguments("emoji 😀 stays", "emoji 😀 stays")]
    [Arguments("line\u2028separator", "line\ufffdseparator")]
    public async Task Text_from_the_repository_s_file_is_made_one_harmless_line(string value, string expected)
    {
        // Arrange
        // Act
        string shown = GitTrustQuestion.Plain(value, 200);
        string line = GitTrustQuestion.Line(new GitSetting("filter", "x", "clean", value));

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
        await Assert.That(line).IsEqualTo("filter.x.clean = " + expected);
        await Assert.That(shown.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)).IsFalse();
    }

    [Test]
    public async Task A_long_setting_is_cut_on_the_bar_and_longer_in_the_list()
    {
        // Arrange
        var setting = new GitSetting("filter", new string('n', 100), "clean", new string('v', 1000));

        // Act
        string onBar = GitTrustQuestion.Describe(setting), inList = GitTrustQuestion.Line(setting);

        // Assert
        await Assert.That(onBar.Length).IsLessThan(130);
        await Assert.That(onBar).Contains("…");
        await Assert.That(inList.Length).IsLessThan(850);
        await Assert.That(inList.Length).IsGreaterThan(onBar.Length);
    }

    [Test]
    [Arguments(nameof(GitTrustKind.Asks), true, false)]
    [Arguments(nameof(GitTrustKind.Declined), true, false)]
    [Arguments(nameof(GitTrustKind.Answered), false, true)]
    [Arguments(nameof(GitTrustKind.Used), false, true)]
    [Arguments(nameof(GitTrustKind.Plain), false, false)]
    [Arguments(nameof(GitTrustKind.Folder), false, false)]
    [Arguments(nameof(GitTrustKind.Unknown), false, false)]
    public async Task Trusting_is_offered_where_the_status_is_off_and_taking_it_back_where_the_user_gave_it(string kind, bool canTrust, bool canStop)
    {
        // Arrange
        var state = new GitTrustState(Enum.Parse<GitTrustKind>(kind), "/repo/.git", [GitTrustTesting.Filter]);

        // Act
        bool trust = GitTrustQuestion.CanTrust(state), stop = GitTrustQuestion.CanStopTrusting(state);

        // Assert
        await Assert.That(trust).IsEqualTo(canTrust);
        await Assert.That(stop).IsEqualTo(canStop);
        await Assert.That(GitTrustQuestion.CanTrust(state with { Repository = null })).IsFalse();
    }
}

/// <summary>Which command lines count as "the user ran git here" (git_trust_after_command).</summary>
public class GitTypedCommandTests
{
    [Test]
    [Arguments("git status")]
    [Arguments("git diff --stat HEAD~1")]
    [Arguments("  git   log --oneline -n 5 ")]
    [Arguments("git commit -m \"fix: a thing\"")]
    [Arguments("git --no-pager log")]
    [Arguments("git pull")]
    [Arguments("git switch -c feature/x")]
    public async Task A_plain_git_command_that_works_with_the_repository_counts(string line)
    {
        // Arrange
        // Act
        bool counts = GitTypedCommand.Counts(line, 0);

        // Assert
        await Assert.That(counts).IsTrue();
    }

    [Test]
    [Arguments("git config --list")]                 // looking at an unfamiliar repository isn't trusting it
    [Arguments("git -c core.fsmonitor= status")]     // nor is running git with its programs switched off
    [Arguments("git -C ../other status")]            // another repository than the folder's
    [Arguments("git --git-dir=/x/.git status")]
    [Arguments("git --work-tree=/x status")]
    [Arguments("git status; cd ../other")]           // the folder afterwards isn't where git ran
    [Arguments("cd repo && git status")]
    [Arguments("git log | head")]
    [Arguments("git status > out.txt")]
    [Arguments("git log $(cat x)")]
    [Arguments("git status &")]
    [Arguments("git log `x`")]
    [Arguments("FOO=1 git status")]
    [Arguments("/usr/bin/git status")]
    [Arguments("sudo git status")]
    [Arguments("gitk")]
    [Arguments("git")]
    [Arguments("git --version")]
    [Arguments("git help status")]
    [Arguments("git status --help")]
    [Arguments("git log -h")]
    [Arguments("git clone https://example.invalid/x.git")]
    [Arguments("git init")]
    [Arguments("git st")]                            // an alias: what it runs isn't known
    [Arguments("git status\ngit diff")]
    [Arguments("echo git status")]
    [Arguments("")]
    public async Task Anything_that_is_not_certainly_git_in_this_folder_s_repository_does_not(string line)
    {
        // Arrange
        // Act
        bool counts = GitTypedCommand.Counts(line, 0);

        // Assert
        await Assert.That(counts).IsFalse();
    }

    [Test]
    [Arguments(0, true)]
    [Arguments(1, true)]      // git diff --exit-code with differences
    [Arguments(141, true)]    // the pager was closed early
    [Arguments(128, false)]   // fatal: for one, a repository git refuses to use
    [Arguments(129, false)]   // usage
    [Arguments(127, false)]   // no git at all
    [Arguments(130, false)]
    public async Task A_command_that_ended_in_an_error_before_git_read_the_repository_does_not_count(int exitCode, bool expected)
    {
        // Arrange
        // Act
        bool counts = GitTypedCommand.Counts("git status", exitCode);

        // Assert
        await Assert.That(counts).IsEqualTo(expected);
    }
}

/// <summary>The mark in erikterm's prompt where the git counts would be, and what a click on it may do.</summary>
public class GitTrustPromptMarkTests
{
    private sealed class NoGit : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => null;
    }

    private static List<SegmentRun> Runs(GitPromptInfo info, bool nerd)
    {
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), "ref: refs/heads/main\n");
        Directory.CreateDirectory(Path.Combine(tmp.Path, ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(tmp.Path, ".git", "refs"));
        var head = GitHead.Find(tmp.Path)!;
        return [.. new PromptBuilder(new NoGit(), _ => null).GitSegment(info, GitFacts.Read(head), head, new GitSegmentOptions(), nerd).Runs];
    }

    private static GitPromptInfo BranchOnly(string? limited) => new("main", false, null, 0, 0) { Limited = limited };

    [Test]
    [Arguments(true, "\uf023")]
    [Arguments(false, "⊘")]
    public async Task A_repository_that_is_not_trusted_shows_the_branch_and_a_small_mark(bool nerd, string mark)
    {
        // Arrange
        // Act
        var runs = Runs(BranchOnly(GitTrust.UntrustedReason), nerd);
        var marked = runs.Single(r => r.Text == mark);

        // Assert: a click asks; it has nothing to type
        await Assert.That(string.Concat(runs.Select(r => r.Text))).EndsWith("main " + mark);
        await Assert.That(marked.Action!.Value.Verb).IsEqualTo(PromptAction.TrustVerb);
        await Assert.That(marked.Action.Value.Arg).IsEqualTo("");
        await Assert.That(marked.Action.Value.Clickable).IsTrue();
        await Assert.That(marked.Action.Value.Tip).Contains("isn't trusted");
        await Assert.That(marked.Action.Value.Hint).IsEqualTo("Click to decide");
    }

    [Test]
    public async Task Another_reason_gets_the_mark_with_its_reason_and_nothing_to_click()
    {
        // Arrange
        // Act
        var runs = Runs(BranchOnly(GitTrust.UnreadableReason), nerd: false);
        var marked = runs.Single(r => r.Text == "⊘");

        // Assert
        await Assert.That(marked.Action!.Value.Clickable).IsFalse();
        await Assert.That(marked.Action.Value.Tip).Contains(GitTrust.UnreadableReason);
    }

    [Test]
    public async Task With_a_status_or_while_git_has_not_answered_there_is_no_mark()
    {
        // Arrange
        // Act
        var withStatus = Runs(new GitPromptInfo("main", false, new GitStatusInfo(), 0, 0), nerd: false);
        var notYet = Runs(BranchOnly(null), nerd: false);

        // Assert
        await Assert.That(withStatus.Any(r => r.Text == "⊘")).IsFalse();
        await Assert.That(notYet.Any(r => r.Text == "⊘")).IsFalse();
    }

    [Test]
    public async Task The_mark_s_link_is_honoured_only_with_the_process_s_key_and_carries_nothing_for_the_shell()
    {
        // Arrange
        const string Key = "0123456789abcdef01234567";
        string link = PromptActions.Uri(Key, PromptAction.Trust("No git status"));

        // Act
        var parsed = PromptActions.Parse(link, Key);
        var otherKey = PromptActions.Parse(link, "ffffffffffffffffffffffff");
        var unknown = PromptActions.Parse(link.Replace("do=trust", "do=run", StringComparison.Ordinal), Key);

        // Assert
        await Assert.That(parsed).IsEqualTo(new PromptAction(PromptAction.TrustVerb, "", "No git status"));
        await Assert.That(otherKey).IsNull();
        await Assert.That(unknown).IsNull();
    }
}

/// <summary>An automation's commit and push (on_change): only in the worktree git made for the run, and only where the repository is plain or trusted.</summary>
public class GitTrustAutomationTests
{
    /// <summary>A repository with one commit and a linked worktree on <c>auto/deps</c>, as a run gets one.</summary>
    private sealed class Run : IDisposable
    {
        public TempRepo Repo { get; } = new();
        public string Worktree { get; } = Path.Combine(Path.GetTempPath(), "etq" + Guid.NewGuid().ToString("N")[..10]);

        public Run(string branch = "auto/deps")
        {
            Repo.Write("a.txt", "hello\n");
            Repo.CommitAll("init");
            Repo.Git("worktree", "add", "-q", "-b", branch, Worktree);
        }

        public void Dispose()
        {
            Repo.Git("worktree", "remove", "--force", Worktree);
            try { if (Directory.Exists(Worktree)) Directory.Delete(Worktree, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a stray temp folder */ }
            Repo.Dispose();
        }
    }

    [Test]
    public async Task The_worktree_git_made_for_the_run_passes_and_so_does_the_repository_s_own_checkout()
    {
        // Arrange
        using var run = new Run();

        // Act
        string? linked = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Worktree);
        string? main = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Repo.Dir);

        // Assert
        await Assert.That(linked).IsNull();
        await Assert.That(main).IsNull();
    }

    /// <summary>Writes a worktree's .git file anew. On Windows git hides the one it made, and a hidden file cannot be
    /// overwritten in place, so the old one is removed first.</summary>
    private static void ReplaceGitFile(string worktree, string text)
    {
        string path = Path.Combine(worktree, ".git");
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
        File.WriteAllText(path, text);
    }

    [Test]
    public async Task A_worktree_whose_git_file_names_another_git_directory_is_refused()
    {
        // Arrange: the .git of a worktree is a file inside it; here it names a git directory inside the worktree
        using var run = new Run();
        string fake = Path.Combine(run.Worktree, ".mygit");
        Directory.CreateDirectory(Path.Combine(fake, "objects"));
        Directory.CreateDirectory(Path.Combine(fake, "refs"));
        File.WriteAllText(Path.Combine(fake, "HEAD"), "ref: refs/heads/auto/deps\n");
        ReplaceGitFile(run.Worktree, "gitdir: .mygit\n");

        // Act
        string? problem = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Worktree);
        var publish = AutomationGit.Publish(run.Repo.Dir, run.Worktree, "auto/deps", "deps: bump", "body", draftPr: false);

        // Assert
        await Assert.That(problem).IsNotNull();
        await Assert.That(problem!).Contains(".git was changed");
        await Assert.That(publish.Published).IsNull();
        await Assert.That(publish.Error).Contains("not committed").And.Contains(".git was changed");
    }

    [Test]
    public async Task A_worktree_that_borrows_another_worktree_s_git_directory_is_refused()
    {
        // Arrange: two runs' worktrees of one repository; the first one's .git is made to name the second's git directory
        using var run = new Run();
        string second = Path.Combine(Path.GetTempPath(), "etq" + Guid.NewGuid().ToString("N")[..10]);
        run.Repo.Git("worktree", "add", "-q", "-b", "auto/other", second);
        try
        {
            ReplaceGitFile(run.Worktree, File.ReadAllText(Path.Combine(second, ".git")));

            // Act
            string? problem = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Worktree);

            // Assert
            await Assert.That(problem).IsNotNull();
        }
        finally
        {
            run.Repo.Git("worktree", "remove", "--force", second);
        }
    }

    [Test]
    public async Task A_folder_that_is_no_worktree_of_the_repository_is_refused()
    {
        // Arrange: another repository's checkout, and a worktree whose .git is gone (git would then use a repository further up)
        using var run = new Run();
        using var other = new TempRepo();
        other.Write("a.txt", "x\n");
        other.CommitAll("init");
        using var gone = new Run();
        File.Delete(Path.Combine(gone.Worktree, ".git"));

        // Act
        string? ofAnother = AutomationGit.WorktreeProblem(run.Repo.Dir, other.Dir);
        string? withoutGit = AutomationGit.WorktreeProblem(gone.Repo.Dir, gone.Worktree);

        // Assert
        await Assert.That(ofAnother).IsNotNull();
        await Assert.That(withoutGit).IsNotNull();
    }

    [Test]
    public async Task Nothing_is_committed_where_the_repository_names_a_signing_program_or_an_ssh_command_of_its_own()
    {
        // Arrange
        using var run = new Run();
        run.Repo.Git("config", "commit.gpgsign", "true");
        run.Repo.Git("config", "gpg.program", "./tools/sign");
        File.WriteAllText(Path.Combine(run.Worktree, "a.txt"), "edited by the agent\n");

        // Act: without hooks of the user's own, so that the test doesn't depend on this machine's git configuration
        string? worktree = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Worktree);
        var publish = AutomationGit.Publish(run.Worktree, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: null);

        // Assert: said in words the run's log and notification can show
        await Assert.That(worktree).IsNull();
        await Assert.That(publish.Published).IsNull();
        await Assert.That(publish.Error).Contains("not committed").And.Contains(GitTrust.UntrustedReason);
        await Assert.That(run.Repo.Git("-C", run.Worktree, "log", "--format=%s", "-n", "1").Trim()).IsEqualTo("init");
    }

    [Test]
    public async Task A_plain_repository_s_run_is_committed_and_pushed()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        using var run = new Run();
        string origin = Path.Combine(tmp.Path, "origin.git");
        run.Repo.Git("init", "-q", "--bare", origin);
        run.Repo.Git("remote", "add", "origin", origin);
        File.WriteAllText(Path.Combine(run.Worktree, "a.txt"), "edited by the agent\n");

        // Act: without hooks of the user's own, so that the test doesn't depend on this machine's git configuration
        string? worktree = AutomationGit.WorktreeProblem(run.Repo.Dir, run.Worktree);
        var publish = AutomationGit.Publish(run.Worktree, "auto/deps", "deps: bump", "body", draftPr: false, hooks: false, ownHooks: null);

        // Assert
        await Assert.That(worktree).IsNull();
        await Assert.That(publish.Error).IsNull();
        await Assert.That(publish.Published).IsEqualTo("pushed");
        await Assert.That(run.Repo.Git("-C", run.Worktree, "log", "--format=%s", "-n", "1").Trim()).IsEqualTo("deps: bump");
    }
}

/// <summary>The question on the window's bar, the pill's menu and the palette, with a window that has real panes.</summary>
[RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // panes with a real shell
public class GitTrustWindowTests
{
    private sealed class Fixture : IDisposable
    {
        public FakeFeatureWindow Window { get; }
        public InfoBar Bar { get; } = new();
        public PaneTracks Tracks { get; } = new();
        public BackgroundJobs Jobs { get; } = new(() => { });
        public WindowGit Git { get; }
        public WindowGitTrust Trust { get; }
        public List<ContextMenu.Item>? Menu { get; private set; }
        public PromptTempDir Tmp { get; } = new();
        private long _now = 1_000_000;

        public Fixture(Settings? settings = null)
        {
            Window = new FakeFeatureWindow(settings ?? new Settings());
            Git = new WindowGit(Window, Jobs, Tracks, new WindowLaunches(Window, Window, null!));
            Trust = new WindowGitTrust(Window, Bar, new RepoScan(Jobs, Tracks, Git), new Lock()) { OpenMenu = (items, _, _) => Menu = items, PillAt = (x, _) => x > 0 ? Window.Focused : null };
        }

        /// <summary>A repository key no other test uses.</summary>
        public string Repository(string name = "notebooks") => Path.Combine(Tmp.Path, name, ".git");

        /// <summary>Puts the focused pane in a repository that stands as <paramref name="kind"/>.</summary>
        public GitTrustState In(GitTrustKind kind, string? repository = null, params GitSetting[] settings)
        {
            var state = new GitTrustState(kind, repository ?? Repository(), settings.Length > 0 ? settings : [GitTrustTesting.Filter]);
            var repo = Git.RepoFor(Path.Combine(Tmp.Path, "cwd-" + Guid.NewGuid().ToString("N")[..6]));
            repo.Trust = state;
            Tracks.Track(Window.Focused).Repo = repo;
            return state;
        }

        public void Tick() => Trust.Tick(_now += 1000);

        /// <summary>Lets the background work finish and takes its results, as the window's loop does.</summary>
        public void Settle()
        {
            for (int i = 0; i < 1500 && Jobs.Busy; i++)
            {
                Jobs.Drain();
                Thread.Sleep(10);
            }
            Jobs.Drain();
        }

        public void Dispose()
        {
            Window.Dispose();
            Tmp.Dispose();
        }
    }

    [Test]
    public async Task The_bar_asks_once_about_a_repository_that_is_not_plain()
    {
        // Arrange
        using var f = new Fixture();
        using var second = new Fixture();
        var state = f.In(GitTrustKind.Asks, null, new GitSetting("filter", "strip", "clean", "tools/strip-secrets.sh"), new GitSetting("hook", "x", "command", "scripts/reindex"));
        second.In(GitTrustKind.Asks, state.Repository);

        // Act: the same repository in a second window, then the first window again
        f.Tick();
        second.Tick();
        var shown = f.Bar.Current;

        // Assert
        await Assert.That(shown!.Key).IsEqualTo(GitTrustQuestion.Key);
        await Assert.That(shown.Text).IsEqualTo("Trust this repository?");
        await Assert.That(shown.Detail).StartsWith("filter.strip.clean → tools/strip-secrets.sh, hook.x.command → scripts/reindex in its git config");
        await Assert.That(shown.Buttons.Select(b => b.Label)).IsEquivalentTo(GitTrustQuestion.Answers, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(shown.Buttons.Any(b => b.Primary)).IsFalse();
        await Assert.That(second.Bar.Current).IsNull();
        await Assert.That(f.Window.Pastes).IsEmpty();
        await Assert.That(f.Window.Inputs).IsEmpty();
    }

    [Test]
    public async Task It_waits_while_something_else_is_on_the_bar_and_is_not_asked_without_git_status()
    {
        // Arrange
        using var f = new Fixture();
        using var off = new Fixture(new Settings { GitStatus = false });
        f.In(GitTrustKind.Asks);
        off.In(GitTrustKind.Asks, off.Repository("other"));
        f.Bar.Show(new InfoBarMessage { Key = "paste:1", Priority = 20, Text = "Paste 3 lines?" }, f.Window.Theme, 0);

        // Act
        f.Tick();
        off.Tick();
        bool whileBusy = f.Bar.Contains(GitTrustQuestion.Key);
        f.Bar.Remove("paste:1", 0);
        f.Tick();

        // Assert
        await Assert.That(whileBusy).IsFalse();
        await Assert.That(f.Bar.Current!.Key).IsEqualTo(GitTrustQuestion.Key);
        await Assert.That(off.Bar.Current).IsNull();
    }

    [Test]
    [Arguments(0, nameof(GitTrustAnswer.Trusted))]
    [Arguments(2, nameof(GitTrustAnswer.Declined))]
    public async Task An_answer_is_kept_takes_the_bar_away_and_has_every_status_read_again(int button, string answer)
    {
        var expected = Enum.Parse<GitTrustAnswer>(answer);

        // Arrange
        using var f = new Fixture();
        var state = f.In(GitTrustKind.Asks);
        f.Tick();
        f.Tracks.ScanAt = long.MaxValue;

        // Act
        f.Bar.Current!.Buttons[button].Run();
        f.Tick();

        // Assert
        await Assert.That(GitTrustStore.Default.Lookup(state.Repository!)).IsEqualTo(expected);
        await Assert.That(f.Bar.Current).IsNull();
        await Assert.That(f.Tracks.ScanAt).IsEqualTo(0);
        await Assert.That(f.Git.Repos.Values.All(repo => repo.State.Wanted)).IsTrue();
        await Assert.That(f.Window.Toasts.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Closing_the_bar_keeps_no_answer_and_does_not_ask_again_this_run()
    {
        // Arrange
        using var f = new Fixture();
        var state = f.In(GitTrustKind.Asks);
        f.Tick();

        // Act
        f.Bar.Current!.Dismissed!();
        f.Tick();

        // Assert
        await Assert.That(f.Bar.Current).IsNull();
        await Assert.That(GitTrustStore.Default.Lookup(state.Repository!)).IsNull();
    }

    [Test]
    public async Task Show_all_lists_every_setting_as_plain_text_and_leaves_the_question_up()
    {
        // Arrange
        using var f = new Fixture();
        f.In(GitTrustKind.Asks, null, new GitSetting("filter", "strip", "clean", "tools/strip\u001b[2J-secrets.sh"), new GitSetting("core", null, "sshcommand", "ssh -i \u202ekey"),
            new GitSetting("include", null, "path", "../x"));
        f.Tick();

        // Act
        f.Bar.Current!.Buttons[1].Run();
        var (commands, options) = f.Window.Palette!.Value;

        // Assert: nothing is started for it; the list is the palette's
        await Assert.That(commands.Select(c => c.Title)).IsEquivalentTo(new[] { "filter.strip.clean = tools/strip [2J-secrets.sh", "core.sshcommand = ssh -i \ufffdkey", "include.path = ../x" },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(options.Noun).IsEqualTo("settings");
        await Assert.That(f.Bar.Current!.Key).IsEqualTo(GitTrustQuestion.Key);
        await Assert.That(f.Window.Spawned).IsEmpty();
        await Assert.That(f.Window.Splits).IsEmpty();
    }

    [Test]
    [Arguments(nameof(GitTrustKind.Asks), "Trust This Repository|Keep Branch Only for This Repository|Show the Settings That Aren't Plain…")]
    [Arguments(nameof(GitTrustKind.Declined), "Trust This Repository|Show the Settings That Aren't Plain…")]
    [Arguments(nameof(GitTrustKind.Answered), "Stop Trusting This Repository|Show the Settings That Aren't Plain…")]
    [Arguments(nameof(GitTrustKind.Used), "Stop Trusting This Repository|Show the Settings That Aren't Plain…")]
    [Arguments(nameof(GitTrustKind.Plain), "")]
    [Arguments(nameof(GitTrustKind.Folder), "")]
    public async Task The_palette_and_the_pill_s_menu_offer_what_fits_the_repository(string kind, string expected)
    {
        // Arrange
        using var f = new Fixture();
        f.In(Enum.Parse<GitTrustKind>(kind));
        var palette = new List<Command>();
        string[] titles = expected.Length == 0 ? [] : expected.Split('|');

        // Act
        f.Trust.AddCommands(palette);
        bool onPill = f.Trust.PillMenu(10, 10), besideIt = f.Trust.PillMenu(-1, 10);

        // Assert
        await Assert.That(palette.Select(c => c.Title)).IsEquivalentTo(titles, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(palette.All(c => c.Category == "Git")).IsTrue();
        await Assert.That(onPill).IsEqualTo(titles.Length > 0);
        await Assert.That(besideIt).IsFalse();
        await Assert.That((f.Menu ?? []).Select(i => i.Label)).IsEquivalentTo(titles, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Stop_trusting_keeps_the_branch_only_from_then_on()
    {
        // Arrange
        using var f = new Fixture();
        var state = f.In(GitTrustKind.Used);
        GitTrustStore.Default.NoteUsed(state.Repository!);
        var palette = new List<Command>();
        f.Trust.AddCommands(palette);

        // Act
        palette.Single(c => c.Title == "Stop Trusting This Repository").Run!();

        // Assert: an answer, so a git command typed there later doesn't bring the trust back
        await Assert.That(GitTrustStore.Default.Lookup(state.Repository!)).IsEqualTo(GitTrustAnswer.Declined);
    }

    [Test]
    public async Task A_click_on_the_prompt_s_mark_brings_the_question_back_after_keep_branch_only()
    {
        // Arrange
        using var f = new Fixture();
        f.In(GitTrustKind.Asks);
        f.Tick();
        f.Bar.Current!.Buttons[2].Run();
        f.In(GitTrustKind.Declined); // what the next status job says
        f.Tick();
        bool gone = f.Bar.Current is null;

        // Act
        f.Trust.AskAgain(f.Window.Focused);

        // Assert
        await Assert.That(gone).IsTrue();
        await Assert.That(f.Bar.Current!.Key).IsEqualTo(GitTrustQuestion.Key);
        await Assert.That(f.Window.Pastes).IsEmpty();
        await Assert.That(f.Window.Inputs).IsEmpty();
    }

    /// <summary>What the shell integration sends around a command: the prompt, the keyed command line, its end, and the keyed folder.</summary>
    private static void TypeCommand(Pane pane, string line, string folder, string? key = "k1", int exit = 0)
    {
        string keyed = key is null ? "" : $"key={key};";
        string cwd = key is null ? "" : $";key={key}";
        pane.Term.Feed(Encoding.UTF8.GetBytes(
            $"\e]7;file://{Environment.MachineName}{folder}{cwd}\e\\\e]133;A\e\\$ \e]133;B\e\\{line}\r\n\e]133;C;{keyed}cmdline_url={Uri.EscapeDataString(line)}\e\\out\r\n\e]133;D;{exit}\e\\"));
    }

    /// <summary>A repository with a content filter of its own, and the folder to type in.</summary>
    private static TempRepo Filtered()
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "hello\n");
        repo.CommitAll("init");
        repo.Git("config", "filter.strip.clean", "tools/strip-secrets.sh");
        return repo;
    }

    [Test]
    public async Task A_git_command_typed_at_the_pane_s_own_shell_trusts_the_repository_it_ran_in()
    {
        // Arrange
        using var f = new Fixture();
        using var repo = Filtered();
        var pane = f.Window.Focused;
        pane.Term.TrustShellKey("k1");
        f.Tick(); // the first look only counts what is there

        // Act
        TypeCommand(pane, "git status", repo.Dir);
        f.Tick();
        f.Settle();
        var read = GitTrust.WorkTree(GitHead.Find(repo.Dir)!);

        // Assert
        await Assert.That(GitTrustStore.Default.Lookup(GitTrustStore.Key(Path.Combine(repo.Dir, ".git")))).IsEqualTo(GitTrustAnswer.Used);
        await Assert.That(read.Ok).IsTrue();
        await Assert.That(read.Trust!.Kind).IsEqualTo(GitTrustKind.Used);
    }

    [Test]
    [Arguments("git status", null, true)]            // no key: anything printed in the pane can send that
    [Arguments("git config --list", "k1", true)]     // not a command that counts
    [Arguments("git status", "k1", false)]           // the setting is off
    public async Task Nothing_is_trusted_from_a_report_without_the_key_another_command_or_with_the_setting_off(string line, string? key, bool setting)
    {
        // Arrange
        using var f = new Fixture(new Settings { GitTrustAfterCommand = setting });
        using var repo = Filtered();
        var pane = f.Window.Focused;
        pane.Term.TrustShellKey("k1");
        f.Tick();

        // Act
        TypeCommand(pane, line, repo.Dir, key);
        f.Tick();
        f.Settle();

        // Assert
        await Assert.That(GitTrustStore.Default.Lookup(GitTrustStore.Key(Path.Combine(repo.Dir, ".git")))).IsNull();
        await Assert.That(GitTrust.WorkTree(GitHead.Find(repo.Dir)!).Blocked).IsEqualTo(GitTrust.UntrustedReason);
    }

    [Test]
    public async Task Two_commands_between_two_looks_trust_nothing_because_the_folder_may_have_changed()
    {
        // Arrange
        using var f = new Fixture();
        using var repo = Filtered();
        var pane = f.Window.Focused;
        pane.Term.TrustShellKey("k1");
        f.Tick();

        // Act: git ran somewhere, then another command moved the shell into the repository
        TypeCommand(pane, "git status", Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));
        TypeCommand(pane, "cd repo", repo.Dir);
        f.Tick();
        f.Settle();

        // Assert
        await Assert.That(GitTrustStore.Default.Lookup(GitTrustStore.Key(Path.Combine(repo.Dir, ".git")))).IsNull();
    }
}
