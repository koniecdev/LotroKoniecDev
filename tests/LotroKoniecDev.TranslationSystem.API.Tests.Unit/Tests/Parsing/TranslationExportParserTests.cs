using System.Text;
using LotroKoniecDev.TranslationSystem.API.Parsing;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing;

public sealed class TranslationExportParserTests
{
    /// <summary>A seven-column row after its two ids. The digest was computed outside our code.</summary>
    private const string ColumnsWithDigest = "Witaj w Srodziemiu!||NULL||NULL||1||a37cc1683216cd32";

    private static async Task<CollectedLines> ParseTextAsync(string content)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(content));
        return await new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None).CollectAsync();
    }

    private static async Task<CollectedLines> ParseFixtureAsync(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", fileName);
        await using FileStream stream = File.OpenRead(path);
        return await new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None).CollectAsync();
    }

    private static async Task<CollectedLines> ParseBytesAsync(byte[] content)
    {
        using MemoryStream stream = new(content);
        return await new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None).CollectAsync();
    }

    [Fact]
    public async Task ParseLinesAsync_WithGoldenFixture_ShouldParseEveryRowWithoutErrors()
    {
        // Act
        CollectedLines result = await ParseFixtureAsync("exported-sample.txt");

        // Assert: the comments and the blank line are skipped, nine rows remain.
        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(9);
        result.Rows[0].FileId.ShouldBe(620756992);
        result.Rows[0].GossipId.ShouldBe(1001);
        result.Rows[0].Content.ShouldBe("Witaj w Srodziemiu!");
        result.Rows[0].ArgsOrder.ShouldBe("NULL");
    }

    [Fact]
    public async Task ParseLinesAsync_WithGoldenFixture_ShouldUnfoldTheEscapeIntoRawText()
    {
        // Act
        CollectedLines result = await ParseFixtureAsync("exported-sample.txt");

        // Assert: raw text (ADR-0039). The backslash row proves injectivity: it must not become a
        // newline.
        result.Rows.Single(row => row.GossipId == 1006).Content
            .ShouldBe("Wiersz jeden\nWiersz dwa\r\nWiersz trzy");
        result.Rows.Single(row => row.GossipId == 1007).Content
            .ShouldBe(@"Sciezka C:\notes i sekwencja \n");
    }

    [Fact]
    public async Task ParseLinesAsync_WithGoldenFixture_ShouldKeepTrailingPipesOutOfTheArgsColumns()
    {
        // Act
        CollectedLines result = await ParseFixtureAsync("exported-sample.txt");

        // Assert: scanning backward, a run's last two pipes are the separator (ADR-0042).
        ParsedExportRow singlePipe = result.Rows.Single(row => row.GossipId == 1008);
        singlePipe.Content.ShouldBe("Koniec rury|");
        singlePipe.ArgsOrder.ShouldBe("NULL");

        ParsedExportRow triplePipe = result.Rows.Single(row => row.GossipId == 1009);
        triplePipe.Content.ShouldBe("Trzy rury|||");
        triplePipe.ArgsOrder.ShouldBe("1-2");
        triplePipe.ArgsId.ShouldBe("3-4");
    }

    [Fact]
    public async Task ParseLinesAsync_WithSeparatorInsideContent_ShouldAnchorBothEndsAndReconstructContent()
    {
        // Act
        CollectedLines result = await ParseTextAsync("620756992||1003||Line with || inside the content||NULL||NULL||1");

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(1);
        result.Rows[0].Content.ShouldBe("Line with || inside the content");
        result.Rows[0].ArgsOrder.ShouldBe("NULL");
        result.Rows[0].Approved.ShouldBeTrue();
    }

    [Fact]
    public async Task ParseLinesAsync_WithSeparatorInContentAndArguments_ShouldAnchorTrailingFields()
    {
        // Act
        CollectedLines result = await ParseTextAsync("620756992||1004||Multi||arg||content||1-2||1-2||1");

        // Assert
        result.Rows.Count.ShouldBe(1);
        result.Rows[0].Content.ShouldBe("Multi||arg||content");
        result.Rows[0].ArgsOrder.ShouldBe("1-2");
        result.Rows[0].ArgsId.ShouldBe("1-2");
    }

    [Fact]
    public async Task ParseLinesAsync_WithCommentAndBlankLines_ShouldSkipThem()
    {
        // Act
        CollectedLines result = await ParseTextAsync("# a comment\n\n620756992||1001||Text||NULL||NULL||1\n   \n");

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ParseLinesAsync_WithTruncatedFixture_ShouldReportEveryUnparseableLine()
    {
        // Act
        CollectedLines result = await ParseFixtureAsync("exported-truncated.txt");

        // Assert: one good line, two failures (too few fields, non-numeric file id).
        result.Rows.Count.ShouldBe(1);
        result.Errors.Count.ShouldBe(2);
        result.Errors[0].LineNumber.ShouldBe(2);
        result.Errors[1].LineNumber.ShouldBe(3);
    }

    [Fact]
    public async Task ParseLinesAsync_WithTooFewFields_ShouldReportError()
    {
        // Act
        CollectedLines result = await ParseTextAsync("620756992||1001||only three fields");

        // Assert
        result.Errors.ShouldHaveSingleItem();
        result.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseLinesAsync_WithNonNumericGossipId_ShouldReportError()
    {
        // Act
        CollectedLines result = await ParseTextAsync("620756992||notanumber||Text||NULL||NULL||1");

        // Assert
        result.Errors.ShouldHaveSingleItem();
        result.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseLinesAsync_WithPolishDiacritics_ShouldPreserveContent()
    {
        // Act
        CollectedLines result = await ParseTextAsync("620756992||1001||Zazolc gesla jazn: Zażółć gęślą jaźń||NULL||NULL||1");

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Rows[0].Content.ShouldBe("Zazolc gesla jazn: Zażółć gęślą jaźń");
    }

    [Fact]
    public async Task ParseLinesAsync_WithUtf8Bom_ShouldStripItAndParseTheFirstRow()
    {
        // Arrange: the patcher writes UTF-8, which can carry a BOM; it must not corrupt the file id.
        byte[] content = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("620756992||1001||Witaj||NULL||NULL||1")];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(1);
        result.Rows[0].FileId.ShouldBe(620756992);
    }

    [Theory]
    [InlineData("# LOTRO Text Export - Ready for Translation")]
    [InlineData("")]
    public async Task ParseLinesAsync_WithUtf8BomBeforeACommentOrBlankLine_ShouldSkipThatLine(string firstLine)
    {
        // Act: every export of the patcher starts with a BOM and a comment line.
        CollectedLines result = await ParseTextAsync($"\uFEFF{firstLine}\r\n620756992||1001||Witaj||NULL||NULL||1\r\n");

        // Assert
        result.Errors.ShouldBeEmpty();
        result.Rows.ShouldHaveSingleItem().GossipId.ShouldBe(1001);
    }

    [Fact]
    public async Task ParseLinesAsync_WithInvalidUtf8Bytes_ShouldRejectTheUpload()
    {
        // Arrange: a stray 0xFF is never valid UTF-8. Mis-decoded, it would read as a mass source change.
        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("620756992||1001||"),
            0xFF,
            .. Encoding.ASCII.GetBytes("||NULL||NULL||1"),
        ];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Errors.ShouldHaveSingleItem();
        result.Rows.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("620756992||1002||Be", "ta||NULL||NULL||1")]
    [InlineData("# com", "ment")]
    public async Task ParseLinesAsync_WithUtf8BomAndAnInvalidByteOnLineTwo_ShouldReturnRowOneAndNameLineTwo(
        string beforeTheByte, string afterTheByte)
    {
        // Arrange: the patcher's exports start with a BOM, and it must not switch the strict check off.
        byte[] content =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes($"620756992||1001||Alpha||NULL||NULL||1\n{beforeTheByte}"),
            0xFF,
            .. Encoding.UTF8.GetBytes(afterTheByte),
        ];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Rows.ShouldHaveSingleItem().GossipId.ShouldBe(1001);
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(2);
        error.Message.ShouldContain("not valid UTF-8");
    }

    [Fact]
    public async Task ParseLinesAsync_WithUtf8BomAndAnInvalidByteInTheDigestColumn_ShouldRejectTheUpload()
    {
        // Arrange: the encoding is checked before the columns, so the error names the real reason.
        byte[] content =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||a37cc1683216cd3"),
            0xFF,
        ];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Rows.ShouldBeEmpty();
        result.Errors.ShouldHaveSingleItem().Message.ShouldContain("not valid UTF-8");
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n620756992||1002||Witaj w Srodziemiu!||NULL||NULL||1||a37cc1683216cd32\r\n")]
    public async Task ParseLinesAsync_WithALineThatEndsInsideAMultiByteCharacter_ShouldRejectTheUpload(
        string afterTheByte)
    {
        // Arrange: 0xC5 is the first half of a two-byte character, and the line ends before the other half.
        byte[] content =
        [
            0xEF, 0xBB, 0xBF,
            .. Encoding.UTF8.GetBytes("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||a37cc1683216cd3"),
            0xC5,
            .. Encoding.UTF8.GetBytes(afterTheByte),
        ];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Rows.ShouldBeEmpty();
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(1);
        error.Message.ShouldContain("not valid UTF-8");
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public async Task ParseLinesAsync_WithTheBomOfAnotherEncoding_ShouldRejectTheUpload(string encodingName)
    {
        // Arrange
        Encoding encoding = Encoding.GetEncoding(encodingName);
        byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes("620756992||1001||Witaj||NULL||NULL||1\n")];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Rows.ShouldBeEmpty();
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(1);
        error.Message.ShouldContain("not valid UTF-8");
    }

    [Theory]
    [InlineData("\uFEFF\uFEFF620756992||1001||Alpha||NULL||NULL||1", 0, 1)]
    [InlineData("620756992||1001||Alpha||NULL||NULL||1\n\uFEFF620756992||1002||Beta||NULL||NULL||1", 1, 2)]
    public async Task ParseLinesAsync_WithABomAnywhereButTheFileStart_ShouldReportItsLine(
        string content, int expectedRowCount, int expectedErrorLine)
    {
        // Act: only the one mark at the start of the file is dropped; any other is part of the file id.
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        result.Rows.Count.ShouldBe(expectedRowCount);
        result.Errors.ShouldHaveSingleItem().LineNumber.ShouldBe(expectedErrorLine);
    }

    [Fact]
    public async Task ParseLinesAsync_WithMixedContent_ShouldStreamRowsAndErrorsInFileOrder()
    {
        // Arrange: comment, row, broken line, row. Line numbers are 1-based.
        string content = "# comment\n620756992||1||Alpha||NULL||NULL||1\nbroken line\n620756992||2||Beta||NULL||NULL||1";
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(content));

        // Act
        List<ParsedExportLine> lines = [];
        await foreach (ParsedExportLine line in new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None))
        {
            lines.Add(line);
        }

        // Assert
        lines.Count.ShouldBe(3);
        lines[0].Row!.GossipId.ShouldBe(1);
        lines[1].Error!.LineNumber.ShouldBe(3);
        lines[2].Row!.GossipId.ShouldBe(2);
    }

    [Fact]
    public async Task ParseLinesAsync_WithInvalidUtf8MidStream_ShouldYieldOneErrorAndStop()
    {
        // Arrange: a valid line, a line that fails strict UTF-8 decoding, then a valid line again.
        byte[] content =
        [
            .. Encoding.UTF8.GetBytes("620756992||1||Alpha||NULL||NULL||1\n"),
            0xFF,
            .. Encoding.ASCII.GetBytes("||garbage\n620756992||3||Gamma||NULL||NULL||1"),
        ];
        using MemoryStream stream = new(content);

        // Act
        List<ParsedExportLine> lines = [];
        await foreach (ParsedExportLine line in new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None))
        {
            lines.Add(line);
        }

        // Assert: one wrong byte already refuses the whole upload, so the parser stops at the first one.
        lines.Count.ShouldBe(2);
        lines[0].Row!.GossipId.ShouldBe(1);
        lines[1].Error.ShouldNotBeNull();
        lines[1].Error!.LineNumber.ShouldBe(2);
        lines[1].Error!.Message.ShouldContain("not valid UTF-8");
    }

    [Theory]
    [InlineData("", "||NULL||NULL||1", "\n")]
    [InlineData("\uFEFF", "||NULL||NULL||1||a37cc1683216cd32", "\r\n")]
    public async Task ParseLinesAsync_WithAnInvalidByteFarIntoTheFile_ShouldReturnEveryRowBeforeItAndNameItsLine(
        string fileStart, string columnsAfterTheText, string lineBreak)
    {
        // Arrange: over 20 kB, many times what the reader takes from the stream at once (#1401). The
        // second case has the shape of the patcher's export.
        string validLines = string.Concat(Enumerable.Range(1, 400).Select(
            gossipId => $"620756992||{gossipId}||Witaj w Srodziemiu!{columnsAfterTheText}{lineBreak}"));
        byte[] content =
        [
            .. Encoding.UTF8.GetBytes($"{fileStart}{validLines}620756992||401||Witaj w "),
            0xFF,
            .. Encoding.UTF8.GetBytes($"Srodziemiu!{columnsAfterTheText}{lineBreak}"),
        ];

        // Act
        CollectedLines result = await ParseBytesAsync(content);

        // Assert
        result.Rows.Select(row => row.GossipId).ShouldBe(Enumerable.Range(1, 400).Select(gossipId => (long)gossipId));
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(401);
        error.Message.ShouldContain("not valid UTF-8");
    }

    [Fact]
    public async Task ParseLinesAsync_WithEmptyStream_ShouldYieldNothing()
    {
        // Arrange
        using MemoryStream stream = new([]);

        // Act
        List<ParsedExportLine> lines = [];
        await foreach (ParsedExportLine line in new TranslationExportParser().ParseLinesAsync(stream, CancellationToken.None))
        {
            lines.Add(line);
        }

        // Assert
        lines.ShouldBeEmpty();
    }

    [Fact]
    public async Task ParseLinesAsync_WithTheSevenColumnGoldenFixture_ShouldParseEveryRowAndKeepItsDigest()
    {
        // Act: the digests were computed outside both implementations, so passing means agreement with
        // the contract, not just with itself (ADR-0047).
        CollectedLines parsed = await ParseFixtureAsync("exported-sample-digested.txt");

        // Assert
        parsed.Errors.ShouldBeEmpty();
        parsed.Rows.Count.ShouldBe(9);
        parsed.Rows.ShouldAllBe(row => row.SourceDigest != null);
        parsed.Rows[0].SourceDigest.ShouldBe("a37cc1683216cd32");
        parsed.Rows[0].Content.ShouldBe("Witaj w Srodziemiu!");
    }

    [Fact]
    public async Task ParseLinesAsync_BothGoldenFixtures_ShouldAgreeOnEveryContentField()
    {
        // Act: the same rows at both widths.
        CollectedLines sixColumn = await ParseFixtureAsync("exported-sample.txt");
        CollectedLines sevenColumn = await ParseFixtureAsync("exported-sample-digested.txt");

        // Assert
        sevenColumn.Rows.Select(row => row.Content).ShouldBe(sixColumn.Rows.Select(row => row.Content));
        sevenColumn.Rows.Select(row => row.ArgsOrder).ShouldBe(sixColumn.Rows.Select(row => row.ArgsOrder));
        sevenColumn.Rows.Select(row => row.ArgsId).ShouldBe(sixColumn.Rows.Select(row => row.ArgsId));
        sevenColumn.Rows.Select(row => row.Approved).ShouldBe(sixColumn.Rows.Select(row => row.Approved));
        sixColumn.Rows.ShouldAllBe(row => row.SourceDigest == null);
    }

    [Fact]
    public async Task ParseLinesAsync_SixColumnUpload_ShouldStillImportWithoutADigest()
    {
        // Act: refusing a six-column row would break every existing exported.txt.
        CollectedLines parsed = await ParseTextAsync("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1\r\n");

        // Assert
        parsed.Errors.ShouldBeEmpty();
        parsed.Rows.ShouldHaveSingleItem().SourceDigest.ShouldBeNull();
    }

    [Theory]
    [InlineData("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||0000000000000000")]
    [InlineData("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||eacc6a53f9a2ae91")]
    [InlineData("620756992||1002||Tekst z <--DO_NOT_TOUCH!--> argumentem||1||1||1||a37cc1683216cd32")]
    public async Task ParseLinesAsync_SevenColumnUploadWhoseDigestDoesNotMatchTheRow_ShouldRejectThatRow(string line)
    {
        // Act: it must fail here, not as "source moved" on every player's machine (ADR-0047 §2).
        CollectedLines parsed = await ParseTextAsync($"{line}\r\n");

        // Assert
        parsed.Rows.ShouldBeEmpty();
        parsed.Errors.ShouldHaveSingleItem().Message.ShouldContain("source_digest");
    }

    [Theory]
    [InlineData("a37cc1683216cd32")]
    [InlineData("A37CC1683216CD32")]
    public async Task ParseLinesAsync_SevenColumnUploadWithAMatchingDigest_ShouldAcceptItInEitherCase(string digest)
    {
        // Act: a hand-edited upper-case digest is still the same digest.
        CollectedLines parsed = await ParseTextAsync($"620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||{digest}\r\n");

        // Assert
        parsed.Errors.ShouldBeEmpty();
        parsed.Rows.ShouldHaveSingleItem().SourceDigest.ShouldBe(digest);
    }

    [Fact]
    public async Task ParseLinesAsync_SevenColumnRowWhoseArgsColumnsAreBlankRatherThanNull_ShouldStillVerify()
    {
        // Act: the check hashes the row the way the catalog stores it, so blank and NULL are both
        // absent.
        CollectedLines parsed = await ParseTextAsync("620756992||1001||Witaj w Srodziemiu!||||||1||a37cc1683216cd32\r\n");

        // Assert
        parsed.Errors.ShouldBeEmpty();
        parsed.Rows.ShouldHaveSingleItem().SourceDigest.ShouldBe("a37cc1683216cd32");
    }

    [Theory]
    [InlineData("||1||a37cc1683216cd3")]
    [InlineData("||1||a3")]
    [InlineData("||1||a")]
    [InlineData("||1||7")]
    [InlineData("||1||")]
    [InlineData("||1||a37cc1683216cd3g")]
    [InlineData("||1||a37cc1683216cd321")]
    [InlineData("||1|| a37cc1683216cd32")]
    [InlineData("||1||a37cc1683216cd32\0")]
    [InlineData("||1||a37cc168\0216cd32")]
    [InlineData("||1|")]
    [InlineData("||1|a37cc1683216cd32")]
    [InlineData("||1a37cc1683216cd32")]
    [InlineData("||")]
    public async Task ParseLinesAsync_WithADamagedLastColumn_ShouldRejectTheRowAndNameItsLine(string lineEnd)
    {
        // Arrange: no row of the file has a digest, so only the check of the column itself can refuse line 2.
        string content = $"620756992||1||Alpha||NULL||NULL||1\n620756992||2||Witaj w Srodziemiu!||NULL||NULL{lineEnd}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        result.Rows.ShouldHaveSingleItem().GossipId.ShouldBe(1);
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(2);
        error.Message.ShouldContain("approved column");
    }

    [Theory]
    [InlineData("7", "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("11", "")]
    [InlineData("-1", "")]
    [InlineData("true", "")]
    [InlineData("1\0", "")]
    [InlineData("\uFF11", "")]
    [InlineData("7", "||a37cc1683216cd32")]
    [InlineData("", "||a37cc1683216cd32")]
    [InlineData("   ", "||a37cc1683216cd32")]
    [InlineData("11", "||a37cc1683216cd32")]
    [InlineData("-1", "||a37cc1683216cd32")]
    [InlineData("true", "||a37cc1683216cd32")]
    [InlineData("1\0", "||a37cc1683216cd32")]
    [InlineData("\uFF11", "||a37cc1683216cd32")]
    public async Task ParseLinesAsync_WithAnApprovedColumnOtherThanZeroOrOne_ShouldRejectTheRow(
        string approved, string digestColumn)
    {
        // Act: the digest covers only the text and the args, so a matching one does not excuse the column.
        CollectedLines result = await ParseTextAsync(
            $"620756992||1001||Witaj w Srodziemiu!||NULL||NULL||{approved}{digestColumn}");

        // Assert
        result.Rows.ShouldBeEmpty();
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(1);
        error.Message.ShouldBe(
            $"The approved column '{approved}' is neither 0 nor 1. "
            + "A source_digest that is not 16 hex characters is read as this column too.");
    }

    [Theory]
    [InlineData("0", "", false)]
    [InlineData("1", "", true)]
    [InlineData("1 ", "", true)]
    [InlineData("0\t", "", false)]
    [InlineData(" 1", "", true)]
    [InlineData("0", "||a37cc1683216cd32", false)]
    [InlineData("1", "||a37cc1683216cd32", true)]
    [InlineData("1 ", "||a37cc1683216cd32", true)]
    [InlineData("0\t", "||a37cc1683216cd32", false)]
    public async Task ParseLinesAsync_WithZeroOrOneInTheApprovedColumn_ShouldAcceptTheRow(
        string approved, string digestColumn, bool expectedApproved)
    {
        // Act
        CollectedLines result = await ParseTextAsync(
            $"620756992||1001||Witaj w Srodziemiu!||NULL||NULL||{approved}{digestColumn}");

        // Assert
        result.Errors.ShouldBeEmpty();
        ParsedExportRow row = result.Rows.ShouldHaveSingleItem();
        row.Content.ShouldBe("Witaj w Srodziemiu!");
        row.Approved.ShouldBe(expectedApproved);
    }

    [Theory]
    [InlineData("||1||0")]
    [InlineData("||1||1")]
    [InlineData("||1")]
    public async Task ParseLinesAsync_WithARowThatLostItsDigestAfterRowsWithOne_ShouldNameThatRowAndStop(string lineEnd)
    {
        // Arrange: a digest cut down to 0 or 1, and a line cut right before it, read as good six-column rows.
        string content =
            $"620756992||1||{ColumnsWithDigest}\n"
            + $"620756992||2||{ColumnsWithDigest}\n"
            + $"620756992||3||Witaj w Srodziemiu!||NULL||NULL{lineEnd}\n"
            + $"620756992||4||{ColumnsWithDigest}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        result.Rows.Select(row => row.GossipId).ShouldBe([1L, 2L]);
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(3);
        error.Message.ShouldBe(
            "The row has no source_digest, but line 1 has one. In an export every row has it or none does.");
    }

    [Theory]
    [InlineData("||1||0")]
    [InlineData("||1||1")]
    [InlineData("||1")]
    public async Task ParseLinesAsync_WithAFirstRowThatLostItsDigest_ShouldNameTheFirstRow(string lineEnd)
    {
        // Arrange: the damage shows only on line 2, but line 1 is the damaged one.
        string content =
            $"620756992||1||Witaj w Srodziemiu!||NULL||NULL{lineEnd}\n"
            + $"620756992||2||{ColumnsWithDigest}\n"
            + $"620756992||3||{ColumnsWithDigest}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(1);
        error.Message.ShouldContain("line 2 has one");
    }

    [Fact]
    public async Task ParseLinesAsync_WithSeveralRowsWithoutADigestBeforeTheFirstOneWithIt_ShouldNameTheFirstOfThem()
    {
        // Arrange
        string content =
            "620756992||1||Alpha||NULL||NULL||1\n"
            + "620756992||2||Beta||NULL||NULL||1\n"
            + "620756992||3||Gamma||NULL||NULL||1\n"
            + $"620756992||4||{ColumnsWithDigest}\n"
            + $"620756992||5||{ColumnsWithDigest}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(1);
        error.Message.ShouldContain("line 4 has one");
    }

    [Fact]
    public async Task ParseLinesAsync_WithABomACommentAndABlankLineBeforeTheRows_ShouldNameTheRealLinesOfBothRows()
    {
        // Arrange
        string content =
            "\uFEFF# LOTRO Text Export\r\n"
            + "\r\n"
            + $"620756992||1||{ColumnsWithDigest}\r\n"
            + "# a comment\r\n"
            + "620756992||2||Beta||NULL||NULL||1\r\n";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        ExportParseError error = result.Errors.ShouldHaveSingleItem();
        error.LineNumber.ShouldBe(5);
        error.Message.ShouldContain("line 3 has one");
    }

    [Fact]
    public async Task ParseLinesAsync_WithARefusedRowBeforeGoodRowsWithADigest_ShouldReportOnlyTheRefusedRow()
    {
        // Arrange: a refused row says nothing about the width of the file.
        string content =
            "620756992||1||Alpha||NULL||NULL||7\n"
            + $"620756992||2||{ColumnsWithDigest}\n"
            + $"620756992||3||{ColumnsWithDigest}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        result.Rows.Select(row => row.GossipId).ShouldBe([2L, 3L]);
        result.Errors.ShouldHaveSingleItem().LineNumber.ShouldBe(1);
    }

    [Fact]
    public async Task ParseLinesAsync_WithARefusedRowBetweenTheTwoWidths_ShouldReportTheRefusedRowFirst()
    {
        // Arrange
        string content =
            "620756992||1||Alpha||NULL||NULL||1\n"
            + "620756992||2||Beta||NULL||NULL||7\n"
            + $"620756992||3||{ColumnsWithDigest}";

        // Act
        CollectedLines result = await ParseTextAsync(content);

        // Assert
        result.Errors.Select(error => error.LineNumber).ShouldBe([2, 1]);
        result.Errors[0].Message.ShouldContain("approved column");
        result.Errors[1].Message.ShouldContain("line 3 has one");
    }

    [Fact]
    public async Task ParseLinesAsync_WhenOneParserReadsFilesOfBothWidths_ShouldAcceptEachFile()
    {
        // Arrange: the API holds one parser for its whole life, so one file must not change how the next is read.
        TranslationExportParser parser = new();
        using MemoryStream sevenColumns = new(Encoding.UTF8.GetBytes($"620756992||1||{ColumnsWithDigest}"));
        using MemoryStream sixColumns = new(Encoding.UTF8.GetBytes("620756992||1||Alpha||NULL||NULL||1"));

        // Act
        CollectedLines first = await parser.ParseLinesAsync(sevenColumns, CancellationToken.None).CollectAsync();
        CollectedLines second = await parser.ParseLinesAsync(sixColumns, CancellationToken.None).CollectAsync();

        // Assert
        first.Errors.ShouldBeEmpty();
        first.Rows.ShouldHaveSingleItem();
        second.Errors.ShouldBeEmpty();
        second.Rows.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("Gamma", null)]
    [InlineData("Moria", null)]
    [InlineData("a||b", null)]
    [InlineData("a||1", "1")]
    [InlineData("Koniec rury|", null)]
    [InlineData("Tekst z <--DO_NOT_TOUCH!--> i <--DO_NOT_TOUCH!-->", "1-2")]
    public async Task ParseLinesAsync_WithARowCutAtAnyPosition_ShouldReportExactlyThatRow(string text, string? args)
    {
        // Arrange: the digest of "Gamma" starts with 0 and the one of "Moria" with 1, so one of their cuts
        // leaves a value that is legal in the approved column.
        string argsColumn = args ?? "NULL";
        string digest = SourceHash.Compute(text, args, args).ToWireDigest();
        string row = $"620756992||3||{text}||{argsColumn}||{argsColumn}||1||{digest}";
        string goodRows = $"620756992||1||{ColumnsWithDigest}\n620756992||2||{ColumnsWithDigest}";
        List<string> missedCuts = [];

        // Act
        for (int length = 1; length < row.Length; length++)
        {
            string cutRow = row[..length];
            CollectedLines cutRowLast = await ParseTextAsync($"{goodRows}\n{cutRow}");
            CollectedLines cutRowFirst = await ParseTextAsync($"{cutRow}\n{goodRows}");

            if (cutRowLast.Errors is not [{ LineNumber: 3 }])
            {
                missedCuts.Add($"last: {cutRow}");
            }

            if (cutRowFirst.Errors is not [{ LineNumber: 1 }])
            {
                missedCuts.Add($"first: {cutRow}");
            }
        }

        // Assert
        missedCuts.ShouldBeEmpty();
    }
}
