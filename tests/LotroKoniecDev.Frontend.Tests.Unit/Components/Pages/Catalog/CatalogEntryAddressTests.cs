using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogEntryAddressTests
{
    [Theory]
    [InlineData("Quest", 1879048439, "/catalog/Quest/1879048439")]
    [InlineData("A kind/with? marks", 7, "/catalog/A%20kind%2Fwith%3F%20marks/7")]
    public void PageOf_KeepsTheKindInOneSegment(string kind, int did, string expected)
    {
        CatalogEntryAddress.PageOf(kind, did).ShouldBe(expected);
    }

    [Fact]
    public void PageWithApprovalResult_CarriesBothCounts()
    {
        CatalogEntryAddress.PageWithApprovalResult("Deed", 1879049233, approved: 143, skipped: 0)
            .ShouldBe("/catalog/Deed/1879049233?approved=143&skipped=0");
    }

    [Fact]
    public void EditorOf_CarriesTheKindAndTheDidOfTheEntry()
    {
        TranslationId textId = TranslationId.Create(Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301"));

        CatalogEntryAddress.EditorOf(textId, "Quest", 1879048195)
            .ShouldBe("/editor/3f2504e0-4f89-41d3-9a0c-0305e82c3301?entry=Quest%2F1879048195");
    }
}
