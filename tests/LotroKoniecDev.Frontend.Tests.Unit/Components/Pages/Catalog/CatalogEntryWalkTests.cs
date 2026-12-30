using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogEntryWalkTests
{
    private const int FileId = 620756992;

    [Fact]
    public void From_ATextInTheMiddle_NamesItsNeighboursAndTheNextUntranslatedOne()
    {
        // Arrange
        CatalogTextSlotResponse[] slots =
        [
            Slot(1),
            Slot(2, status: TranslationStatus.Draft),
            Slot(3, status: TranslationStatus.Draft),
            Slot(4, status: TranslationStatus.Approved),
            Slot(5)
        ];

        // Act
        CatalogEntryWalk? walk = WalkFrom(3, slots);

        // Assert
        walk.ShouldBe(new CatalogEntryWalk(IdOf(slots[1]), IdOf(slots[3]), IdOf(slots[4])));
    }

    [Fact]
    public void From_TheFirstText_HasNoPreviousOne()
    {
        CatalogTextSlotResponse[] slots = [Slot(1), Slot(2)];

        WalkFrom(1, slots).ShouldBe(new CatalogEntryWalk(null, IdOf(slots[1]), IdOf(slots[1])));
    }

    [Fact]
    public void From_TheLastText_HasNoNextOneAndLooksForAnUntranslatedOneFromTheStart()
    {
        CatalogTextSlotResponse[] slots = [Slot(1, status: TranslationStatus.Draft), Slot(2), Slot(3), Slot(4)];

        WalkFrom(4, slots).ShouldBe(new CatalogEntryWalk(IdOf(slots[2]), null, IdOf(slots[1])));
    }

    [Theory]
    [InlineData(TranslationStatus.Draft)]
    [InlineData(TranslationStatus.NeedsReview)]
    [InlineData(TranslationStatus.Approved)]
    public void From_WhenOnlyThisTextIsUntranslated_NamesNoUntranslatedOne(TranslationStatus others)
    {
        CatalogTextSlotResponse[] slots = [Slot(1, status: others), Slot(2), Slot(3, status: others)];

        WalkFrom(2, slots).ShouldNotBeNull().NextUntranslated.ShouldBeNull();
    }

    [Fact]
    public void From_AnEntryWithOneText_HasNowhereToGo()
    {
        WalkFrom(1, Slot(1)).ShouldBe(new CatalogEntryWalk(null, null, null));
    }

    [Fact]
    public void From_TextsNobodyCanSave_AreNoStops()
    {
        // Arrange: a text we do not have, one with nothing to translate, and one the API offers no save for.
        CatalogTextSlotResponse[] slots =
        [
            Slot(1),
            new CatalogTextSlotResponse(1, "Description", null, FileId, 2, Translation: null),
            Slot(3),
            Slot(4, status: TranslationStatus.NothingToTranslate, canSave: false),
            Slot(5, canSave: false),
            Slot(6)
        ];

        // Act
        CatalogEntryWalk? walk = WalkFrom(3, slots);

        // Assert
        walk.ShouldBe(new CatalogEntryWalk(IdOf(slots[0]), IdOf(slots[5]), IdOf(slots[5])));
    }

    [Fact]
    public void From_ATextThatWasRemovedFromTheGame_StillKnowsItsNeighbours()
    {
        // Arrange: the entry still names the text, but its slot has no live row.
        CatalogTextSlotResponse[] slots =
        [
            Slot(1),
            new CatalogTextSlotResponse(1, "Description", null, FileId, 2, Translation: null),
            Slot(3)
        ];

        // Act
        CatalogEntryWalk? walk = WalkFrom(2, slots);

        // Assert
        walk.ShouldBe(new CatalogEntryWalk(IdOf(slots[0]), IdOf(slots[2]), IdOf(slots[2])));
    }

    /// <summary>An import can leave the open text with nothing to translate in the middle of a walk.</summary>
    [Fact]
    public void From_ATextWithNothingToTranslate_GoesOnFromItsPlaceInTheQuest()
    {
        // Arrange: the page folds such a text under all the others.
        CatalogTextSlotResponse[] slots =
        [
            Slot(1),
            Slot(2, status: TranslationStatus.NothingToTranslate, canSave: false),
            Slot(3, status: TranslationStatus.Draft)
        ];

        // Act
        CatalogEntryWalk? walk = WalkFrom(2, slots);

        // Assert
        walk.ShouldBe(new CatalogEntryWalk(IdOf(slots[0]), IdOf(slots[2]), IdOf(slots[0])));
    }

    [Fact]
    public void From_ATextTheEntryDoesNotHave_IsNull()
    {
        CatalogEntryWalk.From(Entry(Slot(1)), FileId, gossipId: 2).ShouldBeNull();
        CatalogEntryWalk.From(Entry(Slot(1)), FileId + 1, gossipId: 1).ShouldBeNull();
    }

    /// <summary>
    /// A deed can name a text of another file with a number that its own file has too, so only the file and the number
    /// together name a text (ADR-0086).
    /// </summary>
    [Fact]
    public void From_TwoTextsWithTheSameNumberInTwoFiles_StopsAtBoth()
    {
        // Arrange
        CatalogTextSlotResponse first = Slot(1);
        CatalogTextSlotResponse sameNumber = Slot(2) with { FileId = FileId + 1, GossipId = 1 };
        CatalogTextSlotResponse last = Slot(3);
        CatalogEntryDetailResponse entry = Entry(first, sameNumber, last);

        // Act
        CatalogEntryWalk? fromTheFirst = CatalogEntryWalk.From(entry, FileId, gossipId: 1);
        CatalogEntryWalk? fromTheSecond = CatalogEntryWalk.From(entry, FileId + 1, gossipId: 1);

        // Assert
        fromTheFirst.ShouldBe(new CatalogEntryWalk(null, IdOf(sameNumber), IdOf(sameNumber)));
        fromTheSecond.ShouldBe(new CatalogEntryWalk(IdOf(first), IdOf(last), IdOf(last)));
    }

    /// <summary>The shape of quest 1879230418: two of its texts stand in it twice.</summary>
    [Fact]
    public void From_AnEntryThatUsesTextsTwice_EndsAfterEveryTextWasShownOnce()
    {
        // Arrange
        long[] order = [1, 2, 3, 2, 4, 3, 5];
        CatalogTextSlotResponse[] slots = [.. order.Select((gossipId, index) => Slot(gossipId, sortOrder: index))];
        Dictionary<TranslationId, long> gossipIds = slots
            .DistinctBy(slot => slot.GossipId)
            .ToDictionary(slot => slot.Translation!.Id, slot => slot.GossipId);

        // Act
        List<long> visited = [1];
        while (visited.Count <= slots.Length && WalkFrom(visited[^1], slots)!.Next is { } next)
        {
            visited.Add(gossipIds[next]);
        }

        // Assert
        visited.ShouldBe([1, 2, 3, 4, 5]);
    }

    [Fact]
    public void From_AStepWhoseTextsAreSplit_FollowsTheOrderOfThePage()
    {
        // Arrange: the page puts both texts of step 1 under one heading, so the walk meets them one after the other.
        CatalogTextSlotResponse[] slots = [Slot(1, step: 1), Slot(2, step: 2), Slot(3, step: 1)];

        // Act
        CatalogEntryWalk? walk = WalkFrom(1, slots);

        // Assert
        walk.ShouldNotBeNull().Next.ShouldBe(IdOf(slots[2]));
    }

    [Fact]
    public void From_WithNoEntry_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogEntryWalk.From(null!, FileId, 1)).ParamName.ShouldBe("entry");
    }

    private static CatalogEntryWalk? WalkFrom(long gossipId, params CatalogTextSlotResponse[] slots) =>
        CatalogEntryWalk.From(Entry(slots), FileId, gossipId);

    private static TranslationId IdOf(CatalogTextSlotResponse slot) => slot.Translation!.Id;

    private static CatalogEntryDetailResponse Entry(params CatalogTextSlotResponse[] slots) =>
        new(1879048439, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(1, 0, 0, 0, 1, 0), slots);

    /// <summary>The same text has the same id wherever it stands.</summary>
    private static CatalogTextSlotResponse Slot(
        long gossipId,
        TranslationStatus status = TranslationStatus.Untranslated,
        int? step = null,
        bool canSave = true,
        int sortOrder = 0) =>
        new(sortOrder, "ObjectiveDialog", step, FileId, gossipId, new TranslationListItemResponse(
            TranslationId.Create(new Guid((int)gossipId, 0, 0, new byte[8])), FileId, gossipId, "English", null, status, null, DateTimeOffset.UnixEpoch)
        {
            Links = canSave ? [new LinkDto("https://tms.example/api/v1/translations/1/translated-text", Rels.Upsert, "PUT")] : []
        });
}
