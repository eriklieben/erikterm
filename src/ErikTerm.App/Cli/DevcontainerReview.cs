using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Cli;

/// <summary>
/// What a folder's dev container configuration would do on this machine, read before <c>erikterm devcontainer</c>
/// hands the folder to <c>devcontainer up</c>. The devcontainer CLI does whatever the configuration says and asks
/// nothing; editors ask whether the folder is trusted at this point, and so does erikterm, once per folder, saying
/// what it found (<see cref="Question"/>).
/// <para>
/// <see cref="Acts"/> lists the parts that reach outside the container: a command run on this machine, folders of this
/// machine given to the container, options and rights for the engine, and the parts erikterm cannot see into (a
/// compose file, features). It is a reading aid, not a guarantee: the image a configuration names can ask for
/// folders and rights through its own labels, which is why the question is asked even when the list is empty.
/// </para>
/// <para>
/// <see cref="Fingerprint"/> covers those parts and what names the image, so the answer kept for a folder
/// (<see cref="DevcontainerTrustStore"/>) holds while they stay as they were, and the question comes again when one
/// changes. Other edits (settings, extensions, commands run inside the container) don't ask again.
/// </para>
/// </summary>
internal sealed partial record DevcontainerReview(IReadOnlyList<string> Files, IReadOnlyList<string> Acts, bool Readable, string Fingerprint)
{
    /// <summary>The longest value shown in the question; the rest is counted, not shown.</summary>
    internal const int MaxShown = 300;

    /// <summary>The properties that decide what happens outside the container, or which image it is: what the fingerprint is made of.</summary>
    private static readonly string[] Watched =
    [
        "initializeCommand", "mounts", "workspaceMount", "runArgs", "privileged", "capAdd", "securityOpt", "appPort",
        "features", "dockerComposeFile", "image", "build", "dockerFile", "context",
    ];

