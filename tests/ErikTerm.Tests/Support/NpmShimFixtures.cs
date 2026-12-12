namespace ErikTerm.Tests;

/// <summary>
/// The .cmd launchers npm writes for a package's command, copied from npm's cmd-shim (https://github.com/npm/cmd-shim,
/// lib/index.js, writeShim_) and checked against the files cmd-shim itself wrote for a test package: the same text, CRLF
/// line ends. <c>{prog}</c>, <c>{args}</c> and <c>{target}</c> are what cmd-shim puts in: the shebang's program and
/// arguments, and the script relative to the shim.
/// </summary>
internal static class NpmShimFixtures
{
    private const string Head =
        "@ECHO off\r\n" +
        "GOTO start\r\n" +
        ":find_dp0\r\n" +
        "SET dp0=%~dp0\r\n" +
        "EXIT /b\r\n" +
        ":start\r\n" +
        "SETLOCAL\r\n" +
        "CALL :find_dp0\r\n";

    /// <summary>cmd-shim 9.0.2 (npm's current), a script with a shebang: PATHEXT is set on the last line.</summary>
    public const string Shebang902 = Head +
        "\r\n" +
        "IF EXIST \"%dp0%\\{prog}.exe\" (\r\n" +
        "  SET \"_prog=%dp0%\\{prog}.exe\"\r\n" +
        ") ELSE (\r\n" +
        "  SET \"_prog={prog}\"\r\n" +
        ")\r\n" +
        "\r\n" +
        "endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & " +
        "set PATHEXT=%PATHEXT:;.JS;=;% & \"%_prog%\" {args} \"%dp0%\\{target}\" %*\r\n";

    /// <summary>cmd-shim 5.0.0 to 9.0.1 (npm 8 to 11), a script with a shebang: PATHEXT is set in the ELSE branch.</summary>
    public const string Shebang500 = Head +
        "\r\n" +
        "IF EXIST \"%dp0%\\{prog}.exe\" (\r\n" +
        "  SET \"_prog=%dp0%\\{prog}.exe\"\r\n" +
        ") ELSE (\r\n" +
        "  SET \"_prog={prog}\"\r\n" +
        "  SET PATHEXT=%PATHEXT:;.JS;=;%\r\n" +
        ")\r\n" +
        "\r\n" +
        "endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & " +
        "\"%_prog%\" {args} \"%dp0%\\{target}\" %*\r\n";

    /// <summary>cmd-shim 5.0.0 to 9.0.2, a file without a shebang (an .exe in the package): <c>{prog} {args} {target} %*</c> with the last two empty.</summary>
    public const string Native = Head + "\"%dp0%\\{target}\"   %*\r\n";

    /// <summary>A launcher from <paramref name="template"/>, with the shebang's <paramref name="prog"/> and <paramref name="args"/> (trimmed, as cmd-shim does).</summary>
    public static string Shim(string template, string target, string prog = "node", string args = "") =>
        template.Replace("{prog}", prog, StringComparison.Ordinal).Replace("{args}", args.Trim(), StringComparison.Ordinal)
            .Replace("{target}", target, StringComparison.Ordinal);
}
