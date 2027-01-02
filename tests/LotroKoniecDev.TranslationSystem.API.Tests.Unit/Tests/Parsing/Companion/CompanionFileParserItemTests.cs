using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using static LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared.CompanionTestFiles;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

/// <summary>
/// The kind that needs only a row in the list of files (#374). <c>items-sample.xml</c> holds thirteen real items of the
/// LOTRO Companion data: one with no text, one with plain words for a text and one with no name are left out.
/// </summary>
public sealed class CompanionFileParserItemTests
{
    private const int Did = 1879049252;
    private const int OtherDid = 1879049253;
    private const int ThirdDid = 1879049254;

    private static readonly ICompanionRecordMap Items =
        CompanionRecordMaps.All.Single(recordMap => recordMap.Kind is CatalogKind.Item);

    [Fact]
    public async Task ParseAsync_WithItemFixture_ShouldGiveExactlyTheTextsOfEachItemWithItsNameFirst()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Entries.ShouldAllBe(entry => entry.Kind == CatalogKind.Item);
        result.Entries.Select(entry => $"{entry.Name}: {string.Join(", ", TextsOf(entry))}").ShouldBe(
        [
            "Blackwold-recruit's Pack: FoundName - 620757608/228870261, pluralName - 620757608/98907573, description - 620757608/54354734",
            "Saeradan's Bow: FoundName - 620757916/228870261, descriptionOverride - 620757916/106251889",
            "The Founding Writ: FoundName - 620758848/228870261, pluralName - 620758848/98907573",
            "Minor Commoner Herald Armaments: FoundName - 620759830/228870261, description - 620759830/54354734, descriptionOverride - 620759830/106251889",
            "Cloth Leggings: FoundName - 620775155/228870261, description - 620775155/54354734",
            "Cloth Leggings: FoundName - 620775155/228870261, description - 620775155/54354734",
            "Guile Signal: FoundName - 620838311/228870261, description - 620838311/54354734, descriptionOverride - 620838311/106251889, label - 620838311/106251890",
            "Experience Disabler (7 days): FoundName - 620880729/228870261, pluralName - 620880729/98907573, description - 620880729/54354734",
            "Sturdy Branch: description - 621009481/54354734",
            "Climb Down: description - 621009481/54354734"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithItemFixture_ShouldReadTheClassAndTheLevelOfAnItem()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert: class 0 is no category, so it gives no name, no number and no warning.
        result.Entries.Select(entry => (entry.Did.Value, entry.Category?.Value, entry.Level)).ShouldBe(
        [
            (1879049252, "Quest Item", 1),
            (1879050100, "Bows", 14),
            (1879051597, "Quest Item", 1),
            (1879053134, "Captain Class Items", 20),
            (1879064366, "Armour: Legs", 2),
            (1879074333, "Armour: Legs", 1),
            (1879154025, "Burglar Class Items", 55),
            (1879210660, null, 10),
            (1879366518, "Special", null),
            (1879366519, "Special", null)
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithItemFixture_ShouldWarnOnlyAboutTheItemsWithNoTextAndTheOneWithNoName()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        result.Warnings.ShouldBe(
        [
            new CompanionParseWarning("CatalogImport.RecordWithoutTexts", "A record with no texts was left out.", 2, 1879049233),
            new CompanionParseWarning("CatalogImport.RecordWithoutName", "A record with no name was left out.", 1, 1879090961)
        ]);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("It Toggles")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("KEY:2:3")]
    public async Task ParseAsync_WithValueThatIsNoKey_ShouldReadTheOtherTextsWithNoErrorAndNoWarning(string value)
    {
        // Act
        CompanionParseResult result = await ParseAsync(Item(Did, $"description=\"{value}\" pluralName=\"key:1:2\""));

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["FoundName - 1/228870261", "pluralName - 1/2"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("key:1")]
    [InlineData("key:one:2")]
    [InlineData("key:1:2:3")]
    public async Task ParseAsync_WithBrokenKey_ShouldRejectTheFileAndNameThePlace(string value)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            Item(Did, "description=\"key:1:2\"", content: $"<stats><stat descriptionOverride=\"{value}\"/></stats>"));

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldBe(
            $"The text at 'stats/stat/@descriptionOverride' is not key:<number>:<number>, or a number is out of range: '{value}'.");
        result.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("id=\"1879049252\"", "")]
    [InlineData("key=\"none\"", "none")]
    public async Task ParseAsync_WithNoUsableId_ShouldNameTheAttributeOfThisKind(string idAttribute, string shownValue)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<item {idAttribute} name=\"A\" description=\"key:1:2\"/>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith($"The value at '@key' is '{shownValue}'.");
    }

    [Theory]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public async Task ParseAsync_WithLongAttributeName_ShouldReadItsTextOnlyWhenTheNameFitsARole(int length, bool isRead)
    {
        // Arrange
        string attribute = new('a', length);

        // Act
        CompanionParseResult result = await ParseAsync(Item(Did, $"description=\"key:1:2\" {attribute}=\"key:1:3\""));

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(isRead
            ? ["FoundName - 1/228870261", "description - 1/2", $"{attribute} - 1/3"]
            : ["FoundName - 1/228870261", "description - 1/2"]);
        result.Warnings.Select(warning => warning.Code).ShouldBe(isRead ? [] : ["CatalogImport.TextInUnknownPlace"]);
    }

    [Fact]
    public async Task ParseAsync_WithAttributeNamedLikeOurOwnWordForAName_ShouldTreatThePlaceAsUnknown()
    {
        // Act
        CompanionParseResult result = await ParseAsync(Item(Did, "description=\"key:1:2\" FoundName=\"key:1:3\""));

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["FoundName - 1/228870261", "description - 1/2"]);
        result.Warnings.ShouldHaveSingleItem().UnknownPlace.ShouldBe("@FoundName");
    }

