using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using LotroKoniecDev.TranslationSystem.Primitives.Catalog.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Catalog;

public sealed class CompanionKindCountsTests
{
    [Theory]
    [InlineData(40, 38, 2)]
    [InlineData(40, 40, 0)]
    [InlineData(40, 0, 40)]
    [InlineData(0, 0, 0)]
    public void Create_ValidCounts_ShouldWorkOutTheDanglingSlots(int slots, int matchedSlots, int expectedDanglingSlots)
    {
        // Act
        CompanionKindCounts counts = CompanionKindCounts.Create(CatalogKind.Quest, entries: 5, slots, matchedSlots);

        // Assert
        counts.Kind.ShouldBe("Quest");
        counts.Entries.ShouldBe(5);
        counts.Slots.ShouldBe(slots);
        counts.MatchedSlots.ShouldBe(matchedSlots);
        counts.DanglingSlots.ShouldBe(expectedDanglingSlots);
    }

    [Theory]
    [InlineData(-1, 40, 38, "entries")]
    [InlineData(5, 40, -1, "matchedSlots")]
    [InlineData(5, 40, 41, "matchedSlots")]
    [InlineData(5, -1, 0, "matchedSlots")]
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
}
