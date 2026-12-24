using System.Globalization;
using System.Text;
using ErikTerm.Config;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Session;

/// <summary>
/// What one pane of a layout runs: a command line (<see cref="Line"/>), which goes through the platform's shell like a
/// worktree setup command (<c>sh -c</c>; <c>cmd /c</c> on Windows), or an argv (<see cref="Argv"/>) started as is.
/// Exactly one of them is set.
/// </summary>
internal sealed class LayoutCommand
{
    public string? Line { get; private init; }
    public IReadOnlyList<string>? Argv { get; private init; }

    public static LayoutCommand FromLine(string line) => new() { Line = line };
    public static LayoutCommand FromArgv(IEnumerable<string> argv) => new() { Argv = [.. argv] };

    /// <summary>How the palette and messages show it.</summary>
    public string Display => Line ?? string.Join(' ', Argv!.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));

    /// <summary>The pane's process; null when an argv can't be started safely (control characters, too long).</summary>
    public string[]? ToArgv(bool windows)
    {
        if (Line is { } line) return RestoreLaunch.IsSafeArgument(line) ? WorktreeLauncher.SetupArgv(line, windows) : null;
        return RestoreLaunch.IsSafe(Argv) ? [.. Argv!] : null;
    }
}

/// <summary>
/// A saved tab arrangement (Open Layout…, <c>erikterm --layout NAME</c>): the split tree as session.json keeps it
/// (<see cref="SessionNode"/>, so <see cref="SessionLayout"/> rebuilds it), each pane's folder in its
/// <see cref="SessionPane.Cwd"/> (relative to the project when <see cref="Relative"/>), and what each pane runs.
/// </summary>
internal sealed class ProjectLayout
{
    /// <summary>The file's name without .toml.</summary>
    public string Name { get; set; } = "";
    /// <summary>The tab's name; null for automatic titles.</summary>
    public string? Title { get; set; }
    /// <summary>The tab's color (a scheme color name or #rrggbb); null for none.</summary>
    public string? Color { get; set; }
    /// <summary>The project folder it was saved in, as written ("~/src/web"); relative folders fall back to it.</summary>
    public string? Root { get; set; }
    /// <summary>Folders are relative to the project the layout is opened from (any clone), else to <see cref="Root"/>.</summary>
    public bool Relative { get; set; }
    public SessionNode Tree { get; set; } = new() { Pane = new SessionPane() };
    /// <summary>What each leaf runs, by its <see cref="SessionPane"/>; a leaf without one is a shell.</summary>
    public Dictionary<SessionPane, LayoutCommand> Commands { get; } = new(ReferenceEqualityComparer.Instance);

    public int PaneCount => SessionLayout.CountLeaves(Tree);

    public LayoutCommand? CommandOf(SessionPane pane) => Commands.GetValueOrDefault(pane);
}

/// <summary>A layout file read back: the layout (null when it can't be used) and what was wrong with it.</summary>
internal sealed record LayoutLoad(ProjectLayout? Layout, IReadOnlyList<string> Problems, string Path);

/// <summary>
/// The layout file, <c>layouts/NAME.toml</c> next to erikterm.toml: a <c>[layout]</c> table that is either a pane
/// (<c>cwd</c>, <c>command</c>) or a split (<c>split</c>, <c>ratio</c>, <c>[layout.first]</c>, <c>[layout.second]</c>),
/// the same tree session.json keeps, plus <c>relative</c>, <c>root</c>, <c>title</c> and <c>color</c> at the top.
/// </summary>
internal static class LayoutToml
{
    private const string LayoutKey = "layout", SplitKey = "split", RatioKey = "ratio", FirstKey = "first", SecondKey = "second";
    private const string CwdKey = "cwd", CommandKey = "command", ProfileKey = "profile";
    private const string Horizontal = "horizontal", Vertical = "vertical";
    private const int MaxDepth = 24;

    private static readonly string[] TopKeys = ["relative", "root", "title", "color", LayoutKey];

    // ---- Writing ---------------------------------------------------------------------------------------------

