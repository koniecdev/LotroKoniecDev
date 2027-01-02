using System.Globalization;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CatalogCategoryNoticesTests
{
    private static readonly CatalogCategoryCount[] ShireBefore = [new("Quest", "Shire", 5, 1)];

    [Fact]
    public void Of_CategoriesNoRulePlaces_ShouldNameThemOncePerFileInOrder()
    {
        // Act
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Quest, "Shire", "New Thing", "A Thing", "New Thing"), Upload(CatalogKind.Deed, "A Thing")],
            ShireBefore);

        // Assert
        notices.Select(notice => (notice.Code, notice.File, notice.Count, notice.FirstDid)).ShouldBe(
        [
            ("CatalogImport.CategoryWithoutGroup", "quests.xml", null, null),
            ("CatalogImport.CategoryWithoutGroup", "deeds.xml", null, null)
        ]);
        notices[0].Details.ShouldBe(["A Thing", "New Thing"]);
        notices[0].Message.ShouldBe(
            "quests.xml: These categories have no group, so they stand in the last one: A Thing, New Thing.");
        notices[1].Details.ShouldBe(["A Thing"]);
    }

    [Theory]
    [InlineData("22")]
    [InlineData("Harvest Festival: The Haunted Burrow")]
    [InlineData("Special")]
    [InlineData("Shire: A New Part")]
    public void Of_CategoryThatNeedsNoLine_ShouldSayNothing(string category)
    {
        // Act: a number has a notice of its own, and "Special" stands in the last group on purpose.
        IReadOnlyList<CatalogImportWarning> notices =
            CatalogCategoryNotices.Of([Upload(CatalogKind.Quest, category)], ShireBefore);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_ZoneTheCatalogDidNotHave_ShouldNameItOnceForTheFirstFileThatBringsIt()
    {
        // Act
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [
                Upload(CatalogKind.Quest, "Shire", "Newland: East", "Newland: West"),
                Upload(CatalogKind.Deed, "Newland", "Angmar")
            ],
            ShireBefore);

        // Assert
        notices.Select(notice => (notice.Code, notice.File, notice.Count, notice.FirstDid)).ShouldBe(
            [("CatalogImport.NewZone", "quests.xml", null, null), ("CatalogImport.NewZone", "deeds.xml", null, null)]);
        notices[0].Details.ShouldBe(["Newland"]);
        notices[0].Message.ShouldBe("quests.xml: New zones in the catalog: Newland.");
        notices[1].Details.ShouldBe(["Angmar"]);
    }

    [Theory]
    [InlineData("Shire", "The Shire")]
    [InlineData("Lothlórien", "Lothlorien")]
    [InlineData("Southern Mirkwood", "Mirkwood")]
    public void Of_ZoneTheCatalogHadUnderAnotherSpelling_ShouldNotCallItNew(string before, string uploaded)
    {
        // Act
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Quest, uploaded)], [new CatalogCategoryCount("Deed", before, 5, 1)]);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_ItemsAlone_ShouldSayNothingAboutTheirClasses()
    {
        // Act: a class with no group, and one that reads like a zone.
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Item, "Quest Item", "Armour: Head")], ShireBefore);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_ItemsNextToQuests_ShouldNotChangeWhatItSaysAboutTheQuests()
    {
        // Act: with the classes of the items, "Armour" of the quests would be a zone and not a name with no group.
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Quest, "Shire", "Armour"), Upload(CatalogKind.Item, "Armour: Head", "Armour: Feet")],
            ShireBefore);

        // Assert
        CatalogImportWarning notice = notices.ShouldHaveSingleItem();
        (notice.Code, notice.File).ShouldBe(("CatalogImport.CategoryWithoutGroup", "quests.xml"));
        notice.Details.ShouldBe(["Armour"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Reputation")]
    public void Of_CatalogThatHadNoZone_ShouldNotListEveryZoneAsNew(string? categoryBefore)
    {
        // Act
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Quest, "Shire", "Angmar")],
            categoryBefore is null ? [] : [new CatalogCategoryCount("Quest", categoryBefore, null, 1)]);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_OnlyDeeds_ShouldPlaceThemByTheNamesOfTheQuestsWeKeep()
    {
        // Act: the quests are not in the zip, and only their names say that Dunland is a zone.
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Deed, "Dunland")], [new CatalogCategoryCount("Quest", "Dunland: Bonevales", 70, 1)]);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_NameThatOnlyTheReplacedQuestsHad_ShouldNotHelpToPlaceTheNewOnes()
    {
        // Act: the old quests are gone after the import, so nothing says any more that Dunland is a zone.
        IReadOnlyList<CatalogImportWarning> notices = CatalogCategoryNotices.Of(
            [Upload(CatalogKind.Quest, "Dunland")], [new CatalogCategoryCount("Quest", "Dunland: Bonevales", 70, 1)]);

        // Assert
        notices.ShouldHaveSingleItem().Details.ShouldBe(["Dunland"]);
    }

    [Fact]
    public void Of_EntriesWithNoCategory_ShouldSayNothing()
    {
        // Act
        IReadOnlyList<CatalogImportWarning> notices =
            CatalogCategoryNotices.Of([Upload(CatalogKind.Quest, [null])], ShireBefore);

        // Assert
        notices.ShouldBeEmpty();
    }

    [Fact]
    public void Of_NullUploads_ShouldThrow()
    {
        // Act
        Action read = () => CatalogCategoryNotices.Of(null!, ShireBefore);

        // Assert
        read.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("uploads");
    }

    [Fact]
    public void Of_NullCategoriesBefore_ShouldThrow()
    {
        // Act
        Action read = () => CatalogCategoryNotices.Of([Upload(CatalogKind.Quest, "Shire")], null!);

        // Assert
        read.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("before");
    }

    private static CompanionKindUpload Upload(CatalogKind kind, params string?[] categories) => new(
        kind,
        [.. categories.Select((category, index) => EntryOf(kind, index, category))],
        SlotCount: categories.Length);

    private static CatalogEntry EntryOf(CatalogKind kind, int index, string? category) => CatalogEntry.Create(
        CatalogEntryDid.Create(1879048192 + index).Value,
        kind,
        CatalogEntryName.Create(string.Create(CultureInfo.InvariantCulture, $"Entry {index}")).Value,
        category is null ? null : CatalogEntryCategory.Create(category).Value,
        level: null,
        [new CatalogText(CatalogTextRole.Create("Name").Value, null, FragmentKey.Create(620756992, index + 1).Value)]).Value;
}
