using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>
/// The lines erikterm writes for a shell from a folder's name, above all for PowerShell: it reads the plain quote and
/// four typographic ones (U+2018, U+2019, U+201A, U+201B) as a single quote, so each has to be doubled
/// (<see cref="PowerShellQuote"/>), or a name that holds one ends the string. "Go to folder" and a click on a folder
/// in the prompt bar type such a line and press Enter.
/// </summary>
public class ShellCdQuotingTests
{
    private const string CdPrefix = "Set-Location -LiteralPath ";

    /// <summary>
    /// What PowerShell makes of a single-quoted string that starts at <paramref name="start"/>, by its tokenizer's
    /// rule: any of the five quotes ends it, unless another one follows, which then stands for itself. Returns the
    /// string's value and the index after its closing quote, or null when the text ends before the string does.
    /// </summary>
    private static (string Value, int End)? ReadSingleQuoted(string line, int start)
    {
        if (start >= line.Length || !IsQuoteToPowerShell(line[start])) return null;
        var value = new System.Text.StringBuilder();
        for (int i = start + 1; i < line.Length; i++)
        {
            char c = line[i];
            if (IsQuoteToPowerShell(c))
            {
                if (i + 1 >= line.Length || !IsQuoteToPowerShell(line[i + 1])) return (value.ToString(), i + 1);
                c = line[++i];
            }
            value.Append(c);
        }
        return null;
    }

    /// <summary>
    /// PowerShell's own list (CharTraits.IsSingleQuote in its tokenizer), written out here and not taken from the
    /// code under test: checked against pwsh 7 for every character of the Basic Multilingual Plane.
    /// </summary>
    private static bool IsQuoteToPowerShell(char c) => c is '\'' or '\u2018' or '\u2019' or '\u201a' or '\u201b';

    public static IEnumerable<string> HostileNames() =>
    [
        "/srv/q\u2019;ni $env:MARK;\u2018/inner",   // the typographic pair around a command
        "/srv/q\u2018;ni x;\u2019",
        "/srv/q\u201a;ni x;\u201a",
        "/srv/q\u201b;ni x;\u201b",
        "/srv/q';ni x;'",
        "/srv/\u2019",
        "/srv/\u2019\u2019",
        "/srv/'\u2019'\u2018",
        "/srv/it\u2019s here",                        // what a phone or a Mac types for an apostrophe
        @"C:\Users\O\u2019Brien\src",
        "/srv/\u2018quoted\u2019 and 'plain'",
    ];

    // ---- The rule -------------------------------------------------------------------------------------

    [Test]
    [Arguments('\'')]
    [Arguments('\u2018')]
    [Arguments('\u2019')]
    [Arguments('\u201a')]
    [Arguments('\u201b')]
    public async Task Each_character_powershell_reads_as_a_single_quote_is_doubled(char quote)
    {
        // Act
        string quoted = PowerShellQuote.Literal($"a{quote}b");

        // Assert
        await Assert.That(quoted).IsEqualTo($"'a{quote}{quote}b'");
    }

    [Test]
    public async Task The_helper_knows_the_same_quotes_as_powershell()
    {
        // Act
        var known = Enumerable.Range(0, char.MaxValue + 1).Select(i => (char)i).Where(PowerShellQuote.IsSingleQuote).ToList();

        // Assert
        await Assert.That(known).IsEquivalentTo(['\'', '\u2018', '\u2019', '\u201a', '\u201b']);
    }

    [Test]
    [Arguments("a\u201cb\u201dc\u201ed")]   // double-quote look-alikes
    [Arguments("a\u2013b\u2014c\u2015d")]   // dashes PowerShell takes for a hyphen in front of a parameter
    [Arguments("a`b$c$(d)\"e")]             // what a double-quoted string would expand
    [Arguments("a\u00a0b")]
    [Arguments("")]
    public async Task Nothing_else_is_changed_inside_single_quotes(string text)
    {
        // Act
        string quoted = PowerShellQuote.Literal(text);

        // Assert
        await Assert.That(quoted).IsEqualTo("'" + text + "'");
    }

