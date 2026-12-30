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
