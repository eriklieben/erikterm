using System.Collections.Concurrent;

namespace ErikTerm.App.Prompt;

/// <summary>
/// Whether a folder is a .NET or Node project: the folder or a parent up to the repository's root (just the folder outside
/// a repository) has a *.csproj, *.fsproj, *.vbproj, *.sln, *.slnx, global.json or Directory.Build.props (.NET) or a
/// package.json (Node). Each folder's listing is kept by the folder's modification time, which changes when a file is
/// added or removed.
/// </summary>
internal static class ProjectMarkers
{
    [Flags]
    public enum Kinds { None = 0, Dotnet = 1, Node = 2 }

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, Kinds Kinds)> Folders = new(StringComparer.Ordinal);
    private const int MaxFolders = 512;

    public static Kinds Find(string cwd, string? repoRoot)
    {
        var kinds = Kinds.None;
        string? dir = cwd;
        for (int depth = 0; dir is not null && depth < 64; depth++)
        {
            kinds |= Of(dir);
            if (kinds == (Kinds.Dotnet | Kinds.Node)) break;
            if (repoRoot is null || string.Equals(dir.TrimEnd('/', '\\'), repoRoot.TrimEnd('/', '\\'), StringComparison.Ordinal)) break;
            dir = Path.GetDirectoryName(dir);
        }
        return kinds;
    }

    /// <summary>The markers in one folder (not its parents).</summary>
    internal static Kinds Of(string dir)
    {
        DateTime stamp;
        try { stamp = Directory.GetLastWriteTimeUtc(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return Kinds.None; }
        if (Folders.TryGetValue(dir, out var known) && known.Stamp == stamp) return known.Kinds;
        var kinds = Kinds.None;
        try
        {
            foreach (string path in Directory.EnumerateFiles(dir))
            {
                kinds |= OfFile(Path.GetFileName(path.AsSpan()));
                if (kinds == (Kinds.Dotnet | Kinds.Node)) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unreadable: none */ }
        if (Folders.Count > MaxFolders) Folders.Clear();
        Folders[dir] = (stamp, kinds);
        return kinds;
    }

    internal static Kinds OfFile(ReadOnlySpan<char> name)
    {
        if (name.Equals("package.json", StringComparison.Ordinal)) return Kinds.Node;
        if (name.Equals("global.json", StringComparison.Ordinal) || name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)) return Kinds.Dotnet;
        var ext = Path.GetExtension(name);
        return ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || ext.Equals(".fsproj", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vbproj", StringComparison.OrdinalIgnoreCase) || ext.Equals(".sln", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
            ? Kinds.Dotnet : Kinds.None;
    }
}
