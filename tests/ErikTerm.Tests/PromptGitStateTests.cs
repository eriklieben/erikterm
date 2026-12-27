using System.Text.RegularExpressions;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The git segment: git's status, the states read from the git directory, the text and colour of the block, the checks, the drift and the merged hint.</summary>
public partial class PromptGitStateTests
{
    private const string Sha = "9a3f2c1d4e5f60718293a4b5c6d7e8f901234567";
    private const string OtherSha = "1111111111111111111111111111111111111111";

    [GeneratedRegex(@"\e\[[0-9;]*m|\e\]8;[^\e]*\e\\")]
    private static partial Regex Escapes();

    private static string Visible(string text) => Escapes().Replace(text, "");

    /// <summary>A repository in a temp folder: .git with HEAD on <paramref name="branch"/> (or detached at <see cref="Sha"/>).</summary>
    private static (PromptTempDir Tmp, GitHead Head) Repo(string? branch = "main", Action<PromptTempDir>? setup = null)
    {
        var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".git", "HEAD"), branch is null ? Sha + "\n" : $"ref: refs/heads/{branch}\n");
        setup?.Invoke(tmp);
        return (tmp, GitHead.Find(tmp.Path)!);
    }

    private static string Git(PromptBuilder builder, GitPromptInfo info, GitHead head, GitSegmentOptions? o = null, bool nerd = true) =>
        Text(builder.GitSegment(info, GitFacts.Read(head, wantHost: true), head, o ?? new GitSegmentOptions(), nerd));

    private static string Text(Segment s) => string.Concat(s.Runs.Select(r => r.Text));

    private static PromptBuilder Builder(IPromptCiSource? ci = null) => new(new NoGit(), _ => null, ci);

    private sealed class NoGit : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => null;
    }

    // ---- git status --porcelain=v2 ----------------------------------------------------------------------------------

    [Test]
    public async Task Porcelain_v2_counts_the_index_and_the_work_tree_apart()
    {
        // Arrange
        const string status = $"""
            # branch.oid {Sha}
            # branch.head main
            # branch.upstream origin/main
            # branch.ab +2 -3
            # stash 4
            1 M. N... 100644 100644 100644 aaa bbb src/a.cs
            1 .M N... 100644 100644 100644 aaa bbb src/b.cs
            1 MD N... 100644 100644 100644 aaa bbb src/c.cs
            1 A. N... 000000 100644 100644 aaa bbb src/new.cs
            2 R. N... 100644 100644 100644 aaa bbb R100 src/d.cs	src/old.cs
            u UU N... 100644 100644 100644 100644 aaa bbb ccc conflict.cs
            ? new.txt
            ? other.txt
            """;

        // Act
        var st = GitStatusInfo.Parse(status)!;

        // Assert
        await Assert.That((st.Upstream, st.UpstreamGone, st.Ahead, st.Behind, st.Stash)).IsEqualTo(("origin/main", false, 2, 3, (int?)4));
        await Assert.That((st.Staging.Added, st.Staging.Modified, st.Staging.Deleted, st.Staging.Unmerged, st.Staging.Untracked)).IsEqualTo((1, 3, 0, 1, 0));
        await Assert.That((st.Working.Added, st.Working.Modified, st.Working.Deleted, st.Working.Unmerged, st.Working.Untracked)).IsEqualTo((0, 1, 1, 1, 2));
    }

    [Test]
    public async Task During_a_merge_a_file_both_sides_added_is_one_conflict()
    {
        // Arrange
        const string status = """
            # branch.head main
            u AA N... 000000 100644 100644 100644 aaa bbb ccc both.cs
            """;

        // Act
        var merging = GitStatusInfo.Parse(status, merging: true)!;
        var not = GitStatusInfo.Parse(status)!;

        // Assert
        await Assert.That((merging.Staging.Unmerged, merging.Working.Changed)).IsEqualTo((1, false));
        await Assert.That((not.Staging.Added, not.Working.Added)).IsEqualTo((1, 1));
    }

    [Test]
    [Arguments("# branch.head main\n", null, false)]
    [Arguments("# branch.head main\n# branch.upstream origin/main\n", "origin/main", true)]
    [Arguments("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -0\n", "origin/main", false)]
    public async Task An_upstream_without_a_comparison_is_gone(string status, string? upstream, bool gone)
    {
        // Arrange
        string text = status;

        // Act
        var st = GitStatusInfo.Parse(text)!;

        // Assert
        await Assert.That((st.Upstream, st.UpstreamGone, st.Stash)).IsEqualTo((upstream, gone, (int?)null));
    }

    [Test]
    public async Task Without_show_stash_the_stash_is_counted_from_its_reflog()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("logs", "refs", "stash"), "a b c\nd e f\n\n");

        // Act
        int stash = PromptGit.StashFromReflog(tmp.Path);
        int none = PromptGit.StashFromReflog(Path.Combine(tmp.Path, "missing"));

        // Assert
        await Assert.That((stash, none)).IsEqualTo((2, 0));
    }

    [Test]
    public async Task The_stamp_moves_when_a_stash_is_made()
    {
        // Arrange
        var (tmp, _) = Repo();
        using var dir = tmp;
        string log = tmp.File(Path.Combine(".git", "logs", "refs", "stash"), "x\n");
        long before = GitHead.Find(tmp.Path)!.Stamp;

        // Act
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddSeconds(5));
        long after = GitHead.Find(tmp.Path)!.Stamp;

        // Assert
        await Assert.That(after).IsNotEqualTo(before);
    }

    // ---- The block's text ------------------------------------------------------------------------------------------

    [Test]
    [Arguments(0, 0, true, false, " ≡")]
    [Arguments(2, 0, true, false, " ↑2")]
    [Arguments(0, 3, true, false, " ↓3")]
    [Arguments(2, 3, true, false, " ↑2 ↓3")]
    [Arguments(0, 0, true, true, " ≢")]
    [Arguments(0, 0, false, false, "")]
    public async Task The_branch_status_follows_the_upstream(int ahead, int behind, bool upstream, bool gone, string expected)
    {
        // Arrange
        var (tmp, head) = Repo();
        using var _ = tmp;
        var st = new GitStatusInfo { Upstream = upstream ? "origin/main" : null, UpstreamGone = gone, Ahead = ahead, Behind = behind };

        // Act
        string text = Git(Builder(), new GitPromptInfo("main", false, st, 0, 0), head);

        // Assert
        await Assert.That(text).IsEqualTo(" main" + expected);
    }

    [Test]
    public async Task Staged_changed_untracked_and_conflicted_files_are_counted_with_the_git_pills_signs()
    {
        // Arrange
        var (tmp, head) = Repo();
        using var _ = tmp;
        var st = new GitStatusInfo
        {
            Working = new GitCounts { Untracked = 1, Modified = 3, Deleted = 1 },
            Staging = new GitCounts { Added = 2, Unmerged = 1 },
            Stash = 2,
        };
        var info = new GitPromptInfo("main", false, st, 0, 0);

        // Act
        string nerd = Git(Builder(), info, head);
        string plain = Git(Builder(), info, head, nerd: false);
        string noUntracked = Git(Builder(), info, head, new GitSegmentOptions { ShowUntracked = false, ShowStaging = false, ShowStash = false });

        // Assert
        await Assert.That(nerd).IsEqualTo("\uE0A0 main +2 \uF040 4 \uEA7F 1 !1 \uEB4B 2");
        await Assert.That(plain).IsEqualTo("main +2 ●4 ?1 !1 stash 2");
        await Assert.That(noUntracked).IsEqualTo("\uE0A0 main \uF040 4 !1");
    }

    [Test]
    [Arguments(true, false, false, 3)]
    [Arguments(false, true, false, 1)]
    [Arguments(false, false, true, 2)]
    [Arguments(false, false, false, 4)]
    [Arguments(false, true, true, 1)]
    public async Task The_colour_is_yellow_with_changes_red_behind_green_ahead_and_blue_otherwise(bool dirty, bool behind, bool ahead, int color)
    {
        // Arrange
        var (tmp, head) = Repo();
        using var _ = tmp;
        var st = new GitStatusInfo
        {
            Upstream = "origin/main", Ahead = ahead ? 1 : 0, Behind = behind ? 1 : 0,
            Working = dirty ? new GitCounts { Modified = 1 } : default,
        };

        // Act
        var segment = Builder().GitSegment(new GitPromptInfo("main", false, st, 0, 0), GitFacts.Read(head), head, new GitSegmentOptions(), true);

        // Assert
        await Assert.That((segment.Color, segment.Surface)).IsEqualTo((color, false));
    }

    [Test]
    public async Task A_long_branch_keeps_its_start_and_its_end()
    {
        // Arrange
        var (tmp, head) = Repo("feat/a-very-long-branch-name");
        using var _ = tmp;

        // Act
        string text = Git(Builder(), new GitPromptInfo(head.Branch, false, null, 0, 0), head, new GitSegmentOptions { BranchMaxLength = 10 }, nerd: false);

        // Assert
        await Assert.That(text).IsEqualTo("feat/…name");
    }

    // ---- States from the git directory -----------------------------------------------------------------------------

    [Test]
    public async Task A_rebase_shows_the_branch_what_it_goes_onto_and_the_step()
    {
        // Arrange
        var (tmp, head) = Repo(null, t =>
        {
            t.File(Path.Combine(".git", "refs", "heads", "main"), OtherSha + "\n");
            t.File(Path.Combine(".git", "rebase-merge", "head-name"), "refs/heads/feat/x\n");
            t.File(Path.Combine(".git", "rebase-merge", "onto"), OtherSha + "\n");
            t.File(Path.Combine(".git", "rebase-merge", "msgnum"), "2\n");
            t.File(Path.Combine(".git", "rebase-merge", "end"), "5\n");
        });
        using var _ = tmp;

        // Act
        var facts = GitFacts.Read(head);
        string text = Git(Builder(), new GitPromptInfo(head.Branch, true, null, 0, 0), head);
        string plain = Git(Builder(), new GitPromptInfo(head.Branch, true, null, 0, 0), head, nerd: false);

        // Assert
        await Assert.That(facts.State).IsEqualTo(new GitOpState(GitOperation.Rebase, "feat/x", "main", null, 2, 5));
        await Assert.That(text).IsEqualTo(" feat/x onto  main 2/5");
        await Assert.That(plain).IsEqualTo("rebase feat/x onto main 2/5");
    }

    [Test]
    public async Task An_am_style_rebase_counts_next_of_last_and_an_unknown_onto_is_a_short_sha()
    {
        // Arrange
        var (tmp, head) = Repo(null, t =>
        {
            t.File(Path.Combine(".git", "rebase-apply", "head-name"), "refs/heads/topic\n");
            t.File(Path.Combine(".git", "rebase-apply", "onto"), OtherSha + "\n");
            t.File(Path.Combine(".git", "rebase-apply", "next"), "1\n");
            t.File(Path.Combine(".git", "rebase-apply", "last"), "3\n");
        });
        using var _ = tmp;

        // Act
        var facts = GitFacts.Read(head);

        // Assert
        await Assert.That(facts.State).IsEqualTo(new GitOpState(GitOperation.Rebase, "topic", "1111111", null, 1, 3));
    }

    [Test]
    public async Task A_merge_shows_the_branch_coming_in()
    {
        // Arrange
        var (tmp, head) = Repo("main", t =>
        {
            t.File(Path.Combine(".git", "MERGE_HEAD"), OtherSha + "\n");
            t.File(Path.Combine(".git", "MERGE_MSG"), "Merge branch 'feat/login'\n\n# Conflicts:\n");
        });
        using var _ = tmp;

        // Act
        string text = Git(Builder(), new GitPromptInfo("main", false, null, 0, 0), head);
        string off = Git(Builder(), new GitPromptInfo("main", false, null, 0, 0), head, new GitSegmentOptions { ShowState = false });

        // Assert
        await Assert.That(text).IsEqualTo(" main ← feat/login");
        await Assert.That(off).IsEqualTo(" main");
        await Assert.That(GitFacts.MergeTheirs("Merge remote-tracking branch 'origin/main'")).IsEqualTo("origin/main");
    }

    [Test]
    [Arguments("CHERRY_PICK_HEAD", " 1111111 onto  main")]
    [Arguments("REVERT_HEAD", " 1111111 onto  main")]
    [Arguments("BISECT_LOG", "bisect  main")]
    public async Task Cherry_pick_revert_and_bisect_show_in_the_head(string file, string expected)
    {
        // Arrange
        var (tmp, head) = Repo("main", t => t.File(Path.Combine(".git", file), OtherSha + "\n"));
        using var _ = tmp;

        // Act
        string text = Git(Builder(), new GitPromptInfo("main", false, null, 0, 0), head);

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task A_detached_head_shows_its_tag_from_packed_refs_or_its_short_commit()
    {
        // Arrange
        var (tmp, head) = Repo(null);
        using var _ = tmp;
        var info = new GitPromptInfo(head.Branch, true, null, 0, 0);
        string bare = Git(Builder(), info, head);

        // Act
        tmp.File(Path.Combine(".git", "packed-refs"), $"# pack-refs with: peeled fully-peeled sorted\n{OtherSha} refs/tags/v1.0.0\n^{Sha}\n");
        File.SetLastWriteTimeUtc(Path.Combine(tmp.Path, ".git", "packed-refs"), DateTime.UtcNow.AddSeconds(10));
        string tagged = Git(Builder(), info, GitHead.Find(tmp.Path)!);

        // Assert
        await Assert.That(bare).IsEqualTo(" " + head.Branch);
        await Assert.That(tagged).IsEqualTo(" v1.0.0");
    }

    [Test]
    public async Task A_loose_lightweight_tag_is_found()
    {
        // Arrange
        var (tmp, head) = Repo(null, t => t.File(Path.Combine(".git", "refs", "tags", "release", "2"), Sha + "\n"));
        using var _ = tmp;

        // Act
        var facts = GitFacts.Read(head);

        // Assert
        await Assert.That(facts.Tag).IsEqualTo("release/2");
    }

    [Test]
    public async Task A_linked_worktree_is_marked_and_the_worktrees_are_counted()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("main", ".git", "HEAD"), "ref: refs/heads/main\n");
        string common = Path.Combine(tmp.Path, "main", ".git");
        tmp.File(Path.Combine("main", ".git", "worktrees", "wt1", "HEAD"), "ref: refs/heads/feat\n");
        tmp.File(Path.Combine("main", ".git", "worktrees", "wt1", "commondir"), "../..\n");
        tmp.Sub("main", ".git", "worktrees", "wt2");
        tmp.File(Path.Combine("wt1", ".git"), "gitdir: " + Path.Combine(common, "worktrees", "wt1") + "\n");
        var linked = GitHead.Find(Path.Combine(tmp.Path, "wt1"))!;
        var main = GitHead.Find(Path.Combine(tmp.Path, "main"))!;

        // Act
        string text = Git(Builder(), new GitPromptInfo("feat", false, null, 0, 0), linked);

        // Assert
        await Assert.That((GitFacts.Read(main).IsWorktree, GitFacts.Read(main).WorktreeCount)).IsEqualTo((false, 2));
        await Assert.That(text).IsEqualTo("  feat  2");
    }

    // ---- Remotes and checks -------------------------------------------------------------------------------------------

    [Test]
    [Arguments("git@github.com:eriklieben/erikterm.git", "GitHub")]
    [Arguments("https://dev.azure.com/org/proj/_git/repo", "AzureDevOps")]
    [Arguments("https://org.visualstudio.com/proj/_git/repo", "AzureDevOps")]
    [Arguments("git@gitlab.com:group/app.git", "GitLab")]
    [Arguments("https://bitbucket.org/team/app.git", "Bitbucket")]
    [Arguments("https://codeberg.org/me/app", "Codeberg")]
    [Arguments("ssh://git@example.com/app.git", "Other")]
    public async Task The_remote_url_gives_the_host(string url, string host)
    {
        // Arrange
        string u = url;

        // Act
        var found = GitFacts.HostOfUrl(u);

        // Assert
        await Assert.That(found.ToString()).IsEqualTo(host);
    }

    [Test]
    public async Task The_upstream_host_icon_is_off_by_default_and_comes_from_the_config()
    {
        // Arrange
        var (tmp, head) = Repo("feat/x", t => t.File(Path.Combine(".git", "config"),
            "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = git@github.com:eriklieben/erikterm.git\n[branch \"feat/x\"]\n\tremote = origin\n"));
        using var _ = tmp;
        var info = new GitPromptInfo("feat/x", false, new GitStatusInfo { Upstream = "origin/feat/x" }, 0, 0);

        // Act
        string off = Git(Builder(), info, head);
        string on = Git(Builder(), info, head, new GitSegmentOptions { ShowUpstreamIcon = true });

        // Assert
        await Assert.That(off).IsEqualTo("\uE0A0 feat/x ≡");
        await Assert.That(on).IsEqualTo("\uF408 \uE0A0 feat/x ≡");
    }

    [Test]
    [Arguments("Pass", " ✓")]
    [Arguments("Fail", " ✗")]
    [Arguments("Running", " ○")]
    public async Task The_checks_follow_ahead_and_behind_without_changing_the_colour(string markName, string glyph)
    {
        // Arrange
        var mark = Enum.Parse<PromptCiMark>(markName);
        var (tmp, head) = Repo();
        using var _ = tmp;
        var board = new PromptCiBoard();
        board.Publish(head.Root, "main", mark, Environment.TickCount64);
        var st = new GitStatusInfo { Upstream = "origin/main", Ahead = 1 };

        // Act
        var segment = Builder(board).GitSegment(new GitPromptInfo("main", false, st, 0, 0), GitFacts.Read(head), head, new GitSegmentOptions(), true);
        string off = Git(Builder(board), new GitPromptInfo("main", false, st, 0, 0), head, new GitSegmentOptions { ShowCi = false });

        // Assert
        await Assert.That(Text(segment)).IsEqualTo(" main ↑1" + glyph);
        await Assert.That(segment.Color).IsEqualTo(PromptRender.Green);
        await Assert.That(off).IsEqualTo(" main ↑1");
    }

    [Test]
    public async Task Stale_checks_are_left_out()
    {
        // Arrange
        var board = new PromptCiBoard();
        board.Publish("/repo/", "main", PromptCiMark.Pass, now: 1_000);

        // Act
        var fresh = board.Get("/repo", "main", now: 30_000);
        var stale = board.Get("/repo", "main", now: 1_000 + 61_000);

        // Assert
        await Assert.That(fresh).IsEqualTo(PromptCiMark.Pass);
        await Assert.That(stale).IsNull();
    }

    // ---- Azure and Angular ---------------------------------------------------------------------------------------------

    [Test]
    public async Task The_default_azure_subscription_is_read_past_the_byte_order_mark()
    {
        // Arrange
        byte[] json = [0xEF, 0xBB, 0xBF, .. """{"subscriptions":[{"name":"Dev","isDefault":false},{"name":"Production","isDefault":true}]}"""u8];

        // Act
        string? name = AzureProfile.DefaultName(json);

        // Assert
        await Assert.That(name).IsEqualTo("Production");
    }

    [Test]
    public async Task The_az_segment_reads_the_profile_from_the_config_dir()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("az", "azureProfile.json"), """{"subscriptions":[{"name":"A very long subscription name","isDefault":true}]}""");
        string cwd = tmp.Sub("work");
        var builder = new PromptBuilder(new NoGit(), name => name == "AZURE_CONFIG_DIR" ? Path.Combine(tmp.Path, "az") : null);
        var settings = new PromptSettings { Preset = PromptPreset.Plain, Names = ["az"] };

        // Act
        string text = builder.Prompt(new PromptInput(PromptShell.Fish, cwd, 0, null, 0, null, DateTime.Now) { First = true }, settings);

        // Assert
        await Assert.That(Visible(text.Split('\x1f')[0])).StartsWith("\U000F0805 A very long subscri…");
    }

    [Test]
    public async Task The_angular_version_comes_from_the_installed_core_package()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File("angular.json", "{}");
        tmp.File(Path.Combine("node_modules", "@angular", "core", "package.json"), """{"name":"@angular/core","version":"19.2.1"}""");
        string cwd = tmp.Sub("src", "app");

        // Act
        string? version = AngularVersion.Resolve(cwd, tmp.Path);
        string? none = AngularVersion.Resolve(tmp.Sub("other"), Path.Combine(tmp.Path, "other"));

        // Assert
        await Assert.That(version).IsEqualTo("19.2.1");
        await Assert.That(none).IsNull();
    }
}
