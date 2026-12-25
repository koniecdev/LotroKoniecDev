using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CompanionDatasetAggregate;

public sealed class CompanionDatasetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly TranslatorId Importer = TranslatorId.Create();
    private static readonly CompanionDatasetLabel Label = CompanionDatasetLabel.Create("Update 50.4").Value;

    private static readonly CompanionKindCounts Quests = CompanionKindCounts.Create(
        CatalogKind.Quest, entries: 5, slots: 40, matchedSlots: 38);

    private static readonly CompanionKindCounts Deeds = CompanionKindCounts.Create(
        CatalogKind.Deed, entries: 3, slots: 9, matchedSlots: 9);

    [Fact]
    public void Create_WithValidValues_ShouldKeepThem()
    {
        // Act
        Result<CompanionDataset> result = CompanionDataset.Create(Label, [Quests, Deeds], Importer, Now);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.Version.ShouldBe(7);
        result.Value.Label.ShouldBe(Label);
        result.Value.PerKind.ShouldBe([Quests, Deeds]);
        result.Value.ImportedById.ShouldBe(Importer);
        result.Value.ImportedAt.ShouldBe(Now);
    }

    [Fact]
    public void Create_ListOfCountsChangedLater_ShouldNotChangeTheRecord()
    {
        // Arrange
        List<CompanionKindCounts> perKind = [Quests];
        CompanionDataset dataset = CompanionDataset.Create(Label, perKind, Importer, Now).Value;

        // Act
        perKind.Add(Deeds);

        // Assert
        dataset.PerKind.ShouldBe([Quests]);
    }

    [Fact]
    public void PerKind_ChangedThroughItsCollectionInterface_ShouldThrow()
    {
        // Arrange
        CompanionDataset dataset = CompanionDataset.Create(Label, [Quests], Importer, Now).Value;

        // Act
        Action add = () => ((ICollection<CompanionKindCounts>)dataset.PerKind).Add(Deeds);

        // Assert
        add.ShouldThrow<NotSupportedException>();
    }

    [Fact]
    public void Create_NullLabel_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(null!, [Quests], Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("label");
    }

    [Fact]
    public void Create_EmptyImporterId_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(Label, [Quests], TranslatorId.Empty, Now);

        // Assert
        create.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void Create_NullPerKind_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(Label, null!, Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_NullCounts_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(Label, [Quests, null!], Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_NoKinds_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(Label, [], Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_TwoCountsForOneKind_ShouldThrow()
    {
        // Arrange: the row is never changed later, so two different Quest lines would stay for good.
        CompanionKindCounts moreQuests = CompanionKindCounts.Create(CatalogKind.Quest, entries: 1, slots: 2, matchedSlots: 2);

        // Act
        Action create = () => CompanionDataset.Create(Label, [Quests, moreQuests], Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_DefaultImportTime_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create(Label, [Quests], Importer, default);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("now");
    }
}
