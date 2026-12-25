using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>
/// The launch's patch steps on their own (#42): the verdicts, and the progress the desktop app's „Graj”
/// passes to every write (#1668). The launch itself is covered in
/// <see cref="GameLaunchingCommandHandlerTests"/>.
/// </summary>
public sealed class PatchIfNeededServiceTests
{
    private const string DatFilePath = "client_local_English.dat";
    private const string VersionFilePath = "version.txt";
    private const string TranslationFilePath = "polish.txt";
    private const string TranslationHash = "abc123def456";
    private const string NewTranslationHash = "xyz789";

    private static readonly DatVersionInfo CurrentVnum = new(100, 200);
    private static readonly StoredVersionInfo StoredWithHash = new("40.2", 100, 200, TranslationHash);
    private static readonly WipedSubFileSet TwoWipedSubFiles = new([0x25000001], [0x25000002]);

    private readonly IGameProcessDetector _processDetector = Substitute.For<IGameProcessDetector>();
    private readonly IFileHasher _fileHasher = Substitute.For<IFileHasher>();
    private readonly IGameVersionFileStore _versionStore = Substitute.For<IGameVersionFileStore>();
    private readonly IDatVersionReader _datVersionReader = Substitute.For<IDatVersionReader>();
    private readonly IPatchingService _patchingService = Substitute.For<IPatchingService>();
    private readonly ISubFileWipeDetector _wipeDetector = Substitute.For<ISubFileWipeDetector>();
    private readonly IGameFontService _gameFontService = Substitute.For<IGameFontService>();
    private readonly IProgress<OperationProgress> _progress = Substitute.For<IProgress<OperationProgress>>();
    private readonly PatchIfNeededService _sut;

