using System.Collections.Concurrent;
using System.Diagnostics;

namespace ErikTerm.App.Prompt;

/// <summary>
/// An Aspire AppHost in a repository: a project file using <c>Aspire.AppHost.Sdk</c> or referencing
/// <c>Aspire.Hosting.AppHost</c>, in the root or up to two folders below it (src/Shop.AppHost). Whether it runs is a
/// look at the process list for its program's name, done in the background and kept a few seconds, so a prompt never
/// waits for it. Nothing is started.
/// </summary>
internal sealed class AspireAppHost(Func<long>? clock = null, Func<string, bool>? isRunning = null)
{
    /// <summary>The AppHost's program name, and whether a process of that name ran at the last look.</summary>
    public readonly record struct Found(string Name, bool Running);

    public static readonly AspireAppHost Shared = new();

    private const long KeepMs = 30_000, RunningKeepMs = 3_000;
    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private readonly Func<string, bool> _isRunning = isRunning ?? ProcessRuns;
    private readonly ConcurrentDictionary<string, (long At, string? Name)> _projects = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (long At, bool Running, Task? Look)> _running = new(StringComparer.Ordinal);

    /// <summary>The AppHost in <paramref name="root"/>, or null when there is none.</summary>
    public Found? In(string root)
    {
        long now = _clock();
        if (!_projects.TryGetValue(root, out var known) || now - known.At >= KeepMs)
        {
            known = (now, Find(root));
            if (_projects.Count > 128) _projects.Clear();
            _projects[root] = known;
        }
        return known.Name is { } name ? new Found(name, Running(name, now)) : null;
    }

    /// <summary>The last answer for <paramref name="name"/>; a new look starts in the background when it is old.</summary>
    private bool Running(string name, long now)
    {
        var last = _running.GetOrAdd(name, _ => (long.MinValue / 2, false, null));
        if (now - last.At >= RunningKeepMs && last.Look is null or { IsCompleted: true })
        {
            var look = new Task(() => _running[name] = (_clock(), _isRunning(name), null));
            _running[name] = last with { Look = look };
            look.Start();
        }
        return last.Running;
    }

    /// <summary>Waits for the looks under way (tests).</summary>
    internal void Settle()
    {
        foreach (var (_, (_, _, look)) in _running) look?.Wait(5000);
    }

    /// <summary>The AppHost project's program name (its AssemblyName, else the file's name).</summary>
    internal static string? Find(string root)
    {
        foreach (string dir in Folders(root))
            foreach (string project in DotnetProject.ProjectFiles(dir))
                if (AppHostName(project) is { } name) return name;
        return null;
    }

    private static IEnumerable<string> Folders(string root)
    {
        yield return root;
        foreach (string child in SubFolders(root))
        {
            yield return child;
            foreach (string grandchild in SubFolders(child)) yield return grandchild;
        }
    }

    private static IEnumerable<string> SubFolders(string dir)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(dir).Where(d => Path.GetFileName(d) is not (['.', ..] or "bin" or "obj" or "node_modules")).Take(64)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string? AppHostName(string project)
    {
        string text;
        try { text = File.ReadAllText(project); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (!text.Contains("Aspire.AppHost.Sdk", StringComparison.OrdinalIgnoreCase) && !text.Contains("Aspire.Hosting.AppHost", StringComparison.OrdinalIgnoreCase))
            return null;
        int start = text.IndexOf("<AssemblyName>", StringComparison.Ordinal);
        int end = start < 0 ? -1 : text.IndexOf("</AssemblyName>", start, StringComparison.Ordinal);
        if (end > start && text[(start + 14)..end].Trim() is { Length: > 0 } name && !name.Contains('$')) return name;
        return Path.GetFileNameWithoutExtension(project);
    }

    /// <summary>A process with the program's name runs (Linux keeps 15 characters of a name).</summary>
    private static bool ProcessRuns(string name)
    {
        string wanted = OperatingSystem.IsLinux() && name.Length > 15 ? name[..15] : name;
        var found = Process.GetProcessesByName(wanted);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }
}
