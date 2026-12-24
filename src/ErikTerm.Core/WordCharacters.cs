namespace ErikTerm.Core;

/// <summary>
/// Which characters make up a "word" for a double-click: letters, digits, every character outside ASCII, and the
/// punctuation in <see cref="Punctuation"/> (selection_word_characters). One set for every terminal of the process,
/// as there is one config; whatever asks what a word is (<see cref="ScreenText"/>) follows it.
/// </summary>
public static class WordCharacters
{
    /// <summary>The punctuation that is part of a word unless the config says otherwise: what paths, URLs and options are made of.</summary>
    public const string Default = "_-./~:@#%+=?&";

    private static string _punctuation = Default;

    /// <summary>The punctuation that counts as part of a word. Set from the config when it loads; read by any thread.</summary>
    public static string Punctuation
    {
        get => _punctuation;
        set => _punctuation = value ?? Default;
    }

    /// <summary>Whether <paramref name="rune"/> is part of a word with the current <see cref="Punctuation"/>.</summary>
    public static bool Contains(int rune) => Contains(rune, _punctuation);

    /// <summary>Whether <paramref name="rune"/> is part of a word when <paramref name="punctuation"/> is the punctuation that counts.</summary>
    public static bool Contains(int rune, string punctuation) =>
        rune > 0x20 && (rune > 0x7F || char.IsLetterOrDigit((char)rune) || punctuation.Contains((char)rune));
}
