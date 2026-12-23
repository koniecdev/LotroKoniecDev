using System.Collections;
using System.Reflection;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Parsers;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Parsers;

public sealed class TranslationFileParserTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly TranslationFileParser _parser;

    public TranslationFileParserTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), $"LotroTests_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDirectory);
        _parser = new TranslationFileParser();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void ParseFile_NullPath_ShouldThrowArgumentException()
    {
        // Act
        Func<Result<TranslationParseResult>> action = () => _parser.ParseFile(null!);

        // Assert
        action.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void ParseFile_EmptyPath_ShouldThrowArgumentException()
    {
        // Act
        Func<Result<TranslationParseResult>> action = () => _parser.ParseFile("   ");

        // Assert
        action.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void ParseFile_NonExistentFile_ShouldReturnFailure()
    {
        // Arrange
        string nonExistentPath = Path.Combine(_tempDirectory, "nonexistent.txt");

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(nonExistentPath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.FileNotFound");
    }

    [Fact]
    public void ParseFile_EmptyFile_ShouldReturnEmptyList()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "empty.txt");
        File.WriteAllText(filePath, "");

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.ShouldBeEmpty();
    }

    [Fact]
    public void ParseFile_WithComments_ShouldSkipCommentLines()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "comments.txt");
        string content = """
                         # This is a comment
                         100||200||Test content||NULL||NULL||1
                         # Another comment
                           # Comment with leading spaces
                         """;
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.Count.ShouldBe(1);
    }

    [Fact]
    public void ParseFile_ValidLine_ShouldParseCorrectly()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "valid.txt");
        string content = "12345||67890||Hello World||NULL||NULL||1";
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.Count.ShouldBe(1);
        result.Value.Translations[0].FileId.ShouldBe(12345);
        result.Value.Translations[0].GossipId.ShouldBe(67890UL);
        result.Value.Translations[0].Content.ShouldBe("Hello World");
        result.Value.Translations[0].ArgsOrder.ShouldBeNull();
        result.Value.Translations[0].ArgsId.ShouldBeNull();
    }

    [Fact]
    public void ParseFile_WithArgsOrder_ShouldParseArgsCorrectly()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "args.txt");
        string content = "100||200||Content||1-2-3||4-5-6||1";
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations[0].ArgsOrder.ShouldBe(new[] { 0, 1, 2 }); // 1-indexed to 0-indexed
        result.Value.Translations[0].ArgsId.ShouldBe(new[] { 3, 4, 5 });
    }

    [Fact]
    public void ParseFile_WithEscapedNewlines_ShouldUnescapeCorrectly()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "escaped.txt");
        string content = @"100||200||Line1\nLine2\rLine3||NULL||NULL||1";
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations[0].Content.ShouldBe("Line1\nLine2\rLine3");
    }

    [Fact]
    public void ParseFile_MultipleLines_ShouldSortByFileIdAndGossipId()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "multiple.txt");
        string content = """
                         200||300||Third||NULL||NULL||1
                         100||200||First||NULL||NULL||1
                         100||300||Second||NULL||NULL||1
                         """;
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.Count.ShouldBe(3);
        result.Value.Translations[0].FileId.ShouldBe(100);
        result.Value.Translations[0].GossipId.ShouldBe(200UL);
        result.Value.Translations[1].FileId.ShouldBe(100);
        result.Value.Translations[1].GossipId.ShouldBe(300UL);
        result.Value.Translations[2].FileId.ShouldBe(200);
        result.Value.Translations[2].GossipId.ShouldBe(300UL);
    }

    [Fact]
    public void ParseLine_EmptyLine_ShouldReturnFailure()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.InvalidFormat");
    }

    [Fact]
    public void ParseLine_InsufficientFields_ShouldReturnFailure()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Content");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.InvalidFormat");
    }

    [Fact]
    public void ParseLine_InvalidFileId_ShouldReturnFailure()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("not_a_number||200||Content||NULL||NULL||1");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.ParseError");
    }

    [Fact]
    public void ParseLine_InvalidGossipId_ShouldReturnFailure()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||not_a_number||Content||NULL||NULL||1");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.ParseError");
    }

    [Theory]
    [InlineData("100||2147483647||Content||NULL||NULL||1", 2147483647UL)]                       // int.MaxValue — the old ceiling
    [InlineData("100||2147483648||Content||NULL||NULL||1", 2147483648UL)]                       // int.MaxValue + 1 — previously warn-skipped (silent loss)
    [InlineData("100||9223372036854775808||Content||NULL||NULL||1", 9223372036854775808UL)]     // long.MaxValue + 1 — the high-bit band long cannot hold
    [InlineData("100||18446744073709551615||Content||NULL||NULL||1", 18446744073709551615UL)]   // ulong.MaxValue — full 8-byte range the exporter can write
    public void ParseLine_GossipIdAtOrAboveIntMaxValue_ShouldParseFullUnsignedRange(string line, ulong expectedGossipId)
    {
        // Act
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.GossipId.ShouldBe(expectedGossipId);
    }

    [Theory]
    [InlineData("100||-5||Content||NULL||NULL||1")]                          // negative — meaningless for an unsigned 8-byte id
    [InlineData("100||18446744073709551616||Content||NULL||NULL||1")]        // ulong.MaxValue + 1 — beyond the 8-byte range
    public void ParseLine_GossipIdOutsideUnsignedRange_ShouldReturnFailure(string line)
    {
        // Act: a per-line failure, not an OverflowException that aborts the whole file.
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.ParseError");
    }

    [Fact]
    public void ParseLine_ValidLine_ShouldReturnSuccess()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Test content||NULL||NULL||1");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.FileId.ShouldBe(100);
        result.Value.GossipId.ShouldBe(200UL);
        result.Value.Content.ShouldBe("Test content");
    }

    [Fact]
    public void ParseLine_ApprovedField_ShouldParseAsTrue()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Content||NULL||NULL||1");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsApproved.ShouldBeTrue();
    }

    [Fact]
    public void ParseLine_UnapprovedField_ShouldParseAsFalse()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Content||NULL||NULL||0");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsApproved.ShouldBeFalse();
    }

    [Fact]
    public void ParseLine_FiveFields_ShouldReturnFailure()
    {
        // Act: missing approved field
        Result<Translation> result = _parser.ParseLine("100||200||Content||NULL||NULL");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.InvalidFormat");
    }

    [Fact]
    public void ParseLine_ContentContainsSeparator_ShouldPreserveFullContent()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Left||Right||NULL||NULL||1");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.FileId.ShouldBe(100);
        result.Value.GossipId.ShouldBe(200UL);
        result.Value.Content.ShouldBe("Left||Right");
        result.Value.ArgsOrder.ShouldBeNull();
        result.Value.ArgsId.ShouldBeNull();
        result.Value.IsApproved.ShouldBeTrue();
    }

    [Theory]
    [InlineData("100||200||a||b||NULL||NULL||1", "a||b")]              // separator inside content
    [InlineData("100||200||||trailing||NULL||NULL||1", "||trailing")] // content starts with separator
    [InlineData("100||200||leading||||NULL||NULL||1", "leading||")]   // content ends with separator
    [InlineData("100||200||a||b||c||NULL||NULL||1", "a||b||c")]       // multiple separators
    [InlineData("100||200||||NULL||NULL||1", "")]                     // empty content, minimum field count
    public void ParseLine_ContentWithSeparators_ShouldRecoverExactContent(string line, string expectedContent)
    {
        // Act
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(expectedContent);
    }

    [Fact]
    public void ParseLine_ContentContainsSeparatorWithArgs_ShouldKeepContentAndArgsSeparate()
    {
        // Act
        Result<Translation> result = _parser.ParseLine("100||200||Tekst||z argumentem||1-2||3-4||0");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe("Tekst||z argumentem");
        result.Value.ArgsOrder.ShouldBe(new[] { 0, 1 });
        result.Value.ArgsId.ShouldBe(new[] { 2, 3 });
        result.Value.IsApproved.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Left||Right")]
    [InlineData("||leading")]
    [InlineData("trailing||")]
    [InlineData("a||b||c")]
    [InlineData("Witaj||w Srodziemiu||przyjacielu")]
    public void ParseLine_ContentWithSeparators_ShouldRoundTripToIdenticalContent(string content)
    {
        // Arrange: the six-column export line format.
        string serializedLine = $"100||200||{content}||NULL||NULL||1";

        // Act
        Result<Translation> result = _parser.ParseLine(serializedLine);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(content);
    }

    [Fact]
    public void ParseFile_WithInvalidLines_ShouldSkipContinueAndReportTheRejectedLine()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "mixed.txt");
        string content = """
                         100||200||Valid line||NULL||NULL||1
                         invalid||line||missing||fields
                         300||400||Another valid||NULL||NULL||1
                         """;
        File.WriteAllText(filePath, content);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert: a rejected line is reported, never dropped in silence (ADR-0042).
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.Count.ShouldBe(2);
        result.Value.Warnings.ShouldHaveSingleItem();
        result.Value.RejectedLineCount.ShouldBe(1);
    }

    [Fact]
    public void ParseFile_WithMoreRejectedLinesThanTheWarningCap_ShouldQuoteTheCapAndCountTheRest()
    {
        // Arrange: 150 malformed rows. A real polish.txt is ~790k rows, so the quoted list is capped
        // (spec 0006), but the count must stay exact.
        string filePath = Path.Combine(_tempDirectory, "all-bad.txt");
        File.WriteAllLines(filePath, Enumerable.Range(0, 150).Select(index => $"100||{index}||Content||1-x||NULL||1"));

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Translations.ShouldBeEmpty();
        result.Value.RejectedLineCount.ShouldBe(150);
        result.Value.Warnings.Count.ShouldBe(101);
        result.Value.Warnings[^1].ShouldContain("and 50 more rejected lines");
    }

    [Theory]
    [InlineData("100||200||Content||1-x||NULL||1", "args_order")]
    [InlineData("100||200||Content||NULL||1-x||1", "args_id")]
    [InlineData("100||200||Content||1--2||NULL||1", "args_order")]
    [InlineData("100||200||Content||ONE||NULL||1", "args_order")]
    [InlineData("100||200||Content|| 1-2||NULL||1", "args_order")]
    [InlineData("100||200||Content||99999999999||NULL||1", "args_order")]
    public void ParseLine_MalformedArgsColumn_ShouldFailInsteadOfSwallowingIt(string line, string column)
    {
        // Act: a null here would patch a fragment without its argument order and tell nobody
        // (ADR-0042).
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.ParseError");
        result.Error.Message.ShouldContain(column);
    }

    [Theory]
    [InlineData("NULL")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseLine_AbsentArgsColumn_ShouldParseAsNoArguments(string absent)
    {
        // Act: every spelling of "this row carries no argument order" stays a success.
        Result<Translation> result = _parser.ParseLine($"100||200||Content||{absent}||{absent}||1");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ArgsOrder.ShouldBeNull();
        result.Value.ArgsId.ShouldBeNull();
    }

    [Theory]
    [InlineData("abc|")]
    [InlineData("abc||")]
    [InlineData("abc|||")]
    [InlineData("|")]
    [InlineData("||")]
    [InlineData("|||")]
    [InlineData("|abc|")]
    [InlineData("a|b|")]
    public void ParseLine_ContentEndingInPipes_ShouldKeepEveryPipeAndLeaveTheArgsColumnsClean(string content)
    {
        // Arrange: the boundary is found by scanning backward (ADR-0042), so the last two pipes of
        // a run are the separator and everything before them stays content (#597).
        string line = $"620756992||1001||{content}||1-2||3-4||1";

        // Act
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(content);
        result.Value.ArgsOrder.ShouldBe(new[] { 0, 1 });
        result.Value.ArgsId.ShouldBe(new[] { 2, 3 });
    }

    [Fact]
    public void ParseLine_SevenColumnLine_ShouldCarryTheSourceDigest()
    {
        // Act: the digest is the value the write guard compares the fragment against, so it has to
        // reach the parsed row intact (ADR-0047).
        Result<Translation> result = new TranslationFileParser()
            .ParseLine("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1||a37cc1683216cd32");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SourceDigest.ShouldBe("a37cc1683216cd32");
        result.Value.Content.ShouldBe("Witaj w Srodziemiu!");
        result.Value.IsApproved.ShouldBeTrue();
    }

    [Fact]
    public void ParseLine_SixColumnLine_ShouldSucceedWithoutADigestRatherThanRejectTheRow()
    {
        // Act: rejecting here would turn a six-column file into NoTranslationsEveryLineRejected,
        // which the launch path turns into RepatchFailed (ADR-0047 §3). The write guard skips such
        // rows; the parser never does.
        Result<Translation> result = new TranslationFileParser()
            .ParseLine("620756992||1001||Witaj w Srodziemiu!||NULL||NULL||1");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SourceDigest.ShouldBeNull();
    }

    [Fact]
    public void ParseLine_SevenColumnLineWhoseContentHoldsTheSeparatorAndTrailingPipes_ShouldCarveBothEnds()
    {
        // Act: the seventh column adds one backward step; the content boundary must not move.
        Result<Translation> result = new TranslationFileParser()
            .ParseLine("620756992||1009||Trzy rury|||||1-2||3-4||1||2f2d1cb2f502250a");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe("Trzy rury|||");
        result.Value.SourceDigest.ShouldBe("2f2d1cb2f502250a");
    }

    [Fact]
    public void ParseFile_WithTheGoldenOlderDigestLine_ShouldAttachItsDigestsToTheRow()
    {
        // Arrange: the bytes the TMS serializer writes (OlderDigestLineGoldenCase, ADR-0047 amendment of
        // 2026-12-19).
        string filePath = Path.Combine(_tempDirectory, "older-golden.txt");
        File.WriteAllText(filePath, OlderDigestLineGoldenCase.Lines);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        Translation row = result.Value.Translations.ShouldHaveSingleItem();
        row.FileId.ShouldBe(OlderDigestLineGoldenCase.FileId);
        row.GossipId.ShouldBe((ulong)OlderDigestLineGoldenCase.GossipId);
        row.Content.ShouldBe(OlderDigestLineGoldenCase.Content);
        row.SourceDigest.ShouldBe(OlderDigestLineGoldenCase.SourceDigest);
        row.OlderDigests.ShouldBe(OlderDigestLineGoldenCase.OlderDigests, ignoreOrder: true);
        result.Value.Warnings.ShouldBeEmpty();
        result.Value.OlderDigestWarnings.ShouldBeEmpty();
        result.Value.RejectedLineCount.ShouldBe(0);
    }

    [Fact]
    public void ParseFile_OlderDigestLineBeforeItsRow_ShouldStillAttachIt()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "older-first.txt");
        File.WriteAllLines(filePath,
        [
            "#older||100||200||00112233445566ff",
            "100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32"
        ]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests.ShouldBe(["00112233445566ff"]);
    }

    [Fact]
    public void ParseFile_TwoOlderDigestLinesForOneRow_ShouldGiveTheRowBothLists()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "older-twice.txt");
        File.WriteAllLines(filePath,
        [
            "100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32",
            "#older||100||200||00112233445566ff",
            "#older||100||200||9c02e4d1a7f0b366||ffeeddccbbaa0099"
        ]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests
            .ShouldBe(["00112233445566ff", "9c02e4d1a7f0b366", "ffeeddccbbaa0099"], ignoreOrder: true);
    }

    [Fact]
    public void ParseFile_RowListedTwiceWithOneOlderDigestLine_ShouldGiveTheDigestsToBothCopies()
    {
        // Arrange: a hand-made file may list a key twice; the write guard sees each copy on its own.
        string filePath = Path.Combine(_tempDirectory, "older-duplicate-row.txt");
        File.WriteAllLines(filePath,
        [
            "100||200||Pierwsza||NULL||NULL||1||a37cc1683216cd32",
            "100||200||Druga||NULL||NULL||1||a37cc1683216cd32",
            "#older||100||200||00112233445566ff"
        ]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.Count.ShouldBe(2);
        result.Value.Translations.ShouldAllBe(row => row.OlderDigests.Count == 1 && row.OlderDigests.Contains("00112233445566ff"));
    }

    [Fact]
    public void ParseFile_OlderDigestsInUpperCaseOrRepeated_ShouldBeKeptOnceInLowerCase()
    {
        // Arrange: the write guard looks the fragment's lower-case digest up in the set as it is, and a
        // hand-edited file may use upper case or list a digest twice.
        string filePath = Path.Combine(_tempDirectory, "older-case.txt");
        File.WriteAllLines(filePath,
        [
            "100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32",
            "#older||100||200||00112233445566FF||00112233445566ff",
            "#older||100||200||00112233445566ff"
        ]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests.ShouldBe(["00112233445566ff"]);
    }

    [Fact]
    public void ParseFile_SameGossipIdInTwoFiles_ShouldAttachTheDigestsOnlyToTheRowOfTheirFile()
    {
        // Arrange: a gossip id is unique only inside its file, so the line is matched on both ids.
        string filePath = Path.Combine(_tempDirectory, "older-two-files.txt");
        File.WriteAllLines(filePath,
        [
            "100||200||W pliku 100||NULL||NULL||1||a37cc1683216cd32",
            "101||200||W pliku 101||NULL||NULL||1||a37cc1683216cd32",
            "#older||101||200||00112233445566ff"
        ]);

        // Act
        IReadOnlyList<Translation> rows = _parser.ParseFile(filePath).Value.Translations;

        // Assert
        rows.Single(row => row.FileId == 100).OlderDigests.ShouldBeEmpty();
        rows.Single(row => row.FileId == 101).OlderDigests.ShouldBe(["00112233445566ff"]);
    }

    [Fact]
    public void ParseFile_OlderDigestLineWithNoRow_ShouldBeIgnoredWithoutAWarning()
    {
        // Arrange: the row may have left the file while the line stayed in a hand-edited copy.
        string filePath = Path.Combine(_tempDirectory, "older-orphan.txt");
        File.WriteAllLines(filePath,
        [
            "100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32",
            "#older||100||999||00112233445566ff"
        ]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests.ShouldBeEmpty();
        result.Value.OlderDigestWarnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("#older||100||200")]
    [InlineData("#older||")]
    [InlineData("#older||abc||200||00112233445566ff")]
    [InlineData("#older||100||-1||00112233445566ff")]
    [InlineData("#older||100||200||not-a-digest")]
    [InlineData("#older||100||200||00112233445566f")]
    [InlineData("#older||100||200||00112233445566ff||")]
    [InlineData("#older||100||200||00112233445566ff||Zażółć gęślą")]
    public void ParseFile_BrokenOlderDigestLine_ShouldReportItApartAndKeepTheRowWithoutDigests(string brokenLine)
    {
        // Arrange: a broken line rejects no row (ADR-0047 amendment of 2026-12-19), so it must not reach
        // Warnings or RejectedLineCount, which decide whether the file patched nothing.
        string filePath = Path.Combine(_tempDirectory, "older-broken.txt");
        File.WriteAllLines(filePath, ["100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32", brokenLine]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests.ShouldBeEmpty();
        result.Value.OlderDigestWarnings.ShouldHaveSingleItem().ShouldContain(brokenLine);
        result.Value.Warnings.ShouldBeEmpty();
        result.Value.RejectedLineCount.ShouldBe(0);
    }

    [Fact]
    public void ParseFile_RejectedRowNextToABrokenOlderDigestLine_ShouldKeepTheRowAsTheFirstReason()
    {
        // Arrange: when every row is rejected, the patch reports Warnings[0] as the reason, so a broken
        // #older line must never take that place.
        string filePath = Path.Combine(_tempDirectory, "older-broken-and-rejected.txt");
        File.WriteAllLines(filePath, ["#older||100||200||xyz", "100||200||Content||1-x||NULL||1"]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldBeEmpty();
        result.Value.RejectedLineCount.ShouldBe(1);
        result.Value.Warnings.ShouldHaveSingleItem().ShouldContain("args_order");
        result.Value.OlderDigestWarnings.ShouldHaveSingleItem();
    }

    [Fact]
    public void ParseFile_WithMoreBrokenOlderDigestLinesThanTheWarningCap_ShouldQuoteTheCapAndCountTheRest()
    {
        // Arrange
        string filePath = Path.Combine(_tempDirectory, "older-all-broken.txt");
        File.WriteAllLines(filePath, Enumerable.Range(0, 150).Select(index => $"#older||100||{index}||xyz"));

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.OlderDigestWarnings.Count.ShouldBe(101);
        result.Value.OlderDigestWarnings[^1].ShouldContain("and 50 more broken #older lines");
        result.Value.Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("# older||100||200||00112233445566ff")]
    [InlineData("#OLDER||100||200||00112233445566ff")]
    [InlineData(" #older||100||200||00112233445566ff")]
    [InlineData("#older lines follow their rows")]
    public void ParseFile_CommentThatIsNotAnOlderDigestLine_ShouldStayAComment(string comment)
    {
        // Arrange: only the exact prefix the TMS writes is read; every other # line is a comment, as in
        // every released copy.
        string filePath = Path.Combine(_tempDirectory, "older-lookalike.txt");
        File.WriteAllLines(filePath, ["100||200||Nowa wersja||NULL||NULL||1||a37cc1683216cd32", comment]);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        result.Value.Translations.ShouldHaveSingleItem().OlderDigests.ShouldBeEmpty();
        result.Value.OlderDigestWarnings.ShouldBeEmpty();
        result.Value.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void ParseFile_WithEveryHashLineRemoved_ShouldGiveTheSameRows()
    {
        // Arrange: a released copy skips every # line, so this is what it reads from the new file. The
        // rows must be the same, field by field, with or without the #older lines (#1728, criterion 3).
        string[] rows =
        [
            "100||200||Masz <--DO_NOT_TOUCH!--> zlota||2-1||1-2||1||a37cc1683216cd32",
            "100||201||Druga||NULL||NULL||1||9c02e4d1a7f0b366",
            "100||202||Nie zatwierdzona||NULL||NULL||0||00112233445566ff"
        ];
        string withOlderLines = Path.Combine(_tempDirectory, "with-older.txt");
        string withoutHashLines = Path.Combine(_tempDirectory, "without-hash.txt");
        File.WriteAllLines(withOlderLines,
        [
            rows[0], "#older||100||200||00112233445566ff||9c02e4d1a7f0b366",
            rows[1], "#older||100||201||ffeeddccbbaa0099",
            rows[2]
        ]);
        File.WriteAllLines(withoutHashLines, rows);

        // Act
        IReadOnlyList<Translation> newReader = _parser.ParseFile(withOlderLines).Value.Translations;
        IReadOnlyList<Translation> releasedReader = _parser.ParseFile(withoutHashLines).Value.Translations;

        // Assert: every property but the digests, read through reflection, so a property added to Translation
        // later and not copied when the digests are attached fails here.
        PropertyInfo[] comparedProperties = typeof(Translation).GetProperties()
            .Where(property => property.Name != nameof(Translation.OlderDigests))
            .ToArray();
        newReader.Count.ShouldBe(releasedReader.Count);
        for (int index = 0; index < newReader.Count; index++)
        {
            foreach (PropertyInfo property in comparedProperties)
            {
                object? newValue = property.GetValue(newReader[index]);
                object? releasedValue = property.GetValue(releasedReader[index]);

                if (newValue is IEnumerable newSequence and not string)
                {
                    newSequence.Cast<object>().ShouldBe(((IEnumerable)releasedValue!).Cast<object>(), property.Name);
                }
                else
                {
                    newValue.ShouldBe(releasedValue, property.Name);
                }
            }
        }
    }

    [Theory]
    [InlineData("{0}||200||Content||NULL||NULL||1", "is not a valid integer.")]
    [InlineData("100||{0}||Content||NULL||NULL||1", "is not a valid integer.")]
    [InlineData("100||200||Content||{0}||NULL||1", "is neither NULL nor a '-' separated list of integers.")]
    [InlineData("100||200||Content||NULL||{0}||1", "is neither NULL nor a '-' separated list of integers.")]
    [InlineData("#older||{0}||200||00112233445566ff", "is not a valid integer.")]
    [InlineData("#older||100||{0}||00112233445566ff", "is not a valid integer.")]
    [InlineData("#older||100||200||{0}", "is not a digest of 16 hex characters.")]
    public void ParseFile_LongBrokenValue_ShouldCutTheLineAndTheValueButKeepTheExplanation(string lineFormat, string explanation)
    {
        // Arrange: both quotes end up in the player's log, so neither may be as long as the line (#1716).
        string line = lineFormat.Replace("{0}", new string('x', 10_000), StringComparison.Ordinal);
        string filePath = Path.Combine(_tempDirectory, "long-value.txt");
        File.WriteAllText(filePath, line);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        string warning = result.Value.Warnings.Concat(result.Value.OlderDigestWarnings).ShouldHaveSingleItem();
        warning.ShouldStartWith($"Error parsing line '{line[..200]}… (characters cut: {line.Length - 200})': ");
        warning.ShouldEndWith($"'{new string('x', 200)}… (characters cut: 9800)' {explanation}");
        warning.Length.ShouldBeLessThan(600);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#older||")]
    public void ParseFile_LongLineWithTooFewFields_ShouldCutTheLine(string prefix)
    {
        // Arrange
        string line = prefix + new string('x', 10_000);
        string filePath = Path.Combine(_tempDirectory, "long-line.txt");
        File.WriteAllText(filePath, line);

        // Act
        Result<TranslationParseResult> result = _parser.ParseFile(filePath);

        // Assert
        string warning = result.Value.Warnings.Concat(result.Value.OlderDigestWarnings).ShouldHaveSingleItem();
        warning.ShouldContain($"line '{line[..200]}… (characters cut: {line.Length - 200})'");
        warning.Length.ShouldBeLessThan(400);
    }

    [Theory]
    [InlineData("\t", "[U+0009]")]
    [InlineData("\u0007", "[U+0007]")]
    [InlineData("\u001B", "[U+001B]")]
    [InlineData("\u0085", "[U+0085]")]
    [InlineData("\u00AD", "[U+00AD]")]
    [InlineData("\u200B", "[U+200B]")]
    [InlineData("\u2028", "[U+2028]")]
    [InlineData("\u2029", "[U+2029]")]
    [InlineData("\u202E", "[U+202E]")]
    [InlineData("\uFEFF", "[U+FEFF]")]
    [InlineData("\U000E0001", "[U+E0001]")]
    public void ParseLine_BrokenLineWithAHiddenCharacter_ShouldShowItsCodeInBothQuotes(string hidden, string shown)
    {
        // Act
        Result<Translation> result = _parser.ParseLine($"100||200||Content||1{hidden}2||NULL||1");

        // Assert
        result.Error.Message.ShouldBe(
            $"Error parsing line '100||200||Content||1{shown}2||NULL||1': "
            + $"The args_order column '1{shown}2' is neither NULL nor a '-' separated list of integers.");
    }

    [Theory]
    [InlineData(200, "")]
    [InlineData(201, "… (characters cut: 1)")]
    public void ParseLine_BrokenLineAroundTheQuoteLimit_ShouldCutOnlyWhatIsOverIt(int length, string expectedEnd)
    {
        // Act
        Result<Translation> result = _parser.ParseLine(new string('x', length));

        // Assert
        result.Error.Message.ShouldContain($"in line '{new string('x', 200)}{expectedEnd}'");
    }

    [Theory]
    [InlineData(199, 199)]
    [InlineData(198, 200)]
    public void ParseLine_BrokenLineWithAnEmojiAtTheCut_ShouldNeverKeepHalfOfIt(int charactersBefore, int expectedKept)
    {
        // Arrange: an emoji is two characters in memory.
        string line = new string('x', charactersBefore) + "\U0001F600" + new string('x', 50);

        // Act
        Result<Translation> result = _parser.ParseLine(line);

        // Assert
        result.Error.Message.ShouldContain($"in line '{line[..expectedKept]}… (characters cut: {line.Length - expectedKept})'");
    }

    [Fact]
    public void ParseLine_LongBrokenLineOfHiddenCharacters_ShouldCountTheCharactersOfTheFileAndNotOfTheirCodes()
    {
        // Act
        Result<Translation> result = _parser.ParseLine(new string('\u0007', 250));

        // Assert
        string codes = string.Concat(Enumerable.Repeat("[U+0007]", 200));
        result.Error.Message.ShouldContain($"in line '{codes}… (characters cut: 50)'");
    }
}