    /// <summary>The file for <paramref name="layout"/>, with a short explanation on top for whoever edits it.</summary>
    public static string Write(ProjectLayout layout)
    {
        var sb = new StringBuilder();
        sb.Append("# erikterm layout \"").Append(layout.Name).Append("\": Open Layout… in the palette, or erikterm --layout ")
            .Append(layout.Name.Contains(' ') ? "\"" + layout.Name + "\"" : layout.Name).Append('\n');
        sb.Append("# Each pane has a folder (cwd) and what it runs (command); a pane without a command is a shell.\n");
        sb.Append("# command = \"npm run dev\" runs through the shell (sh -c; cmd /c on Windows); [\"nvim\", \"x.md\"] runs as is.\n");
        sb.Append("# profile = \"WSL: Ubuntu\" starts the pane with that profile (its shell, folder, variables and colors).\n");
        sb.Append("# A coding agent starts fresh: to resume one, give its resume command (e.g. \"claude --resume <id>\").\n");
        sb.Append("# split = \"horizontal\" puts first and second side by side, \"vertical\" stacks them; ratio is first's share.\n\n");
        if (layout.Relative)
            sb.Append("relative = true  # folders are relative to the project you open it from (outside a git repository: root)\n");
        if (layout.Root is { Length: > 0 } root) sb.Append("root = ").Append(TomlEditor.Literal(root)).Append('\n');
        if (layout.Title is { Length: > 0 } title) sb.Append("title = ").Append(TomlEditor.Literal(title)).Append('\n');
        if (layout.Color is { Length: > 0 } color) sb.Append("color = ").Append(TomlEditor.Literal(color)).Append('\n');
        WriteNode(sb, layout, layout.Tree, LayoutKey);
        return sb.ToString();
    }

    private static void WriteNode(StringBuilder sb, ProjectLayout layout, SessionNode node, string path)
    {
        sb.Append('\n').Append('[').Append(path).Append("]\n");
        if (node.IsSplit)
        {
            sb.Append("split = ").Append(TomlEditor.Literal(SessionLayout.AxisOf(node) == SplitAxis.Vertical ? Vertical : Horizontal)).Append('\n');
            sb.Append("ratio = ").Append(TomlEditor.Literal(Math.Round(node.Ratio ?? 0.5, 4))).Append('\n');
            WriteNode(sb, layout, node.First!, path + "." + FirstKey);
            WriteNode(sb, layout, node.Second!, path + "." + SecondKey);
            return;
        }
        var pane = node.Pane ?? new SessionPane();
        if (pane.Cwd is { Length: > 0 } cwd) sb.Append("cwd = ").Append(TomlEditor.Literal(cwd)).Append('\n');
        if (pane.Profile is { Length: > 0 } profile) sb.Append("profile = ").Append(TomlEditor.Literal(profile)).Append('\n');
        if (layout.CommandOf(pane) is { } command)
        {
            sb.Append("command = ");
            sb.Append(command.Line is { } line ? TomlEditor.Literal(line) : TomlEditor.Literal(command.Argv!));
            sb.Append('\n');
        }
    }

    // ---- Reading ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a layout file. Problems are "line N: …" messages; the layout is null when any of them makes it unusable
    /// (a syntax error, no [layout], a split without both halves, a value of the wrong kind). Unknown keys are only reported.
    /// </summary>
    public static (ProjectLayout? Layout, List<string> Problems) Parse(string text, string name)
    {
        var problems = new List<string>();
        TomlTable doc;
        try
        {
            doc = Toml.Parse(text);
        }
        catch (TomlException ex)
        {
            problems.Add(ex.Message);
            return (null, problems);
        }

        var reader = new Reader(problems);
        var layout = new ProjectLayout { Name = name };
        foreach (string key in doc.Keys.Where(k => !TopKeys.Contains(k)))
            reader.Warn(doc.LineOf(key), $"unknown key '{key}'");
        layout.Relative = reader.Bool(doc, "relative") ?? false;
        layout.Root = reader.String(doc, "root");
        layout.Title = reader.String(doc, "title");
        layout.Color = reader.String(doc, "color");
        if (layout.Color is { } c && !TabColors.TryNormalize(c, out _)) { reader.Warn(doc.LineOf("color"), $"'{c}' isn't a tab color"); layout.Color = null; }

        if (!doc.TryGet(LayoutKey, out var value, out int line) || value is not TomlTable table)
        {
            reader.Fail(line, doc.TryGet(LayoutKey, out _, out _) ? "layout must be a table ([layout])" : "no [layout] table: nothing to open");
            return (null, problems);
        }
        int panes = 0;
        var tree = reader.Node(table, LayoutKey, line, layout, 0, ref panes);
        if (reader.Failed || tree is null) return (null, problems);
        layout.Tree = tree;
        return (layout, problems);
    }

