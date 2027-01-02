using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CompanionZipReaderTests
{
    private const long NoLimit = long.MaxValue;
    private const int Did = 1879048195;
    private const string OneQuest = """<quests><quest id="1879048195" name="The Bird and Baby" rawName="key:1:2"/></quests>""";
    private const string OneDeed = """<deeds><deed id="1879048666" name="Lore of the Blade" rawName="key:1:3"/></deeds>""";
    private const string OneQuestInTheShire =
        """<quests><quest id="1879048195" name="The Bird and Baby" category="22" rawName="key:1:2"/></quests>""";
    private const string List = """<enum><entry code="22" name="key:9:9"/></enum>""";
    private const string Labels = """<labels><label key="key:9:9" value="Shire"/></labels>""";

    // Offsets in the header of one file in the zip's list of files (APPNOTE.TXT, 4.3.12).
    private const int FlagsOffset = 8;
    private const int CompressionMethodOffset = 10;
    private const int ChecksumOffset = 16;
    private const int UnpackedSizeOffset = 24;
    private const int LocalHeaderPositionOffset = 42;
    private const int NameOffset = 46;

    [Fact]
    public async Task ReadAsync_WithEveryFixture_ShouldReadBothKindsWithTheirCategoriesAndNoWarning()
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.OfEveryFixture());

        // Assert
        upload.Kinds.Select(kind => (kind.Kind, kind.Entries.Count, kind.SlotCount))
            .ShouldBe([(CatalogKind.Quest, 8, 71), (CatalogKind.Deed, 4, 33)]);
        upload.Warnings.ShouldBeEmpty();
        upload.Kinds[0].Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Shire");
        upload.Kinds[1].Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Class");
    }

    [Fact]
    public async Task ReadAsync_WithTheItemsAlone_ShouldReadThemWithTheirClasses()
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.OfItemFixtures());

        // Assert
        CompanionKindUpload items = upload.Kinds.ShouldHaveSingleItem();
        (items.Kind, items.Entries.Count, items.SlotCount).ShouldBe((CatalogKind.Item, 10, 23));
        items.Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Quest Item");
    }

    [Fact]
    public async Task ReadAsync_WithTheItemsAndNoListOfTheirClasses_ShouldRefuseAndNameBothFiles()
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfFixtures(CompanionZip.Items));

        // Assert
        error.Code.ShouldBe("CatalogImport.CategoryListMissing");
        error.Message.ShouldContain("enums/ItemClass.xml");
        error.Message.ShouldContain("labels/en/enum-ItemClass.xml");
    }

    [Theory]
    [InlineData("quests.xml")]
    [InlineData("lore/quests.xml")]
    [InlineData("lotro-data-master/lore/quests.xml")]
    [InlineData(@"lore\quests.xml")]
    [InlineData("Lore/Quests.XML")]
    public async Task ReadAsync_WithTheDataFileInAnyFolder_ShouldFindIt(string path)
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.OfWithLists((path, OneQuest)));

        // Assert
        upload.Kinds.ShouldHaveSingleItem().Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(Did);
    }

    [Theory]
    [InlineData("labels/de/quests.xml")]
    [InlineData("lore/labels/fr/quests.xml")]
    [InlineData(@"lore\Labels\ru\quests.xml")]
    public async Task ReadAsync_WithATranslatedCopyOfTheDataFile_ShouldReadOnlyTheDataFile(string copyPath)
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(
            CompanionZip.OfWithLists((copyPath, "<labels><broken>"), (CompanionZip.Quests, OneQuest)));

        // Assert
        upload.Kinds.ShouldHaveSingleItem().Entries.ShouldHaveSingleItem().Did.Value.ShouldBe(Did);
    }

    [Theory]
    [InlineData("labels/de/quests.xml")]
    [InlineData("lore/myquests.xml")]
    [InlineData("lore/quests.xml/readme.txt")]
    [InlineData("lore/quests.xml.bak")]
    [InlineData("lore/geoAreas.xml")]
    public async Task ReadAsync_WithNoFileWeKnow_ShouldRefuseAndNameTheFilesWeRead(string path)
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.Of((path, OneQuest)));

        // Assert
        error.Code.ShouldBe("CatalogImport.NoKnownFile");
        error.Message.ShouldBe("The zip has none of the files the import can read: quests.xml, deeds.xml, items.xml.");
    }

    [Fact]
    public async Task ReadAsync_WithAnEmptyZip_ShouldRefuse()
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.Of());

        // Assert
        error.Code.ShouldBe("CatalogImport.NoKnownFile");
    }

    [Theory]
    [InlineData("backup/quests.xml", OneQuest, "quests.xml")]
    [InlineData("backup/enums/QuestCategory.xml", List, "enums/QuestCategory.xml")]
    [InlineData("backup/labels/en/enum-QuestCategory.xml", Labels, "labels/en/enum-QuestCategory.xml")]
    public async Task ReadAsync_WithTheSameFileTwice_ShouldRefuseAndNameIt(string secondPath, string content, string expectedFile)
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.Of(
            (CompanionZip.Quests, OneQuest),
            (CompanionZip.QuestCategories, List),
            (CompanionZip.QuestCategoryLabels, Labels),
            (secondPath, content)));

        // Assert
        error.Code.ShouldBe("CatalogImport.SameFileTwice");
        error.Message.ShouldBe($"The zip has {expectedFile} more than once, so it is not clear which one to read.");
    }

    [Theory]
    [InlineData("enums/QuestCategory.xml", "labels/en/enum-QuestCategory.xml")]
    [InlineData(@"lore\enums\QuestCategory.xml", @"lore\labels\en\enum-QuestCategory.xml")]
    [InlineData("Lore/Enums/questcategory.XML", "Lore/Labels/EN/Enum-questcategory.XML")]
    public async Task ReadAsync_WithTheCategoryListInAnyFolder_ShouldNameTheCategory(string listPath, string labelsPath)
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Quests, OneQuestInTheShire), (listPath, List), (labelsPath, Labels)));

        // Assert
        upload.Kinds[0].Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Shire");
        upload.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_WithACategoryListInAFolderOfAnotherName_ShouldNotTakeItForASecondOne()
    {
        // Act: these folder names only end like the ones we look for.
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Quests, OneQuestInTheShire),
            (CompanionZip.QuestCategories, List),
            (CompanionZip.QuestCategoryLabels, Labels),
            ("lore/old-enums/QuestCategory.xml", "<enum>"),
            ("lore/old-labels/en/enum-QuestCategory.xml", "<labels>")));

        // Assert
        upload.Kinds[0].Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Shire");
        upload.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_WithACategoryListThatNoKindInTheZipNeeds_ShouldNotReadIt()
    {
        // Act: two broken deed lists, and no deeds.
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Quests, OneQuestInTheShire),
            (CompanionZip.QuestCategories, List),
            (CompanionZip.QuestCategoryLabels, Labels),
            (CompanionZip.DeedCategories, "<enum>"),
            ("backup/enums/DeedCategory.xml", "<enum>")));

        // Assert
        upload.Kinds.ShouldHaveSingleItem().Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("Shire");
        upload.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false, false, "enums/QuestCategory.xml, labels/en/enum-QuestCategory.xml")]
    [InlineData(true, false, "labels/en/enum-QuestCategory.xml")]
    [InlineData(false, true, "enums/QuestCategory.xml")]
    public async Task ReadAsync_WithoutAFileOfTheCategoryList_ShouldRefuseAndNameIt(
        bool hasList, bool hasLabels, string expectedMissing)
    {
        // Arrange: the labels of another language are not the English ones.
        List<(string, string)> files =
            [(CompanionZip.Quests, OneQuestInTheShire), ("lore/labels/de/enum-QuestCategory.xml", Labels)];
        if (hasList)
        {
            files.Add((CompanionZip.QuestCategories, List));
        }

        if (hasLabels)
        {
            files.Add((CompanionZip.QuestCategoryLabels, Labels));
        }

        // Act
        Error error = await ReadRefusedAsync(CompanionZip.Of([.. files]));

        // Assert
        (error.Code, error.Type).ShouldBe(("CatalogImport.CategoryListMissing", TypeOfError.DataConflict));
        error.Message.ShouldBe($"The zip has no complete list of the category names. Missing files: {expectedMissing}.");
    }

    [Fact]
    public async Task ReadAsync_WithoutTheListsOfTwoKinds_ShouldNameTheMissingFilesOfBoth()
    {
        // Act: the quests are broken too, but nobody reads a file before every list is there.
        Error error = await ReadRefusedAsync(CompanionZip.Of(
            (CompanionZip.Quests, "<quests>"), (CompanionZip.QuestCategories, List), (CompanionZip.Deeds, OneDeed)));

        // Assert
        error.Message.ShouldEndWith(
            "Missing files: labels/en/enum-QuestCategory.xml, enums/DeedCategory.xml, labels/en/enum-DeedCategory.xml.");
    }

    [Fact]
    public async Task ReadAsync_WithOnlyTheDeedsAndTheirList_ShouldNotAskForTheListOfTheQuests()
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Deeds, OneDeed), (CompanionZip.DeedCategories, List), (CompanionZip.DeedCategoryLabels, Labels)));

        // Assert
        upload.Kinds.ShouldHaveSingleItem().Kind.ShouldBe(CatalogKind.Deed);
    }

    [Fact]
    public async Task ReadAsync_WithACategoryListThatNamesNothing_ShouldKeepTheNumberAndWarn()
    {
        // Act: both files are there, so nothing is missing (spec 0008).
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.OfWithLists((CompanionZip.Quests, OneQuestInTheShire)));

        // Assert
        upload.Kinds[0].Entries[0].Category.ShouldNotBeNull().Value.ShouldBe("22");
        upload.Warnings.ShouldHaveSingleItem().Code.ShouldBe("CatalogImport.CategoryWithoutName");
    }

    [Fact]
    public async Task ReadAsync_WithWarningsOfTheParser_ShouldNameTheFileTheCountAndTheFirstRecord()
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Deeds, $"""<deeds><deed id="{Did}"/><deed id="{Did + 1}"/>{OneDeed["<deeds>".Length..]}"""),
            (CompanionZip.DeedCategories, "<enum/>"),
            (CompanionZip.DeedCategoryLabels, "<labels/>")));

        // Assert
        CatalogImportWarning warning = upload.Warnings.ShouldHaveSingleItem();
        (warning.Code, warning.File, warning.Count, warning.FirstDid)
            .ShouldBe(("CatalogImport.RecordWithoutTexts", "deeds.xml", 2, Did));
        warning.Message.ShouldBe($"deeds.xml: A record with no texts was left out. Count: 2, first id: {Did}.");
        warning.Details.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_WithATextInAnUnknownPlace_ShouldGiveThePlaceAsADetail()
    {
        // Act
        CompanionUpload upload = await ReadGoodAsync(CompanionZip.Of(
            (CompanionZip.Quests, OneQuest.Replace("/></quests>", " note=\"key:1:4\"/></quests>", StringComparison.Ordinal)),
            (CompanionZip.QuestCategories, List),
            (CompanionZip.QuestCategoryLabels, Labels)));

        // Assert
        CatalogImportWarning warning = upload.Warnings.ShouldHaveSingleItem();
        (warning.Code, warning.File, warning.Count, warning.FirstDid)
            .ShouldBe(("CatalogImport.TextInUnknownPlace", "quests.xml", 1, Did));
        warning.Details.ShouldBe(["@note"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("PK")]
    [InlineData("<quests>A text file under the name of a zip</quests>")]
    public async Task ReadAsync_WithAFileThatIsNoZip_ShouldRefuse(string content)
    {
        // Act
        Error error = await ReadRefusedAsync(Encoding.UTF8.GetBytes(content));

        // Assert
        error.Code.ShouldBe("CatalogImport.NotAZip");
    }

    [Fact]
    public async Task ReadAsync_WithAWrongNumberOfFilesInTheZip_ShouldRefuse()
    {
        // Arrange: the zip opens, and only its list of files is broken.
        byte[] zip = CompanionZip.Of((CompanionZip.Quests, OneQuest));
        int endRecord = zip.Length - 22;
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(endRecord + 8), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(endRecord + 10), 7);

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.NotAZip");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, false)]
    public async Task ReadAsync_WithFilesAtTheUnpackedLimit_ShouldCountAllOfThemTogether(int extraBytes, bool isRead)
    {
        // Arrange: a file that we do not read does not count.
        (string, string)[] files =
        [
            (CompanionZip.Quests, OneQuest),
            (CompanionZip.QuestCategories, List),
            (CompanionZip.QuestCategoryLabels, Labels),
            (CompanionZip.Deeds, OneDeed),
            (CompanionZip.DeedCategories, List),
            (CompanionZip.DeedCategoryLabels, Labels)
        ];
        long limit = files.Sum(file => (long)Encoding.UTF8.GetByteCount(file.Item2)) + extraBytes;
        byte[] zip = CompanionZip.Of([.. files, ("lore/geoAreas.xml", new string(' ', 10_000))]);

        // Act
        Result<CompanionUpload> result = await ReadAsync(zip, limit);

        // Assert
        result.IsSuccess.ShouldBe(isRead);
        (result.IsFailure ? result.Error.Code : null).ShouldBe(isRead ? null : "CatalogImport.UnpackedTooLarge");
    }

    [Fact]
    public async Task ReadAsync_WithAStoredFileThatHidesItsSize_ShouldCountWhatItReallyGives()
    {
        // Arrange: a stored file gives all of its bytes, whatever unpacked size the zip names.
        (string, string)[] files = [(CompanionZip.Quests, OneQuest), .. CompanionZip.MissingListsOf((CompanionZip.Quests, OneQuest))];
        byte[] zip = Stored(files);
        WriteInt32(zip, CompanionZip.Quests, UnpackedSizeOffset, 1);

        // Act
        Result<CompanionUpload> result = await ReadAsync(zip, files.Sum(file => file.Item2.Length) - 1);

        // Assert
        result.Error.Code.ShouldBe("CatalogImport.UnpackedTooLarge");
    }

    [Fact]
    public async Task ReadAsync_WithAPackedFileThatHidesItsSize_ShouldRefuseTheCutFile()
    {
        // Arrange
        byte[] zip = CompanionZip.OfWithLists((CompanionZip.Quests, OneQuest));
        WriteInt32(zip, CompanionZip.Quests, UnpackedSizeOffset, 20);

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.DamagedFile");
    }

    [Theory]
    [InlineData(CompanionZip.Quests, false, "quests.xml")]
    [InlineData(CompanionZip.Quests, true, "quests.xml")]
    [InlineData(CompanionZip.QuestCategories, false, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    [InlineData(CompanionZip.QuestCategories, true, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    [InlineData(CompanionZip.QuestCategoryLabels, false, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    [InlineData(CompanionZip.QuestCategoryLabels, true, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    public async Task ReadAsync_WithAFileThatCannotBeUnpacked_ShouldRefuseAndNameIt(
        string path, bool hasUnknownCompression, string expectedFile)
    {
        // Arrange: either a compression that .NET does not know, or a file whose own header is damaged.
        byte[] zip = CompanionZip.Of(
            (CompanionZip.Quests, OneQuest), (CompanionZip.QuestCategories, List), (CompanionZip.QuestCategoryLabels, Labels));
        int damagedByte = hasUnknownCompression
            ? HeaderOf(zip, path) + CompressionMethodOffset
            : ReadInt32(zip, path, LocalHeaderPositionOffset);
        zip[damagedByte] = hasUnknownCompression ? (byte)12 : (byte)0;

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.DamagedFile");
        error.Type.ShouldBe(TypeOfError.DataConflict);
        error.Message.ShouldContain($": {expectedFile} cannot be unpacked.");
    }

    [Theory]
    [InlineData(CompanionZip.Quests, "quests.xml")]
    [InlineData(CompanionZip.QuestCategories, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    [InlineData(CompanionZip.QuestCategoryLabels, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    public async Task ReadAsync_WithAFileThatBreaksWhileItIsRead_ShouldRefuseAndNameIt(string path, string expectedFile)
    {
        // Arrange: the file opens, and its first packed block has a type that does not exist. The packed bytes stand
        // behind the file's own header: 30 bytes, the name and an extra field.
        byte[] zip = CompanionZip.Of(
            (CompanionZip.Quests, OneQuest), (CompanionZip.QuestCategories, List), (CompanionZip.QuestCategoryLabels, Labels));
        int header = ReadInt32(zip, path, LocalHeaderPositionOffset);
        int nameAndExtraField = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(header + 26))
            + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(header + 28));
        zip[header + 30 + nameAndExtraField] = 0x07;

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.DamagedFile");
        error.Message.ShouldContain($": {expectedFile} cannot be unpacked.");
    }

    [Theory]
    [InlineData(CompanionZip.Quests, "quests.xml")]
    [InlineData(CompanionZip.QuestCategories, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    [InlineData(CompanionZip.QuestCategoryLabels, "enums/QuestCategory.xml or labels/en/enum-QuestCategory.xml")]
    public async Task ReadAsync_WithAFileThatDoesNotMatchItsChecksum_ShouldRefuseAndNameIt(string path, string expectedFile)
    {
        // Arrange: a changed digit in a text key leaves good XML, and only the checksum shows it.
        byte[] zip = CompanionZip.Of(
            (CompanionZip.Quests, OneQuest), (CompanionZip.QuestCategories, List), (CompanionZip.QuestCategoryLabels, Labels));
        WriteInt32(zip, path, ChecksumOffset, 1);

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.DamagedFile");
        error.Message.ShouldContain($": {expectedFile} cannot be unpacked.");
    }

    [Fact]
    public async Task ReadAsync_WithAStoredFileThatHasAPassword_ShouldNotSayThatItsXmlIsBroken()
    {
        // Arrange: the first flag says that the file is encrypted.
        byte[] zip = Stored(
            [(CompanionZip.Quests, OneQuest), .. CompanionZip.MissingListsOf((CompanionZip.Quests, OneQuest))]);
        zip[HeaderOf(zip, CompanionZip.Quests) + FlagsOffset] |= 1;

        // Act
        Error error = await ReadRefusedAsync(zip);

        // Assert
        error.Code.ShouldBe("CatalogImport.DamagedFile");
        error.Message.ShouldContain("or it uses a password");
    }

    [Theory]
    [InlineData("<deeds/>")]
    [InlineData("<quests><quest id=\"1879048195\" name=\"No deed\" rawName=\"key:1:2\"/></quests>")]
    [InlineData("<deeds><deed id=\"1879048666\" name=\"No text\"/></deeds>")]
    [InlineData("<deeds><deed id=\"1879048666\" rawName=\"key:1:2\"/></deeds>")]
    public async Task ReadAsync_WithADataFileThatGivesNoEntries_ShouldRefuseAndNameIt(string deeds)
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists((CompanionZip.Quests, OneQuest), (CompanionZip.Deeds, deeds)));

        // Assert
        error.Code.ShouldBe("CatalogImport.NoEntries");
        error.Message.ShouldStartWith("deeds.xml gives no entries");
    }

    [Fact]
    public async Task ReadAsync_WithTwoDataFilesThatGiveNoEntries_ShouldNameTheQuests()
    {
        // Act: the quests are read first, whatever the order in the zip.
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists(
            (CompanionZip.Deeds, "<deeds/>"), (CompanionZip.Quests, "<quests/>")));

        // Assert
        error.Code.ShouldBe("CatalogImport.NoEntries");
        error.Message.ShouldStartWith("quests.xml gives no entries");
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(10, 11)]
    [InlineData(11, 11)]
    public async Task ReadAsync_WithOnlyRecordsThatAreLeftOut_ShouldSayWhyInAtMostTenLines(int reasons, int expectedLines)
    {
        // Arrange: a record with texts only in places we do not know. The first reason is that it has no texts.
        string places = string.Concat(Enumerable.Range(1, reasons - 1).Select(number => $"<place{number} note=\"key:1:2\"/>"));

        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists(
            (CompanionZip.Deeds, $"<deeds><deed id=\"{Did}\" name=\"A\">{places}</deed></deeds>")));

        // Assert
        error.Code.ShouldBe("CatalogImport.NoEntries");
        string[] lines = error.Message.Split('\n');
        lines.Length.ShouldBe(expectedLines);
        lines[1].ShouldBe($"deeds.xml: A record with no texts was left out. Count: 1, first id: {Did}.");
    }

    [Fact]
    public async Task ReadAsync_WithErrorsInEveryFile_ShouldNameEachFileAndPlaceInOneAnswer()
    {
        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists(
            (CompanionZip.Quests, $"<quests>\n<quest id=\"{Did}\" name=\"A\" rawName=\"key:1\"/></quests>"),
            (CompanionZip.QuestCategories, "<enum>\n\n<entry></enum>"),
            (CompanionZip.QuestCategoryLabels, Labels),
            (CompanionZip.Deeds, "<deeds><deed id=\"x\"/></deeds>")));

        // Assert
        error.Code.ShouldBe("CatalogImport.ParseFailed");
        string[] lines = error.Message.Split('\n');
        lines.Length.ShouldBe(4);
        lines[0].ShouldBe("The upload has at least 3 error(s), so nothing was imported. The first ones:");
        lines[1].ShouldStartWith("enums/QuestCategory.xml: The XML is broken: ");
        lines[1].ShouldEndWith(" (line 3)");
        lines[2].ShouldBe($"quests.xml: The text at '@rawName' is not key:<number>:<number>, or a number is out of range: 'key:1'. (line 2, id {Did})");
        lines[3].ShouldStartWith("deeds.xml: ");
        lines[3].ShouldEndWith("The value at '@id' is 'x'. (line 1)");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public async Task ReadAsync_WithManyErrors_ShouldCountAllAndShowTheFirstTen(int errors)
    {
        // Arrange
        string quests = $"<quests>{string.Concat(Enumerable.Range(1, errors).Select(number => $"<quest id=\"bad{number}\"/>"))}</quests>";

        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists((CompanionZip.Quests, quests)));

        // Assert
        string[] lines = error.Message.Split('\n');
        lines[0].ShouldContain($"at least {errors} error(s)");
        lines.Length.ShouldBe(1 + CompanionZipReader.MaxShownErrors);
        lines[^1].ShouldContain("'bad10'");
    }

    [Fact]
    public async Task ReadAsync_WithAnErrorThatRepeatsALongName_ShouldCutItAndKeepThePlace()
    {
        // Arrange: the message for broken XML repeats the name of the element.
        string name = new('a', 5_000);

        // Act
        Error error = await ReadRefusedAsync(CompanionZip.OfWithLists((CompanionZip.Quests, $"<quests>\n<{name}></b></quests>")));

        // Assert
        string shown = error.Message.Split('\n')[1];
        shown.ShouldStartWith("quests.xml: The XML is broken: ");
        shown.ShouldEndWith("a… (line 2)");
        shown.Length.ShouldBe(CompanionZipReader.MaxShownErrorLength + "… (line 2)".Length);
    }

    [Fact]
    public async Task ReadAsync_ShouldLeaveTheStreamOfTheCallerOpen()
    {
        // Arrange
        using MemoryStream zip = new(CompanionZip.OfWithLists((CompanionZip.Quests, OneQuest)));

        // Act
        await CompanionZipReader.ReadAsync(zip, NoLimit, CancellationToken.None);

        // Assert
        zip.CanRead.ShouldBeTrue();
    }

    [Fact]
    public async Task ReadAsync_WithCancelledToken_ShouldThrow()
    {
        // Arrange
        using MemoryStream zip = new(CompanionZip.OfWithLists((CompanionZip.Quests, OneQuest)));
        using CancellationTokenSource source = new();
        await source.CancelAsync();

        // Act
        Func<Task> act = () => CompanionZipReader.ReadAsync(zip, NoLimit, source.Token);

        // Assert
        await act.ShouldThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ReadAsync_WithNullZip_ShouldThrow()
    {
        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => CompanionZipReader.ReadAsync(null!, NoLimit, CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("zip");
    }

    private static async Task<Result<CompanionUpload>> ReadAsync(byte[] zip, long maxUnpackedBytes)
    {
        using MemoryStream stream = new(zip);

        return await CompanionZipReader.ReadAsync(stream, maxUnpackedBytes, CancellationToken.None);
    }

    private static async Task<CompanionUpload> ReadGoodAsync(byte[] zip) => (await ReadAsync(zip, NoLimit)).Value;

    private static async Task<Error> ReadRefusedAsync(byte[] zip) => (await ReadAsync(zip, NoLimit)).Error;

    private static byte[] Stored((string Path, string Content)[] files)
    {
        using MemoryStream zip = new();
        using (ZipArchive archive = new(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, string content) in files)
            {
                using Stream entry = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return zip.ToArray();
    }

    private static void WriteInt32(byte[] zip, string path, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(zip.AsSpan(HeaderOf(zip, path) + offset), value);

    private static int ReadInt32(byte[] zip, string path, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(HeaderOf(zip, path) + offset));

    /// <summary>Where the list of files describes this file. The name stands in the zip twice; this is the last one.</summary>
    private static int HeaderOf(byte[] zip, string path) =>
        zip.AsSpan().LastIndexOf(Encoding.UTF8.GetBytes(path)) - NameOffset;
}
