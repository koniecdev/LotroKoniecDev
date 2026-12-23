using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Unit.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class PatchingServiceTests
{
    private const int DatHandle = 42;
    private const int TextFileId = 0x25000001;
    private const int TextFileId2 = 0x25000002;
    private const int TextFileId3 = 0x25000003;
    private const ulong FragmentId1 = 1001;
    private const ulong FragmentId2 = 1002;
    private const ulong FragmentId3 = 1003;

    /// <summary>The text every fixture fragment holds, so the guard's "pristine English" clause is the default.</summary>
    private const string FixtureFragmentText = "Test";

    /// <summary>
    /// The digest of the fixture fragment's own export form (ADR-0047 §3, rule (a)): a row made for the
    /// English the DAT holds. <see cref="CreateTranslation"/> uses it by default.
    /// </summary>
    private static readonly string PristineSourceDigest = SourceDigest.ForExportForm(FixtureFragmentText, 0);

    private readonly IDatFileHandler _datFileHandler;
    private readonly ITranslationParser _translationParser;
    private readonly ITranslationLedger _translationLedger;
    private readonly ISubFileIterationSnapshotStore _snapshotStore;
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly PatchingService _sut;

    [Fact]
    public void ApplyTranslations_HappyPath_ShouldReturnPatchSummary()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalTranslations.ShouldBe(1);
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_TranslationParseFails_ShouldReturnFailure()
    {
        // Arrange
        SetupAllPassingDefaults();
        Error parseError = new("Translation.ParseError", "Bad format", ErrorType.Validation);
        _translationParser.ParseFile(Arg.Any<string>())
            .Returns(Result.Failure<TranslationParseResult>(parseError));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.ParseError");
    }

    [Fact]
    public void ApplyTranslations_WhenTheParserRejectedALine_ShouldSurfaceItsWarningInTheSummary()
    {
        // Arrange: the summary is the only channel the CLI prints, so a warning that does not reach
        // it is swallowed (ADR-0042).
        SetupAllPassingDefaults();
        SetupParsedFile([CreateTranslation()], ["Line 7: the args_order column '1-x' is malformed."]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Warnings.ShouldContain("Line 7: the args_order column '1-x' is malformed.");
    }

    [Fact]
    public void ApplyTranslations_WhenEveryLineWasRejected_ShouldSayWhyInsteadOfJustNoTranslations()
    {
        // Arrange: the CLI prints the warning list only after a success, so on this path the reason
        // must be inside the Error, or a broken polish.txt reports a bare "No translations to apply"
        // (ADR-0042).
        SetupAllPassingDefaults();
        SetupParsedFile([], ["Error parsing line '1||2||c||1-x||NULL||1': the args_order column is malformed."]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.NoTranslations");
        result.Error.Message.ShouldContain("args_order");
    }

    [Fact]
    public void ApplyTranslations_WhenTheFileHeldNoRowsAtAll_ShouldReportPlainNoTranslations()
    {
        // Arrange: an empty or comments-only file is not a corruption: nothing was rejected, so there
        // is no reason to give.
        SetupAllPassingDefaults();
        SetupParsedFile([], []);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.NoTranslations");
        result.Error.Message.ShouldBe("No translations to apply.");
    }

    [Fact]
    public void ApplyTranslations_NoTranslations_ShouldReturnFailure()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations();

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translation.NoTranslations");
    }

    [Fact]
    public void ApplyTranslations_DatFileOpenFails_ShouldReturnFailure()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        Error openError = new("DatFile.CannotOpen", "Locked", ErrorType.IoError);
        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite).Returns(Result.Failure<int>(openError));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DatFile.CannotOpen");
    }

    [Theory]
    [InlineData(DatFileWriteRefusal.ReadOnly, "DatFile.ReadOnly")]
    [InlineData(DatFileWriteRefusal.AccessDenied, "DatFile.WriteAccessDenied")]
    [InlineData(DatFileWriteRefusal.InUse, "DatFile.InUse")]
    [InlineData(DatFileWriteRefusal.Other, "DatFile.CannotOpenForWriting")]
    [InlineData(DatFileWriteRefusal.NotFound, "DatFile.NotFound")]
    public void ApplyTranslations_DatFileOpenFailsAndTheFileNamesWhy_ShouldReturnThatReason(
        DatFileWriteRefusal refusal,
        string expectedCode)
    {
        // Arrange: a native refusal gives no reason, so the file is asked why (#1248).
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        string datFilePath = Path.Combine(Path.GetTempPath(), "game", "client_local_English.dat");
        _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite)
            .Returns(Result.Failure<int>(DomainErrors.DatFile.CannotOpen(datFilePath)));
        _writeAccessChecker.CheckFile(datFilePath).Returns(new DatFileWriteCheck(refusal, "Access is denied."));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", datFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedCode);
        result.Error.Message.ShouldContain(datFilePath);
    }

    [Fact]
    public void ApplyTranslations_DatFileOpenFailsButTheFileOpensForWriting_ShouldKeepTheOpenError()
    {
        // Arrange: a refusal the file check cannot see, such as a DAT the library cannot read.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        const string datFilePath = "/game/client_local_English.dat";
        Error openError = DomainErrors.DatFile.CannotOpen(datFilePath);
        _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite).Returns(Result.Failure<int>(openError));
        _writeAccessChecker.CheckFile(datFilePath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.None));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", datFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(openError);
    }

    [Fact]
    public void ApplyTranslations_DatFileOpenFailsWithItsOwnReason_ShouldKeepThatReason()
    {
        // Arrange: a missing datexport.dll already says what is wrong, even where the file would
        // also refuse a write.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        const string datFilePath = "/game/client_local_English.dat";
        Error openError = DomainErrors.DatFile.CannotOpen($"{datFilePath}: datexport.dll not found.");
        _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite).Returns(Result.Failure<int>(openError));
        _writeAccessChecker.CheckFile(datFilePath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.AccessDenied));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", datFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(openError);
    }

    [Fact]
    public void ApplyTranslations_AStoppedWriteCannotBeFinishedAndTheFileNamesWhy_ShouldReturnThatReason()
    {
        // Arrange: a file without write rights cannot be finished, and that is what the player can change (#1248).
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        const string datFilePath = "/game/client_local_English.dat";
        _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite)
            .Returns(Result.Failure<int>(DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath)));
        _writeAccessChecker.CheckFile(datFilePath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.AccessDenied));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", datFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DatFile.WriteAccessDenied");
    }

    [Fact]
    public void ApplyTranslations_AStoppedWriteCannotBeFinishedButTheFileOpens_ShouldKeepThatError()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        const string datFilePath = "/game/client_local_English.dat";
        Error openError = DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath);
        _datFileHandler.Open(datFilePath, DatFileAccess.ReadWrite).Returns(Result.Failure<int>(openError));
        _writeAccessChecker.CheckFile(datFilePath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.None));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", datFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(openError);
    }

    [Fact]
    public void ApplyTranslations_FileNotInDat_ShouldSkipAndWarn()
    {
        // Arrange
        SetupAllPassingDefaults();

        const int missingFileId = 0x25999999;
        Translation translation = CreateTranslation(fileId: missingFileId);
        SetupTranslations(translation);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldContain(w => w.Contains("not found in DAT"));
    }

    [Fact]
    public void ApplyTranslations_NonTextFile_ShouldSkipAndWarn()
    {
        // Arrange
        SetupAllPassingDefaults();

        const int nonTextFileId = 0x10000001;
        Translation translation = CreateTranslation(fileId: nonTextFileId);
        SetupTranslations(translation);

        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { nonTextFileId, (100, 1) }
        });

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(w => w.Contains("not a text file"));
    }

    [Fact]
    public void ApplyTranslations_PieceLongerThanTheDatAllows_ShouldSkipAndWarnWithoutWritingTheSubFile()
    {
        // Arrange: the TMS caps the text at its API, so this row can only come from a hand-edited or
        // hostile polish.txt (ADR-0043).
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(content: new string('ż', DatFileConstants.MaxTextPieceLength + 1)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(w => w.Contains("32768 characters"));

        // The row is checked before any subfile is loaded, so a bad row cannot leave a half-patched
        // DAT behind.
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_PieceLongerThanTheDatAllows_ShouldStillApplyEveryOtherRow()
    {
        // Arrange: one poisoned row must cost one row, not the whole run. Both rows target the same
        // fragment because the fixture subfile holds only one.
        SetupAllPassingDefaults();
        SetupTranslations(
            CreateTranslation(gossipId: FragmentId1, content: new string('ż', DatFileConstants.MaxTextPieceLength + 1)),
            CreateTranslation(gossipId: FragmentId1, content: "Zdrowy tekst"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(1);

        // The counters would also pass for a run that applied the healthy row in memory and never
        // committed it, and the commit is invisible in the Result.
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_ContentSplittingIntoPiecesThatEachFit_ShouldApply()
    {
        // Arrange: the DAT caps each piece, not the whole row, so content twice the ceiling is legal
        // as long as no piece exceeds it. Two pieces need a fragment with one argument (#1437).
        SetupAllPassingDefaults();
        string englishDigest = SetupFragmentWithArguments(argumentCount: 1);
        string half = new('ż', DatFileConstants.MaxTextPieceLength);
        SetupTranslations(CreateTranslation(
            content: $"{half}{DatFileConstants.PieceSeparator}{half}",
            sourceDigest: englishDigest));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(0);
    }

    [Theory]
    [InlineData("\0", "U+0000")]
    [InlineData("\u0007", "U+0007")]
    [InlineData("\u001B", "U+001B")]
    [InlineData("\u0085", "U+0085")]
    [InlineData("\u2028", "U+2028")]
    [InlineData("\u2029", "U+2029")]
    public void ApplyTranslations_TextWithACharacterTheGameDoesNotUse_ShouldSkipTheRowAndNameTheCharacter(
        string character, string codePoint)
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(content: $"Witaj{character} w Śródziemiu"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert: a success, like every other skipped row, because one bad row must not stop the launch.
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(warning => warning.StartsWith($"Fragment {FragmentId1} ") && warning.Contains(codePoint));

        // The character has no visible form, so the warning holds its code point instead.
        result.Value.Warnings.ShouldAllBe(warning => !warning.Contains(character, StringComparison.Ordinal));
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_TextWithACharacterTheGameDoesNotUse_ShouldStillApplyEveryOtherRow()
    {
        // Arrange: both rows target the same fragment because the fixture subfile holds only one.
        SetupAllPassingDefaults();
        SetupTranslations(
            CreateTranslation(content: "Witaj\u0007"),
            CreateTranslation(content: "Zdrowy tekst"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(1);

        // The commit is invisible in the Result.
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_FragmentAlreadyHoldingACharacterTheGameDoesNotUse_ShouldStillSkipTheRow()
    {
        // Arrange: the DAT holds exactly this row from an older patch, which the source guard admits. The
        // rule reads only the row, so what the DAT holds cannot let the character through.
        const string held = "Witaj\u0007";
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileDataWithArgs(TextFileId, FragmentId1, [held], [])));
        SetupTranslations(CreateTranslation(content: held, sourceDigest: SourceDigest.ForExportForm(held, 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
    }

    [Theory]
    [InlineData("Witaj\tświecie")]
    [InlineData("Witaj\r\nświecie")]
    [InlineData("Witaj\u00A0świecie")]
    [InlineData("Witaj\u200Bświecie")]
    public void ApplyTranslations_TextWithATabALineBreakOrAFormatCharacter_ShouldApply(string content)
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(content: content));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void ApplyTranslations_ManyTextsWithACharacterTheGameDoesNotUse_ShouldReportACountAndABoundedSample()
    {
        // Arrange: a hand-made file can hold one in every row.
        SetupAllPassingDefaults();
        SetupTranslations(
        [
            .. Enumerable.Range(0, 120).Select(index =>
                CreateTranslation(gossipId: FragmentId1 + (ulong)index, content: "Witaj\u0007"))
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(120);
        result.Value.Warnings.ShouldContain(warning => warning.StartsWith("120 row(s) "));
        result.Value.Warnings.Count(warning => warning.StartsWith("Fragment ")).ShouldBe(100);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("... and 20 more"));

        // Decided before any subfile is loaded, so a file full of such rows reads nothing from the DAT.
        _datFileHandler.DidNotReceive().GetSubfileData(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_FragmentNotFound_ShouldSkipAndWarn()
    {
        // Arrange
        SetupAllPassingDefaults();

        const ulong missingFragmentId = 9999;
        Translation translation = CreateTranslation(gossipId: (int)missingFragmentId);
        SetupTranslations(translation);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(w => w.Contains("Fragment 9999 not found"));
    }

    [Fact]
    public void ApplyTranslations_SubFileLoadFails_ShouldSkipAndWarn()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        Error loadError = new("SubFile.ParseError", "Corrupted", ErrorType.IoError);
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Failure<byte[]>(loadError));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.SkippedTranslations.ShouldBe(1);
    }

    [Fact]
    public void ApplyTranslations_HappyPath_ShouldFlushAndClose()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.Received(1).Flush(DatHandle);
        _datFileHandler.Received(1).Close(DatHandle);
    }

    [Fact]
    public void ApplyTranslations_PatchingSucceeds_ShouldSaveSubFile()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), 1);
    }

    [Fact]
    public void ApplyTranslations_PutSubfileDataFails_ShouldAddWarningAndContinue()
    {
        // Arrange
        SetupAllPassingDefaults();

        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { TextFileId, (100, 1) },
            { TextFileId2, (100, 2) }
        });
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 1)));
        _datFileHandler.GetSubfileData(DatHandle, TextFileId2, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId2, FragmentId1, 1)));
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId).Returns(1);
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId2).Returns(2);

        Error putError = new("DatFile.WriteError", "Disk full", ErrorType.IoError);
        _datFileHandler.PutSubfileData(DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), 1)
            .Returns(Result.Failure(putError));
        _datFileHandler.PutSubfileData(DatHandle, TextFileId2, Arg.Any<byte[]>(), Arg.Any<int>(), 2)
            .Returns(Result.Success());

        Translation t1 = CreateTranslation(fileId: TextFileId);
        Translation t2 = CreateTranslation(fileId: TextFileId2);
        SetupTranslations(t1, t2);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(w => w.Contains("Disk full"));
    }

    [Fact]
    public void ApplyTranslations_EveryWriteFails_ShouldSucceedWithEveryRowSkipped()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupFailingWrite(TextFileId);
        SetupFailingWrite(TextFileId2);
        SetupTranslations(
            CreateTranslation(fileId: TextFileId, gossipId: FragmentId1),
            CreateTranslation(fileId: TextFileId, gossipId: FragmentId2),
            CreateTranslation(fileId: TextFileId2, gossipId: FragmentId1));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TotalTranslations.ShouldBe(3);
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(3);
    }

    [Theory]
    [InlineData(TextFileId, 5, 1)]
    [InlineData(TextFileId2, 4, 2)]
    [InlineData(TextFileId3, 3, 3)]
    public void ApplyTranslations_OneOfThreeWritesFails_ShouldCountOnlyTheRowsOfTheWrittenSubFilesAsApplied(
        int failingFileId,
        int expectedApplied,
        int expectedSkipped)
    {
        // Arrange: one row in the first subfile, two in the second and three in the third, so each
        // failing subfile gives other numbers.
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2, TextFileId3);
        SetupFailingWrite(failingFileId);
        SetupTranslations(
            CreateTranslation(fileId: TextFileId, gossipId: FragmentId1),
            CreateTranslation(fileId: TextFileId2, gossipId: FragmentId1),
            CreateTranslation(fileId: TextFileId2, gossipId: FragmentId2),
            CreateTranslation(fileId: TextFileId3, gossipId: FragmentId1),
            CreateTranslation(fileId: TextFileId3, gossipId: FragmentId2),
            CreateTranslation(fileId: TextFileId3, gossipId: FragmentId3));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(expectedApplied);
        result.Value.SkippedTranslations.ShouldBe(expectedSkipped);
    }

    [Fact]
    public void ApplyTranslations_FailedWriteOfASubFileThatAlsoHoldsASkippedRow_ShouldCountEachRowOnce()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupFailingWrite(TextFileId);
        SetupTranslations(
            CreateTranslation(gossipId: FragmentId1),
            CreateTranslation(gossipId: 7777));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(2);
    }

    [Fact]
    public void ApplyTranslations_SameRowListedTwiceInASubFileThatFailsToWrite_ShouldSkipBothRows()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupFailingWrite(TextFileId);
        SetupTranslations(
            CreateTranslation(content: "Pierwsza wersja"),
            CreateTranslation(content: "Druga wersja"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(2);
    }

    [Fact]
    public void ApplyTranslations_SubFileThatCannotBeLoadedAfterAFailedWrite_ShouldCountEachRowOnce()
    {
        // Arrange: the first subfile fails to write, the second fails to load, the third works.
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2, TextFileId3);
        SetupFailingWrite(TextFileId);
        _datFileHandler.GetSubfileData(DatHandle, TextFileId2, 100)
            .Returns(Result.Failure<byte[]>(new Error("DatFile.ReadError", "Cannot read", ErrorType.IoError)));
        SetupTranslations(
            CreateTranslation(fileId: TextFileId),
            CreateTranslation(fileId: TextFileId2),
            CreateTranslation(fileId: TextFileId3));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(2);
    }

    [Fact]
    public void ApplyTranslations_MoreThanAThousandRowsInOneSubFile_ShouldReportProgressOnce()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations([.. Enumerable.Repeat(CreateTranslation(), 1500)]);
        ProgressLog progress = new();

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat", progress);

        // Assert
        progress.Reported.ShouldBe([new OperationProgress(1000, 1500)]);
    }

    [Fact]
    public void ApplyTranslations_MoreThanTwoThousandRows_ShouldReportProgressAtEveryThousand()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations([.. Enumerable.Repeat(CreateTranslation(), 2500)]);
        ProgressLog progress = new();

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat", progress);

        // Assert
        progress.Reported.ShouldBe([new OperationProgress(1000, 2500), new OperationProgress(2000, 2500)]);
    }

    [Fact]
    public void ApplyTranslations_ThousandthRowComesAfterAWorkingWrite_ShouldReportProgress()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupTranslations(
        [
            .. Enumerable.Repeat(CreateTranslation(fileId: TextFileId), 600),
            .. Enumerable.Repeat(CreateTranslation(fileId: TextFileId2), 600)
        ]);
        ProgressLog progress = new();

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat", progress);

        // Assert
        progress.Reported.ShouldBe([new OperationProgress(1000, 1200)]);
    }

    [Fact]
    public void ApplyTranslations_ThousandthRowComesAfterAFailedWrite_ShouldStillReportProgress()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupFailingWrite(TextFileId);
        SetupTranslations(
        [
            .. Enumerable.Repeat(CreateTranslation(fileId: TextFileId), 600),
            .. Enumerable.Repeat(CreateTranslation(fileId: TextFileId2), 600)
        ]);
        ProgressLog progress = new();

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat", progress);

        // Assert
        progress.Reported.ShouldBe([new OperationProgress(1000, 1200)]);
    }

    [Fact]
    public void ApplyTranslations_FewerThanAThousandAcceptedRowsNextToSkippedOnes_ShouldReportNoProgress()
    {
        // Arrange: this pins a known defect, #1670: skipped rows do not move the progress. The fix of
        // #1670 changes the assertion on purpose. The skipped rows have a wrong piece count, which is
        // the last check, so a row counted before any check fails this test.
        SetupAllPassingDefaults();
        SetupTranslations(
        [
            .. Enumerable.Repeat(CreateTranslation(content: PolishWithPieces(2)), 500),
            .. Enumerable.Repeat(CreateTranslation(), 600)
        ]);
        ProgressLog progress = new();

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat", progress);

        // Assert
        progress.Reported.ShouldBeEmpty();
    }

    [Fact]
    public void ApplyTranslations_MultipleTranslationsSameFile_ShouldSaveOnce()
    {
        // Arrange
        SetupAllPassingDefaults();

        byte[] subFileData = TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 2);
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(subFileData));

        Translation t1 = CreateTranslation(gossipId: FragmentId1);
        Translation t2 = CreateTranslation(gossipId: FragmentId2);
        SetupTranslations(t1, t2);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(2);
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), 1);
    }

    [Fact]
    public void ApplyTranslations_TranslationsInDifferentFiles_ShouldSaveEach()
    {
        // Arrange
        SetupAllPassingDefaults();

        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { TextFileId, (100, 1) },
            { TextFileId2, (100, 2) }
        });
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 1)));
        _datFileHandler.GetSubfileData(DatHandle, TextFileId2, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId2, FragmentId1, 1)));
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId).Returns(1);
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId2).Returns(2);

        Translation t1 = CreateTranslation(fileId: TextFileId);
        Translation t2 = CreateTranslation(fileId: TextFileId2);
        SetupTranslations(t1, t2);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(2);
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), 1);
        _datFileHandler.Received(1).PutSubfileData(
            DatHandle, TextFileId2, Arg.Any<byte[]>(), Arg.Any<int>(), 2);
    }

    [Fact]
    public void ApplyTranslations_UnapprovedTranslation_ShouldSkip()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(isApproved: false));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
    }

    [Fact]
    public void ApplyTranslations_MixedApproval_ShouldOnlyApplyApproved()
    {
        // Arrange
        SetupAllPassingDefaults();

        byte[] subFileData = TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 2);
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(subFileData));

        Translation approved = CreateTranslation(gossipId: FragmentId1, isApproved: true);
        Translation unapproved = CreateTranslation(gossipId: FragmentId2, isApproved: false);
        SetupTranslations(approved, unapproved);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(1);
    }

    [Fact]
    public void ApplyTranslations_WithArgsOrder_ShouldReorderArgRefs()
    {
        // Arrange
        byte[][] argRefs =
        [
            [0x01, 0x00, 0x00, 0x00],
            [0x02, 0x00, 0x00, 0x00]
        ];
        byte[] subFileData = TestDataFactory.CreateTextSubFileDataWithArgs(
            TextFileId, FragmentId1, ["Part1", "Part2", "Part3"], argRefs);

        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite).Returns(Result.Success(DatHandle));
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { TextFileId, (subFileData.Length, 1) }
        });
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, subFileData.Length)
            .Returns(Result.Success(subFileData));
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId).Returns(1);
        _datFileHandler.PutSubfileData(DatHandle, Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Success());

        // [1, 0] means new[0]=old[1], new[1]=old[0].
        Translation translation = CreateTranslation(
            content: "Czesc1<--DO_NOT_TOUCH!-->Czesc2<--DO_NOT_TOUCH!-->Czesc3",
            argsOrder: [1, 0],
            // This fragment has three pieces and two argument references, so its export form differs
            // from the default fixture's.
            sourceDigest: SourceDigest.ForExportForm("Part1<--DO_NOT_TOUCH!-->Part2<--DO_NOT_TOUCH!-->Part3", 2));
        SetupTranslations(translation);

        byte[]? capturedData = null;
        _datFileHandler.PutSubfileData(DatHandle, TextFileId, Arg.Do<byte[]>(d => capturedData = d), Arg.Any<int>(), 1)
            .Returns(Result.Success());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);

        capturedData.ShouldNotBeNull();
        SubFile verifySubFile = new();
        verifySubFile.Parse(capturedData);
        verifySubFile.TryGetFragment(FragmentId1, out Fragment? verifyFragment).ShouldBeTrue();
        verifyFragment!.ArgRefs[0].ShouldBe(new byte[] { 0x02, 0x00, 0x00, 0x00 });
        verifyFragment.ArgRefs[1].ShouldBe(new byte[] { 0x01, 0x00, 0x00, 0x00 });
    }

    [Fact]
    public void ApplyTranslations_ExecutionOrder_ShouldBeParseThenPatch()
    {
        // Arrange
        SetupAllPassingDefaults();

        List<string> callOrder = [];

        _translationParser.ParseFile(Arg.Any<string>())
            .Returns(_ =>
            {
                callOrder.Add("parse");
                return Result.Success(new TranslationParseResult([CreateTranslation()], [], 0));
            });

        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite)
            .Returns(_ =>
            {
                callOrder.Add("open_dat");
                return Result.Success(DatHandle);
            });

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        callOrder.ShouldBe(["parse", "open_dat"]);
    }

    [Fact]
    public void ApplyTranslations_RowMadeForTheEnglishTheDatHolds_ShouldWriteIt()
    {
        // Arrange: clause (a) of ADR-0047 §3: pristine, or put back by the launcher. Tier 0/1 repair
        // exists for this case, so it must stay open.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(sourceDigest: PristineSourceDigest));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_EnglishChangedUnderTheRow_ShouldSkipItAndReportSourceMoved()
    {
        // Arrange: the ADR-0047 invariant. SSG reworded the row in version N+1 and the newest approved
        // translation is still for N, so the player sees English, whatever path writes.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(sourceDigest: SourceDigest.ForExportForm("Some other English", 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("source moved"));
    }

    [Fact]
    public void ApplyTranslations_EnglishChangedUnderTheRow_ShouldNotWriteTheSubFileAtAll()
    {
        // Arrange: the counters would also pass for a run that changed the fragment in memory and only
        // declined to count it. Skipping must mean "wrote nothing".
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(sourceDigest: SourceDigest.ForExportForm("Some other English", 0)));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_SubFileWhoseRowsAreAllRefusedAfterAWrittenOne_ShouldNotWriteTheSubFileAtAll()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupTranslations(
            CreateTranslation(fileId: TextFileId),
            CreateTranslation(fileId: TextFileId2, sourceDigest: SourceDigest.ForExportForm("Some other English", 0)));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), TextFileId2, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_FragmentHoldingWhatWeWroteBefore_ShouldAcceptANewerTranslation()
    {
        // Arrange: clause (b). The fragment holds our older Polish, which matches neither the row's
        // English digest nor the new translation, so only the ledger can admit this write.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Stara wersja")));
        _translationLedger.Read(Arg.Any<string>()).Returns(new Dictionary<LedgerKey, string>
        {
            [new LedgerKey(TextFileId, 1)] = SourceDigest.ForExportForm("Stara wersja", 0)
        });
        SetupTranslations(CreateTranslation(gossipId: 1, content: "Nowa wersja"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_FragmentHoldingOurOlderPolishWithNoLedger_ShouldSkipItAndReportSourceMoved()
    {
        // Arrange: a lost ledger under-patches, never masks (ADR-0047 §4). The row is skipped until an
        // update reverts its subfile or the DAT is restored.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Stara wersja")));
        SetupTranslations(CreateTranslation(gossipId: 1, content: "Nowa wersja"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SourceMovedTranslations.ShouldBe(1);
    }

    [Fact]
    public void ApplyTranslations_FragmentHoldingAnOlderTextTheRowLists_ShouldWriteTheNewerText()
    {
        // Arrange: clause (d), #1728. Another copy of the patcher wrote "Stara wersja" and this copy's
        // ledger is empty, but the server lists that text as an older approved text of the row.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Stara wersja")));
        SetupTranslations(CreateTranslation(
            gossipId: 1,
            content: "Nowa wersja",
            olderDigests: [SourceDigest.ForExportForm("Starsza wersja", 0), SourceDigest.ForExportForm("Stara wersja", 0)]));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_RowWrittenThroughAnOlderText_ShouldRecordTheNewTextInTheLedger()
    {
        // Arrange: the next run of this copy must know what it wrote, as after any other write (§4).
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Stara wersja")));
        SetupTranslations(CreateTranslation(
            gossipId: 1,
            content: "Nowa wersja",
            olderDigests: [SourceDigest.ForExportForm("Stara wersja", 0)]));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.Received(1).Save(
            "/translations/polish.txt",
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries =>
                entries[new LedgerKey(TextFileId, 1)] == SourceDigest.ForExportForm("Nowa wersja", 0)));
    }

    [Fact]
    public void ApplyTranslations_EnglishChangedUnderARowThatListsOlderTexts_ShouldStillSkipItAndReportSourceMoved()
    {
        // Arrange: the ADR-0047 invariant holds with clause (d). The fragment holds new English, which is
        // none of the row's older Polish texts.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Changed English")));
        SetupTranslations(CreateTranslation(
            gossipId: 1,
            content: "Nowa wersja",
            sourceDigest: SourceDigest.ForExportForm("Old English", 0),
            olderDigests: [SourceDigest.ForExportForm("Stara wersja", 0)]));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SourceMovedTranslations.ShouldBe(1);
    }

    [Fact]
    public void ApplyTranslations_NewEnglishEqualToAnOlderTextTheRowLists_ShouldWriteOverIt()
    {
        // Arrange: the trade-off the owner accepted on 2026-12-19 (ADR-0047 amendment). A fingerprint
        // knows a text only by its content, so English that is exactly an older Polish text of the row
        // looks like our own write. Pinned so that a change of this rule is a deliberate one.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Westfold")));
        SetupTranslations(CreateTranslation(
            gossipId: 1,
            content: "Zachodnia Bruzda",
            sourceDigest: SourceDigest.ForExportForm("Westfold Vale", 0),
            olderDigests: [SourceDigest.ForExportForm("Westfold", 0)]));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_WhenAnOlderDigestLineWasBroken_ShouldListItsWarningAfterTheRejectedLines()
    {
        // Arrange: the summary is the only channel the CLI prints. A broken #older line rejects no row, so
        // its warning comes after the rejected lines' warnings.
        SetupAllPassingDefaults();
        _translationParser.ParseFile(Arg.Any<string>())
            .Returns(Result.Success(new TranslationParseResult([CreateTranslation()], ["Rejected row line"], 1)
            {
                OlderDigestWarnings = ["Broken #older line"]
            }));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldContain("Rejected row line");
        result.Value.Warnings.ShouldContain("Broken #older line");
        result.Value.Warnings.ToList().IndexOf("Broken #older line")
            .ShouldBeGreaterThan(result.Value.Warnings.ToList().IndexOf("Rejected row line"));
    }

    [Fact]
    public void ApplyTranslations_FragmentAlreadyHoldingExactlyThisTranslation_ShouldStillApplyAndSeedTheLedger()
    {
        // Arrange: clause (c), a re-run over a DAT patched before the ledger existed. Only our own
        // patch puts that text there, so the write is a safe no-op that seeds the ledger entry later
        // clause-(b) writes need.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Juz przetlumaczone")));
        SetupTranslations(CreateTranslation(
            gossipId: 1,
            content: "Juz przetlumaczone",
            sourceDigest: SourceDigest.ForExportForm("Angielski, ktorego juz tam nie ma", 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        _translationLedger.Received(1).Save(
            "/translations/polish.txt",
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries =>
                entries[new LedgerKey(TextFileId, 1)] == SourceDigest.ForExportForm("Juz przetlumaczone", 0)));
    }

    [Fact]
    public void ApplyTranslations_HandMadeRowWithNullArgsOnAnArgumentBearingFragment_ShouldStillMatchItsOwnTranslation()
    {
        // Arrange: clause (c) takes the argument count from the fragment, never from the row's args
        // columns, which a hand-made file may leave as NULL. Otherwise a translated fragment with
        // arguments would report a false "source moved" on every run.
        const string polish = "Czesc1<--DO_NOT_TOUCH!-->Czesc2";
        byte[][] argRefs = [[0x01, 0x00, 0x00, 0x00]];
        byte[] subFileData = TestDataFactory.CreateTextSubFileDataWithArgs(
            TextFileId, FragmentId1, ["Czesc1", "Czesc2"], argRefs);

        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite).Returns(Result.Success(DatHandle));
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { TextFileId, (subFileData.Length, 1) }
        });
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, subFileData.Length).Returns(Result.Success(subFileData));
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId).Returns(1);
        _datFileHandler.PutSubfileData(DatHandle, Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Success());

        SetupTranslations(CreateTranslation(
            content: polish,
            argsOrder: null,
            sourceDigest: SourceDigest.ForExportForm("English that has since moved", 1)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_RowWithoutASourceDigest_ShouldSkipItAndSayWhy()
    {
        // Arrange: a six-column translation file, hand-made or older than ADR-0047.
        SetupAllPassingDefaults();
        SetupTranslations(CreateSixColumnTranslation());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert: success, because the launch path turns a failure into RepatchFailed and refuses to
        // start the game.
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.MissingSourceDigestTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("no source_digest column"));
    }

    [Fact]
    public void ApplyTranslations_RowWithoutASourceDigest_ShouldNotEvenLoadTheSubFile()
    {
        // Arrange: a six-column artifact is ~800k unpatchable rows; deciding before the subfile load
        // saves a full corpus read.
        SetupAllPassingDefaults();
        SetupTranslations(CreateSixColumnTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.DidNotReceive().GetSubfileData(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_ManyGuardSkips_ShouldReportACountAndABoundedSample()
    {
        // Arrange: a major update can move thousands of sources at once (U49 moved 1,644), and both
        // users of Warnings print or log it line by line.
        SetupAllPassingDefaults();
        // 120 fragments, not more: the fixture writes the fragment count as a single VarLen byte.
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 120)));

        Translation[] moved = Enumerable.Range(0, 120)
            .Select(index => CreateTranslation(
                gossipId: FragmentId1 + (ulong)index,
                sourceDigest: SourceDigest.ForExportForm("Some other English", 0)))
            .ToArray();
        SetupTranslations(moved);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert: the per-row samples are the ones that start with "Fragment"; the roll-up line and
        // the "and N more" tail are separate entries.
        result.Value.SourceMovedTranslations.ShouldBe(120);
        result.Value.Warnings.Count(warning => warning.StartsWith("Fragment ")).ShouldBe(100);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("... and 20 more"));
    }

    [Fact]
    public void ApplyTranslations_ManyFilesNotInDat_ShouldListEachFileOnceAndCountTheRest()
    {
        // Arrange: our own file does this too, when it belongs to another game version (#1716).
        SetupAllPassingDefaults();
        SetupTranslations(TwoRowsPerFile(firstFileId: 0x25100000));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(240);
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe("240 row(s) name 120 file(s) the DAT does not hold, so they were not written.");
        result.Value.Warnings[1..101].ShouldBe(
            Enumerable.Range(0x25100000, 100).Select(fileId => $"File {fileId} not found in DAT archive"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_ManyRowsOfOneFileNotInDat_ShouldListTheFileOnce()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(
        [
            .. Enumerable.Range(0, 120).Select(index =>
                CreateTranslation(fileId: 0x25999999, gossipId: FragmentId1 + (ulong)index))
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldBe(
        [
            "120 row(s) name 1 file(s) the DAT does not hold, so they were not written.",
            $"File {0x25999999} not found in DAT archive"
        ]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void ApplyTranslations_RowWithAFileIdNoDatUses_ShouldStillListItsFile(int fileId)
    {
        // Arrange: the parser accepts any integer as a file id.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(fileId: fileId));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldBe(
        [
            "1 row(s) name 1 file(s) the DAT does not hold, so they were not written.",
            $"File {fileId} not found in DAT archive"
        ]);
    }

    [Fact]
    public void ApplyTranslations_ManyNonTextFiles_ShouldListEachFileOnceAndCountTheRest()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupSubFiles(firstFileId: 0x10000001);
        SetupTranslations(TwoRowsPerFile(firstFileId: 0x10000001));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(240);
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe("240 row(s) name 120 file(s) that hold no game text, so they were not written.");
        result.Value.Warnings[1..101].ShouldBe(
            Enumerable.Range(0x10000001, 100).Select(fileId => $"File {fileId} is not a text file"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_ManyPiecesLongerThanTheDatAllows_ShouldReportACountAndABoundedSample()
    {
        // Arrange
        SetupAllPassingDefaults();
        string tooLong = new('a', DatFileConstants.MaxTextPieceLength + 1);
        SetupTranslations(
        [
            .. Enumerable.Range(0, 120).Select(index =>
                CreateTranslation(gossipId: FragmentId1 + (ulong)index, content: tooLong))
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(120);
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe(
            "120 row(s) hold a text piece longer than the DAT format allows, so they were not written (ADR-0043).");
        result.Value.Warnings[1..101].ShouldAllBe(warning => warning.Contains("has a text piece of 32768 characters"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_ManySubFilesFailToLoad_ShouldListEachFileOnceAndCountTheRest()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupSubFiles(firstFileId: TextFileId);
        _datFileHandler.GetSubfileData(DatHandle, Arg.Any<int>(), 100).Returns(call =>
            Result.Failure<byte[]>(new Error("SubFile.ParseError", $"Subfile {call.ArgAt<int>(1)} is corrupted", ErrorType.IoError)));
        SetupTranslations(TwoRowsPerFile(firstFileId: TextFileId));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(240);
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe(
            "240 row(s) in 120 file(s) were not written, because the patcher could not load those files, or could not "
            + "have written them back unchanged.");
        result.Value.Warnings[1..101].ShouldBe(
            Enumerable.Range(TextFileId, 100).Select(fileId => $"Subfile {fileId} is corrupted"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(101, 101)]
    [InlineData(120, 101)]
    public void ApplyTranslations_ManyFragmentsNotFound_ShouldReportACountAndABoundedSample(int rowCount, int expectedLinesAfterTheTotal)
    {
        // Arrange: the fixture holds one fragment, and none of these rows names it.
        SetupAllPassingDefaults();
        SetupTranslations(
        [
            .. Enumerable.Range(1, rowCount).Select(index => CreateTranslation(gossipId: FragmentId1 + (ulong)index))
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(rowCount);
        result.Value.Warnings.Count.ShouldBe(1 + expectedLinesAfterTheTotal);
        result.Value.Warnings[0].ShouldBe(
            $"{rowCount} row(s) name a fragment that their file in the DAT does not hold, so they were not written.");
        result.Value.Warnings[1..101].ShouldBe(
            Enumerable.Range(1, 100).Select(index => $"Fragment {FragmentId1 + (ulong)index} not found in file {TextFileId}"));
        result.Value.Warnings.Count(warning => warning == $"... and {rowCount - 100} more (only the first 100 are listed).")
            .ShouldBe(expectedLinesAfterTheTotal - 100);
    }

    [Fact]
    public void ApplyTranslations_ManyRowsWhosePieceCountDoesNotFit_ShouldReportACountAndABoundedSample()
    {
        // Arrange: 120 fragments with no argument, and rows with one marker too many.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 120)));
        SetupTranslations(
        [
            .. Enumerable.Range(0, 120).Select(index =>
                CreateTranslation(gossipId: FragmentId1 + (ulong)index, content: PolishWithPieces(2)))
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(120);
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe(
            "120 row(s) were not written, because their <--DO_NOT_TOUCH!--> markers do not match the English in the DAT.");
        result.Value.Warnings[1..101].ShouldAllBe(warning => warning.Contains("has 2 text piece(s)"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_ManyRowsWhoseArgumentOrderDoesNotFit_ShouldReportACountAndABoundedSample()
    {
        // Arrange: one row listed 120 times. The ledger entry of the first write lets the others through.
        SetupAllPassingDefaults();
        string englishDigest = SetupFragmentWithArguments(argumentCount: 2);
        SetupTranslations(
        [
            .. Enumerable.Repeat(
                CreateTranslation(content: PolishWithPieces(3), argsOrder: [0], sourceDigest: englishDigest), 120)
        ]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe("120 row(s) have an argument order that does not fit the text in the DAT.");
        result.Value.Warnings[1..101].ShouldAllBe(
            warning => warning == $"ArgRefs reorder failed for fragment {FragmentId1} in file {TextFileId}");
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_ManySubFilesFailToWrite_ShouldReportACountOfFilesAndABoundedSample()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupSubFiles(firstFileId: TextFileId);
        _datFileHandler.GetSubfileData(DatHandle, Arg.Any<int>(), 100).Returns(call =>
            Result.Success(TestDataFactory.CreateTextSubFileData(call.ArgAt<int>(1), FragmentId1, 2)));
        _datFileHandler.PutSubfileData(DatHandle, Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(call => Result.Failure(new Error("DatFile.WriteError", $"Subfile {call.ArgAt<int>(1)}: disk full", ErrorType.IoError)));
        SetupTranslations(TwoRowsPerFile(firstFileId: TextFileId));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.Count.ShouldBe(102);
        result.Value.Warnings[0].ShouldBe("120 file(s) could not be written to the DAT.");
        result.Value.Warnings[1..101].ShouldBe(
            Enumerable.Range(TextFileId, 100).Select(fileId => $"Subfile {fileId}: disk full"));
        result.Value.Warnings[101].ShouldBe("... and 20 more (only the first 100 are listed).");
    }

    [Fact]
    public void ApplyTranslations_WarningsOfTwoKindsNextToARejectedLine_ShouldGiveEachKindItsOwnTotal()
    {
        // Arrange: the rejected line comes first, because a run that patches nothing reports it as the reason.
        SetupAllPassingDefaults();
        SetupParsedFile(
            [CreateTranslation(fileId: 0x24000001), CreateTranslation(gossipId: FragmentId2)],
            ["Error parsing line 'x'"]);

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldBe(
        [
            "Error parsing line 'x'",
            "1 row(s) name 1 file(s) the DAT does not hold, so they were not written.",
            $"File {0x24000001} not found in DAT archive",
            "1 row(s) name a fragment that their file in the DAT does not hold, so they were not written.",
            $"Fragment {FragmentId2} not found in file {TextFileId}"
        ]);
    }

    [Fact]
    public void ApplyTranslations_RowWrittenIntoASubFileThatFailedToCommit_ShouldNotBeRecordedInTheLedger()
    {
        // Arrange: the ledger says what the DAT holds. Recording a row whose subfile never reached
        // disk would admit a later write against text that is not there (ADR-0047 §4).
        SetupAllPassingDefaults();
        _datFileHandler.PutSubfileData(DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Failure(new Error("DatFile.WriteError", "Disk full", ErrorType.IoError)));
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.DidNotReceive().Save(
            Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>());
    }

    [Fact]
    public void ApplyTranslations_OneOfTwoWritesFails_ShouldRecordOnlyTheRowOfTheWrittenSubFileInTheLedger()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupFailingWrite(TextFileId);
        SetupTranslations(CreateTranslation(fileId: TextFileId), CreateTranslation(fileId: TextFileId2));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.Received(1).Save(
            Arg.Any<string>(),
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries =>
                entries.Count == 1 && entries.ContainsKey(new LedgerKey(TextFileId2, FragmentId1))));
    }

    [Fact]
    public void ApplyTranslations_RowsAbsentFromTheArtifact_ShouldKeepTheirLedgerEntries()
    {
        // Arrange: the ledger is updated, never rebuilt (ADR-0047 §4). A row edited back to Draft
        // leaves the artifact, but its Polish still sits on the fragment.
        SetupAllPassingDefaults();
        LedgerKey absentRow = new(TextFileId2, 7777);
        _translationLedger.Read(Arg.Any<string>()).Returns(new Dictionary<LedgerKey, string>
        {
            [absentRow] = SourceDigest.ForExportForm("Polish we wrote in an earlier run", 0)
        });
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.Received(1).Save(
            Arg.Any<string>(),
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries => entries.ContainsKey(absentRow)));
    }

    [Fact]
    public void ApplyTranslations_WhenTheLedgerCannotBeWritten_ShouldWarnRatherThanFailThePatch()
    {
        // Arrange: the DAT is already written, and a lost ledger only under-patches next time.
        // Failing here would turn a hint's IO error into a refused launch.
        SetupAllPassingDefaults();
        _translationLedger.Save(Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>())
            .Returns(Result.Failure(new Error("TranslationFileSync.CacheWriteError", "Read-only volume", ErrorType.IoError)));
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("Read-only volume"));
    }

    [Fact]
    public void ApplyTranslations_MixedSubFile_ShouldWriteItOnceAndRecordOnlyTheAdmittedRow()
    {
        // Arrange: one subfile, two rows. The first still holds its English and is written; the
        // second's English changed and is refused. Only the written row reaches the ledger: a refused
        // row's fragment holds SSG's text, not ours.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 2)));
        LedgerKey admittedKey = new(TextFileId, FragmentId1);
        LedgerKey refusedKey = new(TextFileId, FragmentId2);
        SetupTranslations(
            CreateTranslation(gossipId: FragmentId1),
            CreateTranslation(gossipId: FragmentId2, sourceDigest: SourceDigest.ForExportForm("Some other English", 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(1);
        _datFileHandler.Received(1).PutSubfileData(DatHandle, TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), 1);
        _translationLedger.Received(1).Save(
            Arg.Any<string>(),
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries => entries.ContainsKey(admittedKey) && !entries.ContainsKey(refusedKey)));
    }

    [Fact]
    public void ApplyTranslations_RerunThatChangesNothingInTheLedger_ShouldNotRewriteIt()
    {
        // Arrange: the ledger already records what this re-run writes. Rewriting a multi-MB sidecar
        // on every launch would be churn.
        SetupAllPassingDefaults();
        _translationLedger.Read(Arg.Any<string>()).Returns(new Dictionary<LedgerKey, string>
        {
            [new LedgerKey(TextFileId, FragmentId1)] = SourceDigest.ForExportForm("Przetlumaczony tekst", 0)
        });
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _translationLedger.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>());
    }

    [Fact]
    public void ApplyTranslations_SameRowListedTwice_ShouldLetTheSecondRowSeeTheFirstRowsWrite()
    {
        // Arrange: the first row's write sits in the in-memory subfile when the second is judged, so
        // clause (b) must consult the entries pending for that subfile, not only the ledger on disk.
        SetupAllPassingDefaults();
        SetupTranslations(
            CreateTranslation(content: "Pierwsza wersja"),
            CreateTranslation(content: "Druga wersja"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert: both admitted, no spurious "source moved", the last write is what the ledger records.
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(2);
        result.Value.SourceMovedTranslations.ShouldBe(0);
        _translationLedger.Received(1).Save(
            Arg.Any<string>(),
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries =>
                entries[new LedgerKey(TextFileId, FragmentId1)] == SourceDigest.ForExportForm("Druga wersja", 0)));
    }

    [Fact]
    public void ApplyTranslations_SubFileWithARepeatedFragmentId_ShouldSkipTheRowAndWarn()
    {
        // Arrange: the parser keeps only one of the two fragments, so writing the subfile back would
        // drop the other (#1194).
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileDataInFileOrder(TextFileId, FragmentId1, FragmentId1)));
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(warning =>
            warning.Contains($"Subfile {TextFileId} holds data the patcher cannot write back exactly"));
    }

    [Fact]
    public void ApplyTranslations_SubFileWithARepeatedFragmentId_ShouldNotWriteTheSubFileAtAll()
    {
        // Arrange: the counters would also pass for a run that wrote the subfile back with one
        // fragment fewer. Skipping must mean "wrote nothing".
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileDataInFileOrder(TextFileId, FragmentId1, FragmentId1)));
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(0, 3)]
    [InlineData(1, 3)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public void ApplyTranslations_RowWhosePieceCountDoesNotFitTheFragment_ShouldSkipAndReportIt(
        int argumentCount,
        int rowPieceCount)
    {
        // Arrange: more and fewer pieces than the fragment's arguments allow. The row was made for the
        // English the DAT holds, so only the piece count can refuse it (#1437).
        SetupAllPassingDefaults();
        string englishDigest = SetupFragmentWithArguments(argumentCount);
        SetupTranslations(CreateTranslation(content: PolishWithPieces(rowPieceCount), sourceDigest: englishDigest));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldContain(warning =>
            warning.StartsWith($"Fragment {FragmentId1} in file {TextFileId} has {rowPieceCount} text piece(s)"));
    }

    [Fact]
    public void ApplyTranslations_RowWhosePieceCountDoesNotFitTheFragment_ShouldNameBothCountsInTheWarning()
    {
        // Arrange: the warning is the only place a player or an admin learns what is wrong with the row.
        SetupAllPassingDefaults();
        string englishDigest = SetupFragmentWithArguments(argumentCount: 1);
        SetupTranslations(CreateTranslation(content: PolishWithPieces(3), sourceDigest: englishDigest));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldContain(
            $"Fragment {FragmentId1} in file {TextFileId} has 3 text piece(s), but the fragment has 1 argument(s) "
            + "and needs 2: the <--DO_NOT_TOUCH!--> markers in the translation do not match the English, so it was not written");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ApplyTranslations_RowWithOneMorePieceThanTheFragmentHasArguments_ShouldApply(int argumentCount)
    {
        // Arrange
        SetupAllPassingDefaults();
        string englishDigest = SetupFragmentWithArguments(argumentCount);
        SetupTranslations(CreateTranslation(content: PolishWithPieces(argumentCount + 1), sourceDigest: englishDigest));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(0);
    }

    [Fact]
    public void ApplyTranslations_PieceCountMismatchNextToAValidRow_ShouldWriteOnlyTheValidRow()
    {
        // Arrange: one bad row must cost one row, not its subfile. The counters would also pass for a
        // run that put the bad row into the subfile and only declined to count it.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 2)));
        byte[]? capturedData = null;
        _datFileHandler.PutSubfileData(DatHandle, TextFileId, Arg.Do<byte[]>(data => capturedData = data), Arg.Any<int>(), 1)
            .Returns(Result.Success());
        SetupTranslations(
            CreateTranslation(gossipId: FragmentId1, content: PolishWithPieces(2)),
            CreateTranslation(gossipId: FragmentId2, content: "Przetlumaczony tekst"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.SkippedTranslations.ShouldBe(1);
        capturedData.ShouldNotBeNull();
        SubFile written = new();
        written.Parse(capturedData);
        written.Fragments[FragmentId1].Pieces.ShouldBe([FixtureFragmentText]);
        written.Fragments[FragmentId2].Pieces.ShouldBe(["Przetlumaczony tekst"]);
    }

    [Fact]
    public void ApplyTranslations_PieceCountMismatchNextToAValidRow_ShouldRecordOnlyTheWrittenRowInTheLedger()
    {
        // Arrange: the refused row's fragment still holds the English, so a ledger entry for it would
        // admit a later write against text we never put there (ADR-0047 §4).
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 2)));
        LedgerKey refusedKey = new(TextFileId, FragmentId1);
        LedgerKey writtenKey = new(TextFileId, FragmentId2);
        SetupTranslations(
            CreateTranslation(gossipId: FragmentId1, content: PolishWithPieces(2)),
            CreateTranslation(gossipId: FragmentId2, content: "Przetlumaczony tekst"));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.Received(1).Save(
            Arg.Any<string>(),
            Arg.Is<IReadOnlyDictionary<LedgerKey, string>>(entries => entries.ContainsKey(writtenKey) && !entries.ContainsKey(refusedKey)));
    }

    [Fact]
    public void ApplyTranslations_EveryRowOfASubFileHasTheWrongPieceCount_ShouldNotWriteTheSubFileAtAll()
    {
        // Arrange: skipping must mean "wrote nothing", as it does for the source guard.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(content: PolishWithPieces(2)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert: the counters show that the piece count refused the row, not another guard.
        result.Value.SourceMovedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldContain(warning => warning.Contains("text piece(s)"));
        _datFileHandler.DidNotReceive().PutSubfileData(
            Arg.Any<int>(), TextFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public void ApplyTranslations_FragmentAlreadyHoldingThisMismatchedRow_ShouldStillSkipIt()
    {
        // Arrange: clause (c). An older patcher wrote this two-piece row into a fragment with no
        // arguments, so the row equals what the DAT holds and the source guard admits it. The piece
        // count must still refuse it.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileDataWithArgs(
                TextFileId, FragmentId1, ["Czesc1", "Czesc2"], [])));
        SetupTranslations(CreateTranslation(
            content: $"Czesc1{DatFileConstants.PieceSeparator}Czesc2",
            sourceDigest: SourceDigest.ForExportForm("English that has since moved", 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldContain(warning =>
            warning.StartsWith($"Fragment {FragmentId1} in file {TextFileId} has 2 text piece(s)"));
    }

    [Fact]
    public void ApplyTranslations_MismatchedRowAdmittedThroughTheLedger_ShouldStillSkipIt()
    {
        // Arrange: clause (b). The fragment holds what we wrote before, so the ledger admits a newer
        // translation, but this one has a marker the fragment's English does not have.
        SetupAllPassingDefaults();
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, "Stara wersja")));
        _translationLedger.Read(Arg.Any<string>()).Returns(new Dictionary<LedgerKey, string>
        {
            [new LedgerKey(TextFileId, 1)] = SourceDigest.ForExportForm("Stara wersja", 0)
        });
        SetupTranslations(CreateTranslation(gossipId: 1, content: $"Nowa{DatFileConstants.PieceSeparator}wersja"));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.AppliedTranslations.ShouldBe(0);
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(0);
        result.Value.Warnings.ShouldContain(warning =>
            warning.StartsWith($"Fragment 1 in file {TextFileId} has 2 text piece(s)"));
    }

    [Fact]
    public void ApplyTranslations_MismatchedRowWhoseEnglishMoved_ShouldReportItAsSourceMovedOnly()
    {
        // Arrange: when the English changed, its argument count may have changed too, so the piece
        // count says nothing about the row. "Source moved" is the reason a translator can act on.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(
            content: PolishWithPieces(2),
            sourceDigest: SourceDigest.ForExportForm("Some other English", 0)));

        // Act
        Result<PatchSummaryResponse> result = _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SkippedTranslations.ShouldBe(1);
        result.Value.SourceMovedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldNotContain(warning => warning.Contains("text piece(s)"));
    }

    [Fact]
    public void ApplyTranslations_Succeeds_ShouldSaveTheIterationsTheDatHoldsAfterTheWrites()
    {
        // Arrange: the second read is the DAT after our writes. Our patch keeps every iteration (E5,
        // E7), but if a write moved one, the next launch must not repair for nothing.
        SetupAllPassingDefaults();
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(
            new Dictionary<int, (int, int)> { { TextFileId, (100, 1) } },
            new Dictionary<int, (int, int)> { { TextFileId, (120, 5) }, { TextFileId2, (50, 8) } });
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _snapshotStore.Received(1).Save(
            "/translations/polish.txt",
            Arg.Is<SubFileIterationSnapshot>(snapshot =>
                snapshot.Count == 2
                && snapshot.Iterations[TextFileId] == 5
                && snapshot.Iterations[TextFileId2] == 8));
    }

    [Fact]
    public void ApplyTranslations_WhenTheGuardRefusesEveryRow_ShouldStillSaveTheSnapshot()
    {
        // Arrange: update day, every row is `source moved`. The snapshot must still follow the DAT,
        // or every launch would start the same repair again.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation(sourceDigest: SourceDigest.ForExportForm("Older English", 0)));

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.SourceMovedTranslations.ShouldBe(1);
        _snapshotStore.Received(1).Save("/translations/polish.txt", Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_WhenTheTranslationFileCannotBeParsed_ShouldNotSaveASnapshot()
    {
        // Arrange: a failed patch keeps the old snapshot, so a repair that failed is tried again.
        SetupAllPassingDefaults();
        Error parseError = new("Translation.ParseError", "Bad format", ErrorType.Validation);
        _translationParser.ParseFile(Arg.Any<string>())
            .Returns(Result.Failure<TranslationParseResult>(parseError));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _snapshotStore.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_WhenTheDatCannotBeOpened_ShouldNotSaveASnapshot()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        Error openError = new("DatFile.CannotOpen", "Cannot open", ErrorType.IoError);
        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite).Returns(Result.Failure<int>(openError));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _snapshotStore.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_WhenTheSnapshotCannotBeSaved_ShouldWarnAndStillSucceed()
    {
        // Arrange: the DAT is already written, so this is not fatal.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        Error saveError = new("IterationSnapshot.WriteError", "WriteError failed for iterationsnapshot: disk full", ErrorType.IoError);
        _snapshotStore.Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>()).Returns(Result.Failure(saveError));

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.AppliedTranslations.ShouldBe(1);
        result.Value.Warnings.ShouldContain(saveError.Message);
    }

    [Fact]
    public void ApplyTranslations_WhenTheDatListsNoTextSubFileAfterTheWrites_ShouldKeepTheOldSnapshotAndWarn()
    {
        // Arrange: a failed read after the patch. Saving it would replace a good snapshot with one
        // that can never detect anything.
        SetupAllPassingDefaults();
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(
            new Dictionary<int, (int, int)> { { TextFileId, (100, 1) } },
            new Dictionary<int, (int, int)>());
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Warnings.ShouldContain(warning => warning.Contains("iteration snapshot was not saved"));
        _snapshotStore.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_WhenASubFileFailsToWrite_ShouldStillSaveTheSnapshot()
    {
        // Arrange: spec 0012 Tier 0, "Built" note.
        SetupAllPassingDefaults();
        Error writeError = new("DatFile.WriteError", "PutSubfileData failed", ErrorType.IoError);
        _datFileHandler.PutSubfileData(DatHandle, Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Failure(writeError));
        SetupTranslations(CreateTranslation());

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.Value.Warnings.ShouldContain(writeError.Message);
        _snapshotStore.Received(1).Save("/translations/polish.txt", Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_ShouldFlushTheDatBeforeItSavesTheLedger()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        Received.InOrder(() =>
        {
            _datFileHandler.Flush(DatHandle);
            _translationLedger.Save("/translations/polish.txt", Arg.Any<IReadOnlyDictionary<LedgerKey, string>>());
        });
    }

    [Fact]
    public void ApplyTranslations_ShouldReadTheIterationsAgainBeforeItSavesTheLedger()
    {
        // Arrange: if that read threw after the ledger save, `patch` would restore its backup under a
        // ledger that describes the writes the restore undid.
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        List<string> callOrder = [];

        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(_ =>
        {
            callOrder.Add("read_iterations");
            return new Dictionary<int, (int, int)> { { TextFileId, (100, 1) } };
        });

        _translationLedger.Save(Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>())
            .Returns(_ =>
            {
                callOrder.Add("save_ledger");
                return Result.Success();
            });

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        callOrder.ShouldBe(["read_iterations", "read_iterations", "save_ledger"]);
    }

    [Fact]
    public void ApplyTranslations_ShouldFlushTheDatBeforeItSavesTheSnapshot()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        Received.InOrder(() =>
        {
            _datFileHandler.Flush(DatHandle);
            _snapshotStore.Save("/translations/polish.txt", Arg.Any<SubFileIterationSnapshot>());
        });
    }

    [Fact]
    public void ApplyTranslations_TheSaveFails_ShouldReturnTheSaveError()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        _datFileHandler.Flush(DatHandle).Returns(Result.Failure(DomainErrors.DatFile.SaveFailed));

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.SaveFailed);
    }

    [Fact]
    public void ApplyTranslations_TheSaveFails_ShouldSaveNeitherTheLedgerNorTheSnapshot()
    {
        // Arrange: both would describe texts that the DAT may not hold (ADR-0085 §4).
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        _datFileHandler.Flush(DatHandle).Returns(Result.Failure(DomainErrors.DatFile.SaveFailed));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _translationLedger.DidNotReceive().Save(
            Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>());
        _snapshotStore.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>());
    }

    [Fact]
    public void ApplyTranslations_TheSaveFails_ShouldFlushOnceAndClose()
    {
        // Arrange
        SetupAllPassingDefaults();
        SetupTranslations(CreateTranslation());
        _datFileHandler.Flush(DatHandle).Returns(Result.Failure(DomainErrors.DatFile.SaveFailed));

        // Act
        _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        _datFileHandler.Received(1).Flush(DatHandle);
        _datFileHandler.Received(1).Close(DatHandle);
    }

    [Theory]
    [InlineData(TextFileId)]
    [InlineData(TextFileId2)]
    public void ApplyTranslations_ASubFileIsLost_ShouldFailAndSaveNoSnapshot(int lostFileId)
    {
        // Arrange: the first subfile is written when the second one starts, and the last one after the
        // loop. A new snapshot would forget the lost subfile.
        SetupAllPassingDefaults();
        SetupThreeFragmentSubFiles(TextFileId, TextFileId2);
        SetupTranslations(CreateTranslation(), CreateTranslation(fileId: TextFileId2));
        SetupFailingWrite(lostFileId);
        _datFileHandler.PutBackSubfileData(DatHandle, lostFileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Failure(DomainErrors.DatFile.WriteError(lostFileId, "Disk full")));

        // Act
        Result<PatchSummaryResponse> result =
            _sut.ApplyTranslations("/translations/polish.txt", "/game/client_local_English.dat");

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.SubFileLost(lostFileId));
        _snapshotStore.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>());
    }

    public PatchingServiceTests()
    {
        _datFileHandler = Substitute.For<IDatFileHandler>();
        _datFileHandler.Flush(Arg.Any<int>()).Returns(Result.Success());
        _datFileHandler
            .PutBackSubfileData(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Success());
        _translationParser = Substitute.For<ITranslationParser>();
        _translationLedger = Substitute.For<ITranslationLedger>();
        _translationLedger.Read(Arg.Any<string>()).Returns(new Dictionary<LedgerKey, string>());
        _translationLedger
            .Save(Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<LedgerKey, string>>())
            .Returns(Result.Success());
        _snapshotStore = Substitute.For<ISubFileIterationSnapshotStore>();
        _snapshotStore.Save(Arg.Any<string>(), Arg.Any<SubFileIterationSnapshot>()).Returns(Result.Success());

        _writeAccessChecker = Substitute.For<IWriteAccessChecker>();

        _sut = new PatchingService(
            _datFileHandler, _translationParser, _translationLedger, _snapshotStore, _writeAccessChecker);
    }

    private void SetupAllPassingDefaults()
    {
        _datFileHandler.Open(Arg.Any<string>(), DatFileAccess.ReadWrite).Returns(Result.Success(DatHandle));
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(new Dictionary<int, (int, int)>
        {
            { TextFileId, (100, 1) }
        });
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileData(TextFileId, FragmentId1, 1)));
        _datFileHandler.GetSubfileVersion(DatHandle, TextFileId).Returns(1);
        _datFileHandler.PutSubfileData(DatHandle, Arg.Any<int>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Success());
    }

    /// <summary>The DAT lists 120 subfiles from <paramref name="firstFileId"/> on, next to the fixture's own one.</summary>
    private void SetupSubFiles(int firstFileId)
    {
        Dictionary<int, (int, int)> sizes = Enumerable.Range(firstFileId, 120).ToDictionary(fileId => fileId, _ => (100, 1));
        sizes[TextFileId] = (100, 1);
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(sizes);
        _datFileHandler.GetSubfileVersion(DatHandle, Arg.Any<int>()).Returns(1);
    }

    /// <summary>
    /// The DAT lists exactly these subfiles, each with the fragments <see cref="FragmentId1"/>,
    /// <see cref="FragmentId2"/> and <see cref="FragmentId3"/>.
    /// </summary>
    private void SetupThreeFragmentSubFiles(params int[] fileIds)
    {
        _datFileHandler.GetAllSubfileSizes(DatHandle).Returns(fileIds.ToDictionary(fileId => fileId, _ => (100, 1)));
        _datFileHandler.GetSubfileVersion(DatHandle, Arg.Any<int>()).Returns(1);
        _datFileHandler.GetSubfileData(DatHandle, Arg.Any<int>(), 100).Returns(call =>
            Result.Success(TestDataFactory.CreateTextSubFileData(call.ArgAt<int>(1), FragmentId1, 3)));
    }

    private void SetupFailingWrite(int fileId) =>
        _datFileHandler.PutSubfileData(DatHandle, fileId, Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(Result.Failure(new Error("DatFile.WriteError", "Disk full", ErrorType.IoError)));

    private void SetupTranslations(params Translation[] translations)
    {
        SetupParsedFile(translations, []);
    }

    private void SetupParsedFile(IReadOnlyList<Translation> translations, IReadOnlyList<string> warnings)
    {
        _translationParser.ParseFile(Arg.Any<string>())
            .Returns(Result.Success(new TranslationParseResult(translations, warnings, warnings.Count)));
    }

    /// <summary>
    /// Makes the fixture subfile hold one fragment with <paramref name="argumentCount"/> arguments and
    /// one piece more, and returns the digest of that English, so a row made for it passes clause (a).
    /// </summary>
    private string SetupFragmentWithArguments(int argumentCount)
    {
        string[] pieces = [.. Enumerable.Range(1, argumentCount + 1).Select(index => $"Part{index}")];
        byte[][] argRefs = [.. Enumerable.Range(1, argumentCount).Select(index => new byte[] { (byte)index, 0x00, 0x00, 0x00 })];
        _datFileHandler.GetSubfileData(DatHandle, TextFileId, 100)
            .Returns(Result.Success(TestDataFactory.CreateTextSubFileDataWithArgs(TextFileId, FragmentId1, pieces, argRefs)));

        return SourceDigest.ForExportForm(string.Join(DatFileConstants.PieceSeparator, pieces), argumentCount);
    }

    private static Translation CreateTranslation(
        int fileId = TextFileId,
        ulong gossipId = FragmentId1,
        string content = "Przetlumaczony tekst",
        int[]? argsOrder = null,
        bool isApproved = true,
        string? sourceDigest = null,
        IReadOnlyList<string>? olderDigests = null) =>
        new()
        {
            FileId = fileId,
            GossipId = gossipId,
            Content = content,
            ArgsOrder = argsOrder,
            ArgsId = null,
            IsApproved = isApproved,
            SourceDigest = sourceDigest ?? PristineSourceDigest,
            OlderDigests = (olderDigests ?? []).ToHashSet()
        };

    /// <summary>120 files with two rows each, in the order the parser gives them.</summary>
    private static Translation[] TwoRowsPerFile(int firstFileId) =>
    [
        .. Enumerable.Range(firstFileId, 120).SelectMany(fileId => new[]
        {
            CreateTranslation(fileId: fileId, gossipId: FragmentId1),
            CreateTranslation(fileId: fileId, gossipId: FragmentId2)
        })
    ];

    /// <summary>A row from a six-column translation file, hand-made or older than ADR-0047.</summary>
    private static Translation CreateSixColumnTranslation() =>
        new()
        {
            FileId = TextFileId,
            GossipId = FragmentId1,
            Content = "Przetlumaczony tekst",
            IsApproved = true
        };

    private static string PolishWithPieces(int pieceCount) =>
        string.Join(
            DatFileConstants.PieceSeparator,
            Enumerable.Range(1, pieceCount).Select(index => $"Czesc{index}"));

    /// <summary>Records each report on the reporting thread, unlike <see cref="Progress{T}"/>, which posts it.</summary>
    private sealed class ProgressLog : IProgress<OperationProgress>
    {
        public List<OperationProgress> Reported { get; } = [];

        public void Report(OperationProgress value) => Reported.Add(value);
    }
}
