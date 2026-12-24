using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>An SDK version: major.minor.patch (the patch's hundreds are the feature band) and an optional prerelease label.</summary>
internal readonly record struct SdkVersion(int Major, int Minor, int Patch, string Prerelease, string Text) : IComparable<SdkVersion>
{
    public int Band => Patch / 100;
    public bool IsPrerelease => Prerelease.Length > 0;

    public static SdkVersion? Parse(string text)
    {
        string t = text.Trim();
        int dash = t.IndexOf('-');
        string core = dash < 0 ? t : t[..dash];
        string pre = dash < 0 ? "" : t[(dash + 1)..];
        int plus = pre.IndexOf('+');
        if (plus >= 0) pre = pre[..plus];
        var parts = core.Split('.');
        if (parts.Length != 3) return null;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int patch)) return null;
        return new SdkVersion(major, minor, patch, pre, t);
    }

    /// <summary>Semantic version order: numbers first, a prerelease before its release, prerelease labels part by part.</summary>
    public int CompareTo(SdkVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c == 0) c = Minor.CompareTo(other.Minor);
        if (c == 0) c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;
        return ComparePrerelease(Prerelease, other.Prerelease);
    }

    public static bool operator <(SdkVersion left, SdkVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SdkVersion left, SdkVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SdkVersion left, SdkVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SdkVersion left, SdkVersion right) => left.CompareTo(right) >= 0;

    private static int ComparePrerelease(string a, string b)
    {
        var x = a.Split('.');
        var y = b.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool xn = long.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out long xv);
            bool yn = long.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out long yv);
            int c = (xn, yn) switch
            {
                (true, true) => xv.CompareTo(yv),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(x[i], y[i]),
            };
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }

    /// <summary>"11.0.100", "11.0.100-rc.2" (the build numbers after the label's first two parts left out).</summary>
    public string Short
    {
        get
        {
            if (!IsPrerelease) return $"{Major}.{Minor}.{Patch}";
            var label = Prerelease.Split('.');
            return $"{Major}.{Minor}.{Patch}-{string.Join('.', label.Take(2))}";
        }
    }
}

/// <summary>What a global.json asks for: <c>sdk.version</c>, <c>sdk.rollForward</c>, <c>sdk.allowPrerelease</c> and <c>sdk.paths</c>.</summary>
internal sealed record GlobalJson(string Path, SdkVersion? Version, string RollForward, bool AllowPrerelease, IReadOnlyList<string>? Paths)
{
    public static GlobalJson? Parse(string path, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("sdk", out var sdk) || sdk.ValueKind != JsonValueKind.Object)
                return new GlobalJson(path, null, "latestMajor", true, null);
            SdkVersion? version = Text(sdk, "version") is { } v ? SdkVersion.Parse(v) : null;
            string? roll = Text(sdk, "rollForward");
            bool pre = !sdk.TryGetProperty("allowPrerelease", out var p) || p.ValueKind != JsonValueKind.False;
            List<string>? paths = sdk.TryGetProperty("paths", out var ps) && ps.ValueKind == JsonValueKind.Array
                ? [.. ps.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
                : null;
            // No version: the latest SDK there is; a version without rollForward: the latest patch of its feature band.
            return new GlobalJson(path, version, roll ?? (version is null ? "latestMajor" : "latestPatch"), pre, paths);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Which .NET SDK <c>dotnet</c> would use in a folder, without starting it: the nearest global.json up from the folder,
/// its version and rollForward policy applied to the SDK folders installed next to the <c>dotnet</c> on the shell's PATH
/// (its real path, so a symlinked /usr/bin/dotnet counts). global.json files and SDK folder listings are kept by their
/// modification time, so a prompt costs a few stat calls.
/// </summary>
internal static class DotnetSdk
{
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, GlobalJson? Value)> GlobalJsons = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, SdkVersion[] Value)> SdkLists = new(StringComparer.Ordinal);

    /// <summary>
    /// The version for <paramref name="cwd"/>: the resolved SDK's, or what global.json asks for with Missing set when
    /// nothing installed matches; null when no SDK is found at all.
    /// </summary>
    public static (string Version, bool Missing)? Resolve(string cwd, string? pathVar, Func<string, string?> env)
    {
        var global = FindGlobalJson(cwd);
        var roots = SdkRoots(global, pathVar, env);
        SdkVersion? found = null;
        foreach (string root in roots)
        {
            var installed = Installed(root);
            if (installed.Length == 0) continue;
            found = global?.Version is { } want ? Choose(want, global.RollForward, global.AllowPrerelease, installed) : Latest(installed, global?.AllowPrerelease ?? true);
            if (found is not null || global?.Paths is null) break; // sdk.paths: the first of them with a match wins
        }
        if (found is { } v) return (v.Short, false);
        return global?.Version is { } asked ? (asked.Short, true) : null;
    }

