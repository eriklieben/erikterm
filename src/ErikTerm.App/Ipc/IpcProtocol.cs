using System.Text.Json;
using System.Text.Json.Serialization;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Ipc;

/// <summary>
/// One request from <c>erikterm cli</c>. The wire format is one JSON object per line (UTF-8), with
/// snake_case names and absent fields omitted, e.g.
/// <c>{"command":"split-pane","pane_id":3,"direction":"Right","percent":30}</c>.
/// Which fields matter depends on <see cref="Command"/> (the subcommand name).
/// </summary>
internal sealed class IpcRequest
{
    public string Command { get; set; } = "";
    /// <summary>Target pane; null = the instance's focused pane.</summary>
    public int? PaneId { get; set; }
    public int? TabId { get; set; }
    /// <summary>Left / Right / Up / Down.</summary>
    public string? Direction { get; set; }
    public int? Percent { get; set; }
    public string? Cwd { get; set; }
    /// <summary>Program and arguments for split-pane / spawn; null = the default program.</summary>
    public string[]? Argv { get; set; }
    public string? Text { get; set; }
    public bool NoPaste { get; set; }
    /// <summary>send-to-agent: press Enter after the paste.</summary>
    public bool Submit { get; set; }
    public int? StartLine { get; set; }
    public int? EndLine { get; set; }
    public bool Escapes { get; set; }
    public int? Amount { get; set; }
    /// <summary>zoom-pane: "zoom", "unzoom" or "toggle".</summary>
    public string? Zoom { get; set; }
    public int? TabIndex { get; set; }
    public int? TabRelative { get; set; }
    public string? Title { get; set; }

    // ---- Who asks, verified: set by the server from the socket's peer, never read from the request (unlike CallerPaneId) (Ipc/IpcServer.cs, WindowFeatures/WindowPaneAccess.cs) ----
    /// <summary>The calling process, as the kernel reports it; 0 when unknown.</summary>
    [JsonIgnore] public int FromPid { get; set; }
    /// <summary>The pane the caller runs in (IpcRequests fills it in); null: outside erikterm, or unknown.</summary>
    [JsonIgnore] public int? FromPaneId { get; set; }
    /// <summary>The caller's pane runs a coding agent.</summary>
    [JsonIgnore] public bool FromAgent { get; set; }
    /// <summary>For the question: the caller's pane title or process name.</summary>
    [JsonIgnore] public string? FromName { get; set; }
    /// <summary>When the server accepted the caller's connection (Stopwatch.GetTimestamp); 0 when unknown.</summary>
    [JsonIgnore] public long ConnectedAt { get; set; }
    /// <summary>
    /// The caller is the review this erikterm started itself (Compare with main, a pull request's or a turn's review),
    /// sending comments to an agent: the very process, not one that looks like it (Panes/Pane.cs IsOwnReview).
    /// </summary>
    [JsonIgnore] public bool FromReview { get; set; }

