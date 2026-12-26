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

        HashSet<string> textWords = [.. WordsOf(polish)];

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
    private static bool IsPresent(string form, HashSet<string> textWords)
    {
        List<string> stems = [.. WordsOf(form).Select(StemOf)];

        return stems.Count > 0
               && stems.All(stem => textWords.Any(word => word.StartsWith(stem, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Chosen on the approved texts (spec 0024). A short word keeps nearly all its letters, because three
    /// letters of one, such as „str” of „Stróż”, stand in most longer texts by chance.
    /// </summary>
    private static string StemOf(string word)
    {
        int kept = word.Length switch
        {
            <= 3 => word.Length,
            >= 5 when word.EndsWith("iec", StringComparison.Ordinal) => word.Length - 3,
            _ when word.EndsWith("ec", StringComparison.Ordinal) || word.EndsWith("ek", StringComparison.Ordinal) =>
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
        StringBuilder replaced = new(text.Length);
        foreach (Rune character in text.ToLowerInvariant().EnumerateRunes())
        {
            // Rune by rune, because Normalize throws on half of a surrogate pair.
            replaced.Append(character.Value switch
            {
                'ą' or 'ę' => "e",
                'ł' => "l",
                _ => character.ToString()
            });
        }

        StringBuilder folded = new(replaced.Length);
        foreach (char character in replaced.ToString().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) is not UnicodeCategory.NonSpacingMark)
            {
                folded.Append(character);
            }
        }

        return folded.ToString();
    }
}
