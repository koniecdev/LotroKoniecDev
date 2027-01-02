using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Compares the Polish text with the English text of the same row and lists the small slips that every
/// review sends back: at the edges of the whole text (#1489), an Enter and an invisible character (#1580), and
/// inside the text, in its paragraphs, spacing and own choices (#1685). A slip never refuses a save, because
/// some differences are right in Polish: a save stops once on it, and „Zapisz mimo to” saves (#1571). The
/// shapes of checks 1, 6 and 7 follow the owner decision of 2026-11-22 on #1489; the invisible characters and
/// U+00A0 follow the one of 2026-11-30 on #1580.
/// </summary>
internal static partial class TranslationSlipChecker
{
    /// <summary>The game writes a line break as these two characters, never as a real CR or LF (ADR-0039).</summary>
    private const string GameLineBreak = @"\n";

    /// <summary>The game writes this quote as two characters, as it does its line break, so it counts as a closing quote.</summary>
    private const string GameQuote = @"\q";

    /// <summary>In Polish the full stop stands after the closing quote, so the quote is not the last character (#1755).</summary>
    private const string PolishQuoteWithFullStop = "”.";

    private const string DoubleSpace = "  ";
    private const string ThreeDots = "...";
    private const char Ellipsis = '…';
    private const string FinalSigns = ".!?:…";
    private const char NoBreakSpace = '\u00A0';
    private const int MaxNamedPlaces = 5;
    private const int MaxQuotedVisibleCharacters = 20;

    /// <summary>No mark of the game's own texts is longer (#1477).</summary>
    private const int MaxMarkLetters = 4;

    /// <summary><c>m</c> and <c>f</c>, the letters a translator may add to a Polish mark (#1795).</summary>
    private const int GenderLetters = 2;

    /// <summary>The checks that trim an edge read past a no-break space as past a space (#1580).</summary>
    private static readonly char[] EdgeBlanks = [' ', '\t', NoBreakSpace];