    // ---- tmux emulation (Tmux/TmuxShim.cs) ----
    /// <summary>split-pane: the new pane's size in cells along the split (instead of <see cref="Percent"/>).</summary>
    public int? Cells { get; set; }
    /// <summary>split-pane / spawn: leave the focus where it is (tmux -d); a split in a background tab stays there.</summary>
    public bool NoFocus { get; set; }
    /// <summary>split-pane / spawn: the pane was made through the tmux shim (so respawn-pane / kill-pane may act on it).</summary>
    public bool Tmux { get; set; }
    /// <summary>split-pane / respawn-pane: Claude Code is opening an agent-team teammate's pane (Tmux/TmuxTeammates.cs).</summary>
    public bool Teammate { get; set; }
    /// <summary>split-pane / respawn-pane: the pane the tmux command came from ($TMUX_PANE): a teammate's lead.</summary>
    public int? CallerPaneId { get; set; }
    /// <summary>set-pane-color: a tmux color (blue, colour208, #rrggbb) Claude Code gave a teammate's pane.</summary>
    public string? Color { get; set; }
    /// <summary>respawn-pane: kill the running program first (tmux -k).</summary>
    public bool Kill { get; set; }
    /// <summary>select-layout: even-horizontal, even-vertical, main-horizontal, main-vertical, tiled or even (spread out evenly).</summary>
    public string? Layout { get; set; }
    /// <summary>resize-pane: absolute width / height in cells, or in percent of the tab.</summary>
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? WidthPercent { get; set; }
    public int? HeightPercent { get; set; }
    /// <summary>get-text: one line per screen row (soft-wrapped rows not joined), as tmux capture-pane without -J.</summary>
    public bool NoJoin { get; set; }
    /// <summary>The window a request is about (spawn: open the tab there; activate-window). Window ids are in `list`.</summary>
    public int? WindowId { get; set; }
    /// <summary>spawn --new-window: open a window instead of a tab.</summary>
    public bool NewWindow { get; set; }
    /// <summary>new-window (a second launch with single_instance): its config file, --set overrides and --class; the
    /// running instance only takes the launch when they match its own.</summary>
    public string? ConfigFile { get; set; }
    public string[]? Overrides { get; set; }
    public string? WindowClass { get; set; }
    /// <summary>new-window (erikterm --layout NAME): open this project layout as a tab, its relative folders from <see cref="Cwd"/>.</summary>
    public string? OpenLayout { get; set; }
    /// <summary>new-window (erikterm --profile NAME): the new window runs this profile.</summary>
    public string? OpenProfile { get; set; }
    /// <summary>set-agent-status: waiting / working / done / idle / clear.</summary>
    public string? State { get; set; }
    /// <summary>set-agent-status: what the agent is doing or asking.</summary>
    public string? Message { get; set; }
    /// <summary>set-agent-status: what a Waiting agent waits for (permission, question, auth).</summary>
    public string? Kind { get; set; }
    /// <summary>report-usage (from <c>erikterm cli statusline</c>).</summary>
    public UsageInfo? Usage { get; set; }
    /// <summary>swap-pane --with: the pane to trade places with (else the next one, or the previous with Direction "Previous").</summary>
    public int? OtherPaneId { get; set; }
    /// <summary>new-worktree: the new branch; null = named after the prompt, or a generated name.</summary>
    public string? Branch { get; set; }
    /// <summary>new-worktree: the branch or commit to start from; null = the repository's default branch.</summary>
    public string? Base { get; set; }
    /// <summary>new-worktree: the agent to start (built-in or [worktree_agents] key); null = a shell.</summary>
    public string? Agent { get; set; }
    /// <summary>new-worktree: the agent's first prompt.</summary>
    public string? Prompt { get; set; }
    /// <summary>new-worktree: the agent's arguments as one line, like the form's field; null = the configured ones.</summary>
    public string? AgentArguments { get; set; }
    /// <summary>new-worktree --model: passed with the agent's model_flag; null = the agent's own default.</summary>
    public string? Model { get; set; }
    /// <summary>new-worktree --effort: passed with the agent's effort_flag; null = the agent's own default.</summary>
    public string? Effort { get; set; }
    /// <summary>with-env: the variables the agent starts with.</summary>
    public Dictionary<string, string>? AgentEnvironment { get; set; }
    /// <summary>
    /// new-worktree from an automation: its profile folder, which the agent starts with as CLAUDE_CONFIG_DIR (Claude Code)
    /// or COPILOT_HOME (GitHub Copilot CLI).
    /// </summary>
    public string? AgentProfileDir { get; set; }
    /// <summary>automation: what to do (list, run, enable, disable) and to which automation.</summary>
    public string? AutomationAction { get; set; }
    public string? AutomationName { get; set; }
    /// <summary>new-worktree --issue: the issue whose title and body make the prompt and name the branch.</summary>
    public int? Issue { get; set; }
    /// <summary>new-worktree --pr: the pull request whose head branch is checked out.</summary>
    public int? PullRequest { get; set; }
    /// <summary>new-worktree from an automation: a taken <see cref="Branch"/> becomes branch-2, branch-3, …; never from a client.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool UniqueBranch { get; set; }
    /// <summary>
    /// new-worktree from a pull request's review: the remote its <see cref="Branch"/> is on, so nothing is looked up
    /// (GitHub and Azure DevOps alike).
    /// </summary>
    public string? Remote { get; set; }
    /// <summary>pr-vote: the pull request's repository, "owner/name" (GitHub) or "organization/project/repository" (Azure DevOps).</summary>
    public string? Repository { get; set; }
    /// <summary>pr-vote: "approve", "wait-for-author" (GitHub: request changes, <see cref="Text"/> the message) or "reject" (Azure DevOps).</summary>
    public string? Vote { get; set; }
    /// <summary>new-worktree: "tab" or "split"; null = worktree_open_in.</summary>
    public string? Placement { get; set; }
    /// <summary>wait-for-state: how long to wait; null = until the state is reached or the pane closes.</summary>
    public long? TimeoutMs { get; set; }
    // ---- run and wait (WindowFeatures/WindowRuns.cs, Host/ProgramWaiting.cs) ----
    /// <summary>run: open a new pane even when one of the caller's could be used again.</summary>
    public bool NewPane { get; set; }
    /// <summary>run: the pane stays after success too.</summary>
    public bool Keep { get; set; }
    /// <summary>The to-do command: close the caller's list instead of showing one (<see cref="Text"/>).</summary>
    public bool Close { get; set; }
    /// <summary>ask --new: write a page to start from; handled before any request.</summary>
    [JsonIgnore] public bool NewPage { get; set; }
    /// <summary>The to-do command: take this item off the caller's list.</summary>
    public string? Remove { get; set; }
    /// <summary>ask: the page's address, which <see cref="Text"/> names; <see cref="State"/>: null, "answered", "gone", or "theme" for only its colours.</summary>
    public string? Url { get; set; }
    /// <summary>run: the caller's PATH, where the program is looked up.</summary>
    public string? SearchPath { get; set; }
    /// <summary>wait: which of the pane's programs (what run answered); null = the one that runs now, or ran last.</summary>
    public int? Program { get; set; }
    /// <summary>
    /// prompt: the shell's state to draw the prompt from (Prompt/PromptService.cs). report-usage: present when the CLI wants
    /// the status line drawn by the instance (its cwd and PATH), in the reply's output.
    /// </summary>
    public PromptQuery? ShellPrompt { get; set; }
}

