using System.Globalization;
using ErikTerm.Core;

namespace ErikTerm.Config;

public enum Osc52Policy { Allow, Ask, Deny }

/// <summary>shell_integration: whether erikterm injects its OSC 133 / OSC 7 scripts into the shells it starts itself.</summary>
public enum ShellIntegrationMode { Auto, Off }

/// <summary>How the tmux emulation shows Claude Code's agent-team teammates (tmux_agent_panes).</summary>
public enum TmuxAgentPanes
{
    /// <summary>Parked: the teammate keeps running hidden, as a pill in a strip below the lead pane; a click opens it as a split.</summary>
    Pills,
    /// <summary>As tmux shows them: a split per teammate.</summary>
    Split,
}

/// <summary>window_padding_color: what fills the room around a pane's cells (the window padding and the pixels no whole cell fits in).</summary>
public enum WindowPaddingColor
{
    /// <summary>The terminal's background.</summary>
    Background,
    /// <summary>The background of the cells next to it, row by row and column by column: a program's own background reaches the window's edge.</summary>
    Extend,
}

/// <summary>tab_title: what a tab that wasn't named shows.</summary>
public enum TabTitleMode
{
    /// <summary>The program in front, or a shell's folder.</summary>
    Program,
    /// <summary>The title the program set itself (OSC 0 / 2) when it set one, else as <see cref="Program"/>.</summary>
    Title,
}

/// <summary>agent_waiting_glow: where a pane whose agent waits for you glows red.</summary>
public enum AgentWaitingGlow
{
    /// <summary>In the pane's top-right corner, behind its status box.</summary>
    Corner,
    /// <summary>Along all four edges of the pane, and round its status box.</summary>
    Edge,
}

/// <summary>pr_merge_method: how a watched pull request is merged (Watch PR Until Merged).</summary>
public enum PrMergeMethod
{
    /// <summary>GitHub: squash when the repository allows it, else a merge commit, else rebase. Azure DevOps: its default merge.</summary>
    Auto,
    /// <summary>One commit on the base branch.</summary>
    Squash,
    /// <summary>A merge commit.</summary>
    Merge,
    /// <summary>The commits rebased onto the base branch (GitHub only).</summary>
    Rebase,
}

/// <summary>agent_status_box: how a pane's agent status box starts out (the palette and the box itself change it).</summary>
public enum AgentStatusBox
{
    /// <summary>The status dot and the amount spent, about one text row high.</summary>
    Collapsed,
    /// <summary>The state, what the agent is doing, and the amount with its context use.</summary>
    Expanded,
    /// <summary>No box: the tab dot, the waiting glow and the overview still show the state.</summary>
    Hidden,
}

/// <summary>
/// update_restart: when the erikterm binary changes on disk (a new version installed), Ask offers to restart into it
/// with every shell kept running; Never doesn't (the palette's Restart erikterm (Keep Shells) still does it).
/// </summary>
public enum UpdateRestartMode { Ask, Never }

/// <summary>stay_awake: whether the computer is kept from sleeping while an agent works.</summary>
public enum StayAwakeMode { PluggedIn, Always, Off }

/// <summary>
/// wezterm's window_close_confirmation: AlwaysPrompt asks before closing a pane, tab or window in which something other
/// than a shell runs (a program, a coding agent even when idle); NeverPrompt closes at once.
/// </summary>
public enum WindowCloseConfirmation { AlwaysPrompt, NeverPrompt }

/// <summary>
/// Whether a borderless window draws its own minimize / maximize / close buttons. Auto turns them on where the
/// platform puts window buttons on the right and expects the app to draw them in a borderless window, and off on
/// macOS, whose buttons belong top-left and are the system's to draw.
/// </summary>
public enum WindowControlsMode { Auto, On, Off }

/// <summary>
/// How a borderless window makes room for the chrome that slides in at its top edge. Grow moves the window up and
/// makes it taller, so the text stays where it is on screen; Push keeps the window still and slides the text down
/// inside it. Either way the panes keep their rows and columns, so nothing reflows.
/// </summary>
public enum ChromeRevealMode { Grow, Push }

/// <summary>
/// What the compositor paints behind a translucent window. Only Windows acts on it: elsewhere the blur behind a
/// window is the compositor's own business and an application cannot ask for it.
/// </summary>
public enum WindowBlurMode
{
    /// <summary>Blur a see-through window, leave an opaque one alone.</summary>
    Auto,
    None,
    /// <summary>A live blur of whatever is behind the window (Windows Terminal's "acrylic").</summary>
    Acrylic,
    /// <summary>Tinted from the wallpaper instead of from what is behind the window.</summary>
    Mica,
}

public enum CursorStyle { SteadyBlock, BlinkingBlock, SteadyUnderline, BlinkingUnderline, SteadyBar, BlinkingBar }

