using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogTextRoleTests
{
    [Fact]
    public void Create_WithSpacesAround_ShouldTrimThem()
    {
        // Act
        Result<CatalogTextRole> result = CatalogTextRole.Create(" ObjectiveDialog ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("ObjectiveDialog");
        result.Value.ToString().ShouldBe("ObjectiveDialog");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\0")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act: PostgreSQL refuses U+0000, so a text of nothing else is blank too.
        Result<CatalogTextRole> result = CatalogTextRole.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogTextSlot.Role.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_AtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('r', 50)} ";

        // Act
        Result<CatalogTextRole> result = CatalogTextRole.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(50);
    }

    [Fact]
    public void Create_OverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogTextRole> result = CatalogTextRole.Create(new string('r', 51));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogTextSlot.Role.LongerThanAllowed");
        result.Error.Message.ShouldBe("The role exceeds maximum length of 50.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_CharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CatalogTextRole> result = CatalogTextRole.Create("Descrip\0tion");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Description");
    }

    [Fact]
    public void Equality_ShouldFollowTheValue()
    {
        // Act
        CatalogTextRole first = CatalogTextRole.Create("ObjectiveDialog").Value;
        CatalogTextRole same = CatalogTextRole.Create("ObjectiveDialog").Value;
        CatalogTextRole other = CatalogTextRole.Create("Something else").Value;

        // Assert
        first.ShouldBe(same);
        first.ShouldNotBe(other);
    }
}