/// <summary>
/// One prompt request from a shell's hook (<c>erikterm prompt</c>, or zsh straight over the socket), e.g.
/// <c>{"command":"prompt","shell_prompt":{"shell":"zsh","cwd":"/home/me","exit":0,"duration_ms":1200,"width":120,"path":"...","raw":true}}</c>.
/// </summary>
internal sealed class PromptQuery
{
    /// <summary>zsh, bash, fish or pwsh: how the escapes are marked.</summary>
    public string? Shell { get; set; }
    public string? Cwd { get; set; }
    /// <summary>The last command's exit status.</summary>
    public int? Exit { get; set; }
    /// <summary>How long the last command ran; null when no command ran.</summary>
    public long? DurationMs { get; set; }
    /// <summary>The terminal's width in columns, for the right-aligned segments. report-usage: filled in here, with the pane's.</summary>
    public int? Width { get; set; }
    /// <summary>The shell's PATH: fnm, nvm and volta change it per folder, and node is looked up on it.</summary>
    public string? Path { get; set; }
    /// <summary>Answer with the prompt text alone and close the connection (no JSON to decode in the shell).</summary>
    public bool Raw { get; set; }
    /// <summary>The shell's first prompt: no empty line before it.</summary>
    public bool First { get; set; }
    /// <summary>
    /// With <see cref="Raw"/>: keep the connection after the answer and send the prompt again, drawn anew, when the git
    /// run it started changed it (the shell redraws it); each answer then ends with U+001E (Prompt/PromptService.cs).
    /// </summary>
    public bool Redraw { get; set; }
    /// <summary>Where the shell runs (root, ssh, a container), as the shell's side found it; null from an older client.</summary>
    public Prompt.PromptFacts? Facts { get; set; }
}

/// <summary>Exit statuses of <c>erikterm cli</c>.</summary>
internal static class CliExit
{
    public const int Ok = 0, Failed = 1, TimedOut = 2, PaneGone = 3;
}

