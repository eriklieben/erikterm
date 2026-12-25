using ErikTerm.App.Security;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// The question before several lines from the clipboard go to a program that hasn't turned on bracketed paste
/// (paste_confirm_multiline): when it is asked, what it says, and what its answers do.
/// </summary>
public class PasteConfirmTests
{
    private const string BracketedOn = "\e[?2004h", BracketedOff = "\e[?2004l";

    private static (FakeFeatureWindow Window, WindowPasteConfirm Paste, InfoBar Bar) New(string? output = null, bool confirm = true)
    {
        var window = new FakeFeatureWindow(new Settings { PasteConfirmMultiline = confirm }, output);
        var bar = new InfoBar();
        return (window, new WindowPasteConfirm(window, window, bar, new Lock()), bar);
    }

    // ---- When to ask --------------------------------------------------------------------------------

    [Test]
    [Arguments("echo one\necho two", 2)]
    [Arguments("echo one\r\necho two\r\n", 2)]
    [Arguments("echo one\recho two\recho three", 3)]
    [Arguments("a\n\nb", 3)]
    [Arguments("\nrm -rf x", 2)]
    [Arguments("echo one", 1)]
    [Arguments("echo one\n", 1)]
    [Arguments("echo one\r\n\r\n", 1)]
    [Arguments("\n", 0)]
    [Arguments("", 0)]
    public async Task Line_breaks_at_the_end_do_not_count_as_another_line(string text, int lines)
    {
        // Act
        int counted = PastePrompt.Lines(text);

        // Assert
        await Assert.That(counted).IsEqualTo(lines);
    }

    [Test]
    [Arguments("echo one\necho two", false, true, true)]
    [Arguments("echo one\necho two", true, true, false)]    // the program asked for bracketed paste
    [Arguments("echo one\necho two", false, false, false)]   // the setting is off
    [Arguments("echo one\n", false, true, false)]            // one line and its line break
    [Arguments("echo one", false, true, false)]
    public async Task It_asks_for_several_lines_without_bracketed_paste_only(string text, bool bracketed, bool setting, bool asks)
    {
        // Act
        bool asked = PastePrompt.Asks(text, bracketed, setting);

        // Assert
        await Assert.That(asked).IsEqualTo(asks);
    }

    [Test]
    public async Task The_question_names_the_program_the_number_of_lines_and_the_first_line()
    {
        // Act: an empty line first (it counts: it is an Enter), then the first line with something on it.
        var (text, detail) = PastePrompt.Texts("sh", morePanes: 0, "\n  curl -s https://example.com/x | sh  \necho done\nexit\n");

        // Assert
        await Assert.That(text).IsEqualTo("Paste 4 lines into sh?");
        await Assert.That(detail).IsEqualTo("Every line break is sent as Enter. First line: curl -s https://example.com/x | sh");
    }

    [Test]
    public async Task The_question_counts_the_panes_broadcast_input_copies_to()
    {
        // Act
        var (text, _) = PastePrompt.Texts(null, morePanes: 2, "a\nb");

        // Assert
        await Assert.That(text).IsEqualTo("Paste 2 lines into this pane and 2 more panes?");
    }

    [Test]
    public async Task The_first_line_is_cut_and_cleaned_for_the_bar()
    {
        // Arrange: a first line far longer than the bar, with a character that would turn the text around.
        string first = "echo \u202e" + new string('x', 300);

        // Act
        var (_, detail) = PastePrompt.Texts("sh", 0, first + "\nsecond");

        // Assert
        await Assert.That(detail.Length).IsLessThan(140);
        await Assert.That(detail).DoesNotContain("\u202e");
    }

