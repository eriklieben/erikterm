using System.Globalization;

namespace ErikTerm.Config;

/// <summary>
/// The look shared by the shell prompt and the agent status line: <c>powerline</c> (solid blocks with arrow separators),
/// <c>chevrons</c> (notched blocks with a gap between them), <c>pills</c> (rounded capsules), <c>plain</c> (coloured text
/// and dots) and <c>compact</c> (one short line). <c>full</c> is the status line's everything-on preset.
/// </summary>
public enum PromptPreset { Powerline, Chevrons, Pills, Plain, Compact, Full }

/// <summary>
/// The ends of the blocks: <c>round</c> (half circles), <c>sharp</c> (arrows only, which terminals that draw the powerline
/// arrows themselves line up exactly) or <c>none</c> (flat ends, separators only between blocks).
/// </summary>
public enum PromptCaps { Round, Sharp, None }

/// <summary>
/// How one segment is drawn: in the row of <c>block</c>s, as <c>plain</c> coloured text after them, <c>quiet</c> (its icon
/// in its colour, its text dim), or as a <c>pill</c> of its own after them.
/// </summary>
public enum SegmentStyle { Block, Plain, Pill, Quiet }

/// <summary>
/// What a coloured block is filled with: <c>soft</c> (a quarter of its colour over the background, its text in the full
/// colour; inside erikterm, which mixes the colour itself) or <c>solid</c> (the colour, its text in the background's).
/// </summary>
public enum BlockFill { Soft, Solid }

/// <summary>Where a prompt segment goes: the left part, or right-aligned on the first line.</summary>
public enum SegmentAlign { Left, Right }

/// <summary>
/// How the path segment shows the folder: <c>short</c> (folder names between the first and the last that are longer than
/// <c>max_folder_length</c> become ".."), <c>full</c>, <c>folder</c> (the last folder only) or <c>fit</c> (folders taken out
/// of the middle until it fits a third of the width).
/// </summary>
public enum PathStyle { Short, Full, Folder, Fit }

/// <summary>What the git segment shows; everything on by default.</summary>
public sealed record GitSegmentOptions
{
    /// <summary>↑ahead ↓behind, ≡ in step with its upstream, ≢ upstream gone.</summary>
    public bool ShowStatus { get; init; } = true;
    public bool ShowWorking { get; init; } = true;
    public bool ShowStaging { get; init; } = true;
    public bool ShowUntracked { get; init; } = true;
    public bool ShowStash { get; init; } = true;
    /// <summary>The marker in a linked worktree.</summary>
    public bool ShowWorktree { get; init; } = true;
    /// <summary>How many linked worktrees the repository has.</summary>
    public bool ShowWorktreeCount { get; init; } = true;
    /// <summary>The upstream's host (GitHub, Azure DevOps, GitLab, Bitbucket) as an icon; off by default.</summary>
    public bool ShowUpstreamIcon { get; init; }
    /// <summary>A rebase, merge, cherry-pick, revert or bisect in progress.</summary>
    public bool ShowState { get; init; } = true;
    /// <summary>The pull request's checks (✓ ✗ ●), inside erikterm.</summary>
    public bool ShowCi { get; init; } = true;
    /// <summary>How far the branch is behind the remote's default branch ("· main −12").</summary>
    public bool ShowDrift { get; init; } = true;
    /// <summary>In a linked worktree: "merged" once its branch is merged or its upstream is gone.</summary>
    public bool ShowCleanup { get; init; } = true;
    public int BranchMaxLength { get; init; } = 50;
}