/// <summary>
/// Exit statuses of <c>erikterm cli run</c> and <c>wait</c>, which otherwise exit with the program's own status: the
/// ones `timeout` and `docker run` use, so they stay clear of what programs return.
/// </summary>
internal static class RunExit
{
    public const int TimedOut = 124, ErikTermFailed = 125, Interrupted = 130;
}

/// <summary>What <c>run --wait</c> and <c>wait</c> print with --format json.</summary>
internal sealed class RunResult
{
    public int PaneId { get; set; }
    /// <summary>The program's status; null when the wait was for a text.</summary>
    public int? ExitStatus { get; set; }
    public long? DurationMs { get; set; }
    /// <summary>wait --text: the line it is in.</summary>
    public string? Matched { get; set; }
}

/// <summary>An agent's session usage, from its status line (see AgentUsage).</summary>
internal sealed class UsageInfo
{
    public string? Model { get; set; }
    public double? CostUsd { get; set; }
    public double? ContextPercent { get; set; }
    public long? ContextTokens { get; set; }
    public long? ContextSize { get; set; }
    public string? SessionId { get; set; }
    /// <summary>The session this one was forked from (from its transcript): its totals were carried over, not spent again.</summary>
    public string? ForkedFrom { get; set; }
    /// <summary>The agent's working directory (statusLine workspace.current_dir).</summary>
    public string? Cwd { get; set; }
    /// <summary>Wall-clock session time so far (cost.total_duration_ms; carries on across resumes).</summary>
    public long? DurationMs { get; set; }
    /// <summary>Time spent waiting for the model so far (cost.total_api_duration_ms).</summary>
    public long? ApiDurationMs { get; set; }
    /// <summary>The reasoning effort the agent runs with, when its status line says ("medium", "high").</summary>
    public string? Effort { get; set; }
    /// <summary>The account's usage windows (rate_limits: five_hour, seven_day, spend_limit); null when not reported.</summary>
    public List<LimitInfo>? Limits { get; set; }
    /// <summary>The prompt cache: the share of the last answer's input read from it (0–100), when known.</summary>
    public double? CacheHitPercent { get; set; }
    /// <summary>The prompt cache's lifetime in seconds (300 or 3600), when known.</summary>
    public int? CacheTtlSeconds { get; set; }
    /// <summary>When the prompt cache was last written or read (Unix seconds), when known.</summary>
    public long? CacheAt { get; set; }

    // GitHub Copilot CLI's billing. These fields came later: an older erikterm skips them (System.Text.Json ignores
    // properties it doesn't know), and an older erikterm cli leaves them out (null), so both directions keep working.
    // (An older erikterm cli also sends premium_requests, which is skipped the same way.)

    /// <summary>The session's AI credits so far (Copilot's ai_used.total_nano_aiu / 1e9).</summary>
    public double? AiCredits { get; set; }
    /// <summary>True when <see cref="CostUsd"/> is an estimate from <see cref="AiCredits"/>, not the agent's own figure; null otherwise.</summary>
    public bool? CostEstimated { get; set; }

    /// <summary>
    /// The Claude Code profile: the agent's <c>CLAUDE_CONFIG_DIR</c> (Ui/AgentStatus/AgentProfile.cs); null for the default
    /// one. Each profile is its own subscription, so its usage windows and spending are kept apart.
    /// </summary>
    public string? Profile { get; set; }
}

/// <summary>One usage window of Claude Code's <c>rate_limits</c>.</summary>
internal sealed class LimitInfo
{
    /// <summary>"five_hour", "seven_day" or "spend_limit".</summary>
    public string Kind { get; set; } = "";
    public double UsedPercent { get; set; }
    /// <summary>When the window resets, Unix seconds (0: unknown).</summary>
    public long ResetsAt { get; set; }
    public double? UsedUsd { get; set; }
    public double? LimitUsd { get; set; }
    /// <summary>spend_limit only: "daily", "weekly" or "monthly".</summary>
    public string? Period { get; set; }
}

