using ErikTerm.App.Integrations;
using ErikTerm.App.Security;

namespace ErikTerm.Tests;

/// <summary>
/// What a line break in a paste is: CR LF, LF and CR, each sent as one Enter, and nothing else
/// (<see cref="PasteSanitizer.LineBreakAt"/>). Form feed, U+0085, U+2028 and U+2029 are line endings to .NET's text
/// functions but not here: they never become Enter, and the question before a paste of several lines counts the
/// same line breaks that are sent.
/// </summary>
public class PasteLineBreakTests
{
    private const char Enter = '\r';

    /// <summary>The characters .NET's ReplaceLineEndings and EnumerateLines take for a line ending, besides CR and LF.</summary>
    public static IEnumerable<(char Character, bool Control)> OtherSeparators() =>
    [
        ('\u2028', false),   // line separator
        ('\u2029', false),   // paragraph separator
        ('\u0085', true),    // next line
        ('\f', true),        // form feed
        ('\v', true),        // vertical tab
    ];

    private static int Enters(string sent) => sent.Count(c => c is '\r' or '\n');

    // ---- The rule -------------------------------------------------------------------------------------

    [Test]
    [Arguments("a\nb", "a\rb")]
    [Arguments("a\r\nb", "a\rb")]
    [Arguments("a\rb", "a\rb")]
    [Arguments("a\n\rb", "a\r\rb")]         // LF then CR: two line breaks
    [Arguments("a\r\r\nb", "a\r\rb")]
    [Arguments("\n", "\r")]
    [Arguments("a\r\n", "a\r")]
    [Arguments("a\tb", "a\tb")]
    [Arguments("", "")]
    public async Task Cr_lf_lf_and_cr_each_become_one_enter(string text, string expected)
    {
        // Act
        string sent = PasteSanitizer.EnterForLineBreaks(text);

        // Assert
        await Assert.That(sent).IsEqualTo(expected);
        await Assert.That(PasteSanitizer.LineBreaks(text)).IsEqualTo(expected.Count(c => c == Enter));
    }

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task No_other_separator_is_a_line_break(char separator, bool control)
    {
        // Arrange
        string text = $"echo one{separator}touch x{separator}";

        // Act
        int breaks = PasteSanitizer.LineBreaks(text);
        string asEnter = PasteSanitizer.EnterForLineBreaks(text);

        // Assert
        await Assert.That(breaks).IsEqualTo(0);
        await Assert.That(asEnter).IsEqualTo(text);
        await Assert.That(PasteSanitizer.IsControl(separator)).IsEqualTo(control);
    }

    // ---- What is sent ---------------------------------------------------------------------------------

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task A_cleaned_paste_never_turns_another_separator_into_enter(char separator, bool control)
    {
        // Arrange
        string text = $"echo one{separator}touch x{separator}";

        // Act: into a program without bracketed paste, with paste_sanitize on (the default)
        var paste = PasteSanitizer.Prepare(text, bracketed: false, sanitize: true);

        // Assert: a control character is removed, a Unicode separator stays the character it is
        await Assert.That(Enters(paste.Text)).IsEqualTo(0);
        await Assert.That(paste.Text).IsEqualTo(control ? "echo onetouch x" : text);
        await Assert.That(paste.Removed).IsEqualTo(control ? 2 : 0);
    }

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task A_bracketed_paste_never_turns_another_separator_into_enter(char separator, bool control)
    {
        // Arrange
        string text = $"echo one{separator}touch x{separator}";

        // Act
        var paste = PasteSanitizer.Prepare(text, bracketed: true);

        // Assert
        await Assert.That(Enters(paste.Text)).IsEqualTo(0);
        await Assert.That(paste.Text).IsEqualTo(PasteSanitizer.BracketStart + (control ? "echo onetouch x" : text) + PasteSanitizer.BracketEnd);
    }

    [Test]
    [Arguments('\u2028')]
    [Arguments('\u2029')]
    [Arguments('\u0085')]
    [Arguments('\f')]
    [Arguments('\v')]
    public async Task With_cleaning_off_the_text_goes_as_it_is(char separator)
    {
        // Arrange: paste_sanitize = false means what it says: nothing is taken out and nothing is turned into Enter
        string text = $"echo one{separator}touch x{separator}";

        // Act
        var paste = PasteSanitizer.Prepare(text, bracketed: false, sanitize: false);

        // Assert
        await Assert.That(paste.Text).IsEqualTo(text);
        await Assert.That(paste.Removed).IsEqualTo(0);
    }

    [Test]
    public async Task With_cleaning_off_a_real_line_break_is_still_enter()
    {
        // Act
        var paste = PasteSanitizer.Prepare("one\ntwo\r\nthree\u2028four", bracketed: false, sanitize: false);

        // Assert
        await Assert.That(paste.Text).IsEqualTo("one\rtwo\rthree\u2028four");
    }