    private sealed class Reader(List<string> problems)
    {
        public bool Failed { get; private set; }

        public void Warn(int line, string message) => problems.Add(line > 0 ? $"line {line}: {message}" : message);

        public void Fail(int line, string message)
        {
            Warn(line, message);
            Failed = true;
        }

        public string? String(TomlTable t, string key, string? path = null)
        {
            if (!t.TryGet(key, out var v, out int line)) return null;
            if (v is string s && RestoreLaunch.IsSafeArgument(s)) return s;
            Fail(line, $"{Qualified(path, key)} must be a string{(v is string ? " without control characters" : "")}");
            return null;
        }

        public bool? Bool(TomlTable t, string key)
        {
            if (!t.TryGet(key, out var v, out int line)) return null;
            if (v is bool b) return b;
            Fail(line, $"{key} must be true or false");
            return null;
        }

        private static string Qualified(string? path, string key) => path is null ? key : path + "." + key;

        public SessionNode? Node(TomlTable t, string path, int line, ProjectLayout layout, int depth, ref int panes)
        {
            if (depth > MaxDepth) { Fail(line, $"{path}: splits nested more than {MaxDepth} deep"); return null; }
            if (t.TryGet(FirstKey, out _, out _) || t.TryGet(SecondKey, out _, out _) || t.TryGet(SplitKey, out _, out _))
                return Split(t, path, line, layout, depth, ref panes);
            return Pane(t, path, line, layout, ref panes);
        }

        private SessionNode? Split(TomlTable t, string path, int line, ProjectLayout layout, int depth, ref int panes)
        {
            foreach (string key in t.Keys.Where(k => k is not (SplitKey or RatioKey or FirstKey or SecondKey)))
                Warn(t.LineOf(key), $"{path}: '{key}' is ignored on a split");
            string axis = Axis(t, path);
            double ratio = Ratio(t, path);
            bool hasFirst = t.TryGet(FirstKey, out var first, out int firstLine);
            bool hasSecond = t.TryGet(SecondKey, out var second, out int secondLine);
            if (!hasFirst || first is not TomlTable firstTable || !hasSecond || second is not TomlTable secondTable)
            {
                Fail(line, $"{path}: a split needs both [{path}.{FirstKey}] and [{path}.{SecondKey}]");
                return null;
            }
            var a = Node(firstTable, path + "." + FirstKey, firstLine, layout, depth + 1, ref panes);
            var b = Node(secondTable, path + "." + SecondKey, secondLine, layout, depth + 1, ref panes);
            return a is null || b is null ? null : new SessionNode { Axis = axis, Ratio = ratio, First = a, Second = b };
        }

        /// <summary>A split's axis: "horizontal" (the default) or "vertical"; anything else fails.</summary>
        private string Axis(TomlTable t, string path)
        {
            if (!t.TryGet(SplitKey, out var s, out int sLine)) return Horizontal;
            if (s is string text && (text.Equals(Horizontal, StringComparison.OrdinalIgnoreCase) || text.Equals(Vertical, StringComparison.OrdinalIgnoreCase)))
                return text.ToLowerInvariant();
            Fail(sLine, $"{path}.split must be \"horizontal\" (side by side) or \"vertical\" (stacked)");
            return Horizontal;
        }

        /// <summary>A split's ratio: the first part's share, between 0 and 1 (0.5 when it isn't given); anything else fails.</summary>
        private double Ratio(TomlTable t, string path)
        {
            if (!t.TryGet(RatioKey, out var r, out int rLine)) return 0.5;
            double? number = r switch { double d => d, long l => l, _ => null };
            if (number is { } n && double.IsFinite(n) && n > 0 && n < 1) return n;
            Fail(rLine, $"{path}.ratio must be a number between 0 and 1 (the first part's share)");
            return 0.5;
        }

