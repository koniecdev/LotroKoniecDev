using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CompanionDatasetAggregate;

public sealed class CompanionKindCountsTests
{
    [Theory]
    [InlineData(5, 40, 38, 2)]
    [InlineData(5, 40, 40, 0)]
    [InlineData(5, 40, 0, 40)]
    [InlineData(5, 5, 5, 0)]
    public void Create_ValidCounts_ShouldWorkOutTheDanglingSlots(
        int entries, int slots, int matchedSlots, int expectedDanglingSlots)
    {
        // Act
        CompanionKindCounts counts = CompanionKindCounts.Create(CatalogKind.Quest, entries, slots, matchedSlots);

        // Assert
        counts.Kind.ShouldBe(CatalogKind.Quest);
        counts.Entries.ShouldBe(entries);
        counts.Slots.ShouldBe(slots);
        counts.MatchedSlots.ShouldBe(matchedSlots);
        counts.DanglingSlots.ShouldBe(expectedDanglingSlots);
    }

    [Theory]
    [InlineData(-1, 40, 38, "entries")]
    [InlineData(0, 0, 0, "entries")]
    [InlineData(5, 0, 0, "slots")]
    [InlineData(5, 4, 4, "slots")]
    [InlineData(5, 40, -1, "matchedSlots")]
    [InlineData(5, 40, 41, "matchedSlots")]
    [InlineData(5, -1, 0, "slots")]
    public void Create_ImpossibleCounts_ShouldThrow(int entries, int slots, int matchedSlots, string expectedParameter)
    {
        // Act
        Action create = () => CompanionKindCounts.Create(CatalogKind.Quest, entries, slots, matchedSlots);

        // Assert
        create.ShouldThrow<ArgumentOutOfRangeException>().ParamName.ShouldBe(expectedParameter);
    }

    [Theory]
    [InlineData(CatalogKind.Unset)]
    [InlineData((CatalogKind)999)]
    public void Create_KindNotInTheList_ShouldThrow(CatalogKind kind)
    {
        // Act
        Action create = () => CompanionKindCounts.Create(kind, entries: 5, slots: 40, matchedSlots: 38);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("kind");
    }

    [Fact]
    public void Equality_SameCounts_ShouldBeEqual()
    {
        // Act
        CompanionKindCounts first = CompanionKindCounts.Create(CatalogKind.Quest, 5, 40, 38);
        CompanionKindCounts same = CompanionKindCounts.Create(CatalogKind.Quest, 5, 40, 38);

        // Assert
        first.ShouldBe(same);
    }

    [Theory]
    [InlineData(CatalogKind.Deed, 5, 40, 38)]
    [InlineData(CatalogKind.Quest, 6, 40, 38)]
    [InlineData(CatalogKind.Quest, 5, 41, 38)]
    [InlineData(CatalogKind.Quest, 5, 40, 37)]
    public void Equality_AnyOtherValue_ShouldNotBeEqual(CatalogKind kind, int entries, int slots, int matchedSlots)
    {
        // Act
        CompanionKindCounts first = CompanionKindCounts.Create(CatalogKind.Quest, 5, 40, 38);
        CompanionKindCounts other = CompanionKindCounts.Create(kind, entries, slots, matchedSlots);

        // Assert
        first.ShouldNotBe(other);
    }
}
