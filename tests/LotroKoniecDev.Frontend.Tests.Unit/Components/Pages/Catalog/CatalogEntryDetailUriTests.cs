using LotroKoniecDev.Frontend.Components.Pages.Catalog;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogEntryDetailUriTests
{
    private const string CollectionHref = "https://tms.example/api/v1/catalog-entries";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void For_WithNoCollectionHref_Throws(string? collectionHref)
    {
        Should.Throw<ArgumentException>(() => CatalogEntryDetailUri.For(collectionHref!, "Quest", 7))
            .ParamName.ShouldBe("collectionHref");
    }

    [Fact]
    public void For_WithNoKind_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogEntryDetailUri.For(CollectionHref, null!, 7))
            .ParamName.ShouldBe("kind");
    }
}
