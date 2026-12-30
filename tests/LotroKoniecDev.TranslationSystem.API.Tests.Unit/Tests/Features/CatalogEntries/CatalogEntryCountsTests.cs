using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CatalogEntryCountsTests
{
    [Theory]
    [InlineData(0, 0, new CatalogEntryProgressFilter[0])]
    [InlineData(0, 1, new[] { CatalogEntryProgressFilter.Untouched })]
    [InlineData(1, 3, new[] { CatalogEntryProgressFilter.InProgress })]
    [InlineData(2, 3, new[] { CatalogEntryProgressFilter.InProgress })]
    [InlineData(3, 3, new[] { CatalogEntryProgressFilter.Complete })]
    public void Matches_EveryFilter_ShouldKeepTheEntryInAtMostOne(
        int approved,
        int totalSlots,
        CatalogEntryProgressFilter[] expected)
    {
        // Arrange
        CatalogEntryCounts counts = new(approved, totalSlots);

        // Act
        IEnumerable<CatalogEntryProgressFilter> matching =
            Enum.GetValues<CatalogEntryProgressFilter>().Where(filter => counts.Matches(filter));

        // Assert
        matching.ShouldBe(expected);
        counts.Matches(progress: null).ShouldBeTrue();
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 4, 0)]
    [InlineData(1, 4, 0.25)]
    [InlineData(4, 4, 1)]
    public void ApprovedShare_ShouldBeTheApprovedPartOfTheTotal(int approved, int totalSlots, double expected)
    {
        // Act
        double share = new CatalogEntryCounts(approved, totalSlots).ApprovedShare;

        // Assert
        share.ShouldBe(expected);
    }
}
