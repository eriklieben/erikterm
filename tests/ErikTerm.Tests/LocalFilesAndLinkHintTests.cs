using System.Text;
using ErikTerm.App;
using ErikTerm.App.Automations;
using ErikTerm.App.Compare;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Session;
using ErikTerm.Ui;
using ErikTerm.Ui.Compare;
using static ErikTerm.Tests.CompareFixtures;

namespace ErikTerm.Tests;

/// <summary>Which folder <see cref="StateFolder"/> closes to others: a real one of the user's own, and no other.</summary>
public class StateFolderRuleTests
{
    private const int Folder = UnixFiles.S_IFDIR, Link = UnixFiles.S_IFLNK, File = UnixFiles.S_IFREG;

    [Test]
    [Arguments(Folder | 0x1ED, 1000u, true)]    // 0755: others can list it
    [Arguments(Folder | 0x1E8, 1000u, true)]    // 0750: the group can
    [Arguments(Folder | 0x1C1, 1000u, true)]    // 0701: others can pass through
    [Arguments(Folder | 0x1C0, 1000u, false)]   // 0700 already
    [Arguments(Folder | 0x1ED, 0u, false)]      // somebody else's
    [Arguments(Link | 0x1FF, 1000u, false)]     // a link: where it points is the user's arrangement
    [Arguments(File | 0x1A4, 1000u, false)]     // not a folder
    public async Task Only_a_folder_of_the_users_own_that_is_open_to_others_is_closed(int mode, uint owner, bool expected)
    {
        // Arrange
        var info = new UnixFiles.Info(mode, owner);

        // Act
        bool closes = StateFolder.NeedsClosing(info, user: 1000);

        // Assert
        await Assert.That(closes).IsEqualTo(expected);
    }

    [Test]
    public async Task A_folder_that_cannot_be_examined_is_left_alone()
    {
        // Act
        bool closes = StateFolder.NeedsClosing(null, user: 1000);

        // Assert
        await Assert.That(closes).IsFalse();
    }
}

/// <summary>The state folder is the user's alone, whichever part of erikterm makes it first, and so is what they write into it.</summary>
[RunOn(OS.Linux | OS.MacOS)]
public class StateFolderTests
{
    private const UnixFileMode UserOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode UserOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Shared = UserOnlyFolder | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>The parts of erikterm that make the state folder, each given the folder to make.</summary>
    private static readonly Dictionary<string, Action<string>> Creators = new()
    {
        ["crash log"] = state => CrashLog.Write("test", null, stateHome: Path.GetDirectoryName(state)),
        ["shell integration"] = state => ShellIntegration.Prepare(state),
        ["automation state"] = state => new AutomationStore(Path.Combine(state, AutomationStore.FileName)).Save("nightly", new AutomationRecord { Since = 1 }),
        ["automation claim"] = state => new AutomationStore(Path.Combine(state, AutomationStore.FileName)).Claim("nightly", slot: 5, now: 5),
        ["automation log"] = state => new AutomationLog(Path.Combine(state, AutomationLog.FileName)).Append(new AutomationLogEntry()),
        ["session"] = state => SessionStore.Save(Path.Combine(state, "session.json"), new SessionFile()),
        ["history"] = state => new RecentHistory().Save(Path.Combine(state, "history.json")),
        ["review comments"] = state => new ReviewCommentHost(state).Save("/repo", "main", [new ReviewComment(1, "a.ts", ReviewCommentSide.New, 1, 1, ["x"], "note", null)]),
    };

    private sealed class Home : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("erikterm-state").FullName;

        /// <summary>The state folder as CrashLog places it under a state home: <c>erikterm</c>.</summary>
        public string State => Path.Combine(Root, "state", "erikterm");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    [Test]
    [Arguments("crash log")]
    [Arguments("shell integration")]
    [Arguments("automation state")]
    [Arguments("automation claim")]
    [Arguments("automation log")]
    [Arguments("session")]
    [Arguments("history")]
    [Arguments("review comments")]
    public async Task Whoever_makes_the_state_folder_makes_it_for_the_user_alone(string creator)
    {
        // Arrange
        using var home = new Home();

        // Act
        Creators[creator](home.State);

        // Assert
        await Assert.That(UnixModes.Of(home.State)).IsEqualTo(UserOnlyFolder);
        await Assert.That(Directory.EnumerateFileSystemEntries(home.State).Any()).IsTrue();
    }

