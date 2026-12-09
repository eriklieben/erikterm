namespace ErikTerm.App.Prompt;

/// <summary>
/// The init script kept in a file, so a new shell loads it without starting erikterm. <c>erikterm prompt init SHELL</c>
/// writes it each time it runs; the setup line sources the file when it is there and runs the init otherwise. The file
/// starts by checking that this erikterm binary is still the one that wrote it (zsh: its modification time and size,
/// zsh/stat; PowerShell: the same, to the tick; bash: not newer than the file) and runs the init again when it isn't (an
/// update). The script itself doesn't depend on the session (the hook finds the shell's facts itself), only on the binary.
/// <list type="bullet">
/// <item>zsh, bash: <c>$XDG_CACHE_HOME/erikterm/prompt-init.zsh</c> (else <c>~/.cache</c>), <c>prompt-init.bash</c></item>
/// <item>PowerShell: <c>[Environment]::GetFolderPath('LocalApplicationData')/erikterm/prompt-init.ps1</c> (Windows:
/// <c>%LOCALAPPDATA%\erikterm</c>), the folder PowerShell's setup line finds the same way (<see cref="LocalApplicationData"/>)</item>
/// </list>
/// fish has no cached file: its setup line pipes the init into source as before.
/// </summary>
internal static class PromptInitCache
{
    public const string FileName = "prompt-init";

    /// <summary>The cached script's path for <paramref name="shell"/>; null for fish, or when there is no folder for it.</summary>
    public static string? PathFor(PromptShell shell, Func<string, string?> env)
    {
        string? dir = shell switch
        {
            PromptShell.Zsh or PromptShell.Bash => UnixCacheDirectory(env),
            PromptShell.Pwsh => LocalApplicationData(env),
            _ => null,
        };
        if (dir is null) return null;
        string ext = shell switch { PromptShell.Zsh => "zsh", PromptShell.Bash => "bash", _ => "ps1" };
        return Path.Combine(dir, "erikterm", $"{FileName}.{ext}");
    }

    /// <summary>$XDG_CACHE_HOME, else $HOME/.cache: what the setup line's <c>${XDG_CACHE_HOME:-$HOME/.cache}</c> says.</summary>
    private static string? UnixCacheDirectory(Func<string, string?> env)
    {
        if (env("XDG_CACHE_HOME") is { Length: > 0 } cache) return cache;
        return env("HOME") is { Length: > 0 } home ? Path.Combine(home, ".cache") : null;
    }

    /// <summary>
    /// What <c>[Environment]::GetFolderPath('LocalApplicationData')</c> says in the shell (.NET's rule, from the environment):
    /// %LOCALAPPDATA% on Windows, ~/Library/Application Support on macOS, else $XDG_DATA_HOME or ~/.local/share.
    /// </summary>
    internal static string? LocalApplicationData(Func<string, string?> env)
    {
        if (OperatingSystem.IsWindows()) return env("LOCALAPPDATA") is { Length: > 0 } local ? local : null;
        if (env("HOME") is not { Length: > 0 } home) return null;
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Application Support");
        return env("XDG_DATA_HOME") is { Length: > 0 } data && Path.IsPathRooted(data) ? data : Path.Combine(home, ".local", "share");
    }

    /// <summary>The binary's last write time (ticks, UTC) and size; null when it can't be read.</summary>
    public static (long Ticks, long Size)? ExeStamp(string? exe)
    {
        if (exe is null) return null;
        try
        {
            var info = new FileInfo(exe);
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The file's contents: the check that the binary is unchanged, then <paramref name="script"/>.</summary>
    public static string Contents(PromptShell shell, string exe, (long Ticks, long Size) stamp, string script)
    {
        long seconds = new DateTimeOffset(stamp.Ticks, TimeSpan.Zero).ToUnixTimeSeconds();
        string check = shell switch
        {
            PromptShell.Zsh => ZshCheck.Replace("@STAMP@", $"{seconds} {stamp.Size}", StringComparison.Ordinal),
            PromptShell.Bash => BashCheck,
            _ => PwshCheck.Replace("@TICKS@", stamp.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("@SIZE@", stamp.Size.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
        };
        string quoted = shell == PromptShell.Pwsh ? PromptInit.PwshQuote(exe) : PromptInit.ShQuote(exe);
        string name = shell.ToString().ToLowerInvariant();
        return $"# erikterm prompt for {name}, written by `erikterm prompt init {name}` for the setup line. When erikterm changed\n"
            + "# since, the init runs again (and writes this file anew).\n"
            + check.Replace("@EXE@", quoted, StringComparison.Ordinal) + script + (shell == PromptShell.Pwsh ? "" : "true\n");
    }

    /// <summary>
    /// Writes the cached script for <paramref name="shell"/> when it differs from what is there (a temporary file moved over
    /// it, so a shell reading it meanwhile reads the old one whole). Quietly does nothing when it can't.
    /// </summary>
    public static void Write(PromptShell shell, string exe, string script, Func<string, string?> env)
    {
        if (PathFor(shell, env) is not { } path || ExeStamp(exe) is not { } stamp) return;
        string text = Contents(shell, exe, stamp, script);
        try
        {
            if (File.Exists(path) && File.ReadAllText(path) == text) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the setup line runs the init instead */ }
    }

    private const string ZshCheck = """
        typeset -gA __erikterm_prompt_bin=()
        if ! { zmodload -F zsh/stat b:zstat && zstat -H __erikterm_prompt_bin -- @EXE@ } 2>/dev/null \
            || [[ "$__erikterm_prompt_bin[mtime] $__erikterm_prompt_bin[size]" != '@STAMP@' ]]; then
          unset __erikterm_prompt_bin
          if [[ -x @EXE@ ]]; then eval "$(@EXE@ prompt init zsh)"; else eval "$(erikterm prompt init zsh)"; fi
          return 0
        fi
        unset __erikterm_prompt_bin

        """;

    private const string BashCheck = """
        if [[ ! -x @EXE@ || @EXE@ -nt ${BASH_SOURCE[0]} ]]; then
          if [[ -x @EXE@ ]]; then eval "$(@EXE@ prompt init bash)"; else eval "$(erikterm prompt init bash)"; fi
          return 0
        fi

        """;

    private const string PwshCheck = """
        # (No variables and no cmdlets on the way through: each first use of one costs a new PowerShell milliseconds.)
        if ([IO.File]::GetLastWriteTimeUtc(@EXE@).Ticks -ne @TICKS@ -or [IO.FileInfo]::new(@EXE@).Length -ne @SIZE@) {
            & $(if ([IO.File]::Exists(@EXE@)) { @EXE@ } else { 'erikterm' }) prompt init pwsh | Out-String | Invoke-Expression
            return
        }

        """;
}