    [Theory]
    [InlineData("description=\"key:1:2\"", "FoundName - 1/228870261")]
    [InlineData("pluralName=\"key:1:2\"", "FoundName - 1/228870261")]
    [InlineData("pluralName=\"key:7:2\" description=\"key:1:2\"", "FoundName - 1/228870261")]
    [InlineData("pluralName=\"key:7:2\" label=\"key:1:2\"", "FoundName - 7/228870261")]
    public async Task ParseAsync_WithItem_ShouldTakeTheNameFromTheFileOfItsDescriptionOrElseOfItsFirstText(
        string texts, string expectedName)
    {
        // Act
        CompanionParseResult result = await ParseAsync(Item(Did, texts));

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem())[0].ShouldBe(expectedName);
    }

    [Fact]
    public async Task ParseAsync_WithItemThatNamesItsNameTextItself_ShouldNotAddThatTextAgain()
    {
        // Act: another file has the same GossipId, and that text is not the name of this item.
        CompanionParseResult result = await ParseAsync(
            Item(Did, "description=\"key:1:2\" rawName=\"key:1:228870261\"")
            + Item(OtherDid, "description=\"key:4:2\" label=\"key:5:228870261\"", "B"));

        // Assert
        result.Entries.Select(entry => string.Join(", ", TextsOf(entry))).ShouldBe(
        [
            "description - 1/2, rawName - 1/228870261",
            "FoundName - 4/228870261, description - 4/2, label - 5/228870261"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithDifferentNamesInOneGameFile_ShouldFindNoNameForAnyItemOfThatFile()
    {
        // Act: the third item has the name of the first one, and the last one stands in a file of its own.
        CompanionParseResult result = await ParseAsync(
            Item(Did, "description=\"key:1:2\"", "Sword")
            + Item(OtherDid, "pluralName=\"key:1:3\"", "Bow")
            + Item(ThirdDid, "description=\"key:1:2\"", "Sword")
            + Item(ThirdDid + 1, "description=\"key:4:2\"", "Bow"));

        // Assert
        result.Entries.Select(entry => TextsOf(entry)[0]).ShouldBe(
            ["description - 1/2", "pluralName - 1/3", "description - 1/2", "FoundName - 4/228870261"]);
    }

    [Theory]
    [InlineData("Cloth Leggings", "Cloth Leggings", true)]
    [InlineData("Cloth Leggings", "Cloth&#10;Leggings", true)]
    [InlineData("Cloth Leggings", "cloth leggings", false)]
    public async Task ParseAsync_WithTwoItemsInOneGameFile_ShouldCompareTheNamesWeStore(
        string firstName, string secondName, bool isOneName)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            Item(Did, "description=\"key:1:2\"", firstName) + Item(OtherDid, "description=\"key:1:2\"", secondName));

        // Assert
        result.Entries.Select(entry => TextsOf(entry)[0]).ShouldBe(
            Enumerable.Repeat(isOneName ? "FoundName - 1/228870261" : "description - 1/2", 2));
    }

    [Fact]
    public async Task ParseAsync_WithItemThatIsLeftOut_ShouldStillFindTheNameOfTheOtherItemInItsFile()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            Item(Did, "description=\"key:1:2\"", name: "") + Item(OtherDid, "description=\"key:1:2\""));

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["FoundName - 1/228870261", "description - 1/2"]);
    }

    [Fact]
    public async Task ParseAsync_WithOneHundredErrors_ShouldNotReadTheRestOfTheFile()
    {
        // Arrange: a parser that kept the whole file would stand at its end.
        string records = string.Concat(Enumerable.Repeat("<item/>", 100));
        using MemoryStream stream = new(Encoding.UTF8.GetBytes($"<items>{records}{new string(' ', 1_000_000)}</items>"));

        // Act
        await CompanionFileParser.ParseAsync(stream, Items, [], CancellationToken.None);

        // Assert
        stream.Position.ShouldBeLessThan(stream.Length);
    }

    private static async Task<CompanionParseResult> ParseFixtureAsync()
    {
        await using FileStream stream = Open("items-sample.xml");

        return await CompanionFileParser.ParseAsync(
            stream, Items, [await ReadCategoryListAsync("ItemClass")], CancellationToken.None);
    }

    private static async Task<CompanionParseResult> ParseAsync(string items)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes($"<items>{items}</items>"));

        return await CompanionFileParser.ParseAsync(stream, Items, [], CancellationToken.None);
    }

    private static string Item(int did, string attributes, string name = "A", string content = "") =>
        $"<item key=\"{did}\" name=\"{name}\" {attributes}>{content}</item>";
}
