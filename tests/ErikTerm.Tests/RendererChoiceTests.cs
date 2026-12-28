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
    [Arguments("auto", true, "vulkan")]
    [Arguments("opengl", true, "opengl")]
    [Arguments("auto", false, null)]
    public async Task Auto_is_Vulkan_where_that_is_preferred(string setting, bool linux, string? expected)
    {
        // Act
        string? driver = RendererChoice.Driver(setting, linux, prefersVulkan: true);

        // Assert
        await Assert.That(driver).IsEqualTo(expected);
    }

    [Test]
    [Arguments("0x1002", "radeon_icd.json", true)]
    [Arguments("0x1002", "radeon_icd.x86_64.json", true)]
    [Arguments("0x1002 0x1002", "radeon_icd.json", true)]
    [Arguments("0x1002 0x10de", "radeon_icd.json", false)] // an NVIDIA card too
    [Arguments("0x8086", "radeon_icd.json", false)]
    [Arguments("0x1002", "lvp_icd.json", false)] // only the software driver
    [Arguments("", "radeon_icd.json", false)]
    public async Task Vulkan_is_preferred_with_only_AMD_cards_and_their_driver(string vendors, string driver, bool expected)
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("erikterm-gpu-").FullName;
        string drm = Path.Combine(dir, "drm"), drivers = Path.Combine(dir, "icd.d");
        Directory.CreateDirectory(drm);
        Directory.CreateDirectory(drivers);
        await File.WriteAllTextAsync(Path.Combine(drivers, driver), "{}");
        int card = 128;
        foreach (string vendor in vendors.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string device = Path.Combine(drm, $"renderD{card++}", "device");
            Directory.CreateDirectory(device);
            await File.WriteAllTextAsync(Path.Combine(device, "vendor"), vendor + "\n");
        }

        // Act
        bool prefers = RendererChoice.PrefersVulkan(drm, [Path.Combine(dir, "missing"), drivers]);

        // Assert
        await Assert.That(prefers).IsEqualTo(expected);
        Directory.Delete(dir, recursive: true);
    }

    [Test]
    public async Task A_computer_without_a_list_of_cards_gets_no_Vulkan_by_itself()
    {
        // Act
        bool prefers = RendererChoice.PrefersVulkan("/nowhere/drm", ["/nowhere/icd.d"]);

        // Assert
        await Assert.That(prefers).IsFalse();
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
