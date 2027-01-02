using LotroKoniecDev.Frontend.Components.Pages.Editor;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>How the slip checks read a choice, such as <c>#2:{he[m]|she[f]}</c>: one version at a time (#1834).</summary>
public sealed class TranslationSlipCheckerChoiceTests
{
    private const string Token = "<--DO_NOT_TOUCH!-->";

    /// <summary>The game's line break: two typed characters, not a real LF.</summary>
    private const string Br = @"\n";

    private const string ParagraphBr = Br + Br;

    private const string LastSign = "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu ";

    private const string ParagraphSign = "Inny znak na końcu akapitu niż w angielskim: ";

    [Theory]
    [InlineData("Hello, " + Token + ". You did well.", "Witaj, #2:" + Token + ". #2:{Dobrze zrobiłeś.[m]|Dobrze zrobiłaś.[f]}")]
    [InlineData("Hello, " + Token + ". You did well.", "Witaj, #2:" + Token + ". #2:{Dobrze zrobiłeś.[m]|Dobrze zrobiłaś.[f]|Dobra robota.}")]
    [InlineData("'You did well, " + Token + ".'", "#2:{'Zrobiłeś[m]|'Zrobiłaś[f]} to dobrze, #2:" + Token + ".'")]
    [InlineData("'Hello, " + Token + ". You did well.'", "'Witaj, #2:" + Token + ". #2:{Dobrze zrobiłeś.'[m]|Dobrze zrobiłaś.'[f]}")]
    [InlineData("'Hello, " + Token + ". You did well.'", "'Witaj, #2:" + Token + ". Dobrze #2:{zrobiłeś.[m]|zrobiłaś.[f]}'")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U,D,L]|Dobra robota.}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.}")]
    [InlineData("Hello, " + Token + ". You did well.", "Witaj, " + Token + ". {Dobrze zrobiłeś.[m]|Dobrze zrobiłaś.[f]}")]
    [InlineData("'You did well.'", "#-12345678901234567890:{'Zrobiłeś[D]|'Zrobiłaś[U]} to dobrze.'")]
    [InlineData(Token + " did well.[m]", "#2:" + Token + " #2:{dobrze zrobił.[m]|dobrze zrobiła.[f]}[m]")]
    [InlineData("You did well." + Br, "#-1:{Dobrze zrobiłeś." + Br + "[D]|Dobrze zrobiłaś." + Br + "[U]}")]
    [InlineData("{{keepspaces}}You did well.", "{{keepspaces}}#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]}")]
    [InlineData("{{keepspaces}}Hello. {{keepspaces}}You did well.", "{{keepspaces}}Cześć. {{keepspaces}}#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]}")]
    public void Check_WhenEveryVersionAtAnEdgeHasTheSign_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D] | Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "Tak, #-1:{ dobrze zrobiłeś.[D] | dobrze zrobiłaś.[U] }")]
    [InlineData("'You did well.'", "'#-1:{Dobrze zrobiłeś.[D] |Dobrze zrobiłaś.[U] }'")]
    [InlineData("'You did well.'", "'#-1:{Dobrze zrobiłeś.[D]\t|Dobrze zrobiłaś.[U]\t}'")]
    [InlineData("'You did well.'", "'#-1:{Dobrze zrobiłeś.[D]\u00A0|Dobrze zrobiłaś.[U]\u00A0}'")]
    public void Check_WhenABlankFollowsTheMarkOfAVersion_ReadsPastIt(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(
        "Hello, " + Token + "." + ParagraphBr + "You did well." + ParagraphBr + "Go.",
        "Witaj, #2:" + Token + "." + ParagraphBr + "#2:{Dobrze zrobiłeś.[m]|Dobrze zrobiłaś.[f]}" + ParagraphBr + "Idź.")]
    [InlineData(
        "'Hello, " + Token + "." + ParagraphBr + "'You did well." + ParagraphBr + "'Go.'",
        "'Witaj, #2:" + Token + "." + ParagraphBr + "#2:{'Zrobiłeś[m]|'Zrobiłaś[f]} to dobrze." + ParagraphBr + "'Idź.'")]
    [InlineData(
        "'Hello, " + Token + "." + ParagraphBr + "'You did well.'" + ParagraphBr + "Go.",
        "'Witaj, #2:" + Token + "." + ParagraphBr + "'#2:{Dobrze zrobiłeś.'[m]|Dobrze zrobiłaś.'[f]}" + ParagraphBr + "Idź.")]
    [InlineData(
        "'Hello, " + Token + "." + ParagraphBr + "'You did well.'" + ParagraphBr + "Go.",
        "'Witaj, #2:" + Token + "." + ParagraphBr + "'Dobrze #2:{zrobiłeś.[m]|zrobiłaś.[f]}'" + ParagraphBr + "Idź.")]
    public void Check_WhenEveryVersionAtAnEdgeOfAMiddleParagraphHasTheSign_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello, " + Token + ". You did well.", "Witaj, #2:" + Token + ". Dobrze #2:{zrobiłeś[m]|zrobiłaś[f]}.")]
    [InlineData("'Hello, " + Token + ". You did well.'", "'Witaj, #2:" + Token + ". Dobrze #2:{zrobiłeś[m]|zrobiłaś[f]}.'")]
    [InlineData("'You did well, " + Token + ".'", "'#2:{Zrobiłeś[m]|Zrobiłaś[f]} to dobrze, #2:" + Token + ".'")]
    [InlineData(
        "Hello, " + Token + "." + ParagraphBr + "You did well." + ParagraphBr + "Go.",
        "Witaj, #2:" + Token + "." + ParagraphBr + "Dobrze #2:{zrobiłeś[m]|zrobiłaś[f]}." + ParagraphBr + "Idź.")]
    public void Check_WhenTheSignStandsOutsideTheChoice_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("#1:{the[!n]} #1:" + Token + " is here.", "#1:{[!n]} #1:" + Token + " jest tutaj.")]
    [InlineData(
        "Hello." + ParagraphBr + "#1:{the[!n]} #1:" + Token + " is here.",
        "Cześć." + ParagraphBr + "#1:{[!n]} #1:" + Token + " jest tutaj.")]
    [InlineData("#1:{ [P]| [p]| The } #1:" + Token + " is here.", "#1:{ [P]| [p]| } #1:" + Token + " jest tutaj.")]
    [InlineData(
        "Hello." + ParagraphBr + "#1:{[P]|[p]|The } #1:" + Token + " is here.",
        "Cześć." + ParagraphBr + "#1:{[P]|[p]|} #1:" + Token + " jest tutaj.")]
    [InlineData(
        "#-1:{A." + ParagraphBr + "B.[D]|C." + ParagraphBr + "D.}" + ParagraphBr + "#1:{the[!n]} #1:" + Token + " is here.",
        "#-1:{A." + ParagraphBr + "B.[D]|C." + ParagraphBr + "D.}" + ParagraphBr + "#1:{[!n]} #1:" + Token + " jest tutaj.")]
    [InlineData(
        "Hello." + ParagraphBr + "#1:{the[!n]} #1:" + Token + " did well." + ParagraphBr,
        "Cześć." + ParagraphBr + "#1:{[!n]} #1:" + Token + " #1:{wygrał." + ParagraphBr + "[m]|wygrała." + ParagraphBr + "[f]}")]
    [InlineData(
        "Hello." + ParagraphBr + "#1:{the[!n]}#2:{ [E]} " + Token + " is here.",
        "Cześć." + ParagraphBr + "#1:{[!n]}#2:{[E]} " + Token + " jest tutaj.")]
    [InlineData(
        "Hello." + Br + " " + Br + "#1:{the[!n]} #1:" + Token + " is here.",
        "Cześć." + Br + " " + Br + "#1:{[!n]} #1:" + Token + " jest tutaj.")]
    public void Check_WhenTheWikisEmptyVersionLeavesASpaceAtAStart_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(
        "Used #1:{the[!n]} #1:" + Token + ". You did well.",
        "Użyto #1:{[!n]} #1:" + Token + ". #-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]}")]
    [InlineData(
        "'" + Token + " did well. You won.'",
        "'#2:" + Token + " dobrze się spisał#2:{|a[f]}. #2:{Wygrałeś.'[m]|Wygrałaś.'[f]}")]
    [InlineData("You did well.", "Dobrze zrobiłeś.#-1:{|[U]}")]
    public void Check_WhenTheFirstVersionHasNoText_StillReadsTheChoice(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(
        "'" + Token + " did well. You won.'",
        "'#2:" + Token + " dobrze się spisał#2:{a[f]|}. #2:{Wygrałeś.'[m]|Wygrałaś.'[f]}")]
    [InlineData("You did well.", "Dobrze zrobiłeś.#-1:{ [D]|}")]
    [InlineData("You did well.", "Dobrze zrobiłeś.#-1:{ [D]|[U]}")]
    [InlineData("You did well.", "Dobrze zrobiłeś.#-1:{ [D]||}")]
    public void Check_WhenALaterVersionHasNoText_StillReadsTheChoice(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Go to #-1:{him.[D]|her.[U]}", "Idź tam.")]
    [InlineData("The Bulwark is #-1:{under attack![1]|secure.}", "Bastion jest #-1:{atakowany![1]|bezpieczny.}")]
    [InlineData("It is #-1:{good.[D]|fine.[U]|right.}", "Jest #-1:{dobrze.[D]|świetnie.}")]
    [InlineData("It is #-1:{good.[D]|fine![U]|right!}", "Jest #-1:{dobrze.[D]|świetnie!}")]
    [InlineData("It is #-1:{good.[D]|fine.[U]|right.[L]|well.}", "Jest #-1:{dobrze.[D]|świetnie.}")]
    [InlineData("Take #-1:{one.[1]|two[2]|three}", "Weź#-1:{ jeden.[1]}")]
    public void Check_WhenTheEnglishHasAChoiceAtTheEnd_ComparesVersionWithVersion(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś[U]}", "brak znaku. Dotyczy 2. wersji wyboru.")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś[D]|Dobrze zrobiłaś.[U]}", "brak znaku. Dotyczy 1. wersji wyboru.")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś![U]}", "wykrzyknik (!). Dotyczy 2. wersji wyboru.")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś![D]|Dobrze zrobiłaś?[U]}", "wykrzyknik (!).")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś![D]|Dobrze zrobiłaś?[U]|Dobra robota.}", "wykrzyknik (!). Dotyczy 1. wersji wyboru.")]
    [InlineData("'You did well.'", "'#-1:{Dobrze zrobiłeś. [D]|Dobrze zrobiłaś. [U]}'", "brak znaku (na końcu jest spacja).")]
    [InlineData("You did well.", "#-1:{a.[1]|b.[2]|c.[3]|d.[4]|e.[5]|f.[6]|g.[7]|h.[8]|i.[9]|j.[10]|k.[11]|l.[12]|m.[13]|n}", "brak znaku. Dotyczy 14. wersji wyboru.")]
    [InlineData("You did well.", "#-1:{a.|b.|c.|d.|e.|f.|g.|h.|i.|j.|k.|l.|m.|n.|o.|p}", "brak znaku. Dotyczy 16. wersji wyboru.")]
    public void Check_WhenOneVersionEndsWithAnotherSign_SaysWhatThatVersionEndsWith(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.FinalSign);
        slip.Message.ShouldBe(LastSign + expected);
    }

    [Fact]
    public void Check_WhenOnlyTheSeventeenthVersionEndsWithAnotherSign_FindsNoSlip()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "You did well.",
            "#-1:{a.|b.|c.|d.|e.|f.|g.|h.|i.|j.|k.|l.|m.|n.|o.|p.|q}");

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenOneVersionLosesTheSignItHasInEnglish_FindsAFinalSignSlip()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "The Bulwark is #-1:{under attack![1]|secure.}",
            "Bastion jest #-1:{atakowany![1]|bezpieczny}");

        slips.ShouldHaveSingleItem().Message.ShouldBe(LastSign + "brak znaku. Dotyczy 2. wersji wyboru.");
    }

    [Fact]
    public void Check_WhenOnlyTheSecondEnglishVersionEndsWithAnotherSign_FindsAFinalSignSlip()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("It is #-1:{good.[D]|fine![U]}", "Jest dobrze.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Inny znak na końcu niż w angielskim: w angielskim wykrzyknik (!), w tłumaczeniu kropka (.). Dotyczy 2. wersji wyboru.");
    }

    [Theory]
    [InlineData("You won, go.", "#-1:{Wygrałeś[D]|Wygrałaś[U]}, #-1:{idź.[1]|biegnij.[2]|leć}")]
    [InlineData("#-1:{You[D]|She[U]} won, #-1:{go.[1]|run.[2]|fly!}", "Wygrana, idź.")]
    public void Check_WhenALaterChoiceHasMoreVersionsThanTheFirst_ReadsItsLastVersionToo(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.FinalSign]);
    }

    [Theory]
    [InlineData("#-1:{'Zrobiłeś[D]|Zrobiłaś[U]} to dobrze.'", 2)]
    [InlineData("#-1:{Zrobiłeś[D]|'Zrobiłaś[U]} to dobrze.'", 1)]
    [InlineData("#-1:{'Tak[1]|'No[2]|Nie} to #-1:{zrobiłeś[D]|zrobiłaś[U]}.'", 3)]
    public void Check_WhenOneVersionLosesTheOpeningApostrophe_NamesThatVersion(string translatedText, int version)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'You did well.'", translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            $"Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie. Dotyczy {version}. wersji wyboru.");
    }

    [Theory]
    [InlineData("'You did well.'", "#-1:{Dobrze[D]|Świetnie[U]} zrobione.'", "Tekst angielski zaczyna się apostrofem ', a tłumaczenie nie.")]
    [InlineData(
        "'You did well.'",
        "'#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]}",
        @"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q.")]
    [InlineData("You did well.", "Dobrze #-1:{zrobiłeś[D]|zrobiłaś[U]}", LastSign + "brak znaku.")]
    public void Check_WhenEveryVersionHasTheSlip_NamesNoVersion(string sourceText, string translatedText, string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Hello, " + Token + ". You did well.", "Witaj, #2:" + Token + ". Dobrze #2:{zrobiłeś.[m]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]}")]
    public void Check_WhenTheOnlyVersionHasAMark_ReadsAnEmptySecondVersion(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(LastSign + "brak znaku. Dotyczy 2. wersji wyboru.");
    }

    [Theory]
    [InlineData("Take it#-1:{ all.[D]}", "Weź#-1:{ wszystko.[D]}")]
    [InlineData("#-1:{'[D]}Go.", "#-1:{'[D]}Idź.")]
    [InlineData("Go.#-1:{" + Br + "Now.[D]}", "Idź.#-1:{" + Br + "Teraz.[D]}")]
    public void Check_WhenTheEnglishHasTheSameOneVersionWithAMark_FindsNoSlip(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("'#-1:{Dobrze zrobiłeś.'[D]|Dobrze zrobiłaś.[U]}", 2)]
    [InlineData("'#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.'[U]}", 1)]
    public void Check_WhenOneVersionLosesTheClosingQuote_NamesThatVersion(string translatedText, int version)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("'You did well.'", translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            @"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q." +
            $" Dotyczy {version}. wersji wyboru.");
    }

    [Fact]
    public void Check_WhenTwoVersionsHaveDifferentSlips_FindsBoth()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'You did well.'",
            "'#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś'[U]}");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            @"Tekst angielski kończy się apostrofem ', a tłumaczenie nie kończy się ani ', ani ”, ani \q. Dotyczy 1. wersji wyboru.",
            LastSign + "brak znaku. Dotyczy 2. wersji wyboru."
        ]);
    }

    [Theory]
    [InlineData(
        "Hello." + ParagraphBr + "You did well." + ParagraphBr + "Go.",
        "Witaj." + ParagraphBr + "#-1:{Zrobiłeś to dobrze.[D]|Zrobiłaś to dobrze[U]}" + ParagraphBr + "Idź.",
        "akapit 2 („Zrobiłaś to dobrze”): w angielskim kropka (.), w tłumaczeniu brak znaku. Dotyczy 2. wersji wyboru.")]
    [InlineData(
        "Hello." + ParagraphBr + "You won." + ParagraphBr + "You left." + ParagraphBr + "Go.",
        "Witaj." + ParagraphBr + "#-1:{Wygrałeś.[D]|Wygrałaś[U]}" + ParagraphBr + "#-1:{Wyszedłeś[D]|Wyszłaś.[U]}" + ParagraphBr + "Idź.",
        "akapit 3 („Wyszedłeś”): w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData(
        "Hello." + ParagraphBr + "You won." + ParagraphBr + "Go.",
        "Witaj." + ParagraphBr + "#-1:{Wygrałeś[D]|Wygrałaś[U]}" + ParagraphBr + "Idź.",
        "akapit 2 („Wygrałeś”): w angielskim kropka (.), w tłumaczeniu brak znaku.")]
    [InlineData(
        "Hello." + ParagraphBr + "Go." + ParagraphBr + "Bye.",
        "Cześć." + ParagraphBr + "{{keepspaces}}Idź!" + ParagraphBr + "Pa.",
        "akapit 2 („{{keepspaces}}Idź!”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!).")]
    [InlineData(
        "Hello." + ParagraphBr + "You won." + ParagraphBr + "Go.",
        "Witaj." + ParagraphBr + "#-1:{Tak[D]|#-1:{on[D]|ona[U]}}" + ParagraphBr + "Idź.",
        "akapit 2 („#-1:{Tak[D]|#-1:{on[”): w angielskim kropka (.), w tłumaczeniu brak znaku (na końcu jest }).")]
    public void Check_WhenAVersionEndsAMiddleParagraphWithAnotherSign_QuotesTheFirstSuchVersion(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.ParagraphFinalSign);
        slip.Message.ShouldBe(ParagraphSign + expected);
    }

    [Theory]
    [InlineData(
        "'A." + ParagraphBr + "'B." + ParagraphBr + "'C.'",
        "'A." + ParagraphBr + "#-1:{'Ba.[D]|Bb.[U]}" + ParagraphBr + "'C.'",
        "Akapit angielski zaczyna się apostrofem ', a w tłumaczeniu nie: akapit 2 („Bb.”). Dotyczy 2. wersji wyboru.")]
    [InlineData(
        "'A." + ParagraphBr + "'B.'" + ParagraphBr + "C.",
        "'A." + ParagraphBr + "'#-1:{Ba.'[D]|Bb.[U]}" + ParagraphBr + "C.",
        @"Akapit angielski kończy się apostrofem ', a w tłumaczeniu nie kończy się ani ', ani ”, ani \q: akapit 2 („'Bb.”). Dotyczy 2. wersji wyboru.")]
    [InlineData(
        "'A." + ParagraphBr + "'B." + ParagraphBr + "'C.'",
        "'A." + ParagraphBr + "'#-1:{Ba.[D]|Bb.'[U]}" + ParagraphBr + "'C.'",
        "Akapit tłumaczenia kończy się apostrofem ', a w angielskim nie: akapit 2 („'Bb.'”). Dotyczy 2. wersji wyboru.")]
    public void Check_WhenTheSecondVersionLosesOrGainsAnApostropheInAParagraph_QuotesThatVersion(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(expected);
    }

    [Fact]
    public void Check_WhenTwoVersionsHaveDifferentParagraphSlips_ListsThemInCheckOrder()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'A." + ParagraphBr + "'B." + ParagraphBr + "'C.'",
            "'A." + ParagraphBr + "#-1:{'B[D]|Ba.[U]}" + ParagraphBr + "'C.'");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "Akapit angielski zaczyna się apostrofem ', a w tłumaczeniu nie: akapit 2 („Ba.”). Dotyczy 2. wersji wyboru.",
            ParagraphSign + "akapit 2 („'B”): w angielskim kropka (.), w tłumaczeniu brak znaku. Dotyczy 1. wersji wyboru."
        ]);
    }

    [Fact]
    public void Check_WhenTheSecondVersionClosesOneParagraphTooMuchAndAnotherTooLittle_GivesBothLines()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "A." + ParagraphBr + "'B.'" + ParagraphBr + "C" + ParagraphBr + "D",
            "#-1:{A.[D]|A.'[U]}" + ParagraphBr + "#-1:{'B.'[D]|'Ba.[U]}" + ParagraphBr + "C" + ParagraphBr + "D");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "Akapit tłumaczenia kończy się apostrofem ', a w angielskim nie: akapit 1 („A.'”). Dotyczy 2. wersji wyboru.",
            @"Akapit angielski kończy się apostrofem ', a w tłumaczeniu nie kończy się ani ', ani ”, ani \q: akapit 2 („'Ba.”). Dotyczy 2. wersji wyboru."
        ]);
    }

    [Fact]
    public void Check_WhenTwoVersionsHaveTheSameKindOfSlip_GivesTheLineOfTheFirstOne()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "A." + ParagraphBr + "'B.'" + ParagraphBr + "C" + ParagraphBr + "D",
            "#-1:{A.'[D]|Aa.[U]}" + ParagraphBr + "#-1:{'B.'[D]|'Ba.[U]}" + ParagraphBr + "C" + ParagraphBr + "D");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Akapit tłumaczenia kończy się apostrofem ', a w angielskim nie: akapit 1 („A.'”).");
    }

    [Fact]
    public void Check_WhenASpaceStandsBeforeAChoiceAtTheStartOfAParagraph_QuotesItsFirstVersion()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "Hello." + ParagraphBr + "You did well.",
            "Cześć." + ParagraphBr + " #-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]}");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („Dobrze zrobiłeś.”).");
    }

    [Theory]
    [InlineData("Hello." + ParagraphBr + "Go." + ParagraphBr, "Cześć." + ParagraphBr + " Idź.")]
    [InlineData("Hello." + ParagraphBr + "Go.", "Cześć." + ParagraphBr + " Idź." + ParagraphBr)]
    public void Check_WhenOnlyOneTextEndsWithAParagraphBreak_StillFindsTheParagraphStartSpace(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.LineBreakCount, TranslationSlipKind.ParagraphStartSpace]);
    }

    [Theory]
    [InlineData("A" + Br + "B.", "#-1:{A" + Br + "b[D]|A" + Br + "c[U]}.")]
    [InlineData(
        "Hello." + ParagraphBr + "You did well.",
        "#-1:{Cześć." + ParagraphBr + "Dobrze zrobiłeś.[D]|Cześć." + ParagraphBr + "Dobrze zrobiłaś.[U]}")]
    public void Check_WhenEveryVersionHasTheLineBreak_CountsItOnce(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("#-1:{A" + Br + "b[D]|A b[U]}.", " Dotyczy 2. wersji wyboru.")]
    [InlineData("#-1:{A b[D]|A" + Br + "b[U]}.", " Dotyczy 1. wersji wyboru.")]
    [InlineData("#-1:{A b[D]|A" + Br + "b" + Br + "c[U]}.", "")]
    public void Check_WhenAVersionHasAnotherNumberOfLineBreaks_GivesTheCountsOfTheFirstSuchVersion(string translatedText, string versionNote)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("A" + Br + "B.", translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            @"Inna liczba \n niż w angielskim (0 zamiast 1). Liczą się dwa wpisane znaki \n, nie Enter." + versionNote);
    }

    [Fact]
    public void Check_WhenABreakInsideAChoiceIsFollowedByASpace_FindsTheParagraphStartSpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "Hello." + ParagraphBr + "You did well.",
            "#-1:{Cześć." + ParagraphBr + " Dobrze zrobiłeś.[D]|Cześć." + ParagraphBr + " Dobrze zrobiłaś.[U]}");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („Dobrze zrobiłeś.”).");
    }

    [Theory]
    [InlineData("#-1:{Cześć." + ParagraphBr + "  Dobrze zrobiłeś.[D]|Cześć." + ParagraphBr + "  Dobrze zrobiłaś.[U]}")]
    [InlineData("#-1:{Cześć." + ParagraphBr + "Dobrze zrobiłeś.[D]|Cześć." + ParagraphBr + "  Dobrze zrobiłaś.[U]}")]
    [InlineData("Cześć." + ParagraphBr + "#-1:{[D]}  Dobrze zrobione.")]
    public void Check_WhenTwoSpacesStandAtTheStartOfAParagraph_GivesOnlyTheDoubleSpaceLine(string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello." + ParagraphBr + "You did well.", translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.DoubleSpace]);
    }

    [Theory]
    [InlineData("Hello." + ParagraphBr + "You won.", "Cześć." + ParagraphBr + "#-1:{ Wygrałeś.[D]| Wygrałaś.[U]}", "Wygrałeś.")]
    [InlineData("Hello." + ParagraphBr + "#1:{the[!n]} #1:" + Token + " is here.", "Cześć." + ParagraphBr + " " + Token + " jest tutaj.", Token)]
    [InlineData("Hello." + ParagraphBr + "You did well.", "#-1:{Cześć." + ParagraphBr + "[D]|Witaj." + ParagraphBr + "[U]} Dobrze zrobione.", "Dobrze zrobione.")]
    public void Check_WhenEveryVersionStartsAParagraphWithASpace_FindsTheParagraphStartSpace(
        string sourceText,
        string translatedText,
        string quote)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe($"Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („{quote}”).");
    }

    [Theory]
    [InlineData("Idź#-1:{[D]} tam!", "Idź tam!")]
    [InlineData("#-1:{[D]}Idź tam!", "Idź tam!")]
    [InlineData("Idź.#-1:{[D]}" + Br + " tam!", "Idź.\\n tam!")]
    [InlineData("Plan#-1:{[D]} gotowy!", "Plan gotowy!")]
    public void Check_WhenAnEmptyVersionStandsInAParagraph_QuotesTheTextAroundItUnchanged(string paragraph, string quote)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "Hello." + ParagraphBr + "Go there." + ParagraphBr + "Bye.",
            "Cześć." + ParagraphBr + paragraph + ParagraphBr + "Pa.");

        slips.Single(slip => slip.Kind is TranslationSlipKind.ParagraphFinalSign).Message.ShouldBe(
            ParagraphSign + $"akapit 2 („{quote}”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!).");
    }

    [Theory]
    [InlineData("#-1:{Cześć." + ParagraphBr + " Dobrze zrobiłeś.[D]|Cześć. Dobrze zrobiłaś.[U]}", "Dobrze zrobiłeś.", 1)]
    [InlineData("#-1:{Cześć. Dobrze zrobiłeś.[D]|Cześć." + ParagraphBr + " Dobrze zrobiłaś.[U]}", "Dobrze zrobiłaś.", 2)]
    public void Check_WhenOnlyOneVersionHasTheBreakAndASpaceBehindIt_NamesAndQuotesThatVersion(
        string translatedText,
        string quote,
        int version)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Hello." + ParagraphBr + "You did well.", translatedText);

        slips.Where(slip => slip.Kind is TranslationSlipKind.ParagraphStartSpace).ShouldHaveSingleItem().Message.ShouldBe(
            $"Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („{quote}”). Dotyczy {version}. wersji wyboru.");
    }

    [Fact]
    public void Check_WhenTheBreakStandsInsideAChoiceOfTheEnglishOnly_FindsTheParagraphStartSpace()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "#-1:{Hello." + ParagraphBr + "He won.[D]|Hello." + ParagraphBr + "She won.[U]}",
            "Cześć." + ParagraphBr + " Wygrana.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Na początku akapitu jest spacja, a w angielskim nie ma: akapit 2 („Wygrana.”).");
    }

    [Fact]
    public void Check_WhenABreakStandsInsideAChoice_GivesAParagraphTheSameNumberInEveryLine()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "#-1:{A." + ParagraphBr + "B.[D]|C." + ParagraphBr + "D.}" + ParagraphBr + "E." + ParagraphBr + "F.",
            "#-1:{A." + ParagraphBr + "B.[D]|C." + ParagraphBr + "D.}" + ParagraphBr + " E!" + ParagraphBr + "F.");

        slips.Select(slip => slip.Message).ShouldBe(
        [
            "Na początku akapitu jest spacja, a w angielskim nie ma: akapit 3 („E!”).",
            ParagraphSign + "akapit 3 („E!”): w angielskim kropka (.), w tłumaczeniu wykrzyknik (!)."
        ]);
    }

    [Theory]
    [InlineData("...you came far, " + Token + ".", "#2:{...przebyłeś[m]|...przebyłaś[f]} długą drogę, #2:" + Token + ".")]
    [InlineData("Lord of Anfalas,as he was.", "#-1:{Pan Anfalas,jak[D]|Pani Anfalas,jak[U]} dawniej.")]
    [InlineData("...a #-1:{fine...day[D]|day[U]}.", "...a #-1:{miły...dzień[D]|dzień...tak[U]}.")]
    public void Check_WhenEveryVersionLacksTheSpaceTheEnglishLacks_CountsItOnce(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(
        "...you came far, " + Token + ".",
        "#2:{...przebyłeś[m]|...przebyłaś[f]} drogę...długą, #2:" + Token + ".",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData(
        "...you came far, " + Token + ".",
        "#2:{...przebyłeś[m]|...przebyłaś...tak[f]} długą drogę, #2:" + Token + ".",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData(
        "...you came far, " + Token + ".",
        "#2:{...przebyłeś...tak[m]|...przebyłaś[f]} długą drogę, #2:" + Token + ".",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData(
        "...you came far.",
        "#-1:{...przebyłeś[D]|...przebyłaś[U]} drogę...długą i #-1:{wygrałeś[D]|wygrałaś[U]}.",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData(
        "...a #-1:{fine...day[D]|day[U]}.",
        "...a #-1:{miły...dzień[D]|dzień...tak[U]}...oto.",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (3 zamiast 2).")]
    [InlineData(
        "#-1:{...a[D]|...b[U]} c.",
        "#-1:{...a[D]|...b[U]}...c.",
        "Więcej miejsc bez spacji po wielokropku niż w angielskim (2 zamiast 1).")]
    [InlineData(
        "A.",
        "#-1:{a,b,c,d[D]|a,b,c,d[U]}.",
        "Brakuje spacji po przecinku (pierwsze 5 z 6): „#-1:{a,”, „#-1:{a,b,”, „#-1:{a,b,c,”, „#-1:{a,b,c,d[D]|a,”, „#-1:{a,b,c,d[D]|a,b,”.")]
    public void Check_WhenMoreSpacesAreMissingThanInEnglish_CountsAChoiceAsItsVersionWithTheMost(
        string sourceText,
        string translatedText,
        string expected)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        TranslationSlip slip = slips.ShouldHaveSingleItem();
        slip.Kind.ShouldBe(TranslationSlipKind.MissingSpace);
        slip.Message.ShouldBe(expected);
    }

    [Theory]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś[D].|Dobrze zrobiłaś[U].}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś[U].}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D ]|Dobrze zrobiłaś.[U ]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D ]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U ]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.D]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D|L]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U|L]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[[D]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U]]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D][O]|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D]|Dobrze zrobiłaś.[U][L]}")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D] tak|Dobrze zrobiłaś.[U]}")]
    [InlineData("You did well.", "#-1:{Dobrze.[D]|#-1:{zrobiłeś.[D]|zrobiłaś.[U]}}")]
    [InlineData("You did well.", "#-1:{Dobrze.[D]|#-1:{zrobiłeś.[D]|zrobiłaś.[U]} tak.}")]
    public void Check_WhenABracketIsNotAtTheEndOfItsVersionOrAChoiceIsNested_ReadsTheBraceAsTyped(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldHaveSingleItem().Message.ShouldBe(LastSign + "brak znaku (na końcu jest }).");
    }

    [Theory]
    [InlineData("#-1:{Go.[D]|Run.[U]}", "#-1:{Idź.[D]|Biegnij[U].}")]
    [InlineData("#-1:{Go.[D ]|Run.[U]}", "#-1:{Idź.[D]|Biegnij.[U]}")]
    [InlineData("#-1:{Go.[D]|Run.[U]}", "#-1:Idź.[D]|Biegnij.[U]}")]
    [InlineData("#-1:{Go.[D]|Run.[U]}", "#-1:{{Idź.[D]|Biegnij.[U]}")]
    [InlineData("#-1:{Go.[D]|Run.[U]}", "#-1:{{Idź.[D]|Biegnij.[U]}}")]
    [InlineData("#-1:{{Go.[D]|Run.[U]}}", "#-1:{Idź.[D]|Biegnij.[U]}")]
    [InlineData("#-1:{Go" + Br + "on[D]|Run" + Br + "on[U]}.", "#-1:{{Idź" + Br + "tam[D]|Biegnij" + Br + "tam[U]}}.")]
    [InlineData("#-1:{...a[D]|...b[U]} c.", "#-1:{{...a[D]|...b[U]}} c.")]
    [InlineData("#-1:{Go.[D]|Run.[U]}", "#-1:{Idź.[D]|Biegnij.[U]}}")]
    [InlineData("#-1:{Go" + Br + "on[D]|Run" + Br + "on[U]}.", "#-1:{Idź" + Br + "tam[D]|Biegnij" + Br + "tam[U].")]
    [InlineData("#-1:{'A" + Br + "b.'[U,D,L]|'C" + Br + "d.'[O]}", "#-1:{'A" + Br + "b.'[U, D, L]|'C" + Br + "d.'[O]}")]
    [InlineData("#-1:{...a[D]|...b[U]} c.", "#-1:{...a[D]|...b[U] e} c.")]
    [InlineData("#-1:{...a[D]|...b[U] e} c.", "#-1:{...a[D]|...b[U]} c.")]
    [InlineData("#-1:{A" + Br + "b[D]|A" + Br + "c[U]} #-1:{on[D]|ona[U]}.", "#-1:{A" + Br + "b[D]|A" + Br + "c[U]} #-1:{on[D]|ona[U}.")]
    public void Check_WhenAChoiceOfOneTextCannotBeRead_ComparesBothTextsAsTyped(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenTheEnglishChoiceCannotBeRead_CountsTheMissingSpacesOfThePolishAsTyped()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "#-1:{...a[D]|...b[U] e} c.",
            "#-1:{...a[D]|...b[U]}...c.");

        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "Więcej miejsc bez spacji po wielokropku niż w angielskim (3 zamiast 2).");
    }

    [Fact]
    public void Check_WhenALabelHasMoreDigitsThanAnyLabelMayHave_ReadsItAsPlainText()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(
            "'You did well.'",
            "#-123456789012345678901:{'Zrobiłeś[D]|'Zrobiłaś[U]} to dobrze.'");

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.OpeningApostrophe]);
    }

    [Theory]
    [InlineData("#-1:{A" + Br + "b[D]|A" + Br + "c[U]}.", "#-1:{A" + Br + "b[D]\n|A" + Br + "c[U]}.")]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[D]|A" + Br + "c[U]\r\n}.")]
    [InlineData("...a.", "#-1:{...a[D]\n|...b[U]}.")]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[U,\nD]|A" + Br + "c[L]}.")]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[D]|A" + Br + "c[U\r\n]}.")]
    public void Check_WhenAnEnterStandsInOrAfterTheMarkOfAVersion_FindsOnlyTheEnter(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.RealLineBreak]);
    }

    [Theory]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[D]\u200B|A" + Br + "c[U]}.")]
    [InlineData("#-1:{...a[D]|...b[U]}.", "#-1:{...a[D]|...b[U]\u200B}.")]
    [InlineData("...a.", "#-1:{...a[D]|...b[U]\u200B}.")]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[D\u200B]|A" + Br + "c[U]}.")]
    [InlineData("A" + Br + "b.", "#-1:{A" + Br + "b[D]|A" + Br + "c[\u200BU]}.")]
    [InlineData("You did well.", "#-1:{Dobrze zrobiłeś.[D\u200B]|Dobrze zrobiłaś.[U]}")]
    public void Check_WhenAnInvisibleCharacterStandsInOrAfterTheMarkOfAVersion_FindsOnlyThatCharacter(string sourceText, string translatedText)
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check(sourceText, translatedText);

        slips.Select(slip => slip.Kind).ShouldBe([TranslationSlipKind.InvisibleCharacter]);
    }

    [Fact]
    public void Check_WhenThePolishIsAsLongAsATranslationMayBe_StillReadsItsVersions()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Go.", LongTextWithAChoiceAtTheEnd(32_767));

        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_WhenThePolishIsTooLongToSave_ReadsItAsTyped()
    {
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Go.", LongTextWithAChoiceAtTheEnd(32_768));

        slips.ShouldHaveSingleItem().Message.ShouldBe(LastSign + "brak znaku (na końcu jest }).");
    }

    [Fact]
    public void Check_AVeryLongTextOfChoices_AllocatesLittle()
    {
        // A copy of the text for every version would take several times the memory of the text.
        string translatedText = string.Concat(Enumerable.Repeat("#-1:{a|b}", 110_000)) + ".";
        TranslationSlipChecker.Check("Warm-up.", "#-1:{Rozgrzewka}.");

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<TranslationSlip> slips = TranslationSlipChecker.Check("Go.", translatedText);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        slips.ShouldBeEmpty();
        allocated.ShouldBeLessThan(2 * 1024 * 1024);
    }

    private static string LongTextWithAChoiceAtTheEnd(int length)
    {
        const string choice = "#-1:{Tak.[D]|Nie.[U]}";
        return new string('a', length - choice.Length) + choice;
    }
}
