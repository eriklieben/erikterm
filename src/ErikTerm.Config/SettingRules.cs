namespace ErikTerm.Config;

/// <summary>
/// The top-level settings, one rule each: how to read the value and which property it sets. A bad value is reported
/// through <see cref="ValueReader"/> and leaves the setting as it was.
/// </summary>
internal static class SettingRules
{
    private delegate Settings Rule(ParseContext context, string key, Settings settings);

    private sealed class ParseContext(TomlTable root, ValueReader reader, IReadOnlyList<ColorScheme> customSchemes, string path, List<string> diagnostics)
    {
        public TomlTable Root => root;
        public ValueReader Reader => reader;
        public IReadOnlyList<ColorScheme> CustomSchemes => customSchemes;
        public string Path => path;
        public List<string> Diagnostics => diagnostics;
        public Osc52Policy? Osc52;
        public bool? LegacyOsc52;
    }

    /// <summary>The top-level settings in <paramref name="root"/>, over the defaults; unknown keys are reported.</summary>
    public static Settings Apply(TomlTable root, ValueReader reader, IReadOnlyList<ColorScheme> customSchemes, string path, List<string> diagnostics)
    {
        var context = new ParseContext(root, reader, customSchemes, path, diagnostics);
        var s = new Settings();
        foreach (string key in context.Root.Keys)
        {
            if (Rules.TryGetValue(key, out var rule)) s = rule(context, key, s);
            else context.Reader.Warn(key, "unknown setting (ignored)" + SettingsLoader.DidYouMean(key, KnownKeys));
        }
        return Osc52From(context) is { } policy ? s with { Osc52 = policy } : s;
    }

    /// <summary>osc52, else what the older enable_osc52 amounts to.</summary>
    private static Osc52Policy? Osc52From(ParseContext context)
    {
        if (context.Osc52 is { } policy) return policy;
        if (context.LegacyOsc52 is not { } enabled) return null;
        return enabled ? Osc52Policy.Allow : Osc52Policy.Deny;
    }

    // ---- Rules for the common shapes of value ----------------------------------------------------------------

    private static Rule Flag(Func<Settings, bool, Settings> set) =>
        (c, key, s) => c.Reader.Bool(key) is { } value ? set(s, value) : s;

    private static Rule Text(Func<Settings, string, Settings> set) =>
        (c, key, s) => c.Reader.String(key) is { } value ? set(s, value) : s;

    private static Rule Number(double min, double max, Func<Settings, double, Settings> set) =>
        (c, key, s) => c.Reader.ReadNumber(key, min, max) is { } value ? set(s, value) : s;

    private static Rule Whole(double min, double max, Func<Settings, int, Settings> set) =>
        Number(min, max, (s, value) => set(s, (int)value));

    /// <summary>Whole seconds, or "never" (null).</summary>
    private static Rule SecondsOrNever(Func<Settings, int?, Settings> set) =>
        (c, key, s) =>
        {
            c.Root.TryGet(key, out var raw, out _);
            if (raw is not string word) return Whole(0, 86_400, (settings, value) => set(settings, value))(c, key, s);
            if (Canonical(word) == SettingInfo.Never) return set(s, null);
            c.Reader.Warn(key, "expected a number of seconds or \"never\"");
            return s;
        };

    private static Rule Words(Func<Settings, List<string>, Settings> set) =>
        (c, key, s) => c.Reader.StringList(key) is { } value ? set(s, value) : s;

    private static Rule Color(Func<Settings, uint, Settings> set) =>
        (c, key, s) => c.Reader.ReadColor(key) is { } value ? set(s, value) : s;

    /// <summary>A string that must pass <paramref name="valid"/>; otherwise <paramref name="problem"/> is reported.</summary>
    private static Rule Checked(Func<string, bool> valid, Func<string, string> problem, Func<Settings, string, Settings> set) =>
        (c, key, s) =>
        {
            if (c.Reader.String(key) is not { } value) return s;
            if (valid(value)) return set(s, value);
            c.Reader.Warn(key, problem(value));
            return s;
        };