        private SessionNode? Pane(TomlTable t, string path, int line, ProjectLayout layout, ref int panes)
        {
            if (++panes > SessionLayout.MaxPanesPerTab)
            {
                if (panes == SessionLayout.MaxPanesPerTab + 1) Fail(line, $"more than {SessionLayout.MaxPanesPerTab} panes");
                return null;
            }
            foreach (string key in t.Keys.Where(k => k is not (CwdKey or CommandKey or ProfileKey)))
                Warn(t.LineOf(key), $"{path}: unknown key '{key}' (a pane has cwd, command and profile)");
            var pane = new SessionPane { Cwd = String(t, CwdKey, path), Profile = String(t, ProfileKey, path) is { } p && p.Trim().Length > 0 ? p.Trim() : null };
            if (t.TryGet(CommandKey, out var c, out int cLine) && Command(c, path, cLine) is { } command) layout.Commands[pane] = command;
            return new SessionNode { Pane = pane };
        }

        private LayoutCommand? Command(object value, string path, int line)
        {
            switch (value)
            {
                case string s when s.Trim().Length == 0:
                    return null; // command = "": a shell
                case string s when RestoreLaunch.IsSafeArgument(s):
                    return LayoutCommand.FromLine(s.Trim());
                case List<object> list when list.Count > 0 && list.All(x => x is string) && RestoreLaunch.IsSafe(list.Cast<string>().ToList()):
                    return LayoutCommand.FromArgv(list.Cast<string>());
                case List<object> { Count: 0 }:
                    return null;
                default:
                    Fail(line, $"{path}.command must be a command line (\"npm run dev\") or a list of arguments ([\"nvim\", \"x.md\"]), without control characters");
                    return null;
            }
        }
    }
}

/// <summary>Where layout files live and how they are named, read, written and removed.</summary>
internal static class LayoutStore
{
    public const string FolderName = "layouts";
    public const string Extension = ".toml";
    public const int MaxNameLength = 64;
    /// <summary>A layout file is small: a bigger one is not read (it can't be a layout of 32 panes).</summary>
    private const long MaxFileBytes = 256 * 1024;

    /// <summary><c>layouts/</c> next to the config file (normally <c>~/.config/erikterm/layouts</c>; Windows: <c>%APPDATA%\erikterm\layouts</c>).</summary>
    public static string DirectoryFor(string configPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? ".", FolderName);

    public static string PathFor(string directory, string name) => Path.Combine(directory, name + Extension);

    /// <summary>
    /// A name works as a file name everywhere: 1–<see cref="MaxNameLength"/> letters, digits, spaces, '-', '_' and '.',
    /// not starting with '.' or '-' (no hidden files, nothing that reads as an option), no leading or trailing space.
    /// </summary>
    public static bool IsValidName(string? name)
    {
        if (name is not { Length: > 0 and <= MaxNameLength } || name[0] is '.' or '-' || name.Trim() != name || name.EndsWith('.')) return false;
        return name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.');
    }

    /// <summary>A valid name made from <paramref name="text"/> (a folder's name): other characters become '-'; "layout" when nothing is left.</summary>
    public static string SuggestName(string? text)
    {
        var sb = new StringBuilder();
        foreach (char c in text ?? "")
        {
            if (sb.Length == MaxNameLength) break;
            sb.Append(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '-');
        }
        string name = sb.ToString().Trim().TrimStart('.', '-').TrimEnd('.').Trim();
        return IsValidName(name) ? name : "layout";
    }

