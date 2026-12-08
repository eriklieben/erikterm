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
/// Builds one prompt or status line: text in ANSI palette colours only (SGR 30–37, 90–97, 40–47, 100–107, 39/49, and 7/27
/// for reverse video), so it follows the terminal's colour scheme, with each escape wrapped for <see cref="PromptShell"/>.
/// Keeps the visible width as it goes. A colour is a palette index 0–15, or -1 for the terminal's default.
/// </summary>
internal sealed class AnsiLine(PromptShell shell, StringBuilder? sb = null)
{
    public const int Default = -1;
    private readonly StringBuilder _sb = sb ?? new StringBuilder(256);
    private int _fg = Default, _bg = Default;
    private bool _reverse;

    /// <summary>Columns the text takes so far (on the current line).</summary>
    public int Width { get; private set; }

    public PromptShell Shell => shell;

    /// <summary>
    /// Sets the colours for the text that follows; <paramref name="reverse"/> swaps them as the terminal draws them, which
    /// is how a block gets the scheme's own background as its text colour.
    /// </summary>
    public AnsiLine Style(int fg, int bg = Default, bool reverse = false)
    {
        if (fg == _fg && bg == _bg && reverse == _reverse) return this;
        (_fg, _bg, _reverse) = (fg, bg, reverse);
        Escape(Sgr(fg, bg, reverse));
        return this;
    }

    /// <summary>Back to the terminal's default colours.</summary>
    public AnsiLine Reset()
    {
        if (_fg == Default && _bg == Default && !_reverse) return this;
        (_fg, _bg, _reverse) = (Default, Default, false);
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
        (_fg, _bg, _reverse) = (other._fg, other._bg, other._reverse);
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

    /// <summary>"\e[27;34;49m": reverse on or off, then foreground and background, all palette codes.</summary>
    internal static string Sgr(int fg, int bg, bool reverse) =>
        $"\e[{(reverse ? 7 : 27)};{Fg(fg)};{Bg(bg)}m";

    internal static int Fg(int index) => index switch { < 0 => 39, < 8 => 30 + index, _ => 90 + (index & 7) };
    internal static int Bg(int index) => index switch { < 0 => 49, < 8 => 40 + index, _ => 100 + (index & 7) };

    public override string ToString() => _sb.ToString();
}
