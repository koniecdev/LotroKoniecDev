using System.Globalization;
using System.Text;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Finds the glossary terms of the English whose agreed Polish is missing from the translation (spec 0024).
/// Polish words change their endings, so a word counts as there when a word of the text starts with its stem.
/// The rule is simple on purpose: it can miss a wrong word with the same stem, and it can stop a right one
/// whose stem changes, which a reviewer then adds to the entry as another form.
/// </summary>
internal static class GlossaryTermChecker
{
    /// <summary>U+FFFE, which Unicode gives to no character. The API stores it like any other.</summary>
    private const int NoCharacter = 0xFFFE;

    /// <summary>The tail of „ą” and „ę”, which <see cref="NormalizationForm.FormD"/> splits off.</summary>
    private const char CombiningOgonek = '\u0328';

    /// <param name="terms">The terms of the row's English, in their order in the text.</param>
    /// <param name="polish">The translation in the form the save stores.</param>
    public static IReadOnlyList<TranslationSlip> Check(IReadOnlyList<GlossaryTermResponse> terms, string polish)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(polish);

        if (terms.Count is 0 || string.IsNullOrWhiteSpace(polish))
        {
            return [];
        }

        string[] textWords = [.. WordsOf(polish).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        // Two entries of one term are two meanings, and nobody can tell which one the text means. So any form
        // of any of them is enough, and one entry with its warning off speaks for all.
        return
        [
            .. terms
                .GroupBy(term => GlossaryTermText.LiteralOf(term.EnglishTerm), StringComparer.Ordinal)
                .Where(meanings => meanings.All(term => term.WarnsWhenMissing)
                                   && !meanings.SelectMany(FormsOf).Any(form => IsPresent(form, textWords)))
                .Select(meanings => new TranslationSlip(TranslationSlipKind.GlossaryTerm, Message([.. meanings])))
        ];
    }

    private static string Message(IReadOnlyList<GlossaryTermResponse> meanings)
    {
        string agreed = string.Join(
            " albo ",
            meanings.Select(term => $"„{term.PolishTerm}”").Distinct(StringComparer.Ordinal));

        return $"W angielskim jest termin „{meanings[0].EnglishTerm}”, a w tłumaczeniu brakuje ustalonego {agreed}.";
    }

    private static IEnumerable<string> FormsOf(GlossaryTermResponse term) =>
        term.OtherPolishForms.Prepend(term.PolishTerm);

    /// <summary>
    /// The order of the words does not count, because Polish moves them. A form with no word is never there,
    /// so it cannot switch a warning off.
    /// </summary>
    private static bool IsPresent(string form, string[] sortedTextWords)
    {
        List<string> stems = [.. WordsOf(form).Select(StemOf)];

        return stems.Count > 0
               && stems.All(stem => IsStartOfAWord(stem, sortedTextWords));
    }

    /// <summary>
    /// A binary search, because a long text against many forms would take seconds word by word. In ordinal
    /// order the words that start with the stem come right at the place where the stem itself would stand.
    /// </summary>
    private static bool IsStartOfAWord(string stem, string[] sortedTextWords)
    {
        int found = Array.BinarySearch(sortedTextWords, stem, StringComparer.Ordinal);
        int place = found >= 0 ? found : ~found;

        return place < sortedTextWords.Length
               && sortedTextWords[place].StartsWith(stem, StringComparison.Ordinal);
    }

    /// <summary>
    /// Chosen on the approved texts (spec 0024). A short word keeps nearly all its letters, because three
    /// letters of one, such as „str” of „Stróż”, stand in most longer texts by chance. No longer word keeps
    /// fewer than three.
    /// </summary>
    private static string StemOf(string word)
    {
        int kept = word.Length switch
        {
            <= 3 => word.Length,
            >= 6 when word.EndsWith("iec", StringComparison.Ordinal) => word.Length - 3,
            >= 5 when word.EndsWith("ec", StringComparison.Ordinal) || word.EndsWith("ek", StringComparison.Ordinal) =>
                word.Length - 2,
            4 or 5 => EndsWithAVowel(word) ? word.Length - 1 : word.Length,
            6 => 4,
            _ => word.Length - 2
        };

        return word[..kept];
    }

    private static bool EndsWithAVowel(string word) =>
        word[^1] is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';

    private static IEnumerable<string> WordsOf(string text)
    {
        StringBuilder word = new();
        foreach (char character in Fold(GlossaryTermText.Flatten(text)))
        {
            if (char.IsLetterOrDigit(character))
            {
                word.Append(character);
            }
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    /// <summary>
    /// Lower case with no accents, so „Łowca” meets „łowców”. „ą” and „ę” change into each other („ząb”,
    /// „zęby”), so both become the same letter.
    /// </summary>
    private static string Fold(string text)
    {
        // Normalize throws on U+FFFE and on half of a surrogate pair, which the runes already replace.
        StringBuilder normalizable = new(text.Length);
        foreach (Rune character in text.EnumerateRunes())
        {
            normalizable.Append(character.Value is NoCharacter ? " " : character.ToString());
        }

        StringBuilder folded = new(normalizable.Length);
        foreach (char character in normalizable.ToString().ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (character is CombiningOgonek && folded.Length > 0 && folded[^1] is 'a')
            {
                folded[^1] = 'e';
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character) is not UnicodeCategory.NonSpacingMark)
            {
                folded.Append(character is 'ł' ? 'l' : character);
            }
        }

        return folded.ToString();
    }
}
