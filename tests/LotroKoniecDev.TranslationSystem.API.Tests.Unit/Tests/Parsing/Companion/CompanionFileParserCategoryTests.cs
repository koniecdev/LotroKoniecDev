using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using static LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared.CompanionTestFiles;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

/// <summary>
/// How the parser turns the category number of a record into its English name (spec 0008).
/// </summary>
public sealed class CompanionFileParserCategoryTests
{
    private const string QuestList = "QuestCategory";
    private const string DeedList = "DeedCategory";
    private const int Did = 1879048195;
    private const int OtherDid = 1879048196;
    private const string UnnamedCode = "999";

    private const string NoNameMessage = "A category kept its number, because its list gives no English name for it.";

    [Fact]
    public async Task ParseAsync_WithQuestFixtureAndBothLists_ShouldNameEveryCategory()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList), await ReadCategoryListAsync(DeedList)];

        // Act
        CompanionParseResult result = await ParseFixtureAsync("quests-sample.xml", new QuestRecordMap(), lists);

        // Assert
        CategoriesOf(result).ShouldBe(
        [
            "Shire", "Rushgore", "Angmar", "Outer Gondor: Pinnath Gelin", "Wailing Hills", "Ettenmoors", "Helegrod",
            "Evendim"
        ]);
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithDeedFixtureAndBothLists_ShouldNameEveryCategory()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList), await ReadCategoryListAsync(DeedList)];

        // Act
        CompanionParseResult result = await ParseFixtureAsync("deeds-sample.xml", new DeedRecordMap(), lists);

        // Assert
        CategoriesOf(result).ShouldBe(["Class", "Misty Mountains", "Evendim", "Class"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(QuestList, DeedList)]
    [InlineData(DeedList, QuestList)]
    public async Task ParseAsync_WithNumberThatBothListsHave_ShouldTakeTheNameFromTheListOfItsKind(string first, string second)
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(first), await ReadCategoryListAsync(second)];

        // Act
        CompanionParseResult quests = await ParseQuestsAsync(Quest(Did, "category=\"9\""), lists);
        CompanionParseResult deeds = await ParseAsync(
            $"<deeds><deed id=\"{Did}\" name=\"A\" rawName=\"key:1:2\" category=\"9\"/></deeds>", new DeedRecordMap(), lists);

        // Assert
        CategoriesOf(quests).ShouldBe(["Hoarhallow"]);
        CategoriesOf(deeds).ShouldBe(["Class"]);
    }

    [Fact]
    public async Task ParseAsync_WithDeedsAndOnlyTheQuestList_ShouldKeepTheNumbersWithoutAWarning()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseFixtureAsync("deeds-sample.xml", new DeedRecordMap(), lists);

        // Assert
        CategoriesOf(result).ShouldBe(["9", "4", "12", "9"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithNoLists_ShouldKeepTheNumbersWithoutAWarning()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync("quests-sample.xml", new QuestRecordMap(), []);

        // Assert
        CategoriesOf(result).ShouldBe(["22", "148", "47", "418", "144", "26", "48", "19"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithCodesThatHaveNoName_ShouldKeepTheNumbersWithOneCountedWarning()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];
        string records =
            $"{Quest(Did, $"category=\"{UnnamedCode}\"")}{Quest(OtherDid, "category=\"174\"")}{Quest(OtherDid + 1, "category=\"22\"")}";

        // Act
        CompanionParseResult result = await ParseQuestsAsync(records, lists);

        // Assert
        CategoriesOf(result).ShouldBe([UnnamedCode, "174", "Shire"]);
        result.Warnings.ShouldBe([new CompanionParseWarning("CatalogImport.CategoryWithoutName", NoNameMessage, 2, Did)]);
    }

    [Fact]
    public async Task ParseAsync_WithQuestWhoseCodeIsZero_ShouldKeepItLikeAnyOtherNumber()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act: only the list of the items calls 0 "no category".
        CompanionParseResult result = await ParseQuestsAsync(Quest(Did, "category=\"0\""), lists);

        // Assert
        CategoriesOf(result).ShouldBe(["0"]);
        result.Warnings.ShouldBe([new CompanionParseWarning("CatalogImport.CategoryWithoutName", NoNameMessage, 1, Did)]);
    }

    [Fact]
    public async Task ParseAsync_WithDeedWhoseCodeIsZero_ShouldKeepItLikeAnyOtherNumber()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(DeedList)];

        // Act: only the list of the items calls 0 "no category".
        CompanionParseResult result = await ParseAsync(
            $"<deeds><deed id=\"{Did}\" name=\"A\" rawName=\"key:1:2\" category=\"0\"/></deeds>", new DeedRecordMap(), lists);

        // Assert
        CategoriesOf(result).ShouldBe(["0"]);
        result.Warnings.ShouldBe([new CompanionParseWarning("CatalogImport.CategoryWithoutName", NoNameMessage, 1, Did)]);
    }

    [Fact]
    public async Task ParseAsync_WithTwoCodesThatShareAKey_ShouldNameBoth()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseQuestsAsync(
            $"{Quest(Did, "category=\"200\"")}{Quest(OtherDid, "category=\"201\"")}", lists);

        // Assert
        CategoriesOf(result).ShouldBe(["Fangorn", "Fangorn"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithSpacesAroundTheNumber_ShouldStillNameTheCategory()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseQuestsAsync(Quest(Did, "category=\" 22 \""), lists);

        // Assert
        CategoriesOf(result).ShouldBe(["Shire"]);
        result.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("category=\"\"")]
    [InlineData("category=\" \"")]
    public async Task ParseAsync_WithNoCategoryAndAList_ShouldLeaveItEmptyWithoutAWarning(string attribute)
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseQuestsAsync(Quest(Did, attribute), lists);

        // Assert
        result.Entries.ShouldHaveSingleItem().Category.ShouldBeNull();
        result.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("name=\"A\"", "CatalogImport.RecordWithoutTexts", "A record with no texts was left out.")]
    [InlineData("rawName=\"key:1:2\"", "CatalogImport.RecordWithoutName", "A record with no name was left out.")]
    public async Task ParseAsync_WithLeftOutRecordWhoseCodeHasNoName_ShouldWarnOnlyThatItWasLeftOut(
        string attribute,
        string expectedCode,
        string expectedMessage)
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseQuestsAsync(
            $"<quest id=\"{Did}\" {attribute} category=\"{UnnamedCode}\"/>", lists);

        // Assert
        result.Warnings.ShouldBe([new CompanionParseWarning(expectedCode, expectedMessage, 1, Did)]);
    }

    [Fact]
    public async Task ParseAsync_WithEveryKindOfWarning_ShouldListTheCategoriesAfterTheLeftOutRecords()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];
        string records =
            $"{Quest(Did, $"note=\"key:1:3\" category=\"{UnnamedCode}\"")}<quest id=\"{OtherDid}\" name=\"A\"/>";

        // Act
        CompanionParseResult result = await ParseQuestsAsync(records, lists);

        // Assert
        result.Warnings.Select(warning => warning.Message).ShouldBe(
        [
            "A record with no texts was left out.",
            NoNameMessage,
            "Text at '@note' was not read, because this place is unknown."
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithCategoryNumberOverTheLimitAndAList_ShouldRejectTheFile()
    {
        // Arrange
        CompanionCategoryList[] lists = [await ReadCategoryListAsync(QuestList)];

        // Act
        CompanionParseResult result = await ParseQuestsAsync(Quest(Did, $"category=\"{new string('9', 101)}\""), lists);

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldBe("The category exceeds maximum length of 100.");
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithTwoListsOfTheSameName_ShouldThrow()
    {
        // Arrange
        CompanionCategoryList list = await ReadCategoryListAsync(QuestList);

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(() => ParseQuestsAsync(Quest(Did, ""), [list, list]));
    }

    [Fact]
    public async Task ParseAsync_WithNullLists_ShouldThrow()
    {
        // Act
        ArgumentNullException exception =
            await Should.ThrowAsync<ArgumentNullException>(() => ParseQuestsAsync(Quest(Did, ""), null!));

        // Assert
        exception.ParamName.ShouldBe("categoryLists");
    }

    private static async Task<CompanionParseResult> ParseFixtureAsync(
        string fileName,
        ICompanionRecordMap recordMap,
        IReadOnlyCollection<CompanionCategoryList> lists)
    {
        await using FileStream stream = Open(fileName);

        return await CompanionFileParser.ParseAsync(stream, recordMap, lists, CancellationToken.None);
    }

    private static Task<CompanionParseResult> ParseQuestsAsync(
        string records,
        IReadOnlyCollection<CompanionCategoryList> lists) =>
        ParseAsync($"<quests>{records}</quests>", new QuestRecordMap(), lists);

    private static async Task<CompanionParseResult> ParseAsync(
        string xml,
        ICompanionRecordMap recordMap,
        IReadOnlyCollection<CompanionCategoryList> lists)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(xml));

        return await CompanionFileParser.ParseAsync(stream, recordMap, lists, CancellationToken.None);
    }

    private static string Quest(int did, string attributes) =>
        $"<quest id=\"{did}\" name=\"A quest\" rawName=\"key:1:2\" {attributes}/>";

    private static IReadOnlyList<string?> CategoriesOf(CompanionParseResult result) =>
        [.. result.Entries.Select(entry => entry.Category?.Value)];
}
