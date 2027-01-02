using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogEntryAddressTests
{
    private const string TextGuid = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string SiteOrigin = "https://lotro-translator.pl";

    /// <summary>Every list option away from its default, in the order the list writes them.</summary>
    private const string ListState = "category=Shire&zone=Bree-land&search=Frodo%20%26%20Sam&progress=InProgress&sort=name%3Adesc&page=3&pageSize=25";

    private static readonly TranslationId TextId = TranslationId.Create(Guid.Parse(TextGuid));

    private static readonly CatalogEntryAddress FromAFilteredList = new(
        CatalogListQuery.From("Quest", "Shire", "Bree-land", "Frodo & Sam", "InProgress", "name:desc", "3", "25"),
        did: 1879048195);

    [Theory]
    [InlineData("Quest", 1879048439, "/catalog/Quest/1879048439")]
    [InlineData("A kind/with? marks", 7, "/catalog/A%20kind%2Fwith%3F%20marks/7")]
    public void ToPageRelativeUri_KeepsTheKindInOneSegment(string kind, int did, string expected)
    {
        CatalogEntryAddress.Of(kind, did).ToPageRelativeUri().ShouldBe(expected);
    }

    [Fact]
    public void ToPageRelativeUriWithApprovalResult_CarriesBothCounts()
    {
        CatalogEntryAddress.Of("Deed", 1879049233).ToPageRelativeUriWithApprovalResult(approved: 143, skipped: 0)
            .ShouldBe("/catalog/Deed/1879049233?approved=143&skipped=0");
    }

    [Fact]
    public void ToEditorRelativeUri_CarriesTheKindAndTheDidOfTheEntry()
    {
        CatalogEntryAddress.Of("Quest", 1879048195).ToEditorRelativeUri(TextId)
            .ShouldBe($"/editor/{TextGuid}?entry=Quest%2F1879048195");
    }

    [Fact]
    public void EveryAddress_CarriesTheStateOfTheCatalogList()
    {
        FromAFilteredList.ToPageRelativeUri().ShouldBe($"/catalog/Quest/1879048195?{ListState}");
        FromAFilteredList.ToEditorRelativeUri(TextId).ShouldBe($"/editor/{TextGuid}?entry=Quest%2F1879048195&{ListState}");
        FromAFilteredList.ToPageRelativeUriWithApprovalResult(2, 1)
            .ShouldBe($"/catalog/Quest/1879048195?{ListState}&approved=2&skipped=1");
        FromAFilteredList.ToCatalogRelativeUri().ShouldBe($"/catalog?kind=Quest&{ListState}");
    }

    /// <summary>Never the start page: the reader goes back to a list (#1974).</summary>
    [Theory]
    [InlineData("Quest")]
    [InlineData("Deed")]
    public void ToCatalogRelativeUri_OfAnEntryAlone_OpensTheWholeListOfItsKind(string kind)
    {
        CatalogEntryAddress.Of(kind, 5).ToCatalogRelativeUri().ShouldBe($"/catalog?kind={kind}");
    }

    [Fact]
    public void ToEditorRelativeUri_WithAPlace_LeavesItOut()
    {
        IEditorOrigin origin = CatalogEntryAddress.Of("Quest", 5);

        origin.ToEditorRelativeUri(TextId, place: "azoxOjI").ShouldBe($"/editor/{TextGuid}?entry=Quest%2F5");
    }

    [Theory]
    [InlineData(true, "saved")]
    [InlineData(false, "unchanged")]
    public void ToBackRelativeUriAfterTheLast_SaysWhetherThePressSaved(bool saved, string expected)
    {
        FromAFilteredList.ToBackRelativeUriAfterTheLast(saved)
            .ShouldBe($"/catalog/Quest/1879048195?{ListState}&lastText={expected}");
    }

    [Fact]
    public void FromEditorUri_ReadsBackTheEntryAndTheListTheEditorAddressCarries()
    {
        string editorUri = SiteOrigin + FromAFilteredList.ToEditorRelativeUri(TextId);

        CatalogEntryAddress.FromEditorUri(editorUri).ShouldBe(FromAFilteredList);
    }

    [Theory]
    [InlineData("quest%2F5", "Quest")]
    [InlineData("item/5", "Item")]
    [InlineData("NewerKind/5", "NewerKind")]
    [InlineData("Quest5/5", "Quest5")]
    public void FromEditorUri_AKindInAnyCase_IsWellFormed(string entry, string expectedKind)
    {
        CatalogEntryAddress address = CatalogEntryAddress.FromEditorUri($"/editor/{TextGuid}?entry={entry}").ShouldNotBeNull();

        address.Kind.ShouldBe(expectedKind);
        address.Did.ShouldBe(5);
    }

    /// <summary>
    /// An empty kind must not turn into a quest, and a browser would resolve <c>..</c> in a link into another
    /// address of the site.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("?entry=")]
    [InlineData("?entry=%20")]
    [InlineData("?entry=Quest")]
    [InlineData("?entry=/5")]
    [InlineData("?entry=%20/5")]
    [InlineData("?entry=./5")]
    [InlineData("?entry=../5")]
    [InlineData("?entry=..%2F5")]
    [InlineData("?entry=%5Cevil/5")]
    [InlineData("?entry=//evil.example/5")]
    [InlineData("?entry=Qu%C4%99st/5")]
    [InlineData("?entry=a/b/5")]
    [InlineData("?entry=Quest/")]
    [InlineData("?entry=Quest/abc")]
    [InlineData("?entry=Quest/-1")]
    [InlineData("?entry=Quest/%2B1")]
    [InlineData("?entry=Quest/%201")]
    [InlineData("?entry=Quest/99999999999")]
    [InlineData("?search=axe&page=2")]
    [InlineData("#?entry=Quest/5")]
    public void FromEditorUri_WithNoWellFormedEntry_IsNull(string query)
    {
        CatalogEntryAddress.FromEditorUri($"/editor/{TextGuid}{query}").ShouldBeNull();
    }

    [Theory]
    [InlineData("Quest", 5, true)]
    [InlineData("QUEST", 5, true)]
    [InlineData("Deed", 5, false)]
    [InlineData("Quest", 6, false)]
    public void Names_NeedsTheSameNumberAndTheSameKindInAnyCase(string kind, int did, bool expected)
    {
        CatalogEntryMembershipResponse membership = new(did, kind, "The Bird and Baby", "Name", ObjectiveIndex: null);

        CatalogEntryAddress.Of("Quest", 5).Names(membership).ShouldBe(expected);
    }

    [Fact]
    public void Names_WithNoMembership_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogEntryAddress.Of("Quest", 5).Names(null!))
            .ParamName.ShouldBe("membership");
    }

    [Fact]
    public void Constructor_WithNoList_Throws()
    {
        Should.Throw<ArgumentNullException>(() => new CatalogEntryAddress(null!, did: 5)).ParamName.ShouldBe("list");
    }
}
