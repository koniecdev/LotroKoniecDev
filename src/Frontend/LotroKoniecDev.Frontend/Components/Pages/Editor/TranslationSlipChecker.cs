using System.Globalization;
using System.Text;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Compares the Polish text with the English text of the same row and lists the small slips that every
/// review sends back (#1489), an Enter and an invisible character among them (#1580). A slip never refuses a
/// save, because some differences are right in Polish: a save stops once on it, and „Zapisz mimo to” saves
/// (#1571). The shapes of checks 1, 6 and 7 follow the owner decision of 2026-11-22 on #1489; the invisible
/// characters and U+00A0 follow the one of 2026-11-30 on #1580.
/// </summary>
internal static class TranslationSlipChecker
{
    /// <summary>The game writes a line break as these two characters, never as a real CR or LF (ADR-0039).</summary>
    private const string GameLineBreak = @"\n";

    /// <summary>The game writes this quote as two characters, as it does its line break, so it counts as a closing quote.</summary>
    private const string GameQuote = @"\q";

    private const string DoubleSpace = "  ";
    private const string ThreeDots = "...";
    private const char Ellipsis = '…';
    private const char NoBreakSpace = '\u00A0';
    private const int MaxNamedInvisibleCharacters = 5;
    private const int MaxVisibleCharactersBefore = 20;

    /// <summary>The checks that trim an edge read past a no-break space as past a space (#1580).</summary>
    private static readonly char[] EdgeBlanks = [' ', '\t', NoBreakSpace];

