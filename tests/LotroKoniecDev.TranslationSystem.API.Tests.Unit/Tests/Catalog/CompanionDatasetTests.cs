using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Catalog;

public sealed class CompanionDatasetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly TranslatorId Importer = TranslatorId.Create();

    private static readonly CompanionKindCounts Quests = CompanionKindCounts.Create(
        CatalogKind.Quest, entries: 5, slots: 40, matchedSlots: 38);

    [Fact]
    public void Create_WithValidValues_ShouldKeepThem()
    {
        // Act
        Result<CompanionDataset> result = CompanionDataset.Create(" Update 50.4 ", [Quests], Importer, Now);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.Version.ShouldBe(7);
        result.Value.Label.ShouldBe("Update 50.4");
        result.Value.PerKind.ShouldBe([Quests]);
        result.Value.ImportedById.ShouldBe(Importer);
        result.Value.ImportedAt.ShouldBe(Now);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankLabel_ShouldFail(string? label)
    {
        // Act
        Result<CompanionDataset> result = CompanionDataset.Create(label!, [Quests], Importer, Now);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompanionDataset.Label.NullOrEmpty");
    }

    [Fact]
    public void Create_LabelAtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('l', 100)} ";

        // Act
        Result<CompanionDataset> result = CompanionDataset.Create(atLimit, [Quests], Importer, Now);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Label.Length.ShouldBe(100);
    }

    [Fact]
    public void Create_LabelOverMaxLength_ShouldFail()
    {
        // Act
        Result<CompanionDataset> result = CompanionDataset.Create(new string('l', 101), [Quests], Importer, Now);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompanionDataset.Label.LongerThanAllowed");
        result.Error.Message.ShouldBe("The label exceeds maximum length of 100.");
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    public void Create_NaughtyLabel_ShouldAnswerWithAResultInsteadOfThrowing(string naughty)
    {
        // Act & Assert
        Should.NotThrow(() => CompanionDataset.Create(naughty, [Quests], Importer, Now));
    }

    [Fact]
    public void Create_LabelWithACharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act: the admin types the label, and a pasted text can carry a character nobody sees.
        Result<CompanionDataset> result = CompanionDataset.Create("Update\0 50.4", [Quests], Importer, Now);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Label.ShouldBe("Update 50.4");
    }

    [Fact]
    public void Create_LabelOfOnlyCharactersTheDatabaseRefuses_ShouldFailAsBlank()
    {
        // Act
        Result<CompanionDataset> result = CompanionDataset.Create("\0", [Quests], Importer, Now);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompanionDataset.Label.NullOrEmpty");
    }

    [Fact]
    public void Create_EmptyImporterId_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create("Update 50.4", [Quests], TranslatorId.Empty, Now);

        // Assert
        create.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void Create_NullPerKind_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create("Update 50.4", null!, Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_TwoCountsForOneKind_ShouldThrow()
    {
        // Arrange: the row is never changed later, so two different Quest lines would stay for good.
        CompanionKindCounts moreQuests = CompanionKindCounts.Create(CatalogKind.Quest, entries: 1, slots: 2, matchedSlots: 2);

        // Act
        Action create = () => CompanionDataset.Create("Update 50.4", [Quests, moreQuests], Importer, Now);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("perKind");
    }

    [Fact]
    public void Create_DefaultImportTime_ShouldThrow()
    {
        // Act
        Action create = () => CompanionDataset.Create("Update 50.4", [Quests], Importer, default);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("now");
    }
}