    /// <summary>The nearest global.json from <paramref name="cwd"/> up, read (and kept by its modification time).</summary>
    public static GlobalJson? FindGlobalJson(string cwd)
    {
        string? dir = cwd;
        for (int depth = 0; dir is not null && depth < 128; depth++, dir = Path.GetDirectoryName(dir))
        {
            string file = Path.Combine(dir, "global.json");
            DateTime stamp;
            try
            {
                if (!File.Exists(file)) continue;
                stamp = File.GetLastWriteTimeUtc(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (GlobalJsons.TryGetValue(file, out var known) && known.Stamp == stamp) return known.Value;
            // The folder's own file: a link to a device or a FIFO under this name is not read (SmallFile).
            var parsed = SmallFile.ReadText(file) is { } text ? GlobalJson.Parse(file, text) : null;
            GlobalJsons[file] = (stamp, parsed);
            return parsed;
        }
        return null;
    }

    /// <summary>
    /// Where SDKs are looked for: global.json's sdk.paths (relative to it; "$host$" is the dotnet in use), else the folder of
    /// the dotnet on PATH; without one on PATH, $DOTNET_ROOT, ~/.dotnet and the usual install folders.
    /// </summary>
    internal static List<string> SdkRoots(GlobalJson? global, string? pathVar, Func<string, string?> env)
    {
        List<string> fallback = HostRoot(pathVar) is { } host ? [host] : InstallFolders(env);
        if (global?.Paths is not { Count: > 0 } paths) return fallback;
        string baseDir = Path.GetDirectoryName(global.Path) ?? "";
        var roots = new List<string>();
        foreach (string p in paths)
        {
            if (p == "$host$") roots.AddRange(fallback);
            else roots.Add(Path.GetFullPath(p, baseDir));
        }
        return roots;
    }

    /// <summary>Where an SDK may be without a dotnet on PATH: $DOTNET_ROOT, ~/.dotnet and the usual install folders.</summary>
    private static List<string> InstallFolders(Func<string, string?> env)
    {
        var folders = new List<string>();
        if (env("DOTNET_ROOT") is { Length: > 0 } root) folders.Add(root);
        string home = env("HOME") ?? env("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0) folders.Add(Path.Combine(home, ".dotnet"));
        if (!OperatingSystem.IsWindows()) folders.AddRange(["/usr/share/dotnet", "/usr/lib/dotnet", "/usr/local/share/dotnet", "/opt/dotnet"]);
        else if (env("ProgramFiles") is { Length: > 0 } pf) folders.Add(Path.Combine(pf, "dotnet"));
        return folders;
    }

    /// <summary>The folder of the <c>dotnet</c> on <paramref name="pathVar"/>, symlinks followed; null when there is none.</summary>
    internal static string? HostRoot(string? pathVar)
    {
        string name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (PromptPaths.FindOnPath(name, pathVar) is not { } dotnet) return null;
        return Path.GetDirectoryName(PromptPaths.RealPath(dotnet));
    }

    /// <summary>The SDK versions in ROOT/sdk (folders named like a version), kept by the folder's modification time.</summary>
    internal static SdkVersion[] Installed(string root)
    {
        string sdk = Path.Combine(root, "sdk");
        DateTime stamp;
        try
        {
            if (!Directory.Exists(sdk)) return [];
            stamp = Directory.GetLastWriteTimeUtc(sdk);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        if (SdkLists.TryGetValue(sdk, out var known) && known.Stamp == stamp) return known.Value;
        SdkVersion[] list;
        try
        {
            list = [.. Directory.EnumerateDirectories(sdk).Select(d => SdkVersion.Parse(Path.GetFileName(d))).OfType<SdkVersion>()
                .Where(v => File.Exists(Path.Combine(sdk, v.Text, "dotnet.dll")) || Directory.Exists(Path.Combine(sdk, v.Text, "Sdks")))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { list = []; }
        SdkLists[sdk] = (stamp, list);
        return list;
    }

    private static SdkVersion? Latest(IEnumerable<SdkVersion> installed, bool allowPrerelease)
    {
        SdkVersion? best = null;
        foreach (var v in installed)
            if ((allowPrerelease || !v.IsPrerelease) && (best is null || v.CompareTo(best.Value) > 0)) best = v;
        return best;
    }

    /// <summary>
    /// global.json's rollForward rules (learn.microsoft.com, "global.json overview"): which installed SDK
    /// <paramref name="want"/> with <paramref name="rollForward"/> picks; never an older one.
    /// </summary>
    internal static SdkVersion? Choose(SdkVersion want, string rollForward, bool allowPrerelease, IReadOnlyList<SdkVersion> installed)
    {
        var c = installed.Where(v => v.CompareTo(want) >= 0 && (allowPrerelease || !v.IsPrerelease || v.CompareTo(want) == 0)).ToList();
        bool SameBand(SdkVersion v) => v.Major == want.Major && v.Minor == want.Minor && v.Band == want.Band;
        bool SameMinor(SdkVersion v) => v.Major == want.Major && v.Minor == want.Minor;
        bool SameMajor(SdkVersion v) => v.Major == want.Major;
        SdkVersion? exact = c.Where(v => v.CompareTo(want) == 0).Cast<SdkVersion?>().FirstOrDefault();
        SdkVersion? Feature() => Latest(c.Where(SameBand), true) ?? NextGroup(c.Where(SameMinor), v => (0, 0, v.Band));
        SdkVersion? Minor() => Feature() ?? NextGroup(c.Where(SameMajor), v => (0, v.Minor, v.Band));
        return rollForward.Trim().ToLowerInvariant() switch
        {
            "disable" => exact,
            "patch" => exact ?? Latest(c.Where(SameBand), true),
            "feature" => Feature(),
            "minor" => Minor(),
            "major" => Minor() ?? NextGroup(c, v => (v.Major, v.Minor, v.Band)),
            "latestfeature" => Latest(c.Where(SameMinor), true),
            "latestminor" => Latest(c.Where(SameMajor), true),
            "latestmajor" => Latest(c, true),
            _ => Latest(c.Where(SameBand), true), // latestPatch, the default
        };
    }

    /// <summary>The lowest group (by <paramref name="key"/>) of the candidates, and the latest version in it.</summary>
    private static SdkVersion? NextGroup(IEnumerable<SdkVersion> candidates, Func<SdkVersion, (int, int, int)> key)
    {
        var list = candidates.ToList();
        if (list.Count == 0) return null;
        var lowest = list.Select(key).Min();
        return Latest(list.Where(v => key(v) == lowest), true);
    }
}
