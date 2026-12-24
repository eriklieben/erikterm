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
        var look = new PromptLook(s.Preset, s.Caps, s.NerdGlyphs, Soft: s.Fill == BlockFill.Soft && input.Facts.Erikterm);
        var line = new AnsiLine(input.Shell);
        bool gap = s.BlankLine && !input.First;
        if (gap && !(s.BlankLineAfterOutput && input.Facts.Erikterm)) line.NewLine();
        if (s.Title.Length > 0 && input.Cwd.Length > 0) line.Raw("\e]2;" + Title(s.Title, input.Cwd) + "\e\\");
        if (gap && s.BlankLineAfterOutput && input.Facts.Erikterm) line.Raw(GapSequence);
        string rightPart = s.TwoLines ? Lines(line, left, right, look, input, s) : OneLine(line, left, right, look, input, s);
        Marker(line, s, input.Exit != 0);
        string transient = "";
        if (s.Transient)
        {
            // What stays in the scrollback: neutral. The colour says how the command before this one ended, and it would
            // sit beside the command typed here; the terminal marks the failed command itself.
            var t = new AnsiLine(input.Shell);
            Marker(t, s, failed: false);
            transient = t.ToString();
        }
        return line.ToString() + RightSeparator + rightPart + RightSeparator + transient;
    }

    /// <summary>
    /// erikterm's own: an empty line here, but only when the command before printed something (and once, however often the
    /// prompt is drawn again). Commands without output then stack up without gaps. Other terminals ignore it, so it is
    /// only sent to erikterm (<see cref="PromptFacts.Erikterm"/>); elsewhere the empty line is a plain newline.
    /// </summary>
    internal const string GapSequence = "\e]7502;gap\e\\";

    /// <summary>The frame's connector before the first row, the rows after it, and the input line.</summary>
    private const string FrameTop = "╭─", FrameRow = "│ ", FrameBottom = "╰─";

    /// <summary>
    /// The segments on rows of their own, the input below. The left-hand blocks break between blocks when the terminal is
    /// narrower than the row (<see cref="PromptRender.Rows"/>); the right-hand segments end the first row, as many of them
    /// as fit beside it (<see cref="FitRight"/>).
    /// </summary>
    private static string Lines(AnsiLine line, List<Segment> left, List<Segment> right, PromptLook look, PromptInput input, PromptSettings s)
    {
        int lead = (s.Frame ? 2 : 0) + (s.Lead.Length > 0 ? PromptRender.Columns(s.Lead) + 1 : 0);
        // A column spare: wide glyphs a terminal measures differently mustn't wrap the line.
        int width = input.Width > 0 ? Math.Max(8, input.Width - 1 - lead) : 0;
        var rows = PromptRender.Rows(left, look, width);
        for (int i = 0; i < rows.Count; i++)
        {
            if (s.Frame) line.Style(PromptRender.Gray).Text(i == 0 ? FrameTop : FrameRow).Reset();
            if (i == 0 && s.Lead.Length > 0) line.Style(s.LeadColor).Text(s.Lead).Reset().Text(" ");
            else if (s.Lead.Length > 0) line.Spaces(PromptRender.Columns(s.Lead) + 1);
            PromptRender.Segments(line, rows[i], look);
            if (i == 0) PlaceRight(line, right, input.Width, s.Filler);
            line.NewLine();
        }
        if (s.Frame) line.Style(PromptRender.Gray).Text(FrameBottom).Reset();
        return "";
    }

    /// <summary>
    /// The right-hand segments at the end of the row drawn so far, a gap of at least two columns before them. Without a
    /// known width they follow the row directly.
    /// </summary>
    private static void PlaceRight(AnsiLine line, List<Segment> right, int width, string filler)
    {
        if (right.Count == 0) return;
        if (width <= 0)
        {
            var all = new AnsiLine(line.Shell);
            PromptRender.Joined(all, right, PromptRender.Dot);
            if (line.Width > 0) line.Reset().Text("  ");
            line.Append(all.Reset());
            return;
        }
        int room = width - 1 - line.Width - 2;
        var shown = FitRight(right, room);
        if (shown.Count == 0) return;
        var r = new AnsiLine(line.Shell);
        PromptRender.Joined(r, shown, PromptRender.Dot);
        r.Reset();
        int pad = width - 1 - line.Width - r.Width;
        line.Reset();
        if (filler.Length > 0 && pad > 4) line.Text(" ").Style(PromptRender.Gray).Text(string.Concat(Enumerable.Repeat(filler, pad - 2))).Reset().Text(" ");
        else line.Spaces(pad);
        line.Append(r);
    }

    /// <summary>
    /// The right-hand segments that fit in <paramref name="room"/> columns. Too many: starting from the lowest
    /// <see cref="Segment.Keep"/>, a segment takes its short form; one that has none goes, after the short forms of the
    /// ones that matter less than it.
    /// </summary>
    internal static List<Segment> FitRight(List<Segment> right, int room)
    {
        var shown = new List<Segment>(right);
        bool Fits() => shown.Count == 0 || JoinedWidth(shown) <= room;
        foreach (var s in right.OrderBy(x => x.Keep))
        {
            if (Fits()) break;
            if (s.Short is { } brief)
            {
                (s.Runs, s.Short) = (brief, null);
                continue;
            }
            foreach (var lower in shown.Where(x => x.Keep < s.Keep).ToList())
            {
                if (Fits()) break;
                shown.Remove(lower);
            }
            if (!Fits()) shown.Remove(s);
        }
        while (!Fits()) shown.Remove(shown.MinBy(x => x.Keep)!); // only short forms are left
        return shown;
    }

    private static int JoinedWidth(List<Segment> segments)
    {
        var line = new AnsiLine(PromptShell.None);
        PromptRender.Joined(line, segments, PromptRender.Dot);
        return line.Width;
    }

    /// <summary>
    /// One line with the input: the right-hand segments separately for zsh and fish (returned, for RPROMPT and
    /// fish_right_prompt), or after the left part for bash and PowerShell.
    /// </summary>
    private static string OneLine(AnsiLine line, List<Segment> left, List<Segment> right, PromptLook look, PromptInput input, PromptSettings s)
    {
        if (s.Lead.Length > 0) line.Style(s.LeadColor).Text(s.Lead).Reset().Text(" ");
        PromptRender.Segments(line, left, look);
        var r = new AnsiLine(input.Shell);
        PromptRender.Joined(r, right, PromptRender.Dot);
        r.Reset();
        string separate = "";
        if (right.Count > 0 && input.Shell is PromptShell.Zsh or PromptShell.Fish) separate = r.ToString();
        else if (right.Count > 0) line.Text(" ").Append(r);
        if (line.Width > 0) line.Text(" ");
        return separate;
    }

    /// <summary>"❯ ": dim, or red after a command that failed.</summary>
    private static void Marker(AnsiLine line, PromptSettings s, bool failed)
    {
        string marker = s.Marker ?? (s.NerdGlyphs ? "❯" : ">");
        line.Style(failed ? s.MarkerErrorColor : s.MarkerColor).Text(marker).Reset().Text(" ");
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
        "exit" when input.Exit != 0 => Kept(90, Segment.Of(name, PromptRender.Red, true, Word(s.NerdGlyphs, "✘ ", "exit ") + input.Exit.ToString(CultureInfo.InvariantCulture))),
        "duration" when input.DurationMs is { } ms && ms >= s.DurationMinMs && ms >= 0 =>
            Kept(80, Segment.Of(name, PromptRender.White, true, Word(s.NerdGlyphs, "\uF43A ", "took "), Duration(ms))),
        "exit" or "duration" => null,
        "time" => Kept(10, Segment.Of(name, PromptRender.Gray, true, input.Now.ToString("HH:mm", CultureInfo.InvariantCulture))),
        "elevated" => Elevated(input.Facts, s.NerdGlyphs),
        "session" => Session(input.Facts, s.NerdGlyphs),
        "shell" => ShellSegment(input, s.NerdGlyphs),
        _ => FolderSegment(name, spec, folder, s.NerdGlyphs, input.Width, s.Preset),
    };

    /// <summary><paramref name="segment"/> with its place in the order in which a crowded right side gives way (<see cref="Segment.Keep"/>).</summary>
    private static Segment Kept(int keep, Segment segment)
    {
        segment.Keep = keep;
        return segment;
    }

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
            "az" => AzureProfile.Subscription(env) is { } sub ? Kept(20, Segment.Of(name, PromptRender.Blue, false, Word(nerd, "\U000F0805 ", "az "), Clip(sub, 20))) : null,
            "angular" => AngularVersion.Resolve(f.Cwd, f.Head?.Root) is { } ng ? Kept(30, Segment.Of(name, PromptRender.Red, false, Word(nerd, "\uE753 ", "ng "), ng)) : null,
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
        var segment = new Segment("path", chevrons ? PromptRender.Cyan : PromptRender.BrightWhite, !chevrons, new List<SegmentRun>(4));
        var where = spec.Context && f.Shell is { } facts ? Where(facts) : null;
        if (where is { } w) AddContext(segment, w, nerd);
        else if (nerd && (spec.Icon ?? chevrons))
            segment.Runs.Add(new SegmentRun("\uF07C ", spec.IconColor ?? (chevrons ? PromptRender.Yellow : SegmentRun.SegmentColor)) { Lead = true });
        var icons = segment.Runs.ToList();
        int below = DepthBelow(f.Head?.Root, f.Cwd);
        string shown = PathText(spec, f.Cwd, width);
        segment.Runs.AddRange(PathRuns(shown, below));
        // Wider than the terminal by itself: folders after the first are left out, the last one stays.
        segment.Narrow = room => [.. icons, .. PathRuns(PromptPaths.Shorten(shown, Math.Max(4, room - icons.Sum(x => PromptRender.Columns(x.Text)))), below)];
        return segment;
    }

    /// <summary>How many folders <paramref name="cwd"/> is below <paramref name="root"/> (0: it is the root); -1 when it isn't under it.</summary>
    internal static int DepthBelow(string? root, string cwd)
    {
        if (root is null) return -1;
        string r = root.TrimEnd('/', '\\'), c = cwd.TrimEnd('/', '\\');
        if (PromptPaths.SamePath(r, c)) return 0;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (c.Length <= r.Length || !c.StartsWith(r, comparison) || c[r.Length] is not ('/' or '\\')) return -1;
        return c[(r.Length + 1)..].Split('/', '\\').Length;
    }

    /// <summary>
    /// The path as runs: the last folder and the repository's folder (<paramref name="below"/> folders up from the last;
    /// -1 outside a repository) stand out, the folders around them stay dim. A folder left out ("…", "..") never stands out.
    /// </summary>
    internal static List<SegmentRun> PathRuns(string shown, int below)
    {
        char sep = shown.Contains('\\') && !shown.Contains('/') ? '\\' : '/';
        var parts = shown.Split(sep);
        int last = parts.Length - 1;
        while (last > 0 && parts[last].Length == 0) last--; // "/" and a trailing separator
        int root = below >= 0 ? last - below : -1;
        var runs = new List<SegmentRun>(4);
        var dim = new System.Text.StringBuilder(shown.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) dim.Append(sep);
            bool strong = (i == last || i == root) && parts[i] is not ("" or "…" or "..");
            if (!strong)
            {
                dim.Append(parts[i]);
                continue;
            }
            if (dim.Length > 0) runs.Add(new SegmentRun(dim.ToString()));
            dim.Clear();
            runs.Add(new SegmentRun(parts[i]) { Strong = true });
        }
        if (dim.Length > 0) runs.Add(new SegmentRun(dim.ToString()));
        return runs;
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
        if (nerd) segment.Runs.Add(new SegmentRun(where.Icon, where.Colours ? SegmentRun.SegmentColor : where.Color) { Lead = true });
        else if (!where.Colours) segment.Runs.Add(new SegmentRun(where.Plain, where.Color) { Lead = true });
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
        string lead = nerd ? "\U000F0AAE " : ".NET ", text = sdk.Version;
        if (sdk.Missing)
        {
            var missing = Segment.Of("dotnet", PromptRender.Red, false, lead, text);
            missing.Runs.Add(new SegmentRun(" missing", PromptRender.Red));
            return Kept(85, missing);
        }
        string? root = f.Head?.Root;
        bool restore = false;
        if (DotnetProject.Folder(f.Cwd, root) is { } project)
        {
            if (spec.ShowTarget && DotnetProject.Target(project, root, SdkMajor(sdk.Version)) is { } target) text += " → " + target;
            restore = spec.ShowRestore && DotnetProject.NeedsRestore(project, root);
        }
        return Versioned("dotnet", PromptRender.Magenta, false, lead, text, restore, nerd);
    }

    /// <summary>
    /// A version segment, with ⟳ when its packages need a restore or an install. Then its short form is the icon and ⟳:
    /// what there is to do stays on a crowded right side when the version itself has to go.
    /// </summary>
    private static Segment Versioned(string name, int color, bool surface, string lead, string text, bool refresh, bool nerd)
    {
        string mark = nerd ? RefreshNerd : RefreshPlain;
        var segment = Kept(40, Segment.Of(name, color, surface, lead, refresh ? text + mark : text));
        if (refresh) segment.Short = [new SegmentRun(lead.TrimEnd()) { Lead = true }, new SegmentRun(mark)];
        return segment;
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
        string lead = nerd ? "\U000F0399 " : "node ";
        string text = node.Wanted ? Clip(node.Version, 16) + " wanted" : node.Version;
        bool install = spec.ShowInstall && NodeInstall.Needed(f.Cwd, f.Head?.Root);
        return node.Wanted ? Versioned("node", PromptRender.Gray, true, lead, text, install, nerd) : Versioned("node", PromptRender.Green, false, lead, text, install, nerd);
    }

    /// <summary>"󱚩 2 · 3h ago": coding agent sessions started in the repository's root (outside one: the folder).</summary>
    private Segment? Agents(Folder f, bool nerd)
    {
        string folder = f.Head?.Root ?? f.Cwd;
        var count = (sessions ?? AgentSessionCount.For(env)).In(folder);
        if (count.Sessions == 0) return null;
        string text = count.Sessions.ToString(CultureInfo.InvariantCulture) + " · " + AgentSessionCount.Ago(f.UtcNow - count.LatestUtc);
        return Kept(50, Segment.Of("agents", PromptRender.Cyan, true, nerd ? "\U000F06A9 " : "agents ", text));
    }

    /// <summary>"\uF0E7 root" (Windows: "admin"), a red block, when the shell runs elevated.</summary>
    private static Segment? Elevated(PromptFacts f, bool nerd)
    {
        if (!f.Elevated) return null;
        return Kept(95, Segment.Of("elevated", PromptRender.Red, false, Word(nerd, "\uF0E7 ", ""), f.Os == "windows" ? "admin" : "root"));
    }

    /// <summary>"\uF007 erik@build-01", only over ssh, in a container or a Codespace.</summary>
    private static Segment? Session(PromptFacts f, bool nerd)
    {
        if (!(f.Ssh || f.Container || f.Codespaces) || f.User is not { Length: > 0 } user) return null;
        string at = f.Host is { Length: > 0 } host ? user + "@" + host : user;
        return Kept(70, Segment.Of("session", PromptRender.Cyan, false, Word(nerd, "\uF007 ", ""), at));
    }

    /// <summary>The system's icon (or its name without Nerd Font glyphs) and the shell: "\uF303 zsh", "arch zsh".</summary>
    private static Segment? ShellSegment(PromptInput input, bool nerd)
    {
        if (input.Shell == PromptShell.None) return null;
        string os = input.Facts.Os ?? "";
        string icon = os + " ";
        if (nerd) icon = PromptFacts.OsIcon(os) + " ";
        else if (os.Length == 0) icon = "";
        return Kept(5, Segment.Of("shell", PromptRender.White, true, icon, input.Shell.ToString().ToLowerInvariant()));
    }

    /// <summary>"\uF1B3 Shop.AppHost · running": the repository's Aspire AppHost, and whether it runs.</summary>
    private Segment? Aspire(Folder f, bool nerd)
    {
        if (f.Head?.Root is not { } root || (aspire ?? AspireAppHost.Shared).In(root) is not { } app) return null;
        string text = app.Name + (app.Running ? " · running" : "");
        return Kept(45, Segment.Of("aspire", app.Running ? PromptRender.Green : PromptRender.Magenta, false, Word(nerd, "\uF1B3 ", ""), text));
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
            var align = statusline ? SegmentAlign.Left : spec.Align ?? DefaultAlign(name);
            var style = spec.Style ?? DefaultStyle(name, preset, statusline, align);
            if (make(name, spec, style) is not { } segment) continue;
            segment.Style = style;
            segment.Align = align;
            if (spec.Color is { } color)
            {
                segment.Color = color;
                if (style == SegmentStyle.Block) segment.Surface = false;
            }
            list.Add(segment);
        }
        return list;
    }

    /// <summary>
    /// The folder and git on the left; what describes the surroundings and rarely changes (the last command's duration and
    /// exit status, the time, Azure, versions, agents, the shell) on the right.
    /// </summary>
    internal static SegmentAlign DefaultAlign(string name) =>
        name is "path" or "git" or "diff" or "elevated" or "session" ? SegmentAlign.Left : SegmentAlign.Right;

    /// <summary>
    /// The prompt: exit and time are plain text; the other right-hand segments are quiet (the icon in colour, the text
    /// dim), and blocks when they are put on the left. The status line's weekly and limits are plain, the cache a pill
    /// (full: weekly too).
    /// </summary>
    private static SegmentStyle DefaultStyle(string name, PromptPreset preset, bool statusline, SegmentAlign align) => (statusline, name) switch
    {
        (false, "exit" or "time") => SegmentStyle.Plain,
        (false, _) when align == SegmentAlign.Right => SegmentStyle.Quiet,
        (true, "weekly") when preset == PromptPreset.Full => SegmentStyle.Pill,
        (true, "weekly" or "limits") => SegmentStyle.Plain,
        (true, "cache") => SegmentStyle.Pill,
        _ => SegmentStyle.Block,
    };
}
