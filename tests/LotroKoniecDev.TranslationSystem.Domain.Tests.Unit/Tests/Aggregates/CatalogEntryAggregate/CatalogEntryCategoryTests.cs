using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogEntryCategoryTests
{
    [Fact]
    public void Create_WithSpacesAround_ShouldTrimThem()
    {
        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(" Shire ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Shire");
        result.Value.ToString().ShouldBe("Shire");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\0")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act: PostgreSQL refuses U+0000, so a text of nothing else is blank too.
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Category.Blank");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_AtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('c', 100)} ";

        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(100);
    }

    [Fact]
    public void Create_OverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(new string('c', 101));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Category.LongerThanAllowed");
        result.Error.Message.ShouldBe("The category exceeds maximum length of 100.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_CharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create("Shi\0re");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Shire");
    }

    [Theory]
    [InlineData("Armour of\nthe Mark")]
    [InlineData("Armour of\r\nthe Mark")]
    [InlineData("Armour of \n the Mark")]
    [InlineData("Armour of\tthe\u00A0Mark")]
    public void Create_TextOnTwoLines_ShouldPutItOnOne(string value)
    {
        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Armour of the Mark");
    }

    [Fact]
    public void Create_Blank_ShouldSayToLeaveItOut()
    {
        // Act
        Result<CatalogEntryCategory> result = CatalogEntryCategory.Create(" ");

        // Assert
        result.Error.Message.ShouldBe("The category must not be blank. Leave it out when the entry has none.");
    }

    [Fact]
    public void Equality_ShouldFollowTheValue()
    {
        // Act
        CatalogEntryCategory first = CatalogEntryCategory.Create("Shire").Value;
        CatalogEntryCategory same = CatalogEntryCategory.Create("Shire").Value;
        CatalogEntryCategory other = CatalogEntryCategory.Create("Something else").Value;

        // Assert
        first.ShouldBe(same);
        first.ShouldNotBe(other);
    }
}
