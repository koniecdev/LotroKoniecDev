using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

public sealed class CompanionCategoryListReaderTests
{
    private const string ListName = "QuestCategory";
    private const string ListPath = "enums/QuestCategory.xml";
    private const string LabelsPath = "labels/en/enum-QuestCategory.xml";
    private const string GoodList = "<enum><entry code=\"1\" name=\"key:1:2\"/></enum>";
    private const string GoodLabels = "<labels><label key=\"key:1:2\" value=\"Shire\"/></labels>";

    [Theory]
    [InlineData("9", "Hoarhallow")]
    [InlineData("200", "Fangorn")]
    [InlineData("201", "Fangorn")]
    public async Task ReadAsync_WithQuestFixture_ShouldNameTheCode(string code, string expectedName)
    {
        // Act
        CompanionCategoryList list = await CompanionTestFiles.ReadCategoryListAsync(ListName);

        // Assert
        list.Find(code).ShouldNotBeNull().Value.ShouldBe(expectedName);
    }

    [Fact]
    public async Task ReadAsync_WithGoodFiles_ShouldGiveTheListItsName()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(GoodList, GoodLabels);

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Errors.ShouldBeEmpty();
        result.List.ShouldNotBeNull().Name.ShouldBe(ListName);
    }

    [Fact]
    public async Task ReadAsync_WithEntryWhoseNameIsPlainText_ShouldGiveItNoName()
    {
        // Act
        CompanionCategoryList list = await CompanionTestFiles.ReadCategoryListAsync(ListName);

        // Assert
        list.Find("174").ShouldBeNull();
    }

    [Theory]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "")]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "<label key=\"key:1:7\"/>")]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\"\"/>")]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\" \"/>")]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "<label value=\"Bree\"/>")]
    [InlineData("<entry code=\"7\"/>", "<label key=\"\" value=\"Bree\"/>")]
    [InlineData("<entry code=\"7\" name=\"\"/>", "<label key=\"\" value=\"Bree\"/>")]
    [InlineData("<entry code=\"7\" name=\" \"/>", "<label key=\" \" value=\"Bree\"/>")]
    [InlineData("<entry name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\"Bree\"/>")]
    [InlineData("<entry code=\"\" name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\"Bree\"/>")]
    [InlineData("<entry code=\" \" name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\"Bree\"/>")]
    public async Task ReadAsync_WithEntryOrLabelThatIsNotComplete_ShouldGiveNoNameAndNoError(string entry, string label)
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync($"<enum>{entry}</enum>", $"<labels>{label}</labels>");

        // Assert
        result.Errors.ShouldBeEmpty();
        CompanionCategoryList list = result.List.ShouldNotBeNull();
        list.Find("7").ShouldBeNull();
        list.Find(string.Empty).ShouldBeNull();
        list.Find(" ").ShouldBeNull();
    }

    [Theory]
    [InlineData("<other code=\"7\" name=\"key:1:7\"/>", "<label key=\"key:1:7\" value=\"Bree\"/>")]
    [InlineData("<entry code=\"7\" name=\"key:1:7\"/>", "<other key=\"key:1:7\" value=\"Bree\"/>")]
    public async Task ReadAsync_WithElementThatIsNoEntryOrLabel_ShouldNotReadIt(string listElement, string labelsElement)
    {
        // Act
        CompanionCategoryListResult result =
            await ReadAsync($"<enum>{listElement}</enum>", $"<labels>{labelsElement}</labels>");

        // Assert
        result.List.ShouldNotBeNull().Find("7").ShouldBeNull();
    }

    [Fact]
    public async Task ReadAsync_WithSpacesAroundACode_ShouldNameTheCodeWithoutThem()
    {
        // Act
        CompanionCategoryListResult result =
            await ReadAsync("<enum><entry code=\" 1 \" name=\"key:1:2\"/></enum>", GoodLabels);

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Fact]
    public async Task ReadAsync_WithRepeatedCodeAndRepeatedKey_ShouldTakeTheFirstOfEach()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(
            "<enum><entry code=\"1\" name=\"key:1:2\"/><entry code=\"1\" name=\"key:1:3\"/></enum>",
            "<labels><label key=\"key:1:2\" value=\"Shire\"/><label key=\"key:1:2\" value=\"Bree\"/><label key=\"key:1:3\" value=\"Moria\"/></labels>");

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Fact]
    public async Task ReadAsync_WithBlankLabelBeforeAGoodOneOfTheSameKey_ShouldTakeTheGoodOne()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(
            GoodList, "<labels><label key=\"key:1:2\" value=\" \"/><label key=\"key:1:2\" value=\"Shire\"/></labels>");

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("<enum>\n<entry code=\"1\" name=\"key:1:2\"/>\n</labels>", 3)]
    [InlineData("<!DOCTYPE enum><enum/>", 1)]
    [InlineData("<?xml version=\"1.0\" encoding=\"no-such-encoding\"?><enum/>", 1)]
    public async Task ReadAsync_WithBrokenList_ShouldRejectItAndNameTheFileAndTheLine(string list, int expectedLine)
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(list, GoodLabels);

        // Assert
        result.IsRejected.ShouldBeTrue();
        result.List.ShouldBeNull();
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(expectedLine);
        error.Did.ShouldBeNull();
        error.Message.ShouldStartWith($"{ListPath}: The XML is broken: ");
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("<labels>\n<label key=\"key:1:2\" value=\"Shire\"/>\n</enum>", 3)]
    [InlineData("<!DOCTYPE labels><labels/>", 1)]
    public async Task ReadAsync_WithBrokenLabels_ShouldRejectThemAndNameTheFileAndTheLine(string labels, int expectedLine)
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(GoodList, labels);

        // Assert
        result.IsRejected.ShouldBeTrue();
        result.List.ShouldBeNull();
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(expectedLine);
        error.Did.ShouldBeNull();
        error.Message.ShouldStartWith($"{LabelsPath}: The XML is broken: ");
    }

    [Fact]
    public async Task ReadAsync_WithBothFilesBroken_ShouldNameBoth()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync("<enum>", "<labels>");

        // Assert
        result.Errors.Count.ShouldBe(2);
        result.Errors[0].Message.ShouldStartWith($"{ListPath}: ");
        result.Errors[1].Message.ShouldStartWith($"{LabelsPath}: ");
    }

    [Fact]
    public async Task ReadAsync_WithNameOverTheLimit_ShouldRejectItAndNameTheLineOfTheLabel()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(
            GoodList, $"<labels>\n<label key=\"key:1:9\" value=\"Bree\"/>\n{Label("key:1:2", 101)}\n</labels>");

        // Assert
        result.List.ShouldBeNull();
        result.Errors.ShouldBe(
            [new CompanionParseError(3, null, $"{LabelsPath}: The category exceeds maximum length of 100.")]);
    }

    [Fact]
    public async Task ReadAsync_WithNameAtTheLimit_ShouldTakeIt()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(GoodList, $"<labels>{Label("key:1:2", 100)}</labels>");

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe(new string('a', 100));
    }

    [Fact]
    public async Task ReadAsync_WithNameOverTheLimitThatNoCodeUses_ShouldIgnoreIt()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(
            GoodList, $"<labels>{Label("key:1:9", 101)}<label key=\"key:1:2\" value=\"Shire\"/></labels>");

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Fact]
    public async Task ReadAsync_WithRepeatOverTheLimitOfAKeyThatHasItsName_ShouldKeepTheFirstName()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync(
            GoodList, $"<labels><label key=\"key:1:2\" value=\"Shire\"/>{Label("key:1:2", 101)}</labels>");

        // Assert
        result.Errors.ShouldBeEmpty();
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Theory]
    [InlineData(99, 99)]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    public async Task ReadAsync_WithManyNamesOverTheLimit_ShouldReportAtMostOneHundred(int names, int expectedErrors)
    {
        // Arrange
        int[] numbers = [.. Enumerable.Range(1, names)];
        string entries = string.Concat(numbers.Select(number => $"<entry code=\"{number}\" name=\"key:1:{number}\"/>"));
        string labels = string.Concat(numbers.Select(number => Label($"key:1:{number}", 101)));

        // Act
        CompanionCategoryListResult result = await ReadAsync($"<enum>{entries}</enum>", $"<labels>{labels}</labels>");

        // Assert
        result.Errors.Count.ShouldBe(expectedErrors);
    }

    [Fact]
    public async Task ReadAsync_WithOneHundredErrors_ShouldNotReadTheRestOfTheLabels()
    {
        // Arrange
        int[] numbers = [.. Enumerable.Range(1, 100)];
        string entries = string.Concat(numbers.Select(number => $"<entry code=\"{number}\" name=\"key:1:{number}\"/>"));
        string tooLongNames = string.Concat(numbers.Select(number => Label($"key:1:{number}", 101)));
        using MemoryStream list = StreamOf($"<enum>{entries}</enum>");
        using MemoryStream labels = StreamOf($"<labels>{tooLongNames}{new string(' ', 1_000_000)}</labels>");

        // Act
        await CompanionCategoryListReader.ReadAsync(ListName, list, labels, CancellationToken.None);

        // Assert
        labels.Position.ShouldBeLessThan(labels.Length);
    }

    [Theory]
    [InlineData(127, false)]
    [InlineData(128, true)]
    public async Task ReadAsync_WithNestedElements_ShouldStopBelowTheDepthLimit(int levels, bool isRejected)
    {
        // Arrange: the root is on level 0, so an element in this many others is on one level more.
        string nested = $"{string.Concat(Enumerable.Repeat("<a>", levels))}<b/>{string.Concat(Enumerable.Repeat("</a>", levels))}";

        // Act
        CompanionCategoryListResult result = await ReadAsync($"<enum>{nested}</enum>", $"<labels>{nested}</labels>");

        // Assert
        result.IsRejected.ShouldBe(isRejected);
        result.Errors.Count.ShouldBe(isRejected ? 2 : 0);
        result.Errors.ShouldAllBe(error => error.Message.Contains("An element is nested deeper than 128 levels."));
    }

    [Fact]
    public async Task ReadAsync_WithFilesThatGiveNoNames_ShouldNotRejectThem()
    {
        // Act
        CompanionCategoryListResult result = await ReadAsync("<enum/>", "<labels/>");

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.List.ShouldNotBeNull().Find("1").ShouldBeNull();
    }

    [Fact]
    public async Task ReadAsync_WithCancelledToken_ShouldThrow()
    {
        // Arrange
        using MemoryStream list = StreamOf(GoodList);
        using MemoryStream labels = StreamOf(GoodLabels);
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            () => CompanionCategoryListReader.ReadAsync(ListName, list, labels, cancellation.Token));
    }

    [Fact]
    public async Task ReadAsync_WithCancellationInsideTheLabels_ShouldNotReadTheRestOfThem()
    {
        // Arrange
        string content = string.Concat(Enumerable.Repeat("<label/>", 100_000));
        using CancellationTokenSource cancellation = new();
        using MemoryStream list = StreamOf(GoodList);
        using CancellingStream labels = new(Encoding.UTF8.GetBytes($"<labels>{content}</labels>"), cancellation);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            () => CompanionCategoryListReader.ReadAsync(ListName, list, labels, cancellation.Token));

        // Assert
        labels.Position.ShouldBeLessThan(labels.Length);
    }

    [Fact]
    public async Task ReadAsync_WithStreamsThatRefuseASynchronousRead_ShouldReadThem()
    {
        // Arrange
        using AsyncOnlyStream list = new(Encoding.UTF8.GetBytes(GoodList));
        using AsyncOnlyStream labels = new(Encoding.UTF8.GetBytes(GoodLabels));

        // Act
        CompanionCategoryListResult result =
            await CompanionCategoryListReader.ReadAsync(ListName, list, labels, CancellationToken.None);

        // Assert
        result.List.ShouldNotBeNull().Find("1").ShouldNotBeNull().Value.ShouldBe("Shire");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public async Task ReadAsync_WithNoListName_ShouldThrow(string? listName)
    {
        // Arrange
        using MemoryStream list = StreamOf(GoodList);
        using MemoryStream labels = StreamOf(GoodLabels);

        // Act
        ArgumentException exception = await Should.ThrowAsync<ArgumentException>(
            () => CompanionCategoryListReader.ReadAsync(listName!, list, labels, CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("listName");
    }

    [Fact]
    public async Task ReadAsync_WithNullList_ShouldThrow()
    {
        // Arrange
        using MemoryStream labels = StreamOf(GoodLabels);

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => CompanionCategoryListReader.ReadAsync(ListName, null!, labels, CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("list");
    }

    [Fact]
    public async Task ReadAsync_WithNullLabels_ShouldThrow()
    {
        // Arrange
        using MemoryStream list = StreamOf(GoodList);

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => CompanionCategoryListReader.ReadAsync(ListName, list, null!, CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("labels");
    }

    private static async Task<CompanionCategoryListResult> ReadAsync(string listXml, string labelsXml)
    {
        using MemoryStream list = StreamOf(listXml);
        using MemoryStream labels = StreamOf(labelsXml);

        return await CompanionCategoryListReader.ReadAsync(ListName, list, labels, CancellationToken.None);
    }

    private static MemoryStream StreamOf(string xml) => new(Encoding.UTF8.GetBytes(xml));

    private static string Label(string key, int nameLength) =>
        $"<label key=\"{key}\" value=\"{new string('a', nameLength)}\"/>";
}
