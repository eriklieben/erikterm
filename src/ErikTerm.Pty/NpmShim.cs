using System.Text;
using System.Text.RegularExpressions;

namespace ErikTerm.Pty;

/// <summary>What an npm .cmd shim runs: <see cref="Program"/> (an .exe) with <see cref="Arguments"/> before the shim's own.</summary>
public sealed record NpmShimTarget(string Program, IReadOnlyList<string> Arguments)
{
    /// <summary><paramref name="argv"/> (argv[0] the shim) as the target's argv: the program, its arguments, then argv[1..] unchanged.</summary>
    public string[] Argv(IReadOnlyList<string> argv) => [Program, .. Arguments, .. argv.Skip(1)];
}

/// <summary>
/// Reads the .cmd launcher npm writes for a package's command (npm's cmd-shim, https://github.com/npm/cmd-shim,
/// lib/index.js), so erikterm can start the program it runs itself instead of through cmd.exe, which would parse the
/// arguments again by its own rules (a prompt with <c>" &amp; | &lt; &gt; ^ %</c> in it). Strict: only the templates of
/// cmd-shim 5.0 to 9.0.2 are recognised, every other file gives null (it then stays a batch file). Nothing is run; the
/// file is read, at most <see cref="MaxBytes"/>. Two kinds of shim:
/// <list type="bullet">
/// <item>for a script with a shebang (<c>#!/usr/bin/env node</c>): the interpreter beside the shim (<c>%dp0%\node.exe</c>)
/// when it exists, else the one on PATH, with the shebang's arguments and the script;</item>
/// <item>for a file without one: that file, which erikterm starts only when it is an .exe.</item>
/// </list>
/// </summary>
public static partial class NpmShim
{
    /// <summary>The most of a .cmd file read: a cmd-shim launcher is well under 1 KB.</summary>
    public const int MaxBytes = 4096;

    /// <summary>The lines every cmd-shim launcher starts with (a subroutine that sets dp0, the shim's directory with a trailing backslash).</summary>
    private const string Head = "@ECHO off\nGOTO start\n:find_dp0\nSET dp0=%~dp0\nEXIT /b\n:start\nSETLOCAL\nCALL :find_dp0\n";

    /// <summary>
    /// The program <paramref name="cmdPath"/> runs, or null when it isn't a recognised cmd-shim launcher, the files it
    /// names don't exist (<paramref name="exists"/>), or its interpreter is neither beside it nor an .exe that
    /// <paramref name="findOnPath"/> finds.
    /// </summary>
    public static NpmShimTarget? Resolve(string cmdPath, Func<string, bool> exists, Func<string, string?> findOnPath)
    {
        if (!cmdPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || ReadText(cmdPath) is not { } text) return null;
        int separator = cmdPath.AsSpan().LastIndexOfAny('\\', '/');
        return separator < 0 ? null : Parse(text, cmdPath[..separator], exists, findOnPath);
    }

    /// <summary>The target of the launcher <paramref name="text"/> in <paramref name="directory"/> (see <see cref="Resolve"/>).</summary>
    public static NpmShimTarget? Parse(string text, string directory, Func<string, bool> exists, Func<string, string?> findOnPath)
    {
        string body = text.TrimStart('﻿').Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        if (!body.StartsWith(Head, StringComparison.Ordinal)) return null;
        body = body[Head.Length..];
        if (NativeShim().Match(body) is { Success: true } native)
        {
            string program = Join(directory, native.Groups["target"].Value);
            return exists(program) ? new NpmShimTarget(program, []) : null;
        }
        return ScriptShim().Match(body) is { Success: true } script ? Interpreted(script, directory, exists, findOnPath) : null;
    }

    private static NpmShimTarget? Interpreted(Match match, string directory, Func<string, bool> exists, Func<string, string?> findOnPath)
    {
        // cmd-shim up to 9.0.1 sets PATHEXT in the ELSE branch, 9.0.2 on the last line: exactly one of them.
        if (match.Groups["oldPathExt"].Success == match.Groups["newPathExt"].Success) return null;
        string[] options = match.Groups["args"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!options.All(o => SafeOption().IsMatch(o))) return null;
        string script = Join(directory, match.Groups["target"].Value);
        if (!exists(script)) return null;

        string name = match.Groups["prog"].Value;
        string beside = Join(directory, name + ".exe");
        string? program = exists(beside) ? beside : findOnPath(name);
        if (program is null || !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return new NpmShimTarget(program, [.. options, script]);
    }

    /// <summary>At most <see cref="MaxBytes"/> of the file as UTF-8 (cmd-shim writes it so), or null when it is longer or can't be read.</summary>
    private static string? ReadText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxBytes) return null;
            var buffer = new byte[MaxBytes];
            int read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The shim's directory plus a path relative to it (%dp0%\…), with the separator the directory already uses (so a Linux temp directory works in tests).</summary>
    private static string Join(string directory, string relative)
    {
        bool slashes = directory.Contains('/') && !directory.Contains('\\');
        string rest = slashes ? relative.Replace('\\', '/') : relative;
        return directory.TrimEnd('\\', '/') + (slashes ? "/" : "\\") + rest;
    }

    /// <summary>For a file without a shebang: <c>"%dp0%\node_modules\pkg\bin\tool.exe"   %*</c>.</summary>
    [GeneratedRegex("""\A"%dp0%\\(?<target>[^"%*?<>|\n]+\.(?i:exe))" +%\*\z""", RegexOptions.CultureInvariant)]
    private static partial Regex NativeShim();

    /// <summary>For a script with a shebang: the interpreter beside the shim or on PATH, then the script.</summary>
    [GeneratedRegex("""
        \A\n
        IF\ EXIST\ "%dp0%\\(?<prog>[A-Za-z0-9_.-]+)\.exe"\ \(\n
        \ \ SET\ "_prog=%dp0%\\\k<prog>\.exe"\n
        \)\ ELSE\ \(\n
        \ \ SET\ "_prog=\k<prog>"\n
        (?<oldPathExt>\ \ SET\ PATHEXT=%PATHEXT:;\.JS;=;%\n)?
        \)\n
        \n
        endLocal\ &\ goto\ \#_undefined_\#\ 2>NUL\ \|\|\ title\ %COMSPEC%\ &\ (?<newPathExt>set\ PATHEXT=%PATHEXT:;\.JS;=;%\ &\ )?
        "%_prog%"\ (?<args>[^"%\n]*)\ "%dp0%\\(?<target>[^"%*?<>|\n]+)"\ %\*
        \z
        """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ScriptShim();

    /// <summary>A shebang argument passed on as it is: no quotes, spaces or characters cmd would have treated specially.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9_=.:,/+@-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeOption();
}
