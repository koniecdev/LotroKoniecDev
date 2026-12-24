using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The „Graj” after a clean start (spec 0022, R4): which file stays, and when the patch state goes.</summary>
public sealed class SettleCleanStartCommandHandlerTests
{
    private const string DatFilePath = "/game/client_local_English.dat";
    private const int ReadOnlyHandle = 7;
    private const int TextFileA = 0x25000001;
    private const int TextFileB = 0x25000002;
    private const int ImageFile = 0x41000001;

    private static readonly DesktopPatchFiles Files = new("/app/data/games/key/polish.txt", "/app/data/games/key/last_known_game_version.txt");

    private static readonly CleanStartFileState NewFileNextToTheOldOne = new(
        HasGameFile: true,
        HasSetAside: true,
        HasLauncher: true,
        GameFileLength: 1000,
        GameFileRecordedLength: 1000,
        SetAsideLength: 1000,
        IsGameFileInUse: false);

    private readonly ICleanStartFiles _files = Substitute.For<ICleanStartFiles>();
    private readonly IDatFileHandler _datFileHandler = Substitute.For<IDatFileHandler>();
    private readonly ISubFileIterationSnapshotStore _snapshotStore = Substitute.For<ISubFileIterationSnapshotStore>();
    private readonly SettleCleanStartCommandHandler _sut;

