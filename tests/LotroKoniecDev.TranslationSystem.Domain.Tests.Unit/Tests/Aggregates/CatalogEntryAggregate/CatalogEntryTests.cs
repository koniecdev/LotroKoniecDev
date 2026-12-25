using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogEntryTests
{
    private static readonly CatalogEntryDid Did = CatalogEntryDid.Create(1879048439).Value;
    private static readonly CatalogEntryName Name = CatalogEntryName.Create("The Bird and Baby").Value;
    private static readonly CatalogEntryCategory Category = CatalogEntryCategory.Create("Shire").Value;
    private static readonly CatalogTextRole Description = CatalogTextRole.Create("Description").Value;
    private static readonly CatalogTextRole Objective = CatalogTextRole.Create("Objective").Value;

    [Fact]
    public void Create_WithValidValues_ShouldKeepThem()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, Name, Category, -2, [NewText(1)]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.Version.ShouldBe(7);
        result.Value.Did.ShouldBe(Did);
        result.Value.Kind.ShouldBe(CatalogKind.Quest);
        result.Value.Name.ShouldBe(Name);
        result.Value.Category.ShouldBe(Category);
        result.Value.Level.ShouldBe(-2);
    }

    [Fact]
    public void Create_WithNoCategoryAndNoLevel_ShouldSucceed()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, Name, null, null, [NewText(1)]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Category.ShouldBeNull();
        result.Value.Level.ShouldBeNull();
    }

    [Fact]
    public void Create_WithTexts_ShouldKeepEachOne()
    {
        // Arrange
        FragmentKey descriptionKey = FragmentKey.Create(620756992, 54734612).Value;
        FragmentKey objectiveKey = FragmentKey.Create(620756993, 7).Value;

        // Act
        CatalogEntry entry = CatalogEntry.Create(
            Did,
            CatalogKind.Quest,
            Name,
            Category,
            null,
            [new CatalogText(Description, null, descriptionKey), new CatalogText(Objective, 2, objectiveKey)]).Value;

        // Assert
        entry.TextSlots.Count.ShouldBe(2);
        entry.TextSlots[0].Role.ShouldBe(Description);
        entry.TextSlots[0].ObjectiveIndex.ShouldBeNull();
        entry.TextSlots[0].FragmentKey.ShouldBe(descriptionKey);
        entry.TextSlots[1].Role.ShouldBe(Objective);
        entry.TextSlots[1].ObjectiveIndex.ShouldBe(2);
        entry.TextSlots[1].FragmentKey.ShouldBe(objectiveKey);
    }

    [Fact]
    public void Create_TextWithTheLargestKey_ShouldKeepItWhole()
    {
        // Arrange: a gossip id has 64 bits in the game file, so a copy of the key must not cut it to 32.
        FragmentKey largestKey = FragmentKey.Create(int.MaxValue, long.MaxValue).Value;

        // Act
        CatalogEntry entry = CatalogEntry.Create(
            Did, CatalogKind.Quest, Name, null, null, [new CatalogText(Objective, null, largestKey)]).Value;

        // Assert
        entry.TextSlots[0].FragmentKey.ShouldBe(largestKey);
    }

    [Fact]
    public void Create_WithTexts_ShouldNumberThemByTheirPlaceInTheList()
    {
        // Act
        CatalogEntry entry = CatalogEntry.Create(
            Did, CatalogKind.Quest, Name, null, null, [NewText(30), NewText(10), NewText(20)]).Value;

        // Assert
        entry.TextSlots.Select(textSlot => (textSlot.SortOrder, textSlot.FragmentKey.GossipId))
            .ShouldBe([(0, 30L), (1, 10L), (2, 20L)]);
    }

    [Fact]
    public void Create_WithTexts_ShouldGiveEachItsOwnIdAndTheIdOfTheEntry()
    {
        // Act
        CatalogEntry entry = CatalogEntry.Create(
            Did, CatalogKind.Quest, Name, null, null, [NewText(1), NewText(2)]).Value;

        // Assert
        entry.TextSlots.ShouldAllBe(textSlot => textSlot.EntryId == entry.Id);
        entry.TextSlots.ShouldAllBe(textSlot => textSlot.Id.Value.Version == 7);
        entry.TextSlots.Select(textSlot => textSlot.Id).ShouldBeUnique();
    }

    [Fact]
    public void Create_NoTexts_ShouldFail()
    {
        // Act: the item file holds many records with no text.
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, Name, Category, null, []);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.TextSlots.Empty");
        result.Error.Message.ShouldBe("A catalog entry must have at least one text. Leave out a record that has none.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_ListOfTextsChangedLater_ShouldNotChangeTheEntry()
    {
        // Arrange
        List<CatalogText> texts = [NewText(1)];
        CatalogEntry entry = CatalogEntry.Create(Did, CatalogKind.Quest, Name, null, null, texts).Value;

        // Act
        texts.Add(NewText(2));

        // Assert
        entry.TextSlots.Count.ShouldBe(1);
    }

    [Fact]
    public void TextSlots_ChangedThroughItsCollectionInterface_ShouldThrow()
    {
        // Arrange
        CatalogEntry entry = CatalogEntry.Create(Did, CatalogKind.Quest, Name, null, null, [NewText(1)]).Value;
        CatalogEntry anotherEntry = CatalogEntry.Create(Did, CatalogKind.Deed, Name, null, null, [NewText(2)]).Value;

        // Act
        Action add = () => ((ICollection<CatalogTextSlot>)entry.TextSlots).Add(anotherEntry.TextSlots[0]);

        // Assert
        add.ShouldThrow<NotSupportedException>();
    }

    [Fact]
    public void Create_NullDid_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(null!, CatalogKind.Quest, Name, null, null, [NewText(1)]);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("did");
    }

    [Fact]
    public void Create_NullName_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(Did, CatalogKind.Quest, null!, null, null, [NewText(1)]);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("name");
    }

    [Fact]
    public void Create_NullTexts_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(Did, CatalogKind.Quest, Name, null, null, null!);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("texts");
    }

    [Fact]
    public void Create_NullText_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(Did, CatalogKind.Quest, Name, null, null, [NewText(1), null!]);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("text");
    }

    [Fact]
    public void Create_TextWithNoRole_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(
            Did, CatalogKind.Quest, Name, null, null, [NewText(1) with { Role = null! }]);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("text.Role");
    }

    [Fact]
    public void Create_TextWithNoKey_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(
            Did, CatalogKind.Quest, Name, null, null, [NewText(1) with { FragmentKey = null! }]);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("text.FragmentKey");
    }

    [Theory]
    [InlineData(CatalogKind.Unset)]
    [InlineData((CatalogKind)999)]
    public void Create_KindNotInTheList_ShouldThrow(CatalogKind kind)
    {
        // Act
        Action create = () => CatalogEntry.Create(Did, kind, Name, null, null, [NewText(1)]);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("kind");
    }

    private static CatalogText NewText(long gossipId) =>
        new(Objective, null, FragmentKey.Create(620756992, gossipId).Value);
}
