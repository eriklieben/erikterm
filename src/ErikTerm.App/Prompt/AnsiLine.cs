using System.Text;
using ErikTerm.Core;

namespace ErikTerm.App.Prompt;

/// <summary>Where the rendered text goes: each shell marks its escape sequences differently so line editing knows the width.</summary>
internal enum PromptShell
{
    /// <summary>Plain ANSI: the agent status line, or anything that prints the text as is.</summary>
    None,
    /// <summary>Escapes inside %{ %}, a literal % doubled (PS1 is set to '${var}' with prompt_subst, so nothing else expands).</summary>
    Zsh,
    /// <summary>Escapes between \001 and \002 (what \[ \] turn into), so the text can sit in a variable PS1 expands.</summary>
    Bash,
    /// <summary>fish measures the escapes itself.</summary>
    Fish,
    /// <summary>PowerShell's prompt function returns the text as is.</summary>
    Pwsh,
}

/// <summary>
/// Builds one prompt or status line: text in ANSI palette colours only (SGR 30–37, 90–97, 40–47, 100–107, 39/49, 7/27
/// for reverse video and 1/22 for bold), so it follows the terminal's colour scheme, with each escape wrapped for
/// <see cref="PromptShell"/>. Keeps the visible width as it goes. A colour is a palette index 0–15, -1 for the terminal's
/// default, or a <see cref="Tint"/> of a palette colour, which only erikterm draws.
/// </summary>
internal sealed class AnsiLine(PromptShell shell, StringBuilder? sb = null)
{
    public const int Default = -1;
    private readonly StringBuilder _sb = sb ?? new StringBuilder(256);
    private int _fg = Default, _bg = Default;
    private bool _reverse, _bold;

    /// <summary>
    /// Palette colour <paramref name="index"/> at <paramref name="percent"/> over the terminal's background: a softer fill
    /// in the same hue. erikterm mixes it from the colour scheme when it draws (SGR 38:5:N:P and 48:5:N:P, its own
    /// extension of the indexed colour), so only a prompt drawn for erikterm may use it.
    /// </summary>
    public static int Tint(int index, int percent) => (Math.Clamp(percent, 1, 100) << 8) | (index & 0xF);

    private const int TextFlag = 0x10;

    /// <summary>The terminal's own text colour at <paramref name="percent"/> over its background, like <see cref="Tint"/>.</summary>
    public static int TextTint(int percent) => Tint(0, percent) | TextFlag;

    /// <summary>The terminal's form of a <see cref="Tint"/> or <see cref="TextTint"/>.</summary>
    public static uint TermTint(int tint) => (tint & TextFlag) != 0 ? Core.TermColor.TextTint(tint >> 8) : Core.TermColor.Tint(tint & 0xF, tint >> 8);

    private static int SgrIndex(int tint) => (tint & TextFlag) != 0 ? Core.TermColor.TextIndex : tint & 0xF;

    /// <summary>
    /// What a <see cref="Tint"/> looks like, as 0xRRGGBB, for a line that another program draws again (an agent's status
    /// line): it is then written as an ordinary RGB colour, which such a program passes on. Null: erikterm's own code.
    /// </summary>
    public Func<int, uint>? TintColor { get; init; }

    /// <summary>Columns the text takes so far (on the current line).</summary>
    public int Width { get; private set; }

    public PromptShell Shell => shell;

    /// <summary>
    /// Sets the colours for the text that follows; <paramref name="reverse"/> swaps them as the terminal draws them, which
    /// is how a block gets the scheme's own background as its text colour.
    /// </summary>
    public AnsiLine Style(int fg, int bg = Default, bool reverse = false, bool bold = false)
    {
        if (fg == _fg && bg == _bg && reverse == _reverse && bold == _bold) return this;
        bool? weight = bold == _bold ? null : bold;
        (_fg, _bg, _reverse, _bold) = (fg, bg, reverse, bold);
        Escape(TintColor is null ? Sgr(fg, bg, reverse, weight) : Sgr(Fg(fg, TintColor), Bg(bg, TintColor), reverse, weight));
        return this;
    }

    /// <summary>Back to the terminal's default colours.</summary>
    public AnsiLine Reset()
    {
        if (_fg == Default && _bg == Default && !_reverse && !_bold) return this;
        (_fg, _bg, _reverse, _bold) = (Default, Default, false, false);
        Escape("\e[0m");
        return this;
    }