    /// <summary>The slips in check order. A row with no Polish yet, or a blank one, has none.</summary>
    public static IReadOnlyList<TranslationSlip> Check(string sourceText, string? translatedText)
    {
        if (translatedText is null)
        {
            return [];
        }

        // The save removes these too (#1476), so they never reach the stored text.
        string polish = TrailingLineBreaks.RemoveFrom(translatedText, sourceText);
        if (string.IsNullOrWhiteSpace(polish))
        {
            return [];
        }

        string english = sourceText;
        List<TranslationSlip> slips = [];

        // A no-break space never warns (#1580), so a space or tab behind one at an edge still does.
        int englishFirst = english.AsSpan().IndexOfAnyExcept(NoBreakSpace);
        int polishFirst = polish.AsSpan().IndexOfAnyExcept(NoBreakSpace);
        int englishLast = english.AsSpan().LastIndexOfAnyExcept(NoBreakSpace);
        int polishLast = polish.AsSpan().LastIndexOfAnyExcept(NoBreakSpace);
        bool englishStartsBlank = englishFirst >= 0 && IsBlank(english[englishFirst]);
        bool polishStartsBlank = polishFirst >= 0 && IsBlank(polish[polishFirst]);
        bool englishEndsBlank = englishLast >= 0 && IsBlank(english[englishLast]);
        bool polishEndsBlank = polishLast >= 0 && IsBlank(polish[polishLast]);

        if (polishStartsBlank != englishStartsBlank)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.BlankAtStart,
                polishStartsBlank
                    ? $"Na początku tłumaczenia jest {BlankName(polish[polishFirst])}, a w angielskim nie ma."
                    : $"Na początku tekstu angielskiego jest {BlankName(english[englishFirst])}, a w tłumaczeniu nie ma."));
        }

        if (polishEndsBlank != englishEndsBlank)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.BlankAtEnd,
                polishEndsBlank
                    ? $"Na końcu tłumaczenia jest {BlankName(polish[polishLast])}, a w angielskim nie ma."
                    : $"Na końcu tekstu angielskiego jest {BlankName(english[englishLast])}, a w tłumaczeniu nie ma."));
        }

        // An edge that check 1 already reports is left out, so one slip never gives two lines.
        int middleStart = polishStartsBlank && !englishStartsBlank ? polish.Length - polish.TrimStart(EdgeBlanks).Length : 0;
        int middleEnd = polishEndsBlank && !englishEndsBlank ? polish.TrimEnd(EdgeBlanks).Length : polish.Length;
        if (!english.Contains(DoubleSpace, StringComparison.Ordinal)
            && polish[middleStart..middleEnd].Contains(DoubleSpace, StringComparison.Ordinal))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.DoubleSpace,
                "W tłumaczeniu są co najmniej dwie spacje z rzędu, a w angielskim nie ma."));
        }

        if (polish.Contains('"'))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.StraightQuote,
                "W tekstach gry nie ma znaku \". Mowa postaci zostaje w apostrofach ', inne cytaty piszemy w „…”."));
        }

        bool reportsEnter = HasRealLineBreak(polish) && !HasRealLineBreak(english);

        int englishLineBreaks = CountGameLineBreaks(english);
        int polishLineBreaks = CountGameLineBreaks(polish);
        if (polishLineBreaks != englishLineBreaks)
        {
            // The Enter line below says it already, so this line does not say it twice.
            string notEnter = reportsEnter ? string.Empty : @" Liczą się dwa wpisane znaki \n, nie Enter.";
            slips.Add(new TranslationSlip(
                TranslationSlipKind.LineBreakCount,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $@"Inna liczba \n niż w angielskim ({polishLineBreaks} zamiast {englishLineBreaks}).{notEnter}")));
        }

        if (reportsEnter)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.RealLineBreak,
                @"W tłumaczeniu jest Enter. Nową linię w grze robi wpisane \n, nie Enter."));
        }

        List<(Rune Character, int Index)>? invisibleCharacters = InvisibleCharactersMissingFrom(english, polish);
        if (invisibleCharacters is not null)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.InvisibleCharacter,
                InvisibleCharacterMessage(polish, invisibleCharacters)));
        }

        // Checks 5 to 7 read the text without the characters the two lines above report, so such a character at
        // an edge gives no second, false line about the mark, the quotes or the last sign.
        string visiblePolish = WithoutReportedCharacters(polish, reportsEnter, invisibleCharacters);

        string? englishMark = TrailingMarkOf(english);
        string? polishMark = TrailingMarkOf(visiblePolish);
        if (!string.Equals(englishMark, polishMark, StringComparison.Ordinal))
        {
            slips.Add(new TranslationSlip(TranslationSlipKind.GrammarMark, GrammarMarkMessage(englishMark, polishMark)));
        }

        if (english.TrimStart(EdgeBlanks).StartsWith('\'') && !visiblePolish.TrimStart(EdgeBlanks).StartsWith('\''))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.OpeningApostrophe,
                "Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie."));
        }

        string englishTail = TrimTail(english);
        string polishTail = TrimTail(visiblePolish);
        if (englishTail.EndsWith('\'') && !EndsWithClosingQuote(polishTail))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.ClosingQuote,
                @"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q."));
        }

        string englishBody = WithoutClosingQuote(englishTail);
        string polishBody = WithoutClosingQuote(polishTail);
        char? englishSign = FinalSignOf(englishBody);
        char? polishSign = FinalSignOf(polishBody);
        if (polishSign != englishSign)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.FinalSign,
                $"Inny znak na końcu niż w angielskim: w angielskim {DescribeEnd(englishSign, englishBody)}, " +
                $"w tłumaczeniu {DescribeEnd(polishSign, polishBody)}."));
        }

        return slips;
    }

    private static bool IsBlank(char character) => character is ' ' or '\t';

    private static bool IsEdgeBlank(char character) => character is ' ' or '\t' or NoBreakSpace;

    private static string BlankName(char blank) => blank == '\t' ? "tabulator" : "spacja";

    private static int CountGameLineBreaks(string text)
    {
        int count = 0;
        int index = text.IndexOf(GameLineBreak, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(GameLineBreak, index + GameLineBreak.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static bool HasRealLineBreak(string text) => text.AsSpan().ContainsAny('\r', '\n');

    /// <summary>
    /// The distinct format characters (Unicode category Cf) of the Polish that the English lacks, each with the
    /// index where it first stands, or null when there are none.
    /// </summary>
    private static List<(Rune Character, int Index)>? InvisibleCharactersMissingFrom(string english, string polish)
    {
        List<(Rune Character, int Index)>? missing = null;
        HashSet<Rune>? seen = null;
        int index = 0;
        foreach (Rune rune in polish.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format
                && (seen ??= []).Add(rune)
                && !ContainsOrdinal(english, rune))
            {
                (missing ??= []).Add((rune, index));
            }

            index += rune.Utf16SequenceLength;
        }

        return missing;
    }

    /// <summary>A culture search ignores format characters and would find one in every text, so this one is ordinal.</summary>
    private static bool ContainsOrdinal(string text, Rune rune)
    {
        Span<char> encoded = stackalloc char[2];
        int length = rune.EncodeToUtf16(encoded);
        return text.AsSpan().IndexOf(encoded[..length], StringComparison.Ordinal) >= 0;
    }

    private static string InvisibleCharacterMessage(string polish, List<(Rune Character, int Index)> characters)
    {
        string named = string.Join(
            ", ",
            characters
                .Take(MaxNamedInvisibleCharacters)
                .Select(character => string.Create(
                    CultureInfo.InvariantCulture,
                    $"U+{character.Character.Value:X4} ({PlaceOf(polish, character.Index)})")));

        if (characters.Count is 1)
        {
            return $"W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: {named}.";
        }

        string firstOnly = characters.Count > MaxNamedInvisibleCharacters
            ? string.Create(CultureInfo.InvariantCulture, $" (pierwsze {MaxNamedInvisibleCharacters} z {characters.Count})")
            : string.Empty;
        return $"W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim{firstOnly}: {named}.";
    }

    /// <summary>Where a character the translator cannot see stands: at the start, at the end, or after the text before it.</summary>
    private static string PlaceOf(string text, int index)
    {
        if (!HasVisibleCharacter(text.AsSpan(0, index)))
        {
            return "na początku";
        }

        return HasVisibleCharacter(text.AsSpan(index)) ? $"po „{VisibleTextBefore(text, index)}”" : "na końcu";
    }

    private static bool HasVisibleCharacter(ReadOnlySpan<char> text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsVisible(rune))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Spaces, line breaks, controls and format characters show nothing in the text box.</summary>
    private static bool IsVisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Format
            or UnicodeCategory.Control
            or UnicodeCategory.SpaceSeparator
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator);

    /// <summary>
    /// Up to <see cref="MaxVisibleCharactersBefore"/> visible characters before <paramref name="index"/>, with no
    /// format character or line break in them, so nothing in the quote can hide or turn the line around. A word
    /// the limit cuts is left out when a whole word is left.
    /// </summary>
    private static string VisibleTextBefore(string text, int index)
    {
        int start = index;
        int visible = 0;
        while (start > 0 && visible < MaxVisibleCharactersBefore)
        {
            Rune.DecodeLastFromUtf16(text.AsSpan(0, start), out Rune rune, out int length);
            start -= length;
            if (IsVisible(rune))
            {
                visible++;
            }
        }

        string context = Collapsed(text.AsSpan(start, index - start));
        if (StartsInsideAWord(text, start))
        {
            int firstSpace = context.IndexOf(' ');
            if (firstSpace >= 0)
            {
                context = context[(firstSpace + 1)..];
            }
        }

        return context;
    }

    private static bool StartsInsideAWord(string text, int start)
    {
        while (start > 0)
        {
            Rune.DecodeLastFromUtf16(text.AsSpan(0, start), out Rune rune, out int length);
            if (Rune.GetUnicodeCategory(rune) is not UnicodeCategory.Format)
            {
                return IsVisible(rune);
            }

            start -= length;
        }

        return false;
    }

    /// <summary>Leaves the format characters out, turns each run of other invisible characters into one space and trims the ends.</summary>
    private static string Collapsed(ReadOnlySpan<char> text)
    {
        StringBuilder collapsed = new();
        bool spaceBefore = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsVisible(rune))
            {
                if (spaceBefore && collapsed.Length > 0)
                {
                    collapsed.Append(' ');
                }

                spaceBefore = false;
                collapsed.Append(rune.ToString());
            }
            else if (Rune.GetUnicodeCategory(rune) is not UnicodeCategory.Format)
            {
                spaceBefore = true;
            }
        }

        return collapsed.ToString();
    }

    /// <summary>The same instance when nothing is reported, because a posted text can be far longer than the textarea allows.</summary>
    private static string WithoutReportedCharacters(
        string polish,
        bool reportsEnter,
        List<(Rune Character, int Index)>? invisibleCharacters)
    {
        if (!reportsEnter && invisibleCharacters is null)
        {
            return polish;
        }

        HashSet<Rune> reported = invisibleCharacters is null ? [] : [.. invisibleCharacters.Select(character => character.Character)];
        StringBuilder kept = new(polish.Length);
        int index = 0;
        foreach (Rune rune in polish.EnumerateRunes())
        {
            int length = rune.Utf16SequenceLength;
            bool isReportedEnter = reportsEnter && rune.Value is '\r' or '\n';
            if (!isReportedEnter && !reported.Contains(rune))
            {
                kept.Append(polish, index, length);
            }

            index += length;
        }

        return kept.ToString();
    }

    private static string? TrailingMarkOf(string text)
    {
        int end = WithoutTrailingBlanks(text, text.Length);
        int start = MarkStartBefore(text, end);
        return start < 0 ? null : text[start..end];
    }

    /// <summary>
    /// Where the grammar mark that ends at <paramref name="end"/> starts, or -1: <c>[</c>, one to four ASCII
    /// letters, <c>]</c> (#1477).
    /// </summary>
    private static int MarkStartBefore(string text, int end)
    {
        if (end < 3 || text[end - 1] != ']')
        {
            return -1;
        }

        int index = end - 2;
        while (index >= 0 && end - 2 - index < 5 && char.IsAsciiLetter(text[index]))
        {
            index--;
        }

        int letters = end - 2 - index;
        return letters is >= 1 and <= 4 && index >= 0 && text[index] == '[' ? index : -1;
    }

    private static int WithoutTrailingBlanks(string text, int end)
    {
        while (end > 0 && IsEdgeBlank(text[end - 1]))
        {
            end--;
        }

        return end;
    }

    private static string GrammarMarkMessage(string? englishMark, string? polishMark) =>
        (englishMark, polishMark) switch
        {
            (not null, null) => $"Tekst angielski kończy się znacznikiem {englishMark}, a tłumaczenie nie.",
            (null, not null) => $"Tłumaczenie kończy się znacznikiem {polishMark}, a tekst angielski nie ma znacznika.",
            _ => $"Tłumaczenie kończy się znacznikiem {polishMark}, a tekst angielski znacznikiem {englishMark}."
        };

    /// <summary>
    /// The owner's order: blanks, the grammar mark with the blanks around it, blanks again, then a trailing
    /// run of <c>\n</c>. Blanks between those <c>\n</c> go with them. It moves one end index and copies
    /// once, because a posted text can be far longer than the textarea allows.
    /// </summary>
    private static string TrimTail(string text)
    {
        int end = WithoutTrailingBlanks(text, text.Length);

        int markStart = MarkStartBefore(text, end);
        if (markStart >= 0)
        {
            end = WithoutTrailingBlanks(text, markStart);
        }

        while (text.AsSpan(0, end).EndsWith(GameLineBreak, StringComparison.Ordinal))
        {
            end = WithoutTrailingBlanks(text, end - GameLineBreak.Length);
        }

        return text[..end];
    }

    private static bool EndsWithClosingQuote(string tail) =>
        tail.EndsWith('\'') || tail.EndsWith('”') || tail.EndsWith(GameQuote, StringComparison.Ordinal);

    private static string WithoutClosingQuote(string tail)
    {
        if (tail.EndsWith(GameQuote, StringComparison.Ordinal))
        {
            return tail[..^GameQuote.Length];
        }

        return tail.EndsWith('\'') || tail.EndsWith('”') ? tail[..^1] : tail;
    }

    /// <summary>A run of three or more dots and <c>…</c> are the same sign. Two dots read as one.</summary>
    private static char? FinalSignOf(string text)
    {
        if (text.EndsWith(Ellipsis) || text.EndsWith(ThreeDots, StringComparison.Ordinal))
        {
            return Ellipsis;
        }

        return text.Length > 0 && text[^1] is '.' or '!' or '?' or ':' ? text[^1] : null;
    }

    /// <summary>
    /// Names what the text really ends with, so the line stays true when it ends with a quote that the
    /// check does not strip, such as <c>’</c> or <c>"</c>.
    /// </summary>
    private static string DescribeEnd(char? sign, string text) =>
        sign switch
        {
            '.' => "kropka (.)",
            '!' => "wykrzyknik (!)",
            '?' => "znak zapytania (?)",
            ':' => "dwukropek (:)",
            Ellipsis => "wielokropek (…)",
            _ => DescribeNoSign(text)
        };

    /// <summary>
    /// A real line break is named as Enter, and a control, format or separator character by its code point, so
    /// the line does not show an empty bracket for it.
    /// </summary>
    private static string DescribeNoSign(string text)
    {
        if (text.Length == 0)
        {
            return "brak znaku";
        }

        char last = text[^1];
        if (last == ' ')
        {
            return "brak znaku (na końcu jest spacja)";
        }

        if (last == '\t')
        {
            return "brak znaku (na końcu jest tabulator)";
        }

        if (last is '\r' or '\n')
        {
            return "brak znaku (na końcu jest Enter)";
        }

        // Only one closing quote is trimmed, so a second \q can be left. Its q belongs to the quote, not to a word.
        if (text.EndsWith(GameQuote, StringComparison.Ordinal))
        {
            return @"brak znaku (na końcu jest \q)";
        }

        return CharUnicodeInfo.GetUnicodeCategory(last) switch
        {
            UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark
                or UnicodeCategory.Surrogate => "brak znaku",
            UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.SpaceSeparator
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator =>
                string.Create(CultureInfo.InvariantCulture, $"brak znaku (na końcu jest niewidoczny znak U+{(int)last:X4})"),
            _ when char.IsLetterOrDigit(last) => "brak znaku",
            _ => $"brak znaku (na końcu jest {last})"
        };
    }
}

internal enum TranslationSlipKind
{
    BlankAtStart,
    BlankAtEnd,
    DoubleSpace,
    StraightQuote,
    LineBreakCount,
    RealLineBreak,
    InvisibleCharacter,
    GrammarMark,
    OpeningApostrophe,
    ClosingQuote,
    FinalSign
}

/// <param name="Message">One short Polish sentence that says what differs from the English.</param>
internal sealed record TranslationSlip(TranslationSlipKind Kind, string Message);
