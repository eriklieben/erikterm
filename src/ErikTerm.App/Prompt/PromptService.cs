using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The running instance's side of <c>erikterm prompt</c>: answers <c>prompt</c> requests on the socket's own thread (not
/// the main thread, so a busy frame never holds a prompt up), with git from a cache that refreshes in the background
/// (<see cref="CachedGitSource"/>) and the pull request's checks from the windows' CI tracking (<see cref="PromptCiBoard"/>),
/// and draws the agent status line for <c>report-usage</c> when the CLI asks.
/// </summary>
internal sealed class PromptService(Func<Settings> settings)
{
    /// <summary>How long a prompt waits for git after .git changed (a commit, checkout, add) before answering without it.</summary>
    public const int GitWaitMs = 60;

    private readonly PromptBuilder _builder = new(new CachedGitSource(GitWaitMs), Environment.GetEnvironmentVariable, PromptCiBoard.Shared);

    public IpcResponse Prompt(IpcRequest r)
    {
        if (r.ShellPrompt is not { Cwd.Length: > 0 } query) return IpcResponse.Failure("prompt needs the shell's folder (cwd)");
        string text = _builder.Prompt(PromptInput.From(query, DateTime.Now), settings().Prompt);
        return query.Raw ? new IpcResponse { Ok = true, RawOutput = text } : new IpcResponse { Ok = true, Output = text };
    }

    /// <summary>The status line for a report-usage request that asks for one (it carries a <see cref="PromptQuery"/>).</summary>
    public string? Statusline(IpcRequest r)
    {
        if (r.ShellPrompt is not { } query || r.Usage is not { } usage) return null;
        return _builder.Statusline(usage, settings().Statusline, query.Path);
    }
}