/// <summary>
/// wezterm's exit_behavior: what a pane does when its program exits. Close (the default, as in wezterm) closes it;
/// Hold keeps it with its output and a bar offering restart / close; CloseOnCleanExit closes on exit status 0 and holds
/// otherwise (note that a shell exits with its last command's status).
/// </summary>
public enum ExitBehavior { Close, Hold, CloseOnCleanExit }

/// <summary>One [worktree_agents.NAME] table; null keeps the built-in value (or the default for a new agent).</summary>
public sealed record WorktreeAgentSettings(string Key, string? Name, string? Command, IReadOnlyList<string>? Args, IReadOnlyList<string>? PromptArgs)
{
    /// <summary>models: the Model field's choices (passed with <see cref="ModelFlag"/>).</summary>
    public IReadOnlyList<string>? Models { get; init; }
    public string? ModelFlag { get; init; }
    /// <summary>efforts: the Effort field's choices (passed with <see cref="EffortFlag"/>).</summary>
    public IReadOnlyList<string>? Efforts { get; init; }
    public string? EffortFlag { get; init; }
}

/// <summary>How a blinking cursor blinks: on/off with eased edges, or a continuous breathing pulse (Sublime Text's "phase").</summary>
public enum CursorBlinkStyle { Fade, Phase }