/// <summary>A pane running a coding agent, as <c>agents</c> shows it.</summary>
internal sealed class AgentInfo
{
    public int WindowId { get; set; }
    public int PaneId { get; set; }
    public int TabId { get; set; }
    public int TabIndex { get; set; }
    /// <summary>Agent id ("claude-code", "codex", …).</summary>
    public string Agent { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>waiting / working / done / idle.</summary>
    public string State { get; set; } = "";
    public string? Kind { get; set; }
    public string? Message { get; set; }
    /// <summary>Where the state came from: osc7501, hook, notification, heuristic, title, activity.</summary>
    public string Source { get; set; } = "";
    public int SecondsInState { get; set; }
    public int? Progress { get; set; }
    public string Cwd { get; set; } = "";
    public bool IsFocused { get; set; }
    public UsageInfo? Usage { get; set; }
}

/// <summary>The reply to one request, on one line.</summary>
internal sealed class IpcResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    /// <summary>Text the CLI prints as-is (get-text).</summary>
    public string? Output { get; set; }
    /// <summary>ask: the colours of the window's theme, for the page.</summary>
    public string? Css { get; set; }
    /// <summary>ask: this erikterm also answers <see cref="IpcRequest.State"/> "theme" with the <see cref="Css"/> of that moment.</summary>
    public bool? CssFollows { get; set; }
    /// <summary>The new pane (split-pane, spawn) or the neighbour (get-pane-direction).</summary>
    public int? PaneId { get; set; }
    /// <summary>The window a new tab / window went into (spawn, new-window).</summary>
    public int? WindowId { get; set; }
    public List<PaneInfo>? Panes { get; set; }
    public List<AgentInfo>? Agents { get; set; }
    /// <summary>automation list: each [[automation]] with its schedule and runs.</summary>
    public List<AutomationInfo>? Automations { get; set; }
    /// <summary>inbox: the pull requests, issues and work items of Issues &amp; PRs (Integrations/Inbox.cs).</summary>
    public InboxReport? Inbox { get; set; }
    /// <summary>run: which of the pane's programs it started.</summary>
    public int? Program { get; set; }
    /// <summary>wait: the program's exit status and how long it ran.</summary>
    public int? ExitStatus { get; set; }
    public long? DurationMs { get; set; }
    /// <summary>wait --text: the line the text is in.</summary>
    public string? Matched { get; set; }
    /// <summary>The CLI's exit status for this failure; null = <see cref="CliExit.Failed"/>.</summary>
    public int? ExitCode { get; set; }
    /// <summary>Not sent as JSON: a raw prompt reply is written as this text alone, and the connection closed (PromptQuery.Raw).</summary>
    [JsonIgnore]
    public string? RawOutput { get; set; }
    /// <summary>Not sent as JSON: after <see cref="RawOutput"/>, text to send once this finishes (null: none), then the connection ends.</summary>
    [JsonIgnore]
    public Task<string?>? RawFollowUp { get; set; }
    /// <summary>
    /// Not sent as JSON: after <see cref="RawOutput"/> and <see cref="RawFollowUp"/> (whose text it is handed, or null),
    /// more texts to send as they come, for as long as the client keeps the connection: a shell's prompt that follows
    /// its repository while it is shown. The token is cancelled when the client hangs up.
    /// </summary>
    [JsonIgnore]
    public Func<string?, CancellationToken, IAsyncEnumerable<string>>? RawUpdates { get; set; }
    /// <summary>Not sent: the real reply comes later, so the main thread isn't held up. The server cancels it when the client hangs up.</summary>
    [JsonIgnore]
    public TaskCompletionSource<IpcResponse>? Later { get; set; }

    public static IpcResponse Success() => new() { Ok = true };
    public static IpcResponse Failure(string error, int? exitCode = null) => new() { Ok = false, Error = error, ExitCode = exitCode };
}

/// <summary>A pane as <c>list --format json</c> shows it; field names follow <c>wezterm cli list</c>.</summary>
internal sealed class PaneInfo
{
    public int WindowId { get; set; }
    public int TabId { get; set; }
    public int TabIndex { get; set; }
    public string? TabTitle { get; set; }
    public int PaneId { get; set; }
    public string Workspace { get; set; } = "default";
    public PaneSize Size { get; set; } = new();
    public string Title { get; set; } = "";
    /// <summary>file:// URI from OSC 7, or "".</summary>
    public string Cwd { get; set; } = "";
    public int CursorX { get; set; }
    public int CursorY { get; set; }
    /// <summary>The active pane of its tab.</summary>
    public bool IsActive { get; set; }
    public bool IsZoomed { get; set; }
    /// <summary>The active pane of the active tab of the focused window: where typing goes.</summary>
    public bool IsFocused { get; set; }
    public string? TtyName { get; set; }
    public string? ForegroundProcessName { get; set; }
    /// <summary>OSC 1337 SetUserVar values, e.g. IS_NVIM.</summary>
    public Dictionary<string, string>? UserVars { get; set; }

