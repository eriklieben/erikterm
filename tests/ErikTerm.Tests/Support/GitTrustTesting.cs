using System.Runtime.CompilerServices;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>
/// The trust answers of the test run: a file of its own, never the one in the user's state folder. Tests that give an
/// answer do so for a repository they made themselves, so they don't get in each other's way.
/// </summary>
internal static class GitTrustTesting
{
    [ModuleInitializer]
    internal static void UseOwnStore() =>
        GitTrustStore.Default = new GitTrustStore(Path.Combine(Path.GetTempPath(), "erikterm-tests-" + Environment.ProcessId, GitTrustStore.FileName));

    /// <summary>A store in a file of its own under <paramref name="tmp"/>.</summary>
    public static GitTrustStore Store(PromptTempDir tmp, string name = GitTrustStore.FileName) => new(Path.Combine(tmp.Path, "state", name));

    /// <summary>What a decision is made from, with <paramref name="findings"/> in place of reading a configuration.</summary>
    public static GitTrustSources Sources(IReadOnlyList<string> folders, Func<GitHead, GitConfigFindings> findings, GitTrustStore? store = null, bool afterCommand = true) =>
        new(folders, afterCommand, store ?? GitTrustStore.Default, (head, _) => findings(head));

    /// <summary>A content filter that is a program of the repository's own.</summary>
    public static readonly GitSetting Filter = new("filter", "strip", "clean", "nbstripout");

    /// <summary>Findings with <paramref name="settings"/> as the ones that aren't plain, for the repository kept under <paramref name="repository"/>.</summary>
    public static GitConfigFindings NotPlain(string? repository, params GitSetting[] settings) => new(settings, false, null, repository);

    /// <summary>The user's "trust" for the repository whose <c>.git</c> is in <paramref name="root"/>, in the test run's store.</summary>
    public static void Trust(string root) => GitTrustStore.Default.Answer(GitTrustStore.Key(Path.Combine(root, ".git")), GitTrustAnswer.Trusted);
}
