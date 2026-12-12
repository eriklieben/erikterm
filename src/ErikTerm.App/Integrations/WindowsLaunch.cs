using System.Diagnostics;

namespace ErikTerm.App.Integrations;

/// <summary>How Windows would start a program (see <see cref="WindowsLaunch"/>).</summary>
internal enum WindowsStart
{
    /// <summary>An .exe or .com: CreateProcess loads it and the program splits its own command line (CRT rules).</summary>
    Direct,
    /// <summary>A .bat or .cmd: CreateProcess runs <c>cmd.exe /c</c> with the command line, which cmd parses by its own rules.</summary>
    ThroughCmd,
    /// <summary>UseShellExecute: the shell's handler for the file or URI, not CreateProcess (not modelled further).</summary>
    ShellExecute,
    /// <summary>Nothing by that name where CreateProcess looks.</summary>
    NotFound,
    /// <summary>A file that exists but isn't a program CreateProcess starts: no extension, .ps1, .sh, .py, …</summary>
    NotAProgram,
}

/// <summary>What <see cref="WindowsLaunch"/> worked out: how the program starts, the file it would be, and why not when it can't.</summary>
internal readonly record struct WindowsLaunchPlan(WindowsStart How, string? Program, string? Problem)
{
    public bool CanStart => How is WindowsStart.Direct or WindowsStart.ThroughCmd or WindowsStart.ShellExecute;
}

/// <summary>
/// A model of what Windows' CreateProcess does with what erikterm hands Process.Start, so tests on any OS can check a
/// launch decision that only runs on Windows. Pure: no P/Invoke, the file system only through the probe given.
/// <para>
/// .NET's Process.Start (UseShellExecute = false) calls CreateProcess with no application name and the file name
/// quoted as the first token of the command line. For that case the CreateProcess documentation
/// (https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw, lpCommandLine)
/// says: a name without an extension gets ".exe" appended, but not when it contains a path or ends in a period; a
/// bare name is searched for in the application's directory, the current directory, System32, the Windows directory
/// and then PATH; a batch file needs cmd.exe (which CreateProcess starts by itself for .bat / .cmd, the behaviour
/// behind "BatBadBut"). PATHEXT is a cmd.exe / ShellExecute feature: CreateProcess never adds .cmd or .com, and never
/// runs a script for another interpreter (an extensionless bash script, .ps1, .py).
/// </para>
/// <para>
/// A faithful subset: a program is an .exe or .com (a PE image under another name would start too; erikterm never
/// relies on that), the 16-bit System directory and quoted names are left out, and trailing dots aren't stripped.
/// </para>
/// </summary>
internal static class WindowsLaunch
{
    /// <summary>Characters cmd.exe gives a meaning of its own when it re-parses a batch file's command line.</summary>
    public const string CmdMetacharacters = "\"&|<>^%!\r\n";

    /// <summary>
    /// The directories CreateProcess searches for a bare name, in its order: the application's directory, the current
    /// directory, System32, the Windows directory, then each PATH entry (separated by ';', quotes around one removed).
    /// </summary>
    public static List<string> SearchDirectories(string? applicationDirectory, string? currentDirectory, string? systemDirectory, string? windowsDirectory, string? path)
    {
        var dirs = new List<string>();
        foreach (string? d in (ReadOnlySpan<string?>)[applicationDirectory, currentDirectory, systemDirectory, windowsDirectory])
            if (!string.IsNullOrEmpty(d)) dirs.Add(d);
        foreach (string entry in (path ?? "").Split(';'))
        {
            string dir = entry.Trim();
            if (dir.Length >= 2 && dir[0] == '"' && dir[^1] == '"') dir = dir[1..^1];
            if (dir.Length > 0) dirs.Add(dir);
        }
        return dirs;
    }

    /// <summary>What CreateProcess would run for <paramref name="fileName"/> (Process.Start's FileName, UseShellExecute off).</summary>
    public static WindowsLaunchPlan Resolve(string fileName, IReadOnlyList<string> searchDirectories, Func<string, bool> exists)
    {
        string name = fileName.Trim(); // as Process.Start does
        if (name.Length == 0) return new(WindowsStart.NotFound, null, "no program named");
        int lastSeparator = name.AsSpan().LastIndexOfAny('\\', '/');
        bool hasDirectory = lastSeparator >= 0 || (name.Length >= 2 && name[1] == ':');
        bool hasExtension = name.AsSpan(lastSeparator + 1).Contains('.');

        if (hasDirectory)
            return exists(name) ? Classify(name) : new(WindowsStart.NotFound, null, $"{name} doesn't exist (CreateProcess adds no extension to a path)");
        string file = hasExtension ? name : name + ".exe";
        foreach (string dir in searchDirectories)
        {
            string candidate = Join(dir, file);
            if (exists(candidate)) return Classify(candidate);
        }
        return new(WindowsStart.NotFound, null, $"no {file} in the search path");
    }

    /// <summary>What Windows would do with <paramref name="psi"/>; see <see cref="Resolve"/>.</summary>
    public static WindowsLaunchPlan Of(ProcessStartInfo psi, IReadOnlyList<string> searchDirectories, Func<string, bool> exists) =>
        psi.UseShellExecute ? new(WindowsStart.ShellExecute, psi.FileName, null) : Resolve(psi.FileName, searchDirectories, exists);

    /// <summary>
    /// The arguments of <paramref name="psi"/> that wouldn't reach the program as they are: none when it starts directly
    /// (.NET quotes ArgumentList for the CRT's rules); through cmd.exe those holding a cmd metacharacter, which cmd may
    /// take as an operator, a variable or an escape instead (an argument like <c>x&amp;calc</c> runs calc).
    /// </summary>
    public static List<string> ReparsedArguments(WindowsLaunchPlan plan, ProcessStartInfo psi)
    {
        var risky = new List<string>();
        if (plan.How != WindowsStart.ThroughCmd) return risky;
        IEnumerable<string> args = psi.ArgumentList.Count > 0 ? psi.ArgumentList : [psi.Arguments];
        foreach (string a in args)
            if (a.AsSpan().IndexOfAny(CmdMetacharacters) >= 0) risky.Add(a);
        return risky;
    }

    /// <summary>True for a name CreateProcess hands to cmd.exe.</summary>
    public static bool IsBatchFile(string program) =>
        program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    private static WindowsLaunchPlan Classify(string file)
    {
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
            return new(WindowsStart.Direct, file, null);
        if (IsBatchFile(file)) return new(WindowsStart.ThroughCmd, file, null);
        string kind = Path.GetExtension(file) is { Length: > 0 } ext ? $"a {ext} file" : "a file without an extension";
        return new(WindowsStart.NotAProgram, file, $"{file} is {kind}: CreateProcess starts only .exe and .com programs (and .bat / .cmd through cmd.exe)");
    }

    /// <summary>A search directory plus a file name, with the separator the directory already uses (so a Linux temp directory works in tests).</summary>
    private static string Join(string dir, string file)
    {
        if (dir.EndsWith('\\') || dir.EndsWith('/')) return dir + file;
        return dir + (dir.Contains('/') && !dir.Contains('\\') ? "/" : "\\") + file;
    }
}
