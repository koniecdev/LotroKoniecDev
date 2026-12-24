using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Catalog;

public sealed class CatalogKindTests
{
    [Theory]
    [InlineData("Quest", "Quest")]
    [InlineData("quest", "Quest")]
    [InlineData("privateEncounter", "PrivateEncounter")]
    [InlineData("  deed\t", "Deed")]
    [InlineData("NPC", "NPC")]
    [InlineData("q", "Q")]
    [InlineData("tier2Set", "Tier2Set")]
    public void Create_ValidName_ShouldTrimItAndStartItWithACapitalLetter(string value, string expected)
    {
        // Act
        Result<CatalogKind> result = CatalogKind.Create(value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\n")]
    public void Create_NullOrBlank_ShouldFail(string? value)
    {
        // Act
        Result<CatalogKind> result = CatalogKind.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Kind.NullOrEmpty");
    }

    [Fact]
    public void Create_BlankOverMaxLength_ShouldSayItIsBlank()
    {
        // Act
        Result<CatalogKind> result = CatalogKind.Create(new string(' ', CatalogKind.MaxLength + 1));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Kind.NullOrEmpty");
    }

    [Fact]
    public void Create_AtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('A', 50)} ";

        // Act
        Result<CatalogKind> result = CatalogKind.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(50);
    }

    [Fact]
    public void Create_OverMaxLength_ShouldFail()
    {
        // Arrange
        string tooLong = new('A', 51);

        // Act
        Result<CatalogKind> result = CatalogKind.Create(tooLong);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Kind.LongerThanAllowed");
        result.Error.Message.ShouldBe("The kind exceeds maximum length of 50.");
    }

    [Theory]
    [InlineData("private encounter")]
    [InlineData("private-encounter")]
    [InlineData("private_encounter")]
    [InlineData("quests.xml")]
    [InlineData("zażółć")]
    [InlineData("żart")]
    [InlineData("tier٢")]
    public void Create_AnythingButAsciiLettersAndDigits_ShouldFail(string value)
    {
        // Act
        Result<CatalogKind> result = CatalogKind.Create(value);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Kind.InvalidFormat");
    }

    [Fact]
    public void Equality_NamesThatDifferOnlyInTheFirstLetterCase_ShouldBeEqual()
    {
        // Act
        CatalogKind first = CatalogKind.Create("quest").Value;
        CatalogKind second = CatalogKind.Create("Quest").Value;

        // Assert
        first.ShouldBe(second);
        first.GetHashCode().ShouldBe(second.GetHashCode());
    }

    [Fact]
    public void Equality_AnotherKind_ShouldNotBeEqual()
    {
        // Act
        CatalogKind first = CatalogKind.Create("Bird").Value;
        CatalogKind second = CatalogKind.Create("Item").Value;

        // Assert
        first.ShouldNotBe(second);
    }
}