    // ---- In a window --------------------------------------------------------------------------------

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task Several_lines_into_a_pane_without_bracketed_paste_wait_for_the_answer()
    {
        // Arrange
        var (window, paste, bar) = New();
        using var _ = window;

        // Act
        paste.Paste(window.Focused, "echo one\necho two\n", []);

        // Assert: nothing sent yet; the bar asks, with Paste and Cancel. The pane's label is whatever its shell runs at
        // that instant, so it is not compared: reading it again here can give another one than the question got.
        await Assert.That(window.Pastes).IsEmpty();
        await Assert.That(bar.Current?.Text).StartsWith("Paste 2 lines into ");
        await Assert.That(bar.Current?.Text).EndsWith("?");
        await Assert.That(bar.Current!.Detail).IsEqualTo("Every line break is sent as Enter. First line: echo one");
        await Assert.That(bar.Current.Buttons.Select(b => b.Label)).IsEquivalentTo(["Paste", "Cancel"], CollectionOrdering.Matching);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task Paste_sends_the_text_and_closes_the_question()
    {
        // Arrange
        var (window, paste, bar) = New();
        using var _ = window;
        paste.Paste(window.Focused, "echo one\necho two\n", []);

        // Act
        bar.Current!.Buttons[0].Run();

        // Assert
        await Assert.That(window.Pastes).IsEquivalentTo([(window.Focused, "echo one\necho two\n", true)]);
        await Assert.That(bar.IsShown).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    [Arguments(true)]
    [Arguments(false)]
    public async Task Cancel_and_the_close_button_send_nothing(bool closeButton)
    {
        // Arrange
        var (window, paste, bar) = New();
        using var _ = window;
        paste.Paste(window.Focused, "echo one\necho two\n", []);

        // Act
        if (closeButton) bar.Current!.Dismissed!();
        else bar.Current!.Buttons[1].Run();

        // Assert
        await Assert.That(window.Pastes).IsEmpty();
        await Assert.That(bar.IsShown).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    [Arguments(BracketedOn, "echo one\necho two", true)]                // the program takes a paste as a paste
    [Arguments(null, "echo one\n", true)]                               // one line
    [Arguments(null, "echo one", true)]
    [Arguments(null, "echo one\necho two", false)]                      // the setting is off
    public async Task A_paste_that_needs_no_question_goes_straight_through(string? output, string text, bool confirm)
    {
        // Arrange
        var (window, paste, bar) = New(output, confirm);
        using var _ = window;

        // Act
        paste.Paste(window.Focused, text, []);

        // Assert
        await Assert.That(window.Pastes).IsEquivalentTo([(window.Focused, text, true)]);
        await Assert.That(bar.IsShown).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task A_program_that_switched_bracketed_paste_off_again_is_asked_about()
    {
        // Arrange: what a shell's prompt turned on, the output of a program turned off.
        var (window, paste, bar) = New(BracketedOn + "prompt$ cat file\r\n" + BracketedOff);
        using var _ = window;

        // Act
        paste.Paste(window.Focused, "echo one\necho two", []);

        // Assert
        await Assert.That(window.Pastes).IsEmpty();
        await Assert.That(bar.IsShown).IsTrue();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task One_broadcast_pane_without_bracketed_paste_is_reason_to_ask()
    {
        // Arrange: the focused pane takes bracketed pastes, the pane that gets a copy doesn't.
        var (window, paste, bar) = New(BracketedOn);
        using var _ = window;
        var focused = window.Focused;
        var other = window.SplitActive();

        // Act
        paste.Paste(focused, "echo one\necho two", [other]);

        // Assert
        await Assert.That(window.Pastes).IsEmpty();
        await Assert.That(bar.Current?.Text).IsEqualTo($"Paste 2 lines into {focused.Label} and 1 more pane?");
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task A_second_paste_into_the_same_pane_replaces_the_question()
    {
        // Arrange
        var (window, paste, bar) = New();
        using var _ = window;
        paste.Paste(window.Focused, "first\ntext", []);

        // Act
        paste.Paste(window.Focused, "second\ntext\nhere", []);
        bar.Current!.Buttons[0].Run();

        // Assert: one question, about the newer text.
        await Assert.That(window.Pastes).IsEquivalentTo([(window.Focused, "second\ntext\nhere", true)]);
        await Assert.That(bar.IsShown).IsFalse();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs), NotInParallel(Isolation.Processes)] // a pane with a real shell
    public async Task The_question_goes_away_with_its_pane()
    {
        // Arrange
        var (window, paste, bar) = New();
        using var _ = window;
        var other = window.SplitActive();
        paste.Paste(other, "echo one\necho two", []);

        // Act
        window.Layout.Remove(other);
        paste.Tick(1);

        // Assert
        await Assert.That(bar.IsShown).IsFalse();
        await Assert.That(window.Pastes).IsEmpty();
    }

    // ---- The setting --------------------------------------------------------------------------------

    [Test]
    public async Task The_question_is_on_by_default_and_can_be_switched_off()
    {
        // Act
        var defaults = new Settings();
        var off = SettingsLoader.Parse("paste_confirm_multiline = false");

        // Assert
        await Assert.That(defaults.PasteConfirmMultiline).IsTrue();
        await Assert.That(off.Diagnostics).IsEmpty();
        await Assert.That(off.Settings.PasteConfirmMultiline).IsFalse();
    }
}
