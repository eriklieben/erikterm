using System.Collections.Concurrent;

namespace ErikTerm.App.Prompt;

/// <summary>The checks of a branch's pull request, as the prompt shows them: ✓ passed, ✗ failed, ● running.</summary>
internal enum PromptCiMark : byte { Pass, Fail, Running }

/// <summary>The pull request state the prompt may show for a work tree and branch (inside erikterm; outside: none).</summary>
internal interface IPromptCiSource
{
    PromptCiMark? Get(string root, string branch);
}

/// <summary>
/// What erikterm's CI tracking knows, handed to the prompt: the windows' <see cref="WindowFeatures.WindowCi"/> publish each
/// branch's state on the main thread as they tick, and the prompt reads it on the socket's thread. Nothing here fetches:
/// a prompt costs a dictionary lookup. A state no window refreshed for a minute (its window closed) or one whose last
/// fetch failed (stale) isn't shown.
/// </summary>
internal sealed class PromptCiBoard : IPromptCiSource
{
    public static readonly PromptCiBoard Shared = new();

    private const long MaxAgeMs = 60_000;
    private readonly ConcurrentDictionary<string, (PromptCiMark? Mark, long At)> _states = new(StringComparer.Ordinal);

    /// <summary>"root\nbranch", the root without a trailing separator (and in lower case on Windows, whose paths ignore case).</summary>
    public static string Key(string root, string branch)
    {
        string r = Path.TrimEndingDirectorySeparator(root);
        if (OperatingSystem.IsWindows()) r = r.ToLowerInvariant();
        return r + "\n" + branch;
    }

    /// <summary>The checks for a branch (null: nothing to show, e.g. stale or no pull request), at <paramref name="now"/> (TickCount64).</summary>
    public void Publish(string root, string branch, PromptCiMark? mark, long now) => _states[Key(root, branch)] = (mark, now);

    public PromptCiMark? Get(string root, string branch) => Get(root, branch, Environment.TickCount64);

    public PromptCiMark? Get(string root, string branch, long now) =>
        _states.TryGetValue(Key(root, branch), out var s) && now - s.At <= MaxAgeMs ? s.Mark : null;
}
