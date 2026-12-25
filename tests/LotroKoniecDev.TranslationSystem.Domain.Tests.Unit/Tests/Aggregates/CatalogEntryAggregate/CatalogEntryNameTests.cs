using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogEntryNameTests
{
    [Fact]
    public void Create_WithSpacesAround_ShouldTrimThem()
    {
        // Act
        Result<CatalogEntryName> result = CatalogEntryName.Create(" The Bird and Baby ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("The Bird and Baby");
        result.Value.ToString().ShouldBe("The Bird and Baby");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\0")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act: PostgreSQL refuses U+0000, so a text of nothing else is blank too.
        Result<CatalogEntryName> result = CatalogEntryName.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Name.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_AtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('a', 256)} ";

        // Act
        Result<CatalogEntryName> result = CatalogEntryName.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(256);
    }

    [Fact]
    public void Create_OverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogEntryName> result = CatalogEntryName.Create(new string('a', 257));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Name.LongerThanAllowed");
        result.Error.Message.ShouldBe("The name exceeds maximum length of 256.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_CharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CatalogEntryName> result = CatalogEntryName.Create("The Bird\0 and Baby");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("The Bird and Baby");
    }

    [Theory]
    [InlineData("Armour of\nthe Mark")]
    [InlineData("Armour of\r\nthe Mark")]
    [InlineData("Armour of \n the Mark")]
    [InlineData("Armour of\tthe\u00A0Mark")]
    public void Create_TextOnTwoLines_ShouldPutItOnOne(string value)
    {
        // Act
        Result<CatalogEntryName> result = CatalogEntryName.Create(value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Armour of the Mark");
    }

    [Fact]
    public void Equality_ShouldFollowTheValue()
    {
        // Act
        CatalogEntryName first = CatalogEntryName.Create("The Bird and Baby").Value;
        CatalogEntryName same = CatalogEntryName.Create("The Bird and Baby").Value;
        CatalogEntryName other = CatalogEntryName.Create("Something else").Value;

        // Assert
        first.ShouldBe(same);
        first.ShouldNotBe(other);
    }
}
