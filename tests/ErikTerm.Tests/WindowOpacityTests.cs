using ErikTerm.App.Chrome;
using ErikTerm.Config;

namespace ErikTerm.Tests;

public class WindowOpacityTests
{
    [Test]
    [Arguments(true, true, 0.75f)] // the blur is there
    [Arguments(false, true, 1f)] // Windows took it away
    [Arguments(false, false, 0.75f)] // the compositor's blur stays
    public async Task ABackgroundWindowIsSolidOnlyWhenItLosesItsBlur(bool focused, bool losesBlur, float expected)
    {
        // Arrange
        var settings = new Settings { WindowBackgroundOpacity = 0.75 };

        // Act
        float opacity = WindowBackdrop.OpacityFor(settings, focused, losesBlur);

        // Assert
        await Assert.That(opacity).IsEqualTo(expected);
    }

    [Test]
    [Arguments(true, 0.75f)]
    [Arguments(false, 0.5f)]
    public async Task TheSettingDecidesForABackgroundWindow(bool focused, float expected)
    {
        // Arrange
        var settings = SettingsLoader.Parse("window_background_opacity = 0.75\nwindow_unfocused_opacity = 0.5").Settings;

        // Act
        float opacity = WindowBackdrop.OpacityFor(settings, focused, losesBlur: true);

        // Assert
        await Assert.That(opacity).IsEqualTo(expected);
    }
}
