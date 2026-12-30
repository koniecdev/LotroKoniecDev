using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Contracts;

public sealed class ListCatalogCategoriesRequestTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ToQueryParameters_WithABlankKind_ShouldWriteNothing(string? blank)
        => new ListCatalogCategoriesRequest(blank).ToQueryParameters().ShouldBeEmpty();
}
