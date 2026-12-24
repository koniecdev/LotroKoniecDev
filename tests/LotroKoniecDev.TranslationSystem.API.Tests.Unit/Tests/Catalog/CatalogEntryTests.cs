using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Catalog;

public sealed class CatalogEntryTests
{
    private static readonly CatalogEntryDid Did = CatalogEntryDid.Create(1879048439).Value;

    [Fact]
    public void Create_WithValidValues_ShouldKeepThemTrimmed()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, " The Bird and Baby ", " Shire ", -2);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.Value.Version.ShouldBe(7);
        result.Value.Did.ShouldBe(1879048439);
        result.Value.Kind.ShouldBe("Quest");
        result.Value.Name.ShouldBe("The Bird and Baby");
        result.Value.Category.ShouldBe("Shire");
        result.Value.Level.ShouldBe(-2);
    }

    [Fact]
    public void Create_WithNoCategoryAndNoLevel_ShouldSucceed()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird and Baby", null, null);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Category.ShouldBeNull();
        result.Value.Level.ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankName_ShouldFail(string? name)
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, name!, null, null);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Name.NullOrEmpty");
    }

    [Fact]
    public void Create_NameAtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('a', 256)} ";

        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, atLimit, null, null);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.Length.ShouldBe(256);
    }

    [Fact]
    public void Create_NameOverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, new string('a', 257), null, null);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Name.LongerThanAllowed");
        result.Error.Message.ShouldBe("The name exceeds maximum length of 256.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankCategory_ShouldFail(string category)
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird and Baby", category, null);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Category.Blank");
        result.Error.Message.ShouldBe("The category must not be blank. Leave it out when the entry has none.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_CategoryAtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('c', 100)} ";

        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird and Baby", atLimit, null);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Category.ShouldNotBeNull().Length.ShouldBe(100);
    }

    [Fact]
    public void Create_CategoryOverMaxLength_ShouldFail()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird and Baby", new string('c', 101), null);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Category.LongerThanAllowed");
        result.Error.Message.ShouldBe("The category exceeds maximum length of 100.");
    }

    [Theory]
    [InlineData("Armour of\nthe Mark")]
    [InlineData("Armour of\r\nthe Mark")]
    [InlineData("Armour of \n the Mark")]
    [InlineData("Armour of\tthe\u00A0Mark")]
    public void Create_TextOnTwoLines_ShouldPutItOnOne(string text)
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, text, text, null);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.ShouldBe("Armour of the Mark");
        result.Value.Category.ShouldBe("Armour of the Mark");
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    public void Create_NaughtyNameAndCategory_ShouldAnswerWithAResultInsteadOfThrowing(string naughty)
    {
        // Act & Assert
        Should.NotThrow(() => CatalogEntry.Create(Did, CatalogKind.Quest, naughty, null, null));
        Should.NotThrow(() => CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird and Baby", naughty, null));
    }

    [Fact]
    public void Create_CharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, "The Bird\0 and Baby", "Shi\0re", null);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Name.ShouldBe("The Bird and Baby");
        result.Value.Category.ShouldBe("Shire");
    }

    [Theory]
    [InlineData("\0", null, "CatalogEntry.Name.NullOrEmpty")]
    [InlineData("The Bird and Baby", "\0", "CatalogEntry.Category.Blank")]
    public void Create_OnlyCharactersTheDatabaseRefuses_ShouldFailAsBlank(string name, string? category, string expectedCode)
    {
        // Act
        Result<CatalogEntry> result = CatalogEntry.Create(Did, CatalogKind.Quest, name, category, null);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedCode);
    }

    [Fact]
    public void Create_NullDid_ShouldThrow()
    {
        // Act
        Action create = () => CatalogEntry.Create(null!, CatalogKind.Quest, "The Bird and Baby", null, null);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("did");
    }

    [Theory]
    [InlineData(CatalogKind.Unset)]
    [InlineData((CatalogKind)999)]
    public void Create_KindNotInTheList_ShouldThrow(CatalogKind kind)
    {
        // Act
        Action create = () => CatalogEntry.Create(Did, kind, "The Bird and Baby", null, null);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("kind");
    }

    [Fact]
    public void Create_EveryKindInTheList_ShouldFitTheColumn()
    {
        // Act
        List<string> stored = Enum.GetValues<CatalogKind>()
            .Where(kind => kind != CatalogKind.Unset)
            .Select(kind => CatalogEntry.Create(Did, kind, "The Bird and Baby", null, null).Value.Kind)
            .ToList();

        // Assert: Create does not check it, because the names are ours.
        stored.ShouldNotBeEmpty();
        stored.ShouldAllBe(kind => kind.Length <= CatalogEntry.KindMaxLength);
    }
}
