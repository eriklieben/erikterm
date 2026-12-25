namespace ErikTerm.App.Integrations;

/// <summary>Which shell syntax a pane's program speaks, as far as quoting and changing directory go.</summary>
internal enum ShellSyntax { Posix, Fish, PowerShell, Cmd, Nu }

/// <summary>The command that changes a shell to a directory, quoted for that shell ("Go to: dir" in the palette).</summary>
internal static class ShellCd
{
    private static readonly string[] Names = ["bash", "zsh", "sh", "dash", "ksh", "ash", "fish", "nu", "pwsh", "powershell", "cmd"];

    /// <summary>A program name without directory and <c>.exe</c>, lower-cased, without a login shell's leading dash.</summary>
    private static string Plain(string program)
    {
        string name = program.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal)) name = name[..^4];
        return name.TrimStart('-');
    }

    /// <summary>Whether the program is a shell we know how to talk to.</summary>
    public static bool IsShell(string? program) => program is { Length: > 0 } && Names.Contains(Plain(program));

    public static ShellSyntax Detect(string? program)
    {
        if (program is null) return ShellSyntax.Posix;
        return Plain(program) switch
        {
            "fish" => ShellSyntax.Fish,
            "pwsh" or "powershell" => ShellSyntax.PowerShell,
            "cmd" => ShellSyntax.Cmd,
            "nu" => ShellSyntax.Nu,
            _ => ShellSyntax.Posix,
        };
    }

    /// <summary>The line to type, or null for a path that can't be typed (control characters: a newline would run what follows it).</summary>
    public static string? Command(string directory, ShellSyntax shell) => Quoted(directory, shell) is not { } quoted ? null : shell switch
    {
        ShellSyntax.Fish or ShellSyntax.Nu => "cd " + quoted, // fish's cd takes no "--" reliably
        ShellSyntax.PowerShell => "Set-Location -LiteralPath " + quoted,
        ShellSyntax.Cmd => "cd /d " + quoted,
        _ => "cd -- " + quoted,
    };

    /// <summary>
    /// <paramref name="path"/> as one quoted word in the shell's own syntax, or null when it can't be written there.
    /// Each shell has its own quotes, and what is safe in one ends the word in another, so every path erikterm types
    /// for a shell (the cd line, dropped files) is quoted here.
    /// </summary>
    public static string? Quoted(string path, ShellSyntax shell)
    {
        if (path.Length == 0 || path.Any(Security.PasteSanitizer.IsControl)) return null;
        return shell switch
        {
            // In fish's single quotes \ and ' are the two characters that need escaping.
            ShellSyntax.Fish => $"'{path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}'",
            ShellSyntax.PowerShell => PowerShellQuote.Literal(path),
            // Nothing escapes a quote in cmd's double quotes, and %NAME% is replaced inside them too, by whatever
            // the variable holds: with two percent signs the word may not name the path it was written for.
            ShellSyntax.Cmd => path.Contains('"') || path.Count('%') > 1 ? null : $"\"{path}\"",
            // A raw string has no escapes at all; only its own terminator can't appear inside.
            ShellSyntax.Nu => path.Contains("'#", StringComparison.Ordinal)
                ? $"\"{path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
                : $"r#'{path}'#",
            _ => $"'{path.Replace("'", "'\\''", StringComparison.Ordinal)}'",
        };
    }
}