    /// <summary>One of a few words, in any case, stored trimmed and in lower case.</summary>
    private static Rule Choice(string expected, Func<Settings, string, Settings> set, params string[] allowed) =>
        Checked(value => allowed.Contains(Canonical(value)), _ => expected, (s, value) => set(s, Canonical(value)));

    private static string Canonical(string value) => value.Trim().ToLowerInvariant();

    /// <summary>An enum by name, in any case; numbers aren't names.</summary>
    private static Rule Named<T>(string expected, Func<Settings, T, Settings> set) where T : struct, Enum =>
        (c, key, s) =>
        {
            if (c.Reader.String(key) is not { } value) return s;
            if (TryParseName(value, out T parsed)) return set(s, parsed);
            c.Reader.Warn(key, expected);
            return s;
        };

    /// <summary>An enum by name, or true / false for <paramref name="whenTrue"/> / <paramref name="whenFalse"/>.</summary>
    private static Rule Switch<T>(T whenTrue, T whenFalse, string expected, Func<Settings, T, Settings> set) where T : struct, Enum =>
        (c, key, s) =>
        {
            c.Root.TryGet(key, out var raw, out _);
            if (raw is bool b) return set(s, b ? whenTrue : whenFalse);
            return Named(expected, set)(c, key, s);
        };

    private static bool TryParseName<T>(string value, out T parsed) where T : struct, Enum =>
        Enum.TryParse(value.Trim(), ignoreCase: true, out parsed) && !int.TryParse(value, out _);

    /// <summary>An enum as <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> reads it.</summary>
    private static Rule Lenient<T>(string expected, Func<Settings, T, Settings> set) where T : struct, Enum =>
        (c, key, s) =>
        {
            if (c.Reader.String(key) is not { } value) return s;
            if (Enum.TryParse(value, ignoreCase: true, out T parsed)) return set(s, parsed);
            c.Reader.Warn(key, expected);
            return s;
        };

    /// <summary>Read after the other settings, or by a later step of <see cref="SettingsLoader.Parse"/>.</summary>
    private static Settings Elsewhere(ParseContext context, string key, Settings settings) => settings;

    // ---- Settings with rules of their own --------------------------------------------------------------------