    [Test]
    public async Task Every_mix_of_quotes_reads_back_as_the_text_it_was()
    {
        // Arrange: every text of up to four characters over the five quotes, a letter and a semicolon
        char[] alphabet = ['\'', '\u2018', '\u2019', '\u201a', '\u201b', 'a', ';'];
        var texts = new List<string> { "" };
        for (int from = 0, length = 1; length <= 4; length++)
        {
            int count = texts.Count;
            for (int i = from; i < count; i++)
                foreach (char c in alphabet) texts.Add(texts[i] + c);
            from = count;
        }

        // Act
        var wrong = texts.Where(text =>
        {
            string quoted = PowerShellQuote.Literal(text);
            return ReadSingleQuoted(quoted, 0) is not { } read || read.Value != text || read.End != quoted.Length;
        }).ToList();

        // Assert
        await Assert.That(texts.Count).IsEqualTo(1 + 7 + 49 + 343 + 2401);
        await Assert.That(wrong).IsEmpty();
    }

    // ---- The lines erikterm writes for PowerShell -----------------------------------------------------

    [Test]
    [MethodDataSource(nameof(HostileNames))]
    public async Task The_cd_line_for_powershell_is_one_string_that_holds_the_folder(string folder)
    {
        // Act
        string? line = ShellCd.Command(folder, ShellSyntax.PowerShell);

        // Assert: the command, then one string that runs to the end of the line and reads back as the folder
        await Assert.That(line).IsNotNull();
        await Assert.That(line!.StartsWith(CdPrefix, StringComparison.Ordinal)).IsTrue();
        var read = ReadSingleQuoted(line, CdPrefix.Length);
        await Assert.That(read).IsNotNull();
        await Assert.That(read!.Value.Value).IsEqualTo(folder);
        await Assert.That(read.Value.End).IsEqualTo(line.Length);
    }

    [Test]
    public async Task The_cd_line_for_a_plain_quote_is_what_it_was()
    {
        // Act
        string? line = ShellCd.Command(@"C:\it's", ShellSyntax.PowerShell);

        // Assert
        await Assert.That(line).IsEqualTo(@"Set-Location -LiteralPath 'C:\it''s'");
    }

    [Test]
    [MethodDataSource(nameof(HostileNames))]
    public async Task The_line_that_loads_the_integration_script_holds_its_path_as_one_string(string folder)
    {
        // Arrange: the script lies under the user's state folder, whose name is the user's
        string script = folder + "/erikterm.ps1";
        const string prefix = "try { . ";

        // Act
        string line = ShellIntegration.PowerShellLoadCommand(script);

        // Assert
        await Assert.That(line.StartsWith(prefix, StringComparison.Ordinal)).IsTrue();
        var read = ReadSingleQuoted(line, prefix.Length);
        await Assert.That(read).IsNotNull();
        await Assert.That(read!.Value.Value).IsEqualTo(script);
        await Assert.That(line[read.Value.End..]).IsEqualTo(" } catch {}");
    }

    [Test]
    [MethodDataSource(nameof(HostileNames))]
    public async Task The_prompt_script_for_powershell_holds_a_path_as_one_string(string folder)
    {
        // Arrange
        string exe = folder + "/erikterm";

        // Act
        string quoted = PromptInit.PwshQuote(exe);

        // Assert
        var read = ReadSingleQuoted(quoted, 0);
        await Assert.That(read).IsNotNull();
        await Assert.That(read!.Value.Value).IsEqualTo(exe);
        await Assert.That(read.Value.End).IsEqualTo(quoted.Length);
    }

    // ---- Files dropped on a pane ----------------------------------------------------------------------

    [Test]
    [MethodDataSource(nameof(HostileNames))]
    public async Task A_file_dropped_on_powershell_is_one_string_that_holds_its_path(string folder)
    {
        // Arrange
        string file = folder + "/notes.txt";

        // Act
        string text = ShellQuote.JoinPaths([file], ShellSyntax.PowerShell);

        // Assert: one string, then the space that keeps the next word apart
        var read = ReadSingleQuoted(text, 0);
        await Assert.That(read).IsNotNull();
        await Assert.That(read!.Value.Value).IsEqualTo(file);
        await Assert.That(text[read.Value.End..]).IsEqualTo(" ");
    }

