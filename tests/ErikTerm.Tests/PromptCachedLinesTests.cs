using System.Collections.Concurrent;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Everybody in a repository shares the cached answer, also those who show the lines added and deleted and those who don't:
/// git counts them only for the first, and an answer without them is never taken for "no lines changed".
/// </summary>
public class PromptCachedLinesTests
{
    private const int Patience = 20_000;

    /// <summary>A git that says what it was asked: 5 lines added, when it was asked for the lines.</summary>
    private sealed class AskedGit
    {
        public ConcurrentQueue<GitAsk> Asks { get; } = new();
        public ManualResetEventSlim Gate { get; } = new(true);

        public GitPromptInfo Run(GitHead head, GitAsk ask)
        {
            Asks.Enqueue(ask);
            Gate.Wait(Patience);
            return new GitPromptInfo(head.Branch, false, new GitStatusInfo(), ask.Lines ? 5 : 0, 0) { LinesCounted = ask.Lines };
        }
    }

    private static GitHead Head(PromptTempDir tmp)
    {
        string repo = tmp.Sub("repo");
        var made = ToolRunner.Run(["git", "-C", repo, "init", "-q", "-b", "main"], null, Patience);
        if (!made.Ok) throw new InvalidOperationException(made.Stderr);
        return GitHead.Find(repo)!;
    }

    [Test]
    public async Task Lines_nobody_shows_are_not_counted()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var git = new AskedGit();
        var source = new CachedGitSource(Patience, run: git.Run);

        // Act
        var info = source.Get(Head(tmp), lines: false);

        // Assert
        await Assert.That(git.Asks.Single().Lines).IsFalse();
        await Assert.That(info!.LinesCounted).IsFalse();
        await Assert.That(info.Status).IsNotNull();
    }

    [Test]
    public async Task Somebody_who_shows_the_lines_waits_for_them_instead_of_getting_the_answer_without()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);
        var git = new AskedGit();
        var source = new CachedGitSource(Patience, run: git.Run);
        source.Get(head, lines: false);

        // Act
        var info = source.Get(head, lines: true);

        // Assert
        await Assert.That(info!.LinesCounted).IsTrue();
        await Assert.That(info.Added).IsEqualTo(5);
    }

    [Test]
    public async Task Somebody_who_shows_the_lines_gets_them_when_a_run_without_them_is_going()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);
        var git = new AskedGit();
        var source = new CachedGitSource(waitMs: 0, run: git.Run);
        git.Gate.Reset();
        source.Get(head, lines: false);
        await Eventually.True(() => git.Asks.Count == 1);

        // Act
        source.Get(head, lines: true);
        var pending = source.Pending(head.Root)!;
        git.Gate.Set();
        await pending;
        var info = source.Peek.Get(head);

        // Assert
        await Assert.That(git.Asks.Select(a => a.Lines).ToArray()).IsEquivalentTo([false, true]);
        await Assert.That(info!.Added).IsEqualTo(5);
    }

    [Test]
    public async Task The_lines_stay_when_somebody_who_does_not_show_them_asks_next()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);
        var git = new AskedGit();
        var source = new CachedGitSource(Patience, run: git.Run);
        source.Get(head, lines: true);

        // Act
        source.Get(head, lines: false);
        await (source.Pending(head.Root) ?? Task.CompletedTask);
        var info = source.Peek.Get(head);

        // Assert
        await Assert.That(git.Asks.All(a => a.Lines)).IsTrue();
        await Assert.That(info!.Added).IsEqualTo(5);
    }

    [Test]
    public async Task A_run_for_a_prompt_is_in_a_hurry_and_one_for_a_prompt_on_the_screen_is_not()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);
        var git = new AskedGit();
        var source = new CachedGitSource(Patience, run: git.Run);

        // Act
        source.Get(head, lines: false);
        source.Look(head, lines: false);
        await (source.Pending(head.Root) ?? Task.CompletedTask);

        // Assert
        await Assert.That(git.Asks.Select(a => a.Soon).ToArray()).IsEquivalentTo([true, false]);
    }

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task A_small_repository_has_its_lines_counted_for_everybody()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);

        // Act
        var info = CachedGitSource.RunGit(head, new GitAsk(Patience, Lines: false, Soon: true));

        // Assert
        await Assert.That(info!.LinesCounted).IsTrue();
    }

    [Test]
    public async Task An_answer_without_the_lines_draws_no_diff_segment()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var head = Head(tmp);
        var uncounted = new FixedGit(new GitPromptInfo(head.Branch, false, new GitStatusInfo(), 7, 1) { LinesCounted = false });
        var settings = new PromptSettings { Preset = PromptPreset.Plain, Names = ["diff"], NerdGlyphs = false, BlankLine = false };
        var input = new PromptInput(PromptShell.Zsh, head.Root, 0, null, 80, null, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local));

        // Act
        string prompt = new PromptBuilder(uncounted, _ => null).Prompt(input, settings);

        // Assert
        await Assert.That(prompt).DoesNotContain("+7");
    }

    private sealed class FixedGit(GitPromptInfo info) : IGitSource
    {
        public GitPromptInfo? Get(GitHead head) => info;
    }
}
