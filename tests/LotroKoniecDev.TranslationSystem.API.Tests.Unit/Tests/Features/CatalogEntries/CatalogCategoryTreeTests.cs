using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CatalogCategoryTreeTests
{
    private const string Quest = CatalogCategoriesOfUpdate503.Quest;
    private const string Deed = CatalogCategoriesOfUpdate503.Deed;

    private static readonly IReadOnlyDictionary<(string Kind, string Category), CatalogEntryCounts> NothingCounted =
        new Dictionary<(string Kind, string Category), CatalogEntryCounts>();

    [Fact]
    public void Of_Update503_ShouldPutEveryCategoryInExactlyOnePlace()
    {
        // Act
        IReadOnlyList<CatalogCategoryGroupResponse> groups = TreeOfUpdate503();

        // Assert: a zone names its category in its parts, or it has only the one of its own name.
        groups.Select(group => group.Group).ShouldBe(Enum.GetValues<CatalogCategoryGroup>());
        groups.SelectMany(group => group.Rows).Sum(row => row.Kinds.Sum(numbers => numbers.Entries)).ShouldBe(15_489 + 5_535);
        groups
            .Where(group => group.Group is not CatalogCategoryGroup.Zones)
            .SelectMany(group => group.Rows.SelectMany(row => row.Kinds).Select(numbers => $"{group.Group} {numbers.Kind} {numbers.Category}"))
            .Order()
            .ShouldBe(CatalogCategoriesOfUpdate503.Rows
                .Where(row => row.Zone is null)
                .Select(row => $"{row.Group} {row.Kind} {row.Category}")
                .Order());
        ZonesOf(groups)
            .SelectMany(zone => zone.Parts.Count > 0
                ? zone.Parts.SelectMany(part => part.Kinds).Select(numbers => $"{zone.Name} {numbers.Kind} {numbers.Category}")
                : zone.Kinds.Select(numbers => $"{zone.Name} {numbers.Kind} (its own name)"))
            .Count()
            .ShouldBe(CatalogCategoriesOfUpdate503.Rows.Count(row => row.Zone is not null));
    }

    [Fact]
    public void Of_Update503_ShouldPutEveryZoneInTheRangeOfTheTicket()
    {
        // Arrange
        IEnumerable<string> expected = CatalogCategoriesOfUpdate503.Rows
            .Where(row => row.Zone is not null)
            .Select(row => $"{row.Zone}: {row.Range}")
            .Distinct()
            .Order(StringComparer.Ordinal);

        // Act
        IReadOnlyList<CatalogCategoryRowResponse> zones = ZonesOf(TreeOfUpdate503());

        // Assert
        zones.Count.ShouldBe(86);
        zones.Select(zone => $"{zone.Name}: {zone.LevelRange}").Order(StringComparer.Ordinal).ShouldBe(expected);
        zones.Select(zone => zone.LevelRange).ShouldBeInOrder();
    }

    [Fact]
    public void Of_Update503_ShouldOrderTheZonesOfARangeByTheirMedianLevel()
    {
        // Act
        string[] names = [.. ZonesOf(TreeOfUpdate503()).Select(zone => zone.Name)];

        // Assert: Ered Luin and Shire both have the median 9, so their names decide. A zone with only deeds is last.
        names.Take(4).ShouldBe(["Ered Luin", "Shire", "Swanfleet", "Bree-land"]);
        names.Take(17).Last().ShouldBe("Swanfleet & Cardolan");
        names.Take(names.IndexOf("Moria")).Count().ShouldBe(17);
    }

    [Fact]
    public void Of_Update503_ShouldGiveAngmarOneRowWithItsQuestsAndItsDeeds()
    {
        // Act
        CatalogCategoryRowResponse angmar = ZonesOf(TreeOfUpdate503()).Single(zone => zone.Name == "Angmar");

        // Assert
        angmar.LevelRange.ShouldBe(CatalogLevelRange.UpTo50);
        (angmar.LowestLevel, angmar.HighestLevel).ShouldBe((43, 50));
        angmar.Kinds.Select(numbers => (numbers.Kind, numbers.Category, numbers.Entries))
            .ShouldBe([(Quest, null, 209), (Deed, null, 127)]);
        angmar.Parts.ShouldBeEmpty();
    }

    [Fact]
    public void Of_Update503_ShouldGiveMoriaItsPartsWithTheirCategories()
    {
        // Act
        CatalogCategoryRowResponse moria = ZonesOf(TreeOfUpdate503()).Single(zone => zone.Name == "Moria");

        // Assert
        (moria.LowestLevel, moria.HighestLevel).ShouldBe((52, 60));
        moria.Kinds.Select(numbers => (numbers.Kind, numbers.Category, numbers.Entries))
            .ShouldBe([(Quest, null, 438), (Deed, null, 65)]);
        moria.Parts.Count.ShouldBe(11);
        CatalogCategoryRowResponse itsOwnName = moria.Parts.Single(part => part.Name == "Moria");
        itsOwnName.Kinds.Select(numbers => (numbers.Kind, numbers.Category)).ShouldBe([(Quest, "Moria"), (Deed, "Moria")]);
        moria.Parts[0].Name.ShouldBe("The Great Delving");
        moria.Parts[0].LevelRange.ShouldBeNull();
        moria.Parts[0].Kinds.ShouldHaveSingleItem().Category.ShouldBe("Moria: The Great Delving");
    }

    [Fact]
    public void Of_Update503_ShouldPutTheBooksOfTheStoryInTheirOrder()
    {
        // Act
        string[] stories =
        [
            .. TreeOfUpdate503().Single(group => group.Group is CatalogCategoryGroup.Story).Rows.Select(row => row.Name)
        ];

        // Assert
        stories[0].ShouldBe("Epic - Vol. I, Prologue");
        stories.IndexOf("Epic - Vol. I, Book 10: The City of the Kings")
            .ShouldBe(stories.IndexOf("Epic - Vol. I, Book 9: The Shores of Evendim") + 1);
        stories.SkipWhile(name => name.StartsWith("Epic - ", StringComparison.Ordinal))
            .ShouldBeInOrder(SortDirection.Ascending, StringComparer.Ordinal);
    }

    [Fact]
    public void Of_CategoriesOfAZone_ShouldAddUpTheirProgress()
    {
        // Arrange
        CatalogCategoryCount[] counts =
        [
            new(Quest, "Newland: East", Level: 10, Entries: 2),
            new(Quest, "Newland: East", Level: 12, Entries: 3),
            new(Quest, "Newland: West", Level: 20, Entries: 1),
            new(Deed, "Newland", Level: 90, Entries: 4)
        ];
        Dictionary<(string Kind, string Category), CatalogEntryCounts> progress = new()
        {
            [(Quest, "Newland: East")] = new(Approved: 5, TotalSlots: 50),
            [(Quest, "Newland: West")] = new(Approved: 1, TotalSlots: 7),
            [(Deed, "Newland")] = new(Approved: 2, TotalSlots: 8),
            [(Quest, "A category that an import took away")] = new(Approved: 9, TotalSlots: 9)
        };

        // Act
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of(counts, progress)).ShouldHaveSingleItem();

        // Assert: the parts go by level, and the one with only deeds is last.
        zone.Kinds.ShouldBe(
        [
            new CatalogCategoryNumbersResponse(Quest, Category: null, Entries: 6, Approved: 6, TotalSlots: 57),
            new CatalogCategoryNumbersResponse(Deed, Category: null, Entries: 4, Approved: 2, TotalSlots: 8)
        ]);
        zone.Parts.Select(part => (part.Name, part.LowestLevel, part.HighestLevel, part.Kinds.Single().Approved))
            .ShouldBe([("East", 10, 12, 5), ("West", 20, 20, 1), ("Newland", 90, 90, 2)]);
    }

    [Fact]
    public void Of_CategoryNobodyCountedYet_ShouldHaveItsEntriesAndNoTexts()
    {
        // Act
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of([new(Quest, "Shire", 5, 7)], NothingCounted))
            .ShouldHaveSingleItem();

        // Assert
        zone.Kinds.ShouldBe([new CatalogCategoryNumbersResponse(Quest, Category: null, Entries: 7, Approved: 0, TotalSlots: 0)]);
    }

    [Fact]
    public void Of_ZoneWithOnlyDeeds_ShouldTakeTheirLevelsAndComeAfterTheZonesWithQuests()
    {
        // Act
        IReadOnlyList<CatalogCategoryRowResponse> zones = ZonesOf(CatalogCategoryTree.Of(
            [new(Deed, "Shire", 3, 7), new(Quest, "Angmar", 48, 1), new(Deed, "Angmar", 1, 9)], NothingCounted));

        // Assert
        zones.Select(zone => (zone.Name, zone.LowestLevel, zone.Kinds.Count)).ShouldBe([("Angmar", 48, 2), ("Shire", 3, 1)]);
    }

    [Fact]
    public void Of_ZoneWithNoLevel_ShouldStandAfterEveryRangeAndHaveNone()
    {
        // Act: -1 is a code of the game. The deeds of Angmar do not decide, because it has quests.
        IReadOnlyList<CatalogCategoryRowResponse> zones = ZonesOf(CatalogCategoryTree.Of(
            [new(Quest, "Angmar", -1, 2), new(Deed, "Angmar", 50, 2), new(Quest, "Shire", null, 1), new(Deed, "Newland: East", 160, 1)],
            NothingCounted));

        // Assert
        zones.Select(zone => (zone.Name, zone.LevelRange, zone.LowestLevel, zone.HighestLevel)).ShouldBe(
        [
            ("Newland", CatalogLevelRange.From140, 160, 160),
            ("Angmar", null, null, null),
            ("Shire", null, null, null)
        ]);
    }

    [Fact]
    public void Of_PartOnlyWithNoLevel_ShouldComeAfterThePartsWithALevel()
    {
        // Act
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of(
            [new(Quest, "Newland: A", null, 1), new(Quest, "Newland: B", 160, 1)], NothingCounted)).ShouldHaveSingleItem();

        // Assert
        zone.Parts.Select(part => part.Name).ShouldBe(["B", "A"]);
    }

    [Fact]
    public void Of_QuestsAndDeedsThatSpellAPartAnotherWay_ShouldJoinThemUnderTheSpellingOfTheQuests()
    {
        // Act
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of(
            [new(Deed, "The Khud Zagin", 150, 2), new(Quest, "Newland: Khûd Zagin", 150, 5)], NothingCounted)).ShouldHaveSingleItem();

        // Assert
        CatalogCategoryRowResponse part = zone.Parts.ShouldHaveSingleItem();
        part.Name.ShouldBe("Khûd Zagin");
        part.Kinds.Select(numbers => (numbers.Kind, numbers.Category))
            .ShouldBe([(Quest, "Newland: Khûd Zagin"), (Deed, "The Khud Zagin")]);
    }

    [Fact]
    public void Of_TwoCategoriesOfOneKindWithTheSameName_ShouldKeepBothSoNothingGetsLost()
    {
        // Act: an update can bring a new spelling while a few quests still carry the old one.
        CatalogCategoryRowResponse row = CatalogCategoryTree.Of(
            [new(Quest, "Tirith Rhaw", 100, 1), new(Quest, "Tírith Rhaw", 100, 3)], NothingCounted)
            .ShouldHaveSingleItem().Rows.ShouldHaveSingleItem();

        // Assert
        row.Kinds.Select(numbers => (numbers.Category, numbers.Entries)).ShouldBe([("Tirith Rhaw", 1), ("Tírith Rhaw", 3)]);
    }

    [Fact]
    public void Of_TwoSpellingsOfOneNameInAnyOrder_ShouldShowTheSameOneFirst()
    {
        // Act: the database gives its groups in no fixed order.
        CatalogCategoryRowResponse row = CatalogCategoryTree.Of(
            [new(Quest, "Tírith Rhaw", 100, 3), new(Quest, "Tirith Rhaw", 100, 1)], NothingCounted)
            .ShouldHaveSingleItem().Rows.ShouldHaveSingleItem();

        // Assert
        row.Name.ShouldBe("Tirith Rhaw");
        row.Kinds.Select(numbers => numbers.Category).ShouldBe(["Tirith Rhaw", "Tírith Rhaw"]);
    }

    [Fact]
    public void Of_ZonesWithTheSameMedian_ShouldGoByTheNameOfTheZoneAndNotOfItsCategory()
    {
        // Act: "Defending the Umbar-môkh" comes before "Draugardh Bounty", and its zone after it.
        IReadOnlyList<CatalogCategoryRowResponse> zones = ZonesOf(CatalogCategoryTree.Of(
            [new(Quest, "Defending the Umbar-môkh", 150, 1), new(Quest, "Draugardh Bounty", 150, 1)], NothingCounted));

        // Assert
        zones.Select(zone => zone.Name).ShouldBe(["Draugardh", "Umbar-môkh"]);
    }

    [Fact]
    public void Of_ANumberThatBothKindsHave_ShouldGiveEachKindARowOfItsOwn()
    {
        // Act: the same number is another category in each list of the game (INV-13.11).
        IReadOnlyList<CatalogCategoryRowResponse> rows = CatalogCategoryTree.Of(
            [new(Deed, "300", 90, 4), new(Quest, "300", 10, 12)], NothingCounted).ShouldHaveSingleItem().Rows;

        // Assert
        rows.Select(row => (row.Name, row.LowestLevel, row.Kinds.Single().Kind, row.Kinds.Single().Entries))
            .ShouldBe([("300", 10, Quest, 12), ("300", 90, Deed, 4)]);
    }

    [Fact]
    public void Of_AnEmptyCatalog_ShouldHaveNoGroups()
    {
        // Act
        IReadOnlyList<CatalogCategoryGroupResponse> groups = CatalogCategoryTree.Of([], NothingCounted);

        // Assert
        groups.ShouldBeEmpty();
    }

    [Fact]
    public void Of_PartWithOnlyDeedsOfALowerLevel_ShouldStillComeAfterThePartsWithQuests()
    {
        // Act
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of(
            [new(Deed, "Newland", 5, 1), new(Quest, "Newland: East", 10, 1)], NothingCounted)).ShouldHaveSingleItem();

        // Assert
        zone.Parts.Select(part => part.Name).ShouldBe(["East", "Newland"]);
    }

    [Fact]
    public void Of_PartsWithTheSameLevel_ShouldGoByTheNameOfThePart()
    {
        // Act: by the whole name of the category, "Newland" would come before "Newland: East".
        CatalogCategoryRowResponse zone = ZonesOf(CatalogCategoryTree.Of(
            [new(Quest, "Newland", 10, 1), new(Quest, "Newland: East", 10, 1)], NothingCounted)).ShouldHaveSingleItem();

        // Assert
        zone.Parts.Select(part => part.Name).ShouldBe(["East", "Newland"]);
    }

    [Fact]
    public void Of_NullCounts_ShouldThrow()
    {
        // Act
        Action build = () => CatalogCategoryTree.Of(null!, NothingCounted);

        // Assert
        build.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("counts");
    }

    [Fact]
    public void Of_NullProgress_ShouldThrow()
    {
        // Act
        Action build = () => CatalogCategoryTree.Of([], null!);

        // Assert
        build.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("progress");
    }

    private static IReadOnlyList<CatalogCategoryGroupResponse> TreeOfUpdate503() => CatalogCategoryTree.Of(
        [
            .. CatalogCategoriesOfUpdate503.Rows.SelectMany(row => row.Levels.Select(count =>
                new CatalogCategoryCount(row.Kind, row.Category, count.Level, count.Entries)))
        ],
        NothingCounted);

    private static IReadOnlyList<CatalogCategoryRowResponse> ZonesOf(IReadOnlyList<CatalogCategoryGroupResponse> groups) =>
        groups.Single(group => group.Group is CatalogCategoryGroup.Zones).Rows;
}
