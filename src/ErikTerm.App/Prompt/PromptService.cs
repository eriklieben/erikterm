using ErikTerm.App.Ipc;
using ErikTerm.Config;
using ErikTerm.Core;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The answering side of <c>erikterm prompt</c>, in the running instance and in the prompt service outside it
/// (<see cref="PromptServer"/>): answers <c>prompt</c> requests on the socket's own thread (not the main thread, so a busy
/// frame never holds a prompt up), with git from a cache that refreshes in the background (<see cref="CachedGitSource"/>)
/// and the pull request's checks from the windows' CI tracking (<see cref="PromptCiBoard"/>), and draws the agent status
/// line for <c>report-usage</c> when the CLI asks.
/// <para>
/// A raw request with <see cref="PromptQuery.Redraw"/> keeps its connection after the answer: once the git run that answer
/// started is done, the prompt is drawn again from the cache and sent a second time when it came out different (the shell
/// redraws the prompt on the screen), else the connection just ends. Each answer then ends with <see cref="AnswerEnd"/>.
/// </para>
/// <para>
/// Such a request for the same prompt as one answered before (the folder, PATH, width, exit status, a duration too short to
/// show, the same settings, and git's files unchanged: <see cref="GitHead.Stamp"/>) gets that answer at once; the prompt is
/// then drawn anew in the background and sent again when it came out different. Reading the folder's state costs more than
/// the rest of the answer, and the prompt after a command that changed nothing is the usual one.
/// </para>
/// </summary>
internal sealed class PromptService
{
    /// <summary>A pane (Pane.Id) and the key the links of its prompt carry.</summary>
    internal readonly record struct PaneKey(int Pane, string ActionKey);

    /// <summary>How long a prompt waits for git after .git changed (a commit, checkout, add) before answering without it.</summary>
    public const int GitWaitMs = 60;

    /// <summary>
    /// The same for a shell that is sent the prompt again once git is done: short enough not to be felt, and long enough
    /// for git in most repositories, so the prompt seldom changes after it appeared.
    /// </summary>
    public const int RedrawnGitWaitMs = 15;

    /// <summary>The longest a redraw waits for git; past it the connection ends without one.</summary>
    public static readonly TimeSpan RedrawWait = TimeSpan.FromSeconds(10);

    /// <summary>After each answer of a redraw request: the shell reads up to it (U+001E, record separator).</summary>
    public const char AnswerEnd = '\x1e';

    /// <summary>The longest an answer is reused for (it is checked each time, so this only bounds how stale a first look may be).</summary>
    public static readonly TimeSpan ReuseFor = TimeSpan.FromMinutes(10);
    internal const int MaxShown = 256;

    /// <summary>An answer as it was sent, with what it was drawn from.</summary>
    private sealed record Shown(string Text, long GitStamp, PromptSettings Settings, long At);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Shown> _shown = new(StringComparer.Ordinal);
    private readonly Func<Settings> _settings;
    private readonly CachedGitSource _git;
    private readonly PromptBuilder _builder;
    /// <summary>For a shell that gets the redraw: waits less for git.</summary>
    private readonly PromptBuilder _thenRedrawn;
    /// <summary>Draws from the cache as it is, without starting a git run: the redraw.</summary>
    private readonly PromptBuilder _again;

    /// <summary>
    /// The running instance: the pane the process with this pid runs in and the key that pane honours
    /// (<see cref="PromptActions.KeyFor"/>), or null when it runs in none. The prompt of a shell in a pane then carries
    /// that pane's key, so its parts can be pointed at and clicked there; any other caller gets the same prompt
    /// without links. Null in the prompt service outside erikterm, whose prompts no erikterm window acts on.
    /// </summary>
    private readonly Func<int, PaneKey?>? _paneKey;

    public PromptService(Func<Settings> settings, CachedGitSource? git = null, IPromptCiSource? ci = null, Func<int, PaneKey?>? paneKey = null)
    {
        _settings = settings;
        _paneKey = paneKey;
        _git = git ?? new CachedGitSource(GitWaitMs, redrawnWaitMs: RedrawnGitWaitMs);
        ci ??= PromptCiBoard.Shared;
        _builder = new PromptBuilder(_git, Environment.GetEnvironmentVariable, ci);
        _thenRedrawn = new PromptBuilder(_git.ThenRedrawn, Environment.GetEnvironmentVariable, ci);
        _again = new PromptBuilder(_git.Peek, Environment.GetEnvironmentVariable, ci);
    }