    [Test]
    public async Task Text_sent_on_purpose_can_still_press_enter()
    {
        // Arrange: erikterm cli send-text "make test\n" is a paste too

        // Act
        var plain = PasteSanitizer.Prepare("make test\n", bracketed: false);
        var bracketed = PasteSanitizer.Prepare("make test\n", bracketed: true);

        // Assert
        await Assert.That(plain.Text).IsEqualTo("make test\r");
        await Assert.That(bracketed.Text).IsEqualTo(PasteSanitizer.BracketStart + "make test\r" + PasteSanitizer.BracketEnd);
    }

    // ---- The question counts what is sent -------------------------------------------------------------

    /// <summary>Every text of up to four pieces: letters, the three line breaks and the other separators.</summary>
    private static List<string> Mixes()
    {
        string[] pieces = ["a", " ", "\r", "\n", "\r\n", "\u2028", "\u2029", "\u0085", "\f", "\v"];
        var texts = new List<string> { "" };
        for (int from = 0, length = 1; length <= 4; length++)
        {
            int count = texts.Count;
            for (int i = from; i < count; i++)
                foreach (string piece in pieces) texts.Add(texts[i] + piece);
            from = count;
        }
        return texts;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task The_line_breaks_counted_are_the_enters_sent(bool sanitize)
    {
        // Arrange
        var texts = Mixes();

        // Act: into a program without bracketed paste, where every Enter runs a line
        var differ = texts.Where(text => PasteSanitizer.LineBreaks(text) != Enters(PasteSanitizer.Prepare(text, bracketed: false, sanitize).Text)).ToList();

        // Assert
        await Assert.That(texts.Count).IsGreaterThan(10000);
        await Assert.That(differ).IsEmpty();
    }

    [Test]
    public async Task The_question_counts_a_line_for_every_enter_before_the_end()
    {
        // Arrange
        var texts = Mixes();

        // Act: the lines the question names, against the Enters sent before the last character that isn't one
        var differ = texts.Where(text =>
        {
            string sent = PasteSanitizer.Prepare(text, bracketed: false, sanitize: false).Text.TrimEnd(Enter);
            return PastePrompt.Lines(text) != (sent.Length == 0 ? 0 : Enters(sent) + 1);
        }).ToList();

        // Assert
        await Assert.That(differ).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task Text_with_another_separator_is_one_line_and_runs_nothing(char separator, bool control)
    {
        // Arrange
        string text = $"echo one{separator}touch x{separator}";

        // Act
        bool asks = PastePrompt.Asks(text, allBracketed: false, confirm: true);
        string sent = PasteSanitizer.Prepare(text, bracketed: false).Text;

        // Assert: no question, and rightly so: no Enter is sent
        await Assert.That(asks).IsFalse();
        await Assert.That(PastePrompt.Lines(text)).IsEqualTo(1);
        await Assert.That(Enters(sent)).IsEqualTo(0);
        await Assert.That(sent.Contains(separator)).IsEqualTo(!control);
    }

    [Test]
    public async Task A_real_line_break_next_to_another_separator_is_asked_about()
    {
        // Arrange
        const string text = "echo one\u2028still one\ntouch x";

        // Act
        bool asks = PastePrompt.Asks(text, allBracketed: false, confirm: true);
        var (title, detail) = PastePrompt.Texts("sh", 0, text);

        // Assert: two lines, and the first one shown is the whole first line that will be sent
        await Assert.That(asks).IsTrue();
        await Assert.That(title).IsEqualTo("Paste 2 lines into sh?");
        await Assert.That(detail).IsEqualTo("Every line break is sent as Enter. First line: echo one still one");
    }

    [Test]
    [Arguments("\n\r\n  \nreal line\nnext", "real line")]
    [Arguments("first\rsecond", "first")]
    [Arguments("first\r\nsecond", "first")]
    public async Task The_first_line_shown_ends_at_the_first_line_break(string text, string first)
    {
        // Act
        var (_, detail) = PastePrompt.Texts("sh", 0, text);

        // Assert
        await Assert.That(detail).IsEqualTo("Every line break is sent as Enter. First line: " + first);
    }

    // ---- The other ways text reaches a pane -----------------------------------------------------------

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task Dropped_text_stays_one_line(char separator, bool control)
    {
        // Arrange: text dragged from another program onto the pane
        string dropped = $"echo one{separator}touch x{separator}\ntail";

        // Act
        var (paths, text) = ShellQuote.FromDroppedText(dropped);
        string sent = PasteSanitizer.Prepare(text, bracketed: false).Text;

        // Assert
        await Assert.That(paths).IsNull();
        await Assert.That(Enters(sent)).IsEqualTo(0);
        await Assert.That(control || sent.Contains(separator)).IsTrue();
    }

    [Test]
    [MethodDataSource(nameof(OtherSeparators))]
    public async Task Text_sent_to_an_agent_is_submitted_once(char separator, bool control)
    {
        // Arrange
        string text = $"review this{separator}and this{separator}";

        // Act
        var (payload, _) = AgentSend.Payload(text, bracketed: false, sanitize: true, submit: true);

        // Assert: the one Enter is the submit at the end
        await Assert.That(Enters(payload)).IsEqualTo(1);
        await Assert.That(payload[^1]).IsEqualTo(Enter);
        await Assert.That(control || payload.Contains(separator)).IsTrue();
    }
}
