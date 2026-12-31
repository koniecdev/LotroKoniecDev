using System.Globalization;
using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using static LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared.CompanionTestFiles;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

/// <summary>
/// <c>quests-sample.xml</c> holds eight real quests of the LOTRO Companion data, cut down to the parts these
/// tests need, in the layout of the real file.
/// </summary>
public sealed class CompanionFileParserTests
{
    private const int Did = 1879048195;
    private const int OtherDid = 1879048196;
    private const int ThirdDid = 1879048197;
    private const string NameToken = "key:620767095:228870261";
    private const string LevelError =
        "The level at '@level' is not a whole number from -2147483648 to 2147483647";

    public static TheoryData<string> RecordsThatStopEarly => new()
    {
        "<quest id=\"none\"><a><b/></a></quest>",
        $"<quest id=\"{Did}\">{Nested(101, "<b/>")}</quest>"
    };

    [Fact]
    public async Task ParseAsync_WithGoldenFixture_ShouldReadEveryQuestInFileOrderWithoutWarnings()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Errors.ShouldBeEmpty();
        result.Warnings.ShouldBeEmpty();
        result.Entries.Select(entry => entry.Did.Value).ShouldBe(
            [1879048195, 1879228327, 1879102414, 1879468305, 1879230418, 1879093514, 1879189685, 1879088815]);
    }

    [Fact]
    public async Task ParseAsync_WithBirdAndBaby_ShouldReadItsFieldsAndTexts()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        CatalogEntry entry = EntryOf(result, 1879048195);
        entry.Kind.ShouldBe(CatalogKind.Quest);
        entry.Name.Value.ShouldBe("The Bird and Baby");
        entry.Category.ShouldNotBeNull().Value.ShouldBe("22");
        entry.Level.ShouldBe(7);
        TextsOf(entry).ShouldBe(
        [
            "Name - 620767095/228870261",
            "Description - 620767095/54354734",
            "Bestowal - 620767095/218649169",
            "Objective 1 620767095/94621393",
            "ObjectiveDialog 1 620767095/218649170",
            "ObjectiveProgress 1 620767095/22075073",
            "ObjectiveProgress 1 620767095/22075074"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithFailureTextBeforeTheObjectives_ShouldKeepItWithoutAnObjectiveNumber()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879228327)).ShouldBe(
        [
            "Name - 620893423/228870261",
            "Description - 620893423/54354734",
            "ObjectiveProgress - 620893423/22075076",
            "Objective 1 620893423/94621393",
            "ObjectiveDialog 1 620893423/218649169",
            "ObjectiveProgress 1 620893423/22075073",
            "Objective 2 620893423/94621394",
            "ObjectiveProgress 2 620893423/22075074",
            "Objective 3 620893423/94621395",
            "ObjectiveDialog 3 620893423/218649170",
            "ObjectiveProgress 3 620893423/22075075",
            "EndDialog - 620893423/218649171"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithBillboardAndCompletionComments_ShouldReadThemWithTheirRoles()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879102414)).ShouldBe(
        [
            "Name - 620800120/228870261",
            "Description - 620800120/54354734",
            "Bestowal - 620800120/218649169",
            "Objective 1 620800120/94621393",
            "ObjectiveProgress 1 620800120/22075073",
            "Billboard 1 620800120/22075074",
            "ObjectiveDialog 1 620800120/63183937",
            "Objective 2 620800120/94621394",
            "ObjectiveDialog 2 620800120/218649170",
            "CompletionComment - 620800120/63183938",
            "CompletionComment - 620800120/63183939"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithProgressTextsDeepInsideAnObjective_ShouldGiveThemItsNumber()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879468305)).ShouldBe(
        [
            "Name - 621079563/149027559",
            "Description - 621079563/24695223",
            "Bestowal - 621079563/162883653",
            "Objective 1 621079563/246419841",
            "ObjectiveProgress 1 621079563/111477313",
            "ObjectiveProgress 1 621079563/111477361",
            "Objective 2 621079563/246419890",
            "ObjectiveDialog 2 621079563/162883656",
            "ObjectiveProgress 2 621079563/49286896",
            "ObjectiveProgress 2 621079563/111477321"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithTheSameTextInTwoObjectives_ShouldKeepBoth()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879230418)).ShouldBe(
        [
            "Name - 620895125/228870261",
            "Description - 620895125/54354734",
            "Bestowal - 620895125/218649169",
            "Objective 1 620895125/94621393",
            "ObjectiveProgress 1 620895125/22075073",
            "ObjectiveDialog 1 620895125/63183937",
            "Objective 2 620895125/94621394",
            "ObjectiveProgress 2 620895125/22075074",
            "Objective 3 620895125/94621395",
            "ObjectiveDialog 3 620895125/218649170",
            "ObjectiveProgress 3 620895125/22075074",
            "Objective 4 620895125/94621396",
            "ObjectiveProgress 4 620895125/22075075",
            "ObjectiveDialog 4 620895125/63183938",
            "Objective 5 620895125/94621397",
            "ObjectiveProgress 5 620895125/22075076",
            "Objective 6 620895125/94621398",
            "ObjectiveDialog 6 620895125/218649171",
            "ObjectiveProgress 6 620895125/22075076"
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithQuestArc_ShouldLeaveItOut()
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        TextsOf(EntryOf(result, 1879088815)).ShouldBe(
        [
            "Name - 620790950/228870261",
            "Description - 620790950/54354734",
            "Objective 1 620790950/94621393",
            "ObjectiveProgress 1 620790950/22075073"
        ]);
    }

    [Theory]
    [InlineData(1879093514, -1)]
    [InlineData(1879189685, -2)]
    public async Task ParseAsync_WithLevelBelowZero_ShouldKeepTheCode(int did, int expectedLevel)
    {
        // Act
        CompanionParseResult result = await ParseFixtureAsync();

        // Assert
        EntryOf(result, did).Level.ShouldBe(expectedLevel);
    }

    [Fact]
    public async Task ParseAsync_WithNothingBetweenTheRecords_ShouldReadEveryRecord()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did)}{Quest(OtherDid)}{Quest(OtherDid + 1)}</quests>");

        // Assert
        result.Entries.Select(entry => entry.Did.Value).ShouldBe([Did, OtherDid, OtherDid + 1]);
    }

    [Theory]
    [InlineData("<quests/>")]
    [InlineData("<quests></quests>")]
    [InlineData("<deeds><deed id=\"1879048195\" name=\"A deed\" rawName=\"key:620767095:228870261\"/></deeds>")]
    public async Task ParseAsync_WithNoQuestInTheFile_ShouldGiveNoEntriesAndNoErrors(string xml)
    {
        // Act
        CompanionParseResult result = await ParseAsync(xml);

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Entries.ShouldBeEmpty();
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithProcessingInstructionNamedLikeTheRecord_ShouldSkipIt()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests><?quest id=\"{OtherDid}\"?>{Quest(Did)}</quests>");

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(Did);
    }

    [Theory]
    [InlineData("7")]
    [InlineData("0")]
    public async Task ParseAsync_WithObjectiveNumberThatIsNotThePosition_ShouldKeepTheNumberOfTheFile(string index)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, $"<objectives><objective index=\"{index}\" text=\"key:1:2\"/></objectives>")}</quests>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767095/228870261", $"Objective {index} 1/2"]);
    }

    [Fact]
    public async Task ParseAsync_WithFailureTextAfterTheObjectives_ShouldKeepItWithoutAnObjectiveNumber()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"""
             <quests>{Quest(Did,
                 "<objectives><objective index=\"1\" text=\"key:1:2\"/>"
                 + "<failureConditions><monsterDied progressOverride=\"key:1:3\"/></failureConditions></objectives>")}</quests>
             """);

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(
            ["Name - 620767095/228870261", "Objective 1 1/2", "ObjectiveProgress - 1/3"]);
    }

    [Fact]
    public async Task ParseAsync_WithElementNamedAlmostLikeAnObjective_ShouldKeepItsTextWithoutAnObjectiveNumber()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, "<objectives><objective index=\"1\"/><objectiveGroup progressOverride=\"key:1:2\"/></objectives>")}</quests>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767095/228870261", "ObjectiveProgress - 1/2"]);
    }

    [Theory]
    [InlineData("rawName", "The Bird and Baby", "@rawName")]
    [InlineData("rawName", "key:620767095", "@rawName")]
    [InlineData("description", "key:0:1", "@description")]
    public async Task ParseAsync_WithUnreadableTextKey_ShouldRejectTheFileAndNameThePlace(
        string attributeName, string value, string expectedPlace)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"""
             <quests>
             {Quest(OtherDid)}
             <quest id="{Did}" name="A quest" {attributeName}="{value}"/>
             </quests>
             """);

        // Assert
        result.IsRejected.ShouldBeTrue();
        result.Entries.ShouldBeEmpty();
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(3);
        error.Did.ShouldBe(Did);
        error.Message.ShouldBe($"The text at '{expectedPlace}' is not key:<number>:<number>, or a number is out of range: '{value}'.");
    }

    [Theory]
    [InlineData("<bestower text=\"x\"/>", "bestower/@text")]
    [InlineData("<objectives><objective index=\"1\" text=\"x\"/></objectives>", "objectives/objective/@text")]
    [InlineData("<objectives><objective index=\"1\" billboardOverride=\"x\"/></objectives>", "objectives/objective/@billboardOverride")]
    [InlineData("<objectives><objective index=\"1\"><dialog text=\"x\"/></objective></objectives>", "objectives/objective/dialog/@text")]
    [InlineData("<objectives><objective index=\"1\"><a><b progressOverride=\"x\"/></a></objective></objectives>", "objectives/objective/a/b/@progressOverride")]
    [InlineData("<endDialog text=\"x\"/>", "endDialog/@text")]
    [InlineData("<completionComment><text text=\"x\"/></completionComment>", "completionComment/text/@text")]
    public async Task ParseAsync_WithPlainTextAtAKnownPlace_ShouldRejectTheFileAndNameThePlace(string content, string expectedPlace)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, content)}</quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldStartWith($"The text at '{expectedPlace}' is not key:<number>:<number>");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ParseAsync_WithBlankValueAtAKnownPlace_ShouldReadTheRecordWithoutThatText(string value)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, $"<objectives><objective index=\"1\"><compoundEvent progressOverride=\"{value}\"/></objective></objectives>")}</quests>");

        // Assert
        result.Warnings.ShouldBeEmpty();
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767095/228870261"]);
    }

    [Theory]
    [InlineData(100, "")]
    [InlineData(101, "…")]
    public async Task ParseAsync_WithLongUnreadableTextKey_ShouldShowAtMostOneHundredCharacters(int length, string expectedEnding)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" name=\"A quest\" rawName=\"{new string('x', length)}\"/></quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith($": '{new string('x', 100)}{expectedEnding}'.");
    }

    [Theory]
    [InlineData("<quest id=\"{0}\"/>")]
    [InlineData("<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\" level=\"{0}\"/>")]
    [InlineData("<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\"><objectives><objective index=\"{0}\"/></objectives></quest>")]
    public async Task ParseAsync_WithLongUnreadableNumber_ShouldShowAtMostOneHundredCharacters(string recordFormat)
    {
        // Arrange
        string record = recordFormat.Replace("{0}", new string('x', 101), StringComparison.Ordinal);

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{record}</quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith($" '{new string('x', 100)}…'.");
    }

    [Fact]
    public async Task ParseAsync_WithEmojiAtTheCut_ShouldNotLeaveHalfOfIt()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" name=\"A quest\" rawName=\"{new string('x', 99)}😀abc\"/></quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith($": '{new string('x', 99)}…'.");
    }

    [Fact]
    public async Task ParseAsync_WithEmojiThatEndsAtTheCut_ShouldKeepIt()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" name=\"A quest\" rawName=\"{new string('x', 98)}😀abc\"/></quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith($": '{new string('x', 98)}😀…'.");
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("id=\"\"", "")]
    [InlineData("id=\"abc\"", "abc")]
    [InlineData("id=\"-1879048195\"", "-1879048195")]
    [InlineData("id=\"99999999999\"", "99999999999")]
    public async Task ParseAsync_WithMissingOrNonNumericId_ShouldRejectTheFile(string idAttribute, string shownValue)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>\n<quest {idAttribute} name=\"A quest\" rawName=\"{NameToken}\"/></quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(2);
        error.Did.ShouldBeNull();
        error.Message.ShouldBe($"The DID must be a number from 1879048192 to 2147483647. The value at '@id' is '{shownValue}'.");
    }

    [Fact]
    public async Task ParseAsync_WithIdOutsideTheAllowedRange_ShouldRejectTheFile()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(1879048191)}</quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBeNull();
        error.Message.ShouldBe("The DID must be a number from 1879048192 to 2147483647. The value at '@id' is '1879048191'.");
    }

    [Fact]
    public async Task ParseAsync_WithUnreadableIdAndOtherErrorsInOneRecord_ShouldReportOnlyTheId()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            "<quests><quest id=\"none\" name=\"A quest\" rawName=\"x\" level=\"x\"/></quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith("The value at '@id' is 'none'.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("level=\"\"")]
    [InlineData("level=\" \"")]
    public async Task ParseAsync_WithNoLevel_ShouldReadTheQuestWithoutOne(string levelAttribute)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, attributes: levelAttribute)}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem().Level.ShouldBeNull();
    }

    [Theory]
    [InlineData("seven")]
    [InlineData("7.5")]
    [InlineData("99999999999")]
    public async Task ParseAsync_WithNonNumericLevel_ShouldRejectTheFile(string level)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, attributes: $"level=\"{level}\"")}</quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldBe($"The level at '@level' is not a whole number from -2147483648 to 2147483647: '{level}'.");
    }

    [Fact]
    public async Task ParseAsync_WithNonNumericLevelOnAMachineInAnotherLanguage_ShouldWriteAPlainMinusSign()
    {
        // Arrange
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CompanionParseResult result;

        // Act
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            result = await ParseAsync($"<quests>{Quest(Did, attributes: "level=\"x\"")}</quests>");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldContain("from -2147483648 to 2147483647");
    }

    [Theory]
    [InlineData("")]
    [InlineData("category=\"\"")]
    [InlineData("category=\" \"")]
    public async Task ParseAsync_WithNoCategory_ShouldReadTheQuestWithoutOne(string categoryAttribute)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, attributes: categoryAttribute)}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem().Category.ShouldBeNull();
    }

    [Fact]
    public async Task ParseAsync_WithTooLongCategory_ShouldRejectTheFile()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, attributes: $"category=\"{new string('1', 101)}\"")}</quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldContain("Category");
    }

    [Fact]
    public async Task ParseAsync_WithTooLongName_ShouldRejectTheFile()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" name=\"{new string('a', 257)}\" rawName=\"{NameToken}\"/></quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldContain("Name");
    }

    [Theory]
    [InlineData("")]
    [InlineData("index=\"\"")]
    [InlineData("index=\"first\"")]
    [InlineData("index=\"-1\"")]
    [InlineData("index=\"2147483648\"")]
    public async Task ParseAsync_WithUnreadableObjectiveNumber_ShouldRejectTheFileOnce(string indexAttribute)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"""
             <quests>{Quest(Did,
                 $"<objectives><objective {indexAttribute} text=\"key:1:2\"><dialog text=\"key:1:3\"/></objective></objectives>")}</quests>
             """);

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldStartWith("The objective number at 'objectives/objective/@index' is not a whole number from 0 to 2147483647: '");
    }

    [Fact]
    public async Task ParseAsync_WithErrorsInManyPlaces_ShouldCollectThemInFileOrder()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"""
             <quests>
             <quest id="none"/>
             {Quest(Did, "<bestower text=\"a\"/><endDialog text=\"b\"/>", "level=\"x\"")}
             {Quest(OtherDid)}
             {Quest(ThirdDid, "<endDialog text=\"c\"/>")}
             </quests>
             """);

        // Assert
        result.Entries.ShouldBeEmpty();
        result.Errors.Select(error => (error.LineNumber, error.Did)).ShouldBe(
            [(2, null), (3, Did), (3, Did), (3, Did), (5, ThirdDid)]);
    }

    [Fact]
    public async Task ParseAsync_WithErrorsOnLaterLinesOfARecord_ShouldNameTheLineWhereTheRecordStarts()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>\n<quest id=\"{Did}\" name=\"A quest\" rawName=\"{NameToken}\">\n<objectives>\n"
            + "<objective index=\"first\" text=\"plain\"/>\n</objectives>\n<endDialog text=\"plain\"/>\n</quest>\n</quests>");

        // Assert
        result.Errors.Select(error => error.LineNumber).ShouldBe([2, 2, 2]);
    }

    [Theory]
    [InlineData(99, 99)]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    public async Task ParseAsync_WithManyBrokenRecords_ShouldStopAtOneHundredErrors(int brokenRecords, int expectedErrors)
    {
        // Arrange
        string records = string.Concat(Enumerable.Repeat("<quest/>\n", brokenRecords));

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>\n{records}</quests>");

        // Assert
        result.Errors.Count.ShouldBe(expectedErrors);
        result.Errors[^1].LineNumber.ShouldBe(expectedErrors + 1);
    }

    [Fact]
    public async Task ParseAsync_WithManyErrorsInOneRecord_ShouldStopAtOneHundredErrors()
    {
        // Arrange
        string content = string.Concat(Enumerable.Repeat("<bestower text=\"x\"/>", 101));

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, content)}</quests>");

        // Assert
        result.Errors.Count.ShouldBe(100);
    }

    [Fact]
    public async Task ParseAsync_WithOneHundredErrors_ShouldNotReadTheRestOfTheFile()
    {
        // Arrange
        string records = string.Concat(Enumerable.Repeat("<quest/>", 100));
        using MemoryStream stream = new(Encoding.UTF8.GetBytes($"<quests>{records}{new string(' ', 1_000_000)}</quests>"));

        // Act
        await CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], CancellationToken.None);

        // Assert
        stream.Position.ShouldBeLessThan(stream.Length);
    }

    [Fact]
    public async Task ParseAsync_WithRecordsThatHaveNoTexts_ShouldLeaveThemOutWithOneCountedWarning()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" name=\"A\"/><quest id=\"{OtherDid}\"/>{Quest(OtherDid + 1)}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(OtherDid + 1);
        result.Warnings.ShouldBe([new CompanionParseWarning(
            "CatalogImport.RecordWithoutTexts", "A record with no texts was left out.", 2, Did)]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("name=\"\"")]
    [InlineData("name=\" \"")]
    public async Task ParseAsync_WithRecordThatHasNoName_ShouldLeaveItOutWithAWarning(string nameAttribute)
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests><quest id=\"{Did}\" {nameAttribute} rawName=\"{NameToken}\"/>{Quest(OtherDid)}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(OtherDid);
        result.Warnings.ShouldBe([new CompanionParseWarning(
            "CatalogImport.RecordWithoutName", "A record with no name was left out.", 1, Did)]);
    }

    [Fact]
    public async Task ParseAsync_WithTextInAnUnknownPlace_ShouldWarnOncePerPlaceWithACount()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"""
             <quests>
             {Quest(Did, "<reward note=\"key:1:2\"/>")}
             {Quest(OtherDid, "<reward note=\"key:1:3\"/><objectives><objective index=\"1\" loreOverride=\"key:1:4\"/></objectives>")}
             </quests>
             """);

        // Assert
        result.Entries.SelectMany(TextsOf).ShouldBe(["Name - 620767095/228870261", "Name - 620767095/228870261"]);
        result.Warnings.ShouldBe(
        [
            new CompanionParseWarning(
                "CatalogImport.TextInUnknownPlace",
                "Text at 'reward/@note' was not read, because this place is unknown.",
                2,
                Did,
                "reward/@note"),
            new CompanionParseWarning(
                "CatalogImport.TextInUnknownPlace",
                "Text at 'objectives/objective/@loreOverride' was not read, because this place is unknown.",
                1,
                OtherDid,
                "objectives/objective/@loreOverride")
        ]);
    }

    [Fact]
    public async Task ParseAsync_WithProgressTextOutsideTheObjectives_ShouldTreatThePlaceAsUnknown()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, "<reward progressOverride=\"key:1:2\"/>")}</quests>");

        // Assert
        result.Warnings.ShouldHaveSingleItem().Message.ShouldContain("'reward/@progressOverride'");
    }

    [Theory]
    [InlineData("key:1:2:3")]
    [InlineData("key:0:5")]
    [InlineData("key:")]
    public async Task ParseAsync_WithUnreadableTextKeyInAnUnknownPlace_ShouldWarn(string value)
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, $"<reward note=\"{value}\"/>")}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem();
        result.Warnings.ShouldHaveSingleItem().Message.ShouldContain("'reward/@note'");
    }

    [Fact]
    public async Task ParseAsync_WithPlainTextInAnUnknownPlace_ShouldNotWarn()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, "<reward note=\"A monkey:1:2\"/>")}</quests>");

        // Assert
        result.Entries.ShouldHaveSingleItem();
        result.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseAsync_WithUnknownPlaceThatHasAVeryLongName_ShouldShortenItInTheWarning()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, $"<a {new string('b', 500)}=\"key:1:2\"/>")}</quests>");

        // Assert
        CompanionParseWarning warning = result.Warnings.ShouldHaveSingleItem();
        warning.Message.ShouldBe($"Text at 'a/@{new string('b', 97)}…' was not read, because this place is unknown.");
        warning.UnknownPlace.ShouldBe($"a/@{new string('b', 97)}…");
    }

    [Fact]
    public async Task ParseAsync_WithAttributeWhoseNameOnlyEndsLikeAProgressText_ShouldTreatThePlaceAsUnknown()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, "<objectives><objective index=\"1\"><npcTalk billboardProgressOverride=\"key:1:2\"/></objective></objectives>")}</quests>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767095/228870261"]);
        result.Warnings.ShouldHaveSingleItem().Message.ShouldContain("'objectives/objective/npcTalk/@billboardProgressOverride'");
    }

    [Fact]
    public async Task ParseAsync_WithPathAsLongAsTheLimit_ShouldReadTheTextsOfTheElement()
    {
        // Arrange
        string elementName = new('a', CompanionRecordMapper.MaxPathLength - "objectives/".Length);

        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did, $"<objectives><{elementName} progressOverride=\"key:1:2\">words</{elementName}></objectives>")}</quests>");

        // Assert
        TextsOf(result.Entries.ShouldHaveSingleItem()).ShouldBe(["Name - 620767095/228870261", "ObjectiveProgress - 1/2"]);
    }

    [Fact]
    public async Task ParseAsync_WithPathLongerThanTheLimit_ShouldRejectTheFile()
    {
        // Arrange
        string elementName = new('a', CompanionRecordMapper.MaxPathLength + 1);

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, $"<{elementName} note=\"key:1:2\"/>")}</quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.Did.ShouldBe(Did);
        error.Message.ShouldBe($"The path of an element is longer than 200 characters: '{new string('a', 100)}…'.");
    }

    [Fact]
    public async Task ParseAsync_WithThousandsOfNestedElementsInARecord_ShouldNameThePathAndThenTheDepth()
    {
        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, Nested(50_000, string.Empty))}</quests>");

        // Assert
        result.Errors.Count.ShouldBe(2);
        result.Errors[0].Message.ShouldStartWith("The path of an element is longer than 200 characters: 'a/a/a/");
        result.Errors[1].Message.ShouldStartWith("The XML is broken: An element is nested deeper than 128 levels.");
    }

    [Theory]
    [InlineData(127, false)]
    [InlineData(128, true)]
    public async Task ParseAsync_WithElementsNestedOutsideARecord_ShouldStopBelowTheDepthLimit(int levels, bool isRejected)
    {
        // Act: the root is on level 0, so an element in this many others is on one level more.
        CompanionParseResult result = await ParseAsync($"<quests>\n{Nested(levels, "<b/>")}{Quest(Did)}</quests>");

        // Assert
        result.IsRejected.ShouldBe(isRejected);
        result.Errors.Select(error => (error.LineNumber, error.Did)).ShouldBe(isRejected ? [(2, null)] : []);
    }

    [Fact]
    public async Task ParseAsync_WithTheSameIdInTwoRecords_ShouldRejectTheFileAndNameTheSecondOne()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>\n{Quest(Did)}\n{Quest(OtherDid)}\n{Quest(Did)}\n</quests>");

        // Assert
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        (error.LineNumber, error.Did).ShouldBe((4, Did));
        error.Message.ShouldBe("An earlier record of this file has the same id.");
    }

    [Fact]
    public async Task ParseAsync_WithTheIdOfARecordThatIsLeftOut_ShouldTakeTheOneThatStays()
    {
        // Act: the first record has no texts, so it is no entry.
        CompanionParseResult result = await ParseAsync($"<quests><quest id=\"{Did}\" name=\"No texts\"/>{Quest(Did)}</quests>");

        // Assert
        result.IsRejected.ShouldBeFalse();
        result.Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(Did);
    }

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(1_001, true)]
    [InlineData(1_002, true)]
    public async Task ParseAsync_WithManyTextsInOneRecord_ShouldStopAboveTheLimitAndGoOnWithTheNextRecord(int texts, bool isRejected)
    {
        // Arrange: the name is one of the texts.
        string content = string.Concat(Enumerable.Repeat("<endDialog text=\"key:1:2\"/>", texts - 1));

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, content)}{Quest(OtherDid, "", "level=\"x\"")}</quests>");

        // Assert: the second record is refused for its level, so it was read.
        result.Errors.Select(error => (error.Did, error.Message.Split(':')[0])).ShouldBe(isRejected
            ? [(Did, "The record has more than 1000 texts."), (OtherDid, LevelError)]
            : [(OtherDid, LevelError)]);
    }

    [Theory]
    [InlineData(500, 0, 0)]
    [InlineData(501, 0, 1)]
    [InlineData(501, 2, 1)]
    public async Task ParseAsync_WithManyRowsInOneFile_ShouldStopAtTheFirstRecordAboveTheLimit(
        int textsOfTheLastOne, int recordsAfterIt, int expectedErrors)
    {
        // Arrange: a record is one row, and so is each of its texts, the name included. The first 499 records have
        // 1,001 rows each, so 501 rows are left.
        string quests = string.Concat(Enumerable.Range(0, 500 + recordsAfterIt).Select(index =>
        {
            int texts = index is 499 ? textsOfTheLastOne : 1_000;
            return $"{Quest(Did + index, string.Concat(Enumerable.Repeat("<endDialog text=\"key:1:2\"/>", texts - 1)))}\n";
        }));

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>\n{quests}</quests>");

        // Assert
        result.Errors.Select(error => (error.LineNumber, error.Did, error.Message)).ShouldBe(
            Enumerable.Repeat((501, (int?)(Did + 499), "The file has more than 500000 entries and texts."), expectedErrors));
    }

    [Theory]
    [MemberData(nameof(RecordsThatStopEarly))]
    public async Task ParseAsync_WithRecordThatStopsEarly_ShouldGoOnWithTheNextRecordAndReadOnlyAsynchronously(string record)
    {
        // Arrange
        using AsyncOnlyStream stream = new(Encoding.UTF8.GetBytes($"<quests>{record}<quest id=\"next\"/></quests>"));

        // Act
        CompanionParseResult result = await CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], CancellationToken.None);

        // Assert
        result.Errors.Count.ShouldBe(2);
        result.Errors[1].Message.ShouldEndWith("The value at '@id' is 'next'.");
    }

    [Fact]
    public async Task ParseAsync_WithBadIdAndXmlBrokenInsideTheSameRecord_ShouldReportBoth()
    {
        // Act
        CompanionParseResult result = await ParseAsync("<quests>\n<quest id=\"none\">\n<bestower></quest></quests>");

        // Assert
        result.Errors.Select(error => error.LineNumber).ShouldBe([2, 3]);
        result.Errors[1].Message.ShouldStartWith("The XML is broken: ");
    }

    [Fact]
    public async Task ParseAsync_WithRecordInsideARecordThatStopsEarly_ShouldReportOnlyTheOuterRecord()
    {
        // Act
        CompanionParseResult result = await ParseAsync("<quests><quest id=\"outer\"><quest id=\"inner\"/></quest></quests>");

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldEndWith("The value at '@id' is 'outer'.");
    }

    [Fact]
    public async Task ParseAsync_WithMoreThanOneHundredUnknownPlaces_ShouldWarnAboutTheFirstOneHundred()
    {
        // Arrange
        string content = string.Concat(Enumerable.Range(1, 101).Select(number => $"<place{number} note=\"key:1:2\"/>"));

        // Act
        CompanionParseResult result = await ParseAsync($"<quests>{Quest(Did, content)}{Quest(OtherDid, content)}</quests>");

        // Assert
        result.Warnings.Count.ShouldBe(100);
        result.Warnings.ShouldAllBe(warning => warning.Count == 2);
        result.Warnings[^1].Message.ShouldContain("'place100/@note'");
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    [InlineData("not xml", 1)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\"/>", 2)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\"/>\n<quest id=\"18790", 3)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\"/></deeds>", 2)]
    [InlineData("<!DOCTYPE quests><quests><quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\"/></quests>", 1)]
    [InlineData("<?xml version=\"1.0\" encoding=\"no-such-encoding\"?><quests/>", 1)]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-16\"?><quests/>", 1)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\">\n<bestower text=\"key:1:3\"/>", 3)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\">\n<bestower text=\"key:1", 3)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\">\n<bestower text=\"key:1:3\">\n</quest></quests>", 4)]
    [InlineData("<quests>\n<quest id=\"1879048195\" name=\"A\" rawName=\"key:1:2\">\n<objectives>&nbsp;</objectives></quest></quests>", 3)]
    public async Task ParseAsync_WithBrokenXml_ShouldRejectTheFileAndNameTheLine(string xml, int expectedLine)
    {
        // Act
        CompanionParseResult result = await ParseAsync(xml);

        // Assert
        result.IsRejected.ShouldBeTrue();
        result.Entries.ShouldBeEmpty();
        CompanionParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(expectedLine);
        error.Did.ShouldBeNull();
        error.Message.ShouldStartWith("The XML is broken: ");
    }

    [Fact]
    public async Task ParseAsync_WithGoodRecordAndThenXmlBrokenInsideTheNextOne_ShouldGiveNoEntries()
    {
        // Act
        CompanionParseResult result = await ParseAsync(
            $"<quests>{Quest(Did)}<quest id=\"{OtherDid}\" name=\"B\" rawName=\"key:1:2\"><objectives><objective index=\"1\">");

        // Assert
        result.Entries.ShouldBeEmpty();
        result.Errors.ShouldHaveSingleItem().Message.ShouldStartWith("The XML is broken: ");
    }

    [Fact]
    public async Task ParseAsync_WithInvalidUtf8_ShouldRejectTheFile()
    {
        // Arrange
        byte[] content =
            [.. Encoding.UTF8.GetBytes("<quests>\n<quest name=\""), 0xC3, 0x28, .. Encoding.UTF8.GetBytes("\"/></quests>")];
        using MemoryStream stream = new(content);

        // Act
        CompanionParseResult result = await CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], CancellationToken.None);

        // Assert
        result.Errors.ShouldHaveSingleItem().Message.ShouldStartWith("The XML is broken: ");
    }

    [Fact]
    public async Task ParseAsync_WithBrokenRecordAndThenBrokenXml_ShouldReportBothAndTheLineOfTheBreak()
    {
        // Act
        CompanionParseResult result = await ParseAsync("<quests>\n<quest id=\"none\"/>\n\n</deeds>");

        // Assert
        result.Errors.Select(error => error.LineNumber).ShouldBe([2, 4]);
        result.Errors[1].Message.ShouldStartWith("The XML is broken: ");
    }

    [Fact]
    public async Task ParseAsync_WithCancelledToken_ShouldThrow()
    {
        // Arrange
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("<quests/>"));
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            () => CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], cancellation.Token));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("1879048195")]
    public async Task ParseAsync_WithCancellationInsideALongRecord_ShouldNotReadTheRestOfTheRecord(string id)
    {
        // Arrange
        string content = string.Concat(Enumerable.Repeat("<a/>", 100_000));
        using CancellationTokenSource cancellation = new();
        using CancellingStream stream = new(Encoding.UTF8.GetBytes($"<quests><quest id=\"{id}\">{content}</quest></quests>"), cancellation);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(
            () => CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], cancellation.Token));

        // Assert
        stream.Position.ShouldBeLessThan(stream.Length);
    }

    [Fact]
    public async Task ParseAsync_WithNullStream_ShouldThrow()
    {
        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => CompanionFileParser.ParseAsync(null!, new QuestRecordMap(), [], CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("stream");
    }

    [Fact]
    public async Task ParseAsync_WithNullRecordMap_ShouldThrow()
    {
        // Arrange
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("<quests/>"));

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => CompanionFileParser.ParseAsync(stream, null!, [], CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("recordMap");
    }

    private static async Task<CompanionParseResult> ParseFixtureAsync()
    {
        await using FileStream stream = Open("quests-sample.xml");

        return await CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], CancellationToken.None);
    }

    private static async Task<CompanionParseResult> ParseAsync(string xml)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(xml));

        return await CompanionFileParser.ParseAsync(stream, new QuestRecordMap(), [], CancellationToken.None);
    }

    private static string Quest(int did, string content = "", string attributes = "") =>
        $"<quest id=\"{did}\" name=\"A quest\" rawName=\"{NameToken}\" {attributes}>{content}</quest>";

    private static string Nested(int levels, string content) =>
        $"{string.Concat(Enumerable.Repeat("<a>", levels))}{content}{string.Concat(Enumerable.Repeat("</a>", levels))}";
}
