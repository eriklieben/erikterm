namespace ErikTerm.App.Native;

/// <summary>
/// The <c>renderer</c> setting (Linux): which of SDL's renderers draws a window. SDL's own pick is OpenGL there. Vulkan
/// draws the same with less memory, but depends more on the driver, so it is only used when asked for.
/// </summary>
internal static class RendererChoice
{
    /// <summary>SDL's name for the renderer to ask for, or null to let SDL pick (and follow $SDL_RENDER_DRIVER).</summary>
    public static string? Driver(string setting, bool linux) => linux && setting is "vulkan" or "opengl" ? setting : null;

    /// <summary>A renderer for <paramref name="window"/>: the one asked for, else SDL's pick; 0 when neither can be made.</summary>
    public static nint Create(nint window, string setting) => Create(Driver(setting, OperatingSystem.IsLinux()), name => Sdl.CreateRenderer(window, name), Sdl.GetError);

    internal static nint Create(string? driver, Func<string?, nint> create, Func<string> error)
    {
        if (driver is null) return create(null);
        nint renderer = create(driver);
        if (renderer != 0) return renderer;
        Console.Error.WriteLine($"erikterm: renderer = \"{driver}\" isn't available here ({error()}); using the default");
        return create(null);
    }
}
