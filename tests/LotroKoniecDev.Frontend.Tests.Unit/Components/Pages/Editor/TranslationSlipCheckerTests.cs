using LotroKoniecDev.Frontend.Components.Pages.Editor;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

public sealed class TranslationSlipCheckerTests
{
    private const string Token = "<--DO_NOT_TOUCH!-->";

    /// <summary>The game's line break: two typed characters, not a real LF.</summary>
    private const string Br = @"\n";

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
    public void Check_TheExamplesOfTheWikiPageOnSpeechAndQuotes_FindsNoSlip(string sourceText, string translatedText)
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
    [InlineData("'Hello.'", "'Cześć.")]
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
    public void Check_WhenTheLastSignBeforeTheMarkDiffers_FindsAFinalSignSlip(string sourceText, string translatedText)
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
    [InlineData("Hello.", "Cześć.\u0007", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+0007).")]
    [InlineData("Hello.", "Cześć.\u2028", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+2028).")]
    [InlineData("Hello.", "Cześć.\u2029", "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest niewidoczny znak U+2029).")]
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

    [Fact]
    public void Check_WhenEverySlipIsThere_ListsOneSlipPerCheckInCheckOrder()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'One" + Br + "two.'[D]",
            " \"Jeden  dwa\u200B\r\ntrzy\" ");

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
            TranslationSlipKind.FinalSign
        ]);
    }
}
