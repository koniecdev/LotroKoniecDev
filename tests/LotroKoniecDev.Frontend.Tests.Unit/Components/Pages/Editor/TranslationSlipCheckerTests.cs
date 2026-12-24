using System.Diagnostics;
using LotroKoniecDev.Frontend.Components.Pages.Editor;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

public sealed class TranslationSlipCheckerTests
{
    private const string Token = "<--DO_NOT_TOUCH!-->";

    /// <summary>The game's line break: two typed characters, not a real LF.</summary>
    private const string Br = @"\n";

    private const string ParagraphBr = Br + Br;

    private const string GameQuote = @"\q";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t ")]
    [InlineData("\u00A0")]
    [InlineData("\r\n")]
    [InlineData("\n\n")]
    public void Check_WhenThePolishIsMissingOrBlank_FindsNoSlip(string? translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'Hello.' [D]", translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Plain English line.", "Zwykły polski wiersz.")]
    [InlineData("Zażółć gęślą jaźń?", "Zażółć gęślą jaźń?")]
    [InlineData("You have " + Token + " of " + Token + " items.", "Masz " + Token + " z " + Token + " przedmiotów.")]
    [InlineData(Token + " gained " + Token, Token + " zdobywa " + Token)]
    [InlineData("Hello " + Token + "!", "Cześć " + Token + "!")]
    [InlineData("", "Tekst bez znaku na końcu")]
    [InlineData("Hello?!", "Cześć!")]
    [InlineData("Line one" + Br + "Line two.", "Wiersz pierwszy" + Br + "Wiersz drugi.")]
    public void Check_WhenThePolishMatchesTheEnglishOnEveryPoint_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'The Age of the Elves is over.'", "'Czas elfów dobiegł końca.'")]
    [InlineData("'First we rest." + Br + Br + "'Then we ride to Bree.'", "'Najpierw odpoczniemy." + Br + Br + "'Potem ruszymy do Bree.'")]
    [InlineData("Strider says, 'Get set...'", "Obieżyświat mówi: 'Uwaga...'")]
    [InlineData("Find the book 'Tales of the North'", "Znajdź książkę „Opowieści z Północy”")]
    [InlineData("...the missing page of 'The Watch Against the Night.'", "...brakującą stronę „Straży Przeciw Nocy”.")]
    [InlineData("Hello, " + Token + ". You have come a long way.", "Witaj, #2:" + Token + ". #2:{Przebyłeś[m]|Przebyłaś[f]} długą drogę.")]
    [InlineData(
        "#-1:{Speak with Mundo Sackville-Baggins[O]|Speak with Jon Brackenbrook in Archet[U,D,L]}",
        "#-1:{Porozmawiaj z Mundo Sackville-Bagginsem[O]|Porozmawiaj z Jonem Brackenbrookiem w Archet[U,D,L]}")]
    [InlineData("Used #1:{the[!n]} #1:" + Token, "Użyto #1:{[!n]} #1:" + Token)]
    [InlineData("Collected #1:{ [P]| [p]| the } #1:" + Token, "Zebrano #1:{ [P]| [p]| } #1:" + Token)]
    [InlineData("loc", "loc,położenie")]
    [InlineData("finditems,fi", "finditems,fi,znajdź")]
    [InlineData("reply, r", "reply, r,odpowiedz")]
    [InlineData("dance", "tańcz")]
    public void Check_TheExamplesOfTheWikiPagesOnSpeechChoicesAndCommands_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.", "Cześć.\r\n")]
    [InlineData("Hello.", "Cześć.\n\n")]
    [InlineData("Hello.", "Cześć.\r")]
    public void Check_WhenThePolishEndsWithAnEnterTheSaveRemoves_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.\n")]
    [InlineData("Hello.\r")]
    public void Check_WhenTheEnglishEndsWithARealLineBreak_KeepsThePolishLineBreaksAsTheSaveDoes(string sourceText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, "Cześć.\r\n");

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenTheEnterTheSaveRemovesHidesASpace_StillFindsTheSpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "Cześć. \r\n");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.BlankAtEnd]);
    }

    [Theory]
    [InlineData("Hello.", " Cześć.")]
    [InlineData("Hello.", "\tCześć.")]
    [InlineData(" Hello.", "Cześć.")]
    [InlineData("\tHello.", "Cześć.")]
    public void Check_WhenOnlyOneSideStartsWithABlank_FindsABlankAtTheStart(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.BlankAtStart]);
    }

    [Theory]
    [InlineData("Hello.", "Cześć. ")]
    [InlineData("Hello.", "Cześć.\t")]
    [InlineData("Hello. ", "Cześć.")]
    [InlineData("Hello.\t", "Cześć.")]
    [InlineData("Hello.", "Cześć.  ")]
    public void Check_WhenOnlyOneSideEndsWithABlank_FindsABlankAtTheEnd(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.BlankAtEnd]);
    }

    [Theory]
    [InlineData(" Hello. ", " Cześć. ")]
    [InlineData("\tHello.\t", " Cześć. ")]
    [InlineData(" Hello.", "\tCześć.")]
    public void Check_WhenBothSidesHaveABlankAtTheSameEdge_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.", " Cześć.", "Na początku tłumaczenia jest spacja, a w angielskim nie ma.")]
    [InlineData("\tHello.", "Cześć.", "Na początku tekstu angielskiego jest tabulator, a w tłumaczeniu nie ma.")]
    [InlineData("Hello.", "Cześć.\t", "Na końcu tłumaczenia jest tabulator, a w angielskim nie ma.")]
    [InlineData("Hello. ", "Cześć.", "Na końcu tekstu angielskiego jest spacja, a w tłumaczeniu nie ma.")]
    [InlineData("Hello. ", "Cześć.\u00A0", "Na końcu tekstu angielskiego jest spacja, a w tłumaczeniu nie ma.")]
    [InlineData("\tHello.", "\u00A0Cześć.", "Na początku tekstu angielskiego jest tabulator, a w tłumaczeniu nie ma.")]
    public void Check_ABlankAtAnEdge_NamesTheSideAndTheCharacter(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Single().Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_WhenThePolishHasBlanksAtBothEdges_FindsOneSlipForEachEdge()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", " Cześć. ");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.BlankAtStart, TranslationSlipKind.BlankAtEnd]);
    }

    [Theory]
    [InlineData("Hello.", "Cześć. \u00A0", "Na końcu tłumaczenia jest spacja, a w angielskim nie ma.")]
    [InlineData("Hello.", "Cześć.\t\u00A0", "Na końcu tłumaczenia jest tabulator, a w angielskim nie ma.")]
    [InlineData("'Hello.'", "\u00A0 'Cześć.'", "Na początku tłumaczenia jest spacja, a w angielskim nie ma.")]
    [InlineData("Hello. \u00A0", "Cześć.", "Na końcu tekstu angielskiego jest spacja, a w tłumaczeniu nie ma.")]
    [InlineData("Hello.", "\u00A0\tCześć.", "Na początku tłumaczenia jest tabulator, a w angielskim nie ma.")]
    [InlineData("Hello.\t\u00A0", "Cześć.", "Na końcu tekstu angielskiego jest tabulator, a w tłumaczeniu nie ma.")]
    [InlineData("\u00A0 Hello.", "Cześć.", "Na początku tekstu angielskiego jest spacja, a w tłumaczeniu nie ma.")]
    [InlineData("\u00A0\tHello.", "Cześć.", "Na początku tekstu angielskiego jest tabulator, a w tłumaczeniu nie ma.")]
    public void Check_WhenASpaceOrTabStandsBehindANoBreakSpaceAtAnEdge_StillFindsTheBlank(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Hello there.", "Cześć  wam.")]
    [InlineData("Hello there.", "Cześć   wam.")]
    [InlineData("Hello. ", "Cześć.  ")]
    [InlineData(" Hello.", "  Cześć.")]
    [InlineData("Hello.", " Cześć  wam.")]
    public void Check_WhenThePolishHasTwoSpacesInARowAndTheEnglishHasNone_FindsADoubleSpace(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldContain(TranslationSlipKind.DoubleSpace);
    }

    [Theory]
    [InlineData("Hello  there.", "Cześć  wam.")]
    [InlineData("Hello there.", "Cześć \t wam.")]
    [InlineData("Hello there.", "Cześć wam.")]
    public void Check_WhenTheEnglishAlsoHasTwoSpacesOrThePolishHasNone_FindsNoDoubleSpace(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.", "Cześć.  ")]
    [InlineData("Hello.", "  Cześć.")]
    [InlineData("Hello.", "Cześć.  \u00A0")]
    [InlineData("Hello.", "\u00A0  Cześć.")]
    public void Check_WhenTheTwoSpacesAreAnEdgeTheBlankCheckReports_GivesOnlyThatOneLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldNotContain(TranslationSlipKind.DoubleSpace);
        slips.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("Read the book.", "Przeczytaj \"Księgę\".")]
    [InlineData("Read the book.", "Przeczytaj \"Księgę\" i \"Kronikę\".")]
    [InlineData("Read the book.", "Przeczytaj \"Księgę.")]
    public void Check_WhenThePolishHasAStraightDoubleQuote_FindsOneQuoteSlipWithTheSpeechRule(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.StraightQuote);
        slip.Message.ShouldBe("W tekstach gry nie ma znaku \". Mowa postaci zostaje w apostrofach ', inne cytaty piszemy w „…”.");
    }

    [Theory]
    [InlineData("Line one" + Br + "Line two.", "Wiersz pierwszy, wiersz drugi.")]
    [InlineData("One line.", "Wiersz" + Br + Br + "drugi.")]
    [InlineData("Hello." + Br + "[m]", "Cześć.[m]")]
    public void Check_WhenTheCountOfTypedLineBreaksDiffers_FindsALineBreakSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount]);
    }

    [Fact]
    public void Check_ALineBreakSlip_GivesBothCountsAndSaysItIsNotEnter()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A" + Br + "B" + Br + "C.", "A" + Br + "B.");

        slips.Single().Message.ShouldBe(@"Inna liczba \n niż w angielskim (1 zamiast 2). Liczą się dwa wpisane znaki \n, nie Enter.");
    }

    [Theory]
    [InlineData("Line one" + Br + "Line two.", "Wiersz pierwszy\nWiersz drugi.")]
    [InlineData("Line one" + Br + "Line two.", "Wiersz pierwszy\r\nWiersz drugi.")]
    public void Check_WhenAnEnterStandsInPlaceOfATypedLineBreak_FindsTheCountAndTheEnter(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount, TranslationSlipKind.RealLineBreak]);
    }

    [Fact]
    public void Check_WhenTheEnterLineShows_TheCountLineDoesNotSayAgainThatEnterIsNotALineBreak()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A" + Br + "B.", "A\r\nB.");

        slips[0].Message.ShouldBe(@"Inna liczba \n niż w angielskim (0 zamiast 1).");
    }

    [Fact]
    public void Check_WhenBothSidesHaveARealLineBreak_TheCountLineStillSaysThatEnterIsNotALineBreak()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A\nB" + Br + "C.", "A\nB C.");

        slips.ShouldHaveSingleItem().Message
            .ShouldBe(@"Inna liczba \n niż w angielskim (0 zamiast 1). Liczą się dwa wpisane znaki \n, nie Enter.");
    }

    [Theory]
    [InlineData("Hello there.", "Cześć\r\nwam.")]
    [InlineData("Hello there.", "Cześć\nwam.")]
    [InlineData("Hello there.", "Cześć\rwam.")]
    [InlineData("Hello there.", "\nCześć wam.")]
    [InlineData("Hello there.", "\r\nCześć wam.")]
    [InlineData("Hello." + Br + Br + "Go.", "Cześć.\r\n" + Br + Br + "Idź.")]
    public void Check_WhenThePolishHasAnEnterAndTheEnglishHasNone_FindsOnlyTheEnterLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.RealLineBreak);
        slip.Message.ShouldBe(@"W tłumaczeniu jest Enter. Nową linię w grze robi wpisane \n, nie Enter.");
    }

    [Theory]
    [InlineData("Hello\nthere.", "Cześć\nwam.")]
    [InlineData("Hello\r\nthere.", "Cześć\nwam.")]
    [InlineData("Hello\rthere.", "Cześć wam.\r\nTak.")]
    public void Check_WhenTheEnglishHasARealLineBreakToo_FindsNoEnterLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.", "Cześć.\r\n ")]
    [InlineData("'Hello.'", "'Cześć.'\r\n ")]
    public void Check_WhenAnEnterStandsBeforeATrailingSpace_GivesTheSpaceAndTheEnterButNoLastSignLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.BlankAtEnd, TranslationSlipKind.RealLineBreak]);
    }

    public static TheoryData<string, string, string> EachListedInvisibleCharacterAtEachPlace()
    {
        TheoryData<string, string, string> data = [];
        (string Character, string Code)[] listed =
        [
            ("\u200B", "U+200B"),
            ("\u200C", "U+200C"),
            ("\u200D", "U+200D"),
            ("\u2060", "U+2060"),
            ("\uFEFF", "U+FEFF"),
            ("\u00AD", "U+00AD")
        ];
        foreach ((string character, string code) in listed)
        {
            data.Add(character + "Cześć wam.", code, "na początku");
            data.Add("Cześć" + character + " wam.", code, "po „Cześć”");
            data.Add("Cześć wam." + character, code, "na końcu");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachListedInvisibleCharacterAtEachPlace))]
    public void Check_WhenThePolishHasAnInvisibleCharacterTheEnglishLacks_NamesItAndWhereItStands(
        string translatedText,
        string code,
        string place)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello there.", translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.InvisibleCharacter);
        slip.Message.ShouldBe($"W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: {code} ({place}).");
    }

    [Theory]
    [InlineData("Cześć\u200E wam.", "U+200E")]
    [InlineData("Cześć\u202E wam.", "U+202E")]
    [InlineData("Cześć\u2066 wam.", "U+2066")]
    [InlineData("Cześć\U000E0001 wam.", "U+E0001")]
    public void Check_WhenThePolishHasAnotherFormatCharacter_NamesItToo(string translatedText, string code)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello there.", translatedText);

        slips.ShouldHaveSingleItem().Message
            .ShouldBe($"W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: {code} (po „Cześć”).");
    }

    [Theory]
    [InlineData("Hello\u200B there.", "Cześć\u200B wam.")]
    [InlineData("\uFEFFHello.", "\uFEFFCześć.")]
    [InlineData("Hello\u00AD there.", "Cześć\u00AD wam.")]
    public void Check_WhenTheEnglishHasTheSameInvisibleCharacter_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello there.", "Cześć\u00A0wam.")]
    [InlineData("Hello.", "\u00A0Cześć.")]
    [InlineData("Hello.", "Cześć.\u00A0")]
    [InlineData("'Hello.'", "\u00A0'Cześć.'")]
    [InlineData("'Hello.'", "'Cześć.'\u00A0")]
    [InlineData("Hello [D]", "Cześć\u00A0[D]")]
    [InlineData("Hello. [D]", "Cześć.\u00A0[D]")]
    [InlineData("'Hello.' [m]", "'Cześć.'\u00A0[m]")]
    [InlineData("Stout-axe[D]", "Topór wojenny[D]\u00A0")]
    [InlineData("Hello." + Br + Br, "Cześć." + Br + "\u00A0" + Br)]
    public void Check_WhenThePolishHasANoBreakSpace_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenTheEnglishEndsWithANoBreakSpace_ReadsPastItAsPastASpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.\u00A0", "Cześć.");

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'Hello.'", "\uFEFF'Cześć.'")]
    [InlineData("'Hello.'", "'Cześć.'\u200B")]
    [InlineData("Stout-axe[D]", "Topór wojenny[D]\u200B")]
    [InlineData("Hello.", "Cześć.\u200B")]
    [InlineData("Hello." + Br, "Cześć." + Br + "\u2060")]
    [InlineData("Hello.", "a\u200Bb\u200Cc\u200Dd\u2060e\uFEFFf.\u00AD")]
    public void Check_WhenAnInvisibleCharacterStandsAtAnEdge_GivesNoFalseMarkQuoteOrLastSignLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.InvisibleCharacter);
    }

    [Theory]
    [InlineData("Hello.", "Cze\u200Bść.\u200B")]
    [InlineData("'Hello.'", "\u200B'Cze\u200Bść.'\u200B")]
    [InlineData("'Hello.'", "'Cześć.\u200B'")]
    [InlineData("Stout-axe[D]", "Topór wojenny[D\u200B]")]
    [InlineData("'Hello.'[m]", "'Cześć.'\u200B[m]")]
    [InlineData("Hello. [D]", "Cześć.\u200B [D]")]
    [InlineData("Hello." + Br + Br, "Cześć." + Br + "\u200B" + Br)]
    public void Check_WhenAnInvisibleCharacterRepeatsOrStandsInsideTheTail_GivesNoFalseMarkQuoteOrLastSignLine(
        string sourceText,
        string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.InvisibleCharacter);
    }

    [Theory]
    [InlineData("'Hello.'", "'Cześć.\r\n'")]
    [InlineData("Hello.[D]", "Cześć.\r\n[D]")]
    [InlineData("'Hello.'[m]", "'Cześć.'\n[m]")]
    [InlineData("Stout-axe[D]", "Topór wojenny[D\r\n]")]
    public void Check_WhenAnEnterStandsInsideTheTail_GivesNoFalseMarkQuoteOrLastSignLine(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.RealLineBreak);
    }

    [Fact]
    public void Check_WhenAnEnterAndAnInvisibleCharacterEndThePolish_GivesOneLineForEach()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "Cześć.\r\n\u200B");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.RealLineBreak, TranslationSlipKind.InvisibleCharacter]);
    }

    [Fact]
    public void Check_WhenAnInvisibleCharacterHidesAWrongLastSign_StillFindsTheLastSign()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello", "Cześć.\u200B");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.InvisibleCharacter, TranslationSlipKind.FinalSign]);
        slips[1].Message.ShouldBe("Inny znak na końcu niż w angielskim: w angielskim brak znaku, w tłumaczeniu kropka (.).");
    }

    [Fact]
    public void Check_WhenThePolishIsOnlyAnInvisibleCharacter_NamesItAtTheStartAndSaysThePolishHasNoLastSign()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "\u200B");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+200B (na początku).",
            "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku."
        ]);
    }

    [Theory]
    [InlineData(" \u200BCześć.", "U+200B (na początku)")]
    [InlineData("Cześć.\u200B ", "U+200B (na końcu)")]
    [InlineData("Drużyna zaprowadziła ich do\u200B domu.", "U+200B (po „zaprowadziła ich do”)")]
    [InlineData("Najprawdopodobniejszymi\u200B.", "U+200B (po „prawdopodobniejszymi”)")]
    [InlineData("A😀bcdefghijklmnopqrst\u200B.", "U+200B (po „😀bcdefghijklmnopqrst”)")]
    [InlineData("Idź \t do\u200B domu.", "U+200B (po „Idź do”)")]
    [InlineData(" Idź\u200B domu.", "U+200B (po „Idź”)")]
    [InlineData("\nIdź\u200B domu.", "U+200B (po „Idź”)")]
    [InlineData("Idź\u2028do\u200B domu.", "U+200B (po „Idź do”)")]
    [InlineData("Idź\u2029do\u200B domu.", "U+200B (po „Idź do”)")]
    [InlineData("abcdefghij klmnopqrst\u200B.", "U+200B (po „abcdefghij klmnopqrst”)")]
    [InlineData("Cześć \u200Bwam.", "U+200B (po „Cześć”)")]
    [InlineData("\u0007\u200BCześć.", "U+200B (na początku)")]
    [InlineData("Cześć.\U000E0001", "U+E0001 (na końcu)")]
    [InlineData("\U000E0001Cześć.", "U+E0001 (na początku)")]
    [InlineData("xabcdefghij klmnopqrst\u200B.", "U+200B (po „klmnopqrst”)")]
    [InlineData("AB😀cdefghijklmnopqrst\u200B.", "U+200B (po „B😀cdefghijklmnopqrst”)")]
    [InlineData("xx abcdefghij klmnopqrst\u200B.", "U+200B (po „abcdefghij klmnopqrst”)")]
    [InlineData("Idź\u200B do\u200B domu.", "U+200B (po „Idź”)")]
    public void Check_TheInvisibleCharacterLine_SaysWhereTheCharacterFirstStandsWithVisibleTextOnly(string translatedText, string named)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", translatedText);

        slips.Single(slip => slip.Kind == TranslationSlipKind.InvisibleCharacter).Message
            .ShouldBe($"W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: {named}.");
    }

    [Theory]
    [InlineData("\uFEFFIdź do\u200B domu.", "U+FEFF (na początku), U+200B (po „Idź do”)")]
    [InlineData("Idź\u2060 do\u200B domu.", "U+2060 (po „Idź”), U+200B (po „Idź do”)")]
    [InlineData("Idź\u202E do\u200B domu.", "U+202E (po „Idź”), U+200B (po „Idź do”)")]
    [InlineData("xy\u2060abcdefghij klmnopqrst\u200B.", "U+2060 (po „xy”), U+200B (po „klmnopqrst”)")]
    [InlineData("\uFEFF\u200BCześć.", "U+FEFF (na początku), U+200B (na początku)")]
    [InlineData("Cześć.\u200B\u2060", "U+200B (na końcu), U+2060 (na końcu)")]
    [InlineData("\u2060abcdefghij klmnopqrst\u200B.", "U+2060 (na początku), U+200B (po „abcdefghij klmnopqrst”)")]
    public void Check_WhenThePolishHasSeveralInvisibleCharacters_NamesEachWithNoInvisibleCharacterInTheQuotes(
        string translatedText,
        string named)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Go home.", translatedText);

        slips.ShouldHaveSingleItem().Message
            .ShouldBe($"W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim: {named}.");
    }

    [Theory]
    [InlineData("Cześć.\u0007")]
    [InlineData("Cze\u001Bść.")]
    [InlineData("\0Cześć.\r\n")]
    public void Check_WhenTheSaveTakesACharacterOut_FindsNoSlip(string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", translatedText);

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenTheSaveTurnsALineSeparatorAtTheEndIntoASpace_NamesTheSpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "Cześć.\u2028");

        slips.ShouldHaveSingleItem().Message
            .ShouldBe("Na końcu tłumaczenia jest spacja, a w angielskim nie ma.");
    }

    [Fact]
    public void Check_WhenThePolishHasExactlyFiveInvisibleCharacters_NamesAllFiveWithNoCount()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "a\u200Bb\u200Cc\u200Dd\u2060e\uFEFFf.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim: " +
            "U+200B (po „a”), U+200C (po „ab”), U+200D (po „abc”), U+2060 (po „abcd”), U+FEFF (po „abcde”).");
    }

    [Fact]
    public void Check_WhenThePolishHasSixInvisibleCharacters_NamesTheFirstFiveAndSaysThereAreSix()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.", "a\u200Bb\u200Cc\u200Dd\u2060e\uFEFFf\u00ADg.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim (pierwsze 5 z 6): " +
            "U+200B (po „a”), U+200C (po „ab”), U+200D (po „abc”), U+2060 (po „abcd”), U+FEFF (po „abcde”).");
    }

    [Fact]
    public void Check_WhenTheEnglishHasOneOfTwoInvisibleCharacters_NamesOnlyTheOtherOne()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello\u200B there.", "Cześć\u200B wam\u2060.");

        slips.ShouldHaveSingleItem().Message
            .ShouldBe("W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+2060 (po „Cześć wam”).");
    }

    [Fact]
    public void Check_WhenTheEnglishHasACharacterAboveFFFFWithTheSameFirstHalf_StillNamesThePolishOne()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello\U000E0020.", "Cześć\U000E0001.");

        slips.ShouldHaveSingleItem().Message
            .ShouldBe("W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+E0001 (po „Cześć”).");
    }

    [Fact]
    public void Check_WhenTheEnglishHasARealLineBreak_KeepsThePolishEnterForTheLastSignLine()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello\nthere.", "Cześć\nwam.\n\u200B");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.InvisibleCharacter, TranslationSlipKind.FinalSign]);
        slips[1].Message.ShouldBe("Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest Enter).");
    }

    [Fact]
    public void Check_WhenTheEnglishHasOneInvisibleCharacter_KeepsItForTheLastSignLineAndNamesTheOther()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hel\u200Blo.", "Cześć.\u200B\u2060");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+2060 (na końcu).",
            "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+200B)."
        ]);
    }

    [Theory]
    [InlineData("Hello there.", "a \u200B b.")]
    [InlineData("Hello.", "Cześć. \u200B")]
    [InlineData("Hello.", "\u200B Cześć.")]
    public void Check_WhenAReportedCharacterStandsNextToASpace_ReadsTheSpacesOfTheTextAsItIs(string sourceText, string translatedText)
    {
        // The space checks read the text as typed, so a space slip shows once the invisible character is gone.
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.InvisibleCharacter);
    }

    [Theory]
    [InlineData("Hello.", "\r\n Cześć.")]
    [InlineData("Hello there.", "a \r\n b.")]
    [InlineData("Hello.", "Cześć. \r\n\u00A0")]
    public void Check_WhenAReportedEnterStandsNextToASpace_ReadsTheSpacesOfTheTextAsItIs(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.RealLineBreak);
    }

    [Fact]
    public void Check_WhenAnInvisibleCharacterSplitsATypedLineBreak_CountsTheLineBreaksAsTyped()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A" + Br + "B.", "A\\\u200BnB.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount, TranslationSlipKind.InvisibleCharacter]);
    }

    [Fact]
    public void Check_WhenAnEnterSplitsATypedLineBreak_CountsTheLineBreaksAsTyped()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A" + Br + "B.", "A\\\r\nnB.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount, TranslationSlipKind.RealLineBreak]);
    }

    [Fact]
    public void Check_WhenThePolishHasMoreThanFiveInvisibleCharacters_NamesTheFirstFiveAndSaysHowManyThereAre()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "Hello.",
            "a\u200Bb\u200Cc\u200Dd\u2060e\uFEFFf\u00ADg\u200Eh.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "W tłumaczeniu są niewidoczne znaki, których nie ma w angielskim (pierwsze 5 z 7): " +
            "U+200B (po „a”), U+200C (po „ab”), U+200D (po „abc”), U+2060 (po „abcd”), U+FEFF (po „abcde”).");
    }

    [Theory]
    [InlineData("Stout-axe[D]", "Topór wojenny", "Tekst angielski kończy się znacznikiem [D], a tłumaczenie nie.")]
    [InlineData("Stout-axe[D]", "Topór wojenny[m]", "Tłumaczenie kończy się znacznikiem [m], a tekst angielski znacznikiem [D].")]
    [InlineData("Necklace", "Naszyjnik[E]", "Tłumaczenie kończy się znacznikiem [E], a tekst angielski nie ma znacznika.")]
    [InlineData("Necklace[E]", "Naszyjnik[e]", "Tłumaczenie kończy się znacznikiem [e], a tekst angielski znacznikiem [E].")]
    [InlineData("Ring [Pl] ", "Pierścień [Plf] ", "Tłumaczenie kończy się znacznikiem [Plf], a tekst angielski znacznikiem [Pl].")]
    [InlineData("Sword[nvps]", "Miecz", "Tekst angielski kończy się znacznikiem [nvps], a tłumaczenie nie.")]
    [InlineData("Necklace[E]", "Naszyjnik E]", "Tekst angielski kończy się znacznikiem [E], a tłumaczenie nie.")]
    [InlineData("Swords[ps]", "Miecze[ps", "Tekst angielski kończy się znacznikiem [ps], a tłumaczenie nie.")]
    public void Check_WhenTheGrammarMarkAtTheEndDiffers_FindsAMarkSlipNamingBothMarks(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.GrammarMark);
        slip.Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Stout-axe[D]", "Topór wojenny[D]")]
    [InlineData("Stout-axe[D]", "Topór wojenny [D]")]
    [InlineData("Stout-axe [D] ", "Topór wojenny [D] ")]
    [InlineData("Stout-axe [D]\t", "Topór wojenny[D]\t")]
    [InlineData("[E]", "[E]")]
    [InlineData("Necklace[E]", "[E]")]
    [InlineData("Hello[ABCDE]", "Cześć")]
    [InlineData("Hello", "Cześć[ABCDE]")]
    [InlineData("Hello[ABCDE]", "Cześć[ABCDE]")]
    [InlineData("Sword[nvps]", "Miecz[nvps]")]
    [InlineData("Hello[]", "Cześć")]
    [InlineData("Sword[1]", "Miecz")]
    [InlineData("Sword[é]", "Miecz")]
    [InlineData("Hello", "OK]")]
    [InlineData("Hello ", "abcd] ")]
    [InlineData("ab]", "Cześć")]
    [InlineData("Hello", "x ab]")]
    [InlineData("[Not Used]", "[Nieużywane]")]
    [InlineData("Hello", "Cześć[ab")]
    [InlineData("Sword[D]" + Br, "Miecz" + Br)]
    public void Check_WhenTheGrammarMarksAgreeOrNeitherSideHasOne_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Shield[e]", "Tarcza[ef]")]
    [InlineData("Shield[e]", "Tarcza[fe]")]
    [InlineData("Sword[e]", "Miecz[em]")]
    [InlineData("Shield [e] ", "Tarcza [ef] ")]
    [InlineData("Lothlórien[n]", "Lothlórien[fn]")]
    [InlineData("Boots[ps]", "Buty[pms]")]
    [InlineData("Swords[nvps]", "Miecze[nvpsm]")]
    [InlineData("Arrows[nvps]", "Strzały[fnvps]")]
    [InlineData("'Hello.'[nvps]", "'Cześć.'[nvpsm]")]
    public void Check_WhenThePolishMarkAddsOneGenderLetter_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Shield[e]", "Tarcza[f]", "Tłumaczenie kończy się znacznikiem [f], a tekst angielski znacznikiem [e].")]
    [InlineData("Shield[e]", "Tarcza[ex]", "Tłumaczenie kończy się znacznikiem [ex], a tekst angielski znacznikiem [e].")]
    [InlineData("Shield[e]", "Tarcza[emf]", "Tłumaczenie kończy się znacznikiem [emf], a tekst angielski znacznikiem [e].")]
    [InlineData("Shield[e]", "Tarcza[eff]", "Tłumaczenie kończy się znacznikiem [eff], a tekst angielski znacznikiem [e].")]
    [InlineData("Shield[e]", "Tarcza[eF]", "Tłumaczenie kończy się znacznikiem [eF], a tekst angielski znacznikiem [e].")]
    [InlineData("Shield[e]", "Tarcza[abcd]", "Tłumaczenie kończy się znacznikiem [abcd], a tekst angielski znacznikiem [e].")]
    [InlineData("Potion[e]", "Mikstura [Stara]", "Tekst angielski kończy się znacznikiem [e], a tłumaczenie nie.")]
    [InlineData("Guard[m]", "Strażnik[mf]", "Tłumaczenie kończy się znacznikiem [mf], a tekst angielski znacznikiem [m].")]
    [InlineData("Guard[f]", "Strażniczka[fm]", "Tłumaczenie kończy się znacznikiem [fm], a tekst angielski znacznikiem [f].")]
    [InlineData("Lothrandir[fn]", "Lothrandir[mfn]", "Tłumaczenie kończy się znacznikiem [mfn], a tekst angielski znacznikiem [fn].")]
    [InlineData("Bow[vm]", "Łuk[vmf]", "Tłumaczenie kończy się znacznikiem [vmf], a tekst angielski znacznikiem [vm].")]
    [InlineData("Dwarf[D]", "Krasnolud[Dm]", "Tłumaczenie kończy się znacznikiem [Dm], a tekst angielski znacznikiem [D].")]
    [InlineData("Rings[Ps]", "Pierścienie[Psf]", "Tłumaczenie kończy się znacznikiem [Psf], a tekst angielski znacznikiem [Ps].")]
    [InlineData("Rings[pN]", "Pierścienie[pNm]", "Tłumaczenie kończy się znacznikiem [pNm], a tekst angielski znacznikiem [pN].")]
    [InlineData("Water[vs]", "Woda[svf]", "Tłumaczenie kończy się znacznikiem [svf], a tekst angielski znacznikiem [vs].")]
    [InlineData("Arrows[vps]", "Strzały[vpsmf]", "Tłumaczenie kończy się znacznikiem [vpsmf], a tekst angielski znacznikiem [vps].")]
    [InlineData("Swords[nvps]", "Miecze[nvpsx]", "Tłumaczenie kończy się znacznikiem [nvpsx], a tekst angielski znacznikiem [nvps].")]
    [InlineData("Swords[nvps]", "Miecze[nvpsmf]", "Tłumaczenie kończy się znacznikiem [nvpsmf], a tekst angielski znacznikiem [nvps].")]
    [InlineData("Swords[nvps]", "Miecze[nvpsmfx]", "Tekst angielski kończy się znacznikiem [nvps], a tłumaczenie nie.")]
    [InlineData("Shield", "Tarcza[f]", "Tłumaczenie kończy się znacznikiem [f], a tekst angielski nie ma znacznika.")]
    public void Check_WhenThePolishMarkDiffersByAnythingElse_FindsAMarkSlip(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.GrammarMark);
        slip.Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("'Hello.'", "Cześć.'")]
    [InlineData("'Hello.'", "„Cześć.”")]
    [InlineData("'Hello.'", GameQuote + "Cześć." + GameQuote)]
    [InlineData(" 'Hello.'", " Cześć.'")]
    [InlineData("\t'Hello.'", "\tCześć.'")]
    [InlineData("\u00A0'Hello.'", "Cześć.'")]
    public void Check_WhenTheEnglishStartsWithAnApostropheAndThePolishDoesNot_FindsAnOpeningSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.OpeningApostrophe);
        slip.Message.ShouldBe("Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie.");
    }

    [Theory]
    [InlineData("'Hello.'", "'Cześć.'")]
    [InlineData(" 'Hello.'", " 'Cześć.'")]
    [InlineData("\t'Hello.'", "\t'Cześć.'")]
    [InlineData("Hello.", "'Cześć.'")]
    [InlineData("He said 'Hello.'", "Powiedział „Cześć.”")]
    [InlineData("He said 'Hello.'", "Powiedział " + GameQuote + "Cześć." + GameQuote)]
    [InlineData("'Hello.'" + Br, "'Cześć.'" + Br)]
    [InlineData("'Hello.' [m]", "'Cześć.' [m]")]
    public void Check_WhenTheQuotesAgreeOrTheEnglishHasNone_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Read 'Part 1.'", "Czytaj „Część 1”.")]
    [InlineData("Read 'Part 1.'" + ParagraphBr + "Buy it.", "Czytaj „Część 1”." + ParagraphBr + "Kup to.")]
    [InlineData(
        "'They named themselves 'Corsairs of Umbar.'" + ParagraphBr + "'Come.'",
        "'Nazwali się „Korsarzami z Umbaru”." + ParagraphBr + "'Chodź.'")]
    [InlineData("Read 'Part 1.' [m]", "Czytaj „Część 1”. [m]")]
    [InlineData("Read 'Part 1.'" + Br, "Czytaj „Część 1”." + Br)]
    [InlineData("Read 'Part 1.'" + ParagraphBr, "Czytaj „Część 1”." + ParagraphBr)]
    [InlineData("Read 'Part 1.'", "Czytaj „Część 1”.'")]
    public void Check_WhenTheFullStopStandsAfterThePolishClosingQuote_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec”.'")]
    [InlineData("'They call me 'The Bloody!''", "'Mówią na mnie „Krwawy”!'")]
    [InlineData("'Do you know 'The Legend?''", "'Czy znasz „Legendę”?'")]
    [InlineData("'Do you know 'The Legend?!''", "'Czy znasz „Legendę”?!'")]
    [InlineData("'They call me 'friend...''", "'Mówią na mnie „przyjaciel”...'")]
    [InlineData("'They call me 'friend...''", "'Mówią na mnie „przyjaciel”…'")]
    [InlineData("'They call me 'Boy.''" + ParagraphBr + "'Come.'", "'Mówią na mnie „Chłopiec”.'" + ParagraphBr + "'Chodź.'")]
    [InlineData("'They call me 'friend...''" + ParagraphBr + "'Come.'", "'Mówią na mnie „przyjaciel”...'" + ParagraphBr + "'Chodź.'")]
    [InlineData("'They call me 'friend...''" + ParagraphBr + "'Come.'", "'Mówią na mnie „przyjaciel”…'" + ParagraphBr + "'Chodź.'")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec.”'")]
    [InlineData("'It means 'blight'.'", "'To znaczy „zaraza”.'")]
    public void Check_WhenATitleEndsASpeech_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'Hello.'", "'Cześć.")]
    [InlineData("Read 'Part 1.'", "Czytaj „Część 1.")]
    [InlineData("'I read 'Part 1.' Now we go.'", "'Czytałem „Część 1”. Teraz idziemy.")]
    [InlineData("Strider says, 'Get set...'", "Obieżyświat mówi: 'Uwaga...")]
    [InlineData("'Hello.' [m]", "'Cześć. [m]")]
    [InlineData("'Hello.'" + Br + Br, "'Cześć." + Br + Br)]
    public void Check_WhenTheEnglishEndsWithAnApostropheAndThePolishHasNoClosingQuote_FindsAClosingSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.ClosingQuote);
        slip.Message.ShouldBe(@"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q.");
    }

    [Theory]
    [InlineData("He said 'Hello.'", "Powiedział 'Cześć'.")]
    [InlineData("He said 'Hello.'", "Powiedział " + GameQuote + "Cześć" + GameQuote + ".")]
    [InlineData("He cries 'Flee!'", "Krzyczy „Uciekaj”!")]
    [InlineData("Read 'Friend...'", "Czytaj „Przyjaciel”...")]
    [InlineData("Read 'Friend...'", "Czytaj „Przyjaciel”…")]
    public void Check_WhenAnotherSignOrQuoteUsesThePolishOrder_FindsAClosingSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.ClosingQuote);
        slip.Message.ShouldBe(@"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q.");
    }

    [Theory]
    [InlineData("'It means 'blight'.'", "'To znaczy „zaraza”.")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec”.")]
    public void Check_WhenASpeechThatEndsWithATitleLosesItsApostrophe_FindsAClosingSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldContain(TranslationSlipKind.ClosingQuote);
    }

    [Fact]
    public void Check_WhenATitleThatEndsASpeechLosesTheOuterApostrophe_FindsTheClosingSlipAndTheFinalSign()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec”.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ClosingQuote, TranslationSlipKind.FinalSign]);
    }

    [Fact]
    public void Check_WhenThePolishClosesWithACurlyApostrophe_FindsTheClosingSlipAndATrueFinalSignLine()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'Hello.'", "'Cześć.’");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ClosingQuote, TranslationSlipKind.FinalSign]);
        slips[1].Message.ShouldBe("Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest ’).");
    }

    [Fact]
    public void Check_WhenSpeechIsInStraightDoubleQuotes_FindsTheQuoteBothApostrophesAndTheFinalSign()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'Hello.'", "\"Cześć.\"");

        slips.Select(slip => slip.Kind).ShouldBe(
        [
            TranslationSlipKind.StraightQuote,
            TranslationSlipKind.OpeningApostrophe,
            TranslationSlipKind.ClosingQuote,
            TranslationSlipKind.FinalSign
        ]);
    }

    [Theory]
    [InlineData("Hello.", "Cześć")]
    [InlineData("Hello", "Cześć.")]
    [InlineData("Hello!", "Cześć.")]
    [InlineData("Hello?", "Cześć!")]
    [InlineData("Wait:", "Czekaj")]
    [InlineData("Wait...", "Czekaj.")]
    [InlineData("Wait…", "Czekaj!")]
    [InlineData("'Hello.'", "'Cześć'")]
    [InlineData("Hello. [D]", "Cześć [D]")]
    [InlineData("Hello." + Br, "Cześć" + Br)]
    [InlineData("Read 'Part 1.'", "Czytaj „Część 1”")]
    [InlineData("Read 'Part 1'", "Czytaj „Część 1”.")]
    [InlineData("He cries 'Flee!'", "Krzyczy „Uciekaj!”.")]
    [InlineData("'They call me 'Boy''", "'Mówią na mnie „Chłopiec”.'")]
    [InlineData("'They call me 'friend...''", "'Mówią na mnie „przyjaciel”.'")]
    [InlineData("Read 'Vol.1'", "Czytaj „Tom 1”.'")]
    public void Check_WhenTheLastSignBeforeTheMarkDiffers_FindsAFinalSignSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.FinalSign]);
    }

    [Theory]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec.'")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie 'Chłopiec'.'")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie " + GameQuote + "Chłopiec" + GameQuote + ".'")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec”.”")]
    [InlineData("'They call me 'Boy.''", "'Mówią na mnie „Chłopiec” .'")]
    [InlineData("'I read 'Elves' and 'Boys.''", "'Czytałem „Elfów” i „Chłopców.'")]
    public void Check_WhenATitleThatEndsASpeechLosesOrChangesAQuote_FindsAFinalSignSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.FinalSign]);
    }

    [Theory]
    [InlineData("Wait...", "Czekaj…")]
    [InlineData("Wait…", "Czekaj....")]
    [InlineData("Wait..", "Czekaj.")]
    [InlineData("Wait.", "Czekaj..")]
    [InlineData("Hello", "Cześć")]
    [InlineData("Hello." + Br + Br, "Cześć." + Br + Br)]
    [InlineData("Hello." + Br + Br, "Cześć." + Br + " " + Br)]
    [InlineData("Hello." + Br + Br, "Cześć." + Br + "\t " + Br)]
    [InlineData("'Hello.'", "'Cześć.'")]
    [InlineData("He said 'Hello!'", "Powiedział „Cześć!”")]
    public void Check_WhenTheLastSignsAgree_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello.", "Cześć", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData("Wait...", "Czekaj?", "Inny znak na końcu niż w angielskim: w angielskim wielokropek (…), w tłumaczeniu znak zapytania (?).")]
    [InlineData("Go:", "Idź!", "Inny znak na końcu niż w angielskim: w angielskim dwukropek (:), w tłumaczeniu wykrzyknik (!).")]
    [InlineData("You have " + Token, "Masz " + Token + ".", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest >), w tłumaczeniu kropka (.).")]
    [InlineData("[D]", "Tekst.[D]", "Inny znak na końcu niż w angielskim: w angielskim brak znaku, w tłumaczeniu kropka (.).")]
    [InlineData("'Hello.'", "'Cześć. '", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest spacja).")]
    [InlineData("'Hello.'", "'Cześć.\t'", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest tabulator).")]
    [InlineData("Hello.", "Cześć 😀", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData("Hello.", "Czesc\u0301", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData("Hello.\u0007", "Cześć.", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest niewidoczny znak U+0007), w tłumaczeniu kropka (.).")]
    [InlineData("Hello.\u2028", "Cześć.", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest niewidoczny znak U+2028), w tłumaczeniu kropka (.).")]
    [InlineData("Hello.\u2029", "Cześć.", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest niewidoczny znak U+2029), w tłumaczeniu kropka (.).")]
    [InlineData("'Hello.'", "'Cześć.\u00A0'", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+00A0).")]
    [InlineData("Hello.", "Cześć.\u202F", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+202F).")]
    [InlineData("Hel\u200Blo.", "Cześć.\u200B", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+200B).")]
    [InlineData("Hello.", "Cześć\u0903", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData("Hello.", "Cześć\u20DD", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData("Hello.\n", "Cześć.", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest Enter), w tłumaczeniu kropka (.).")]
    [InlineData("Hello.\r", "Cześć.", "Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest Enter), w tłumaczeniu kropka (.).")]
    [InlineData("'Hello.'", "'Cześć.''", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest ').")]
    [InlineData("'Hello.'", "'Cześć." + GameQuote + "'", @"Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest \q).")]
    [InlineData("Level 5.", "Poziom 5", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    public void Check_AFinalSignSlip_NamesWhatEachSideEndsWith(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Single().Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_AMarkBeforeATrailingRunOfLineBreaks_StaysBecauseTheMarkIsTrimmedFirst()
    {
        // The owner's order trims the mark, then the run of \n, so a mark in front of the run is not "at the very end".
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello.[m]" + Br, "Cześć." + Br);

        slips.Single().Message.ShouldBe("Inny znak na końcu niż w angielskim: w angielskim brak znaku (na końcu jest ]), w tłumaczeniu kropka (.).");
    }

    [Fact]
    public void Check_WhenBothTextsEndWithALongRunOfTypedLineBreaks_CopiesEachTextOnlyAFewTimes()
    {
        // A posted text can be far longer than the textarea allows, so cutting the run one line break at a
        // time, with a copy each, would grow with the square of its length (#1489 review).
        string run = string.Concat(Enumerable.Repeat(Br, 16_383));
        string sourceText = "Hello." + run;
        string translatedText = "Cześć." + run;
        TranslationSlipChecker.Check("Warm-up.", "Rozgrzewka.");

        long before = GC.GetAllocatedBytesForCurrentThread();
        TranslationSlipChecker.Check(sourceText, translatedText);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        allocated.ShouldBeLessThan(2 * 1024 * 1024);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B.", "A." + ParagraphBr + " B.")]
    [InlineData("A  a." + ParagraphBr + "B.", "A." + ParagraphBr + "  B.")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + ParagraphBr + " 'B.'")]
    public void Check_WhenOnlyThePolishParagraphStartsWithASpace_FindsAParagraphStartSpace(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphStartSpace]);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + " B.", "A." + ParagraphBr + " B.")]
    [InlineData("A." + ParagraphBr + " B.", "A." + ParagraphBr + "B.")]
    public void Check_WhenTheEnglishParagraphStartsWithASpace_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B.", "A." + ParagraphBr + "\u00A0B.")]
    [InlineData("A." + ParagraphBr + "B.'", "A." + ParagraphBr + "'B.'")]
    public void Check_WhenOnlyThePolishParagraphStartsWithANoBreakSpaceOrAnApostrophe_FindsNoSlip(
        string sourceText,
        string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenTheParagraphStartsWithTheDoubleSpaceItself_FindsOnlyTheDoubleSpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A." + ParagraphBr + "B.", "A." + ParagraphBr + "  B.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.DoubleSpace]);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B.", "A  a." + ParagraphBr + " B.")]
    [InlineData("A." + ParagraphBr + "B b.", "A." + ParagraphBr + " B  b.")]
    public void Check_WhenTheDoubleSpaceIsElsewhere_FindsItAndTheParagraphStartSpace(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.DoubleSpace, TranslationSlipKind.ParagraphStartSpace]);
    }

    [Fact]
    public void Check_WhenAnEnterStandsBeforeTheParagraphStartSpace_FindsBoth()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A." + ParagraphBr + "B.", "A." + ParagraphBr + "\r\n B.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.RealLineBreak, TranslationSlipKind.ParagraphStartSpace]);
    }

    [Theory]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + ParagraphBr + "B.'")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + ParagraphBr + "„B.”")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + Br + " " + Br + "B.'")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + Br + "\t" + Br + "B.'")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + Br + "\u00A0" + Br + "B.'")]
    [InlineData("'A." + Br + Br + Br + "'B.'", "'A." + Br + Br + Br + "B.'")]
    [InlineData("'A." + ParagraphBr + " 'B.'", "'A." + ParagraphBr + " B.'")]
    public void Check_WhenOnlyTheEnglishParagraphOpensWithAnApostrophe_FindsAParagraphOpeningSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphOpeningApostrophe]);
    }

    [Theory]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A.'" + ParagraphBr + "'B.'")]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A." + ParagraphBr + "'B.'")]
    [InlineData("A." + GameQuote + ParagraphBr + "B.", "A.'" + ParagraphBr + "B.")]
    [InlineData("Read 'Part 1.'" + ParagraphBr + "Buy it.", "Czytaj Część 1." + ParagraphBr + "Kup to.")]
    public void Check_WhenOnlyOneSideClosesAMiddleParagraph_FindsAParagraphClosingSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphClosingApostrophe]);
    }

    [Theory]
    [InlineData("Read 'Part 1.'" + ParagraphBr + "Buy it.", "Czytaj 'Część 1'." + ParagraphBr + "Kup to.")]
    [InlineData("Read 'Part 1.'" + ParagraphBr + "Buy it.", "Czytaj " + GameQuote + "Część 1" + GameQuote + "." + ParagraphBr + "Kup to.")]
    [InlineData("He cries 'Flee!'" + ParagraphBr + "Buy it.", "Krzyczy „Uciekaj”!" + ParagraphBr + "Kup to.")]
    public void Check_WhenAnotherSignOrQuoteUsesThePolishOrderInAMiddleParagraph_FindsAParagraphClosingSlip(
        string sourceText,
        string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphClosingApostrophe]);
    }

    [Theory]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A.'" + ParagraphBr + "'B.'")]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A.”" + ParagraphBr + "'B.'")]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A." + GameQuote + ParagraphBr + "'B.'")]
    [InlineData("'A" + ParagraphBr + "'B.'", "'A”" + ParagraphBr + "'B.'")]
    [InlineData("A" + ParagraphBr + "B.", "„A”" + ParagraphBr + "B.")]
    [InlineData("A" + ParagraphBr + "B.", "A" + GameQuote + ParagraphBr + "B.")]
    [InlineData("A." + GameQuote + ParagraphBr + "B.", "A." + ParagraphBr + "B.")]
    public void Check_WhenNoMiddleParagraphLosesOrGainsAClosingApostrophe_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'It means 'blight'.'" + ParagraphBr + "'Come.'", "'To znaczy „zaraza”." + ParagraphBr + "'Chodź.'")]
    [InlineData("'They call me 'Boy.''" + ParagraphBr + "'Come.'", "'Mówią na mnie „Chłopiec”." + ParagraphBr + "'Chodź.'")]
    public void Check_WhenASpeechThatEndsWithATitleLosesItsApostropheInAMiddleParagraph_FindsAParagraphClosingSlip(
        string sourceText,
        string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldContain(TranslationSlipKind.ParagraphClosingApostrophe);
    }

    [Fact]
    public void Check_WhenATitleThatEndsASpeechLosesTheOuterApostropheInAMiddleParagraph_FindsTheParagraphClosingSlipAndFinalSign()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'They call me 'Boy.''" + ParagraphBr + "'Come.'",
            "'Mówią na mnie „Chłopiec”." + ParagraphBr + "'Chodź.'");

        slips.Select(slip => slip.Kind).ShouldBe(
        [
            TranslationSlipKind.ParagraphClosingApostrophe,
            TranslationSlipKind.ParagraphFinalSign
        ]);
    }

    [Fact]
    public void Check_WhenOneParagraphClosesTooMuchAndAnotherTooLittle_GivesOneLineForEach()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'A." + ParagraphBr + "'B.'" + ParagraphBr + "C" + ParagraphBr + "D",
            "'A.'" + ParagraphBr + "'B." + ParagraphBr + "C" + ParagraphBr + "D");

        slips.Select(slip => slip.Kind).ShouldBe(
        [
            TranslationSlipKind.ParagraphClosingApostrophe,
            TranslationSlipKind.ParagraphClosingApostrophe
        ]);
        slips.Select(slip => slip.Message).ShouldBe(
        [
            "Akapit tłumaczenia kończy się apostrofem ', a w angielskim nie: akapit 1 („'A.'”).",
            @"Akapit angielski kończy się apostrofem ', a w tłumaczeniu nie kończy się ani ', ani ”, ani \q: akapit 2 („'B.”)."
        ]);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B.", "A!" + ParagraphBr + "B.")]
    [InlineData("A." + ParagraphBr + "B.", "A" + ParagraphBr + "B.")]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A!'" + ParagraphBr + "'B.'")]
    [InlineData("<rgb=#FF0000>A.</rgb>" + ParagraphBr + "B.", "<rgb=#FF0000>A." + ParagraphBr + "B.")]
    [InlineData("<li>A." + ParagraphBr + "B.", "<li>A" + ParagraphBr + "B.")]
    [InlineData("A." + ParagraphBr + "B." + ParagraphBr, "A!" + ParagraphBr + "B." + ParagraphBr)]
    [InlineData("Read 'Part 1.'" + ParagraphBr + "Buy it.", "Czytaj „Część 1”" + ParagraphBr + "Kup to.")]
    [InlineData("Read 'Part 1'" + ParagraphBr + "Buy it.", "Czytaj „Część 1”." + ParagraphBr + "Kup to.")]
    [InlineData("A. [m]" + ParagraphBr + "B.", "A! [m]" + ParagraphBr + "B.")]
    public void Check_WhenAMiddleParagraphEndsWithAnotherSign_FindsAParagraphFinalSign(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphFinalSign]);
    }

    [Theory]
    [InlineData("'They call me 'Boy.''" + ParagraphBr + "'Come.'", "'Mówią na mnie „Chłopiec.'" + ParagraphBr + "'Chodź.'")]
    [InlineData("'They call me 'Boy.''" + ParagraphBr + "'Come.'", "'Mówią na mnie 'Chłopiec'.'" + ParagraphBr + "'Chodź.'")]
    public void Check_WhenATitleThatEndsASpeechLosesOrChangesAQuoteInAMiddleParagraph_FindsAParagraphFinalSign(
        string sourceText,
        string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.ParagraphFinalSign]);
    }

    [Theory]
    [InlineData("A..." + ParagraphBr + "B.", "A…" + ParagraphBr + "B.")]
    [InlineData("A." + ParagraphBr + "B.", "A. " + ParagraphBr + "B.")]
    [InlineData("A. " + ParagraphBr + "B.", "A." + ParagraphBr + "B.")]
    [InlineData("<rgb=#FF0000>A.</rgb>" + ParagraphBr + "B.", "<rgb=#FF0000>C.</rgb>" + ParagraphBr + "B.")]
    [InlineData("<li>A.</li>" + ParagraphBr + "B.", "<li>C.</li>" + ParagraphBr + "B.")]
    [InlineData("A.[ABCDE]" + ParagraphBr + "B.", "A![ABCDE]" + ParagraphBr + "B.")]
    public void Check_WhenTheMiddleParagraphsEndAlike_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + Br + Br + Br + "'B.'")]
    [InlineData("'A." + ParagraphBr + "'B.'", "'A." + ParagraphBr + " " + Br + "'B.'")]
    [InlineData("A." + ParagraphBr + "B.", "A. B.")]
    [InlineData("A." + ParagraphBr + "'B.'", "A." + ParagraphBr + "C." + ParagraphBr + "'B.'")]
    public void Check_WhenOnlyTheNumberOfLineBreaksDiffers_FindsNoParagraphSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount]);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B.", "A!" + Br + "B." + Br + "C.")]
    [InlineData("'A.'" + Br + "B.", "'A." + Br + "B.")]
    public void Check_WhenTheTextsHaveNoMatchingParagraphs_ComparesNoParagraph(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'A." + ParagraphBr + "'B.'", "A." + ParagraphBr + "'B.'", "Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie.")]
    [InlineData("A." + ParagraphBr + "B.", " A." + ParagraphBr + "B.", "Na początku tłumaczenia jest spacja, a w angielskim nie ma.")]
    [InlineData(
        "'A." + ParagraphBr + "'B.'",
        "'A." + ParagraphBr + "'B.",
        @"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q.")]
    public void Check_WhenTheSlipIsAtAnEdgeOfATextWithSeveralParagraphs_GivesOnlyTheWholeTextLine(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_WhenTheTextEndsWithAParagraphBreak_LeavesTheLastParagraphToTheWholeTextChecks()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "A." + ParagraphBr + "B." + ParagraphBr,
            "A." + ParagraphBr + "B!" + ParagraphBr);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.FinalSign]);
    }

    [Theory]
    [InlineData("A." + ParagraphBr + "B." + ParagraphBr + "C.", "A." + ParagraphBr + "B!" + ParagraphBr + "C.", "akapit 2 („B!”): ")]
    [InlineData(ParagraphBr + "A." + ParagraphBr + "B." + ParagraphBr + "C.", ParagraphBr + "A." + ParagraphBr + "B!" + ParagraphBr + "C.", "akapit 2 („B!”): ")]
    [InlineData(" " + ParagraphBr + "A." + ParagraphBr + "B.", " " + ParagraphBr + "A!" + ParagraphBr + "B.", "akapit 1 („A!”): ")]
    [InlineData("A." + ParagraphBr + "B.", ParagraphBr + "B.", "akapit 1: ")]
    [InlineData(ParagraphBr + "A." + ParagraphBr + "B.", "X" + ParagraphBr + "A!" + ParagraphBr + "B.", "akapit 2 („A!”): ")]
    public void Check_AParagraphSlip_NumbersTheParagraphsAsTheReaderSeesThem(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldStartWith("Inny znak na końcu akapitu niż w angielskim: " + expected);
    }

    [Theory]
    [InlineData("Potem ruszymy.", "Potem ruszymy.")]
    [InlineData("Potem ruszymy prosto do Bree.", "Potem ruszymy prosto do")]
    [InlineData("Potem ruszymy konno do Bree.", "Potem ruszymy konno do")]
    [InlineData("Konstantynopolitańczykowianeczka.", "Konstantynopolitańcz")]
    [InlineData("Aaaaaaaaaaaaaaaaaaa😀bbb.", "Aaaaaaaaaaaaaaaaaaa😀")]
    public void Check_AParagraphSlip_QuotesTheFirstWordsOfTheParagraph(string paragraph, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A." + ParagraphBr + "B.", "A." + ParagraphBr + " " + paragraph);

        slips.ShouldHaveSingleItem().Message.ShouldBe($"Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („{expected}”).");
    }

    [Theory]
    [InlineData("Potem ruszymy konno do B\u200Bree.", "Potem ruszymy konno do")]
    [InlineData("Potem ruszymy prosto do\u200B Bree.", "Potem ruszymy prosto do")]
    public void Check_AParagraphSlip_ReadsPastAnInvisibleCharacterWhereTheQuoteIsCut(string paragraph, string expected)
    {
        // The English has the character too, so it stays in the text the paragraph checks read.
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "A." + ParagraphBr + "B\u200B.",
            "A." + ParagraphBr + " " + paragraph);

        slips.ShouldHaveSingleItem().Message.ShouldBe($"Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („{expected}”).");
    }

    [Fact]
    public void Check_AParagraphOpeningSlip_NamesEachParagraph()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'A." + ParagraphBr + "'B." + ParagraphBr + "'C.'",
            "'Witaj." + ParagraphBr + "Jak wiesz." + ParagraphBr + "Ruszamy.'");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Akapit angielski zaczyna się apostrofem ', a w tłumaczeniu nie: akapit 2 („Jak wiesz.”), akapit 3 („Ruszamy.'”).");
    }

    [Fact]
    public void Check_AParagraphFinalSignSlip_NamesWhatEachSideOfEachParagraphEndsWith()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'A." + ParagraphBr + "'B." + ParagraphBr + "'C.'",
            "'A!" + ParagraphBr + "'B" + ParagraphBr + "'C.'");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Inny znak na końcu akapitu niż w angielskim: " +
            "akapit 1 („'A!”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!); " +
            "akapit 2 („'B”): w angielskim kropka (.), w tłumaczeniu brak znaku.");
    }

    [Theory]
    [InlineData("'A.'" + ParagraphBr + "'B.'", "'A!'" + ParagraphBr + "'B.'")]
    [InlineData("'A.' " + ParagraphBr + "'B.'", "'A!' " + ParagraphBr + "'B.'")]
    public void Check_AParagraphFinalSignSlip_NamesTheSignsBeforeTheClosingQuotesAndBlanks(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Inny znak na końcu akapitu niż w angielskim: " +
            "akapit 1 („'A!'”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!).");
    }

    [Fact]
    public void Check_WhenMoreThanFiveParagraphsHaveTheSlip_NamesTheFirstFiveAndSaysHowManyThereAre()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            string.Join(ParagraphBr, "A", "B", "C", "D", "E", "F", "G", "H"),
            string.Join(ParagraphBr, "A", " B", " C", " D", " E", " F", " G", " H"));

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Na początku akapitu jest spacja, a w angielskim nie ma (pierwsze 5 z 7): " +
            "akapit 2 („B”), akapit 3 („C”), akapit 4 („D”), akapit 5 („E”), akapit 6 („F”).");
    }

    [Fact]
    public void Check_WhenMoreThanFiveParagraphsEndWithAnotherSign_NamesTheFirstFiveAndSaysHowManyThereAre()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            string.Join(ParagraphBr, "A.", "B.", "C.", "D.", "E.", "F.", "G.", "H."),
            string.Join(ParagraphBr, "A!", "B!", "C!", "D!", "E!", "F!", "G!", "H."));

        string message = slips.ShouldHaveSingleItem().Message;
        message.ShouldStartWith("Inny znak na końcu akapitu niż w angielskim (pierwsze 5 z 7): akapit 1 („A!”): ");
        message.ShouldEndWith("akapit 5 („E!”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!).");
    }

    [Theory]
    [InlineData("Hello there.", "Cześć,wam.", "Brakuje spacji po przecinku: „Cześć,”.")]
    [InlineData("Hello there.", "Wiem,że tak.", "Brakuje spacji po przecinku: „Wiem,”.")]
    [InlineData("Well... a ship.", "Cóż...statek.", "Brakuje spacji po wielokropku: „Cóż...”.")]
    [InlineData("Well... a ship.", "Cóż…statek.", "Brakuje spacji po wielokropku: „Cóż…”.")]
    [InlineData("Well... a ship.", "Cóż..statek.", "Brakuje spacji po wielokropku: „Cóż..”.")]
    [InlineData("Well... a boat.", "Cóż...łódź.", "Brakuje spacji po wielokropku: „Cóż...”.")]
    [InlineData("Well... A ship.", "Cóż...Statek.", "Brakuje spacji po wielokropku: „Cóż...”.")]
    [InlineData("Hello, Amdir.", "Witaj,Amdirze.", "Brakuje spacji po przecinku: „Witaj,”.")]
    [InlineData("loc", "Loc,położenie", "Brakuje spacji po przecinku: „Loc,”.")]
    [InlineData("Well.", "Raz,dwa,trzy.", "Brakuje spacji po przecinku: „Raz,”, „Raz,dwa,”.")]
    [InlineData("Bree", "Bree leży tu,gdzie", "Brakuje spacji po przecinku: „Bree leży tu,”.")]
    [InlineData("loc", "loc,położenie...tak", "Brakuje spacji po wielokropku: „loc,położenie...”.")]
    [InlineData("dance", "tańcz,zatańcz", "Brakuje spacji po przecinku: „tańcz,”.")]
    [InlineData("A.", "a,b,c,d,e,f,g.", "Brakuje spacji po przecinku (pierwsze 5 z 6): „a,”, „a,b,”, „a,b,c,”, „a,b,c,d,”, „a,b,c,d,e,”.")]
    [InlineData("...a fine name.", "…dobre imię...tak.", "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData("Lord of Anfalas,as he was.", "Pan Anfalas,jak dawniej,żył.", "Więcej miejsc bez spacji po przecinku niż w angielskim (2 zamiast 1).")]
    [InlineData("Yes, #-1:{a[U,D,L]|b}.", "Tak,wiesz, #-1:{a[U,D,L]|b}.", "Brakuje spacji po przecinku: „Tak,”.")]
    [InlineData("Yes, #-1:{a[U,D,L]|b}.", "Tak,wiesz, #-1:{a[U]|b}.", "Brakuje spacji po przecinku: „Tak,”.")]
    [InlineData("#-1:{Go[U]|Run[D]}, you.", "#-1:{Idź[U],ty|Biegnij[D]}, ty.", "Brakuje spacji po przecinku: „#-1:{Idź[U],”.")]
    [InlineData("[One, two three.]", "[Raz,dwa trzy.]", "Brakuje spacji po przecinku: „[Raz,”.")]
    [InlineData("[One two, three.]", "[Raz dwa,trzy.]", "Brakuje spacji po przecinku: „[Raz dwa,”.")]
    [InlineData("[One, two.", "[Raz,dwa.", "Brakuje spacji po przecinku: „[Raz,”.")]
    [InlineData("One, two].", "Raz,dwa].", "Brakuje spacji po przecinku: „Raz,”.")]
    [InlineData("#-1:{a[U|b[D]}.", "#-1:{a[U,ty|b[D]}.", "Brakuje spacji po przecinku: „#-1:{a[U,”.")]
    public void Check_WhenThePolishHasMoreSignsWithNoSpaceBeforeALetter_FindsAMissingSpace(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.MissingSpace);
        slip.Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_WhenBothSignsLackTheirSpace_FindsTheCommaThenTheEllipsis()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("One, two... three.", "Raz...dwa,trzy.");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "Brakuje spacji po przecinku: „Raz...dwa,”.",
            "Brakuje spacji po wielokropku: „Raz...”."
        ]);
    }

    [Theory]
    [InlineData("...a fine name.", "...dobre imię.")]
    [InlineData("...a fine name.", "... dobre imię.")]
    [InlineData("'...And so it ends.'", "'...i tak się kończy.'")]
    [InlineData("Well... 5 ships.", "Cóż...5 statków.")]
    [InlineData("See the page.", "Zobacz lotro.com.")]
    [InlineData("One,two.", "Raz, dwa.")]
    [InlineData("'..win this day.'", "'...dziś wygrać.'")]
    [InlineData("You have 1,000.", "Masz 1,000.")]
    [InlineData("It takes 1.5 seconds.", "To trwa 1,5 sekundy.")]
    [InlineData("Hello, 'friend'.", "Cześć,'druhu'.")]
    [InlineData("Hello, friend.", "Cześć,\u00A0druhu.")]
    [InlineData("One," + Br + "two.", "Raz," + Br + "dwa.")]
    [InlineData("Hello... " + Token + ".", "Cześć..." + Token + ".")]
    [InlineData("Yes, #-1:{a[U,D,L]|b}.", "Tak, #-1:{a[U,D,L]|b}.")]
    [InlineData("#-1:{Go[U]|Run[D]}.", "#-1:{Idź[U,D]|Biegnij[L]}.")]
    [InlineData("Hello, " + Token + ". Go.", "Witaj, #2:" + Token + ". #2:{Kupiłeś[m,mn,nvsp]|Kupiłaś[f]}.")]
    public void Check_WhenNoSignLacksItsSpaceMoreOftenThanInEnglish_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello there.", "Cześć,\r\nwam.", @"W tłumaczeniu jest Enter. Nową linię w grze robi wpisane \n, nie Enter.")]
    [InlineData("Hello there.", "Cześć,\u200Bwam.", "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+200B (po „Cześć,”).")]
    public void Check_WhenAReportedCharacterStandsAfterTheComma_FindsOnlyThatCharacter(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("#-1:{a[U,D,L\u200B]|b}.", "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+200B (po „#-1:{a[U,D,L”).")]
    [InlineData("#-1:{a[\u00ADU,D,L]|b}.", "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+00AD (po „#-1:{a[”).")]
    [InlineData("#-1:{a[U,D\r\n,L]|b}.", @"W tłumaczeniu jest Enter. Nową linię w grze robi wpisane \n, nie Enter.")]
    public void Check_WhenAReportedCharacterStandsInsideAListOfMarks_FindsOnlyThatCharacter(
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("#-1:{a[U,D,L]|b}.", translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData(" loc,położenie", "Na początku tłumaczenia jest spacja, a w angielskim nie ma.")]
    [InlineData("\u200Bloc,położenie", "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+200B (na początku).")]
    public void Check_WhenAReportedCharacterStandsBeforeAChatCommandWithAnAlias_FindsNoMissingSpace(
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("loc", translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_WhenANoBreakSpaceStandsBeforeAChatCommandWithAnAlias_FindsNoSlip()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("loc", "\u00A0loc,położenie");

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(
        "You should go.",
        "#1:{Powinieneś[m]|Powinnaś[f]} iść.",
        "Gra usunie wybór, bo w tekście angielskim nie ma " + Token + ": #1:{…}. " +
        "Ułóż zdanie bez formy męskiej i żeńskiej. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "You should go.",
        "#3:{Poszedłeś[m]|Poszłaś[f]} i #1:{zrobiłeś[m]|zrobiłaś[f]}, co #3:{chciałeś[m]|chciałaś[f]}.",
        "Gra usunie wybór, bo w tekście angielskim nie ma " + Token + ": #3:{…}, #1:{…}. " +
        "Ułóż zdanie bez formy męskiej i żeńskiej. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Hello, " + Token + ". Go.",
        "Witaj, " + Token + ". #2:{Poszedłeś[m]|Poszłaś[f]}.",
        "Brakuje oznaczenia tuż przed " + Token + " dla wyboru: #2:{…}. " +
        "Przed " + Token + " i przed klamrami musi stać to samo oznaczenie. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Hello, " + Token + ". Go.",
        "Witaj. #2:{Poszedłeś[m]|Poszłaś[f]}.",
        "Brakuje oznaczenia tuż przed " + Token + " dla wyboru: #2:{…}. " +
        "Przed " + Token + " i przed klamrami musi stać to samo oznaczenie. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Hello, " + Token + ". Go.",
        "Witaj, #1:" + Token + ". #2:{Poszedłeś[m]|Poszłaś[f]}.",
        "Brakuje oznaczenia tuż przed " + Token + " dla wyboru: #2:{…}. " +
        "Przed " + Token + " i przed klamrami musi stać to samo oznaczenie. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Go.",
        "#1:{a} #2:{b} #3:{c} #4:{d} #5:{e} #6:{f}.",
        "Gra usunie wybór, bo w tekście angielskim nie ma " + Token + " (pierwsze 5 z 6): #1:{…}, #2:{…}, #3:{…}, #4:{…}, #5:{…}. " +
        "Ułóż zdanie bez formy męskiej i żeńskiej. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Go.",
        "#10:{Idź[m]|Idź[f]}.",
        "Gra usunie wybór, bo w tekście angielskim nie ma " + Token + ": #10:{…}. " +
        "Ułóż zdanie bez formy męskiej i żeńskiej. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    [InlineData(
        "Go.",
        "#99999999999999999999:{Idź[m]|Idź[f]}.",
        "Gra usunie wybór, bo w tekście angielskim nie ma " + Token + ": #99999999999999999999:{…}. " +
        "Ułóż zdanie bez formy męskiej i żeńskiej. Zobacz „Własny wariant płci” w Zasadach tłumaczenia.")]
    public void Check_WhenAChoiceHasNoLabelBeforeAPlaceholder_FindsAnUnlabelledChoice(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.UnlabelledChoice);
        slip.Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Hello, #1:" + Token + ". Go.", "Witaj, #1:" + Token + ". #1:{Idź[m]|Idź[f]}.")]
    [InlineData("Hello, " + Token + ". Go.", "#1:{Ty[m]|Ty[f]}, #1:^" + Token + ", idź.")]
    [InlineData("My sister.", "Moja #-1:{siostra[f]|brat}.")]
    [InlineData("My sister.", "Moja #123456789012345678901:{siostra[f]|brat}.")]
    [InlineData("My #1:{sister[f]|brother}.", "Mój #1:{siostra[f]|brat}.")]
    public void Check_WhenTheChoiceIsLabelledOrNotAnOwnChoice_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenAnInvisibleCharacterSplitsTheLabelOfAChoice_FindsOnlyThatCharacter()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "Hello, " + Token + ". Go.",
            "Witaj, #2:\u200B" + Token + ". #2:{Idź[m]|Idź[f]}.");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.InvisibleCharacter]);
    }

    [Fact]
    public void Check_AVeryLongTextOfRepeatedChoices_AllocatesLittle()
    {
        // A posted text can be far longer than the textarea allows, so a match object for each choice, all held
        // until the check ends, would take over a hundred times the memory of the text (#1685 review).
        string translatedText = string.Concat(Enumerable.Repeat("#1:{", 250_000)) + ".";
        TranslationSlipChecker.Check("Warm-up.", "#1:{Rozgrzewka}.");

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Go.", translatedText);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.UnlabelledChoice]);
        allocated.ShouldBeLessThan(2 * 1024 * 1024);
    }

    [Fact]
    public void Check_AVeryLongRunOfDots_IsReadInOnePass()
    {
        // A pattern that takes a whole run of dots starts again at every dot, so this text would take minutes.
        string translatedText = "Cóż" + new string('.', 1_000_000);
        long start = Stopwatch.GetTimestamp();

        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Well...", translatedText);

        Stopwatch.GetElapsedTime(start).ShouldBeLessThan(TimeSpan.FromSeconds(10));
        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenEverySlipIsThere_ListsTheSlipsInCheckOrder()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'One." + ParagraphBr + "'Two." + Br + "Three.'[D]",
            " \"Jeden  raz,dwa...trzy\u200B\r\n!'" + ParagraphBr + " Cztery #1:{a[m]|b[f]}\" ");

        slips.Select(slip => slip.Kind).ShouldBe(
        [
            TranslationSlipKind.BlankAtStart,
            TranslationSlipKind.BlankAtEnd,
            TranslationSlipKind.DoubleSpace,
            TranslationSlipKind.StraightQuote,
            TranslationSlipKind.LineBreakCount,
            TranslationSlipKind.RealLineBreak,
            TranslationSlipKind.InvisibleCharacter,
            TranslationSlipKind.GrammarMark,
            TranslationSlipKind.OpeningApostrophe,
            TranslationSlipKind.ClosingQuote,
            TranslationSlipKind.FinalSign,
            TranslationSlipKind.ParagraphStartSpace,
            TranslationSlipKind.ParagraphOpeningApostrophe,
            TranslationSlipKind.ParagraphClosingApostrophe,
            TranslationSlipKind.ParagraphFinalSign,
            TranslationSlipKind.MissingSpace,
            TranslationSlipKind.MissingSpace,
            TranslationSlipKind.UnlabelledChoice
        ]);
    }
}
