using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using static LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared.CompanionTestFiles;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

/// <summary>
/// <c>deeds-sample.xml</c> holds four real deeds of the LOTRO Companion data. The list of monsters that drop the
/// pages of the first one is cut down.
/// </summary>
public sealed class CompanionFileParserDeedTests
{
    private const int Did = 1879048666;

    [Fact]
    public async Task ParseAsync_WithDeedFixture_ShouldReadEveryDeedInFileOrderWithoutWarnings()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Warnings.ShouldBeEmpty();
        result.Entries.Select(entry => entry.Did.Value).ShouldBe([1879048666, 1879071651, 1879115180, 1879302974]);
        result.Entries.ShouldAllBe(entry => entry.Kind == CatalogKind.Deed);
    }

    [Fact]
    public async Task ParseAsync_WithLoreOfTheBlade_ShouldReadItsFieldsAndEveryPageBeforeItsProgressText()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        CatalogEntry entry = EntryOf(result, 1879048666);
        entry.Name.Value.ShouldBe("Lore of the Blade");
        entry.Category.ShouldNotBeNull().Value.ShouldBe("9");
        entry.Level.ShouldBe(44);
        TextsOf(entry).ShouldBe(
        [
            "Name - 620767446/228870261",
            "Description - 620767446/54354734",
            "ObjectiveProgress 2 620767446/22075073",
            "LoreInfo 3 620767446/118018273",
            "ObjectiveProgress 3 620767446/22075074",
            "LoreInfo 3 620767446/118018274",
            "ObjectiveProgress 3 620767446/22075075",
            "LoreInfo 3 620767446/118018275",
            "ObjectiveProgress 3 620767446/22075076",
            "LoreInfo 3 620767446/118018276",
            "ObjectiveProgress 3 620767446/22075077",
            "LoreInfo 3 620767446/118018277",
            "ObjectiveProgress 3 620767446/22075078",
            "LoreInfo 3 620767446/118018278",
            "ObjectiveProgress 3 620767446/22075079",
            "LoreInfo 3 620767446/118018279",
            "ObjectiveProgress 3 620767446/22075080",
            "LoreInfo 3 620767446/118018280",
            "ObjectiveProgress 3 620767446/22075081"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithLoreProgressAndBillboardOnTheObjectiveItself_ShouldReadThemWithTheirRoles()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879115180)).ShouldBe(
        [
            "Name - 620809100/228870261",
            "Description - 620809100/54354734",
            "LoreInfo 2 620809100/22075075",
            "ObjectiveProgress 2 620809100/22075073",
            "Billboard 2 620809100/22075074"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithObjectiveTextAndLandmarks_ShouldReadTheTextAndThenTheLoreOfEachLandmark()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879071651)).ShouldBe(
        [
            "Name - 620774254/228870261",
            "Description - 620774254/54354734",
            "Objective 1 620774254/94621393",
            "LoreInfo 1 620774254/118018273",
            "LoreInfo 1 620774254/118018274",
            "LoreInfo 1 620774254/118018275"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithDeedThatHasNoDescription_ShouldReadItsOtherTexts()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879302974)).ShouldBe(
        [
            "Name - 620946563/228870261",
            "LoreInfo 1 620946563/218639266",
            "ObjectiveProgress 1 620946563/225071137"
        ]);
    }

    [Theory]
    [InlineData("<reward loreInfo=\"key:1:2\"/>", "reward/@loreInfo")]
    [InlineData("<reward progressOverride=\"key:1:2\"/>", "reward/@progressOverride")]
    [InlineData(
        "<objectives><objective index=\"1\"><item loreOverride=\"key:1:2\"/></objective></objectives>",
        "objectives/objective/item/@loreOverride")]
    [InlineData(
        "<objectives><objective index=\"1\"><item oldloreInfo=\"key:1:2\"/></objective></objectives>",
        "objectives/objective/item/@oldloreInfo")]
    [InlineData(
        "<objectives><objective index=\"1\"><item oldprogressOverride=\"key:1:2\"/></objective></objectives>",
        "objectives/objective/item/@oldprogressOverride")]
    [InlineData("<bestower text=\"key:1:2\"/>", "bestower/@text")]
    public async Task ParseAsync_WithTextInAPlaceThatDeedsDoNotHave_ShouldWarnAndNotReadIt(string content, string place)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<deeds>{Deed(content)}</deeds>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767446/228870261"]);
        result.Warnings.ShouldBe(
        [
            new CompanionParseWarning(
                "CatalogImport.TextInUnknownPlace",
                $"Text at '{place}' was not read, because this place is unknown.",
                1,
                Did,
                place)
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithLoreAndProgressDeepInsideAnObjective_ShouldGiveThemItsNumber()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<deeds>{Deed("<objectives><objective index=\"1\"><compoundEvent><item loreInfo=\"key:1:2\" progressOverride=\"key:1:3\"/></compoundEvent></objective></objectives>")}</deeds>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(
            ["Name - 620767446/228870261", "LoreInfo 1 1/2", "ObjectiveProgress 1 1/3"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithLoreOutsideAnObjective_ShouldKeepItWithoutAnObjectiveNumber()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<deeds>{Deed("<objectives><failureConditions><item loreInfo=\"key:1:2\"/></failureConditions></objectives>")}</deeds>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767446/228870261", "LoreInfo - 1/2"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<objective index=\"1\" loreOverride=\"A book\"/>", "objectives/objective/@loreOverride")]
    [InlineData("<objective index=\"1\"><item loreInfo=\"A book\"/></objective>", "objectives/objective/item/@loreInfo")]
    public async Task ParseAsync_WithPlainTextWhereALoreKeyBelongs_ShouldRejectTheFileAndNameThePlace(
        string objective,
        string place)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<deeds>{Deed($"<objectives>{objective}</objectives>")}</deeds>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldStartWith($"The text at '{place}' is not key:<number>:<number>");
    }

    private static async Task<CompanionParseResult> ParseFixtureAsync()
    {
        await using FileStream stream = Open("deeds-sample.xml");

        return await CompanionFileParser.ParseAsync(stream, new DeedRecordMap(), [], CancellationToken.None);
    }

    private static async Task<CompanionParseResult> ParseAsync(string xml)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(xml));

        return await CompanionFileParser.ParseAsync(stream, new DeedRecordMap(), [], CancellationToken.None);
    }

    private static string Deed(string content) =>
        $"<deed id=\"{Did}\" name=\"A deed\" rawName=\"key:620767446:228870261\">{content}</deed>";
}