    public IpcResponse Prompt(IpcRequest r)
    {
        if (r.ShellPrompt is not { Cwd.Length: > 0 } query) return IpcResponse.Failure("prompt needs the shell's folder (cwd)");
        var settings = _settings().Prompt;
        // Who asks is what the system says about the connection (IpcRequest.FromPid), never what the request says.
        // Looked up only for a prompt that would carry links: a caller outside the panes costs a walk up its parents.
        var pane = settings.Actions && query.Facts is { Erikterm: true } ? _paneKey?.Invoke(r.FromPid) : null;
        var input = PromptInput.From(query, DateTime.Now) with { ActionKey = pane?.ActionKey };
        if (!query.Raw) return new IpcResponse { Ok = true, Output = _builder.Prompt(input, settings) };
        if (!query.Redraw) return new IpcResponse { Ok = true, RawOutput = _builder.Prompt(input, settings) };
        string key = Key(query, settings, pane?.Pane ?? 0);
        long stamp = GitHead.Find(input.Cwd)?.Stamp ?? 0;
        if (Reusable(key, settings, stamp) is { } shown)
            return new IpcResponse { Ok = true, RawOutput = shown.Text + AnswerEnd, RawFollowUp = CheckAsync(input, settings, key, shown), RawUpdates = Follow(input, settings, key, shown.Text) };
        string text = _thenRedrawn.Prompt(input, settings);
        Remember(key, new Shown(text, stamp, settings, Environment.TickCount64));
        return new IpcResponse { Ok = true, RawOutput = text + AnswerEnd, RawFollowUp = RedrawAsync(input, settings, key, text), RawUpdates = Follow(input, settings, key, text) };
    }

    /// <summary>
    /// What the answer depends on besides the folder's files: the request (a duration too short to show as none) and the
    /// pane it is for (0: none), whose key its links carry.
    /// </summary>
    private static string Key(PromptQuery q, PromptSettings s, int pane)
    {
        long ms = q.DurationMs is { } d && d >= s.DurationMinMs ? d : -1;
        var f = q.Facts ?? new PromptFacts();
        return string.Join('\u001f', q.Shell, q.Cwd, q.Path, q.Width, q.Exit ?? 0, ms, q.First, f.Elevated, f.Ssh, f.Container, f.Codespaces, f.User, f.Host, f.Os, f.Erikterm, pane);
    }

    /// <summary>The answer sent before for <paramref name="key"/>, when it may be sent again (see the class).</summary>
    private Shown? Reusable(string key, PromptSettings settings, long stamp)
    {
        if (!_shown.TryGetValue(key, out var shown)) return null;
        bool same = ReferenceEquals(shown.Settings, settings) && shown.GitStamp == stamp && !settings.Segments.Contains("time")
            && Environment.TickCount64 - shown.At < (long)ReuseFor.TotalMilliseconds;
        return same ? shown : null;
    }

    private void Remember(string key, Shown shown)
    {
        if (_shown.Count >= MaxShown) _shown.Clear();
        _shown[key] = shown;
    }

    /// <summary>After a reused answer: the prompt drawn anew (and once more after git), sent when it differs from it.</summary>
    private async Task<string?> CheckAsync(PromptInput input, PromptSettings settings, string key, Shown shown)
    {
        await Task.Delay(2).ConfigureAwait(false); // after the answer is out
        string text = _builder.Prompt(input, settings);
        Remember(key, shown with { Text = text, At = Environment.TickCount64 });
        string? again = await RedrawAsync(input, settings, key, text).ConfigureAwait(false);
        if (again is not null) return again;
        return text == shown.Text ? null : text + AnswerEnd;
    }

    /// <summary>
    /// The prompt drawn again once the git run for its folder is done, when that changed it; else null. A run that
    /// already finished counts too: one started for this prompt can end before it is looked for (a fast git, a busy
    /// machine), and its answer would otherwise wait for the next prompt.
    /// </summary>
    private async Task<string?> RedrawAsync(PromptInput input, PromptSettings settings, string key, string shown)
    {
        if (GitHead.Find(input.Cwd) is not { } head) return null;
        if (_git.Pending(head.Root) is { } run)
        {
            try { await run.WaitAsync(RedrawWait).ConfigureAwait(false); }
            catch (TimeoutException) { return null; } // git hangs: the prompt stays as it is
        }
        string again = _again.Prompt(input, settings);
        if (again == shown) return null;
        if (_shown.TryGetValue(key, out var was)) Remember(key, was with { Text = again, At = Environment.TickCount64 });
        return again + AnswerEnd;
    }

