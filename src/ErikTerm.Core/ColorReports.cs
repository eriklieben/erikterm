using System.Globalization;

namespace ErikTerm.Core;

/// <summary>
/// Colors a program sets and asks for: OSC 4 / 10 / 11 / 12 and their resets (104, 110, 111, 112), as overrides on
/// top of the color scheme in <see cref="Palette"/>, and the palette notifications of DECSET 2031
/// (<c>CSI ? 997 ; 1|2 n</c>, asked for with <c>CSI ? 996 n</c>). The OSC handlers return whether the colors changed;
/// redrawing is the terminal's business.
/// </summary>
internal sealed class ColorReports(Palette palette, TerminalReplies replies)
{
    private bool _reportedDark;
    private ulong _reportedColors;

    /// <summary>
    /// DECSET 2031: the program wants a report whenever the color scheme changes (a new scheme, even one as dark as
    /// the last, so it can ask for the new colors), and whenever its own OSC 11 turns the background dark or light.
    /// </summary>
    public bool ColorSchemeUpdates { get; private set; }

    /// <summary>The program changed the background (OSC 11 / 111): with DECSET 2031 on, a flip between dark and light is reported.</summary>
    public void PaletteChanged()
    {
        bool flipped = palette.IsDark != _reportedDark;
        Remember();
        if (flipped && ColorSchemeUpdates) ReportColorScheme();
    }

    /// <summary>
    /// The color scheme changed from outside (a scheme switch, a <c>:theme</c> preview, a config reload): with DECSET
    /// 2031 on, any change to the foreground, background or the 16 ANSI colors is reported, so a program that follows
    /// the terminal's colors picks up a switch between two dark schemes too. Nothing is sent when the colors stayed the same.
    /// </summary>
    public void SchemeChanged()
    {
        if (Fingerprint() == _reportedColors && palette.IsDark == _reportedDark) return;
        Remember();
        if (ColorSchemeUpdates) ReportColorScheme();
    }

    /// <summary>Keeps what <see cref="SchemeChanged"/> compares against up to date, so a program's own colors aren't reported back to it.</summary>
    private void Remember()
    {
        _reportedDark = palette.IsDark;
        _reportedColors = Fingerprint();
    }

    /// <summary>A hash of what a program can query: foreground, background and ANSI 0–15 (FNV-1a).</summary>
    private ulong Fingerprint()
    {
        ulong hash = 14695981039346656037;
        void Add(uint rgb) => hash = (hash ^ rgb) * 1099511628211;
        Add(palette.Foreground);
        Add(palette.Background);
        for (int i = 0; i < 16; i++) Add(palette[i]);
        return hash;
    }

    public void ReportColorScheme() => replies.Send(palette.IsDark ? "\e[?997;1n"u8 : "\e[?997;2n"u8);

    public void SetColorSchemeUpdates(bool on)
    {
        ColorSchemeUpdates = on;
        Remember();
    }

    /// <summary>RIS / a new program: the scheme's own colors again, and no light/dark reports.</summary>
    public void Reset()
    {
        palette.ResetAllOverrides(); // OSC 4 / 10 / 11 / 12 colors
        ColorSchemeUpdates = false;
        Remember();
    }

    /// <summary>Sends an OSC reply ended like the query was (BEL or ST).</summary>
    private void RespondOsc(string body, bool bel) => replies.Send(bel ? $"\e]{body}\a" : $"\e]{body}\e\\");

    private static string RgbSpec(uint rgb)
    {
        int r = (int)(rgb >> 16) & 0xFF, g = (int)(rgb >> 8) & 0xFF, b = (int)rgb & 0xFF;
        return $"rgb:{r:x2}{r:x2}/{g:x2}{g:x2}/{b:x2}{b:x2}";
    }

    /// <summary>OSC 4 ; index ; spec [; index ; spec …]: "?" asks, a color sets (an override on top of the scheme).</summary>
    public bool Osc4(ReadOnlySpan<byte> arg, bool bel)
    {
        bool changed = false;
        while (!arg.IsEmpty)
        {
            int semi = arg.IndexOf((byte)';');
            if (semi < 0) break;
            var indexText = arg[..semi];
            arg = arg[(semi + 1)..];
            int next = arg.IndexOf((byte)';');
            var spec = next < 0 ? arg : arg[..next];
            arg = next < 0 ? default : arg[(next + 1)..];
            if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index > 255) continue;
            if (spec.SequenceEqual("?"u8)) RespondOsc($"4;{index};{RgbSpec(palette[index])}", bel);
            else if (XColorSpec.TryParse(spec, out uint rgb)) { palette.SetOverride(index, rgb); changed = true; }
        }
        if (changed) Remember();
        return changed;
    }

    /// <summary>OSC 104 [; index …]: back to the scheme's colors (all of them without indexes).</summary>
    public void Osc104(ReadOnlySpan<byte> arg)
    {
        if (arg.IsEmpty) { palette.ResetOverrides(); Remember(); return; }
        foreach (var range in arg.Split((byte)';'))
        {
            if (int.TryParse(arg[range], NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index <= 255)
                palette.ResetOverride(index);
        }
        Remember();
    }

    /// <summary>
    /// OSC 10 / 11 / 12 ; spec [; spec …]: each spec is "?" (query) or a color, and like xterm further specs go to the
    /// next code (OSC 10 ; fg ; bg sets both).
    /// </summary>
    public bool OscDynamicColor(int code, ReadOnlySpan<byte> arg, bool bel)
    {
        bool changed = false;
        foreach (var range in arg.Split((byte)';'))
        {
            if (code > 12) break;
            var which = (DynamicColor)(code - 10);
            var spec = arg[range];
            if (spec.SequenceEqual("?"u8)) RespondOsc($"{code};{RgbSpec(palette.GetDynamic(which))}", bel);
            else if (XColorSpec.TryParse(spec, out uint rgb))
            {
                palette.SetDynamic(which, rgb);
                if (which == DynamicColor.Background) PaletteChanged();
                changed = true;
            }
            code++;
        }
        return changed;
    }

    /// <summary>OSC 110 / 111 / 112.</summary>
    public void OscResetDynamic(DynamicColor which)
    {
        palette.ResetDynamic(which);
        if (which == DynamicColor.Background) PaletteChanged();
    }
}