    private static Settings ReadColorScheme(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var raw, out _);
        if (raw is TomlTable pair) return ReadSchemePair(c, key, pair, s);
        if (c.Reader.String(key) is not { } name) return s;
        return FindScheme(c, c.Reader, key, name) is { } scheme ? s with { Colors = scheme } : s;
    }

    /// <summary>
    /// color_scheme = { dark = "…", light = "…" }: a scheme for each of the system's appearances. One of the two is
    /// enough (it is then used for both), and so is one that names a scheme while the other doesn't.
    /// </summary>
    private static Settings ReadSchemePair(ParseContext c, string key, TomlTable table, Settings s)
    {
        var reader = new ValueReader(table, c.Path, c.Diagnostics, key + ".");
        ColorScheme? dark = null, light = null;
        foreach (string mode in table.Keys)
        {
            if (mode == "dark") dark = SchemeAt(c, reader, mode);
            else if (mode == "light") light = SchemeAt(c, reader, mode);
            else reader.Warn(mode, "unknown key (expected dark and light)");
        }
        if (table.Count == 0) c.Reader.Warn(key, "expected a scheme's name, or { dark = \"…\", light = \"…\" }");
        if ((dark ?? light) is not { } either) return s;
        return s with { Colors = dark ?? either, SystemSchemes = new SchemePair(dark ?? either, light ?? either) };
    }

    private static ColorScheme? SchemeAt(ParseContext c, ValueReader reader, string key) =>
        reader.String(key) is { } name ? FindScheme(c, reader, key, name) : null;

    /// <summary>The scheme of that name, from the files or built in; an unknown name is reported at <paramref name="key"/> with the names there are.</summary>
    private static ColorScheme? FindScheme(ParseContext c, ValueReader reader, string key, string name)
    {
        if (ColorSchemes.Find(name, c.CustomSchemes) is { } scheme) return scheme;
        string builtIn = string.Join(", ", ColorSchemes.All.Select(scheme => scheme.Name));
        string others = c.CustomSchemes.Count > 0
            ? $"; from files: {string.Join(", ", c.CustomSchemes.Select(scheme => scheme.Name))})"
            : "; more can go in ~/.config/erikterm/colors)";
        reader.Warn(key, $"unknown color scheme \"{name}\" (built in: {builtIn}{others}");
        return null;
    }

    private static Settings ReadCursorThickness(ParseContext c, string key, Settings s)
    {
        if (c.Root.TryGet(key, out var value, out _) && CursorThickness.Parse(value) is { } thickness) return s with { CursorThickness = thickness };
        c.Reader.Warn(key, "expected points (e.g. 1.5 or \"1.5px\", up to 32) or a fraction of the cell (\"0.1cell\", \"10%\")");
        return s;
    }

    private static Settings ReadCursorHeight(ParseContext c, string key, Settings s)
    {
        if (c.Root.TryGet(key, out var value, out _) && Settings.ParseCursorHeight(value) is { } height) return s with { CursorHeight = height };
        c.Reader.Warn(key, "expected \"cell\" or a multiple of the font size from 0.3 to 2");
        return s;
    }

    private static Settings ReadDefaultProg(ParseContext c, string key, Settings s)
    {
        if (c.Reader.StringList(key) is { Count: > 0 } program) return s with { DefaultProg = program };
        if (c.Root.TryGet(key, out _, out _)) c.Reader.Warn(key, "expected a non-empty array of strings, e.g. [\"zsh\", \"-l\"]");
        return s;
    }

    private static bool IsTerminalName(string term) =>
        term.Length > 0 && term.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '+');

    private static Settings ReadLegacyOsc52(ParseContext c, string key, Settings s)
    {
        if (c.Reader.Bool(key) is { } enabled) c.LegacyOsc52 = enabled;
        return s;
    }

    private static Settings ReadOsc52(ParseContext c, string key, Settings s)
    {
        if (c.Reader.String(key) is not { } value) return s;
        if (TryParseName(value, out Osc52Policy policy)) c.Osc52 = policy;
        else c.Reader.Warn(key, "expected \"allow\", \"ask\" or \"deny\"");
        return s;
    }

    private static Settings ReadSnippets(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Snippets = Config.Snippets.Read(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadProfiles(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Profiles = Config.Profiles.Read(value, c.CustomSchemes, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadAlerts(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Alerts = OutputAlerts.Read(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadAutomations(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Automations = Config.AutomationConfig.Read(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadPrompt(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Prompt = PromptConfig.ReadPrompt(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadStatusline(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { Statusline = PromptConfig.ReadStatusline(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    private static Settings ReadInboxAzureDevOps(ParseContext c, string key, Settings s)
    {
        c.Root.TryGet(key, out var value, out int line);
        return s with { InboxAzureDevOps = InboxAzureDevOpsConfig.Read(value, message => c.Diagnostics.Add($"{ConfigOverrides.Where(c.Path, line)}: {message}")) };
    }

    /// <summary>inbox_repos: "owner/name" entries; one that can't be a GitHub repository is reported and left out.</summary>
    private static Settings ReadInboxRepos(ParseContext c, string key, Settings s)
    {
        if (c.Reader.StringList(key) is not { } list) return s;
        var repos = new List<string>();
        foreach (string entry in list.Select(e => e.Trim()))
        {
            if (IsRepoSlug(entry)) repos.Add(entry);
            else c.Reader.Warn(key, $"\"{entry}\" isn't a GitHub repository like \"owner/name\" (left out)");
        }
        return s with { InboxRepos = repos };
    }

    /// <summary>inbox_bot_branches: branch patterns (<see cref="BranchGlob"/>); one that can't match a branch is reported and left out.</summary>
    private static Settings ReadInboxBotBranches(ParseContext c, string key, Settings s)
    {
        if (c.Reader.StringList(key) is not { } list) return s;
        var patterns = new List<string>();
        foreach (string entry in list.Select(e => e.Trim()))
        {
            if (BranchGlob.Problem(entry) is { } problem) c.Reader.Warn(key, $"\"{entry}\" {problem} (left out)");
            else patterns.Add(entry);
        }
        return s with { InboxBotBranches = patterns };
    }

    /// <summary>git_trusted_folders: absolute folders (~ expanded); one that isn't, or that is the root of everything, is reported and left out.</summary>
    private static Settings ReadGitTrustedFolders(ParseContext c, string key, Settings s)
    {
        if (c.Reader.StringList(key) is not { } list) return s;
        var folders = new List<string>();
        foreach (string entry in list)
        {
            if (TrustedFolders.Normalize(entry) is { } folder) folders.Add(folder);
            else c.Reader.Warn(key, $"\"{entry}\" isn't a folder below the root, given as an absolute path or starting with ~/ (left out)");
        }
        return s with { GitTrustedFolders = folders };
    }

    private static bool IsRepoSlug(string text)
    {
        int slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1 || text.IndexOf('/', slash + 1) >= 0) return false;
        return text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '/');
    }

    private static Settings ApplyWorktreeSetup(ParseContext c, string key, Settings s) =>
        ReadWorktreeSetup(c.Root, c.Reader) is { } setup ? s with { GitWorktreeSetup = setup } : s;

    /// <summary>git_worktree_setup: one command for every repository, or a table of repository name to command ("*": any other).</summary>
    private static Dictionary<string, string>? ReadWorktreeSetup(TomlTable root, ValueReader r)
    {
        const string key = "git_worktree_setup";
        root.TryGet(key, out var value, out _);
        var setup = value is string one ? new Dictionary<string, string> { ["*"] = one } : r.StringTable(key);
        if (setup is null) return null;
        foreach (var bad in setup.Where(kv => kv.Value.Any(char.IsControl)).Select(kv => kv.Key).ToList())
        {
            r.Warn(key, $"'{bad}' can't hold control characters (ignored)");
            setup.Remove(bad);
        }
        return setup;
    }

    // ---- The table ---------------------------------------------------------------------------------------------

    /// <summary>A text without the spaces around it; null when nothing is left.</summary>
    private static string? NullIfBlank(string v) => v.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>A folder, with ~ filled in; null when empty.</summary>
    private static string? Folder(string v) => NullIfBlank(v) is { } folder ? SettingsLoader.ExpandHome(folder) : null;

    private static readonly (string Key, Rule Apply)[] RuleList =
    [
        ("font", Text((s, v) => s with { Font = v })),
        ("font_fallback", Words((s, v) => s with { FontFallback = v })),
        ("font_size", Number(4, 200, (s, v) => s with { FontSize = v })),
        ("line_height", Number(0.5, 4, (s, v) => s with { LineHeight = v })),
        ("harfbuzz_features", Words((s, v) => s with { HarfbuzzFeatures = v })),
        ("color_scheme", ReadColorScheme),
        ("colors", Elsewhere),
        ("bold_brightens_ansi_colors", Flag((s, v) => s with { BoldBrightensAnsiColors = v })),
        ("window_background_opacity", Number(0, 1, (s, v) => s with { WindowBackgroundOpacity = v })),
        ("window_unfocused_opacity", Number(0, 1, (s, v) => s with { WindowUnfocusedOpacity = v })),
        ("text_background_opacity", Number(0, 1, (s, v) => s with { TextBackgroundOpacity = v })),
        ("default_cursor_style", Lenient<CursorStyle>($"expected one of {string.Join(", ", Enum.GetNames<CursorStyle>())}", (s, v) => s with { DefaultCursorStyle = v })),
        ("cursor_blink_rate", Whole(0, 10_000, (s, v) => s with { CursorBlinkRate = v })),
        ("cursor_blink_style", Lenient<CursorBlinkStyle>("expected \"fade\" or \"phase\"", (s, v) => s with { CursorBlinkStyle = v })),
        ("cursor_thickness", ReadCursorThickness),
        ("cursor_height", ReadCursorHeight),
        ("cursor_animation", Flag((s, v) => s with { CursorAnimation = v })),
        ("smooth_scrolling", Flag((s, v) => s with { SmoothScrolling = v })),
        ("window_decorations", Text((s, v) => s with { WindowDecorations = !v.Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase) })),
        ("renderer", Choice("expected \"auto\", \"vulkan\" or \"opengl\"", (s, v) => s with { Renderer = v }, "auto", "vulkan", "opengl")),
        ("window_controls", Named<WindowControlsMode>("expected \"auto\", \"on\" or \"off\"", (s, v) => s with { WindowControls = v })),
        ("chrome_reveal", Named<ChromeRevealMode>("expected \"grow\" or \"push\"", (s, v) => s with { ChromeReveal = v })),
        ("window_blur", Named<WindowBlurMode>("expected \"auto\", \"none\", \"acrylic\" or \"mica\"", (s, v) => s with { WindowBlur = v })),
        ("window_padding", (c, key, s) => c.Reader.Padding(key) is { } padding ? s with { WindowPadding = padding } : s),
        ("window_padding_color", Named<WindowPaddingColor>("expected \"background\" or \"extend\"", (s, v) => s with { WindowPaddingColor = v })),
        ("initial_cols", Whole(10, 1000, (s, v) => s with { InitialCols = v })),
        ("initial_rows", Whole(3, 500, (s, v) => s with { InitialRows = v })),
        ("scrollback_lines", Whole(0, 1_000_000, (s, v) => s with { ScrollbackLines = v })),
        ("default_prog", ReadDefaultProg),
        ("default_profile", Text((s, v) => s with { DefaultProfile = NullIfBlank(v) })),
        ("profile", ReadProfiles),
        ("default_cwd", Text((s, v) => s with { DefaultCwd = SettingsLoader.ExpandHome(v) })),
        ("set_environment_variables", (c, key, s) => c.Reader.StringTable(key) is { } env ? s with { SetEnvironmentVariables = env } : s),
        ("term", Checked(IsTerminalName, term => $"\"{term}\" isn't a terminal name (use \"auto\", \"xterm-256color\" or \"xterm-erikterm\")", (s, v) => s with { Term = v })),
        ("exit_behavior", Named<ExitBehavior>("expected \"Close\", \"Hold\" or \"CloseOnCleanExit\"", (s, v) => s with { ExitBehavior = v })),
        ("run_close_after", SecondsOrNever((s, v) => s with { RunCloseAfterSeconds = v })),
        ("run_close_failed_after", SecondsOrNever((s, v) => s with { RunCloseFailedAfterSeconds = v })),
        (PromptConfig.PromptKey, ReadPrompt),
        ("shell_integration", Named<ShellIntegrationMode>("expected \"auto\" or \"off\"", (s, v) => s with { ShellIntegration = v })),
        ("inactive_pane_hsb", (c, key, s) => c.Reader.Hsb(key) is { } hsb ? s with { InactivePaneHsb = hsb } : s),
        ("command_palette_bg_color", Color((s, v) => s with { CommandPaletteBgColor = v })),
        ("command_palette_fg_color", Color((s, v) => s with { CommandPaletteFgColor = v })),
        ("command_palette_font_size", Number(6, 72, (s, v) => s with { CommandPaletteFontSize = v })),
        ("command_palette_rows", Whole(3, 50, (s, v) => s with { CommandPaletteRows = v })),
        ("pane_select_bg_color", Color((s, v) => s with { PaneSelectBgColor = v })),
        ("pane_select_fg_color", Color((s, v) => s with { PaneSelectFgColor = v })),
        ("pane_select_font_size", Number(8, 200, (s, v) => s with { PaneSelectFontSize = v })),
        ("visual_bell", Flag((s, v) => s with { VisualBell = v })),
        ("bell_attention", Flag((s, v) => s with { BellAttention = v })),
        ("minimum_contrast", Number(1, 21, (s, v) => s with { MinimumContrast = v })),
        ("animation_duration_ms", Whole(0, 2000, (s, v) => s with { AnimationDurationMs = v })),
        ("screensaver_after", Whole(0, 1440, (s, v) => s with { ScreensaverAfterMinutes = v })),
        ("screensaver_color", Color((s, v) => s with { ScreensaverColor = v })),
        ("screensaver_unfocused_only", Flag((s, v) => s with { ScreensaverUnfocusedOnly = v })),
        ("screensaver_glyphs", Choice("expected \"katakana\", \"binary\" or \"screen\"", (s, v) => s with { ScreensaverGlyphs = v }, "katakana", "binary", "screen")),
        ("screensaver_clock", Flag((s, v) => s with { ScreensaverShowsClock = v })),
        ("screensaver_style", Choice("expected \"rain\", \"dim\", \"starfield\" or \"aquarium\"", (s, v) => s with { ScreensaverStyle = v }, "rain", "dim", "starfield", "aquarium")),
        ("reduce_motion", Switch(AccessibilityMode.On, AccessibilityMode.Off, "expected \"auto\", \"on\" or \"off\"", (s, v) => s with { ReduceMotion = v })),
        ("high_contrast", Switch(AccessibilityMode.On, AccessibilityMode.Off, "expected \"auto\", \"on\" or \"off\"", (s, v) => s with { HighContrast = v })),
        ("text_scale", Switch(TextScaleMode.Auto, TextScaleMode.Off, "expected \"auto\" or \"off\"", (s, v) => s with { TextScale = v })),
        ("enable_tab_bar", Flag((s, v) => s with { EnableTabBar = v })),
        ("hide_tab_bar_if_only_one_tab", Flag((s, v) => s with { HideTabBarIfOnlyOneTab = v })),
        ("remote_control", Choice("expected \"ask\", \"full\" or \"off\"", (s, v) => s with { RemoteControl = v }, "ask", "full", "off")),
        ("remote_control_agents", Flag((s, v) => s with { RemoteControlAgents = v })),
        ("tab_title", Named<TabTitleMode>("expected \"program\" or \"title\"", (s, v) => s with { TabTitle = v })),
        ("ctrl_tab_order", Choice("expected \"recent\" or \"position\"", (s, v) => s with { CtrlTabOrder = v }, "recent", "position")),
        ("tab_switcher_double_ctrl", Flag((s, v) => s with { TabSwitcherDoubleCtrl = v })),
        ("enable_osc52", ReadLegacyOsc52),
        ("osc52", ReadOsc52),
        ("paste_sanitize", Flag((s, v) => s with { PasteSanitize = v })),
        ("paste_confirm_multiline", Flag((s, v) => s with { PasteConfirmMultiline = v })),
        ("allow_kitty_file_transmission", Flag((s, v) => s with { AllowKittyFileTransmission = v })),
        ("tmux_emulation", Flag((s, v) => s with { TmuxEmulation = v })),
        ("tmux_agent_panes", Named<TmuxAgentPanes>("expected \"pills\" or \"split\"", (s, v) => s with { TmuxAgentPanes = v })),
        ("stay_awake", Choice("expected \"plugged-in\", \"always\" or \"off\"", (s, v) => s with
        {
            StayAwake = v switch { "always" => StayAwakeMode.Always, "off" => StayAwakeMode.Off, _ => StayAwakeMode.PluggedIn },
        }, "plugged-in", "always", "off")),
        ("agent_status", Flag((s, v) => s with { AgentStatus = v })),
        ("agent_status_box", Named<AgentStatusBox>("expected \"collapsed\", \"expanded\" or \"hidden\"", (s, v) => s with { AgentStatusBox = v })),
        ("agent_statusline_offer", Flag((s, v) => s with { AgentStatuslineOffer = v })),
        ("agent_skill_offer", Flag((s, v) => s with { AgentSkillOffer = v })),
        ("agent_waiting_glow", Named<AgentWaitingGlow>("expected \"corner\" or \"edge\"", (s, v) => s with { AgentWaitingGlow = v })),
        (PromptConfig.StatuslineKey, ReadStatusline),
        ("agent_notifications", Flag((s, v) => s with { AgentNotifications = v })),
        ("agent_urgency", Flag((s, v) => s with { AgentUrgency = v })),
        ("os_notifications", Choice("expected \"ask\", \"on\" or \"off\"", (s, v) => s with { OsNotifications = v }, "ask", "on", "off")),
        ("notification_bar", Flag((s, v) => s with { NotificationBar = v })),
        ("notification_bar_position", Choice("expected \"top\" or \"bottom\"", (s, v) => s with { NotificationBarPosition = v }, "top", "bottom")),
        ("notification_bar_scope", Choice("expected \"tab\" or \"all\"", (s, v) => s with { NotificationBarScope = v }, "tab", "all")),
        ("notification_bar_timeout_ms", Whole(0, 3_600_000, (s, v) => s with { NotificationBarTimeoutMs = v })),
        ("notifications_view", Choice("expected \"grouped\" or \"detail\"", (s, v) => s with { NotificationsView = v }, "grouped", "detail")),
        ("notify_command_duration", Number(0, 86_400, (s, v) => s with { NotifyCommandDuration = v })),
        ("alert", ReadAlerts),
        ("git_status", Flag((s, v) => s with { GitStatus = v })),
        (TrustedFolders.Key, ReadGitTrustedFolders),
        ("git_trust_after_command", Flag((s, v) => s with { GitTrustAfterCommand = v })),
        ("github_status", Flag((s, v) => s with { GithubStatus = v })),
        ("azure_devops_status", Flag((s, v) => s with { AzureDevopsStatus = v })),
        ("pr_watch_fix_rounds", Whole(0, 10, (s, v) => s with { PrWatchFixRounds = v })),
        ("pr_merge_method", Named<PrMergeMethod>("expected \"auto\", \"squash\", \"merge\" or \"rebase\"", (s, v) => s with { PrMergeMethod = v })),
        ("inbox_show_github", Flag((s, v) => s with { InboxShowGithub = v })),
        ("inbox_show_azure_devops", Flag((s, v) => s with { InboxShowAzureDevops = v })),
        ("inbox_repos", ReadInboxRepos),
        ("inbox_bot_branches", ReadInboxBotBranches),
        ("repos_root", Text((s, v) => s with { ReposRoot = Folder(v) })),
        (InboxAzureDevOpsConfig.Key, ReadInboxAzureDevOps),
        ("git_worktree_dir", Checked(
            dir => dir.Contains("{name}", StringComparison.Ordinal) && !dir.Any(char.IsControl),
            _ => "must contain {name}, so every worktree gets its own directory",
            (s, v) => s with { GitWorktreeDir = v })),
        ("git_worktree_setup", ApplyWorktreeSetup),
        ("worktree_agents", Elsewhere),
        ("automation", ReadAutomations),
        ("automation_max_running", Whole(0, 50, (s, v) => s with { AutomationMaxRunning = v })),
        ("automation_quiet_hours", Checked(
            v => v.Trim().Length == 0 || AutomationConfig.QuietHours(v) is not null,
            _ => "expected a time range such as \"22:00-07:00\" (or \"\" for none)",
            (s, v) => s with { AutomationQuietHours = NullIfBlank(v) })),
        ("automation_on_battery", Flag((s, v) => s with { AutomationOnBattery = v })),
        ("automation_digest", Checked(
            v => v.Trim().Length == 0 || AutomationConfig.ClockTime(v) is not null,
            _ => "expected a time of day such as \"08:00\" (or \"\" for none)",
            (s, v) => s with { AutomationDigest = NullIfBlank(v) })),
        ("worktree_open_in", Choice("expected \"tab\" or \"split\"", (s, v) => s with { WorktreeOpenIn = v }, "tab", "split")),
        ("git_conflict_check", Flag((s, v) => s with { GitConflictCheck = v })),
        ("editor_open", Choice("expected \"nvim\", \"split\", \"system\" or \"none\"", (s, v) => s with { EditorOpen = v }, "nvim", "split", "system", "none")),
        ("selection_word_characters", Checked(
            chars => chars.All(c => c is > ' ' and < '\x7f' && !char.IsAsciiLetterOrDigit(c)),
            _ => "expected ASCII punctuation such as \"_-./~\" (letters, digits and characters outside ASCII always count; spaces never do)",
            (s, v) => s with { SelectionWordCharacters = v })),
        ("mouse_hide_while_typing", Flag((s, v) => s with { MouseHideWhileTyping = v })),
        ("drop_files", Flag((s, v) => s with { DropFiles = v })),
        ("recording_folder", Text((s, v) => s with { RecordingFolder = Folder(v) })),
        ("recording_idle_limit", Number(0, 3600, (s, v) => s with { RecordingIdleLimit = v })),
        ("recording_input", Flag((s, v) => s with { RecordingInput = v })),
        ("remember_commands", Flag((s, v) => s with { RememberCommands = v })),
        ("sticky_command_header", Flag((s, v) => s with { StickyCommandHeader = v })),
        ("click_moves_cursor", Flag((s, v) => s with { ClickMovesCursor = v })),
        ("command_timer", Flag((s, v) => s with { CommandTimer = v })),
        ("snippets", ReadSnippets),
        ("restore_session", Flag((s, v) => s with { RestoreSession = v })),
        ("update_restart", Named<UpdateRestartMode>("expected \"ask\" or \"never\"", (s, v) => s with { UpdateRestart = v })),
        ("single_instance", Flag((s, v) => s with { SingleInstance = v })),
        ("restore_programs", Words((s, v) => s with { RestorePrograms = v })),
        ("restore_scrollback_lines", Whole(0, 100_000, (s, v) => s with { RestoreScrollbackLines = v })),
        ("window_close_confirmation", Named<WindowCloseConfirmation>("expected \"AlwaysPrompt\" or \"NeverPrompt\"", (s, v) => s with { WindowCloseConfirmation = v })),
        ("skip_close_confirmation_for_processes_named", Words((s, v) => s with { SkipCloseConfirmationForProcessesNamed = v })),
        ("disable_default_key_bindings", Flag((s, v) => s with { DisableDefaultKeyBindings = v })),
        ("macos_option_as_alt", Choice("expected \"left\", \"right\", \"both\" or \"none\"", (s, v) => s with { MacosOptionAsAlt = v }, "left", "right", "both", "none")),
        ("keys", Elsewhere),
    ];

    private static readonly Dictionary<string, Rule> Rules = RuleList.ToDictionary(rule => rule.Key, rule => rule.Apply);

    /// <summary>Every top-level setting <see cref="SettingsLoader.Parse"/> understands.</summary>
    public static readonly string[] KnownKeys = [.. RuleList.Select(rule => rule.Key)];
}
