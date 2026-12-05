using ErikTerm.Config;

namespace ErikTerm.App.Profiles;

/// <summary>
/// A way to start a pane, ready to use: a detected shell (zsh from /etc/shells, PowerShell, a WSL distribution) or a
/// <c>[[profile]]</c> from the config, after merging the two (<see cref="ProfileCatalog.Merge"/>).
/// </summary>
internal sealed record ShellProfile
{
    public required string Name { get; init; }
    /// <summary>The program and its arguments; shell integration is added when it is a plain zsh, bash, fish or PowerShell.</summary>
    public required string[] Argv { get; init; }
    /// <summary>Where its panes start; null: where a new tab or split would start anyway.</summary>
    public string? Cwd { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    /// <summary>The colors of its panes; null: the window's.</summary>
    public ColorScheme? Scheme { get; init; }
    /// <summary>Shown before the title of a tab whose focused pane runs it.</summary>
    public string? Icon { get; init; }
    /// <summary>The color a tab it opens gets (a TabColors value).</summary>
    public string? Color { get; init; }
    /// <summary>Found on this machine (not only in the config).</summary>
    public bool Detected { get; init; }
    /// <summary>What the menus show next to the name: the program's path, or the distribution.</summary>
    public string Detail => string.Join(' ', Argv.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));

    /// <summary>The name of the program it starts ("wsl", "pwsh", "zsh"): a foreground process by that name is the profile itself.</summary>
    public string ProgramName => Session.RestorePrograms.NameOf(Argv[0]);
}