/// <summary>One segment of the list, with its options (null: the preset's choice).</summary>
public sealed record SegmentSpec(string Name)
{
    public SegmentStyle? Style { get; init; }
    public SegmentAlign? Align { get; init; }
    /// <summary>A palette index 0–15 instead of the preset's colour.</summary>
    public int? Color { get; init; }
    public PathStyle PathStyle { get; init; } = PathStyle.Short;
    /// <summary>Short path style: folder names longer than this become "..".</summary>
    public int MaxFolderLength { get; init; } = 30;
    /// <summary>The path's folder icon in front of it (null: the preset's choice).</summary>
    public bool? Icon { get; init; }
    public int? IconColor { get; init; }
    /// <summary>
    /// The path's icon and colour show where the shell runs: elevated (a red bolt), a dev container, a Codespace, ssh.
    /// On in the prompt.
    /// </summary>
    public bool Context { get; init; } = true;
    public GitSegmentOptions Git { get; init; } = new();
    /// <summary>.NET: ⟳ when the packages need a restore.</summary>
    public bool ShowRestore { get; init; } = true;
    /// <summary>.NET: the target framework when it isn't the SDK's (→ net10).</summary>
    public bool ShowTarget { get; init; } = true;
    /// <summary>Node: ⟳ when the packages need an install.</summary>
    public bool ShowInstall { get; init; } = true;
}

/// <summary>
/// <c>[prompt]</c>: what <c>erikterm prompt</c> draws for zsh, bash, fish and PowerShell.
/// <code>
/// [prompt]
/// preset = "powerline"     # powerline | chevrons | pills | plain | compact
/// segments = ["path", "git", "duration", "az", "angular", "dotnet", "node"]
/// caps = "round"           # round | sharp | none
/// glyphs = "nerd"          # nerd | plain
/// [prompt.segment.git]
/// show_stash = false
/// </code>
/// </summary>
public sealed record PromptSettings
{
    public static readonly IReadOnlyList<string> DefaultSegments = [SegmentNames.Path, SegmentNames.Git, "duration", "az", "angular", SegmentNames.Dotnet, SegmentNames.Node];

    public PromptPreset Preset { get; init; } = PromptPreset.Powerline;
    /// <summary>The segments in order (null: <see cref="DefaultSegments"/>).</summary>
    public IReadOnlyList<string>? Names { get; init; }
    /// <summary>Options per segment, from <c>[prompt.segment.NAME]</c>.</summary>
    public IReadOnlyDictionary<string, SegmentSpec> Options { get; init; } = new Dictionary<string, SegmentSpec>();
    /// <summary>Nerd Font glyphs (separators, icons); false: plain text that any font has.</summary>
    public bool NerdGlyphs { get; init; } = true;
    public PromptCaps Caps { get; init; } = PromptCaps.Round;
    /// <summary>The duration segment shows only for commands that ran at least this long.</summary>
    public int DurationMinMs { get; init; } = 500;
    /// <summary>The segments on a line of their own and the input below; null: yes, except for <see cref="PromptPreset.Compact"/>.</summary>
    public bool? Newline { get; init; }
    /// <summary>An empty line before each prompt (not the first).</summary>
    public bool BlankLine { get; init; } = true;
    /// <summary>
    /// With <see cref="BlankLine"/>, inside erikterm: the empty line only after a command that printed something, so
    /// commands without output (cd, export) stack up without gaps.
    /// </summary>
    public bool BlankLineAfterOutput { get; init; } = true;
    /// <summary>What coloured blocks are filled with.</summary>
    public BlockFill Fill { get; init; } = BlockFill.Soft;
    /// <summary>
    /// The prompt on screen follows its repository: it is drawn again when a commit, another pane or an agent changes
    /// what it shows (zsh, PowerShell 7).
    /// </summary>
    public bool Live { get; init; } = true;
    /// <summary>
    /// Inside erikterm, the prompt's parts say what they are when pointed at and act on a click: a folder of the path
    /// goes there, the branch types <c>git switch</c>, ⟳ types the restore or install.
    /// </summary>
    public bool Actions { get; init; } = true;
    /// <summary>A connector before the two lines (╭─ and ╰─), tying the segments to the input line.</summary>
    public bool Frame { get; init; }
    /// <summary>Repeated between the left and the right side of the first line ("" for spaces), e.g. "·" or "─".</summary>
    public string Filler { get; init; } = "";
    /// <summary>After Enter, the prompt shrinks to the marker (zsh, fish 4.1+, PowerShell).</summary>
    public bool Transient { get; init; } = true;
    /// <summary>Where the command is typed (null: ❯, or > with plain glyphs).</summary>
    public string? Marker { get; init; }
    public int MarkerColor { get; init; } = 8;
    public int MarkerErrorColor { get; init; } = 1;
    /// <summary>Drawn before the segments on the first line ("" for none).</summary>
    public string Lead { get; init; } = "";
    public int LeadColor { get; init; } = 4;
    /// <summary>The terminal's title, with {folder} and {path} filled in ("" leaves the title alone).</summary>
    public string Title { get; init; } = "";