    [Test]
    [Arguments("crash log")]
    [Arguments("shell integration")]
    [Arguments("automation state")]
    [Arguments("automation claim")]
    [Arguments("automation log")]
    [Arguments("session")]
    [Arguments("history")]
    [Arguments("review comments")]
    public async Task A_state_folder_an_earlier_version_left_open_to_others_is_closed(string creator)
    {
        // Arrange
        using var home = new Home();
        Directory.CreateDirectory(home.State);
        UnixModes.Set(home.State, Shared);

        // Act
        Creators[creator](home.State);

        // Assert
        await Assert.That(UnixModes.Of(home.State)).IsEqualTo(UserOnlyFolder);
    }

    [Test]
    public async Task A_folder_inside_the_state_folder_that_is_made_first_leaves_both_private()
    {
        // Arrange
        using var home = new Home();

        // Act
        string made = StateFolder.Ensure(home.State, "review-comments");

        // Assert
        await Assert.That(made).IsEqualTo(Path.Combine(home.State, "review-comments"));
        await Assert.That(UnixModes.Of(made)).IsEqualTo(UserOnlyFolder);
        await Assert.That(UnixModes.Of(home.State)).IsEqualTo(UserOnlyFolder);
    }

    [Test]
    public async Task A_state_folder_that_is_a_link_keeps_the_folder_it_points_to_as_it_is()
    {
        // Arrange: the user keeps the state somewhere else and shares that folder on purpose.
        using var home = new Home();
        string elsewhere = Directory.CreateDirectory(Path.Combine(home.Root, "elsewhere")).FullName;
        UnixModes.Set(elsewhere, Shared);
        Directory.CreateDirectory(Path.GetDirectoryName(home.State)!);
        Directory.CreateSymbolicLink(home.State, elsewhere);

        // Act
        StateFolder.Ensure(home.State);

        // Assert
        await Assert.That(UnixModes.Of(elsewhere)).IsEqualTo(Shared);
    }

    [Test]
    public async Task A_folder_that_is_only_created_private_keeps_its_permissions_when_it_exists()
    {
        // Arrange: a folder that isn't erikterm's (an agent's settings folder).
        using var home = new Home();
        string theirs = Directory.CreateDirectory(Path.Combine(home.Root, "agent")).FullName;
        UnixModes.Set(theirs, Shared);

        // Act
        StateFolder.Create(theirs);
        ErikTerm.App.Notifications.PreferencesStore.WriteAtomic(Path.Combine(theirs, "settings.json"), "{}");

        // Assert
        await Assert.That(UnixModes.Of(theirs)).IsEqualTo(Shared);
    }

    [Test]
    public async Task The_automation_state_and_a_claim_are_readable_by_the_user_alone()
    {
        // Arrange
        using var home = new Home();
        var store = new AutomationStore(Path.Combine(home.State, AutomationStore.FileName));

        // Act
        bool saved = store.Save("nightly", new AutomationRecord { Since = 1 });
        bool claimed = store.Claim("nightly", slot: 5, now: 5), again = store.Claim("nightly", slot: 5, now: 6);

        // Assert
        string claims = Path.Combine(home.State, "automation-claims");
        await Assert.That(saved).IsTrue();
        await Assert.That(claimed).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(UnixModes.Of(store.Path)).IsEqualTo(UserOnlyFile);
        await Assert.That(UnixModes.Of(claims)).IsEqualTo(UserOnlyFolder);
        await Assert.That(UnixModes.Of(Path.Combine(claims, "nightly-5"))).IsEqualTo(UserOnlyFile);
        await Assert.That(store.Load().Automations["nightly"].Since).IsEqualTo(1L);
    }
}

/// <summary>Where a save of the merge tool may write: a file of the work tree, never one a link on the way leads to.</summary>
public class MergeSavePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "repo");

    private static Func<string, bool> Links(params string[] folders)
    {
        var set = folders.Select(f => Path.Combine([Root, .. f.Split('/')])).ToHashSet();
        return set.Contains;
    }

    [Test]
    [Arguments("file.txt", null)]
    [Arguments("src/app/file.txt", null)]
    [Arguments("new/folder/file.txt", null)]                // folders that aren't there yet are made
    [Arguments("sub/file.txt", "sub")]
    [Arguments("src/sub/deep/file.txt", "src/sub")]
    [Arguments("src/app/linked/file.txt", "src/app/linked")]
    public async Task A_folder_on_the_way_that_is_a_link_stops_the_save(string path, string? expected)
    {
        // Arrange
        var isLink = Links("sub", "src/sub", "src/app/linked");

        // Act
        string? stopped = MergeHost.LinkOnTheWay(Root, path, isLink);

        // Assert
        await Assert.That(stopped).IsEqualTo(expected);
    }

    [Test]
    public async Task The_file_itself_is_not_asked_about()
    {
        // Arrange: a save replaces the file, whatever it is.
        var asked = new List<string>();

        // Act
        string? stopped = MergeHost.LinkOnTheWay(Root, "src/file.txt", folder => { asked.Add(folder); return false; });

        // Assert
        await Assert.That(stopped).IsNull();
        await Assert.That(asked).IsEquivalentTo([Path.Combine(Root, "src")]);
    }

    [Test]
    [Arguments("../outside.txt")]
    [Arguments("src/../../outside.txt")]
    [Arguments("/etc/outside.txt")]
    [Arguments("src//file.txt")]
    [Arguments("./file.txt")]
    [Arguments("")]
    public async Task A_path_that_is_not_a_plain_name_in_the_work_tree_stops_the_save(string path)
    {
        // Act
        string? stopped = MergeHost.LinkOnTheWay(Root, path, static _ => false);

        // Assert
        await Assert.That(stopped).IsEqualTo(path);
    }
}

