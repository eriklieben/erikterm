using System.Globalization;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>The window's theme as the colours a page of questions uses (contrib/ask/ask.css).</summary>
internal static class AskTheme
{
    public static string Css(Theme th)
    {
        bool dark = Lightness(th.Background) < Lightness(th.Foreground);
        uint panel = Colors.Mix(th.Background, th.Foreground, 0.05f), line = Colors.Mix(th.Background, th.Foreground, 0.18f);
        return $":root {{ --bg: {Hex(th.Background)}; --fg: {Hex(th.Foreground)}; --muted: {Hex(Colors.Mix(th.Background, th.Foreground, 0.62f))}; --panel: {Hex(panel)}; --line: {Hex(line)}; "
            + $"--accent: {Hex(th.Accent)}; --ok: {Hex(th.Success)}; --bad: {Hex(th.Danger)}; --on: {(dark ? Hex(th.Background) : "#ffffff")}; color-scheme: {(dark ? "dark" : "light")}; }}\n";
    }

    private static string Hex(uint rgb) => "#" + (rgb & 0xFFFFFF).ToString("x6", CultureInfo.InvariantCulture);

    private static uint Lightness(uint rgb) => 299 * (rgb >> 16 & 0xFF) + 587 * (rgb >> 8 & 0xFF) + 114 * (rgb & 0xFF);
}
