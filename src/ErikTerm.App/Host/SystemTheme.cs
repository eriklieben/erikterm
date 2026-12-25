namespace ErikTerm.App.Host;

/// <summary>
/// Whether the system shows light or dark windows, for <c>color_scheme = { dark = "…", light = "…" }</c>. SDL knows:
/// AppsUseLightTheme on Windows, the application's appearance on macOS, the desktop portal's color-scheme on Linux, and
/// it sends SDL_EVENT_SYSTEM_THEME_CHANGED when that changes. Where it can't tell (no portal, a desktop without the
/// preference) the answer is dark.
/// </summary>
internal static class SystemTheme
{
    /// <summary>ERIKTERM_SYSTEM_THEME=light|dark: what to take the system for instead of asking it (tests, screenshots).</summary>
    public const string PretendVariable = "ERIKTERM_SYSTEM_THEME";

    /// <summary>SDL_SystemTheme: SDL_SYSTEM_THEME_LIGHT (0 is unknown, 2 is dark).</summary>
    private const int SdlLight = 1;

    /// <param name="sdlTheme">What SDL_GetSystemTheme returned.</param>
    /// <param name="pretend">The value of <see cref="PretendVariable"/>, which wins when it says light or dark.</param>
    public static bool IsLight(int sdlTheme, string? pretend) => Parse(pretend) ?? sdlTheme == SdlLight;

    /// <summary>"light" is true, "dark" is false, anything else is null.</summary>
    public static bool? Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "light" => true,
        "dark" => false,
        _ => null,
    };
}