/// <summary>Bar/underline cursor thickness: in window points (scaled with the display), or a fraction of the cell; both 0 = automatic.</summary>
public readonly record struct CursorThickness(double Points, double Cells)
{
    public static CursorThickness Auto => default;
    public bool IsAuto => Points <= 0 && Cells <= 0;

    /// <summary>"1.5px" / 1.5 (points), "0.1cell", "10%" (of the cell); null when unreadable.</summary>
    public static CursorThickness? Parse(object value)
    {
        switch (value)
        {
            case long l when l > 0 && l <= 32: return new(l, 0);
            case double d when d > 0 && d <= 32: return new(d, 0);
            case string s:
                s = s.Trim().ToLowerInvariant();
                static double? Num(string t) =>
                    double.TryParse(t.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
                if (s.EndsWith("px") && Num(s[..^2]) is { } px && px > 0 && px <= 32) return new(px, 0);
                if (s.EndsWith("cell") && Num(s[..^4]) is { } c && c > 0 && c <= 1) return new(0, c);
                if (s.EndsWith('%') && Num(s[..^1]) is { } pc && pc > 0 && pc <= 100) return new(0, pc / 100);
                return null;
            default: return null;
        }
    }
}

/// <summary>wezterm's inactive_pane_hsb: multipliers applied to the colors of unfocused panes.</summary>
public readonly record struct Hsb(double Hue, double Saturation, double Brightness);

public readonly record struct Padding(int Left, int Top, int Right, int Bottom)
{
    public static Padding All(int v) => new(v, v, v, v);
}

/// <summary>
/// erikterm settings. Keys deliberately reuse wezterm's names so a wezterm.lua translates line by line.
/// Every property has a default; the config file only overrides.
/// </summary>
public sealed record Settings
{
    public string Font { get; init; } = "JetBrains Mono";
    public IReadOnlyList<string> FontFallback { get; init; } = [];
    public double FontSize { get; init; } = 12;
    public double LineHeight { get; init; } = 1.0;
    /// <summary>OpenType features for HarfBuzz shaping, e.g. "calt=0"; an empty list disables shaping (no ligatures).</summary>
    public IReadOnlyList<string> HarfbuzzFeatures { get; init; } = ["calt=1", "liga=1", "clig=1"];

    public ColorScheme Colors { get; init; } = ColorSchemes.Erik;
    /// <summary>
    /// <c>color_scheme = { dark = "…", light = "…" }</c>: a scheme for each of the system's appearances, with [colors] on
    /// top of both. Null: one scheme, whatever the system shows. As read from the file, <see cref="Colors"/> is the dark
    /// one; <see cref="ForSystem"/> picks.
    /// </summary>
    public SchemePair? SystemSchemes { get; init; }
    /// <summary>The system shows light windows rather than dark ones. Not in the file: <see cref="ForSystem"/> sets it.</summary>
    public bool SystemLight { get; init; }

    /// <summary>These settings for a system that shows light or dark windows: with <see cref="SystemSchemes"/>, <see cref="Colors"/> is the scheme for that.</summary>
    public Settings ForSystem(bool light) => this with { SystemLight = light, Colors = SystemSchemes?.For(light) ?? Colors };

    /// <summary>What to tell someone who picked a scheme for now (the palette's themes, :theme): the line that keeps it.</summary>
    public string KeepSchemeHint(string name)
    {
        if (SystemSchemes is null) return $"Set color_scheme = \"{name}\" in the config to keep it";
        string inUse = SystemLight ? "light" : "dark";
        return $"Set {inUse} = \"{name}\" in the config's color_scheme to keep it";
    }
    public bool BoldBrightensAnsiColors { get; init; } = true;
    public double WindowBackgroundOpacity { get; init; } = 1.0;
    /// <summary>The opacity while another window has the keyboard; null: solid where Windows takes the blur away then, else as in the foreground.</summary>
    public double? WindowUnfocusedOpacity { get; init; }
    public double TextBackgroundOpacity { get; init; } = 1.0;

    public CursorStyle DefaultCursorStyle { get; init; } = CursorStyle.SteadyBlock;
    /// <summary>Time between the blinking cursor's visible and invisible states (wezterm's cursor_blink_rate); 0 = never blink.</summary>
    public int CursorBlinkRate { get; init; } = 800;
    /// <summary>Fade (on/off with eased edges) or Phase (a continuous pulse).</summary>
    public CursorBlinkStyle CursorBlinkStyle { get; init; } = CursorBlinkStyle.Fade;
    /// <summary>Width of the bar cursor / height of the underline cursor; Auto follows the font's line thickness.</summary>
    public CursorThickness CursorThickness { get; init; } = CursorThickness.Auto;
    /// <summary>cursor_height: a bar cursor's height in multiples of the font size; 0 fills the cell.</summary>
    public double CursorHeight { get; init; } = 1.19;

    /// <summary>"cell" (0) or a multiple of the font size; null when unreadable.</summary>
    public static double? ParseCursorHeight(object value) => value switch
    {
        string s when s.Trim().Equals("cell", StringComparison.OrdinalIgnoreCase) => 0,
        long l when l >= 1 && l <= 2 => l,
        double d when d >= 0.3 && d <= 2 => d,
        _ => null,
    };
    /// <summary>The cursor glides to its new position on short moves.</summary>
    public bool CursorAnimation { get; init; } = true;
    /// <summary>Scrolling eases between lines (and follows trackpads pixel by pixel) instead of jumping whole lines.</summary>
    public bool SmoothScrolling { get; init; } = true;
    public bool WindowDecorations { get; init; } = true;
    /// <summary>Linux: "auto" (Vulkan with only AMD graphics, else OpenGL), "vulkan" or "opengl". Read when a window opens.</summary>
    public string Renderer { get; init; } = "auto";
    /// <summary>Only ever shown when window_decorations = "NONE": a decorated window already has its own.</summary>
    public WindowControlsMode WindowControls { get; init; } = WindowControlsMode.Auto;
    /// <summary>Only for a borderless window on Windows and macOS, where the chrome slides in at the top edge.</summary>
    public ChromeRevealMode ChromeReveal { get; init; } = ChromeRevealMode.Grow;
    /// <summary>Windows only; needs window_background_opacity below 1 to be visible at all.</summary>
    public WindowBlurMode WindowBlur { get; init; } = WindowBlurMode.Auto;
    public Padding WindowPadding { get; init; } = Padding.All(6);
    /// <summary>window_padding_color: "background", or "extend" for the color of the program next to the padding (ghostty's window-padding-color).</summary>
    public WindowPaddingColor WindowPaddingColor { get; init; } = WindowPaddingColor.Background;
    public int InitialCols { get; init; } = 120;
    public int InitialRows { get; init; } = 32;

    public int ScrollbackLines { get; init; } = 10_000;
    public IReadOnlyList<string>? DefaultProg { get; init; }
    /// <summary>
    /// The profile new tabs and panes start (a detected shell or a [[profile]], by name). Unset, or a name that isn't
    /// found: default_prog, else the platform's shell, as before profiles existed.
    /// </summary>
    public string? DefaultProfile { get; init; }
    /// <summary>[[profile]]: profiles to add, and changes to (or hidden = true for) the detected ones (Profiles.cs).</summary>
    public IReadOnlyList<ProfileSettings> Profiles { get; init; } = [];
    public string? DefaultCwd { get; init; }
    public IReadOnlyDictionary<string, string> SetEnvironmentVariables { get; init; } = new Dictionary<string, string>();
    /// <summary>What a pane does when its program exits (wezterm's names): close, hold, or close only on exit status 0.</summary>
    public ExitBehavior ExitBehavior { get; init; } = ExitBehavior.Close;
    /// <summary>run_close_after: seconds until a command pane (`erikterm cli run`) whose program succeeded closes; null = never.</summary>
    public int? RunCloseAfterSeconds { get; init; } = 5;
    /// <summary>run_close_failed_after: the same after a failure; null = never, the default.</summary>
    public int? RunCloseFailedAfterSeconds { get; init; }
    /// <summary>"auto": the zsh, bash or fish erikterm starts itself gets the integration without any dotfile edits; "off": never.</summary>
    public ShellIntegrationMode ShellIntegration { get; init; } = ShellIntegrationMode.Auto;

    /// <summary>
    /// TERM for programs: "auto" (default) is xterm-erikterm when that terminfo entry is installed
    /// (scripts/install-terminfo.sh), else xterm-256color; any other value is used as given. Not set on Windows.
    /// </summary>
    public string Term { get; init; } = "auto";

    // --- Panes & UI (wezterm names where wezterm has the setting) ---
    public Hsb InactivePaneHsb { get; init; } = new(1.0, 0.9, 0.8);
    public uint? CommandPaletteBgColor { get; init; }
    public uint? CommandPaletteFgColor { get; init; }
    public double CommandPaletteFontSize { get; init; } = 12;
    public int CommandPaletteRows { get; init; } = 12;
    public uint? PaneSelectBgColor { get; init; }
    public uint? PaneSelectFgColor { get; init; }
    public double PaneSelectFontSize { get; init; } = 36;
    public bool VisualBell { get; init; } = true;
    /// <summary>
    /// bell_attention: a bell (BEL) in a tab that isn't showing puts a bell on that tab until you open it, and a bell in
    /// a window without focus makes the window ask for attention. Agents' bells are theirs (agent_urgency).
    /// </summary>
    public bool BellAttention { get; init; } = true;
    /// <summary>
    /// Text is drawn with at least this contrast ratio (WCAG: 1 = off, 4.5 = AA, 7 = AAA) against its cell's background,
    /// moving its color toward white or black as far as needed (kitty / ghostty's minimum_contrast). Null when the config
    /// doesn't set it: the color scheme's own default applies (<see cref="ColorScheme.MinimumContrast"/>, 4.5 for the
    /// built-in schemes, off for scheme files); a value the user sets always wins.
    /// </summary>
    public double? MinimumContrast { get; init; }

    /// <summary>The minimum_contrast panes in <paramref name="scheme"/> are drawn with: the config's, else the scheme's.</summary>
    public double MinimumContrastFor(ColorScheme scheme) => MinimumContrast ?? scheme.MinimumContrast;
    /// <summary>Length of UI animations (splits, menus, focus dimming). 0 disables them.</summary>
    public int AnimationDurationMs { get; init; } = 160;
    /// <summary>screensaver_after: minutes without a key, click or mouse move before digital rain covers the window; 0 = off.</summary>
    public int ScreensaverAfterMinutes { get; init; }
    /// <summary>screensaver_color: the rain's color; null = the color scheme's green.</summary>
    public uint? ScreensaverColor { get; init; }
    /// <summary>screensaver_unfocused_only: the window with the keyboard focus never rains.</summary>
    public bool ScreensaverUnfocusedOnly { get; init; }
    /// <summary>screensaver_glyphs: "katakana", "binary" or "screen" (the text in the window).</summary>
    public string ScreensaverGlyphs { get; init; } = "katakana";
    /// <summary>screensaver_style: "rain", "dim" (black, the clock and agents' line only; no motion), "starfield" or "aquarium".</summary>
    public string ScreensaverStyle { get; init; } = "rain";
    /// <summary>screensaver_clock: the time in the middle of the rain.</summary>
    public bool ScreensaverShowsClock { get; init; }
    public bool EnableTabBar { get; init; } = true;
    public bool HideTabBarIfOnlyOneTab { get; init; } = true;
    /// <summary>tab_title: "program" names a tab after the program in front (a shell: its folder), "title" after the title that program set, when it set one.</summary>
    public TabTitleMode TabTitle { get; init; } = TabTitleMode.Program;
    /// <summary>ctrl_tab_order: what Ctrl+Tab cycles through ("recent" through the list, "position" by the bar's order with no list).</summary>
    public string CtrlTabOrder { get; init; } = "recent";
    /// <summary>tab_switcher_double_ctrl: tapping Ctrl twice on its own opens the tab list.</summary>
    public bool TabSwitcherDoubleCtrl { get; init; } = true;

    // --- Accessibility: follow the operating system unless set (AccessibilityPolicy applies them) ---
    /// <summary>reduce_motion: no UI animations, gliding cursor, smooth scrolling or blinking cursor.</summary>
    public AccessibilityMode ReduceMotion { get; init; } = AccessibilityMode.Auto;
    /// <summary>high_contrast: minimum_contrast of at least 7 and stronger UI chrome (and on Windows the theme's colours).</summary>
    public AccessibilityMode HighContrast { get; init; } = AccessibilityMode.Auto;
    /// <summary>text_scale: the font sizes follow the system's text size.</summary>
    public TextScaleMode TextScale { get; init; } = TextScaleMode.Auto;

    /// <summary>Whether programs may set the clipboard with OSC 52 (reading it is never allowed): allow, ask (a bar in the window), deny.</summary>
    public Osc52Policy Osc52 { get; init; } = Osc52Policy.Ask;
    /// <summary>The older on/off switch (enable_osc52; true = allow, false = deny). osc52 wins when both are set.</summary>
    public bool EnableOsc52 => Osc52 != Osc52Policy.Deny;

    /// <summary>
    /// remote_control: what <c>erikterm cli</c> may do. "ask": reading or typing into a pane other than the caller's own
    /// (or one it opened, or its teammates) asks first; "full": anything, no questions; "off": no control socket at all
    /// (takes a restart). --remote-control and --no-remote-control set full and off for one launch.
    /// </summary>
    public string RemoteControl { get; init; } = "ask";
    /// <summary>remote_control_agents: with "ask", a pane running a coding agent may read and type into other panes without asking.</summary>
    public bool RemoteControlAgents { get; init; }
    /// <summary>Outside a bracketed paste, strip ESC sequences and control characters (but TAB and Enter) from pasted text. Inside one they always go.</summary>
    public bool PasteSanitize { get; init; } = true;
    /// <summary>
    /// paste_confirm_multiline: ask before pasting several lines from the clipboard or the primary selection into a
    /// program that hasn't turned on bracketed paste, where every line break is Enter and each line runs as it arrives.
    /// </summary>
    public bool PasteConfirmMultiline { get; init; } = true;
    /// <summary>
    /// Let programs send kitty graphics by naming a file, temporary file or shared memory object (t=f / t=t / t=s)
    /// for the terminal to read. Off: anything printed to the terminal could make it read your files. Inline image
    /// data (t=d, what Claude Code and most tools use) always works.
    /// </summary>
    public bool AllowKittyFileTransmission { get; init; }
    /// <summary>
    /// New panes get $TMUX / $TMUX_PANE and a `tmux` that drives erikterm (so Claude Code's agent teams open
    /// erikterm panes); real tmux still runs when started interactively.
    /// </summary>
    public bool TmuxEmulation { get; init; } = true;
    /// <summary>Claude Code agent-team teammates opened through the tmux emulation: pills below the lead pane, or splits.</summary>
    public TmuxAgentPanes TmuxAgentPanes { get; init; } = TmuxAgentPanes.Pills;

    /// <summary>Detect coding agents (Claude Code, Codex, …) and show their state on tabs and panes.</summary>
    public bool AgentStatus { get; init; } = true;
    /// <summary>How the status box in an agent pane's top-right corner starts out: collapsed, expanded or hidden.</summary>
    public AgentStatusBox AgentStatusBox { get; init; } = AgentStatusBox.Collapsed;
    /// <summary>Offer to set up erikterm's status line when Claude Code or GitHub Copilot CLI runs without it.</summary>
    public bool AgentStatuslineOffer { get; init; } = true;
    /// <summary>Offer to install the skill that teaches an agent erikterm's panes when it runs without it.</summary>
    public bool AgentSkillOffer { get; init; } = true;
    /// <summary>Where a waiting agent's pane glows: its corner, or all round its edges.</summary>
    public AgentWaitingGlow AgentWaitingGlow { get; init; } = AgentWaitingGlow.Corner;
    /// <summary>Desktop notification (notify-send) / toast when an agent waits or finishes out of sight.</summary>
    public bool AgentNotifications { get; init; } = true;
    /// <summary>Flash the window in the taskbar when an agent waits while the window is unfocused.</summary>
    public bool AgentUrgency { get; init; } = true;

    // --- Notifications (agents, OSC 9 / 777 / 99) ---
    /// <summary>
    /// Desktop notifications (notify-send): "on", "off", or "ask" / unset — use the answer remembered in
    /// preferences.json, and ask with a bar in the window the first time. "on"/"off" here win over that answer;
    /// agent_notifications = false additionally keeps agents' notifications off the desktop.
    /// </summary>
    public string? OsNotifications { get; init; }
    /// <summary>The in-window notification bar (latest unread notification, unread count, Jump); off: toasts as before.</summary>
    public bool NotificationBar { get; init; } = true;
    /// <summary>"top" (under the tab bar) or "bottom".</summary>
    public string NotificationBarPosition { get; init; } = "top";
    /// <summary>Which notifications the bar shows: the open tab's ("tab", the default; others stay on their tabs and in the panel) or every window's ("all").</summary>
    public string NotificationBarScope { get; init; } = "tab";
    /// <summary>How long a notification that isn't waiting for you stays in the bar (it stays unread in the panel); 0 = until dismissed.</summary>
    public int NotificationBarTimeoutMs { get; init; } = 10_000;
    /// <summary>How the Notifications panel opens: "grouped" (rows by window, tab and pane) or "detail" (a short list, and the selected one with a map of its window). V switches; the last switch holds until erikterm restarts.</summary>
    public string NotificationsView { get; init; } = "grouped";
    /// <summary>
    /// Seconds a shell command (OSC 133) must run before its end is announced — when it ends in a pane you aren't
    /// looking at — as "✓ make finished in 1m 12s" / "✗ make exited 2" through the notifications; 0 turns it off.
    /// </summary>
    public double NotifyCommandDuration { get; init; } = 10;
    /// <summary>
    /// [[alert]] tables: a regular expression matched against each line a pane prints, and what happens on a match
    /// (a notification, a colored dot on the tab, or a bell). Bad rules are reported and skipped (OutputAlerts.cs).
    /// </summary>
    public IReadOnlyList<OutputAlertRule> Alerts { get; init; } = [];

    // --- Developer-tool integrations (erikterm's own) ---
    /// <summary>Branch, ahead/behind and change counts per pane (git status in the background) on tabs and panes.</summary>
    public bool GitStatus { get; init; } = true;
    /// <summary>
    /// git_trusted_folders: folders (and everything below them, ~ expanded) where erikterm's own git may run the programs
    /// a repository's configuration names: a content filter other than git-lfs and git-crypt, a merge driver, a
    /// submodule's configuration (<see cref="TrustedFolders"/>). Elsewhere such a repository shows its branch only.
    /// </summary>
    public IReadOnlyList<string> GitTrustedFolders { get; init; } = [];
    /// <summary>
    /// git_trust_after_command: a repository in which you ran a git command yourself, at the prompt of a pane's own
    /// shell, counts as trusted from then on: erikterm running git there adds nothing to what you did. Off: only
    /// git_trusted_folders and your answer to the question count.
    /// </summary>
    public bool GitTrustAfterCommand { get; init; } = true;
    /// <summary>The branch's pull request and CI checks via the GitHub CLI (gh), when it is installed and logged in.</summary>
    public bool GithubStatus { get; init; } = true;
    /// <summary>An Azure DevOps branch's pull request, pipelines and policies in the corner box, via az (azure-devops extension) when logged in.</summary>
    public bool AzureDevopsStatus { get; init; } = true;

    /// <summary>Watch PR Until Merged: how many times CI failures (or conflicts) go to the pane's agent before the watch stops; 0: never.</summary>
    public int PrWatchFixRounds { get; init; } = 3;
    /// <summary>Watch PR Until Merged: how the pull request is merged.</summary>
    public PrMergeMethod PrMergeMethod { get; init; } = PrMergeMethod.Auto;

    /// <summary>Whether Issues &amp; PRs lists GitHub's pull requests and issues (through gh).</summary>
    public bool InboxShowGithub { get; init; } = true;
    /// <summary>Whether Issues &amp; PRs lists Azure DevOps' pull requests and work items (through az).</summary>
    public bool InboxShowAzureDevops { get; init; } = true;
    /// <summary>Issues &amp; PRs looks in these GitHub repositories ("owner/name") as well as those of the open panes.</summary>
    public IReadOnlyList<string> InboxRepos { get; init; } = [];
    /// <summary>
    /// Issues &amp; PRs puts pull requests whose source branch matches one of these (<see cref="BranchGlob"/>) under "Bot
    /// updates": dependency updates and other branches a tool opens. Empty: no bot group.
    /// </summary>
    public IReadOnlyList<string> InboxBotBranches { get; init; } = ["renovate/**", "dependabot/**"];
    /// <summary>[[inbox_azure_devops]]: Azure DevOps projects (and teams) Issues &amp; PRs looks in, as well as those of the open panes.</summary>
    public IReadOnlyList<InboxAzureDevOpsSettings> InboxAzureDevOps { get; init; } = [];
    /// <summary>
    /// Where your repositories are (one level deep, ~ expanded): Enter on a pull request in Issues &amp; PRs also looks
    /// there for a checkout, and offers to clone into it when there is none. Null: neither.
    /// </summary>
    public string? ReposRoot { get; init; }

    /// <summary>[prompt]: the shell prompt <c>erikterm prompt</c> draws (PromptConfig.cs).</summary>
    public PromptSettings Prompt { get; init; } = new();
    /// <summary>[statusline]: the preset <c>erikterm cli statusline</c> draws for coding agents; the plain line without the table.</summary>
    public StatuslineSettings Statusline { get; init; } = new();

    /// <summary>New Agent Worktree: where worktrees go ({repo}, {name}; relative to the main worktree's root).</summary>
    public string GitWorktreeDir { get; init; } = "../{repo}.worktrees/{name}";
    /// <summary>automation_max_running: at most this many automation runs at once (a due one waits for room); 0: no limit.</summary>
    public int AutomationMaxRunning { get; init; }
    /// <summary>automation_quiet_hours: "22:00-07:00", when scheduled runs are skipped; null: none.</summary>
    public string? AutomationQuietHours { get; init; }
    /// <summary>stay_awake: the computer doesn't sleep by itself while an agent works, unless it runs on battery (or always, or never).</summary>
    public StayAwakeMode StayAwake { get; init; } = StayAwakeMode.PluggedIn;
    /// <summary>automation_on_battery: false skips scheduled runs while the computer runs on battery.</summary>
    public bool AutomationOnBattery { get; init; } = true;
    /// <summary>automation_digest: "08:00", when one notification sums up the runs since the last one; null: none.</summary>
    public string? AutomationDigest { get; init; }
    /// <summary>New Agent Worktree: the command run in a new worktree before the agent, per repository name ("*": any other).</summary>
    public IReadOnlyDictionary<string, string> GitWorktreeSetup { get; init; } = new Dictionary<string, string>();
    /// <summary>"tab" or "split": where New Agent Worktree opens the agent (Alt+Enter the other one).</summary>
    public string WorktreeOpenIn { get; init; } = "tab";
    /// <summary>Warn on a tab when merge-tree predicts a conflict with the default branch.</summary>
    public bool GitConflictCheck { get; init; } = true;
    /// <summary>New Agent Worktree: [worktree_agents.NAME] tables, on top of the built-in agents.</summary>
    public IReadOnlyList<WorktreeAgentSettings> WorktreeAgents { get; init; } = [];
    /// <summary>[[automation]]: agents started on a schedule while erikterm runs (only from the config file, never --set).</summary>
    public IReadOnlyList<AutomationSettings> Automations { get; init; } = [];
    /// <summary>How Ctrl+click opens file links: "nvim" (a running Neovim in the tab, else a new split), "split", "system" (xdg-open) or "none".</summary>
    public string EditorOpen { get; init; } = "nvim";
    /// <summary>Where Start Recording Pane saves its .cast files; null: ~/Videos/erikterm (the platform's videos folder), else ~/erikterm-recordings.</summary>
    public string? RecordingFolder { get; init; }
    /// <summary>A recording's pauses longer than this many seconds are cut to it (idle_time_limit); 0 keeps every pause.</summary>
    public double RecordingIdleLimit { get; init; } = 2.0;
    /// <summary>Recordings also keep what is typed ("i" events). Off: input holds passwords.</summary>
    public bool RecordingInput { get; init; }
    /// <summary>
    /// selection_word_characters: the punctuation a double-click takes as part of a word, next to letters, digits and
    /// every character outside ASCII (<see cref="WordCharacters.Default"/>: what paths, URLs and options are made of).
    /// </summary>
    public string SelectionWordCharacters { get; init; } = WordCharacters.Default;
    /// <summary>mouse_hide_while_typing: typing hides the mouse pointer over erikterm's windows until the mouse is used again.</summary>
    public bool MouseHideWhileTyping { get; init; }
    /// <summary>Dropping files on a pane pastes their shell-quoted paths.</summary>
    public bool DropFiles { get; init; } = true;

    /// <summary>
    /// Keep the commands (OSC 133) and directories (OSC 7) of every pane for the palette's "Run again" / "Go to" entries,
    /// across restarts (history.json in the state directory). Commands the shell keeps out of its history (a leading
    /// space) are never kept. False: nothing is recorded or shown, and nothing is written.
    /// </summary>
    public bool RememberCommands { get; init; } = true;

    /// <summary>
    /// While a pane is scrolled back through a command's output and its prompt is above the view, a slim bar at the
    /// pane's top shows that command, its exit status and how long it ran; clicking it scrolls to the prompt.
    /// </summary>
    public bool StickyCommandHeader { get; init; } = true;

    /// <summary>
    /// A click in the command being typed at a prompt puts the shell's cursor there (the terminal sends the arrow keys
    /// the distance takes). Needs shell integration.
    /// </summary>
    public bool ClickMovesCursor { get; init; } = true;

    /// <summary>
    /// A command that has run for two seconds shows how long it has been running, at the end of the row it was entered
    /// on. Needs shell integration.
    /// </summary>
    public bool CommandTimer { get; init; } = true;

    /// <summary>Named pieces of text for the palette ("Snippet: name") and SendSnippet(name).</summary>
    public IReadOnlyList<Snippet> Snippets { get; init; } = [];

    /// <summary>A second `erikterm` opens a window in the running instance (same config, --set and --class) instead of a process of its own.</summary>
    public bool SingleInstance { get; init; } = true;

    /// <summary>Rebuild the saved windows' tabs and splits on start (unless -e or --no-restore).</summary>
    public bool RestoreSession { get; init; } = true;
    /// <summary>Foreground programs re-run on restore, matched on the program name.</summary>
    public IReadOnlyList<string> RestorePrograms { get; init; } = ["nvim", "btop", "htop", "less", "man"];
    /// <summary>Lines of each pane's history saved with the session and replayed on restore (0 = none).</summary>
    public int RestoreScrollbackLines { get; init; }
    /// <summary>Offer to restart into a newly installed version, keeping the shells (Linux, macOS).</summary>
    public UpdateRestartMode UpdateRestart { get; init; } = UpdateRestartMode.Ask;

    /// <summary>Ask before closing a pane, tab or window that runs something (wezterm's setting and names).</summary>
    public WindowCloseConfirmation WindowCloseConfirmation { get; init; } = WindowCloseConfirmation.AlwaysPrompt;
    /// <summary>Foreground programs that never make a close ask (shells and multiplexers; wezterm's list).</summary>
    public IReadOnlyList<string> SkipCloseConfirmationForProcessesNamed { get; init; } = DefaultSkipCloseConfirmation;
    public static readonly IReadOnlyList<string> DefaultSkipCloseConfirmation =
        ["bash", "sh", "zsh", "fish", "tmux", "nu", "cmd.exe", "pwsh.exe", "powershell.exe"];

    public bool DisableDefaultKeyBindings { get; init; }
    /// <summary>
    /// macOS: which Option key acts as Alt/Meta (Alt+key bindings, ESC-prefixed keys for the program) — "left" (the
    /// default), "right", "both" or "none"; the other one types the characters the layout puts on it (Option+e → é).
    /// </summary>
    public string MacosOptionAsAlt { get; init; } = "left";
    /// <summary>User [keys] bindings, applied over the defaults.</summary>
    public IReadOnlyList<KeyBinding> Keys { get; init; } = [];

    /// <summary>The effective key map: defaults (unless disabled) overridden by [keys].</summary>
    public List<KeyBinding> EffectiveKeys()
    {
        var map = new Dictionary<KeyChord, KeyBinding>();
        if (!DisableDefaultKeyBindings)
            foreach (var b in DefaultKeys.Build()) map[b.Chord] = b;
        foreach (var b in Keys) map[b.Chord] = b;
        return map.Values.Where(b => b.Action.Name != "None").ToList();
    }

    public CursorShape CursorShape => DefaultCursorStyle switch
    {
        CursorStyle.SteadyBar or CursorStyle.BlinkingBar => CursorShape.Bar,
        CursorStyle.SteadyUnderline or CursorStyle.BlinkingUnderline => CursorShape.Underline,
        _ => CursorShape.Block,
    };

    public bool CursorBlinks => DefaultCursorStyle is CursorStyle.BlinkingBlock or CursorStyle.BlinkingUnderline or CursorStyle.BlinkingBar;

    public void ApplyTo(Palette palette)
    {
        palette.Foreground = Colors.Foreground;
        palette.Background = Colors.Background;
        palette.Cursor = Colors.CursorBg;
        palette.CursorText = Colors.CursorFg;
        palette.Selection = Colors.SelectionBg;
        palette.BoldIsBright = BoldBrightensAnsiColors;
        for (int i = 0; i < 8; i++)
        {
            palette[i] = Colors.Ansi[i];
            palette[i + 8] = Colors.Brights[i];
        }
    }
}

/// <summary>Result of loading a config file: the settings plus anything worth telling the user.</summary>
public sealed record LoadResult(Settings Settings, string? Path, IReadOnlyList<string> Diagnostics)
{
    /// <summary>
    /// The file isn't valid TOML, so <see cref="Settings"/> is only the defaults (plus overrides). A live reload keeps the
    /// settings it already has instead: a half-saved file mustn't reset every window.
    /// </summary>
    public bool SyntaxError { get; init; }

    /// <summary>Schemes loaded from color scheme files (selectable by name, listed in the palette).</summary>
    public IReadOnlyList<ColorScheme> CustomSchemes { get; init; } = [];
}

/// <summary>Extras applied on top of the config file: command-line overrides and color scheme files.</summary>
public sealed record LoadOptions
{
    /// <summary><c>--set key=value</c> overrides, merged over the file on every load.</summary>
    public IReadOnlyList<ConfigOverride> Overrides { get; init; } = [];
    /// <summary>Directories with wezterm-format scheme files (see <see cref="ColorSchemeFiles"/>); read by <see cref="SettingsLoader.Load"/>.</summary>
    public IReadOnlyList<string> SchemeDirectories { get; init; } = [];
    /// <summary>Already-loaded custom schemes, for <see cref="SettingsLoader.Parse"/>.</summary>
    public IReadOnlyList<ColorScheme> Schemes { get; init; } = [];
    /// <summary>A file that does not exist is a problem to report: its path was given (<see cref="SettingsLoader.IsChosenPath"/>).</summary>
    public bool ReportMissingFile { get; init; }
}