    /// <summary>The layouts in <paramref name="directory"/>, by name (case ignored); none when it doesn't exist.</summary>
    public static List<string> Names(string directory)
    {
        var names = new List<string>();
        try
        {
            if (!Directory.Exists(directory)) return names;
            foreach (string file in Directory.EnumerateFiles(directory, "*" + Extension))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (IsValidName(name)) names.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable: no layouts */ }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>
    /// The file for <paramref name="name"/>: the exact name, else one that differs only in case, always spelled as the
    /// file is (on macOS and Windows File.Exists("WEB.toml") is true for web.toml, and the layout is named after its file).
    /// </summary>
    public static string? Find(string directory, string name)
    {
        if (!IsValidName(name)) return null;
        var names = Names(directory);
        string? match = names.Find(n => n.Equals(name, StringComparison.Ordinal))
            ?? names.Find(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : PathFor(directory, match);
    }

    /// <summary>Reads a layout. Never throws: a missing, unreadable or broken file is a null layout with the reason.</summary>
    public static LayoutLoad Load(string directory, string name)
    {
        if (!IsValidName(name)) return new LayoutLoad(null, [$"'{name}' isn't a layout name (letters, digits, spaces, - _ .)"], PathFor(directory, "?"));
        string? path = Find(directory, name);
        if (path is null) return new LayoutLoad(null, [$"no layout named '{name}' in {directory}"], PathFor(directory, name));
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) return new LayoutLoad(null, ["the file is too large to be a layout"], path);
            var (layout, problems) = LayoutToml.Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));
            return new LayoutLoad(layout, problems, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LayoutLoad(null, [ex.Message], path);
        }
    }

    /// <summary>Writes the layout (replacing one of the same name) through a temporary file; returns its path. Throws IOException / UnauthorizedAccessException.</summary>
    public static string Save(string directory, ProjectLayout layout)
    {
        if (!IsValidName(layout.Name)) throw new IOException($"'{layout.Name}' isn't a layout name");
        Directory.CreateDirectory(directory);
        string path = Find(directory, layout.Name) ?? PathFor(directory, layout.Name);
        string temp = path + ".tmp-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        File.WriteAllText(temp, LayoutToml.Write(layout), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
        return path;
    }

    /// <summary>Removes the layout's file; false when there was none. Throws IOException / UnauthorizedAccessException.</summary>
    public static bool Delete(string directory, string name)
    {
        if (Find(directory, name) is not { } path) return false;
        File.Delete(path);
        return true;
    }
}

