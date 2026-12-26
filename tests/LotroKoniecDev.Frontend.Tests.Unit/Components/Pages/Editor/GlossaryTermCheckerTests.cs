using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>
/// The forms are the ones of the load file <c>scripts/glossary/wiki-terms.json</c>, the agreed Polish first and
/// the other forms after a <c>|</c>. The rule and its known misses are in spec 0024.
/// </summary>
public sealed class GlossaryTermCheckerTests
{
    [Theory]
    [InlineData("Szeryf", "Porozmawiaj z Szeryfem Bunce'em.")]
    [InlineData("Pogranicznik", "obóz Pograniczników")]
    [InlineData("Pogranicznik", "Pogranicznicy czekają")]
    [InlineData("Krzepki Topór", "wódz Krzepkich Toporów")]
    [InlineData("Wierzchowiec Bojowy", "Zwinność Wierzchowca Bojowego")]
    [InlineData("Rynek Lalii", "na Rynku Lalii")]
    [InlineData("Gwardzista", "Gwardziści")]
    [InlineData("Srogoręki", "ród Srogorękich")]
    [InlineData("Brandywina", "przez rzekę Brandywinę")]
    [InlineData("Czarne Ostrze", "Czarnego Ostrza")]
    [InlineData("Wielki Gościniec Wschodni", "przy Wielkim Gościńcu Wschodnim")]
    [InlineData("Krawiec", "Krawcowa[f]")]
    [InlineData("Krawiec", "u krawca")]
    [InlineData("krebain", "krebainy z Fangornu")]
    [InlineData("Stróż", "Stróże")]
    [InlineData("Czyn", "Nowy Czyn")]
    [InlineData("Czyny", "Dziennik Czynów")]
    [InlineData("Zawód", "Zmień zawód na:")]
    [InlineData("Poczta", "Nowa Poczta")]
    [InlineData("Poczta", "na poczcie")]
    [InlineData("Zachodnia Bruzda", "w Zachodniej Bruździe")]
    [InlineData("Zielona Ścieżka", "przy Zielonej Ścieżce")]
    [InlineData("Mroczna Puszcza", "w Mrocznej Puszczy")]
    [InlineData("Łowca", "Trener Łowców")]
    [InlineData("Czarna Wieża", "w Czarnej Wieży")]
    [InlineData("Tytuł", "Tytułem")]
    [InlineData("Łowca", "Witaj!\\nŁowca czeka")]
    [InlineData("Palec", "bez palca")]
    [InlineData("Kupiec", "u kupca")]
    [InlineData("Zapał", "w zapale")]
    [InlineData("Wiek", "od wieków")]
    [InlineData("Kmieć", "ziemia kmieci")]
    [InlineData("Wąż", "przy Wa\u0328z\u0307u")]
    [InlineData("Dąb", "dwa dęby")]
    [InlineData("Hale Thorina", "do Hal Thorina")]
    [InlineData("Góry Szare", "z Gór Szarych")]
    [InlineData("Unik", "uni\u0328k")]
    [InlineData("Szeryf", "\u0328Szeryf")]
    public void Check_TheAgreedPolishInAnyCase_ShouldNotWarn(string forms, string polish)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Term", forms)], polish);