    /// <summary>Visible text: control characters become '?', and the shell's own specials are escaped.</summary>
    public AnsiLine Text(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            System.Buffers.OperationStatus status = Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out int n);
            int cp = status == System.Buffers.OperationStatus.Done ? rune.Value : 0;
            if (cp < 0x20 || cp is >= 0x7f and < 0xa0)
            {
                _sb.Append('?');
                Width++;
            }
            else
            {
                if (cp == '%' && shell == PromptShell.Zsh) _sb.Append('%');
                _sb.Append(text, i, n);
                Width += CharWidth.Of(cp);
            }
            i += Math.Max(1, n);
        }
        return this;
    }

    /// <summary>A run of <paramref name="count"/> spaces.</summary>
    public AnsiLine Spaces(int count)
    {
        if (count <= 0) return this;
        _sb.Append(' ', count);
        Width += count;
        return this;
    }

    /// <summary>Starts a new line (zsh, bash and fish prompts may span lines; the width counts from there).</summary>
    public AnsiLine NewLine()
    {
        Reset();
        _sb.Append('\n');
        Width = 0;
        return this;
    }

    /// <summary>Appends what another line built (its escapes already wrapped), with its width.</summary>
    public AnsiLine Append(AnsiLine other)
    {
        Reset();
        _sb.Append(other._sb);
        Width += other.Width;
        (_fg, _bg, _reverse, _bold) = (other._fg, other._bg, other._reverse, other._bold);
        return this;
    }

    /// <summary>
    /// The key the prompt's actions are signed with (<see cref="PromptActions"/>), or null: runs with an action are then
    /// plain text. Set only for a prompt this erikterm draws for one of its own panes.
    /// </summary>
    public string? ActionKey { get; set; }

    /// <summary>Starts a hyperlink (OSC 8) to <paramref name="uri"/>, or ends the one going with null. No columns.</summary>
    public AnsiLine Link(string? uri)
    {
        Escape("\e]8;;" + (uri ?? "") + "\e\\");
        return this;
    }

    /// <summary>An escape sequence that takes no columns (a title, say), wrapped for the shell.</summary>
    public AnsiLine Raw(string sequence)
    {
        Escape(sequence);
        return this;
    }

    private void Escape(string sequence)
    {
        switch (shell)
        {
            case PromptShell.Zsh: _sb.Append("%{").Append(sequence.Replace("%", "%%", StringComparison.Ordinal)).Append("%}"); break;
            case PromptShell.Bash: _sb.Append('\x01').Append(sequence).Append('\x02'); break;
            default: _sb.Append(sequence); break;
        }
    }

    /// <summary>
    /// "\e[27;34;49m": reverse on or off, then foreground and background, all palette codes; <paramref name="bold"/> set
    /// puts bold on (1) or off (22) in front.
    /// </summary>
    internal static string Sgr(int fg, int bg, bool reverse, bool? bold = null) => Sgr(Fg(fg), Bg(bg), reverse, bold);

    private static string Sgr(string fg, string bg, bool reverse, bool? bold)
    {
        string weight = bold switch { true => "1;", false => "22;", _ => "" };
        return $"\e[{weight}{(reverse ? 7 : 27)};{fg};{bg}m";
    }

    private static string Fg(int index, Func<int, uint> tint) => index < 16 ? Fg(index) : "38;2;" + Rgb(tint(index));

    private static string Bg(int index, Func<int, uint> tint) => index < 16 ? Bg(index) : "48;2;" + Rgb(tint(index));

    private static string Rgb(uint c) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(c >> 16) & 0xFF};{(c >> 8) & 0xFF};{c & 0xFF}");

    internal static string Fg(int index) => index switch
    {
        < 0 => "39",
        < 8 => (30 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
        < 16 => (90 + (index & 7)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => $"38:5:{SgrIndex(index)}:{index >> 8}",
    };

    internal static string Bg(int index) => index switch
    {
        < 0 => "49",
        < 8 => (40 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
        < 16 => (100 + (index & 7)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => $"48:5:{SgrIndex(index)}:{index >> 8}",
    };

    public override string ToString() => _sb.ToString();
}
