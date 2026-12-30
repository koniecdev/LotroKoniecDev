using LotroKoniecDev.Frontend.Components.Pages.Catalog;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogDisplayTests
{
    [Theory]
    [InlineData("Quest", "Zadania")]
    [InlineData("Deed", "Czyny")]
    [InlineData("deed", "Czyny")]
    [InlineData("Item", "Item")]
    public void KindLabel_ShowsAnUnknownKindAsItIs(string kind, string expected)
    {
        CatalogKindDisplay.Label(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", "Zadanie")]
    [InlineData("Deed", "Czyn")]
    [InlineData("deed", "Czyn")]
    [InlineData("Item", "Item")]
    public void KindSingularLabel_ShowsAnUnknownKindAsItIs(string kind, string expected)
    {
        CatalogKindDisplay.SingularLabel(kind).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", "zadania")]
    [InlineData("Deed", "czynu")]
    [InlineData("deed", "czynu")]
    [InlineData("Item", "wpisu")]
    public void KindGenitive_CallsAnUnknownKindAnEntry(string kind, string expected)
    {
        CatalogKindDisplay.Genitive(kind).ShouldBe(expected);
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

    /// <summary>Every role the import writes for a quest or a deed, the API's own <c>Other</c>, and one we do not know.</summary>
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