        // Assert
        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Licytator|Licytatorka", "Licytatorka[f]")]
    [InlineData("Kwatermistrz|Kwatermistrzyni", "Kwatermistrzyni[f]")]
    [InlineData("Gra Potworem|Gry Potworem|Grze Potworem|Grę Potworem", "Trener Gry Potworem")]
    [InlineData("Gra Potworem|Gry Potworem|Grze Potworem|Grę Potworem", "Dołącz do gry potworem")]
    [InlineData("Błędny Las|Błędnym Lesie", "w Błędnym Lesie")]
    [InlineData("Las Trollów|Lesie Trollów", "w Lesie Trollów")]
    [InlineData("Las Trollów|Lesie Trollów", "z Lasu Trollów")]
    [InlineData("Martwe Miasto|Martwym Mieście", "w Martwym Mieście")]
    [InlineData("Miasto na Jeziorze|Mieście na Jeziorze", "w Mieście na Jeziorze")]
    [InlineData("Żabia Łąka|Żabiej Łące", "w Żabiej Łące")]
    [InlineData("Srebrna Grota|Srebrnej Grocie", "w Srebrnej Grocie")]
    [InlineData("Moczarowy Fort|Moczarowym Forcie", "w Moczarowym Forcie")]
    [InlineData("Redukcja Obrażeń|Redukcja Obr.", "Zwiększenie Redukcji Obr. Taktycznych")]
    [InlineData("paski stanu|Pasek stanu", "Pasek stanu celu")]
    [InlineData("mistrzostwo|Biegłość Fizyczna", "Biegłość Fizyczna")]
    [InlineData("Czarne Doły|Dołów|Dołach", "zabierz go do Dołów")]
    [InlineData("Czarne Doły|Dołów|Dołach", "zgnijesz w Dołach")]
    [InlineData("skrót|skrócie", "umieść ją w skrócie")]
    public void Check_AnotherAgreedForm_ShouldNotWarn(string forms, string polish)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Term", forms)], polish);

        // Assert
        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Szeryf", "stróż prawa")]
    [InlineData("Pogranicznik", "Strażnicy Pogranicza")]
    [InlineData("krebain", "Kraban")]
    [InlineData("Uzdrawianie", "mikstury lecznicze")]
    [InlineData("Stróż", "Strażnik")]
    [InlineData("Stróż", "stragan")]
    [InlineData("Czyn", "czy to prawda")]
    [InlineData("Czyn", "Aktywność")]
    [InlineData("Zawód", "zawsze")]
    [InlineData("Zapał", "zapytaj")]
    [InlineData("skrót|skrócie", "skrzynia")]
    [InlineData("Mostowisko", "Trestlebridge")]
    [InlineData("Redukcja Obrażeń|Redukcja Obr.", "Redukcja Cienia")]
    [InlineData("mistrzostwo|Biegłość Fizyczna", "Zdobądź biegłość")]
    [InlineData("Czarne Doły|Dołów|Dołach", "Dolina Pogranicza")]
    [InlineData("Czarne Doły|Dołów|Dołach", "dołącz do nas")]
    [InlineData("Las", "lampa")]
    [InlineData("Wiek", "Witaj, wielki wojowniku")]
    [InlineData("Sieć", "siedem miesięcy")]
    [InlineData("Kmieć", "km")]
    [InlineData("Drużyna", "drużba pana młodego")]
    [InlineData("Kapitan", "kapiszon")]
    [InlineData("Księga 4", "Księga 5")]
    public void Check_OtherPolish_ShouldWarn(string forms, string polish)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Term", forms)], polish);

