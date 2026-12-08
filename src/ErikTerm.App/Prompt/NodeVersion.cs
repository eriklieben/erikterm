using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace ErikTerm.App.Prompt;

/// <summary>
/// Which Node.js a folder gets, without starting node: the <c>node</c> on the shell's PATH (fnm, nvm and volta change it per
/// folder), its real path, and the version from where it is installed (fnm <c>node-versions/v26.10.0/installation/bin/node</c>,
/// nvm <c>versions/node/v22.1.0/bin/node</c>, nvm-windows, asdf, mise, n, volta's own pick for the project) or from
/// <c>include/node/node_version.h</c> next to it. Without a node on PATH: what the project asks for in .nvmrc,
/// .node-version or package.json's engines.node, marked as wanted.
/// </summary>
internal static class NodeVersion
{
    private const string Node = "node";

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, string? Version)> Headers = new(StringComparer.Ordinal);

    public static (string Version, bool Wanted)? Resolve(string cwd, string? pathVar, Func<string, string?> env)
    {
        string name = OperatingSystem.IsWindows() ? "node.exe" : Node;
        if (PromptPaths.FindOnPath(name, pathVar) is { } node)
        {
            string real = PromptPaths.RealPath(node);
            if (IsVoltaShim(real) && VoltaVersion(cwd, env) is { } volta) return (volta, false);
            if (FromInstallPath(real) is { } fromPath) return (fromPath, false);
            if (FromHeader(real) is { } fromHeader) return (fromHeader, false);
        }
        return Wanted(cwd) is { } wanted ? (wanted, true) : null;
    }

    private static readonly char[] PathSeparators = ['/', '\\'];

    /// <summary>The version in one of the last folders of a node install's path: "v26.10.0" or "26.10.0" → "26.10.0".</summary>
    internal static string? FromInstallPath(string realPath)
    {
        var parts = realPath.Split(PathSeparators);
        for (int i = parts.Length - 2; i >= Math.Max(0, parts.Length - 5); i--)
            if (VersionLike(parts[i]) is { } v) return v;
        return null;
    }

    /// <summary>"v26.10.0" / "26.10.0" / "v20.11.1-nightly" → the version without the v; else null.</summary>
    internal static string? VersionLike(string s)
    {
        string t = s.StartsWith('v') ? s[1..] : s;
        int end = t.IndexOfAny(['-', '+']);
        var core = (end < 0 ? t : t[..end]).Split('.');
        if (core.Length != 3 || !core.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return null;
        return t;
    }

    /// <summary>
    /// Volta's shim: a link to volta-shim (Linux, macOS), or on Windows a copy of it named node.exe in Volta\bin.
    /// </summary>
    internal static bool IsVoltaShim(string realPath)
    {
        string file = Path.GetFileNameWithoutExtension(realPath);
        if (file is "volta-shim" or "volta") return true;
        string? bin = Path.GetDirectoryName(realPath);
        return string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(Path.GetDirectoryName(bin)) is { } home
            && (home.Equals("Volta", StringComparison.OrdinalIgnoreCase) || home.Equals(".volta", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>volta's pick: package.json's "volta": { "node": "…" } from the folder up, else the default in platform.json.</summary>
    internal static string? VoltaVersion(string cwd, Func<string, string?> env)
    {
        for (string? dir = cwd; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string pkg = Path.Combine(dir, "package.json");
            if (!File.Exists(pkg)) continue;
            if (ReadJson(pkg, "volta", Node) is { } pinned) return pinned;
        }
        return ReadJson(Path.Combine(VoltaHome(env), "tools", "user", "platform.json"), Node, "runtime");
    }

    /// <summary>$VOLTA_HOME, else %LOCALAPPDATA%\Volta on Windows and ~/.volta elsewhere.</summary>
    private static string VoltaHome(Func<string, string?> env)
    {
        if (env("VOLTA_HOME") is { Length: > 0 } vh) return vh;
        if (OperatingSystem.IsWindows() && env("LOCALAPPDATA") is { Length: > 0 } local) return Path.Combine(local, "Volta");
        string home = env("HOME") ?? env("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".volta");
    }

    /// <summary>
    /// NODE_MAJOR_VERSION.MINOR.PATCH from include/node/node_version.h (kept by mtime): beside the install's bin folder
    /// (PREFIX/bin/node), or on Windows beside node.exe itself (PREFIX\node.exe).
    /// </summary>
    internal static string? FromHeader(string realPath)
    {
        string? dir = Path.GetDirectoryName(realPath);
        if (dir is null) return null;
        string? parent = Path.GetDirectoryName(dir);
        return (parent is null ? null : HeaderIn(parent)) ?? HeaderIn(dir);
    }

    private static string? HeaderIn(string prefix)
    {
        string header = Path.Combine(prefix, "include", Node, "node_version.h");
        DateTime stamp;
        try
        {
            if (!File.Exists(header)) return null;
            stamp = File.GetLastWriteTimeUtc(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (Headers.TryGetValue(header, out var known) && known.Stamp == stamp) return known.Version;
        string? version;
        try { version = ParseHeader(File.ReadAllText(header)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { version = null; }
        Headers[header] = (stamp, version);
        return version;
    }

    internal static string? ParseHeader(string text)
    {
        int? major = null, minor = null, patch = null;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (!line.StartsWith("#define NODE_")) continue;
            var rest = line["#define ".Length..];
            int space = rest.IndexOf(' ');
            if (space < 0) continue;
            var name = rest[..space];
            if (!int.TryParse(rest[(space + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) continue;
            if (name.SequenceEqual("NODE_MAJOR_VERSION")) major = n;
            else if (name.SequenceEqual("NODE_MINOR_VERSION")) minor = n;
            else if (name.SequenceEqual("NODE_PATCH_VERSION")) patch = n;
        }
        return major is { } a && minor is { } b && patch is { } c ? $"{a}.{b}.{c}" : null;
    }

    /// <summary>What the project asks for: .nvmrc or .node-version from the folder up, else the nearest package.json's engines.node.</summary>
    internal static string? Wanted(string cwd)
    {
        for (string? dir = cwd; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            foreach (string file in (ReadOnlySpan<string>)[".nvmrc", ".node-version"])
                if (VersionFile(Path.Combine(dir, file)) is { } version) return version;
        }
        for (string? dir = cwd; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string pkg = Path.Combine(dir, "package.json");
            if (File.Exists(pkg)) return ReadJson(pkg, "engines", Node);
        }
        return null;
    }

    /// <summary>The first line of a .nvmrc or .node-version that isn't a comment, "v" left off a version; null when there is none.</summary>
    private static string? VersionFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string first = File.ReadLines(path).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
            if (first.Length == 0) return null;
            return first.StartsWith('v') && VersionLike(first) is not null ? first[1..] : first;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; /* unreadable: look further up */ }
    }

    private static string? ReadJson(string file, string a, string b)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(a, out var x)
                && x.ValueKind == JsonValueKind.Object && x.TryGetProperty(b, out var y) && y.ValueKind == JsonValueKind.String
                && y.GetString() is { Length: > 0 and <= 64 } s ? s.Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
