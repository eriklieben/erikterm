using System.Globalization;
using ErikTerm.App.Ipc;
using ErikTerm.Config;

namespace ErikTerm.App.Prompt;

/// <summary>What one prompt is drawn from: the shell's state, sent by the shell's hook.</summary>
internal sealed record PromptInput(PromptShell Shell, string Cwd, int Exit, long? DurationMs, int Width, string? PathVar, DateTime Now)
{
    /// <summary>The shell's first prompt (no empty line before it).</summary>
    public bool First { get; init; }

    /// <summary>Where the shell runs; nothing known when it didn't say.</summary>
    public PromptFacts Facts { get; init; } = new();

    public static PromptShell ParseShell(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "zsh" => PromptShell.Zsh,
        "bash" => PromptShell.Bash,
        "fish" => PromptShell.Fish,
        "pwsh" or "powershell" => PromptShell.Pwsh,
        _ => PromptShell.None,
    };

    public static PromptInput From(PromptQuery q, DateTime now) =>
        new(ParseShell(q.Shell), q.Cwd ?? "", q.Exit ?? 0, q.DurationMs, Math.Clamp(q.Width ?? 0, 0, 2000), q.Path, now) { First = q.First, Facts = q.Facts ?? new() };
}

/// <summary>
/// Builds the shell prompt and the agent status line from segments and draws them in the configured preset
/// (<see cref="PromptRender"/>). Only the segments listed are looked at: one that isn't costs nothing. Git comes from
/// <paramref name="git"/> (run now outside erikterm, the instance's cache in it); the pull request's checks from
/// <paramref name="ci"/> (inside erikterm only); agent sessions from <paramref name="sessions"/> (else the agents' folders
/// <paramref name="env"/> names).
/// </summary>
internal sealed partial class PromptBuilder(IGitSource git, Func<string, string?> env, IPromptCiSource? ci = null, AgentSessionCount? sessions = null,
    AspireAppHost? aspire = null)
{
    /// <summary>Between the parts of the answer: LEFT, RIGHT (for RPROMPT / fish_right_prompt) and the transient prompt.</summary>
    public const char RightSeparator = '\x1f';

    /// <summary>⟳ after a version: the packages need a restore or install.</summary>
    private const string RefreshNerd = " ", RefreshPlain = " ⟳";

    /// <summary>The folder facts the folder segments share, each looked up once and only when asked.</summary>
    private sealed class Folder(PromptBuilder owner, string cwd, string? pathVar, DateTime utcNow, PromptFacts? shell = null)
    {
        private GitHead? _head;
        private GitFacts? _facts;
        private bool _headRead, _gitRead, _markersRead;
        private GitPromptInfo? _git;
        private ProjectMarkers.Kinds _markers;

        public string Cwd => cwd;
        public string? PathVar => pathVar;
        public DateTime UtcNow => utcNow;
        /// <summary>Where the shell runs (the prompt; null for the status line).</summary>
        public PromptFacts? Shell => shell;

        public GitHead? Head
        {
            get
            {
                if (!_headRead) (_head, _headRead) = (GitHead.Find(cwd), true);
                return _head;
            }
        }

        public GitPromptInfo? Git
        {
            get
            {
                if (!_gitRead) (_git, _gitRead) = (Head is { } h ? owner._git.Get(h) : null, true);
                return _git;
            }
        }

        public GitFacts Facts(bool wantHost) => _facts ??= Head is { } h ? GitFacts.Read(h, wantHost) : GitFacts.None;

        public ProjectMarkers.Kinds Markers
        {
            get
            {
                if (!_markersRead) (_markers, _markersRead) = (ProjectMarkers.Find(cwd, Head?.Root), true);
                return _markers;
            }
        }
    }

    private readonly IGitSource _git = git;

    // ---- The prompt ----------------------------------------------------------------------------------------------

    /// <summary>
    /// The prompt for <paramref name="input"/>.Shell: LEFT, <see cref="RightSeparator"/>, RIGHT, <see cref="RightSeparator"/>,
    /// TRANSIENT. RIGHT is for zsh's RPROMPT and fish_right_prompt on a one-line prompt (bash and PowerShell get it inline);
    /// TRANSIENT is what the prompt shrinks to after Enter (empty when off). LEFT starts with a newline for the empty line
    /// before a prompt, which the shells print outside the prompt so its marks stay on its first line.
    /// </summary>
    public string Prompt(PromptInput input, PromptSettings s)
    {
        var folder = new Folder(this, input.Cwd, input.PathVar, input.Now.ToUniversalTime(), input.Facts);
        var all = Collect(s.Segments, s.Spec, (name, spec, _) => PromptSegment(name, spec, input, folder, s), s.Preset, statusline: false);
        var left = all.Where(x => x.Align == SegmentAlign.Left).ToList();
        var right = all.Where(x => x.Align == SegmentAlign.Right).ToList();
        var line = new AnsiLine(input.Shell);
        if (s.BlankLine && !input.First) line.NewLine();
        if (s.Title.Length > 0 && input.Cwd.Length > 0) line.Raw("\e]2;" + Title(s.Title, input.Cwd) + "\e\\");
        if (s.Lead.Length > 0) line.Style(s.LeadColor).Text(s.Lead).Reset().Text(" ");
        PromptRender.Segments(line, left, s.Preset, s.Caps, s.NerdGlyphs);
        var r = new AnsiLine(input.Shell);
        PromptRender.Joined(r, right, PromptRender.Dot);
        r.Reset();
        string rightPart = PlaceRight(line, r, right.Count > 0, input, s);
        Marker(line, input, s);
        string transient = "";
        if (s.Transient)
        {
            var t = new AnsiLine(input.Shell);
            Marker(t, input, s);
            transient = t.ToString();
        }
        return line.ToString() + RightSeparator + rightPart + RightSeparator + transient;
    }

    /// <summary>
    /// The right-hand segments: at the end of the first line of a two-line prompt (when they fit), else separately for zsh
    /// and fish (returned) or after the left part for bash and PowerShell. Ends the first line.
    /// </summary>
    private static string PlaceRight(AnsiLine line, AnsiLine right, bool any, PromptInput input, PromptSettings s)
    {
        if (s.TwoLines)
        {
            int pad = input.Width - line.Width - right.Width - 1; // a column spare: wide glyphs a terminal measures differently mustn't wrap the line
            if (any && input.Width > 0 && pad >= 1) line.Spaces(pad).Append(right);
            line.NewLine();
            return "";
        }
        string separate = "";
        if (any && input.Shell is PromptShell.Zsh or PromptShell.Fish) separate = right.ToString();
        else if (any) line.Text(" ").Append(right);
        if (line.Width > 0) line.Text(" ");
        return separate;
    }

    /// <summary>"❯ ": dim after a command that worked, red after one that failed.</summary>
    private static void Marker(AnsiLine line, PromptInput input, PromptSettings s)
    {
        string marker = s.Marker ?? (s.NerdGlyphs ? "❯" : ">");
        line.Style(input.Exit != 0 ? s.MarkerErrorColor : s.MarkerColor).Text(marker).Reset().Text(" ");
    }

    /// <summary>The title with {folder} and {path} filled in, control characters left out.</summary>
    internal string Title(string template, string cwd)
    {
        string path = PromptPaths.Tilde(cwd, Home());
        string title = template.Replace("{folder}", PromptPaths.Folder(path), StringComparison.Ordinal).Replace("{path}", path, StringComparison.Ordinal);
        return new string(title.Where(c => !char.IsControl(c)).Take(200).ToArray());
    }

    private Segment? PromptSegment(string name, SegmentSpec spec, PromptInput input, Folder folder, PromptSettings s) => name switch
    {
        "exit" when input.Exit != 0 => Segment.Of(name, PromptRender.Red, true, Word(s.NerdGlyphs, "✘ ", "exit ") + input.Exit.ToString(CultureInfo.InvariantCulture)),
        "duration" when input.DurationMs is { } ms && ms >= s.DurationMinMs && ms >= 0 =>
            Segment.Of(name, PromptRender.White, true, Word(s.NerdGlyphs, "\uF43A ", "took ") + Duration(ms)),
        "exit" or "duration" => null,
        "time" => Segment.Of(name, PromptRender.Gray, true, input.Now.ToString("HH:mm", CultureInfo.InvariantCulture)),
        "elevated" => Elevated(input.Facts, s.NerdGlyphs),
        "session" => Session(input.Facts, s.NerdGlyphs),
        "shell" => ShellSegment(input, s.NerdGlyphs),
        _ => FolderSegment(name, spec, folder, s.NerdGlyphs, input.Width, s.Preset),
    };

    /// <summary>A range from package.json can be long ("^22.22.2 || >=24.15.0"): its start, with an ellipsis.</summary>
    internal static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>Milliseconds below a second ("820ms"), seconds to one decimal ("1.2s"), then "2m 3s" and "1h 2m".</summary>
    internal static string Duration(long ms) => ms switch
    {
        < 1000 => ms.ToString(CultureInfo.InvariantCulture) + "ms",
        < 60_000 => (ms / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "s",
        < 3_600_000 => $"{ms / 60_000}m {ms / 1000 % 60}s",
        _ => $"{ms / 3_600_000}h {ms / 60_000 % 60}m",
    };

    // ---- Folder segments (both) ----------------------------------------------------------------------------------

    private Segment? FolderSegment(string name, SegmentSpec spec, Folder f, bool nerd, int width, PromptPreset preset)
    {
        if (f.Cwd.Length == 0) return null;
        return name switch
        {
            "path" => PathSegment(spec, f, nerd, width, preset),
            "git" => f.Git is { } g ? GitSegment(g, f.Facts(spec.Git.ShowUpstreamIcon), f.Head!, spec.Git, nerd) : null,
            "diff" => Diff(f.Git),
            "dotnet" => Dotnet(f, spec, nerd),
            "node" => Node(f, spec, nerd),
            "az" => AzureProfile.Subscription(env) is { } sub ? Segment.Of(name, PromptRender.Blue, false, Word(nerd, "\U000F0805 ", "az ") + Clip(sub, 20)) : null,
            "angular" => AngularVersion.Resolve(f.Cwd, f.Head?.Root) is { } ng ? Segment.Of(name, PromptRender.Red, false, Word(nerd, "\uE753 ", "ng ") + ng) : null,
            "agents" => Agents(f, nerd),
            "aspire" => Aspire(f, nerd),
            _ => null,
        };
    }

    /// <summary>
    /// The folder, home as ~, in the segment's path style; chevrons: a cyan block with a yellow folder icon. With the
    /// context option, where the shell runs changes the icon and colour (<see cref="Where"/>).
    /// </summary>
    private Segment PathSegment(SegmentSpec spec, Folder f, bool nerd, int width, PromptPreset preset)
    {
        bool chevrons = preset == PromptPreset.Chevrons;
        var segment = new Segment("path", chevrons ? PromptRender.Cyan : PromptRender.BrightWhite, !chevrons, new List<SegmentRun>(2));
        var where = spec.Context && f.Shell is { } facts ? Where(facts) : null;
        if (where is { } w) AddContext(segment, w, nerd);
        else if (nerd && (spec.Icon ?? chevrons))
            segment.Runs.Add(new SegmentRun("\uF07C ", spec.IconColor ?? (chevrons ? PromptRender.Yellow : SegmentRun.SegmentColor)));
        segment.Runs.Add(new SegmentRun(PathText(spec, f.Cwd, width)));
        return segment;
    }

    /// <summary>The folder, home as ~, in the segment's path style.</summary>
    private string PathText(SegmentSpec spec, string cwd, int width)
    {
        string path = PromptPaths.Tilde(cwd, Home());
        return spec.PathStyle switch
        {
            PathStyle.Full => path,
            PathStyle.Folder => PromptPaths.Folder(path),
            PathStyle.Fit => width > 0 ? PromptPaths.Shorten(path, Math.Max(24, width / 3)) : path,
            _ => PromptPaths.ShortFolders(path, spec.MaxFolderLength),
        };
    }

    /// <summary>The context's colour on the block (or, elevated, on its icon) and its icon in front of the path.</summary>
    private static void AddContext(Segment segment, PathContext where, bool nerd)
    {
        if (where.Colours) (segment.Color, segment.Surface) = (where.Color, false);
        if (nerd) segment.Runs.Add(new SegmentRun(where.Icon, where.Colours ? SegmentRun.SegmentColor : where.Color));
        else if (!where.Colours) segment.Runs.Add(new SegmentRun(where.Plain, where.Color));
    }

    /// <summary>The path's context: its icon (and the text without Nerd Font glyphs), its colour, and whether the block takes it.</summary>
    internal readonly record struct PathContext(string Icon, string Plain, int Color, bool Colours);

    /// <summary>
    /// Where the shell runs, most important first: elevated (a red bolt, the block keeps its colour, since the git block
    /// after it can be red too), a dev container, a Codespace, ssh; null for none of these.
    /// </summary>
    internal static PathContext? Where(PromptFacts f)
    {
        if (f.Elevated) return new PathContext("\uF0E7 ", "# ", PromptRender.Red, false);
        if (f.Container) return new PathContext("\U000F03D7 ", "", PromptRender.Magenta, true);
        if (f.Codespaces) return new PathContext("\uF408 ", "", PromptRender.Magenta, true);
        if (f.Ssh) return new PathContext("\uF0AC ", "", PromptRender.Cyan, true);
        return null;
    }

    private static Segment? Diff(GitPromptInfo? d)
    {
        if (d is null || d.Added + d.Deleted == 0) return null;
        return new Segment("diff", PromptRender.BrightWhite, true,
        [
            new SegmentRun("+" + d.Added.ToString(CultureInfo.InvariantCulture), PromptRender.Green),
            new SegmentRun(" "),
            new SegmentRun("-" + d.Deleted.ToString(CultureInfo.InvariantCulture), PromptRender.Red),
        ]);
    }

    /// <summary>"󰪮 11.0.100 → net10 ⟳": the SDK, the target when it isn't the SDK's, and ⟳ when a restore is due.</summary>
    private Segment? Dotnet(Folder f, SegmentSpec spec, bool nerd)
    {
        if ((f.Markers & ProjectMarkers.Kinds.Dotnet) == 0 || DotnetSdk.Resolve(f.Cwd, f.PathVar, env) is not { } sdk) return null;
        string text = (nerd ? "\U000F0AAE " : ".NET ") + sdk.Version;
        if (sdk.Missing) return Segment.Of("dotnet", PromptRender.Red, false, text + " missing");
        string? root = f.Head?.Root;
        if (DotnetProject.Folder(f.Cwd, root) is { } project)
        {
            if (spec.ShowTarget && DotnetProject.Target(project, root, SdkMajor(sdk.Version)) is { } target) text += " → " + target;
            if (spec.ShowRestore && DotnetProject.NeedsRestore(project, root)) text += nerd ? RefreshNerd : RefreshPlain;
        }
        return Segment.Of("dotnet", PromptRender.Magenta, false, text);
    }

    /// <summary>"11.0.100" → 11; 0 when it doesn't start with a number.</summary>
    internal static int SdkMajor(string version)
    {
        int dot = version.IndexOf('.');
        string first = dot < 0 ? version : version[..dot];
        return int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int major) ? major : 0;
    }

    /// <summary>"󰎙 26.10.0 ⟳"; a version only asked for (no node on PATH) is dim, marked "wanted".</summary>
    private Segment? Node(Folder f, SegmentSpec spec, bool nerd)
    {
        if ((f.Markers & ProjectMarkers.Kinds.Node) == 0 || NodeVersion.Resolve(f.Cwd, f.PathVar, env) is not { } node) return null;
        string text = (nerd ? "\U000F0399 " : "node ") + (node.Wanted ? Clip(node.Version, 16) + " wanted" : node.Version);
        if (spec.ShowInstall && NodeInstall.Needed(f.Cwd, f.Head?.Root)) text += nerd ? RefreshNerd : RefreshPlain;
        return node.Wanted ? Segment.Of("node", PromptRender.Gray, true, text) : Segment.Of("node", PromptRender.Green, false, text);
    }

    /// <summary>"󱚩 2 · 3h ago": coding agent sessions started in the repository's root (outside one: the folder).</summary>
    private Segment? Agents(Folder f, bool nerd)
    {
        string folder = f.Head?.Root ?? f.Cwd;
        var count = (sessions ?? AgentSessionCount.For(env)).In(folder);
        if (count.Sessions == 0) return null;
        string text = (nerd ? "\U000F06A9 " : "agents ") + count.Sessions.ToString(CultureInfo.InvariantCulture)
            + " · " + AgentSessionCount.Ago(f.UtcNow - count.LatestUtc);
        return Segment.Of("agents", PromptRender.Cyan, true, text);
    }

    /// <summary>"\uF0E7 root" (Windows: "admin"), a red block, when the shell runs elevated.</summary>
    private static Segment? Elevated(PromptFacts f, bool nerd)
    {
        if (!f.Elevated) return null;
        return Segment.Of("elevated", PromptRender.Red, false, Word(nerd, "\uF0E7 ", "") + (f.Os == "windows" ? "admin" : "root"));
    }

    /// <summary>"\uF007 erik@build-01", only over ssh, in a container or a Codespace.</summary>
    private static Segment? Session(PromptFacts f, bool nerd)
    {
        if (!(f.Ssh || f.Container || f.Codespaces) || f.User is not { Length: > 0 } user) return null;
        string at = f.Host is { Length: > 0 } host ? user + "@" + host : user;
        return Segment.Of("session", PromptRender.Cyan, false, Word(nerd, "\uF007 ", "") + at);
    }

    /// <summary>The system's icon (or its name without Nerd Font glyphs) and the shell: "\uF303 zsh", "arch zsh".</summary>
    private static Segment? ShellSegment(PromptInput input, bool nerd)
    {
        if (input.Shell == PromptShell.None) return null;
        string os = input.Facts.Os ?? "";
        string icon = os + " ";
        if (nerd) icon = PromptFacts.OsIcon(os) + " ";
        else if (os.Length == 0) icon = "";
        return Segment.Of("shell", PromptRender.White, true, icon + input.Shell.ToString().ToLowerInvariant());
    }

    /// <summary>"\uF1B3 Shop.AppHost · running": the repository's Aspire AppHost, and whether it runs.</summary>
    private Segment? Aspire(Folder f, bool nerd)
    {
        if (f.Head?.Root is not { } root || (aspire ?? AspireAppHost.Shared).In(root) is not { } app) return null;
        string text = Word(nerd, "\uF1B3 ", "") + app.Name + (app.Running ? " · running" : "");
        return Segment.Of("aspire", app.Running ? PromptRender.Green : PromptRender.Magenta, false, text);
    }

    private string? Home() => env("HOME") is { Length: > 0 } h ? h : env("USERPROFILE");

    // ---- Shared --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The listed segments that have something to show, with their style, side and colour: the segment's options, else the
    /// preset's choice. A colour on a surface block makes it a solid block of that colour.
    /// </summary>
    private static List<Segment> Collect(IReadOnlyList<string> names, Func<string, SegmentSpec> specOf,
        Func<string, SegmentSpec, SegmentStyle, Segment?> make, PromptPreset preset, bool statusline)
    {
        var list = new List<Segment>(names.Count);
        foreach (string name in names)
        {
            var spec = specOf(name);
            var style = spec.Style ?? DefaultStyle(name, preset, statusline);
            if (make(name, spec, style) is not { } segment) continue;
            segment.Style = style;
            segment.Align = statusline ? SegmentAlign.Left : spec.Align ?? DefaultAlign(name);
            if (spec.Color is { } color)
            {
                segment.Color = color;
                if (style == SegmentStyle.Block) segment.Surface = false;
            }
            list.Add(segment);
        }
        return list;
    }

    private static SegmentAlign DefaultAlign(string name) => name is "exit" or "time" ? SegmentAlign.Right : SegmentAlign.Left;

    /// <summary>Exit and time are plain text (on the right); the status line's weekly and limits plain, the cache a pill (full: weekly too).</summary>
    private static SegmentStyle DefaultStyle(string name, PromptPreset preset, bool statusline) => (statusline, name) switch
    {
        (false, "exit" or "time") => SegmentStyle.Plain,
        (true, "weekly") when preset == PromptPreset.Full => SegmentStyle.Pill,
        (true, "weekly" or "limits") => SegmentStyle.Plain,
        (true, "cache") => SegmentStyle.Pill,
        _ => SegmentStyle.Block,
    };
}