    public bool TwoLines => Newline ?? Preset != PromptPreset.Compact;
    public IReadOnlyList<string> Segments => Names ?? DefaultSegments;
    public SegmentSpec Spec(string name) => Options.TryGetValue(name, out var spec) ? spec : new SegmentSpec(name);
}

/// <summary>
/// <c>[statusline]</c>: the line <c>erikterm cli statusline</c> prints for the coding agents. The default:
/// where the agent works (path, git, .NET, node) as blocks, then the weekly limit as plain text. <c>compact</c> is the
/// plain line erikterm printed before ("Opus 5.5 · $0.42 · 38% ctx"); <c>full</c> adds the changes, model, context with
/// its bar, and the prompt cache and weekly limit as pills.
/// </summary>
public sealed record StatuslineSettings
{
    public static readonly IReadOnlyList<string> DefaultSegments = [SegmentNames.Path, SegmentNames.Git, SegmentNames.Dotnet, SegmentNames.Node, "weekly"];
    public static readonly IReadOnlyList<string> FullSegments = [SegmentNames.Path, SegmentNames.Git, "diff", SegmentNames.Dotnet, SegmentNames.Node, "model", SegmentNames.Context, "cache", "weekly"];

    public PromptPreset Preset { get; init; } = PromptPreset.Powerline;
    public IReadOnlyList<string>? Names { get; init; }
    public IReadOnlyDictionary<string, SegmentSpec> Options { get; init; } = new Dictionary<string, SegmentSpec>();
    public bool NerdGlyphs { get; init; } = true;
    public PromptCaps Caps { get; init; } = PromptCaps.Round;
    /// <summary>Coloured blocks inside erikterm, as the prompt's; elsewhere they are always solid.</summary>
    public BlockFill Fill { get; init; } = BlockFill.Soft;
    /// <summary>A [statusline] table is in the config file; without one the line stays the plain one.</summary>
    public bool Configured { get; init; }

    public IReadOnlyList<string> Segments => Names ?? (Preset == PromptPreset.Full ? FullSegments : DefaultSegments);
    public SegmentSpec Spec(string name) => Options.TryGetValue(name, out var spec) ? spec : new SegmentSpec(name);
}

/// <summary>Reads <c>[prompt]</c> and <c>[statusline]</c>: a bad value is reported through the warn callback and left at its default.</summary>
public static class PromptConfig
{
    public const string PromptKey = "prompt", StatuslineKey = "statusline";

    /// <summary>Segments the prompt can show.</summary>
    public static readonly string[] PromptSegments = [SegmentNames.Path, SegmentNames.Git, "diff", "duration", "exit", "time", "az", "angular", SegmentNames.Dotnet, SegmentNames.Node, "agents",
        "aspire", "elevated", "session", "shell"];
    /// <summary>Segments the status line can show.</summary>
    public static readonly string[] StatuslineSegments = [SegmentNames.Path, SegmentNames.Git, "diff", SegmentNames.Dotnet, SegmentNames.Node, "az", "angular", "agents", "aspire", "model", SegmentNames.Context, "cost", "cache", "weekly", "limits"];