    /// <summary>The slips in check order. A row with no Polish yet, or a blank one, has none.</summary>
    public static IReadOnlyList<TranslationSlip> Check(string sourceText, string? translatedText)
    {
        if (translatedText is null)
        {
            return [];
        }

        // What the save takes out never reaches the stored text, so it is no slip.
        string polish = StoredPolish.From(translatedText, sourceText);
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
        bool reportsDoubleSpace = !english.Contains(DoubleSpace, StringComparison.Ordinal)
            && polish[middleStart..middleEnd].Contains(DoubleSpace, StringComparison.Ordinal);
        if (reportsDoubleSpace)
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

        // Each check below that reads the forms looks for its own first form with the slip, because two versions can
        // have different ones. With no such form, both parts are null and the pattern does not match.
        List<(string English, string Polish)> typedForms = ChoiceForms.Pairs(english, polish);
        if (typedForms.Find(HasOtherLineBreakCount) is (string englishForm, string polishForm))
        {
            int englishLineBreaks = CountGameLineBreaks(englishForm);
            int polishLineBreaks = CountGameLineBreaks(polishForm);

            // The Enter line below says it already, so this line does not say it twice.
            string notEnter = reportsEnter ? string.Empty : @" Liczą się dwa wpisane znaki \n, nie Enter.";
            slips.Add(new TranslationSlip(
                TranslationSlipKind.LineBreakCount,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $@"Inna liczba \n niż w angielskim ({polishLineBreaks} zamiast {englishLineBreaks}).{notEnter}{VersionNote(typedForms, HasOtherLineBreakCount)}")));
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

        // The checks below read the text without the characters the two lines above report, so one slip gives one
        // line. Only the spacing check keeps those characters: an Enter after a comma is not a missing space.
        string visiblePolish = WithoutReportedCharacters(polish, reportsEnter, invisibleCharacters);

        // A long English mark leaves room for both gender letters in the Polish one, so a wrong letter there is named,
        // not called a missing mark. Any longer bracket stays plain text.
        string? englishMark = TrailingMarkOf(english, MaxMarkLetters);
        int englishLetters = englishMark?.Trim('[', ']').Length ?? 0;
        string? polishMark = TrailingMarkOf(visiblePolish, Math.Max(MaxMarkLetters, englishLetters + GenderLetters));
        if (!MarksAgree(englishMark, polishMark))
        {
            slips.Add(new TranslationSlip(TranslationSlipKind.GrammarMark, GrammarMarkMessage(englishMark, polishMark)));
        }

        List<(string English, string Polish)> forms = ChoiceForms.Pairs(english, visiblePolish);
        if (forms.Exists(LosesOpeningApostrophe))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.OpeningApostrophe,
                $"Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie.{VersionNote(forms, LosesOpeningApostrophe)}"));
        }

        List<(string English, string Polish)> tails = forms
            .ConvertAll(form => (TrimTail(form.English, englishMark), TrimTail(form.Polish, polishMark)));
        if (tails.Exists(LosesClosingQuote))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.ClosingQuote,
                $@"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q.{VersionNote(tails, LosesClosingQuote)}"));
        }

        if (tails.Find(HasOtherFinalSign) is (string englishTail, string polishTail))
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.FinalSign,
                $"Inny znak na końcu niż w angielskim: {DescribeEnds(WithoutClosingQuote(englishTail), WithoutClosingQuote(polishTail))}." +
                VersionNote(tails, HasOtherFinalSign)));
        }

        (string English, string Polish) typedTail = (TrimTail(english, englishMark), TrimTail(visiblePolish, polishMark));
        slips.AddRange(ParagraphSlipsOfForms(typedTail, tails, reportsDoubleSpace));
        slips.AddRange(MissingSpaceSlips(english, polish, visiblePolish));
        slips.AddRange(ChoiceSlips(english, visiblePolish));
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
        string line = characters.Count is 1
            ? "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim"
            : "W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim";
        return WithPlaces(
            line,
            characters.Count,
            characters.Select(character => string.Create(
                CultureInfo.InvariantCulture,
                $"U+{character.Character.Value:X4} ({PlaceOf(polish, character.Index)})")));
    }

    /// <summary>Names the first few places only, so one line stays short however many there are.</summary>
    private static string WithPlaces(string line, int count, IEnumerable<string> places, string separator = ", ")
    {
        string firstOnly = count > MaxNamedPlaces
            ? string.Create(CultureInfo.InvariantCulture, $" (pierwsze {MaxNamedPlaces} z {count})")
            : string.Empty;
        return $"{line}{firstOnly}: {string.Join(separator, places.Take(MaxNamedPlaces))}.";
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
    /// Up to <see cref="MaxQuotedVisibleCharacters"/> visible characters before <paramref name="index"/>, with no
    /// format character or line break in them, so nothing in the quote can hide or turn the line around. A word
    /// the limit cuts is left out when a whole word is left.
    /// </summary>
    private static string VisibleTextBefore(string text, int index)
    {
        int start = index;
        int visible = 0;
        while (start > 0 && visible < MaxQuotedVisibleCharacters)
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

    /// <summary>The same quote as <see cref="VisibleTextBefore"/>, read from the start of the text.</summary>
    private static string FirstVisibleText(string text)
    {
        int end = 0;
        int visible = 0;
        while (end < text.Length && visible < MaxQuotedVisibleCharacters)
        {
            Rune.DecodeFromUtf16(text.AsSpan(end), out Rune rune, out int length);
            end += length;
            if (IsVisible(rune))
            {
                visible++;
            }
        }

        string context = Collapsed(text.AsSpan(0, end));
        if (EndsInsideAWord(text, end))
        {
            int lastSpace = context.LastIndexOf(' ');
            if (lastSpace >= 0)
            {
                context = context[..lastSpace];
            }
        }

        return context;
    }

    private static bool EndsInsideAWord(string text, int end)
    {
        while (end < text.Length)
        {
            Rune.DecodeFromUtf16(text.AsSpan(end), out Rune rune, out int length);
            if (Rune.GetUnicodeCategory(rune) is not UnicodeCategory.Format)
            {
                return IsVisible(rune);
            }

            end += length;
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

    /// <summary>
    /// The grammar mark at the end of the text, or null: <c>[</c>, one to <paramref name="maxLetters"/> ASCII
    /// letters, <c>]</c>. Blanks after it are left out.
    /// </summary>
    private static string? TrailingMarkOf(string text, int maxLetters)
    {
        int end = WithoutTrailingBlanks(text, text.Length);
        if (end < 3 || text[end - 1] != ']')
        {
            return null;
        }

        int lastLetter = end - 2;
        int index = lastLetter;
        while (index >= 0 && lastLetter - index < maxLetters && char.IsAsciiLetter(text[index]))
        {
            index--;
        }

        return index >= 0 && index < lastLetter && text[index] == '[' ? text[index..end] : null;
    }

    /// <summary>
    /// The wiki lets a translator add one <c>m</c> or <c>f</c> to a lower-case mark that has neither (#1433). The
    /// game reads the letters as a set, so the added one may stand anywhere.
    /// </summary>
    private static bool MarksAgree(string? englishMark, string? polishMark)
    {
        if (string.Equals(englishMark, polishMark, StringComparison.Ordinal))
        {
            return true;
        }

        return englishMark is not null
            && polishMark is not null
            && polishMark.Length == englishMark.Length + 1
            && !englishMark.AsSpan().ContainsAnyInRange('A', 'Z')
            && !englishMark.AsSpan().ContainsAny('m', 'f')
            && (IsEnglishMarkWith("m") || IsEnglishMarkWith("f"));

        bool IsEnglishMarkWith(string letter) =>
            string.Equals(polishMark.Replace(letter, string.Empty, StringComparison.Ordinal), englishMark, StringComparison.Ordinal);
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

    private static string TrimTail(string text) => TrimTail(text, TrailingMarkOf(text, MaxMarkLetters));

    /// <summary>
    /// The owner's order: blanks, the grammar mark that <see cref="TrailingMarkOf"/> found with the blanks around
    /// it, then a trailing run of <c>\n</c>. Blanks between those <c>\n</c> go with them. It moves one end index
    /// and copies once, because a posted text can be far longer than the textarea allows.
    /// </summary>
    private static string TrimTail(string text, string? mark)
    {
        int end = WithoutTrailingBlanks(text, text.Length);
        if (mark is not null)
        {
            end = WithoutTrailingBlanks(text, end - mark.Length);
        }

        while (text.AsSpan(0, end).EndsWith(GameLineBreak, StringComparison.Ordinal))
        {
            end = WithoutTrailingBlanks(text, end - GameLineBreak.Length);
        }

        return text[..end];
    }

    /// <summary>Says which version a line is about, when another version has no such slip.</summary>
    private static string VersionNote(
        List<(string English, string Polish)> forms,
        Predicate<(string English, string Polish)> hasSlip) =>
        forms.TrueForAll(hasSlip)
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $" Dotyczy {forms.FindIndex(hasSlip) + 1}. wersji wyboru.");

    private static bool HasOtherLineBreakCount((string English, string Polish) form) =>
        CountGameLineBreaks(form.English) != CountGameLineBreaks(form.Polish);

    private static bool LosesOpeningApostrophe((string English, string Polish) form) =>
        LosesOpeningApostrophe(form.English, form.Polish);

    private static bool LosesClosingQuote((string English, string Polish) tail) => LosesClosingQuote(tail.English, tail.Polish);

    private static bool HasOtherFinalSign((string English, string Polish) tail) => !HasSameFinalSign(tail.English, tail.Polish);

    private static bool LosesOpeningApostrophe(string english, string polish) =>
        english.TrimStart(EdgeBlanks).StartsWith('\'') && !polish.TrimStart(EdgeBlanks).StartsWith('\'');

    /// <summary>
    /// A ”. closes only the title before it. So it is not enough when the English closes a title and then the
    /// speech, as in 'Boy.'' or 'Boy'.' (#1755).
    /// </summary>
    private static bool LosesClosingQuote(string englishTail, string polishTail)
    {
        if (!englishTail.EndsWith('\'') || EndsWithClosingQuote(polishTail))
        {
            return false;
        }

        bool closesTitleAndSpeech = englishTail.AsSpan(0, englishTail.Length - 1).TrimEnd(FinalSigns).EndsWith('\'');
        return closesTitleAndSpeech || !polishTail.EndsWith(PolishQuoteWithFullStop, StringComparison.Ordinal);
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

        return text.Length > 0 && FinalSigns.Contains(text[^1]) ? text[^1] : null;
    }

    private static bool HasSameFinalSign(string englishTail, string polishTail)
    {
        char? polishSign = FinalSignOf(WithoutClosingQuote(polishTail));
        if (polishSign == FinalSignOf(WithoutClosingQuote(englishTail)))
        {
            return true;
        }

        // A title that ends a speech: 'Boy.'' in English is „Chłopiec”.' in Polish (#1755). Both Polish quotes must
        // be there, so a lost one still gives a line.
        return englishTail is [.., '\'', '\'']
            && polishTail.EndsWith('\'')
            && polishTail.AsSpan(0, polishTail.Length - 1).TrimEnd(FinalSigns).EndsWith('”')
            && polishSign == FinalSignOf(englishTail[..^2]);
    }

    private static string DescribeEnds(string englishBody, string polishBody) =>
        $"w angielskim {DescribeEnd(FinalSignOf(englishBody), englishBody)}, " +
        $"w tłumaczeniu {DescribeEnd(FinalSignOf(polishBody), polishBody)}";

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

    /// <summary>
    /// Every kind of slip comes from the first form that has it. Only the space at the start comes from the typed
    /// text: an empty version, such as the one in <c>#1:{[!n]} #1:</c>, leaves the space behind it at the start. But
    /// a choice with a break inside gives a typed text other paragraphs, and then the forms tell this one too.
    /// </summary>
    private static IEnumerable<TranslationSlip> ParagraphSlipsOfForms(
        (string English, string Polish) typedTail,
        List<(string English, string Polish)> tails,
        bool reportsDoubleSpace)
    {
        (int English, int Polish) typedBreaks = ParagraphBreaksOf(typedTail);
        bool hasTypedParagraphs = tails.TrueForAll(tail => ParagraphBreaksOf(tail) == typedBreaks);
        List<TranslationSlip> slips = hasTypedParagraphs
            ? ParagraphSlips(typedTail.English, typedTail.Polish, reportsDoubleSpace)
                .FindAll(slip => slip.Kind is TranslationSlipKind.ParagraphStartSpace)
            : [];
        foreach ((string english, string polish) in tails)
        {
            List<TranslationSlip> formSlips = ParagraphSlips(english, polish, reportsDoubleSpace);
            formSlips.RemoveAll(slip => hasTypedParagraphs && slip.Kind is TranslationSlipKind.ParagraphStartSpace
                || slips.Exists(earlier => earlier.Kind == slip.Kind));
            slips.AddRange(formSlips);
        }

        return slips.OrderBy(slip => slip.Kind);
    }

    private static (int English, int Polish) ParagraphBreaksOf((string English, string Polish) tail) =>
        (ParagraphBreak().Count(tail.English), ParagraphBreak().Count(tail.Polish));

    /// <summary>
    /// Compares two texts, or one form of each, paragraph by paragraph, when both have the same number. The start of
    /// the first one and the end of the last one belong to the whole-text checks, so they are not read here again.
    /// </summary>
    private static List<TranslationSlip> ParagraphSlips(string englishTail, string polishTail, bool reportsDoubleSpace)
    {
        string[] english = ParagraphBreak().Split(englishTail);
        string[] polish = ParagraphBreak().Split(polishTail);
        if (english.Length != polish.Length)
        {
            return [];
        }

        List<int> startSpaces = [];
        List<int> lostOpenings = [];
        List<int> extraClosings = [];
        List<int> lostClosings = [];
        List<int> otherSigns = [];
        for (int index = 0; index < english.Length; index++)
        {
            if (index > 0)
            {
                bool isInDoubleSpaceLine = reportsDoubleSpace && polish[index].StartsWith(DoubleSpace, StringComparison.Ordinal);
                if (polish[index].StartsWith(' ') && !english[index].StartsWith(' ') && !isInDoubleSpaceLine)
                {
                    startSpaces.Add(index);
                }

                if (LosesOpeningApostrophe(english[index], polish[index]))
                {
                    lostOpenings.Add(index);
                }
            }

            if (index < english.Length - 1)
            {
                string englishEnd = TrimTail(english[index]);
                string polishEnd = TrimTail(polish[index]);
                if (polishEnd.EndsWith('\'') && !englishEnd.EndsWith('\''))
                {
                    extraClosings.Add(index);
                }

                if (LosesClosingQuote(englishEnd, polishEnd))
                {
                    lostClosings.Add(index);
                }

                if (!HasSameFinalSign(englishEnd, polishEnd))
                {
                    otherSigns.Add(index);
                }
            }
        }

        // Both texts can start with a break. The reader sees nothing before it, so that empty part gets no number.
        int firstNumber = HasVisibleCharacter(english[0]) || HasVisibleCharacter(polish[0]) ? 1 : 0;
        List<TranslationSlip> slips = [];
        AddSlip(TranslationSlipKind.ParagraphStartSpace, "Na początku akapitu jest spacja, a w angielskim nie ma", startSpaces);
        AddSlip(
            TranslationSlipKind.ParagraphOpeningApostrophe,
            "Akapit angielski zaczyna się apostrofem ', a w tłumaczeniu nie",
            lostOpenings);
        AddSlip(
            TranslationSlipKind.ParagraphClosingApostrophe,
            "Akapit tłumaczenia kończy się apostrofem ', a w angielskim nie",
            extraClosings);
        AddSlip(
            TranslationSlipKind.ParagraphClosingApostrophe,
            @"Akapit angielski kończy się apostrofem ', a w tłumaczeniu nie kończy się ani ', ani ”, ani \q",
            lostClosings);
        if (otherSigns.Count > 0)
        {
            slips.Add(new TranslationSlip(
                TranslationSlipKind.ParagraphFinalSign,
                WithPlaces(
                    "Inny znak na końcu akapitu niż w angielskim",
                    otherSigns.Count,
                    otherSigns.Select(index => $"{NameOf(index)}: {DescribeEnds(BodyOf(english[index]), BodyOf(polish[index]))}"),
                    separator: "; ")));
        }

        return slips;

        void AddSlip(TranslationSlipKind kind, string line, List<int> paragraphs)
        {
            if (paragraphs.Count > 0)
            {
                slips.Add(new TranslationSlip(kind, WithPlaces(line, paragraphs.Count, paragraphs.Select(NameOf))));
            }
        }

        string NameOf(int index)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"akapit {index + firstNumber}");
            string firstWords = FirstVisibleText(polish[index]);
            return firstWords.Length == 0 ? name : $"{name} („{firstWords}”)";
        }

        static string BodyOf(string paragraph) => WithoutClosingQuote(TrimTail(paragraph));
    }

    private static IEnumerable<TranslationSlip> MissingSpaceSlips(string english, string polish, string visiblePolish)
    {
        if (!AddsAliasToWholeEnglish(english, visiblePolish)
            && MissingSpaceSlip(CommaBeforeLetter(), "przecinku", english, polish) is { } commaSlip)
        {
            yield return commaSlip;
        }

        if (MissingSpaceSlip(EllipsisBeforeLetter(), "wielokropku", english, polish) is { } ellipsisSlip)
        {
            yield return ellipsisSlip;
        }
    }

    /// <summary>
    /// The wiki asks for a chat command as the unchanged English, a comma with no space and the Polish alias:
    /// <c>loc,położenie</c>.
    /// </summary>
    private static bool AddsAliasToWholeEnglish(string english, string visiblePolish)
    {
        ReadOnlySpan<char> start = visiblePolish.AsSpan().TrimStart(EdgeBlanks);
        return start.StartsWith(english, StringComparison.Ordinal) && start[english.Length..].StartsWith(',');
    }

    /// <summary>
    /// Places are named only when the English has none of them, and then every typed one, because each version of a
    /// choice needs its space. Otherwise the line could point at one that is right, such as a copied
    /// <c>...a fine name</c>, so it gives the counts as the player reads them.
    /// </summary>
    private static TranslationSlip? MissingSpaceSlip(Regex signBeforeLetter, string signName, string english, string polish)
    {
        bool readsChoices = ChoiceForms.CanRead(english, polish);
        (int englishCount, _, _) = MissingSpacesIn(english, signBeforeLetter, readsChoices);
        (int polishCount, int typedCount, List<int> firstLetters) = MissingSpacesIn(polish, signBeforeLetter, readsChoices);
        if (polishCount <= englishCount)
        {
            return null;
        }

        string message = englishCount == 0
            ? WithPlaces(
                $"Brakuje spacji po {signName}",
                typedCount,
                firstLetters.Select(letter => $"„{VisibleTextBefore(polish, letter)}”"))
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Więcej miejsc bez spacji po {signName} niż w angielskim ({polishCount} zamiast {englishCount}).");
        return new TranslationSlip(TranslationSlipKind.MissingSpace, message);
    }

    /// <summary>
    /// The places as the player reads them, where a choice counts as its version with the most, then all the typed
    /// ones, and the index of the letter at the first few typed ones. Both counts are the same when the choices are
    /// not read.
    /// </summary>
    private static (int Count, int TypedCount, List<int> FirstLetters) MissingSpacesIn(
        string text,
        Regex signBeforeLetter,
        bool readsChoices)
    {
        int count = 0;
        int typedCount = 0;
        List<int> firstLetters = [];
        int start = 0;
        if (readsChoices)
        {
            foreach (ValueMatch choice in ChoiceForms.ChoicesIn(text))
            {
                count += CountBetween(start, choice.Index);
                start = choice.Index + choice.Length;

                // The label stands in front of the first version and has no such place.
                int most = 0;
                int version = choice.Index;
                while (version < start)
                {
                    int end = version + text.AsSpan(version).IndexOfAny('|', '}');
                    most = Math.Max(most, CountBetween(version, end));
                    version = end + 1;
                }

                count += most;
            }
        }

        count += CountBetween(start, text.Length);
        return (count, typedCount, firstLetters);

        int CountBetween(int from, int to)
        {
            int places = 0;
            foreach (ValueMatch match in signBeforeLetter.EnumerateMatches(text.AsSpan(from, to - from)))
            {
                // A whole mark, so none of its commas lacks a space.
                int index = from + match.Index;
                if (text[index] == '[')
                {
                    continue;
                }

                places++;
                if (firstLetters.Count < MaxNamedPlaces)
                {
                    firstLetters.Add(index + match.Length - 1);
                }
            }

            typedCount += places;
            return places;
        }
    }

    /// <summary>
    /// The game drops a choice in a text with no placeholder (tested in the game, #1433). What it does when the
    /// placeholder only lacks the label is not known, so that line does not say it.
    /// </summary>
    private static IEnumerable<TranslationSlip> ChoiceSlips(string english, string visiblePolish)
    {
        List<string> numbers = [.. UnlabelledChoicesOf(visiblePolish).Except(UnlabelledChoicesOf(english), StringComparer.Ordinal)];
        if (numbers.Count == 0)
        {
            yield break;
        }

        // The save refuses a lost placeholder, so the English tells whether this text can have a label at all.
        (string line, string advice) = english.Contains(PlaceholderAnalyzer.Placeholder, StringComparison.Ordinal)
            ? ($"Brakuje oznaczenia tuż przed {PlaceholderAnalyzer.Placeholder} dla wyboru",
                $"Przed {PlaceholderAnalyzer.Placeholder} i przed klamrami musi stać to samo oznaczenie.")
            : ($"Gra usunie wybór, bo w tekście angielskim nie ma {PlaceholderAnalyzer.Placeholder}",
                "Ułóż zdanie bez formy męskiej i żeńskiej.");
        string places = WithPlaces(line, numbers.Count, numbers.Select(number => $"#{number}:{{…}}"));
        yield return new TranslationSlip(
            TranslationSlipKind.UnlabelledChoice,
            $"{places} {advice} Zobacz „Własny wariant płci” w Zasadach tłumaczenia.");
    }

    /// <summary>
    /// The numbers of the <c>#1:{…}</c> choices with no <c>#1:</c> label before a placeholder in the same text,
    /// each once, in the order they first stand. They stay strings, because a typed number can be too long for
    /// an <c>int</c>. A posted text can be far longer than the textarea allows, so a repeated number costs nothing.
    /// </summary>
    private static IEnumerable<string> UnlabelledChoicesOf(string text)
    {
        List<string> choices = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        HashSet<string> labels = new(StringComparer.Ordinal);
        HashSet<string>.AlternateLookup<ReadOnlySpan<char>> seenSpans = seen.GetAlternateLookup<ReadOnlySpan<char>>();
        HashSet<string>.AlternateLookup<ReadOnlySpan<char>> labelSpans = labels.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (ValueMatch match in ChoiceOrLabel().EnumerateMatches(text))
        {
            ReadOnlySpan<char> found = text.AsSpan(match.Index, match.Length);
            ReadOnlySpan<char> number = found[1..found.IndexOf(':')];
            if (found[^1] is not '{')
            {
                labelSpans.Add(number);
            }
            else if (seenSpans.Add(number))
            {
                choices.Add(number.ToString());
            }
        }

        return choices.Where(number => !labels.Contains(number));
    }

    /// <summary>Two or more typed <c>\n</c>, with blanks between them as in <see cref="TrimTail(string, string)"/>.</summary>
    [GeneratedRegex(@"\\n(?:[ \t\u00A0]*\\n)+", RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphBreak();

    /// <summary>
    /// A bracket with no space in it is a mark of the game, such as <c>[U,D,L]</c>. It matches as a whole, so that
    /// its commas are not read. An Enter or an invisible character in it changes nothing: its own line reports it.
    /// </summary>
    [GeneratedRegex(@"\[[^ \[\]]+\]|,\p{L}", RegexOptions.CultureInvariant)]
    private static partial Regex CommaBeforeLetter();

    /// <summary>
    /// Two dots count too, because the English writes <c>..win</c> as well. A pattern for a whole run of dots
    /// would grow with the square of the run's length, so this one has a fixed length.
    /// </summary>
    [GeneratedRegex(@"(?:…|\.\.)\p{L}", RegexOptions.CultureInvariant)]
    private static partial Regex EllipsisBeforeLetter();

    /// <summary>
    /// A race choice has a negative number (<c>#-1:{…}</c>) and never matches. Every number in the game's texts has
    /// one digit, so a longer run than the limit is not a choice and never stands in the line.
    /// </summary>
    [GeneratedRegex("#[0-9]{1,20}:(?:\\{|\\^?" + PlaceholderAnalyzer.Placeholder + ")", RegexOptions.CultureInvariant)]
    private static partial Regex ChoiceOrLabel();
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
    FinalSign,
    ParagraphStartSpace,
    ParagraphOpeningApostrophe,
    ParagraphClosingApostrophe,
    ParagraphFinalSign,
    MissingSpace,
    UnlabelledChoice,

    /// <summary>From <see cref="GlossaryTermChecker"/>, which reads the row's glossary terms too (#1369).</summary>
    GlossaryTerm
}

/// <param name="Message">A short Polish text that says what differs from the English.</param>
internal sealed record TranslationSlip(TranslationSlipKind Kind, string Message);
