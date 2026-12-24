using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Catalog;

public sealed class CatalogTextSlotTests
{
    private static readonly CatalogEntryId EntryId = CatalogEntryId.Create();
    private static readonly FragmentKey Key = FragmentKey.Create(620756992, 54734612).Value;

    [Fact]
    public void Create_WithValidValues_ShouldKeepThem()
    {
        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, " ObjectiveDialog ", 2, 7, Key);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.Version.ShouldBe(7);
        result.Value.EntryId.ShouldBe(EntryId);
        result.Value.Role.ShouldBe("ObjectiveDialog");
        result.Value.ObjectiveIndex.ShouldBe(2);
        result.Value.SortOrder.ShouldBe(7);
        result.Value.FileId.ShouldBe(620756992);
        result.Value.GossipId.ShouldBe(54734612);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankRole_ShouldFail(string? role)
    {
        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, role!, null, 0, Key);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogTextSlot.Role.NullOrEmpty");
    }

    [Fact]
    public void Create_RoleAtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('r', 50)} ";

        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, atLimit, null, 0, Key);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Role.Length.ShouldBe(50);
    }

    [Fact]
    public void Create_RoleOverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, new string('r', 51), null, 0, Key);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogTextSlot.Role.LongerThanAllowed");
        result.Error.Message.ShouldBe("The role exceeds maximum length of 50.");
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    public void Create_NaughtyRole_ShouldAnswerWithAResultInsteadOfThrowing(string naughty)
    {
        // Act & Assert
        Should.NotThrow(() => CatalogTextSlot.Create(EntryId, naughty, null, 0, Key));
    }

    [Fact]
    public void Create_RoleWithACharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, "Descrip\0tion", null, 0, Key);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Role.ShouldBe("Description");
    }

    [Fact]
    public void Create_RoleOfOnlyCharactersTheDatabaseRefuses_ShouldFailAsBlank()
    {
        // Act
        Result<CatalogTextSlot> result = CatalogTextSlot.Create(EntryId, "\0", null, 0, Key);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogTextSlot.Role.NullOrEmpty");
    }

    [Fact]
    public void Create_EmptyEntryId_ShouldThrow()
    {
        // Act
        Action create = () => CatalogTextSlot.Create(CatalogEntryId.Empty, "Name", null, 0, Key);

        // Assert
        create.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void Create_NullFragmentKey_ShouldThrow()
    {
        // Act
        Action create = () => CatalogTextSlot.Create(EntryId, "Name", null, 0, null!);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("fragmentKey");
    }
}
