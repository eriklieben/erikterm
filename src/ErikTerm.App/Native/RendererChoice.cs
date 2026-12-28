namespace ErikTerm.App.Native;

/// <summary>
/// The <c>renderer</c> setting (Linux): which of SDL's renderers draws a window. SDL's own pick is OpenGL there. Vulkan
/// draws the same with less memory, but depends more on the driver, so "auto" only asks for it where all graphics cards
/// are AMD's and Mesa's driver for them is installed (<see cref="PrefersVulkan"/>).
/// </summary>
internal static class RendererChoice
{
    private const string Vulkan = "vulkan";
    private const string AmdVendor = "0x1002";

    private static readonly Lazy<bool> s_prefersVulkan = new(() => OperatingSystem.IsLinux()
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SDL_RENDER_DRIVER")) // the user's own choice for SDL programs
        && PrefersVulkan("/sys/class/drm", ["/usr/share/vulkan/icd.d", "/etc/vulkan/icd.d", "/usr/local/share/vulkan/icd.d"]));

    /// <summary>SDL's name for the renderer to ask for, or null to let SDL pick (and follow $SDL_RENDER_DRIVER).</summary>
    public static string? Driver(string setting, bool linux, bool prefersVulkan = false)
    {
        if (!linux) return null;
        if (setting is Vulkan or "opengl") return setting;
        return prefersVulkan ? Vulkan : null;
    }

    /// <summary>
    /// Whether every graphics card is AMD's and its Vulkan driver is installed. Without that driver Vulkan could be
    /// Mesa's software one, which is much slower than OpenGL on the card.
    /// </summary>
    internal static bool PrefersVulkan(string drm, IReadOnlyList<string> driverFolders)
    {
        try
        {
            string[] cards = Directory.Exists(drm) ? Directory.GetFileSystemEntries(drm, "renderD*") : [];
            return cards.Length > 0
                && Array.TrueForAll(cards, card => File.ReadAllText(Path.Combine(card, "device", "vendor")).Trim() == AmdVendor)
                && driverFolders.Any(folder => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "radeon_icd*.json").Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A renderer for <paramref name="window"/>: the one asked for, else SDL's pick; 0 when neither can be made.</summary>
    public static nint Create(nint window, string setting) =>
        Create(Driver(setting, OperatingSystem.IsLinux(), s_prefersVulkan.Value), name => Sdl.CreateRenderer(window, name), Sdl.GetError, chosen: setting == Vulkan);

    /// <param name="chosen">The user asked for this renderer, so not getting it is worth a line.</param>
    internal static nint Create(string? driver, Func<string?, nint> create, Func<string> error, bool chosen = true)
    {
        if (driver is null) return create(null);
        nint renderer = create(driver);
        if (renderer != 0) return renderer;
        if (chosen) Console.Error.WriteLine($"erikterm: renderer = \"{driver}\" isn't available here ({error()}); using the default");
        return create(null);
    }
}
