using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>mouse_hide_while_typing: typing hides the pointer, the mouse brings it back (Ui/TypingPointer.cs).</summary>
public class TypingPointerTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml, "cfg.toml", new LoadOptions());

    [Test]
    public async Task ThePointerStaysByDefault()
    {
        // Act
        var settings = new Settings();

        // Assert
        await Assert.That(settings.MouseHideWhileTyping).IsFalse();
    }

    [Test]
    public async Task TheConfigTurnsItOn()
    {
        // Act
        var result = Parse("mouse_hide_while_typing = true");

        // Assert
        await Assert.That(result.Settings.MouseHideWhileTyping).IsTrue();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task TheSettingsPageListsIt()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "mouse_hide_while_typing");

        // Assert
        await Assert.That(info).IsNotNull();
        await Assert.That(info!.Kind).IsEqualTo(SettingKind.Toggle);
    }

    [Test]
    public async Task TypingHidesThePointerOnceAndTheMouseShowsItAgain()
    {
        // Arrange
        var pointer = new TypingPointer();

        // Act: a walk-through, each step depends on the one before
        bool?[] steps =
        [
            pointer.Next(PointerInput.Typed, enabled: true),  // the first character hides it
            pointer.Next(PointerInput.Typed, enabled: true),  // the next ones change nothing
            pointer.Next(PointerInput.Other, enabled: true),  // nor does a resize or a key release
            pointer.Next(PointerInput.Mouse, enabled: true),  // the mouse shows it
            pointer.Next(PointerInput.Mouse, enabled: true),  // and moving on changes nothing
        ];

        // Assert
        await Assert.That(steps).IsEquivalentTo(new bool?[] { true, null, null, false, null }, CollectionOrdering.Matching);
        await Assert.That(pointer.Hidden).IsFalse();
    }

    [Test]
    public async Task WithTheSettingOffTypingLeavesThePointerAlone()
    {
        // Arrange
        var pointer = new TypingPointer();

        // Act
        bool? typed = pointer.Next(PointerInput.Typed, enabled: false);

        // Assert
        await Assert.That(typed).IsNull();
        await Assert.That(pointer.Hidden).IsFalse();
    }

    [Test]
    public async Task TurningTheSettingOffShowsAHiddenPointerAtTheNextInput()
    {
        // Arrange
        var pointer = new TypingPointer();
        pointer.Next(PointerInput.Typed, enabled: true);

        // Act: the config was reloaded with the setting off, and typing goes on
        bool? next = pointer.Next(PointerInput.Typed, enabled: false);

        // Assert
        await Assert.That(next).IsEqualTo(false);
        await Assert.That(pointer.Hidden).IsFalse();
    }
}

/// <summary>Clear Scrollback has a key outside macOS too.</summary>
public class ClearScrollbackKeyTests
{
    [Test]
    public async Task CtrlShiftKClearsTheScrollbackEverywhereAndCmdKOnMacOs()
    {
        // Act
        var everywhere = DefaultKeys.Table.Where(k => k.Action == "ClearScrollback").Select(k => k.Chord).ToList();
        var mac = DefaultKeys.MacTable.Where(k => k.Action == "ClearScrollback").Select(k => k.Chord).ToList();

        // Assert
        await Assert.That(everywhere).IsEquivalentTo(["CTRL+SHIFT+k"]);
        await Assert.That(mac).IsEquivalentTo(["SUPER+k"]);
    }

    [Test]
    public async Task NoOtherDefaultKeyUsesTheChord()
    {
        // Act
        int bound = DefaultKeys.Table.Count(k => k.Chord.Equals("CTRL+SHIFT+k", StringComparison.OrdinalIgnoreCase));

        // Assert
        await Assert.That(bound).IsEqualTo(1);
    }
}
