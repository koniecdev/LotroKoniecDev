using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogEntrySectionsTests
{
    private const int FileId = 620756992;

    [Fact]
    public void From_AQuestWithSteps_KeepsTheOrderOfTheQuestUnderAHeadingPerStep()
    {
        // Arrange: the order the API returns, with a progress text of no step before the first one.
        CatalogTextSlotResponse[] slots =
        [
            Slot(0, "Name"),
            Slot(1, "Bestowal"),
            Slot(2, "ObjectiveProgress"),
            Slot(3, "Objective", step: 1),
            Slot(4, "ObjectiveDialog", step: 1),
            Slot(5, "Objective", step: 2),
            Slot(6, "EndDialog"),
            Slot(7, "CompletionComment"),
            Slot(8, "Other"),
            Slot(9, "Other")
        ];

        // Act
        CatalogEntrySections sections = CatalogEntrySections.From(slots);

        // Assert
        sections.ToTranslate.Select(section => (section.Heading, Order: string.Join(',', section.Slots.Select(slot => slot.SortOrder))))
            .ShouldBe(
            [
                ("Ogólne", "0,1,2"), ("Krok 1", "3,4"), ("Krok 2", "5"), ("Po krokach", "6,7"), ("Pozostałe teksty", "8,9")
            ]);
        sections.NothingToTranslate.ShouldBeEmpty();
    }

    [Fact]
    public void From_AnEntryWithNoSteps_PutsEveryNamedTextInTheFirstSection()
    {
        // Arrange
        CatalogTextSlotResponse[] slots = [Slot(0, "Name"), Slot(1, "Description"), Slot(2, "CompletionComment"), Slot(3, "Other")];

        // Act
        CatalogEntrySections sections = CatalogEntrySections.From(slots);

        // Assert
        sections.ToTranslate.Select(section => (section.Heading, section.Slots.Count))
            .ShouldBe([("Ogólne", 3), ("Pozostałe teksty", 1)]);
    }

    [Fact]
    public void From_TextsWithNothingToTranslate_TakesThemOutAndDrawsNoEmptySection()
    {
        // Arrange: the only text of step 1 has nothing to translate, so the text after it is still "after the steps".
        CatalogTextSlotResponse[] slots =
        [
            Slot(0, "Name"),
            Slot(1, "Objective", step: 1, TranslationStatus.NothingToTranslate),
            Slot(2, "EndDialog"),
            Slot(3, "Other", status: TranslationStatus.NothingToTranslate)
        ];

        // Act
        CatalogEntrySections sections = CatalogEntrySections.From(slots);

        // Assert
        sections.ToTranslate.Select(section => (section.Heading, section.Slots.Count)).ShouldBe([("Ogólne", 1), ("Po krokach", 1)]);
        sections.NothingToTranslate.Select(slot => slot.SortOrder).ShouldBe([1, 3]);
    }

    [Fact]
    public void AllInOrder_GoesSectionAfterSectionAndKeepsAFoldedTextInItsPlace()
    {
        // Arrange: step 1 is split, and the page folds two texts with nothing to translate at its end.
        CatalogTextSlotResponse[] slots =
        [
            Slot(0, "Name", status: TranslationStatus.NothingToTranslate),
            Slot(1, "Objective", step: 1),
            Slot(2, "Objective", step: 2, TranslationStatus.NothingToTranslate),
            Slot(3, "ObjectiveDialog", step: 1),
            Slot(4, "Other")
        ];

        // Act
        CatalogEntrySections sections = CatalogEntrySections.From(slots);

        // Assert
        sections.AllInOrder.Select(slot => slot.SortOrder).ShouldBe([0, 1, 3, 2, 4]);
    }

    [Fact]
    public void From_ATextWeDoNotHave_StaysAmongTheTextsToTranslate()
    {
        CatalogTextSlotResponse missing = new(0, "Description", null, FileId, 1, Translation: null);

        CatalogEntrySections sections = CatalogEntrySections.From([missing]);

        sections.ToTranslate.ShouldHaveSingleItem().Slots.ShouldBe([missing]);
        sections.NothingToTranslate.ShouldBeEmpty();
    }

    [Fact]
    public void From_NoTexts_HasNoSection()
    {
        CatalogEntrySections sections = CatalogEntrySections.From([]);

        sections.ToTranslate.ShouldBeEmpty();
        sections.NothingToTranslate.ShouldBeEmpty();
    }

    [Fact]
    public void From_WithNoSlots_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogEntrySections.From(null!)).ParamName.ShouldBe("slots");
    }

    private static CatalogTextSlotResponse Slot(
        int sortOrder,
        string role,
        int? step = null,
        TranslationStatus status = TranslationStatus.Untranslated) =>
        new(sortOrder, role, step, FileId, sortOrder + 1, new TranslationListItemResponse(
            TranslationId.Create(), FileId, sortOrder + 1, "English", null, status, null, DateTimeOffset.UnixEpoch));
}