        // Assert
        slips.ShouldHaveSingleItem().Kind.ShouldBe(TranslationSlipKind.GlossaryTerm);
    }

    [Theory]
    [InlineData("Rękawice", "Rękawiczki")]
    [InlineData("Unik", "Unikanie")]
    [InlineData("Straż", "Strażnik")]
    [InlineData("Poczta", "początek")]
    public void Check_WrongPolishWithTheSameStem_PassesAsSpec0024Accepts(string forms, string polish)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Term", forms)], polish);

        // Assert
        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Czarne Doły|Dołów|Dołach", "wtrącić go w Doły")]
    public void Check_RightPolishWithAnotherStem_StopsAsSpec0024Accepts(string forms, string polish)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Term", forms)], polish);

        // Assert
        slips.ShouldHaveSingleItem();
    }

    [Fact]
    public void Check_AMissingTerm_ShouldNameTheTermAndItsPolish()
    {
        // Act
        IReadOnlyList<TranslationSlip> slips =
            GlossaryTermChecker.Check([Term("Shirriff", "Szeryf|Szeryfka")], "stróż prawa");

        // Assert: the other forms stay out of the line, because the glossary agrees on one Polish.
        slips.ShouldHaveSingleItem().Message.ShouldBe(
            "W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.");
    }

    [Fact]
    public void Check_TwoMissingTerms_ShouldGiveALineForEachInTheOrderOfTheText()
    {
        // Act
        IReadOnlyList<TranslationSlip> slips =
            GlossaryTermChecker.Check([Term("Warden", "Strażnik"), Term("Hunter", "Łowca")], "ktoś inny");

        // Assert
        slips.Count.ShouldBe(2);
        slips[0].Message.ShouldContain("„Warden”");
        slips[1].Message.ShouldContain("„Hunter”");
    }

    [Fact]
    public void Check_ATermWithTwoMeanings_ShouldAcceptEitherAndNameBothWhenNoneIsThere()
    {
        // Arrange
        GlossaryTermResponse[] meanings = [Term("Stout-axe", "Krzepki Topór"), Term("stout-axe", "mocny młot")];

        // Act & Assert
        GlossaryTermChecker.Check(meanings, "wódz Krzepkich Toporów").ShouldBeEmpty();
        GlossaryTermChecker.Check(meanings, "z mocnym młotem").ShouldBeEmpty();
        GlossaryTermChecker.Check(meanings, "siekiera").ShouldHaveSingleItem().Message.ShouldBe(
            "W angielskim jest termin „Stout-axe”, a w tłumaczeniu brakuje ustalonego „Krzepki Topór” albo „mocny młot”.");
    }

    [Fact]
    public void Check_ATermWithItsWarningOff_ShouldNotWarn()
    {
        // Act
        IReadOnlyList<TranslationSlip> slips =
            GlossaryTermChecker.Check([Term("Friend", "Znajomy", warns: false)], "mój przyjacielu");

        // Assert
        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_OneMeaningWithItsWarningOff_ShouldSilenceTheTerm()
    {
        // Act: nobody can tell which meaning the text has.
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check(
            [Term("Stock", "Pniaki"), Term("Stock", "zapas", warns: false)], "bydło");

        // Assert
        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("-")]
    [InlineData("…")]
    [InlineData(" ")]
    public void Check_AFormWithNoWord_ShouldNotCountAsPresent(string form)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips =
            GlossaryTermChecker.Check([Term("Shirriff", $"Szeryf|{form}")], "stróż prawa - i tyle…");

        // Assert
        slips.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Check_ABlankText_ShouldNotWarn(string polish)
    {
        // Act: the save refuses it on its own.
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Shirriff", "Szeryf")], polish);

        // Assert
        slips.ShouldBeEmpty();
    }

    [Fact]
    public void Check_NoTerms_ShouldNotWarn()
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([], "stróż prawa");

        // Assert
        slips.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Szeryf \ud83d", 0)]
    [InlineData("\udc00 stróż", 1)]
    [InlineData("🗡 Szeryf 🗡", 0)]
    [InlineData("Szeryf\uFFFE", 0)]
    [InlineData("wielki\uFFFESzeryf", 0)]
    [InlineData("\uFFFEstróż", 1)]
    public void Check_ACharacterThatCannotBeNormalized_ShouldNotThrow(string polish, int expectedSlips)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Shirriff", "Szeryf")], polish);

        // Assert
        slips.Count.ShouldBe(expectedSlips);
    }

    [Theory]
    [InlineData("Szeryf\uFFFE", "Szeryf czeka", 0)]
    [InlineData("Szeryf|\uFFFE", "stróż czeka", 1)]
    [InlineData("Szeryf|Stróż\uD83D", "stróż czeka", 0)]
    public void Check_AFormWithACharacterThatCannotBeNormalized_ShouldNotThrow(string forms, string polish, int expectedSlips)
    {
        // Act
        IReadOnlyList<TranslationSlip> slips = GlossaryTermChecker.Check([Term("Shirriff", forms)], polish);

        // Assert
        slips.Count.ShouldBe(expectedSlips);
    }

    /// <param name="forms">The agreed Polish, then the other forms, with a <c>|</c> between them.</param>
    private static GlossaryTermResponse Term(string englishTerm, string forms, bool warns = true)
    {
        string[] parts = forms.Split('|');

        return new GlossaryTermResponse(GlossaryEntryId.Create(), englishTerm, parts[0], Note: null, parts[1..], warns);
    }
}
