using ErikTerm.App.Native;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The renderer setting: what SDL is asked for, and what happens when it can't have it.</summary>
public class RendererChoiceTests
{
    [Test]
    [Arguments("auto", true, null)]
    [Arguments("vulkan", true, "vulkan")]
    [Arguments("opengl", true, "opengl")]
    [Arguments("vulkan", false, null)]
    [Arguments("opengl", false, null)]
    public async Task Only_Linux_asks_for_a_renderer_by_name(string setting, bool linux, string? expected)
    {
        // Act
        string? driver = RendererChoice.Driver(setting, linux);

        // Assert
        await Assert.That(driver).IsEqualTo(expected);
    }

    [Test]
    public async Task The_renderer_asked_for_is_used_when_it_can_be_made()
    {
        // Arrange
        var asked = new List<string?>();

        // Act
        nint renderer = RendererChoice.Create("vulkan", name => { asked.Add(name); return 7; }, () => "");

        // Assert
        await Assert.That(renderer).IsEqualTo((nint)7);
        await Assert.That(asked).IsEquivalentTo(new List<string?> { "vulkan" });
    }

    [Test]
    public async Task Without_a_driver_for_it_SDL_picks_one()
    {
        // Arrange
        var asked = new List<string?>();

        // Act
        nint renderer = RendererChoice.Create("vulkan", name => { asked.Add(name); return name is null ? 9 : 0; }, () => "no driver");

        // Assert
        await Assert.That(renderer).IsEqualTo((nint)9);
        await Assert.That(asked).IsEquivalentTo(new List<string?> { "vulkan", null });
    }

    [Test]
    [Arguments("renderer = \"vulkan\"", "vulkan", 0)]
    [Arguments("", "auto", 0)]
    [Arguments("renderer = \"directx\"", "auto", 1)]
    public async Task The_setting_is_read_and_checked(string toml, string expected, int warnings)
    {
        // Act
        var result = SettingsLoader.Parse(toml);

        // Assert
        await Assert.That(result.Settings.Renderer).IsEqualTo(expected);
        await Assert.That(result.Diagnostics.Count).IsEqualTo(warnings);
    }
}