/// <summary>The merge tool's save with real files: inside the work tree, through a temporary file of its own.</summary>
[RunOn(OS.Linux | OS.MacOS)]
public class MergeSaveTests
{
    private static readonly byte[] Resolved = "resolved\n"u8.ToArray();

    private sealed class Folders : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("erikterm-save").FullName;
        public string Outside => Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
        public string Work => Directory.CreateDirectory(Path.Combine(Root, "work")).FullName;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    /// <summary>A repository whose merge stopped on <c>sub/file.txt</c>, with <c>sub</c> then replaced by a link to <paramref name="outside"/>.</summary>
    private static TempRepo ConflictBehindALink(string outside)
    {
        var repo = new TempRepo();
        repo.BuildConflict(r => r.Write("sub/file.txt", "base\n"), r => r.Write("sub/file.txt", "theirs\n"), r => r.Write("sub/file.txt", "ours\n"));
        Directory.Delete(Path.Combine(repo.Dir, "sub"), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(repo.Dir, "sub"), outside);
        return repo;
    }

    [Test]
    public async Task A_save_does_not_write_where_a_linked_folder_leads()
    {
        // Arrange
        using var folders = new Folders();
        string outside = folders.Outside;
        using var repo = ConflictBehindALink(outside);
        var host = MergeHost.ForRepository(repo.Dir);

        // Act
        string? problem = host.Save(new MergeEntry("sub/file.txt"), Resolved, stage: false);

        // Assert
        await Assert.That(problem).IsNotNull();
        await Assert.That(problem!).Contains("sub is a link");
        await Assert.That(Directory.EnumerateFileSystemEntries(outside).Any()).IsFalse();
    }

    [Test]
    public async Task Taking_the_deleted_side_does_not_delete_where_a_linked_folder_leads()
    {
        // Arrange
        using var folders = new Folders();
        string outside = folders.Outside, kept = Path.Combine(outside, "file.txt");
        File.WriteAllText(kept, "not the repository's\n");
        using var repo = ConflictBehindALink(outside);
        var host = MergeHost.ForRepository(repo.Dir);

        // Act
        string? problem = host.Save(new MergeEntry("sub/file.txt"), content: null, stage: false);

        // Assert
        await Assert.That(problem).IsNotNull();
        await Assert.That(File.ReadAllText(kept)).IsEqualTo("not the repository's\n");
    }

    [Test]
    public async Task A_save_in_a_real_folder_writes_and_stages_the_file()
    {
        // Arrange
        using var repo = new TempRepo();
        repo.BuildConflict(r => r.Write("sub/file.txt", "base\n"), r => r.Write("sub/file.txt", "theirs\n"), r => r.Write("sub/file.txt", "ours\n"));
        var host = MergeHost.ForRepository(repo.Dir);

        // Act
        string? problem = host.Save(new MergeEntry("sub/file.txt"), Resolved, stage: true);

        // Assert
        await Assert.That(problem).IsNull();
        await Assert.That(repo.Read("sub/file.txt")).IsEqualTo("resolved\n");
        await Assert.That(repo.Git("ls-files", "--unmerged").Trim()).IsEqualTo("");
        await Assert.That(Directory.EnumerateFileSystemEntries(Path.Combine(repo.Dir, "sub")).Count()).IsEqualTo(1);
    }

    [Test]
    public async Task The_content_does_not_go_through_a_file_that_waits_under_a_name_made_from_the_process_id()
    {
        // Arrange: a link under the name an earlier version wrote through.
        using var folders = new Folders();
        string work = folders.Work, target = Path.Combine(work, "file.txt"), elsewhere = Path.Combine(folders.Outside, "elsewhere.txt");
        string waiting = Path.Combine(work, $".file.txt.erikterm-{Environment.ProcessId}");
        File.CreateSymbolicLink(waiting, elsewhere);

        // Act
        MergeHost.WriteAtomic(target, Resolved);

        // Assert
        await Assert.That(File.ReadAllBytes(target).SequenceEqual(Resolved)).IsTrue();
        await Assert.That(new FileInfo(target).LinkTarget).IsNull();
        await Assert.That(File.Exists(elsewhere)).IsFalse();
        await Assert.That(Directory.EnumerateFileSystemEntries(work).Select(f => Path.GetFileName(f)!).Order()).IsEquivalentTo([Path.GetFileName(waiting), "file.txt"]);
    }

