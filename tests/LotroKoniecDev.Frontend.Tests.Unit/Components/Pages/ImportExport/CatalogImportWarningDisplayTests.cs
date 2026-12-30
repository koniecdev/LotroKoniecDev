using System.Reflection;
using LotroKoniecDev.Frontend.Components.Pages.ImportExport;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.ImportExport;

public sealed class CatalogImportWarningDisplayTests
{
    private const int Did = 1879048195;

    /// <summary>Every code of the contract, so a new one cannot ship without its Polish text.</summary>
    public static TheoryData<string> EveryCode { get; } = [.. typeof(CatalogImportWarningCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (string)field.GetRawConstantValue()!)];

    [Theory]
    [InlineData(
        "CatalogImport.RecordWithoutTexts",
        "deeds.xml: pominięto wpisy bez tekstów. Liczba: 3, pierwsze ID: 1879048195.")]
    [InlineData(
        "CatalogImport.RecordWithoutName",
        "deeds.xml: pominięto wpisy bez nazwy. Liczba: 3, pierwsze ID: 1879048195.")]
    [InlineData(
        "CatalogImport.CategoryWithoutName",
        "deeds.xml: wpisy mają numer zamiast kategorii, bo lista kategorii nie ma dla niego nazwy. Liczba: 3, pierwsze ID: 1879048195.")]
    public void FindText_ForACountedWarning_SaysItInPolishWithTheFileTheCountAndTheFirstId(string code, string expected)
    {
        // Act
        string? text = CatalogImportWarningDisplay.FindText(Warning(code));

        // Assert
        text.ShouldBe(expected);
    }

    [Theory]
    [InlineData(
        new[] { "enums/QuestCategory.xml" },
        "quests.xml: kategorie zostają numerami, bo w zipie nie ma pliku enums/QuestCategory.xml.")]
    [InlineData(
        new[] { "enums/QuestCategory.xml", "labels/en/enum-QuestCategory.xml" },
        "quests.xml: kategorie zostają numerami, bo w zipie nie ma pliku enums/QuestCategory.xml ani pliku labels/en/enum-QuestCategory.xml.")]
    public void FindText_ForAMissingCategoryList_NamesEveryMissingFile(string[] missingFiles, string expected)
    {
        // Arrange
        CatalogImportWarning warning = new(
            "CatalogImport.CategoryListMissing", "English.", "quests.xml", Count: null, FirstDid: null, missingFiles);

        // Act
        string? text = CatalogImportWarningDisplay.FindText(warning);

        // Assert
        text.ShouldBe(expected);
    }

    [Fact]
    public void FindText_ForATextInAnUnknownPlace_NamesThePlace()
    {
        // Act
        string? text = CatalogImportWarningDisplay.FindText(
            Warning("CatalogImport.TextInUnknownPlace", "objectives/objective/@loreOverride"));

        // Assert
        text.ShouldBe(
            "deeds.xml: nie odczytano tekstów z miejsca „objectives/objective/@loreOverride”, bo import go nie zna. Liczba: 3, pierwsze ID: 1879048195.");
    }

    [Theory]
    [MemberData(nameof(EveryCode))]
    public void FindText_ForEveryCodeOfTheContract_HasAPolishText(string code)
    {
        // Act
        string? text = CatalogImportWarningDisplay.FindText(Warning(code, "detail"));

        // Assert
        text.ShouldNotBeNull();
        text.ShouldStartWith("deeds.xml: ");
    }

    [Fact]
    public void FindText_ForACodeThatIsNotHere_IsNullAndTheGeneralSentenceNamesTheFile()
    {
        // Arrange
        CatalogImportWarning warning = Warning("CatalogImport.SomethingNew");

        // Act
        string? text = CatalogImportWarningDisplay.FindText(warning);
        string unknownText = CatalogImportWarningDisplay.UnknownText(warning);

        // Assert
        text.ShouldBeNull();
        unknownText.ShouldBe("deeds.xml: serwer przysłał uwagę, której ta strona nie zna.");
    }

    [Fact]
    public void FindText_WithNoWarning_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogImportWarningDisplay.FindText(null!)).ParamName.ShouldBe("warning");
    }

    [Fact]
    public void UnknownText_WithNoWarning_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogImportWarningDisplay.UnknownText(null!)).ParamName.ShouldBe("warning");
    }

    private static CatalogImportWarning Warning(string code, params string[] details) =>
        new(code, "English.", "deeds.xml", Count: 3, FirstDid: Did, details);
}
