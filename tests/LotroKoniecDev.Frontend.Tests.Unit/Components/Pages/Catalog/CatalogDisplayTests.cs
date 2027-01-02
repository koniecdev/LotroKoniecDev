using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogDisplayTests
{
    [Theory]
    [InlineData("Quest", "Zadania")]
    [InlineData("Deed", "Czyny")]
    [InlineData("deed", "Czyny")]
    [InlineData("Item", "Przedmioty")]
    [InlineData("NewerKind", "NewerKind")]
    public void KindLabel_ShowsAnUnknownKindAsItIs(string kind, string expected)
    {
        CatalogKindDisplay.Label(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", "Zadanie")]
    [InlineData("Deed", "Czyn")]
    [InlineData("deed", "Czyn")]
    [InlineData("Item", "Przedmiot")]
    [InlineData("NewerKind", "NewerKind")]
    public void KindSingularLabel_ShowsAnUnknownKindAsItIs(string kind, string expected)
    {
        CatalogKindDisplay.SingularLabel(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", "zadania")]
    [InlineData("Deed", "czynu")]
    [InlineData("deed", "czynu")]
    [InlineData("Item", "przedmiotu")]
    [InlineData("NewerKind", "wpisu")]
    public void KindGenitive_CallsAnUnknownKindAnEntry(string kind, string expected)
    {
        CatalogKindDisplay.Genitive(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", "Wszystkie zadania")]
    [InlineData("Deed", "Wszystkie czyny")]
    [InlineData("Item", "Wszystkie przedmioty")]
    public void KindWholeListLabel_NamesTheKind(string kind, string expected)
    {
        CatalogKindDisplay.WholeListLabel(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData(CatalogCategoryGroup.Zones, "Krainy")]
    [InlineData(CatalogCategoryGroup.Story, "Fabuła")]
    [InlineData(CatalogCategoryGroup.Instances, "Instancje i rajdy")]
    [InlineData(CatalogCategoryGroup.Missions, "Misje i potyczki")]
    [InlineData(CatalogCategoryGroup.ClassesAndRaces, "Klasy i rasy")]
    [InlineData(CatalogCategoryGroup.Factions, "Frakcje")]
    [InlineData(CatalogCategoryGroup.Crafting, "Rzemiosło")]
    [InlineData(CatalogCategoryGroup.Festivals, "Festyny")]
    [InlineData(CatalogCategoryGroup.PvP, "PvP")]
    [InlineData(CatalogCategoryGroup.Other, "Pozostałe")]
    public void GroupLabel_HasAPolishNameForEveryGroup(CatalogCategoryGroup group, string expected)
    {
        CatalogGroupDisplay.Label(group).ShouldBe(expected);
    }

    [Theory]
    [InlineData(CatalogLevelRange.UpTo50, "Poziom 1–50", "Eriador")]
    [InlineData(CatalogLevelRange.UpTo65, "Poziom 51–65", "Moria, Lothlórien, Mirkwood")]
    [InlineData(CatalogLevelRange.UpTo95, "Poziom 66–95", "Dunland, Rohan")]
    [InlineData(CatalogLevelRange.UpTo105, "Poziom 96–105", "Gondor")]
    [InlineData(CatalogLevelRange.UpTo129, "Poziom 106–129", "Mordor, Dale, Vales of Anduin")]
    [InlineData(CatalogLevelRange.UpTo139, "Poziom 130–139", "Elderslade, Gundabad")]
    [InlineData(CatalogLevelRange.From140, "Od poziomu 140", "King's Gondor, Umbar, Harad, Draugardh")]
    [InlineData(null, "Bez poziomu", null)]
    public void RangeLabel_HasAPolishNameAndTheLandsForEveryRange(CatalogLevelRange? range, string expected, string? lands)
    {
        CatalogGroupDisplay.Label(range).ShouldBe(expected);
        CatalogGroupDisplay.Lands(range).ShouldBe(lands);
    }

    /// <summary>A group or a range that joins the enum gets its row above.</summary>
    [Fact]
    public void GroupAndRangeLabels_LeaveNoValueWithItsCodeName()
    {
        Enum.GetValues<CatalogCategoryGroup>().Where(group => group is not CatalogCategoryGroup.PvP)
            .ShouldAllBe(group => CatalogGroupDisplay.Label(group) != group.ToString());
        Enum.GetValues<CatalogLevelRange>()
            .ShouldAllBe(range => CatalogGroupDisplay.Label(range) != range.ToString() && CatalogGroupDisplay.Lands(range) != null);
    }

    /// <summary>
    /// Blazor's script looks for the id as it stands in the address, where a letter that is not ASCII is encoded.
    /// </summary>
    [Fact]
    public void ElementIds_OfEveryGroupAndRange_AreDifferentAndSafeInAnAddress()
    {
        string[] ids =
        [
            .. Enum.GetValues<CatalogCategoryGroup>().Select(CatalogGroupDisplay.ElementId),
            .. Enum.GetValues<CatalogLevelRange>().Select(range => CatalogGroupDisplay.ElementId(range)),
            CatalogGroupDisplay.ElementId(range: null)
        ];

        ids.ShouldBeUnique();
        ids.ShouldAllBe(id => id == Uri.EscapeDataString(id));
    }

    [Theory]
    [InlineData(43, 50, "poziom 43–50")]
    [InlineData(85, 85, "poziom 85")]
    [InlineData(null, null, null)]
    public void Levels_OfARow_ShowOneNumberWhenBothAreTheSame(int? lowest, int? highest, string? expected)
    {
        CatalogGroupDisplay.Levels(new CatalogCategoryRowResponse("Angmar", null, lowest, highest, [], [])).ShouldBe(expected);
    }

    [Fact]
    public void Levels_OfNoRow_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogGroupDisplay.Levels(null!)).ParamName.ShouldBe("row");
    }

    [Fact]
    public void EntryTitle_PutsTheKindBeforeTheName()
    {
        CatalogKindDisplay.EntryTitle("Quest", "The Bird and Baby").ShouldBe("Zadanie: The Bird and Baby");
    }

    [Theory]
    [InlineData("ObjectiveDialog", 1, "Krok 1: Dialog")]
    [InlineData("ObjectiveProgress", null, "Komunikat o postępie")]
    [InlineData("Other", null, "Inny tekst")]
    public void PlaceLabel_NamesTheStepOnlyWhenTheTextHasOne(string role, int? step, string expected)
    {
        CatalogTextRoleDisplay.PlaceLabel(role, step).ShouldBe(expected);
    }

    /// <summary>
    /// Every role the import writes for a quest, a deed or an item, the API's own <c>Other</c>, and one we do not know.
    /// </summary>
    [Theory]
    [InlineData("Name", "Nazwa")]
    [InlineData("Description", "Opis")]
    [InlineData("Bestowal", "Przyjęcie zadania")]
    [InlineData("Objective", "Cel")]
    [InlineData("ObjectiveDialog", "Dialog")]
    [InlineData("ObjectiveProgress", "Komunikat o postępie")]
    [InlineData("Billboard", "Krótki napis")]
    [InlineData("EndDialog", "Kwestia przy wyjściu z instancji")]
    [InlineData("CompletionComment", "Komentarz po ukończeniu zadania")]
    [InlineData("LoreInfo", "Tekst fabularny")]
    [InlineData("Other", "Inny tekst")]
    [InlineData("FoundName", "Nazwa")]
    [InlineData("description", "Opis")]
    [InlineData("pluralName", "Liczba mnoga")]
    [InlineData("descriptionOverride", "Opis statystyki")]
    [InlineData("label", "Opis efektu")]
    [InlineData("Tooltip", "Tooltip")]
    public void TextRoleLabel_ShowsAnUnknownRoleAsItIs(string role, string expected)
    {
        CatalogTextRoleDisplay.Label(role).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(150, "150")]
    [InlineData(-1, "poziom postaci")]
    [InlineData(-2, "poziom potyczki")]
    [InlineData(-3, "—")]
    public void LevelText_NeverShowsACodeAsANumber(int? level, string expected)
    {
        CatalogLevelDisplay.Text(level).ShouldBe(expected);
    }
}
