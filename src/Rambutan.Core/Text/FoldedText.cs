using System.Globalization;
using System.Text;

namespace Rambutan.Core.Text;

/// <summary>Text as the app's own searches compare it: case and accents don't
/// count, so "bjork" finds "Björk".</summary>
public static class FoldedText
{
    /// <summary>Lower case, without accents, with runs of white space as one space.</summary>
    public static string Of(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        // A search folds every row's names, and ASCII has nothing to decompose.
        var decomposed = Ascii.IsValid(text) ? text : text.Normalize(NormalizationForm.FormD);
        Span<char> folded = decomposed.Length <= 256 ? stackalloc char[256] : new char[decomposed.Length];
        var length = 0;
        var space = true;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsWhiteSpace(c))
            {
                if (!space)
                    folded[length++] = ' ';
                space = true;
                continue;
            }
            folded[length++] = char.ToLowerInvariant(c);
            space = false;
        }
        return folded[..length].TrimEnd().ToString();
    }

    /// <summary>The query's words, folded; none for a blank one.</summary>
    public static string[] Words(string? query) => Of(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
