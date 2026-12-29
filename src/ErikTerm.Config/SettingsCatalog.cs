namespace ErikTerm.Config;

/// <summary>How the settings page edits a setting.</summary>
public enum SettingKind
{
    /// <summary>true or false.</summary>
    Toggle,
    /// <summary>One of <see cref="SettingInfo.Choices"/> (for color_scheme: the schemes there are).</summary>
    Choice,
    /// <summary>A number from <see cref="SettingInfo.Min"/> to <see cref="SettingInfo.Max"/>.</summary>
    Number,
    /// <summary>A string.</summary>
    Text,
    /// <summary>A list of strings, typed separated by commas.</summary>
    List,
    /// <summary>A table or another shape the page doesn't edit: it opens the file.</summary>
    File,
}

/// <summary>
/// One setting as the settings page shows it. <see cref="Default"/> is the value when the file doesn't set it, as
/// shown (null when there's no single value: <see cref="DefaultLabel"/> says what happens instead).
/// <see cref="Platforms"/> lists where it has an effect (null: everywhere).
/// </summary>
public sealed record SettingInfo(string Key, string Group, string Label, string Help, SettingKind Kind, string? Default)
{
    public IReadOnlyList<string> Choices { get; init; } = [];
    public double Min { get; init; }
    public double Max { get; init; }
    public double Step { get; init; } = 1;
    public string Unit { get; init; } = "";
    public string? DefaultLabel { get; init; }
    /// <summary>A number setting that also takes <see cref="Never"/>.</summary>
    public bool OrNever { get; init; }
    public const string Never = "never";
    public IReadOnlyList<string>? Platforms { get; init; }

    /// <summary>Whether the setting does something on this machine.</summary>
    public bool AppliesHere => Platforms is null || Platforms.Any(OnPlatform);

    /// <summary>"Windows only", "Windows and macOS only", or "" when it applies everywhere.</summary>
    public string PlatformNote => Platforms is null ? "" : string.Join(" and ", Platforms.Select(PlatformName)) + " only";

    private static bool OnPlatform(string platform) => platform switch
    {
        "windows" => OperatingSystem.IsWindows(),
        "macos" => OperatingSystem.IsMacOS(),
        "linux" => OperatingSystem.IsLinux(),
        _ => false,
    };

    private static string PlatformName(string platform) => platform switch
    {
        "windows" => "Windows",
        "macos" => "macOS",
        "linux" => "Linux",
        _ => platform,
    };
}

/// <summary>
/// Every top-level setting with a label and a plain explanation, in the order the settings page shows them. The keys
/// are the ones <see cref="SettingsLoader"/> reads (a test keeps the two lists the same).
/// </summary>
public static class SettingsCatalog
{
    private static readonly string[] WindowsOnly = ["windows"];
    private static readonly string[] Borderless = ["windows", "macos"];
    private static readonly string[] MacOnly = ["macos"];
    private static readonly string[] LinuxOnly = ["linux"];
    private static readonly string[] Unix = ["linux", "macos"];

    private static SettingInfo Toggle(string group, string key, string label, bool value, string help) =>
        new(key, group, label, help, SettingKind.Toggle, value ? "true" : "false");

    private static SettingInfo Choice(string group, string key, string label, string? value, string[] choices, string help) =>
        new(key, group, label, help, SettingKind.Choice, value) { Choices = choices };

    /// <summary>The range a number setting's stepper moves through, and the unit shown after it.</summary>
    private readonly record struct NumberRange(double Min, double Max, double Step, string Unit);

    private static SettingInfo Number(string group, string key, string label, double value, NumberRange range, string help) =>
        new(key, group, label, help, SettingKind.Number, TomlEditor.Literal(value)) { Min = range.Min, Max = range.Max, Step = range.Step, Unit = range.Unit };

    private static SettingInfo Text(string group, string key, string label, string? value, string help) =>
        new(key, group, label, help, SettingKind.Text, value);

    private static SettingInfo List(string group, string key, string label, string? value, string help) =>
        new(key, group, label, help, SettingKind.List, value);

    private static SettingInfo InFile(string group, string key, string label, string help) =>
        new(key, group, label, help, SettingKind.File, null) { DefaultLabel = "edit in the file" };

