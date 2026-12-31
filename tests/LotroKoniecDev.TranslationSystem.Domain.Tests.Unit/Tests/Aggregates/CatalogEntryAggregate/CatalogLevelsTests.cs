using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogLevelsTests
{
    [Theory]
    [InlineData(1, CatalogLevelRange.UpTo50)]
    [InlineData(50, CatalogLevelRange.UpTo50)]
    [InlineData(51, CatalogLevelRange.UpTo65)]
    [InlineData(65, CatalogLevelRange.UpTo65)]
    [InlineData(66, CatalogLevelRange.UpTo95)]
    [InlineData(95, CatalogLevelRange.UpTo95)]
    [InlineData(96, CatalogLevelRange.UpTo105)]
    [InlineData(105, CatalogLevelRange.UpTo105)]
    [InlineData(106, CatalogLevelRange.UpTo129)]
    [InlineData(129, CatalogLevelRange.UpTo129)]
    [InlineData(130, CatalogLevelRange.UpTo139)]
    [InlineData(139, CatalogLevelRange.UpTo139)]
    [InlineData(140, CatalogLevelRange.From140)]
    [InlineData(160, CatalogLevelRange.From140)]
    public void Range_AtTheEdges_ShouldFollowTheMedian(int level, CatalogLevelRange expected)
    {
        // Act
        CatalogLevels? levels = CatalogLevels.Of([(level, 1)]);

        // Assert
        levels.ShouldNotBeNull();
        levels.Range.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Trollshaws", 35, 39)]
    [InlineData("Angmar", 43, 50)]
    [InlineData("Shire", 5, 11)]
    public void Of_QuestsOfAZone_ShouldLeaveOutTheFewFarFromTheRest(string zone, int lowest, int highest)
    {
        // Arrange
        IEnumerable<(int Level, int Entries)> quests = CatalogCategoriesOfUpdate503.Rows
            .Where(row => row.Kind == CatalogCategoriesOfUpdate503.Quest && row.Zone == zone)
            .SelectMany(row => row.Levels)
            .Select(count => (count.Level ?? 0, count.Entries));

        // Act
        CatalogLevels? levels = CatalogLevels.Of(quests);

        // Assert
        levels.ShouldNotBeNull();
        levels.Lowest.ShouldBe(lowest);
        levels.Highest.ShouldBe(highest);
    }

    [Fact]
    public void Of_TenEntries_ShouldTakeTheFirstTheFifthAndTheNinth()
    {
        // Act: the same answers as percentile_disc(0.1), (0.5) and (0.9). The counts come in no order.
        CatalogLevels? levels = CatalogLevels.Of([(9, 1), (10, 1), (1, 1), (5, 1), (6, 1), (2, 3), (7, 2)]);

        // Assert
        levels.ShouldBe(new CatalogLevels(Lowest: 1, Median: 5, Highest: 9));
    }

    [Fact]
    public void Of_ElevenEntries_ShouldRoundTheShareUp()
    {
        // Act: 1.1, 5.5 and 9.9 entries mean the second, the sixth and the tenth.
        CatalogLevels? levels = CatalogLevels.Of([.. Enumerable.Range(1, 11).Select(level => (level, 1))]);

        // Assert
        levels.ShouldBe(new CatalogLevels(Lowest: 2, Median: 6, Highest: 10));
    }

    [Fact]
    public void Of_LevelCodes_ShouldLeaveThemOut()
    {
        // Act
        CatalogLevels? levels = CatalogLevels.Of([(-2, 50), (-1, 50), (0, 50), (20, 1)]);

        // Assert
        levels.ShouldBe(new CatalogLevels(20, 20, 20));
    }

    [Fact]
    public void Of_OnlyLevelCodes_ShouldGiveNoLevels()
    {
        // Act
        CatalogLevels? levels = CatalogLevels.Of([(-1, 3), (0, 2)]);

        // Assert
        levels.ShouldBeNull();
    }

    [Fact]
    public void Of_Nothing_ShouldGiveNoLevels()
    {
        // Act
        CatalogLevels? levels = CatalogLevels.Of([]);

        // Assert
        levels.ShouldBeNull();
    }

    [Fact]
    public void Of_NullEntries_ShouldThrow()
    {
        // Act
        Action read = () => CatalogLevels.Of(null!);

        // Assert
        read.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("entriesByLevel");
    }
}