    // ---- for the tmux emulation ----
    /// <summary>The pane's first process (its shell).</summary>
    public int Pid { get; set; }
    /// <summary>Position in cells from the tab's top-left corner.</summary>
    public int Left { get; set; }
    public int Top { get; set; }
    /// <summary>The foreground program is real tmux: the emulation leaves this pane alone.</summary>
    public bool RealTmux { get; set; }
    /// <summary>A title set with tmux select-pane -T.</summary>
    public string? PaneTitle { get; set; }
    /// <summary>The foreground program's directory (else the shell's / OSC 7), as a path.</summary>
    public string? CurrentPath { get; set; }
    /// <summary>Made through the tmux shim (split-window / new-window).</summary>
    public bool CreatedByTmux { get; set; }
    /// <summary>DECCKM: arrow keys are sent as SS3.</summary>
    public bool CursorKeysApplication { get; set; }
    public int HistorySize { get; set; }
    public int HistoryLimit { get; set; }
    /// <summary>The pane's tab is its window's active tab (tmux window_active, whether or not the window has focus).</summary>
    public bool TabActive { get; set; }
    /// <summary>The coding agent running there ("claude-code", "codex", …), or null.</summary>
    public string? Agent { get; set; }
    /// <summary>Its state: waiting / working / done / idle (null without an agent).</summary>
    public string? AgentStatus { get; set; }
    /// <summary>It keeps running hidden, as a pill: an agent-team teammate's (tmux_agent_panes = "pills"), or a minimized command pane.</summary>
    public bool Parked { get; set; }
}

/// <summary>An automation as <c>automation list</c> shows it.</summary>
internal sealed class AutomationInfo
{
    public string Name { get; set; } = "";
    public string Schedule { get; set; } = "";
    public bool Enabled { get; set; }
    public bool Running { get; set; }
    /// <summary>"in 42m", "Mon 09:30", "disabled".</summary>
    public string Next { get; set; } = "";
    /// <summary>"Sat 14:00 · done · $0.12"; "" when it never ran.</summary>
    public string Last { get; set; } = "";
    /// <summary>When the latest missed slot was; "" when none was missed since the last run.</summary>
    public string Missed { get; set; } = "";
}

internal sealed class PaneSize
{
    public int Rows { get; set; }
    public int Cols { get; set; }
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
}

/// <summary>Source-generated serializers: no reflection, so it works under Native AOT and trimming.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IpcRequest))]
[JsonSerializable(typeof(IpcResponse))]
[JsonSerializable(typeof(List<PaneInfo>))]
[JsonSerializable(typeof(List<AgentInfo>))]
[JsonSerializable(typeof(List<AutomationInfo>))]
[JsonSerializable(typeof(InboxReport))]
[JsonSerializable(typeof(RunResult))]
internal sealed partial class IpcJson : JsonSerializerContext
{
    /// <summary>Indented, for <c>list --format json</c>.</summary>
    public static readonly IpcJson Pretty = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    });

    public static string Encode(IpcRequest r) => JsonSerializer.Serialize(r, Default.IpcRequest);
    public static string Encode(IpcResponse r) => JsonSerializer.Serialize(r, Default.IpcResponse);

    /// <summary>Null on malformed input.</summary>
    public static IpcRequest? DecodeRequest(string line)
    {
        try { return JsonSerializer.Deserialize(line, Default.IpcRequest); }
        catch (JsonException) { return null; }
    }

    public static IpcResponse? DecodeResponse(string line)
    {
        try { return JsonSerializer.Deserialize(line, Default.IpcResponse); }
        catch (JsonException) { return null; }
    }
}
