using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogProgressViewTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 10, 0)]
    [InlineData(1, 1000, 1)]
    [InlineData(1, 200, 1)]
    [InlineData(1, 3, 33)]
    [InlineData(1, 8, 13)]
    [InlineData(242, 243, 99)]
    [InlineData(243, 243, 100)]
    public void ApprovedPercent_IsNeverZeroOrFullWhenTheEntryIsNot(int approved, int total, int expected)
    {
        CatalogProgressView view = CatalogProgressView.From(ProgressOf(approved, total));

        view.ApprovedPercent.ShouldBe(expected);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void HasTextsToTranslate_IsFalseOnlyWithATotalOfZero(int total, bool expected)
    {
        CatalogProgressView view = CatalogProgressView.From(ProgressOf(approved: 0, total));

        view.HasTextsToTranslate.ShouldBe(expected);
    }

    [Fact]
    public void From_CountsOfManyEntries_FollowsTheSameRule()
    {
        CatalogProgressView.From(approved: 1, totalSlots: 4_100).ShouldBe(CatalogProgressView.From(ProgressOf(1, 4_100)));
        CatalogProgressView.From(approved: 0, totalSlots: 0).HasTextsToTranslate.ShouldBeFalse();
    }

    [Fact]
    public void From_WithNoProgress_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogProgressView.From(null!)).ParamName.ShouldBe("progress");
    }

    private static CatalogEntryProgressResponse ProgressOf(int approved, int total) =>
        new(total, approved, Draft: 0, NeedsReview: 0, Untranslated: total - approved, MissingSlots: 0);
}
