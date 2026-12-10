using System.Globalization;
using System.Text;

namespace MyDitto.Core;

/// <summary>
/// Case- and diacritics-insensitive folding (SRC-2). Folding maps every char to exactly one char,
/// so indexes in a folded string line up with the original (used for highlighting).
/// </summary>
public static class TextFolding
{
    // Lazily filled lookup table: '\0' means "not computed yet". Races are benign (same value is written).
    private static readonly char[] Table = new char[65536];

    public static char Fold(char c)
    {
        if (c < 128)
            return c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
        var f = Table[c];
        if (f == '\0')
        {
            f = Compute(c);
            Table[c] = f;
        }
        return f;
    }

    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return string.Empty;
        return string.Create(s.Length, s, static (dst, src) =>
        {
            for (int i = 0; i < src.Length; i++)
                dst[i] = Fold(src[i]);
        });
    }

    private static char Compute(char c)
    {
        if (char.IsSurrogate(c))
            return c;
        var lower = char.ToLowerInvariant(c);
        switch (lower)
        {
            case 'ł': return 'l';
            case 'đ': return 'd';
            case 'ð': return 'd';
            case 'ø': return 'o';
            case 'ħ': return 'h';
            case 'ı': return 'i';
            case 'ŧ': return 't';
            case 'ß': return 's';
            case 'æ': return 'a';
            case 'œ': return 'o';
            case 'þ': return 't';
        }
        string decomposed;
        try
        {
            decomposed = lower.ToString().Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            return lower;
        }
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                return ch;
        }
        return lower;
    }
}
