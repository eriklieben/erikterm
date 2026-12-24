using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The .NET project a folder belongs to, read from its files only (never <c>dotnet</c> or msbuild): whether its packages
/// need a restore, and the framework it targets. The project is the nearest folder from the current one up to the
/// repository's root (just the current folder outside a repository) with a *.csproj, *.fsproj or *.vbproj.
/// </summary>
internal static partial class DotnetProject
{
    private static readonly string[] ProjectPatterns = ["*.csproj", "*.fsproj", "*.vbproj"];
    /// <summary>Files next to or above the project whose change asks for a restore.</summary>
    private static readonly string[] SharedInputs = ["Directory.Packages.props", "Directory.Build.props", "global.json", "NuGet.config", "nuget.config", "NuGet.Config"];

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, string[] Files)> s_listings = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, string[] Frameworks)> s_frameworks = new(StringComparer.Ordinal);

    /// <summary>The project's folder, or null when there is none on the way up.</summary>
    public static string? Folder(string cwd, string? repoRoot)
    {
        foreach (string dir in PromptPaths.UpTo(cwd, repoRoot))
            if (ProjectFiles(dir).Length > 0) return dir;
        return null;
    }

    /// <summary>The project files in a folder, sorted; the listing is kept until the folder's time changes.</summary>
    internal static string[] ProjectFiles(string dir)
    {
        DateTime stamp = PromptPaths.WriteTime(dir);
        if (stamp == default) return [];
        if (s_listings.TryGetValue(dir, out var known) && known.Stamp == stamp) return known.Files;
        string[] files;
        try { files = [.. ProjectPatterns.SelectMany(p => Directory.EnumerateFiles(dir, p)).Order(StringComparer.Ordinal)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { files = []; }
        if (s_listings.Count > 512) s_listings.Clear();
        s_listings[dir] = (stamp, files);
        return files;
    }

    /// <summary>
    /// The packages need a restore: <c>obj/project.assets.json</c> is missing, or a project file, Directory.Packages.props,
    /// Directory.Build.props, global.json or NuGet.config (the nearest of each up to the root) is newer than it.
    /// </summary>
    public static bool NeedsRestore(string projectDir, string? repoRoot)
    {
        DateTime restored = Newest([Path.Combine(projectDir, "obj", "project.assets.json"), Path.Combine(projectDir, "obj", "project.nuget.cache")]);
        if (restored == default) return true;
        if (ProjectFiles(projectDir).Any(f => PromptPaths.WriteTime(f) > restored)) return true;
        foreach (string name in SharedInputs)
            if (PromptPaths.Nearest(projectDir, repoRoot, name) is { } file && PromptPaths.WriteTime(file) > restored) return true;
        return false;
    }

    private static DateTime Newest(IEnumerable<string> files) => files.Select(PromptPaths.WriteTime).DefaultIfEmpty().Max();

    /// <summary>
    /// "net10" (for net10.0 or net10.0-windows), or "net10 +2" for a project with three targets, when the newest target isn't the SDK's major version;
    /// null when it is, or when no target is set. From the project file's TargetFramework(s), else Directory.Build.props.
    /// </summary>
    public static string? Target(string projectDir, string? repoRoot, int sdkMajor)
    {
        string[] frameworks = ProjectFiles(projectDir) is [var project, ..] ? Frameworks(project) : [];
        if (frameworks.Length == 0 && PromptPaths.Nearest(projectDir, repoRoot, "Directory.Build.props") is { } props) frameworks = Frameworks(props);
        if (frameworks.Length == 0) return null;
        string newest = frameworks.OrderByDescending(Major).First();
        int major = Major(newest);
        if (major == sdkMajor) return null;
        string shown = major > 0 ? "net" + major.ToString(CultureInfo.InvariantCulture) : newest;
        return frameworks.Length > 1 ? shown + " +" + (frameworks.Length - 1).ToString(CultureInfo.InvariantCulture) : shown;
    }

    /// <summary>"net10.0" → 10; netstandard, netcoreapp and .NET Framework (net48) targets → 0.</summary>
    internal static int Major(string framework) =>
        ModernFramework().Match(framework) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    /// <summary>The targets in a project file, lower case; ones from properties left out.</summary>
    internal static string[] Frameworks(string file)
    {
        DateTime stamp = PromptPaths.WriteTime(file);
        if (s_frameworks.TryGetValue(file, out var known) && known.Stamp == stamp) return known.Frameworks;
        string[] found;
        try { found = ParseFrameworks(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { found = []; }
        if (s_frameworks.Count > 512) s_frameworks.Clear();
        s_frameworks[file] = (stamp, found);
        return found;
    }

    internal static string[] ParseFrameworks(string xml)
    {
        if (TargetFrameworks().Match(xml) is not { Success: true } m) return [];
        return [.. m.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(f => !f.Contains('$'))
            .Select(f => f.ToLowerInvariant())
            .Distinct()];
    }

    [GeneratedRegex(@"<TargetFrameworks?>\s*([^<]{1,400})</TargetFrameworks?>", RegexOptions.CultureInvariant)]
    private static partial Regex TargetFrameworks();

    [GeneratedRegex(@"^net([5-9]|[1-9][0-9])\.[0-9]+(?:-.*)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ModernFramework();
}

/// <summary>
/// Whether a Node project's packages need an install, from file times only (never npm): package.json or its lock file
/// (package-lock.json, pnpm-lock.yaml, yarn.lock) is newer than what the package manager wrote last in node_modules
/// (.package-lock.json for npm, .modules.yaml for pnpm, .yarn-state.yml for yarn), or node_modules is missing while
/// package.json has dependencies.
/// </summary>
internal static class NodeInstall
{
    private static readonly string[] Inputs = ["package.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock"];
    private static readonly string[] Installed = [".package-lock.json", ".modules.yaml", ".yarn-state.yml"];
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, bool Any)> s_dependencies = new(StringComparer.Ordinal);

    public static bool Needed(string cwd, string? repoRoot)
    {
        if (PromptPaths.Nearest(cwd, repoRoot, "package.json") is not { } package) return false;
        string dir = Path.GetDirectoryName(package)!;
        string modules = Path.Combine(dir, "node_modules");
        if (!Directory.Exists(modules)) return HasDependencies(package);
        DateTime installed = Installed.Select(f => PromptPaths.WriteTime(Path.Combine(modules, f))).Max();
        if (installed == default) return false; // a package manager that leaves no mark: unknown
        return Inputs.Any(f => PromptPaths.WriteTime(Path.Combine(dir, f)) > installed);
    }

    /// <summary>The install command of the project's package manager, by its lock file: pnpm, yarn, else npm.</summary>
    public static string Command(string cwd, string? repoRoot)
    {
        if (PromptPaths.Nearest(cwd, repoRoot, "package.json") is not { } package) return "npm install";
        string dir = Path.GetDirectoryName(package)!;
        if (File.Exists(Path.Combine(dir, "pnpm-lock.yaml"))) return "pnpm install";
        return File.Exists(Path.Combine(dir, "yarn.lock")) ? "yarn install" : "npm install";
    }

    /// <summary>package.json has a dependencies or devDependencies entry (kept until the file changes).</summary>
    internal static bool HasDependencies(string package)
    {
        DateTime stamp = PromptPaths.WriteTime(package);
        if (s_dependencies.TryGetValue(package, out var known) && known.Stamp == stamp) return known.Any;
        bool any = false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(package), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            any = doc.RootElement.ValueKind == JsonValueKind.Object && (NonEmpty(doc.RootElement, "dependencies") || NonEmpty(doc.RootElement, "devDependencies"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* unreadable: no signal */ }
        if (s_dependencies.Count > 512) s_dependencies.Clear();
        s_dependencies[package] = (stamp, any);
        return any;
    }

    private static bool NonEmpty(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object && e.EnumerateObject().Any();
}