    /// <summary>How often a prompt on screen looks whether git's own files moved (a commit, checkout, add, fetch or stash).</summary>
    internal int FollowTickMs { get; init; } = 2000;

    /// <summary>
    /// How long at most between two runs of git for a prompt on screen. It starts at <see cref="FollowTickMs"/> and doubles
    /// while nothing changes, so a quiet repository costs a git run every half minute.
    /// </summary>
    internal int FollowSlowestMs { get; init; } = 30_000;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _followedAt = new(StringComparer.Ordinal);

    /// <summary>
    /// While the shell shows the prompt: the prompt again whenever the repository changed under it (another pane or an
    /// agent committed, a file was edited), so the bar isn't out of date until the next Enter. Null when the settings turn
    /// it off or the folder isn't in a repository: nothing else on the prompt changes by itself.
    /// </summary>
    private Func<string?, CancellationToken, IAsyncEnumerable<string>>? Follow(PromptInput input, PromptSettings settings, string key, string shown)
    {
        if (!settings.Live || GitHead.Find(input.Cwd) is null) return null;
        return (redrawn, stop) => FollowAsync(input, settings, key, redrawn is null ? shown : redrawn.TrimEnd(AnswerEnd), stop);
    }

    private async IAsyncEnumerable<string> FollowAsync(PromptInput input, PromptSettings settings, string key, string shown,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
    {
        long stamp = GitHead.Find(input.Cwd)?.Stamp ?? 0;
        int every = FollowTickMs, since = 0;
        while (!stop.IsCancellationRequested)
        {
            if (!await Sleep(FollowTickMs, stop).ConfigureAwait(false)) yield break;
            since += FollowTickMs;
            if (GitHead.Find(input.Cwd) is not { } head) yield break; // no longer a repository
            if (head.Stamp == stamp && since < every) continue;
            (stamp, since) = (head.Stamp, 0);
            string? again = await LookAgainAsync(input, settings, head, stop).ConfigureAwait(false);
            if (again is null || again == shown)
            {
                every = Math.Min(every * 2, FollowSlowestMs);
                continue;
            }
            (shown, every) = (again, FollowTickMs);
            if (_shown.TryGetValue(key, out var was)) Remember(key, was with { Text = again, At = Environment.TickCount64 });
            yield return again + AnswerEnd;
        }
    }

    private static async Task<bool> Sleep(int ms, CancellationToken stop)
    {
        try
        {
            await Task.Delay(ms, stop).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>
    /// The prompt drawn from a fresh look at the repository, or null when git doesn't answer in time. Prompts in other
    /// panes follow the same repository: git runs for one of them, the others draw from what it said.
    /// </summary>
    private async Task<string?> LookAgainAsync(PromptInput input, PromptSettings settings, GitHead head, CancellationToken stop)
    {
        long now = Environment.TickCount64;
        if (!_followedAt.TryGetValue(head.Root, out long at) || now - at >= FollowTickMs / 2)
        {
            _followedAt[head.Root] = now;
            _git.Look(head, PromptBuilder.ShowsLines(settings.Segments));
        }
        if (_git.Pending(head.Root) is { } run)
        {
            try { await run.WaitAsync(RedrawWait, stop).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return null; }
        }
        return _again.Prompt(input, settings);
    }

    /// <summary>Columns an agent keeps free beside its status line, and the narrowest width the line is wrapped to.</summary>
    internal const int AgentMargin = 5, MinStatusWidth = 20;

    /// <summary>The status line for a report-usage request that asks for one (it carries a <see cref="PromptQuery"/>).</summary>
    public string? Statusline(IpcRequest r)
    {
        if (r.ShellPrompt is not { } query || r.Usage is not { } usage) return null;
        var settings = _settings();
        var palette = new Palette();
        settings.ApplyTo(palette);
        // Copilot CLI (the one that reports AI credits) shows one row; Claude Code shows every row it gets.
        int width = usage.AiCredits is null && query.Width is { } columns ? Math.Max(MinStatusWidth, columns - AgentMargin) : 0;
        return _builder.Statusline(usage, settings.Statusline, query.Path, palette: palette, width: width);
    }
}
