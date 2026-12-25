using ErikTerm.App.Notifications;

namespace ErikTerm.App.Host;

/// <summary>
/// The one line a new user gets on the very first start, when there is no config file yet: which keys open the command
/// palette and the settings. It is a toast in the first window, not text in a pane (that would land in the scrollback
/// and in what programs read), and preferences.json remembers that it was shown, so it comes once.
/// </summary>
internal static class FirstStartHint
{
    /// <summary>How long the toast stays: long enough to read after the window has come up.</summary>
    public const int ShownMs = 12_000;

    /// <summary>
    /// "Ctrl+Shift+P: every action · Ctrl+,: settings", with the keys the bindings have now (macOS has its own, and so
    /// has a config that rebinds them). An action without a key is left out; null when neither has one.
    /// </summary>
    /// <param name="shortcutText">An action's key as the palette shows it, or null when it has none.</param>
    public static string? Text(Func<string, string?> shortcutText)
    {
        var parts = new List<string>(2);
        if (shortcutText("ActivateCommandPalette") is { } palette) parts.Add($"{palette}: every action");
        if (shortcutText("OpenSettings") is { } settings) parts.Add($"{settings}: settings");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    /// True once: there is no config file and the hint was never shown. It is remembered at once; when that can't be
    /// written, the hint comes again next time.
    /// </summary>
    public static bool Take(string configPath, string preferencesPath)
    {
        if (File.Exists(configPath)) return false;
        var prefs = PreferencesStore.Load(preferencesPath);
        if (prefs.FirstStartHintShown == true) return false;
        prefs.FirstStartHintShown = true;
        try
        {
            PreferencesStore.Save(preferencesPath, prefs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nowhere to remember it: showing the hint again is the lesser problem.
        }
        return true;
    }
}