    private static readonly string[] StatuslineFields = ["preset", "segments", "segment", "glyphs", "caps", "fill"];
    private static readonly string[] PromptFields = [.. StatuslineFields, "duration_min", "newline", "blank_line",
        "transient", "marker", "marker_color", "marker_error_color", "lead", "lead_color", "title", "frame", "filler", "live", "actions"];
    private static readonly string[] CommonOptions = ["style", "color", "align"];
    private static readonly string[] PathOptions = ["path_style", "max_folder_length", "icon", "icon_color", SegmentNames.Context];
    private static readonly string[] DotnetOptions = ["show_restore", "show_target"];
    private static readonly string[] NodeOptions = ["show_install"];
    private const string FillChoices = "\"soft\" or \"solid\"";
    private const string CapsChoices = "\"round\", \"sharp\" or \"none\"";
    private static readonly string[] GitOptions = ["show_status", "show_working", "show_staging", "show_untracked", "show_stash", "show_worktree",
        "show_worktree_count", "show_upstream_icon", "show_state", "show_ci", "show_drift", "show_cleanup", "branch_max_length"];

    /// <summary>The ANSI colour names, in palette order; "bright_" in front (or "gray") for 8–15.</summary>
    public static readonly string[] ColorNames = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white"];

    public static PromptSettings ReadPrompt(object? value, Action<string> warn)
    {
        var s = new PromptSettings();
        if (value is not TomlTable t)
        {
            warn($"{PromptKey}: expected a table ([{PromptKey}])");
            return s;
        }
        object? segments = null, options = null;
        foreach (string key in t.Keys)
        {
            t.TryGet(key, out var v, out _);
            string where = $"{PromptKey}.{key}";
            s = key switch
            {
                "preset" => Set(Preset(v, where, statusline: false, warn), s, x => s with { Preset = x }),
                "glyphs" => Set(Glyphs(v, where, warn), s, x => s with { NerdGlyphs = x }),
                "caps" => Set(Enum<PromptCaps>(v, where, CapsChoices, warn), s, x => s with { Caps = x }),
                "duration_min" => Set(DurationMs(v, where, warn), s, x => s with { DurationMinMs = x }),
                "newline" => Set(Flag(v, where, warn), s, x => s with { Newline = x }),
                "blank_line" => BlankLine(v, where, s, warn),
                "fill" => Set(Enum<BlockFill>(v, where, FillChoices, warn), s, x => s with { Fill = x }),
                "frame" => Set(Flag(v, where, warn), s, x => s with { Frame = x }),
                "live" => Set(Flag(v, where, warn), s, x => s with { Live = x }),
                "actions" => Set(Flag(v, where, warn), s, x => s with { Actions = x }),
                "filler" => SetText(Text(v, where, 1, warn), s, x => s with { Filler = x }),
                "transient" => Set(Flag(v, where, warn), s, x => s with { Transient = x }),
                "marker" => SetText(Text(v, where, 8, warn), s, x => s with { Marker = x }),
                "lead" => SetText(Text(v, where, 8, warn), s, x => s with { Lead = x }),
                "title" => SetText(Text(v, where, 120, warn), s, x => s with { Title = x }),
                "marker_color" => Set(Color(v, where, warn), s, x => s with { MarkerColor = x }),
                "marker_error_color" => Set(Color(v, where, warn), s, x => s with { MarkerErrorColor = x }),
                "lead_color" => Set(Color(v, where, warn), s, x => s with { LeadColor = x }),
                _ => Later(key, v, ref segments, ref options) ? s : Unknown(s, where, key, PromptFields, warn),
            };
        }
        var names = segments is null ? null : Names(segments, $"{PromptKey}.segments", PromptSegments, warn);
        var opts = options is null ? null : Options(options, PromptKey, PromptSegments, names ?? PromptSettings.DefaultSegments, prompt: true, warn);
        return s with { Names = names ?? s.Names, Options = opts ?? s.Options };
    }