    [Fact]
    public void PatchIfNeeded_TranslationChanged_PatchesWithTheProgressAndSavesTheNewHash()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash)
            .Returns(Result.Success());

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(
            TranslationChanged: true, TranslationsApplied: true, AppliedCount: 90, SkippedCount: 10, WipedSubFileCount: 0, RepairFailure: null));
        _versionStore.Received(1).SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash);
    }

    [Fact]
    public void PatchIfNeeded_TranslationChanged_ClearsTheOldHashBeforeThePatchWrites()
    {
        // Spec 0012 "Built" note: the patch replaces the snapshot, so a stored hash may never outlive it.
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash)
            .Returns(Result.Success());

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        Received.InOrder(() =>
        {
            _versionStore.SaveVersion(VersionFilePath, "40.2", StoredWithHash.VnumDatFile!.Value, StoredWithHash.VnumGameData!.Value, null);
            _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress);
            _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash);
        });
    }

    [Fact]
    public void PatchIfNeeded_TheOldHashCannotBeCleared_ReturnsThatErrorAndPatchesNothing()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        Error saveError = DomainErrors.GameUpdateCheck.VersionFileError(VersionFilePath, "denied");
        _versionStore.SaveVersion(VersionFilePath, "40.2", 100, 200, null).Returns(Result.Failure(saveError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(saveError);
        _patchingService.DidNotReceive().ApplyTranslations(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<OperationProgress>?>());
    }

    [Fact]
    public void PatchIfNeeded_TranslationChangedButNothingApplied_ReportsItAndRecordsNoHash()
    {
        // Owner decision on #42 (2026-12-06): the next run must patch again and fail the same way.
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(1200, 0, 1200, [])));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(true, true, 0, 1200, 0, null));
        _versionStore.DidNotReceive().SaveVersion(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Is<string?>(hash => hash != null));
    }

    [Fact]
    public void PatchIfNeeded_NothingAppliedWithNoVersionStored_SavesNothing()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(null));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(10, 0, 10, [])));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        _versionStore.DidNotReceive().SaveVersion(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>());
    }

    [Fact]
    public void PatchIfNeeded_RepairAppliedNothing_ClearsTheStoredHash()
    {
        // The repair saved a new snapshot; with the hash kept, the next click would call the file unchanged.
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(40, 0, 40, [])));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(false, true, 0, 40, 2, null));
        _versionStore.Received(1).SaveVersion(VersionFilePath, "40.2", 100, 200, null);
    }

    [Fact]
    public void PatchIfNeeded_RepairAppliedNothingAndTheClearFails_StillSucceedsSoTheLaunchGoesOn()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(40, 0, 40, [])));
        Error saveError = DomainErrors.GameUpdateCheck.VersionFileError(VersionFilePath, "denied");
        _versionStore.SaveVersion(VersionFilePath, "40.2", 100, 200, null).Returns(Result.Failure(saveError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        // Spec 0012: nothing on the repair path stops the launch; the failed clear is in the log.
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(false, true, 0, 40, 2, null));
    }

    [Fact]
    public void PatchIfNeeded_BackToAnEarlierFileAfterAFileThatAppliedNothing_PatchesInFullInsteadOfTrustingTheSnapshot()
    {
        // H1 applied → a game update moves the game file → an override H2 applies 0 rows and saves a new
        // snapshot → the player clears the override. Tier 0 would compare that snapshot with itself.
        StoredVersionInfo? stored = null;
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(_ => Result.Success<StoredVersionInfo?>(stored));
        _versionStore.SaveVersion(VersionFilePath, Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>())
            .Returns(call =>
            {
                stored = new StoredVersionInfo(call.ArgAt<string?>(1), call.ArgAt<int>(2), call.ArgAt<int>(3), call.ArgAt<string?>(4));
                return Result.Success();
            });
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _fileHasher.ComputeHash(TranslationFilePath).Returns(
            Result.Success(TranslationHash), Result.Success(NewTranslationHash), Result.Success(TranslationHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress).Returns(
            Result.Success(new PatchSummaryResponse(100, 90, 10, [])),
            Result.Success(new PatchSummaryResponse(10, 0, 10, [])),
            Result.Success(new PatchSummaryResponse(100, 90, 10, [])));

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);
        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);
        Result<PatchIfNeededResponse> third = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        third.IsSuccess.ShouldBeTrue();
        third.Value.ShouldBe(new PatchIfNeededResponse(true, true, 90, 10, 0, null));
        stored.ShouldBe(new StoredVersionInfo(null, CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, TranslationHash));
    }

    [Fact]
    public void PatchIfNeeded_TranslationUnchangedAndNothingReplaced_ChangesNothing()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(WipedSubFileSet.None);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(false, false, 0, 0, 0, null));
        _patchingService.DidNotReceive().ApplyTranslations(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<OperationProgress>?>());
    }

    [Fact]
    public void PatchIfNeeded_TranslationUnchangedAndSubFilesReplaced_RepairsWithTheProgress()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 95, 5, [])));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(false, true, 95, 5, 2, null));
    }

    [Fact]
    public void PatchIfNeeded_RepairFails_SucceedsWithTheReasonAndKeepsTheStoredHash()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        Error openError = new("DatFile.CannotOpen", "CannotOpen failed", ErrorType.IoError);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Failure<PatchSummaryResponse>(openError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new PatchIfNeededResponse(false, false, 0, 0, 2, "CannotOpen failed"));
        _versionStore.DidNotReceive().SaveVersion(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>());
    }

    [Fact]
    public void PatchIfNeeded_GameRunning_RefusesWithItsOwnCodeBeforeTouchingAnything()
    {
        _processDetector.IsLotroRunning().Returns(true);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.AlreadyRunningCode);
        _patchingService.DidNotReceive().ApplyTranslations(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<OperationProgress>?>());
    }

    [Fact]
    public void PatchIfNeeded_PatchFails_ReturnsRepatchFailedWithTheReasonAndRecordsNoHash()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        Error parseError = new("Translation.ParseError", "Bad format", ErrorType.Validation);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Failure<PatchSummaryResponse>(parseError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.RepatchFailedCode);
        result.Error.Message.ShouldBe("Applying the translations failed: Bad format");
        result.Error.Type.ShouldBe(ErrorType.Failure);
        _versionStore.DidNotReceive().SaveVersion(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Is<string?>(hash => hash != null));
    }

    [Fact]
    public void PatchIfNeeded_NoStoredVersion_PatchesTheWholeFileWithoutTheRepairCheck()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(null));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(50, 50, 0, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _versionStore.SaveVersion(VersionFilePath, null, CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, TranslationHash)
            .Returns(Result.Success());

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        // A game file the desktop app has not patched yet has no version file in its folder.
        result.IsSuccess.ShouldBeTrue();
        result.Value.TranslationChanged.ShouldBeTrue();
        result.Value.TranslationsApplied.ShouldBeTrue();
    }

    [Fact]
    public void PatchIfNeeded_TheStoredVersionCannotBeRead_ReturnsThatErrorAndPatchesNothing()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        Error readError = DomainErrors.GameUpdateCheck.VersionFileError(VersionFilePath, "locked");
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Failure<StoredVersionInfo?>(readError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(readError);
        _patchingService.DidNotReceive().ApplyTranslations(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IProgress<OperationProgress>?>());
    }

    [Fact]
    public void PatchIfNeeded_TheGameFileVersionCannotBeReadAfterThePatch_ReturnsThatErrorAndLeavesNoHashStored()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        Error vnumError = new("DatFile.CannotOpen", "CannotOpen failed", ErrorType.IoError);
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Failure<DatVersionInfo>(vnumError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        // The old hash went before the patch, so the next run patches the whole file again.
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(vnumError);
        _versionStore.Received(1).SaveVersion(VersionFilePath, "40.2", 100, 200, null);
        _versionStore.DidNotReceive().SaveVersion(
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Is<string?>(hash => hash != null));
    }

    [Fact]
    public void PatchIfNeeded_TheVersionCannotBeSaved_ReturnsThatError()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        Error saveError = DomainErrors.GameUpdateCheck.VersionFileError(VersionFilePath, "disk full");
        _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash)
            .Returns(Result.Failure(saveError));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(saveError);
    }

    [Fact]
    public void PatchIfNeeded_TranslationChanged_ReportsZeroBeforeThePatchWrites()
    {
        // The patcher reports only every 1000 rows, so without this the bar would show no percent yet.
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash)
            .Returns(Result.Success());

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        Received.InOrder(() =>
        {
            _progress.Report(new OperationProgress(0, 1));
            _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress);
        });
    }

    [Fact]
    public void PatchIfNeeded_SubFilesReplaced_ReportsZeroBeforeTheRepairWrites()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 95, 5, [])));

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        Received.InOrder(() =>
        {
            _progress.Report(new OperationProgress(0, 1));
            _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatchIfNeeded_NothingToWrite_ReportsNothing(bool gameRunning)
    {
        _processDetector.IsLotroRunning().Returns(gameRunning);
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(WipedSubFileSet.None);

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        _progress.DidNotReceive().Report(Arg.Any<OperationProgress>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatchIfNeeded_TextsUpToDate_ReturnsTheAnswerOfTheFontStep(bool isGameFileDamaged)
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(WipedSubFileSet.None);
        _gameFontService.ReplaceFonts(DatFilePath).Returns(isGameFileDamaged);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.Value.ShouldBe(new PatchIfNeededResponse(
            TranslationChanged: false,
            TranslationsApplied: false,
            AppliedCount: 0,
            SkippedCount: 0,
            WipedSubFileCount: 0,
            RepairFailure: null,
            IsGameFileDamaged: isGameFileDamaged));
    }

    [Fact]
    public void PatchIfNeeded_TranslationChanged_RunsTheFontStepAfterThePatch()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 90, 10, [])));
        _datVersionReader.ReadVersion(DatFilePath).Returns(Result.Success(CurrentVnum));
        _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash)
            .Returns(Result.Success());

        _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        // The patch needs the only open of the file, and what it records must describe its own writes.
        Received.InOrder(() =>
        {
            _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress);
            _versionStore.SaveVersion(VersionFilePath, "40.2", CurrentVnum.VnumDatFile, CurrentVnum.VnumGameData, NewTranslationHash);
            _gameFontService.ReplaceFonts(DatFilePath);
        });
    }

    [Fact]
    public void PatchIfNeeded_PatchThatAppliedNothing_StillRunsTheFontStep()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Success(new PatchSummaryResponse(100, 0, 100, [])));
        _gameFontService.ReplaceFonts(DatFilePath).Returns(true);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.Value.IsGameFileDamaged.ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatchIfNeeded_SubFilesReplaced_RunsTheFontStepAlsoAfterAFailedRepair(bool repairWorks)
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(TwoWipedSubFiles);
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(repairWorks
                ? Result.Success(new PatchSummaryResponse(100, 95, 5, []))
                : Result.Failure<PatchSummaryResponse>(DomainErrors.DatFile.SaveFailed));
        _gameFontService.ReplaceFonts(DatFilePath).Returns(true);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.Value.TranslationsApplied.ShouldBe(repairWorks);
        result.Value.IsGameFileDamaged.ShouldBeTrue();
    }

    [Fact]
    public void PatchIfNeeded_PatchFailed_DoesNotRunTheFontStep()
    {
        _fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(NewTranslationHash));
        _versionStore.ReadStoredVersion(VersionFilePath).Returns(Result.Success<StoredVersionInfo?>(StoredWithHash));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath, _progress)
            .Returns(Result.Failure<PatchSummaryResponse>(DomainErrors.DatFile.CannotOpen(DatFilePath)));

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.RepatchFailedCode);
        _gameFontService.DidNotReceive().ReplaceFonts(Arg.Any<string>());
    }

    [Fact]
    public void PatchIfNeeded_GameRunning_DoesNotRunTheFontStep()
    {
        _processDetector.IsLotroRunning().Returns(true);

        Result<PatchIfNeededResponse> result = _sut.PatchIfNeeded(DatFilePath, VersionFilePath, TranslationFilePath, _progress);

        result.IsFailure.ShouldBeTrue();
        _gameFontService.DidNotReceive().ReplaceFonts(Arg.Any<string>());
    }

    public PatchIfNeededServiceTests()
    {
        _versionStore.SaveVersion(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Is<string?>(hash => hash == null))
            .Returns(Result.Success());
        _sut = new PatchIfNeededService(
            _processDetector,
            _fileHasher,
            _versionStore,
            _datVersionReader,
            _patchingService,
            _wipeDetector,
            _gameFontService,
            NullLogger<PatchIfNeededService>.Instance);
    }
}