/// <summary>Folders in a layout: relative to a project, "~" for home, and back to real paths when it opens.</summary>
internal static class LayoutFolders
{
    /// <summary>
    /// The git repository (or linked worktree) every folder is in, when they share one: what "relative to the project"
    /// is relative to. Null when a folder is unknown or outside it, or they are in different ones.
    /// </summary>
    public static string? ProjectRoot(IEnumerable<string?> folders, Func<string, string?> repoRoot)
    {
        string? root = null;
        foreach (string? folder in folders)
        {
            if (folder is not { Length: > 0 } || repoRoot(folder) is not { } r) return null;
            if (root is null) root = r;
            else if (!SamePath(root, r)) return null;
        }
        return root;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary><paramref name="folder"/> relative to <paramref name="root"/> with '/' separators ("." for the root itself).</summary>
    public static string Relativize(string folder, string root)
    {
        string rel = Path.GetRelativePath(root, folder);
        return rel == "." ? "." : rel.Replace('\\', '/');
    }

    /// <summary>"/home/me/src" → "~/src" (the file may be shared between machines and users).</summary>
    public static string Shorten(string path, string home)
    {
        if (home.Length == 0) return path;
        home = Path.TrimEndingDirectorySeparator(home);
        if (path == home) return "~";
        return path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~/" + path[(home.Length + 1)..].Replace('\\', '/') : path;
    }

    /// <summary>A layout folder as a full path: "~" expanded, a relative one against <paramref name="baseDir"/>. Null when it can't be.</summary>
    public static string? Resolve(string? folder, string? baseDir, string home, bool windows)
    {
        try
        {
            if (folder is not { Length: > 0 }) return baseDir is null ? null : Path.GetFullPath(baseDir);
            string expanded = SettingsLoader.ExpandHome(folder, home, windows);
            if (Path.IsPathRooted(expanded)) return Path.GetFullPath(expanded);
            return baseDir is null ? null : Path.GetFullPath(Path.Combine(baseDir, expanded));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// What relative folders are relative to: for a <see cref="ProjectLayout.Relative"/> layout, the git repository of
    /// <paramref name="openedFrom"/> (so it opens in whichever clone you are in), else <see cref="ProjectLayout.Root"/>,
    /// else <paramref name="openedFrom"/> itself.
    /// </summary>
    public static string? BaseFor(ProjectLayout layout, string? openedFrom, Func<string, string?> repoRoot, string home, bool windows)
    {
        string? root = layout.Root is { Length: > 0 } r ? Resolve(r, null, home, windows) : null;
        if (layout.Relative && openedFrom is { Length: > 0 } && repoRoot(openedFrom) is { } project) return project;
        return root ?? openedFrom;
    }
}

/// <summary>One pane of a layout about to open: its folder (null: the default one) and its process (null: the shell).</summary>
internal sealed record LayoutPanePlan(string? Cwd, string[]? Argv, string? Display, string? Profile = null);

/// <summary>A layout ready to open: the (sanitized) tree, its panes in <see cref="SessionLayout.Leaves"/> order, and what didn't fit.</summary>
internal sealed record LayoutPlan(string Name, string? Title, string? Color, SessionNode Root, List<LayoutPanePlan> Panes, List<string> Warnings);

/// <summary>Saving the panes of a tab as a layout, and planning how a layout opens (pure: the window does the spawning).</summary>
internal static class ProjectLayouts
{
    /// <summary>
    /// What a pane's layout entry runs, from what it runs now: null for a shell. A coding agent gets its plain command
    /// (a fresh agent: its arguments may hold a one-off prompt or a session to resume); otherwise the command line the
    /// pane's own shell reported for it (<paramref name="typedLine"/>: it keeps an alias or a pipeline as typed), else
    /// the foreground program's argv. A process that renamed itself (node's process.title: "npm run dev" as one
    /// argument) counts as a command line.
    /// <para>
    /// The line is started again with <c>sh -c</c> when the layout opens, so <paramref name="typedLine"/> has to be
    /// Terminal.RunningCommandLine, which is only what came with the shell's key: a command line that anything printed
    /// in the pane could have reported (a remote host in an ssh session, a file) is never what is saved.
    /// </para>
    /// </summary>
    public static LayoutCommand? CaptureCommand(string? foreground, IReadOnlyList<string>? argv, AgentDefinition? agent, string? typedLine)
    {
        if (foreground is null || RestorePrograms.IsShell(foreground)) return null;
        if (agent is not null) return LayoutCommand.FromLine(agent.Commands[0]);
        if (typedLine is { } typed && typed.Trim() is { Length: > 0 } line && RestoreLaunch.IsSafeArgument(line)) return LayoutCommand.FromLine(line);
        if (argv is { Count: > 0 } && CommandFromArgv(foreground, argv) is (true, var fromArgv)) return fromArgv;
        string name = RestorePrograms.NameOf(foreground);
        return name.Length > 0 && RestoreLaunch.IsSafeArgument(name) ? LayoutCommand.FromArgv([name]) : null;
    }

    private const int ShownCommands = 3, ShownCommandLength = 40;

    /// <summary>
    /// The commands a layout keeps, for the step that saves it: what will be started when the layout opens is shown
    /// before it is written. Each with its white space collapsed and, when long, its middle cut out (its start and its
    /// end stay), the first few and then how many more; "" when every pane is a shell.
    /// </summary>
    public static string DescribeCommands(IEnumerable<LayoutCommand> commands)
    {
        var all = commands.Select(c => TextCut.Middle(Core.CommandLineText.Collapse(c.Display), ShownCommandLength, static _ => 1)).ToList();
        if (all.Count == 0) return "";
        string shown = string.Join(" · ", all.Take(ShownCommands));
        return all.Count > ShownCommands ? $"{shown} · +{all.Count - ShownCommands} more" : shown;
    }

    /// <summary>
    /// What the foreground program's argv says it runs: Decided false when it says nothing safe, and the program's name
    /// is the next thing to try; else the command, or null for a shell.
    /// </summary>
    private static (bool Decided, LayoutCommand? Command) CommandFromArgv(string foreground, IReadOnlyList<string> argv)
    {
        var args = argv.ToList();
        while (args.Count > 1 && args[^1].Length == 0) args.RemoveAt(args.Count - 1);
        if (args.Count == 1 && args[0].Any(char.IsWhiteSpace) && !File.Exists(args[0]))
            return (true, RestoreLaunch.IsSafeArgument(args[0].Trim()) ? LayoutCommand.FromLine(args[0].Trim()) : null);
        if (RestorePrograms.IsShell(RestorePrograms.ProgramName(foreground, args))) return (true, null);
        if (RestoreLaunch.IsSafe(args)) return (true, LayoutCommand.FromArgv(args));
        return (false, null);
    }

    /// <summary>
    /// A tab's layout from its captured tree (<see cref="SessionLayout.Capture{T}"/>) and each leaf's command. With a
    /// <paramref name="projectRoot"/>, folders are written relative to it; otherwise as full paths ("~" for home).
    /// </summary>
    public static ProjectLayout FromTab(string name, SessionNode tree, IReadOnlyDictionary<SessionPane, LayoutCommand> commands, string? projectRoot,
        string? title, string? color, string home)
    {
        var layout = new ProjectLayout
        {
            Name = name, Title = title, Color = color, Relative = projectRoot is not null,
            Root = projectRoot is null ? null : LayoutFolders.Shorten(projectRoot, home),
        };
        layout.Tree = Strip(tree, layout, commands, projectRoot, home);
        return layout;
    }

    /// <summary>A copy of the tree with only what a layout keeps (no programs to restore, agents, containers or scrollback).</summary>
    private static SessionNode Strip(SessionNode n, ProjectLayout layout, IReadOnlyDictionary<SessionPane, LayoutCommand> commands, string? root, string home)
    {
        if (n.IsSplit)
            return new SessionNode { Axis = n.Axis, Ratio = n.Ratio, First = Strip(n.First!, layout, commands, root, home), Second = Strip(n.Second!, layout, commands, root, home) };
        var saved = n.Pane ?? new SessionPane();
        string? cwd = null;
        if (saved.Cwd is { Length: > 0 } c) cwd = root is not null ? LayoutFolders.Relativize(c, root) : LayoutFolders.Shorten(c, home);
        var pane = new SessionPane { Cwd = cwd, Profile = saved.Profile };
        if (commands.TryGetValue(saved, out var command)) layout.Commands[pane] = command;
        return new SessionNode { Pane = pane };
    }

    /// <summary>
    /// How <paramref name="layout"/> opens from <paramref name="openedFrom"/>: each pane's full folder (a missing one
    /// falls back to the base folder, with a warning) and process (an argv whose program isn't on PATH becomes a shell,
    /// with a warning; so does a profile <paramref name="profileFound"/> doesn't know). The tree is sanitized like a restored session's.
    /// </summary>
    public static LayoutPlan Plan(ProjectLayout layout, string? openedFrom, Func<string, string?> repoRoot, Func<string, bool> programFound,
        string home, bool windows, Func<string, bool>? profileFound = null)
    {
        var root = SessionLayout.Sanitize(layout.Tree);
        string? baseDir = LayoutFolders.BaseFor(layout, openedFrom, repoRoot, home, windows);
        string? fallback = baseDir is not null && Directory.Exists(baseDir) ? baseDir : null;
        var panes = new List<LayoutPanePlan>();
        var warnings = new List<string>();
        foreach (var leaf in SessionLayout.Leaves(root))
        {
            string? cwd = LayoutFolders.Resolve(leaf.Cwd, baseDir, home, windows);
            if (cwd is null || !Directory.Exists(cwd))
            {
                if (leaf.Cwd is { Length: > 0 } wanted) warnings.Add($"{wanted} doesn't exist{(fallback is null ? "" : ": opened in " + LayoutFolders.Shorten(fallback, home))}");
                cwd = fallback;
            }
            var (argv, display) = PlanCommand(layout.CommandOf(leaf), windows, programFound, warnings);
            string? profile = PlanProfile(leaf.Profile, profileFound, warnings);
            panes.Add(new LayoutPanePlan(cwd, argv, display, profile));
        }
        return new LayoutPlan(layout.Name, layout.Title, layout.Color, root, panes, warnings);
    }

    /// <summary>A pane's process: none for a shell, and a shell (with a warning) when its program isn't on PATH.</summary>
    private static (string[]? Argv, string? Display) PlanCommand(LayoutCommand? command, bool windows, Func<string, bool> programFound, List<string> warnings)
    {
        if (command is null) return (null, null);
        string[]? argv = command.ToArgv(windows);
        if (argv is not null && command.Argv is not null && !Path.IsPathRooted(argv[0]) && !programFound(argv[0]))
        {
            warnings.Add($"{argv[0]} isn't on PATH: a shell instead");
            argv = null;
        }
        return (argv, command.Display);
    }

    /// <summary>A pane's profile, or null (with a warning) when <paramref name="profileFound"/> doesn't know it.</summary>
    private static string? PlanProfile(string? profile, Func<string, bool>? profileFound, List<string> warnings)
    {
        if (profile is null || profileFound is null || profileFound(profile)) return profile;
        warnings.Add($"no profile named {profile}: the default shell instead");
        return null;
    }
}