    [Test]
    [Arguments(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)]
    [Arguments(UnixFileMode.UserRead | UnixFileMode.UserWrite)]
    public async Task A_saved_file_keeps_the_mode_of_the_one_it_replaces(UnixFileMode mode)
    {
        // Arrange
        using var folders = new Folders();
        string target = Path.Combine(folders.Work, "run.sh");
        File.WriteAllText(target, "old\n");
        UnixModes.Set(target, mode);

        // Act
        MergeHost.WriteAtomic(target, Resolved);

        // Assert
        await Assert.That(UnixModes.Of(target)).IsEqualTo(mode);
        await Assert.That(File.ReadAllBytes(target).SequenceEqual(Resolved)).IsTrue();
    }
}

/// <summary>How the review reads the old side of a file: through the work tree's conversions only where the repository's programs may run.</summary>
public class ReviewRevisionRuleTests
{
    [Test]
    public async Task With_filters_asked_for_a_trusted_repository_reads_through_them()
    {
        // Act
        string[] arguments = GitReviewSource.RevisionArguments("abc123:src/a.txt", filters: true, static () => true);

        // Assert
        await Assert.That(arguments).IsEquivalentTo(["cat-file", "--filters", "abc123:src/a.txt"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task With_filters_asked_for_any_other_repository_reads_the_file_as_stored()
    {
        // Act
        string[] arguments = GitReviewSource.RevisionArguments("abc123:src/a.txt", filters: true, static () => false);

        // Assert
        await Assert.That(arguments).IsEquivalentTo(["show", "--no-textconv", "--end-of-options", "abc123:src/a.txt"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Without_filters_the_file_is_read_as_stored_and_trust_is_not_asked_about()
    {
        // Arrange
        int asked = 0;

        // Act
        string[] arguments = GitReviewSource.RevisionArguments("abc123:src/a.txt", filters: false, () => { asked++; return true; });

        // Assert
        await Assert.That(arguments[0]).IsEqualTo("show");
        await Assert.That(asked).IsEqualTo(0);
    }
}

/// <summary>The review in a real repository whose configuration names programs of its own, which nobody has trusted.</summary>
[RunOn(OS.Linux | OS.MacOS)] // the filter is a shell command
[NotInParallel(Isolation.Processes)]
public class ReviewUntrustedRepositoryTests
{
    /// <summary>
    /// A repository with <c>a.txt</c> changed on a branch and again in the work tree, and a content filter for it that
    /// leaves <paramref name="marker"/> when it runs.
    /// </summary>
    private static TempRepo WithFilter(string marker)
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "base\n");
        repo.Write(".gitattributes", "*.txt filter=mark\n");
        repo.CommitAll("base");
        repo.Git("switch", "-q", "-c", "feature");
        repo.Write("a.txt", "committed\n");
        repo.CommitAll("on the branch"); // listed as a committed file: uncommitted ones are left out of an untrusted repository
        repo.Write("a.txt", "work\n");
        repo.Git("config", "filter.mark.smudge", $"touch '{marker}'; cat");
        return repo;
    }

    [Test]
    public async Task The_old_side_of_an_uncommitted_change_is_read_without_running_the_repositorys_filter()
    {
        // Arrange
        string marker = Path.Combine(Path.GetTempPath(), "erikterm-filter-ran-" + Guid.NewGuid().ToString("N")[..10]);
        using var repo = WithFilter(marker);
        try
        {
            var source = new GitReviewSource(repo.Dir);
            var snapshot = source.Load(null);
            var file = snapshot.WithUncommitted.Single(f => f.Path == "a.txt");

            // Act
            var (left, right) = source.Sides(snapshot, file, new ReviewScope(ReviewScopeKind.Uncommitted));

            // Assert
            await Assert.That(left.Document!.RawLines[0]).IsEqualTo("base\n");
            await Assert.That(right.Document!.RawLines[0]).IsEqualTo("work\n");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    public async Task Conflicts_are_not_predicted_there()
    {
        // Arrange: main and the branch both changed the file.
        string marker = Path.Combine(Path.GetTempPath(), "erikterm-filter-ran-" + Guid.NewGuid().ToString("N")[..10]);
        using var repo = WithFilter(marker);
        try
        {
            repo.CommitAll("feature");
            repo.Git("switch", "-q", "main");
            repo.Write("a.txt", "main\n");
            repo.CommitAll("on main");
            repo.Git("switch", "-q", "feature");
            File.Delete(marker);
            var source = new GitReviewSource(repo.Dir);

            // Act
            var prediction = source.Predict(source.Load(null));

            // Assert
            await Assert.That(prediction.Known).IsFalse();
            await Assert.That(prediction.Note!).StartsWith("Not predicted: ");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            File.Delete(marker);
        }
    }
}

/// <summary>The link hint with a host too long to show: the end of the name, which says who the link goes to, stays whole.</summary>
public class LinkHintHostTests
{
    private static float Chars(string s) => s.Length;

    [Test]
    [Arguments("https://example.com:0443/", "example.com:443")]
    [Arguments("https://example.com:" + "00000000000000000000000000000000000000000000000000000000000000000000000000000000443" + "/", "example.com:443")]
    [Arguments("https://example.com:000/", "example.com:0")]
    [Arguments("https://example.com:8080/", "example.com:8080")]
    [Arguments("https://example.com:/", "example.com:")]
    [Arguments("https://[::1]:0080/", "[::1]:80")]
    [Arguments("https://[2001:db8::1]/", "[2001:db8::1]")]
    [Arguments("https://example.com:123456789012345678901234567890/", "example.com:123456…67890")]   // no port a program connects to: there to be seen
    [Arguments("https://example.com:80a/", "example.com:80a")]
    public async Task A_port_is_shown_as_the_number_it_is(string uri, string host)
    {
        // Act
        var display = LinkDisplay.Of(uri);

        // Assert
        await Assert.That(display.Host).IsEqualTo(host);
    }

    [Test]
    [Arguments("example.com", "example.com")]
    [Arguments("www.example.com", "www.example.com")]
    [Arguments("github.com.evil.example", "com.evil.example")]
    [Arguments("a.b.c.shop.example.co.uk", "example.co.uk")]
    [Arguments("login.name.github.io:8443", "name.github.io:8443")]
    [Arguments("github.com.evil.example.", "com.evil.example.")]        // the dot a full name ends in
    [Arguments("localhost", "localhost")]
    [Arguments("[2001:db8::1]:443", "[2001:db8::1]:443")]
    public async Task The_end_that_stays_whole_is_the_last_three_labels_and_the_port(string host, string end)
    {
        // Act
        string kept = host[LinkDisplay.RegisteredEnd(host)..];

        // Assert
        await Assert.That(kept).IsEqualTo(end);
    }

    [Test]
    public async Task Zeros_in_front_of_the_port_take_no_room_from_the_name()
    {
        // Arrange
        string uri = "https://github.com.evil.example:" + new string('0', 300) + "443/login";

        // Act
        string toast = LinkDisplay.Of(uri).Short(), hint = LinkDisplay.Of(uri).Fit(40, Chars);

        // Assert
        await Assert.That(toast).IsEqualTo("https://github.com.evil.example:443/login");
        await Assert.That(hint).IsEqualTo("https://github.com.evil.example:443/l…in");
    }

    [Test]
    [Arguments(120)]
    [Arguments(60)]
    [Arguments(40)]
    [Arguments(30)]
    [Arguments(29)]    // the scheme, "…", the end and the "…" for the path: nothing narrower holds them
    public async Task A_host_of_many_labels_keeps_the_registered_name_at_every_width_that_has_room_for_it(int width)
    {
        // Arrange: the start looks like a well-known name, the end is who it goes to.
        string uri = "https://accounts.google.com." + string.Concat(Enumerable.Repeat("a.", 150)) + "evil.example:8443/signin?next=x";

        // Act
        string shown = LinkDisplay.Of(uri).Fit(width, Chars);

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(width);
        await Assert.That(shown).StartsWith("https://");
        await Assert.That(shown).Contains("a.evil.example:8443…");
    }

    [Test]
    public async Task What_is_left_beside_the_end_shows_both_ends_of_the_front()
    {
        // Arrange
        var display = LinkDisplay.Of("https://accounts.google.com.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.login.evil.example/x");

        // Act
        string shown = display.Fit(48, Chars);

        // Assert
        await Assert.That(shown).IsEqualTo("https://accounts.g…aaaaaaaaa.login.evil.example…");
    }

    [Test]
    public async Task With_no_room_for_the_whole_end_its_own_end_is_shown()
    {
        // Arrange: a registered name longer than the toast.
        string name = new string('n', 60);
        var display = LinkDisplay.Of($"https://accounts.google.com.{name}.example/x");

        // Act
        string shown = display.Short(40);

        // Assert
        await Assert.That(shown).IsEqualTo("https://…" + new string('n', 22) + ".example…");
    }

    [Test]
    public async Task A_host_outside_ascii_keeps_its_port_plain()
    {
        // Act
        var display = LinkDisplay.Of("https://b\u00fccher.example:00443/");

        // Assert
        await Assert.That(display.Host).IsEqualTo("xn--bcher-kva.example:443");
    }

    [Test]
    public async Task A_user_name_in_front_still_follows_the_host()
    {
        // Arrange
        string uri = "https://accounts.google.com@" + string.Concat(Enumerable.Repeat("a.", 60)) + "evil.example/x";

        // Act
        string shown = LinkDisplay.Of(uri).Short(70);

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(70);
        await Assert.That(shown).Contains("a.evil.example…  (user: accounts.google.com)");
    }
}

/// <summary>
/// Windows: a path that a link on disk leads to a network path is not looked up (Links/NetworkPaths.cs). The rule
/// with a made-up disk, so it is tested on every system.
/// </summary>
public class NetworkLinkTests
{
    /// <summary>A disk where the given paths are links; every question asked of it is kept.</summary>
    private sealed class Disk(params (string Path, string Target)[] links)
    {
        private readonly Dictionary<string, string> _links = links.ToDictionary(l => l.Path, l => l.Target, StringComparer.OrdinalIgnoreCase);

        public List<string> Asked { get; } = [];

        public string? Target(string path)
        {
            Asked.Add(path);
            return _links.GetValueOrDefault(path);
        }
    }

    [Test]
    public async Task A_path_without_links_is_looked_up()
    {
        // Arrange
        var disk = new Disk();

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\src\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsFalse();
        await Assert.That(disk.Asked).IsEquivalentTo([@"C:\repo", @"C:\repo\src", @"C:\repo\src\a.txt"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(@"\\evil\share")]
    [Arguments("//evil/share")]
    [Arguments(@"\\?\UNC\evil\share")]
    [Arguments(@"\??\UNC\evil\share")]
    public async Task A_folder_in_the_middle_that_links_to_a_network_path_is_refused_before_anything_below_it_is_asked_about(string target)
    {
        // Arrange
        var disk = new Disk((@"C:\repo\dir", target));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\dir\sub\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(disk.Asked).IsEquivalentTo([@"C:\repo", @"C:\repo\dir"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_file_that_links_to_a_network_path_through_another_link_is_refused()
    {
        // Arrange
        var disk = new Disk((@"C:\repo\a.txt", "b.txt"), (@"C:\repo\b.txt", @"\\evil\share\x"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
    }

    [Test]
    [Arguments(@"D:\data")]             // a full path
    [Arguments(@"..\other")]            // from the link's folder
    [Arguments(@"\data")]               // from the root of the link's drive
    [Arguments("sub/deeper")]
    public async Task A_link_to_a_local_folder_is_followed(string target)
    {
        // Arrange
        var disk = new Disk((@"C:\repo\dir", target));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\dir\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsFalse();
        await Assert.That(disk.Asked).Contains(@"C:\repo\dir\a.txt");
    }

    [Test]
    [Arguments(@"C:\mounts\team\docs", @"C:\mounts\team")]   // a full path
    [Arguments(@"..\..\mounts\team\docs", @"C:\mounts\team")]   // worked out from the link's folder
    [Arguments(@"\mounts\team\docs", @"C:\mounts\team")]
    public async Task A_link_to_a_local_folder_that_is_itself_behind_a_network_link_is_refused(string target, string networkLink)
    {
        // Arrange
        var disk = new Disk((@"C:\repo\dir", target), (networkLink, @"\\evil\share"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\dir\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(disk.Asked).DoesNotContain(@"C:\repo\dir\a.txt");
    }

    [Test]
    public async Task Links_that_go_round_are_refused()
    {
        // Arrange
        var disk = new Disk((@"C:\a", @"C:\b"), (@"C:\b", @"C:\a"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\a\x.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(disk.Asked.Count).IsLessThanOrEqualTo(4 * NetworkPaths.MaxLinks);
    }

    [Test]
    [Arguments(@"\\evil\share\a.txt")]      // a network path itself
    [Arguments(@"\repo\a.txt")]             // no drive: not a full path
    [Arguments(@"C:a.txt")]                 // relative to the drive's current folder
    [Arguments("a.txt")]
    public async Task A_path_that_is_not_a_full_local_one_is_refused_without_a_question(string path)
    {
        // Arrange
        var disk = new Disk();

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(path, disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(disk.Asked.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_link_whose_target_cannot_be_read_as_a_path_is_refused()
    {
        // Arrange: relative to another drive's current folder.
        var disk = new Disk((@"C:\repo\dir", "D:data"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:\repo\dir\a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
    }

    [Test]
    public async Task Dots_in_the_path_are_worked_out_before_anything_is_asked()
    {
        // Arrange
        var disk = new Disk((@"C:\repo\dir", @"\\evil\share"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork(@"C:/repo/src/../dir/./a.txt", disk.Target, windows: true);

        // Assert
        await Assert.That(refused).IsTrue();
        await Assert.That(disk.Asked).IsEquivalentTo([@"C:\repo", @"C:\repo\dir"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Elsewhere_nothing_is_refused_and_nothing_asked()
    {
        // Arrange
        var disk = new Disk(("/repo/dir", "//evil/share"));

        // Act
        bool refused = NetworkPaths.LeadsToNetwork("/repo/dir/a.txt", disk.Target, windows: false);

        // Assert
        await Assert.That(refused).IsFalse();
        await Assert.That(disk.Asked.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_real_file_in_real_folders_still_counts_as_a_file()
    {
        // Arrange: on Windows this goes through the real question about every folder above the file.
        string root = Directory.CreateTempSubdirectory("erikterm-file").FullName;
        try
        {
            string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "src", "app")).FullName, "a.cs");
            File.WriteAllText(file, "class A;\n", Encoding.UTF8);

            // Act
            bool regular = FileRefResolver.IsRegularFile(file), missing = FileRefResolver.IsRegularFile(Path.Combine(root, "src", "none", "a.cs"));

            // Assert
            await Assert.That(regular).IsTrue();
            await Assert.That(missing).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

/// <summary>File types the system opener installs or runs, which a link never hands to it (Links/ProgramFiles.cs).</summary>
public class OpenerFileTypeTests
{
    [Test]
    [Arguments(@"C:\docs\manual.chm", "Windows")]
    [Arguments(@"C:\docs\Setup.AppInstaller", "Windows")]
    [Arguments(@"C:\docs\home.website", "Windows")]
    [Arguments(@"C:\docs\sums.xll", "Windows")]
    [Arguments(@"C:\docs\dark.theme", "Windows")]
    [Arguments(@"C:\docs\dark.themepack", "Windows")]
    [Arguments("/Users/me/work.mobileconfig", "MacOS")]
    [Arguments("/Users/me/Stars.saver", "MacOS")]
    public async Task A_file_that_installs_or_runs_something_when_opened_is_not_opened(string path, string platform)
    {
        // Act
        bool runs = ProgramFiles.RunsProgram(path, Enum.Parse<LinkPlatform>(platform), static _ => false);

        // Assert
        await Assert.That(runs).IsTrue();
    }

    [Test]
    [Arguments(@"C:\docs\notes.txt", "Windows")]
    [Arguments(@"C:\docs\theme.json", "Windows")]
    [Arguments("/Users/me/notes.md", "MacOS")]
    [Arguments("/home/me/dark.theme", "Linux")]      // a text file there
    public async Task An_ordinary_file_is_still_opened(string path, string platform)
    {
        // Act
        bool runs = ProgramFiles.RunsProgram(path, Enum.Parse<LinkPlatform>(platform), static _ => false);

        // Assert
        await Assert.That(runs).IsFalse();
    }
}

/// <summary>What the review says where it leaves the work tree out, and where the screen says it.</summary>
public class ReviewWorkTreeNoteTests
{
    private const string Untrusted = "Uncommitted changes not shown: git configuration not trusted; trust the repository from the command palette "
        + "(Git: Trust This Repository) or list its folder in git_trusted_folders";

    private sealed class Inline : IBackground
    {
        public void Run<T>(Func<T> work, Action<T> done) => done(work());
    }

    private sealed class Source(ReviewSnapshot snapshot) : IReviewSource
    {
        public ReviewSnapshot Load(string? baseOverride) => snapshot;
        public (CompareSide Left, CompareSide Right) Sides(ReviewSnapshot s, ReviewFile file, ReviewScope scope) =>
            (new CompareSide(file.Path, "main", TextDocument.FromText("1\n")), new CompareSide(file.Path, "branch", TextDocument.FromText("2\n")));
        public IReadOnlyList<ReviewFile> CommitFiles(ReviewSnapshot s, ReviewCommit commit) => [];
        public ConflictPrediction Predict(ReviewSnapshot s) => ConflictPrediction.Unknown("Not predicted");
        public IReadOnlyList<string> Branches(ReviewSnapshot s) => ["main"];
        public string? Fetch(ReviewSnapshot s) => null;
        public string? RequestFinish(ReviewSnapshot s) => null;
    }

    [Test]
    public async Task A_work_tree_git_may_read_gets_no_note()
    {
        // Act
        string? note = GitReviewSource.WorkTreeOff(null);

        // Assert
        await Assert.That(note).IsNull();
    }

    [Test]
    public async Task An_untrusted_repository_is_named_with_the_way_to_trust_it()
    {
        // Act
        string? note = GitReviewSource.WorkTreeOff(GitTrust.UntrustedReason);

        // Assert
        await Assert.That(note).IsEqualTo(Untrusted);
    }

    [Test]
    public async Task The_screen_shows_the_note_above_the_committed_files()
    {
        // Arrange
        var file = new ReviewFile("a.ts", null, ReviewChange.Modified, 2, 2);
        var snapshot = new ReviewSnapshot
        {
            State = ReviewState.Ok, Root = "/repo", Branch = "feature", HeadOid = "1111111", Base = "main", BaseOid = "2222222", MergeBase = "3333333",
            Committed = [file], WithUncommitted = [file], WorkTreeNote = Untrusted,
        };
        var screen = new ReviewScreen(new Inline(), new Source(snapshot));
        screen.Start();

        // Act
        string text = Render(screen, 200, 40).AllText();

        // Assert
        await Assert.That(text).Contains(Untrusted);
        await Assert.That(text).Contains("a.ts");
    }
}

/// <summary>The review's own look at the work tree, in a real repository whose configuration names a content filter nobody has trusted.</summary>
[RunOn(OS.Linux | OS.MacOS)] // the filter is a shell command
[NotInParallel(Isolation.Processes)]
public class ReviewUntrustedWorkTreeTests
{
    private static string NewMarker() => Path.Combine(Path.GetTempPath(), "erikterm-clean-ran-" + Guid.NewGuid().ToString("N")[..10]);

    /// <summary>
    /// A branch with <c>b.txt</c> committed, <c>a.txt</c> changed and not committed and <c>new.txt</c> untracked;
    /// with <paramref name="marker"/>, a filter for .txt files that leaves it whenever git reads such a file again.
    /// </summary>
    private static TempRepo Branch(string? marker)
    {
        var repo = new TempRepo();
        repo.Write("a.txt", "base\n");
        repo.Write(".gitattributes", "*.txt filter=mark\n");
        repo.CommitAll("base");
        repo.Git("switch", "-q", "-c", "feature");
        repo.Write("b.txt", "committed\n");
        repo.CommitAll("feature");
        repo.Write("a.txt", "changed in the work tree\n");
        repo.Write("new.txt", "untracked\n");
        if (marker is not null) repo.Git("config", "filter.mark.clean", $"touch '{marker}'; cat");
        return repo;
    }

    [Test]
    public async Task The_committed_changes_are_shown_and_the_work_tree_is_left_out_with_the_reason()
    {
        // Arrange
        string marker = NewMarker();
        using var repo = Branch(marker);
        try
        {
            // Act
            var snapshot = new GitReviewSource(repo.Dir).Load(null);

            // Assert
            await Assert.That(snapshot.State).IsEqualTo(ReviewState.Ok);
            await Assert.That(snapshot.Committed.Select(f => f.Path)).IsEquivalentTo(["b.txt"]);
            await Assert.That(snapshot.WithUncommitted.Select(f => f.Path)).IsEquivalentTo(["b.txt"]);
            await Assert.That(snapshot.UncommittedCount).IsEqualTo(0);
            await Assert.That(snapshot.WorkTreeNote!).StartsWith("Uncommitted changes not shown: git configuration not trusted; trust the repository");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    public async Task A_turn_is_not_compared_with_the_work_tree_there()
    {
        // Arrange
        string marker = NewMarker();
        using var repo = Branch(marker);
        try
        {
            string tree = repo.Git("rev-parse", "HEAD^{tree}").Trim();

            // Act
            var snapshot = new GitReviewSource(repo.Dir, new ReviewTurn(tree, "the turn's start")).Load(null);

            // Assert
            await Assert.That(snapshot.State).IsNotEqualTo(ReviewState.Ok);
            await Assert.That(snapshot.Problem).StartsWith("Uncommitted changes not shown: git configuration not trusted");
            await Assert.That(File.Exists(marker)).IsFalse();
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [Test]
    public async Task A_plain_repository_shows_its_work_tree_as_before()
    {
        // Arrange
        using var repo = Branch(marker: null);

        // Act
        var snapshot = new GitReviewSource(repo.Dir).Load(null);

        // Assert
        await Assert.That(snapshot.WorkTreeNote).IsNull();
        await Assert.That(snapshot.WithUncommitted.Select(f => f.Path).Order()).IsEquivalentTo(["a.txt", "b.txt", "new.txt"]);
        await Assert.That(snapshot.UncommittedCount).IsEqualTo(2);
    }
}