    public static StatuslineSettings ReadStatusline(object? value, Action<string> warn)
    {
        var s = new StatuslineSettings { Configured = true };
        if (value is not TomlTable t)
        {
            warn($"{StatuslineKey}: expected a table ([{StatuslineKey}])");
            return s;
        }
        object? segments = null, options = null;
        foreach (string key in t.Keys)
        {
            t.TryGet(key, out var v, out _);
            string where = $"{StatuslineKey}.{key}";
            s = key switch
            {
                "preset" => Set(Preset(v, where, statusline: true, warn), s, x => s with { Preset = x }),
                "glyphs" => Set(Glyphs(v, where, warn), s, x => s with { NerdGlyphs = x }),
                "caps" => Set(Enum<PromptCaps>(v, where, CapsChoices, warn), s, x => s with { Caps = x }),
                "fill" => Set(Enum<BlockFill>(v, where, FillChoices, warn), s, x => s with { Fill = x }),
                _ => Later(key, v, ref segments, ref options) ? s : Unknown(s, where, key, StatuslineFields, warn),
            };
        }
        var names = segments is null ? null : Names(segments, $"{StatuslineKey}.segments", StatuslineSegments, warn);
        var opts = options is null ? null : Options(options, StatuslineKey, StatuslineSegments, names ?? s.Segments, prompt: false, warn);
        return s with { Names = names ?? s.Names, Options = opts ?? s.Options };
    }

    /// <summary>The settings with a value read, or as they were when it wasn't valid (it was reported).</summary>
    private static TS Set<T, TS>(T? value, TS settings, Func<T, TS> with) where T : struct => value is { } v ? with(v) : settings;

    /// <summary><see cref="Set{T, TS}"/> for text.</summary>
    private static TS SetText<TS>(string? value, TS settings, Func<string, TS> with) => value is { } v ? with(v) : settings;

    /// <summary>segments and segment are read after the rest (the list decides which option tables apply).</summary>
    private static bool Later(string key, object? v, ref object? segments, ref object? options)
    {
        switch (key)
        {
            case "segments": segments = v; return true;
            case "segment": options = v; return true;
            default: return false;
        }
    }

    /// <summary>true (always), false (never) or "after_output" (inside erikterm: only after a command that printed something).</summary>
    private static PromptSettings BlankLine(object? v, string where, PromptSettings s, Action<string> warn)
    {
        if (v is bool always) return s with { BlankLine = always, BlankLineAfterOutput = false };
        if (v is string text && text.Trim().Equals("after_output", StringComparison.OrdinalIgnoreCase)) return s with { BlankLine = true, BlankLineAfterOutput = true };
        warn($"{where}: expected true, false or \"after_output\"");
        return s;
    }

    private static T Unknown<T>(T s, string where, string key, string[] known, Action<string> warn)
    {
        warn($"{where}: unknown setting (ignored)" + SettingsLoader.DidYouMean(key, known));
        return s;
    }