    [Test]
    [Arguments("PowerShell", "'/srv/a,b.txt' '/srv/it''s' ")]            // a comma would make two arguments of a bare word
    [Arguments("Cmd", "\"/srv/a,b.txt\" \"/srv/it's\" ")]
    [Arguments("Fish", @"'/srv/a,b.txt' '/srv/it\'s' ")]
    [Arguments("Nu", "r#'/srv/a,b.txt'# r#'/srv/it's'# ")]
    [Arguments("Posix", @"/srv/a,b.txt '/srv/it'\''s' ")]                // as before: a plain word stays bare
    public async Task Dropped_files_are_quoted_for_the_shell_in_the_pane(string shell, string expected)
    {
        // Act
        string text = ShellQuote.JoinPaths(["/srv/a,b.txt", "/srv/it's"], Enum.Parse<ShellSyntax>(shell));

        // Assert
        await Assert.That(text).IsEqualTo(expected);
    }

    [Test]
    public async Task Without_a_shell_dropped_files_are_quoted_as_before()
    {
        // Act
        string text = ShellQuote.JoinPaths(["/a.png", "/b c.png"]);

        // Assert
        await Assert.That(text).IsEqualTo("/a.png '/b c.png' ");
    }

    [Test]
    [Arguments("Cmd", "C:\\a\"b.txt")]
    [Arguments("Cmd", @"C:\%TEMP%\x.txt")]
    [Arguments("PowerShell", "C:\\a\nb.txt")]
    [Arguments("Nu", "/srv/a\u001bb")]
    public async Task A_dropped_file_the_shell_cant_be_given_is_left_out(string shell, string file)
    {
        // Act
        string text = ShellQuote.JoinPaths([file, "/ok"], Enum.Parse<ShellSyntax>(shell));

        // Assert: only the second path, in that shell's quotes
        await Assert.That(text).IsEqualTo(ShellCd.Quoted("/ok", Enum.Parse<ShellSyntax>(shell)) + " ");
    }

    // ---- The other shells -----------------------------------------------------------------------------

    [Test]
    [Arguments("Posix", "cd -- '/srv/it\u2019s \u2018here\u2019'")]
    [Arguments("Fish", "cd '/srv/it\u2019s \u2018here\u2019'")]
    [Arguments("Nu", "cd r#'/srv/it\u2019s \u2018here\u2019'#")]
    [Arguments("Cmd", "cd /d \"/srv/it\u2019s \u2018here\u2019\"")]
    public async Task A_typographic_quote_is_an_ordinary_character_to_the_other_shells(string shell, string expected)
    {
        // Act
        string? line = ShellCd.Command("/srv/it\u2019s \u2018here\u2019", Enum.Parse<ShellSyntax>(shell));

        // Assert
        await Assert.That(line).IsEqualTo(expected);
    }

    [Test]
    [Arguments(@"C:\src\%TEMP%\x")]
    [Arguments(@"C:\a%b\c%d")]
    [Arguments(@"C:\%PATH:~0,1%")]
    [Arguments("C:\\a\"b")]
    public async Task Cmd_gets_no_line_for_a_folder_it_would_read_differently(string folder)
    {
        // cmd replaces %NAME% inside double quotes too, with whatever the variable holds, and nothing escapes a
        // percent sign or a quote on its command line.

        // Act
        string? line = ShellCd.Command(folder, ShellSyntax.Cmd);

        // Assert
        await Assert.That(line).IsNull();
    }

    [Test]
    [Arguments(@"C:\100% done", "cd /d \"C:\\100% done\"")]   // one percent sign can't name a variable
    [Arguments(@"C:\a & b", "cd /d \"C:\\a & b\"")]
    [Arguments(@"C:\a^b", "cd /d \"C:\\a^b\"")]
    public async Task Cmd_keeps_its_line_for_other_folders(string folder, string expected)
    {
        // Act
        string? line = ShellCd.Command(folder, ShellSyntax.Cmd);

        // Assert
        await Assert.That(line).IsEqualTo(expected);
    }

    [Test]
    [Arguments("PowerShell")]
    [Arguments("Cmd")]
    [Arguments("Fish")]
    [Arguments("Nu")]
    [Arguments("Posix")]
    public async Task No_shell_gets_a_line_for_a_folder_with_a_control_character(string shell)
    {
        // Act: a line feed, and U+0085, which PowerShell takes for a line break
        string? lineFeed = ShellCd.Command("/srv/a\nb", Enum.Parse<ShellSyntax>(shell));
        string? nextLine = ShellCd.Command("/srv/a\u0085b", Enum.Parse<ShellSyntax>(shell));

        // Assert
        await Assert.That(lineFeed).IsNull();
        await Assert.That(nextLine).IsNull();
    }
}