    public const string Font = "Font", Colors = "Colours", Window = "Window", Cursor = "Cursor", Tabs = "Tabs & panes",
        Palette = "Command palette", Shell = "Shell & programs", Safety = "Clipboard & safety", Agents = "Coding agents",
        Notifications = "Notifications", Git = "Git & worktrees", Files = "Editor & files", Session = "Windows & session",
        Closing = "Closing", Keys = "Keys & snippets", Accessibility = "Accessibility";

    public static readonly IReadOnlyList<string> Groups =
        [Font, Colors, Window, Cursor, Accessibility, Tabs, Palette, Shell, Safety, Agents, Notifications, Git, Files, Session, Closing, Keys];

    public static readonly IReadOnlyList<SettingInfo> All =
    [
        Text(Font, "font", "Font family", "JetBrains Mono",
            "The font, by the name your system lists it under (fc-list on Linux). Characters it lacks come from the fallback fonts, then from the system."),
        List(Font, "font_fallback", "Fallback fonts", "",
            "Fonts tried in this order for characters the main font lacks, before the automatic fallbacks. Separate the names with commas.")
            with { DefaultLabel = "none" },
        Number(Font, "font_size", "Font size", 12, new(4, 200, 0.5, "pt"),
            "Text size in points. Ctrl+= and Ctrl+- zoom a single window without changing this."),
        Number(Font, "line_height", "Line height", 1.0, new(0.5, 4, 0.05, "×"),
            "A multiple of the font's own line height. Above 1 adds room between lines; box drawing still joins up."),
        List(Font, "harfbuzz_features", "Font features", "calt=1, liga=1, clig=1",
            "OpenType features. The defaults turn on ligatures, which join -> != === into single glyphs; calt=0, liga=0 turns them off. ss01, zero and the like switch on the font's stylistic sets."),

        Choice(Colors, "color_scheme", "Colour scheme", "erik", [],
            "The 16 terminal colours plus background, text, cursor and selection. Schemes from your colors folder are listed too, and ←/→ shows each one in your panes as you go. The palette's Browse Themes… has the whole catalogue. In the file, { dark = \"…\", light = \"…\" } follows the system's dark and light mode; this page then changes the one in use."),
        InFile(Colors, "colors", "Colour overrides",
            "Single colours on top of the scheme: foreground, background, cursor, selection, the 16 ANSI colours. They go in the file under [colors]."),
        Toggle(Colors, "bold_brightens_ansi_colors", "Bold uses bright colours", true,
            "Bold text in one of the 8 basic colours is drawn in its bright variant, as most terminals do."),
        Number(Colors, "minimum_contrast", "Minimum contrast", ColorSchemes.BuiltInMinimumContrast, new(1, 21, 0.5, ""),
            "Moves text colours just far enough from their background to stay readable: 1 is off, 4.5 is WCAG AA, 7 is AAA. Box drawing and powerline glyphs are left alone. Not set, the colour scheme decides: 4.5 for the built-in schemes, off for scheme files."),

        Number(Window, "window_background_opacity", "Background opacity", 1, new(0, 1, 0.05, ""),
            "0 is fully clear, 1 is solid. The blur behind it comes from your compositor; on Windows, Backdrop asks for it."),
        Number(Window, "window_unfocused_opacity", "Background opacity, unfocused", 1, new(0, 1, 0.05, ""),
            "The same while another window has the keyboard. Not set: solid on Windows with acrylic, which blurs only behind the active window; elsewhere as Background opacity."),
        Number(Window, "text_background_opacity", "Text background opacity", 1, new(0, 1, 0.05, ""),
            "For cells a program paints with its own background, such as a CLI's input box. At 1 they stay solid on a see-through window; lower it to let the transparency through."),
        Choice(Window, "window_blur", "Backdrop", "auto", ["auto", "none", "acrylic", "mica"],
            "What Windows paints behind see-through pixels. auto: acrylic while the window is see-through, nothing when it's opaque.")
            with { Platforms = WindowsOnly },
        Choice(Window, "window_decorations", "Window frame", "RESIZE", ["RESIZE", "NONE"],
            "NONE for a borderless window. On Windows and macOS erikterm then draws its own: the tab bar slides in at the top edge. On Linux NONE only drops the compositor's frame."),
        Choice(Window, "renderer", "Graphics", "auto", ["auto", "vulkan", "opengl"],
            "What draws the window. vulkan uses less memory than opengl; without a working Vulkan driver erikterm uses opengl. auto: vulkan when all graphics cards are AMD's, else opengl. For windows opened from now on.")
            with { Platforms = LinuxOnly },
        Choice(Window, "window_controls", "Window buttons", "auto", ["auto", "on", "off"],
            "Minimize, maximize and close in a borderless window, shown with the bar at the top edge. auto: on, except on macOS.")
            with { Platforms = Borderless },
        Choice(Window, "chrome_reveal", "Making room for the bar", "grow", ["grow", "push"],
            "How a borderless window shows its bar. grow moves the window up and makes it taller, so the text stays put; push keeps the window still and slides the text down.")
            with { Platforms = Borderless },
        InFile(Window, "window_padding", "Padding",
            "Space between the window's edge and the text, in pixels: one number, or { left, right, top, bottom }."),
        Choice(Window, "window_padding_color", "Padding colour", "background", ["background", "extend"],
            "background: the padding is the terminal's background. extend: next to a program that paints its own background (Neovim, btop, lazygit) the padding takes the colour of the cells beside it, so a status line reaches the window's edge too. Shell output leaves it alone."),
        Number(Window, "screensaver_after", "Screensaver", 0, new(0, 1440, 1, "min"),
            "Minutes without a key, click or mouse move before digital rain covers the window. Any key or mouse move ends it, and that input isn't passed on. It doesn't start while an agent waits for you or a notification is showing, nor with reduce motion on. 0 turns it off.")
            with { DefaultLabel = "off" },
        Text(Window, "screensaver_color", "Screensaver colour", null, "The rain's colour, such as \"#a6e3a1\". It falls over the colour scheme's own background.")
            with { DefaultLabel = "the colour scheme's green" },
        Toggle(Window, "screensaver_unfocused_only", "Screensaver only when unfocused", false,
            "Only windows without the keyboard focus start the screensaver; the one you were typing in stays as it is."),
        Choice(Window, "screensaver_style", "Screensaver style", "rain", ["rain", "dim", "starfield", "aquarium"],
            "rain: digital rain. dim: no motion, a black window with only the clock and the agents' line, moving a little every minute; easy on OLED screens and the battery. starfield: stars flying toward you, some in the agents' colors. aquarium: a fish for each agent (working ones swim fast, finished ones float at the top)."),
        Choice(Window, "screensaver_glyphs", "Screensaver characters", "katakana", ["katakana", "binary", "screen"],
            "What the rain is made of. screen: the text in the window, revealed where the drops fall."),
        Toggle(Window, "screensaver_clock", "Clock on the screensaver", false,
            "Shows the time in the middle of the rain. A line at the bottom always shows what the window's agents are doing."),
        Number(Window, "initial_cols", "Width of a new window", 120, new(10, 1000, 1, "columns"),
            "Used when there's no saved session to bring back."),
        Number(Window, "initial_rows", "Height of a new window", 32, new(3, 500, 1, "rows"),
            "Used when there's no saved session to bring back."),

        Choice(Cursor, "default_cursor_style", "Cursor shape", "SteadyBlock",
            ["SteadyBlock", "BlinkingBlock", "SteadyUnderline", "BlinkingUnderline", "SteadyBar", "BlinkingBar"],
            "Programs can still change it, as vim does with guicursor."),
        Number(Cursor, "cursor_blink_rate", "Blink speed", 800, new(0, 10_000, 50, "ms"),
            "Time between visible and invisible, for the blinking shapes. 0 never blinks."),
        Choice(Cursor, "cursor_blink_style", "Blink style", "fade", ["fade", "phase"],
            "fade: on and off with eased edges. phase: a continuous, breathing pulse."),
        Text(Cursor, "cursor_thickness", "Bar and underline thickness", null,
            "Points (1.5 or \"1.5px\", scaled with the display) or a part of the cell (\"0.1cell\", \"10%\").")
            with { DefaultLabel = "follows the font" },
        Number(Cursor, "cursor_height", "Bar height", 1.19, new(0.3, 2, 0.05, "× font size"),
            "The bar's height as a multiple of the font size, whatever the line height. \"cell\" in the file fills the whole line."),
        Toggle(Cursor, "cursor_animation", "Gliding cursor", true,
            "The cursor glides on short moves. Typing still moves it at once."),
        Toggle(Cursor, "smooth_scrolling", "Smooth scrolling", true,
            "Scrolling eases between lines, and trackpads scroll by pixels."),

        Choice(Accessibility, "reduce_motion", "Reduce motion", "auto", ["auto", "on", "off"],
            "on: no animations, no gliding cursor, no smooth scrolling, and the cursor doesn't blink. Your other settings stay as they are in the file. auto: on when your system is set to reduce motion or show no animations."),
        Choice(Accessibility, "high_contrast", "High contrast", "auto", ["auto", "on", "off"],
            "on: text gets a contrast of at least 7 (WCAG AAA) and the tab bar, palette and dividers get stronger outlines and text. With a contrast theme on Windows the panes take its colours. auto: on when your system is set to high or increased contrast."),
        Choice(Accessibility, "text_scale", "Follow the system text size", "auto", ["auto", "off"],
            "auto: the font sizes grow with the text size in your system settings (Windows: Make text bigger; GNOME: Large Text or text scaling). off: they stay as set here. Display scaling is applied either way."),

        Toggle(Tabs, "enable_tab_bar", "Tab bar", true, "Shows the tab bar."),
        Toggle(Tabs, "hide_tab_bar_if_only_one_tab", "Hide the tab bar with one tab", true,
            "While a window has a single tab, the tab bar stays out of the way."),
        Choice(Tabs, "tab_title", "Tab titles", "program", ["program", "title"],
            "program: a tab is named after the program in front, and a shell after its folder. title: after the title that program set itself, when it set one, such as the host of an ssh session or the file open in Neovim (:set title). A name you gave a tab and an agent's name always win."),
        Choice(Tabs, "ctrl_tab_order", "Ctrl+Tab order", "recent", ["recent", "position"],
            "recent: a list of the tabs, most recently used first; hold Ctrl and let go to switch. position: the next tab in the bar."),
        Toggle(Tabs, "tab_switcher_double_ctrl", "Double-tap Ctrl for the tab list", true,
            "Tap Ctrl twice on its own to open the tab list, which stays up until you pick a tab."),
        InFile(Tabs, "inactive_pane_hsb", "Dimming of unfocused panes",
            "Saturation and brightness of the panes you're not typing in, as { saturation = 0.9, brightness = 0.8 }."),
        Toggle(Tabs, "visual_bell", "Visual bell", true, "A bell flashes the pane."),
        Toggle(Tabs, "bell_attention", "A bell asks for attention", true,
            "A bell in a tab that isn't showing puts a bell on that tab until you open it, and a bell in a window without focus makes the window ask for attention in the taskbar or dock. Coding agents have their own settings."),
        Number(Tabs, "animation_duration_ms", "Animation length", 160, new(0, 2000, 20, "ms"),
            "Length of splits, tab and menu animations. 0 turns them off."),
        Number(Tabs, "pane_select_font_size", "Pane select letters", 36, new(8, 200, 2, "pt"),
            "Size of the letters Pane Select (Ctrl+Shift+O) puts on each pane."),
        Text(Tabs, "pane_select_bg_color", "Pane select background", null, "A colour such as \"#b7bdf8\".")
            with { DefaultLabel = "the scheme's accent" },
        Text(Tabs, "pane_select_fg_color", "Pane select text", null, "A colour such as \"#1e2030\".")
            with { DefaultLabel = "from the scheme" },

        Number(Palette, "command_palette_font_size", "Text size", 12, new(6, 72, 1, "pt"), "Text size in the command palette."),
        Number(Palette, "command_palette_rows", "Rows", 12, new(3, 50, 1, "rows"), "How many results the palette shows at once."),
        Text(Palette, "command_palette_bg_color", "Background", null, "A colour such as \"#1e2030\".")
            with { DefaultLabel = "a shade darker than the background" },
        Text(Palette, "command_palette_fg_color", "Text colour", null, "A colour such as \"#cad3f5\".")
            with { DefaultLabel = "the scheme's text" },

        Text(Shell, "default_profile", "Default profile", null,
            "The profile new tabs and panes start, by name: a shell erikterm found (zsh, PowerShell, WSL: Ubuntu) or a [[profile]]. Right-click the tab bar's + for the list; Switch Pane To in the palette changes a pane's.")
            with { DefaultLabel = "default_prog, else your login shell" },
        InFile(Shell, "profile", "Profiles",
            "Named ways to start a pane, as [[profile]] tables: name, command, cwd, env, color_scheme, icon, color; hidden = true hides a found shell of that name."),
        List(Shell, "default_prog", "Program", null,
            "What a new pane runs, with its arguments, separated by commas: zsh, -l.")
            with { DefaultLabel = "your login shell" },
        Text(Shell, "default_cwd", "Start folder", null,
            "The folder new panes start in; ~ is your home folder.")
            with { DefaultLabel = "where erikterm was started" },
        InFile(Shell, "set_environment_variables", "Environment variables",
            "Extra variables for every pane, as a table: { EDITOR = \"nvim\" }."),
        Text(Shell, "term", "TERM", "auto",
            "What programs are told this terminal is. auto: xterm-erikterm when its terminfo is installed (undercurl, coloured underlines, true colour in Neovim and tmux), else xterm-256color."),
        Choice(Shell, "shell_integration", "Shell integration", "auto", ["auto", "off"],
            "auto: the zsh, bash, fish or PowerShell erikterm starts reports its prompts, commands and folder (OSC 133 and OSC 7), with no dotfile edits. Jumping between prompts and copying a command's output need it."),
        InFile(Shell, "prompt", "Shell prompt",
            "[prompt]: the prompt erikterm prompt draws for zsh, bash, fish and PowerShell (eval \"$(erikterm prompt init zsh)\"): preset powerline, chevrons, pills, plain or compact, the segments in order, caps, glyphs, the transient prompt and [prompt.segment.NAME] options."),
        Toggle(Shell, "sticky_command_header", "Sticky command header", true,
            "Scrolled back through a command's output, the command, how it ended and how long it ran stay at the top of the pane. Click it to go to the prompt. Needs shell integration."),
        Toggle(Shell, "command_timer", "Running command's time", true,
            "A command that has run for two seconds shows how long it has been running, at the end of its row. Needs shell integration."),
        Toggle(Shell, "click_moves_cursor", "Click moves the cursor", true,
            "A click in the command you are typing at a prompt puts the cursor there. Needs shell integration."),
        Choice(Shell, "exit_behavior", "When a program exits", "Close", ["Close", "Hold", "CloseOnCleanExit"],
            "Close: the pane closes. Hold: it stays, with Restart and Close. CloseOnCleanExit: it closes only when the program succeeded."),
        Number(Shell, "run_close_after", "Command pane closes after success", 5, new(0, 86_400, 1, "s"),
            "Seconds until a pane from erikterm cli run closes once its program succeeded. It waits while you are in the pane, point at it, select its text or scroll back. never: it stays open.")
            with { OrNever = true },
        Number(Shell, "run_close_failed_after", "Command pane closes after a failure", 0, new(0, 86_400, 5, "s"),
            "The same for a program that failed. never: the pane stays until you close it or the next run uses it.")
            with { OrNever = true, Default = null, DefaultLabel = SettingInfo.Never },
        Number(Shell, "scrollback_lines", "Scrollback", 10_000, new(0, 1_000_000, 1000, "lines"),
            "Lines kept above the screen in each pane. Applies at once; making it smaller keeps the newest lines."),

        Choice(Safety, "remote_control", "Remote control", "ask", ["ask", "full", "off"],
            "What erikterm cli may do. ask: a program reading or typing into another pane than its own (or one it opened) asks you first. full: no questions. off: no control socket at all, which also turns off agent teams, agent status reports and opening windows in the running erikterm; takes a restart."),
        Toggle(Safety, "remote_control_agents", "Agents may use other panes", false,
            "With remote_control = ask, a pane running a coding agent may read and type into other panes without asking. The palette's Allow Agents to Use Other Panes turns it on and off for the running erikterm."),
        Choice(Safety, "osc52", "Programs setting the clipboard", "ask", ["ask", "allow", "deny"],
            "For programs such as tmux, or Neovim over ssh. ask: a bar in the pane asks you first."),
        Toggle(Safety, "paste_sanitize", "Clean up pastes", true,
            "Strips escape sequences and control characters from pastes into programs that don't use bracketed paste. Inside bracketed paste they're always stripped."),
        Toggle(Safety, "paste_confirm_multiline", "Ask before pasting several lines", true,
            "Asks before a paste of more than one line goes to a program that doesn't use bracketed paste: there every line break is Enter, so each line runs as it arrives."),
        Toggle(Safety, "allow_kitty_file_transmission", "Images from files", false,
            "Lets programs send kitty images as a file path, temp file or shared memory, which makes erikterm read a local file. Images sent inline always work."),

        Toggle(Agents, "agent_status", "Agent status", true,
            "Notices Claude Code, Codex and other coding agents in a pane, and marks its tab and pane as waiting, working or done."),
        Choice(Agents, "agent_status_box", "Status box in the pane", "collapsed", ["collapsed", "expanded", "hidden"],
            "The box in an agent pane's top-right corner. collapsed: the status dot and the cost. expanded: also the state, what the agent is doing and its context use. hidden: no box. Click the box to fold or unfold it."),
        Toggle(Agents, "agent_statusline_offer", "Offer to set up status lines", true,
            "When Claude Code or GitHub Copilot CLI runs without erikterm's status line, a bar offers to add it to the agent's settings (your own status line keeps working inside it). Don't Ask Again there stops it for that agent."),
        Toggle(Agents, "agent_skill_offer", "Offer to teach agents erikterm's panes", true,
            "When Claude Code, Codex, Copilot CLI, Gemini CLI or Droid runs without erikterm's skill, a bar offers to add it to the agent's personal skills folder. The skill explains erikterm cli: opening a split, reading it, closing it. Don't Ask Again there stops it for that agent."),
        Choice(Agents, "agent_waiting_glow", "Glow of a waiting pane", "corner", ["corner", "edge"],
            "While an agent waits for you its status box turns red and the pane glows. corner: a soft glow behind the box. edge: a soft glow all round the pane's edges."),
        Toggle(Agents, "agent_notifications", "Desktop notifications from agents", true,
            "Off: agents never notify the desktop. They still show up in the notification bar."),
        Toggle(Agents, "agent_urgency", "Flash the taskbar", true,
            "When an agent waits for you and the window isn't focused."),
        Toggle(Agents, "tmux_emulation", "tmux emulation", true,
            "Every pane gets $TMUX and a small tmux of erikterm's own: a program that asks tmux for a split or a window gets a real erikterm pane. Claude Code's agent teams use it. Applies to new panes."),
        Choice(Agents, "tmux_agent_panes", "Teammate panes", "pills", ["pills", "split"],
            "pills: Claude Code teammates keep running out of sight, as pills under the lead pane; click one to open it. split: each gets its own pane."),
        Choice(Agents, "stay_awake", "Stay awake while agents work", "plugged-in", ["plugged-in", "always", "off"],
            "The computer doesn't go to sleep by itself during an agent's turn; the screen still turns off and locks. plugged-in: not while it runs on battery."),
        InFile(Agents, "statusline", "Status line preset",
            "[statusline]: how erikterm cli statusline draws the agent's status line: preset powerline, chevrons, pills, plain, compact (Opus 5.5 · $0.42 · 38% ctx) or full, the segments in order, caps and [statusline.segment.NAME] options. By default the agent's folder and the weekly limit."),
        InFile(Agents, "worktree_agents", "Agents in New Agent Worktree",
            "Claude Code, Copilot and Codex are built in. Add others or change their arguments under [worktree_agents.NAME]."),
        InFile(Agents, "automation", "Scheduled agent runs",
            "[[automation]] tables: an agent started on a schedule in a new worktree, in a background tab. Runs happen only while erikterm is running."),
        Number(Agents, "automation_max_running", "Automation runs at once", 0, new NumberRange(0, 50, 1, ""),
            "At most this many scheduled runs at once; one that is due waits until another ends. 0: no limit."),
        Text(Agents, "automation_quiet_hours", "Automation quiet hours", "",
            "A time range such as 22:00-07:00 in which scheduled runs are skipped. Runs from a trigger or Run Now still happen."),
        Toggle(Agents, "automation_on_battery", "Automations on battery", true,
            "Off: scheduled runs are skipped while the computer runs on battery."),
        Text(Agents, "automation_digest", "Automation digest", "",
            "A time of day such as 08:00: one notification then sums up the automation runs since the last one (how many had nothing to do, opened a pull request, were skipped, and the cost)."),

        Choice(Notifications, "os_notifications", "Desktop notifications", null, ["ask", "on", "off"],
            "Unset, erikterm uses the answer you gave its warning bar. on or off here wins over that answer.")
            with { DefaultLabel = "your earlier answer" },
        Toggle(Notifications, "notification_bar", "Notification bar", true,
            "A bar in the window with the latest unread notification, how many are unread, and Jump. Off: short pop-ups instead."),
        Choice(Notifications, "notification_bar_position", "Bar position", "top", ["top", "bottom"],
            "top: under the tab bar."),
        Choice(Notifications, "notification_bar_scope", "Bar shows", "tab", ["tab", "all"],
            "tab: the open tab's notifications, with a count for the other tabs. all: every window's."),
        Number(Notifications, "notification_bar_timeout_ms", "Hide from the bar after", 10_000, new(0, 3_600_000, 1000, "ms"),
            "Only items that don't need you: an agent that waits stays. 0 keeps everything."),
        Choice(Notifications, "notifications_view", "Notifications panel", "grouped", ["grouped", "detail"],
            "grouped: rows by window, tab and pane. detail: a short list, and the selected one with its window drawn small, its panes as they look now. V switches in the panel."),
        Number(Notifications, "notify_command_duration", "Announce long commands", 10, new(0, 86_400, 5, "s"),
            "A shell command that ran at least this long and finishes while you look elsewhere is announced: ✓ make finished in 1m 12s. 0 turns it off."),
        InFile(Notifications, "alert", "Alerts on output",
            "Rules under [[alert]]: when a line a pane prints matches, notify you, color its tab or ring its bell. For watch builds and test runners."),

        Toggle(Git, "git_status", "Git status on tabs", true,
            "Branch, commits ahead and behind, and changed files on tabs and panes, from git status in the background."),
        List(Git, "git_trusted_folders", "Trusted folders", "",
            "A repository's configuration can name programs for git to run. Where it holds anything but plain settings (remotes, branches, your name, git-lfs or git-crypt in their standard form), erikterm shows the branch only and asks once whether to trust the repository. Folders listed here, like ~/src/work, are trusted without the question, with everything below them, also for the prompt in another terminal; there erikterm's git looks inside submodules too."),
        Toggle(Git, "git_trust_after_command", "Trust where I ran git", true,
            "A repository where you typed a git command yourself (status, diff, commit, pull and the like) at a pane's own shell counts as trusted from then on, without the question: erikterm running git there adds nothing to what you did. Off: only the trusted folders and your answer to the question count."),
        Toggle(Git, "github_status", "Pull request and checks", true,
            "The branch's pull request and CI checks, through gh when it's installed and logged in; also in the corner box of a pane whose branch has a PR."),
        Toggle(Git, "azure_devops_status", "Azure DevOps pull request and pipelines", true,
            "For an Azure DevOps remote: the branch's pull request, its pipelines and policies in the corner box, through az with the azure-devops extension when it's installed and logged in."),
        Number(Git, "pr_watch_fix_rounds", "Watched PR: fix rounds", 3, new(0, 10, 1, ""),
            "Watch PR Until Merged sends failed checks (or merge conflicts) to the pane's agent up to this many times, then stops and tells you. 0: never, the watch only merges."),
        Choice(Git, "pr_merge_method", "Watched PR: merge method", "auto", ["auto", "squash", "merge", "rebase"],
            "How Watch PR Until Merged merges. auto: on GitHub squash when the repository allows it, else a merge commit, else rebase; on Azure DevOps its default merge. rebase is GitHub only."),
        Toggle(Git, "inbox_show_github", "Issues & PRs: GitHub", true,
            "List GitHub pull requests and issues in Issues & PRs (Ctrl+Shift+I), through gh. Turn off when you only use Azure DevOps."),
        Toggle(Git, "inbox_show_azure_devops", "Issues & PRs: Azure DevOps", true,
            "List Azure DevOps pull requests and work items in Issues & PRs, through az. Turn off when you only use GitHub."),
        List(Git, "inbox_repos", "Issues & PRs: more repositories", "",
            "Issues & PRs (Ctrl+Shift+I) looks in the open panes' GitHub repositories and these, as owner/name."),
        List(Git, "inbox_bot_branches", "Issues & PRs: bot branches", "renovate/**, dependabot/**",
            "Pull requests whose source branch matches one of these go under Bot updates, folded by title. * matches within one part of the branch name, ** any number of parts: dependabot/** matches dependabot/npm_and_yarn/lodash-4.17.21."),
        Text(Git, "repos_root", "Issues & PRs: where your repositories are", null,
            "A folder with your checkouts, one level deep, like ~/Repository. Enter on a pull request looks there for a checkout to review it in, and offers to clone it there when there is none.")
            with { DefaultLabel = "not set" },
        InFile(Git, "inbox_azure_devops", "Issues & PRs: Azure DevOps projects",
            "[[inbox_azure_devops]] tables with organization, project and optionally team: Issues & PRs lists their pull requests and work items for you (and the team), through az. Open panes' Azure DevOps projects count too."),
        Toggle(Git, "git_conflict_check", "Conflict warning", true,
            "A warning on a tab when a merge with the default branch would conflict. Checked only when the branch or its target moved."),
        Text(Git, "git_worktree_dir", "Where worktrees go", "../{repo}.worktrees/{name}",
            "For New Agent Worktree (Ctrl+Shift+G), relative to the repository's root. It must contain {name}."),
        Choice(Git, "worktree_open_in", "Open a new worktree in", "tab", ["tab", "split"],
            "A new tab, or a split next to the focused pane. Alt+Enter in the form picks the other."),
        InFile(Git, "git_worktree_setup", "Worktree setup command",
            "A command run in a new worktree before the agent starts, such as pnpm install. A table sets one per repository."),

        Choice(Files, "editor_open", "Ctrl+click on path:line", "nvim", ["nvim", "split", "system", "none"],
            "nvim: a Neovim already running in the tab, else a split. split: your editor in a split. system: the app your system opens the file with. Images and other files that aren't text always open in that app."),
        Toggle(Files, "drop_files", "Drop files on a pane", true, "Pastes their paths, quoted for the shell."),
        Toggle(Files, "mouse_hide_while_typing", "Hide the pointer while typing", false,
            "Typing hides the mouse pointer, so it doesn't sit on the text you are reading. Moving the mouse brings it back."),
        Text(Files, "selection_word_characters", "Word characters", ErikTerm.Core.WordCharacters.Default,
            "The punctuation a double-click takes as part of a word, next to letters and digits. Leave out : to select error from error: or add , to take a list in one go. Characters outside ASCII always count."),
        Text(Files, "recording_folder", "Recordings folder", null,
            "Where Start Recording Pane saves its .cast files; ~ is your home folder.")
            with { DefaultLabel = "Videos/erikterm, else ~/erikterm-recordings" },
        Number(Files, "recording_idle_limit", "Longest pause in a recording", 2, new(0, 3600, 0.5, "s"),
            "Longer pauses are cut to this, so a recording doesn't sit still while you think. 0 keeps every pause."),
        Toggle(Files, "recording_input", "Record typed keys", false,
            "Recordings also keep what you type. Off by default: what you type includes passwords."),
        Toggle(Files, "remember_commands", "Remember commands and folders", true,
            "Recent commands and folders show up in the palette. A command typed with a leading space never is. Off: nothing is recorded."),

        Toggle(Session, "single_instance", "One erikterm", true,
            "Starting erikterm again opens a window in the one already running, when it uses the same config file. --new-process opts out once."),
        Toggle(Session, "restore_session", "Bring back the last session", true,
            "Tabs, splits, folders, window sizes and zoom come back at the next start."),
        List(Session, "restore_programs", "Programs to start again", "nvim, btop, htop, less, man",
            "When one of these was running in a pane, it's started again on restore."),
        Number(Session, "restore_scrollback_lines", "Scrollback to bring back", 0, new(0, 100_000, 100, "lines"),
            "The last lines of each pane are saved and shown again on restore. 0 saves none."),
        Choice(Session, "update_restart", "When a new version is installed", "ask", ["ask", "never"],
            "ask: the window offers to restart into it; every shell and agent keeps running. never: no offer (the palette's Restart erikterm (Keep Shells) still works).")
            with { Platforms = Unix },

        Choice(Closing, "window_close_confirmation", "Ask before closing", "AlwaysPrompt", ["AlwaysPrompt", "NeverPrompt"],
            "AlwaysPrompt: closing a pane, tab or window that runs a program or a coding agent asks first."),
        List(Closing, "skip_close_confirmation_for_processes_named", "Close without asking for",
            string.Join(", ", Settings.DefaultSkipCloseConfirmation),
            "Programs that never make closing ask, such as your shell."),

        InFile(Keys, "keys", "Key bindings",
            "Your own keys, under [keys]: \"CTRL+h\" = \"ActivatePaneDirection(Left)\". \"None\" turns a default key off."),
        Toggle(Keys, "disable_default_key_bindings", "Start without the default keys", false,
            "Only your own keys stay."),
        Choice(Keys, "macos_option_as_alt", "Option as Alt", "left", ["left", "right", "both", "none"],
            "Which Option key acts as Alt. The other one keeps typing é, ø and friends.")
            with { Platforms = MacOnly },
        InFile(Keys, "snippets", "Snippets",
            "Text you insert from the palette, under [snippets]: gs = \"git status\". {{cwd}} is the pane's folder."),
    ];

    /// <summary>Settings the page leaves out: old names kept working for existing files.</summary>
    public static readonly IReadOnlyList<string> Hidden = ["enable_osc52"];
}