    private static PromptPreset? Preset(object? v, string where, bool statusline, Action<string> warn)
    {
        var p = Enum<PromptPreset>(v, where, null, _ => { });
        if (p is { } preset && (statusline || preset != PromptPreset.Full)) return preset;
        warn($"{where}: expected \"powerline\", \"chevrons\", \"pills\", \"plain\"{(statusline ? ", \"compact\" or \"full\"" : " or \"compact\"")}");
        return null;
    }

    private static T? Enum<T>(object? v, string where, string? expected, Action<string> warn) where T : struct, System.Enum
    {
        if (v is string text && !int.TryParse(text, out _) && System.Enum.TryParse(text.Trim(), ignoreCase: true, out T value)) return value;
        if (expected is not null) warn($"{where}: expected {expected}");
        return null;
    }

    private static bool? Glyphs(object? v, string where, Action<string> warn)
    {
        switch ((v as string)?.Trim().ToLowerInvariant())
        {
            case "nerd": return true;
            case "plain": return false;
            default:
                warn($"{where}: expected \"nerd\" or \"plain\"");
                return null;
        }
    }

    private static bool? Flag(object? v, string where, Action<string> warn)
    {
        if (v is bool b) return b;
        warn($"{where}: expected true or false");
        return null;
    }

    private static string? Text(object? v, string where, int max, Action<string> warn)
    {
        if (v is string s && s.Length <= max && !s.Any(char.IsControl)) return s;
        warn($"{where}: expected a short text (at most {max} characters, no control characters)");
        return null;
    }

    private static int? Color(object? v, string where, Action<string> warn)
    {
        if (v is string name && ColorIndex(name) is { } index) return index;
        if (v is long l && l is >= 0 and <= 15) return (int)l;
        warn($"{where}: expected an ANSI colour name such as \"blue\" or \"bright_black\"");
        return null;
    }

    /// <summary>The names in <paramref name="v"/> that are segments (an unknown one is reported and left out), or null.</summary>
    private static List<string>? Names(object? v, string where, string[] known, Action<string> warn)
    {
        if (v is not List<object> list || !list.All(o => o is string))
        {
            warn($"{where}: expected an array of segment names, e.g. [\"path\", \"git\"]");
            return null;
        }
        var result = new List<string>(list.Count);
        foreach (string name in list.Cast<string>().Select(n => n.Trim().ToLowerInvariant()))
        {
            if (!known.Contains(name)) warn($"{where}: unknown segment \"{name}\" (left out; one of {string.Join(", ", known)})" + SettingsLoader.DidYouMean(name, known));
            else if (!result.Contains(name)) result.Add(name);
        }
        return result;
    }

    /// <summary>[KEY.segment.NAME] tables: the options of each segment.</summary>
    private static Dictionary<string, SegmentSpec>? Options(object? v, string key, string[] known, IReadOnlyList<string> listed, bool prompt, Action<string> warn)
    {
        string where = $"{key}.segment";
        if (v is not TomlTable t)
        {
            warn($"{where}: expected tables, e.g. [{key}.segment.git]");
            return null;
        }
        var result = new Dictionary<string, SegmentSpec>(StringComparer.Ordinal);
        foreach (string raw in t.Keys)
        {
            t.TryGet(raw, out var value, out _);
            string name = raw.Trim().ToLowerInvariant();
            if (!known.Contains(name))
            {
                warn($"{where}.{raw}: unknown segment (ignored)" + SettingsLoader.DidYouMean(name, known));
                continue;
            }
            if (!listed.Contains(name)) warn($"{where}.{raw}: the segment isn't in {key}.segments, so these options don't show");
            if (value is not TomlTable options)
            {
                warn($"{where}.{raw}: expected a table ([{key}.segment.{raw}])");
                continue;
            }
            result[name] = Segment(name, options, $"{where}.{raw}", prompt, warn);
        }
        return result;
    }

    private static SegmentSpec Segment(string name, TomlTable t, string where, bool prompt, Action<string> warn)
    {
        var spec = new SegmentSpec(name);
        string[] allowed = [.. CommonOptions.Where(o => prompt || o != "align"), .. OptionsOf(name)];
        foreach (string key in t.Keys)
        {
            t.TryGet(key, out var v, out _);
            string at = $"{where}.{key}";
            if (!allowed.Contains(key))
            {
                warn($"{at}: unknown option (ignored)" + SettingsLoader.DidYouMean(key, allowed));
                continue;
            }
            spec = key switch
            {
                "style" => Set(Enum<SegmentStyle>(v, at, "\"block\", \"plain\", \"quiet\" or \"pill\"", warn), spec, x => spec with { Style = x }),
                "align" => Set(Enum<SegmentAlign>(v, at, "\"left\" or \"right\"", warn), spec, x => spec with { Align = x }),
                "color" => Set(Color(v, at, warn), spec, x => spec with { Color = x }),
                "path_style" => Set(Enum<PathStyle>(v, at, "\"short\", \"full\", \"folder\" or \"fit\"", warn), spec, x => spec with { PathStyle = x }),
                "max_folder_length" => Set(Count(v, at, 1, 200, warn), spec, x => spec with { MaxFolderLength = x }),
                "icon" => Set(Flag(v, at, warn), spec, x => spec with { Icon = x }),
                "icon_color" => Set(Color(v, at, warn), spec, x => spec with { IconColor = x }),
                SegmentNames.Context => Set(Flag(v, at, warn), spec, x => spec with { Context = x }),
                "show_restore" => Set(Flag(v, at, warn), spec, x => spec with { ShowRestore = x }),
                "show_target" => Set(Flag(v, at, warn), spec, x => spec with { ShowTarget = x }),
                "show_install" => Set(Flag(v, at, warn), spec, x => spec with { ShowInstall = x }),
                _ => spec with { Git = Git(spec.Git, key, v, at, warn) },
            };
        }
        return spec;
    }

    private static string[] OptionsOf(string segment) => segment switch
    {
        SegmentNames.Path => PathOptions,
        SegmentNames.Git => GitOptions,
        SegmentNames.Dotnet => DotnetOptions,
        SegmentNames.Node => NodeOptions,
        _ => [],
    };

    private static GitSegmentOptions Git(GitSegmentOptions g, string key, object? v, string at, Action<string> warn)
    {
        if (key == "branch_max_length") return Set(Count(v, at, 1, 500, warn), g, n => g with { BranchMaxLength = n });
        if (Flag(v, at, warn) is not { } on) return g;
        return key switch
        {
            "show_status" => g with { ShowStatus = on },
            "show_working" => g with { ShowWorking = on },
            "show_staging" => g with { ShowStaging = on },
            "show_untracked" => g with { ShowUntracked = on },
            "show_stash" => g with { ShowStash = on },
            "show_worktree" => g with { ShowWorktree = on },
            "show_worktree_count" => g with { ShowWorktreeCount = on },
            "show_upstream_icon" => g with { ShowUpstreamIcon = on },
            "show_state" => g with { ShowState = on },
            "show_drift" => g with { ShowDrift = on },
            "show_cleanup" => g with { ShowCleanup = on },
            _ => g with { ShowCi = on },
        };
    }

    private static int? Count(object? v, string where, int min, int max, Action<string> warn)
    {
        if (v is long l && l >= min && l <= max) return (int)l;
        warn($"{where}: expected a whole number from {min} to {max}");
        return null;
    }

    /// <summary>
    /// "blue" → 4, "bright_blue" (or "brightblue", "bright-blue") → 12, "gray"/"grey" → 8, "0"–"15" → that index; else null.
    /// Only palette colours, so the prompt follows whatever colour scheme the terminal has.
    /// </summary>
    public static int? ColorIndex(string name)
    {
        string n = name.Trim().ToLowerInvariant().Replace('-', '_');
        if (n is "gray" or "grey") return 8;
        if (int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int index)) return index is >= 0 and <= 15 ? index : null;
        bool bright = n.StartsWith("bright", StringComparison.Ordinal);
        if (bright) n = n["bright".Length..].TrimStart('_');
        int i = Array.IndexOf(ColorNames, n);
        if (i < 0) return null;
        return bright ? i + 8 : i;
    }

    /// <summary>"2s", "1.5s", "500ms", "1m" or a number of seconds, in milliseconds; null (and a warning) otherwise.</summary>
    private static int? DurationMs(object? v, string where, Action<string> warn)
    {
        double? ms = v switch
        {
            long l => l * 1000.0,
            double d => d * 1000,
            string s => ParseDurationMs(s),
            _ => null,
        };
        if (ms is { } value && double.IsFinite(value) && value is >= 0 and <= 86_400_000) return (int)value;
        warn($"{where}: expected a duration such as \"2s\", \"500ms\" or \"1m\"");
        return null;
    }

    public static double? ParseDurationMs(string text)
    {
        string s = text.Trim().ToLowerInvariant();
        (string number, double scale) = s switch
        {
            _ when s.EndsWith("ms", StringComparison.Ordinal) => (s[..^2], 1.0),
            _ when s.EndsWith('s') => (s[..^1], 1000.0),
            _ when s.EndsWith('m') => (s[..^1], 60_000.0),
            _ => (s, 1000.0),
        };
        return double.TryParse(number.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) ? n * scale : null;
    }
}

/// <summary>The names of the segments with options of their own.</summary>
internal static class SegmentNames
{
    public const string Path = "path", Git = "git", Dotnet = "dotnet", Node = "node", Context = "context";
}
