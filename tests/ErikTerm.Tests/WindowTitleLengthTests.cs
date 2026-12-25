using System.Globalization;
using System.Text;
using ErikTerm.Core;

namespace ErikTerm.Tests;

/// <summary>
/// A title is kept and handed to the window at a bounded length (<see cref="TitleText"/>): a program may send 64 KiB
/// of it, and a Wayland compositor ends the connection of a client whose message is over 4096 bytes. The cut never
/// splits a character, and every title that reaches SDL goes through it.
/// </summary>
public class WindowTitleLengthTests
{
    private static int Utf8(string s) => Encoding.UTF8.GetByteCount(s);

    private static Terminal Feed(Terminal t, string s)
    {
        t.Feed(Encoding.UTF8.GetBytes(s));
        return t;
    }

    /// <summary>Whether every surrogate in <paramref name="s"/> has its other half next to it.</summary>
    private static bool WellFormed(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsLowSurrogate(s[i])) return false;
            if (char.IsHighSurrogate(s[i]) && (++i >= s.Length || !char.IsLowSurrogate(s[i]))) return false;
        }
        return true;
    }

    // ---- The cut ------------------------------------------------------------------------------------

    [Test]
    public async Task The_limit_is_well_under_what_a_wayland_message_holds()
    {
        // Arrange: a Wayland message is at most 4096 bytes: an 8-byte header, the string's 4-byte length, the
        // string with its end marker, padded to 4 bytes.
        const int waylandMessage = 4096, header = 8, length = 4, endAndPadding = 4;

        // Act
        int limit = TitleText.MaxUtf8Bytes;
        int message = header + length + limit + endAndPadding;

        // Assert: about half the room is left for a compositor that passes the title on with words of its own
        await Assert.That(limit).IsEqualTo(2048);
        await Assert.That(message).IsLessThan(waylandMessage * 2 / 3);
    }

    [Test]
    [Arguments("")]
    [Arguments("zsh")]
    [Arguments("~/src/erikterm — nvim")]
    public async Task A_title_that_fits_is_returned_as_it_is(string title)
    {
        // Act
        string cut = TitleText.Fit(title);

        // Assert: the same instance, so nothing is copied on the way every title takes
        await Assert.That(ReferenceEquals(cut, title)).IsTrue();
    }

    [Test]
    public async Task A_title_exactly_at_the_limit_is_kept_whole()
    {
        // Arrange
        string title = new('a', TitleText.MaxUtf8Bytes);

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(ReferenceEquals(cut, title)).IsTrue();
    }

    [Test]
    [Arguments(2049)]
    [Arguments(4096)]
    [Arguments(5000)]
    [Arguments(65000)]
    public async Task A_long_ascii_title_is_cut_to_the_limit(int length)
    {
        // Arrange
        string title = new('a', length);

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(Utf8(cut)).IsEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(title.StartsWith(cut, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("é", 2048)]      // two bytes each: 1024 fit exactly
    [Arguments("文", 2046)]     // three bytes each: 682 fit, the 683rd would be cut in two
    [Arguments("😀", 2048)]     // four bytes each, two UTF-16 units: 512 fit
    public async Task The_limit_counts_bytes_of_utf8_not_characters(string character, int expectedBytes)
    {
        // Arrange
        string title = string.Concat(Enumerable.Repeat(character, 3000));

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(Utf8(cut)).IsEqualTo(expectedBytes);
        await Assert.That(WellFormed(cut)).IsTrue();
        await Assert.That(title.StartsWith(cut, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task A_surrogate_pair_is_never_split(int lead)
    {
        // Arrange: the lead moves where the limit falls inside an emoji
        string title = new string('a', lead) + string.Concat(Enumerable.Repeat("😀", 1000));

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(WellFormed(cut)).IsTrue();
        await Assert.That(Utf8(cut)).IsEqualTo(lead + 4 * ((TitleText.MaxUtf8Bytes - lead) / 4));
    }

    [Test]
    public async Task A_base_character_keeps_its_combining_marks()
    {
        // Arrange: "e" + U+0301 is three bytes; with one byte in front the limit falls between the two
        string title = "a" + string.Concat(Enumerable.Repeat("e\u0301", 1000));

        // Act
        string cut = TitleText.Fit(title);

        // Assert: it ends after a mark, not after a bare "e"
        await Assert.That(cut[^1]).IsEqualTo('\u0301');
        await Assert.That(Utf8(cut)).IsEqualTo(1 + 3 * 682);
    }

    [Test]
    public async Task An_emoji_made_of_joined_parts_is_kept_or_dropped_whole()
    {
        // Arrange: a family of three, joined with U+200D: one character of 18 bytes
        const string family = "👨\u200d👩\u200d👧";
        string title = "ab" + string.Concat(Enumerable.Repeat(family, 500));

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(cut.EndsWith(family, StringComparison.Ordinal)).IsTrue();
        await Assert.That(new StringInfo(cut).LengthInTextElements).IsEqualTo(2 + (TitleText.MaxUtf8Bytes - 2) / Utf8(family));
    }

    [Test]
    public async Task One_character_with_more_marks_than_fit_still_gives_a_title()
    {
        // Arrange: a single base character under 3000 marks is one character of 6001 bytes
        string title = "e" + new string('\u0301', 3000);

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(cut.Length).IsGreaterThan(0);
        await Assert.That(Utf8(cut)).IsLessThanOrEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(title.StartsWith(cut, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Half_a_surrogate_pair_in_the_title_does_not_break_the_cut()
    {
        // Arrange: text that is not valid UTF-16 (each half becomes U+FFFD, three bytes, on the way out)
        string title = string.Concat(Enumerable.Repeat("a\ud83d", 2000));

        // Act
        string cut = TitleText.Fit(title);

        // Assert
        await Assert.That(Utf8(cut)).IsLessThanOrEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(cut.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task A_smaller_limit_can_be_asked_for()
    {
        // Act
        string cut = TitleText.Fit("héllo wörld", maxBytes: 6);

        // Assert: "héllo" is six bytes
        await Assert.That(cut).IsEqualTo("héllo");
    }

    // ---- The title a program sets ----------------------------------------------------------------------

    [Test]
    [Arguments(0)]
    [Arguments(2)]
    public async Task A_title_a_program_sets_is_kept_at_the_limit(int osc)
    {
        // Arrange
        var t = new Terminal(80, 24, 100);

        // Act
        Feed(t, $"\e]{osc};{new string('A', 5000)}\a");

        // Assert
        await Assert.That(Utf8(t.Title)).IsEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(Utf8(t.ProgramTitle!)).IsEqualTo(TitleText.MaxUtf8Bytes);
    }

    [Test]
    public async Task The_longest_title_a_sequence_can_hold_is_kept_at_the_limit_too()
    {
        // Arrange
        var t = new Terminal(80, 24, 100);

        // Act: an OSC holds 64 KiB
        Feed(t, $"\e]2;{string.Concat(Enumerable.Repeat("😀", 15000))}\e\\");

        // Assert
        await Assert.That(Utf8(t.Title)).IsEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(WellFormed(t.Title)).IsTrue();
    }

    [Test]
    public async Task A_short_title_is_kept_as_sent()
    {
        // Arrange
        var t = new Terminal(80, 24, 100);

        // Act
        Feed(t, "\e]2;vim — notes.md\a");

        // Assert
        await Assert.That(t.Title).IsEqualTo("vim — notes.md");
    }

    [Test]
    public async Task A_title_put_back_from_the_title_stack_stays_at_the_limit()
    {
        // Arrange: a long title, saved (CSI 22 t), replaced, restored (CSI 23 t)
        var t = new Terminal(80, 24, 100);
        Feed(t, $"\e]2;{new string('B', 9000)}\a\e[22t\e]2;short\a");

        // Act
        Feed(t, "\e[23t");

        // Assert
        await Assert.That(Utf8(t.Title)).IsEqualTo(TitleText.MaxUtf8Bytes);
        await Assert.That(t.Title[0]).IsEqualTo('B');
    }

    // ---- Every title that reaches the window -----------------------------------------------------------

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ErikTerm.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("repository root not found");
    }

    private static IEnumerable<(string File, string[] Lines)> Sources()
    {
        string root = RepoRoot();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal)) continue;
            yield return (relative, File.ReadAllLines(file));
        }
    }

    /// <summary>The lines of the method that starts at the line containing <paramref name="signature"/>, to its closing brace.</summary>
    private static string Body(string[] lines, string signature)
    {
        int start = Array.FindIndex(lines, l => l.Contains(signature, StringComparison.Ordinal));
        if (start < 0) return "";
        int end = Array.FindIndex(lines, start, l => l.TrimEnd() == "    }");
        return string.Join('\n', lines[start..(end + 1)]);
    }

    [Test]
    public async Task Only_the_sdl_binding_can_hand_a_title_to_the_window()
    {
        // Arrange: the SDL calls that take a title
        string[] calls = ["\"SDL_SetWindowTitle\"", "\"SDL_CreateWindow\"", "\"SDL.window.create.title\""];

        // Act
        var files = Sources().Where(s => s.Lines.Any(l => calls.Any(c => l.Contains(c, StringComparison.Ordinal)))).Select(s => s.File).ToList();

        // Assert
        await Assert.That(files).IsEquivalentTo(["src/ErikTerm.App/Native/Sdl.cs"]);
    }

    [Test]
    [Arguments("\"SDL_SetWindowTitle\"")]
    [Arguments("\"SDL_CreateWindow\"")]
    public async Task The_sdl_calls_that_take_a_title_are_private_to_the_binding(string entryPoint)
    {
        // Arrange
        string[] lines = Sources().Single(s => s.File == "src/ErikTerm.App/Native/Sdl.cs").Lines;
        int import = Array.FindIndex(lines, l => l.Contains("EntryPoint = " + entryPoint, StringComparison.Ordinal));

        // Act: the declaration under the import attribute
        string declaration = lines.Skip(import + 1).First(l => l.Contains("static partial", StringComparison.Ordinal));

        // Assert: nothing outside the class can call it without the cut
        await Assert.That(import).IsGreaterThanOrEqualTo(0);
        await Assert.That(declaration.TrimStart().StartsWith("private static partial", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("public static string SetWindowTitle(nint window, string title)", "SetWindowTitleNative(")]
    [Arguments("public static nint CreateWindow(string title, int w, int h, ulong flags)", "CreateWindowNative(")]
    public async Task The_binding_cuts_the_title_before_it_calls_sdl(string signature, string native)
    {
        // Arrange
        string[] lines = Sources().Single(s => s.File == "src/ErikTerm.App/Native/Sdl.cs").Lines;

        // Act
        string body = Body(lines, signature);
        int cut = body.IndexOf("title = Core.TitleText.Fit(title);", StringComparison.Ordinal);
        int call = body.IndexOf(native, StringComparison.Ordinal);

        // Assert
        await Assert.That(cut).IsGreaterThan(0);
        await Assert.That(call).IsGreaterThan(cut);
    }

    [Test]
    public async Task The_window_remembers_the_title_as_it_was_set()
    {
        // Arrange: the window compares this with what the compositor reports (ProcessNotifications), so it has to be
        // the cut title, which the binding returns.
        string[] lines = Sources().Single(s => s.File == "src/ErikTerm.App/TermWindow.cs").Lines;

        // Act
        string[] uses = lines.Where(l => l.Contains("Sdl.SetWindowTitle(", StringComparison.Ordinal)).ToArray();

        // Assert
        await Assert.That(uses.Length).IsEqualTo(1);
        await Assert.That(uses[0]).Contains("_compositorTitle = Sdl.SetWindowTitle(_window, title)");
    }
}