    [Fact]
    public async Task Handle_NothingSetAside_ChangesNothing()
    {
        // Arrange
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { HasSetAside = false });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.NothingSetAside);
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_NothingSetAside_FinishesAStoppedWriteBeforeItLooksAtTheFiles()
    {
        // Arrange: the clean start that follows this call renames the game file, and a renamed file has
        // lost the journal that finishes it (ADR-0085 §3).
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { HasSetAside = false });

        // Act
        await Settle();

        // Assert
        Received.InOrder(() =>
        {
            _datFileHandler.FinishStoppedWrite(DatFilePath);
            _files.Inspect(DatFilePath);
        });
    }

    [Fact]
    public async Task Handle_AStoppedWriteCannotBeFinished_StillSettles()
    {
        // Arrange
        _datFileHandler.FinishStoppedWrite(DatFilePath)
            .Returns(Result.Failure(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath)));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
    }

    [Fact]
    public async Task Handle_AStoppedWriteCannotBeFinished_LogsAWarning()
    {
        // Arrange: the settle goes on without it, so only the log says that it happened.
        _datFileHandler.FinishStoppedWrite(DatFilePath)
            .Returns(Result.Failure(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath)));
        using CapturingLoggerFactory logs = new();
        SettleCleanStartCommandHandler sut = new(
            _files,
            _datFileHandler,
            _snapshotStore,
            new SettleCleanStartCommandValidator(),
            logs.CreateLogger<SettleCleanStartCommandHandler>());

        // Act
        await sut.Handle(new SettleCleanStartCommand(DatFilePath, Files), CancellationToken.None);

        // Assert
        logs.Entries.Where(logged => logged.EventId.Id == 5158).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_TheLauncherMadeNoNewFile_PutsTheOldOneBackAndKeepsThePatchState()
    {
        // Arrange: the owner decision of 2026-12-14, after SSG's server refused the file for hours.
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { HasGameFile = false });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert: the ledger goes with the file it describes (ADR-0047 §4).
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).PutBack(DatFilePath);
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_TheOldFileCannotGoBack_IsAFailure()
    {
        // Arrange
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { HasGameFile = false });
        _files.PutBack(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(DatFilePath, "denied")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
    }

    [Fact]
    public async Task Handle_AProgramStillWritesTheNewFile_ChangesNoFile()
    {
        // Arrange
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { IsGameFileInUse = true });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.NotFinished);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().PutBack(Arg.Any<string>());
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Theory]
    [InlineData(1000L, null)]
    [InlineData(500L, 1000L)]
    public async Task Handle_AHeldNewFileThatLooksBroken_WaitsAndDeletesNothing(long newLength, long? recordedLength)
    {
        // Arrange: a writer with no sharing hides the header, and one that shares reading shows a file still short of it.
        _files.Inspect(DatFilePath).Returns(
            NewFileNextToTheOldOne with { GameFileLength = newLength, GameFileRecordedLength = recordedLength, IsGameFileInUse = true });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.NotFinished);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().PutBack(Arg.Any<string>());
    }

    [Theory]
    [InlineData(499, 1000)]
    [InlineData(0, 1000)]
    public async Task Handle_ANewFileFarShorterThanTheOldOne_DeletesItAndPutsTheOldOneBack(long newLength, long oldLength)
    {
        // Arrange: the header agrees with the short length, so only the length limit refuses the file.
        _files.Inspect(DatFilePath).Returns(
            NewFileNextToTheOldOne with { GameFileLength = newLength, GameFileRecordedLength = newLength, SetAsideLength = oldLength });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _files.Received(1).PutBack(DatFilePath);
    }

    [Fact]
    public async Task Handle_ANewFileAtHalfTheOldOne_KeepsIt()
    {
        // Arrange: many patch runs grow the old file, so a clean one can be far smaller (spec 0022).
        _files.Inspect(DatFilePath).Returns(
            NewFileNextToTheOldOne with { GameFileLength = 500, GameFileRecordedLength = 500, SetAsideLength = 1000 });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
    }

    [Theory]
    [InlineData(1_043_334_114, 1_910_505_472, 1_989_173_552)]
    [InlineData(999, 1000, 1000)]
    public async Task Handle_ANewFileShorterThanItsHeaderRecords_DeletesItAndPutsTheOldOneBack(
        long newLength, long recordedLength, long oldLength)
    {
        // Arrange: the first row is the launcher stopped at 52 % of its first write, which its next start does not repair.
        _files.Inspect(DatFilePath).Returns(
            NewFileNextToTheOldOne with { GameFileLength = newLength, GameFileRecordedLength = recordedLength, SetAsideLength = oldLength });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _files.Received(1).PutBack(DatFilePath);
    }

    [Fact]
    public async Task Handle_ANewFileWithNoDatHeader_DeletesItAndPutsTheOldOneBack()
    {
        // Arrange
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne with { GameFileRecordedLength = null });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _files.Received(1).PutBack(DatFilePath);
    }

    [Theory]
    [InlineData(1_956_667_696, 1_956_667_696, 1_989_173_552)]
    [InlineData(1000, 1000, 1000)]
    [InlineData(1001, 1000, 1000)]
    [InlineData(1000, 0, 1000)]
    public async Task Handle_ANewFileAtLeastAsLongAsItsHeaderRecords_KeepsIt(long newLength, long recordedLength, long oldLength)
    {
        // Arrange: the first row is the launcher stopped at 98 %, in the stage that keeps the header in step with the bytes.
        _files.Inspect(DatFilePath).Returns(
            NewFileNextToTheOldOne with { GameFileLength = newLength, GameFileRecordedLength = recordedLength, SetAsideLength = oldLength });

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
    }

    [Theory]
    [InlineData(9, CleanStartSettlement.Settled)]
    [InlineData(8, CleanStartSettlement.PutBack)]
    public async Task Handle_ANewFileWithSomeTextSubfilesOfTheLastPatch_KeepsItFromNinetyPercent(
        int listed, CleanStartSettlement expected)
    {
        // Arrange
        int[] lastPatch = Enumerable.Range(1, 10).Select(index => 0x25000000 + index).ToArray();
        GivenLastPatchSnapshot(lastPatch);
        GivenNewFileLists(lastPatch[..listed]);

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(expected);
    }

    [Fact]
    public async Task Handle_AFileStillSetAsideNextToAFileMarkedClean_OnlyDeletesItAgain()
    {
        // Arrange: an earlier settle kept the new file and could not delete the old one; now the new one fails a check.
        _files.ReadMarks(Files).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));
        _datFileHandler.Open(DatFilePath, DatFileAccess.Read).Returns(Result.Failure<int>(Error.Failure("Dat.OpenFailed", "busy")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert: the old Polish file never comes back without its ledger (ADR-0047 §4).
        result.Value.ShouldBe(CleanStartSettlement.Settled);
        _files.Received(1).DeleteSetAside(DatFilePath);
        _files.DidNotReceive().PutBack(Arg.Any<string>());
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AFileStillSetAsideThatStillCannotBeDeleted_KeepsTheNewFile()
    {
        // Arrange
        _files.ReadMarks(Files).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));
        _files.DeleteSetAside(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(DatFilePath, "locked")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.SettledOldFileKept);
        _files.DidNotReceive().PutBack(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_ANewFileThatCannotBeOpened_DeletesItAndPutsTheOldOneBack()
    {
        // Arrange
        _datFileHandler.Open(DatFilePath, DatFileAccess.Read).Returns(Result.Failure<int>(Error.Failure("Dat.OpenFailed", "broken")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).DeleteGameFile(DatFilePath);
    }

    [Fact]
    public async Task Handle_ANewFileWithNoTextSubfile_DeletesItAndPutsTheOldOneBack()
    {
        // Arrange
        GivenNewFileLists(ImageFile);

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _datFileHandler.Received(1).Close(ReadOnlyHandle);
    }

    [Fact]
    public async Task Handle_ANewFileWithFarFewerTextSubfilesThanTheLastPatch_DeletesItAndPutsTheOldOneBack()
    {
        // Arrange: 1 of 2 is under 90 %.
        GivenLastPatchSnapshot(TextFileA, TextFileB);
        GivenNewFileLists(TextFileA);

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.PutBack);
    }

    [Fact]
    public async Task Handle_TheListingOfTheNewFileThrows_StillClosesTheDat()
    {
        // Arrange
        _datFileHandler.GetAllSubfileSizes(ReadOnlyHandle).Returns(_ => throw new InvalidOperationException("native fault"));

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(async () => await Settle());
        _datFileHandler.Received(1).Close(ReadOnlyHandle);
    }

    [Fact]
    public async Task Handle_ADeletedNewFileThatCannotGoAway_IsAFailureAndPutsNothingBack()
    {
        // Arrange
        GivenNewFileLists(ImageFile);
        _files.DeleteGameFile(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(DatFilePath, "locked")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        _files.DidNotReceive().PutBack(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AWholeNewFile_ClearsThePatchStateAndDeletesTheOldFile()
    {
        // Arrange
        GivenLastPatchSnapshot(TextFileA, TextFileB);

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
        _files.Received(1).ResetPatchState(Files);
        _files.Received(1).DeleteSetAside(DatFilePath);
    }

    [Fact]
    public async Task Handle_AWholeNewFileOfAGameNeverPatched_KeepsIt()
    {
        // Arrange: no snapshot of a last patch, so the length and the text subfiles decide.
        _snapshotStore.Read(Files.WorkingTranslationFilePath).Returns(Result.Success<SubFileIterationSnapshot?>(null));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
    }

    [Fact]
    public async Task Handle_ASnapshotThatCannotBeRead_LetsTheOtherChecksDecide()
    {
        // Arrange: a broken or locked .iterations file.
        _snapshotStore.Read(Files.WorkingTranslationFilePath)
            .Returns(Result.Failure<SubFileIterationSnapshot?>(Error.Failure("Snapshot.Unreadable", "locked")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.Settled);
    }

    [Fact]
    public async Task Handle_TheOldFileCannotBeDeleted_KeepsTheNewOneAndSaysSo()
    {
        // Arrange
        _files.DeleteSetAside(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(DatFilePath, "locked")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert
        result.Value.ShouldBe(CleanStartSettlement.SettledOldFileKept);
    }

    [Fact]
    public async Task Handle_ThePatchStateCannotBeCleared_IsAFailureAndKeepsTheOldFile()
    {
        // Arrange
        _files.ResetPatchState(Files).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(Files.GameVersionFilePath, "locked")));

        // Act
        Result<CleanStartSettlement> result = await Settle();

        // Assert: the old file stays until the state of the new one is right.
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Handle_NoPath_IsAValidationFailureAndTouchesNothing(string path)
    {
        // Act
        Result<CleanStartSettlement> result = await _sut.Handle(new SettleCleanStartCommand(path, Files), CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        _files.DidNotReceive().Inspect(Arg.Any<string>());
    }

    public SettleCleanStartCommandHandlerTests()
    {
        _files.Inspect(DatFilePath).Returns(NewFileNextToTheOldOne);
        _files.ReadMarks(Files).Returns(new CleanStartMarks(IsRequested: false, IsClean: false));
        _files.PutBack(Arg.Any<string>()).Returns(Result.Success());
        _files.DeleteGameFile(Arg.Any<string>()).Returns(Result.Success());
        _files.DeleteSetAside(Arg.Any<string>()).Returns(Result.Success());
        _files.ResetPatchState(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        _datFileHandler.FinishStoppedWrite(DatFilePath).Returns(Result.Success());
        _datFileHandler.Open(DatFilePath, DatFileAccess.Read).Returns(Result.Success(ReadOnlyHandle));
        GivenNewFileLists(TextFileA, TextFileB);
        GivenLastPatchSnapshot(TextFileA, TextFileB);
        _sut = new SettleCleanStartCommandHandler(
            _files,
            _datFileHandler,
            _snapshotStore,
            new SettleCleanStartCommandValidator(),
            NullLogger<SettleCleanStartCommandHandler>.Instance);
    }

    private ValueTask<Result<CleanStartSettlement>> Settle() =>
        _sut.Handle(new SettleCleanStartCommand(DatFilePath, Files), CancellationToken.None);

    private void GivenNewFileLists(params int[] fileIds) =>
        _datFileHandler.GetAllSubfileSizes(ReadOnlyHandle).Returns(fileIds.ToDictionary(fileId => fileId, _ => (Size: 10, Iteration: 1)));

    private void GivenLastPatchSnapshot(params int[] fileIds) =>
        _snapshotStore.Read(Files.WorkingTranslationFilePath).Returns(Result.Success<SubFileIterationSnapshot?>(
            SubFileIterationSnapshot.FromIterations(fileIds.ToDictionary(fileId => fileId, _ => 1))));
}
