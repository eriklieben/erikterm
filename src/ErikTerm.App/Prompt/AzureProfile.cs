using System.Text.Json;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The Azure subscription <c>az</c> uses, read from <c>azureProfile.json</c> in <c>$AZURE_CONFIG_DIR</c> (else
/// <c>~/.azure</c>) without running az: the subscription marked <c>isDefault</c>. Read again only when the file changes.
/// </summary>
internal static class AzureProfile
{
    private static readonly Lock s_gate = new();
    /// <summary>azureProfile.json lists every subscription you can see: far more than a project file holds.</summary>
    private const int ProfileMaxBytes = 16 << 20;
    private static (string Path, long Stamp, string? Name) s_last;

    public static string? Subscription(Func<string, string?> env)
    {
        if (ConfigDir(env) is not { } dir) return null;
        string path = Path.Combine(dir, "azureProfile.json");
        long stamp;
        try { stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (stamp == 0) return null;
        lock (s_gate)
        {
            if (s_last.Path == path && s_last.Stamp == stamp) return s_last.Name;
        }
        // Your own file, but its place comes from the environment (AZURE_CONFIG_DIR): read like the folder's files. Many subscriptions make it big.
        string? name = SmallFile.ReadBytes(path, ProfileMaxBytes) is { } profile ? DefaultName(profile) : null;
        lock (s_gate) s_last = (path, stamp, name);
        return name;
    }

    /// <summary>az's folder: $AZURE_CONFIG_DIR, else .azure in the home folder.</summary>
    private static string? ConfigDir(Func<string, string?> env)
    {
        if (env("AZURE_CONFIG_DIR") is { Length: > 0 } dir) return dir;
        string? home = env("HOME") is { Length: > 0 } h ? h : env("USERPROFILE");
        return home is { Length: > 0 } ? Path.Combine(home, ".azure") : null;
    }

    /// <summary>The default subscription's name in the file's bytes (az writes it with a byte order mark).</summary>
    internal static string? DefaultName(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) json = json[3..];
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            if (!doc.RootElement.TryGetProperty("subscriptions", out var subs) || subs.ValueKind != JsonValueKind.Array) return null;
            foreach (var sub in subs.EnumerateArray())
                if (sub.ValueKind == JsonValueKind.Object && sub.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True
                    && sub.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { Length: > 0 and <= 200 } name)
                    return name;
            return null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The Angular version of the project the folder is in: the nearest <c>angular.json</c> up to the repository's root, and
/// the version in <c>node_modules/@angular/core/package.json</c> next to it. Nothing when it isn't installed.
/// </summary>
internal static class AngularVersion
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, string? Version)> s_versions = new(StringComparer.Ordinal);

    public static string? Resolve(string cwd, string? repoRoot)
    {
        for (string? dir = cwd; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, "angular.json"))) return Installed(dir);
            if (repoRoot is null || PathsEqual(dir, repoRoot)) break; // outside a repository only the folder itself
        }
        return null;
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string? Installed(string project)
    {
        string path = Path.Combine(project, "node_modules", "@angular", "core", "package.json");
        try
        {
            long stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            if (stamp == 0) return null;
            if (s_versions.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Version;
            string? version = null;
            if (SmallFile.ReadBytes(path) is not { } json) return null;
            using (var doc = JsonDocument.Parse(json))
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("version", out var v)
                    && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 40 } s) version = s;
            s_versions[path] = (stamp, version);
            return version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