    private static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 64 };

    [GeneratedRegex(@"\$\{(?:localEnv|env):([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LocalVariable();

    /// <summary>
    /// The configuration files <c>devcontainer up</c> can take for <paramref name="folder"/>:
    /// <c>.devcontainer/devcontainer.json</c>, else <c>.devcontainer.json</c>, else every
    /// <c>.devcontainer/NAME/devcontainer.json</c> (which of those is used is not erikterm's choice, so all are read).
    /// </summary>
    public static List<string> ConfigFiles(string folder)
    {
        string inFolder = Path.Combine(folder, ".devcontainer", "devcontainer.json");
        if (File.Exists(inFolder)) return [inFolder];
        string beside = Path.Combine(folder, ".devcontainer.json");
        if (File.Exists(beside)) return [beside];
        try
        {
            string dir = Path.Combine(folder, ".devcontainer");
            if (!Directory.Exists(dir)) return [];
            return [.. Directory.EnumerateDirectories(dir).Select(d => Path.Combine(d, "devcontainer.json")).Where(File.Exists).Order(StringComparer.Ordinal).Take(20)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Reads the configuration of <paramref name="folder"/>. A file that is missing, too big or not the JSON it should be makes the review unreadable.</summary>
    public static DevcontainerReview Read(string folder)
    {
        var files = ConfigFiles(folder);
        return Of(folder, files, [.. files.Select(f => SmallFile.ReadText(f))]);
    }

    /// <summary>The review of <paramref name="files"/> with these <paramref name="texts"/> (null: could not be read), for the workspace <paramref name="folder"/>.</summary>
    public static DevcontainerReview Of(string folder, IReadOnlyList<string> files, IReadOnlyList<string?> texts)
    {
        var acts = new List<string>();
        bool readable = files.Count > 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < files.Count; i++)
        {
            Append(hash, "file", Path.GetRelativePath(folder, files[i]).Replace('\\', '/'));
            if (texts[i] is not { } text || !Describe(text, folder, acts, hash))
            {
                readable = false;
                Append(hash, "unreadable", texts[i] ?? "");
            }
        }
        return new DevcontainerReview(files, acts, readable, Convert.ToHexStringLower(hash.GetHashAndReset())[..32]);
    }

    private static void Append(IncrementalHash hash, string name, string value)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(name + "\0" + value + "\0"));
    }

    /// <summary>Adds what one configuration (<paramref name="text"/>) does on this machine to <paramref name="acts"/>; false when it isn't a JSON object.</summary>
    private static bool Describe(string text, string folder, List<string> acts, IncrementalHash hash)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, JsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            foreach (string name in Watched)
                if (root.TryGetProperty(name, out var value)) Append(hash, name, value.GetRawText());
            HostCommand(root, acts);
            HostFolders(root, folder, acts);
            EngineOptions(root, acts);
            Unseen(root, acts);
        }
        catch (JsonException) { return false; }

        var variables = LocalVariable().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (variables.Count == 0) return true;
        Append(hash, "variables", string.Join(',', variables));
        Add(acts, "read variables of your environment", string.Join(", ", variables));
        return true;
    }

    private static void Add(List<string> acts, string what, string value) => acts.Add(what + ": " + Shown(value));

    // ---- A command on this machine -------------------------------------------------------------------

    private static void HostCommand(JsonElement root, List<string> acts)
    {
        if (!root.TryGetProperty("initializeCommand", out var command)) return;
        string text = command.ValueKind == JsonValueKind.Object
            ? string.Join(" ; ", command.EnumerateObject().Select(p => CommandText(p.Value)).Where(t => t.Length > 0))
            : CommandText(command);
        if (text.Length > 0) Add(acts, "run a command on this machine, outside the container", text);
    }

    /// <summary>A command as the configuration writes it: one string for a shell, or a list of words.</summary>
    private static string CommandText(JsonElement command) => command.ValueKind switch
    {
        JsonValueKind.String => command.GetString() ?? "",
        JsonValueKind.Array => string.Join(' ', Strings(command)),
        _ => "",
    };

    // ---- Folders of this machine ---------------------------------------------------------------------

    private static void HostFolders(JsonElement root, string folder, List<string> acts)
    {
        var outside = new List<string>();
        if (root.TryGetProperty("mounts", out var mounts) && mounts.ValueKind == JsonValueKind.Array)
            foreach (var mount in mounts.EnumerateArray())
                if (MountFromOutside(mount, folder) is { } source) outside.Add(source);
        if (outside.Count > 0) Add(acts, "give the container folders or files of this machine from outside the project", string.Join(", ", outside));

        if (root.TryGetProperty("workspaceMount", out var workspace) && MountFromOutside(workspace, folder) is { } other)
            Add(acts, "give the container another folder than the project as its workspace", other);

        string? context = root.TryGetProperty("build", out var build) && build.ValueKind == JsonValueKind.Object ? StringOf(build, "context") : null;
        context ??= StringOf(root, "context");
        if (context is not null && IsOutside(context, folder, relativeTo: Path.Combine(folder, ".devcontainer")))
            Add(acts, "send a folder from outside the project to the image build", context);
    }

    /// <summary>
    /// The source of a mount (the engine's <c>--mount</c> text, or an object) when it is a folder or file of this
    /// machine outside <paramref name="folder"/>; null for a volume, a tmpfs, and anything inside the project.
    /// What can't be told apart counts as outside.
    /// </summary>
    internal static string? MountFromOutside(JsonElement mount, string folder)
    {
        string? type, source;
        if (mount.ValueKind == JsonValueKind.Object) (type, source) = (StringOf(mount, "type"), StringOf(mount, "source"));
        else if (mount.ValueKind == JsonValueKind.String) (type, source) = MountFields(mount.GetString() ?? "");
        else return null;

        if (type is "volume" or "tmpfs") return null;
        if (source is not { Length: > 0 }) return mount.ValueKind == JsonValueKind.String ? mount.GetString() : null;
        if (type is null && IsVolumeName(source)) return null; // the engine's default type is a volume
        return IsOutside(source, folder, relativeTo: null) ? source : null;
    }

    /// <summary>The type and source in <c>type=bind,source=/a,target=/b</c> (also <c>src</c>).</summary>
    private static (string? Type, string? Source) MountFields(string text)
    {
        string? type = null, source = null;
        foreach (string field in text.Split(','))
        {
            int eq = field.IndexOf('=');
            if (eq <= 0) continue;
            string key = field[..eq].Trim(), value = field[(eq + 1)..].Trim();
            if (key == "type") type = value;
            else if (key is "source" or "src") source = value;
        }
        return (type, source);
    }

    private static bool IsVolumeName(string source) => source.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && source is not ("." or "..");

    /// <summary>
    /// Whether <paramref name="path"/>, as a configuration writes it, is outside the project <paramref name="folder"/>.
    /// Inside: <c>${localWorkspaceFolder}</c> and what is below it, a full path below the folder, and (for a build
    /// context) a path relative to <paramref name="relativeTo"/> that stays in the folder. A path that is neither full
    /// nor relative to a known folder, or holds another variable, counts as outside.
    /// </summary>
    internal static bool IsOutside(string path, string folder, string? relativeTo)
    {
        const string Workspace = "${localWorkspaceFolder}";
        string resolved = path.StartsWith(Workspace, StringComparison.Ordinal) ? folder + path[Workspace.Length..] : path;
        if (resolved.Contains("${", StringComparison.Ordinal)) return true;
        try
        {
            if (!Path.IsPathFullyQualified(resolved))
            {
                if (relativeTo is null) return true;
                resolved = Path.Combine(relativeTo, resolved);
            }
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved));
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return !(full.Equals(root, comparison) || full.StartsWith(root + Path.DirectorySeparatorChar, comparison));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return true; }
    }

    // ---- Options and rights for the engine -----------------------------------------------------------

    private static void EngineOptions(JsonElement root, List<string> acts)
    {
        if (StringsOf(root, "runArgs") is { Count: > 0 } run) Add(acts, "start the container with extra options", string.Join(' ', run));
        if (root.TryGetProperty("build", out var build) && build.ValueKind == JsonValueKind.Object && StringsOf(build, "options") is { Count: > 0 } options)
            Add(acts, "build the image with extra options", string.Join(' ', options));
        if (root.TryGetProperty("privileged", out var privileged) && privileged.ValueKind == JsonValueKind.True)
            acts.Add("start the container privileged (with the rights of this machine's administrator)");
        var rights = (StringsOf(root, "capAdd") ?? []).Concat(StringsOf(root, "securityOpt") ?? []).ToList();
        if (rights.Count > 0) Add(acts, "give the container extra rights", string.Join(", ", rights));
        if (root.TryGetProperty("appPort", out var ports) && PortsText(ports) is { Length: > 0 } text)
            Add(acts, "open ports of the container on this machine", text);
    }

    private static string PortsText(JsonElement ports) => ports.ValueKind switch
    {
        JsonValueKind.Array => string.Join(", ", ports.EnumerateArray().Select(PortsText).Where(t => t.Length > 0)),
        JsonValueKind.String => ports.GetString() ?? "",
        JsonValueKind.Number => ports.GetRawText(),
        _ => "",
    };

    // ---- What erikterm does not read -----------------------------------------------------------------

    private static void Unseen(JsonElement root, List<string> acts)
    {
        if (root.TryGetProperty("dockerComposeFile", out var compose))
        {
            string files = compose.ValueKind == JsonValueKind.String ? compose.GetString() ?? "" : string.Join(", ", Strings(compose));
            Add(acts, "start what a compose file describes, which erikterm does not read", files);
        }
        if (root.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Object)
        {
            string names = string.Join(", ", features.EnumerateObject().Select(p => p.Name));
            if (names.Length > 0) Add(acts, "add features, which can ask for folders and rights of their own", names);
        }
    }

    // ---- JSON helpers --------------------------------------------------------------------------------

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string>? StringsOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? Strings(value) : null;

    private static List<string> Strings(JsonElement array) =>
        array.ValueKind != JsonValueKind.Array ? [] : [.. array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "")];

    // ---- The question --------------------------------------------------------------------------------

    /// <summary>
    /// A value from the configuration, safe to print: the file is the folder's word, so control characters and the
    /// characters that reorder text go (they could redraw the question), line breaks become spaces, and a long value
    /// is cut with a count of what is left out.
    /// </summary>
    internal static string Shown(string value)
    {
        var sb = new StringBuilder(Math.Min(value.Length, MaxShown));
        int shown = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (shown == MaxShown) break;
            shown++;
            if (rune.Value is '\n' or '\r' or '\t') sb.Append(' ');
            else if (Rune.GetUnicodeCategory(rune) is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator
                or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse)) sb.Append(rune.ToString());
        }
        int total = value.EnumerateRunes().Count();
        return total > MaxShown ? $"{sb}… ({total - MaxShown} more characters: read the file)" : sb.ToString();
    }

    /// <summary>What the user reads before a build: the folder, its configuration, what that does on this machine. Ends without a line break; the answer follows.</summary>
    public string Question(string folder)
    {
        var sb = new StringBuilder();
        sb.Append("erikterm devcontainer: building the container for ").Append(Shown(folder)).Append(" follows that folder's own configuration");
        sb.Append(Files.Count == 0 ? ".\n" : ":\n");
        foreach (string file in Files) sb.Append("    ").Append(Shown(file)).Append('\n');
        if (!Readable)
            sb.Append("erikterm could not read ").Append(Files.Count == 0 ? "a configuration there" : "it").Append(", so it cannot say what the build would do on this machine.\n");
        if (Acts.Count > 0)
        {
            sb.Append("On this machine it would:\n");
            foreach (string act in Acts) sb.Append("  - ").Append(act).Append('\n');
        }
        else if (Readable)
        {
            sb.Append("erikterm found nothing in it that acts on this machine beyond sharing the folder with the container.\n");
        }
        sb.Append("The image it names can ask for folders and rights as well, which erikterm cannot see.\n");
        sb.Append("Build it only if you trust what is in this folder. Build and start the container? [y/N] ");
        return sb.ToString();
    }

    /// <summary>What a build may do without the user at a terminal.</summary>
    public enum Decision { Build, Ask, Refuse }

    /// <summary>
    /// Build when the user said so: with <c>--trust</c> on the command line (<paramref name="flag"/>), or by an earlier
    /// yes for this folder with the same host-side parts (<paramref name="remembered"/>). Else ask, which needs a
    /// terminal to ask in; without one nothing is built.
    /// </summary>
    public static Decision Decide(bool flag, bool remembered, bool terminal)
    {
        if (flag || remembered) return Decision.Build;
        return terminal ? Decision.Ask : Decision.Refuse;
    }

    /// <summary>Whether a line typed at the question means yes: y or yes, in any case. Anything else, and no line at all, is no.</summary>
    public static bool IsYes(string? line) => line?.Trim().ToLowerInvariant() is "y" or "yes";
}
