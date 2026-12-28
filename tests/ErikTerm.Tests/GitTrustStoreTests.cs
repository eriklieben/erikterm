using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>Where the answers to "trust this repository?" are kept (<see cref="GitTrustStore"/>): what is kept, for which repository, and how the file is written.</summary>
public class GitTrustStoreTests
{
    /// <summary>A path this system takes for a full one, as a repository's key.</summary>
    private static string Repository(PromptTempDir tmp, string name) => Path.Combine(tmp.Path, name, ".git");

    [Test]
    public async Task An_answer_is_kept_and_another_process_reads_it()
    {
        // Arrange: two stores on one file, as two processes have
        using var tmp = new PromptTempDir();
        GitTrustStore window = GitTrustTesting.Store(tmp), prompt = GitTrustTesting.Store(tmp);
        string trusted = Repository(tmp, "notebooks"), declined = Repository(tmp, "unpacked");

        // Act
        var before = prompt.Lookup(trusted);
        bool kept = window.Answer(trusted, GitTrustAnswer.Trusted) && window.Answer(declined, GitTrustAnswer.Declined);

        // Assert
        await Assert.That(before).IsNull();
        await Assert.That(kept).IsTrue();
        await Assert.That(prompt.Lookup(trusted)).IsEqualTo(GitTrustAnswer.Trusted);
        await Assert.That(prompt.Lookup(declined)).IsEqualTo(GitTrustAnswer.Declined);
        await Assert.That(prompt.Lookup(Repository(tmp, "another"))).IsNull();
    }

    [Test]
    public async Task Running_git_there_is_noted_but_never_undoes_an_answer()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string fresh = Repository(tmp, "fresh"), declined = Repository(tmp, "declined"), trusted = Repository(tmp, "trusted");
        store.Answer(declined, GitTrustAnswer.Declined);
        store.Answer(trusted, GitTrustAnswer.Trusted);

        // Act
        store.NoteUsed(fresh);
        store.NoteUsed(declined);
        store.NoteUsed(trusted);

        // Assert
        await Assert.That(store.Lookup(fresh)).IsEqualTo(GitTrustAnswer.Used);
        await Assert.That(store.Lookup(declined)).IsEqualTo(GitTrustAnswer.Declined);
        await Assert.That(store.Lookup(trusted)).IsEqualTo(GitTrustAnswer.Trusted);
    }

    [Test]
    public async Task A_change_of_mind_replaces_the_answer_and_forgetting_asks_again()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string repository = Repository(tmp, "notebooks");
        store.Answer(repository, GitTrustAnswer.Declined);
        int epoch = GitTrustStore.Epoch;

        // Act
        store.Answer(repository, GitTrustAnswer.Trusted);
        var afterYes = GitTrustTesting.Store(tmp).Lookup(repository);
        store.Forget(repository);
        var afterForget = GitTrustTesting.Store(tmp).Lookup(repository);

        // Assert: and whoever worked something out from the answers knows they changed
        await Assert.That(afterYes).IsEqualTo(GitTrustAnswer.Trusted);
        await Assert.That(afterForget).IsNull();
        await Assert.That(GitTrustStore.Epoch).IsGreaterThan(epoch);
    }

    [Test]
    public async Task The_same_answer_again_writes_nothing()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string repository = Repository(tmp, "notebooks");
        store.Answer(repository, GitTrustAnswer.Trusted);
        var written = File.GetLastWriteTimeUtc(store.Path);
        File.SetLastWriteTimeUtc(store.Path, written.AddSeconds(-30));
        var old = File.GetLastWriteTimeUtc(store.Path);

        // Act
        bool ok = store.Answer(repository, GitTrustAnswer.Trusted) && store.NoteUsed(repository);

        // Assert
        await Assert.That(ok).IsTrue();
        await Assert.That(File.GetLastWriteTimeUtc(store.Path)).IsEqualTo(old);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // file modes
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task The_file_is_the_user_s_alone_and_no_temporary_file_stays_behind()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);

        // Act
        store.Answer(Repository(tmp, "one"), GitTrustAnswer.Trusted);
        store.Answer(Repository(tmp, "two"), GitTrustAnswer.Declined);

        // Assert
        string folder = Path.GetDirectoryName(store.Path)!;
        await Assert.That(File.GetUnixFileMode(store.Path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Assert.That(File.GetUnixFileMode(folder) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)).IsEqualTo(UnixFileMode.None);
        await Assert.That(Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!)).IsEquivalentTo(new[] { GitTrustStore.FileName });
    }

    [Test]
    public async Task One_line_per_repository_and_lines_that_are_not_answers_are_passed_over()
    {
        // Arrange: a file with a line of each kind, and with a path that isn't a full one
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string good = Repository(tmp, "good");
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        File.WriteAllText(store.Path, $"# a comment\n\ntrusted\t1766620800\t{GitTrustStore.Escape(good)}\nmaybe\t1766620800\t{GitTrustStore.Escape(Repository(tmp, "odd"))}\n"
            + $"trusted\tyesterday\t{GitTrustStore.Escape(Repository(tmp, "when"))}\ntrusted\t1766620800\trelative/path\ntrusted\n");

        // Act
        var answers = new[] { good, Repository(tmp, "odd"), Repository(tmp, "when") }.Select(store.Lookup).ToList();
        bool relative = store.Answer("relative/path", GitTrustAnswer.Trusted);

        // Assert
        await Assert.That(answers).IsEquivalentTo(new GitTrustAnswer?[] { GitTrustAnswer.Trusted, null, null }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(relative).IsFalse();
    }

    [Test]
    [Arguments("plain")]
    [Arguments("with\ttab")]
    [Arguments("with\nline break")]
    [Arguments("with\\backslash\\n")]
    [Arguments("ünïcödé 名前")]
    public async Task A_path_with_anything_in_it_stays_one_line_and_comes_back_as_it_was(string name)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        string repository = Path.Combine(tmp.Path, name);

        // Act
        string escaped = GitTrustStore.Escape(repository);
        store.Answer(repository, GitTrustAnswer.Trusted);
        var read = GitTrustTesting.Store(tmp).Lookup(repository);

        // Assert
        await Assert.That(escaped.AsSpan().IndexOfAny('\t', '\n', '\r')).IsEqualTo(-1);
        await Assert.That(GitTrustStore.Unescape(escaped)).IsEqualTo(repository);
        await Assert.That(read).IsEqualTo(GitTrustAnswer.Trusted);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // making a link needs no special right there
    public async Task A_repository_is_the_same_one_however_its_folder_was_reached()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string real = tmp.Sub("real", ".git"), link = Path.Combine(tmp.Path, "link");
        Directory.CreateSymbolicLink(link, Path.Combine(tmp.Path, "real"));

        // Act
        string direct = GitTrustStore.Key(real), throughLink = GitTrustStore.Key(Path.Combine(link, ".git") + Path.DirectorySeparatorChar);

        // Assert
        await Assert.That(throughLink).IsEqualTo(direct);
        await Assert.That(direct).IsEqualTo(Path.TrimEndingDirectorySeparator(PromptPaths.RealPath(real)));
    }

    [Test]
    public async Task Only_the_newest_answers_are_kept_past_the_limit()
    {
        // Arrange: a file with more lines than are kept, the oldest first
        using var tmp = new PromptTempDir();
        var store = GitTrustTesting.Store(tmp);
        Directory.CreateDirectory(Path.GetDirectoryName(store.Path)!);
        var lines = Enumerable.Range(0, GitTrustStore.MaxEntries + 5).Select(i => $"trusted\t{1000 + i}\t{GitTrustStore.Escape(Repository(tmp, "r" + i))}");
        File.WriteAllLines(store.Path, lines);

        // Act
        store.Answer(Repository(tmp, "new"), GitTrustAnswer.Trusted);
        var reread = GitTrustTesting.Store(tmp);

        // Assert
        await Assert.That(File.ReadAllLines(store.Path).Count(line => !line.StartsWith('#'))).IsEqualTo(GitTrustStore.MaxEntries);
        await Assert.That(reread.Lookup(Repository(tmp, "new"))).IsEqualTo(GitTrustAnswer.Trusted);
        await Assert.That(reread.Lookup(Repository(tmp, "r0"))).IsNull();
        await Assert.That(reread.Lookup(Repository(tmp, "r" + (GitTrustStore.MaxEntries + 4)))).IsEqualTo(GitTrustAnswer.Trusted);
    }

    [Test]
    public async Task The_file_is_in_erikterm_s_state_folder()
    {
        // Arrange
        // Act
        string path = GitTrustStore.DefaultPath();

        // Assert
        await Assert.That(Path.GetFileName(path)).IsEqualTo("git-trust");
        await Assert.That(Path.GetFileName(Path.GetDirectoryName(path))).IsEqualTo("erikterm");
        await Assert.That(Path.IsPathFullyQualified(path)).IsTrue();
    }
}
